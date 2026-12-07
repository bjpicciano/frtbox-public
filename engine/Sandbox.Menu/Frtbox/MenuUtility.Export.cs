namespace Sandbox;

public static partial class MenuUtility
{
	// An export has what it was exported with; a dev client and the editor have both
	public static bool HasPauseMenu => Frtbox.ExportMenu.PauseMenu;
	public static bool HasDeveloperConsole => Frtbox.ExportMenu.DeveloperConsole;
}
