using System;
using System.Collections.Generic;
using System.Text.Json;
using Frtbox.Backend.Bindings;
using Frtbox.Backend.Steam.Native;
using Sandbox.SteamApi;

namespace Frtbox.Backend.Steam;

internal sealed unsafe class Matchmaking : IMatchmakingStatic
{
	const int LobbyCreated = 513, LobbyEnter = 504, LobbyMatchList = 510;
	const int DistanceWorldwide = 3, ComparisonEqual = 0;

	static IntPtr M => Client.Ensure() ? Client.Matchmaking : IntPtr.Zero;

	public static ulong[] ReadLobbyList( uint count )
	{
		var m = Client.Matchmaking;
		if ( m == IntPtr.Zero ) return [];

		var ids = new ulong[count];
		for ( int i = 0; i < count; i++ ) ids[i] = Api.Mm_GetLobbyByIndex( m, i );
		return ids;
	}

	public static void OnChatMessage( ulong lobby, int chatId )
	{
		var m = Client.Matchmaking;
		if ( m == IntPtr.Zero ) return;

		const int MaxMessage = 4096;
		var data = stackalloc byte[MaxMessage];
		ulong user = 0;
		int type = 0;
		var length = Api.Mm_GetLobbyChatEntry( m, lobby, chatId, &user, data, MaxMessage, &type );
		if ( length > 0 ) ManagedCall.Callbacks.LobbyChatMessage( lobby, user, (IntPtr)data, length );
	}

	bool IMatchmakingStatic.IsAvailable() => M != IntPtr.Zero;

	ulong IMatchmakingStatic.CreateLobby( LobbyType type, int maxMembers )
	{
		var m = M;
		return m == IntPtr.Zero ? 0 : Api.Mm_CreateLobby( m, (int)type, maxMembers );
	}

	ulong IMatchmakingStatic.GetLobbyCreatedResult( ulong call )
	{
		// LobbyCreated_t: EResult, then uint64 aligned to the callback pack
		var result = CallResults.Take( call, LobbyCreated );
		if ( result is null ) return 0;

		fixed ( byte* p = result.Data )
		{
			var r = new CallbackReader( p );
			var status = (Result)r.Int();
			var lobby = r.ULong();
			if ( status != Result.OK ) SteamLog.Warning( $"Steam didn't create the lobby: {status}" );
			return status == Result.OK ? lobby : 0;
		}
	}

	ulong IMatchmakingStatic.JoinLobby( ulong lobbyId )
	{
		var m = M;
		return m == IntPtr.Zero ? 0 : Api.Mm_JoinLobby( m, lobbyId );
	}

	bool IMatchmakingStatic.GetLobbyEnterResult( ulong call, out ulong lobbyId, out uint response )
	{
		lobbyId = 0;
		response = 0;
		var result = CallResults.Take( call, LobbyEnter );
		if ( result is null ) return false;

		fixed ( byte* p = result.Data )
		{
			var r = new CallbackReader( p );
			lobbyId = r.ULong();
			r.UInt();
			r.Bool();
			response = r.UInt();
			return true;
		}
	}

	ulong IMatchmakingStatic.RequestLobbyList( int minSlots, int maxResults, string stringFilters )
	{
		var m = M;
		if ( m == IntPtr.Zero ) return 0;

		if ( !string.IsNullOrEmpty( stringFilters ) )
		{
			foreach ( var (key, value) in JsonSerializer.Deserialize<Dictionary<string, string>>( stringFilters ) ?? [] )
			{
				using var k = new Utf8( key );
				using var v = new Utf8( value ?? "" );
				Api.Mm_AddRequestLobbyListStringFilter( m, k.Ptr, v.Ptr, ComparisonEqual );
			}
		}

		if ( minSlots >= 0 ) Api.Mm_AddRequestLobbyListFilterSlotsAvailable( m, minSlots );
		if ( maxResults >= 0 ) Api.Mm_AddRequestLobbyListResultCountFilter( m, maxResults );
		Api.Mm_AddRequestLobbyListDistanceFilter( m, DistanceWorldwide );
		return Api.Mm_RequestLobbyList( m );
	}

	ulong[] IMatchmakingStatic.GetLobbyListResult( ulong call )
	{
		var result = CallResults.Take( call, LobbyMatchList );
		return result?.Extra as ulong[];
	}

	void IMatchmakingStatic.LeaveLobby( ulong lobbyId )
	{
		var m = M;
		if ( m != IntPtr.Zero ) Api.Mm_LeaveLobby( m, lobbyId );
	}

	bool IMatchmakingStatic.InviteUserToLobby( ulong lobbyId, ulong invitee )
	{
		var m = M;
		return m != IntPtr.Zero && Api.Mm_InviteUserToLobby( m, lobbyId, invitee ) != 0;
	}

	int IMatchmakingStatic.GetNumLobbyMembers( ulong lobbyId )
	{
		var m = M;
		return m == IntPtr.Zero ? 0 : Api.Mm_GetNumLobbyMembers( m, lobbyId );
	}

	ulong[] IMatchmakingStatic.GetLobbyMemberIds( ulong lobbyId )
	{
		var m = M;
		if ( m == IntPtr.Zero ) return null;

		var count = Math.Max( 0, Api.Mm_GetNumLobbyMembers( m, lobbyId ) );
		var ids = new ulong[count];
		for ( int i = 0; i < count; i++ ) ids[i] = Api.Mm_GetLobbyMemberByIndex( m, lobbyId, i );
		return ids;
	}

	string IMatchmakingStatic.GetLobbyData( ulong lobbyId, string key )
	{
		var m = M;
		if ( m == IntPtr.Zero ) return "";
		using var k = new Utf8( key );
		return Utf8.Read( Api.Mm_GetLobbyData( m, lobbyId, k.Ptr ) ) ?? "";
	}

	bool IMatchmakingStatic.SetLobbyData( ulong lobbyId, string key, string data )
	{
		var m = M;
		if ( m == IntPtr.Zero ) return false;
		using var k = new Utf8( key );
		using var v = new Utf8( data ?? "" );
		return Api.Mm_SetLobbyData( m, lobbyId, k.Ptr, v.Ptr ) != 0;
	}

	string IMatchmakingStatic.GetLobbyMetadata( ulong lobbyId )
	{
		var m = M;
		var data = new Dictionary<string, string>();
		if ( m != IntPtr.Zero )
		{
			// k_nMaxLobbyKeyLength is 255; values are at most 8192 bytes
			var key = stackalloc byte[256];
			var value = new byte[8192];
			var count = Api.Mm_GetLobbyDataCount( m, lobbyId );
			fixed ( byte* v = value )
			{
				for ( int i = 0; i < count; i++ )
				{
					if ( Api.Mm_GetLobbyDataByIndex( m, lobbyId, i, key, 256, v, value.Length ) != 0 )
						data[Utf8.Read( key, 256 )] = Utf8.Read( v, value.Length );
				}
			}
		}

		return JsonSerializer.Serialize( data );
	}

	bool IMatchmakingStatic.DeleteLobbyData( ulong lobbyId, string key )
	{
		var m = M;
		if ( m == IntPtr.Zero ) return false;
		using var k = new Utf8( key );
		return Api.Mm_DeleteLobbyData( m, lobbyId, k.Ptr ) != 0;
	}

	bool IMatchmakingStatic.RequestLobbyData( ulong lobbyId )
	{
		var m = M;
		return m != IntPtr.Zero && Api.Mm_RequestLobbyData( m, lobbyId ) != 0;
	}

	string IMatchmakingStatic.GetLobbyMemberData( ulong lobbyId, ulong user, string key )
	{
		var m = M;
		if ( m == IntPtr.Zero ) return "";
		using var k = new Utf8( key );
		return Utf8.Read( Api.Mm_GetLobbyMemberData( m, lobbyId, user, k.Ptr ) ) ?? "";
	}

	void IMatchmakingStatic.SetLobbyMemberData( ulong lobbyId, string key, string value )
	{
		var m = M;
		if ( m == IntPtr.Zero ) return;
		using var k = new Utf8( key );
		using var v = new Utf8( value ?? "" );
		Api.Mm_SetLobbyMemberData( m, lobbyId, k.Ptr, v.Ptr );
	}

	bool IMatchmakingStatic.SendLobbyChatMsg( ulong lobbyId, IntPtr data, int size )
	{
		var m = M;
		return m != IntPtr.Zero && Api.Mm_SendLobbyChatMsg( m, lobbyId, (void*)data, size ) != 0;
	}

	bool IMatchmakingStatic.SetLobbyMemberLimit( ulong lobbyId, int maxMembers )
	{
		var m = M;
		return m != IntPtr.Zero && Api.Mm_SetLobbyMemberLimit( m, lobbyId, maxMembers ) != 0;
	}

	int IMatchmakingStatic.GetLobbyMemberLimit( ulong lobbyId )
	{
		var m = M;
		return m == IntPtr.Zero ? 0 : Api.Mm_GetLobbyMemberLimit( m, lobbyId );
	}

	bool IMatchmakingStatic.SetLobbyType( ulong lobbyId, LobbyType type )
	{
		var m = M;
		return m != IntPtr.Zero && Api.Mm_SetLobbyType( m, lobbyId, (int)type ) != 0;
	}

	ulong IMatchmakingStatic.GetLobbyOwner( ulong lobbyId )
	{
		var m = M;
		return m == IntPtr.Zero ? 0 : Api.Mm_GetLobbyOwner( m, lobbyId );
	}

	bool IMatchmakingStatic.SetLobbyOwner( ulong lobbyId, ulong owner )
	{
		var m = M;
		return m != IntPtr.Zero && Api.Mm_SetLobbyOwner( m, lobbyId, owner ) != 0;
	}
}
