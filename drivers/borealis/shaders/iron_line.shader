// iron_line: Iron Engine's line and point surface, a standalone module (the conventions of core/shaders/line.shader).
// Copyright (c) Iron Engine contributors. MIT licensed (see the repository's LICENSE).
//
// Godot's line, line strip and point surfaces are drawn as screen space quads: every segment is four vertices that
// carry their own end, the other end and the corner, and this vertex stage moves the corner sideways by a number of
// pixels, so a line keeps its width at any distance (GL_LINES of the three.js renderer). The vertices are in world space
// (a standalone module has no object transform): the host rebuilds the mesh when the instance moves.
//
// Vertex input (see drivers/borealis/managed/Iron.Borealis/Lines.cs):
//   POSITION  this end of the segment (a point: its centre), world space in inches
//   NORMAL    the other end (a point: unused)
//   TANGENT   x half width in pixels, y side of the quad (-1 or 1) for a line, z 1 for a point, w unused
//   TEXCOORD  a point: the corner of the quad (-1 or 1 on each axis)
//   COLOR0    sRGB colour, alpha is the opacity
//
// The colour is drawn as is, with fog; lines do not receive light and do not cast shadows.

#include "sbox/pass.slangh"

Mode( Forward );
Mode( Depth, S_MODE_DEPTH );

// The material editor's view of the shader
#if MATERIAL_INPUTS
#include "sbox/features.slangh"
bool g_bFogEnabled < Default( 1 ); UiGroup( "Fog,300" ); >;
#endif
#include "sbox/features.slangh"

#include "sbox/shared.slangh"

struct VertexInput
{
	float3 WorldPosition : POSITION < Semantic( None ); >;
	float3 OtherEnd : NORMAL < Semantic( None ); >;
	float4 Shape : Tangent < Semantic( None ); >;
	float4 Color : COLOR0 < Semantic( None ); >;
	float2 Corner : TEXCOORD0 < Semantic( None ); >;
};

struct PixelInput
{
	#include "sbox/common_pixel_input.slangh"
};

// A point of the segment between a and b (clip space) moved in front of the near plane when it is behind it.
static float4 ClipToFront( float4 a, float4 b )
{
	const float nearW = 0.01;
	if ( a.w >= nearW ) return a;
	float t = ( nearW - a.w ) / ( b.w - a.w );
	return lerp( a, b, saturate( t ) );
}

[shader( "vertex" )] PixelInput MainVs( const VertexInput v )
{
	PixelInput i;
	i.vPositionWs = v.WorldPosition - g_vHighPrecisionLightingOffsetWs.xyz;
	i.vNormalWs = float3( 0, 0, 1 );
	i.vVertexColor = v.Color;
	i.vTextureCoords = float4( 0, 0, 0, 0 );
	i.vTangentUWs = float3( 1, 0, 0 );
	i.vTangentVWs = float3( 0, 1, 0 );

	float4 here = Position3WsToPs( v.WorldPosition );
	float2 half = 0.5 * g_vViewportSize;
	float2 offset = float2( 0, 0 );

	if ( v.Shape.z > 0.5 )
	{
		// A point: the corner of a square of 2 * Shape.x pixels around the centre.
		offset = v.Corner * v.Shape.x;
	}
	else
	{
		float4 other = Position3WsToPs( v.OtherEnd );
		if ( here.w < 0.01 && other.w < 0.01 )
		{
			// Both ends behind the camera: nothing to draw.
			here = float4( 2, 2, 2, 1 );
		}
		else
		{
			float4 a = ClipToFront( here, other );
			float4 b = ClipToFront( other, here );
			float2 d = ( b.xy / b.w - a.xy / a.w ) * half;
			float len = length( d );
			d = len > 1e-4 ? d / len : float2( 1, 0 );
			offset = float2( -d.y, d.x ) * ( v.Shape.y * v.Shape.x );
			here = a;
		}
	}

	here.xy += offset / half * here.w;
	i.vPositionPs = here;

	// Bias the depth pass like line.shader does, so lines stay in front of the surfaces they lie on.
	#if ( S_MODE_DEPTH == 1 )
		i.vPositionPs.z = Position3WsToPs( v.WorldPosition + g_vCameraDirWs ).z;
	#endif

	return i;
}


#include "sbox/pixel.slangh"
#include "sbox/blend_mode.slangh"


float g_FogStrength < Attribute( "g_FogStrength" ); Default( 1 ); >;

RenderState( DepthWriteEnable, true );
RenderState( CullMode, NONE );

#if S_MODE_DEPTH == 0
	RenderState( DepthWriteEnable, false );
#endif

#if D_BLEND
	RenderState( BlendEnable, true );
	RenderState( SrcBlend, SRC_ALPHA );
	RenderState( DstBlend, INV_SRC_ALPHA );
	RenderState( DepthWriteEnable, false );
#endif

#if D_OPAQUE == 1
	RenderState( DepthWriteEnable, true );
	RenderState( BlendEnable, false );
	RenderState( AlphaToCoverageEnable, S_MODE_DEPTH == 0 );
#elif S_MODE_DEPTH == 0
	RenderState( DepthWriteEnable, false );
#endif

#if D_WIREFRAME
	RenderState( FillMode, WIREFRAME );
#endif

static float4 ShadeLine( Material m )
{
	clip( m.Opacity - 0.0001 );

	#if S_MODE_DEPTH
		AdjustAlphaToCoverage( m );
		return DepthNormals::Output( m.Normal, m.Roughness, m.Opacity );
	#else
		float4 color = float4( m.Albedo.rgb, m.Opacity );

		if ( g_bFogEnabled )
		{
			#if D_BLEND && !D_OPAQUE
				color.a *= Fog::Transmittance( m.WorldPosition, m.ScreenPosition.xy, g_FogStrength );
			#else
				color.rgb = Fog::Apply( m.WorldPosition, m.ScreenPosition.xy, color.rgb, g_FogStrength );
			#endif
		}

		return color;
	#endif
}

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	DynamicCombo( D_OPAQUE, 0..1, Sys( ALL ) );
	DynamicCombo( D_WIREFRAME, 0..1, Sys( ALL ) );
	DynamicCombo( D_BLEND, 0..1, Sys( ALL ) );
	DynamicCombo( D_ENABLE_LIGHTING, 0..1, Sys( ALL ) );

	Material m = Material::Init();

	float4 vertexColor = float4( SrgbGammaToLinear( i.vVertexColor.rgb ), i.vVertexColor.a );
	m.Albedo = vertexColor.rgb;
	m.Normal = float3( 0, 0, 1 );
	m.GeometricNormal = float3( 0, 0, 1 );
	m.Roughness = 1;
	m.Metalness = 0;
	m.AmbientOcclusion = 1;
	m.Opacity = vertexColor.a;
	m.Emission = float3( 0.0f, 0.0f, 0.0f );
	m.WorldTangentU = i.vTangentUWs;
	m.WorldTangentV = i.vTangentVWs;

	m.WorldPosition = i.vPositionWithOffsetWs + g_vHighPrecisionLightingOffsetWs.xyz;
	m.WorldPositionWithOffset = i.vPositionWithOffsetWs;
	m.ScreenPosition = i.vPositionSs;

	return ShadeLine( m );
}
