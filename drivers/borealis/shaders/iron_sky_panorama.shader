// iron_sky_panorama: Iron Engine's image sky, a standalone module (the conventions of atmosphere_sky.shader).
// Copyright (c) Iron Engine contributors. MIT licensed (see the repository's LICENSE).
//
// Draws a sky from an equirectangular panorama (a 2D texture, Godot's PanoramaSkyMaterial) or, with F_CUBEMAP, from a
// cube map. Set it as SceneLighting.SkyMaterial; the sky's rotation, tint (SkyTint) and fog come from BackendContext.DrawSky.
//   g_tSkyPanorama  the 2D panorama (F_CUBEMAP 0), linear HDR or sRGB-decoded by its texture format
//   g_tSkyCube      the cube map (F_CUBEMAP 1)
//   F_SRGB 1        the panorama or cube holds sRGB encoded bytes (an rgba8 Godot texture with the source_color hint): decoded here
// The panorama maps the way Godot maps it: the forward direction (+X here, -Z in Godot) is the centre of the image, the
// image's right is the sky's right, and the top row is straight up. Directions are the sky's own (rotation applied).
// HEADER: DevShader = true;
// HEADER: Description = "Iron panorama and cube map sky";
// HEADER: Version = 1;

#include "sbox/pass.slangh"

Mode( Forward );

Feature( F_CUBEMAP, 0..1, "Sky" );
Feature( F_SRGB, 0..1, "Sky" );

#include "sbox/features.slangh"

#include "sbox/system.slangh"
#include "sbox/shading.slangh"
#include "sbox/sky.slangh"

struct VS_INPUT
{
	float4 vPositionOs : POSITION < Semantic( PosXyz ); >;
};

struct PS_INPUT
{
	float3 vSkyLookupInterpolant : TEXCOORD0;
	float3 vPositionWs : TEXCOORD1;

	float4 vPositionPs : SV_Position;
	property float4 vPositionSs { get { return vPositionPs; } }
};

#define IS_SPRITECARD 1

[shader( "vertex" )] PS_INPUT MainVs( const VS_INPUT i )
{
	PS_INPUT o;
	float flSkyboxScale = g_flNearPlane + g_flFarPlane;
	float3 vPositionWs = g_vCameraPositionWs.xyz + i.vPositionOs.xyz * flSkyboxScale;

	o.vSkyLookupInterpolant = ComputeSkyLookupInterpolant( i.vPositionOs.xyz, false );
	o.vPositionPs = Position3WsToPs( vPositionWs );
	o.vPositionWs = vPositionWs;

	return o;
}

#include "sbox/lighting.slangh"
#include "sbox/volumetric_fog.slangh"
#include "sbox/classes/fog.slangh"

RenderState( CullMode, NONE );
RenderState( DepthWriteEnable, false );
RenderState( DepthEnable, true );
RenderState( DepthFunc, GREATER_EQUAL );

BoolAttribute( sky, true );

float3 g_vTint < Attribute( "SkyTint" ); Default3( 1.0, 1.0, 1.0 ); >;

Texture2D g_tSkyPanorama;
TextureCube g_tSkyCube;

struct PS_OUTPUT
{
	float4 vColor0 : SV_Target0;
};

static const float kPanoramaPi = 3.14159265f;

/// The panorama's texture coordinates for a direction in the sky's space (+X forward, +Y left, +Z up).
float2 PanoramaUv( float3 vDir )
{
	return float2( atan2( -vDir.y, vDir.x ) * ( 0.5f / kPanoramaPi ) + 0.5f, acos( clamp( vDir.z, -1.0f, 1.0f ) ) / kPanoramaPi );
}

[shader( "pixel" )] PS_OUTPUT MainPs( PS_INPUT i )
{
	StaticCombo( S_CUBEMAP, F_CUBEMAP, Sys( ALL ) );
	StaticCombo( S_SRGB, F_SRGB, Sys( ALL ) );

	PS_OUTPUT o;
	float3 vDir = normalize( i.vSkyLookupInterpolant );

	// Level 0: the panorama's seam (atan2 wraps) would otherwise pick the smallest mip along one column of pixels.
	#if ( S_CUBEMAP )
		float3 vColor = g_tSkyCube.SampleLevel( g_sTrilinearWrap, vDir, 0 ).rgb;
	#else
		float3 vColor = g_tSkyPanorama.SampleLevel( g_sBilinearWrap, PanoramaUv( vDir ), 0 ).rgb;
	#endif

	#if ( S_SRGB )
		vColor = SrgbGammaToLinear( vColor );
	#endif

	vColor = max( vColor * g_vTint.rgb, float3( 0.0f, 0.0f, 0.0f ) );

	o.vColor0 = float4( Fog::ApplySky( i.vPositionWs, i.vPositionSs.xy, vColor ), 1.0 );
	return o;
}
