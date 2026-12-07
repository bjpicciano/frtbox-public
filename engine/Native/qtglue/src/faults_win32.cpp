// .NET writes only the managed frames above an uncaught native fault to the Windows event log, so the glue records it.
// A killing fault outside managed code is recorded at once, before anything unwinds: once the runtime has decided it is
// fatal nothing more of ours runs. No dialog, no dump, nothing sent, and the exception carries on as it would have.
#include "qtglue/classes.h"

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>

#include <algorithm>
#include <atomic>
#include <csignal>
#include <cstdarg>
#include <cstdio>
#include <exception>
#include <typeinfo>

using FaultLogCallback = void( CC* )( const char* record );
using ManagedStackCallback = int( CC* )( char16_t* buffer, int capacity );

namespace
{
	wchar_t g_path[1024];
	FaultLogCallback g_log = nullptr;
	ManagedStackCallback g_managedStack = nullptr;
	PVOID g_handler = nullptr;
	LPTOP_LEVEL_EXCEPTION_FILTER g_previousFilter = nullptr;
	std::terminate_handler g_previousTerminate = nullptr;
	void( __cdecl* g_previousAbort )( int ) = nullptr;
	std::atomic<int> g_records{ 0 };
	constexpr int MaxRecords = 4;
	// So the filter that sees it end unhandled says so in a line instead of again in full
	std::atomic<const void*> g_lastRecorded{ nullptr };
	thread_local bool t_recording = false;
	const DWORD g_mainThread = GetCurrentThreadId();

	struct Remembered
	{
		DWORD code;
		DWORD thread;
		ULONGLONG tick;
		USHORT count;
		void* frames[8];
	};
	constexpr unsigned RememberedCount = 16;
	Remembered g_remembered[RememberedCount];
	std::atomic<unsigned> g_rememberedNext{ 0 };

	// Raised and handled as a matter of course, by the runtime, debuggers' conventions and RPC: never worth a line
	bool Ignored( DWORD code )
	{
		switch ( code )
		{
			case 0xE0434352: // a managed exception (the runtime's own)
			case 0x406D1388: // thread naming
			case 0x40010006: // OutputDebugString
			case 0x4001000A: // OutputDebugString (wide)
			case 0x80000001: // guard page, how stacks grow
			case 0x80000003: // breakpoint
			case 0x80000004: // single step
			case 0x000006BA: // RPC server unavailable
			case 0x40080201: // WinRT originate error
				return true;
		}
		return false;
	}

	const char* Fatal( DWORD code )
	{
		switch ( code )
		{
			case EXCEPTION_ACCESS_VIOLATION: return "access violation";
			case EXCEPTION_IN_PAGE_ERROR: return "in-page error";
			case EXCEPTION_ILLEGAL_INSTRUCTION: return "illegal instruction";
			case EXCEPTION_PRIV_INSTRUCTION: return "privileged instruction";
			case EXCEPTION_INT_DIVIDE_BY_ZERO: return "integer divide by zero";
			case EXCEPTION_INT_OVERFLOW: return "integer overflow";
			case EXCEPTION_STACK_OVERFLOW: return "stack overflow";
			case EXCEPTION_ARRAY_BOUNDS_EXCEEDED: return "array bounds exceeded";
			case EXCEPTION_DATATYPE_MISALIGNMENT: return "datatype misalignment";
			case 0xC0000374: return "heap corruption";
			case 0xC0000409: return "stack buffer overrun";
		}
		return nullptr;
	}

	const char* Describe( DWORD code )
	{
		if ( const char* fatal = Fatal( code ) ) return fatal;
		switch ( code )
		{
			case 0x20474343: return "C++ exception (libc++)";
			case 0xE06D7363: return "C++ exception (MSVC)";
			case 0xC0000602: return "fail fast";
		}
		return "exception";
	}

	struct Text
	{
		char data[24 * 1024];
		size_t length = 0;

		void Add( const char* format, ... )
		{
			if ( length >= sizeof( data ) - 1 ) return;
			va_list args;
			va_start( args, format );
			int n = vsnprintf( data + length, sizeof( data ) - length, format, args );
			va_end( args );
			if ( n > 0 ) length = std::min( sizeof( data ) - 1, length + (size_t)n );
		}
	};

	HMODULE ModuleAt( const void* address )
	{
		HMODULE module = nullptr;
		GetModuleHandleExW( GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, (LPCWSTR)address, &module );
		return module;
	}

	void ModuleName( HMODULE module, char* name, int capacity )
	{
		wchar_t path[MAX_PATH];
		DWORD len = GetModuleFileNameW( module, path, MAX_PATH );
		const wchar_t* file = path;
		for ( DWORD i = 0; i < len; i++ )
			if ( path[i] == L'\\' || path[i] == L'/' ) file = path + i + 1;
		path[len < MAX_PATH ? len : MAX_PATH - 1] = 0;
		if ( !WideCharToMultiByte( CP_UTF8, 0, file, -1, name, capacity, nullptr, nullptr ) ) name[0] = 0;
	}

	const IMAGE_NT_HEADERS64* Headers( HMODULE module )
	{
		auto* base = reinterpret_cast<const BYTE*>( module );
		return reinterpret_cast<const IMAGE_NT_HEADERS64*>( base + reinterpret_cast<const IMAGE_DOS_HEADER*>( base )->e_lfanew );
	}

	// Code the runtime answers itself: jitted code (in no module), managed images, and the runtime's own helpers, whose
	// faults on a null reference become a NullReferenceException
	bool IsManagedCode( const void* address )
	{
		HMODULE module = ModuleAt( address );
		if ( module == nullptr ) return true;
		if ( Headers( module )->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_COM_DESCRIPTOR].VirtualAddress != 0 ) return true;
		char name[MAX_PATH];
		ModuleName( module, name, sizeof( name ) );
		return _stricmp( name, "coreclr.dll" ) == 0 || _stricmp( name, "clrjit.dll" ) == 0;
	}

	void AddFrame( Text& out, const void* address )
	{
		HMODULE module = ModuleAt( address );
		if ( module == nullptr )
		{
			out.Add( "0x%p", address );
			return;
		}

		char name[MAX_PATH];
		ModuleName( module, name, sizeof( name ) );
		auto* base = reinterpret_cast<const BYTE*>( module );
		const auto& directory = Headers( module )->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_EXPORT];
		const char* nearest = nullptr;
		DWORD nearestRva = 0, rva = (DWORD)( reinterpret_cast<const BYTE*>( address ) - base );
		if ( directory.VirtualAddress && directory.Size )
		{
			auto* exports = reinterpret_cast<const IMAGE_EXPORT_DIRECTORY*>( base + directory.VirtualAddress );
			auto* names = reinterpret_cast<const DWORD*>( base + exports->AddressOfNames );
			auto* ordinals = reinterpret_cast<const WORD*>( base + exports->AddressOfNameOrdinals );
			auto* functions = reinterpret_cast<const DWORD*>( base + exports->AddressOfFunctions );
			for ( DWORD n = 0; n < exports->NumberOfNames; n++ )
			{
				DWORD function = functions[ordinals[n]];
				if ( function <= rva && function > nearestRva )
				{
					nearestRva = function;
					nearest = reinterpret_cast<const char*>( base + names[n] );
				}
			}
		}

		if ( nearest ) out.Add( "%s!%s+0x%lx", name, nearest, (unsigned long)( rva - nearestRva ) );
		else out.Add( "%s+0x%lx", name, (unsigned long)rva );
	}

	// As the OS unwinds: the runtime registers its jitted code's unwind data
	USHORT Unwind( const CONTEXT* from, void** frames, USHORT capacity )
	{
		CONTEXT context = *from;
		USHORT count = 0;
		while ( count < capacity && context.Rip != 0 )
		{
			frames[count++] = (void*)context.Rip;
			DWORD64 imageBase = 0;
			PRUNTIME_FUNCTION function = RtlLookupFunctionEntry( context.Rip, &imageBase, nullptr );
			if ( function == nullptr )
			{
				// A leaf function: its return address is on top of the stack
				context.Rip = *reinterpret_cast<DWORD64*>( context.Rsp );
				context.Rsp += 8;
			}
			else
			{
				PVOID handlerData = nullptr;
				DWORD64 establisher = 0;
				RtlVirtualUnwind( UNW_FLAG_NHANDLER, imageBase, context.Rip, function, &context, &handlerData, &establisher, nullptr );
			}
		}
		return count;
	}

	void AddFrames( Text& out, void* const* frames, USHORT count, const char* indent )
	{
		for ( USHORT i = 0; i < count; i++ )
		{
			out.Add( "%s", indent );
			AddFrame( out, frames[i] );
			out.Add( "\n" );
		}
	}

	void AddThread( Text& out )
	{
		DWORD thread = GetCurrentThreadId();
		out.Add( "thread %lu%s", (unsigned long)thread, thread == g_mainThread ? " (the thread that loaded the glue)" : "" );
		PWSTR description = nullptr;
		if ( SUCCEEDED( GetThreadDescription( GetCurrentThread(), &description ) ) && description )
		{
			char name[256];
			if ( description[0] && WideCharToMultiByte( CP_UTF8, 0, description, -1, name, sizeof( name ), nullptr, nullptr ) ) out.Add( " \"%s\"", name );
			LocalFree( description );
		}
	}

	void Remember( const EXCEPTION_POINTERS* info )
	{
		Remembered& entry = g_remembered[g_rememberedNext.fetch_add( 1 ) % RememberedCount];
		entry.code = info->ExceptionRecord->ExceptionCode;
		entry.thread = GetCurrentThreadId();
		entry.tick = GetTickCount64();
		entry.count = Unwind( info->ContextRecord, entry.frames, 8 );
	}

	void AddRemembered( Text& out )
	{
		unsigned next = g_rememberedNext.load();
		unsigned first = next > RememberedCount ? next - RememberedCount : 0;
		if ( first == next ) return;
		ULONGLONG now = GetTickCount64();
		out.Add( "exceptions raised before it in the process (oldest first, most were caught):\n" );
		for ( unsigned i = first; i < next; i++ )
		{
			const Remembered& entry = g_remembered[i % RememberedCount];
			out.Add( "  0x%08lX %s, thread %lu, %llu ms before:\n", (unsigned long)entry.code, Describe( entry.code ), (unsigned long)entry.thread, now - entry.tick );
			AddFrames( out, entry.frames, entry.count, "    " );
		}
	}

	void Append( const char* data, size_t length )
	{
		if ( !g_path[0] ) return;
		HANDLE file = CreateFileW( g_path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr );
		if ( file == INVALID_HANDLE_VALUE ) return;
		DWORD written = 0;
		WriteFile( file, data, (DWORD)length, &written, nullptr );
		CloseHandle( file );
	}

	// Writes a record: to the file first, which needs nothing but the OS, then the managed stack, then the host's log
	void Record( const char* what, const EXCEPTION_POINTERS* info, const char* detail, bool managedCanRun )
	{
		if ( t_recording || g_records.fetch_add( 1 ) >= MaxRecords ) return;
		t_recording = true;

		static Text out;
		static SRWLOCK lock = SRWLOCK_INIT;
		AcquireSRWLockExclusive( &lock );
		out.length = 0;

		SYSTEMTIME now;
		GetLocalTime( &now );
		out.Add( "%04d/%02d/%02d %02d:%02d:%02d.%03d\t[NativeFault] %s, process %lu, ", now.wYear, now.wMonth, now.wDay, now.wHour, now.wMinute, now.wSecond, now.wMilliseconds, what, (unsigned long)GetCurrentProcessId() );
		AddThread( out );
		out.Add( "\n" );
		if ( detail && detail[0] ) out.Add( "%s\n", detail );

		void* frames[48];
		USHORT count = 0;
		if ( info )
		{
			const EXCEPTION_RECORD* record = info->ExceptionRecord;
			out.Add( "exception 0x%08lX (%s) at ", (unsigned long)record->ExceptionCode, Describe( record->ExceptionCode ) );
			AddFrame( out, record->ExceptionAddress );
			if ( ( record->ExceptionCode == EXCEPTION_ACCESS_VIOLATION || record->ExceptionCode == EXCEPTION_IN_PAGE_ERROR ) && record->NumberParameters >= 2 )
			{
				ULONG_PTR kind = record->ExceptionInformation[0];
				out.Add( ", %s 0x%p", kind == 0 ? "reading" : kind == 1 ? "writing" : "executing", (void*)record->ExceptionInformation[1] );
			}
			out.Add( "\n" );
			// A stack overflow leaves no room to unwind in
			if ( record->ExceptionCode != EXCEPTION_STACK_OVERFLOW ) count = Unwind( info->ContextRecord, frames, 48 );
		}
		else
		{
			CONTEXT context;
			RtlCaptureContext( &context );
			count = Unwind( &context, frames, 48 );
		}

		if ( count )
		{
			out.Add( "native stack:\n" );
			AddFrames( out, frames, count, "  " );
		}
		AddRemembered( out );
		Append( out.data, out.length );

		if ( managedCanRun && g_managedStack )
		{
			static char16_t managed[8 * 1024];
			int length = g_managedStack( managed, (int)( sizeof( managed ) / sizeof( managed[0] ) ) );
			if ( length > 0 )
			{
				size_t start = out.length;
				out.Add( "managed stack:\n" );
				int bytes = WideCharToMultiByte( CP_UTF8, 0, (const wchar_t*)managed, length, out.data + out.length, (int)( sizeof( out.data ) - out.length - 2 ), nullptr, nullptr );
				out.length += bytes > 0 ? (size_t)bytes : 0;
				out.Add( "\n" );
				Append( out.data + start, out.length - start );
			}
		}
		Append( "\n", 1 );

		if ( managedCanRun && g_log )
		{
			out.data[out.length] = 0;
			g_log( out.data );
		}

		if ( info ) g_lastRecorded = info->ExceptionRecord;
		ReleaseSRWLockExclusive( &lock );
		t_recording = false;
	}

	bool ManagedCanRun( DWORD code ) { return code != EXCEPTION_STACK_OVERFLOW && code != 0xC0000374; }

	LONG CALLBACK OnException( EXCEPTION_POINTERS* info )
	{
		DWORD code = info->ExceptionRecord->ExceptionCode;
		if ( t_recording || Ignored( code ) ) return EXCEPTION_CONTINUE_SEARCH;

		if ( Fatal( code ) && !IsManagedCode( info->ExceptionRecord->ExceptionAddress ) )
			Record( "a fault in native code (recorded as raised: the process may yet handle it)", info, nullptr, ManagedCanRun( code ) );
		else
			Remember( info );
		return EXCEPTION_CONTINUE_SEARCH;
	}

	LONG WINAPI OnUnhandled( EXCEPTION_POINTERS* info )
	{
		if ( g_lastRecorded.load() == info->ExceptionRecord )
		{
			char line[160];
			int n = snprintf( line, sizeof( line ), "[NativeFault] exception 0x%08lX went unhandled: the process ends\n\n", (unsigned long)info->ExceptionRecord->ExceptionCode );
			Append( line, (size_t)n );
		}
		else
		{
			Record( "an unhandled exception: the process ends", info, nullptr, ManagedCanRun( info->ExceptionRecord->ExceptionCode ) );
		}
		return g_previousFilter ? g_previousFilter( info ) : EXCEPTION_CONTINUE_SEARCH;
	}

	[[noreturn]] void OnTerminate()
	{
		char detail[1024] = "no exception in flight";
		if ( std::exception_ptr current = std::current_exception() )
		{
			try { std::rethrow_exception( current ); }
			catch ( const std::exception& e ) { snprintf( detail, sizeof( detail ), "uncaught %s: %s", typeid( e ).name(), e.what() ); }
			catch ( ... ) { snprintf( detail, sizeof( detail ), "uncaught exception of a type not derived from std::exception" ); }
		}
		Record( "std::terminate: the process ends", nullptr, detail, true );
		if ( g_previousTerminate ) g_previousTerminate();
		abort();
	}

	void __cdecl OnAbort( int signal )
	{
		Record( "abort(): the process ends", nullptr, nullptr, true );
		::signal( SIGABRT, g_previousAbort == SIG_ERR ? SIG_DFL : g_previousAbort );
		raise( signal );
	}
}

DLL_EXPORT void CC frtbox_qtglue_record_faults( const char16_t* path, FaultLogCallback log, ManagedStackCallback managedStack )
{
	g_path[0] = 0;
	if ( path ) wcsncpy_s( g_path, (const wchar_t*)path, _TRUNCATE );
	g_log = log;
	g_managedStack = managedStack;
	if ( g_handler ) return;

	g_handler = AddVectoredExceptionHandler( 1, OnException );
	g_previousFilter = SetUnhandledExceptionFilter( OnUnhandled );
	g_previousTerminate = std::set_terminate( OnTerminate );
	g_previousAbort = signal( SIGABRT, OnAbort );
}

// An access violation where the editor's own fatal faults have happened; a C++ exception thrown there isn't fatal: it
// reaches the engine loop as an SEHException.
DLL_EXPORT void CC frtbox_qtglue_test_fault()
{
	QTimer::singleShot( 0, qApp, []() { *reinterpret_cast<volatile int*>( (uintptr_t)0x10 ) = 1; } );
}
