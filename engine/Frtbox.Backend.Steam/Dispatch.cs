using System;
using System.Collections.Concurrent;
using System.Threading;
using Frtbox.Backend.Bindings;
using Frtbox.Backend.Steam.Native;
using Sandbox.Network;
using Sandbox.SteamApi;

namespace Frtbox.Backend.Steam;

internal sealed unsafe class Dispatch : IRuntimeStatic
{
	static int manualDispatch;
	static int dispatching;

	public static void EnableManualDispatch()
	{
		if ( Interlocked.Exchange( ref manualDispatch, 1 ) == 0 ) Api.SteamAPI_ManualDispatch_Init();
	}

	void IRuntimeStatic.RunCallbacks() => Run();

	public static void Run()
	{
		if ( !Client.IsRunning && !Server.IsRunning ) return;

		// Not re-entrant: Steam has one current callback per pipe until FreeLastCallback, so a nested pump (a handler blocking on a task) would free the callback the outer handler is still reading.
		if ( Interlocked.Exchange( ref dispatching, 1 ) == 1 ) return;

		try
		{
			ServerLists.FreePending();
			if ( Client.IsRunning ) Pump( Client.Pipe, server: false );
			if ( Server.IsRunning ) Pump( Server.Pipe, server: true );
		}
		finally
		{
			Volatile.Write( ref dispatching, 0 );
		}
	}

	static void Pump( int pipe, bool server )
	{
		Api.SteamAPI_ManualDispatch_RunFrame( pipe );

		CallbackMsg msg;
		while ( Api.SteamAPI_ManualDispatch_GetNextCallback( pipe, &msg ) != 0 )
		{
			try
			{
				Handle( pipe, server, msg.Callback, msg.Param, msg.ParamSize );
			}
			catch ( Exception e )
			{
				SteamLog.Warning( $"Steam callback {msg.Callback} threw: {e}" );
			}
			finally
			{
				// A handler may have shut this pipe's API down: the callback went with it
				if ( Alive( pipe, server ) ) Api.SteamAPI_ManualDispatch_FreeLastCallback( pipe );
			}

			if ( !Alive( pipe, server ) ) return;
		}
	}

	static bool Alive( int pipe, bool server ) => server ? Server.IsRunning && Server.Pipe == pipe : Client.IsRunning && Client.Pipe == pipe;

	static void Handle( int pipe, bool server, int id, byte* p, int size )
	{
		var r = new CallbackReader( p );

		switch ( id )
		{
			case 703: // SteamAPICallCompleted_t
				{
					var call = r.ULong();
					var callbackId = r.Int();
					var length = (int)r.UInt();
					CallResults.Fetch( pipe, call, callbackId, length );
					ManagedCall.Callbacks.SteamApiCallCompleted( call );
					break;
				}

			case 704: // SteamShutdown_t
				ManagedCall.Callbacks.SteamShutdown();
				break;

			case 101: // SteamServersConnected_t
				if ( server ) ManagedCall.Callbacks.SteamServersConnected();
				break;

			case 102: // SteamServerConnectFailure_t
				if ( server )
				{
					var result = (Result)r.Int();
					ManagedCall.Callbacks.SteamServerConnectFailure( result, r.Bool() );
				}
				break;

			case 103: // SteamServersDisconnected_t
				if ( server ) ManagedCall.Callbacks.SteamServersDisconnected( (Result)r.Int() );
				break;

			case 143: // ValidateAuthTicketResponse_t
				{
					var steamId = r.SteamId();
					var response = (AuthResponse)r.Int();
					var owner = r.SteamId();
					ManagedCall.Callbacks.ValidateAuthTicket( steamId, response, owner, server );
					break;
				}

			case 304: // PersonaStateChange_t
				{
					var steamId = r.ULong();
					ManagedCall.Callbacks.FriendChanged( steamId, (PersonaChange)r.Int() );
					break;
				}

			case 333: // GameLobbyJoinRequested_t
				ManagedCall.Callbacks.GameLobbyJoinRequested( r.SteamId() );
				break;

			case 337: // GameRichPresenceJoinRequested_t
				r.SteamId();
				ManagedCall.Callbacks.GameRichPresenceJoinRequested( r.String( 256 ) );
				break;

			case 1014: // NewUrlLaunchParameters_t
				ManagedCall.Callbacks.NewUrlLaunchParameters();
				break;

			case 4702: // SteamInventoryDefinitionUpdate_t
				Inventory.OnDefinitionsUpdated( server ? Server.Inventory : Client.Inventory );
				break;

			case 503: // LobbyInvite_t
				{
					var user = r.ULong();
					ManagedCall.Callbacks.LobbyInvite( r.ULong(), user );
					break;
				}

			case 504: // LobbyEnter_t
				{
					var lobby = r.ULong();
					r.UInt();
					r.Bool();
					if ( r.UInt() == 1 ) ManagedCall.Callbacks.LobbyEntered( lobby ); // k_EChatRoomEnterResponseSuccess
					break;
				}

			case 505: // LobbyDataUpdate_t
				{
					var lobby = r.ULong();
					var member = r.ULong();
					if ( r.Byte() != 0 ) ManagedCall.Callbacks.LobbyDataUpdated( lobby, member );
					break;
				}

			case 506: // LobbyChatUpdate_t
				{
					var lobby = r.ULong();
					var changed = r.ULong();
					r.ULong();
					var state = r.UInt();
					if ( (state & 0x1) != 0 ) ManagedCall.Callbacks.LobbyMemberEntered( lobby, changed );
					if ( (state & 0x1e) != 0 ) ManagedCall.Callbacks.LobbyMemberLeft( lobby, changed );
					break;
				}

			case 507: // LobbyChatMsg_t
				{
					var lobby = r.ULong();
					r.ULong();
					r.Byte();
					Matchmaking.OnChatMessage( lobby, (int)r.UInt() );
					break;
				}

			case 1221: // SteamNetConnectionStatusChangedCallback_t
				{
					var connection = r.UInt();
					var info = r.Info();
					var oldState = r.Int();
					Networking.OnConnectionStatusChanged( server, connection, info, oldState );
					break;
				}

			case 1251: // SteamNetworkingMessagesSessionRequest_t
				NetworkingMessages.OnSessionRequest( server, r.Identity() );
				break;

			case 1252: // SteamNetworkingMessagesSessionFailed_t
				{
					var info = r.Info();
					ManagedCall.Callbacks.MessagingSessionFailed( info.RemoteSteamId, (ConnectionState)info.State, info.EndReason, info.EndDebug );
					break;
				}
		}
	}
}

// Steam lets a call result be fetched once, so it is copied here.
internal static unsafe class CallResults
{
	public sealed class Entry
	{
		public int CallbackId;
		public byte[] Data;
		public bool Ok;
		public object Extra;
		public long Ticks;
	}

	static readonly ConcurrentDictionary<ulong, Entry> results = new();
	static readonly TimeSpan Lifetime = TimeSpan.FromMinutes( 2 );

	public static void Fetch( int pipe, ulong call, int callbackId, int length )
	{
		var entry = new Entry { CallbackId = callbackId, Data = new byte[Math.Max( length, 0 )], Ticks = Environment.TickCount64 };
		byte failed = 0;
		fixed ( byte* data = entry.Data )
		{
			entry.Ok = Api.SteamAPI_ManualDispatch_GetAPICallResult( pipe, call, data, length, callbackId, &failed ) != 0 && failed == 0;
			if ( entry.Ok ) entry.Extra = Prepare( callbackId, data );
		}

		// Steam's own internal calls complete through here too; only ours are worth a warning
		if ( !entry.Ok && Consumed( callbackId ) ) SteamLog.Warning( $"Steam call {call} (result {callbackId}) failed" );

		Prune();
		results[call] = entry;
	}

	static bool Consumed( int callbackId ) => callbackId is 351 or 504 or 510 or 513;

	// Read while the result is current, before Steam moves on.
	static object Prepare( int callbackId, byte* data ) => callbackId switch
	{
		510 => Matchmaking.ReadLobbyList( *(uint*)data ),
		_ => null,
	};

	static void Prune()
	{
		var now = Environment.TickCount64;
		foreach ( var (call, entry) in results )
		{
			if ( now - entry.Ticks > Lifetime.TotalMilliseconds ) results.TryRemove( call, out _ );
		}
	}

	public static Entry Take( ulong call, int callbackId )
	{
		if ( !results.TryRemove( call, out var entry ) ) return null;
		return entry.Ok && entry.CallbackId == callbackId ? entry : null;
	}

	public static Result Status( ulong call )
	{
		if ( call == 0 ) return Result.Fail;
		if ( results.TryGetValue( call, out var entry ) ) return entry.Ok ? Result.OK : Result.Fail;

		if ( !Client.IsRunning && !Server.IsRunning ) return Result.NoConnection;

		// Under manual dispatch ISteamUtils doesn't track calls (a pending one is an "invalid handle"), so a call is pending until its completion is dispatched.
		return Result.Pending;
	}
}
