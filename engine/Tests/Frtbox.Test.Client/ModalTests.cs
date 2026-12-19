using System.Text.Json.Nodes;

namespace Frtbox.Test.Client;

[TestClass]
public class ModalTests
{
	// The mouse and the keys go in where SDL's do
	const string Prelude = """
		if ( Game.ActiveScene is not { IsLoading: false } || LoadingScreen.IsVisible ) return "starting";

		var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
		var engine = typeof( Game ).Assembly;
		var router = engine.GetType( "Sandbox.Engine.InputRouter" );
		if ( (bool)engine.GetType( "Sandbox.StandaloneLoadingScreen" ).GetProperty( "IsShowing", flags ).GetValue( null ) ) return "starting";
		var modals = engine.GetType( "Sandbox.Modals.IModalSystem" ).GetProperty( "Current", flags ).GetValue( null );

		IDisposable MenuScope() => (IDisposable)engine.GetType( "Sandbox.Engine.GlobalContext" ).GetMethod( "MenuScope", flags ).Invoke( null, null );
		bool Open() => (bool)modals.GetType().GetProperty( "IsModalOpen" ).GetValue( modals );
		object Ask( string method, params object[] args ) { using ( MenuScope() ) return modals.GetType().GetMethod( method ).Invoke( modals, args ); }
		Sandbox.UI.Panel Top() => ((System.Collections.IEnumerable)modals.GetType().GetField( "OpenModals", flags ).GetValue( modals )).Cast<Sandbox.UI.Panel>().LastOrDefault();
		Sandbox.UI.Panel Find( string cls ) => Top()?.Descendants.FirstOrDefault( x => x.HasClass( cls ) );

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

		async Task<string> Frame()
		{
			var path = (string)engine.GetType( "Sandbox.ScreenshotService" ).GetMethod( "RequestCapture", flags ).Invoke( null, null );
			await Task.Delay( 1500 );
			return System.IO.Path.GetFullPath( path );
		}

		""";

	// The engine asks its modal system for the notice and the prompt as it does when a server goes away or wants a password
	const string Notice = Prelude + """
		var game = await Frame();
		var openAtStart = Open();

		Ask( "Notice", "Disconnected", "The host has left the game.", "wifi_off" );
		await Task.Delay( 800 );
		var noticeOpen = Open();
		var text = string.Join( "|", Top()?.Descendants.OfType<Sandbox.UI.Label>().Select( x => x.Text ) ?? [] );
		var notice = await Frame();
		Click( Find( "confirm" ) );
		await Task.Delay( 800 );
		var noticeClosed = !Open();

		var prompt = (Task<string>)Ask( "ServerPassword", "A Server" );
		await Task.Delay( 800 );
		Click( Find( "entry" ) );
		await Task.Delay( 300 );
		foreach ( var character in "hunter2" ) router.GetMethod( "OnText", flags ).Invoke( null, new object[] { character.ToString() } );
		await Task.Delay( 300 );
		Key( "KEY_ENTER" );
		await Task.Delay( 800 );
		var password = prompt.IsCompleted ? prompt.Result : "(not answered)";

		return System.Text.Json.JsonSerializer.Serialize( new { game, notice, openAtStart, noticeOpen, text, noticeClosed, password, closed = !Open() } );
		""";

	// A game opens the settings as its own menu's button would, and the engine is asked what the saved row set
	const string Settings = Prelude + """
		var overlay = (Sandbox.UI.Panel)AppDomain.CurrentDomain.GetAssemblies().Select( x => x.GetType( "MenuOverlay" ) ).Last( x => x is not null ).GetField( "Instance" ).GetValue( null );
		bool Showing() => (bool)modals.GetType().GetMethod( "HasModalsOpen" ).Invoke( modals, null );
		string Inverted() => (string)engine.GetType( "Sandbox.ConVarSystem" ).GetMethod( "GetValue", flags, [typeof( string ), typeof( string ), typeof( bool )] ).Invoke( null, ["mouse_pitch_inverted", "?", true] );
		string Id( object x ) => (string)x.GetType().GetProperty( "Id" ).GetValue( x );

		var openAtStart = Showing();
		Game.Overlay.ShowSettingsModal( "input" );
		await Task.Delay( 2000 );
		var open = Showing();

		var view = overlay.Descendants.First( x => x.GetType().Name == "SettingsView" );
		var catalog = view.GetType().GetProperty( "Catalog" ).GetValue( view );
		string Ids( string list ) => string.Join( ",", ((System.Collections.IEnumerable)catalog.GetType().GetProperty( list ).GetValue( catalog )).Cast<object>().Select( Id ) );
		var page = (string)view.GetType().GetProperty( "Category" ).GetValue( view );

		async Task Save( string value )
		{
			var row = overlay.Descendants.First( x => x.GetType().Name == "SettingsRow" && Id( x.GetType().GetProperty( "Item" ).GetValue( x ) ) == "input.invert_pitch" );
			var choices = row.Descendants.OfType<Sandbox.UI.Button>();
			Click( value == "True" ? choices.Last() : choices.First() );
			await Task.Delay( 600 );
			Click( overlay.Descendants.OfType<Sandbox.UI.Button>().First( x => x.HasClass( "primary" ) && x.IsVisible ) );
			await Task.Delay( 600 );
		}

		// The engine keeps a saved setting for the next run, so the one found goes back
		var before = Inverted();
		var saved = "";
		try { await Save( before == "True" ? "False" : "True" ); saved = Inverted(); } finally { await Save( before ); }
		var restored = Inverted();

		Key( "KEY_ESCAPE" );
		await Task.Delay( 800 );

		return System.Text.Json.JsonSerializer.Serialize( new { openAtStart, open, page, pages = Ids( "Categories" ), rows = Ids( "Items" ), before, saved, restored, closed = !Showing() } );
		""";

	[TestMethod, Timeout( 300_000 )]
	public void ANoticeShowsOverTheGameAndAPasswordPromptReturnsWhatIsTyped()
	{
		var folder = Path.Combine( Path.GetTempPath(), "frtbox-client-tests", Guid.NewGuid().ToString( "N" ) );
		string[] frames = [];
		try
		{
			using var client = GameProcess.Player( "client", Client.CopyTemplate( "game.minimal", folder ), GameProcess.FreeTcpPort(), mcp: true );
			var answer = client.WaitForScript( Notice, x => x != "starting", TimeSpan.FromSeconds( 240 ) );
			Assert.IsTrue( answer?.StartsWith( '{' ) ?? false, $"The client never answered: {answer} {client.LastError}\n{client.Output}" );

			var result = JsonNode.Parse( answer )!;
			frames = [result["game"]!.GetValue<string>(), result["notice"]!.GetValue<string>()];
			Assert.IsFalse( result["openAtStart"]!.GetValue<bool>(), $"A modal was open before any was asked for: {answer}" );
			Assert.IsTrue( result["noticeOpen"]!.GetValue<bool>(), $"The notice didn't open: {answer}\n{client.Output}" );
			StringAssert.Contains( result["text"]!.GetValue<string>(), "Disconnected|The host has left the game.", answer );
			Assert.IsTrue( result["noticeClosed"]!.GetValue<bool>(), $"Its button didn't close the notice: {answer}" );
			Assert.AreEqual( "hunter2", result["password"]!.GetValue<string>(), $"The password prompt didn't return what was typed: {answer}\n{client.Output}" );
			Assert.IsTrue( result["closed"]!.GetValue<bool>(), $"The password prompt stayed open: {answer}" );

			// A modal dims the game behind it
			var (width, height, game) = ExportedGame.ReadPng( File.ReadAllBytes( frames[0] ) );
			var (_, _, notice) = ExportedGame.ReadPng( File.ReadAllBytes( frames[1] ) );
			int Brightest( byte[] rgba, int x, int y ) => Enumerable.Range( 0, 3 ).Max( i => rgba[(height * y / 100 * width + width * x / 100) * 4 + i] );
			Assert.IsTrue( Brightest( notice, 50, 80 ) < Brightest( game, 50, 80 ) / 2, $"The notice doesn't dim the game: {Brightest( notice, 50, 80 )} over {Brightest( game, 50, 80 )}" );
		}
		finally
		{
			foreach ( var frame in frames ) File.Delete( frame );
			try { Directory.Delete( folder, true ); } catch ( IOException ) { } catch ( UnauthorizedAccessException ) { }
		}
	}

	[TestMethod, Timeout( 300_000 )]
	public void TheSettingsOpenOverTheGameWithoutThePlatformsPagesAndSaveWhatIsSet()
	{
		var folder = Path.Combine( Path.GetTempPath(), "frtbox-client-tests", Guid.NewGuid().ToString( "N" ) );
		try
		{
			using var client = GameProcess.Player( "client", Client.CopyTemplate( "game.minimal", folder ), GameProcess.FreeTcpPort(), mcp: true );
			var answer = client.WaitForScript( Settings, x => x != "starting", TimeSpan.FromSeconds( 240 ) );
			Assert.IsTrue( answer?.StartsWith( '{' ) ?? false, $"The client never answered: {answer} {client.LastError}\n{client.Output}" );

			var result = JsonNode.Parse( answer )!;
			Assert.IsFalse( result["openAtStart"]!.GetValue<bool>(), $"The settings were open before they were asked for: {answer}" );
			Assert.IsTrue( result["open"]!.GetValue<bool>(), $"The settings didn't open: {answer}\n{client.Output}" );
			Assert.AreEqual( "controls", result["page"]!.GetValue<string>(), $"The settings didn't open on the page asked for: {answer}" );
			Assert.AreEqual( "display,graphics,audio,controls,keybinds,game,developer", result["pages"]!.GetValue<string>(), answer );
			foreach ( var row in new[] { "game.streamer", "dev.benchmark", "display.fps_menu", "audio.menu_music" } )
				Assert.IsFalse( result["rows"]!.GetValue<string>().Split( ',' ).Contains( row ), $"A row of the platform's is shown: {row}" );
			var before = result["before"]!.GetValue<string>();
			Assert.AreNotEqual( before, result["saved"]!.GetValue<string>(), $"Saving the row didn't set what the engine reads: {answer}" );
			Assert.AreEqual( before, result["restored"]!.GetValue<string>(), $"The setting wasn't put back as it was found: {answer}" );
			Assert.IsTrue( result["closed"]!.GetValue<bool>(), $"Escape didn't close the settings: {answer}" );
		}
		finally
		{
			try { Directory.Delete( folder, true ); } catch ( IOException ) { } catch ( UnauthorizedAccessException ) { }
		}
	}
}
