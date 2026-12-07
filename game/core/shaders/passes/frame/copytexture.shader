// copytexture: f&rtbox's own, MIT (LICENSE.md). Written from what the engine's MIT C# asks of it, without reference to
// any earlier shader of this name: Sandbox.Rendering's SceneBridge.Gpu (CopyFrame: the frame's colour into the output,
// mirrored, sRGB-encoded for an 8-bit target, laid over what earlier cameras drew), Borealis's OutputFlipLayer (a
// mirrored copy into part of a target, by SourceUvScaleBias) and the editor's raytraced preview (an image tinted by
// ColorTint). The conventions are those of the Facepunch-authored shaders beside it (depthresolve, pp_uber's output).
//
// What it binds: CustomTexture1, the image; ColorTint, multiplied into what is read; SourceUvScaleBias, the source
// rectangle as uv * xy + zw; FlipX and FlipY, mirrored reads. Combos: D_SRGB_TRANSFER encodes linear colour to sRGB for
// a target bound through a linear view; D_OVER lays a premultiplied image over the target by its alpha; D_MSAA_COLOR
// reads a multisampled image, averaging its samples (a box resolve); D_MSAA and D_VOLUME_TEXTURE are set to 0 by every
// caller and change nothing.

#include "sbox/pass.slangh"

Mode( Default );
Mode( Forward );

#include "sbox/system.slangh" // first include in common

struct CopyVertex
{
	float3 position : POSITION < Semantic( PosXyz ); >;
	float2 uv : TEXCOORD0 < Semantic( LowPrecisionUv ); >;
};

struct CopyPixel
{
	float4 position : SV_Position;
	float2 uv : TEXCOORD0;
};

#if ( PROGRAM == VFX_PROGRAM_VS )

	// The engine's fullscreen geometry is already in clip space
	[shader( "vertex" )] CopyPixel MainVs( CopyVertex v )
	{
		CopyPixel o;
		o.position = float4( v.position.xy, 0.0, 1.0 );
		o.uv = v.uv;
		return o;
	}

#endif

#if ( PROGRAM == VFX_PROGRAM_PS )
	#include "sbox/math.slangh"

	DynamicCombo( D_SRGB_TRANSFER, 0..1, Sys( ALL ) );
	DynamicCombo( D_OVER, 0..1, Sys( ALL ) );
	DynamicCombo( D_MSAA_COLOR, 0..1, Sys( ALL ) );
	DynamicCombo( D_MSAA, 0..1, Sys( ALL ) );
	DynamicCombo( D_VOLUME_TEXTURE, 0..1, Sys( ALL ) );

	RenderState( DepthEnable, false );
	RenderState( DepthWriteEnable, false );
	RenderState( CullMode, NONE );

	#if ( D_OVER )
		// Premultiplied "over": the image's colour plus what was there, scaled by what the image leaves uncovered
		RenderState( BlendEnable, true );
		RenderState( SrcBlend, ONE );
		RenderState( DstBlend, INV_SRC_ALPHA );
		RenderState( SrcBlendAlpha, ONE );
		RenderState( DstBlendAlpha, INV_SRC_ALPHA );
	#endif

	// Read as stored: a copy that encodes says so with D_SRGB_TRANSFER
	#if ( D_MSAA_COLOR )
		Texture2DMS<float4> Image < Attribute( "CustomTexture1" ); SrgbRead( false ); >;
	#else
		Texture2D Image < Attribute( "CustomTexture1" ); SrgbRead( false ); >;
	#endif

	float4 ColorTint < Attribute( "ColorTint" ); Default4( 1.0, 1.0, 1.0, 1.0 ); >;
	float4 SourceUvScaleBias < Attribute( "SourceUvScaleBias" ); Default4( 1.0, 1.0, 0.0, 0.0 ); >;
	bool FlipX < Attribute( "FlipX" ); >;
	bool FlipY < Attribute( "FlipY" ); >;

	float4 ReadImage( float2 uv )
	{
		#if ( D_MSAA_COLOR )
			uint width, height, samples;
			Image.GetDimensions( width, height, samples );
			int2 texel = int2( clamp( uv * float2( width, height ), 0.0, float2( width - 1, height - 1 ) ) );
			float4 sum = 0.0;
			for ( uint s = 0; s < samples; s++ ) sum += Image.Load( texel, s );
			return sum / max( samples, 1u );
		#else
			return Image.SampleLevel( g_sBilinearClamp, uv, 0 );
		#endif
	}

	[shader( "pixel" )] float4 MainPs( CopyPixel p ) : SV_Target0
	{
		float2 uv = p.uv;
		if ( FlipX ) uv.x = 1.0 - uv.x;
		if ( FlipY ) uv.y = 1.0 - uv.y;
		uv = uv * SourceUvScaleBias.xy + SourceUvScaleBias.zw;

		float4 color = ReadImage( uv ) * ColorTint;

		#if ( D_SRGB_TRANSFER )
			#if ( D_OVER )
				// Premultiplied: encode the colour the coverage carries, not the darkened sum
				float coverage = color.a;
				color.rgb = coverage > 0.0 ? SrgbLinearToGamma( color.rgb / coverage ) * coverage : 0.0;
			#else
				color.rgb = SrgbLinearToGamma( max( color.rgb, 0.0 ) );
			#endif
		#endif

		return color;
	}

#endif
