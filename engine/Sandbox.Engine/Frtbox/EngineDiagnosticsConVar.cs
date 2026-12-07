namespace Frtbox;

internal static class EngineDiagnosticsConVar
{
	[Sandbox.ConVar( "engine_diagnostics", Help = "Show the engine's own diagnostics (frame stalls, late pipelines, unimplemented native calls) in the console; they are always in the log file." )]
	internal static bool Shown
	{
		get => EngineDiagnostics.Shown;
		set => EngineDiagnostics.Shown = value;
	}
}
