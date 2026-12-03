#include "half_space.h"

#include "core.h"

#include "box2d/math_functions.h"

#include <float.h>
#include <math.h>
#include <stddef.h>

bool b2HalfSpace_Normalize( b2Plane* plane )
{
	if ( !b2IsValidVec2( plane->normal ) || !b2IsValidFloat( plane->offset ) )
	{
		return false;
	}
	float length = b2Length( plane->normal );
	if ( !b2IsValidFloat( length ) || length < FLT_MIN )
	{
		return false;
	}
	b2Plane normalized = { b2MulSV( 1.0f / length, plane->normal ), plane->offset / length };
	if ( !b2IsValidFloat( normalized.offset ) )
	{
		return false;
	}
	*plane = normalized;
	return true;
}

// Evaluate in B's frame to avoid subtracting two large world-space projections.
static b2Plane b2HalfSpace_InFrame( b2Plane plane, b2Transform transformA, b2Transform transformB )
{
	b2Transform relative = b2InvMulTransforms( transformA, transformB );
	b2Plane result = { b2InvRotateVector( relative.q, plane.normal ), plane.offset - b2Dot( plane.normal, relative.p ) };
	return result;
}

static int b2HalfSpace_Support( b2Plane plane, b2HalfSpaceProxy proxy )
{
	B2_ASSERT( proxy.count > 0 && proxy.points != NULL && proxy.radius >= 0 );
	int index = 0;
	float minimum = b2Dot( plane.normal, proxy.points[0] );
	for ( int i = 1; i < proxy.count; ++i )
	{
		float projection = b2Dot( plane.normal, proxy.points[i] );
		if ( projection < minimum )
		{
			minimum = projection;
			index = i;
		}
	}
	return index;
}

float b2HalfSpace_Separation( b2Plane plane, b2Transform transformA, b2HalfSpaceProxy proxy, b2Transform transformB )
{
	b2Plane local = b2HalfSpace_InFrame( plane, transformA, transformB );
	int index = b2HalfSpace_Support( local, proxy );
	return b2PlaneSeparation( local, proxy.points[index] ) - proxy.radius;
}

b2Manifold b2HalfSpace_Manifold( b2Plane plane, b2Transform transformA, b2HalfSpaceProxy proxy, b2Transform transformB,
	float speculativeDistance )
{
	b2Manifold manifold = { 0 };
	b2Plane local = b2HalfSpace_InFrame( plane, transformA, transformB );
	int indices[2] = { b2HalfSpace_Support( local, proxy ), -1 };
	float minimum = b2PlaneSeparation( local, proxy.points[indices[0]] ) - proxy.radius;
	if ( minimum > speculativeDistance )
	{
		return manifold;
	}
	if ( proxy.count == 2 )
	{
		indices[1] = 1 - indices[0];
	}
	else if ( proxy.count > 2 )
	{
		// Retain the incident face, including a small tilt, for stable resting
		// contacts. A strict support-only test would reduce it to one anchor.
		int previous = ( indices[0] + proxy.count - 1 ) % proxy.count;
		int next = ( indices[0] + 1 ) % proxy.count;
		b2Vec2 edgePrevious = b2Normalize( b2Sub( proxy.points[previous], proxy.points[indices[0]] ) );
		b2Vec2 edgeNext = b2Normalize( b2Sub( proxy.points[next], proxy.points[indices[0]] ) );
		indices[1] = b2Dot( local.normal, edgePrevious ) < b2Dot( local.normal, edgeNext ) ? previous : next;
	}
	manifold.normal = b2RotateVector( transformA.q, plane.normal );
	for ( int i = 0; i < 2 && indices[i] != -1; ++i )
	{
		b2Vec2 vertex = proxy.points[indices[i]];
		float separation = b2PlaneSeparation( local, vertex ) - proxy.radius;
		if ( separation > speculativeDistance )
		{
			continue;
		}
		b2ManifoldPoint* point = manifold.points + manifold.pointCount++;
		b2Vec2 midpoint = b2MulAdd( vertex, -proxy.radius - 0.5f * separation, local.normal );
		point->anchorB = b2RotateVector( transformB.q, midpoint );
		point->anchorA = b2Add( point->anchorB, b2Sub( transformB.p, transformA.p ) );
		point->separation = separation;
		point->id = (uint16_t)indices[i];
	}
	return manifold;
}

b2CastOutput b2HalfSpace_Cast( b2Plane plane, b2HalfSpaceProxy proxy, b2Vec2 translation, float maxFraction )
{
	b2CastOutput output = { 0 };
	int index = b2HalfSpace_Support( plane, proxy );
	float separation = b2PlaneSeparation( plane, proxy.points[index] ) - proxy.radius;
	float approach = -b2Dot( plane.normal, translation );
	if ( separation < 0 || approach <= 0 || separation > maxFraction * approach )
	{
		return output;
	}
	output.hit = true;
	output.fraction = separation / approach;
	output.normal = plane.normal;
	output.point = b2MulAdd( b2MulAdd( proxy.points[index], -proxy.radius, plane.normal ), output.fraction, translation );
	return output;
}

b2CastOutput b2HalfSpace_RayCast( b2Plane plane, const b2RayCastInput* input )
{
	b2HalfSpaceProxy proxy = { &input->origin, 1, 0 };
	return b2HalfSpace_Cast( plane, proxy, input->translation, input->maxFraction );
}

// For normalized linear interpolation, angular speed peaks halfway through the
// sweep and is |sin(angle)| / ((1 + cos(angle)) / 2).
static float b2HalfSpace_AngularBound( const b2Sweep* sweep )
{
	float dot = sweep->q1.c * sweep->q2.c + sweep->q1.s * sweep->q2.s;
	float cross = sweep->q1.c * sweep->q2.s - sweep->q1.s * sweep->q2.c;
	return dot > -0.999999f ? 2.0f * fabsf( cross ) / ( 1.0f + dot ) : FLT_MAX;
}

b2TOIOutput b2HalfSpace_TimeOfImpact( b2Plane plane, const b2Sweep* sweepA, b2HalfSpaceProxy proxy,
	const b2Sweep* sweepB, float maxFraction, float tolerance )
{
	B2_ASSERT( tolerance > 0 && maxFraction >= 0 && maxFraction <= 1 );
	b2TOIOutput output = { b2_toiStateFailed, 0 };
	float separation = b2HalfSpace_Separation( plane, b2GetSweepTransform( sweepA, 0 ), proxy, b2GetSweepTransform( sweepB, 0 ) );
	if ( separation < 0 )
	{
		output.state = b2_toiStateOverlapped;
		return output;
	}
	b2Vec2 relative0 = b2Sub( sweepB->c1, sweepA->c1 ), relative1 = b2Sub( sweepB->c2, sweepA->c2 );
	float radius = 0;
	for ( int i = 0; i < proxy.count; ++i )
	{
		radius = fmaxf( radius, b2Distance( proxy.points[i], sweepB->localCenter ) );
	}
	float angularA = b2HalfSpace_AngularBound( sweepA ), angularB = b2HalfSpace_AngularBound( sweepB );
	if ( angularA == FLT_MAX || angularB == FLT_MAX )
	{
		return output;
	}
	// The A-local center term has constant projection on A's rotating normal.
	// All changing terms are bounded using relative centers and B's local radius.
	float rate = b2Distance( relative0, relative1 ) + angularA * ( fmaxf( b2Length( relative0 ), b2Length( relative1 ) ) + radius ) + angularB * radius;
	if ( !b2IsValidFloat( rate ) )
	{
		return output;
	}
	for ( int iteration = 0; iteration < 256; ++iteration )
	{
		if ( separation <= tolerance )
		{
			output.state = b2_toiStateHit;
			return output;
		}
		if ( rate == 0 || output.fraction == maxFraction )
		{
			output.state = b2_toiStateSeparated;
			output.fraction = maxFraction;
			return output;
		}
		float next = fminf( maxFraction, output.fraction + ( separation - 0.5f * tolerance ) / rate );
		if ( next <= output.fraction )
		{
			return output;
		}
		output.fraction = next;
		separation = b2HalfSpace_Separation( plane, b2GetSweepTransform( sweepA, next ), proxy, b2GetSweepTransform( sweepB, next ) );
	}
	return output;
}
