using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Frtbox.Test.Editor;

[TestClass]
public class ExportTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout( 30 * 60 * 1000 )]
	public async Task TemplateExportsAndRuns()
	{
		EditorSession.RequireBuilt();
		using var copy = EditorTests.CopyTemplate( "game.minimal", "exporttest", TestContext.WriteLine );
		await ExportAndRun( copy, TimeSpan.FromMinutes( 8 ), pauseMenu: true );
	}

	[TestMethod]
	[TestCategory( "EditorHeavy" )]
	[Timeout( 60 * 60 * 1000 )]
	public async Task ScenestagingExportsAndRuns()
	{
		var source = LocalProjects.Require( "scenestaging" );
		EditorSession.RequireBuilt();
		using var copy = LocalProjects.WorkingCopy( source, TestContext.WriteLine );
		await ExportAndRun( copy, TimeSpan.FromMinutes( 25 ) );
	}

	// Escape and clicks as SDL delivers them, through the engine's input router
	const string PauseMenu = """
		if ( Game.ActiveScene is not { IsLoading: false } || LoadingScreen.IsVisible ) return "starting";
		var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
		var engine = typeof( Game ).Assembly;
		var router = engine.GetType( "Sandbox.Engine.InputRouter" );
		if ( (bool)engine.GetType( "Sandbox.StandaloneLoadingScreen" ).GetProperty( "IsShowing", flags ).GetValue( null ) ) return "starting";
		var overlay = (Sandbox.UI.Panel)AppDomain.CurrentDomain.GetAssemblies().Select( x => x.GetType( "MenuOverlay" ) ).Last( x => x is not null ).GetField( "Instance" ).GetValue( null );
		var modals = engine.GetType( "Sandbox.Modals.IModalSystem" ).GetProperty( "Current", flags ).GetValue( null );
		bool PauseOpen() => (bool)modals.GetType().GetProperty( "IsPauseMenuOpen" ).GetValue( modals );
		var menu = engine.GetType( "Sandbox.Internal.IMenuSystem" ).GetProperty( "Current", flags ).GetValue( null );
		Sandbox.UI.Panel Find( string type ) => overlay.Descendants.FirstOrDefault( x => x.GetType().Name == type );
		Sandbox.UI.Panel Button( string name ) => Find( "PauseMenu" ).Descendants.First( x => x.HasClass( name ) );
		void Key( string name )
		{
			var code = Enum.Parse( Type.GetType( "NativeEngine.ButtonCode, Sandbox.System" ), name );
			foreach ( var down in new[] { true, false } ) router.GetMethod( "OnKey", flags ).Invoke( null, new object[] { code, code, down, false } );
		}
		void Click( Sandbox.UI.Panel panel )
		{
			var at = panel.Box.Rect.Center;
			router.GetMethod( "OnMousePositionChange", flags ).Invoke( null, new object[] { at.x, at.y, 1f, 1f } );
			var code = Enum.Parse( Type.GetType( "NativeEngine.ButtonCode, Sandbox.System" ), "MouseLeft" );
			foreach ( var down in new[] { true, false } ) router.GetMethod( "OnMouseButton", flags ).Invoke( null, new object[] { code, down, 1 } );
		}

		var atStart = PauseOpen();
		var console = menu.GetType().GetField( "Dev", flags ).GetValue( menu ) is not null;
		Key( "KEY_F11" );
		await Task.Delay( 500 );
		var tools = (bool)engine.GetType( "Sandbox.Diagnostics.DevTools" ).GetProperty( "IsOpen", flags ).GetValue( null );
		Key( "KEY_ESCAPE" );
		await Task.Delay( 1000 );
		var paused = PauseOpen();
		Click( Button( "settings" ) );
		await Task.Delay( 2000 );
		var view = Find( "SettingsView" );
		var pages = new System.Collections.Generic.List<string>();
		foreach ( var page in view.Descendants.Where( x => x.HasClass( "cat" ) ).ToList() )
		{
			Click( page );
			await Task.Delay( 500 );
			pages.Add( (string)view.GetType().GetProperty( "Category" ).GetValue( view ) );
		}
		Key( "KEY_ESCAPE" );
		await Task.Delay( 1000 );
		var back = PauseOpen() && Find( "SettingsView" ) is null;
		Click( Button( "quit" ) );
		return System.Text.Json.JsonSerializer.Serialize( new { atStart, console, tools, paused, pages = string.Join( ",", pages ), back } );
		""";

	async Task ExportAndRun( ProjectCopy copy, TimeSpan startup, bool pauseMenu = false )
	{
		const string name = "ExportTest";
		var title = JsonNode.Parse( File.ReadAllText( copy.ProjectFile ) )!["Title"]!.GetValue<string>();
		using var work = new TempFolder();
		var target = Path.Combine( work.Path, "export" );
		using ( var editor = new EditorSession( copy.ProjectFile, startup ) )
		{
			var result = editor.Mcp.Tool( "standalone_export", new JsonObject { ["targetDirectory"] = target, ["executableName"] = name }, TimeSpan.FromMinutes( 40 ) );
			TestContext.WriteLine( $"standalone_export: {result}" );
			Assert.IsTrue( File.Exists( Path.Combine( target, $"{name}.exe" ) ), $"The export wrote no executable: {result}\n{editor.Tail( 60 )}" );
			editor.Quit( TimeSpan.FromMinutes( 2 ) );
		}

		var moved = ExportedGame.MoveAway( target, work.Path );
		var run = await ExportedGame.Run( moved, name, ["-test-standalone", "-test-standalone-frames", "150"], TimeSpan.FromMinutes( 15 ), new Dictionary<string, string> { ["FRTBOX_WINDOW"] = "offscreen" } );
		Assert.AreEqual( 0, run.ExitCode, $"The exported game exited with {run.ExitCode}:\n{run.Tail}" );
		ExportedGame.AssertSelfContained( run, moved );
		Assert.IsTrue( run.Titles.Count > 0 && run.Titles.All( t => t == title ), $"The window should only ever be titled '{title}', was: {string.Join( ", ", run.Titles.Select( t => $"'{t}'" ) )}" );

		var screenshots = Path.Combine( moved, "screenshots" );
		var capture = Directory.Exists( screenshots ) ? Directory.GetFiles( screenshots, $"{name}*.png" ).SingleOrDefault() : null;
		Assert.IsNotNull( capture, $"The exported game saved no screenshot:\n{run.Tail}" );
		var (width, height, rgba) = ExportedGame.ReadPng( File.ReadAllBytes( capture ) );
		var colours = new HashSet<int>();
		for ( int i = 0; i < width * height; i += 97 ) colours.Add( (rgba[i * 4] >> 3) | ((rgba[i * 4 + 1] >> 3) << 5) | ((rgba[i * 4 + 2] >> 3) << 10) );
		Assert.IsTrue( colours.Count > 20, $"The scene's frame is nearly flat: {colours.Count} colours" );

		if ( !pauseMenu ) return;

		// Exported with the defaults: the pause menu and its settings, no developer console or dev tools
		string? answer = null;
		var quit = await ExportedGame.Run( moved, name, ["-mcp"], TimeSpan.FromMinutes( 10 ), new Dictionary<string, string> { ["FRTBOX_WINDOW"] = "offscreen" }, process =>
		{
			try
			{
				using var mcp = McpPipe.Connect( process, TimeSpan.FromMinutes( 5 ) );
				var clock = Stopwatch.StartNew();
				while ( mcp is not null && answer is (null or "starting") && clock.Elapsed < TimeSpan.FromMinutes( 5 ) && !process.HasExited )
				{
					answer = mcp.Run( PauseMenu );
					if ( answer == "starting" ) Thread.Sleep( 2000 );
				}
			}
			catch ( Exception e )
			{
				answer = e.ToString();
			}
			finally
			{
				// Without its answer nothing clicked Quit
				if ( answer?.StartsWith( '{' ) != true && !process.HasExited ) process.Kill( entireProcessTree: true );
			}
			return Task.CompletedTask;
		} );
		Assert.IsTrue( answer?.StartsWith( '{' ) == true, $"The exported game never answered: {answer}\n{quit.Tail}" );
		var menu = JsonNode.Parse( answer )!;
		Assert.IsFalse( menu["atStart"]!.GetValue<bool>(), $"The pause menu was up before Escape: {answer}" );
		Assert.IsFalse( menu["console"]!.GetValue<bool>(), $"An export with the defaults has the developer console: {answer}" );
		Assert.IsFalse( menu["tools"]!.GetValue<bool>(), $"F11 opened the dev tools in an export with the defaults: {answer}" );
		Assert.IsTrue( menu["paused"]!.GetValue<bool>(), $"Escape didn't open the pause menu: {answer}\n{quit.Tail}" );
		Assert.AreEqual( "display,graphics,audio,controls,keybinds,game", menu["pages"]!.GetValue<string>(), answer );
		Assert.IsTrue( menu["back"]!.GetValue<bool>(), $"Escape didn't go from the settings back to the pause menu: {answer}" );
		Assert.AreEqual( 0, quit.ExitCode, $"Quit didn't end the exported game cleanly:\n{quit.Tail}" );

		// The export runs only the code it shipped with, so it leaves a server whose code differs, saying why
		File.WriteAllText( Path.Combine( copy.Path, "Code", "ServerOnlyChange.cs" ), "public sealed class ServerOnlyChange : Sandbox.Component { }\n" );
		int port;
		using ( var listener = new System.Net.Sockets.TcpListener( System.Net.IPAddress.Loopback, 0 ) )
		{
			listener.Start();
			port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
		}
		var serverStart = new ProcessStartInfo( Path.Combine( EditorSession.Game, OperatingSystem.IsWindows() ? "frtbox-server.exe" : "frtbox-server" ) ) { WorkingDirectory = EditorSession.Game, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
		foreach ( var a in new[] { "+game", copy.ProjectFile, "+net_allow_local", "1", "+net_local_port", port.ToString(), "-mcp" } ) serverStart.ArgumentList.Add( a );
		ExportedGame.TestEnvironment( serverStart, EditorSession.Game, exported: false );
		var serverOutput = new System.Collections.Concurrent.ConcurrentQueue<string>();
		using var server = new Process { StartInfo = serverStart };
		server.OutputDataReceived += ( _, e ) => { if ( e.Data is not null ) serverOutput.Enqueue( e.Data ); };
		server.ErrorDataReceived += ( _, e ) => { if ( e.Data is not null ) serverOutput.Enqueue( e.Data ); };
		server.Start();
		server.BeginOutputReadLine();
		server.BeginErrorReadLine();
		try
		{
			// The template makes no lobby of its own
			using ( var serverMcp = McpPipe.Connect( server, TimeSpan.FromMinutes( 5 ) ) )
			{
				var clock = Stopwatch.StartNew();
				while ( serverMcp is not null && clock.Elapsed < TimeSpan.FromMinutes( 5 ) && !serverOutput.Any( l => l.Contains( "Server started for this machine only" ) ) )
				{
					serverMcp.Run( "if ( Game.ActiveScene is { IsLoading: false } && !Networking.IsActive ) Networking.CreateLobby( new() ); return \"ok\";" );
					Thread.Sleep( 1000 );
				}
			}
			Assert.IsTrue( serverOutput.Any( l => l.Contains( "Server started for this machine only" ) ), $"The server on the changed source didn't host:\n{string.Join( "\n", serverOutput.TakeLast( 40 ) )}" );

			var refused = await ExportedGame.Run( moved, name, ["+net_local_port", port.ToString(), "-logconsole", "-mcp"], TimeSpan.FromMinutes( 10 ), new Dictionary<string, string> { ["FRTBOX_WINDOW"] = "offscreen" }, process =>
			{
				try
				{
					using var mcp = McpPipe.Connect( process, TimeSpan.FromMinutes( 5 ) );
					var clock = Stopwatch.StartNew();
					while ( mcp is not null && clock.Elapsed < TimeSpan.FromMinutes( 5 ) && !process.HasExited && mcp.Run( "if ( Game.ActiveScene is not { IsLoading: false } || LoadingScreen.IsVisible ) return \"starting\"; Networking.Connect( \"local\" ); return \"asked\";" ) != "asked" )
						Thread.Sleep( 2000 );
				}
				catch ( Exception e ) when ( e is IOException or InvalidOperationException or TimeoutException )
				{
					if ( !process.HasExited ) process.Kill( entireProcessTree: true );
				}
				return Task.CompletedTask;
			} );
			StringAssert.Contains( refused.Tail, "Disconnected: The server runs different game code.", refused.Tail );
		}
		finally
		{
			if ( !server.HasExited ) server.Kill( entireProcessTree: true );
			server.WaitForExit( 10_000 );
		}
	}
}
