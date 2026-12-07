// debug_wireframe_2d: f&rtbox's own, MIT (LICENSE.md). Written from what the engine's MIT C# asks of it, without reference
// to any earlier shader of this name: Sandbox.Engine's ToolRenderContext.DrawScreenLines draws the editor's screen-space
// lines (the mesh tools' hover and selection hash marks) through materials/dev/debug_wireframe_2d.vmat, as a line list of
// ScreenVertex: a position already in clip space (x and y from the view's pixels, z 0.5, w 1), a Color32 and, in
// TEXCOORD1, the line's first point. It sets D_NO_ZTEST (always 1 for screen lines) and draws them translucent, over the
// scene. Colours are sRGB bytes made linear, as Facepunch's gizmo_line does with its vertex colours; alpha blends.

#include "sbox/pass.slangh"

Mode( Default );
Mode( Forward );

#include "sbox/system.slangh" // first include in common
#include "sbox/math.slangh"

struct ScreenVertex
{
	float4 position : POSITION < Semantic( PosXyz ); >;
	float4 color : COLOR0 < Semantic( Color ); >;
	float4 lineStart : TEXCOORD1; // the line's first point, clip space: carried, a solid line needs nothing of it
};

struct ScreenPixel
{
	float4 color : COLOR0;
	#if ( PROGRAM == VFX_PROGRAM_VS )
		float4 position : SV_Position;
	#endif
};

#if ( PROGRAM == VFX_PROGRAM_VS )

	[shader( "vertex" )] ScreenPixel MainVs( ScreenVertex v )
	{
		ScreenPixel o;
		o.position = v.position;
		o.color = float4( SrgbGammaToLinear( v.color.rgb ), v.color.a );
		return o;
	}

#endif

#if ( PROGRAM == VFX_PROGRAM_PS )
	DynamicCombo( D_NO_ZTEST, 0..1, Sys( ALL ) );

	RenderState( CullMode, NONE );
	RenderState( DepthWriteEnable, false );
	RenderState( BlendEnable, true );
	RenderState( SrcBlend, SRC_ALPHA );
	RenderState( DstBlend, INV_SRC_ALPHA );
	#if ( D_NO_ZTEST )
		RenderState( DepthEnable, false );
	#else
		// Reverse depth: nearer is greater
		RenderState( DepthEnable, true );
		RenderState( DepthFunc, GREATER_EQUAL );
	#endif

	[shader( "pixel" )] float4 MainPs( ScreenPixel p ) : SV_Target0
	{
		return p.color;
	}

#endif
