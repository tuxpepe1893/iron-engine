#include "box3d_hinge_joint_impl_3d.hpp"

#include <box3d/box3d.h>

Box3DHingeJointImpl3D::Box3DHingeJointImpl3D(
		Box3DBodyImpl3D* p_body_a,
		Box3DBodyImpl3D* p_body_b,
		const Transform3D& p_local_frame_a,
		const Transform3D& p_local_frame_b) :
		Box3DJointImpl3D(p_body_a, p_body_b, p_local_frame_a, p_local_frame_b) {
}

b3JointId Box3DHingeJointImpl3D::_create_joint_id(b3WorldId p_world_id, b3BodyId p_body_a, b3BodyId p_body_b, b3Transform p_local_frame_a, b3Transform p_local_frame_b) {
	b3RevoluteJointDef def = b3DefaultRevoluteJointDef();
	def.base.bodyIdA = p_body_a;
	def.base.bodyIdB = p_body_b;
	def.base.localFrameA = p_local_frame_a;
	def.base.localFrameB = p_local_frame_b;
	def.enableSpring = enable_spring;
	def.targetAngle = spring_target;
	def.hertz = spring_hertz;
	def.dampingRatio = spring_damping_ratio;
	def.maxSpringTorque = spring_max_torque;
	def.enableLimit = use_limit;
	def.lowerAngle = (float)limit_lower;
	def.upperAngle = (float)limit_upper;
	def.enableMotor = enable_motor;
	def.motorSpeed = (float)motor_target_velocity;
	def.maxMotorTorque = (float)motor_max_impulse;

	const b3JointId new_joint_id = b3CreateRevoluteJoint(p_world_id, &def);
	if (B3_IS_NON_NULL(new_joint_id) && (bias != real_t(0.3) || limit_bias != real_t(0.3) || limit_softness != real_t(0.9) || limit_relaxation != 1)) {
		_apply_tuning(new_joint_id);
	}
	return new_joint_id;
}

real_t Box3DHingeJointImpl3D::get_param(Param p_param) const {
	switch (p_param) {
		case PhysicsServer3D::HINGE_JOINT_BIAS:
			return bias;
		case PhysicsServer3D::HINGE_JOINT_LIMIT_UPPER:
			return limit_upper;
		case PhysicsServer3D::HINGE_JOINT_LIMIT_LOWER:
			return limit_lower;
		case PhysicsServer3D::HINGE_JOINT_LIMIT_BIAS:
			return limit_bias;
		case PhysicsServer3D::HINGE_JOINT_LIMIT_SOFTNESS:
			return limit_softness;
		case PhysicsServer3D::HINGE_JOINT_LIMIT_RELAXATION:
			return limit_relaxation;
		case PhysicsServer3D::HINGE_JOINT_MOTOR_TARGET_VELOCITY:
			return motor_target_velocity;
		case PhysicsServer3D::HINGE_JOINT_MOTOR_MAX_IMPULSE:
			return motor_max_impulse;
		default:
			return 0.0;
	}
}

void Box3DHingeJointImpl3D::set_param(Param p_param, real_t p_value) {
	ERR_FAIL_COND(!Math::is_finite(p_value));
	switch (p_param) {
		case PhysicsServer3D::HINGE_JOINT_BIAS:
			ERR_FAIL_COND(p_value < 0 || p_value > 1);
			if (bias == p_value) {
				return;
			}
			bias = p_value;
			if (has_joint_id()) {
				_apply_tuning(get_joint_id());
			}
			break;
		case PhysicsServer3D::HINGE_JOINT_LIMIT_UPPER:
			limit_upper = p_value;
			_apply_limit();
			break;
		case PhysicsServer3D::HINGE_JOINT_LIMIT_LOWER:
			limit_lower = p_value;
			_apply_limit();
			break;
		case PhysicsServer3D::HINGE_JOINT_LIMIT_BIAS:
			ERR_FAIL_COND(p_value < 0 || p_value > 1);
			if (limit_bias == p_value) {
				return;
			}
			limit_bias = p_value;
			if (has_joint_id()) {
				_apply_tuning(get_joint_id());
			}
			break;
		case PhysicsServer3D::HINGE_JOINT_LIMIT_SOFTNESS:
			ERR_FAIL_COND(p_value < 0 || p_value > 16);
			if (limit_softness == p_value) {
				return;
			}
			limit_softness = p_value;
			if (has_joint_id()) {
				_apply_tuning(get_joint_id());
			}
			break;
		case PhysicsServer3D::HINGE_JOINT_LIMIT_RELAXATION:
			ERR_FAIL_COND(p_value < 0 || p_value > 16);
			if (limit_relaxation == p_value) {
				return;
			}
			limit_relaxation = p_value;
			if (has_joint_id()) {
				_apply_tuning(get_joint_id());
			}
			break;
		case PhysicsServer3D::HINGE_JOINT_MOTOR_TARGET_VELOCITY:
			motor_target_velocity = p_value;
			_apply_motor();
			break;
		case PhysicsServer3D::HINGE_JOINT_MOTOR_MAX_IMPULSE:
			ERR_FAIL_COND(p_value < 0);
			motor_max_impulse = p_value;
			_apply_motor();
			break;
		default:
			break;
	}
}

bool Box3DHingeJointImpl3D::get_flag(Flag p_flag) const {
	switch (p_flag) {
		case PhysicsServer3D::HINGE_JOINT_FLAG_USE_LIMIT:
			return use_limit;
		case PhysicsServer3D::HINGE_JOINT_FLAG_ENABLE_MOTOR:
			return enable_motor;
		default:
			return false;
	}
}

void Box3DHingeJointImpl3D::set_flag(Flag p_flag, bool p_enabled) {
	switch (p_flag) {
		case PhysicsServer3D::HINGE_JOINT_FLAG_USE_LIMIT:
			use_limit = p_enabled;
			_apply_limit();
			break;
		case PhysicsServer3D::HINGE_JOINT_FLAG_ENABLE_MOTOR:
			enable_motor = p_enabled;
			_apply_motor();
			break;
		default:
			break;
	}
}

void Box3DHingeJointImpl3D::_apply_tuning(b3JointId p_id) const {
	// HingeJoint3D defaults map to unit scales, preserving Box3D's native response.
	b3RevoluteJoint_SetTuning(p_id, (float)bias / 0.3f, (float)limit_bias / 0.3f,
			(float)limit_softness / 0.9f, (float)limit_relaxation);
}

void Box3DHingeJointImpl3D::_apply_limit() {
	if (has_joint_id()) {
		b3RevoluteJoint_SetLimits(get_joint_id(), (float)limit_lower, (float)limit_upper);
		b3RevoluteJoint_EnableLimit(get_joint_id(), use_limit);
		b3Joint_WakeBodies(get_joint_id());
	}
}

void Box3DHingeJointImpl3D::_apply_motor() {
	if (has_joint_id()) {
		b3RevoluteJoint_SetMotorSpeed(get_joint_id(), (float)motor_target_velocity);
		b3RevoluteJoint_SetMaxMotorTorque(get_joint_id(), (float)motor_max_impulse);
		b3RevoluteJoint_EnableMotor(get_joint_id(), enable_motor);
		b3Joint_WakeBodies(get_joint_id());
	}
}

void Box3DHingeJointImpl3D::set_motor(bool p_enabled, real_t p_speed, real_t p_max_torque) {
	enable_motor = p_enabled;
	motor_target_velocity = p_speed;
	// Preserve the adapter's existing mapping of MOTOR_MAX_IMPULSE to native torque.
	motor_max_impulse = p_max_torque;
	_apply_motor();
}

void Box3DHingeJointImpl3D::set_spring(bool p_enabled, real_t p_target, real_t p_hertz, real_t p_damping_ratio, real_t p_max_torque) {
	enable_spring = p_enabled;
	spring_target = p_target;
	spring_hertz = p_hertz;
	spring_damping_ratio = p_damping_ratio;
	spring_max_torque = p_max_torque;
	if (has_joint_id()) {
		const b3JointId id = get_joint_id();
		b3RevoluteJoint_SetTargetAngle(id, spring_target);
		b3RevoluteJoint_SetSpringHertz(id, spring_hertz);
		b3RevoluteJoint_SetSpringDampingRatio(id, spring_damping_ratio);
		b3RevoluteJoint_SetMaxSpringTorque(id, spring_max_torque);
		b3RevoluteJoint_EnableSpring(id, enable_spring);
		b3Joint_WakeBodies(id);
	}
}

Dictionary Box3DHingeJointImpl3D::get_drive() const {
	const bool live = has_joint_id();
	const b3JointId id = get_joint_id();
	Dictionary result;
	result["live"] = live;
	result["motor_enabled"] = live ? b3RevoluteJoint_IsMotorEnabled(id) : enable_motor;
	result["motor_speed"] = live ? b3RevoluteJoint_GetMotorSpeed(id) : motor_target_velocity;
	result["max_motor_torque"] = live ? b3RevoluteJoint_GetMaxMotorTorque(id) : motor_max_impulse;
	result["spring_enabled"] = live ? b3RevoluteJoint_IsSpringEnabled(id) : enable_spring;
	result["target_angle"] = live ? b3RevoluteJoint_GetTargetAngle(id) : spring_target;
	result["spring_hertz"] = live ? b3RevoluteJoint_GetSpringHertz(id) : spring_hertz;
	result["spring_damping_ratio"] = live ? b3RevoluteJoint_GetSpringDampingRatio(id) : spring_damping_ratio;
	result["max_spring_torque"] = live ? b3RevoluteJoint_GetMaxSpringTorque(id) : spring_max_torque;
	result["limits_enabled"] = live ? b3RevoluteJoint_IsLimitEnabled(id) : use_limit;
	// Report the effective bounds, matching b3CreateRevoluteJoint during detachment.
	const real_t bound = 0.99f * B3_PI;
	result["lower_limit"] = live ? b3RevoluteJoint_GetLowerLimit(id) : CLAMP(MIN(limit_lower, limit_upper), -bound, bound);
	result["upper_limit"] = live ? b3RevoluteJoint_GetUpperLimit(id) : CLAMP(MAX(limit_lower, limit_upper), -bound, bound);
	if (live) {
		const b3BodyId a = b3Joint_GetBodyA(id);
		const b3BodyId b = b3Joint_GetBodyB(id);
		const b3Quat frame = b3MulQuat(b3Body_GetRotation(a), b3Joint_GetLocalFrameA(id).q);
		const b3Vec3 axis = b3RotateVector(frame, b3Vec3_axisZ);
		result["angle"] = b3RevoluteJoint_GetAngle(id);
		result["speed"] = b3Dot(axis, b3Sub(b3Body_GetAngularVelocity(b), b3Body_GetAngularVelocity(a)));
		result["motor_torque"] = b3RevoluteJoint_GetMotorTorque(id);
	}
	return result;
}
