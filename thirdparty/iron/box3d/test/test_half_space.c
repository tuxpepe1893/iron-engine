#include "half_space.h"
#include "test_macros.h"

#include "box3d/box3d.h"
#include "box3d/collision.h"
#include "box3d/math_functions.h"

#include <float.h>
#include <math.h>
#include <string.h>

static int HalfSpaceContactTest( void )
{
	b3Plane plane = { { 0, 2, 0 }, 4 };
	ENSURE( b3HalfSpace_Normalize( &plane ) );
	ENSURE( plane.normal.y == 1 && plane.offset == 2 );
	b3Plane invalid = { { 0, 0, 0 }, 1 };
	ENSURE( !b3HalfSpace_Normalize( &invalid ) );
	invalid = (b3Plane){ { 0, 1, 0 }, INFINITY };
	ENSURE( !b3HalfSpace_Normalize( &invalid ) );
	b3Vec3 center = { 20000, 2.25f, -30000 };
	b3ShapeProxy sphere = { &center, 1, 0.5f };
	ENSURE_SMALL( b3HalfSpace_Separation( plane, b3Transform_identity, sphere ) + 0.25f, 1e-6f );
	b3LocalManifoldPoint points[4];
	b3LocalManifold manifold = { 0 };
	manifold.points = points;
	b3HalfSpace_Manifold( &manifold, 4, plane, b3Transform_identity, sphere, 0.02f );
	ENSURE( manifold.pointCount == 1 && manifold.normal.y == 1 );
	ENSURE_SMALL( points[0].separation + 0.25f, 1e-6f );
	ENSURE_SMALL( points[0].point.y - 1.875f, 1e-6f );
	center.y = -10000;
	ENSURE( b3HalfSpace_Separation( plane, b3Transform_identity, sphere ) < -10000 );
	b3Vec3 capsule[2] = { { -2, 2.25f, 0 }, { 2, 2.25f, 0 } };
	b3ShapeProxy proxy = { capsule, 2, 0.5f };
	b3HalfSpace_Manifold( &manifold, 4, plane, b3Transform_identity, proxy, 0.02f );
	ENSURE( manifold.pointCount == 2 );
	ENSURE_SMALL( b3Distance( points[0].point, points[1].point ) - 4, 1e-6f );
	b3Vec3 box[8];
	for ( int i = 0; i < 8; ++i )
		box[i] = (b3Vec3){ i & 1 ? 1 : -1, i & 2 ? 2 : 0, i & 4 ? 1 : -1 };
	proxy = (b3ShapeProxy){ box, 8, 0 };
	plane.offset = 0.1f;
	b3HalfSpace_Manifold( &manifold, 4, plane, b3Transform_identity, proxy, 0.02f );
	ENSURE( manifold.pointCount == 4 );
	for ( int i = 0; i < 4; ++i )
	{
		ENSURE_SMALL( points[i].separation + 0.1f, 1e-6f );
		ENSURE_SMALL( points[i].point.y - 0.05f, 1e-6f );
		for ( int j = 0; j < i; ++j )
			ENSURE( points[i].pair.index1 != points[j].pair.index1 );
	}
	b3Transform tilted = { { 0, 0, 0 }, b3MakeQuatFromAxisAngle( (b3Vec3){ 0, 0, 1 }, 0.01f ) };
	b3HalfSpace_Manifold( &manifold, 4, plane, tilted, proxy, 0.02f );
	ENSURE( manifold.pointCount == 4 );
	ENSURE( points[0].separation < -0.109f );
	b3LocalManifoldPoint repeat[4];
	memcpy( repeat, points, sizeof( points ) );
	b3HalfSpace_Manifold( &manifold, 4, plane, tilted, proxy, 0.02f );
	ENSURE( memcmp( points, repeat, sizeof( points ) ) == 0 );
	b3HalfSpace_Manifold( &manifold, 1, plane, tilted, proxy, 0.02f );
	ENSURE( manifold.pointCount == 1 && points[0].separation < -0.109f );
	b3HalfSpace_Manifold( &manifold, 0, plane, tilted, proxy, 0.02f );
	ENSURE( manifold.pointCount == 0 );
	// Full-size native hulls retain a broad four-point patch without truncation.
	b3Vec3 ring[B3_MAX_SHAPE_CAST_POINTS];
	for ( int i = 0; i < B3_MAX_SHAPE_CAST_POINTS; ++i )
	{
		float angle = 2 * B3_PI * i / B3_MAX_SHAPE_CAST_POINTS;
		ring[i] = (b3Vec3){ 10 * cosf( angle ), 0, 10 * sinf( angle ) };
	}
	proxy = (b3ShapeProxy){ ring, B3_MAX_SHAPE_CAST_POINTS, 0 };
	b3HalfSpace_Manifold( &manifold, 4, plane, b3Transform_identity, proxy, 0.02f );
	ENSURE( manifold.pointCount == 4 );
	for ( int i = 0; i < 4; ++i )
	{
		ENSURE_SMALL( points[i].separation + 0.1f, 1e-6f );
		for ( int j = 0; j < i; ++j )
			ENSURE( b3Distance( points[i].point, points[j].point ) > 10 );
	}
	// Evaluate in the finite shape's frame, with relative transforms supplied by
	// the world, rather than projecting large absolute world coordinates.
	b3Vec3 localCenter = { 0, 0, 0 };
	sphere = (b3ShapeProxy){ &localCenter, 1, 0.5f };
	b3Transform far = { { 20000, 0.25f, -30000 }, b3MakeQuatFromAxisAngle( (b3Vec3){ 1, 0, 0 }, 0.6f ) };
	ENSURE_SMALL( b3HalfSpace_Separation( plane, far, sphere ) + 0.35f, 1e-6f );
	return 0;
}

static uint32_t halfSpaceSeed = 0x53E2C190;
static float HalfSpaceRandom( void )
{
	halfSpaceSeed = 1664525 * halfSpaceSeed + 1013904223;
	return ( halfSpaceSeed >> 8 ) * ( 1.0f / 16777216.0f );
}

static int HalfSpaceCastTest( void )
{
	b3Plane plane = { { 0, 1, 0 }, 0 };
	b3Vec3 point = { 20000, 10, -30000 };
	b3ShapeProxy proxy = { &point, 1, 1 };
	b3CastOutput hit = b3HalfSpace_Cast( plane, proxy, (b3Vec3){ 5, -20, 0 }, 1 );
	ENSURE( hit.hit && fabsf( hit.fraction - 0.45f ) < 1e-6f );
	ENSURE_SMALL( hit.point.y, 1e-6f );
	ENSURE( hit.normal.y == 1 && hit.childIndex == -1 && hit.triangleIndex == -1 );
	ENSURE( !b3HalfSpace_Cast( plane, proxy, (b3Vec3){ 0, -20, 0 }, 0.4f ).hit );
	ENSURE( !b3HalfSpace_Cast( plane, proxy, (b3Vec3){ 20, 0, 0 }, 1 ).hit );
	ENSURE( !b3HalfSpace_Cast( plane, proxy, (b3Vec3){ 0, 20, 0 }, 1 ).hit );
	point.y = -10;
	ENSURE( !b3HalfSpace_Cast( plane, proxy, (b3Vec3){ 0, -20, 0 }, 1 ).hit );
	point.y = 10;
	b3RayCastInput ray = { point, { 0, -20, 0 }, 1 };
	hit = b3HalfSpace_RayCast( plane, &ray );
	ENSURE( hit.hit && fabsf( hit.fraction - 0.5f ) < 1e-6f );
	int hitCount = 0;
	for ( int trial = 0; trial < 2000; ++trial )
	{
		b3Vec3 vertices[B3_MAX_SHAPE_CAST_POINTS];
		int count = 1 + ( trial % B3_MAX_SHAPE_CAST_POINTS );
		for ( int i = 0; i < count; ++i )
			vertices[i] = (b3Vec3){ HalfSpaceRandom() * 20 - 10, HalfSpaceRandom() * 20 - 10, HalfSpaceRandom() * 20 - 10 };
		plane = (b3Plane){ { HalfSpaceRandom() - 0.5f, HalfSpaceRandom() - 0.5f, HalfSpaceRandom() - 0.5f },
						   HalfSpaceRandom() * 10 - 5 };
		ENSURE( b3HalfSpace_Normalize( &plane ) );
		proxy = (b3ShapeProxy){ vertices, count, HalfSpaceRandom() };
		float minimum = FLT_MAX;
		for ( int i = 0; i < count; ++i )
			minimum = fminf( minimum, b3Dot( plane.normal, vertices[i] ) - plane.offset - proxy.radius );
		float shift = HalfSpaceRandom() * 12 - 2 - minimum;
		for ( int i = 0; i < count; ++i )
			vertices[i] = b3MulAdd( vertices[i], shift, plane.normal );
		b3Vec3 translation = { HalfSpaceRandom() * 40 - 20, HalfSpaceRandom() * 40 - 20, HalfSpaceRandom() * 40 - 20 };
		double separation = DBL_MAX;
		for ( int i = 0; i < count; ++i )
		{
			double d = (double)plane.normal.x * vertices[i].x + (double)plane.normal.y * vertices[i].y +
					   (double)plane.normal.z * vertices[i].z - plane.offset - proxy.radius;
			separation = fmin( separation, d );
		}
		double approach = -( (double)plane.normal.x * translation.x + (double)plane.normal.y * translation.y +
							 (double)plane.normal.z * translation.z );
		hit = b3HalfSpace_Cast( plane, proxy, translation, 1 );
		bool expected = separation >= 0 && approach > 0 && separation <= approach;
		ENSURE( hit.hit == expected );
		if ( expected )
		{
			hitCount += 1;
			ENSURE( fabs( hit.fraction - separation / approach ) < 1e-5 );
			ENSURE( fabsf( b3Dot( plane.normal, hit.point ) - plane.offset ) < 1e-4f );
		}
	}
	ENSURE( hitCount > 500 );
	return 0;
}

static int HalfSpaceTimeOfImpactTest( void )
{
	b3Plane plane = { { 0, 1, 0 }, 0 };
	b3Vec3 center = { 0, 0, 0 };
	b3ShapeProxy sphere = { &center, 1, 1 };
	b3Sweep a = { 0 }, b = { 0 };
	a.q1 = a.q2 = b.q1 = b.q2 = b3Quat_identity;
	b.c1 = (b3Vec3){ 0, 10, 0 };
	b.c2 = (b3Vec3){ 0, -10, 0 };
	b3TOIOutput hit = b3HalfSpace_TimeOfImpact( plane, &a, sphere, &b, 1, 1e-4f );
	ENSURE( hit.state == b3_toiStateHit && fabsf( hit.fraction - 0.45f ) < 1e-4f );
	ENSURE_SMALL( hit.point.y, 1e-5f );
	hit = b3HalfSpace_TimeOfImpact( plane, &a, sphere, &b, 0.4f, 1e-4f );
	ENSURE( hit.state == b3_toiStateSeparated && hit.fraction == 0.4f );
	b.c2 = b.c1;
	hit = b3HalfSpace_TimeOfImpact( plane, &a, sphere, &b, 1, 1e-4f );
	ENSURE( hit.state == b3_toiStateSeparated && hit.fraction == 1 );
	b.c1.y = b.c2.y = -1;
	ENSURE( b3HalfSpace_TimeOfImpact( plane, &a, sphere, &b, 1, 1e-4f ).state == b3_toiStateOverlapped );
	// Rotating capsule: both endpoints of the sweep are clear, but the middle
	// crosses the plane. Endpoint-only casts would incorrectly report a miss.
	b3Vec3 ends[2] = { { 0, -4, 0 }, { 0, 4, 0 } };
	b3ShapeProxy capsule = { ends, 2, 0.1f };
	b.c1 = b.c2 = (b3Vec3){ 0, 3, 0 };
	b.q1 = b3MakeQuatFromAxisAngle( (b3Vec3){ 0, 0, 1 }, -B3_PI / 3 );
	b.q2 = b3MakeQuatFromAxisAngle( (b3Vec3){ 0, 0, 1 }, B3_PI / 3 );
	hit = b3HalfSpace_TimeOfImpact( plane, &a, capsule, &b, 1, 1e-4f );
	ENSURE( hit.state == b3_toiStateHit && hit.fraction > 0 && hit.fraction < 0.5f );
	b3Quat rotation = b3NLerp( b.q1, b.q2, hit.fraction );
	float expectedDistance = 3 - 4 * fabsf( 1 - 2 * rotation.v.z * rotation.v.z ) - 0.1f;
	ENSURE( fabsf( expectedDistance ) < 2e-4f );
	// Changing only quaternion signs must not change the represented sweep.
	b.q2.v = b3Neg( b.q2.v );
	b.q2.s = -b.q2.s;
	b3TOIOutput same = b3HalfSpace_TimeOfImpact( plane, &a, capsule, &b, 1, 1e-4f );
	ENSURE( same.state == hit.state && fabsf( same.fraction - hit.fraction ) < 1e-6f );
	// The plane itself can rotate through a stationary sphere and leave it clear
	// again. The rate bound includes this motion as well as offset centers.
	plane.offset = -2.5f;
	a.q1 = b3MakeQuatFromAxisAngle( (b3Vec3){ 0, 0, 1 }, 2 * B3_PI / 3 );
	a.q2 = b3MakeQuatFromAxisAngle( (b3Vec3){ 0, 0, 1 }, 4 * B3_PI / 3 );
	b.q1 = b.q2 = b3Quat_identity;
	sphere.radius = 0.1f;
	hit = b3HalfSpace_TimeOfImpact( plane, &a, sphere, &b, 1, 1e-4f );
	ENSURE( hit.state == b3_toiStateHit && hit.fraction > 0 && hit.fraction < 0.5f );
	rotation = b3NLerp( a.q1, a.q2, hit.fraction );
	expectedDistance = 3 * ( 1 - 2 * rotation.v.z * rotation.v.z ) + 2.5f - 0.1f;
	ENSURE( fabsf( expectedDistance ) < 2e-4f );
	// Native interpolation handles a 180-degree physical rotation without an
	// antipodal quaternion singularity; opposite quaternion signs are identical.
	a.q1 = a.q2 = b3Quat_identity;
	plane.offset = 0;
	b.q1 = b3Quat_identity;
	b.q2 = (b3Quat){ { 0, 0, 0 }, -1 };
	b.c1 = (b3Vec3){ 0, 10, 0 };
	b.c2 = (b3Vec3){ 0, -10, 0 };
	hit = b3HalfSpace_TimeOfImpact( plane, &a, sphere, &b, 1, 1e-4f );
	ENSURE( hit.state == b3_toiStateHit && fabsf( hit.fraction - 0.495f ) < 1e-4f );
	// Rotation about an offset center of mass makes the shape's origin move.
	a.localCenter = (b3Vec3){ 0, 2, 0 };
	a.c1 = a.c2 = a.localCenter;
	b.localCenter = (b3Vec3){ 3, 0, 0 };
	b.c1 = b.c2 = (b3Vec3){ 0, 2.5f, 0 };
	b.q1 = b3MakeQuatFromAxisAngle( (b3Vec3){ 0, 0, 1 }, -B3_PI / 3 );
	b.q2 = b3MakeQuatFromAxisAngle( (b3Vec3){ 0, 0, 1 }, B3_PI / 3 );
	sphere.radius = 0.2f;
	hit = b3HalfSpace_TimeOfImpact( plane, &a, sphere, &b, 1, 1e-4f );
	ENSURE( hit.state == b3_toiStateHit && hit.fraction > 0.5f && hit.fraction < 1 );
	rotation = b3NLerp( b.q1, b.q2, hit.fraction );
	expectedDistance = 2.5f - 6 * rotation.v.z * rotation.s - 0.2f;
	ENSURE( fabsf( expectedDistance ) < 2e-4f );
	b3Vec3 shift = { 20000, 500, -30000 };
	a.c1 = b3Add( a.c1, shift );
	a.c2 = b3Add( a.c2, shift );
	b.c1 = b3Add( b.c1, shift );
	b.c2 = b3Add( b.c2, shift );
	same = b3HalfSpace_TimeOfImpact( plane, &a, sphere, &b, 1, 1e-4f );
	ENSURE( same.state == b3_toiStateHit && fabsf( same.fraction - hit.fraction ) < 1e-4f );
	ENSURE( fabsf( same.point.y - 500 ) < 1e-4f );
	// A small quaternion angle can round dot(q1,q2) to one while a long
	// lever arm still moves a meter. Its angular rate must not become zero.
	a = (b3Sweep){ 0 };
	a.q1 = a.q2 = b3Quat_identity;
	b.localCenter = (b3Vec3){ 100000, 0, 0 };
	b.c1 = b.c2 = (b3Vec3){ 100000, 0.5f, 0 };
	b.q1 = b3Quat_identity;
	b.q2 = (b3Quat){ { 0, 0, 5e-6f }, 1 };
	hit = b3HalfSpace_TimeOfImpact( plane, &a, sphere, &b, 1, 1e-4f );
	if ( hit.state != b3_toiStateHit || fabsf( hit.fraction - 0.3f ) >= 1e-3f )
		printf( "small-angle TOI: state=%d fraction=%.9g distance=%.9g iterations=%d qz=%.9g\n", hit.state, hit.fraction,
				hit.distance, hit.distanceIterations, b.q2.v.z );
	ENSURE( hit.state == b3_toiStateHit && fabsf( hit.fraction - 0.3f ) < 1e-3f );
	return 0;
}

typedef struct HalfSpaceQueryResult
{
	int count;
	bool stop;
	float fraction;
	b3PlaneResult plane;
} HalfSpaceQueryResult;

static bool HalfSpaceOverlapFcn( b3ShapeId id, void* context )
{
	(void)id;
	HalfSpaceQueryResult* result = context;
	result->count += 1;
	return !result->stop;
}

static float HalfSpaceCastFcn( b3ShapeId id, b3Pos point, b3Vec3 normal, float fraction, uint64_t material, int triangle,
							   int child, void* context )
{
	(void)id;
	(void)point;
	(void)normal;
	(void)material;
	(void)triangle;
	(void)child;
	HalfSpaceQueryResult* result = context;
	result->count += 1;
	result->fraction = fraction;
	return result->stop ? 0.0f : fraction;
}

static bool HalfSpaceMoverFcn( b3ShapeId id, const b3PlaneResult* planes, int count, void* context )
{
	(void)id;
	HalfSpaceQueryResult* result = context;
	result->count += count;
	if ( count > 0 )
		result->plane = planes[0];
	return !result->stop;
}

static int HalfSpaceWorldQueryTest( void )
{
	b3WorldDef wd = b3DefaultWorldDef();
	b3WorldId world = b3CreateWorld( &wd );
	b3BodyDef bd = b3DefaultBodyDef();
	bd.position = (b3Pos){ 0, 2, 0 };
	b3BodyId ground = b3CreateBody( world, &bd );
	b3ShapeDef sd = b3DefaultShapeDef();
	sd.filter.categoryBits = 2;
	b3Plane plane = { { 0, 2, 0 }, 2 };
	b3ShapeId boundary = b3CreateHalfSpaceShape( ground, &sd, plane );
	ENSURE( b3Shape_IsValid( boundary ) );
	ENSURE( b3Shape_GetType( boundary ) == b3_halfSpaceShape );
	ENSURE_SMALL( b3Shape_GetHalfSpace( boundary ).offset - 1, 1e-6f );
	b3QueryFilter filter = b3DefaultQueryFilter();
	b3RayResult ray = b3World_CastRayClosest( world, (b3Pos){ 20000, 5, -30000 }, (b3Vec3){ 0, -4, 0 }, filter );
	ENSURE( ray.hit && fabsf( ray.fraction - 0.5f ) < 1e-6f && ray.normal.y == 1 );
	ENSURE_SMALL( ray.point.y - 3, 1e-6f );
	ray = b3World_CastRayClosest( world, (b3Pos){ 20000, -100, -30000 }, (b3Vec3){ 0, 200, 0 }, filter );
	ENSURE( !ray.hit );
	b3Vec3 closest = b3Shape_GetClosestPoint( boundary, (b3Vec3){ 20000, 8, -30000 } );
	ENSURE( closest.x == 20000 && closest.y == 3 && closest.z == -30000 );
	closest = b3Shape_GetClosestPoint( boundary, (b3Vec3){ 20000, -8, -30000 } );
	ENSURE( closest.y == -8 );
	float distance = b3Body_GetClosestPoint( ground, &closest, (b3Vec3){ 20000, 8, -30000 } );
	ENSURE( distance == 5 && closest.y == 3 );
	HalfSpaceQueryResult query = { 0 };
	b3AABB box = { { 19999, 2.5f, -30001 }, { 20001, 3.5f, -29999 } };
	b3World_OverlapAABB( world, box, filter, HalfSpaceOverlapFcn, &query );
	ENSURE( query.count == 1 );
	box.lowerBound.y = 4;
	box.upperBound.y = 5;
	query.count = 0;
	b3World_OverlapAABB( world, box, filter, HalfSpaceOverlapFcn, &query );
	ENSURE( query.count == 0 );
	b3Vec3 center = { 0, 0, 0 };
	b3ShapeProxy proxy = { &center, 1, 0.5f };
	b3World_OverlapShape( world, (b3Pos){ 20000, 3.25f, -30000 }, &proxy, filter, HalfSpaceOverlapFcn, &query );
	ENSURE( query.count == 1 );
	query.count = 0;
	b3World_CastShape( world, (b3Pos){ 20000, 5, -30000 }, &proxy, (b3Vec3){ 0, -4, 0 }, filter, HalfSpaceCastFcn, &query );
	ENSURE( query.count == 1 && fabsf( query.fraction - 0.375f ) < 1e-6f );
	b3Capsule mover = { { -1, 0, 0 }, { 1, 0, 0 }, 0.5f };
	float fraction = b3World_CastMover( world, (b3Pos){ 20000, 5, -30000 }, &mover, (b3Vec3){ 0, -4, 0 }, filter, NULL, NULL );
	ENSURE_SMALL( fraction - 0.375f, 1e-6f );
	query.count = 0;
	b3World_CollideMover( world, (b3Pos){ 20000, 3.25f, -30000 }, &mover, filter, HalfSpaceMoverFcn, &query );
	ENSURE( query.count == 1 && query.plane.plane.normal.y == 1 );
	ENSURE_SMALL( query.plane.plane.offset - 0.25f, 1e-6f );
	ENSURE_SMALL( query.plane.point.y + 0.25f, 1e-6f );
	b3BodyPlaneResult bodyPlane;
	int planeCount = b3Body_CollideMover( ground, &bodyPlane, 1, (b3Pos){ 20000, 3.25f, -30000 }, &mover, filter,
										  b3Body_GetTransform( ground ) );
	ENSURE( planeCount == 1 );
	ENSURE_SMALL( bodyPlane.result.plane.offset - 0.25f, 1e-6f );
	// Callbacks must stop across the global collection and every finite body tree.
	b3CreateHalfSpaceShape( ground, &sd, plane );
	sd.filter.categoryBits = 1;
	for ( int type = 0; type < b3_bodyTypeCount; ++type )
	{
		bd.type = (b3BodyType)type;
		bd.position = (b3Pos){ 20000, 3, -30000 };
		b3BodyId body = b3CreateBody( world, &bd );
		b3Sphere sphere = { b3Vec3_zero, 1 };
		b3CreateSphereShape( body, &sd, &sphere );
	}
	query = (HalfSpaceQueryResult){ .stop = true };
	box = (b3AABB){ { 19999, 2, -30001 }, { 20001, 4, -29999 } };
	b3World_OverlapAABB( world, box, filter, HalfSpaceOverlapFcn, &query );
	ENSURE( query.count == 1 );
	query.count = 0;
	b3World_OverlapShape( world, (b3Pos){ 20000, 3.25f, -30000 }, &proxy, filter, HalfSpaceOverlapFcn, &query );
	ENSURE( query.count == 1 );
	query.count = 0;
	b3World_CollideMover( world, (b3Pos){ 20000, 3.25f, -30000 }, &mover, filter, HalfSpaceMoverFcn, &query );
	ENSURE( query.count == 1 );
	query.count = 0;
	b3World_CastRay( world, (b3Pos){ 20000, 5, -30000 }, (b3Vec3){ 0, -4, 0 }, filter, HalfSpaceCastFcn, &query );
	ENSURE( query.count == 1 );
	query.count = 0;
	b3World_CastShape( world, (b3Pos){ 20000, 5, -30000 }, &proxy, (b3Vec3){ 0, -4, 0 }, filter, HalfSpaceCastFcn, &query );
	ENSURE( query.count == 1 );
	// Filtering out both planes still honors termination across finite trees.
	filter.maskBits = 1;
	query.count = 0;
	b3World_OverlapAABB( world, box, filter, HalfSpaceOverlapFcn, &query );
	ENSURE( query.count == 1 );
	query.count = 0;
	b3World_OverlapShape( world, (b3Pos){ 20000, 3.25f, -30000 }, &proxy, filter, HalfSpaceOverlapFcn, &query );
	ENSURE( query.count == 1 );
	query.count = 0;
	b3World_CollideMover( world, (b3Pos){ 20000, 3.25f, -30000 }, &mover, filter, HalfSpaceMoverFcn, &query );
	ENSURE( query.count == 1 );
	b3DestroyWorld( world );
	return 0;
}

static int HalfSpaceWorldContactTest( void )
{
	b3WorldDef wd = b3DefaultWorldDef();
	b3WorldId world = b3CreateWorld( &wd );
	b3BodyDef bd = b3DefaultBodyDef();
	b3BodyId ground = b3CreateBody( world, &bd );
	b3ShapeDef sd = b3DefaultShapeDef();
	b3ShapeId boundary = b3CreateHalfSpaceShape( ground, &sd, (b3Plane){ { 0, 1, 0 }, 0 } );
	bd.type = b3_dynamicBody;
	bd.position = (b3Pos){ 20000, 2, -30000 };
	b3BodyId body = b3CreateBody( world, &bd );
	b3BoxHull box = b3MakeBoxHull( 1, 0.5f, 1 );
	b3CreateHullShape( body, &sd, &box.base );
	for ( int i = 0; i < 240; ++i )
		b3World_Step( world, 1.0f / 60, 4 );
	b3Pos position = b3Body_GetPosition( body );
	ENSURE( fabsf( position.y - 0.5f ) < 0.03f );
	ENSURE( fabsf( position.x - 20000 ) < 0.01f && fabsf( position.z + 30000 ) < 0.01f );
	ENSURE( !b3Body_IsAwake( body ) );
	// Moving a static boundary must wake a separated old contact and a newly penetrating one.
	b3Body_SetTransform( ground, (b3Pos){ 0, -2, 0 }, b3Quat_identity );
	b3World_Step( world, 1.0f / 60, 4 );
	ENSURE( b3Body_IsAwake( body ) );
	for ( int i = 0; i < 180; ++i )
		b3World_Step( world, 1.0f / 60, 4 );
	ENSURE( fabsf( b3Body_GetPosition( body ).y + 1.5f ) < 0.03f );
	b3Shape_SetHalfSpace( boundary, (b3Plane){ { 0, 1, 0 }, 4 } );
	for ( int i = 0; i < 180; ++i )
		b3World_Step( world, 1.0f / 60, 4 );
	ENSURE( fabsf( b3Body_GetPosition( body ).y - 2.5f ) < 0.03f );
	b3Body_Disable( ground );
	b3RayResult ray = b3World_CastRayClosest( world, (b3Pos){ -20000, 8, 0 }, (b3Vec3){ 0, -20, 0 }, b3DefaultQueryFilter() );
	ENSURE( !ray.hit );
	b3Body_Enable( ground );
	b3Body_SetType( ground, b3_kinematicBody );
	b3Body_SetType( ground, b3_staticBody );
	ray = b3World_CastRayClosest( world, (b3Pos){ -20000, 8, 0 }, (b3Vec3){ 0, -20, 0 }, b3DefaultQueryFilter() );
	ENSURE( ray.hit );
	// Both directions of shape replacement must transfer registrations.
	b3Sphere sphere = { b3Vec3_zero, 1 };
	b3Shape_SetSphere( boundary, &sphere );
	ray = b3World_CastRayClosest( world, (b3Pos){ -20000, 8, 0 }, (b3Vec3){ 0, -20, 0 }, b3DefaultQueryFilter() );
	ENSURE( !ray.hit );
	b3Shape_SetHalfSpace( boundary, (b3Plane){ { 0, 1, 0 }, 4 } );
	ray = b3World_CastRayClosest( world, (b3Pos){ -20000, 8, 0 }, (b3Vec3){ 0, -20, 0 }, b3DefaultQueryFilter() );
	ENSURE( ray.hit );
	b3DestroyShape( boundary, true );
	ray = b3World_CastRayClosest( world, (b3Pos){ -20000, 8, 0 }, (b3Vec3){ 0, -20, 0 }, b3DefaultQueryFilter() );
	ENSURE( !ray.hit );
	b3DestroyWorld( world );
	return 0;
}

static int HalfSpaceWorldSensorTest( void )
{
	for ( int reverse = 0; reverse < 2; ++reverse )
	{
		b3WorldDef wd = b3DefaultWorldDef();
		wd.gravity = b3Vec3_zero;
		b3WorldId world = b3CreateWorld( &wd );
		b3BodyDef bd = b3DefaultBodyDef();
		b3BodyId ground = b3CreateBody( world, &bd );
		b3ShapeDef sd = b3DefaultShapeDef();
		sd.isSensor = !reverse;
		sd.enableSensorEvents = true;
		b3ShapeId plane = b3CreateHalfSpaceShape( ground, &sd, (b3Plane){ { 0, 1, 0 }, 0 } );
		bd.type = b3_dynamicBody;
		bd.position = (b3Pos){ 20000, 2, -30000 };
		b3BodyId body = b3CreateBody( world, &bd );
		sd.isSensor = reverse;
		b3Sphere sphere = { b3Vec3_zero, 0.5f };
		b3ShapeId finite = b3CreateSphereShape( body, &sd, &sphere );
		b3World_Step( world, 1.0f / 60, 4 );
		ENSURE( b3World_GetSensorEvents( world ).beginCount == 0 );
		b3Body_SetTransform( body, (b3Pos){ 20000, -100, -30000 }, b3Quat_identity );
		b3World_Step( world, 1.0f / 60, 4 );
		ENSURE( b3World_GetSensorEvents( world ).beginCount == 1 );
		b3ShapeId sensor = reverse ? finite : plane;
		ENSURE( b3Shape_GetSensorCapacity( sensor ) == 1 );
		b3Body_Disable( ground );
		b3World_Step( world, 1.0f / 60, 4 );
		ENSURE( b3World_GetSensorEvents( world ).endCount == 1 );
		b3Body_Enable( ground );
		b3World_Step( world, 1.0f / 60, 4 );
		ENSURE( b3World_GetSensorEvents( world ).beginCount == 1 );
		b3Filter filter = b3Shape_GetFilter( plane );
		filter.maskBits = 0;
		b3Shape_SetFilter( plane, filter, true );
		b3World_Step( world, 1.0f / 60, 4 );
		ENSURE( b3World_GetSensorEvents( world ).endCount == 1 );
		b3DestroyWorld( world );
	}
	return 0;
}

static bool HalfSpacePreSolveFcn( b3ShapeId a, b3ShapeId b, b3Pos point, b3Vec3 normal, void* context )
{
	(void)a;
	(void)b;
	(void)point;
	(void)normal;
	return *(bool*)context;
}

static int HalfSpaceWorldCCDTest( void )
{
	for ( int movingPlane = 0; movingPlane < 2; ++movingPlane )
	{
		for ( int callback = 0; callback < 3; ++callback )
		{
			b3WorldDef wd = b3DefaultWorldDef();
			wd.gravity = b3Vec3_zero;
			b3WorldId world = b3CreateWorld( &wd );
			bool accept = callback != 2;
			if ( callback )
				b3World_SetPreSolveCallback( world, HalfSpacePreSolveFcn, &accept );
			b3BodyDef bd = b3DefaultBodyDef();
			bd.type = movingPlane ? b3_dynamicBody : b3_staticBody;
			bd.linearVelocity = (b3Vec3){ 0, movingPlane ? 100 : 0, 0 };
			b3BodyId ground = b3CreateBody( world, &bd );
			b3ShapeDef sd = b3DefaultShapeDef();
			sd.enablePreSolveEvents = true;
			b3CreateHalfSpaceShape( ground, &sd, (b3Plane){ { 0, 1, 0 }, 0 } );
			bd.type = movingPlane ? b3_staticBody : b3_dynamicBody;
			bd.position = (b3Pos){ 20000, 2, -30000 };
			bd.linearVelocity = (b3Vec3){ 0, movingPlane ? 0 : -100, 0 };
			b3BodyId body = b3CreateBody( world, &bd );
			b3Sphere sphere = { b3Vec3_zero, 0.5f };
			b3CreateSphereShape( body, &sd, &sphere );
			b3World_Step( world, 0.1f, 1 );
			float separation = b3Body_GetPosition( body ).y - b3Body_GetPosition( ground ).y - 0.5f;
			if ( accept )
				ENSURE( separation >= -0.01f && separation < 0.02f );
			else
				ENSURE( separation < -2 );
			b3DestroyWorld( world );
		}
	}
	return 0;
}

static int HalfSpaceDepartingContactTest( void )
{
	b3WorldDef wd = b3DefaultWorldDef();
	wd.gravity = b3Vec3_zero;
	b3WorldId world = b3CreateWorld( &wd );
	b3BodyDef bd = b3DefaultBodyDef();
	b3BodyId ground = b3CreateBody( world, &bd );
	b3ShapeDef sd = b3DefaultShapeDef();
	b3CreateHalfSpaceShape( ground, &sd, (b3Plane){ { 0, 1, 0 }, 0 } );
	bd.type = b3_dynamicBody;
	bd.position = (b3Pos){ 20000, 0.5f, -30000 };
	bd.linearVelocity = (b3Vec3){ 0, 100, 0 };
	b3BodyId body = b3CreateBody( world, &bd );
	b3Sphere sphere = { b3Vec3_zero, 0.5f };
	b3CreateSphereShape( body, &sd, &sphere );
	b3World_Step( world, 0.1f, 1 );
	ENSURE( b3Body_GetPosition( body ).y > 10.0f );
	b3DestroyWorld( world );
	return 0;
}

static int HalfSpaceAngularCCDTest( void )
{
	b3WorldDef wd = b3DefaultWorldDef();
	wd.gravity = b3Vec3_zero;
	b3WorldId world = b3CreateWorld( &wd );
	b3BodyDef bd = b3DefaultBodyDef();
	bd.type = b3_dynamicBody;
	b3BodyId moving = b3CreateBody( world, &bd );
	b3ShapeDef sd = b3DefaultShapeDef();
	b3CreateHalfSpaceShape( moving, &sd, (b3Plane){ { 0, 1, 0 }, 0 } );
	b3MassData mass = { .mass = 1, .inertia = b3Mat3_identity };
	b3Body_SetMassData( moving, mass );
	b3Body_SetAngularVelocity( moving, (b3Vec3){ 0, 0, 1 } );
	bd.type = b3_staticBody;
	bd.position = (b3Pos){ 20, 2, 0 };
	b3BodyId target = b3CreateBody( world, &bd );
	b3Sphere sphere = { b3Vec3_zero, 0.5f };
	b3CreateSphereShape( target, &sd, &sphere );
	b3World_Step( world, 0.2f, 1 );
	b3Quat rotation = b3Body_GetRotation( moving );
	b3Vec3 normal = b3RotateVector( rotation, b3Vec3_axisY );
	float separation = 20 * normal.x + 2 * normal.y - 0.5f;
	ENSURE( separation >= -0.01f && separation < 0.02f );
	ENSURE( b3Body_IsAwake( moving ) );
	b3DestroyWorld( world );
	return 0;
}

int HalfSpaceTest( void )
{
	RUN_SUBTEST( HalfSpaceContactTest );
	RUN_SUBTEST( HalfSpaceCastTest );
	RUN_SUBTEST( HalfSpaceTimeOfImpactTest );
	RUN_SUBTEST( HalfSpaceWorldQueryTest );
	RUN_SUBTEST( HalfSpaceWorldContactTest );
	RUN_SUBTEST( HalfSpaceWorldSensorTest );
	RUN_SUBTEST( HalfSpaceWorldCCDTest );
	RUN_SUBTEST( HalfSpaceAngularCCDTest );
	RUN_SUBTEST( HalfSpaceDepartingContactTest );
	return 0;
}
