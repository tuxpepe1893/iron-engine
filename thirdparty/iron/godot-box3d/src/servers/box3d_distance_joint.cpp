#include "box3d_physics_server_3d.hpp"

#include "../joints/box3d_joint_impl_3d.hpp"
#include "../objects/box3d_body_impl_3d.hpp"
#include "../spaces/box3d_space_3d.hpp"

#include <box3d/box3d.h>
#include <box3d/constants.h>
#include <godot_cpp/classes/os.hpp>
#include <cmath>

namespace {
class DistanceJoint final : public Box3DJointImpl3D {
public:
	// Only the local anchors and scalar settings survive a world change.
	b3DistanceJointDef settings = b3DefaultDistanceJointDef();

	DistanceJoint(Box3DBodyImpl3D *p_a, Box3DBodyImpl3D *p_b, const Vector3 &p_local_a, const Vector3 &p_local_b, float p_length) :
			Box3DJointImpl3D(p_a, p_b, Transform3D(Basis(), p_local_a), Transform3D(Basis(), p_local_b)) {
		settings.length = p_length;
		settings.minLength = B3_LINEAR_SLOP;
		set_collision_disabled(true);
	}

private:
	b3JointId _create_joint_id(b3WorldId p_world, b3BodyId p_a, b3BodyId p_b, b3Transform p_frame_a, b3Transform p_frame_b) override {
		b3DistanceJointDef def = settings;
		def.base.bodyIdA = p_a;
		def.base.bodyIdB = p_b;
		def.base.localFrameA = p_frame_a;
		def.base.localFrameB = p_frame_b;
		def.base.collideConnected = !is_collision_disabled();
		return b3CreateDistanceJoint(p_world, &def);
	}
};

bool valid_length(real_t p_length) {
	return std::isfinite(p_length) && p_length > 0 && p_length <= B3_HUGE;
}

bool locked(const Box3DBodyImpl3D *p_body) {
	return p_body && p_body->get_space() && p_body->get_space()->is_locked();
}
} // namespace

RID Box3DPhysicsServer3D::distance_joint_create(const RID &p_body_a, const Vector3 &p_local_a, const RID &p_body_b, const Vector3 &p_local_b, real_t p_length) {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return RID(); }
	const RID rid = _joint_create();
	if (!distance_joint_make(rid, p_body_a, p_local_a, p_body_b, p_local_b, p_length)) {
		joint_owner.free(rid);
		return RID();
	}
	return rid;
}

bool Box3DPhysicsServer3D::distance_joint_make(const RID &p_joint, const RID &p_body_a, const Vector3 &p_local_a, const RID &p_body_b, const Vector3 &p_local_b, real_t p_length) {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id() || !joint_owner.owns(p_joint) ||
			!valid_length(p_length) || !p_local_a.is_finite() || !p_local_b.is_finite()) {
		return false;
	}
	auto *a = body_owner.get_or_null(p_body_a);
	auto *b = body_owner.get_or_null(p_body_b);
	const auto *previous = joint_owner.get_or_null(p_joint);
	if (!a || (p_body_b.is_valid() && !b) || a == b || locked(a) || locked(b) ||
			(previous && (locked(previous->get_body_a()) || locked(previous->get_body_b())))) {
		return false;
	}
	auto *joint = memnew(DistanceJoint(a, b, p_local_a, p_local_b, MAX(p_length, B3_LINEAR_SLOP)));
	_joint_clear(p_joint);
	joint->set_rid(p_joint);
	joint_owner.replace(p_joint, joint);
	joint->rebuild();
	return true;
}

bool Box3DPhysicsServer3D::distance_joint_set_length(const RID &p_joint, real_t p_length) {
	auto *joint = dynamic_cast<DistanceJoint *>(_get_native_joint(p_joint));
	if (!joint || !valid_length(p_length)) { return false; }
	joint->settings.length = MAX(p_length, B3_LINEAR_SLOP);
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		b3DistanceJoint_SetLength(id, joint->settings.length);
		b3Joint_WakeBodies(id);
	}
	return true;
}

bool Box3DPhysicsServer3D::distance_joint_set_spring(const RID &p_joint, bool p_enabled, real_t p_hertz, real_t p_damping_ratio) {
	auto *joint = dynamic_cast<DistanceJoint *>(_get_native_joint(p_joint));
	if (!joint || !std::isfinite(p_hertz) || p_hertz < 0 || !std::isfinite(p_damping_ratio) || p_damping_ratio < 0) { return false; }
	joint->settings.enableSpring = p_enabled;
	joint->settings.hertz = p_hertz;
	joint->settings.dampingRatio = p_damping_ratio;
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		b3DistanceJoint_SetSpringHertz(id, p_hertz);
		b3DistanceJoint_SetSpringDampingRatio(id, p_damping_ratio);
		b3DistanceJoint_EnableSpring(id, p_enabled);
		b3Joint_WakeBodies(id);
	}
	return true;
}

bool Box3DPhysicsServer3D::distance_joint_set_spring_force_range(const RID &p_joint, real_t p_lower, real_t p_upper) {
	auto *joint = dynamic_cast<DistanceJoint *>(_get_native_joint(p_joint));
	if (!joint || !std::isfinite(p_lower) || !std::isfinite(p_upper) || p_lower > p_upper) { return false; }
	joint->settings.lowerSpringForce = p_lower;
	joint->settings.upperSpringForce = p_upper;
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		b3DistanceJoint_SetSpringForceRange(id, p_lower, p_upper);
		b3Joint_WakeBodies(id);
	}
	return true;
}

bool Box3DPhysicsServer3D::distance_joint_set_limits(const RID &p_joint, bool p_enabled, real_t p_lower, real_t p_upper) {
	auto *joint = dynamic_cast<DistanceJoint *>(_get_native_joint(p_joint));
	if (!joint || !std::isfinite(p_lower) || p_lower < 0 || !std::isfinite(p_upper) || p_upper > B3_HUGE || p_lower > p_upper) { return false; }
	joint->settings.enableLimit = p_enabled;
	joint->settings.minLength = MAX(p_lower, B3_LINEAR_SLOP);
	joint->settings.maxLength = MAX(p_upper, B3_LINEAR_SLOP);
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		b3DistanceJoint_SetLengthRange(id, joint->settings.minLength, joint->settings.maxLength);
		b3DistanceJoint_EnableLimit(id, p_enabled);
		b3Joint_WakeBodies(id);
	}
	return true;
}

bool Box3DPhysicsServer3D::distance_joint_set_motor(const RID &p_joint, bool p_enabled, real_t p_speed, real_t p_max_force) {
	auto *joint = dynamic_cast<DistanceJoint *>(_get_native_joint(p_joint));
	if (!joint || !std::isfinite(p_speed) || !std::isfinite(p_max_force) || p_max_force < 0) { return false; }
	joint->settings.enableMotor = p_enabled;
	joint->settings.motorSpeed = p_speed;
	joint->settings.maxMotorForce = p_max_force;
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		b3DistanceJoint_SetMotorSpeed(id, p_speed);
		b3DistanceJoint_SetMaxMotorForce(id, p_max_force);
		b3DistanceJoint_EnableMotor(id, p_enabled);
		b3Joint_WakeBodies(id);
	}
	return true;
}

Dictionary Box3DPhysicsServer3D::distance_joint_get_drive(const RID &p_joint) const {
	const auto *joint = dynamic_cast<const DistanceJoint *>(_get_native_joint(p_joint));
	Dictionary result;
	if (!joint) { return result; }
	const bool live = joint->has_joint_id();
	const auto id = joint->get_joint_id();
	const auto &def = joint->settings;
	result["live"] = live;
	result["length"] = live ? b3DistanceJoint_GetLength(id) : def.length;
	result["spring_enabled"] = live ? b3DistanceJoint_IsSpringEnabled(id) : def.enableSpring;
	result["spring_hertz"] = live ? b3DistanceJoint_GetSpringHertz(id) : def.hertz;
	result["spring_damping_ratio"] = live ? b3DistanceJoint_GetSpringDampingRatio(id) : def.dampingRatio;
	float lower = def.lowerSpringForce;
	float upper = def.upperSpringForce;
	if (live) { b3DistanceJoint_GetSpringForceRange(id, &lower, &upper); }
	result["lower_spring_force"] = lower;
	result["upper_spring_force"] = upper;
	result["limits_enabled"] = live ? b3DistanceJoint_IsLimitEnabled(id) : def.enableLimit;
	result["lower_limit"] = live ? b3DistanceJoint_GetMinLength(id) : def.minLength;
	result["upper_limit"] = live ? b3DistanceJoint_GetMaxLength(id) : def.maxLength;
	result["motor_enabled"] = live ? b3DistanceJoint_IsMotorEnabled(id) : def.enableMotor;
	result["motor_speed"] = live ? b3DistanceJoint_GetMotorSpeed(id) : def.motorSpeed;
	result["max_motor_force"] = live ? b3DistanceJoint_GetMaxMotorForce(id) : def.maxMotorForce;
	if (live) {
		const auto a = b3Joint_GetBodyA(id);
		const auto b = b3Joint_GetBodyB(id);
		const auto pa = b3Body_GetWorldPoint(a, b3Joint_GetLocalFrameA(id).p);
		const auto pb = b3Body_GetWorldPoint(b, b3Joint_GetLocalFrameB(id).p);
		const auto velocity = b3Sub(b3Body_GetWorldPointVelocity(b, pb), b3Body_GetWorldPointVelocity(a, pa));
		result["current_length"] = b3DistanceJoint_GetCurrentLength(id);
		result["speed"] = b3Dot(velocity, b3Normalize(b3SubPos(pb, pa)));
		result["motor_force"] = b3DistanceJoint_GetMotorForce(id);
	}
	return result;
}
