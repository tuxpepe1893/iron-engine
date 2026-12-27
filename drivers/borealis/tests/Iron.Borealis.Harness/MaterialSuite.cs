using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Borealis;
using Iron.Borealis;

/// <summary>
/// BaseMaterial3D properties onto the Borealis standard surface (MaterialTable, MaterialTextures): each property gets a small
/// scene whose pixels are compared with what the property means (a lit quad or sphere under a sun, or unshaded). Run with
/// <c>--materials</c>. Thresholds are well inside what was measured, which is printed with each check.
/// </summary>
sealed partial class FrameSuite
{
	static readonly float[] CameraAt4 = FrameBuilders.LookAt( (0, 0, 4), (0, 0, 0) );
	static readonly float[] Proj = FrameBuilders.Perspective( 30, (float)W / H, 0.1f, 100 );

	public int RunMaterials()
	{
		var tests = new (string Name, Action Body)[]
		{
			("albedo colour, default material", Albedo),
			("unshaded", Unshaded),
			("detail layers", DetailLayers),
			("roughness and metallic", RoughnessMetallic),
			("metallic and roughness textures, ORM", MetalRoughTextures),
			("normal map, normal scale", NormalMap),
			("emission", Emission),
			("ambient occlusion", AmbientOcclusion),
			("uv1 scale and offset", UvTransform),
			("alpha blend, additive, alpha scissor", Transparency),
			("cull mode", CullMode),
			("next pass and overlay", Passes),
			("vertex colours (per vertex)", VertexColors),
			("billboards", Billboards),
			("billboard shadows", BillboardShadows),
			("other shaders fall back", Fallback),
			("texture filter, second uv set", FilterAndUv2),
			("texture replaced, retention budget", TextureLifecycle),
		};
		var only = System.Environment.GetEnvironmentVariable( "IRON_MATERIAL_TESTS" );
		foreach ( var (name, body) in tests )
		{
			if ( !string.IsNullOrEmpty( only ) && !name.Contains( only, StringComparison.OrdinalIgnoreCase ) ) continue;
			Console.WriteLine( $"== {name}" );
			var clock = Stopwatch.StartNew();
			Reset();
			try { body(); }
			catch ( Exception e ) { Check( $"{name} did not throw", false, e.ToString() ); }
			Console.WriteLine( $"   ({clock.Elapsed.TotalSeconds:F1} s)" );
		}

		Console.WriteLine( failures.Count == 0 ? $"MATERIAL SUITE PASS ({checks} checks)" : $"MATERIAL SUITE FAIL: {failures.Count} of {checks} checks failed: {string.Join( "; ", failures )}" );
		return failures.Count == 0 ? 0 : 1;
	}

	void Reset()
	{
		var ids = Enumerable.Range( 1, 40 ).ToArray();
		renderer.Free( new FreedData { Instances = ids, Meshes = ids, Materials = ids, Textures = ids } );
	}

	/// <summary>Camera at (0, 0, 4) looking at the origin, a sun shining along <paramref name="sun"/> (none: dark), ambient white of the given energy.</summary>
	FrameData MScene( (float x, float y, float z)? sun = null, float ambient = 0, float[] clear = null, bool dark = false )
	{
		if ( sun is null && !dark ) sun = (0, 0, -1);
		var f = FrameBuilders.Frame( W, H, CameraAt4, Proj, clear: clear ?? new[] { 0.2f, 0.3f, 0.4f, 1f } );
		if ( sun is { } s ) f.Lights.Add( MaterialBuilders.SunDir( 1, s.x, s.y, s.z ) );
		f.Env = new EnvironmentData { Bg = FrameEnums.BgClearColor, Color = f.Clear };
		f.Env.AmbientSource = FrameEnums.AmbientDisabled;
		if ( ambient > 0 ) { f.Env.AmbientSource = FrameEnums.AmbientColor; f.Env.AmbientColor = new[] { 1f, 1, 1, 1 }; f.Env.AmbientEnergy = ambient; }
		return f;
	}

	/// <summary>Sun shining at an angle from the left (travelling +X) or from the top (travelling -Y).</summary>
	static (float, float, float) Tilt( float degrees, bool fromTop = false )
	{
		var a = degrees * MathF.PI / 180;
		return fromTop ? (0, -MathF.Sin( a ), -MathF.Cos( a )) : (MathF.Sin( a ), 0, -MathF.Cos( a ));
	}

	FrameData WithQuad( FrameData f, params MaterialData[] materials ) => WithMesh( f, MaterialBuilders.QuadT( 10, 2 ), materials );

	FrameData WithMesh( FrameData f, MeshData mesh, params MaterialData[] materials )
	{
		foreach ( var m in materials ) f.Materials.Add( m );
		f.Meshes.Add( mesh );
		f.Instances.Add( FrameBuilders.Instance( 1, mesh.Id, FrameBuilders.Xform( 0, 0, 0 ), materials.Length > 0 ? materials[0].Id : 0 ) );
		f.Visible = new[] { 1 };
		return f;
	}

	(float r, float g, float b, float a) At( RenderResult r, float x, float y, float z = 0, int radius = 2 )
	{
		var (px, py, _) = FrameBuilders.ToPixel( CameraAt4, Proj, W, H, x, y, z );
		return Mean( r, (int)px, (int)py, radius );
	}

	static byte[] Solid( int w, int h, byte r, byte g, byte b, byte a = 255 )
	{
		var d = new byte[w * h * 4];
		for ( int i = 0; i < w * h; i++ ) { d[i * 4] = r; d[i * 4 + 1] = g; d[i * 4 + 2] = b; d[i * 4 + 3] = a; }
		return d;
	}

	static byte[] Pixels( params byte[][] px ) => px.SelectMany( p => p ).ToArray();

	static TextureData Tex( int id, long version, int w, int h, byte[] data, bool srgb ) => FrameBuilders.Texture( id, version, w, h, data, srgb );

	static float LinB( byte b ) => L( b / 255f );

	// ---------------------------------------------------------------------------------------------------------------

	void Albedo()
	{
		// A white-ish diffuse quad facing a sun of energy 1: radiance is the linear albedo (cos 0 = 1), plus a little specular.
		var f = WithQuad( MScene(), MaterialBuilders.Base( 1, 1, 1, 1 ).Param( "roughness", 1f ) );
		var r = Settle( f, "mat-albedo-white.png" );
		var white0 = Mean( r, W / 2, H / 2 );
		Check( "white diffuse quad under a sun of energy 1 has radiance about 1 (diffuse is energy conserving: a little less)", Near( white0, 0.9f, 0.9f, 0.9f, 0.12f ), Fmt( white0 ) );
		Reset();
		f = WithQuad( MScene(), MaterialBuilders.Base( 1, 0.8f, 0.4f, 0.2f ).Param( "roughness", 1f ) );
		r = Settle( f, "mat-albedo.png" );
		var c = Mean( r, W / 2, H / 2 );
		var e = new[] { L( 0.8f ), L( 0.4f ), L( 0.2f ) };
		// Diffuse scales with the albedo; the specular and Fresnel terms are the same for every channel, so compare with white.
		bool Ratio( float v, float full, float albedo ) => v / full > albedo * 0.8f - 0.01f && v / full < albedo * 1.2f + 0.04f;
		Check( "albedo colour (sRGB 0.8, 0.4, 0.2) scales the lighting by its linear value", Ratio( c.r, white0.r, e[0] ) && Ratio( c.g, white0.g, e[1] ) && Ratio( c.b, white0.b, e[2] ), $"{Fmt( c )} vs white {Fmt( white0 )} expected ratios ({e[0]:F3}, {e[1]:F3}, {e[2]:F3})" );

		// The albedo texture times the colour.
		var tex = Tex( 2, 1, 2, 2, Pixels( new byte[] { 255, 255, 255, 255 }, new byte[] { 255, 0, 0, 255 }, new byte[] { 0, 0, 0, 255 }, new byte[] { 255, 255, 255, 255 } ), true );
		f = MScene();
		f.Textures.Add( tex );
		WithQuad( f, MaterialBuilders.Base( 1, 0.5f, 0.5f, 0.5f ).Param( "roughness", 1f ).Tex( "texture_albedo", 2, true ) );
		r = Settle( f, "mat-albedo-texture.png" );
		var white = At( r, -0.5f, 0.5f ); var red = At( r, 0.5f, 0.5f ); var black = At( r, -0.5f, -0.5f );
		Check( "albedo texture times the colour: white texel gives the colour (0.5 sRGB)", Near( white, L( 0.5f ), L( 0.5f ), L( 0.5f ), 0.06f ), $"{Fmt( white )} expected {L( 0.5f ):F3}" );
		Check( "albedo texture: red texel is red, black texel is black", red.r > 0.1f && red.g < 0.03f && red.b < 0.03f && Luma( black ) < 0.03f, $"red {Fmt( red )}, black {Fmt( black )}" );

		// An albedo uniform with a second hint, `source_color, hint_default_white`: the engine's flag is unreliable for it in an engine
		// that keeps one hint per uniform, so the hints decide. The texture is not flagged sRGB anywhere (ref or data), only the
		// hints say so; it draws the same as the flagged one, and the uniform is sRGB for the repacks.
		Reset();
		var hinted = MaterialBuilders.Base( 1, 0.5f, 0.5f, 0.5f ).Param( "roughness", 1f ).Tex( "texture_albedo", 2, false );
		hinted.Hints["texture_albedo"] = "source_color,hint_default_white";
		var unhinted = MaterialBuilders.Base( 1, 0.5f, 0.5f, 0.5f ).Tex( "texture_albedo", 2, false );
		unhinted.Hints["texture_albedo"] = "hint_default_white";
		Check( "an albedo uniform with source_color and hint_default_white is sRGB without the engine's flag", hinted.TextureIsSrgb( "texture_albedo" ) && hinted.HasHint( "texture_albedo", "hint_default_white" ), "hints " + string.Join( ",", hinted.Hints.Values ) );
		Check( "an albedo uniform with only hint_default_white is not sRGB", !unhinted.TextureIsSrgb( "texture_albedo" ) && !unhinted.HasHint( "texture_albedo", "source_color" ) && !new MaterialData().TextureIsSrgb( "texture_albedo" ), "" );
		var untagged = Tex( 2, 1, 2, 2, Pixels( new byte[] { 255, 255, 255, 255 }, new byte[] { 255, 0, 0, 255 }, new byte[] { 0, 0, 0, 255 }, new byte[] { 255, 255, 255, 255 } ), false );
		f = MScene();
		f.Textures.Add( untagged );
		WithQuad( f, hinted );
		r = Settle( f, "mat-albedo-texture-hints.png" );
		var hintedWhite = At( r, -0.5f, 0.5f ); var hintedRed = At( r, 0.5f, 0.5f );
		Check( "albedo texture of a uniform with a default hint draws like the flagged one", Near( hintedWhite, white.r, white.g, white.b, 0.02f ) && Near( hintedRed, red.r, red.g, red.b, 0.02f ), $"white {Fmt( hintedWhite )} vs {Fmt( white )}, red {Fmt( hintedRed )} vs {Fmt( red )}" );

		// Surfaces without a material draw with Godot's default (grey 0.6 linear, roughness 0.8, metallic 0.2).
		Reset();
		f = MScene();
		WithMesh( f, MaterialBuilders.QuadT( 10, 2 ) );
		r = Settle( f, "mat-default.png" );
		c = Mean( r, W / 2, H / 2 );
		Check( "a surface without a material draws with the default material (about 0.6 grey under the sun)", c.r > 0.4f && c.r < 0.9f && MathF.Abs( c.r - c.b ) < 0.05f, Fmt( c ) );
	}

	void DetailLayers()
	{
		float Lit( byte red )
		{
			Reset();
			var f = MScene( Tilt( 60 ) );
			f.Textures.Add( Tex( 2, 1, 2, 2, Solid( 2, 2, red, 128, 255 ), false ) );
			var m = MaterialBuilders.Base( 1, 1, 1, 1 ).Param( "roughness", 1f ).Tex( "texture_detail_normal", 2 );
			m.Code += "vec3 detail = mix(ALBEDO.rgb, detail_tex.rgb, detail_tex.a);";
			WithMesh( f, MaterialBuilders.QuadT( 10, 2 ), m );
			return Luma( Mean( Settle( f ), W / 2, H / 2 ) );
		}
		var flat = Lit( 128 );
		var facing = Lit( 30 );
		var away = Lit( 226 );
		Check( "detail normals change lighting", facing > 1.25f * flat && away < 0.7f * flat, $"facing {facing:F3}, flat {flat:F3}, away {away:F3}" );

		var baseRed = L( 0.7f );
		foreach ( var (op, expected) in new[] { ("", 1f), ("+", baseRed + 1), ("-", baseRed - 1), ("*", baseRed) } )
		{
			Reset();
			var f = MScene( dark: true );
			f.Textures.Add( Tex( 2, 1, 2, 2, Solid( 2, 2, 255, 0, 0, 128 ), true ) );
			f.Textures.Add( Tex( 3, 1, 2, 2, Solid( 2, 2, 128, 0, 0 ), false ) );
			var m = MaterialBuilders.Base( 1, 0.7f, 1, 0 ).Flag( "unshaded", true ).Tex( "texture_detail_albedo", 2, true ).Tex( "texture_detail_mask", 3 );
			var prefix = op == "" ? "" : $"ALBEDO.rgb {op} ";
			m.Code += $"vec3 detail = mix(ALBEDO.rgb, {prefix}detail_tex.rgb, detail_tex.a);";
			var pixel = Mean( Settle( WithQuad( f, m ) ), W / 2, H / 2 );
			var green = op == "+" || op == "-" ? 1f : 0.75f;
			Check( $"masked detail '{op}'", Near( pixel, baseRed + (expected - baseRed) * 0.25f, green, 0, 0.025f ), Fmt( pixel ) );
		}

		Reset();
		var frame = MScene( dark: true );
		frame.Textures.Add( Tex( 2, 1, 2, 1, new byte[] { 255, 0, 0, 255, 0, 255, 0, 255 }, true ) );
		frame.Textures.Add( Tex( 3, 1, 2, 1, new byte[] { 255, 0, 0, 255, 0, 0, 0, 255 }, false ) );
		var layer = MaterialBuilders.Base( 1, 0, 0, 1 ).Flag( "unshaded", true ).Tex( "texture_detail_albedo", 2, true ).Tex( "texture_detail_mask", 3 );
		layer.Code += "vec4 detail_tex = texture(texture_detail_albedo, base_uv2); vec3 detail = mix(ALBEDO.rgb, detail_tex.rgb, detail_tex.a);";
		var mesh = MaterialBuilders.QuadT( 10, 2 );
		mesh.Surfaces[0].Uv = new[] { 0.25f, 0.5f, 0.25f, 0.5f, 0.25f, 0.5f, 0.25f, 0.5f };
		mesh.Surfaces[0].Uv2 = new[] { 0.75f, 0.5f, 0.75f, 0.5f, 0.75f, 0.5f, 0.75f, 0.5f };
		WithMesh( frame, mesh, layer );
		var result = Mean( Settle( frame ), W / 2, H / 2 );
		Check( "detail uses uv2 and mask uses uv1", Near( result, 0, 1, 0, 0.03f ), Fmt( result ) );
		var plain = WithQuad( MScene( dark: true ), MaterialBuilders.Base( 1, 0, 0, 1 ).Flag( "unshaded", true ) );
		result = Mean( Settle( plain ), W / 2, H / 2 );
		Check( "disabling detail restores base", Near( result, 0, 0, 1, 0.03f ), Fmt( result ) );
	}

	void Unshaded()
	{
		// Unshaded ignores the light: with and without a sun the pixel is the albedo.
		foreach ( var sun in new bool[] { true, false } )
		{
			var f = WithQuad( MScene( dark: !sun ), MaterialBuilders.Base( 1, 0.9f, 0.5f, 0.1f ).Flag( "unshaded", true ) );
			var r = Settle( f );
			var c = Mean( r, W / 2, H / 2 );
			Check( $"unshaded albedo {(sun ? "with" : "without")} a sun", Near( c, L( 0.9f ), L( 0.5f ), L( 0.1f ), 0.03f ), $"{Fmt( c )} expected ({L( 0.9f ):F3}, {L( 0.5f ):F3}, {L( 0.1f ):F3})" );
			Reset();
		}
	}

	void RoughnessMetallic()
	{
		// A white metal sphere under a sun behind the camera: the highlight at the centre is far brighter when smooth, and the
		// rim of the lit disc is brighter when rough.
		float Centre( float rough, float metal, out float rim, float[] colour = null )
		{
			Reset();
			colour ??= new[] { 1f, 1, 1 };
			var f = WithMesh( MScene(), MaterialBuilders.Sphere( 10, 1 ), MaterialBuilders.Base( 1, colour[0], colour[1], colour[2] ).Param( "roughness", rough ).Param( "metallic", metal ) );
			var r = Settle( f, $"mat-sphere-r{rough}-m{metal}.png" );
			rim = Luma( At( r, 0.75f, 0, MathF.Sqrt( 1 - 0.5625f ), 1 ) );
			return Luma( At( r, 0, 0, 1, 1 ) );
		}

		var smooth = Centre( 0.15f, 1, out var smoothRim );
		var rough = Centre( 0.9f, 1, out var roughRim );
		Check( "smooth metal has a bright highlight, rough metal does not", smooth > 2 * rough, $"centre luma {smooth:F3} at roughness 0.15, {rough:F3} at 0.9" );
		Check( "rough metal is brighter than smooth metal away from the highlight", roughRim > 3 * smoothRim, $"rim luma {roughRim:F4} at roughness 0.9, {smoothRim:F4} at 0.15" );

		var tint = new[] { 0.9f, 0.3f, 0.1f };
		Centre( 0.6f, 0, out var dielectric, tint );
		var f = WithMesh( MScene(), MaterialBuilders.Sphere( 10, 1 ), MaterialBuilders.Base( 1, tint[0], tint[1], tint[2] ).Param( "roughness", 0.6f ).Param( "metallic", 1f ) );
		Reset();
		f = WithMesh( MScene(), MaterialBuilders.Sphere( 10, 1 ), MaterialBuilders.Base( 1, tint[0], tint[1], tint[2] ).Param( "roughness", 0.6f ).Param( "metallic", 1f ) );
		var r = Settle( f, "mat-sphere-metal-tint.png" );
		var metalRim = At( r, 0.75f, 0, MathF.Sqrt( 1 - 0.5625f ), 1 );
		Check( "a metal sphere has no diffuse: darker at the rim than the same dielectric", Luma( metalRim ) < 0.7f * dielectric, $"metal rim luma {Luma( metalRim ):F3}, dielectric {dielectric:F3}" );
		Check( "metal reflections are tinted by the albedo", metalRim.r > 2.5f * metalRim.b, Fmt( metalRim ) );
	}

	void MetalRoughTextures()
	{
		// Flat quad lit from 60 degrees on the left, seen head-on: a dielectric shows its diffuse (cos 60 = 0.5), a metal only the
		// specular lobe, which does not reach the camera. Left half of the texture metal, right half not.
		var metal = Tex( 2, 1, 2, 1, Pixels( new byte[] { 0, 0, 255, 255 }, new byte[] { 0, 0, 0, 255 } ), false );
		MaterialData M( int tex, string texName ) => MaterialBuilders.Base( 1, 0.9f, 0.5f, 0.2f ).Param( "roughness", 0.5f ).Param( "metallic", 1f ).Tex( texName, tex );
		var f = MScene( Tilt( 60 ) );
		f.Textures.Add( metal );
		WithQuad( f, M( 2, "texture_metallic" ).Param( "metallic_texture_channel", new[] { 0f, 0, 1, 0 } ) );
		var r = Settle( f, "mat-metal-texture.png" );
		var left = At( r, -0.5f, 0 ); var right = At( r, 0.5f, 0 );
		Check( "metallic texture (opaque, in the colour's alpha): metal half is darker than the dielectric half", Luma( right ) > 2 * Luma( left ), $"metal {Fmt( left )}, dielectric {Fmt( right )}" );
		Reset();

		// The same with alpha scissor: the metalness comes from its own texture.
		f = MScene( Tilt( 60 ) );
		f.Textures.Add( metal );
		WithQuad( f, M( 2, "texture_metallic" ).Param( "metallic_texture_channel", new[] { 0f, 0, 1, 0 } ).Flag( "alphaClip", true ).Flag( "alpha", true ).Param( "alpha_scissor_threshold", 0.5f ) );
		r = Settle( f, "mat-metal-texture-scissor.png" );
		left = At( r, -0.5f, 0 ); right = At( r, 0.5f, 0 );
		Check( "metallic texture with alpha scissor: metal half is darker than the dielectric half", Luma( right ) > 2 * Luma( left ), $"metal {Fmt( left )}, dielectric {Fmt( right )}" );
		Reset();

		// Roughness texture (red channel, as Godot's default): left smooth, right rough, on a white metal lit from 60 degrees.
		var rough = Tex( 3, 1, 2, 1, Pixels( new byte[] { 40, 0, 0, 255 }, new byte[] { 255, 0, 0, 255 } ), false );
		string RoughCode( string mask ) => FrameBuilders.BaseCode + $"\tvec4 roughness_texture_channel = vec4({mask});\n";
		var mat = new MaterialData { Id = 1, Valid = true, Code = RoughCode( "1.0, 0.0, 0.0, 0.0" ) };
		mat.Params["albedo"] = new[] { 1f, 1, 1, 1 }; mat.Params["metallic"] = 1f; mat.Params["roughness"] = 1f;
		mat.Textures["texture_roughness"] = new TextureRef { Id = 3 };
		f = MScene( Tilt( 45 ) );
		f.Textures.Add( rough );
		WithQuad( f, mat );
		r = Settle( f, "mat-roughness-texture.png" );
		var smooth = At( r, -0.5f, 0 ); var rgh = At( r, 0.5f, 0 );
		// Compared with the scalar roughness of the same value: the texel 40 is 0.157.
		Reset();
		var scalar = Settle( WithQuad( MScene( Tilt( 45 ) ), MaterialBuilders.Base( 1, 1, 1, 1 ).Param( "metallic", 1f ).Param( "roughness", 40f / 255f ) ) );
		var scalarCentre = At( scalar, -0.5f, 0 );
		Check( "roughness texture (red channel): left and right differ", MathF.Abs( Luma( smooth ) - Luma( rgh ) ) > 0.5f * MathF.Min( Luma( smooth ), Luma( rgh ) ), $"smooth half {Fmt( smooth )}, rough half {Fmt( rgh )}" );
		Check( "roughness texture texel 40 draws like the scalar roughness 40/255", Luma( smooth ) > 0.6f * Luma( scalarCentre ) && Luma( smooth ) < 1.6f * Luma( scalarCentre ), $"texture {Luma( smooth ):F4}, scalar {Luma( scalarCentre ):F4}" );
		Reset();

		// ORM: occlusion red, roughness green, metalness blue. Left: ao 1, rough 0.2, metal 1. Right: ao 1, rough 1, metal 0.
		var orm = Tex( 2, 1, 2, 1, Pixels( new byte[] { 255, 51, 255, 255 }, new byte[] { 255, 255, 0, 255 } ), false );
		var ormMat = new MaterialData { Id = 1, Valid = true, Code = "// NOTE: Shader automatically converted from Godot Engine 4.x's ORMMaterial3D.\n" };
		ormMat.Params["albedo"] = new[] { 0.9f, 0.5f, 0.2f, 1f };
		ormMat.Textures["texture_orm"] = new TextureRef { Id = 2 };
		f = MScene( Tilt( 60 ) );
		f.Textures.Add( orm );
		WithQuad( f, ormMat );
		r = Settle( f, "mat-orm.png" );
		left = At( r, -0.5f, 0 ); right = At( r, 0.5f, 0 );
		Check( "ORM texture: blue is the metalness (metal half darker under a grazing sun)", Luma( right ) > 2 * Luma( left ), $"metal {Fmt( left )}, dielectric {Fmt( right )}" );
	}

	void NormalMap()
	{
		// Tangent space normals: a quad lit from the left tilts towards the light when the normal map leans left (red low).
		float Lit( byte r, byte g, (float, float, float) sun, float depth = 1, bool tangents = true, long version = 1 )
		{
			Reset();
			var f = MScene( sun );
			f.Textures.Add( Tex( 2, version, 2, 2, Solid( 2, 2, r, g, 255 ), false ) );
			WithMesh( f, MaterialBuilders.QuadT( 10, 2, tangents ), MaterialBuilders.Base( 1, 1, 1, 1 ).Param( "roughness", 1f ).Param( "normal_scale", depth ).Tex( "texture_normal", 2 ) );
			var res = Settle( f, $"mat-normal-{r}-{g}.png" );
			return Luma( Mean( res, W / 2, H / 2 ) );
		}

		var flat = Lit( 128, 128, Tilt( 60 ) );
		var toLight = Lit( 30, 128, Tilt( 60 ) );
		var away = Lit( 226, 128, Tilt( 60 ) );
		Check( "normal map leaning towards the light (red low) is brighter than flat", toLight > 1.25f * flat, $"{toLight:F3} vs flat {flat:F3}" );
		Check( "normal map leaning away from the light (red high) is darker than flat", away < 0.7f * flat, $"{away:F3} vs flat {flat:F3}" );
		var noTangents = Lit( 30, 128, Tilt( 60 ), tangents: false );
		Check( "without mesh tangents the uv derived ones give the same lighting", MathF.Abs( noTangents - toLight ) < 0.15f * toLight, $"{noTangents:F3} vs {toLight:F3}" );

		var up = Lit( 128, 226, Tilt( 60, fromTop: true ) );
		var flatTop = Lit( 128, 128, Tilt( 60, fromTop: true ) );
		var down = Lit( 128, 30, Tilt( 60, fromTop: true ) );
		Check( "green high leans the normal up the image (towards a light from the top): OpenGL convention", up > 1.25f * flatTop && down < 0.7f * flatTop, $"green 226 {up:F3}, flat {flatTop:F3}, green 30 {down:F3}" );

		var upNoTangents = Lit( 128, 226, Tilt( 60, fromTop: true ), tangents: false );
		Check( "without mesh tangents green high also leans up the image", MathF.Abs( upNoTangents - up ) < 0.15f * up, $"{upNoTangents:F3} vs {up:F3} with tangents" );

		var scaled = Lit( 30, 128, Tilt( 60 ), depth: 0 );
		Check( "normal_scale 0 removes the effect of the map", MathF.Abs( scaled - flat ) < 0.08f * flat, $"{scaled:F3} vs flat {flat:F3}" );
		var half = Lit( 30, 128, Tilt( 60 ), depth: 0.5f );
		Check( "normal_scale 0.5 is between", half > flat * 1.03f && half < toLight, $"{flat:F3} < {half:F3} < {toLight:F3}" );
	}

	void Emission()
	{
		// Black albedo, no light: the emission alone, as the linear colour times the energy.
		MaterialData E( float r, float g, float b, float energy ) => MaterialBuilders.Base( 1, 0, 0, 0 ).Param( "roughness", 1f ).Param( "emission", new[] { r, g, b, 1f } ).Param( "emission_energy", energy );
		var f = WithQuad( MScene( dark: true ), E( 1, 0, 0.5f, 2 ) );
		var r = Settle( f, "mat-emission.png" );
		var c = Mean( r, W / 2, H / 2 );
		Check( "emission colour times energy (red 1, blue sRGB 0.5, energy 2)", Near( c, 2f, 0, 2 * L( 0.5f ), 0.2f ), $"{Fmt( c )} expected (2, 0, {2 * L( 0.5f ):F3})" );
		Reset();

		// Emission texture with Godot's add operator: colour + texture.
		f = MScene( dark: true );
		f.Textures.Add( Tex( 2, 1, 2, 2, Solid( 2, 2, 0, 255, 0 ), true ) );
		WithQuad( f, E( 1, 0, 0, 1 ).Tex( "texture_emission", 2, true ) );
		r = Settle( f, "mat-emission-add.png" );
		c = Mean( r, W / 2, H / 2 );
		Check( "emission texture + colour (add): green texture and red colour give yellow", Near( c, 1, 1, 0, 0.1f ), Fmt( c ) );
		Reset();

		// Multiply operator.
		var mul = E( 1, 1, 0, 1 ).Tex( "texture_emission", 2, true );
		mul.Code += "\t// Emission Operator: Multiply\n";
		f = MScene( dark: true );
		f.Textures.Add( Tex( 2, 1, 2, 2, Solid( 2, 2, 255, 128, 0 ), true ) );
		WithQuad( f, mul );
		r = Settle( f, "mat-emission-mul.png" );
		c = Mean( r, W / 2, H / 2 );
		Check( "emission texture times colour (multiply)", Near( c, 1, LinB( 128 ), 0, 0.06f ), $"{Fmt( c )} expected (1, {LinB( 128 ):F3}, 0)" );
		Reset();

		// The emission is independent of the sun.
		f = WithQuad( MScene(), E( 0, 1, 0, 1 ) );
		r = Settle( f );
		c = Mean( r, W / 2, H / 2 );
		Check( "emission adds to the lighting of a black surface, unchanged by the sun", Near( c, 0, 1, 0, 0.12f ), Fmt( c ) );
	}

	void AmbientOcclusion()
	{
		float Ambient( MaterialData m, TextureData tex = null )
		{
			Reset();
			var f = MScene( ambient: 1, dark: true );
			if ( tex is not null ) f.Textures.Add( tex );
			WithQuad( f, m );
			return Luma( Mean( Settle( f, "mat-ao.png" ), W / 2, H / 2 ) );
		}

		var open = Ambient( MaterialBuilders.Base( 1, 1, 1, 1 ).Param( "roughness", 1f ) );
		var occluded = Ambient( MaterialBuilders.Base( 1, 1, 1, 1 ).Param( "roughness", 1f ).Tex( "texture_ambient_occlusion", 2 ), Tex( 2, 1, 2, 2, Solid( 2, 2, 64, 255, 255 ), false ) );
		// Borealis applies multi-bounce occlusion (a white surface keeps 0.63 of its light at occlusion 0.25), so the ratio is not the occlusion.
		var half = Ambient( MaterialBuilders.Base( 1, 1, 1, 1 ).Param( "roughness", 1f ).Tex( "texture_ambient_occlusion", 2 ), Tex( 2, 1, 2, 2, Solid( 2, 2, 128, 255, 255 ), false ) );
		Check( "ambient occlusion texture (red 0.25) darkens ambient light, more than 0.5 does", occluded < 0.75f * open && occluded > 0.4f * open && occluded < half && half < open * 0.98f, $"open {open:F3}, 0.5: {half:F3}, 0.25: {occluded:F3}" );
		var channel = MaterialBuilders.Base( 1, 1, 1, 1 ).Param( "roughness", 1f ).Tex( "texture_ambient_occlusion", 2 ).Param( "ao_texture_channel", new[] { 0f, 1, 0, 0 } );
		var viaGreen = Ambient( channel, Tex( 2, 1, 2, 2, Solid( 2, 2, 255, 64, 255 ), false ) );
		Check( "occlusion read from the green channel", MathF.Abs( viaGreen - occluded ) < 0.1f * open, $"{viaGreen:F3} vs red channel {occluded:F3}" );
		var orm = new MaterialData { Id = 1, Valid = true, Code = "// NOTE: Shader automatically converted from Godot Engine 4.x's ORMMaterial3D.\n" };
		orm.Params["albedo"] = new[] { 1f, 1, 1, 1 };
		orm.Textures["texture_orm"] = new TextureRef { Id = 2 };
		var viaOrm = Ambient( orm, Tex( 2, 1, 2, 2, Solid( 2, 2, 64, 255, 0 ), false ) );
		Check( "ORM red channel is the occlusion", MathF.Abs( viaOrm - occluded ) < 0.12f * open, $"{viaOrm:F3} vs {occluded:F3}" );
	}

	void UvTransform()
	{
		var tex = Tex( 2, 1, 2, 2, Pixels( new byte[] { 255, 0, 0, 255 }, new byte[] { 0, 255, 0, 255 }, new byte[] { 0, 0, 255, 255 }, new byte[] { 255, 255, 255, 255 } ), true );
		var f = MScene();
		f.Textures.Add( tex );
		WithQuad( f, MaterialBuilders.Base( 1, 1, 1, 1 ).Flag( "unshaded", true ).Tex( "texture_albedo", 2, true ).Param( "uv1_scale", new[] { 2f, 2f, 1f } ) );
		var r = Settle( f, "mat-uv-scale.png" );
		var a = At( r, -0.75f, 0.75f ); var b = At( r, -0.25f, 0.75f ); var c = At( r, 0.25f, 0.75f );
		Check( "uv1_scale 2 tiles the texture twice: red, green, red along the top", Near( a, 1, 0, 0, 0.06f ) && Near( b, 0, 1, 0, 0.06f ) && Near( c, 1, 0, 0, 0.06f ), $"{Fmt( a )} {Fmt( b )} {Fmt( c )}" );
		Reset();
		f = MScene();
		f.Textures.Add( tex );
		WithQuad( f, MaterialBuilders.Base( 1, 1, 1, 1 ).Flag( "unshaded", true ).Tex( "texture_albedo", 2, true ).Param( "uv1_offset", new[] { 0.5f, 0f, 0f } ) );
		r = Settle( f, "mat-uv-offset.png" );
		a = At( r, -0.5f, 0.5f );
		Check( "uv1_offset 0.5 in u moves the green texel to the top left", Near( a, 0, 1, 0, 0.06f ), Fmt( a ) );
	}

	void Transparency()
	{
		var clear = new[] { 0.2f, 0.3f, 0.4f, 1f };
		var bg = new[] { L( 0.2f ), L( 0.3f ), L( 0.4f ) };
		var f = WithQuad( MScene( clear: clear ), MaterialBuilders.Base( 1, 1, 0, 0, 0.5f ).Flag( "unshaded", true ).Flag( "alpha", true ) );
		var r = Settle( f, "mat-alpha.png" );
		var c = Mean( r, W / 2, H / 2 );
		Check( "alpha blend: albedo alpha 0.5 mixes with the background", Near( c, 0.5f * 1 + 0.5f * bg[0], 0.5f * bg[1], 0.5f * bg[2], 0.05f ), $"{Fmt( c )} expected ({0.5f + 0.5f * bg[0]:F3}, {0.5f * bg[1]:F3}, {0.5f * bg[2]:F3})" );
		Reset();

		f = WithQuad( MScene( clear: clear ), MaterialBuilders.Base( 1, 0, 0.5f, 0 ).Flag( "unshaded", true ).Flag( "alpha", true ).Flag( "blend", "add" ) );
		r = Settle( f, "mat-additive.png" );
		c = Mean( r, W / 2, H / 2 );
		Check( "additive blend adds the colour to the background", Near( c, bg[0], bg[1] + L( 0.5f ), bg[2], 0.05f ), $"{Fmt( c )} expected ({bg[0]:F3}, {bg[1] + L( 0.5f ):F3}, {bg[2]:F3})" );
		Reset();

		// Subtract takes the colour (times its alpha) off what is behind and multiply scales it by the colour; alpha blending would draw
		// the colour itself over it (0.214 for a 0.5 sRGB grey) or mix it with the background.
		var light = new[] { 0.8f, 0.8f, 0.8f, 1f };
		var lightLin = L( 0.8f ); var grey = L( 0.5f );
		foreach ( var (name, alpha, expected) in new[] { ("sub", 1f, lightLin - grey), ("sub", 0.5f, lightLin - 0.5f * grey), ("mul", 1f, lightLin * grey) } )
		{
			f = WithQuad( MScene( clear: light ), MaterialBuilders.Base( 1, 0.5f, 0.5f, 0.5f, alpha ).Flag( "unshaded", true ).Flag( "alpha", true ).Flag( "blend", name ) );
			c = Mean( Settle( f, $"mat-blend-{name}-{alpha}.png" ), W / 2, H / 2 );
			Check( $"{name} blend, albedo alpha {alpha}: {(name == "sub" ? "the colour is subtracted from the background" : "the background is multiplied by the colour")}", Near( c, expected, expected, expected, 0.03f ), $"{Fmt( c )} expected {expected:F3}" );
			Reset();
		}

		// The vertex colour shader takes the same blend modes: a white vertex-coloured quad.
		foreach ( var (name, alpha, expected) in new[] { ("sub", 1f, lightLin - grey), ("mul", 1f, lightLin * grey) } )
		{
			var q = MaterialBuilders.QuadT( 10, 2 );
			q.Surfaces[0].Col = new[] { 1f, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 };
			var vm = MaterialBuilders.Base( 1, 0.5f, 0.5f, 0.5f, alpha ).Flag( "color", true ).Flag( "unshaded", true ).Flag( "alpha", true ).Flag( "blend", name );
			c = Mean( Settle( WithMesh( MScene( clear: light ), q, vm ), $"mat-blend-vc-{name}.png" ), W / 2, H / 2 );
			Check( $"{name} blend on a vertex coloured material", Near( c, expected, expected, expected, 0.03f ), $"{Fmt( c )} expected {expected:F3}" );
			Reset();
		}

		// An alpha scissor material does not blend, whatever its blend mode: the opaque quad covers the background.
		f = WithQuad( MScene( clear: light ), MaterialBuilders.Base( 1, 0.5f, 0.5f, 0.5f ).Flag( "unshaded", true ).Flag( "alphaClip", true ).Flag( "blend", "mul" ) );
		c = Mean( Settle( f, "mat-blend-alphaclip.png" ), W / 2, H / 2 );
		Check( "alpha scissor with blend mode mul stays opaque (drawn, not multiplied)", Near( c, grey, grey, grey, 0.03f ), $"{Fmt( c )} expected {grey:F3}" );
		Reset();

		// Alpha scissor: left texel transparent, right opaque.
		f = MScene( clear: clear );
		f.Textures.Add( Tex( 2, 1, 2, 1, Pixels( new byte[] { 255, 255, 255, 20 }, new byte[] { 255, 255, 255, 255 } ), true ) );
		WithQuad( f, MaterialBuilders.Base( 1, 1, 0, 0 ).Flag( "unshaded", true ).Flag( "alpha", true ).Flag( "alphaClip", true ).Param( "alpha_scissor_threshold", 0.5f ).Tex( "texture_albedo", 2, true ) );
		r = Settle( f, "mat-scissor.png" );
		var left = At( r, -0.5f, 0 ); var right = At( r, 0.5f, 0 );
		Check( "alpha scissor: texel below the threshold is cut, texel above stays", Near( left, bg[0], bg[1], bg[2], 0.03f ) && Near( right, 1, 0, 0, 0.05f ), $"left {Fmt( left )}, right {Fmt( right )}" );
		Reset();

		// An opaque material ignores the alpha of its albedo.
		f = WithQuad( MScene( clear: clear ), MaterialBuilders.Base( 1, 1, 0, 0, 0.2f ).Flag( "unshaded", true ) );
		r = Settle( f );
		c = Mean( r, W / 2, H / 2 );
		Check( "opaque transparency mode ignores albedo alpha", Near( c, 1, 0, 0, 0.03f ), Fmt( c ) );
	}

	void CullMode()
	{
		float[] turned = FrameBuilders.Xform( 0, 0, 0, 180 );
		(float r, float g, float b, float a) Seen( string cull )
		{
			Reset();
			var f = WithQuad( MScene(), MaterialBuilders.Base( 1, 1, 1, 1 ).Param( "roughness", 1f ).Flag( "cull", cull ) );
			f.Instances[0].Xform = turned;
			return Mean( Settle( f, $"mat-cull-{cull}.png" ), W / 2, H / 2 );
		}

		var back = Seen( "back" );
		var disabled = Seen( "disabled" );
		Check( "cull back: a quad turned away is not drawn", Near( back, L( 0.2f ), L( 0.3f ), L( 0.4f ), 0.02f ), Fmt( back ) );
		Check( "cull disabled: a quad turned away is drawn, lit on its visible side", disabled.r > 0.5f, Fmt( disabled ) );
		var front = Seen( "front" );
		Check( "cull front: only the faces turned away are drawn (the quad turned away is drawn)", front.r > 0.2f && front.r < 1.3f, Fmt( front ) );
		Reset();
		var f2 = WithQuad( MScene(), MaterialBuilders.Base( 1, 1, 1, 1 ).Param( "roughness", 1f ).Flag( "cull", "front" ) );
		var facing = Mean( Settle( f2 ), W / 2, H / 2 );
		Check( "cull front: a quad facing the camera is not drawn", Near( facing, L( 0.2f ), L( 0.3f ), L( 0.4f ), 0.02f ), Fmt( facing ) );
	}

	void Passes()
	{
		// next_pass: red opaque, then an additive green pass over it.
		var red = MaterialBuilders.Base( 1, 1, 0, 0 ).Flag( "unshaded", true );
		red.Next = 2;
		var green = MaterialBuilders.Base( 2, 0, 1, 0 ).Flag( "unshaded", true ).Flag( "alpha", true ).Flag( "blend", "add" );
		var f = WithQuad( MScene(), red, green );
		var r = Settle( f, "mat-next-pass.png" );
		var c = Mean( r, W / 2, H / 2 );
		Check( "next pass: the additive green pass is drawn over the red surface", Near( c, 1, 1, 0, 0.1f ), Fmt( c ) );
		Reset();

		// Without the next pass the surface is red only (the chain follows the material, not the id).
		var plain = MaterialBuilders.Base( 1, 1, 0, 0 ).Flag( "unshaded", true );
		f = WithQuad( MScene(), plain, green );
		r = Settle( f );
		c = Mean( r, W / 2, H / 2 );
		Check( "no next pass: red only", Near( c, 1, 0, 0, 0.03f ), Fmt( c ) );
		Reset();

		// Overlay of the instance: additive blue over each surface.
		var blue = MaterialBuilders.Base( 3, 0, 0, 1 ).Flag( "unshaded", true ).Flag( "alpha", true ).Flag( "blend", "add" );
		f = WithQuad( MScene(), plain, blue );
		f.Instances[0].Overlay = 3;
		r = Settle( f, "mat-overlay.png" );
		c = Mean( r, W / 2, H / 2 );
		Check( "overlay: the additive blue overlay is drawn over the surface", Near( c, 1, 0, 1, 0.1f ), Fmt( c ) );
		Reset();

		// Material override of the instance replaces the surface material.
		f = WithQuad( MScene(), plain, green );
		f.Instances[0].Override = 2;
		r = Settle( f );
		c = Mean( r, W / 2, H / 2 );
		Check( "override: the instance's override replaces the surface material", c.g > 0.5f && c.r < 0.3f, Fmt( c ) );
	}

	/// <summary>
	/// Surface shaders other than standard compile lazily and draw a stand-in meanwhile without reporting pending work, so a
	/// pixel check would read the stand-in: compile them now and fail on a compile error (as ShaderSuite does).
	/// </summary>
	void ForceCompile( params string[] shaders )
	{
		var backend = device.Backend;
		var errors = new List<string>();
		backend.Surfaces.Error = m => errors.Add( m );
		foreach ( var shader in shaders )
		{
			var path = typeof( Borealis.Backend.SurfaceShaders ).GetMethod( "ConversionFor", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic )?.Invoke( backend.Surfaces, new object[] { shader } ) as string;
			if ( path is null || backend.Surfaces.Compile( path ) is null ) errors.Add( $"{shader} did not compile" );
		}

		Check( $"{string.Join( " and ", shaders )} compile without errors", errors.Count == 0, string.Join( "; ", errors ) );
	}

	void VertexColors()
	{
		// Vertex colours are drawn per vertex: this quad is red on the left and blue on the right, so the left reads red, the
		// right blue and the middle a mix (a flat mean would make all three the same purple).
		var q = MaterialBuilders.QuadT( 10, 2 );
		q.Surfaces[0].Col = new[] { 1f, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 1, 1, 0, 0, 1 };
		var m = MaterialBuilders.Base( 1, 1, 1, 1 ).Flag( "color", true ).Flag( "unshaded", true );
		var r = Settle( WithMesh( MScene(), q, m ), "mat-vertex-color.png" );
		var left = At( r, -0.8f, 0 ); var mid = At( r, 0, 0 ); var right = At( r, 0.8f, 0 );
		Check( "vertex colours as albedo: red on the left, blue on the right, a mix in the middle (a gradient, not the mean)", left.r > 3 * left.b && left.r > 0.05f && right.b > 3 * right.r && right.b > 0.05f && mid.r > 0.02f && mid.b > 0.02f && left.r > 1.5f * mid.r && right.b > 1.5f * mid.b && left.g < 0.03f && mid.g < 0.03f && right.g < 0.03f, $"left {Fmt( left )}, middle {Fmt( mid )}, right {Fmt( right )}" );
	}

	void BillboardShadows()
	{
		// Godot draws a shadow map with the light as the camera, so a billboard's shadow is the quad facing the LIGHT, not the
		// view camera. A sun straight down turns the quad flat: its shadow on the floor is the whole 2 x 2 square. A quad that
		// faced the (tilted) view camera would shadow a thin line only.
		var camera = FrameBuilders.LookAt( (0, 6, 6), (0, 0, 0) );
		var proj = FrameBuilders.Perspective( 40, (float)W / H, 0.1f, 100 );
		var f = FrameBuilders.Frame( W, H, camera, proj, clear: new[] { 0f, 0, 0, 1 } );
		var quad = MaterialBuilders.Base( 1, 1, 1, 1 ).Flag( "unshaded", true );
		quad.Code += "\t// Billboard Mode: Enabled\n";
		f.Materials.Add( quad );
		f.Materials.Add( FrameBuilders.Material( 2, 1, 1, 1 ) );
		f.Meshes.Add( MaterialBuilders.QuadT( 10, 2 ) );
		f.Meshes.Add( FrameBuilders.Box( 11, 30, 0.1f, 30 ) );
		f.Instances.Add( FrameBuilders.Instance( 1, 10, FrameBuilders.Xform( 0, 2, 0 ), 1 ) );
		f.Instances.Add( FrameBuilders.Instance( 2, 11, FrameBuilders.Xform( 0, -0.05f, 0 ), 2 ) );
		f.Visible = new[] { 1, 2 };
		f.Lights.Add( MaterialBuilders.SunDir( 1, 0, -1, 0 ) );
		f.Lights[0].Shadow = true;
		f.Env = new EnvironmentData { Bg = FrameEnums.BgColor, Color = new[] { 0f, 0, 0, 1 } };
		f.Env.AmbientSource = FrameEnums.AmbientDisabled;
		var r = Settle( f, "mat-billboard-shadow.png" );
		float Luma( (float r, float g, float b, float a) c ) => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;
		float Floor( float x, float z )
		{
			var (px, py, _) = FrameBuilders.ToPixel( camera, proj, W, H, x, 0, z );
			return Luma( Mean( r, (int)px, (int)py, 1 ) );
		}

		var lit = Floor( 3, 3 );
		var corner = Floor( 0.7f, 0.7f ); var back = Floor( -0.7f, -0.7f );
		Check( "billboard shadow: faces the light, so the floor under both corners of the square is shadowed", lit > 0.2f && corner < 0.5f * lit && back < 0.5f * lit, $"lit {lit:F3}, corners {corner:F3} / {back:F3}" );
	}

	void Billboards()
	{
		// A quad turned 75 degrees about Y is a sliver from the camera, unless its material is a billboard, which faces the camera.
		var clear = new[] { 0.2f, 0.3f, 0.4f, 1f };
		bool Covered( RenderResult image ) => At( image, 0.8f, 0 ) is var c && c.r > 0.5f && c.g > 0.5f && c.b > 0.5f;
		bool CoveredAt( string marker, float yaw, out RenderResult image )
		{
			var m = MaterialBuilders.Base( 1, 1, 1, 1 ).Flag( "unshaded", true );
			m.Code += marker;
			var f = MScene( clear: clear );
			f.Materials.Add( m );
			f.Meshes.Add( MaterialBuilders.QuadT( 10, 2 ) );
			f.Instances.Add( FrameBuilders.Instance( 1, 10, FrameBuilders.Xform( 0, 0, 0, yaw ), 1 ) );
			f.Visible = new[] { 1 };
			image = Settle( f, marker.Length == 0 ? "mat-billboard-off.png" : "mat-billboard.png" );
			return Covered( image );
		}

		Check( "a quad turned 75 degrees is a sliver: its side is not covered", !CoveredAt( "", 75, out var plain ), Fmt( At( plain, 0.8f, 0 ) ) );
		Check( "billboard mode Enabled: the same quad faces the camera and covers its side", CoveredAt( "\t// Billboard Mode: Enabled\n", 75, out var enabled ), Fmt( At( enabled, 0.8f, 0 ) ) );
		Check( "billboard mode Y-Billboard keeps the object's up and faces the camera about it", CoveredAt( "\t// Billboard Mode: Y-Billboard\n", 75, out var fixedY ), Fmt( At( fixedY, 0.8f, 0 ) ) );
	}

	void FilterAndUv2()
	{
		// Texture filter: a 2x1 texture, black then white, stretched over the quad. Left of the middle, a nearest texture is black
		// and a linear one is a gradient; the filter of the albedo uniform (ShaderLanguage::TextureFilter) picks the sampler.
		float Left( int filter )
		{
			Reset();
			var f = MScene();
			f.Textures.Add( Tex( 2, 1, 2, 1, Pixels( new byte[] { 0, 0, 0, 255 }, new byte[] { 255, 255, 255, 255 } ), true ) );
			var m = MaterialBuilders.Base( 1, 1, 1, 1 ).Flag( "unshaded", true );
			m.Textures["texture_albedo"] = new TextureRef { Id = 2, Srgb = true, Filter = filter };
			WithQuad( f, m );
			return Luma( At( Settle( f, $"mat-filter-{filter}.png" ), -0.2f, 0.5f, radius: 1 ) );
		}

		var nearest = Left( 0 ); var linear = Left( 1 ); var nearestMip = Left( 2 ); var linearMip = Left( 3 );
		Check( "texture filter nearest: a magnified texel is hard (black left of the middle)", nearest < 0.03f, $"luma {nearest:F3}" );
		Check( "texture filter nearest with mipmaps is hard too", nearestMip < 0.03f, $"luma {nearestMip:F3}" );
		Check( "texture filter linear blends the texels (a grey gradient left of the middle)", linear > 0.08f && linear < 0.9f, $"luma {linear:F3}" );
		Check( "texture filter linear with mipmaps blends too", linearMip > 0.08f && linearMip < 0.9f, $"luma {linearMip:F3}" );

		// The filter and repeat reach every texture of the material, not only the albedo and normal maps. A 2x1 black and white
		// emission texture on a dark scene: nearest keeps the left of the middle black, linear (and the default) blend it.
		float EmissionLeft( int filter )
		{
			Reset();
			var f = MScene( dark: true );
			f.Textures.Add( Tex( 2, 1, 2, 1, Pixels( new byte[] { 0, 0, 0, 255 }, new byte[] { 255, 255, 255, 255 } ), true ) );
			var m = MaterialBuilders.Base( 1, 0, 0, 0 ).Param( "emission", new[] { 1f, 1f, 1f, 1f } ).Param( "emission_energy", 1f ).Tex( "texture_emission", 2, true );
			m.Code += "\t// Emission Operator: Multiply\n";
			m.Textures["texture_emission"] = new TextureRef { Id = 2, Srgb = true, Filter = filter };
			WithQuad( f, m );
			return Luma( At( Settle( f, $"mat-filter-emission-{filter}.png" ), -0.2f, 0.5f, radius: 1 ) );
		}

		var emissionNearest = EmissionLeft( 0 ); var emissionLinear = EmissionLeft( 1 );
		Check( "texture filter nearest reaches the emission texture", emissionNearest < 0.03f, $"luma {emissionNearest:F3}" );
		Check( "texture filter linear blends the emission texture", emissionLinear > 0.08f && emissionLinear < 0.9f, $"luma {emissionLinear:F3}" );

		// Ambient occlusion in the green channel of its own texture, a half black half white 2x1 texture: nearest keeps the occluded
		// half fully dark, so the ambient light there is zero; linear leaves some.
		float AoLeft( int filter )
		{
			Reset();
			var f = MScene( dark: true, ambient: 1 );
			f.Textures.Add( Tex( 2, 1, 2, 1, Pixels( new byte[] { 0, 0, 0, 255 }, new byte[] { 255, 255, 255, 255 } ), false ) );
			var m = MaterialBuilders.Base( 1, 1, 1, 1 ).Param( "roughness", 1f ).Tex( "texture_ambient_occlusion", 2 );
			m.Textures["texture_ambient_occlusion"] = new TextureRef { Id = 2, Filter = filter };
			WithQuad( f, m );
			return Luma( At( Settle( f, $"mat-filter-ao-{filter}.png" ), -0.2f, 0.5f, radius: 1 ) );
		}

		var aoNearest = AoLeft( 0 ); var aoLinear = AoLeft( 1 );
		Check( "texture filter nearest reaches the occlusion texture (hard edge: darker than linear left of the middle)", aoNearest < 0.5f * aoLinear, $"nearest {aoNearest:F3}, linear {aoLinear:F3}" );

		// The vertex colour shader uses the material's sampler too: nearest keeps the black texel hard, left of the middle.
		{
			Reset();
			var f = MScene();
			f.Textures.Add( Tex( 2, 1, 2, 1, Pixels( new byte[] { 0, 0, 0, 255 }, new byte[] { 255, 255, 255, 255 } ), true ) );
			var q = MaterialBuilders.QuadT( 10, 2 );
			q.Surfaces[0].Col = new[] { 1f, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 };
			var m = MaterialBuilders.Base( 1, 1, 1, 1 ).Flag( "color", true ).Flag( "unshaded", true ).Tex( "texture_albedo", 2, true );
			m.Textures["texture_albedo"] = new TextureRef { Id = 2, Srgb = true, Filter = 0 };
			var vcNearest = Luma( At( Settle( WithMesh( f, q, m ), "mat-filter-vc.png" ), -0.2f, 0.5f, radius: 1 ) );
			Check( "texture filter nearest reaches the vertex colour shader", vcNearest < 0.03f, $"luma {vcNearest:F3}" );
		}

		// Repeat: uv1_scale 2 maps u in [0, 2] over the quad; the 2x1 texture is black then white. At x = 0.25 u is 1.25: repeating gives
		// the black texel, clamping the edge (white) texel.
		(float r, float g, float b, float a) Wrapped( int repeat )
		{
			Reset();
			var f = MScene();
			f.Textures.Add( Tex( 2, 1, 2, 1, Pixels( new byte[] { 0, 0, 0, 255 }, new byte[] { 255, 255, 255, 255 } ), true ) );
			var m = MaterialBuilders.Base( 1, 1, 1, 1 ).Flag( "unshaded", true ).Param( "uv1_scale", new[] { 2f, 1f, 1f } ).Tex( "texture_albedo", 2, true );
			m.Textures["texture_albedo"] = new TextureRef { Id = 2, Srgb = true, Filter = 0, Repeat = repeat };
			WithQuad( f, m );
			return At( Settle( f, $"mat-repeat-{repeat}.png" ), 0.25f, 0.5f, radius: 1 );
		}

		var repeated = Wrapped( 1 ); var clamped = Wrapped( 0 );
		Check( "texture repeat enabled: u 1.25 reads the first texel again (black)", Luma( repeated ) < 0.03f, Fmt( repeated ) );
		Check( "texture repeat disabled: u 1.25 reads the edge texel (white)", Luma( clamped ) > 0.5f, Fmt( clamped ) );

		// Emission on the second uv set: the mesh has the left texel (red) at uv, the right one (green) at uv2.
		float[] Both( float u ) => new[] { u, 0.5f, u, 0.5f, u, 0.5f, u, 0.5f };
		(float r, float g, float b, float a) Emit( bool onUv2, bool withUv2 = true, bool vertexColor = false )
		{
			Reset();
			var f = MScene( dark: true );
			f.Textures.Add( Tex( 2, 1, 2, 1, Pixels( new byte[] { 255, 0, 0, 255 }, new byte[] { 0, 255, 0, 255 } ), true ) );
			var m = MaterialBuilders.Base( 1, 0, 0, 0 ).Param( "roughness", 1f ).Param( "emission", new[] { 1f, 1f, 1f, 1f } ).Param( "emission_energy", 1f ).Tex( "texture_emission", 2, true );
			m.Code += "\t// Emission Operator: Multiply\n" + (onUv2 ? "\temission_tex = texture(texture_emission, base_uv2);\n" : "\temission_tex = texture(texture_emission, base_uv);\n");
			var mesh = MaterialBuilders.QuadT( 10, 2 );
			mesh.Surfaces[0].Uv = new[] { 0.25f, 0.5f, 0.25f, 0.5f, 0.25f, 0.5f, 0.25f, 0.5f };
			if ( withUv2 ) mesh.Surfaces[0].Uv2 = Both( 0.75f ).Take( 8 ).ToArray();
			if ( vertexColor )
			{
				// The vertex colour twin (iron_vertex_color.shader) has the same uv switch.
				mesh.Surfaces[0].Col = new[] { 1f, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 };
				m.Flag( "color", true );
			}

			WithMesh( f, mesh, m );
			return Mean( Settle( f, $"mat-emission-{(vertexColor ? "vc-" : "")}{(onUv2 ? "uv2" : "uv1")}.png" ), W / 2, H / 2 );
		}

		var uv1 = Emit( false ); var uv2 = Emit( true );
		Check( "emission reads the first uv set by default (red texel)", uv1.r > 0.5f && uv1.g < 0.1f, Fmt( uv1 ) );
		Check( "emission_on_uv2 reads the second uv set (green texel)", uv2.g > 0.5f && uv2.r < 0.1f, Fmt( uv2 ) );
		var noUv2 = Emit( true, false );
		Check( "emission_on_uv2 on a mesh without uv2 still draws (the first uv set)", noUv2.r > 0.5f && noUv2.g < 0.1f, Fmt( noUv2 ) );
		var vc1 = Emit( false, vertexColor: true ); var vc2 = Emit( true, vertexColor: true );
		Check( "vertex coloured material: emission reads the first uv set by default (red texel)", vc1.r > 0.5f && vc1.g < 0.1f, Fmt( vc1 ) );
		Check( "vertex coloured material: emission_on_uv2 reads the second uv set (green texel)", vc2.g > 0.5f && vc2.r < 0.1f, Fmt( vc2 ) );
	}

	void Fallback()
	{
		// The first colour uniform of a shader whose parameters have no known name (vec4 source_color) is its colour.
		{
			var m = new MaterialData { Id = 1, Valid = true, Code = "shader_type spatial;\nuniform vec4 col : source_color = vec4(1.0, 0.2, 0.2, 1.0);\n" };
			m.Params["col"] = new[] { 1f, 0.2f, 0.2f, 1f };
			m.Hints["col"] = "source_color";
			var fc = WithQuad( MScene(), m.Flag( "unshaded", true ) );
			var cc = Mean( Settle( fc, "mat-fallback-col.png" ), W / 2, H / 2 );
			Check( "other shader: a colour uniform of another name is the colour", Near( cc, 1, L( 0.2f ), L( 0.2f ), 0.04f ), $"{Fmt( cc )} expected (1, {L( 0.2f ):F3}, {L( 0.2f ):F3})" );
			Reset();
		}

		// A shader that is not BaseMaterial3D: its colour parameter drives the surface (a hint source_color makes it sRGB).
		MaterialData Other( string code = "shader_type spatial;\nuniform vec4 color : source_color;\n" )
		{
			var m = new MaterialData { Id = 1, Valid = true, Code = code };
			m.Params["color"] = new[] { 0.2f, 0.6f, 0.9f, 1f };
			m.Hints["color"] = "source_color";
			return m;
		}

		var f = WithQuad( MScene(), Other().Flag( "unshaded", true ) );
		var r = Settle( f, "mat-fallback.png" );
		var c = Mean( r, W / 2, H / 2 );
		Check( "other shader: colour parameter, unshaded", Near( c, L( 0.2f ), L( 0.6f ), L( 0.9f ), 0.03f ), $"{Fmt( c )} expected ({L( 0.2f ):F3}, {L( 0.6f ):F3}, {L( 0.9f ):F3})" );
		Reset();

		f = WithQuad( MScene(), Other() );
		r = Settle( f );
		c = Mean( r, W / 2, H / 2 );
		Check( "other shader: lit by default, in the colour's hue", c.b > c.g && c.g > c.r && Luma( c ) > 0.1f, Fmt( c ) );
		Reset();

		// The first texture, times the colour.
		f = MScene();
		f.Textures.Add( Tex( 2, 1, 2, 2, Solid( 2, 2, 255, 128, 0 ), true ) );
		var tex = Other().Flag( "unshaded", true );
		tex.Params["color"] = new[] { 1f, 1f, 1f, 1f };
		tex.Textures["main_texture"] = new TextureRef { Id = 2, Srgb = true };
		WithQuad( f, tex );
		r = Settle( f );
		c = Mean( r, W / 2, H / 2 );
		Check( "other shader: first texture", Near( c, 1, LinB( 128 ), 0, 0.05f ), Fmt( c ) );
		Reset();

		// Screen space shaders that write POSITION cannot be translated: not drawn.
		f = WithQuad( MScene(), Other().Flag( "usesPosition", true ).Flag( "unshaded", true ) );
		r = Settle( f );
		c = Mean( r, W / 2, H / 2 );
		Check( "other shader writing POSITION is not drawn", Near( c, L( 0.2f ), L( 0.3f ), L( 0.4f ), 0.02f ), Fmt( c ) );
		Reset();

		// An invalid shader draws a light unshaded grey, so the object is still visible.
		var invalid = Other();
		invalid.Valid = false;
		invalid.Params.Clear();
		f = WithQuad( MScene(), invalid );
		r = Settle( f );
		c = Mean( r, W / 2, H / 2 );
		Check( "invalid shader draws a light grey", c.r > 0.5f && MathF.Abs( c.r - c.b ) < 0.03f, Fmt( c ) );
	}

	void TextureLifecycle()
	{
		// A new version of the normal map under the same id: the repacked texture follows.
		float Lit( RenderResult r ) => Luma( Mean( r, W / 2, H / 2 ) );
		var f = MScene( Tilt( 60 ) );
		f.Textures.Add( Tex( 2, 1, 2, 2, Solid( 2, 2, 30, 128, 255 ), false ) );
		WithQuad( f, MaterialBuilders.Base( 1, 1, 1, 1 ).Param( "roughness", 1f ).Tex( "texture_normal", 2 ) );
		var toLight = Lit( Settle( f ) );
		var v2 = FrameBuilders.WithoutUpserts( f );
		v2.Textures.Add( Tex( 2, 2, 2, 2, Solid( 2, 2, 226, 128, 255 ), false ) );
		var away = Lit( Settle( v2 ) );
		Check( "a new version of the normal texture changes the lighting (repacked again)", away < 0.6f * toLight, $"{toLight:F3} then {away:F3}" );

		// Freeing the texture: the material draws with its flat normal.
		var gone = FrameBuilders.WithoutUpserts( f );
		gone.Freed = new FreedData { Textures = new[] { 2 } };
		var flatLit = Lit( Settle( gone ) );
		Check( "a freed normal texture falls back to a flat normal", flatLit > away && flatLit < toLight, $"{flatLit:F3} between {away:F3} and {toLight:F3}" );
		Reset();

		// A second renderer with a budget of one byte keeps no pixels: materials that repack their textures still draw.
		var messages = new List<string>();
		using var small = new SceneRenderer( device, new RendererSettings { TextureRetainBytes = 1, Message = m => messages.Add( m ) } );
		var g = MScene( Tilt( 60 ) );
		g.Textures.Add( Tex( 2, 1, 2, 2, Solid( 2, 2, 30, 128, 255 ), false ) );
		WithQuad( g, MaterialBuilders.Base( 1, 1, 1, 1 ).Param( "roughness", 1f ).Tex( "texture_normal", 2 ) );
		var res = small.Render( g );
		for ( int n = 0; n < 200 && res.ShadersPending; n++ ) { System.Threading.Thread.Sleep( 30 ); res = small.Render( FrameBuilders.WithoutUpserts( g ) ); }
		var c = Mean( res, W / 2, H / 2 );
		Check( "a renderer that keeps no texture pixels still draws the material (flat normal)", Luma( c ) > 0.2f, Fmt( c ) );
		Check( "dropping texture pixels is reported", messages.Any( m => m.Contains( "dropped" ) ), string.Join( " | ", messages.Take( 2 ) ) );
		small.Free( new FreedData { Instances = new[] { 1 }, Meshes = new[] { 10 }, Materials = new[] { 1 }, Textures = new[] { 2 } } );
	}
}
