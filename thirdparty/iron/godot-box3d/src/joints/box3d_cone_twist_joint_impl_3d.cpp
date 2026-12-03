#include "box3d_cone_twist_joint_impl_3d.hpp"

#include <box3d/box3d.h>

Box3DConeTwistJointImpl3D::Box3DConeTwistJointImpl3D(Box3DBodyImpl3D* p_body_a, Box3DBodyImpl3D* p_body_b, const Transform3D& p_frame_a, const Transform3D& p_frame_b) :
		Box3DJointImpl3D(p_body_a, p_body_b, p_frame_a, p_frame_b) {}

b3JointId Box3DConeTwistJointImpl3D::_create_joint_id(b3WorldId p_world_id, b3BodyId p_body_a, b3BodyId p_body_b, b3Transform p_frame_a, b3Transform p_frame_b) {
	b3SphericalJointDef def = b3DefaultSphericalJointDef();
	def.base.constraintHertz = (float)(250.0 * MAX(params[2], real_t(0)) * MAX(params[3], real_t(0)));
	def.base.constraintDampingRatio = (float)(2.0 * MAX(params[4], real_t(0)));
	def.base.bodyIdA = p_body_a;
	def.base.bodyIdB = p_body_b;
	// Godot's cone points along local X; Box3D's cone points along local Z.
	const b3Quat remap = b3MakeQuatFromAxisAngle(b3Vec3{0.0f, 1.0f, 0.0f}, 0.5f * (float)Math::PI);
	p_frame_a.q = b3MulQuat(p_frame_a.q, remap);
	p_frame_b.q = b3MulQuat(p_frame_b.q, remap);
	def.base.localFrameA = p_frame_a;
	def.base.localFrameB = p_frame_b;
	def.enableConeLimit = params[0] >= 0.0 && params[0] < Math::PI;
	def.coneAngle = (float)CLAMP(params[0], 0.0, Math::PI);
	// A span >= pi allows a full turn.
	def.enableTwistLimit = params[1] >= 0.0 && params[1] < Math::PI;
	const float twist = (float)CLAMP(params[1], 0.0, Math::PI);
	def.lowerTwistAngle = -twist;
	def.upperTwistAngle = twist;
	return b3CreateSphericalJoint(p_world_id, &def);
}

void Box3DConeTwistJointImpl3D::set_param(Param p_param, real_t p_value) {
	ERR_FAIL_INDEX((int)p_param, 5);
	ERR_FAIL_COND(!Math::is_finite(p_value));
	params[p_param] = p_value;
	if (!has_joint_id()) {
		return;
	}
	if (p_param == PhysicsServer3D::CONE_TWIST_JOINT_SWING_SPAN) {
		b3SphericalJoint_SetConeLimit(get_joint_id(), (float)CLAMP(p_value, 0.0, Math::PI));
		b3SphericalJoint_EnableConeLimit(get_joint_id(), p_value >= 0.0 && p_value < Math::PI);
	} else if (p_param == PhysicsServer3D::CONE_TWIST_JOINT_TWIST_SPAN) {
		const float twist = (float)CLAMP(p_value, 0.0, Math::PI);
		b3SphericalJoint_SetTwistLimits(get_joint_id(), -twist, twist);
		b3SphericalJoint_EnableTwistLimit(get_joint_id(), p_value >= 0.0 && p_value < Math::PI);
	} else {
		b3Joint_SetConstraintTuning(get_joint_id(), (float)(250.0 * MAX(params[2], real_t(0)) * MAX(params[3], real_t(0))), (float)(2.0 * MAX(params[4], real_t(0))));
	}
}

real_t Box3DConeTwistJointImpl3D::get_param(Param p_param) const {
	ERR_FAIL_INDEX_V((int)p_param, 5, 0.0);
	return params[p_param];
}
