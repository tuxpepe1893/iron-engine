#pragma once

#include "box2d/types.h"

#ifdef __cplusplus
extern "C" {
#endif

// Iron's mover casts skip sensors and excluded body RIDs before reducing the travel fraction.
// Returning false skips only this shape. The callback must not mutate the world.
float b2World_CastMoverFiltered( b2WorldId worldId, b2Pos origin, const b2Capsule* mover, b2Vec2 translation,
								b2QueryFilter filter, b2OverlapResultCallbackFcn* accept, void* context );

#ifdef __cplusplus
}
#endif
