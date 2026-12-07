using System;

namespace Frtbox.Backend.Steam;

// Shuts Steam down with the process too, for hosts that never call SourceEngineShutdown.
internal sealed class SteamModule : IBackendModule
{
	public void Initialize()
	{
		SteamPolicy.ApplyToVulkanLayers();
		Core.AppSystemDict.Created += SteamPolicy.ApplyToVulkanLayers;
		Core.Engine.ShuttingDown += Shutdown;
		AppDomain.CurrentDomain.ProcessExit += ( _, _ ) => Shutdown();
	}

	static void Shutdown()
	{
		Server.Shutdown();
		Client.Shutdown();
	}
}

internal static class SteamLog
{
	static readonly Sandbox.Diagnostics.Logger log = new( "Steam" );

	public static void Info( string message ) => log.Info( message );
	public static void Warning( string message ) => log.Warning( message );
}
