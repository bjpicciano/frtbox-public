#include "qtglue/classes.h"

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <windowsx.h>
#include <dwmapi.h>

#include <psapi.h>

#include <QtGui/qpa/qwindowsysteminterface.h>

#include <algorithm>
#include <atomic>
#include <cstdlib>
#include <string>

namespace
{
	UINT g_previousErrorMode = 0;
	bool g_dialogsSuppressed = false;

	// Nothing may wait for a click on a desktop someone else is using. Read through the Win32 environment, where a .NET
	// host's Environment.SetEnvironmentVariable lands.
	struct SuppressDialogsAtLoad
	{
		SuppressDialogsAtLoad()
		{
			wchar_t value[8] = {};
			DWORD len = GetEnvironmentVariableW( L"FRTBOX_QTGLUE_ALLOW_DIALOGS", value, 8 );
			if ( !( len == 1 && value[0] == L'1' ) )
				frtbox::platform::SuppressErrorDialogs();
		}
	} g_suppressDialogsAtLoad;

	bool IsOurProcess( HWND hwnd )
	{
		DWORD pid = 0;
		GetWindowThreadProcessId( hwnd, &pid );
		return hwnd && pid == GetCurrentProcessId();
	}

	// Width of the sizing frame Windows keeps around a maximized WS_THICKFRAME window, off-screen.
	int MaximizedOverhang( HWND hwnd, bool horizontal )
	{
		UINT dpi = GetDpiForWindow( hwnd );
		return GetSystemMetricsForDpi( horizontal ? SM_CXFRAME : SM_CYFRAME, dpi ) + GetSystemMetricsForDpi( SM_CXPADDEDBORDER, dpi );
	}
}

// The quiet desktop: the OS never activates, focuses or shows on a monitor a window of ours, and its cursor and keyboard
// are never moved or read. Our modules' window-manager imports are answered in-process by an emulation that sends the
// messages Windows would without changing the OS's state.
namespace
{
	bool g_quiet = false;
	DWORD g_quietThread = 0;
	HHOOK g_cbtHook = nullptr, g_messageHook = nullptr;

	// Read from any thread, changed on Qt's
	std::atomic<HWND> g_active{ nullptr }, g_focus{ nullptr };
	std::atomic<LONG> g_cursorX{ -32000 }, g_cursorY{ -32000 };
	std::atomic<bool> g_keys[256];
	bool g_appActive = false;
	std::atomic<int> g_refusedActivations{ 0 }, g_parked{ 0 };

	template<class F> F Real( const char* name )
	{
		static HMODULE user32 = GetModuleHandleW( L"user32.dll" );
		return reinterpret_cast<F>( GetProcAddress( user32, name ) );
	}

	const auto RealShowWindow = Real<decltype( &ShowWindow )>( "ShowWindow" );
	const auto RealSetWindowPos = Real<decltype( &SetWindowPos )>( "SetWindowPos" );
	const auto RealSetWindowPlacement = Real<decltype( &SetWindowPlacement )>( "SetWindowPlacement" );
	const auto RealGetCursorPos = Real<decltype( &GetCursorPos )>( "GetCursorPos" );

	bool OnQtThread() { return GetCurrentThreadId() == g_quietThread; }

	bool IsOurs( HWND hwnd )
	{
		DWORD pid = 0;
		return hwnd && IsWindow( hwnd ) && GetWindowThreadProcessId( hwnd, &pid ) && pid == GetCurrentProcessId();
	}

	bool IsOurTopLevel( HWND hwnd )
	{
		return IsOurs( hwnd ) && !( GetWindowLongPtrW( hwnd, GWL_STYLE ) & WS_CHILD ) && GetAncestor( hwnd, GA_PARENT ) == GetDesktopWindow();
	}

	HWND RootOf( HWND hwnd ) { return hwnd ? GetAncestor( hwnd, GA_ROOT ) : nullptr; }

	void LogQuiet( const QString& line ) { qInfo().noquote() << QStringLiteral( "[automation] quiet desktop: " ) + line; }

	QString Describe( HWND hwnd )
	{
		wchar_t title[128] = {}, cls[128] = {};
		GetWindowTextW( hwnd, title, 128 );
		GetClassNameW( hwnd, cls, 128 );
		return QStringLiteral( "0x%1 '%2' (%3)" ).arg( (quintptr)hwnd, 0, 16 ).arg( QString::fromWCharArray( title ), QString::fromWCharArray( cls ) );
	}

	bool Park( int& x, int& y, int width, int height )
	{
		int vx = GetSystemMetrics( SM_XVIRTUALSCREEN ), vy = GetSystemMetrics( SM_YVIRTUALSCREEN );
		int vw = GetSystemMetrics( SM_CXVIRTUALSCREEN ), vh = GetSystemMetrics( SM_CYVIRTUALSCREEN );
		bool onScreen = x + width > vx && x < vx + vw && y + height > vy && y < vy + vh;
		if ( !onScreen ) return false;
		x = std::max( -30000, vx - width - 1000 );
		y = std::max( -30000, vy - height - 1000 );
		g_parked++;
		return true;
	}

	bool TakesActivation( HWND hwnd )
	{
		for ( QWindow* w : QGuiApplication::allWindows() )
		{
			if ( !w->handle() || (HWND)w->winId() != hwnd ) continue;
			auto type = w->type();
			return type != Qt::Popup && type != Qt::ToolTip && type != Qt::SplashScreen && !( w->flags() & Qt::WindowDoesNotAcceptFocus );
		}
		return false;
	}

	void EmulateFocus( HWND hwnd )
	{
		HWND old = g_focus.exchange( hwnd );
		if ( old == hwnd ) return;
		if ( old && IsWindow( old ) ) SendMessageW( old, WM_KILLFOCUS, (WPARAM)hwnd, 0 );
		if ( hwnd && IsWindow( hwnd ) && g_focus == hwnd ) SendMessageW( hwnd, WM_SETFOCUS, (WPARAM)old, 0 );
	}

	// As Windows does on activating a top-level window
	void EmulateActivate( HWND top )
	{
		if ( !OnQtThread() ) return;
		HWND old = g_active.exchange( top );
		if ( old == top ) return;
		if ( old && IsWindow( old ) ) SendMessageW( old, WM_NCACTIVATE, FALSE, 0 );
		if ( top )
		{
			if ( !g_appActive )
			{
				g_appActive = true;
				QWindowSystemInterface::handleApplicationStateChanged( Qt::ApplicationActive );
			}
			SendMessageW( top, WM_NCACTIVATE, TRUE, 0 );
		}
		EmulateFocus( top );
	}

	// Its owner takes over, or another visible window of ours, as Windows picks one
	void ActivateNext( HWND leaving )
	{
		if ( g_active != leaving ) return;
		HWND owner = GetWindow( leaving, GW_OWNER );
		if ( owner && IsWindowVisible( owner ) && IsOurTopLevel( owner ) && TakesActivation( owner ) )
		{
			EmulateActivate( owner );
			return;
		}

		for ( QWindow* w : QGuiApplication::topLevelWindows() )
		{
			HWND hwnd = w->handle() ? (HWND)w->winId() : nullptr;
			if ( hwnd && hwnd != leaving && IsWindowVisible( hwnd ) && TakesActivation( hwnd ) )
			{
				EmulateActivate( hwnd );
				return;
			}
		}

		EmulateActivate( nullptr );
	}

	BOOL WINAPI QuietSetForegroundWindow( HWND hwnd )
	{
		HWND top = RootOf( hwnd );
		if ( !IsOurTopLevel( top ) ) return FALSE;
		EmulateActivate( top );
		return TRUE;
	}

	HWND WINAPI QuietSetActiveWindow( HWND hwnd )
	{
		HWND previous = g_active;
		HWND top = RootOf( hwnd );
		if ( hwnd == nullptr || IsOurTopLevel( top ) ) EmulateActivate( top );
		return previous;
	}

	HWND WINAPI QuietSetFocus( HWND hwnd )
	{
		HWND previous = g_focus;
		if ( hwnd == nullptr )
		{
			if ( OnQtThread() ) EmulateFocus( nullptr );
			return previous;
		}

		if ( !IsOurs( hwnd ) || !OnQtThread() ) return nullptr;
		HWND top = RootOf( hwnd );
		if ( g_active != top ) EmulateActivate( top );
		EmulateFocus( hwnd );
		return previous;
	}

	BOOL WINAPI QuietBringWindowToTop( HWND hwnd )
	{
		BOOL done = RealSetWindowPos( hwnd, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE );
		if ( IsOurTopLevel( hwnd ) && IsWindowVisible( hwnd ) && TakesActivation( hwnd ) ) EmulateActivate( hwnd );
		return done;
	}

	void WINAPI QuietSwitchToThisWindow( HWND hwnd, BOOL ) { QuietSetForegroundWindow( hwnd ); }

	HWND WINAPI QuietGetForegroundWindow()
	{
		HWND hwnd = g_active;
		return hwnd && IsWindow( hwnd ) ? hwnd : nullptr;
	}

	HWND WINAPI QuietGetActiveWindow() { return QuietGetForegroundWindow(); }

	HWND WINAPI QuietGetFocus()
	{
		HWND hwnd = g_focus;
		return hwnd && IsWindow( hwnd ) ? hwnd : nullptr;
	}

	// Never maximize either: a maximized window would cover a monitor's area
	int QuietShowCommand( int command, bool& activates )
	{
		activates = false;
		switch ( command )
		{
			case SW_SHOWNORMAL:
			case SW_SHOWMAXIMIZED:
			case SW_RESTORE:
			case SW_SHOWDEFAULT:
				activates = true;
				return SW_SHOWNOACTIVATE;
			case SW_SHOW:
				activates = true;
				return SW_SHOWNA;
			case SW_SHOWMINIMIZED:
			case SW_MINIMIZE:
			case SW_FORCEMINIMIZE:
				return SW_SHOWMINNOACTIVE;
			default:
				return command;
		}
	}

	BOOL WINAPI QuietShowWindow( HWND hwnd, int command )
	{
		if ( !IsOurTopLevel( hwnd ) ) return RealShowWindow( hwnd, command );

		// Parked before it is shown, whatever moved it while it was hidden
		RECT r;
		if ( command != SW_HIDE && GetWindowRect( hwnd, &r ) )
		{
			int x = r.left, y = r.top;
			if ( Park( x, y, r.right - r.left, r.bottom - r.top ) ) RealSetWindowPos( hwnd, nullptr, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE );
		}

		bool activates = false;
		BOOL wasVisible = RealShowWindow( hwnd, QuietShowCommand( command, activates ) );
		if ( activates && OnQtThread() && TakesActivation( hwnd ) ) EmulateActivate( hwnd );
		else if ( ( command == SW_HIDE || !IsWindowVisible( hwnd ) || IsIconic( hwnd ) ) && OnQtThread() ) ActivateNext( hwnd );
		return wasVisible;
	}

	BOOL WINAPI QuietShowWindowAsync( HWND hwnd, int command ) { return QuietShowWindow( hwnd, command ); }

	BOOL WINAPI QuietSetWindowPos( HWND hwnd, HWND after, int x, int y, int cx, int cy, UINT flags )
	{
		if ( !IsOurTopLevel( hwnd ) ) return RealSetWindowPos( hwnd, after, x, y, cx, cy, flags );

		// Parked here as well as when Windows asks (WM_WINDOWPOSCHANGING), so no caller's position reaches a monitor
		RECT r;
		if ( GetWindowRect( hwnd, &r ) )
		{
			int px = ( flags & SWP_NOMOVE ) ? r.left : x, py = ( flags & SWP_NOMOVE ) ? r.top : y;
			int pw = ( flags & SWP_NOSIZE ) ? r.right - r.left : cx, ph = ( flags & SWP_NOSIZE ) ? r.bottom - r.top : cy;
			if ( Park( px, py, pw, ph ) )
			{
				x = px;
				y = py;
				flags &= ~SWP_NOMOVE;
			}
		}

		BOOL done = RealSetWindowPos( hwnd, after, x, y, cx, cy, flags | SWP_NOACTIVATE );
		if ( !( flags & SWP_NOACTIVATE ) && OnQtThread() && IsWindowVisible( hwnd ) && TakesActivation( hwnd ) ) EmulateActivate( hwnd );
		if ( ( flags & SWP_HIDEWINDOW ) && OnQtThread() ) ActivateNext( hwnd );
		return done;
	}

	BOOL WINAPI QuietSetWindowPlacement( HWND hwnd, const WINDOWPLACEMENT* placement )
	{
		if ( !IsOurTopLevel( hwnd ) || placement == nullptr ) return RealSetWindowPlacement( hwnd, placement );

		WINDOWPLACEMENT quiet = *placement;
		bool activates = false;
		quiet.showCmd = (UINT)QuietShowCommand( (int)placement->showCmd, activates );
		RECT& r = quiet.rcNormalPosition;
		int x = r.left, y = r.top;
		if ( Park( x, y, r.right - r.left, r.bottom - r.top ) ) OffsetRect( &r, x - r.left, y - r.top );
		BOOL done = RealSetWindowPlacement( hwnd, &quiet );
		if ( activates && OnQtThread() && IsWindowVisible( hwnd ) && TakesActivation( hwnd ) ) EmulateActivate( hwnd );
		return done;
	}

	BOOL WINAPI QuietGetCursorPos( LPPOINT point )
	{
		if ( point == nullptr ) return FALSE;
		point->x = g_cursorX;
		point->y = g_cursorY;
		return TRUE;
	}

	BOOL WINAPI QuietSetCursorPos( int x, int y )
	{
		g_cursorX = x;
		g_cursorY = y;
		return TRUE;
	}

	BOOL WINAPI QuietClipCursor( const RECT* ) { return TRUE; }

	SHORT WINAPI QuietGetAsyncKeyState( int key ) { return key >= 0 && key < 256 && g_keys[key] ? (SHORT)0x8000 : 0; }

	BOOL WINAPI QuietFlashWindow( HWND, BOOL ) { return FALSE; }
	BOOL WINAPI QuietFlashWindowEx( PFLASHWINFO ) { return FALSE; }

	struct Replacement
	{
		const char* name;
		void* with;
	};

	const Replacement g_replacements[] = {
		{ "SetForegroundWindow", (void*)&QuietSetForegroundWindow },
		{ "SetActiveWindow", (void*)&QuietSetActiveWindow },
		{ "SetFocus", (void*)&QuietSetFocus },
		{ "BringWindowToTop", (void*)&QuietBringWindowToTop },
		{ "SwitchToThisWindow", (void*)&QuietSwitchToThisWindow },
		{ "GetForegroundWindow", (void*)&QuietGetForegroundWindow },
		{ "GetActiveWindow", (void*)&QuietGetActiveWindow },
		{ "GetFocus", (void*)&QuietGetFocus },
		{ "ShowWindow", (void*)&QuietShowWindow },
		{ "ShowWindowAsync", (void*)&QuietShowWindowAsync },
		{ "SetWindowPos", (void*)&QuietSetWindowPos },
		{ "SetWindowPlacement", (void*)&QuietSetWindowPlacement },
		{ "GetCursorPos", (void*)&QuietGetCursorPos },
		{ "GetPhysicalCursorPos", (void*)&QuietGetCursorPos },
		{ "SetCursorPos", (void*)&QuietSetCursorPos },
		{ "SetPhysicalCursorPos", (void*)&QuietSetCursorPos },
		{ "ClipCursor", (void*)&QuietClipCursor },
		{ "GetAsyncKeyState", (void*)&QuietGetAsyncKeyState },
		{ "FlashWindow", (void*)&QuietFlashWindow },
		{ "FlashWindowEx", (void*)&QuietFlashWindowEx },
	};

	int PatchImports( HMODULE module )
	{
		auto* base = reinterpret_cast<BYTE*>( module );
		auto* dos = reinterpret_cast<IMAGE_DOS_HEADER*>( base );
		if ( dos->e_magic != IMAGE_DOS_SIGNATURE ) return 0;
		auto* nt = reinterpret_cast<IMAGE_NT_HEADERS64*>( base + dos->e_lfanew );
		// Native 64-bit images only: a .NET assembly mapped as an image has a PE32 header or a managed one
		if ( nt->Signature != IMAGE_NT_SIGNATURE || nt->OptionalHeader.Magic != IMAGE_NT_OPTIONAL_HDR64_MAGIC ) return 0;
		if ( nt->OptionalHeader.NumberOfRvaAndSizes <= IMAGE_DIRECTORY_ENTRY_COM_DESCRIPTOR || nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_COM_DESCRIPTOR].VirtualAddress != 0 ) return 0;
		const auto& directory = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
		DWORD size = nt->OptionalHeader.SizeOfImage;
		if ( directory.VirtualAddress == 0 || directory.VirtualAddress >= size ) return 0;

		static HMODULE user32 = GetModuleHandleW( L"user32.dll" );
		int patched = 0;
		for ( auto* import = reinterpret_cast<IMAGE_IMPORT_DESCRIPTOR*>( base + directory.VirtualAddress ); import->Name; import++ )
		{
			if ( import->FirstThunk == 0 || import->FirstThunk >= size ) continue;
			for ( auto* thunk = reinterpret_cast<IMAGE_THUNK_DATA64*>( base + import->FirstThunk ); thunk->u1.Function; thunk++ )
			{
				for ( const auto& r : g_replacements )
				{
					auto real = reinterpret_cast<ULONG_PTR>( GetProcAddress( user32, r.name ) );
					if ( real == 0 || thunk->u1.Function != real ) continue;
					DWORD protection = 0;
					if ( !VirtualProtect( &thunk->u1.Function, sizeof( thunk->u1.Function ), PAGE_READWRITE, &protection ) ) continue;
					thunk->u1.Function = reinterpret_cast<ULONG_PTR>( r.with );
					VirtualProtect( &thunk->u1.Function, sizeof( thunk->u1.Function ), protection, &protection );
					patched++;
				}
			}
		}
		return patched;
	}

	// Each module is held loaded while its imports are read, since another thread may be unloading it. Never patched from a
	// window hook: a scan inside CreateWindowEx races the render thread's module loads.
	QSet<HMODULE> g_patchedModules;

	void PatchOurModules()
	{
		HMODULE self = nullptr;
		GetModuleHandleExW( GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, (LPCWSTR)&PatchOurModules, &self );
		wchar_t windows[MAX_PATH] = {};
		GetWindowsDirectoryW( windows, MAX_PATH );
		QString system = QString::fromWCharArray( windows ).toLower() + QLatin1Char( '\\' );

		HMODULE modules[1024];
		DWORD needed = 0;
		if ( !K32EnumProcessModules( GetCurrentProcess(), modules, sizeof( modules ), &needed ) ) return;
		QStringList names;
		int total = 0;
		for ( DWORD i = 0; i < std::min<DWORD>( needed / sizeof( HMODULE ), 1024 ); i++ )
		{
			if ( modules[i] == self || g_patchedModules.contains( modules[i] ) ) continue;
			g_patchedModules.insert( modules[i] );
			HMODULE held = nullptr;
			if ( !GetModuleHandleExW( GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS, (LPCWSTR)modules[i], &held ) || held != modules[i] )
			{
				if ( held ) FreeLibrary( held );
				continue;
			}
			wchar_t path[MAX_PATH * 4];
			DWORD len = GetModuleFileNameW( held, path, (DWORD)( sizeof( path ) / sizeof( path[0] ) ) );
			QString file = QString::fromWCharArray( path, (qsizetype)len ).toLower();
			int n = file.startsWith( system ) ? 0 : PatchImports( held );
			FreeLibrary( held );
			if ( n > 0 ) names.append( QStringLiteral( "%1 (%2)" ).arg( QFileInfo( file ).fileName() ).arg( n ) );
			total += n;
		}
		if ( total > 0 ) LogQuiet( QStringLiteral( "%1 window-manager imports emulated in %2" ).arg( total ).arg( names.join( QStringLiteral( ", " ) ) ) );
	}

	QString Callers()
	{
		void* frames[48];
		USHORT count = RtlCaptureStackBackTrace( 1, 48, frames, nullptr );
		QStringList modules;
		for ( USHORT i = 0; i < count && modules.size() < 8; i++ )
		{
			HMODULE module = nullptr;
			if ( !GetModuleHandleExW( GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, (LPCWSTR)frames[i], &module ) ) continue;
			wchar_t path[MAX_PATH];
			DWORD len = GetModuleFileNameW( module, path, MAX_PATH );
			QString name = QFileInfo( QString::fromWCharArray( path, (qsizetype)len ) ).fileName();
			if ( modules.isEmpty() || modules.last() != name ) modules.append( name );
		}
		return modules.join( QStringLiteral( " < " ) );
	}

	LRESULT CALLBACK QuietCbt( int code, WPARAM wParam, LPARAM lParam )
	{
		if ( code == HCBT_CREATEWND )
		{
			HWND hwnd = (HWND)wParam;
			auto* create = reinterpret_cast<CBT_CREATEWNDW*>( lParam )->lpcs;
			if ( !( create->style & WS_CHILD ) && create->hwndParent != HWND_MESSAGE )
			{
				SetWindowLongPtrW( hwnd, GWL_EXSTYLE, ( GetWindowLongPtrW( hwnd, GWL_EXSTYLE ) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE ) & ~WS_EX_APPWINDOW );
				int x = create->x == CW_USEDEFAULT ? 0 : create->x, y = create->y == CW_USEDEFAULT ? 0 : create->y;
				int cx = create->cx == CW_USEDEFAULT ? 640 : create->cx, cy = create->cy == CW_USEDEFAULT ? 480 : create->cy;
				if ( Park( x, y, cx, cy ) || create->x == CW_USEDEFAULT )
				{
					create->x = x;
					create->y = y;
				}
			}
		}
		else if ( ( code == HCBT_ACTIVATE || code == HCBT_SETFOCUS ) && wParam && IsOurs( (HWND)wParam ) )
		{
			g_refusedActivations++;
			LogQuiet( QStringLiteral( "refused OS %1 of %2, asked by %3" ).arg( code == HCBT_ACTIVATE ? QStringLiteral( "activation" ) : QStringLiteral( "focus" ), Describe( (HWND)wParam ), Callers() ) );
			return 1;
		}
		else if ( code == HCBT_MINMAX && IsOurTopLevel( (HWND)wParam ) )
		{
			int command = LOWORD( lParam );
			if ( command != SW_HIDE && command != SW_SHOWNOACTIVATE && command != SW_SHOWNA && command != SW_SHOWMINNOACTIVE && command != SW_RESTORE && command != SW_SHOWNORMAL )
			{
				LogQuiet( QStringLiteral( "refused show command %1 for %2" ).arg( command ).arg( Describe( (HWND)wParam ) ) );
				return 1;
			}
		}
		return CallNextHookEx( g_cbtHook, code, wParam, lParam );
	}

	LRESULT CALLBACK QuietMessages( int code, WPARAM wParam, LPARAM lParam )
	{
		if ( code == HC_ACTION && wParam == PM_REMOVE )
		{
			const MSG* msg = reinterpret_cast<const MSG*>( lParam );
			if ( msg->hwnd && IsOurs( msg->hwnd ) )
			{
				if ( ( msg->message >= WM_MOUSEFIRST && msg->message <= WM_MOUSELAST ) || ( msg->message >= WM_NCMOUSEMOVE && msg->message <= WM_NCXBUTTONDBLCLK ) )
				{
					POINT p = { GET_X_LPARAM( msg->lParam ), GET_Y_LPARAM( msg->lParam ) };
					bool screen = msg->message == WM_MOUSEWHEEL || msg->message == WM_MOUSEHWHEEL || ( msg->message >= WM_NCMOUSEMOVE && msg->message <= WM_NCXBUTTONDBLCLK );
					if ( !screen ) ClientToScreen( msg->hwnd, &p );
					g_cursorX = p.x;
					g_cursorY = p.y;

					switch ( msg->message )
					{
						case WM_LBUTTONDOWN: case WM_LBUTTONDBLCLK: g_keys[VK_LBUTTON] = true; break;
						case WM_LBUTTONUP: g_keys[VK_LBUTTON] = false; break;
						case WM_RBUTTONDOWN: case WM_RBUTTONDBLCLK: g_keys[VK_RBUTTON] = true; break;
						case WM_RBUTTONUP: g_keys[VK_RBUTTON] = false; break;
						case WM_MBUTTONDOWN: case WM_MBUTTONDBLCLK: g_keys[VK_MBUTTON] = true; break;
						case WM_MBUTTONUP: g_keys[VK_MBUTTON] = false; break;
						default: break;
					}
				}
				else if ( msg->message == WM_KEYDOWN || msg->message == WM_SYSKEYDOWN || msg->message == WM_KEYUP || msg->message == WM_SYSKEYUP )
				{
					if ( msg->wParam < 256 ) g_keys[msg->wParam] = msg->message == WM_KEYDOWN || msg->message == WM_SYSKEYDOWN;
				}
			}
		}
		return CallNextHookEx( g_messageHook, code, wParam, lParam );
	}

	class QuietWindowFilter : public QAbstractNativeEventFilter
	{
	public:
		bool nativeEventFilter( const QByteArray& eventType, void* message, qintptr* result ) override
		{
			if ( eventType != "windows_generic_MSG" ) return false;
			MSG* msg = static_cast<MSG*>( message );
			switch ( msg->message )
			{
				case WM_WINDOWPOSCHANGING:
				{
					if ( !IsOurTopLevel( msg->hwnd ) ) return false;
					auto* pos = reinterpret_cast<WINDOWPOS*>( msg->lParam );
					pos->flags |= SWP_NOACTIVATE;
					RECT current;
					GetWindowRect( msg->hwnd, &current );
					int x = ( pos->flags & SWP_NOMOVE ) ? current.left : pos->x, y = ( pos->flags & SWP_NOMOVE ) ? current.top : pos->y;
					int cx = ( pos->flags & SWP_NOSIZE ) ? current.right - current.left : pos->cx, cy = ( pos->flags & SWP_NOSIZE ) ? current.bottom - current.top : pos->cy;
					if ( Park( x, y, cx, cy ) )
					{
						pos->x = x;
						pos->y = y;
						pos->flags &= ~SWP_NOMOVE;
					}
					return false;
				}
				case WM_STYLECHANGING:
				{
					if ( msg->wParam != (WPARAM)GWL_EXSTYLE || !IsOurTopLevel( msg->hwnd ) ) return false;
					auto* style = reinterpret_cast<STYLESTRUCT*>( msg->lParam );
					style->styleNew = ( style->styleNew | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE ) & ~WS_EX_APPWINDOW;
					return false;
				}
				case WM_MOUSEACTIVATE:
					if ( !IsOurs( msg->hwnd ) ) return false;
					*result = MA_NOACTIVATE;
					return true;
				case WM_DESTROY:
					if ( g_focus == msg->hwnd ) g_focus = nullptr;
					if ( g_active == msg->hwnd ) QMetaObject::invokeMethod( qApp, [hwnd = msg->hwnd] { ActivateNext( hwnd ); }, Qt::QueuedConnection );
					return false;
				default:
					return false;
			}
		}
	};
}


namespace frtbox::platform
{
	bool IsForegroundWindow( QWidget* window )
	{
		// Qt can keep activation while a background request moves widget focus, so ask the OS.
		// On the quiet desktop, the foreground is the emulated one
		HWND hwnd = GetAncestor( (HWND)window->winId(), GA_ROOT );
		HWND foreground = g_quiet ? QuietGetForegroundWindow() : GetForegroundWindow();
		return hwnd && hwnd == foreground && IsWindowVisible( hwnd ) && !IsIconic( hwnd );
	}

	bool InputQueued()
	{
		// A button going down or up, the mouse's or one another program posted. Not the pointer moving, the wheel or a held key repeating: those would end every wait and lift the cap. Without PM_QS_SENDMESSAGE no window procedure runs from here.
		MSG message;
		const UINT peek = PM_NOREMOVE | PM_NOYIELD | PM_QS_INPUT | PM_QS_POSTMESSAGE;
		return PeekMessageW( &message, nullptr, WM_LBUTTONDOWN, WM_MBUTTONDBLCLK, peek ) || PeekMessageW( &message, nullptr, WM_XBUTTONDOWN, WM_XBUTTONDBLCLK, peek );
	}

	bool IsVirtualKeyDown( int virtualKey, bool& known )
	{
		// The OS sees keys in a renderer's native child window that Qt never hears from; only while we're in the foreground.
		known = virtualKey != 0 && QGuiApplication::platformName() == QLatin1String( "windows" ) && IsOurProcess( GetForegroundWindow() );
		return known && ( GetAsyncKeyState( virtualKey ) & 0x8000 ) != 0;
	}

	QPoint NativeCursorPos()
	{
		POINT p;
		if ( !GetCursorPos( &p ) ) return QPoint();
		return QPoint( p.x, p.y );
	}

	void SetNativeCursorPos( const QPoint& pos )
	{
		SetCursorPos( pos.x(), pos.y() );
	}

	void SetDarkTitleBar( QWidget* window )
	{
		// DWMWA_USE_IMMERSIVE_DARK_MODE (20, Windows 10 20H1 and later). The frameless windows have no
		// caption, but the attribute still darkens the resize border and the window's system menus.
		BOOL dark = TRUE;
		DwmSetWindowAttribute( (HWND)window->internalWinId(), 20, &dark, sizeof( dark ) );
	}

	QString LibraryDirectory()
	{
		HMODULE module = nullptr;
		GetModuleHandleExW( GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, (LPCWSTR)&LibraryDirectory, &module );

		wchar_t path[MAX_PATH * 4];
		DWORD len = GetModuleFileNameW( module, path, (DWORD)( sizeof( path ) / sizeof( path[0] ) ) );
		return QFileInfo( QString::fromWCharArray( path, (qsizetype)len ) ).absolutePath();
	}

	void SuppressErrorDialogs()
	{
		if ( !g_dialogsSuppressed ) g_previousErrorMode = GetErrorMode();
		g_dialogsSuppressed = true;
		SetErrorMode( g_previousErrorMode | SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX | SEM_NOOPENFILEERRORBOX );
		_set_abort_behavior( 0, _WRITE_ABORT_MSG | _CALL_REPORTFAULT );
	}

	void AllowErrorDialogs()
	{
		if ( !g_dialogsSuppressed ) return;
		g_dialogsSuppressed = false;
		SetErrorMode( g_previousErrorMode );
		_set_abort_behavior( _WRITE_ABORT_MSG | _CALL_REPORTFAULT, _WRITE_ABORT_MSG | _CALL_REPORTFAULT );
	}

	void ImportQtEnvironment()
	{
		LPWCH block = GetEnvironmentStringsW();
		if ( block == nullptr ) return;

		for ( LPWCH entry = block; *entry; entry += wcslen( entry ) + 1 )
		{
			// Wide end to end: a plugin or font path outside the ANSI code page must survive.
			if ( _wcsnicmp( entry, L"QT_", 3 ) != 0 ) continue;
			std::wstring pair( entry );
			size_t eq = pair.find( L'=' );
			if ( eq != std::wstring::npos && eq > 0 ) _wputenv_s( pair.substr( 0, eq ).c_str(), pair.substr( eq + 1 ).c_str() );
		}

		FreeEnvironmentStringsW( block );
	}

	QString StackTrace()
	{
		void* frames[64];
		USHORT count = RtlCaptureStackBackTrace( 1, 64, frames, nullptr );
		QStringList lines;
		for ( USHORT i = 0; i < count; i++ )
		{
			auto address = reinterpret_cast<BYTE*>( frames[i] );
			HMODULE module = nullptr;
			if ( !GetModuleHandleExW( GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, (LPCWSTR)address, &module ) )
			{
				lines.append( QStringLiteral( "  0x%1" ).arg( (quintptr)address, 0, 16 ) );
				continue;
			}

			wchar_t path[MAX_PATH];
			DWORD len = GetModuleFileNameW( module, path, MAX_PATH );
			QString name = QFileInfo( QString::fromWCharArray( path, (qsizetype)len ) ).fileName();

			auto* base = reinterpret_cast<BYTE*>( module );
			auto* nt = reinterpret_cast<IMAGE_NT_HEADERS64*>( base + reinterpret_cast<IMAGE_DOS_HEADER*>( base )->e_lfanew );
			const auto& directory = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_EXPORT];
			const char* nearest = nullptr;
			DWORD nearestRva = 0, rva = (DWORD)( address - base );
			if ( directory.VirtualAddress && directory.Size )
			{
				auto* exports = reinterpret_cast<IMAGE_EXPORT_DIRECTORY*>( base + directory.VirtualAddress );
				auto* names = reinterpret_cast<DWORD*>( base + exports->AddressOfNames );
				auto* ordinals = reinterpret_cast<WORD*>( base + exports->AddressOfNameOrdinals );
				auto* functions = reinterpret_cast<DWORD*>( base + exports->AddressOfFunctions );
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

			lines.append( nearest ? QStringLiteral( "  %1!%2+0x%3" ).arg( name, QString::fromLatin1( nearest ) ).arg( rva - nearestRva, 0, 16 )
				: QStringLiteral( "  %1+0x%2" ).arg( name ).arg( rva, 0, 16 ) );
		}
		return lines.join( QLatin1Char( '\n' ) );
	}

	bool HasNativeFrameless()
	{
		return QGuiApplication::platformName() == QLatin1String( "windows" );
	}

	void InitFrameless( CFramelessMainWindow* window )
	{
		// internalWinId, never winId: this runs on WinIdChange, also when Qt has just destroyed the window.
		if ( !HasNativeFrameless() || !window->internalWinId() ) return;

		// Qt creates frameless windows as WS_POPUP. A sizing frame, caption and min/max boxes give edge resize, Aero snap,
		// snap layouts and the system shadow; WM_NCCALCSIZE keeps them out of the client area.
		HWND hwnd = (HWND)window->internalWinId();
		LONG_PTR style = GetWindowLongPtrW( hwnd, GWL_STYLE );
		LONG_PTR wanted = style | WS_THICKFRAME | WS_CAPTION | WS_MAXIMIZEBOX | WS_MINIMIZEBOX | WS_SYSMENU;
		if ( wanted == style ) return;

		SetWindowLongPtrW( hwnd, GWL_STYLE, wanted );
		MARGINS margins = { 0, 0, 1, 0 };
		DwmExtendFrameIntoClientArea( hwnd, &margins );
		SetWindowPos( hwnd, nullptr, 0, 0, 0, 0, SWP_FRAMECHANGED | SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE );
	}

	bool FramelessNativeEvent( CFramelessMainWindow* window, const QByteArray& eventType, void* message, qintptr* result )
	{
		if ( eventType != "windows_generic_MSG" ) return false;

		MSG* msg = static_cast<MSG*>( message );
		HWND hwnd = msg->hwnd;
		if ( hwnd != (HWND)window->internalWinId() ) return false;

		switch ( msg->message )
		{
			case WM_NCCALCSIZE:
			{
				if ( !msg->wParam ) return false;

				// The whole window is client area. A maximized window hangs its sizing frame off the screen,
				// so pull the client area in by that much.
				if ( IsZoomed( hwnd ) )
				{
					auto* params = reinterpret_cast<NCCALCSIZE_PARAMS*>( msg->lParam );
					int x = MaximizedOverhang( hwnd, true ), y = MaximizedOverhang( hwnd, false );
					params->rgrc[0].left += x;
					params->rgrc[0].right -= x;
					params->rgrc[0].top += y;
					params->rgrc[0].bottom -= y;
				}

				*result = 0;
				return true;
			}

			case WM_NCHITTEST:
			{
				// The point is in physical screen pixels; Qt's widget geometry is in logical pixels.
				POINT origin = { 0, 0 };
				ClientToScreen( hwnd, &origin );
				qreal dpr = window->devicePixelRatioF();
				QPoint p( qFloor( ( GET_X_LPARAM( msg->lParam ) - origin.x ) / dpr ), qFloor( ( GET_Y_LPARAM( msg->lParam ) - origin.y ) / dpr ) );

				Qt::Edges edges = window->EdgesAt( p );
				const bool left = edges & Qt::LeftEdge, right = edges & Qt::RightEdge, top = edges & Qt::TopEdge, bottom = edges & Qt::BottomEdge;

				if ( top && left ) *result = HTTOPLEFT;
				else if ( top && right ) *result = HTTOPRIGHT;
				else if ( bottom && left ) *result = HTBOTTOMLEFT;
				else if ( bottom && right ) *result = HTBOTTOMRIGHT;
				else if ( left ) *result = HTLEFT;
				else if ( right ) *result = HTRIGHT;
				else if ( top ) *result = HTTOP;
				else if ( bottom ) *result = HTBOTTOM;
				else
				{
					switch ( window->HitAt( p ) )
					{
						case CFramelessMainWindow::Hit::Caption: *result = HTCAPTION; break;
						// Windows 11 shows its snap layouts over a maximize button it can hit test.
						case CFramelessMainWindow::Hit::MaximizeButton: *result = HTMAXBUTTON; break;
						default: *result = HTCLIENT; break;
					}
				}
				return true;
			}

			// The maximize button is drawn by managed code; Windows mustn't draw its classic one, and the
			// click it now gets instead of Qt toggles maximized.
			case WM_NCLBUTTONDOWN:
			case WM_NCLBUTTONDBLCLK:
				if ( msg->wParam != HTMAXBUTTON ) return false;
				*result = 0;
				return true;

			case WM_NCLBUTTONUP:
				if ( msg->wParam != HTMAXBUTTON ) return false;
				if ( window->isMaximized() ) window->showNormal();
				else window->showMaximized();
				*result = 0;
				return true;

			case WM_NCACTIVATE:
				// Nothing non-client to repaint; skipping the default keeps Windows from flashing a frame.
				*result = TRUE;
				return true;

			default:
				return false;
		}
	}
}

namespace frtbox::platform
{
	bool BeginQuietDesktop()
	{
		if ( g_quiet ) return true;
		g_quiet = true;
		g_quietThread = GetCurrentThreadId();
		g_cbtHook = SetWindowsHookExW( WH_CBT, &QuietCbt, nullptr, g_quietThread );
		g_messageHook = SetWindowsHookExW( WH_GETMESSAGE, &QuietMessages, nullptr, g_quietThread );
		return g_cbtHook && g_messageHook;
	}

	void QuietDesktopReady()
	{
		if ( !g_quiet ) return;
		if ( QGuiApplication::platformName() != QLatin1String( "windows" ) )
		{
			EndQuietDesktop();
			return;
		}

		qApp->installNativeEventFilter( new QuietWindowFilter() );
		PatchOurModules();
		LogQuiet( QStringLiteral( "top-level windows are kept outside every monitor (the virtual screen is %1,%2 %3x%4), out of the taskbar and never activated by the OS" )
			.arg( GetSystemMetrics( SM_XVIRTUALSCREEN ) ).arg( GetSystemMetrics( SM_YVIRTUALSCREEN ) ).arg( GetSystemMetrics( SM_CXVIRTUALSCREEN ) ).arg( GetSystemMetrics( SM_CYVIRTUALSCREEN ) ) );
	}

	void EndQuietDesktop()
	{
		if ( g_cbtHook ) UnhookWindowsHookEx( g_cbtHook );
		if ( g_messageHook ) UnhookWindowsHookEx( g_messageHook );
		g_cbtHook = g_messageHook = nullptr;
		g_quiet = false;
	}

	bool IsQuietDesktop() { return g_quiet; }

	void QuietDesktopStats( int* refusedActivations, int* parked, void** active, void** focus )
	{
		if ( refusedActivations ) *refusedActivations = g_refusedActivations;
		if ( parked ) *parked = g_parked;
		if ( active ) *active = QuietGetForegroundWindow();
		if ( focus ) *focus = QuietGetFocus();
	}
}
