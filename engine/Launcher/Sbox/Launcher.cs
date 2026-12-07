namespace Sandbox;

public static class Launcher
{
	public static int Main()
	{
		// Nothing of ours is shown in front of a game, so with no game there's nothing to open a window for
		if ( !GameClientAppSystem.HasGameToRun )
			return GameClientAppSystem.ReportNoGame();

		var appSystem = new GameClientAppSystem();
		appSystem.Run();

		return System.Environment.ExitCode;
	}
}
