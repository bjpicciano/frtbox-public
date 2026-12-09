using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Frtbox.QtGlue.ToolsTest;

[TestClass]
public static class ToolsHost
{
	public static readonly TimeSpan Timeout = TimeSpan.FromSeconds( 60 );

	static Thread thread;
	static readonly BlockingCollection<Action> work = new();
	static IntPtr library;

	public const string UnicodeTestValue = @"C:\Fönts\Шрифты\字体 ✓";

	public static string LibraryDirectory { get; private set; }
	public static string LibraryPath { get; private set; }
	public static bool Started { get; private set; }
	public static readonly ConcurrentQueue<string> Log = new();

	[UnmanagedFunctionPointer( CallingConvention.Cdecl )]
	delegate void LogCallback( int level, IntPtr message );
	static readonly LogCallback logCallback = ( level, message ) => Log.Enqueue( $"[{level}] {Marshal.PtrToStringUTF8( message )}" );

	public static string RepoRoot()
	{
		var dir = new DirectoryInfo( AppContext.BaseDirectory );
		while ( dir != null && !File.Exists( Path.Combine( dir.FullName, "engine", "manifest.def" ) ) ) dir = dir.Parent;
		return dir?.FullName ?? throw new DirectoryNotFoundException( "no repository root above " + AppContext.BaseDirectory );
	}

	[AssemblyInitialize]
	public static void Start( TestContext _ )
	{
		var env = Environment.GetEnvironmentVariable( "FRTBOX_QTGLUE_DIR" );
		LibraryDirectory = !string.IsNullOrEmpty( env ) ? Path.GetFullPath( env ) : Path.Combine( RepoRoot(), "game", "bin", OperatingSystem.IsWindows() ? "win64" : "linuxsteamrt64" );
		LibraryPath = Path.Combine( LibraryDirectory, OperatingSystem.IsWindows() ? "toolframework2.dll" : "libtoolframework2.so" );
		if ( !File.Exists( LibraryPath ) ) return;

		if ( string.IsNullOrEmpty( Environment.GetEnvironmentVariable( "QT_QPA_PLATFORM" ) ) )
			Environment.SetEnvironmentVariable( "QT_QPA_PLATFORM", "offscreen" );

		// The offscreen platform looks for fonts beside Qt; give it the system's.
		if ( OperatingSystem.IsWindows() && string.IsNullOrEmpty( Environment.GetEnvironmentVariable( "QT_QPA_FONTDIR" ) ) )
			Environment.SetEnvironmentVariable( "QT_QPA_FONTDIR", System.IO.Path.Combine( Environment.GetFolderPath( Environment.SpecialFolder.Windows ), "Fonts" ) );

		thread = new Thread( () => { foreach ( var item in work.GetConsumingEnumerable() ) item(); } ) { IsBackground = true, Name = "Qt" };
		if ( OperatingSystem.IsWindows() ) thread.SetApartmentState( ApartmentState.STA );
		thread.Start();

		Invoke( () =>
		{
			typeof( Sandbox.ThreadSafe ).GetMethod( "MarkMainThread", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic ).Invoke( null, null );

			library = NativeLibrary.Load( LibraryPath );
			unsafe { ((delegate* unmanaged< LogCallback, void >)NativeLibrary.GetExport( library, "frtbox_qtglue_set_log_callback" ))( logCallback ); }

			// A library built from other defs would abort the process in the exchange; fail the run instead.
			int nativeHash = Export<int>( "frtbox_tools_hash" );
			if ( nativeHash != ManagedHash ) throw new InvalidOperationException( $"toolframework2 was built from different defs (hash {nativeHash}, Sandbox.Tools {ManagedHash}); rebuild it" );

			// The editor reads its theme and styles through the engine filesystem
			Sandbox.EngineFileSystem.Initialize( Path.Combine( RepoRoot(), "game" ), skipBaseFolderInit: true );

			NetCore.NativeDllPath = LibraryDirectory + Path.DirectorySeparatorChar;
			Managed.SourceTools.NativeInterop.Initialize();

			Environment.SetEnvironmentVariable( "QT_FRTBOX_TEST_PATH", UnicodeTestValue );

			Native.QApp.Initialize();
		} );

		Started = true;
	}

	[AssemblyCleanup]
	public static void Stop()
	{
		if ( thread == null ) return;

		Invoke( () =>
		{
			unsafe { ((delegate* unmanaged< void >)NativeLibrary.GetExport( library, "frtbox_qtglue_shutdown" ))(); }
			unsafe { ((delegate* unmanaged< LogCallback, void >)NativeLibrary.GetExport( library, "frtbox_qtglue_set_log_callback" ))( null ); }
		}, pump: false );

		work.CompleteAdding();
		thread.Join( Timeout );
		thread = null;

		foreach ( var line in Log ) Console.WriteLine( line );
	}

	public static void RequireLibrary()
	{
		if ( !Started ) Assert.Inconclusive( $"{LibraryPath} isn't built; run python engine/Native/qtglue/qtglue.py build" );
	}

	static string bindings;
	static string Bindings => bindings ??= File.ReadAllText( Path.Combine( RepoRoot(), "engine", "Sandbox.Tools", "Interop.Tools.cs" ) );
	public static int ManagedHash => int.Parse( Regex.Match( Bindings, @"nativeInit\( (-?\d+)," ).Groups[1].Value );
	public static int ManagedSlots => int.Parse( Regex.Match( Bindings, @"var nativeFunctions = new IntPtr\[(\d+)\]" ).Groups[1].Value );

	public static unsafe T Export<T>( string name ) where T : unmanaged => ((delegate* unmanaged< T >)NativeLibrary.GetExport( library, name ))();
	public static IntPtr ExportAddress( string name ) => NativeLibrary.GetExport( library, name );

	public static T Invoke<T>( Func<T> f, bool pump = true )
	{
		T result = default;
		Exception error = null;
		using var done = new ManualResetEventSlim();

		work.Add( () =>
		{
			try
			{
				result = f();
				if ( pump ) Pump();
			}
			catch ( Exception e ) { error = e; }
			finally { done.Set(); }
		} );

		if ( !done.Wait( Timeout ) ) throw new TimeoutException( "The Qt thread didn't finish within " + Timeout );
		if ( error != null ) throw new AggregateException( "on the Qt thread", error );
		return result;
	}

	public static void Invoke( Action a, bool pump = true ) => Invoke( () => { a(); return 0; }, pump );

	public static void Pump()
	{
		for ( int i = 0; i < 3; i++ ) g_pToolFramework2.Tools_RunFrame();
	}
}
