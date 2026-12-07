// tools_generic: f&rtbox's own, MIT (LICENSE.md). Written from what the engine's MIT C# and its core materials ask of it,
// without reference to any earlier shader of this name: core's materials/dev/debug_ghost_translucent.vmat (a two-sided,
// unlit, translucent cyan at 5% opacity, which the Integration tests put on a skinned model as its override),
// materials/dev/grid_editor_clear.vmat and materials/tools/grid_overlay.vmat (a translucent texture) and
// materials/tools/toolsblack.vmat (an opaque tools texture for mapping) set F_TRANSLUCENT, F_UNLIT, F_RENDER_BACKFACES,
// g_vColorTint, g_vTexCoordOffset, g_vTexCoordScale, g_vTexCoordScrollSpeed, TextureColor, TextureTranslucency and
// g_flOpacityScale; Frtbox.Import's MaterialTranslator counts the tools shaders among those that draw without lights; a
// material's translucent attribute follows F_TRANSLUCENT (MaterialFiles.Blending).
//
// Our choices where the C# says nothing: a surface diffuse only (rough, no specular), so a
// tools texture reads the same from every side; F_UNLIT draws the colour as it is; alpha test is offered beside
// translucency, as on the other surfaces; the tint is an sRGB colour as the material editor writes it.
import sbox.surface.v1;

[Features( FeatureSet.Sbox ), VertexLayout( VertexLayout.Standard ),
	ShaderFlag( "SupportsMappingDimensions" ), AttributeExpression( "renderbackfaces", "F_RENDER_BACKFACES" )]
public struct ToolsGeneric : ISurface
{
	[Group( "Translucent" ), Feature( "F_ALPHA_TEST" ), RenderState( "AlphaTest" )] bool UseAlphaTest;
	[Group( "Translucent" ), Feature( "F_TRANSLUCENT" ), RenderState( "Blend: Alpha" )] bool UseTranslucent;
	[Group( "Rendering" ), Feature( "F_RENDER_BACKFACES" ), RenderState( "TwoSided" )] bool RenderBackfaces;
	[Group( "Rendering" ), Feature( "F_UNLIT" ), Specialize] bool UseUnlit;

	// The colour; blended or alpha tested, with the translucency texture in its alpha
	[Group( "Color" ), Srgb, Opacity, TextureAttribute( "RepresentativeTexture" ),
		PackIf( "RGB: AlphaWeighted( Color, Translucency ); A: Translucency", "BC7", "UseTranslucent != 0 || UseAlphaTest != 0" ), Pack( "RGB: Color", "DXT1" )] Texture2D Color;
	[Group( "Color", 10, 20 ), Color] float3 ColorTint = float3( 1, 1, 1 );

	[Group( "Texture Coordinates", 80, 10 ), Range( 0, 100 )] float2 TexCoordScale = float2( 1, 1 );
	[Group( "Texture Coordinates" ), Order( 20 ), Range( -1, 1 )] float2 TexCoordOffset;
	[Group( "Texture Coordinates" ), Order( 30 ), Range( -10, 10 )] float2 TexCoordScrollSpeed;

	[Group( "Translucent" ), Range( 0, 1 ), ShowIf( "UseTranslucent != 0" )] float OpacityScale = 1;
	[Group( "Translucent" ), Range( 0.01, 0.99 ), ShowIf( "UseAlphaTest != 0" )] float AlphaTestReference = 0.5;

	public void Evaluate( SurfaceInput i, inout SurfaceOutput o )
	{
		float2 uv = i.Uv * TexCoordScale + TexCoordOffset + TexCoordScrollSpeed * i.Time;
		float4 color = i.Sample( Color, uv );
		// The draw's tint and fade (not a mesh colour stream, which reads zero on a mesh without one)
		float4 tint = i.VertexTint;

		o.Albedo = color.rgb * SrgbGammaToLinear( ColorTint ) * tint.rgb;
		o.Roughness = 1;
		o.Metalness = 0;
		o.Specular = false;
		o.Unlit = UseUnlit;

		o.Opacity = tint.a;
		if ( UseTranslucent ) o.Opacity *= color.a * OpacityScale;
		if ( UseAlphaTest )
		{
			o.Opacity *= color.a;
			o.AlphaTestReference = AlphaTestReference;
			o.OpacityUvScale = TexCoordScale;
		}
	}
}
