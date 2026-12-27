#if IRON_GODOT
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Godot;
using Godot.Collections;

namespace Iron.Borealis;

/// <summary>
/// Converts the frame Dictionary the engine builds (drivers/borealis/scene) into <see cref="FrameData"/>. Keys and value
/// types are those of drivers/borealis/README.md. Missing optional keys give the defaults of <see cref="FrameData"/>.
/// Values are read by what they are, not by the exact type the README names, because the data pump hands over engine
/// types: a matrix may be a Transform3D, a Projection or a PackedFloat32Array of 16; vertex arrays are
/// PackedVector3Array / PackedVector2Array / PackedColorArray as the mesh arrays come, or flat PackedFloat32Array; ids
/// are PackedInt32Array or Array; a colour is a Color or an array of 3 or 4 floats.
/// </summary>
public static class FrameReader
{
	/// <summary>Reads a whole frame.</summary>
	public static FrameData Read( Dictionary frame )
	{
		var f = new FrameData();
		if ( frame is null ) return f;

		if ( Has( frame, "size", out var size ) )
		{
			var s = Ints( size );
			if ( s.Length >= 2 ) { f.Width = s[0]; f.Height = s[1]; }
		}

		if ( Has( frame, "region", out var region ) )
		{
			var r = Ints( region );
			if ( r.Length >= 4 && r[2] > 0 && r[3] > 0 ) f.Region = r;
		}

		if ( Has( frame, "camera", out var camera ) && Dict( camera ) is { } cam )
		{
			if ( Has( cam, "world", out var world ) ) f.Camera.World = Matrix4( world );
			if ( Has( cam, "proj", out var proj ) ) f.Camera.Proj = Matrix4( proj );
			f.Camera.Ortho = Bool( cam, "ortho" );
			f.Camera.Near = Float( cam, "near", f.Camera.Near );
			f.Camera.Far = Float( cam, "far", f.Camera.Far );
		}

		f.Transparent = Bool( frame, "transparent" );
		f.ReadDepth = Bool( frame, "readDepth" );
		if ( Has( frame, "clear", out var clear ) ) f.Clear = Color4( clear );
		f.FlipY = Bool( frame, "flipY" );
		if ( Has( frame, "env", out var env ) && Dict( env ) is { } envDict ) f.Env = ReadEnvironment( envDict );
		if ( Has( frame, "visible", out var visible ) ) f.Visible = Ints( visible );
		if ( Has( frame, "decals", out var decals ) )
		{
			foreach ( var item in Items( decals ) )
			{
				if ( Dict( item ) is not { } d || !Has( d, "xform", out var transform ) || !Has( d, "color", out var color ) ) continue;
				f.Decals.Add( new DecalData( Long( d, "order", 0 ), Matrix4( transform ), Color4( color ),
					Int( d, "albedo", 0 ), Int( d, "normal", 0 ), Int( d, "orm", 0 ), Int( d, "emission", 0 ),
					Float( d, "energy", 1 ), Float( d, "mix", 1 ), (uint)Long( d, "mask", uint.MaxValue ),
					Float( d, "above", 0.3f ), Float( d, "below", 0.3f ), Float( d, "normalFade", 0 ) ) );
			}
		}
		if ( Has( frame, "lights", out var lights ) ) foreach ( var l in Items( lights ) ) if ( Dict( l ) is { } ld ) f.Lights.Add( ReadLight( ld ) );
		f.DirectionalShadowSize = Int( frame, "directionalShadowSize", f.DirectionalShadowSize );
		if ( Has( frame, "settings", out var settings ) && Dict( settings ) is { } sd ) f.Settings = ReadSettings( sd );
		if ( Has( frame, "shadowCasters", out var casters ) && Dict( casters ) is { } cd )
		{
			foreach ( var (key, value) in cd )
			{
				if ( int.TryParse( key.AsString(), out var light ) ) f.ShadowCasters[light] = Ints( value );
			}
		}

		if ( Has( frame, "skies", out var skies ) ) foreach ( var s in Items( skies ) ) if ( Dict( s ) is { } sky ) f.Skies.Add( ReadSky( sky ) );
		if ( Has( frame, "textures", out var textures ) ) foreach ( var t in Items( textures ) ) if ( Dict( t ) is { } td ) f.Textures.Add( ReadTexture( td ) );
		f.Time = Float( frame, "time", 0 );
		f.Debug = Int( frame, "debug", 0 );
		if ( Has( frame, "meshes", out var meshes ) ) foreach ( var m in Items( meshes ) ) if ( Dict( m ) is { } md ) f.Meshes.Add( ReadMesh( md ) );
		if ( Has( frame, "materials", out var materials ) ) foreach ( var m in Items( materials ) ) if ( Dict( m ) is { } md ) f.Materials.Add( ReadMaterial( md ) );
		if ( Has( frame, "multimeshes", out var multimeshes ) ) foreach ( var m in Items( multimeshes ) ) if ( Dict( m ) is { } md ) f.MultiMeshes.Add( ReadMultiMesh( md ) );
		if ( Has( frame, "skeletons", out var skeletons ) ) foreach ( var s in Items( skeletons ) ) if ( Dict( s ) is { } sk ) f.Skeletons.Add( new SkeletonData { Id = Int( sk, "id", 0 ), Bones = Floats( sk, "bones" ) ?? System.Array.Empty<float>() } );
		if ( Has( frame, "instances", out var instances ) ) foreach ( var i in Items( instances ) ) if ( Dict( i ) is { } id ) f.Instances.Add( ReadInstance( id ) );
		if ( Has( frame, "moved", out var moved ) && Dict( moved ) is { } mv )
		{
			f.MovedIds = Ints( mv, "ids" ) ?? System.Array.Empty<int>();
			f.MovedTransforms = Floats( mv, "xforms" ) ?? System.Array.Empty<float>();
		}

		if ( Has( frame, "freed", out var freed ) && Dict( freed ) is { } fd ) f.Freed = ReadFreed( fd );
		return f;
	}

	/// <summary>Reads the "freed" dictionary (frame["freed"], or the argument of free_resources).</summary>
	public static FreedData ReadFreed( Dictionary freed )
	{
		var d = new FreedData();
		if ( freed is null ) return d;
		d.Instances = Ints( freed, "instances" ) ?? d.Instances;
		d.Meshes = Ints( freed, "meshes" ) ?? d.Meshes;
		d.Materials = Ints( freed, "materials" ) ?? d.Materials;
		d.MultiMeshes = Ints( freed, "multimeshes" ) ?? d.MultiMeshes;
		d.Skeletons = Ints( freed, "skeletons" ) ?? d.Skeletons;
		d.Skies = Ints( freed, "skies" ) ?? d.Skies;
		d.Lights = Ints( freed, "lights" ) ?? d.Lights;
		d.Textures = Ints( freed, "textures" ) ?? d.Textures;
		return d;
	}

	/// <summary>Reads the settings dictionary (frame["settings"], or the argument of initialize()), by either key spelling.</summary>
	public static FrameSettings ReadSettings( Dictionary d )
	{
		var s = new FrameSettings();
		if ( d is null ) return s;
		s.ShadowFilter = Int( d, "shadow_filter", Int( d, "shadowFilter", s.ShadowFilter ) );
		s.MaxDirectionalShadows = Int( d, "max_shadowed_directional_lights", Int( d, "maxDirectionalShadows", s.MaxDirectionalShadows ) );
		s.PmremSize = Int( d, "reflection_resolution", Int( d, "pmremSize", s.PmremSize ) );
		return s;
	}

	// ---------------------------------------------------------------------------------------------------------------

	static EnvironmentData ReadEnvironment( Dictionary d )
	{
		var e = new EnvironmentData
		{
			Bg = Int( d, "bg", 0 ),
			BgEnergy = Float( d, "bgEnergy", 1 ),
			Sky = Int( d, "sky", 0 ),
		};
		if ( Has( d, "color", out var color ) ) e.Color = Color4( color );
		if ( Has( d, "skyBasis", out var basis ) ) e.SkyBasis = Floats( basis ) is { Length: >= 9 } b ? b : e.SkyBasis;
		if ( Has( d, "ambient", out var ambient ) && Dict( ambient ) is { } a )
		{
			e.AmbientSource = Int( a, "source", 0 );
			if ( Has( a, "color", out var ac ) ) e.AmbientColor = Color4( ac );
			e.AmbientEnergy = Float( a, "energy", 1 );
			e.AmbientSkyContribution = Float( a, "skyContribution", 1 );
			e.ReflectionSource = Int( a, "reflectionSource", 0 );
		}

		if ( Has( d, "tone", out var tone ) && Dict( tone ) is { } t )
		{
			e.ToneMapper = Int( t, "mapper", 0 );
			e.Exposure = Float( t, "exposure", 1 );
			e.White = Float( t, "white", 1 );
		}

		if ( Has( d, "fog", out var fog ) && Dict( fog ) is { } fg )
		{
			e.FogEnabled = Bool( fg, "enabled" );
			e.FogMode = Int( fg, "mode", 0 );
			if ( Has( fg, "color", out var fc ) ) e.FogColor = Color4( fc );
			e.FogEnergy = Float( fg, "energy", 1 );
			e.FogDensity = Float( fg, "density", e.FogDensity );
			e.FogBegin = Float( fg, "begin", 0 );
			e.FogEnd = Float( fg, "end", e.FogEnd );
		}

		return e;
	}

	static LightData ReadLight( Dictionary d )
	{
		var l = new LightData
		{
			Id = Int( d, "id", 0 ),
			Type = Int( d, "type", 0 ),
			Energy = Float( d, "energy", 1 ),
			Range = Float( d, "range", 5 ),
			Attenuation = Float( d, "attenuation", 1 ),
			SpotAngle = Float( d, "spotAngle", 45 ),
			SpotAttenuation = Float( d, "spotAttenuation", 1 ),
			Size = Float( d, "size", 0 ),
			Shadow = Bool( d, "shadow" ),
			ShadowOpacity = Float( d, "shadowOpacity", 1 ),
			ShadowBias = Float( d, "shadowBias", 0.1f ),
			ShadowNormalBias = Float( d, "shadowNormalBias", 1 ),
			ShadowBlur = Float( d, "shadowBlur", 1 ),
			ShadowMaxDistance = Float( d, "shadowMaxDistance", 0 ),
			SkyMode = Int( d, "skyMode", 0 ),
		};
		if ( Has( d, "xform", out var x ) ) l.Xform = Matrix4( x );
		if ( Has( d, "color", out var c ) ) l.Color = Color4( c );
		return l;
	}

	static SkyData ReadSky( Dictionary d ) => new()
	{
		Id = Int( d, "id", 0 ),
		Version = Long( d, "version", 0 ),
		Material = Has( d, "material", out var m ) && Dict( m ) is { } md ? ReadMaterial( md ) : null,
	};

	static TextureData ReadTexture( Dictionary d )
	{
		var t = new TextureData
		{
			Id = Int( d, "id", 0 ),
			Version = Long( d, "version", 0 ),
			Type = Str( d, "type", "2d" ),
			Width = Int( d, "width", 0 ),
			Height = Int( d, "height", 0 ),
			Layers = Math.Max( 1, Int( d, "layers", 1 ) ),
			Format = Str( d, "format", "rgba8" ),
			Srgb = Bool( d, "srgb" ),
			Mipmaps = Math.Max( 1, Int( d, "mipmaps", 1 ) ),
		};
		if ( Has( d, "data", out var data ) && data.VariantType == Variant.Type.PackedByteArray ) t.Data = data.AsByteArray();
		return t;
	}

	static MeshData ReadMesh( Dictionary d )
	{
		var m = new MeshData { Id = Int( d, "id", 0 ), BsRelative = Bool( d, "bsRelative" ) };
		if ( Has( d, "surfaces", out var surfaces ) )
		{
			// A surface that cannot be drawn is a null entry: surface indices have to stay in step with the instances'.
			foreach ( var s in Items( surfaces ) ) m.Surfaces.Add( Dict( s ) is { } sd ? ReadSurface( sd ) : null );
		}

		return m;
	}

	static SurfaceData ReadSurface( Dictionary d )
	{
		var s = new SurfaceData
		{
			Prim = Int( d, "prim", FrameEnums.PrimTriangles ),
			Pos = Floats( d, "pos" ) ?? System.Array.Empty<float>(),
			Nrm = Floats( d, "nrm" ),
			Tan = Floats( d, "tan" ),
			Col = Floats( d, "col" ),
			Uv = Floats( d, "uv" ),
			Uv2 = Floats( d, "uv2" ),
			Bones = Ints( d, "bones" ),
			Weights = Floats( d, "weights" ),
			Idx = Ints( d, "idx" ),
			Mat = Int( d, "mat", 0 ),
		};
		if ( Has( d, "aabb", out var aabb ) && Floats( aabb ) is { Length: >= 6 } box ) s.Aabb = box;
		if ( Has( d, "morph", out var morph ) )
		{
			s.Morph = new List<MorphData>();
			foreach ( var item in Items( morph ) ) if ( Dict( item ) is { } md ) s.Morph.Add( new MorphData { Pos = Floats( md, "pos" ), Nrm = Floats( md, "nrm" ) } );
		}

		return s;
	}

	static MaterialData ReadMaterial( Dictionary d )
	{
		var m = new MaterialData
		{
			Id = Int( d, "id", 0 ),
			Valid = Bool( d, "valid" ),
			Code = Str( d, "code", "" ),
			Priority = Int( d, "priority", 0 ),
			Next = Int( d, "next", -1 ),
		};
		if ( Has( d, "flags", out var flags ) && Dict( flags ) is { } fd )
		{
			foreach ( var (key, value) in fd ) m.Flags[key.AsString()] = value.VariantType == Variant.Type.String ? value.AsString() : value.VariantType == Variant.Type.Bool ? value.AsBool() : value.VariantType == Variant.Type.Int ? value.AsInt32() : value.VariantType == Variant.Type.Float ? (float)value.AsDouble() : null;
		}

		if ( Has( d, "params", out var parameters ) && Dict( parameters ) is { } pd )
		{
			foreach ( var (key, value) in pd ) if ( ParamValue( value ) is { } v ) m.Params[key.AsString()] = v;
		}

		if ( Has( d, "hints", out var hints ) && Dict( hints ) is { } hd )
		{
			foreach ( var (key, value) in hd ) m.Hints[key.AsString()] = value.AsString();
		}

		if ( Has( d, "textures", out var textures ) && Dict( textures ) is { } td )
		{
			foreach ( var (key, value) in td )
			{
				if ( Dict( value ) is { } r ) m.Textures[key.AsString()] = new TextureRef { Id = Int( r, "id", 0 ), Srgb = Bool( r, "srgb" ), Filter = Int( r, "filter", -1 ), Repeat = Int( r, "repeat", 2 ) };
			}
		}

		return m;
	}

	/// <summary>A shader parameter: bool, int and float as themselves, vectors, colours and ints vectors as arrays.</summary>
	static object ParamValue( Variant v ) => v.VariantType switch
	{
		Variant.Type.Bool => v.AsBool(),
		Variant.Type.Int => v.AsInt32(),
		Variant.Type.Float => (float)v.AsDouble(),
		Variant.Type.Vector2I or Variant.Type.Vector3I or Variant.Type.Vector4I or Variant.Type.Rect2I => Ints( v ),
		Variant.Type.Vector2 or Variant.Type.Vector3 or Variant.Type.Vector4 or Variant.Type.Color or Variant.Type.PackedFloat32Array or Variant.Type.PackedFloat64Array => Floats( v ),
		_ => null,
	};

	static MultiMeshData ReadMultiMesh( Dictionary d ) => new()
	{
		Id = Int( d, "id", 0 ),
		Mesh = Int( d, "mesh", 0 ),
		Count = Int( d, "count", 0 ),
		Capacity = Int( d, "capacity", 0 ),
		Stride = Int( d, "stride", 12 ),
		HasColor = Bool( d, "hasColor" ),
		ColorOffset = Int( d, "colorOffset", 12 ),
		Data = Floats( d, "data" ) ?? System.Array.Empty<float>(),
	};

	static InstanceData ReadInstance( Dictionary d )
	{
		var i = new InstanceData
		{
			Id = Int( d, "id", 0 ),
			Mesh = Int( d, "mesh", 0 ),
			MultiMesh = Int( d, "mm", 0 ),
			Mats = Ints( d, "mats" ) ?? System.Array.Empty<int>(),
			Override = Int( d, "override", 0 ),
			Overlay = Int( d, "overlay", 0 ),
			Skeleton = Int( d, "skel", 0 ),
			Alpha = Float( d, "alpha", 1 ),
			Layers = (uint)Long( d, "layers", 1 ),
			BlendWeights = Floats( d, "bw" ),
		};
		if ( Has( d, "xform", out var x ) ) i.Xform = Matrix4( x );
		return i;
	}

	// ---------------------------------------------------------------------------------------------------------------
	// Values.

	static bool Has( Dictionary d, string key, out Variant value )
	{
		if ( d.TryGetValue( key, out value ) && value.VariantType != Variant.Type.Nil ) return true;
		value = default;
		return false;
	}

	static Dictionary Dict( Variant v ) => v.VariantType == Variant.Type.Dictionary ? v.AsGodotDictionary() : null;

	static IEnumerable<Variant> Items( Variant v )
	{
		if ( v.VariantType != Variant.Type.Array ) yield break;
		foreach ( var item in v.AsGodotArray() ) yield return item;
	}

	static bool Bool( Dictionary d, string key ) => Has( d, key, out var v ) && v.VariantType switch
	{
		Variant.Type.Bool => v.AsBool(),
		Variant.Type.Int => v.AsInt64() != 0,
		Variant.Type.Float => v.AsDouble() != 0,
		_ => false,
	};

	static int Int( Dictionary d, string key, int fallback ) => Has( d, key, out var v ) ? v.VariantType switch
	{
		Variant.Type.Int => (int)v.AsInt64(),
		Variant.Type.Float => (int)v.AsDouble(),
		Variant.Type.Bool => v.AsBool() ? 1 : 0,
		_ => fallback,
	} : fallback;

	static long Long( Dictionary d, string key, long fallback ) => Has( d, key, out var v ) ? v.VariantType switch
	{
		Variant.Type.Int => v.AsInt64(),
		Variant.Type.Float => (long)v.AsDouble(),
		_ => fallback,
	} : fallback;

	static float Float( Dictionary d, string key, float fallback ) => Has( d, key, out var v ) ? v.VariantType switch
	{
		Variant.Type.Float => (float)v.AsDouble(),
		Variant.Type.Int => v.AsInt64(),
		Variant.Type.Bool => v.AsBool() ? 1 : 0,
		_ => fallback,
	} : fallback;

	static string Str( Dictionary d, string key, string fallback ) => Has( d, key, out var v ) && v.VariantType is Variant.Type.String or Variant.Type.StringName ? v.AsString() : fallback;

	static float[] Floats( Dictionary d, string key ) => Has( d, key, out var v ) ? Floats( v ) : null;

	static int[] Ints( Dictionary d, string key ) => Has( d, key, out var v ) ? Ints( v ) : null;

	/// <summary>A colour as 4 floats (alpha 1 when it has 3).</summary>
	static float[] Color4( Variant v )
	{
		var f = Floats( v );
		if ( f is null || f.Length == 0 ) return new float[] { 0, 0, 0, 1 };
		if ( f.Length >= 4 ) return f.Length == 4 ? f : new[] { f[0], f[1], f[2], f[3] };
		var c = new float[] { f[0], f.Length > 1 ? f[1] : f[0], f.Length > 2 ? f[2] : f[0], 1 };
		return c;
	}

	/// <summary>A 4x4 matrix as 16 column-major floats: a Transform3D, a Projection or 16 numbers.</summary>
	static float[] Matrix4( Variant v )
	{
		var f = Floats( v );
		if ( f is { Length: 16 } ) return f;
		return CameraData.Identity();
	}

	/// <summary>
	/// Any numeric container as floats: packed arrays (vector and colour arrays flattened), Arrays of numbers, vectors,
	/// colours, boxes, a Transform3D (16, column-major), a Projection (16), a Basis (9, column-major), a single number.
	/// Null for nil and for what has no numbers.
	/// </summary>
	static float[] Floats( Variant v )
	{
		switch ( v.VariantType )
		{
			case Variant.Type.PackedFloat32Array: return v.AsFloat32Array();
			case Variant.Type.PackedFloat64Array:
			{
				var a = v.AsFloat64Array();
				var r = new float[a.Length];
				for ( int i = 0; i < a.Length; i++ ) r[i] = (float)a[i];
				return r;
			}
			case Variant.Type.PackedInt32Array:
			{
				var a = v.AsInt32Array();
				var r = new float[a.Length];
				for ( int i = 0; i < a.Length; i++ ) r[i] = a[i];
				return r;
			}
			case Variant.Type.PackedInt64Array:
			{
				var a = v.AsInt64Array();
				var r = new float[a.Length];
				for ( int i = 0; i < a.Length; i++ ) r[i] = a[i];
				return r;
			}
			case Variant.Type.PackedVector3Array:
			{
				var a = v.AsVector3Array();
				var r = new float[a.Length * 3];
				for ( int i = 0; i < a.Length; i++ ) { r[i * 3] = (float)a[i].X; r[i * 3 + 1] = (float)a[i].Y; r[i * 3 + 2] = (float)a[i].Z; }
				return r;
			}
			case Variant.Type.PackedVector2Array:
			{
				var a = v.AsVector2Array();
				var r = new float[a.Length * 2];
				for ( int i = 0; i < a.Length; i++ ) { r[i * 2] = (float)a[i].X; r[i * 2 + 1] = (float)a[i].Y; }
				return r;
			}
			case Variant.Type.PackedVector4Array:
			{
				var a = v.AsVector4Array();
				var r = new float[a.Length * 4];
				for ( int i = 0; i < a.Length; i++ ) { r[i * 4] = (float)a[i].X; r[i * 4 + 1] = (float)a[i].Y; r[i * 4 + 2] = (float)a[i].Z; r[i * 4 + 3] = (float)a[i].W; }
				return r;
			}
			case Variant.Type.PackedColorArray:
			{
				var a = v.AsColorArray();
				var r = new float[a.Length * 4];
				for ( int i = 0; i < a.Length; i++ ) { r[i * 4] = a[i].R; r[i * 4 + 1] = a[i].G; r[i * 4 + 2] = a[i].B; r[i * 4 + 3] = a[i].A; }
				return r;
			}
			case Variant.Type.Array:
			{
				var a = v.AsGodotArray();
				var r = new float[a.Count];
				for ( int i = 0; i < r.Length; i++ ) r[i] = (float)a[i].AsDouble();
				return r;
			}
			case Variant.Type.Transform3D:
			{
				var t = v.AsTransform3D();
				var c0 = t.Basis.Column0; var c1 = t.Basis.Column1; var c2 = t.Basis.Column2;
				return new[]
				{
					(float)c0.X, (float)c0.Y, (float)c0.Z, 0,
					(float)c1.X, (float)c1.Y, (float)c1.Z, 0,
					(float)c2.X, (float)c2.Y, (float)c2.Z, 0,
					(float)t.Origin.X, (float)t.Origin.Y, (float)t.Origin.Z, 1,
				};
			}
			case Variant.Type.Projection:
			{
				var p = v.AsProjection();
				return new[]
				{
					(float)p.X.X, (float)p.X.Y, (float)p.X.Z, (float)p.X.W,
					(float)p.Y.X, (float)p.Y.Y, (float)p.Y.Z, (float)p.Y.W,
					(float)p.Z.X, (float)p.Z.Y, (float)p.Z.Z, (float)p.Z.W,
					(float)p.W.X, (float)p.W.Y, (float)p.W.Z, (float)p.W.W,
				};
			}
			case Variant.Type.Basis:
			{
				var b = v.AsBasis();
				var c0 = b.Column0; var c1 = b.Column1; var c2 = b.Column2;
				return new[] { (float)c0.X, (float)c0.Y, (float)c0.Z, (float)c1.X, (float)c1.Y, (float)c1.Z, (float)c2.X, (float)c2.Y, (float)c2.Z };
			}
			case Variant.Type.Vector2: { var a = v.AsVector2(); return new[] { (float)a.X, (float)a.Y }; }
			case Variant.Type.Vector2I: { var a = v.AsVector2I(); return new float[] { a.X, a.Y }; }
			case Variant.Type.Vector3: { var a = v.AsVector3(); return new[] { (float)a.X, (float)a.Y, (float)a.Z }; }
			case Variant.Type.Vector3I: { var a = v.AsVector3I(); return new float[] { a.X, a.Y, a.Z }; }
			case Variant.Type.Vector4: { var a = v.AsVector4(); return new[] { (float)a.X, (float)a.Y, (float)a.Z, (float)a.W }; }
			case Variant.Type.Vector4I: { var a = v.AsVector4I(); return new float[] { a.X, a.Y, a.Z, a.W }; }
			case Variant.Type.Color: { var a = v.AsColor(); return new[] { a.R, a.G, a.B, a.A }; }
			case Variant.Type.Rect2: { var a = v.AsRect2(); return new[] { (float)a.Position.X, (float)a.Position.Y, (float)a.Size.X, (float)a.Size.Y }; }
			case Variant.Type.Rect2I: { var a = v.AsRect2I(); return new float[] { a.Position.X, a.Position.Y, a.Size.X, a.Size.Y }; }
			case Variant.Type.Aabb: { var a = v.AsAabb(); return new[] { (float)a.Position.X, (float)a.Position.Y, (float)a.Position.Z, (float)a.Size.X, (float)a.Size.Y, (float)a.Size.Z }; }
			case Variant.Type.Quaternion: { var a = v.AsQuaternion(); return new[] { (float)a.X, (float)a.Y, (float)a.Z, (float)a.W }; }
			case Variant.Type.Float: return new[] { (float)v.AsDouble() };
			case Variant.Type.Int: return new float[] { v.AsInt64() };
			case Variant.Type.Bool: return new float[] { v.AsBool() ? 1 : 0 };
			default: return null;
		}
	}

	/// <summary>Any integer container as ints: PackedInt32Array, PackedInt64Array, PackedFloat32Array, Array, vector2i/3i/4i, Rect2i.</summary>
	static int[] Ints( Variant v )
	{
		switch ( v.VariantType )
		{
			case Variant.Type.PackedInt32Array: return v.AsInt32Array();
			case Variant.Type.PackedInt64Array:
			{
				var a = v.AsInt64Array();
				var r = new int[a.Length];
				for ( int i = 0; i < a.Length; i++ ) r[i] = (int)a[i];
				return r;
			}
			case Variant.Type.Int: return new[] { (int)v.AsInt64() };
			case Variant.Type.Nil: return null;
			default:
			{
				var f = Floats( v );
				if ( f is null ) return null;
				var r = new int[f.Length];
				for ( int i = 0; i < f.Length; i++ ) r[i] = (int)f[i];
				return r;
			}
		}
	}
}
#endif
