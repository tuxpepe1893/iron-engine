#include "box3d_spherical_joint_impl_3d.hpp"

#include "../misc/type_conversions.hpp"

#include <box3d/box3d.h>

b3Quat Box3DSphericalJointImpl3D::_frame_offset() const {
	// Godot's cone axis is X, Box3D's is Z. Pins use unmodified body axes.
	return get_type() == PhysicsServer3D::JOINT_TYPE_CONE_TWIST ?
			b3MakeQuatFromAxisAngle(b3Vec3_axisY, 0.5f * B3_PI) : b3Quat_identity;
}

void Box3DSphericalJointImpl3D::configure_drive(b3SphericalJointDef &p_def) const {
	const b3Quat offset = _frame_offset();
	p_def.base.localFrameA.q = b3MulQuat(p_def.base.localFrameA.q, offset);
	p_def.base.localFrameB.q = b3MulQuat(p_def.base.localFrameB.q, offset);
	p_def.enableMotor = motor_enabled;
	p_def.motorVelocity = motor_velocity;
	p_def.maxMotorTorque = max_motor_torque;
	p_def.enableSpring = spring_enabled;
	p_def.targetRotation = target_rotation;
	p_def.hertz = spring_hertz;
	p_def.dampingRatio = spring_damping_ratio;
}

void Box3DSphericalJointImpl3D::set_motor(bool p_enabled, const Vector3 &p_velocity, real_t p_max_torque) {
	motor_enabled = p_enabled;
	motor_velocity = b3InvRotateVector(_frame_offset(), godot_to_b3(p_velocity));
	max_motor_torque = p_max_torque;
	if (has_joint_id()) {
		const b3JointId id = get_joint_id();
		b3SphericalJoint_SetMotorVelocity(id, motor_velocity);
		b3SphericalJoint_SetMaxMotorTorque(id, max_motor_torque);
		b3SphericalJoint_EnableMotor(id, motor_enabled);
		b3Joint_WakeBodies(id);
	}
}

void Box3DSphericalJointImpl3D::set_spring(bool p_enabled, const Quaternion &p_target, real_t p_hertz, real_t p_damping_ratio) {
	spring_enabled = p_enabled;
	// Both frames are remapped, so transform the relative rotation by conjugation.
	const b3Quat offset = _frame_offset();
	target_rotation = b3InvMulQuat(offset, b3MulQuat(godot_to_b3(p_target), offset));
	spring_hertz = p_hertz;
	spring_damping_ratio = p_damping_ratio;
	if (has_joint_id()) {
		const b3JointId id = get_joint_id();
		b3SphericalJoint_SetTargetRotation(id, target_rotation);
		b3SphericalJoint_SetSpringHertz(id, spring_hertz);
		b3SphericalJoint_SetSpringDampingRatio(id, spring_damping_ratio);
		b3SphericalJoint_EnableSpring(id, spring_enabled);
		b3Joint_WakeBodies(id);
	}
}

Dictionary Box3DSphericalJointImpl3D::get_drive() const {
	const bool live = has_joint_id();
	const b3JointId id = get_joint_id();
	const b3Quat offset = _frame_offset();
	const b3Quat target = live ? b3SphericalJoint_GetTargetRotation(id) : target_rotation;
	const b3Vec3 velocity = live ? b3SphericalJoint_GetMotorVelocity(id) : motor_velocity;
	Dictionary result;
	result["live"] = live;
	result["motor_enabled"] = live ? b3SphericalJoint_IsMotorEnabled(id) : motor_enabled;
	result["motor_velocity"] = b3_to_godot(b3RotateVector(offset, velocity));
	result["max_motor_torque"] = live ? b3SphericalJoint_GetMaxMotorTorque(id) : max_motor_torque;
	result["spring_enabled"] = live ? b3SphericalJoint_IsSpringEnabled(id) : spring_enabled;
	result["target_rotation"] = b3_to_godot(b3MulQuat(b3MulQuat(offset, target), b3Conjugate(offset))).normalized();
	result["spring_hertz"] = live ? b3SphericalJoint_GetSpringHertz(id) : spring_hertz;
	result["spring_damping_ratio"] = live ? b3SphericalJoint_GetSpringDampingRatio(id) : spring_damping_ratio;
	if (live) {
		result["motor_torque"] = b3_to_godot(b3SphericalJoint_GetMotorTorque(id));
		result["cone_angle"] = b3SphericalJoint_GetConeAngle(id);
		result["twist_angle"] = b3SphericalJoint_GetTwistAngle(id);
	}
	return result;
}
