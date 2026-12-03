#pragma once

#include "box2d/types.h"

#ifdef __cplusplus
extern "C" {
#endif

// Internal adapter bridge. The context is valid only during the current thread's
// pre-solve callback, including interpolated poses used by continuous collision.
typedef struct b2PreSolveContext
{
	b2Transform transformA;
	b2Transform transformB;
	b2Transform startTransformA;
	b2Transform startTransformB;
	float speculativeDistance;
	bool continuous;
} b2PreSolveContext;

bool b2GetPreSolveContext( b2PreSolveContext* result );
bool b2InvokePreSolve( b2PreSolveFcn* callback, b2ShapeId shapeA, b2ShapeId shapeB,
	b2Transform transformA, b2Transform transformB, b2Transform startA, b2Transform startB, b2Manifold* manifold, void* userContext, bool continuous );

#ifdef __cplusplus
}
#endif
