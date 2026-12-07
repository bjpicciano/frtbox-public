namespace Borealis.Source2.Shaders;

public sealed partial class ShaderLibrary
{
	static long searchesChanged;

	// So a stage that didn't compile for an include it couldn't find then compiles again when next asked for.
#pragma warning disable CS1591
	public static void SearchChanged() => System.Threading.Interlocked.Increment( ref searchesChanged );
#pragma warning restore CS1591
}
