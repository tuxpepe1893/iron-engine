using System;

namespace Iron.Borealis;

/// <summary>
/// Tangents for surfaces that come without them, in Godot's convention: the tangent follows the u direction, and the
/// binormal <c>cross( normal, tangent ) * w</c> points to the top of the image (decreasing v), so OpenGL style normal maps
/// (green up) light correctly. Borealis computes tangents from the uvs itself when they are zero, but with the opposite
/// handedness (measured by the harness: "without mesh tangents green high also leans up the image").
/// </summary>
internal static class Tangents
{
	/// <summary>The tangents (4 floats a vertex, Godot space) of <paramref name="s"/>, or null when it has no uvs, normals or triangles.</summary>
	public static float[] Compute( SurfaceData s )
	{
		if ( s.Uv is null || s.Nrm is null || s.Prim != FrameEnums.PrimTriangles ) return null;
		var count = s.Pos.Length / 3;
		if ( s.Uv.Length < count * 2 || s.Nrm.Length < count * 3 ) return null;
		var tan = new double[count * 3];
		var bit = new double[count * 3];
		var index = s.Idx;
		var triangles = (index?.Length ?? count) / 3;
		for ( int t = 0; t < triangles; t++ )
		{
			int a = index?[t * 3] ?? t * 3, b = index?[t * 3 + 1] ?? t * 3 + 1, c = index?[t * 3 + 2] ?? t * 3 + 2;
			if ( (uint)a >= (uint)count || (uint)b >= (uint)count || (uint)c >= (uint)count ) continue;
			double e1x = s.Pos[b * 3] - s.Pos[a * 3], e1y = s.Pos[b * 3 + 1] - s.Pos[a * 3 + 1], e1z = s.Pos[b * 3 + 2] - s.Pos[a * 3 + 2];
			double e2x = s.Pos[c * 3] - s.Pos[a * 3], e2y = s.Pos[c * 3 + 1] - s.Pos[a * 3 + 1], e2z = s.Pos[c * 3 + 2] - s.Pos[a * 3 + 2];
			double du1 = s.Uv[b * 2] - s.Uv[a * 2], dv1 = s.Uv[b * 2 + 1] - s.Uv[a * 2 + 1];
			double du2 = s.Uv[c * 2] - s.Uv[a * 2], dv2 = s.Uv[c * 2 + 1] - s.Uv[a * 2 + 1];
			var det = du1 * dv2 - du2 * dv1;
			if ( Math.Abs( det ) < 1e-20 ) continue;
			var r = 1 / det;
			// dP/du and dP/d(-v)
			double tx = (e1x * dv2 - e2x * dv1) * r, ty = (e1y * dv2 - e2y * dv1) * r, tz = (e1z * dv2 - e2z * dv1) * r;
			double bx = -(e2x * du1 - e1x * du2) * r, by = -(e2y * du1 - e1y * du2) * r, bz = -(e2z * du1 - e1z * du2) * r;
			foreach ( var v in new[] { a, b, c } )
			{
				tan[v * 3] += tx; tan[v * 3 + 1] += ty; tan[v * 3 + 2] += tz;
				bit[v * 3] += bx; bit[v * 3 + 1] += by; bit[v * 3 + 2] += bz;
			}
		}

		var result = new float[count * 4];
		for ( int v = 0; v < count; v++ )
		{
			double nx = s.Nrm[v * 3], ny = s.Nrm[v * 3 + 1], nz = s.Nrm[v * 3 + 2];
			double tx = tan[v * 3], ty = tan[v * 3 + 1], tz = tan[v * 3 + 2];
			var d = nx * tx + ny * ty + nz * tz;
			tx -= nx * d; ty -= ny * d; tz -= nz * d;
			var l = Math.Sqrt( tx * tx + ty * ty + tz * tz );
			if ( l < 1e-12 ) continue; // left zero: Borealis fills it
			tx /= l; ty /= l; tz /= l;
			// cross( n, t ) against the accumulated bitangent
			double cx = ny * tz - nz * ty, cy = nz * tx - nx * tz, cz = nx * ty - ny * tx;
			var w = cx * bit[v * 3] + cy * bit[v * 3 + 1] + cz * bit[v * 3 + 2] < 0 ? -1f : 1f;
			result[v * 4] = (float)tx; result[v * 4 + 1] = (float)ty; result[v * 4 + 2] = (float)tz; result[v * 4 + 3] = w;
		}

		return result;
	}
}
