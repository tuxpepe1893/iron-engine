#include "half_space.h"

#include "core.h"
#include "math_internal.h"

#include "box3d/collision.h"

#include <float.h>
#include <math.h>

bool b3HalfSpace_AABBOverlap( b3Plane plane, b3WorldTransform transform, b3AABB aabb )
{
	b3Vec3 normal = b3RotateVector( transform.q, plane.normal );
	// Subtract the world origin before projection, including in double builds.
	double x = (double)( normal.x >= 0 ? aabb.lowerBound.x : aabb.upperBound.x ) - transform.p.x;
	double y = (double)( normal.y >= 0 ? aabb.lowerBound.y : aabb.upperBound.y ) - transform.p.y;
	double z = (double)( normal.z >= 0 ? aabb.lowerBound.z : aabb.upperBound.z ) - transform.p.z;
	return normal.x * x + normal.y * y + normal.z * z <= plane.offset;
}

bool b3HalfSpace_Normalize( b3Plane* plane )
{
	if ( !b3IsValidVec3( plane->normal ) || !b3IsValidFloat( plane->offset ) )
		return false;
	float length = b3Length( plane->normal );
	if ( !b3IsValidFloat( length ) || length < FLT_MIN )
		return false;
	b3Plane normalized = { b3MulSV( 1 / length, plane->normal ), plane->offset / length };
	if ( !b3IsValidFloat( normalized.offset ) )
		return false;
	*plane = normalized;
	return true;
}

static b3Plane b3HalfSpace_InFrame( b3Plane plane, b3Transform transformBtoA )
{
	return (b3Plane){ b3InvRotateVector( transformBtoA.q, plane.normal ), plane.offset - b3Dot( plane.normal, transformBtoA.p ) };
}

static int b3HalfSpace_Support( b3Plane plane, b3ShapeProxy proxy )
{
	B3_ASSERT( proxy.points != NULL && proxy.count > 0 && proxy.count <= B3_MAX_SHAPE_CAST_POINTS && proxy.radius >= 0 );
	int index = 0;
	float minimum = b3Dot( plane.normal, proxy.points[0] );
	for ( int i = 1; i < proxy.count; ++i )
	{
		float projection = b3Dot( plane.normal, proxy.points[i] );
		if ( projection < minimum )
		{
			minimum = projection;
			index = i;
		}
	}
	return index;
}

float b3HalfSpace_Separation( b3Plane plane, b3Transform transformBtoA, b3ShapeProxy proxy )
{
	b3Plane local = b3HalfSpace_InFrame( plane, transformBtoA );
	return b3PlaneSeparation( local, proxy.points[b3HalfSpace_Support( local, proxy )] ) - proxy.radius;
}

void b3HalfSpace_Manifold( b3LocalManifold* manifold, int capacity, b3Plane plane, b3Transform transformBtoA, b3ShapeProxy proxy,
						   float speculativeDistance )
{
	manifold->pointCount = 0;
	if ( capacity <= 0 || proxy.count <= 0 )
		return;
	b3Plane local = b3HalfSpace_InFrame( plane, transformBtoA );
	int indices[4] = { b3HalfSpace_Support( local, proxy ), -1, -1, -1 };
	float minimum = b3PlaneSeparation( local, proxy.points[indices[0]] ) - proxy.radius;
	if ( minimum > speculativeDistance )
		return;
	int count = 1;
	// Always retain the deepest point. Spread the remaining anchors across the
	// projected contact patch: farthest point, largest triangle, then largest
	// area outside that triangle. This also handles capsules and tilted faces.
	for ( int slot = 1; slot < 4 && slot < capacity; ++slot )
	{
		int best = -1;
		float bestScore = FLT_EPSILON * FLT_EPSILON;
		float bestSeparation = FLT_MAX;
		b3Vec3 a = proxy.points[indices[0]];
		for ( int i = 0; i < proxy.count; ++i )
		{
			bool selected = false;
			for ( int j = 0; j < slot; ++j )
				selected |= indices[j] == i;
			if ( selected )
				continue;
			float separation = b3PlaneSeparation( local, proxy.points[i] ) - proxy.radius;
			if ( separation > speculativeDistance )
				continue;
			b3Vec3 p = proxy.points[i];
			float score;
			if ( slot == 1 )
			{
				score = b3LengthSquared( b3Cross( b3Sub( p, a ), local.normal ) );
			}
			else
			{
				b3Vec3 b = proxy.points[indices[1]];
				b3Vec3 ab = b3Sub( b, a );
				if ( slot == 2 )
				{
					score = fabsf( b3Dot( local.normal, b3Cross( ab, b3Sub( p, a ) ) ) );
				}
				else
				{
					b3Vec3 c = proxy.points[indices[2]];
					float sign = b3Dot( local.normal, b3Cross( ab, b3Sub( c, a ) ) ) < 0 ? -1 : 1;
					float u = sign * b3Dot( local.normal, b3Cross( b3Sub( p, a ), ab ) );
					float v = sign * b3Dot( local.normal, b3Cross( b3Sub( p, b ), b3Sub( c, b ) ) );
					float w = sign * b3Dot( local.normal, b3Cross( b3Sub( p, c ), b3Sub( a, c ) ) );
					score = fmaxf( u, fmaxf( v, w ) );
				}
			}
			if ( score > bestScore || ( best >= 0 && score == bestScore && separation < bestSeparation ) )
			{
				best = i;
				bestScore = score;
				bestSeparation = separation;
			}
		}
		if ( best < 0 )
			break;
		indices[count++] = best;
	}
	manifold->normal = plane.normal;
	for ( int i = 0; i < count; ++i )
	{
		b3Vec3 vertex = proxy.points[indices[i]];
		float separation = b3PlaneSeparation( local, vertex ) - proxy.radius;
		b3LocalManifoldPoint point = { 0 };
		point.point = b3TransformPoint( transformBtoA, b3MulAdd( vertex, -proxy.radius - 0.5f * separation, local.normal ) );
		point.separation = separation;
		point.pair = (b3FeaturePair){ 1, (uint8_t)indices[i], 1, (uint8_t)indices[i] };
		point.triangleIndex = -1;
		manifold->points[i] = point;
	}
	manifold->pointCount = count;
}

b3CastOutput b3HalfSpace_Cast( b3Plane plane, b3ShapeProxy proxy, b3Vec3 translation, float maxFraction )
{
	b3CastOutput output = { 0 };
	int index = b3HalfSpace_Support( plane, proxy );
	float separation = b3PlaneSeparation( plane, proxy.points[index] ) - proxy.radius;
	float approach = -b3Dot( plane.normal, translation );
	if ( !b3IsValidFloat( separation ) || !b3IsValidFloat( approach ) || separation < 0 || approach <= 0 ||
		 separation > maxFraction * approach )
		return output;
	output.hit = true;
	output.fraction = separation / approach;
	output.normal = plane.normal;
	output.point = b3MulAdd( b3MulAdd( proxy.points[index], -proxy.radius, plane.normal ), output.fraction, translation );
	output.childIndex = output.triangleIndex = output.materialIndex = -1;
	return output;
}

b3CastOutput b3HalfSpace_RayCast( b3Plane plane, const b3RayCastInput* input )
{
	return b3HalfSpace_Cast( plane, (b3ShapeProxy){ &input->origin, 1, 0 }, input->translation, input->maxFraction );
}

static float b3HalfSpace_AngularBound( const b3Sweep* sweep )
{
	// NLerp chooses the quaternion signs with nonnegative dot product. Its
	// physical angular rate is at most 4*sin(halfAngle)/(1+cos(halfAngle)).
	// Use the relative quaternion vector to retain small rotations when dot
	// rounds to one. Opposite quaternion signs represent the same orientation.
	b3Quat relative = b3MulQuat( sweep->q2, b3Conjugate( sweep->q1 ) );
	return 4 * b3Length( relative.v ) / ( 1 + fabsf( b3DotQuat( sweep->q1, sweep->q2 ) ) ) * ( 1 + 8 * FLT_EPSILON );
}

b3TOIOutput b3HalfSpace_TimeOfImpact( b3Plane plane, const b3Sweep* sweepA, b3ShapeProxy proxy, const b3Sweep* sweepB,
									  float maxFraction, float tolerance )
{
	B3_ASSERT( tolerance > 0 && maxFraction >= 0 && maxFraction <= 1 );
	b3TOIOutput output = { 0 };
	output.state = b3_toiStateFailed;
	b3Vec3 relative0 = b3Sub( sweepB->c1, sweepA->c1 ), relative1 = b3Sub( sweepB->c2, sweepA->c2 );
	float radius = 0;
	for ( int i = 0; i < proxy.count; ++i )
		radius = fmaxf( radius, b3Distance( proxy.points[i], sweepB->localCenter ) );
	float rate = b3Distance( relative0, relative1 ) +
				 b3HalfSpace_AngularBound( sweepA ) * ( fmaxf( b3Length( relative0 ), b3Length( relative1 ) ) + radius ) +
				 b3HalfSpace_AngularBound( sweepB ) * radius;
	if ( !b3IsValidFloat( rate ) )
		return output;
	for ( int iteration = 0; iteration < 256; ++iteration )
	{
		b3Transform a = b3GetSweepTransform( sweepA, output.fraction ), b = b3GetSweepTransform( sweepB, output.fraction );
		b3Plane local = b3HalfSpace_InFrame( plane, b3InvMulTransforms( a, b ) );
		b3Vec3 vertex = proxy.points[b3HalfSpace_Support( local, proxy )];
		float separation = b3PlaneSeparation( local, vertex ) - proxy.radius;
		if ( !b3IsValidFloat( separation ) )
			return output;
		output.distanceIterations = iteration + 1;
		output.distance = separation;
		output.normal = b3RotateVector( a.q, plane.normal );
		output.point = b3TransformPoint( b, b3MulAdd( vertex, -proxy.radius - separation, local.normal ) );
		if ( iteration == 0 && separation < 0 )
		{
			output.state = b3_toiStateOverlapped;
			return output;
		}
		if ( separation <= tolerance )
		{
			output.state = b3_toiStateHit;
			return output;
		}
		if ( output.fraction == maxFraction )
		{
			output.state = b3_toiStateSeparated;
			return output;
		}
		if ( iteration == 255 )
			return output;
		float next = rate == 0 ? maxFraction : fminf( maxFraction, output.fraction + ( separation - 0.5f * tolerance ) / rate );
		if ( next <= output.fraction )
			return output;
		output.fraction = next;
	}
	return output;
}
