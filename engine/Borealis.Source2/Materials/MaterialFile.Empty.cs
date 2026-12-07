namespace Borealis.Source2.Materials;

public sealed partial class MaterialFile
{
	// A material made in code names only what it sets; upstream's were all read from a file, which set every one.
#pragma warning disable CS1591
	public MaterialFile()
#pragma warning restore CS1591
	{
		Ints = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
		Floats = new Dictionary<string, float>( StringComparer.OrdinalIgnoreCase );
		Vectors = new Dictionary<string, float[]>( StringComparer.OrdinalIgnoreCase );
		Textures = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		IntAttributes = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
		FloatAttributes = new Dictionary<string, float>( StringComparer.OrdinalIgnoreCase );
		VectorAttributes = new Dictionary<string, float[]>( StringComparer.OrdinalIgnoreCase );
		TextureAttributes = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		StringAttributes = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		RenderAttributesUsed = [];
	}
}
