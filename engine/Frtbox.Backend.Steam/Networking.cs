using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Frtbox.Backend.Bindings;
using Frtbox.Backend.Steam.Native;
using Sandbox.Network;
using Sandbox.SteamApi;

namespace Frtbox.Backend.Steam;

// Called from the networking thread; Steam's sockets interface is thread safe.
internal sealed unsafe class Networking : INetworkingSocketsStatic, INetworkingUtilsStatic
{
	const int ConfigTimeoutConnected = 25;
	const int ConfigFakePacketLossSend = 2;
	const int ConfigFakePacketLagSend = 4;
	const int ConfigSendRateMin = 10;
	const int ConfigSendRateMax = 11;
	const int ConnectionEndAppGeneric = 1000;

	static int connectionTimeoutSeconds;
	static volatile bool debugOutput;

	public static IntPtr Sockets => Server.IsRunning ? Server.Sockets : Client.Ensure() ? Client.Sockets : IntPtr.Zero;

	public static IntPtr Utils => Server.IsRunning || Client.Ensure() ? Api.SteamNetworkingUtils() : IntPtr.Zero;

	public static int SendFlags( Sandbox.NetFlags flags )
	{
		var reliable = (flags & Sandbox.NetFlags.Reliable) != 0;
		var result = reliable ? 8 : 0;
		if ( (flags & Sandbox.NetFlags.SendImmediate) != 0 ) result |= 1; // NoNagle
		if ( !reliable && (flags & Sandbox.NetFlags.DiscardOnDelay) != 0 ) result |= 4; // NoDelay
		return result;
	}

	public static void ApplyGlobalConfig()
	{
		var utils = Api.SteamNetworkingUtils();
		if ( utils == IntPtr.Zero ) return;

		if ( connectionTimeoutSeconds > 0 ) Api.Nu_SetGlobalConfigValueInt32( utils, ConfigTimeoutConnected, connectionTimeoutSeconds * 1000 );
		if ( debugOutput ) Api.Nu_SetDebugOutputFunction( utils, 5, &OnDebugOutput ); // k_ESteamNetworkingSocketsDebugOutputType_Msg
	}

	public static void DisableDebugOutput()
	{
		if ( !debugOutput ) return;
		var utils = Api.SteamNetworkingUtils();
		if ( utils != IntPtr.Zero ) Api.Nu_SetDebugOutputFunction( utils, 0, null );
	}

	[UnmanagedCallersOnly]
	static void OnDebugOutput( int level, byte* message )
	{
		try
		{
			ManagedCall.Callbacks.NetworkingDebugOutput( level, Utf8.Read( message ) );
		}
		catch
		{
			// Steam's thread: nothing may escape
		}
	}

	// Turned into the managed calls native s&box made for it.
	public static void OnConnectionStatusChanged( bool server, uint connection, NetConnectionInfo info, int oldState )
	{
		var sockets = server ? Server.Sockets : Client.Sockets;
		if ( sockets == IntPtr.Zero ) return;

		var listen = new HSteamListenSocket { Id = info.ListenSocket };
		var conn = new HSteamNetConnection { Id = connection };

		switch ( info.State )
		{
			case 1: // Connecting
				if ( info.ListenSocket == 0 ) break;

				if ( ManagedCall.Callbacks.ShouldAcceptConnection( listen, conn ) )
				{
					var result = Api.Ns_AcceptConnection( sockets, connection );
					if ( result != 1 ) SteamLog.Warning( $"Couldn't accept connection {connection} ({info.Description}): {(Result)result}" );
				}
				else
				{
					using var reason = new Utf8( "Not accepting connections" );
					Api.Ns_CloseConnection( sockets, connection, ConnectionEndAppGeneric, reason.Ptr, 0 );
				}
				break;

			case 3: // Connected
				if ( info.ListenSocket != 0 ) ManagedCall.Callbacks.SocketConnected( listen, conn );
				break;

			case 4: // ClosedByPeer
			case 5: // ProblemDetectedLocally
				SteamLog.Info( $"Connection {connection} {info.Description} {(info.State == 4 ? "closed by peer" : "lost")}: {info.EndReason} {info.EndDebug}" );
				if ( info.ListenSocket != 0 ) ManagedCall.Callbacks.SocketDisconnected( listen, conn, info.State, info.EndReason, info.EndDebug );
				else ManagedCall.Callbacks.Disconnected( conn, info.EndReason, info.EndDebug );

				// Steam keeps the handle until it is closed; managed code closing it again is harmless
				Api.Ns_CloseConnection( sockets, connection, 0, null, 0 );
				break;
		}
	}

	static SteamConnectionStats Stats( in SteamNetConnectionRealTimeStatus s ) => new()
	{
		Ping = s.Ping,
		InBytesPerSecond = s.InBytesPerSec,
		InPacketsPerSecond = s.InPacketsPerSec,
		OutBytesPerSecond = s.OutBytesPerSec,
		OutPacketsPerSecond = s.OutPacketsPerSec,
		SendRateBytesPerSecond = s.SendRateBytesPerSecond,
		ConnectionQuality = s.ConnectionQualityLocal,
	};

	public static SteamConnectionStats Stats( SteamNetConnectionRealTimeStatus* s ) => Stats( in *s );

	static string AddressString( SteamNetworkingIPAddr* address )
	{
		var buf = stackalloc byte[64];
		Api.IPAddr_ToString( address, buf, 64, 1 );
		return Utf8.Read( buf, 64 );
	}

	bool INetworkingSocketsStatic.IsAvailable() => Sockets != IntPtr.Zero;

	// Nothing here differs for a dedicated server: no transport is forced on either
	bool INetworkingSocketsStatic.Initialize( int timeoutSeconds, bool dedicatedServer )
	{
		using var inFlight = InFlight.Begin();
		connectionTimeoutSeconds = timeoutSeconds;
		var sockets = Sockets;
		if ( sockets == IntPtr.Zero ) return false;

		// Fetch the network config and our certificate now, or the first connection fails with "Bad cert: CA key ... is not known to us".
		ApplyGlobalConfig();
		Api.Nu_InitRelayNetworkAccess( Api.SteamNetworkingUtils() );
		Api.Ns_InitAuthentication( sockets );
		return true;
	}

	HSteamListenSocket INetworkingSocketsStatic.CreateListenSocketIP( int port )
	{
		using var inFlight = InFlight.Begin();
		var sockets = Sockets;
		if ( sockets == IntPtr.Zero ) return default;

		var address = new SteamNetworkingIPAddr { Port = (ushort)port };
		var socket = Api.Ns_CreateListenSocketIP( sockets, &address, 0, null );
		if ( socket == 0 ) SteamLog.Warning( $"Couldn't listen on port {port}" );
		return new HSteamListenSocket { Id = socket };
	}

	HSteamListenSocket INetworkingSocketsStatic.CreateListenSocketP2P( int virtualPort )
	{
		using var inFlight = InFlight.Begin();
		var sockets = Sockets;
		return sockets == IntPtr.Zero ? default : new HSteamListenSocket { Id = Api.Ns_CreateListenSocketP2P( sockets, virtualPort, 0, null ) };
	}

	HSteamListenSocket INetworkingSocketsStatic.CreateListenSocketP2PFakeIP()
	{
		using var inFlight = InFlight.Begin();
		var sockets = Sockets;
		return sockets == IntPtr.Zero ? default : new HSteamListenSocket { Id = Api.Ns_CreateListenSocketP2PFakeIP( sockets, 0, 0, null ) };
	}

	void INetworkingSocketsStatic.BeginAsyncRequestFakeIP()
	{
		using var inFlight = InFlight.Begin();
		var sockets = Sockets;
		if ( sockets != IntPtr.Zero && Api.Ns_BeginAsyncRequestFakeIP( sockets, 1 ) == 0 ) SteamLog.Warning( "Steam refused to start a FakeIP request" );
	}

	void INetworkingSocketsStatic.CloseListenSocket( HSteamListenSocket socket )
	{
		using var inFlight = InFlight.Begin();
		var sockets = Sockets;
		if ( sockets != IntPtr.Zero && socket.Id != 0 ) Api.Ns_CloseListenSocket( sockets, socket.Id );
	}

	string INetworkingSocketsStatic.GetListenSocketAddress( HSteamListenSocket socket )
	{
		using var inFlight = InFlight.Begin();
		var sockets = Sockets;
		if ( sockets == IntPtr.Zero ) return "";

		SteamNetworkingIPAddr address;
		return Api.Ns_GetListenSocketAddress( sockets, socket.Id, &address ) != 0 ? AddressString( &address ) : "";
	}

	string INetworkingSocketsStatic.GetIdentity()
	{
		using var inFlight = InFlight.Begin();
		var sockets = Sockets;
		if ( sockets == IntPtr.Zero ) return "";

		SteamNetworkingIdentity identity;
		if ( Api.Ns_GetIdentity( sockets, &identity ) == 0 ) return "";

		var buf = stackalloc byte[128];
		Api.Identity_ToString( &identity, buf, 128 );
		return Utf8.Read( buf, 128 );
	}

	HSteamNetPollGroup INetworkingSocketsStatic.CreatePollGroup()
	{
		using var inFlight = InFlight.Begin();
		var sockets = Sockets;
		return sockets == IntPtr.Zero ? default : new HSteamNetPollGroup { Id = Api.Ns_CreatePollGroup( sockets ) };
	}

	void INetworkingSocketsStatic.DestroyPollGroup( HSteamNetPollGroup group )
	{
		using var inFlight = InFlight.Begin();
		var sockets = Sockets;
		if ( sockets != IntPtr.Zero && group.Id != 0 ) Api.Ns_DestroyPollGroup( sockets, group.Id );
	}

	void INetworkingSocketsStatic.SetConnectionPollGroup( HSteamNetConnection connection, HSteamNetPollGroup group )
	{
		using var inFlight = InFlight.Begin();
		var sockets = Sockets;
		if ( sockets != IntPtr.Zero ) Api.Ns_SetConnectionPollGroup( sockets, connection.Id, group.Id );
	}

	int INetworkingSocketsStatic.ReceiveMessagesOnPollGroup( HSteamNetPollGroup group, IntPtr messages, int maxMessages )
	{
		using var inFlight = InFlight.Begin();
		var sockets = Sockets;
		return sockets == IntPtr.Zero ? 0 : Api.Ns_ReceiveMessagesOnPollGroup( sockets, group.Id, (IntPtr*)messages, maxMessages );
	}

	int INetworkingSocketsStatic.ReceiveMessagesOnConnection( HSteamNetConnection connection, IntPtr messages, int maxMessages )
	{
		using var inFlight = InFlight.Begin();
		var sockets = Sockets;
		return sockets == IntPtr.Zero ? 0 : Api.Ns_ReceiveMessagesOnConnection( sockets, connection.Id, (IntPtr*)messages, maxMessages );
	}

	HSteamNetConnection INetworkingSocketsStatic.ConnectP2P( ulong steamId, int virtualPort )
	{
		using var inFlight = InFlight.Begin();
		var sockets = Sockets;
		if ( sockets == IntPtr.Zero ) return default;

		var identity = SteamNetworkingIdentity.FromSteamId( steamId );
		return new HSteamNetConnection { Id = Api.Ns_ConnectP2P( sockets, &identity, virtualPort, 0, null ) };
	}

	HSteamNetConnection INetworkingSocketsStatic.ConnectByIPAddress( string address )
	{
		using var inFlight = InFlight.Begin();
		var sockets = Sockets;
		if ( sockets == IntPtr.Zero ) return default;

		SteamNetworkingIPAddr addr;
		using ( var s = new Utf8( address ) )
		{
			if ( Api.IPAddr_ParseString( &addr, s.Ptr ) == 0 )
			{
				SteamLog.Warning( $"Not an IP address: '{address}'" );
				return default;
			}
		}

		return new HSteamNetConnection { Id = Api.Ns_ConnectByIPAddress( sockets, &addr, 0, null ) };
	}

	void INetworkingSocketsStatic.CloseConnection( HSteamNetConnection connection, int reason, string description )
	{
		using var inFlight = InFlight.Begin();
		var sockets = Sockets;
		if ( sockets == IntPtr.Zero || connection.Id == 0 ) return;

		using var d = new Utf8( description );
		Api.Ns_CloseConnection( sockets, connection.Id, reason, d.Ptr, 0 );
	}

	void INetworkingSocketsStatic.SendMessages( IntPtr messages, int count, IntPtr results )
	{
		using var inFlight = InFlight.Begin();
		var sockets = Sockets;
		if ( count <= 0 ) return;

		if ( sockets == IntPtr.Zero )
		{
			NetworkingMessages.Release( (IntPtr*)messages, count );
			return;
		}

		// Steam takes every message, freeing the ones it can't queue
		Api.Ns_SendMessages( sockets, count, (IntPtr*)messages, (long*)results, 1 );
	}

	SteamConnectionStats INetworkingSocketsStatic.GetConnectionStats( HSteamNetConnection handle )
	{
		using var inFlight = InFlight.Begin();
		var sockets = Sockets;
		if ( sockets == IntPtr.Zero ) return default;

		SteamNetConnectionRealTimeStatus status;
		return Api.Ns_GetConnectionRealTimeStatus( sockets, handle.Id, &status, 0, null ) == 1 ? Stats( in status ) : default;
	}

	void INetworkingUtilsStatic.SetDebugOutputEnabled( bool enabled )
	{
		using var inFlight = InFlight.Begin();
		if ( enabled == debugOutput ) return;
		if ( !enabled ) DisableDebugOutput();
		debugOutput = enabled;
		if ( enabled && Utils != IntPtr.Zero ) ApplyGlobalConfig();
	}

	SteamNetworkingAvailability INetworkingUtilsStatic.GetRelayNetworkStatus( out string detail )
	{
		using var inFlight = InFlight.Begin();
		var utils = Utils;
		if ( utils == IntPtr.Zero )
		{
			detail = "Steam is not available";
			return SteamNetworkingAvailability.CannotTry;
		}

		// SteamRelayNetworkStatus_t: four ints, then char m_debugMsg[256]
		var status = stackalloc byte[16 + 256];
		var availability = Api.Nu_GetRelayNetworkStatus( utils, status );
		detail = Utf8.Read( status + 16, 256 );
		return (SteamNetworkingAvailability)availability;
	}

	IntPtr INetworkingUtilsStatic.AllocateMessage( HSteamNetConnection connection, ReadOnlySpan<byte> payload, Sandbox.NetFlags flags )
	{
		using var inFlight = InFlight.Begin();
		var utils = Utils;
		var size = payload.Length;
		if ( utils == IntPtr.Zero ) return IntPtr.Zero;

		var message = Api.Nu_AllocateMessage( utils, size );
		if ( message == null ) return IntPtr.Zero;

		if ( size > 0 ) payload.CopyTo( new Span<byte>( message->Data, size ) );
		message->Connection = connection.Id;
		message->Flags = SendFlags( flags );
		return (IntPtr)message;
	}

	bool INetworkingUtilsStatic.SetSimulatedNetworkConditions( int latencyMs, int lossPercent )
	{
		using var inFlight = InFlight.Begin();
		var utils = Utils;
		if ( utils == IntPtr.Zero ) return false;

		return Api.Nu_SetGlobalConfigValueInt32( utils, ConfigFakePacketLagSend, Math.Max( 0, latencyMs ) ) != 0
			& Api.Nu_SetGlobalConfigValueFloat( utils, ConfigFakePacketLossSend, Math.Clamp( lossPercent, 0, 100 ) ) != 0;
	}

	bool INetworkingUtilsStatic.SetSendRate( int bytesPerSecond )
	{
		using var inFlight = InFlight.Begin();
		var utils = Utils;
		if ( utils == IntPtr.Zero ) return false;

		return Api.Nu_SetGlobalConfigValueInt32( utils, ConfigSendRateMin, bytesPerSecond ) != 0
			& Api.Nu_SetGlobalConfigValueInt32( utils, ConfigSendRateMax, bytesPerSecond ) != 0;
	}

	string INetworkingUtilsStatic.GetLocalPingLocationString()
	{
		using var inFlight = InFlight.Begin();
		var utils = Utils;
		if ( utils == IntPtr.Zero ) return null;

		var location = stackalloc byte[512];
		if ( Api.Nu_GetLocalPingLocation( utils, location ) < 0 ) return null;

		var buf = stackalloc byte[1024];
		Api.Nu_ConvertPingLocationToString( utils, location, buf, 1024 );
		return Utf8.Read( buf, 1024 );
	}

	int INetworkingUtilsStatic.EstimatePingFromLocationString( string locationString )
	{
		using var inFlight = InFlight.Begin();
		var utils = Utils;
		if ( utils == IntPtr.Zero || string.IsNullOrEmpty( locationString ) ) return -1;

		var location = stackalloc byte[512];
		using var s = new Utf8( locationString );
		if ( Api.Nu_ParsePingLocationString( utils, s.Ptr, location ) == 0 ) return -1;
		return Api.Nu_EstimatePingTimeFromLocalHost( utils, location );
	}
}

internal sealed unsafe class NetworkingMessages : INetworkingMessagesStatic
{
	const int AutoRestartBrokenSession = 32;

	static IntPtr Messages => Server.IsRunning ? Server.Messages : Client.Ensure() ? Client.Messages : IntPtr.Zero;

	public static void Release( IntPtr* messages, int count )
	{
		using var inFlight = InFlight.Begin();
		for ( int i = 0; i < count; i++ )
		{
			if ( messages[i] != IntPtr.Zero ) Api.Message_Release( (SteamNetworkingMessage*)messages[i] );
		}
	}

	public static void OnSessionRequest( bool server, SteamNetworkingIdentity identity )
	{
		var messages = server ? Server.Messages : Client.Messages;
		if ( messages == IntPtr.Zero || !ManagedCall.Callbacks.ShouldAcceptSession( identity.SteamId ) ) return;

		if ( Api.Nm_AcceptSessionWithUser( messages, &identity ) != 0 )
			ManagedCall.Callbacks.MessagingSessionAccepted( identity.SteamId );
	}

	bool INetworkingMessagesStatic.IsAvailable() => Messages != IntPtr.Zero;

	Result INetworkingMessagesStatic.SendMessageToUser( ulong steamId, IntPtr data, int dataSize, Sandbox.NetFlags flags, int channel )
	{
		using var inFlight = InFlight.Begin();
		var messages = Messages;
		if ( messages == IntPtr.Zero ) return Result.NoConnection;

		var identity = SteamNetworkingIdentity.FromSteamId( steamId );
		return (Result)Api.Nm_SendMessageToUser( messages, &identity, (void*)data, (uint)dataSize, Networking.SendFlags( flags ) | AutoRestartBrokenSession, channel );
	}

	int INetworkingMessagesStatic.ReceiveMessagesOnChannel( int channel, IntPtr messages, int maxMessages )
	{
		using var inFlight = InFlight.Begin();
		var m = Messages;
		return m == IntPtr.Zero ? 0 : Api.Nm_ReceiveMessagesOnChannel( m, channel, (IntPtr*)messages, maxMessages );
	}

	bool INetworkingMessagesStatic.AcceptSessionWithUser( ulong steamId )
	{
		using var inFlight = InFlight.Begin();
		var m = Messages;
		if ( m == IntPtr.Zero ) return false;

		var identity = SteamNetworkingIdentity.FromSteamId( steamId );
		return Api.Nm_AcceptSessionWithUser( m, &identity ) != 0;
	}

	bool INetworkingMessagesStatic.CloseSessionWithUser( ulong steamId )
	{
		using var inFlight = InFlight.Begin();
		var m = Messages;
		if ( m == IntPtr.Zero ) return false;

		var identity = SteamNetworkingIdentity.FromSteamId( steamId );
		return Api.Nm_CloseSessionWithUser( m, &identity ) != 0;
	}

	bool INetworkingMessagesStatic.CloseChannelWithUser( ulong steamId, int channel )
	{
		using var inFlight = InFlight.Begin();
		var m = Messages;
		if ( m == IntPtr.Zero ) return false;

		var identity = SteamNetworkingIdentity.FromSteamId( steamId );
		return Api.Nm_CloseChannelWithUser( m, &identity, channel ) != 0;
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	IntPtr INetworkingMessagesStatic.GetMessageData( IntPtr message, out int size, out HSteamNetConnection connection, out ulong steamId )
	{
		var m = (SteamNetworkingMessage*)message;
		size = m->Size;
		connection = new HSteamNetConnection { Id = m->Connection };
		steamId = m->Peer.SteamId;
		return (IntPtr)m->Data;
	}

	void INetworkingMessagesStatic.ReleaseMessages( IntPtr messages, int count ) => Release( (IntPtr*)messages, count );

	ConnectionState INetworkingMessagesStatic.GetSessionStatus( ulong steamId, out int reason, out string detail )
	{
		using var inFlight = InFlight.Begin();
		reason = 0;
		// Never null: without Steam's messages interface the detail says so, as native's did
		detail = "Steam networking is unavailable.";
		var m = Messages;
		if ( m == IntPtr.Zero ) return ConnectionState.None;

		var identity = SteamNetworkingIdentity.FromSteamId( steamId );
		var buf = stackalloc byte[NetConnectionInfo.Size];
		var state = Api.Nm_GetSessionConnectionInfo( m, &identity, buf, null );
		var info = new NetConnectionInfo( buf );
		reason = info.EndReason;
		detail = info.EndDebug ?? "";
		return (ConnectionState)state;
	}

	SteamConnectionStats INetworkingMessagesStatic.GetConnectionStats( ulong steamId )
	{
		using var inFlight = InFlight.Begin();
		var m = Messages;
		if ( m == IntPtr.Zero ) return default;

		var identity = SteamNetworkingIdentity.FromSteamId( steamId );
		SteamNetConnectionRealTimeStatus status = default;
		Api.Nm_GetSessionConnectionInfo( m, &identity, null, &status );
		return Networking.Stats( &status );
	}
}
