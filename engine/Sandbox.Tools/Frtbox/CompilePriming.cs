namespace Frtbox;

// Each editor frame: once a start from cached assemblies has settled, its compilers are primed (Project.PrimeCachedCompiles), which only the editor does
internal static class CompilePriming
{
	[Editor.EditorEvent.Frame]
	internal static void Frame() => Sandbox.Project.PrimeCachedCompiles();
}
