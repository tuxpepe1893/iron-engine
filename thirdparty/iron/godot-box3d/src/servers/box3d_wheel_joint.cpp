#include <box3d/box3d.h>
#include "box3d_physics_server_3d.hpp"

#include "../joints/box3d_joint_impl_3d.hpp"
#include "../objects/box3d_body_impl_3d.hpp"
#include "../spaces/box3d_space_3d.hpp"

#include <godot_cpp/classes/os.hpp>
#include <cmath>

namespace {
// Keep only construction settings across space changes. A native ID belongs
// to one world and must never be restored after either body is detached.
class WheelJoint final : public Box3DJointImpl3D {
public:
	b3WheelJointDef settings = b3DefaultWheelJointDef();

	WheelJoint(Box3DBodyImpl3D *p_chassis, Box3DBodyImpl3D *p_wheel, const Transform3D &p_frame_a, const Transform3D &p_frame_b) :
			Box3DJointImpl3D(p_chassis, p_wheel, p_frame_a, p_frame_b) {
		set_collision_disabled(true);
	}

private:
	b3JointId _create_joint_id(b3WorldId p_world, b3BodyId p_a, b3BodyId p_b, b3Transform p_frame_a, b3Transform p_frame_b) override {
		b3WheelJointDef def = settings;
		def.base.bodyIdA = p_a;
		def.base.bodyIdB = p_b;
		def.base.localFrameA = p_frame_a;
		def.base.localFrameB = p_frame_b;
		def.base.collideConnected = !is_collision_disabled();
		return b3CreateWheelJoint(p_world, &def);
	}
};

bool valid_frame(const Transform3D &p_frame) {
	return p_frame.is_finite() && p_frame.basis.is_orthonormal() && p_frame.basis.determinant() > 0;
}
} // namespace

RID Box3DPhysicsServer3D::wheel_joint_create(const RID &p_chassis, const Transform3D &p_frame_a, const RID &p_wheel, const Transform3D &p_frame_b) {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) {
		return RID();
	}
	const RID rid = _joint_create();
	if (!wheel_joint_make(rid, p_chassis, p_frame_a, p_wheel, p_frame_b)) {
		joint_owner.free(rid);
		return RID();
	}
	return rid;
}

bool Box3DPhysicsServer3D::wheel_joint_make(const RID &p_joint, const RID &p_chassis, const Transform3D &p_frame_a, const RID &p_wheel, const Transform3D &p_frame_b) {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id() || !joint_owner.owns(p_joint) || !valid_frame(p_frame_a) || !valid_frame(p_frame_b)) {
		return false;
	}
	auto *chassis = body_owner.get_or_null(p_chassis);
	auto *wheel = body_owner.get_or_null(p_wheel);
	if (!chassis || !wheel || chassis == wheel || (chassis->get_space() && chassis->get_space()->is_locked()) ||
			(wheel->get_space() && wheel->get_space()->is_locked())) {
		return false;
	}
	auto *previous = joint_owner.get_or_null(p_joint);
	if (previous && previous->get_body_a() && previous->get_body_a()->get_space() && previous->get_body_a()->get_space()->is_locked()) {
		return false;
	}
	_joint_clear(p_joint);
	auto *joint = memnew(WheelJoint(chassis, wheel, p_frame_a, p_frame_b));
	joint_owner.replace(p_joint, joint);
	joint->set_rid(p_joint);
	joint->rebuild();
	return true;
}

bool Box3DPhysicsServer3D::wheel_joint_set_suspension(const RID &p_joint, bool p_enabled, real_t p_suspension_hertz, real_t p_suspension_damping_ratio) {
	auto *joint = dynamic_cast<WheelJoint *>(_get_native_joint(p_joint));
	if (!joint || !std::isfinite(p_suspension_hertz) ||
			p_suspension_hertz < 0 || !std::isfinite(p_suspension_damping_ratio) ||
			p_suspension_damping_ratio < 0) {
		return false;
	}
	joint->settings.enableSuspensionSpring = p_enabled;
	joint->settings.suspensionHertz = p_suspension_hertz;
	joint->settings.suspensionDampingRatio = p_suspension_damping_ratio;
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		b3WheelJoint_EnableSuspension(id, p_enabled);
		b3WheelJoint_SetSuspensionHertz(id, p_suspension_hertz);
		b3WheelJoint_SetSuspensionDampingRatio(id, p_suspension_damping_ratio);
		b3Joint_WakeBodies(id);
	}
	return true;
}

bool Box3DPhysicsServer3D::wheel_joint_set_suspension_limits(const RID &p_joint, bool p_enabled, real_t p_lower, real_t p_upper) {
	auto *joint = dynamic_cast<WheelJoint *>(_get_native_joint(p_joint));
	if (!joint || !std::isfinite(p_lower) ||
			!std::isfinite(p_upper) || p_lower > p_upper) {
		return false;
	}
	joint->settings.enableSuspensionLimit = p_enabled;
	joint->settings.lowerSuspensionLimit = p_lower;
	joint->settings.upperSuspensionLimit = p_upper;
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		b3WheelJoint_EnableSuspensionLimit(id, p_enabled);
		b3WheelJoint_SetSuspensionLimits(id, p_lower, p_upper);
		b3Joint_WakeBodies(id);
	}
	return true;
}

bool Box3DPhysicsServer3D::wheel_joint_set_spin_motor(const RID &p_joint, bool p_enabled, real_t p_spin_speed, real_t p_max_spin_torque) {
	auto *joint = dynamic_cast<WheelJoint *>(_get_native_joint(p_joint));
	if (!joint || !std::isfinite(p_spin_speed) ||
			!std::isfinite(p_max_spin_torque) || p_max_spin_torque < 0) {
		return false;
	}
	joint->settings.enableSpinMotor = p_enabled;
	joint->settings.spinSpeed = p_spin_speed;
	joint->settings.maxSpinTorque = p_max_spin_torque;
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		b3WheelJoint_EnableSpinMotor(id, p_enabled);
		b3WheelJoint_SetSpinMotorSpeed(id, p_spin_speed);
		b3WheelJoint_SetMaxSpinTorque(id, p_max_spin_torque);
		b3Joint_WakeBodies(id);
	}
	return true;
}

bool Box3DPhysicsServer3D::wheel_joint_set_steering(const RID &p_joint, bool p_enabled, real_t p_target_steering_angle, real_t p_steering_hertz, real_t p_steering_damping_ratio, real_t p_max_steering_torque) {
	auto *joint = dynamic_cast<WheelJoint *>(_get_native_joint(p_joint));
	if (!joint || !std::isfinite(p_target_steering_angle) ||
			!std::isfinite(p_steering_hertz) || p_steering_hertz < 0 ||
			!std::isfinite(p_steering_damping_ratio) || p_steering_damping_ratio < 0 ||
			!std::isfinite(p_max_steering_torque) || p_max_steering_torque < 0) {
		return false;
	}
	joint->settings.enableSteering = p_enabled;
	joint->settings.targetSteeringAngle = p_target_steering_angle;
	joint->settings.steeringHertz = p_steering_hertz;
	joint->settings.steeringDampingRatio = p_steering_damping_ratio;
	joint->settings.maxSteeringTorque = p_max_steering_torque;
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		b3WheelJoint_EnableSteering(id, p_enabled);
		b3WheelJoint_SetTargetSteeringAngle(id, p_target_steering_angle);
		b3WheelJoint_SetSteeringHertz(id, p_steering_hertz);
		b3WheelJoint_SetSteeringDampingRatio(id, p_steering_damping_ratio);
		b3WheelJoint_SetMaxSteeringTorque(id, p_max_steering_torque);
		b3Joint_WakeBodies(id);
	}
	return true;
}

bool Box3DPhysicsServer3D::wheel_joint_set_steering_limits(const RID &p_joint, bool p_enabled, real_t p_lower, real_t p_upper) {
	auto *joint = dynamic_cast<WheelJoint *>(_get_native_joint(p_joint));
	if (!joint || !std::isfinite(p_lower) ||
			!std::isfinite(p_upper) || p_lower > p_upper) {
		return false;
	}
	joint->settings.enableSteeringLimit = p_enabled;
	joint->settings.lowerSteeringLimit = p_lower;
	joint->settings.upperSteeringLimit = p_upper;
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		b3WheelJoint_EnableSteeringLimit(id, p_enabled);
		b3WheelJoint_SetSteeringLimits(id, p_lower, p_upper);
		b3Joint_WakeBodies(id);
	}
	return true;
}

Dictionary Box3DPhysicsServer3D::wheel_joint_get_state(const RID &p_joint) const {
	const auto *joint = dynamic_cast<const WheelJoint *>(_get_native_joint(p_joint));
	Dictionary state;
	if (!joint) {
		return state;
	}
	state["live"] = joint->has_joint_id();
	state["enable_suspension_spring"] = joint->settings.enableSuspensionSpring;
	state["suspension_hertz"] = joint->settings.suspensionHertz;
	state["suspension_damping_ratio"] = joint->settings.suspensionDampingRatio;
	state["enable_suspension_limit"] = joint->settings.enableSuspensionLimit;
	state["lower_suspension_limit"] = joint->settings.lowerSuspensionLimit;
	state["upper_suspension_limit"] = joint->settings.upperSuspensionLimit;
	state["enable_spin_motor"] = joint->settings.enableSpinMotor;
	state["spin_speed"] = joint->settings.spinSpeed;
	state["max_spin_torque"] = joint->settings.maxSpinTorque;
	state["enable_steering"] = joint->settings.enableSteering;
	state["target_steering_angle"] = joint->settings.targetSteeringAngle;
	state["steering_hertz"] = joint->settings.steeringHertz;
	state["steering_damping_ratio"] = joint->settings.steeringDampingRatio;
	state["max_steering_torque"] = joint->settings.maxSteeringTorque;
	state["enable_steering_limit"] = joint->settings.enableSteeringLimit;
	state["lower_steering_limit"] = joint->settings.lowerSteeringLimit;
	state["upper_steering_limit"] = joint->settings.upperSteeringLimit;
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		state["actual_spin_speed"] = b3WheelJoint_GetSpinSpeed(id);
		state["spin_torque"] = b3WheelJoint_GetSpinTorque(id);
		state["steering_angle"] = b3WheelJoint_GetSteeringAngle(id);
		state["steering_torque"] = b3WheelJoint_GetSteeringTorque(id);
	}
	return state;
}
