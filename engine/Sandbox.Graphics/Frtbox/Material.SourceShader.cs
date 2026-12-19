namespace Sandbox;

public partial class Material
{
	// The shader the content source's material by this path names: set by the engine, which reads the source (FileShaderName)
	internal static Func<string, string> SourceShaderName = _ => null;
}
