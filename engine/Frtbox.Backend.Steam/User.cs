using System;
using System.Runtime.InteropServices;
using Frtbox.Backend.Bindings;
using Frtbox.Backend.Steam.Native;
using Sandbox.SteamApi;

namespace Frtbox.Backend.Steam;

internal sealed class User : IUserStatic
{
	bool IUserStatic.IsAvailable() => Client.Ensure() && Client.User != IntPtr.Zero;
	unsafe bool IUserStatic.IsLoggedOn() => Client.Ensure() && Api.User_BLoggedOn( Client.User ) != 0;
	unsafe ulong IUserStatic.GetSteamId() => Client.Ensure() ? Api.User_GetSteamID( Client.User ) : 0;
}

// Web API tickets were for Facepunch's backend and are not offered.
internal sealed unsafe class Auth : IAuthStatic
{
	const int MaxTicket = 8192;

	bool IAuthStatic.RequestWebTicket() => false;
	void IAuthStatic.CancelWebTicket() { }

	byte[] IAuthStatic.GetTicket( ulong targetSteamId, out uint handle )
	{
		handle = 0;
		if ( !Client.Ensure() ) return null;

		var ticket = new byte[MaxTicket];
		uint length = 0;
		var identity = SteamNetworkingIdentity.FromSteamId( targetSteamId );
		fixed ( byte* p = ticket )
		{
			handle = Api.User_GetAuthSessionTicket( Client.User, p, MaxTicket, &length, targetSteamId == 0 ? null : &identity );
		}

		return handle == 0 ? null : ticket.AsSpan( 0, (int)length ).ToArray();
	}

	BeginAuthResult IAuthStatic.BeginSession( ulong steamId, IntPtr ticket, int length )
	{
		if ( Server.IsRunning ) return (BeginAuthResult)Api.Gs_BeginAuthSession( Server.GameServer, (void*)ticket, length, steamId );
		if ( Client.Ensure() ) return (BeginAuthResult)Api.User_BeginAuthSession( Client.User, (void*)ticket, length, steamId );
		return BeginAuthResult.InvalidTicket;
	}

	void IAuthStatic.EndSession( ulong steamId )
	{
		if ( Server.IsRunning ) Api.Gs_EndAuthSession( Server.GameServer, steamId );
		else if ( Client.IsRunning ) Api.User_EndAuthSession( Client.User, steamId );
	}

	void IAuthStatic.CancelTicket( uint ticket )
	{
		if ( ticket != 0 && Client.IsRunning ) Api.User_CancelAuthTicket( Client.User, ticket );
	}
}
