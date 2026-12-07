// error: f&rtbox's own, MIT (LICENSE.md). Written from what the engine's MIT C# asks of it, without reference to any
// earlier shader of this name: Borealis.Backend's BackendDevice draws materials/error.vmat, which names this shader, in
// place of any material whose shader won't load, loading it as a standalone module (ShaderLibrary), and ShaderFile gives
// the error shader's one mode to every layer that asks (a depth prepass, a shadow map, the forward pass). So it is a
// standalone module with a single mode that draws any mesh, built as Facepunch's scene_renderer_mesh draws one (the
// instance's transform, reverse depth), painting it a magenta and black checkerboard in world space, unlit: the
// long-standing convention for a missing asset, seen at once whatever the lighting. The checker is the parity of the
// world-space cell a point falls in along each axis.

#include "sbox/pass.slangh"

Mode( Default );

#include "sbox/system.slangh" // first include in common
#include "sbox/view.slangh"

struct MeshVertex
{
	float3 position : POSITION < Semantic( PosXyz ); >;
	uint instance : TEXCOORD13 < Semantic( InstanceTransformUv ); >;
};

struct MeshPixel
{
	float3 world : TEXCOORD0;
	#if ( PROGRAM == VFX_PROGRAM_VS )
		float4 position : SV_Position;
	#endif
};

#if ( PROGRAM == VFX_PROGRAM_VS )
	#include "sbox/instancing.slangh"

	[shader( "vertex" )] MeshPixel MainVs( const MeshVertex v )
	{
		MeshPixel o;
		float3x4 objectToWorld = GetTransformMatrix( v.instance );
		o.world = mul( objectToWorld, float4( v.position, 1.0 ) );
		o.position = Position3WsToPs( o.world );
		return o;
	}

#endif

#if ( PROGRAM == VFX_PROGRAM_PS )
	// Reverse depth: nearer is greater
	RenderState( DepthEnable, true );
	RenderState( DepthWriteEnable, true );
	RenderState( DepthFunc, GREATER_EQUAL );
	RenderState( CullMode, NONE );

	// A cell's edge in world units (inches): about a hand's width, readable on props and on walls alike
	static const float CellSize = 16.0;

	static const float3 Magenta = float3( 1.0, 0.0, 1.0 );
	static const float3 Dark = float3( 0.02, 0.0, 0.02 );

	[shader( "pixel" )] float4 MainPs( MeshPixel p ) : SV_Target0
	{
		// A hair inside the cell, so a face lying exactly on a cell boundary doesn't flicker between two
		int3 cell = int3( floor( p.world / CellSize + 1e-3 ) );
		bool odd = ( ( cell.x + cell.y + cell.z ) & 1 ) != 0;
		return float4( odd ? Magenta : Dark, 1.0 );
	}

#endif
