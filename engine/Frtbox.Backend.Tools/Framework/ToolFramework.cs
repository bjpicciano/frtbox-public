using System;
using System.Runtime.InteropServices;
using Frtbox.Backend.Core;

namespace Frtbox.Backend.Tools.Framework;

internal sealed unsafe class ToolFramework : IBackendModule
{
	static readonly Sandbox.Diagnostics.Logger log = new( "ToolFramework" );
	static readonly Sandbox.Diagnostics.Logger qtLog = new( "Qt" );

	public static bool Started { get; private set; }

	public static bool Automation { get; } = Environment.GetEnvironmentVariable( "FRTBOX_EDITOR_AUTOMATION" ) == "1";

	public void Initialize()
	{
		Engine.Initialized += OnEngineInitialized;
		Engine.FrameStarted += OnFrame;
		Engine.ShuttingDown += OnShuttingDown;
	}

	static readonly string[] UnavailableTools = ["hammer", "met", "modeldoc_editor", "animgraph_editor"];

	static void OnEngineInitialized()
	{
		if ( Started || AppSystemDict.Current is not { ToolsMode: true } ) return;

		// The editor's managed side is up once Sandbox.Tools bound the tool sets (Editor.AssemblyInitialize)
		if ( Sandbox.Engine.IToolsDll.Current is null || !QtGlue.Load() ) return;

		Started = true;
		AnswerEngineTools();
		MeshFiles.MeshFileBindings.Install();
		QtGlue.RouteMessages( LogQtMessage );
		QtGlue.RecordFaults();
		Views.EditorViews.Install( QtGlue.Library );
		AutomationInput.Install( QtGlue.Library );
		FramePacingInput.Install( QtGlue.Library );

		if ( Automation )
		{
			var platform = Environment.GetEnvironmentVariable( "QT_QPA_PLATFORM" );
			var offscreen = string.IsNullOrEmpty( platform ) || platform == "offscreen";
			if ( offscreen )
			{
				Environment.SetEnvironmentVariable( "QT_QPA_PLATFORM", OffscreenPlatform() );

				// The offscreen platform looks for fonts beside Qt; give it the system's
				if ( OperatingSystem.IsWindows() && string.IsNullOrEmpty( Environment.GetEnvironmentVariable( "QT_QPA_FONTDIR" ) ) )
					Environment.SetEnvironmentVariable( "QT_QPA_FONTDIR", System.IO.Path.Combine( Environment.GetFolderPath( Environment.SpecialFolder.Windows ), "Fonts" ) );
			}

			QtGlue.SetAutomation( true );
			log.Info( offscreen
				? "Editor automation mode (FRTBOX_EDITOR_AUTOMATION=1): Qt's offscreen platform, windows are logged, nothing is shown on the desktop"
				: $"Editor automation mode (FRTBOX_EDITOR_AUTOMATION=1) on the {platform} platform: windows are logged and kept off the monitors, never activated" );
		}

		global::Native.QApp.Initialize();

		Views.EditorViews.PaintWidgetsWhereOffscreen( QtGlue.Library );

		global::Editor.ManagedTools.InitStart();

		foreach ( var tool in UnavailableTools ) global::Editor.EngineTools.SetUnavailable( tool );

		// The asset types load their icons through the image search paths InitStart adds
		AssetSystem.AssetDatabase.Start();

		StartSplashScreen();
		global::Editor.ManagedTools.InitFinish();
	}

	static delegate* unmanaged< IntPtr, int > glueInitEngineTool;

	// Replaced in the managed table, which holds its own copy after the exchange.
	static void AnswerEngineTools()
	{
		if ( glueInitEngineTool is not null ) return;
		glueInitEngineTool = global::g_pToolFramework2.__N.g_pTlFrmwrk2_InitEngineTool;
		global::g_pToolFramework2.__N.g_pTlFrmwrk2_InitEngineTool = &InitEngineTool;
	}

	[UnmanagedCallersOnly]
	static int InitEngineTool( IntPtr name )
	{
		if ( Marshal.PtrToStringUTF8( name ) == "modeldoc_editor" ) return 1;
		return glueInitEngineTool is null ? 0 : glueInitEngineTool( name );
	}

	// Qt splits the platform's arguments at colons, so the screen config's path is given without a drive.
	static string OffscreenPlatform()
	{
		const string config = """{ "screens": [ { "name": "frtbox", "x": 0, "y": 0, "width": 1920, "height": 1080, "logicalDpi": 96, "logicalBaseDpi": 96, "dpr": 1 } ] }""";
		try
		{
			var path = System.IO.Path.Combine( System.IO.Path.GetTempPath(), "frtbox-qt-offscreen-1920x1080.json" );
			if ( !System.IO.File.Exists( path ) || System.IO.File.ReadAllText( path ) != config )
			{
				var temporary = $"{path}.{Environment.ProcessId}";
				System.IO.File.WriteAllText( temporary, config );
				System.IO.File.Move( temporary, path, true );
			}

			var root = System.IO.Path.GetPathRoot( path ) ?? "";
			if ( !string.Equals( root, System.IO.Path.GetPathRoot( Environment.CurrentDirectory ), StringComparison.OrdinalIgnoreCase ) ) return "offscreen";
			var onDrive = path[(root.Length - 1)..].Replace( '\\', '/' );
			return onDrive.Contains( ':' ) ? "offscreen" : $"offscreen:configfile={onDrive}";
		}
		catch ( Exception e ) when ( e is System.IO.IOException or UnauthorizedAccessException )
		{
			log.Warning( $"The offscreen platform keeps its default screen: {e.Message}" );
			return "offscreen";
		}
	}

	// Never in automation, where the splash (an engine panel window, not a Qt one) would reach the desktop.
	static void StartSplashScreen()
	{
		if ( Automation ) return;

		try
		{
			global::Editor.ManagedTools.StartSplashScreen();
		}
		catch ( Exception e )
		{
			log.Warning( $"The editor's splash screen is unavailable: {e.Message}" );
		}
	}

	static void OnFrame()
	{
		if ( !Started ) return;
		AssetSystem.AssetDatabase.RunFrame();
		Views.EditorViews.Frame++;
	}

	static void OnShuttingDown()
	{
		if ( !Started ) return;
		Started = false;
		FramePacingInput.Uninstall();

		global::Editor.ManagedTools.Shutdown();
		AssetSystem.AssetDatabase.Shutdown();

		// Widgets are destroyed while managed code can still take their callbacks
		QtGlue.Shutdown();
		Views.EditorViews.Uninstall( QtGlue.Library );
	}

	static void LogQtMessage( int level, string message )
	{
		// The glue's notes on tools.def functions it stubs and the windows plugin's on monitor interfaces aren't about the project.
		if ( message.StartsWith( "unimplemented native function ", StringComparison.Ordinal ) || message.Contains( "Unable to open monitor interface", StringComparison.Ordinal ) )
		{
			global::Frtbox.EngineDiagnostics.Warning( qtLog, message );
			return;
		}

		switch ( level )
		{
			case 0: qtLog.Trace( message ); break;
			case 1: qtLog.Info( message ); break;
			case 2: qtLog.Warning( message ); break;
			default: qtLog.Error( message ); break;
		}
	}

	static unsafe class QtGlue
	{
		static IntPtr library;

		public static IntPtr Library => library;

		[UnmanagedFunctionPointer( CallingConvention.Cdecl )]
		delegate void LogCallback( int level, IntPtr message );

		static LogCallback callback;
		static Action<int, string> sink;

		public static bool Load()
		{
			if ( library != IntPtr.Zero ) return true;

			var path = System.IO.Path.Combine( NetCore.NativeDllPath, Sandbox.Interop.GetNativeLibraryName( "toolframework2" ) );
			if ( NativeLibrary.TryLoad( path, out library ) ) return true;

			log.Warning( $"{path} isn't loaded: the editor's Qt UI is unavailable" );
			return false;
		}

		public static void RouteMessages( Action<int, string> to )
		{
			sink = to;
			callback = ( level, message ) => sink?.Invoke( level, Marshal.PtrToStringUTF8( message ) );
			((delegate* unmanaged< IntPtr, void >)NativeLibrary.GetExport( library, "frtbox_qtglue_set_log_callback" ))( Marshal.GetFunctionPointerForDelegate( callback ) );
		}

		static readonly Sandbox.Diagnostics.Logger faultLog = new( "NativeFault" );

		// .NET writes only the managed frames of an uncaught native fault to the Windows event log, so the glue records it (src/faults_win32.cpp) in logs/<app>-faults.log, then in the engine's log.
		public static void RecordFaults()
		{
			if ( !NativeLibrary.TryGetExport( library, "frtbox_qtglue_record_faults", out var record ) ) return;

			var app = System.Diagnostics.Process.GetCurrentProcess().ProcessName.Split( '.' )[0];
			// The game folder, which the engine made the working directory before the editor starts (Bootstrap.InitFileSystem)
			var folder = System.IO.Path.Combine( Environment.CurrentDirectory, "logs" );
			var path = System.IO.Path.Combine( folder, $"{app}-faults.log" );
			try
			{
				System.IO.Directory.CreateDirectory( folder );
				// Records are few and small; a file that grew anyway starts again
				if ( new System.IO.FileInfo( path ) is { Exists: true, Length: > 1024 * 1024 } ) System.IO.File.Delete( path );
			}
			catch ( System.IO.IOException ) { }
			catch ( UnauthorizedAccessException ) { }

			fixed ( char* p = path )
				((delegate* unmanaged< char*, delegate* unmanaged< IntPtr, void >, delegate* unmanaged< char*, int, int >, void >)record)( p, &LogFault, &ManagedStack );
		}

		[UnmanagedCallersOnly]
		static void LogFault( IntPtr record )
		{
			try
			{
				// The record's first line opens with the time and logger, as the file has it; the log gives its own
				var text = Marshal.PtrToStringUTF8( record )?.TrimEnd() ?? "";
				var start = text.IndexOf( "[NativeFault] ", StringComparison.Ordinal );
				faultLog.Error( start >= 0 ? text[(start + "[NativeFault] ".Length)..] : text );
			}
			catch { }
		}

		[UnmanagedCallersOnly]
		static int ManagedStack( char* buffer, int capacity )
		{
			try
			{
				var stack = new System.Diagnostics.StackTrace( 1, false ).ToString();
				var length = Math.Min( stack.Length, capacity );
				stack.AsSpan( 0, length ).CopyTo( new Span<char>( buffer, capacity ) );
				return length;
			}
			catch
			{
				return 0;
			}
		}

		// For tests: an access violation in the next frame's event pump.
		internal static void TestFault() => ((delegate* unmanaged< void >)NativeLibrary.GetExport( library, "frtbox_qtglue_test_fault" ))();

		public static void SetAutomation( bool on ) =>
			((delegate* unmanaged< int, void >)NativeLibrary.GetExport( library, "frtbox_qtglue_set_automation" ))( on ? 1 : 0 );

		public static void Shutdown()
		{
			((delegate* unmanaged< void >)NativeLibrary.GetExport( library, "frtbox_qtglue_shutdown" ))();
			((delegate* unmanaged< IntPtr, void >)NativeLibrary.GetExport( library, "frtbox_qtglue_set_log_callback" ))( IntPtr.Zero );
			sink = null;
		}
	}
}
