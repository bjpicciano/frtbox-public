// unlit: f&rtbox's own, MIT (LICENSE.md). Written from what the engine's MIT C# and test data ask of it, without reference
// to any earlier shader of this name: the material editor's description of the shader that had this name, kept as MIT
// test data (engine/Tests/Sandbox.Test.Integration/Data/MaterialDescriptions/unlit.txt: its features, F_TRANSLUCENT and
// F_ASPECT_FILL_FROM_CENTER, and their variables, TextureColor and g_vImageAspectRatio, which MaterialEditorDescriptionTests
// holds this module to), the materials that name it with a colour texture (the Integration tests' world_mapping.vmat, the
// content build's test materials), Frtbox.Import's MaterialTranslator (it draws without lights) and MaterialFiles.Blending
// (F_TRANSLUCENT makes a material translucent). So: the colour texture by the draw's tint, drawn as it is with no
// lights; translucent, blended by the texture's alpha.
//
// Our choices where the C# says nothing: no shared feature set (the description offers none of it); an unlit surface (Evaluate sets it so), and the engine owns its
// passes (depth, shadows, the tools' views) and fog; aspect fill shows an image of the given aspect ratio (width over height)
// on a square of uv, cropped about its centre so it fills it without stretching.
import sbox.surface.v1;

[Features( FeatureSet.None ), VertexLayout( VertexLayout.Standard )]
public struct Unlit : ISurface
{
	[Group( "Aspect Fill" ), Feature( "F_ASPECT_FILL_FROM_CENTER" )] bool AspectFill;
	[Group( "Translucent" ), Feature( "F_TRANSLUCENT" ), RenderState( "Blend: Alpha" )] bool UseTranslucent;

	// The colour and, translucent, the opacity in its alpha
	[Srgb, Opacity, InputWith( "TextureColor", "Color", "Default4( 1.0, 1.0, 1.0, 1.0 )" ), Pack( "RGBA: Color", "BC7" )] Texture2D Color;

	// Width over height of the image aspect fill shows
	[Group( "Aspect Fill" ), Range( 1, 16 ), ShowIf( "AspectFill != 0" )] float2 ImageAspectRatio = float2( 16, 9 );

	/// The uv cropped about its centre to show the image's middle at its own aspect ratio on a square.
	float2 AspectFilled( float2 uv )
	{
		float aspect = ImageAspectRatio.x / max( ImageAspectRatio.y, 1e-3 );
		float2 scale = aspect >= 1.0 ? float2( 1.0 / aspect, 1.0 ) : float2( 1.0, aspect );
		return ( uv - 0.5 ) * scale + 0.5;
	}

	public void Evaluate( SurfaceInput i, inout SurfaceOutput o )
	{
		float2 uv = AspectFill ? AspectFilled( i.Uv ) : i.Uv;
		float4 color = i.Sample( Color, uv );
		// The draw's tint and fade (not a mesh colour stream, which reads zero on a mesh without one)
		float4 tint = i.VertexTint;

		o.Albedo = color.rgb * tint.rgb;
		o.Roughness = 1;
		o.Metalness = 0;
		o.Specular = false;
		o.Unlit = true;

		// Opaque, it's the vertex alpha alone (a fading object); translucent, the colour's alpha too
		o.Opacity = tint.a;
		if ( UseTranslucent ) o.Opacity *= color.a;
	}
}
