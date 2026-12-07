using System;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Frtbox;

// Off Windows the runtime refuses Windows ReadyToRun images unless DOTNET_ReadyToRun=0, which it reads only at start, so the process re-execs itself.
internal static class WindowsImages
{
	// Before Main, so before LauncherEnvironment loads anything
	[ModuleInitializer]
	internal static void RelaunchToRunTheirIl()
	{
		if ( OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable( "DOTNET_ReadyToRun" ) == "0" ) return;

		var executable = Environment.ProcessPath;
		if ( executable is null || !IsWindowsImage( Path.Combine( GamePath(), "bin", "managed", "Sandbox.Engine.dll" ) ) ) return;

		// .NET keeps its own copy of the environment on Unix: the new image gets only what libc's holds
		setenv( "DOTNET_ReadyToRun", "0", 1 );
		var args = Environment.GetCommandLineArgs();
		var argv = new string[args.Length + 1];
		argv[0] = executable;
		Array.Copy( args, 1, argv, 1, args.Length - 1 );
		execv( executable, argv );

		// Only returns if it failed: carry on, and the first image load says why
	}

	// Must find the game folder as LauncherEnvironment.Init does.
	static string GamePath()
	{
		var path = Path.TrimEndingDirectorySeparator( AppContext.BaseDirectory );
		return Path.GetFileName( Path.GetDirectoryName( path ) ) == "bin" ? Path.GetDirectoryName( Path.GetDirectoryName( path ) ) : path;
	}

	// Elsewhere the runtime expects the machine type combined with its OS's own value.
	static bool IsWindowsImage( string path )
	{
		try
		{
			using var pe = new PEReader( File.OpenRead( path ) );
			return pe.PEHeaders.CorHeader is { ManagedNativeHeaderDirectory.Size: > 0 } && pe.PEHeaders.CoffHeader.Machine is Machine.Amd64 or Machine.Arm64;
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or BadImageFormatException )
		{
			return false;
		}
	}

	[DllImport( "libc", SetLastError = true )]
	static extern int setenv( string name, string value, int overwrite );

	[DllImport( "libc", SetLastError = true )]
	static extern int execv( string path, string[] argv );
}
