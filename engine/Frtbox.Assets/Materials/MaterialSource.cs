using Frtbox.Assets.KeyValues;

namespace Frtbox.Assets.Materials;

public enum MaterialTextureRole
{
	Unknown,
	Color,
	Normal,
	Roughness,
	Metalness,
	AmbientOcclusion,
	TintMask,
	SelfIllumMask,
	Translucency,
	Glossiness,
	Detail,
	DetailMask,
	NormalDetail,
	BentNormal,
	BlendMask,
	Height,
	Specular,
	Transmission,
	TintLookup,
}

public enum MaterialParameterCategory
{
	Shader,
	Feature,
	Texture,
	Scalar,
	Vector,
	String,
	DynamicExpression,
	Attribute,
	SystemAttribute,
	ToolAttribute,
	PreservedBlock,
	Include,
}

public sealed record MaterialTexture( string Parameter, MaterialTextureRole Role, char? Layer, string? Path, float[]? Constant );

public enum MaterialSyntax
{
	KeyValues1,
	Kv3,
}

// Names compare without case, as the material compiler's do.
public sealed class MaterialSource : SourceAsset
{
	public ISourceDocument? Document { get; init; }

	public KVObject? Layer { get; init; }
	public MaterialSyntax Syntax { get; init; }

	public string Shader { get; internal set; } = "";

	public string ShaderPath { get; internal set; } = "";

	public Dictionary<string, int> Features { get; } = new( StringComparer.OrdinalIgnoreCase );
	public List<MaterialTexture> Textures { get; } = [];
	public Dictionary<string, float> Scalars { get; } = new( StringComparer.OrdinalIgnoreCase );
	public Dictionary<string, float[]> Vectors { get; } = new( StringComparer.OrdinalIgnoreCase );
	public Dictionary<string, string> Strings { get; } = new( StringComparer.OrdinalIgnoreCase );
	public Dictionary<string, string> DynamicExpressions { get; } = new( StringComparer.OrdinalIgnoreCase );
	public Dictionary<string, string> Attributes { get; } = new( StringComparer.OrdinalIgnoreCase );
	public Dictionary<string, string> SystemAttributes { get; } = new( StringComparer.OrdinalIgnoreCase );
	public Dictionary<string, string> ToolAttributes { get; } = new( StringComparer.OrdinalIgnoreCase );
	public List<KVProperty> PreservedBlocks { get; } = [];
	public List<string> Includes { get; } = [];

	public List<(string Name, MaterialParameterCategory Category)> Parameters { get; } = [];

	public string? PhysicsSurface => SystemAttributes.GetValueOrDefault( "PhysicsSurfaceProperties" );

	public MaterialTexture? Texture( MaterialTextureRole role, char? layer = null ) => Textures.FirstOrDefault( x => x.Role == role && x.Layer == layer );

	public float Scalar( string name, float fallback ) => Scalars.TryGetValue( name, out var v ) ? v : fallback;

	public bool Feature( string name ) => Features.TryGetValue( name, out var v ) && v != 0;
}
