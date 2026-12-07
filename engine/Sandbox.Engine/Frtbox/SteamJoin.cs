using Sandbox;
using Sandbox.Engine;

namespace Frtbox;

// Steam's join requests, which upstream answers in its platform menu (Sandbox.Menu/SteamCallbacks.cs). f&rtbox answers them here in every process: a headless run has no menu host, and ours has no platform.
internal static class SteamJoin
{
	internal static void GameRequested( string connect )
	{
		var target = connect?.Split( ' ', StringSplitOptions.RemoveEmptyEntries ).LastOrDefault();
		if ( string.IsNullOrEmpty( target ) ) return;

		Api.Activity.GameRequested( new( "invite" ) );
		Networking.Connect( target );
	}

	internal static void LobbyRequested( ulong lobbyId )
	{
		Api.Activity.GameRequested( new( "invite" ) );
		Networking.Connect( lobbyId );
	}

	[ConCmd( "connect_lobby", ConVarFlags.Protected, Help = "Join a Steam lobby by its id, as an accepted invite does" )]
	internal static void ConnectLobby( string lobbyId )
	{
		if ( !ulong.TryParse( lobbyId, out var id ) )
		{
			Log.Warning( $"connect_lobby: '{lobbyId}' isn't a lobby id" );
			return;
		}

		LobbyRequested( id );
	}
}
