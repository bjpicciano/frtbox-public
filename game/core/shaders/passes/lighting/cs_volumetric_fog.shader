// cs_volumetric_fog: f&rtbox's own, MIT (LICENSE.md). Written from what the engine's MIT C# asks of it, without reference to
// any earlier shader of this name: Borealis's VolumetricFog dispatches materials/dev/cs_volumetric_fog.vmat twice a frame
// with the constant buffer VolumetricFogConstantBuffer_t (its Constants: the froxel rays, last frame's projection, the
// depth slices, anisotropy and scattering, the fade-in, up to 128 volumes with their bounds, falloff, strength, colour and
// world-to-volume transform, the froxels the volumes cover), a random jitter offset each frame, and its volumes: pass 0
// (D_PASS 0) a thread per covered froxel, pass 1 a thread per column; what the frame's draws then read is the volume
// sbox/volumetric_fog.slangh samples (in-scattered light in rgb, transmittance in alpha, slices spaced by the square root
// of depth). FogVolume says what a volume is (peak density, a centre-to-edge falloff by its exponent,
// max-axis or radial, a tint); VolumetricFogSettings what the settings are (the phase function's anisotropy, scattering,
// indirect strength, a baked indirect texture that holds the sun's light). The technique is the published one of froxel
// volumetric fog (Wronski, "Volumetric Fog", SIGGRAPH 2014; Hillaire, "Physically Based and Unified Volumetric Rendering
// in Frostbite", SIGGRAPH 2015): light each froxel, then integrate along each view column.
//
// Our choices where the C# says nothing: pass 0 lights each froxel at a point jittered within it each frame (through its
// depth, across its middle half) and blends it with last frame's, reprojected, keeping 90% of it (OutLightingTexture holds
// this frame's, OutAccumulationTexture the history, its alpha the extinction plus one so a cleared texel reads as none);
// light comes from the sun through its cascades (none without them, as Borealis.Vulkan.Test's VolumetricFogTests have it), the view's clustered lights (spot cones, their shadows) and the indirect
// light (environment maps and DDGI, or the baked texture), each light by its fog strength (the sun's in its colour's w,
// a light's FogIntensity, its shadows unless it says none in fog), through a phase function half the engine's
// Henyey-Greenstein (its anisotropy held within +-0.9: game cameras give 1) and half even, times pi, as the engine's
// diffuse light leaves out 1/pi; scattering and extinction are equal (white fog); pass 1 integrates energy-conserving per
// slab and stores each froxel's value at its centre depth, treating froxels outside the lit box as empty. The engine's
// light, shadow, cluster and environment-map calls are used as Facepunch's particle_lighting_cs (MIT) uses them.
//-------------------------------------------------------------------------------------------------------------------------------------------------------------
// HEADER: DevShader = true;
// HEADER: Description = "Volumetric fog: lights the froxels the fog volumes cover and integrates them along the view";

#include "sbox/pass.slangh"

Mode( Default );

#define FORCE_BILINEAR_PCF_SHADOWS_ONLY
#define COMPUTE_SHADER

#include "sbox/system.slangh"
#include "sbox/shading.slangh"
#include "sbox/light_probe_volume.slangh"
#include "sbox/light_binner.slangh"
#include "sbox/ddgi.slangh"

#if ( PROGRAM == VFX_PROGRAM_CS )
#include "sbox/math.slangh"
#include "sbox/lighting.slangh"

DynamicCombo( D_PASS, 0..1, Sys( ALL ) );
DynamicCombo( D_ENABLE_BAKED_FOG_TEXTURE, 0..1, Sys( ALL ) );
DynamicCombo( D_INDIRECT_LIGHTING_FROM_IBL, 0..1, Sys( ALL ) );

#define FOG_MAX_VOLUMES 128

// VolumetricFog.Constants, field for field
cbuffer VolumetricFogConstantBuffer_t
{
	float4 g_vFogRayDX;				// the view ray per unit of view depth, per froxel across and down, and at the first froxel's corner
	float4 g_vFogRayDY;
	float4 g_vFogRayCorner;
	float4 g_vFogCameraPosition;	// xyz the camera
	float4 g_vFogCameraForward;
	float4x4 g_matFogLastViewFrustum;	// camera-relative position to last frame's x, y, w and linear view depth in z
	float4 g_vFogNearRcpRangeFar;	// near, 1 / ( far - near ), far
	float4 g_vFogSliceScaleShiftNearRange;
	float4 g_vFogAnisotropyScatteringJitterScale;	// the phase function's g, scattering per unit of density, the froxel's size
	float4 g_vFogIndirectBoxScaleStrength;	// world to the baked texture's uvw, and the indirect strength
	float4 g_vFogIndirectBoxOffset;
	float4 g_vFogPostWorldToFrustumScale;
	float4 g_vFogPostWorldToFrustumBias;
	float4 g_vFogThreadToVoxelScale;
	float4 g_vFogThreadToVoxelBias;
	float4 g_vFogFadeInScaleBias;	// density by saturate( depth * x + y )
	int4 g_nFogVolumeCount;
	float4 g_vFogBoxMin[FOG_MAX_VOLUMES];		// w: radial
	float4 g_vFogBoxMax[FOG_MAX_VOLUMES];		// w: strength
	float4 g_vFogBoxColorExponent[FOG_MAX_VOLUMES];
	float4x4 g_matFogBoxWorldToVolume[FOG_MAX_VOLUMES];	// world to the volume's space, written transposed: a row vector times it
	uint4 g_nFogSize;
	float4 g_vFogRcpSize;
	int4 g_nFogFroxelMin;			// the froxels lit this frame, from min to before max
	int4 g_nFogFroxelMax;
	float4 g_vFogOriginDX;			// the view ray's origin, as the ray: w divides
	float4 g_vFogOriginDY;
	float4 g_vFogOriginCorner;
};

int g_nFogJitter < Attribute( "g_nJitterOffset" ); >;

Texture3D<float4> InBakedFog < Attribute( "InBakedFogTexture" ); >;
Texture3D<float4> InLighting < Attribute( "InLightingTexture" ); >;
Texture3D<float4> InAccumulation < Attribute( "InAccumulationTexture" ); >;
RWTexture3D<float4> OutLighting < Attribute( "OutLightingTexture" ); >;
RWTexture3D<float4> OutAccumulation < Attribute( "OutAccumulationTexture" ); >;
RWTexture3D<float4> OutScattering < Attribute( "OutScatteringTexture" ); >;

// How much of last frame's light a froxel keeps when it has it
static const float HistoryWeight = 0.9f;

uint3 FogSize() { return g_nFogSize.xyz; }
float FogNear() { return g_vFogNearRcpRangeFar.x; }
float FogRange() { return g_vFogSliceScaleShiftNearRange.w; }

/// Linear view depth at a slice coordinate (0 to 1 through the volume): slices are spaced by the square root of depth.
float SliceDepth( float s ) { return FogNear() + FogRange() * s * s; }

/// Where the ray through froxel coordinates xy (0 to the size across and down) reaches a view depth, from the camera, and
/// the ray's length per unit of depth.
float3 RayAt( float2 xy, float depth, out float lengthPerDepth )
{
	float4 origin = g_vFogOriginCorner + g_vFogOriginDX * xy.x + g_vFogOriginDY * xy.y;
	float3 direction = ( g_vFogRayCorner.xyz + g_vFogRayDX.xyz * xy.x + g_vFogRayDY.xyz * xy.y ) / origin.w;
	lengthPerDepth = length( direction );
	return origin.xyz / origin.w + direction * depth;
}

/// A hash of a froxel and the frame's jitter, 0 to 1 in each component.
float3 Noise( uint3 froxel )
{
	uint3 v = froxel * uint3( 1664525u, 1013904223u, 2654435761u ) + uint( g_nFogJitter ) * uint3( 2246822519u, 3266489917u, 668265263u );
	v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
	v ^= v >> 16u;
	v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
	return float3( v & 0xffffu ) / 65536.0f;
}

/// The fog's density at a world position, and the tint of the light it scatters there.
float Density( float3 positionWs, out float3 tint )
{
	float density = 0.0f;
	float3 tinted = 0.0f;
	const int count = min( g_nFogVolumeCount.x, FOG_MAX_VOLUMES );
	for ( int i = 0; i < count; i++ )
	{
		float3 local = mul( float4( positionWs, 1.0f ), g_matFogBoxWorldToVolume[i] ).xyz;
		float3 mins = g_vFogBoxMin[i].xyz;
		float3 maxs = g_vFogBoxMax[i].xyz;
		float3 halfSize = max( ( maxs - mins ) * 0.5f, 1e-3f );
		float3 q = abs( local - ( mins + maxs ) * 0.5f ) / halfSize;
		// How far towards the edge: the largest axis, or the distance from the centre
		float r = g_vFogBoxMin[i].w != 0.0f ? length( q ) : max( q.x, max( q.y, q.z ) );
		if ( r >= 1.0f )
			continue;

		// From the centre to the edge by the exponent: below 1 it stays dense nearly to the edge (Borealis.Vulkan.Test's dense
		// volume is 0.25), 1 is linear, above 1 it falls away sooner
		float exponent = max( g_vFogBoxColorExponent[i].w, 1e-3f );
		float d = g_vFogBoxMax[i].w * pow( saturate( 1.0f - r ), exponent );
		density += d;
		tinted += d * g_vFogBoxColorExponent[i].rgb;
	}

	tint = density > 0.0f ? tinted / density : 1.0f;
	return density;
}

/// The phase function in the engine's light units (its diffuse light leaves out 1/pi): half the light by Henyey-Greenstein
/// at the settings' anisotropy, held within +-0.9, and half evenly. Game cameras give an anisotropy of 1, at which
/// Henyey-Greenstein alone scatters nothing but straight ahead, and a light's shaft seen from the side would vanish.
float Phase( float3 lightTravels, float3 toCamera )
{
	float g = clamp( g_vFogAnisotropyScatteringJitterScale.x, -0.9f, 0.9f );
	return ( 0.5f * HenyeyGreenstein( dot( lightTravels, toCamera ), g ) + 0.5f / ( 4.0f * M_PI ) ) * M_PI;
}

/// The light a clustered light brings to a point, scattered towards the camera.
float3 ClusteredLight( float3 positionWs, float3 toCamera, BinnedLight light )
{
	// Its share of fog light: 0 for a light whose fog lighting is off
	if ( light.FogIntensity <= 0.0f )
		return 0.0f;

	float3 toLight = light.GetPosition() - positionWs;
	float distanceSq = dot( toLight, toLight );
	if ( distanceSq > light.RadiusSquared )
		return 0.0f;

	float3 toLightDir = toLight * rsqrt( max( distanceSq, 1e-6f ) );
	float cone = dot( toLightDir, -light.GetDirection() ) - light.SpotLightInnerOuterConeCosines.y;
	if ( cone <= 0.0f )
		return 0.0f;

	float3 color = light.Color;
	float spot = saturate( cone * light.SpotLightInnerOuterConeCosines.z );
	[branch]
	if ( light.HasLightCookie() )
	{
		float4 cookie = light.SampleLightCookie( light.GetCookieUV( positionWs ) );
		color *= cookie.rgb * cookie.a;
		spot = 1.0f;
	}

	float falloff = CalculateDistanceFalloff( distanceSq, light.LinearFalloff, light.QuadraticFalloff, light.FalloffBias, 1.0f );
	float shadow = 1.0f;
	if ( light.HasDynamicShadows() && light.HasFogShadows() )
	{
		if ( light.Type == LightType::LightTypePoint )
			shadow = ProjectedShadowCube::GetVisibility( light.ShadowMapIndex, positionWs );
		else if ( light.Type == LightType::LightTypeSpot )
			shadow = ProjectedShadow::GetVisibility( light.ShadowMapIndex, positionWs, float2( 0, 0 ) );
	}

	return color * ( light.FogIntensity * falloff * spot * shadow ) * Phase( -toLightDir, toCamera );
}

/// The indirect light at a point, the same from every side: the environment maps around it, read blurred, and DDGI where it's
/// on. Not the flat ambient colour: VolumetricFogSettings.IndirectStrength scatters baked lighting or environment maps.
float3 IndirectLight( float3 positionWs, float3 toCamera, uint cluster )
{
	float3 cube = 0.0f;
	float covered = 0.0f;
	ClusterRange envmaps = Cluster::Query( ClusterItemType_EnvMap, cluster );
	ClusterForEach( envmaps )
	{
		const uint index = envmaps.Item;
		const float3 local = mul( float4( positionWs, 1.0f ), EnvMapWorldToLocal( index ) ).xyz;
		const EnvMapBlend blend = EnvMapBlend::At( index, local );
		if ( !blend.Reaches() )
			continue;

		const float3 direction = mul( float4( toCamera, 0.0f ), EnvMapWorldToLocal( index ) ).xyz;
		cube = lerp( cube, SampleEnvironmentMapLevel( direction, 1.0f, index, EnvMapTexture( asDynamicUniform( UniformIndex( index ) ) ) ), 1.0f - covered );
		if ( blend.Cover( covered ) )
			break;
	}

	float3 indirect = cube;
	if ( DDGI::IsEnabled() )
	{
		float4 ddgi = DDGI::EvaluateVolumes( positionWs, toCamera, toCamera );
		indirect = ddgi.rgb + ( 1.0f - ddgi.a ) * indirect;
	}

	return indirect;
}

/// Pass 0: one froxel's scattered light (rgb, per unit length) and extinction (alpha), at a point jittered within it,
/// blended with last frame's at the same place.
void LightFroxel( uint3 froxel )
{
	const float3 size = float3( FogSize() );
	// Through the slice's whole depth, and across the middle half of the froxel: a narrow beam jittered across whole froxels
	// stays grainy after the blend
	const float3 noise = Noise( froxel );
	const float3 at = float3( froxel ) + float3( 0.25f + 0.5f * noise.xy, noise.z );
	const float depth = SliceDepth( at.z / size.z );
	float lengthPerDepth;
	const float3 relative = RayAt( at.xy, depth, lengthPerDepth );
	const float3 positionWs = relative + g_vFogCameraPosition.xyz;
	const float3 toCamera = normalize( -relative );

	float3 tint;
	float density = Density( positionWs, tint ) * saturate( depth * g_vFogFadeInScaleBias.x + g_vFogFadeInScaleBias.y );
	float extinction = density * g_vFogAnisotropyScatteringJitterScale.y;

	float3 light = 0.0f;
	[branch]
	if ( extinction > 0.0f )
	{
#if ( D_ENABLE_BAKED_FOG_TEXTURE )
		// The baked texture holds the sun's light and the indirect light over the volumes' box
		float3 uvw = positionWs * g_vFogIndirectBoxScaleStrength.xyz + g_vFogIndirectBoxOffset.xyz;
		light += InBakedFog.SampleLevel( g_sTrilinearClamp, uvw, 0 ).rgb * g_vFogIndirectBoxScaleStrength.w;
#else
		// The sun lights fog through its cascades: a sun without them (shadows off) leaves it to the other light
		if ( g_DirectionalLightEnabled && g_DirectionalLightCascadeCount > 0 )
		{
			float shadow = DirectionalLightShadow::GetVisibility( positionWs, float4( 0, 0, 0, 0 ) );
			light += g_DirectionalLightColor.rgb * ( g_DirectionalLightColor.w * shadow ) * Phase( g_DirectionalLightDirection.xyz, toCamera );
		}
#endif

		// The froxel's light cluster: its place in the viewport (froxels count up from the bottom) and its depth
		const float2 uv = float2( at.x / size.x, 1.0f - at.y / size.y );
		const uint cluster = Cluster::Index( uv, depth );
		ClusterRange lights = Cluster::Query( ClusterItemType_Light, cluster );
		ClusterForEach( lights )
			light += ClusteredLight( positionWs, toCamera, DynamicLightConstantByIndex( lights.Item ) );

#if ( D_INDIRECT_LIGHTING_FROM_IBL && !D_ENABLE_BAKED_FOG_TEXTURE )
		light += IndirectLight( positionWs, toCamera, cluster ) * g_vFogIndirectBoxScaleStrength.w;
#endif
	}

	float4 current = float4( clamp( light * tint * extinction, 0.0f, 65000.0f ), extinction );

	// Last frame's at this froxel's centre, where its camera saw it; its alpha is the extinction plus one, 0 where there's none
	float unused;
	const float3 centre = RayAt( float2( froxel.xy ) + 0.5f, SliceDepth( ( froxel.z + 0.5f ) / size.z ), unused );
	const float4 lastClip = mul( g_matFogLastViewFrustum, float4( centre, 1.0f ) );
	float4 blended = current;
	if ( lastClip.w > 0.0f )
	{
		const float2 lastUv = lastClip.xy / lastClip.w * 0.5f + 0.5f;
		const float lastSlice = sqrt( max( ( lastClip.z - FogNear() ) / FogRange(), 0.0f ) );
		const float3 lastUvw = float3( lastUv, lastSlice );
		if ( all( lastUvw >= 0.0f ) && all( lastUvw <= 1.0f ) )
		{
			float4 last = InAccumulation.SampleLevel( g_sTrilinearClamp, lastUvw, 0 );
			if ( last.a >= 1.0f )
				blended = lerp( current, float4( last.rgb, last.a - 1.0f ), HistoryWeight );
		}
	}

	OutLighting[froxel] = blended;
	OutAccumulation[froxel] = float4( blended.rgb, blended.a + 1.0f );
}

/// Pass 1: one column of froxels from the camera out, each the light scattered towards the camera in front of its centre
/// and the share of what's behind that gets through.
void IntegrateColumn( uint2 column )
{
	const uint3 size = FogSize();
	if ( any( column >= size.xy ) )
		return;

	float lengthPerDepth;
	RayAt( float2( column ) + 0.5f, 1.0f, lengthPerDepth );
	const bool covered = all( int2( column ) >= g_nFogFroxelMin.xy ) && all( int2( column ) < g_nFogFroxelMax.xy );

	float3 scattered = 0.0f;
	float transmittance = 1.0f;
	for ( uint k = 0; k < size.z; k++ )
	{
		float4 froxel = 0.0f;
		if ( covered && int( k ) >= g_nFogFroxelMin.z && int( k ) < g_nFogFroxelMax.z )
			froxel = InLighting.Load( int4( column, k, 0 ) );

		const float extinction = max( froxel.a, 0.0f );
		const float slab = ( SliceDepth( ( k + 1.0f ) / size.z ) - SliceDepth( float( k ) / size.z ) ) * lengthPerDepth;

		// Through a length of it: what gets through, and what it scatters on the way, energy-conserving
		const float halfSlab = 0.5f * slab;
		const float throughHalf = exp( -extinction * halfSlab );
		const float3 inHalf = extinction > 1e-7f ? froxel.rgb * ( ( 1.0f - throughHalf ) / extinction ) : froxel.rgb * halfSlab;
		OutScattering[uint3( column, k )] = float4( scattered + transmittance * inHalf, transmittance * throughHalf );

		const float through = throughHalf * throughHalf;
		const float3 inSlab = extinction > 1e-7f ? froxel.rgb * ( ( 1.0f - through ) / extinction ) : froxel.rgb * slab;
		scattered += transmittance * inSlab;
		transmittance *= through;
	}
}

[numthreads( 4, 4, 4 )]
[shader( "compute" )] void MainCs( uint3 thread : SV_DispatchThreadID )
{
#if ( D_PASS == 0 )
	const int3 froxel = int3( thread ) + g_nFogFroxelMin.xyz;
	if ( any( froxel >= g_nFogFroxelMax.xyz ) )
		return;
	LightFroxel( uint3( froxel ) );
#else
	if ( thread.z != 0 )
		return;
	IntegrateColumn( thread.xy );
#endif
}

#endif // CS
