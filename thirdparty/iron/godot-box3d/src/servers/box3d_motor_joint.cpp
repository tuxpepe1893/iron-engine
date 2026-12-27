#include "box3d_physics_server_3d.hpp"

#include "../joints/box3d_joint_impl_3d.hpp"
#include "../misc/type_conversions.hpp"
#include "../objects/box3d_body_impl_3d.hpp"
#include "../spaces/box3d_space_3d.hpp"

#include <box3d/box3d.h>
#include <godot_cpp/classes/os.hpp>
#include <cmath>

namespace {
class MotorJoint final : public Box3DJointImpl3D {
public:
	b3MotorJointDef settings = b3DefaultMotorJointDef();

	MotorJoint(Box3DBodyImpl3D *p_a, Box3DBodyImpl3D *p_b, const Transform3D &p_frame_a, const Transform3D &p_frame_b) :
			Box3DJointImpl3D(p_a, p_b, p_frame_a, p_frame_b) {
		set_collision_disabled(true);
	}

private:
	b3JointId _create_joint_id(b3WorldId p_world, b3BodyId p_a, b3BodyId p_b, b3Transform p_frame_a, b3Transform p_frame_b) override {
		b3MotorJointDef def = settings;
		def.base.bodyIdA = p_a;
		def.base.bodyIdB = p_b;
		def.base.localFrameA = p_frame_a;
		def.base.localFrameB = p_frame_b;
		def.base.collideConnected = !is_collision_disabled();
		return b3CreateMotorJoint(p_world, &def);
	}
};

bool valid_motor_frame(const Transform3D &p_frame) {
	return p_frame.is_finite() && p_frame.basis.is_orthonormal() && p_frame.basis.determinant() > 0;
}

bool motor_body_locked(const Box3DBodyImpl3D *p_body) {
	return p_body && p_body->get_space() && p_body->get_space()->is_locked();
}

bool valid_motor_spring(real_t p_hertz, real_t p_damping_ratio) {
	return std::isfinite(p_hertz) && p_hertz >= 0 && std::isfinite(p_damping_ratio) && p_damping_ratio >= 0;
}
} // namespace

RID Box3DPhysicsServer3D::motor_joint_create(const RID &p_body_a, const Transform3D &p_frame_a, const RID &p_body_b, const Transform3D &p_frame_b) {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return RID(); }
	const RID rid = _joint_create();
	if (!motor_joint_make(rid, p_body_a, p_frame_a, p_body_b, p_frame_b)) {
		joint_owner.free(rid);
		return RID();
	}
	return rid;
}

bool Box3DPhysicsServer3D::motor_joint_make(const RID &p_joint, const RID &p_body_a, const Transform3D &p_frame_a, const RID &p_body_b, const Transform3D &p_frame_b) {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id() || !joint_owner.owns(p_joint) ||
			!valid_motor_frame(p_frame_a) || !valid_motor_frame(p_frame_b)) {
		return false;
	}
	auto *a = body_owner.get_or_null(p_body_a);
	auto *b = body_owner.get_or_null(p_body_b);
	const auto *previous = joint_owner.get_or_null(p_joint);
	if (!a || (p_body_b.is_valid() && !b) || a == b || motor_body_locked(a) || motor_body_locked(b) ||
			(previous && (motor_body_locked(previous->get_body_a()) || motor_body_locked(previous->get_body_b())))) {
		return false;
	}
	auto *joint = memnew(MotorJoint(a, b, p_frame_a, p_frame_b));
	_joint_clear(p_joint);
	joint->set_rid(p_joint);
	joint_owner.replace(p_joint, joint);
	joint->rebuild();
	return true;
}

bool Box3DPhysicsServer3D::motor_joint_set_frames(const RID &p_joint, const Transform3D &p_frame_a, const Transform3D &p_frame_b) {
	auto *joint = dynamic_cast<MotorJoint *>(_get_native_joint(p_joint));
	if (!joint || !valid_motor_frame(p_frame_a) || !valid_motor_frame(p_frame_b)) { return false; }
	joint->set_local_frame_a(p_frame_a);
	joint->set_local_frame_b(p_frame_b);
	if (joint->has_joint_id()) {
		b3Joint_WakeBodies(joint->get_joint_id());
	}
	return true;
}

bool Box3DPhysicsServer3D::motor_joint_set_linear_velocity(const RID &p_joint, const Vector3 &p_velocity, real_t p_max_force) {
	auto *joint = dynamic_cast<MotorJoint *>(_get_native_joint(p_joint));
	if (!joint || !p_velocity.is_finite() || !std::isfinite(p_max_force) || p_max_force < 0) { return false; }
	joint->settings.linearVelocity = godot_to_b3(p_velocity);
	joint->settings.maxVelocityForce = p_max_force;
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		b3MotorJoint_SetLinearVelocity(id, joint->settings.linearVelocity);
		b3MotorJoint_SetMaxVelocityForce(id, p_max_force);
		b3Joint_WakeBodies(id);
	}
	return true;
}

bool Box3DPhysicsServer3D::motor_joint_set_linear_spring(const RID &p_joint, real_t p_hertz, real_t p_damping_ratio, real_t p_max_force) {
	auto *joint = dynamic_cast<MotorJoint *>(_get_native_joint(p_joint));
	if (!joint || !valid_motor_spring(p_hertz, p_damping_ratio) || !std::isfinite(p_max_force) || p_max_force < 0) { return false; }
	joint->settings.linearHertz = p_hertz;
	joint->settings.linearDampingRatio = p_damping_ratio;
	joint->settings.maxSpringForce = p_max_force;
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		b3MotorJoint_SetLinearHertz(id, p_hertz);
		b3MotorJoint_SetLinearDampingRatio(id, p_damping_ratio);
		b3MotorJoint_SetMaxSpringForce(id, p_max_force);
		b3Joint_WakeBodies(id);
	}
	return true;
}

bool Box3DPhysicsServer3D::motor_joint_set_angular_velocity(const RID &p_joint, const Vector3 &p_velocity, real_t p_max_torque) {
	auto *joint = dynamic_cast<MotorJoint *>(_get_native_joint(p_joint));
	if (!joint || !p_velocity.is_finite() || !std::isfinite(p_max_torque) || p_max_torque < 0) { return false; }
	joint->settings.angularVelocity = godot_to_b3(p_velocity);
	joint->settings.maxVelocityTorque = p_max_torque;
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		b3MotorJoint_SetAngularVelocity(id, joint->settings.angularVelocity);
		b3MotorJoint_SetMaxVelocityTorque(id, p_max_torque);
		b3Joint_WakeBodies(id);
	}
	return true;
}

bool Box3DPhysicsServer3D::motor_joint_set_angular_spring(const RID &p_joint, real_t p_hertz, real_t p_damping_ratio, real_t p_max_torque) {
	auto *joint = dynamic_cast<MotorJoint *>(_get_native_joint(p_joint));
	if (!joint || !valid_motor_spring(p_hertz, p_damping_ratio) || !std::isfinite(p_max_torque) || p_max_torque < 0) { return false; }
	joint->settings.angularHertz = p_hertz;
	joint->settings.angularDampingRatio = p_damping_ratio;
	joint->settings.maxSpringTorque = p_max_torque;
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		b3MotorJoint_SetAngularHertz(id, p_hertz);
		b3MotorJoint_SetAngularDampingRatio(id, p_damping_ratio);
		b3MotorJoint_SetMaxSpringTorque(id, p_max_torque);
		b3Joint_WakeBodies(id);
	}
	return true;
}

Dictionary Box3DPhysicsServer3D::motor_joint_get_state(const RID &p_joint) const {
	const auto *joint = dynamic_cast<const MotorJoint *>(_get_native_joint(p_joint));
	Dictionary state;
	if (!joint) { return state; }
	const auto id = joint->get_joint_id();
	const bool live = joint->has_joint_id();
	const auto &def = joint->settings;
	state["live"] = live;
	state["frame_a"] = joint->get_local_frame_a();
	state["frame_b"] = joint->get_local_frame_b();
	state["linear_velocity"] = b3_to_godot(live ? b3MotorJoint_GetLinearVelocity(id) : def.linearVelocity);
	state["max_velocity_force"] = live ? b3MotorJoint_GetMaxVelocityForce(id) : def.maxVelocityForce;
	state["angular_velocity"] = b3_to_godot(live ? b3MotorJoint_GetAngularVelocity(id) : def.angularVelocity);
	state["max_velocity_torque"] = live ? b3MotorJoint_GetMaxVelocityTorque(id) : def.maxVelocityTorque;
	state["linear_hertz"] = live ? b3MotorJoint_GetLinearHertz(id) : def.linearHertz;
	state["linear_damping_ratio"] = live ? b3MotorJoint_GetLinearDampingRatio(id) : def.linearDampingRatio;
	state["max_spring_force"] = live ? b3MotorJoint_GetMaxSpringForce(id) : def.maxSpringForce;
	state["angular_hertz"] = live ? b3MotorJoint_GetAngularHertz(id) : def.angularHertz;
	state["angular_damping_ratio"] = live ? b3MotorJoint_GetAngularDampingRatio(id) : def.angularDampingRatio;
	state["max_spring_torque"] = live ? b3MotorJoint_GetMaxSpringTorque(id) : def.maxSpringTorque;
	if (live) {
		// The solver drives the velocities of the anchors, including motion
		// from rotation about each body's center of mass, in world axes.
		const auto a = b3Joint_GetBodyA(id);
		const auto b = b3Joint_GetBodyB(id);
		const auto pa = b3Body_GetWorldPoint(a, b3Joint_GetLocalFrameA(id).p);
		const auto pb = b3Body_GetWorldPoint(b, b3Joint_GetLocalFrameB(id).p);
		state["actual_linear_velocity"] = b3_to_godot(b3Sub(b3Body_GetWorldPointVelocity(b, pb), b3Body_GetWorldPointVelocity(a, pa)));
		state["actual_angular_velocity"] = b3_to_godot(b3Sub(b3Body_GetAngularVelocity(b), b3Body_GetAngularVelocity(a)));
	}
	return state;
}
