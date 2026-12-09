using System;
using Frtbox.Backend.Bindings;
using Frtbox.Backend.Steam.Native;

namespace Frtbox.Backend.Steam;

internal static unsafe class Server
{
	static readonly object Sync = new();
	static volatile bool running;

	public static IntPtr GameServer, Sockets, Messages, Utils, Ugc, Inventory;
	public static int Pipe;

	public static bool IsRunning => running;

	public static string ModDir { get; set; } = "frtbox";

	// Managed code sets the advertisement before it initialises the server, so it is kept and applied whenever the server comes up.
	static string serverName = "", mapName = "", tags = "", description = "f&rtbox";
	static int maxPlayers;
	static bool passwordProtected, dedicated, advertise;

	public static void Initialize( int gamePort, int queryPort, string version )
	{
		lock ( Sync )
		{
			if ( running ) return;

			if ( SteamPolicy.WhyOffHere() is { } reason )
			{
				SteamLog.Info( SteamPolicy.Off( "Steam game server", reason ) );
				return;
			}

			if ( !Library.Load() )
			{
				SteamLog.Warning( $"No Steam game server: {Library.Description}" );
				return;
			}

			var appId = AppId.Apply();
			var error = stackalloc byte[1024];
			error[0] = 0;
			int result;

			// eServerModeAuthentication: Steam authenticates players and lists the server; there is no VAC to enable
			using ( var v = new Utf8( string.IsNullOrEmpty( version ) ? "1.0.0.0" : version ) )
			using ( var versions = new Utf8( Api.GameServerInterfaceVersions ) )
			{
				result = Api.SteamInternal_GameServer_Init_V2( 0, (ushort)gamePort, (ushort)queryPort, 2, v.Ptr, versions.Ptr, error );
			}

			if ( result != 0 )
			{
				SteamLog.Warning( $"Steam game server init failed on ports {gamePort}/{queryPort}: {Utf8.Read( error, 1024 )} (result {result})" );
				return;
			}

			Dispatch.EnableManualDispatch();
			Pipe = Api.SteamGameServer_GetHSteamPipe();
			GameServer = Api.SteamGameServer();
			Sockets = Api.SteamGameServerNetworkingSockets();
			Messages = Api.SteamGameServerNetworkingMessages();
			Utils = Api.SteamGameServerUtils();
			Ugc = Api.SteamGameServerUGC();
			Inventory = Api.SteamGameServerInventory();
			running = true;

			using ( var product = new Utf8( appId.ToString() ) )
			using ( var modDir = new Utf8( ModDir ) )
			{
				Api.Gs_SetProduct( GameServer, product.Ptr );
				Api.Gs_SetModDir( GameServer, modDir.Ptr );
			}

			Apply();
			Networking.ApplyGlobalConfig();

			// The certificate clients check comes after logon; start asking for it now
			Api.Ns_InitAuthentication( Sockets );
			SteamLog.Info( $"Steam game server up: app {appId}, game port {gamePort}, query port {(queryPort == 0xffff ? "shared" : queryPort.ToString())}" );
		}
	}

	public static void Shutdown()
	{
		lock ( Sync )
		{
			if ( !running ) return;
			running = false;
			GameServer = Sockets = Messages = Utils = Ugc = Inventory = IntPtr.Zero;
			if ( !InFlight.Drain( TimeSpan.FromSeconds( 2 ) ) ) SteamLog.Warning( $"{InFlight.Count} Steam calls still running at game server shutdown" );
			Api.SteamGameServer_Shutdown();
			SteamLog.Info( "Steam game server shut down" );
		}
	}

	static void Apply()
	{
		if ( !running ) return;

		Api.Gs_SetDedicatedServer( GameServer, dedicated ? (byte)1 : (byte)0 );
		SetString( Api.Gs_SetGameDescription, description );
		SetString( Api.Gs_SetServerName, serverName );
		SetString( Api.Gs_SetMapName, mapName );
		SetString( Api.Gs_SetGameTags, tags );
		Api.Gs_SetMaxPlayerCount( GameServer, maxPlayers );
		Api.Gs_SetBotPlayerCount( GameServer, 0 );
		Api.Gs_SetPasswordProtected( GameServer, passwordProtected ? (byte)1 : (byte)0 );
		Api.Gs_SetAdvertiseServerActive( GameServer, advertise ? (byte)1 : (byte)0 );
	}

	static void SetString( delegate* unmanaged< IntPtr, byte*, void > set, string value )
	{
		using var s = new Utf8( value ?? "" );
		set( GameServer, s.Ptr );
	}

	public static void Update( string name = null, string map = null, string gameTags = null, string gameDescription = null, int? players = null, bool? password = null, bool? isDedicated = null, bool? heartbeat = null )
	{
		lock ( Sync )
		{
			serverName = name ?? serverName;
			mapName = map ?? mapName;
			tags = gameTags ?? tags;
			description = gameDescription ?? description;
			maxPlayers = players ?? maxPlayers;
			passwordProtected = password ?? passwordProtected;
			dedicated = isDedicated ?? dedicated;
			advertise = heartbeat ?? advertise;
			Apply();
		}
	}
}

internal sealed unsafe class GameServerProvider : IGameServerStatic
{
	bool IGameServerStatic.IsAvailable() => Server.IsRunning;

	void IGameServerStatic.Initialize( int gamePort, int queryPort, string serverVersion ) => Server.Initialize( gamePort, queryPort, serverVersion );
	void IGameServerStatic.Shutdown() => Server.Shutdown();

	void IGameServerStatic.SetServerName( string name ) => Server.Update( name: name );
	void IGameServerStatic.SetMapName( string name ) => Server.Update( map: name );
	void IGameServerStatic.SetGameTags( string tags ) => Server.Update( gameTags: tags );
	void IGameServerStatic.SetAdvertiseServerActive( bool heartbeats ) => Server.Update( heartbeat: heartbeats );
	void IGameServerStatic.SetPasswordProtected( bool passwordProtected ) => Server.Update( password: passwordProtected );
	void IGameServerStatic.ConfigureDedicatedServer( string description ) => Server.Update( gameDescription: description, isDedicated: true );

	void IGameServerStatic.SetAdvertisement( string description, string name, string map, int maxPlayers, bool passwordProtected, string tags )
		=> Server.Update( name, map, tags, description, maxPlayers, passwordProtected );

	void IGameServerStatic.LogOn( string token )
	{
		if ( !Server.IsRunning ) return;

		if ( string.IsNullOrWhiteSpace( token ) )
		{
			Api.Gs_LogOnAnonymous( Server.GameServer );
			return;
		}

		using var t = new Utf8( token );
		Api.Gs_LogOn( Server.GameServer, t.Ptr );
	}

	void IGameServerStatic.LogOff()
	{
		if ( Server.IsRunning ) Api.Gs_LogOff( Server.GameServer );
	}

	bool IGameServerStatic.IsLoggedOn() => Server.IsRunning && Api.Gs_BLoggedOn( Server.GameServer ) != 0;

	ulong IGameServerStatic.GetSteamId() => Server.IsRunning ? Api.Gs_GetSteamID( Server.GameServer ) : 0;

	string IGameServerStatic.GetPublicIP()
	{
		if ( !Server.IsRunning ) return "";

		var ip = Api.Gs_GetPublicIP( Server.GameServer );
		if ( ip.Type != 0 || ip.IPv4 == 0 ) return "";

		// m_unIPv4 is in host order
		var v = ip.IPv4;
		return $"{v >> 24}.{(v >> 16) & 0xff}.{(v >> 8) & 0xff}.{v & 0xff}";
	}
}
