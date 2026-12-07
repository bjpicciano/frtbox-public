using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Frtbox.Forwarder;

// Existing projects' tooling starts the engine by s&box's executable names: the build places a copy of this under each.
internal static class Program
{
	const string UpstreamPrefix = "sbox";
	const string OurPrefix = "frtbox";

	// As a shell reports a command it cannot find.
	const int NotFound = 127;

	static int Main( string[] args )
	{
		var self = Environment.ProcessPath;
		var target = Target( self );
		if ( target is null || !File.Exists( target ) )
		{
			Console.Error.WriteLine( $"{Path.GetFileName( self )}: there is no f&rtbox executable {(target is null ? "for this name" : Path.GetFileName( target ))} beside it" );
			return NotFound;
		}

		return OperatingSystem.IsWindows() ? Windows.Run( target ) : Run( target, args );
	}

	internal static string Target( string self )
	{
		var name = Path.GetFileName( self );
		if ( string.IsNullOrEmpty( name ) || !name.StartsWith( UpstreamPrefix, StringComparison.OrdinalIgnoreCase ) )
			return null;

		return Path.Combine( Path.GetDirectoryName( self ) ?? "", OurPrefix + name[UpstreamPrefix.Length..] );
	}

	// Elsewhere than Windows the build installs shell scripts instead; this keeps the program usable there.
	static int Run( string target, string[] args )
	{
		var start = new ProcessStartInfo( target ) { UseShellExecute = false };
		foreach ( var arg in args )
			start.ArgumentList.Add( arg );

		using var child = Process.Start( start );
		child.WaitForExit();
		return child.ExitCode;
	}
}

// The job kills the child when a forwarder is killed, and lets the child's own children break away, as they would without a forwarder.
internal static class Windows
{
	public static int Run( string target )
	{
		var commandLine = new StringBuilder( $"\"{target}\"{CommandLine.Arguments( Marshal.PtrToStringUni( GetCommandLineW() ) ?? "", Environment.ProcessPath )}" );
		var job = KillOnCloseJob();

		var input = Inheritable( GetStdHandle( StdInput ) );
		var output = Inheritable( GetStdHandle( StdOutput ) );
		var error = Inheritable( GetStdHandle( StdError ) );
		var startup = new StartupInfo
		{
			cb = Marshal.SizeOf<StartupInfo>(),
			dwFlags = StartfUseStdHandles,
			hStdInput = input.Handle,
			hStdOutput = output.Handle,
			hStdError = error.Handle,
		};

		bool started = CreateProcessW( target, commandLine, IntPtr.Zero, IntPtr.Zero, true, CreateSuspended | CreateUnicodeEnvironment, IntPtr.Zero, null, ref startup, out var process );
		var startError = Marshal.GetLastWin32Error();

		foreach ( var handle in new[] { input, output, error } )
			if ( handle.Owned ) CloseHandle( handle.Handle );

		if ( !started )
		{
			Console.Error.WriteLine( $"{Path.GetFileName( Environment.ProcessPath )}: could not start {target} (error {startError})" );
			return 1;
		}

		if ( job != IntPtr.Zero )
			AssignProcessToJobObject( job, process.hProcess );

		// The console's Ctrl+C reaches the child too; what it means is the child's to decide, and its exit code is ours.
		Console.CancelKeyPress += ( _, e ) => e.Cancel = true;

		// Closing the console, logoff and shutdown reach the child too. This process would end when its handler returns, and
		// the job would end the child with it, so the handler waits for the child to finish first (as long as Windows allows).
		var child = process.hProcess;
		using var hangup = PosixSignalRegistration.Create( PosixSignal.SIGHUP, WaitForChild );
		using var terminate = PosixSignalRegistration.Create( PosixSignal.SIGTERM, WaitForChild );
		void WaitForChild( PosixSignalContext context )
		{
			context.Cancel = true;
			WaitForSingleObject( child, Infinite );
		}

		ResumeThread( process.hThread );
		CloseHandle( process.hThread );

		WaitForSingleObject( process.hProcess, Infinite );
		GetExitCodeProcess( process.hProcess, out var code );

		// The job handle stays open until this process ends; the child has already exited, so closing it kills nothing.
		return unchecked((int)code);
	}

	static IntPtr KillOnCloseJob()
	{
		var job = CreateJobObjectW( IntPtr.Zero, null );
		if ( job == IntPtr.Zero )
			return IntPtr.Zero;

		var limits = new ExtendedLimitInformation();
		limits.BasicLimitInformation.LimitFlags = JobObjectLimitKillOnJobClose | JobObjectLimitSilentBreakawayOk;
		if ( SetInformationJobObject( job, JobObjectExtendedLimitInformationClass, ref limits, Marshal.SizeOf<ExtendedLimitInformation>() ) )
			return job;

		CloseHandle( job );
		return IntPtr.Zero;
	}

	static (IntPtr Handle, bool Owned) Inheritable( IntPtr handle )
	{
		if ( handle == IntPtr.Zero || handle == new IntPtr( -1 ) )
			return (handle, false);

		var self = GetCurrentProcess();
		return DuplicateHandle( self, handle, self, out var copy, 0, true, DuplicateSameAccess ) ? (copy, true) : (handle, false);
	}

	const int StdInput = -10, StdOutput = -11, StdError = -12;
	const int StartfUseStdHandles = 0x100;
	const uint CreateSuspended = 0x4, CreateUnicodeEnvironment = 0x400;
	const uint Infinite = 0xFFFFFFFF;
	const uint DuplicateSameAccess = 0x2;
	const int JobObjectExtendedLimitInformationClass = 9;
	const uint JobObjectLimitSilentBreakawayOk = 0x1000, JobObjectLimitKillOnJobClose = 0x2000;

	[StructLayout( LayoutKind.Sequential, CharSet = CharSet.Unicode )]
	struct StartupInfo
	{
		public int cb;
		public IntPtr lpReserved, lpDesktop, lpTitle;
		public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
		public short wShowWindow, cbReserved2;
		public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
	}

	[StructLayout( LayoutKind.Sequential )]
	struct ProcessInformation
	{
		public IntPtr hProcess, hThread;
		public int dwProcessId, dwThreadId;
	}

	[StructLayout( LayoutKind.Sequential )]
	struct BasicLimitInformation
	{
		public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
		public uint LimitFlags;
		public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
		public uint ActiveProcessLimit;
		public UIntPtr Affinity;
		public uint PriorityClass, SchedulingClass;
	}

	[StructLayout( LayoutKind.Sequential )]
	struct IoCounters
	{
		public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
	}

	[StructLayout( LayoutKind.Sequential )]
	struct ExtendedLimitInformation
	{
		public BasicLimitInformation BasicLimitInformation;
		public IoCounters IoInfo;
		public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
	}

	[DllImport( "kernel32.dll" )]
	static extern IntPtr GetCommandLineW();

	[DllImport( "kernel32.dll", SetLastError = true )]
	static extern IntPtr GetStdHandle( int handle );

	[DllImport( "kernel32.dll" )]
	static extern IntPtr GetCurrentProcess();

	[DllImport( "kernel32.dll", SetLastError = true )]
	static extern bool DuplicateHandle( IntPtr sourceProcess, IntPtr source, IntPtr targetProcess, out IntPtr target, uint access, bool inherit, uint options );

	[DllImport( "kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode )]
	static extern bool CreateProcessW( string application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string currentDirectory, ref StartupInfo startup, out ProcessInformation process );

	[DllImport( "kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode )]
	static extern IntPtr CreateJobObjectW( IntPtr attributes, string name );

	[DllImport( "kernel32.dll", SetLastError = true )]
	static extern bool SetInformationJobObject( IntPtr job, int infoClass, ref ExtendedLimitInformation info, int length );

	[DllImport( "kernel32.dll", SetLastError = true )]
	static extern bool AssignProcessToJobObject( IntPtr job, IntPtr process );

	[DllImport( "kernel32.dll", SetLastError = true )]
	static extern uint ResumeThread( IntPtr thread );

	[DllImport( "kernel32.dll", SetLastError = true )]
	static extern uint WaitForSingleObject( IntPtr handle, uint milliseconds );

	[DllImport( "kernel32.dll", SetLastError = true )]
	static extern bool GetExitCodeProcess( IntPtr process, out uint code );

	[DllImport( "kernel32.dll", SetLastError = true )]
	static extern bool CloseHandle( IntPtr handle );
}
