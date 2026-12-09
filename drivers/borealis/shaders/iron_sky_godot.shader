// iron_sky_godot: Iron Engine's ports of Godot's two procedural skies, a standalone module (the conventions of
// atmosphere_sky.shader and iron_sky_panorama.shader).
// Copyright (c) Iron Engine contributors. MIT licensed (see the repository's LICENSE).
//
// F_MODEL 0 is ProceduralSkyMaterial (sky and ground gradients, up to four sun discs, an optional sky cover texture), F_MODEL 1 is
// PhysicalSkyMaterial (Rayleigh and Mie scattering of the first sun). The formulas are those of drivers/three/js/environment.js,
// (and scene/resources/3d/sky_material.cpp), evaluated in Godot's space: the direction the vertex stage hands over is the sky space direction in Borealis' axes (+X forward,
// +Y left, +Z up), turned back into Godot's (Y up, -Z forward) before it enters them. The sky's own rotation (Environment's sky
// rotation) is SceneLighting.SkyRotation, which ComputeSkyLookupInterpolant applies. Every colour is linear radiance; the scene
// energy and the material's exposure are in SkyTint. The sun directions are Godot world directions toward the sun, compared with the sky space
// direction as Godot compares LIGHTn_DIRECTION with EYEDIR. The physical sky takes the sun colour without its energy (g_vPhysical.w).
// HEADER: DevShader = true;
// HEADER: Description = "Iron Godot procedural and physical sky";
// HEADER: Version = 1;

#include "sbox/pass.slangh"

Mode( Forward );

Feature( F_MODEL, 0..1, "Sky" );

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

// ProceduralSkyMaterial
float3 g_vSkyTop < Default3( 0.1, 0.1, 0.1 ); >;
float3 g_vSkyHorizon < Default3( 0.3, 0.3, 0.3 ); >;
float3 g_vGroundBottom < Default3( 0.05, 0.04, 0.03 ); >;
float3 g_vGroundHorizon < Default3( 0.3, 0.3, 0.3 ); >;
float4 g_vCurves < Default4( 4.0, 30.0, 0.877, 22.78 ); >;       // inv sky curve, inv ground curve, sun angle max, inv sun curve
float4 g_vCoverModulate < Default4( 1.0, 1.0, 1.0, 1.0 ); >;       // linear rgb, alpha
float g_flHasCover < Default( 0.0 ); >;
Texture2D g_tSkyCover;

// PhysicalSkyMaterial
float4 g_vRayleigh < Default4( 0.3, 0.405, 0.6, 2.0 ); >;          // rayleigh colour, rayleigh
float4 g_vMie < Default4( 0.69, 0.729, 0.812, 0.005 ); >;           // mie colour, mie
float4 g_vPhysical < Default4( 0.8, 10.0, 1.0, 1.0 ); >;           // mie eccentricity, turbidity, sun disk scale, sun energy
float3 g_vGroundColor < Default3( 0.1, 0.07, 0.034 ); >;

// The suns: xyz the direction toward the sun in Godot's world, w the angular radius in radians; rgb the colour times energy.
float4 g_vSunDir0 < Default4( 0.0, 1.0, 0.0, 0.01 ); >;
float4 g_vSunDir1 < Default4( 0.0, 1.0, 0.0, 0.01 ); >;
float4 g_vSunDir2 < Default4( 0.0, 1.0, 0.0, 0.01 ); >;
float4 g_vSunDir3 < Default4( 0.0, 1.0, 0.0, 0.01 ); >;
float3 g_vSunColor0 < Default3( 0.0, 0.0, 0.0 ); >;
float3 g_vSunColor1 < Default3( 0.0, 0.0, 0.0 ); >;
float3 g_vSunColor2 < Default3( 0.0, 0.0, 0.0 ); >;
float3 g_vSunColor3 < Default3( 0.0, 0.0, 0.0 ); >;
float g_flSunCount < Default( 0.0 ); >;

struct PS_OUTPUT
{
	float4 vColor0 : SV_Target0;
};

static const float kSkyPi = 3.14159265359f;

/// Borealis' sky space direction (+X forward, +Y left, +Z up) as Godot's (Y up, -Z forward).
float3 ToGodot( float3 s )
{
	return float3( -s.y, s.z, -s.x );
}

/// The sky cover's texture coordinates for a direction in Godot's sky space (Godot's SKY_COORDS): u grows to the right, and
/// the seam is straight ahead (-Z), so the centre of the image is behind the default camera.
float2 GodotSkyUv( float3 e )
{
	return float2( atan2( e.x, -e.z ) * ( 0.5f / kSkyPi ), acos( clamp( e.y, -1.0f, 1.0f ) ) / kSkyPi );
}

float3 SunDisc( float3 sky, float3 eye, float4 dirSize, float3 color )
{
	float sunAngle = dot( normalize( dirSize.xyz ), eye );
	float sunSize = cos( dirSize.w );
	float sunAngleMax = g_vCurves.z;
	if ( sunAngle > sunSize )
	{
		return color;
	}
	if ( sunAngle > sunAngleMax )
	{
		float c2 = ( sunSize - sunAngle ) / ( sunSize - sunAngleMax );
		return lerp( sky, color, saturate( pow( max( 1.0f - c2, 0.0f ), g_vCurves.w ) ) );
	}
	return sky;
}

float3 ProceduralSky( float3 eye )
{
	float vAngle = clamp( eye.y, -1.0f, 1.0f );
	float3 sky = lerp( g_vSkyTop, g_vSkyHorizon, saturate( pow( max( 1.0f - vAngle, 0.0f ), g_vCurves.x ) ) );
	if ( g_flSunCount > 0.5f ) sky = SunDisc( sky, eye, g_vSunDir0, g_vSunColor0 );
	if ( g_flSunCount > 1.5f ) sky = SunDisc( sky, eye, g_vSunDir1, g_vSunColor1 );
	if ( g_flSunCount > 2.5f ) sky = SunDisc( sky, eye, g_vSunDir2, g_vSunColor2 );
	if ( g_flSunCount > 3.5f ) sky = SunDisc( sky, eye, g_vSunDir3, g_vSunColor3 );
	if ( g_flHasCover > 0.5f )
	{
		float4 cover = g_tSkyCover.SampleLevel( g_sBilinearWrap, GodotSkyUv( eye ), 0 );
		sky += cover.rgb * g_vCoverModulate.rgb * cover.a * g_vCoverModulate.a;
	}
	float3 ground = lerp( g_vGroundBottom, g_vGroundHorizon, saturate( pow( max( 1.0f + vAngle, 0.0f ), g_vCurves.y ) ) );
	return lerp( ground, sky, step( 0.0f, eye.y ) );
}

float MieHenyeyGreenstein( float cosTheta, float g )
{
	const float k = 0.0795774715459f;
	return k * ( 1.0f - g * g ) / pow( max( 1.0f + g * g - 2.0f * g * cosTheta, 1e-6f ), 1.5f );
}

float3 PhysicalSky( float3 eye )
{
	if ( g_flSunCount < 0.5f ) return float3( 0.0f, 0.0f, 0.0f );

	const float3 up = float3( 0.0f, 1.0f, 0.0f );
	const float rayleighZenithSize = 8.4e3f;
	const float mieZenithSize = 1.25e3f;
	float3 sunDir = normalize( g_vSunDir0.xyz );
	float zenithAngle = clamp( dot( up, sunDir ), -1.0f, 1.0f );
	float sunEnergy = max( 0.0f, 0.757f * zenithAngle ) * g_vPhysical.w;
	float sunFade = 1.0f - saturate( 1.0f - exp( sunDir.y ) );
	float rayleighCoefficient = g_vRayleigh.w - ( 1.0f * ( 1.0f - sunFade ) );
	float3 rayleighBeta = rayleighCoefficient * g_vRayleigh.rgb * 0.0001f;
	float3 mieBeta = g_vPhysical.y * g_vMie.w * g_vMie.rgb * 0.000434f;
	float zenith = max( 0.0f, dot( up, eye ) );
	float opticalMass = 1.0f / ( zenith + 0.15f * pow( 3.885f + 54.5f * zenith, -1.253f ) );
	float3 extinction = exp( -( rayleighBeta * rayleighZenithSize * opticalMass + mieBeta * mieZenithSize * opticalMass ) );
	float cosTheta = dot( eye, sunDir );
	float rayleighPhase = ( 3.0f / ( 16.0f * kSkyPi ) ) * ( 1.0f + pow( cosTheta * 0.5f + 0.5f, 2.0f ) );
	float3 betaRTheta = rayleighBeta * rayleighPhase;
	float3 betaMTheta = mieBeta * MieHenyeyGreenstein( cosTheta, g_vPhysical.x );
	float3 scatter = sunEnergy * ( ( betaRTheta + betaMTheta ) / ( rayleighBeta + mieBeta ) );
	float3 inscatter = pow( max( scatter * ( 1.0f - extinction ), 0.0f ), float3( 1.5f, 1.5f, 1.5f ) );
	inscatter *= lerp( float3( 1.0f, 1.0f, 1.0f ), pow( max( scatter * extinction, 0.0f ), float3( 0.5f, 0.5f, 0.5f ) ), saturate( pow( max( 1.0f - zenithAngle, 0.0f ), 5.0f ) ) );
	inscatter *= lerp( g_vGroundColor, float3( 1.0f, 1.0f, 1.0f ), smoothstep( -0.1f, 0.1f, dot( up, eye ) ) );
	float c1 = cos( g_vSunDir0.w * g_vPhysical.z );
	float c2 = cos( g_vSunDir0.w * g_vPhysical.z * 0.5f );
	float sundisk = smoothstep( c1, c2, cosTheta );
	float3 direct = ( sunEnergy * extinction ) * sundisk * g_vSunColor0;
	float3 color = inscatter + direct;
	return pow( max( color, 0.0f ), float3( 1.0f, 1.0f, 1.0f ) / ( 1.2f + ( 1.2f * sunFade ) ) );
}

[shader( "pixel" )] PS_OUTPUT MainPs( PS_INPUT i )
{
	StaticCombo( S_MODEL, F_MODEL, Sys( ALL ) );

	PS_OUTPUT o;
	float3 eye = ToGodot( normalize( i.vSkyLookupInterpolant ) );

	#if ( S_MODEL )
		float3 vColor = PhysicalSky( eye );
	#else
		float3 vColor = ProceduralSky( eye );
	#endif

	vColor = max( vColor * g_vTint.rgb, float3( 0.0f, 0.0f, 0.0f ) );
	o.vColor0 = float4( Fog::ApplySky( i.vPositionWs, i.vPositionSs.xy, vColor ), 1.0 );
	return o;
}
