// sky: f&rtbox's own, MIT (LICENSE.md). Written from what the engine's MIT C# asks of it, without reference to any earlier
// shader of this name: Borealis's SkyLayer draws a world's sky material at the far plane, through Borealis.Backend's
// BackendContext.DrawSky, on the device's unit sky box, with SkyConstantBuffer_t (the sky's rotation, sky to world and
// world to sky, three rows each), SkyTint and the fog combos (D_FOG_TYPE as SkyFogType: none, by distance, by angle from
// the horizon; D_MIN_ANGULAR_FOG and the sines of the angles in FogMinStart/End, FogMaxStart/End). The material
// (core's materials/skybox/*.vmat) gives it SkyTexture, the image its cube g_tSkyTexture is made from, and two exposure biases in stops; its F_TEXTURE_FORMAT2
// is how the content side compresses that texture, not a combo here. The pass is built as
// Facepunch's atmosphere_sky is (a box about the camera, reverse depth, Fog::ApplySky); the look comes from the cube.
//
// The view direction is turned into the sky's frame and looks up the cube, as environment maps are looked up here (by
// world direction, z up). Angular fog is a linear ramp in the sine of the elevation between a range's start and end,
// fogged fully at the start; its colour is the scene fog's at the sky.

#include "sbox/pass.slangh"

Mode( Forward );

// The material editor's features, only these two (not sbox/features.slangh's): lighting only, and the sky texture's
// format (what the content side compresses it to)
Feature( F_LIGHTING_ONLY, 0..1, "Rendering" );
Feature( F_TEXTURE_FORMAT2, 0..6 ( 0="HDR (float16)", 1="RGB (8-bit uncompressed)", 2="YCoCg (dxt compressed)", 3="Dxt1 (LDR)", 4="RGBM (dxt compressed)", 5="RGBM (8-bit uncompressed)", 6="BC6H (HDR compressed - recommended)" ), "Format" );

#include "sbox/system.slangh" // first include in common
#include "sbox/view.slangh"

struct SkyVertex
{
	float3 position : POSITION < Semantic( PosXyz ); >;
};

struct SkyPixel
{
	float3 world : TEXCOORD0;
	#if ( PROGRAM == VFX_PROGRAM_VS )
		float4 position : SV_Position;
	#endif
	#if ( PROGRAM == VFX_PROGRAM_PS )
		float4 screen : SV_Position;
	#endif
};

#if ( PROGRAM == VFX_PROGRAM_VS )

	[shader( "vertex" )] SkyPixel MainVs( const SkyVertex v )
	{
		SkyPixel o;
		// The box about the camera, past the near plane; then held at the far plane (reverse depth 0), so the far plane
		// never clips it and everything drawn wins over it
		o.world = g_vCameraPositionWs.xyz + normalize( v.position ) * ( g_flNearPlane * 4.0 );
		o.position = Position3WsToPs( o.world );
		o.position.z = 0.0;
		return o;
	}

#endif

#if ( PROGRAM == VFX_PROGRAM_PS )
	#include "sbox/lighting.slangh"
	#include "sbox/volumetric_fog.slangh"
	#include "sbox/classes/fog.slangh"

	DynamicCombo( D_FOG_TYPE, 0..2, Sys( ALL ) );
	DynamicCombo( D_MIN_ANGULAR_FOG, 0..1, Sys( ALL ) );

	RenderState( CullMode, NONE );
	RenderState( DepthEnable, true );
	RenderState( DepthWriteEnable, false );
	RenderState( DepthFunc, GREATER_EQUAL );

	// What Material.IsSky and the 2D skybox look for
	BoolAttribute( sky, true );

	cbuffer SkyConstantBuffer_t
	{
		float4 SkyToWorld[3];
		float4 WorldToSky[3];
	};

	float3 SkyTint < Attribute( "SkyTint" ); Default3( 1.0, 1.0, 1.0 ); >;
	float FogMinStart < Attribute( "FogMinStart" ); Default( 0.0 ); >;
	float FogMinEnd < Attribute( "FogMinEnd" ); Default( -1.0 ); >;
	float FogMaxStart < Attribute( "FogMaxStart" ); Default( 0.0 ); >;
	float FogMaxEnd < Attribute( "FogMaxEnd" ); Default( 1.0 ); >;

	// The material's SkyTexture (an equirectangular image) made into its cube, as the material compiler makes a material's
	// textures from its inputs: g_tSkyTexture is the name the material binds and the engine asks a sky material for. The
	// format feature changes only how the editor offers the input (Data/MaterialDescriptions/sky.txt): the cube is half float
	#if ( F_TEXTURE_FORMAT2 == 2 )
		CreateInputTextureCube( SkyTexture, Linear, 8, "ConvertToYCoCg", "", "Texture", Default4( 0.0, 0.0, 0.0, 1.0 ) );
	#else
		CreateInputTextureCube( SkyTexture, Srgb, 8, "", "", "Texture", Default4( 1.0, 1.0, 1.0, 0.0 ) );
	#endif
	TextureCube g_tSkyTexture < Channel( RGBA, Box( SkyTexture ), Linear ); OutputFormat( RGBA16161616F ); SrgbRead( false ); >;
	// The material's exposure biases in stops (its .vmat sets them; 0 otherwise), which the editor doesn't offer
	float g_flBrightnessExposureBias;
	float g_flRenderOnlyExposureBias;

	/// How fogged a direction is by its elevation: fully at the range's start, not at all past its end
	float AngularFog( float sine, float start, float end )
	{
		// An empty range has no ramp to fog along
		float span = end - start;
		return abs( span ) < 1e-5 ? 0.0 : 1.0 - saturate( ( sine - start ) / span );
	}

	[shader( "pixel" )] float4 MainPs( SkyPixel p ) : SV_Target0
	{
		float3 view = normalize( p.world - g_vCameraPositionWs.xyz );
		float3 local = float3( dot( WorldToSky[0].xyz, view ), dot( WorldToSky[1].xyz, view ), dot( WorldToSky[2].xyz, view ) );
		if ( dot( local, local ) < 1e-6 ) local = view; // no rotation given

		float3 color = g_tSkyTexture.SampleLevel( g_sTrilinearClamp, local, 0 ).rgb;
		color *= SkyTint * exp2( g_flBrightnessExposureBias + g_flRenderOnlyExposureBias );

		#if ( D_FOG_TYPE == 1 )
			color = Fog::ApplySky( p.world, p.screen.xy, color );
		#elif ( D_FOG_TYPE == 2 )
			float sine = view.z;
			float amount = sine >= 0.0 ? AngularFog( sine, FogMaxStart, FogMaxEnd ) : 0.0;
			#if ( D_MIN_ANGULAR_FOG )
				if ( sine < 0.0 ) amount = AngularFog( sine, FogMinStart, FogMinEnd );
			#else
				if ( sine < 0.0 ) amount = 1.0;
			#endif
			color = lerp( color, Fog::ApplySky( p.world, p.screen.xy, color ), amount );
		#endif

		return float4( color, 1.0 );
	}

#endif
