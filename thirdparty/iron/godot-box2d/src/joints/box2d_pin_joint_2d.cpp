#include "box2d_pin_joint_2d.h"
#include "../spaces/box2d_space_2d.h"

Box2DPinJoint2D::Box2DPinJoint2D(const Vector2 &p_pos, Box2DBody2D *p_body_a, Box2DBody2D *p_body_b) :
		Box2DJoint2D(PhysicsServer2D::JOINT_TYPE_PIN, p_body_a, p_body_b) {
	space = p_body_a->get_space();
	// In a world pin the movable body is B so motor speed and target angle
	// are positive in the same direction as the node's rotation.
	Box2DBody2D *moving = p_body_b ? p_body_b : p_body_a;
	revolute_def.base.bodyIdA = p_body_b ? p_body_a->get_body_id() : space->get_world_anchor();
	revolute_def.base.bodyIdB = moving->get_body_id();
	revolute_def.base.localFrameA.p = to_box2d(p_body_b ? p_body_a->get_transform().affine_inverse().xform(p_pos) : p_pos);
	revolute_def.base.localFrameB.p = to_box2d(moving->get_transform().affine_inverse().xform(p_pos));

	// TODO: account for mass?
	revolute_def.maxMotorTorque = 100000.0;

	revolute_def.base.collideConnected = !disabled_collisions_between_bodies;
	revolute_def.base.userData = this;

	joint_id = b2CreateRevoluteJoint(space->get_world_id(), &revolute_def);
}

void Box2DPinJoint2D::set_softness(float p_value) {
	ERR_FAIL_COND(!Math::is_finite(p_value) || p_value < 0);
	if (softness == p_value) { return; }
	if (has_joint_id()) {
		float hertz, damping;
		b2Joint_GetConstraintTuning(joint_id, &hertz, &damping);
		if (softness == 0) { base_hertz = hertz; }
		b2Joint_SetConstraintTuning(joint_id, base_hertz / (1.0f + p_value), damping);
		b2Joint_WakeBodies(joint_id);
	}
	softness = p_value;
}

void Box2DPinJoint2D::set_upper_limit(float p_limit) {
	revolute_def.upperAngle = p_limit;
	if (has_joint_id() && revolute_def.lowerAngle <= revolute_def.upperAngle) {
		b2Joint_WakeBodies(joint_id);
		b2RevoluteJoint_SetLimits(joint_id, revolute_def.lowerAngle, revolute_def.upperAngle);
	}
}

void Box2DPinJoint2D::set_lower_limit(float p_limit) {
	revolute_def.lowerAngle = p_limit;
	if (has_joint_id() && revolute_def.lowerAngle <= revolute_def.upperAngle) {
		b2Joint_WakeBodies(joint_id);
		b2RevoluteJoint_SetLimits(joint_id, revolute_def.lowerAngle, revolute_def.upperAngle);
	}
}

void Box2DPinJoint2D::set_motor_speed(float p_speed) {
	ERR_FAIL_COND(!Math::is_finite(p_speed));
	revolute_def.motorSpeed = p_speed;
	if (has_joint_id()) {
		b2Joint_WakeBodies(joint_id);
		b2RevoluteJoint_SetTargetMotorSpeed(joint_id, revolute_def.motorSpeed);
	}
}

void Box2DPinJoint2D::set_motor_enabled(bool p_enabled) {
	revolute_def.enableMotor = p_enabled;
	if (has_joint_id()) {
		b2Joint_WakeBodies(joint_id);
		b2RevoluteJoint_EnableMotor(joint_id, revolute_def.enableMotor);
	}
}

void Box2DPinJoint2D::set_limit_enabled(bool p_enabled) {
	if (revolute_def.enableLimit == p_enabled) { return; }
	revolute_def.enableLimit = p_enabled;
	if (has_joint_id()) {
		b2RevoluteJoint_EnableLimit(joint_id, revolute_def.enableLimit);
		b2Joint_WakeBodies(joint_id);
	}
}
