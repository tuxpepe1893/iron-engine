#pragma once

#include "box2d_joint_2d.h"

struct Box2DPogoSettings {
	b2Vec2 contact;
	b2PogoJointDef def = b2DefaultPogoJointDef();
};

class Box2DPogoJoint2D : public Box2DJoint2D {
public:
	Box2DPogoJoint2D(b2Vec2 p_anchor, b2Vec2 p_axis, const Box2DPogoSettings &p_settings, Box2DBody2D *p_ground, Box2DBody2D *p_body);

	// Box2D sets these only on creation and exposes no getters.
	const b2Vec2 normal;
	const float max_tension_force;
	const float max_compression_force;
};

class Box2DMoverJoint2D : public Box2DJoint2D {
public:
	Box2DMoverJoint2D(Box2DBody2D *p_body_a, Box2DBody2D *p_body_b);
};
