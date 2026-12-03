#pragma once

#include "box2d/types.h"

#ifdef __cplusplus
extern "C" {
#endif

// Internal geometry for an unbounded solid n.dot(x) <= offset. Normals are unit
// length. Convex vertices are ordered counterclockwise; one/two points represent
// circles/capsules after applying radius. There is no polygon vertex limit here.
typedef struct b2HalfSpaceProxy
{
	const b2Vec2* points;
	int count;
	float radius;
} b2HalfSpaceProxy;

b2ShapeId b2CreateHalfSpaceShape( b2BodyId bodyId, const b2ShapeDef* def, b2Plane plane );
b2Plane b2Shape_GetHalfSpace( b2ShapeId shapeId );
void b2Shape_SetHalfSpace( b2ShapeId shapeId, b2Plane plane );

bool b2HalfSpace_Normalize( b2Plane* plane );
float b2HalfSpace_Separation( b2Plane plane, b2Transform transformA, b2HalfSpaceProxy proxy, b2Transform transformB );
b2Manifold b2HalfSpace_Manifold( b2Plane plane, b2Transform transformA, b2HalfSpaceProxy proxy, b2Transform transformB,
	float speculativeDistance );

// Inputs and output are in the plane's coordinate system. Initially penetrating
// shapes and casts directed out of the solid have no entry hit.
b2CastOutput b2HalfSpace_Cast( b2Plane plane, b2HalfSpaceProxy proxy, b2Vec2 translation, float maxFraction );
b2CastOutput b2HalfSpace_RayCast( b2Plane plane, const b2RayCastInput* input );

// Conservative advancement uses the same normalized rotation interpolation as
// native sweeps. Failed means the interval remains unresolved, never no collision.
b2TOIOutput b2HalfSpace_TimeOfImpact( b2Plane plane, const b2Sweep* sweepA, b2HalfSpaceProxy proxy,
	const b2Sweep* sweepB, float maxFraction, float tolerance );

#ifdef __cplusplus
}
#endif
