#include "box3d_slider_joint_impl_3d.hpp"

#include <box3d/box3d.h>

Box3DSliderJointImpl3D::Box3DSliderJointImpl3D(
		Box3DBodyImpl3D* p_body_a,
		Box3DBodyImpl3D* p_body_b,
		const Transform3D& p_local_frame_a,
		const Transform3D& p_local_frame_b) :
		Box3DJointImpl3D(p_body_a, p_body_b, p_local_frame_a, p_local_frame_b) {
	// Preserve free motion and full alignment for direct-server callers.
	// SliderJoint3D supplies its own scene defaults through set_param.
	tuning[PhysicsServer3D::SLIDER_JOINT_LINEAR_LIMIT_SOFTNESS] = 1;
	tuning[PhysicsServer3D::SLIDER_JOINT_ANGULAR_LIMIT_SOFTNESS] = 1;
	tuning[PhysicsServer3D::SLIDER_JOINT_LINEAR_MOTION_SOFTNESS] = 1;
	tuning[PhysicsServer3D::SLIDER_JOINT_ANGULAR_MOTION_SOFTNESS] = 1;
	tuning[PhysicsServer3D::SLIDER_JOINT_LINEAR_ORTHOGONAL_SOFTNESS] = 1;
	tuning[PhysicsServer3D::SLIDER_JOINT_ANGULAR_ORTHOGONAL_SOFTNESS] = 1;
	tuning[PhysicsServer3D::SLIDER_JOINT_LINEAR_ORTHOGONAL_RESTITUTION] = 1;
	tuning[PhysicsServer3D::SLIDER_JOINT_ANGULAR_ORTHOGONAL_RESTITUTION] = 1;
}

b3JointId Box3DSliderJointImpl3D::_create_joint_id(b3WorldId p_world_id, b3BodyId p_body_a, b3BodyId p_body_b, b3Transform p_local_frame_a, b3Transform p_local_frame_b) {
	b3PrismaticJointDef def = b3DefaultPrismaticJointDef();
	def.base.bodyIdA = p_body_a;
	def.base.bodyIdB = p_body_b;
	def.base.localFrameA = p_local_frame_a;
	def.base.localFrameB = p_local_frame_b;
	def.enableMotor = motor_enabled;
	def.motorSpeed = motor_speed;
	def.maxMotorForce = max_motor_force;
	def.enableSpring = spring_enabled;
	def.targetTranslation = spring_target;
	def.hertz = spring_hertz;
	def.dampingRatio = spring_damping_ratio;
	def.enableLimit = limits_enabled;
	// The standard API sets one bound at a time. Match b3PrismaticJoint_SetLimits during rebuilds.
	def.lowerTranslation = MIN(limit_lower, limit_upper);
	def.upperTranslation = MAX(limit_lower, limit_upper);
	const b3JointId id = b3CreatePrismaticJoint(p_world_id, &def);
	if (B3_IS_NON_NULL(id) && (twist_lower != 0 || twist_upper != 0)) {
		b3PrismaticJoint_SetTwistLimits(id, twist_lower, twist_upper);
	}
	if (B3_IS_NON_NULL(id)) {
		_apply_stop(id, false);
		_apply_stop(id, true);
		_apply_axis(id, false);
		_apply_axis(id, true);
	}
	return id;
}

void Box3DSliderJointImpl3D::_apply_stop(b3JointId p_id, bool p_angular) const {
	b3PrismaticJoint_SetLimitTuning(p_id, p_angular,
			tuning[p_angular ? PhysicsServer3D::SLIDER_JOINT_ANGULAR_LIMIT_SOFTNESS : PhysicsServer3D::SLIDER_JOINT_LINEAR_LIMIT_SOFTNESS],
			tuning[p_angular ? PhysicsServer3D::SLIDER_JOINT_ANGULAR_LIMIT_RESTITUTION : PhysicsServer3D::SLIDER_JOINT_LINEAR_LIMIT_RESTITUTION],
			tuning[p_angular ? PhysicsServer3D::SLIDER_JOINT_ANGULAR_LIMIT_DAMPING : PhysicsServer3D::SLIDER_JOINT_LINEAR_LIMIT_DAMPING]);
}

void Box3DSliderJointImpl3D::_apply_axis(b3JointId p_id, bool p_angular) const {
	using P = PhysicsServer3D;
	const real_t mobility = tuning[p_angular ? P::SLIDER_JOINT_ANGULAR_MOTION_SOFTNESS : P::SLIDER_JOINT_LINEAR_MOTION_SOFTNESS];
	const real_t drag = tuning[p_angular ? P::SLIDER_JOINT_ANGULAR_MOTION_DAMPING : P::SLIDER_JOINT_LINEAR_MOTION_DAMPING];
	const real_t softness = tuning[p_angular ? P::SLIDER_JOINT_ANGULAR_ORTHOGONAL_SOFTNESS : P::SLIDER_JOINT_LINEAR_ORTHOGONAL_SOFTNESS];
	const real_t recovery = tuning[p_angular ? P::SLIDER_JOINT_ANGULAR_ORTHOGONAL_RESTITUTION : P::SLIDER_JOINT_LINEAR_ORTHOGONAL_RESTITUTION];
	const real_t damping = tuning[p_angular ? P::SLIDER_JOINT_ANGULAR_ORTHOGONAL_DAMPING : P::SLIDER_JOINT_LINEAR_ORTHOGONAL_DAMPING];

	// A rail has no perpendicular impact surface. Restitution here restores
	// alignment, while the end stops handle actual rebound.
	const real_t alignment = MIN(softness, real_t(1)) * MIN(recovery, real_t(1)) / (1 + damping);
	const double rate = (double)drag / MAX(mobility, real_t(0.01));
	b3PrismaticJoint_SetAxisTuning(p_id, p_angular, (float)MIN(rate, (double)FLT_MAX), (float)alignment);
}

real_t Box3DSliderJointImpl3D::get_param(Param p_param) const {
	switch (p_param) {
		case PhysicsServer3D::SLIDER_JOINT_ANGULAR_LIMIT_LOWER:
			return twist_lower;
		case PhysicsServer3D::SLIDER_JOINT_ANGULAR_LIMIT_UPPER:
			return twist_upper;
		case PhysicsServer3D::SLIDER_JOINT_LINEAR_LIMIT_UPPER:
			return limit_upper;
		case PhysicsServer3D::SLIDER_JOINT_LINEAR_LIMIT_LOWER:
			return limit_lower;
		default:
			ERR_FAIL_INDEX_V((int)p_param, PhysicsServer3D::SLIDER_JOINT_MAX, 0);
			return tuning[p_param];
	}
}

void Box3DSliderJointImpl3D::set_param(Param p_param, real_t p_value) {
	ERR_FAIL_COND(!Math::is_finite(p_value));
	switch (p_param) {
		case PhysicsServer3D::SLIDER_JOINT_ANGULAR_LIMIT_LOWER:
		case PhysicsServer3D::SLIDER_JOINT_ANGULAR_LIMIT_UPPER:
			if (p_param == PhysicsServer3D::SLIDER_JOINT_ANGULAR_LIMIT_LOWER) {
				twist_lower = p_value;
			} else {
				twist_upper = p_value;
			}
			if (has_joint_id()) {
				b3PrismaticJoint_SetTwistLimits(get_joint_id(), twist_lower, twist_upper);
			}
			break;
		case PhysicsServer3D::SLIDER_JOINT_LINEAR_LIMIT_UPPER:
			limit_upper = p_value;
			_apply_limit();
			break;
		case PhysicsServer3D::SLIDER_JOINT_LINEAR_LIMIT_LOWER:
			limit_lower = p_value;
			_apply_limit();
			break;
		default: {
			ERR_FAIL_INDEX((int)p_param, PhysicsServer3D::SLIDER_JOINT_MAX);
			ERR_FAIL_COND(p_value < 0);
			if (tuning[p_param] == p_value) { return; }
			tuning[p_param] = p_value;
			if (!has_joint_id()) { return; }
			const bool angular = p_param >= PhysicsServer3D::SLIDER_JOINT_ANGULAR_LIMIT_UPPER;
			switch (p_param) {
				case PhysicsServer3D::SLIDER_JOINT_LINEAR_LIMIT_SOFTNESS:
				case PhysicsServer3D::SLIDER_JOINT_LINEAR_LIMIT_RESTITUTION:
				case PhysicsServer3D::SLIDER_JOINT_LINEAR_LIMIT_DAMPING:
				case PhysicsServer3D::SLIDER_JOINT_ANGULAR_LIMIT_SOFTNESS:
				case PhysicsServer3D::SLIDER_JOINT_ANGULAR_LIMIT_RESTITUTION:
				case PhysicsServer3D::SLIDER_JOINT_ANGULAR_LIMIT_DAMPING:
					_apply_stop(get_joint_id(), angular);
					break;
				case PhysicsServer3D::SLIDER_JOINT_LINEAR_MOTION_RESTITUTION:
				case PhysicsServer3D::SLIDER_JOINT_ANGULAR_MOTION_RESTITUTION:
					// Retain for round-tripping. There is no impact during free travel.
					break;
				default:
					_apply_axis(get_joint_id(), angular);
					break;
			}
		}
	}
}

void Box3DSliderJointImpl3D::_apply_limit() {
	if (has_joint_id()) {
		b3PrismaticJoint_SetLimits(get_joint_id(), limit_lower, limit_upper);
		b3PrismaticJoint_EnableLimit(get_joint_id(), limits_enabled);
		b3Joint_WakeBodies(get_joint_id());
	}
}

void Box3DSliderJointImpl3D::set_limits(bool p_enabled, real_t p_lower, real_t p_upper) {
	limits_enabled = p_enabled;
	limit_lower = p_lower;
	limit_upper = p_upper;
	_apply_limit();
}

void Box3DSliderJointImpl3D::set_motor(bool p_enabled, real_t p_speed, real_t p_max_force) {
	motor_enabled = p_enabled;
	motor_speed = p_speed;
	max_motor_force = p_max_force;
	if (has_joint_id()) {
		const b3JointId id = get_joint_id();
		b3PrismaticJoint_SetMotorSpeed(id, motor_speed);
		b3PrismaticJoint_SetMaxMotorForce(id, max_motor_force);
		b3PrismaticJoint_EnableMotor(id, motor_enabled);
		b3Joint_WakeBodies(id);
	}
}

void Box3DSliderJointImpl3D::set_spring(bool p_enabled, real_t p_target, real_t p_hertz, real_t p_damping_ratio) {
	spring_enabled = p_enabled;
	spring_target = p_target;
	spring_hertz = p_hertz;
	spring_damping_ratio = p_damping_ratio;
	if (has_joint_id()) {
		const b3JointId id = get_joint_id();
		b3PrismaticJoint_SetTargetTranslation(id, spring_target);
		b3PrismaticJoint_SetSpringHertz(id, spring_hertz);
		b3PrismaticJoint_SetSpringDampingRatio(id, spring_damping_ratio);
		b3PrismaticJoint_EnableSpring(id, spring_enabled);
		b3Joint_WakeBodies(id);
	}
}

Dictionary Box3DSliderJointImpl3D::get_drive() const {
	const bool live = has_joint_id();
	const b3JointId id = get_joint_id();
	Dictionary result;
	result["live"] = live;
	result["motor_enabled"] = live ? b3PrismaticJoint_IsMotorEnabled(id) : motor_enabled;
	result["motor_speed"] = live ? b3PrismaticJoint_GetMotorSpeed(id) : motor_speed;
	result["max_motor_force"] = live ? b3PrismaticJoint_GetMaxMotorForce(id) : max_motor_force;
	result["spring_enabled"] = live ? b3PrismaticJoint_IsSpringEnabled(id) : spring_enabled;
	result["target_translation"] = live ? b3PrismaticJoint_GetTargetTranslation(id) : spring_target;
	result["spring_hertz"] = live ? b3PrismaticJoint_GetSpringHertz(id) : spring_hertz;
	result["spring_damping_ratio"] = live ? b3PrismaticJoint_GetSpringDampingRatio(id) : spring_damping_ratio;
	result["limits_enabled"] = live ? b3PrismaticJoint_IsLimitEnabled(id) : limits_enabled;
	result["lower_limit"] = live ? b3PrismaticJoint_GetLowerLimit(id) : MIN(limit_lower, limit_upper);
	result["upper_limit"] = live ? b3PrismaticJoint_GetUpperLimit(id) : MAX(limit_lower, limit_upper);
	if (live) {
		result["translation"] = b3PrismaticJoint_GetTranslation(id);
		result["speed"] = b3PrismaticJoint_GetSpeed(id);
		result["motor_force"] = b3PrismaticJoint_GetMotorForce(id);
	}
	return result;
}
