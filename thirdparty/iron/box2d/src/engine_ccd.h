#pragma once

#include "box2d/id.h"
#include <stdbool.h>

#ifdef __cplusplus
extern "C" {
#endif

// Internal engine bridge for PhysicsServer2D's ray CCD mode. Ordinary native
// bodies retain Box2D's existing shape-based continuous collision policy.
// Body identity and the requested public mode remain owned by the adapter.
bool b2Body_SetRayCastCcd( b2BodyId bodyId, bool enabled );

// Runtime equivalent of b2BodyDef.allowFastRotation. Call only on valid, unlocked bodies.
void b2Body_SetAllowFastRotation( b2BodyId bodyId, bool enabled );
bool b2Body_IsFastRotationAllowed( b2BodyId bodyId );

#ifdef __cplusplus
}
#endif
