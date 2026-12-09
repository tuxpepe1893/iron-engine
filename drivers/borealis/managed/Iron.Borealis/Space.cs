using System;
using Sandbox;
using NVec = System.Numerics.Vector3;
using NQuat = System.Numerics.Quaternion;
using NMat = System.Numerics.Matrix4x4;

namespace Iron.Borealis;

/// <summary>
/// Godot space to Borealis space (drivers/borealis/README.md, "Coordinates and units"): Godot is Y up, -Z forward, metres;
/// Borealis is Z up, X forward, inches. A point maps with <c>x = -gz, y = -gx, z = gy</c> and the scale
/// <see cref="Inches"/>; the mapping is a proper rotation, so the handedness (and with it the winding of triangles,
/// which only needs to be flipped for the clockwise front faces of Godot) is kept.
/// </summary>
public static class Space
{
	/// <summary>Inches per metre.</summary>
	public const float Inches = 39.3701f;

	/// <summary>A direction (no scale).</summary>
	public static Vector3 Direction( float x, float y, float z ) => new( -z, -x, y );

	/// <summary>A point, in inches.</summary>
	public static Vector3 Point( float x, float y, float z ) => new( -z * Inches, -x * Inches, y * Inches );

	/// <summary>A direction from the three floats at <paramref name="at"/> of <paramref name="a"/>.</summary>
	public static Vector3 Direction( ReadOnlySpan<float> a, int at = 0 ) => Direction( a[at], a[at + 1], a[at + 2] );

	/// <summary>A point from the three floats at <paramref name="at"/> of <paramref name="a"/>.</summary>
	public static Vector3 Point( ReadOnlySpan<float> a, int at = 0 ) => Point( a[at], a[at + 1], a[at + 2] );

	/// <summary>A length in metres as inches.</summary>
	public static float Length( float metres ) => metres * Inches;

	/// <summary>
	/// A Godot world transform (column-major 4x4: basis columns then origin) as a Borealis <see cref="Transform"/>:
	/// <c>B' = P B P^-1</c> for the basis, the origin as a point. Scale is the length of the columns (negative on the
	/// first axis for a mirroring basis); skew is dropped (the axes are orthogonalised).
	/// </summary>
	public static Transform Transform( ReadOnlySpan<float> m, int at = 0 )
	{
		// Columns of B' are P(-bz), P(-bx), P(by): the images of the Borealis axes x (forward), y (left), z (up).
		var cx = Dir( -m[at + 8], -m[at + 9], -m[at + 10] );
		var cy = Dir( -m[at + 0], -m[at + 1], -m[at + 2] );
		var cz = Dir( m[at + 4], m[at + 5], m[at + 6] );
		var position = Point( m[at + 12], m[at + 13], m[at + 14] );
		var sx = cx.Length();
		var sy = cy.Length();
		var sz = cz.Length();
		if ( sx < 1e-12f || sy < 1e-12f || sz < 1e-12f ) return new Transform( position, Rotation.Identity, new Vector3( Math.Max( sx, 1e-6f ), Math.Max( sy, 1e-6f ), Math.Max( sz, 1e-6f ) ) );

		var rx = cx / sx;
		// Gram-Schmidt: the rotation is the closest orthonormal frame; the scale keeps the column lengths.
		var ry = cy - NVec.Dot( cy, rx ) * rx;
		ry = ry.LengthSquared() > 1e-18f ? NVec.Normalize( ry ) : Orthogonal( rx );
		var rz = NVec.Cross( rx, ry );
		// A mirroring basis: the third axis points the other way, which a negative scale carries.
		if ( NVec.Dot( rz, cz ) < 0 ) sz = -sz;

		NQuat rotation = NQuat.CreateFromRotationMatrix( new NMat(
			rx.X, rx.Y, rx.Z, 0,
			ry.X, ry.Y, ry.Z, 0,
			rz.X, rz.Y, rz.Z, 0,
			0, 0, 0, 1 ) );
		return new Transform( position, rotation, new Vector3( sx, sy, sz ) );
	}

	static NVec Dir( float x, float y, float z ) => new( -z, -x, y );

	static NVec Orthogonal( NVec v )
	{
		var other = MathF.Abs( v.X ) < 0.9f ? NVec.UnitX : NVec.UnitY;
		return NVec.Normalize( NVec.Cross( v, other ) );
	}

	/// <summary>A camera: Godot's camera basis as the Borealis position and rotation (no scale).</summary>
	public static (Vector3 Position, Rotation Rotation) Camera( ReadOnlySpan<float> m )
	{
		var forward = NVec.Normalize( Dir( -m[8], -m[9], -m[10] ) );
		var left = Dir( -m[0], -m[1], -m[2] );
		left = NVec.Normalize( left - NVec.Dot( left, forward ) * forward );
		var up = NVec.Cross( forward, left );
		NQuat rotation = NQuat.CreateFromRotationMatrix( new NMat(
			forward.X, forward.Y, forward.Z, 0,
			left.X, left.Y, left.Z, 0,
			up.X, up.Y, up.Z, 0,
			0, 0, 0, 1 ) );
		return (Point( m[12], m[13], m[14] ), rotation);
	}

	/// <summary>
	/// Godot's projection (column-major, OpenGL clip space: y up, depth -1 to 1, view space in metres) as the engine
	/// projection <see cref="Borealis.RenderView.Projection"/> takes: view space in inches (a perspective w is the depth in inches), depth 0 to 1. Borealis' view
	/// space has the axes of Godot's (+x right, +y up, looking down -z).
	/// </summary>
	public static Matrix Projection( ReadOnlySpan<float> p )
	{
		// P[row][col] = p[col * 4 + row]; depth row: z' = (z_clip + w) / 2.
		if ( p[15] != 0 )
		{
			// Orthographic (w stays 1): the columns of x, y and z scale by 1 / Inches.
			const float s = 1f / Inches;
			return new Matrix(
				p[0] * s, p[4] * s, p[8] * s, p[12],
				p[1] * s, p[5] * s, p[9] * s, p[13],
				0.5f * (p[2] + p[3]) * s, 0.5f * (p[6] + p[7]) * s, 0.5f * (p[10] + p[11]) * s, 0.5f * (p[14] + p[15]),
				p[3] * s, p[7] * s, p[11] * s, p[15] );
		}

		// Perspective: the clip coordinates are Inches times Godot's of the same point, so w is the view depth in inches
		// (what Borealis' light clusters and depth reads take it for) and the normalised coordinates are the same.
		const float k = Inches;
		return new Matrix(
			p[0], p[4], p[8], p[12] * k,
			p[1], p[5], p[9], p[13] * k,
			0.5f * (p[2] + p[3]), 0.5f * (p[6] + p[7]), 0.5f * (p[10] + p[11]), 0.5f * (p[14] + p[15]) * k,
			p[3], p[7], p[11], p[15] * k );
	}

	/// <summary>sRGB to linear (one channel).</summary>
	public static float SrgbToLinear( float c ) => c <= 0.04045f ? c / 12.92f : MathF.Pow( (c + 0.055f) / 1.055f, 2.4f );

	/// <summary>Linear to sRGB (one channel).</summary>
	public static float LinearToSrgb( float c ) => c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow( c, 1f / 2.4f ) - 0.055f;
}
