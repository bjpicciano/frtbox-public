using System;
using System.IO;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Core;

internal sealed class Platform : IEngineGlobalStatic
{
	public static string ModuleFilename { get; private set; }

	public static string GameFolder { get; private set; } = Environment.CurrentDirectory;

	public static string CommandLine { get; set; }

	public static ulong CurrentFrame;

	void IEngineGlobalStatic.Plat_SetModuleFilename( string filename )
	{
		ModuleFilename = filename;
		AddNativeFolder( Path.GetDirectoryName( filename ) );
	}

	// Slang loads its own libraries (slang-glslang) by name: without bin/win64 on the DLL path no shader compiles to SPIR-V.
	static void AddNativeFolder( string gameFolder )
	{
		if ( !OperatingSystem.IsWindows() || string.IsNullOrEmpty( gameFolder ) ) return;
		var native = Path.Combine( gameFolder, "bin", "win64" );
		if ( Directory.Exists( native ) ) SetDllDirectoryW( native );
	}

	[System.Runtime.InteropServices.DllImport( "kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true )]
	static extern bool SetDllDirectoryW( string path );

	void IEngineGlobalStatic.Plat_SetCurrentDirectory( string directory )
	{
		if ( string.IsNullOrEmpty( directory ) ) return;
		GameFolder = Path.GetFullPath( directory );
	}

	ulong IEngineGlobalStatic.Plat_GetCurrentFrame() => CurrentFrame;
	void IEngineGlobalStatic.Plat_SetCurrentFrame( ulong frame ) => CurrentFrame = frame;
	void IEngineGlobalStatic.Plat_ChangeCurrentFrame( long delta ) => CurrentFrame = (ulong)((long)CurrentFrame + delta);

	bool IEngineGlobalStatic.Plat_IsRunningOnCustomerMachine() => false;
	bool IEngineGlobalStatic.IsRetail() => false;
	void IEngineGlobalStatic.Plat_SetNoAssert() { }

	bool IEngineGlobalStatic.HasLaunchParameter( string name ) => HasParameter( name );

	public static bool HasParameter( string name )
	{
		if ( string.IsNullOrEmpty( name ) ) return false;

		var line = CommandLine ?? Environment.CommandLine;
		foreach ( var arg in line.Split( ' ', StringSplitOptions.RemoveEmptyEntries ) )
		{
			if ( string.Equals( arg.Trim( '"' ), name, StringComparison.OrdinalIgnoreCase ) ) return true;
		}

		return false;
	}

	// A run of ours never shows a message box: nothing it starts may wait on a click.
	void IEngineGlobalStatic.Plat_MessageBox( string title, string message ) => MessageBox( title, message );

	public static Action<string, string> Show { get; set; }

	internal static void MessageBox( string title, string message, Func<string, string> environment = null )
	{
		Runtime.Log( $"{title}: {message}" );
		if ( Show is not { } show || !PersonThere( environment ) ) return;
		try { show( title, message ); }
		catch ( Exception e ) { Runtime.Log( $"The message box couldn't be shown: {e.Message}" ); }
	}

	// FRTBOX_NO_USER_STATE (or editor automation) is the one switch that marks a run as ours; whatever isn't known says nobody is there.
	internal static bool PersonThere( Func<string, string> environment = null, HostMode? mode = null, bool? dedicated = null, bool? interactive = null, string what = "a message box (logged only)" )
	{
		environment ??= Environment.GetEnvironmentVariable;
		var host = mode ?? Runtime.Mode;
		if ( (host & (HostMode.Client | HostMode.Editor)) == 0 || (host & (HostMode.Test | HostMode.Server | HostMode.Tool)) != 0 ) return false;
		if ( dedicated ?? (AppSystemDict.Current is { DedicatedServer: true } or { IsConsoleApp: true }) ) return false;
		if ( environment( "FRTBOX_WINDOW" ) == "offscreen" ) return false;
		if ( !(interactive ?? Environment.UserInteractive) ) return false;
		return global::Frtbox.UserState.Allows( what, Runtime.Log, environment );
	}

	bool IEngineGlobalStatic.Plat_SafeRemoveFile( string file )
	{
		try
		{
			if ( File.Exists( file ) ) File.Delete( file );
			return true;
		}
		catch ( Exception )
		{
			return false;
		}
	}

	void IEngineGlobalStatic.Plat_ExitProcess( int exitCode )
	{
		Reports.WriteAll();
		Environment.Exit( exitCode );
	}

	string IEngineGlobalStatic.GetGameRootFolder() => GameFolder;

	// Where a window's client area starts on the desktop, from the window system's module; nothing on a host without one
	public static Func<IntPtr, (int X, int Y)?> WindowOrigin { get; set; }

	void IEngineGlobalStatic.Plat_ScreenToWindowCoords( IntPtr hwnd, ref int x, ref int y )
	{
		if ( WindowOrigin?.Invoke( hwnd ) is not { } origin ) return;
		x -= origin.X;
		y -= origin.Y;
	}

	void IEngineGlobalStatic.Plat_WindowToScreenCoords( IntPtr hwnd, ref int x, ref int y )
	{
		if ( WindowOrigin?.Invoke( hwnd ) is not { } origin ) return;
		x += origin.X;
		y += origin.Y;
	}

	bool IEngineGlobalStatic.AppIsDedicatedServer() => AppSystemDict.Current?.DedicatedServer ?? false;

	void IEngineGlobalStatic.ToolsStallMonitor_IndicateActivity() { }
}
