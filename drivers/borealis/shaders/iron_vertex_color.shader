// iron_vertex_color: Iron Engine's standard surface that also reads the mesh's vertex colour as albedo (Godot's
// vertex_color_use_as_albedo, meshes with a COLOR array, the editor's gizmo and grid materials). A trimmed copy of the engine's
// standard.shader (s&box, MIT, see thirdparty/borealis) with the fields and features Iron's MaterialTable sets
// (drivers/borealis/managed/Iron.Borealis/Materials.cs); the generic and simple texture packings are gone.
// Copyright (c) Iron Engine contributors. MIT licensed (see the repository's LICENSE).
//
// The mesh colour arrives as the surface's Varyings (the vertex stage converts it from sRGB, so it interpolates in linear space),
// is multiplied into the albedo, and its alpha into the opacity of alpha tested and blended materials.
import sbox.surface.v1;
import sbox.material;

public struct IronVertexColorPaint
{
	public float4 Color : COLOR0;
	public float3 LocalPoint;
	public float3 LocalNormal;
}

[Features( FeatureSet.Sbox ), VertexLayout( VertexLayout.Standard ), Stream( Stream.Color ), StreamWhen( Stream.SecondaryUv, SecondaryUv ), ShaderFlag( "NeedsLightProbe" )]
public struct IronVertexColor : ISurface
{
	[Sampler( Filter.Trilinear, Address.Wrap )] SamplerState g_IronVertexColorTrilinear;

	typealias Varyings = IronVertexColorPaint;

	[Group( "Translucent" ), Feature, ParameterKey( "AlphaTest" ), AlphaTest] bool UseAlphaTest;
	[Group( "Translucent" ), Feature, ParameterKey( "Translucent" ), Blend( BlendMode.Alpha )] bool UseTranslucent;
	[Group( "Translucent" ), Feature, ParameterKey( "AdditiveBlend" ), Blend( BlendMode.Additive )] bool UseAdditiveBlend;
	// As in standard.shader: Sub and Mul blend, and the host's per-material sampler slot plus one (0 keeps this shader's samplers)
	[Group( "Translucent" ), Blend( BlendMode.Subtract )] bool IronSubtractBlend;
	[Group( "Translucent" ), Blend( BlendMode.Multiply )] bool IronMultiplyBlend;
	[Group( "Rendering" )] int IronSampler;
	[Group( "PBR" ), Feature, ParameterKey( "SelfIllum" )] bool UseSelfIllum;
	[Group( "PBR" ), Feature, ParameterKey( "MetalnessTexture" )] bool UseMetalnessTexture;
	[Group( "Detail Texture" ), Feature, ParameterKey( "DetailTexture" ), Options( "None | Mod2X | Overlay | Normals | Overlay and Normals" ), Range( 0, 4 )] int DetailMode;
	// Streams the mesh's second uv set, which the detail texture, its mask, occlusion and self-illumination can read
	[Group( "Secondary UV" ), Feature, ParameterKey( "SecondaryUv" )] bool SecondaryUv;
	[Group( "Rendering" ), Feature, TwoSided] bool RenderBackfaces;
	[Feature, ParameterKey( "Unlit" ), Specialize] bool UseUnlit;

	// Which textures read the second uv set where it's streamed, as in standard.shader
	[Group( "Detail Texture", 170 ), ShowIf( "SecondaryUv != 0 && DetailMode != 0" )] bool UseSecondaryUvForDetailTexture = true;
	[Group( "Detail Texture" ), Order( 180 ), ShowIf( "SecondaryUv != 0 && DetailMode != 0" )] bool UseSecondaryUvForDetailMask = true;
	[Group( "Ambient Occlusion" ), Order( 100 ), ShowIf( "SecondaryUv != 0" )] bool UseSecondaryUvForAmbientOcclusion = true;
	[Group( "Self Illum" ), Order( 100 ), ShowIf( "SecondaryUv != 0 && UseSelfIllum != 0" )] bool UseSecondaryUvForSelfIllum;

	[Opacity] Texture2D Color;
	[Group( "Color", 10, 20 ), Color] float3 ColorTint = float3( 1, 1, 1 );
	[Group( "Color", 10, 30 ), Range( 0, 1 )] float ModelTintAmount = 1;
	[Group( "Fade", 400, 10 ), Range( 1, 16 )] float FadeExponent = 1;

	[Group( "Texture Coordinates", 80, 10 ), Range( 0, 100 )] float2 TexCoordScale = float2( 1, 1 );
	[Group( "Texture Coordinates" ), Order( 20 ), Range( -1, 1 )] float2 TexCoordOffset;
	[Group( "Texture Coordinates" ), Order( 30 ), Range( -10, 10 )] float2 TexCoordScrollSpeed;

	// A hemi-octahedral normal and roughness
	Texture2D Normal;

	// The detail texture (Mod2X, Overlay, normals) and its mask, as in standard.shader
	Texture2D Detail;
	Texture2D NormalDetail;
	Texture2D DetailMask;
	// BaseMaterial3D selects Mix, Add, Subtract or Multiply. Zero preserves Borealis detail modes.
	int IronDetailOperation;
	bool IronSkipVertexColor;
	bool IronDetailNormal;
	// XYZ scale and offset, with projection mode and blend sharpness in W.
	float4 IronUv1Scale;
	float4 IronUv1Offset;
	float4 IronUv2Scale;
	float4 IronUv2Offset;
	Texture2D IronHeight;
	float4 IronHeightSettings; // scale, invert, minimum layers (0 for simple), maximum layers
	float2 IronHeightFlip;
	[Group( "Detail Texture", 80, 20 ), Range( 0, 1 ), ShowIf( "DetailMode != 0" )] float DetailBlendFactor = 1;
	[Group( "Detail Texture", 80, 50 ), Range( 0, 1 ), ShowIf( "DetailMode != 0" )] float DetailBlendToFull;
	[Group( "Detail Texture", 80, 15 ), Range( 0, 1 ), ShowIf( "DetailMode >= 3" )] float DetailNormalStrength = 1;
	[Group( "Detail Texture", 80, 30 ), ShowIf( "DetailMode != 0" )] float2 DetailTexCoordScale = float2( 1, 1 );
	[Group( "Detail Texture", 80, 35 ), Range( 0, 360 ), ShowIf( "DetailMode != 0" )] float DetailTexCoordRotation;
	[Group( "Detail Texture", 80, 40 ), Range( -1, 1 ), ShowIf( "DetailMode != 0" )] float2 DetailTexCoordOffset;
	[Group( "Roughness" ), Range( 0, 2 )] float RoughnessScaleFactor = 1;

	[Group( "Metalness", 27, 20 ), Range( 0, 1 ), ShowIf( "UseMetalnessTexture == 0" )] float Metalness;
	[ParameterKey( "Metalness" )] Texture2D MetalnessMap;

	Texture2D AmbientOcclusion;
	[Group( "Ambient Occlusion" ), Order( 20 ), Range( 0, 1 )] float AmbientOcclusionDirectDiffuse;
	[Group( "Ambient Occlusion" ), Order( 30 ), Range( 0, 1 )] float AmbientOcclusionDirectSpecular;

	[Group( "Translucent" ), Range( 0.01, 0.99 ), ShowIf( "UseAlphaTest != 0" )] float AlphaTestReference = 0.5;
	[Group( "Translucent" ), Range( 0, 1 ), ShowIf( "UseAlphaTest != 0" )] float AntiAliasedEdgeStrength = 1;
	[Group( "Translucent" ), Range( 0, 1 ), ShowIf( "UseTranslucent != 0" )] float OpacityScale = 1;

	[Group( "Fog", 300 )] bool FogEnabled = true;

	[Srgb] Texture2D SelfIllumMask;
	[Group( "Self Illum" ), Order( 20 ), Color, ShowIf( "UseSelfIllum != 0" )] float3 SelfIllumTint = float3( 1, 1, 1 );
	[Group( "Self Illum" ), Range( -10, 10 ), ShowIf( "UseSelfIllum != 0" )] float SelfIllumBrightness;
	[Group( "Self Illum" ), Order( 30 ), Range( 0, 16 ), ShowIf( "UseSelfIllum != 0" )] float SelfIllumScale = 1;
	[Group( "Self Illum" ), Order( 35 ), ShowIf( "UseSelfIllum != 0" )] float2 SelfIllumOffset;
	[Group( "Self Illum" ), Order( 40 ), Range( -10, 10 ), ShowIf( "UseSelfIllum != 0" )] float2 SelfIllumScrollSpeed;
	[Group( "Self Illum" ), Order( 50 ), Range( 0, 1 ), ShowIf( "UseSelfIllum != 0" )] float SelfIllumAlbedoFactor = 1;

	/// A texture at uv with the material's sampler (IronSampler), or the shader's own where the host set none.
	float4 Tex( SurfaceInput<Varyings> i, MaterialTexture2D texture, float2 uv, SamplerState shaderSampler )
	{
		return IronSampler > 0 ? i.Sample( texture, uv, BindlessSampler( IronSampler - 1 ) ) : i.Sample( texture, uv, shaderSampler );
	}

	/// vr_common.fxc's GetUVDefault1 and 2: the second uv set where it's streamed and the texture's control picks it, else the first.
	float2 UvOrSecondary( bool useSecondary, float2 first, float2 second )
	{
		return SecondaryUv && useSecondary ? second : first;
	}

	/// vr_detail_texture.fxc's CalculateDetailTextureCoordinates: the detail uv from the mesh's, scaled, rotated and offset.
	float2 DetailUv( float2 uv )
	{
		float a = DetailTexCoordRotation * 3.14159265359 / 180.0;
		float c = cos( a );
		float s = sin( a );
		float4 xform = DetailTexCoordScale.xxyy * float4( c, -s, s, c );
		float2 offset = -0.5 * DetailTexCoordScale * float2( c - s, s + c ) + DetailTexCoordOffset + 0.5;
		return float2( dot( xform.xy, uv ), dot( xform.zw, uv ) ) + offset;
	}

	/// vr_common.fxc's DecodeHemiOctahedronNormal: a tangent-space normal from a hemi-octahedral texel's rg.
	static float3 HemiOctahedron( float2 rg )
	{
		float2 d = float2( rg.x + rg.y - 1.00392163, rg.x - rg.y );
		return normalize( float3( d, 1.0 - abs( d.x ) - abs( d.y ) ) );
	}

	/// vr_detail_texture.fxc's PhotoshopOverlay.
	static float3 Overlay( float3 albedo, float3 detail, float mask )
	{
		detail *= 1.992156862745098 * 0.5;
		float3 gamma = pow( albedo, 1.0 / 2.2 );
		float3 screen = 1.0 - 2.0 * ( ( 1.0 - gamma ) * ( 1.0 - detail ) );
		float3 multiply = 2.0 * gamma * detail;
		float3 overlay = lerp( screen, multiply, step( gamma, float3( 0.5, 0.5, 0.5 ) ) );
		return lerp( albedo, pow( overlay, 2.2 ), mask );
	}

	/// Interpolate the vertex colour in linear colour space.
	public void Vertex( inout WorldVertexInput v, inout Varyings values )
	{
		values.Color.rgb = SrgbGammaToLinear( values.Color.rgb );
		values.LocalPoint = v.ObjectPosition;
		values.LocalNormal = v.ObjectNormal;
	}

	// Convert Borealis inches and Z-up axes back to Iron metres and Y-up
	// before applying BaseMaterial3D's XY, XZ and mirrored ZY projections.
	float4 Mapped( SurfaceInput<Varyings> i, MaterialTexture2D tex, float2 uv, SamplerState samp, bool second )
	{
		float4 scale = second ? IronUv2Scale : IronUv1Scale;
		if ( scale.w < 0.5 ) return Tex( i, tex, uv, samp );
		float4 offset = second ? IronUv2Offset : IronUv1Offset;
		float3 p = scale.w > 1.5 ? i.Position : i.Varyings.LocalPoint;
		float3 n = abs( scale.w > 1.5 ? i.Normal : i.Varyings.LocalNormal );
		p = (float3( -p.y, p.z, -p.x ) / 39.3701) * scale.xyz + offset.xyz;
		p.y = -p.y;

		// Normalize by the largest component before exponentiation so an
		// oblique surface stays visible even at the maximum sharpness.
		float3 w = n.yzx / max( 0.000001, max( n.x, max( n.y, n.z ) ) );
		w = offset.w > 0.0 ? pow( w, offset.www ) : float3( 1, 1, 1 );
		w /= max( 0.000001, w.x + w.y + w.z );
		return Tex( i, tex, p.xy, samp ) * w.z + Tex( i, tex, p.xz, samp ) * w.y
			+ Tex( i, tex, float2( -p.z, p.y ), samp ) * w.x;
	}

	float HeightDepth( SurfaceInput<Varyings> i, float2 uv )
	{
		// Use explicit gradients throughout the ray march, including divergent iterations.
		float2 dx = i.UvDdx * TexCoordScale;
		float2 dy = i.UvDdy * TexCoordScale;
		float h = IronSampler > 0
			? i.SampleGrad( IronHeight, uv, dx, dy, BindlessSampler( IronSampler - 1 ) ).r
			: i.SampleGrad( IronHeight, uv, dx, dy ).r;
		return IronHeightSettings.y > 0.5 ? h : 1.0 - h;
	}

	float2 HeightUv( SurfaceInput<Varyings> i, float2 uv )
	{
		if ( IronHeightSettings.x == 0.0 ) return uv;
		float3 view = normalize( float3( dot( i.View, i.TangentU ), dot( i.View, i.TangentV ), dot( i.View, i.Normal ) ) );
		float2 shift = view.xy * IronHeightFlip * IronHeightSettings.x;
		float depth = HeightDepth( i, uv );
		if ( IronHeightSettings.z == 0.0 ) return uv - shift * depth;

		float layers = lerp( IronHeightSettings.w, IronHeightSettings.z, saturate( abs( view.z ) ) );
		float stepSize = 1.0 / layers;
		float travel = 0.0;
		[loop] for ( int layer = 0; layer < 64 && travel < depth; ++layer )
		{
			float before = depth - travel;
			travel += stepSize;
			depth = HeightDepth( i, uv - shift * travel );
			if ( travel >= depth )
			{
				travel -= stepSize * ( travel - depth ) / max( before + travel - depth, 0.000001 );
				break;
			}
		}
		return uv - shift * travel;
	}

	public void Evaluate( SurfaceInput<Varyings> i, inout SurfaceOutput o )
	{
		// The vertex stage's work (vr_shared_standard_vs_code.fxc): uv scale, offset and scroll; object tint and fade
		float2 uv = HeightUv( i, i.Uv * TexCoordScale + TexCoordOffset + TexCoordScrollSpeed * i.Time );
		float3 tint = lerp( float3( 1, 1, 1 ), i.VertexTint.rgb, ModelTintAmount ) * SrgbGammaToLinear( ColorTint );
		float fade = pow( i.VertexTint.a, FadeExponent );

		float4 color = Mapped( i, Color, uv, g_MaterialFiltering, false );
		float4 paint = IronSkipVertexColor ? float4( 1, 1, 1, 1 ) : i.Varyings.Color;

		o.Opacity = UseAlphaTest ? color.a * fade * paint.a : fade;
		if ( UseTranslucent ) o.Opacity = fade * color.a * OpacityScale * paint.a;
		o.Additive = UseAdditiveBlend;
		o.Fog = FogEnabled;
		o.AlphaTestReference = AlphaTestReference;
		o.AntiAliasedEdgeStrength = AntiAliasedEdgeStrength;
		o.OpacityUvScale = TexCoordScale;

		float3 albedo = color.rgb * tint * paint.rgb;

		if ( UseSelfIllum )
		{
			float2 selfIllumUv = SelfIllumOffset + UvOrSecondary( UseSecondaryUvForSelfIllum, uv, i.Uv2 ) + frac( i.Time * SelfIllumScrollSpeed );
			float3 scaled = pow( 2.0, SelfIllumBrightness ).xxx * saturate( SelfIllumScale ) * SrgbGammaToLinear( SelfIllumTint );
			float3 emission = Mapped( i, SelfIllumMask, selfIllumUv, g_IronVertexColorTrilinear, UseSecondaryUvForSelfIllum ).rgb * scaled;
			o.Emission = lerp( emission, emission * albedo, SelfIllumAlbedoFactor );
		}

		o.AmbientOcclusion = Mapped( i, AmbientOcclusion, UvOrSecondary( UseSecondaryUvForAmbientOcclusion, uv, i.Uv2 ), g_IronVertexColorTrilinear, UseSecondaryUvForAmbientOcclusion ).r;
		o.AmbientOcclusionDirectDiffuse = AmbientOcclusionDirectDiffuse;
		o.AmbientOcclusionDirectSpecular = AmbientOcclusionDirectSpecular;

		// When alpha holds opacity, metalness comes from the metalness texture's green channel.
		o.Metalness = Metalness;
		if ( UseMetalnessTexture ) o.Metalness = UseAlphaTest || UseTranslucent ? Mapped( i, MetalnessMap, uv, g_IronVertexColorTrilinear, false ).g : color.a;

		float detailMask = 0;
		if ( DetailMode != 0 ) detailMask = max( i.Sample( DetailMask, UvOrSecondary( UseSecondaryUvForDetailMask, uv, i.Uv2 ) ).r, DetailBlendToFull ) * DetailBlendFactor;

		float4 normal = Mapped( i, Normal, uv, g_MaterialFiltering, false );
		float3 normalTs = HemiOctahedron( normal.rg );
		o.Roughness = pow( normal.b, RoughnessScaleFactor );

		float2 detailUv = DetailUv( UvOrSecondary( UseSecondaryUvForDetailTexture, i.Uv, i.Uv2 ) );
		if ( DetailMode == 3 || DetailMode == 4 )
		{
			// vr_detail_texture.fxc's ApplyDetailNormal
			float3 detailTs = HemiOctahedron( i.Sample( NormalDetail, detailUv ).rg );
			detailTs = float3( 0, 0, 1 - DetailNormalStrength ) + DetailNormalStrength * detailTs;
			detailTs = lerp( float3( 0, 0, 1 ), detailTs, detailMask );
			normalTs *= detailTs.z;
			normalTs.xy += normalTs.z * detailTs.xy;
			normalTs = normalize( normalTs );
		}

		if ( IronDetailOperation != 0 )
		{
			float2 layerUv = UvOrSecondary( UseSecondaryUvForDetailTexture, uv, i.Uv2 * DetailTexCoordScale + DetailTexCoordOffset );
			float4 layer = Mapped( i, Detail, layerUv, g_MaterialFiltering, UseSecondaryUvForDetailTexture );
			float weight = layer.a * Mapped( i, DetailMask, uv, g_MaterialFiltering, false ).r;
			float3 blended = layer.rgb;
			if ( IronDetailOperation == 2 ) blended = albedo + layer.rgb;
			if ( IronDetailOperation == 3 ) blended = albedo - layer.rgb;
			if ( IronDetailOperation == 4 ) blended = albedo * layer.rgb;
			albedo = lerp( albedo, blended, weight );
			float3 layerNormal = float3( 0, 0, 1 );
			if ( IronDetailNormal ) layerNormal = HemiOctahedron( Mapped( i, NormalDetail, layerUv, g_MaterialFiltering, UseSecondaryUvForDetailTexture ).rg );
			float2 xy = lerp( normalTs.xy, layerNormal.xy, weight );
			normalTs = float3( xy, sqrt( saturate( 1 - dot( xy, xy ) ) ) );
		}

		o.Normal = TransformNormal( normalTs, i.Normal, i.TangentU, i.TangentV );

		if ( DetailMode == 1 || DetailMode == 2 || DetailMode == 4 )
		{
			float3 detail = i.Sample( Detail, detailUv ).rgb;
			if ( DetailMode == 1 ) albedo *= lerp( float3( 1, 1, 1 ), 1.992156862745098 * detail, detailMask );
			else albedo = Overlay( albedo, detail, detailMask );
		}

		o.Albedo = albedo;
		o.Unlit = UseUnlit;
	}
}
