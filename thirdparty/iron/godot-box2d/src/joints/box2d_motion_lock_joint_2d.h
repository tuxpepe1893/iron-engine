#pragma once

#include "box2d_joint_2d.h"

class Box2DMotionLockJoint2D : public Box2DJoint2D {
public:
	Box2DMotionLockJoint2D(b2Vec2 p_anchor, b2Vec2 p_axis, Box2DBody2D *p_body_a, Box2DBody2D *p_body_b);
};
