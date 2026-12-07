namespace Sandbox;

public static class Launcher
{
	public static int Main()
	{
		var appSystem = new ExportedServerAppSystem();
		appSystem.Run();

		// Non-zero when the game failed to load
		return System.Environment.ExitCode;
	}
}

class ExportedServerAppSystem : StandaloneServerAppSystem
{
	DedicatedServerConsole console;

	public override void Init()
	{
		// Redirected output (a service, docker) can't show the status bar
		if ( !System.Console.IsOutputRedirected )
		{
			System.Console.Clear();
			console = new DedicatedServerConsole();
		}

		base.Init();
		console?.Update();
	}

	protected override bool RunFrame()
	{
		console?.Update();
		return base.RunFrame();
	}
}
