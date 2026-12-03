#pragma once

#include "box3d/types.h"

#ifdef __cplusplus
extern "C"
{
#endif

// Private native world primitive. It is registered outside the finite trees.
b3ShapeId b3CreateHalfSpaceShape( b3BodyId bodyId, const b3ShapeDef* def, b3Plane plane );
b3Plane b3Shape_GetHalfSpace( b3ShapeId shapeId );
void b3Shape_SetHalfSpace( b3ShapeId shapeId, b3Plane plane );
bool b3HalfSpace_AABBOverlap( b3Plane plane, b3WorldTransform transform, b3AABB aabb );

// Internal geometry for the unbounded solid normal.dot(point) <= offset.
// Planes are normalized; proxies represent spheres, capsules, or convex point
// clouds with a spherical radius, using the native shape-cast point limit.
bool b3HalfSpace_Normalize( b3Plane* plane );
float b3HalfSpace_Separation( b3Plane plane, b3Transform transformBtoA, b3ShapeProxy proxy );
void b3HalfSpace_Manifold( b3LocalManifold* manifold, int capacity, b3Plane plane, b3Transform transformBtoA, b3ShapeProxy proxy,
						   float speculativeDistance );
b3CastOutput b3HalfSpace_Cast( b3Plane plane, b3ShapeProxy proxy, b3Vec3 translation, float maxFraction );
b3CastOutput b3HalfSpace_RayCast( b3Plane plane, const b3RayCastInput* input );

// The sweeps use native shortest-arc normalized quaternion interpolation.
// Failed is an unresolved interval, never evidence of separation.
b3TOIOutput b3HalfSpace_TimeOfImpact( b3Plane plane, const b3Sweep* sweepA, b3ShapeProxy proxy, const b3Sweep* sweepB,
									  float maxFraction, float tolerance );

#ifdef __cplusplus
}
#endif
