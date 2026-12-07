using System.Numerics;
using Frtbox.Assets.Materials;
using Frtbox.Import.Textures;

namespace Frtbox.Import.Materials;

public enum MaterialShaderKind
{
	Standard,
	Unlit,
	Sky,
	Error,
}

[Flags]
public enum MaterialFeatures
{
	None = 0,
	Translucent = 1 << 0,
	Additive = 1 << 1,
	AlphaTest = 1 << 2,
	TwoSided = 1 << 3,
	Unlit = 1 << 4,
	SelfIllum = 1 << 5,
	MetalnessTexture = 1 << 6,
	TintMask = 1 << 7,
	NoDepthTest = 1 << 8,
	TranslucencyTexture = 1 << 9,
	// Roughness is 1 − its value.
	GlossinessTexture = 1 << 10,
}

public sealed record MaterialTextureBinding( string Uniform, string? Path, float[]? Constant, TextureImportSettings Settings );

public sealed class MaterialData
{
	public string Path { get; init; } = "";
	public MaterialShaderKind Kind { get; init; }
	public MaterialFeatures Features { get; set; }
	public string SourceShader { get; init; } = "";
	public Dictionary<string, float> Floats { get; } = new( StringComparer.Ordinal );
	public Dictionary<string, Vector4> Vectors { get; } = new( StringComparer.Ordinal );
	public List<MaterialTextureBinding> Textures { get; } = [];
	public List<string> Warnings { get; } = [];
	public List<string> IgnoredFeatures { get; } = [];

	public bool IsBlended => ( Features & ( MaterialFeatures.Translucent | MaterialFeatures.Additive ) ) != 0;
}
