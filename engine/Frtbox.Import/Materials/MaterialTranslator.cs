using System.Numerics;
using Frtbox.Assets.Materials;
using Frtbox.Assets.Paths;
using Frtbox.Import.Textures;

namespace Frtbox.Import.Materials;

// Parameter meanings come from the material files' names and behaviour observed in s&box, never from Valve's shader source.
public static class MaterialTranslator
{
	static readonly HashSet<string> StandardShaders = new( StringComparer.OrdinalIgnoreCase )
	{
		"shaders/complex.shader", "shaders/generic.shader", "shaders/simple.shader", "shaders/vr_complex.shader", "shaders/vr_simple.shader",
	};

	static readonly Dictionary<string, MaterialFeatures> FeatureFlags = new( StringComparer.OrdinalIgnoreCase )
	{
		["F_TRANSLUCENT"] = MaterialFeatures.Translucent,
		["F_ADDITIVE_BLEND"] = MaterialFeatures.Additive,
		["F_ADDITIVE"] = MaterialFeatures.Additive,
		["F_ALPHA_TEST"] = MaterialFeatures.AlphaTest,
		["F_RENDER_BACKFACES"] = MaterialFeatures.TwoSided,
		["F_NO_CULLING"] = MaterialFeatures.TwoSided,
		["F_UNLIT"] = MaterialFeatures.Unlit,
		["F_SELF_ILLUM"] = MaterialFeatures.SelfIllum,
		["F_METALNESS_TEXTURE"] = MaterialFeatures.MetalnessTexture,
		["F_TINT_MASK"] = MaterialFeatures.TintMask,
		["F_NO_ZTEST"] = MaterialFeatures.NoDepthTest,
	};

	// The renderer always shades specular and reflections, the importer picks compressed formats itself, and the sprite flags are the unlit shader's whole job.
	public static readonly IReadOnlySet<string> AcceptedFeatures = new HashSet<string>( StringComparer.OrdinalIgnoreCase )
	{
		"F_SPECULAR", "F_DYNAMIC_REFLECTIONS", "F_TEXTURE_FORMAT2", "F_TEXTURED", "F_EDITOR_MATERIAL", "F_WORLD_SPACE_SIZE", "F_PER_POINT_SIZE",
	};

	public static IReadOnlySet<string> HandledFeatures { get; } = new HashSet<string>( FeatureFlags.Keys, StringComparer.OrdinalIgnoreCase );

	static readonly (MaterialTextureRole Role, string Uniform, string? DefaultPath, float[]? DefaultConstant)[] Slots =
	[
		(MaterialTextureRole.Color, "g_tColor", "materials/default/default_color.tga", null),
		(MaterialTextureRole.Normal, "g_tNormal", "materials/default/default_normal.tga", null),
		(MaterialTextureRole.Roughness, "g_tRoughness", "materials/default/default_rough.tga", null),
		(MaterialTextureRole.AmbientOcclusion, "g_tAmbientOcclusion", "materials/default/default_ao.tga", null),
		(MaterialTextureRole.Metalness, "g_tMetalness", null, [0, 0, 0, 1]),
		(MaterialTextureRole.SelfIllumMask, "g_tSelfIllumMask", null, [1, 1, 1, 1]),
		(MaterialTextureRole.Translucency, "g_tTranslucency", null, [1, 1, 1, 1]),
		(MaterialTextureRole.TintMask, "g_tTintMask", null, [1, 1, 1, 1]),
	];

	public static MaterialShaderKind Classify( string shaderPath )
	{
		var path = AssetPath.Normalize( shaderPath );
		if ( StandardShaders.Contains( path ) ) return MaterialShaderKind.Standard;
		if ( path.Equals( "shaders/sky.shader", StringComparison.OrdinalIgnoreCase ) ) return MaterialShaderKind.Sky;
		if ( path.Equals( "shaders/error.shader", StringComparison.OrdinalIgnoreCase ) ) return MaterialShaderKind.Error;
		var leaf = path[( path.LastIndexOf( '/' ) + 1 )..];
		if ( leaf.StartsWith( "tools_", StringComparison.OrdinalIgnoreCase ) || leaf is "unlit.shader" or "line.shader" or "sprite.shader" ) return MaterialShaderKind.Unlit;
		return MaterialShaderKind.Standard;
	}

	public static bool IsKnownShader( string shaderPath ) =>
		StandardShaders.Contains( AssetPath.Normalize( shaderPath ) ) || Classify( shaderPath ) != MaterialShaderKind.Standard;

	public static MaterialData Translate( MaterialSource m )
	{
		var kind = Classify( m.ShaderPath );
		var data = new MaterialData { Path = m.SourcePath, Kind = kind, SourceShader = m.ShaderPath };
		if ( m.ShaderPath.Length == 0 ) data.Warnings.Add( "the material names no shader; drawn with the standard material" );
		else if ( !IsKnownShader( m.ShaderPath ) ) data.Warnings.Add( $"custom shader {m.ShaderPath} is not translated; drawn with the standard material" );

		foreach ( var (name, value) in m.Features )
		{
			if ( value == 0 ) continue;
			if ( FeatureFlags.TryGetValue( name, out var flag ) ) data.Features |= flag;
			else if ( !AcceptedFeatures.Contains( name ) ) data.IgnoredFeatures.Add( name );
		}
		if ( kind == MaterialShaderKind.Unlit ) data.Features |= MaterialFeatures.Unlit;

		switch ( kind )
		{
			case MaterialShaderKind.Sky: Sky( m, data ); break;
			case MaterialShaderKind.Error: break;
			default: Surface( m, data ); break;
		}
		return data;
	}

	static void Surface( MaterialSource m, MaterialData data )
	{
		data.Vectors["g_vColorTint"] = Vector( m, data, "g_vColorTint", Vector4.One );
		var scale = Vector( m, data, "g_vTexCoordScale", Vector4.One );
		var offset = Vector( m, data, "g_vTexCoordOffset", Vector4.Zero );
		// One tiling for every texture, the colour's (observed: s&box ignores per-texture tiling on complex materials).
		data.Vectors["g_vTexCoordScaleOffset"] = new Vector4( scale.X, scale.Y, offset.X, offset.Y );
		// Observed: roughness = texture ^ g_flRoughnessScaleFactor (so 0 is fully rough whatever the texture).
		data.Floats["g_flRoughnessScaleFactor"] = Scalar( m, data, "g_flRoughnessScaleFactor", 1 );
		data.Floats["g_flMetalness"] = Scalar( m, data, "g_flMetalness", Frtbox.Assets.Conventions.DefaultMetalnessScalar );
		data.Floats["g_flOpacityScale"] = Scalar( m, data, "g_flOpacityScale", 1 );
		data.Floats["g_flAlphaTestReference"] = Scalar( m, data, "g_flAlphaTestReference", 0.5f );
		// Observed: emission = mask × tint × scale (clamped to 1) × 2^brightness, multiplied by the base colour by the albedo factor.
		data.Vectors["g_vSelfIllumTint"] = Vector( m, data, "g_vSelfIllumTint", Vector4.One );
		data.Floats["g_flSelfIllumScale"] = Math.Clamp( Scalar( m, data, "g_flSelfIllumScale", 1 ), 0, 1 );
		data.Floats["g_flSelfIllumBrightness"] = Scalar( m, data, "g_flSelfIllumBrightness", 0 );
		data.Floats["g_flSelfIllumAlbedoFactor"] = Scalar( m, data, "g_flSelfIllumAlbedoFactor", 1 );

		foreach ( var (role, uniform, defaultPath, defaultConstant) in Slots )
		{
			var texture = m.Texture( role );
			// Older shaders (generic.shader) give glossiness instead: roughness is its inverse.
			if ( role == MaterialTextureRole.Roughness && texture is null && m.Texture( MaterialTextureRole.Glossiness ) is { } gloss )
			{
				texture = gloss;
				data.Features |= MaterialFeatures.GlossinessTexture;
			}
			var settings = TextureImportSettings.For( role );
			if ( role == MaterialTextureRole.Translucency && texture is not null ) data.Features |= MaterialFeatures.TranslucencyTexture;
			if ( texture is not null ) data.Textures.Add( new MaterialTextureBinding( uniform, texture.Path, texture.Constant, settings ) );
			else if ( role == MaterialTextureRole.Metalness && data.Features.HasFlag( MaterialFeatures.MetalnessTexture ) )
				// A metalness texture that isn't given is the common inputs' default (fully metal); the scalar path is unaffected.
				data.Textures.Add( new MaterialTextureBinding( uniform, null, [Frtbox.Assets.Conventions.DefaultMetalnessTexture, 0, 0, 1], settings ) );
			else data.Textures.Add( new MaterialTextureBinding( uniform, defaultPath, defaultConstant, settings ) );
		}

		foreach ( var t in m.Textures )
		{
			if ( t.Layer is not null ) data.Warnings.Add( $"{t.Parameter}: layered (blend) materials draw layer A only" );
			else if ( !Slots.Any( s => s.Role == t.Role ) && !( t.Role == MaterialTextureRole.Glossiness && data.Features.HasFlag( MaterialFeatures.GlossinessTexture ) ) ) data.Warnings.Add( $"{t.Parameter} ({t.Role}) is not used by the standard material" );
		}
	}

	static void Sky( MaterialSource m, MaterialData data )
	{
		var sky = m.Textures.FirstOrDefault( t => t.Parameter.Equals( "SkyTexture", StringComparison.OrdinalIgnoreCase ) ) ?? m.Textures.FirstOrDefault();
		data.Textures.Add( new MaterialTextureBinding( "g_tSky", sky?.Path, sky?.Constant ?? ( sky?.Path is null ? [0.5f, 0.5f, 0.5f, 1] : null ),new TextureImportSettings { Kind = TextureKind.Hdr, Mipmaps = false } ) );
		// Exposure biases are in stops; the render-only one changes what is drawn, not what the sky lights.
		data.Floats["g_flBrightnessExposureBias"] = Scalar( m, data, "g_flBrightnessExposureBias", 0 );
		data.Floats["g_flRenderOnlyExposureBias"] = Scalar( m, data, "g_flRenderOnlyExposureBias", 0 );
		if ( sky is null ) data.Warnings.Add( "the sky material names no SkyTexture" );
	}

	static float Scalar( MaterialSource m, MaterialData data, string name, float fallback )
	{
		float v = m.Scalar( name, fallback );
		if ( float.IsFinite( v ) ) return v;
		data.Warnings.Add( $"{name} is {v}; using {fallback}" );
		return fallback;
	}

	static Vector4 Vector( MaterialSource m, MaterialData data, string name, Vector4 fallback )
	{
		Vector4 r;
		if ( !m.Vectors.TryGetValue( name, out var v ) ) r = m.Scalars.TryGetValue( name, out var s ) ? new Vector4( s ) : fallback;
		else r = new Vector4( v.Length > 0 ? v[0] : fallback.X, v.Length > 1 ? v[1] : fallback.Y, v.Length > 2 ? v[2] : fallback.Z, v.Length > 3 ? v[3] : fallback.W );
		if ( float.IsFinite( r.X ) && float.IsFinite( r.Y ) && float.IsFinite( r.Z ) && float.IsFinite( r.W ) ) return r;
		data.Warnings.Add( $"{name} is {r}; non-finite components use {fallback}" );
		return new Vector4( float.IsFinite( r.X ) ? r.X : fallback.X, float.IsFinite( r.Y ) ? r.Y : fallback.Y, float.IsFinite( r.Z ) ? r.Z : fallback.Z, float.IsFinite( r.W ) ? r.W : fallback.W );
	}
}
