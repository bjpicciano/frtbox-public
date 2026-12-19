using Sandbox;
using Sandbox.Network;
using Sandbox.SteamApi;
using System.Diagnostics;
using System.Text;
using System.Threading;

namespace Frtbox.Test.Steam;

public static class Peer
{
	static readonly Stopwatch clock = Stopwatch.StartNew();

	public static int Run( string[] args )
	{
		if ( args.Length == 0 ) return 2;

		try
		{
			// Managed Steam helpers (ServerList, lobbies) assert they run on the engine's main thread
			ThreadSafe.MarkMainThread();

			// Names our engine for the upstream code that reads FACEPUNCH_ENGINE, as the other test hosts do
			var game = Frtbox.EngineLocation.Adopt() ?? throw new Exception( $"{Frtbox.EngineLocation.Variable} not set" );
			NetCore.InitializeInterop( game );

			return args[0] switch
			{
				"identity" => Identity(),
				"sockets-server" => SocketsServer( int.Parse( args[1] ) ),
				"sockets-client" => SocketsClient( args[1] ),
				_ => throw new ArgumentException( $"unknown scenario {args[0]}" ),
			};
		}
		catch ( Exception e )
		{
			Report( "error", e.ToString().ReplaceLineEndings( " | " ) );
			return 1;
		}
		finally
		{
			Shutdown();
		}
	}

	static void Report( string key, object value = null ) => Console.Out.WriteLine( $"@{key} {value}".TrimEnd() );

	static void Pump() => SteamNative.Runtime.RunCallbacks();

	static bool PumpUntil( Func<bool> condition, double seconds )
	{
		var end = clock.Elapsed.TotalSeconds + seconds;
		while ( clock.Elapsed.TotalSeconds < end )
		{
			Pump();
			if ( condition() ) return true;
			Thread.Sleep( 10 );
		}
		return condition();
	}

	static bool StartClient()
	{
		if ( !SteamNative.User.IsAvailable() )
		{
			Report( "nosteam", "the Steam client API did not start (see the Steam log lines above)" );
			return false;
		}

		SteamClient.Init();
		return true;
	}

	// Certificate checks need Steam's network config and relays
	static void WaitForNetwork()
	{
		var started = clock.Elapsed.TotalSeconds;
		SteamNative.NetworkingSockets.Initialize( 30, false );
		var ready = PumpUntil( () => SteamNative.NetworkingUtils.GetRelayNetworkStatus( out _ ) == SteamNetworkingAvailability.Current, 30 );
		Report( "network", $"{SteamNative.NetworkingUtils.GetRelayNetworkStatus( out var detail )} after {clock.Elapsed.TotalSeconds - started:0.0}s {(ready ? "" : detail)}" );
	}

	static void Shutdown()
	{
		try
		{
			if ( SteamClient.IsValid ) SteamClient.Cleanup();
			Managed.SandboxEngine.NativeInterop.Free();
		}
		catch ( Exception e )
		{
			Report( "shutdown-error", e.Message );
		}
	}

	static int Identity()
	{
		if ( !StartClient() ) return 0;

		Report( "steamid", SteamNative.User.GetSteamId() );
		Report( "loggedon", SteamNative.User.IsLoggedOn() );
		Report( "name", SteamNative.Friends.GetPersonaName() );
		Report( "appid", Application.AppId );
		Report( "identity", SteamNative.NetworkingSockets.GetIdentity() );
		SteamNative.Utils.InitFilterText();
		Report( "filtered", SteamNative.Utils.FilterText( TextFilteringContext.Chat, SteamNative.User.GetSteamId(), "hello there" ) );

		var ticket = SteamNative.Auth.GetTicket( 0, out var handle );
		Report( "ticket", ticket?.Length ?? 0 );
		SteamNative.Auth.CancelTicket( handle );

		Report( "relay", SteamNative.NetworkingUtils.GetRelayNetworkStatus( out var relayDetail ) + " " + relayDetail );
		return 0;
	}

	sealed class Listener : SteamNetwork.Socket
	{
		internal Listener( HSteamListenSocket handle ) => InitHandle( handle );

		internal uint Id => handle.Id;
	}


	static unsafe List<string> Receive( HSteamNetConnection connection )
	{
		var batch = stackalloc nint[16];
		var count = SteamNative.NetworkingSockets.ReceiveMessagesOnConnection( connection, (nint)batch, 16 );
		var received = new List<string>();
		for ( int i = 0; i < count; i++ )
		{
			var data = SteamNative.NetworkingMessages.GetMessageData( batch[i], out var size, out _, out _ );
			received.Add( Encoding.UTF8.GetString( (byte*)data, size ) );
		}
		if ( count > 0 ) SteamNative.NetworkingMessages.ReleaseMessages( (nint)batch, count );
		return received;
	}

	static unsafe void Send( HSteamNetConnection connection, string text )
	{
		var bytes = Encoding.UTF8.GetBytes( text );
		var message = SteamNative.NetworkingUtils.AllocateMessage( connection, bytes, NetFlags.Reliable );
		long result = 0;
		SteamNative.NetworkingSockets.SendMessages( (nint)(&message), 1, (nint)(&result) );
	}

	static int SocketsServer( int port )
	{
		if ( !StartClient() ) return 0;

		Networking.System = new NetworkSystem( "steam test server", null );
		WaitForNetwork();

		var handle = SteamNative.NetworkingSockets.CreateListenSocketIP( port );
		var listener = new Listener( handle );
		if ( !listener.IsValid ) { Report( "error", "no listen socket" ); return 1; }

		Report( "listening", SteamNative.NetworkingSockets.GetListenSocketAddress( handle ) );

		var pongs = 0;
		var done = PumpUntil( () =>
		{
			foreach ( var id in listener.Connections.Keys )
			{
				var connection = new HSteamNetConnection { Id = id };
				foreach ( var text in Receive( connection ) )
				{
					if ( text.StartsWith( "ping:" ) ) { Send( connection, "pong:" + text[5..] ); pongs++; }
					if ( text == "bye" ) return true;
				}
			}
			return false;
		}, 60 );

		Report( "pongs", pongs );
		PumpUntil( () => false, 0.5 );
		listener.Dispose();
		Networking.System = null;
		return done ? 0 : 1;
	}

	static unsafe int SocketsClient( string target )
	{
		if ( !StartClient() ) return 0;
		WaitForNetwork();

		var connection = SteamNative.NetworkingSockets.ConnectByIPAddress( target );
		if ( connection.Id == 0 ) { Report( "error", $"ConnectByIPAddress( {target} ) returned k_HSteamNetConnection_Invalid" ); return 1; }

		const int count = 5;
		for ( int i = 0; i < count; i++ ) Send( connection, $"ping:{i}" );

		var pongs = new HashSet<string>();
		var ok = PumpUntil( () =>
		{
			foreach ( var text in Receive( connection ) )
				if ( text.StartsWith( "pong:" ) ) pongs.Add( text );
			return pongs.Count == count || ConnectionEnded( connection );
		}, 30 ) && pongs.Count == count;

		var stats = SteamNative.NetworkingSockets.GetConnectionStats( connection );
		Report( "ping", stats.Ping );
		Report( "state", ConnectionDescription( connection ) );

		if ( ok ) Send( connection, "bye" );
		PumpUntil( () => false, 0.5 );
		SteamNative.NetworkingSockets.CloseConnection( connection, 0, "done" );
		Report( "pongs", pongs.Count );
		return ok ? 0 : 1;
	}

	static unsafe bool ConnectionEnded( HSteamNetConnection connection )
	{
		var info = stackalloc byte[Frtbox.Backend.Steam.Native.NetConnectionInfo.Size];
		if ( Frtbox.Backend.Steam.Native.Api.Ns_GetConnectionInfo( Frtbox.Backend.Steam.Networking.Sockets, connection.Id, info ) == 0 ) return true;
		var state = new Frtbox.Backend.Steam.Native.NetConnectionInfo( info ).State;
		return state == 4 || state == 5;
	}

	static unsafe string ConnectionDescription( HSteamNetConnection connection )
	{
		var buffer = stackalloc byte[Frtbox.Backend.Steam.Native.NetConnectionInfo.Size];
		if ( Frtbox.Backend.Steam.Native.Api.Ns_GetConnectionInfo( Frtbox.Backend.Steam.Networking.Sockets, connection.Id, buffer ) == 0 ) return "closed";
		var info = new Frtbox.Backend.Steam.Native.NetConnectionInfo( buffer );
		return $"{(ConnectionState)info.State} end {info.EndReason} '{info.EndDebug}' {info.Description}";
	}
}
