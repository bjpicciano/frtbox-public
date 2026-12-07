using System;
using Frtbox.Backend.Bindings;
using Frtbox.Backend.Steam.Native;
using Sandbox.SteamApi;

namespace Frtbox.Backend.Steam;

internal sealed unsafe class Friends : IFriendsStatic
{
	const int FriendFlagImmediate = 0x04;

	static IntPtr F => Client.Ensure() ? Client.Friends : IntPtr.Zero;

	bool IFriendsStatic.IsAvailable() => F != IntPtr.Zero;

	string IFriendsStatic.GetPersonaName()
	{
		var f = F;
		return f == IntPtr.Zero ? "" : Utf8.Read( Api.Friends_GetPersonaName( f ) ) ?? "";
	}

	ulong[] IFriendsStatic.GetFriendIds()
	{
		var f = F;
		if ( f == IntPtr.Zero ) return null;

		var count = Math.Max( 0, Api.Friends_GetFriendCount( f, FriendFlagImmediate ) );
		var ids = new ulong[count];
		for ( int i = 0; i < count; i++ ) ids[i] = Api.Friends_GetFriendByIndex( f, i, FriendFlagImmediate );
		return ids;
	}

	Relationship IFriendsStatic.GetFriendRelationship( ulong steamId )
	{
		var f = F;
		return f == IntPtr.Zero ? Relationship.None : (Relationship)Api.Friends_GetFriendRelationship( f, steamId );
	}

	FriendState IFriendsStatic.GetFriendPersonaState( ulong steamId )
	{
		var f = F;
		return f == IntPtr.Zero ? FriendState.Offline : (FriendState)Api.Friends_GetFriendPersonaState( f, steamId );
	}

	string IFriendsStatic.GetFriendPersonaName( ulong steamId )
	{
		var f = F;
		return f == IntPtr.Zero ? null : Utf8.Read( Api.Friends_GetFriendPersonaName( f, steamId ) );
	}

	string IFriendsStatic.GetPlayerNickname( ulong steamId )
	{
		var f = F;
		return f == IntPtr.Zero ? null : Utf8.Read( Api.Friends_GetPlayerNickname( f, steamId ) );
	}

	bool IFriendsStatic.GetFriendGamePlayed( ulong steamId, out ulong gameId )
	{
		gameId = 0;
		var f = F;
		if ( f == IntPtr.Zero ) return false;

		// FriendGameInfo_t starts with its CGameID; the struct is at most 24 bytes
		var info = stackalloc byte[32];
		if ( Api.Friends_GetFriendGamePlayed( f, steamId, info ) == 0 ) return false;
		gameId = *(ulong*)info;
		return true;
	}

	bool IFriendsStatic.RequestUserInformation( ulong steamId, bool nameOnly )
	{
		var f = F;
		return f != IntPtr.Zero && Api.Friends_RequestUserInformation( f, steamId, nameOnly ? (byte)1 : (byte)0 ) != 0;
	}

	int IFriendsStatic.GetAvatar( ulong steamId, AvatarSize size )
	{
		var f = F;
		if ( f == IntPtr.Zero ) return 0;

		return size switch
		{
			AvatarSize.Small => Api.Friends_GetSmallFriendAvatar( f, steamId ),
			AvatarSize.Medium => Api.Friends_GetMediumFriendAvatar( f, steamId ),
			_ => Api.Friends_GetLargeFriendAvatar( f, steamId ),
		};
	}

	ulong IFriendsStatic.RequestEquippedProfileItems( ulong steamId )
	{
		var f = F;
		return f == IntPtr.Zero ? 0 : Api.Friends_RequestEquippedProfileItems( f, steamId );
	}

	string IFriendsStatic.GetAnimatedAvatarUrlResult( ulong call )
	{
		// EquippedProfileItems_t: EResult, CSteamID (pack 1), then bool m_bHasAnimatedAvatar
		var result = CallResults.Take( call, 351 );
		if ( result is null || result.Data.Length < 13 || !Client.IsRunning ) return null;

		var steamId = BitConverter.ToUInt64( result.Data, 4 );
		if ( BitConverter.ToInt32( result.Data, 0 ) != (int)Result.OK || result.Data[12] == 0 ) return null;

		// k_ECommunityProfileItemType_AnimatedAvatar, k_ECommunityProfileItemProperty_ImageSmall
		return Utf8.Read( Api.Friends_GetProfileItemPropertyString( Client.Friends, steamId, 0, 0 ) );
	}

	void IFriendsStatic.ActivateGameOverlayToUser( string dialog, ulong steamId )
	{
		var f = F;
		if ( f == IntPtr.Zero ) return;
		using var d = new Utf8( dialog );
		Api.Friends_ActivateGameOverlayToUser( f, d.Ptr, steamId );
	}

	void IFriendsStatic.ActivateGameOverlayToWebPage( string url )
	{
		var f = F;
		if ( f == IntPtr.Zero ) return;
		using var u = new Utf8( url );
		Api.Friends_ActivateGameOverlayToWebPage( f, u.Ptr, 0 );
	}

	void IFriendsStatic.ActivateGameOverlayInviteDialog( ulong lobbyId )
	{
		var f = F;
		if ( f != IntPtr.Zero ) Api.Friends_ActivateGameOverlayInviteDialog( f, lobbyId );
	}

	bool IFriendsStatic.InviteUserToGame( ulong steamId, string connect )
	{
		var f = F;
		if ( f == IntPtr.Zero ) return false;
		using var c = new Utf8( connect );
		return Api.Friends_InviteUserToGame( f, steamId, c.Ptr ) != 0;
	}

	string IFriendsStatic.GetFriendRichPresence( ulong steamId, string key )
	{
		var f = F;
		if ( f == IntPtr.Zero ) return null;
		using var k = new Utf8( key );
		return Utf8.Read( Api.Friends_GetFriendRichPresence( f, steamId, k.Ptr ) );
	}

	// Outside a shipped game only what lets a friend join is published: what is being played would show a developer's project to their friends list.
	internal static bool MayPublish( string key, string value, bool shippedGame )
		=> shippedGame || string.IsNullOrEmpty( value ) || key is "connect" or "steam_player_group" or "steam_player_group_size";

	bool IFriendsStatic.SetRichPresence( string key, string value )
	{
		if ( !MayPublish( key, value, SteamPolicy.ShippedGame ) ) return false;

		var f = F;
		if ( f == IntPtr.Zero ) return false;
		using var k = new Utf8( key );
		using var v = new Utf8( value );
		return Api.Friends_SetRichPresence( f, k.Ptr, v.Ptr ) != 0;
	}

	void IFriendsStatic.ClearRichPresence()
	{
		var f = F;
		if ( f != IntPtr.Zero ) Api.Friends_ClearRichPresence( f );
	}
}

internal sealed unsafe class Utils : IUtilsStatic
{
	static IntPtr U => Client.Ensure() ? Client.Utils : Server.IsRunning ? Server.Utils : IntPtr.Zero;

	static bool filterReady;

	bool IUtilsStatic.IsOverlayEnabled()
	{
		var u = U;
		return u != IntPtr.Zero && Api.Utils_IsOverlayEnabled( u ) != 0;
	}

	bool IUtilsStatic.IsSteamRunningOnSteamDeck()
	{
		var u = U;
		return u != IntPtr.Zero && Api.Utils_IsRunningOnSteamHardware( u ) == 1; // k_ESteamHardwareTypeSteamDeck
	}

	bool IUtilsStatic.GetImageSize( int image, out uint width, out uint height )
	{
		width = height = 0;
		var u = U;
		if ( u == IntPtr.Zero || image <= 0 ) return false;

		uint w, h;
		if ( Api.Utils_GetImageSize( u, image, &w, &h ) == 0 ) return false;
		width = w;
		height = h;
		return true;
	}

	bool IUtilsStatic.GetImageRGBA( int image, IntPtr pixels, int size )
	{
		var u = U;
		return u != IntPtr.Zero && image > 0 && Api.Utils_GetImageRGBA( u, image, (byte*)pixels, size ) != 0;
	}

	Result IUtilsStatic.GetCallStatus( ulong call ) => CallResults.Status( call );

	bool IUtilsStatic.InitFilterText()
	{
		var u = U;
		filterReady = u != IntPtr.Zero && Api.Utils_InitFilterText( u, 0 ) != 0;
		return filterReady;
	}

	string IUtilsStatic.FilterText( TextFilteringContext context, ulong steamId, string text )
	{
		var u = U;
		if ( !filterReady || u == IntPtr.Zero || string.IsNullOrEmpty( text ) ) return text;

		using var input = new Utf8( text );
		var capacity = System.Text.Encoding.UTF8.GetByteCount( text ) + 1;
		var output = new byte[capacity];
		fixed ( byte* o = output )
		{
			if ( Api.Utils_FilterText( u, (int)context, steamId, input.Ptr, o, (uint)capacity ) < 0 ) return text;
			return Utf8.Read( o, capacity );
		}
	}
}

internal sealed unsafe class Apps : IAppsStatic
{
	static IntPtr A => Client.Ensure() ? Client.Apps : IntPtr.Zero;

	bool IAppsStatic.IsInstalled( int appId ) => A is var a && a != IntPtr.Zero && Api.Apps_BIsAppInstalled( a, (uint)appId ) != 0;
	bool IAppsStatic.IsDlcInstalled( int appId ) => A is var a && a != IntPtr.Zero && Api.Apps_BIsDlcInstalled( a, (uint)appId ) != 0;
	bool IAppsStatic.IsOwned( int appId ) => A is var a && a != IntPtr.Zero && Api.Apps_BIsSubscribedApp( a, (uint)appId ) != 0;

	string IAppsStatic.GetCommandLine()
	{
		var a = A;
		if ( a == IntPtr.Zero ) return "";

		var buf = stackalloc byte[4096];
		var length = Api.Apps_GetLaunchCommandLine( a, buf, 4096 );
		return length <= 0 ? "" : Utf8.Read( buf, 4096 );
	}

	string IAppsStatic.GetAppInstallDir( int appId )
	{
		var a = A;
		if ( a == IntPtr.Zero ) return "";

		var buf = stackalloc byte[1024];
		var length = Api.Apps_GetAppInstallDir( a, (uint)appId, buf, 1024 );
		return length == 0 ? "" : Utf8.Read( buf, 1024 );
	}
}
