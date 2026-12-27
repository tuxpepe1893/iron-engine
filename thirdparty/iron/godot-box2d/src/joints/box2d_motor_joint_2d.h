#pragma once

#include "box2d_joint_2d.h"

class Box2DMotorJoint2D : public Box2DJoint2D {
public:
	Box2DMotorJoint2D(b2Vec2 p_anchor, Box2DBody2D *p_body_a, Box2DBody2D *p_body_b);
};
