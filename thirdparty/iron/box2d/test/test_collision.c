// SPDX-FileCopyrightText: 2025 Erin Catto
// SPDX-License-Identifier: MIT

#include "aabb.h"
#include "half_space.h"
#include "shape.h"
#include "test_macros.h"

#include "box2d/collision.h"
#include "box2d/math_functions.h"

#include <float.h>
#include <math.h>

// Non-static collide helper (defined in manifold.c) for cross-checking the
// half-space manifold against polygon-polygon collision in world space.
b2LocalManifold b2CollidePolygons( const b2Polygon* polygonA, const b2Polygon* polygonB, b2Transform xf );

static int AABBTest( void )
{
	b2AABB a;
	a.lowerBound = (b2Vec2){ -1.0f, -1.0f };
	a.upperBound = (b2Vec2){ -2.0f, -2.0f };

	ENSURE( b2IsValidAABB( a ) == false );

	a.upperBound = (b2Vec2){ 1.0f, 1.0f };
	ENSURE( b2IsValidAABB( a ) == true );

	b2AABB b = { { 2.0f, 2.0f }, { 4.0f, 4.0f } };
	ENSURE( b2AABB_Overlaps( a, b ) == false );
	ENSURE( b2AABB_Contains( a, b ) == false );

	return 0;
}

static int AABBRayCastTest( void )
{
	// Test AABB centered at origin with bounds [-1, -1] to [1, 1]
	b2AABB aabb = { { -1.0f, -1.0f }, { 1.0f, 1.0f } };

	// Test 1: Ray hits AABB from left side
	{
		b2Vec2 p1 = { -3.0f, 0.0f };
		b2Vec2 p2 = { 3.0f, 0.0f };
		b2CastOutput output = b2AABB_RayCast( aabb, p1, p2 );

		ENSURE( output.hit == true );
		ENSURE_SMALL( output.fraction - 1.0f / 3.0f, FLT_EPSILON );
		ENSURE_SMALL( output.normal.x + 1.0f, FLT_EPSILON );
		ENSURE_SMALL( output.normal.y, FLT_EPSILON );
		ENSURE_SMALL( output.point.x + 1.0f, FLT_EPSILON );
		ENSURE_SMALL( output.point.y, FLT_EPSILON );
	}

	// Test 2: Ray hits AABB from right side
	{
		b2Vec2 p1 = { 3.0f, 0.0f };
		b2Vec2 p2 = { -3.0f, 0.0f };
		b2CastOutput output = b2AABB_RayCast( aabb, p1, p2 );

		ENSURE( output.hit == true );
		ENSURE_SMALL( output.fraction - 1.0f / 3.0f, FLT_EPSILON );
		ENSURE_SMALL( output.normal.x - 1.0f, FLT_EPSILON );
		ENSURE_SMALL( output.normal.y, FLT_EPSILON );
		ENSURE_SMALL( output.point.x - 1.0f, FLT_EPSILON );
		ENSURE_SMALL( output.point.y, FLT_EPSILON );
	}

	// Test 3: Ray hits AABB from bottom
	{
		b2Vec2 p1 = { 0.0f, -3.0f };
		b2Vec2 p2 = { 0.0f, 3.0f };
		b2CastOutput output = b2AABB_RayCast( aabb, p1, p2 );

		ENSURE( output.hit == true );
		ENSURE_SMALL( output.fraction - 1.0f / 3.0f, FLT_EPSILON );
		ENSURE_SMALL( output.normal.x, FLT_EPSILON );
		ENSURE_SMALL( output.normal.y + 1.0f, FLT_EPSILON );
		ENSURE_SMALL( output.point.x, FLT_EPSILON );
		ENSURE_SMALL( output.point.y + 1.0f, FLT_EPSILON );
	}

	// Test 4: Ray hits AABB from top
	{
		b2Vec2 p1 = { 0.0f, 3.0f };
		b2Vec2 p2 = { 0.0f, -3.0f };
		b2CastOutput output = b2AABB_RayCast( aabb, p1, p2 );

		ENSURE( output.hit == true );
		ENSURE_SMALL( output.fraction - 1.0f / 3.0f, FLT_EPSILON );
		ENSURE_SMALL( output.normal.x, FLT_EPSILON );
		ENSURE_SMALL( output.normal.y - 1.0f, FLT_EPSILON );
		ENSURE_SMALL( output.point.x, FLT_EPSILON );
		ENSURE_SMALL( output.point.y - 1.0f, FLT_EPSILON );
	}

	// Test 5: Ray misses AABB completely (parallel to x-axis)
	{
		b2Vec2 p1 = { -3.0f, 2.0f };
		b2Vec2 p2 = { 3.0f, 2.0f };
		b2CastOutput output = b2AABB_RayCast( aabb, p1, p2 );

		ENSURE( output.hit == false );
	}

	// Test 6: Ray misses AABB completely (parallel to y-axis)
	{
		b2Vec2 p1 = { 2.0f, -3.0f };
		b2Vec2 p2 = { 2.0f, 3.0f };
		b2CastOutput output = b2AABB_RayCast( aabb, p1, p2 );

		ENSURE( output.hit == false );
	}

	// Test 7: Ray starts inside AABB
	{
		b2Vec2 p1 = { 0.0f, 0.0f };
		b2Vec2 p2 = { 2.0f, 0.0f };
		b2CastOutput output = b2AABB_RayCast( aabb, p1, p2 );

		ENSURE( output.hit == false );
	}

	// Test 8: Ray hits corner of AABB (diagonal ray)
	{
		b2Vec2 p1 = { -2.0f, -2.0f };
		b2Vec2 p2 = { 2.0f, 2.0f };
		b2CastOutput output = b2AABB_RayCast( aabb, p1, p2 );

		ENSURE( output.hit == true );
		ENSURE_SMALL( output.fraction - 0.25f, FLT_EPSILON );
		// Normal should be either (-1, 0) or (0, -1) depending on which edge is hit first
		ENSURE( ( output.normal.x == -1.0f && output.normal.y == 0.0f ) ||
				( output.normal.x == 0.0f && output.normal.y == -1.0f ) );
	}

	// Test 9: Ray parallel to AABB edge but outside
	{
		b2Vec2 p1 = { -2.0f, 1.5f };
		b2Vec2 p2 = { 2.0f, 1.5f };
		b2CastOutput output = b2AABB_RayCast( aabb, p1, p2 );

		ENSURE( output.hit == false );
	}

	// Test 10: Ray parallel to AABB edge and exactly on boundary
	{
		b2Vec2 p1 = { -2.0f, 1.0f };
		b2Vec2 p2 = { 2.0f, 1.0f };
		b2CastOutput output = b2AABB_RayCast( aabb, p1, p2 );

		ENSURE( output.hit == true );
		ENSURE_SMALL( output.fraction - 0.25f, FLT_EPSILON );
		ENSURE_SMALL( output.normal.x + 1.0f, FLT_EPSILON );
		ENSURE_SMALL( output.normal.y, FLT_EPSILON );
	}

	// Test 11: Very short ray that doesn't reach AABB
	{
		b2Vec2 p1 = { -3.0f, 0.0f };
		b2Vec2 p2 = { -2.5f, 0.0f };
		b2CastOutput output = b2AABB_RayCast( aabb, p1, p2 );

		ENSURE( output.hit == false );
	}

	// Test 12: Zero-length ray (degenerate case)
	{
		b2Vec2 p1 = { 0.0f, 0.0f };
		b2Vec2 p2 = { 0.0f, 0.0f };
		b2CastOutput output = b2AABB_RayCast( aabb, p1, p2 );

		ENSURE( output.hit == false );
	}

	// Test 13: Ray hits AABB at exact boundary condition (t = 1.0)
	{
		b2Vec2 p1 = { -2.0f, 0.0f };
		b2Vec2 p2 = { -1.0f, 0.0f };
		b2CastOutput output = b2AABB_RayCast( aabb, p1, p2 );

		ENSURE( output.hit == true );
		ENSURE_SMALL( output.fraction - 1.0f, FLT_EPSILON );
		ENSURE_SMALL( output.normal.x + 1.0f, FLT_EPSILON );
		ENSURE_SMALL( output.normal.y, FLT_EPSILON );
	}

	// Test 14: Different AABB position (not centered at origin)
	{
		b2AABB offsetAABB = { { 2.0f, 3.0f }, { 4.0f, 5.0f } };
		b2Vec2 p1 = { 0.0f, 4.0f };
		b2Vec2 p2 = { 6.0f, 4.0f };
		b2CastOutput output = b2AABB_RayCast( offsetAABB, p1, p2 );

		ENSURE( output.hit == true );
		ENSURE_SMALL( output.fraction - 1.0f / 3.0f, FLT_EPSILON );
		ENSURE_SMALL( output.normal.x + 1.0f, FLT_EPSILON );
		ENSURE_SMALL( output.normal.y, FLT_EPSILON );
		ENSURE_SMALL( output.point.x - 2.0f, FLT_EPSILON );
		ENSURE_SMALL( output.point.y - 4.0f, FLT_EPSILON );
	}

	return 0;
}

// The narrow phase differences the two world positions in double then works in frame A, so a
// manifold far from the origin must match the same manifold at the origin. Float loses this past
// ~1e7 m where the ULP grows larger than the overlap, which is the whole point of large world mode.
static int LargeWorldManifoldTest( void )
{
	b2Polygon boxA = b2MakeBox( 0.5f, 0.5f );
	b2Polygon boxB = b2MakeBox( 0.5f, 0.5f );

	// Centers 0.9 apart so the boxes overlap by 0.1 along x
	b2Vec2 sep = { 0.9f, 0.0f };

	b2WorldTransform xfAo = b2WorldTransform_identity;
	b2WorldTransform xfBo = { b2OffsetPos( b2Pos_zero, sep ), b2Rot_identity };
	b2LocalManifold mOrigin = b2CollidePolygons( &boxA, &boxB, b2InvMulWorldTransforms( xfAo, xfBo ) );

	ENSURE( mOrigin.pointCount == 2 );
	ENSURE_SMALL( mOrigin.points[0].separation + 0.1f, 0.01f );
	ENSURE_SMALL( mOrigin.points[1].separation + 0.1f, 0.01f );

#if defined( BOX2D_DOUBLE_PRECISION )
	// Same relative configuration shifted far from the origin. The relative pose differences the
	// world positions in double, so in double the frame A manifold is preserved to float precision.
	// In float it would collapse since the offset is below the ULP.
	b2Pos base = b2OffsetPos( b2Pos_zero, ( b2Vec2 ){ 1.0e7f, 1.0e7f } );
	b2WorldTransform xfAl = { base, b2Rot_identity };
	b2WorldTransform xfBl = { b2OffsetPos( base, sep ), b2Rot_identity };
	b2LocalManifold mLarge = b2CollidePolygons( &boxA, &boxB, b2InvMulWorldTransforms( xfAl, xfBl ) );

	ENSURE( mLarge.pointCount == mOrigin.pointCount );
	ENSURE_SMALL( mLarge.normal.x - mOrigin.normal.x, 1e-4f );
	ENSURE_SMALL( mLarge.normal.y - mOrigin.normal.y, 1e-4f );
	for ( int i = 0; i < mLarge.pointCount; ++i )
	{
		ENSURE_SMALL( mLarge.points[i].separation - mOrigin.points[i].separation, 1e-4f );
		ENSURE_SMALL( mLarge.points[i].point.x - mOrigin.points[i].point.x, 1e-4f );
		ENSURE_SMALL( mLarge.points[i].point.y - mOrigin.points[i].point.y, 1e-4f );
	}
#endif

	return 0;
}

// Broad-phase AABBs are built in double and narrowed to float with directed outward rounding, so a
// shape and its speculative margin stay inside their box far from the origin. A float build would
// round the extent away into the ULP (~1 m at 1e7) and clip the shape out of its own box.
static int LargeWorldAABBTest( void )
{
	// Rounded box: 0.5 half extents plus 0.1 radius, so the tight extent is 0.6 each way
	b2Polygon box = b2MakeRoundedBox( 0.5f, 0.5f, 0.1f );

	b2AABB aabbOrigin = b2ComputePolygonBounds( &box, b2WorldTransform_identity );
	ENSURE_SMALL( aabbOrigin.lowerBound.x + 0.6f, FLT_EPSILON );
	ENSURE_SMALL( aabbOrigin.lowerBound.y + 0.6f, FLT_EPSILON );
	ENSURE_SMALL( aabbOrigin.upperBound.x - 0.6f, FLT_EPSILON );
	ENSURE_SMALL( aabbOrigin.upperBound.y - 0.6f, FLT_EPSILON );

#if defined( BOX2D_DOUBLE_PRECISION )
	double d = 1.0e7;
	b2WorldTransform xfLarge = { { d, d }, b2Rot_identity };

	// Tight world AABB still contains the 0.6 m extent
	b2AABB tight = b2ComputePolygonBounds( &box, xfLarge );
	ENSURE( (double)tight.lowerBound.x <= d - 0.6 );
	ENSURE( (double)tight.lowerBound.y <= d - 0.6 );
	ENSURE( (double)tight.upperBound.x >= d + 0.6 );
	ENSURE( (double)tight.upperBound.y >= d + 0.6 );

	// The fat helper folds the extra into the double step before the single outward rounding, so a
	// margin smaller than a float ULP at this range survives instead of becoming a no-op subtract.
	float extra = 0.05f;
	b2Shape shape = { 0 };
	shape.type = b2_polygonShape;
	shape.polygon = box;
	b2AABB fat = b2ComputeFatShapeAABB( &shape, xfLarge, extra );
	ENSURE( (double)fat.lowerBound.x <= d - 0.6 - (double)extra );
	ENSURE( (double)fat.lowerBound.y <= d - 0.6 - (double)extra );
	ENSURE( (double)fat.upperBound.x >= d + 0.6 + (double)extra );
	ENSURE( (double)fat.upperBound.y >= d + 0.6 + (double)extra );
#endif

	return 0;
}


static int HalfSpaceContactTest( void )
{
	b2Plane plane = { { 0, 2 }, 4 };
	ENSURE( b2HalfSpace_Normalize( &plane ) );
	ENSURE( plane.normal.y == 1 && plane.offset == 2 );
	b2Plane invalid = { { 0, 0 }, 4 };
	ENSURE( !b2HalfSpace_Normalize( &invalid ) && invalid.offset == 4 );
	invalid.normal.x = INFINITY;
	ENSURE( !b2HalfSpace_Normalize( &invalid ) );
	plane.offset = 0;
	b2Vec2 center = { 0, 0 };
	b2HalfSpaceProxy circle = { &center, 1, 1 };
	for ( int i = 0; i < 3; ++i )
	{
		b2Transform xf = { { i == 0 ? 0 : i == 1 ? 20000 : -20000, -10000 }, b2Rot_identity };
		b2Manifold manifold = b2HalfSpace_Manifold( plane, b2Transform_identity, circle, xf, 0.02f );
		ENSURE( manifold.pointCount == 1 && manifold.normal.y == 1 );
		ENSURE( manifold.points[0].separation == -10001 );
		// Anchors are world-oriented offsets from the center of mass.
		b2Vec2 pw = b2Add( xf.p, manifold.points[0].anchorB );
		ENSURE( pw.x == xf.p.x && pw.y == -5000.5f );
	}
	b2Transform xf = { { 0, 1.01f }, b2Rot_identity };
	ENSURE( b2HalfSpace_Manifold( plane, b2Transform_identity, circle, xf, 0 ).pointCount == 0 );
	ENSURE( b2HalfSpace_Manifold( plane, b2Transform_identity, circle, xf, 0.02f ).pointCount == 1 );

	for ( int step = -1; step <= 1; ++step )
	{
		b2Polygon floor = b2MakeBox( 1000, 1000 ), box = b2MakeBox( 1, 1 );
		box.radius = 0.05f;
		b2Transform floorXf = { { 0, -1000 }, b2Rot_identity };
		xf = (b2Transform){ { 0, 0.9f }, b2MakeRot( step * 0.01f ) };
		b2HalfSpaceProxy proxy = { box.vertices, box.count, box.radius };
		b2Transform rel = b2InvMulTransforms( floorXf, xf );
		b2LocalManifold expectedLocal = b2CollidePolygons( &floor, &box, rel );
		ENSURE( expectedLocal.pointCount == 2 );
		b2Manifold actual = b2HalfSpace_Manifold( plane, b2Transform_identity, proxy, xf, 0.02f );
		ENSURE( actual.pointCount == 2 );
		ENSURE( b2Distance( actual.normal, b2RotateVector( floorXf.q, expectedLocal.normal ) ) < 1e-5f );
		for ( int i = 0; i < 2; ++i )
		{
			b2Vec2 aw = b2Add( xf.p, actual.points[i].anchorB );
			int j = b2Distance( aw, b2TransformPoint( floorXf, expectedLocal.points[0].point ) ) <
						b2Distance( aw, b2TransformPoint( floorXf, expectedLocal.points[1].point ) )
						? 0
						: 1;
			b2Vec2 ew = b2TransformPoint( floorXf, expectedLocal.points[j].point );
			ENSURE( b2Distance( aw, ew ) < 2e-4f );
			ENSURE( fabsf( actual.points[i].separation - expectedLocal.points[j].separation ) < 2e-4f );
		}
		// A shared rotated/translated frame must retain separation and local
		// anchors even when world-space contact coordinates lose precision.
		b2Transform common = { { 40000, -20000 }, b2MakeRot( 0.7f ) };
		b2Transform moved = b2MulTransforms( common, xf );
		b2Manifold transformed = b2HalfSpace_Manifold( plane, common, proxy, moved, 0.02f );
		ENSURE( transformed.pointCount == 2 );
		for ( int i = 0; i < 2; ++i )
		{
			ENSURE( fabsf( transformed.points[i].separation - actual.points[i].separation ) < 0.005f );
			ENSURE( b2Distance( transformed.points[i].anchorB, b2RotateVector( common.q, actual.points[i].anchorB ) ) < 0.005f );
		}
	}
	return 0;
}

static int HalfSpaceCastTest( void )
{
	b2Plane plane = { { 0, 1 }, 3 };
	b2RayCastInput ray = { { 20000, 13 }, { 10000, -20 }, 1 };
	b2CastOutput hit = b2HalfSpace_RayCast( plane, &ray );
	ENSURE( hit.hit && hit.fraction == 0.5f && hit.point.x == 25000 && hit.point.y == 3 );
	ray.maxFraction = 0.49f;
	ENSURE( !b2HalfSpace_RayCast( plane, &ray ).hit );
	ray.maxFraction = 1;
	ray.translation.y = 0;
	ENSURE( !b2HalfSpace_RayCast( plane, &ray ).hit );
	ray.translation.y = 20;
	ENSURE( !b2HalfSpace_RayCast( plane, &ray ).hit );
	ray.origin.y = -10000;
	ENSURE( !b2HalfSpace_RayCast( plane, &ray ).hit );
	ray.translation.y = -20000;
	ENSURE( !b2HalfSpace_RayCast( plane, &ray ).hit );

	// Vary the entire hull, rounded radius, gap, tangential offset, and speed.
	// Independent support projection predicts the exact entry fraction.
	for ( int seed = 0; seed < 2000; ++seed )
	{
		b2Vec2 vertices[128];
		int count = 3 + seed % 126;
		float radius = (seed % 7) * 0.1f;
		float gap = 2 + (seed % 13) * 0.13f;
		float minimum = FLT_MAX;
		for ( int i = 0; i < count; ++i )
		{
			float angle = 2 * B2_PI * i / count + seed * 0.07f;
			vertices[i] = (b2Vec2){ (seed % 2 ? -20000 : 20000) + 2 * cosf( angle ), 2 * sinf( angle ) };
			minimum = fminf( minimum, vertices[i].y );
		}
		for ( int i = 0; i < count; ++i ) vertices[i].y += plane.offset + gap + radius - minimum;
		b2HalfSpaceProxy proxy = { vertices, count, radius };
		float speed = 20 + seed;
		hit = b2HalfSpace_Cast( plane, proxy, (b2Vec2){ 10000, -speed }, 1 );
		ENSURE( hit.hit && fabsf( hit.fraction - gap / speed ) < 1e-5f );
		ENSURE( fabsf( hit.point.y - plane.offset ) < 1e-5f );
		ENSURE( !b2HalfSpace_Cast( plane, proxy, (b2Vec2){ 10000, -speed }, 0.9f * gap / speed ).hit );
		float separation = b2HalfSpace_Separation( plane, b2Transform_identity, proxy, b2Transform_identity );
		ENSURE( fabsf( separation - gap ) < 1e-5f );
	}
	return 0;
}

static int HalfSpaceTimeOfImpactTest( void )
{
	b2Plane plane = { { 0, 1 }, 0 };
	b2Sweep stationary = { { 0, 0 }, { 0, 0 }, { 0, 0 }, { 1, 0 }, { 1, 0 } };
	b2Sweep moving = stationary;
	moving.c1 = (b2Vec2){ 20000, 10 };
	moving.c2 = (b2Vec2){ 20000, -10 };
	b2Vec2 center = { 0, 0 };
	b2HalfSpaceProxy circle = { &center, 1, 1 };
	b2TOIOutput toi = b2HalfSpace_TimeOfImpact( plane, &stationary, circle, &moving, 1, 0.0001f );
	ENSURE( toi.state == b2_toiStateHit && fabsf( toi.fraction - 0.45f ) < 1e-5f );
	toi = b2HalfSpace_TimeOfImpact( plane, &stationary, circle, &moving, 0.4f, 0.0001f );
	ENSURE( toi.state == b2_toiStateSeparated );
	moving.c1.y = -10;
	toi = b2HalfSpace_TimeOfImpact( plane, &stationary, circle, &moving, 1, 0.0001f );
	ENSURE( toi.state == b2_toiStateOverlapped && toi.fraction == 0 );
	moving.c1.y = moving.c2.y = 10;
	b2Sweep movingPlane = stationary;
	movingPlane.c2.y = 20;
	toi = b2HalfSpace_TimeOfImpact( plane, &movingPlane, circle, &moving, 1, 0.0001f );
	ENSURE( toi.state == b2_toiStateHit && fabsf( toi.fraction - 0.45f ) < 1e-5f );

	// Off-center local geometry and centers of mass must not change the sweep
	// of a circle whose center coincides with its center of mass.
	b2Vec2 offsetCenter = { 2, 3 };
	b2HalfSpaceProxy offsetCircle = { &offsetCenter, 1, 1 };
	b2Sweep offsetMoving = stationary, offsetPlane = stationary;
	offsetMoving.localCenter = offsetCenter;
	offsetMoving.c1 = (b2Vec2){ 20000, 10 };
	offsetMoving.c2 = (b2Vec2){ 20000, -10 };
	offsetMoving.q1 = b2MakeRot( -0.7f );
	offsetMoving.q2 = b2MakeRot( 0.7f );
	offsetPlane.localCenter = offsetPlane.c1 = offsetPlane.c2 = (b2Vec2){ 3, -4 };
	toi = b2HalfSpace_TimeOfImpact( plane, &offsetPlane, offsetCircle, &offsetMoving, 1, 0.0001f );
	ENSURE( toi.state == b2_toiStateHit && fabsf( toi.fraction - 0.45f ) < 1e-5f );
	// An undefined antipodal normalized interpolation cannot prove separation.
	offsetMoving.q1 = b2Rot_identity;
	offsetMoving.q2 = (b2Rot){ -1, 0 };
	toi = b2HalfSpace_TimeOfImpact( plane, &offsetPlane, offsetCircle, &offsetMoving, 1, 0.0001f );
	ENSURE( toi.state == b2_toiStateFailed );

	// Both endpoints are clear, but a rotating capsule crosses in between.
	b2Vec2 endpoints[2] = { { -2, 0 }, { 2, 0 } };
	b2HalfSpaceProxy capsule = { endpoints, 2, 0.1f };
	moving.c1 = moving.c2 = (b2Vec2){ 0, 1.9f };
	moving.q1 = b2MakeRot( B2_PI / 3 );
	moving.q2 = b2MakeRot( 2 * B2_PI / 3 );
	ENSURE( b2HalfSpace_Separation( plane, b2Transform_identity, capsule, b2GetSweepTransform( &moving, 0 ) ) > 0 );
	ENSURE( b2HalfSpace_Separation( plane, b2Transform_identity, capsule, b2GetSweepTransform( &moving, 1 ) ) > 0 );
	toi = b2HalfSpace_TimeOfImpact( plane, &stationary, capsule, &moving, 1, 0.0001f );
	ENSURE( toi.state == b2_toiStateHit && toi.fraction > 0 && toi.fraction < 0.5f );
	float distance = b2HalfSpace_Separation( plane, b2Transform_identity, capsule, b2GetSweepTransform( &moving, toi.fraction ) );
	ENSURE( distance >= -1e-5f && distance <= 0.00011f );
	ENSURE( b2HalfSpace_Separation( plane, b2Transform_identity, capsule, b2GetSweepTransform( &moving, toi.fraction - 0.01f ) ) > 0.001f );

	// Rotation of the unbounded plane can also produce an intermediate hit.
	plane.offset = -1.9f;
	circle.radius = 0.05f;
	movingPlane = stationary;
	movingPlane.q1 = moving.q1;
	movingPlane.q2 = moving.q2;
	moving = stationary;
	moving.c1 = moving.c2 = (b2Vec2){ 2, 0 };
	ENSURE( b2HalfSpace_Separation( plane, b2GetSweepTransform( &movingPlane, 0 ), circle, b2GetSweepTransform( &moving, 0 ) ) > 0 );
	ENSURE( b2HalfSpace_Separation( plane, b2GetSweepTransform( &movingPlane, 1 ), circle, b2GetSweepTransform( &moving, 1 ) ) > 0 );
	toi = b2HalfSpace_TimeOfImpact( plane, &movingPlane, circle, &moving, 1, 0.0001f );
	ENSURE( toi.state == b2_toiStateHit && toi.fraction > 0 && toi.fraction < 0.5f );
	distance = b2HalfSpace_Separation( plane, b2GetSweepTransform( &movingPlane, toi.fraction ), circle, b2GetSweepTransform( &moving, toi.fraction ) );
	ENSURE( distance >= -1e-5f && distance <= 0.00011f );
	ENSURE( b2HalfSpace_Separation( plane, b2GetSweepTransform( &movingPlane, toi.fraction - 0.01f ), circle, b2GetSweepTransform( &moving, 0 ) ) > 0.001f );
	return 0;
}
int CollisionTest( void )
{
	RUN_SUBTEST( AABBTest );
	RUN_SUBTEST( AABBRayCastTest );
	RUN_SUBTEST( LargeWorldManifoldTest );
	RUN_SUBTEST( LargeWorldAABBTest );
	RUN_SUBTEST( HalfSpaceContactTest );
	RUN_SUBTEST( HalfSpaceCastTest );
	RUN_SUBTEST( HalfSpaceTimeOfImpactTest );

	return 0;
}
