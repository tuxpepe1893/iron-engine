#pragma once

#include "box2d/types.h"

#ifdef __cplusplus
extern "C" {
#endif

// Iron uses full-width IDs. Returning false keeps the existing material mixers.
// May run concurrently during a step. The context must outlive the world.
typedef bool b2MaterialPairFcn( uint64_t a, uint64_t b, float* friction, float* restitution, void* context );
bool b2World_SetMaterialPairCallback( b2WorldId worldId, b2MaterialPairFcn* callback, void* context );

#ifdef __cplusplus
}
#endif
