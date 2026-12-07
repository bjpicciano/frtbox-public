// debug_show_texture: f&rtbox's own, MIT (LICENSE.md). Written from what the engine's MIT C# asks of it, without reference
// to any earlier shader of this name: Borealis's IdsViewLayer draws it over the whole frame (GpuDevice's
// GpuPassMaterial.IdsView, DrawFullscreen in its Default mode) with its texture as DebugTexture, D_DEBUG_SHOW_TEXTURE_MODE 3
// ("its RGBA mode: blended over the frame by its alpha") and D_DEBUG_SHOW_TEXTURE_SRGB 0. The conventions are those of
// copytexture beside it (the engine's fullscreen geometry, already in clip space).
//
// Our choices where the C# says nothing: modes 0 to 2 show the texture opaque, its colour, its red as grey and its alpha
// as grey; D_DEBUG_SHOW_TEXTURE_SRGB 1 encodes the colour to sRGB, for a target bound through a linear view.

#include "sbox/pass.slangh"

Mode( Default );

#include "sbox/system.slangh" // first include in common

struct ShowVertex
{
	float3 position : POSITION < Semantic( PosXyz ); >;
	float2 uv : TEXCOORD0 < Semantic( LowPrecisionUv ); >;
};

struct ShowPixel
{
	float4 position : SV_Position;
	float2 uv : TEXCOORD0;
};

#if ( PROGRAM == VFX_PROGRAM_VS )

	[shader( "vertex" )] ShowPixel MainVs( ShowVertex v )
	{
		ShowPixel o;
		o.position = float4( v.position.xy, 0.0, 1.0 );
		o.uv = v.uv;
		return o;
	}

#endif

#if ( PROGRAM == VFX_PROGRAM_PS )
	#include "sbox/math.slangh"

	DynamicCombo( D_DEBUG_SHOW_TEXTURE_MODE, 0..3, Sys( ALL ) );
	DynamicCombo( D_DEBUG_SHOW_TEXTURE_SRGB, 0..1, Sys( ALL ) );

	RenderState( DepthEnable, false );
	RenderState( DepthWriteEnable, false );
	RenderState( CullMode, NONE );

	#if ( D_DEBUG_SHOW_TEXTURE_MODE == 3 )
		// Straight alpha over what's there
		RenderState( BlendEnable, true );
		RenderState( SrcBlend, SRC_ALPHA );
		RenderState( DstBlend, INV_SRC_ALPHA );
		RenderState( SrcBlendAlpha, ZERO );
		RenderState( DstBlendAlpha, ONE );
	#endif

	Texture2D Shown < Attribute( "DebugTexture" ); SrgbRead( false ); >;

	[shader( "pixel" )] float4 MainPs( ShowPixel p ) : SV_Target0
	{
		float4 texel = Shown.SampleLevel( g_sPointClamp, p.uv, 0 );
		float4 color;
		#if ( D_DEBUG_SHOW_TEXTURE_MODE == 1 )
			color = float4( texel.rrr, 1.0 );
		#elif ( D_DEBUG_SHOW_TEXTURE_MODE == 2 )
			color = float4( texel.aaa, 1.0 );
		#elif ( D_DEBUG_SHOW_TEXTURE_MODE == 3 )
			color = texel;
		#else
			color = float4( texel.rgb, 1.0 );
		#endif

		#if ( D_DEBUG_SHOW_TEXTURE_SRGB )
			color.rgb = SrgbLinearToGamma( max( color.rgb, 0.0 ) );
		#endif
		return color;
	}

#endif
