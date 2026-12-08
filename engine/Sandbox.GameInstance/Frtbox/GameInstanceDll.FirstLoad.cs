namespace Sandbox;

internal partial class GameInstanceDll
{
	// An export loads its game straight after Initialize's reset: with nothing loaded or mounted since and no networking begun (a command line's connect, -joinlocal, a dedicated server), resetting again only repeats it
	bool resetForFirstLoad;

	bool TakeResetForFirstLoad()
	{
		var fresh = resetForFirstLoad && !gameLoadStarted && gameInstance is null && !DidMountNetworkedFiles
			&& PackageManager.MountGeneration == resetMountGeneration && !(AssemblyEnroller?.GetLoadedAssemblies().Length > 0)
			&& Networking.System is null && !Networking.IsJoining && !Application.IsDedicatedServer && !Networking.IsDedicatedServer && Networking.MaxPlayers == 0 && Networking.ServerData.Count == 0;
		resetForFirstLoad = false;
		return fresh;
	}
}
