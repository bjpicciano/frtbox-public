// tools_selection_overlay: f&rtbox's own, MIT (LICENSE.md). Written from what the engine's MIT C# and its core materials ask
// of it, without reference to any earlier shader of this name: Sandbox.Engine's ToolRenderContext.DrawTriangles draws the
// mesh tools' selected faces through materials/tools/selection_overlay.vmat (and selection_overlay_nocull.vmat, which sets
// F_NO_CULLING, for faces seen from behind) as a triangle list of ToolVertex: a position in the object's space, a Color32,
// a normal and a texcoord, in the overlay layer over the finished scene. The materials set g_vOverrideColor and
// g_OverrideColorFactor; Borealis.Vulkan.Test's ExpressionRenderStatesFollowTheirFeature has its cull mode back, or none
// with F_NO_CULLING.
//
// Our choices where the C# says nothing: colours are sRGB bytes made linear and blended by their alpha, as the gizmo lines
// beside them are; the override colour replaces the vertex colour by its factor; the faces are depth tested against the
// scene and write no depth, so the edges drawn after them stay on top.

// HEADER: DevShader = true;
// HEADER: CompileTargets = ( IS_SM_50 && ( PC || VULKAN ) );
// HEADER: Description = "Selected faces for tools";

#include "sbox/pass.slangh"

Mode( Default );
Mode( Forward );

Feature( F_NO_CULLING, 0..1 );

#include "sbox/system.slangh" // first include in common
#include "sbox/view.slangh"
#include "sbox/math.slangh"

struct VS_INPUT
{
	float3 vPositionOs : POSITION < Semantic( PosXyz ); >;
	float4 vColor : COLOR0 < Semantic( Color ); >;
	uint nInstanceTransformID : TEXCOORD13 < Semantic( InstanceTransformUv ); >;
};

struct PS_INPUT
{
	float4 vColor : COLOR0;
	float4 vPositionPs : SV_Position;
	property float4 vPositionSs { get { return vPositionPs; } }
};

#include "sbox/instancing.slangh"

float4 g_vOverrideColor < UiType( Color ); Default4( 0.0, 0.0, 0.0, 0.0 ); UiGroup( "Override Color" ); Attribute( "g_vOverrideColor" ); >;
float g_OverrideColorFactor < Default( 0.0 ); Range( 0, 1 ); UiGroup( "Override Color" ); Attribute( "g_OverrideColorFactor" ); >;

[shader( "vertex" )] PS_INPUT MainVs( VS_INPUT i )
{
	float3x4 matObjectToWorld = GetTransformMatrix( i.nInstanceTransformID );
	float3 vPositionWs = mul( matObjectToWorld, float4( i.vPositionOs, 1.0 ) );

	float4 vColor = float4( SrgbGammaToLinear( i.vColor.rgb ), i.vColor.a );
	float4 vOverride = float4( SrgbGammaToLinear( g_vOverrideColor.rgb ), g_vOverrideColor.a );

	PS_INPUT o;
	o.vPositionPs = Position3WsToPs( vPositionWs );
	o.vColor = lerp( vColor, vOverride, g_OverrideColorFactor );
	return o;
}

RenderState( FillMode, SOLID );
RenderState( CullMode, F_NO_CULLING ? NONE : BACK );
RenderState( DepthEnable, true );
RenderState( DepthWriteEnable, false );
RenderState( BlendEnable, true );
RenderState( SrcBlend, SRC_ALPHA );
RenderState( DstBlend, INV_SRC_ALPHA );

[shader( "pixel" )] float4 MainPs( PS_INPUT i ) : SV_Target0
{
	return i.vColor;
}
