namespace Frtbox;

// The closed renderer's debug switch the dev tools offer by this name; the renderer's own wireframe pass draws it.
internal static class DebugViews
{
	[Sandbox.ConVar( "mat_wireframe", Sandbox.ConVarFlags.Protected | Sandbox.ConVarFlags.Cheat, Help = "Draw every view as lines" )]
	internal static int Wireframe { get; set; }
}
