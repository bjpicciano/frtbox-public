using Sandbox;

namespace MenuProject.Platform;

// F1's binding, as in s&box: upstream registers it with its platform menu's commands (Sandbox.Menu/MenuCommands.cs), which stay unregistered here
static class GameInfo
{
	[MenuConCmd( "gameinfo", ConVarFlags.Protected )]
	static void Toggle()
	{
		// An export left without its pause menu says so once, for Escape; the key does nothing
		if ( MenuUtility.HasPauseMenu ) ModalSystem.Instance?.PauseMenu();
	}
}
