namespace Frtbox.Backend.Core;

internal sealed class CoreModule : IBackendModule
{
	public void Initialize()
	{
		Interfaces.Install();
		global::Frtbox.GameClient.PersonThere = () => Platform.PersonThere( what: "waiting for a notice to be answered" );
	}
}
