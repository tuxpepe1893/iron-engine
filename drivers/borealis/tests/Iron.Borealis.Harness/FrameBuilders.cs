using System;
using System.Collections.Generic;
using Iron.Borealis;

/// <summary>
/// Builds <see cref="FrameData"/> in Godot space (Y up, -Z forward, metres) the way the engine's data pump does, so the
/// suite exercises SceneRenderer through the protocol and not through Borealis objects.
/// </summary>
static class FrameBuilders
{
	public static float[] Identity() => CameraData.Identity();

	/// <summary>The header BaseMaterial3D's generated shader code starts with (what the renderer recognises it by).</summary>
	public const string BaseCode = "// NOTE: Shader automatically converted from Godot Engine 4.x's StandardMaterial3D.\n\nshader_type spatial;\n";

	/// <summary>A Godot Transform3D as 16 column-major floats: scale, rotation about Y (degrees), then translation.</summary>
	public static float[] Xform( float x, float y, float z, float yawDegrees = 0, float sx = 1, float sy = 1, float sz = 1 )
	{
		var c = MathF.Cos( yawDegrees * MathF.PI / 180 );
		var s = MathF.Sin( yawDegrees * MathF.PI / 180 );
		return new[]
		{
			c * sx, 0, -s * sx, 0,
			0, sy, 0, 0,
			s * sz, 0, c * sz, 0,
			x, y, z, 1,
		};
	}

	/// <summary>The camera transform looking from <paramref name="eye"/> at <paramref name="target"/> (Y up).</summary>
	public static float[] LookAt( (float x, float y, float z) eye, (float x, float y, float z) target )
	{
		var zx = eye.x - target.x; var zy = eye.y - target.y; var zz = eye.z - target.z;
		var zl = MathF.Sqrt( zx * zx + zy * zy + zz * zz );
		zx /= zl; zy /= zl; zz /= zl;
		// x = up cross z, up = (0, 1, 0)
		var xx = zz; var xy = 0f; var xz = -zx;
		var xl = MathF.Sqrt( xx * xx + xz * xz );
		xx /= xl; xz /= xl;
		var yx = zy * xz - zz * xy; var yy = zz * xx - zx * xz; var yz = zx * xy - zy * xx;
		return new[] { xx, xy, xz, 0, yx, yy, yz, 0, zx, zy, zz, 0, eye.x, eye.y, eye.z, 1 };
	}

	/// <summary>Godot's perspective projection (OpenGL clip space) from the vertical field of view, column-major.</summary>
	public static float[] Perspective( float fovYDegrees, float aspect, float near, float far )
	{
		var f = 1f / MathF.Tan( fovYDegrees * MathF.PI / 360 );
		return new[]
		{
			f / aspect, 0, 0, 0,
			0, f, 0, 0,
			0, 0, -(far + near) / (far - near), -1,
			0, 0, -2 * far * near / (far - near), 0,
		};
	}

	/// <summary>Godot's orthogonal projection, column-major; <paramref name="width"/> is the full width in metres.</summary>
	public static float[] Ortho( float width, float aspect, float near, float far )
	{
		var w = width / 2; var h = w / aspect;
		return new[]
		{
			1 / w, 0, 0, 0,
			0, 1 / h, 0, 0,
			0, 0, -2 / (far - near), 0,
			0, 0, -(far + near) / (far - near), 1,
		};
	}

	/// <summary>Projects a Godot world point to pixel coordinates (independent of the renderer under test).</summary>
	public static (float x, float y, float depth) ToPixel( float[] camera, float[] proj, int width, int height, float px, float py, float pz )
	{
		// view = inverse of the rigid camera transform
		var dx = px - camera[12]; var dy = py - camera[13]; var dz = pz - camera[14];
		var vx = dx * camera[0] + dy * camera[1] + dz * camera[2];
		var vy = dx * camera[4] + dy * camera[5] + dz * camera[6];
		var vz = dx * camera[8] + dy * camera[9] + dz * camera[10];
		float Clip( int row ) => proj[row] * vx + proj[4 + row] * vy + proj[8 + row] * vz + proj[12 + row];
		var w = Clip( 3 );
		var nx = Clip( 0 ) / w; var ny = Clip( 1 ) / w;
		return ((nx * 0.5f + 0.5f) * width, (1 - (ny * 0.5f + 0.5f)) * height, -vz);
	}

	public static MaterialData Material( int id, float r, float g, float b, bool unshaded = false, int textureId = 0, bool srgbTexture = true )
	{
		var m = new MaterialData { Id = id, Valid = true, Code = BaseCode };
		m.Params["albedo"] = new[] { r, g, b, 1f };
		if ( unshaded ) m.Flags["unshaded"] = true;
		if ( textureId != 0 ) m.Textures["texture_albedo"] = new TextureRef { Id = textureId, Srgb = srgbTexture };
		return m;
	}

	/// <summary>A box mesh of one surface (24 vertices, Godot's clockwise front faces, normals, uvs).</summary>
	public static MeshData Box( int id, float sx, float sy, float sz, int materialId = 0 )
	{
		var pos = new List<float>(); var nrm = new List<float>(); var uv = new List<float>(); var idx = new List<int>();
		(float x, float y, float z)[] normals = { (0, 0, 1), (0, 0, -1), (1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0) };
		foreach ( var n in normals )
		{
			// u x v = n
			(float x, float y, float z) u = MathF.Abs( n.y ) > 0.5f ? (1, 0, 0) : (0, 1, 0);
			(float x, float y, float z) v = (n.y * u.z - n.z * u.y, n.z * u.x - n.x * u.z, n.x * u.y - n.y * u.x);
			// u must satisfy u x v = n: take v = n x u, then u x v = n.
			var first = pos.Count / 3;
			foreach ( var (a, b, tu, tv) in new[] { (-1, -1, 0f, 1f), (1, -1, 1f, 1f), (1, 1, 1f, 0f), (-1, 1, 0f, 0f) } )
			{
				pos.Add( (n.x + a * u.x + b * v.x) * 0.5f * sx );
				pos.Add( (n.y + a * u.y + b * v.y) * 0.5f * sy );
				pos.Add( (n.z + a * u.z + b * v.z) * 0.5f * sz );
				nrm.Add( n.x ); nrm.Add( n.y ); nrm.Add( n.z );
				uv.Add( tu ); uv.Add( tv );
			}

			// Clockwise seen from outside: the opposite of the counter clockwise order (0, 1, 2), (0, 2, 3).
			idx.AddRange( new[] { first, first + 2, first + 1, first, first + 3, first + 2 } );
		}

		var surface = new SurfaceData { Prim = FrameEnums.PrimTriangles, Pos = pos.ToArray(), Nrm = nrm.ToArray(), Uv = uv.ToArray(), Idx = idx.ToArray(), Mat = materialId };
		return new MeshData { Id = id, Surfaces = { surface } };
	}

	/// <summary>A quad in the XY plane facing +Z (clockwise from +Z as Godot wants), uv (0, 0) at its top left.</summary>
	public static MeshData Quad( int id, float width, float height, int materialId = 0, bool reversed = false )
	{
		var w = width / 2; var h = height / 2;
		var pos = new[] { -w, -h, 0, w, -h, 0, w, h, 0, -w, h, 0 };
		var nrm = new[] { 0f, 0, reversed ? -1 : 1, 0, 0, reversed ? -1 : 1, 0, 0, reversed ? -1 : 1, 0, 0, reversed ? -1 : 1 };
		var uv = new[] { 0f, 1, 1, 1, 1, 0, 0, 0 };
		var idx = reversed ? new[] { 0, 1, 2, 0, 2, 3 } : new[] { 0, 2, 1, 0, 3, 2 };
		return new MeshData { Id = id, Surfaces = { new SurfaceData { Prim = FrameEnums.PrimTriangles, Pos = pos, Nrm = nrm, Uv = uv, Idx = idx, Mat = materialId } } };
	}

	public static InstanceData Instance( int id, int mesh, float[] xform, int material = 0, float alpha = 1 )
		=> new() { Id = id, Mesh = mesh, Xform = xform, Mats = material > 0 ? new[] { material } : Array.Empty<int>(), Alpha = alpha };

	public static TextureData Texture( int id, long version, int width, int height, byte[] rgba, bool srgb, int mipmaps = 1 )
		=> new() { Id = id, Version = version, Type = "2d", Width = width, Height = height, Format = "rgba8", Srgb = srgb, Mipmaps = mipmaps, Data = rgba };

	/// <summary>A frame with a camera and nothing else.</summary>
	public static FrameData Frame( int width, int height, float[] camera, float[] proj, float[] clear = null, int[] region = null )
	{
		var f = new FrameData { Width = width, Height = height, Region = region, Clear = clear ?? new[] { 0.2f, 0.3f, 0.4f, 1f } };
		f.Camera.World = camera;
		f.Camera.Proj = proj;
		f.Camera.Near = 0.1f;
		f.Camera.Far = 100;
		return f;
	}

	/// <summary>The frame-level state of <paramref name="f"/> (size, camera, environment, lights, settings, time, debug) in a new frame
	/// that carries none of the upserts or frees (Meshes, Materials, MultiMeshes, Skeletons, Instances, Skies, Textures, ShadowCasters,
	/// Moved, Freed): what an engine sends for a second frame of the same scene. Anything added to <paramref name="f"/> for the scene
	/// itself is not copied.</summary>
	public static FrameData WithoutUpserts( FrameData f ) => new()
	{
		Width = f.Width, Height = f.Height, Region = f.Region, Camera = f.Camera, Transparent = f.Transparent, Clear = f.Clear, FlipY = f.FlipY,
		Env = f.Env, Visible = f.Visible, Lights = f.Lights, DirectionalShadowSize = f.DirectionalShadowSize, Settings = f.Settings,
		Time = f.Time, Debug = f.Debug,
	};

	public static LightData Sun( int id, float pitchDownDegrees, float energy = 1, bool shadow = false )
	{
		// A Godot directional light shines along -Z of its transform: rotate about X so that -Z points down and a little forward.
		var a = pitchDownDegrees * MathF.PI / 180;
		var c = MathF.Cos( a ); var s = MathF.Sin( a );
		// rotation about X by -a: y' = y c + z s... build the basis directly: z axis = (0, s', c')
		var xform = new[] { 1f, 0, 0, 0, 0, c, -s, 0, 0, s, c, 0, 0, 10, 0, 1 };
		return new LightData { Id = id, Type = FrameEnums.LightDirectional, Xform = xform, Color = new[] { 1f, 1f, 1f, 1f }, Energy = energy, Shadow = shadow };
	}
}

/// <summary>Frame helpers of the material suite.</summary>
static class MaterialBuilders
{
	public static MaterialData Base( int id, float r, float g, float b, float a = 1 )
	{
		var m = new MaterialData { Id = id, Valid = true, Code = FrameBuilders.BaseCode };
		m.Params["albedo"] = new[] { r, g, b, a };
		return m;
	}

	public static MaterialData Tex( this MaterialData m, string name, int id, bool srgb = false )
	{
		m.Textures[name] = new TextureRef { Id = id, Srgb = srgb };
		return m;
	}

	public static MaterialData Param( this MaterialData m, string name, object value )
	{
		m.Params[name] = value;
		return m;
	}

	public static MaterialData Flag( this MaterialData m, string name, object value )
	{
		m.Flags[name] = value;
		return m;
	}

	/// <summary>A quad with tangents (along +X, binormal sign 1) like the ones Godot's primitive meshes have.</summary>
	public static MeshData QuadT( int id, float size, bool tangents = true )
	{
		var q = FrameBuilders.Quad( id, size, size );
		if ( tangents ) q.Surfaces[0].Tan = new[] { 1f, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1 };
		return q;
	}

	/// <summary>A sphere of radius 1 (latitude and longitude, Godot's clockwise front faces).</summary>
	public static MeshData Sphere( int id, float radius, int rings = 24, int segments = 32 )
	{
		var pos = new List<float>(); var nrm = new List<float>(); var uv = new List<float>(); var idx = new List<int>();
		for ( int r = 0; r <= rings; r++ )
			for ( int s = 0; s <= segments; s++ )
			{
				var phi = r / (float)rings * MathF.PI;
				var theta = s / (float)segments * MathF.Tau;
				var x = MathF.Sin( phi ) * MathF.Sin( theta ); var y = MathF.Cos( phi ); var z = MathF.Sin( phi ) * MathF.Cos( theta );
				pos.Add( x * radius ); pos.Add( y * radius ); pos.Add( z * radius );
				nrm.Add( x ); nrm.Add( y ); nrm.Add( z );
				uv.Add( s / (float)segments ); uv.Add( r / (float)rings );
			}

		for ( int r = 0; r < rings; r++ )
			for ( int s = 0; s < segments; s++ )
			{
				var a = r * (segments + 1) + s; var b = a + segments + 1;
				foreach ( var (i0, i1, i2) in new[] { (a, a + 1, b), (a + 1, b + 1, b) } )
				{
					// Keep the triangle clockwise seen from outside (Godot's front).
					var ax = pos[i0 * 3]; var ay = pos[i0 * 3 + 1]; var az = pos[i0 * 3 + 2];
					var e1 = (pos[i1 * 3] - ax, pos[i1 * 3 + 1] - ay, pos[i1 * 3 + 2] - az);
					var e2 = (pos[i2 * 3] - ax, pos[i2 * 3 + 1] - ay, pos[i2 * 3 + 2] - az);
					var n = (e1.Item2 * e2.Item3 - e1.Item3 * e2.Item2, e1.Item3 * e2.Item1 - e1.Item1 * e2.Item3, e1.Item1 * e2.Item2 - e1.Item2 * e2.Item1);
					var outward = n.Item1 * ax + n.Item2 * ay + n.Item3 * az > 0;
					if ( float.Abs( n.Item1 ) + float.Abs( n.Item2 ) + float.Abs( n.Item3 ) < 1e-9f ) continue;
					if ( outward ) idx.AddRange( new[] { i0, i2, i1 } ); else idx.AddRange( new[] { i0, i1, i2 } );
				}
			}

		return new MeshData { Id = id, Surfaces = { new SurfaceData { Prim = FrameEnums.PrimTriangles, Pos = pos.ToArray(), Nrm = nrm.ToArray(), Uv = uv.ToArray(), Idx = idx.ToArray() } } };
	}

	/// <summary>A directional light shining along (dx, dy, dz).</summary>
	public static LightData SunDir( int id, float dx, float dy, float dz, float energy = 1 )
	{
		var l = MathF.Sqrt( dx * dx + dy * dy + dz * dz );
		float zx = -dx / l, zy = -dy / l, zz = -dz / l;
		// x = up cross z
		float xx = zz, xy = 0, xz = -zx;
		var xl = MathF.Sqrt( xx * xx + xz * xz );
		if ( xl < 1e-4f ) { xx = 1; xz = 0; xl = 1; }
		xx /= xl; xz /= xl;
		float yx = zy * xz - zz * xy, yy = zz * xx - zx * xz, yz = zx * xy - zy * xx;
		return new LightData { Id = id, Type = FrameEnums.LightDirectional, Xform = new[] { xx, xy, xz, 0, yx, yy, yz, 0, zx, zy, zz, 0, 0, 10, 0, 1 }, Color = new[] { 1f, 1f, 1f, 1f }, Energy = energy };
	}
}
