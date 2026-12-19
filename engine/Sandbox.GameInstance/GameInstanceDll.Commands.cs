using System;

namespace Sandbox;

internal partial class GameInstanceDll
{
	[ConCmd( "map", ConVarFlags.Protected | ConVarFlags.Admin, Help = "Load a map or scene, by path, Workshop ID or workshop://{id} - maplist lists them" )]
	[ConCmdAttribute.AutoCompleteProvider<MapList.AutoComplete>]
	public static async Task LoadMap( string target )
	{
		if ( !Game.IsPlaying || IGameInstance.Current is null )
		{
			Log.Info( "Cannot change map while the game is not playing!" );
			return;
		}

		var options = new SceneLoadOptions();
		var valid = ulong.TryParse( target, out var id ) ? options.SetScene( id ) : options.SetScene( target );
		if ( !valid ) return;

		using var scope = GlobalContext.GameScope();
		await Game.ChangeSceneAsync( options );
	}

	[ConCmd( "game", ConVarFlags.Protected, Help = "Play a game" )]
	public static async Task StartGame( string gameIdent, string mapIdent = null )
	{
		// We don't want to open games in the editor
		if ( Application.IsEditor )
			return;

		// The client runs until its game is over, and this start is part of it (Frtbox.GameClient)
		using var launching = Frtbox.GameClient.Launching();

		Api.Activity.GameRequested( new( "console", gameIdent ), replace: false );

		// A project on disk launches directly, on a dedicated server, under local automation and in the game (offline, no package to fetch)
		if ( gameIdent.EndsWith( ".sbproj", StringComparison.OrdinalIgnoreCase ) )
		{
			await Project.InitializeBuiltIn( false );

			var project = await Project.AddGameFromFile( gameIdent );

			if ( project is null )
			{
				Log.Error( $"Unable to load {gameIdent}" );
				return;
			}

			project.IsServerProject = Application.IsDedicatedServer;
			gameIdent = project.Package.FullIdent;
		}

		Log.Info( $"Loading game '{gameIdent}'" );

		LaunchArguments.Map = mapIdent;

		if ( LaunchArguments.Map is not null )
		{
			Log.Info( $" with map: '{LaunchArguments.Map}'" );
		}

		LoadingScreen.IsVisible = true;
		LoadingScreen.Media = null;
		LoadingScreen.Title = null;

		await Current.LoadGamePackageAsync( gameIdent, GameLoadingFlags.Host, default );
	}
}
