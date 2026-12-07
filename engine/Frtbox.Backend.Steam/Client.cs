using System;
using System.IO;
using Frtbox.Backend.Bindings;
using Frtbox.Backend.Core;
using Frtbox.Backend.Steam.Native;

namespace Frtbox.Backend.Steam;

internal static unsafe class Client
{
	static readonly object Sync = new();
	static volatile int state; // 0 not decided, 1 running, 2 off
	static bool dedicatedSaid;

	public static IntPtr User, Friends, Utils, Apps, Matchmaking, MatchmakingServers, Sockets, Messages, Inventory, Screenshots;
	public static int Pipe;

	public static bool Ensure() => state == 1 || (state == 0 && Start());

	public static bool IsRunning => state == 1;

	static bool Start()
	{
		lock ( Sync )
		{
			if ( state != 0 ) return state == 1;

			// The game server API loads a steamclient without the user's interfaces, so SteamAPI_Init fails there (no SteamUser023).
			if ( Server.IsRunning ) return false;

			// A dedicated server is never a Steam user: answering the engine's early client API calls would sign the machine's Steam account in as our app.
			if ( AppSystemDict.Current?.DedicatedServer == true || Sandbox.Application.IsDedicatedServer )
			{
				if ( !dedicatedSaid )
				{
					dedicatedSaid = true;
					NoInventory();
				}

				return false;
			}

			var reason = SteamPolicy.WhyOffHere();
			if ( reason is not null )
			{
				state = 2;
				SteamLog.Info( SteamPolicy.Off( "Steam client API", reason ) );
				NoInventory();
				return false;
			}

			if ( !Library.Load() )
			{
				state = 2;
				SteamLog.Warning( $"Running without Steam: {Library.Description}" );
				NoInventory();
				return false;
			}

			var appId = AppId.Apply();

			var error = stackalloc byte[1024];
			error[0] = 0;
			int result;
			using ( var versions = new Utf8( Api.ClientInterfaceVersions ) )
			{
				result = Api.SteamInternal_SteamAPI_Init( versions.Ptr, error );
			}

			if ( result != 0 )
			{
				state = 2;
				var why = result switch { 2 => "Steam is not running", 3 => "the Steam client is older than SDK " + Api.SdkVersion, _ => "init failed" };
				SteamLog.Warning( $"Running without Steam: {why} ({Utf8.Read( error, 1024 )}) - app {appId}" );
				NoInventory();
				return false;
			}

			Dispatch.EnableManualDispatch();
			Pipe = Api.SteamAPI_GetHSteamPipe();
			User = Api.SteamUser();
			Friends = Api.SteamFriends();
			Utils = Api.SteamUtils();
			Apps = Api.SteamApps();
			Matchmaking = Api.SteamMatchmaking();
			MatchmakingServers = Api.SteamMatchmakingServers();
			Sockets = Api.SteamNetworkingSockets();
			Messages = Api.SteamNetworkingMessages();
			Inventory = Api.SteamInventory();
			Screenshots = Api.SteamScreenshots();

			state = 1;
			SteamLog.Info( $"Steam client API up: app {Api.Utils_GetAppID( Utils )}, user {Api.User_GetSteamID( User )}, SDK {Api.SdkVersion} ({Library.Description})" );

			if ( Inventory != IntPtr.Zero ) Api.Inv_LoadItemDefinitions( Inventory );
			return true;
		}
	}

	// The engine's start waits up to five seconds for item definitions: without the client API, say at once that there are none.
	static void NoInventory()
	{
		try { ManagedCall.Callbacks.InventoryDefinitionsUpdated( IntPtr.Zero, 0 ); }
		catch ( Exception e ) { SteamLog.Warning( $"Couldn't report that no item definitions will come: {e.Message}" ); }
	}

	public static void Shutdown()
	{
		lock ( Sync )
		{
			if ( state != 1 ) return;
			state = 2;

			ServerLists.ReleaseAll();
			Networking.DisableDebugOutput();
			User = Friends = Utils = Apps = Matchmaking = MatchmakingServers = Sockets = Messages = Inventory = Screenshots = IntPtr.Zero;
			if ( !InFlight.Drain( TimeSpan.FromSeconds( 2 ) ) ) SteamLog.Warning( $"{InFlight.Count} Steam calls still running at shutdown" );
			Api.SteamAPI_Shutdown();
			SteamLog.Info( "Steam client API shut down" );
		}
	}
}

internal static class AppId
{
	public const uint Development = 480;
	// Facepunch's s&box app id: never ours to run as, whoever sets it.
	public const uint Reserved = 590830;

	static uint resolved;

	public static uint Apply()
	{
		if ( resolved != 0 ) return resolved;

		string file = null;
		try
		{
			var path = Path.Combine( Environment.CurrentDirectory, "steam_appid.txt" );
			if ( File.Exists( path ) ) file = File.ReadAllText( path );
		}
		catch ( IOException ) { }
		catch ( UnauthorizedAccessException ) { }

		var app = AppSystemDict.Current?.SteamAppId is uint fromDict && fromDict != 0 ? fromDict : (uint)Sandbox.Application.AppId;
		var (id, source, ignored) = Resolve( Environment.GetEnvironmentVariable( "SteamAppId" ), file, app );
		foreach ( var from in ignored ) SteamLog.Warning( $"Ignoring Steam app id {Reserved} from {from}: it belongs to another product, not ours to run as" );

		resolved = id;
		// Where steam_api reads them: off Windows that is libc's environment, which .NET's own copy doesn't reach
		SteamPolicy.SetNative( "SteamAppId", id.ToString() );
		SteamPolicy.SetNative( "SteamGameId", id.ToString() );
		if ( Sandbox.Application.AppId != id ) Sandbox.Application.AppId = id;
		SteamLog.Info( $"Steam app id {id} (from {source})" );
		return id;
	}

	public static (uint Id, string Source, string[] Ignored) Resolve( string environment, string appIdFile, uint application )
	{
		var ignored = new System.Collections.Generic.List<string>();
		foreach ( var (text, source) in new[] { (environment, "the SteamAppId environment variable"), (appIdFile, "steam_appid.txt"), (application.ToString(), "Application.AppId") } )
		{
			if ( !uint.TryParse( text?.Trim(), out var id ) || id == 0 ) continue;
			if ( id == Reserved ) { ignored.Add( source ); continue; }
			return (id, source, [.. ignored]);
		}

		return (Development, "the development default", [.. ignored]);
	}
}
