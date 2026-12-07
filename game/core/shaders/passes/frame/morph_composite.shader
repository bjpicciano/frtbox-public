// morph_composite: f&rtbox's own, MIT (LICENSE.md). Written from what the engine's MIT C# asks of it, without reference to
// any earlier shader of this name: Borealis.Backend's MorphAtlas.Generate clears the frame's composite morph atlas (RGBA16F)
// and draws, additively, one rectangle per weighted morph of each morphing mesh: D_COMPOSITETYPE 0 into the left half
// (position deltas), 1 into the right half (normal deltas and wrinkle). Skinning reads the sums back (sbox/morph.slangh:
// position .xyz from the left, normal .xyz and wrinkle .w from the right). Each vertex (MorphAtlas.Vertex) carries its
// clip-space corner with the morph's weight and delayed weight, the source rectangle's uv for both bundles, each bundle's
// per-channel offset and range, and the bindless index of the mesh's morph texture. A texel decodes as
// offset + value * range (MorphSet's encoding: 16-bit values scaled into each channel's range). The position bundle's
// fourth channel (speed) picks the weight a texel follows, the weight at 0 and the delayed weight at 1, as runtime morph
// sets (speed 0) apply theirs as set.

#include "sbox/pass.slangh"

Mode( Default );

#include "sbox/system.slangh" // first include in common
#include "sbox/view.slangh"
#include "sbox/classes/bindless.slangh"

struct CompositeVertex
{
	float4 corner : POSITION < Semantic( PosXyz ); >; // clip xy, weight, delayed weight
	float4 uv : TEXCOORD0; // the position bundle's source uv, then the normal bundle's
	float4 positionOffsets : TEXCOORD1;
	float4 positionRanges : TEXCOORD2;
	uint source : TEXCOORD3; // bindless index of the morph texture
	float4 normalOffsets : TEXCOORD4;
	float4 normalRanges : TEXCOORD5;
};

struct CompositePixel
{
	float4 uv : TEXCOORD0;
	nointerpolation float2 weights : TEXCOORD1;
	nointerpolation float4 positionOffsets : TEXCOORD2;
	nointerpolation float4 positionRanges : TEXCOORD3;
	nointerpolation uint source : TEXCOORD4;
	nointerpolation float4 normalOffsets : TEXCOORD5;
	nointerpolation float4 normalRanges : TEXCOORD6;
	#if ( PROGRAM == VFX_PROGRAM_VS )
		float4 position : SV_Position;
	#endif
};

#if ( PROGRAM == VFX_PROGRAM_VS )

	[shader( "vertex" )] CompositePixel MainVs( CompositeVertex v )
	{
		CompositePixel o;
		o.position = float4( v.corner.xy, 0.0, 1.0 );
		o.weights = v.corner.zw;
		o.uv = v.uv;
		o.positionOffsets = v.positionOffsets;
		o.positionRanges = v.positionRanges;
		o.source = v.source;
		o.normalOffsets = v.normalOffsets;
		o.normalRanges = v.normalRanges;
		return o;
	}

#endif

#if ( PROGRAM == VFX_PROGRAM_PS )
	DynamicCombo( D_COMPOSITETYPE, 0..1, Sys( ALL ) );

	// Every morph adds into the cleared atlas
	RenderState( BlendEnable, true );
	RenderState( SrcBlend, ONE );
	RenderState( DstBlend, ONE );
	RenderState( SrcBlendAlpha, ONE );
	RenderState( DstBlendAlpha, ONE );
	RenderState( DepthEnable, false );
	RenderState( DepthWriteEnable, false );
	RenderState( CullMode, NONE );

	float4 Decode( uint source, float2 uv, float4 offsets, float4 ranges )
	{
		// One source texel for each atlas texel: the rectangles map texel centre to texel centre
		float4 value = Bindless::GetTexture2D( int( source ) ).SampleLevel( g_sPointClamp, uv, 0 );
		return offsets + value * ranges;
	}

	[shader( "pixel" )] float4 MainPs( CompositePixel p ) : SV_Target0
	{
		float4 position = Decode( p.source, p.uv.xy, p.positionOffsets, p.positionRanges );
		float weight = lerp( p.weights.x, p.weights.y, saturate( position.w ) );

		#if ( D_COMPOSITETYPE == 0 )
			return float4( position.xyz * weight, 0.0 );
		#else
			float4 normal = Decode( p.source, p.uv.zw, p.normalOffsets, p.normalRanges );
			return normal * weight;
		#endif
	}

#endif
