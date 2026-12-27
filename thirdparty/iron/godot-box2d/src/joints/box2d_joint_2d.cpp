#include "box2d_joint_2d.h"
#include "../spaces/box2d_space_2d.h"

#include <cfloat>

Box2DJoint2D::~Box2DJoint2D() {
	destroy_joint();
}

void Box2DJoint2D::copy_settings_from(Box2DJoint2D *p_joint) {
	set_rid(p_joint->get_rid());
	set_linear_limits(p_joint->get_bias(), p_joint->get_max_bias(), p_joint->get_max_force());
	disable_collisions_between_bodies(p_joint->is_disabled_collisions_between_bodies());
}

void Box2DJoint2D::set_linear_limits(float p_bias, float p_max_bias, float p_max_force) {
	if (!Math::is_finite(p_bias) || p_bias < 0 || p_bias > 1 || !Math::is_finite(p_max_bias) ||
			p_max_bias < 0 || !Math::is_finite(p_max_force) || p_max_force < 0) {
		return;
	}

	// Zero bias inherits the space setting. The standard bias of 0.2 maps to
	// unscaled Box2D tuning, as in Box2DSpace2D::set_standard_param().
	if (has_joint_id()) {
		const float speed = p_max_bias >= 3.40282e+38f ? FLT_MAX : to_box2d(p_max_bias);
		const float force = p_max_force >= 3.40282e+38f ? FLT_MAX : to_box2d(p_max_force);
		if (space->is_locked() || !b2Joint_SetLinearLimits(joint_id, p_bias / 0.2f, speed, force)) {
			return;
		}
	}
	bias = p_bias;
	max_bias = p_max_bias;
	max_force = p_max_force;
}

void Box2DJoint2D::destroy_joint() {
	if (has_joint_id()) {
		b2DestroyJoint(joint_id);
	}
	joint_id = b2_nullJointId;
}

void Box2DJoint2D::disable_collisions_between_bodies(bool p_disabled) {
	disabled_collisions_between_bodies = p_disabled;

	if (has_joint_id()) {
		b2Joint_SetCollideConnected(joint_id, !disabled_collisions_between_bodies);
	}
}