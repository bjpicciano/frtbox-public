// tonemap_query: f&rtbox's own, MIT (LICENSE.md). Written from what the engine's MIT C# asks of it, without reference to
// any earlier shader of this name: Borealis.Backend's AutoExposure builds a luminance histogram one bucket a frame by
// drawing this over the middle of the frame inside an occlusion query, with no attachments (GraphicsContext.DrawCounted),
// so a pixel counts when it isn't discarded. The pixel is kept when its luminance lies in the bucket
// [LuminanceMin, LuminanceMax): log2 luminance with D_TONEMAP_LOG_LUM (the buckets span 2^-8 to 2^5, the outer two open
// ended), else linear luminance in 0..1, where anything brighter belongs to the top bucket. Counting a histogram with
// occlusion queries is the published technique of Valve's "Shading in Valve's Source Engine" (SIGGRAPH 2006 course,
// HDR rendering); luminance is the Rec. 709 weighting (sbox/math.slangh's Luminance).
//
// What it binds: ColorBuffer, the frame's exposed colour; LuminanceMin and LuminanceMax; UseAlphaForAutoExposure (meter
// alpha instead) and MeterRedAsMultisampled (meter red alone, for a frame resolved from multisampling), both 0 or 1.
// Combos: D_TONEMAP_LOG_LUM; D_MSAA_COLOR_BUFFER reads a multisampled colour sample by sample (set to 0 by the engine).
// Vertices: a 2D position already in clip space and the uv of the same rectangle of the frame.

#include "sbox/pass.slangh"

Mode( Default );
Mode( Forward );

#include "sbox/system.slangh" // first include in common

struct QueryVertex
{
	float2 position : POSITION < Semantic( position ); >;
	float2 uv : TEXCOORD0 < Semantic( texcoord ); >;
};

struct QueryPixel
{
	float4 position : SV_Position;
	float2 uv : TEXCOORD0;
};

#if ( PROGRAM == VFX_PROGRAM_VS )

	[shader( "vertex" )] QueryPixel MainVs( QueryVertex v )
	{
		QueryPixel o;
		o.position = float4( v.position, 0.0, 1.0 );
		o.uv = v.uv;
		return o;
	}

#endif

#if ( PROGRAM == VFX_PROGRAM_PS )
	#include "sbox/math.slangh"

	DynamicCombo( D_TONEMAP_LOG_LUM, 0..1, Sys( ALL ) );
	DynamicCombo( D_MSAA_COLOR_BUFFER, 0..1, Sys( ALL ) );

	// Only the query's count matters: nothing is written
	RenderState( ColorWriteEnable0, false );
	RenderState( DepthEnable, false );
	RenderState( DepthWriteEnable, false );
	RenderState( CullMode, NONE );

	#if ( D_MSAA_COLOR_BUFFER )
		Texture2DMS<float4> Frame < Attribute( "ColorBuffer" ); SrgbRead( false ); >;
	#else
		Texture2D Frame < Attribute( "ColorBuffer" ); SrgbRead( false ); >;
	#endif

	float LuminanceMin < Attribute( "LuminanceMin" ); Default( 0.0 ); >;
	float LuminanceMax < Attribute( "LuminanceMax" ); Default( 1.0 ); >;
	float UseAlphaForAutoExposure < Attribute( "UseAlphaForAutoExposure" ); Default( 0.0 ); >;
	float MeterRedAsMultisampled < Attribute( "MeterRedAsMultisampled" ); Default( 0.0 ); >;

	// Just under 1: in linear buckets a saturated pixel falls in the top one, [x, 1)
	static const float LinearCeiling = 0.99999;

	float Metered( float4 color )
	{
		if ( UseAlphaForAutoExposure > 0.5 ) return color.a;
		if ( MeterRedAsMultisampled > 0.5 ) return color.r;
		return Luminance( color.rgb );
	}

	#if ( D_MSAA_COLOR_BUFFER )
	[shader( "pixel" )] void MainPs( QueryPixel p, uint sampleIndex : SV_SampleIndex )
	#else
	[shader( "pixel" )] void MainPs( QueryPixel p )
	#endif
	{
		#if ( D_MSAA_COLOR_BUFFER )
			float4 color = Frame.Load( int2( p.position.xy ), sampleIndex );
		#else
			float4 color = Frame.SampleLevel( g_sPointClamp, p.uv, 0 );
		#endif

		float value = max( Metered( color ), 0.0 );
		#if ( D_TONEMAP_LOG_LUM )
			// log2 of zero is -inf, which the open-ended bottom bucket takes
			value = log2( max( value, 1e-20 ) );
		#else
			value = min( value, LinearCeiling );
		#endif

		if ( value < LuminanceMin || value >= LuminanceMax ) discard;
	}

#endif
