// iron_unlit: Iron Engine's unshaded surface, a surface shader (the conventions of standard.shader and vertex_color.shader).
// Copyright (c) Iron Engine contributors. MIT licensed (see the repository's LICENSE).
//
// The colour tint times the colour texture times the mesh's vertex colour (sRGB, blended in linear space), drawn as is:
// no lighting, no specular. Its alpha is the texture's, the vertex colour's and the object's, blended or cut by the same
// features as standard.shader (F_TRANSLUCENT, F_ADDITIVE_BLEND, F_ALPHA_TEST), so debug lines, gizmos and unshaded
// Godot materials draw with it.
import sbox.surface.v1;

public struct IronUnlitPaint
{
	public float4 Color : COLOR0;
}

[Features( FeatureSet.Sbox ), VertexLayout( VertexLayout.Standard ), Stream( Stream.Color ),
	AttributeExpression( "DoNotCastShadows", "F_DO_NOT_CAST_SHADOWS" ), ShaderFlag( "SupportsMappingDimensions" ), AttributeExpression( "renderbackfaces", "F_RENDER_BACKFACES" )]
public struct IronUnlit : ISurface
{
	[Sampler( Filter.Trilinear, Address.Wrap )] SamplerState g_IronUnlitTrilinear;

	typealias Varyings = IronUnlitPaint;

	[Group( "Translucent" ), Feature( "F_ALPHA_TEST" ), AlphaTest] bool UseAlphaTest;
	[Group( "Translucent" ), Feature( "F_TRANSLUCENT" ), Blend( BlendMode.Alpha )] bool UseTranslucent;
	[Group( "Translucent" ), Feature( "F_ADDITIVE_BLEND" ), Blend( BlendMode.Additive )] bool UseAdditiveBlend;
	[Group( "Rendering" ), Feature( "F_RENDER_BACKFACES" ), TwoSided] bool RenderBackfaces;

	[Group( "Color" ), Opacity, Pack( TextureFormat.DXT1 ), Channel( Mask.RGB, Inputs.Color ), TextureAttribute( "RepresentativeTexture" )] Texture2D Color;
	[Group( "Color", 10, 20 ), Color] float3 ColorTint = float3( 1, 1, 1 );
	[Group( "Color", 10, 30 ), Range( 0, 1 )] float ModelTintAmount = 1;
	[Group( "Texture Coordinates", 80, 10 ), Range( 0, 100 )] float2 TexCoordScale = float2( 1, 1 );
	[Group( "Texture Coordinates" ), Order( 20 ), Range( -1, 1 )] float2 TexCoordOffset;
	[Group( "Translucent" ), Range( 0.01, 0.99 ), ShowIf( "UseAlphaTest != 0" )] float AlphaTestReference = 0.5;
	[Group( "Translucent" ), Range( 0, 1 ), ShowIf( "UseTranslucent != 0 || UseAdditiveBlend != 0" )] float OpacityScale = 1;
	[Group( "Fog", 300 )] bool FogEnabled = false;

	/// Interpolate the vertex colour in linear colour space.
	public void Vertex( inout WorldVertexInput v, inout Varyings values )
	{
		values.Color.rgb = SrgbGammaToLinear( values.Color.rgb );
	}

	public void Evaluate( SurfaceInput<Varyings> i, inout SurfaceOutput o )
	{
		float2 uv = i.Uv * TexCoordScale + TexCoordOffset;
		float4 color = i.Sample( Color, uv, g_IronUnlitTrilinear );
		float3 tint = lerp( float3( 1, 1, 1 ), i.VertexTint.rgb, ModelTintAmount ) * SrgbGammaToLinear( ColorTint );

		o.Albedo = color.rgb * i.Varyings.Color.rgb * tint;
		o.Opacity = color.a * i.Varyings.Color.a * i.VertexTint.a * ( UseTranslucent || UseAdditiveBlend ? OpacityScale : 1.0 );
		o.Additive = UseAdditiveBlend;
		o.AlphaTestReference = AlphaTestReference;
		o.Fog = FogEnabled;
		o.Roughness = 1;
		o.Metalness = 0;
		o.Unlit = true;
	}
}
