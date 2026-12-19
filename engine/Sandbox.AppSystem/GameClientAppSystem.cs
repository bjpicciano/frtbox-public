using Sandbox.Diagnostics;
using Sandbox.Engine;
using System;
using System.IO;
using System.Text.Json;

namespace Sandbox;

// f&rtbox's game client: runs only the game its command line names, as an exported game does. Its menu host (game/addons/menu) is the developer console, the overlays a game draws on, the settings and a pause menu of ours, not a platform menu.
public class GameClientAppSystem : AppSystem
{
	public const string NoGameMessage = "No game to run: start the client with +game <path to the project's .sbproj> (or +connect <address> to join a server, or -joinlocal to join a session on this machine), or open the project in the editor.";

	public static bool HasGameToRun => Utility.CommandLine.HasSwitch( "game" ) || Utility.CommandLine.HasSwitch( "connect" ) || Utility.CommandLine.HasSwitch( "joinlocal" );

	public static int ReportNoGame()
	{
		new Logger( "GameClient" ).Error( NoGameMessage );
		return 1;
	}

	// Covers the moments between one stage of a start and the next
	static readonly TimeSpan IdleGrace = TimeSpan.FromSeconds( 2 );

	bool hadGame;
	bool reportedEnd;
	RealTimeSince sinceBusy;
	Package titled;

	public override void Init()
	{
		LoadSteamDll();
		TestSystemRequirements();

		base.Init();

		StartClient();
	}

	protected void StartClient( string commandLine = null )
	{
		CreateMenu();
		CreateGame( deferPreJit: true );

		var createInfo = new AppSystemCreateInfo()
		{
			WindowTitle = ProjectTitle( Utility.CommandLine.GetSwitch( "game", null ) ) ?? "",
			Flags = AppSystemFlags.IsGameApp
		};

		InitGame( createInfo, commandLine );
		sinceBusy = 0;
	}

	protected override bool RunFrame()
	{
		if ( !base.RunFrame() ) return false;

		var package = Application.GamePackage;
		if ( package is not null && package != titled )
		{
			titled = package;
			SetWindowTitle( package.Title );
		}

		// A load that failed leaves its instance current and still loading, for a platform menu behind it to close; a load in progress keeps the client busy through the launch, the loading screen or the connection.
		// A startup scene whose own load threw once its objects were in never finishes loading its instance either, but plays; a failed start leaves an empty scene.
		var running = IGameInstance.Current is { } game && (!game.IsLoading || Game.ActiveScene is { IsValid: true, IsLoading: false, Children.Count: > 0 });
		hadGame |= running;

		// A notice of why the game ended stays up until it is answered, which an unattended run never does
		var waitingOnAnswer = Sandbox.Modals.IModalSystem.Current?.IsModalOpen == true && Frtbox.GameClient.PersonThere();
		if ( running || Frtbox.GameClient.IsLaunching || LoadingScreen.IsVisible || Networking.IsActive || Networking.IsJoining || waitingOnAnswer )
		{
			sinceBusy = 0;
			return true;
		}

		if ( sinceBusy < IdleGrace.TotalSeconds ) return true;

		if ( !reportedEnd )
		{
			reportedEnd = true;
			if ( hadGame )
			{
				log.Info( "The game has closed, so the client is quitting." );
			}
			else
			{
				log.Error( "The game didn't start (the log above says why), so the client is quitting." );
				Environment.ExitCode = 1;
			}
		}

		return false;
	}

	static string ProjectTitle( string path )
	{
		path = path?.Trim().Trim( '"' );
		if ( string.IsNullOrEmpty( path ) || !path.EndsWith( ".sbproj", StringComparison.OrdinalIgnoreCase ) ) return null;

		try
		{
			using var document = JsonDocument.Parse( File.ReadAllText( path ) );
			return document.RootElement.TryGetProperty( "Title", out var title ) && title.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace( title.GetString() )
				? title.GetString()
				: Path.GetFileName( Path.GetDirectoryName( Path.GetFullPath( path ) ) );
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException )
		{
			return null;
		}
	}
}
