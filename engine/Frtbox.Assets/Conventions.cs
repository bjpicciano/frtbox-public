using System.Numerics;

namespace Frtbox.Assets;

public static class Conventions
{
	// s&box model and world space: right-handed, +X forward, +Y left, +Z up, in inches.
	public const float MetresPerInch = 0.0254f;
	public const float InchesPerMetre = 1 / MetresPerInch;

	public const bool FrontFacesCounterClockwise = true;

	public static void ReverseWinding( ReadOnlySpan<int> source, Span<int> destination )
	{
		if ( destination.Length < source.Length ) throw new ArgumentException( "destination is shorter than source", nameof( destination ) );
		for ( int i = 0; i + 2 < source.Length; i += 3 )
		{
			int a = source[i], b = source[i + 1], c = source[i + 2];
			destination[i] = a;
			destination[i + 1] = c;
			destination[i + 2] = b;
		}
		for ( int i = source.Length - source.Length % 3; i < source.Length; i++ ) destination[i] = source[i];
	}

	// Evidence: the MIT normal.hlsl TransformNormal negates tangent-space Y, so green is sampled along -V.
	public const bool NormalMapGreenUp = true;

	public const bool UvOriginTopLeft = true;

	// Used unconverted: the MIT material.hlsl multiplies g_flTintColor into the albedo as written.
	public const bool ColorParametersAreLinear = true;

	// Defaults from the MIT Material.CommonInputs.hlsl.

	public sealed record InputTexture( string Name, bool Srgb, Vector4 Default );

	public static IReadOnlyDictionary<string, InputTexture> CommonInputs { get; } = new Dictionary<string, InputTexture>( StringComparer.OrdinalIgnoreCase )
	{
		["TextureColor"] = new( "TextureColor", true, new Vector4( 1, 1, 1, 1 ) ),
		["TextureNormal"] = new( "TextureNormal", false, new Vector4( 0.5f, 0.5f, 1, 1 ) ),
		["TextureRoughness"] = new( "TextureRoughness", false, new Vector4( 0.5f, 0.5f, 0.5f, 1 ) ),
		["TextureMetalness"] = new( "TextureMetalness", false, new Vector4( 1, 1, 1, 1 ) ),
		["TextureAmbientOcclusion"] = new( "TextureAmbientOcclusion", false, new Vector4( 1, 1, 1, 1 ) ),
		["TextureBlendMask"] = new( "TextureBlendMask", false, new Vector4( 1, 1, 1, 1 ) ),
		["TextureTranslucency"] = new( "TextureTranslucency", false, new Vector4( 1, 1, 1, 1 ) ),
		["TextureTintMask"] = new( "TextureTintMask", false, new Vector4( 1, 1, 1, 1 ) ),
	};

	// materials/default/default_rough.tga is this mid-grey.
	public const float DefaultRoughness = 0.5f;

	// Shaders on the common inputs take metalness from the texture, fully metal when it is missing.
	public const float DefaultMetalnessTexture = 1.0f;

	// complex without F_METALNESS_TEXTURE uses the scalar g_flMetalness.
	public const float DefaultMetalnessScalar = 0.0f;

	public sealed record PackedChannel( string Channels, string Input, bool Srgb )
	{
		public Vector4 Default => CommonInputs[Input].Default;
	}

	// From the MIT Channel() annotations.
	public static IReadOnlyDictionary<string, IReadOnlyList<PackedChannel>> CommonPacking { get; } = new Dictionary<string, IReadOnlyList<PackedChannel>>
	{
		["g_tColor"] = [new( "RGB", "TextureColor", true ), new( "A", "TextureTranslucency", false )],
		["g_tNormal"] = [new( "RGB", "TextureNormal", false ), new( "A", "TextureTintMask", false )],
		["g_tRma"] = [new( "R", "TextureRoughness", false ), new( "G", "TextureMetalness", false ), new( "B", "TextureAmbientOcclusion", false ), new( "A", "TextureBlendMask", false )],
	};
}
