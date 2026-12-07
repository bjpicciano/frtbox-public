global using Sandbox.Menu;
global using Sandbox.UI;
global using System;
global using System.Collections.Generic;
global using System.Linq;
global using System.Threading.Tasks;
using MenuProject.Platform;
using Sandbox;
using Sandbox.Internal;
using Sandbox.UI.Dev;

// The engine makes its menu by this name (MenuDll.Initialize). Upstream's makes the developer UI, the overlay and its modals, and then its platform UI; this one makes all but the platform UI, whose pause menu and settings are ours (PlatformRoot). The global usings are the ones upstream's file declares for the whole addon.
[Library]
public class MenuSystem : IMenuSystem
{
	DevLayer Dev;

	public void Init()
	{
		// A panel made earlier is drawn on top
		if ( MenuUtility.HasDeveloperConsole ) Dev = new DevLayer();

		MenuOverlay.Init();

		// A client draws the engine's loading screen, which is up before this UI is
		if ( !Application.IsEditor )
		{
			LoadingRoot.Instance.Delete();
			LoadingRoot.Instance = null;
		}

		MenuUtility.SetModalSystem( new ModalSystem() );
		PlatformRoot.Instance = new PlatformRoot();
	}

	public void Shutdown()
	{
		// Deleting a modal can resume the prompt that waits on it
		MenuUtility.SetModalSystem( null );
		ModalSystem.Instance = null;

		MenuOverlay.Shutdown();
		PlatformRoot.Instance = null;

		Dev?.Delete();
		Dev = null;
	}

	public bool ForceCursorVisible => (Dev.IsValid() && DeveloperMode.Open) || MenuProject.Overlay.Overlays.ChatOverlay.IsOpen;

	public void Tick() { }
	public void Popup( string type, string title, string subtitle ) { }
	public void Question( string message, string icon, Action yes, Action no ) { }
	public void OnPackageClosed( Package package ) { }
	public void PackageUsageChanged( string packageIdent, long userCount ) { }
	public void PackageFavouritesChanged( string packageIdent, long value ) { }
}

// PanelHead.razor's tile takes its art through this, upstream's helper of the same name.
public static class MenuHelpers
{
	public static string BackgroundImage( string url ) => url is { Length: > 0 } ? $"background-image: url( {url} );" : "";
}
