#pragma once

#include "../bodies/box2d_body_2d.h"

class Box2DJoint2D {
public:
	Box2DJoint2D() = default;
	explicit Box2DJoint2D(PhysicsServer2D::JointType p_type, Box2DBody2D *p_body_a, Box2DBody2D *p_body_b) :
			type(p_type), body_a(p_body_a), body_b(p_body_b) {};

	virtual ~Box2DJoint2D();

	PhysicsServer2D::JointType get_type() const { return type; }

	void copy_settings_from(Box2DJoint2D *p_joint);

	void destroy_joint();
	bool has_joint_id() const { return b2Joint_IsValid(joint_id) && b2Joint_GetUserData(joint_id) == this; }
	b2JointId get_joint_id() const { return joint_id; }
	Box2DSpace2D *get_space() const { return space; }

	void set_rid(const RID &p_rid) { rid = p_rid; }
	RID get_rid() const { return rid; }

	void disable_collisions_between_bodies(bool p_disabled);
	bool is_disabled_collisions_between_bodies() const { return disabled_collisions_between_bodies; }

	void set_max_force(float p_force) { set_linear_limits(bias, max_bias, p_force); }
	float get_max_force() const { return max_force; }

	void set_bias(float p_bias) { set_linear_limits(p_bias, max_bias, max_force); }
	float get_bias() const { return bias; }

	void set_max_bias(float p_bias) { set_linear_limits(bias, p_bias, max_force); }
	float get_max_bias() const { return max_bias; }

private:
	void set_linear_limits(float p_bias, float p_max_bias, float p_max_force);

protected:
	Box2DBody2D *body_a = nullptr;
	Box2DBody2D *body_b = nullptr;
	PhysicsServer2D::JointType type = PhysicsServer2D::JOINT_TYPE_MAX;

	Box2DSpace2D *space = nullptr;
	b2JointId joint_id = b2_nullJointId;

	float bias = 0;
	float max_bias = 3.40282e+38;
	float max_force = 3.40282e+38;

	bool disabled_collisions_between_bodies = true;
	RID rid;
};