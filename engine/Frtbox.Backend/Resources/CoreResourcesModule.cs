namespace Frtbox.Backend.Resources;

internal sealed class CoreResourcesModule : IBackendModule
{
	public void Initialize()
	{
		ResourceSystem.Install();

		// Files change under a running editor or game in development; a server, a test or a tool loads what's there
		if ( Runtime.Mode is HostMode.Editor or HostMode.Client ) ResourceReloads.Install();
	}
}
