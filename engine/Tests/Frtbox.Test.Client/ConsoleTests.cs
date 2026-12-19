using System.Text.Json.Nodes;

namespace Frtbox.Test.Client;

[TestClass]
public class ConsoleTests
{
	// Keys and text go in where SDL's do, so F2 runs its binding and the console's entry takes what is typed.
	const string Drive = """
		if ( Game.ActiveScene is not { IsLoading: false } || LoadingScreen.IsVisible ) return "starting";

		var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
		var engine = typeof( Game ).Assembly;
		var router = engine.GetType( "Sandbox.Engine.InputRouter" );
		// The loading screen fades out over the game's first frames
		if ( (bool)engine.GetType( "Sandbox.StandaloneLoadingScreen" ).GetProperty( "IsShowing", flags ).GetValue( null ) ) return "starting";
		var developerMode = AppDomain.CurrentDomain.GetAssemblies().Select( x => x.GetType( "Sandbox.UI.Dev.DeveloperMode" ) ).First( x => x is not null ).GetProperty( "Open" );

		void Key( string name )
		{
			var code = Enum.Parse( Type.GetType( "NativeEngine.ButtonCode, Sandbox.System" ), name );
			foreach ( var down in new[] { true, false } ) router.GetMethod( "OnKey", flags ).Invoke( null, new object[] { code, code, down, false } );
		}

		async Task<string> Frame()
		{
			var path = (string)engine.GetType( "Sandbox.ScreenshotService" ).GetMethod( "RequestCapture", flags ).Invoke( null, null );
			await Task.Delay( 1500 );
			return System.IO.Path.GetFullPath( path );
		}

		var game = await Frame();
		Key( "KEY_F2" );
		await Task.Delay( 700 );
		var opened = (bool)developerMode.GetValue( null );
		var console = await Frame();

		foreach ( var character in "engine_diagnostics 1" ) router.GetMethod( "OnText", flags ).Invoke( null, new object[] { character.ToString() } );
		await Task.Delay( 300 );
		Key( "KEY_ENTER" );
		await Task.Delay( 700 );
		var ran = ConsoleSystem.GetValue( "engine_diagnostics" );

		Key( "KEY_F2" );
		await Task.Delay( 700 );
		return System.Text.Json.JsonSerializer.Serialize( new { game, console, opened, ran, closed = !(bool)developerMode.GetValue( null ) } );
		""";

	[TestMethod, Timeout( 300_000 )]
	public void F2OpensTheConsoleOverTheGameAndItRunsATypedCommand()
	{
		var folder = Path.Combine( Path.GetTempPath(), "frtbox-client-tests", Guid.NewGuid().ToString( "N" ) );
		string[] frames = [];
		try
		{
			using var client = GameProcess.Player( "client", Client.CopyTemplate( "game.minimal", folder ), GameProcess.FreeTcpPort(), mcp: true );
			var answer = client.WaitForScript( Drive, x => x != "starting", TimeSpan.FromSeconds( 240 ) );
			Assert.IsTrue( answer?.StartsWith( '{' ) ?? false, $"The client never answered: {answer} {client.LastError}\n{client.Output}" );

			var result = JsonNode.Parse( answer )!;
			frames = [result["game"]!.GetValue<string>(), result["console"]!.GetValue<string>()];
			Assert.IsTrue( result["opened"]!.GetValue<bool>(), $"F2 didn't open the console: {answer}\n{client.Output}" );
			Assert.AreEqual( "True", result["ran"]!.GetValue<string>(), $"The command typed into the console didn't run: {answer}\n{client.Output}" );
			Assert.IsTrue( result["closed"]!.GetValue<bool>(), $"F2 didn't close the console: {answer}" );

			// The console's window covers this point of the frame at any size, and its log is near black where the game's ground is not
			var (width, height, game) = ExportedGame.ReadPng( File.ReadAllBytes( frames[0] ) );
			var (_, _, console) = ExportedGame.ReadPng( File.ReadAllBytes( frames[1] ) );
			var at = (height * 35 / 100 * width + width * 30 / 100) * 4;
			int Brightest( byte[] rgba ) => Math.Max( rgba[at], Math.Max( rgba[at + 1], rgba[at + 2] ) );
			Assert.IsTrue( Brightest( console ) < 40 && Brightest( game ) > 60, $"The console isn't drawn over the game: {Brightest( console )} over {Brightest( game )}" );
		}
		finally
		{
			foreach ( var frame in frames ) File.Delete( frame );
			try { Directory.Delete( folder, true ); } catch ( IOException ) { } catch ( UnauthorizedAccessException ) { }
		}
	}
}
