using Refit;
using Sandbox.Engine;
using Sandbox.Services;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Sandbox;

internal static partial class Api
{
	internal static bool UseSteamAuthentication = true;
	internal static bool IsConnected { get; private set; } = true;

	internal static void StartOffline()
	{
		IsConnected = false;
	}

	/// <summary>
	/// The account is the local Steam user: there is no account service, so nothing is sent and the API stays offline.
	/// </summary>
	internal static Task<LoginResult> GetAccountInformation()
	{
		// For testing how the engine behaves when not receiving auth tokens.
		if ( !UseSteamAuthentication ) return Task.FromResult<LoginResult>( default );

		StartOffline();

		long steamId = 0;
		try
		{
			steamId = (long)Sandbox.SteamApi.SteamClient.SteamId.Value;
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't read the Steam user ({e.Message})" );
		}

		return Task.FromResult( new LoginResult { Id = steamId, UseAnalytics = false } );
	}

	/// <summary>
	/// Report a background connection failure while allowing account login to complete independently.
	/// </summary>
	internal static async Task ObserveMessagingStartup( Task startup )
	{
		try
		{
			await startup.ConfigureAwait( false );
		}
		catch ( Exception e )
		{
			// Transport exceptions can include the signed messaging URL.
			Log.Warning( $"Messaging connection failed ({e.GetBaseException().GetType().Name})." );
		}
	}

}
