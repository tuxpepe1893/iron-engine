#include "box3d_physics_server_3d.hpp"

#include "../joints/box3d_joint_impl_3d.hpp"
#include "../misc/type_conversions.hpp"
#include "../objects/box3d_body_impl_3d.hpp"
#include "../spaces/box3d_space_3d.hpp"

#include <box3d/box3d.h>
#include <godot_cpp/classes/os.hpp>
#include <cmath>

namespace {
bool valid_axis_frame(const Transform3D &p_frame) {
	return p_frame.is_finite() && p_frame.basis.is_orthonormal() && p_frame.basis.determinant() > 0;
}

bool axis_body_locked(const Box3DBodyImpl3D *p_body) {
	return p_body && p_body->get_space() && p_body->get_space()->is_locked();
}

// A world reference is useful for planar locks. The base class creates a
// static body in slot B, so swap the IDs back when A is the world frame.
// Local frames retain the caller's order throughout, including live edits.
template <typename Def, Def (*Default)(), b3JointId (*Create)(b3WorldId, const Def *)>
class AxisJoint final : public Box3DJointImpl3D {
public:
	Def settings = Default();

	AxisJoint(Box3DBodyImpl3D *p_a, Box3DBodyImpl3D *p_b, const Transform3D &p_frame_a, const Transform3D &p_frame_b) :
			Box3DJointImpl3D(p_a ? p_a : p_b, p_a ? p_b : nullptr, p_frame_a, p_frame_b), world_a(!p_a) {
		set_collision_disabled(true);
	}

	bool set_frames(const Transform3D &p_frame_a, const Transform3D &p_frame_b) {
		if (!valid_axis_frame(p_frame_a) || !valid_axis_frame(p_frame_b)) { return false; }
		set_local_frame_a(p_frame_a);
		set_local_frame_b(p_frame_b);
		if (has_joint_id()) { b3Joint_WakeBodies(get_joint_id()); }
		return true;
	}

	Dictionary frame_state() const {
		Dictionary result;
		const bool live = has_joint_id();
		result["live"] = live;
		result["frame_a"] = get_local_frame_a();
		result["frame_b"] = get_local_frame_b();
		if (live) {
			const auto id = get_joint_id();
			const auto a = b3Joint_GetBodyA(id);
			const auto b = b3Joint_GetBodyB(id);
			const auto fa = b3Joint_GetLocalFrameA(id);
			const auto fb = b3Joint_GetLocalFrameB(id);
			const auto qa = b3MulQuat(b3Body_GetRotation(a), fa.q);
			const auto qb = b3MulQuat(b3Body_GetRotation(b), fb.q);
			const auto za = b3RotateVector(qa, b3Vec3_axisZ);
			const auto zb = b3RotateVector(qb, b3Vec3_axisZ);
			const auto delta = b3SubPos(b3Body_GetWorldPoint(b, fb.p), b3Body_GetWorldPoint(a, fa.p));
			result["offset"] = b3_to_godot(b3InvRotateVector(qa, delta));
			result["axis_angle"] = b3Atan2(b3Length(b3Cross(za, zb)), b3Dot(za, zb));
		}
		return result;
	}

private:
	bool world_a;

	b3JointId _create_joint_id(b3WorldId p_world, b3BodyId p_a, b3BodyId p_b, b3Transform p_frame_a, b3Transform p_frame_b) override {
		auto def = settings;
		def.base.bodyIdA = world_a ? p_b : p_a;
		def.base.bodyIdB = world_a ? p_a : p_b;
		def.base.localFrameA = p_frame_a;
		def.base.localFrameB = p_frame_b;
		def.base.collideConnected = !is_collision_disabled();
		return Create(p_world, &def);
	}
};

using ParallelJoint = AxisJoint<b3ParallelJointDef, b3DefaultParallelJointDef, b3CreateParallelJoint>;
using MotionLockJoint = AxisJoint<b3MotionLockJointDef, b3DefaultMotionLockJointDef, b3CreateMotionLockJoint>;
} // namespace

RID Box3DPhysicsServer3D::_bind_axis_joint(const RID &p_joint, const RID &p_body_a, const Transform3D &p_frame_a, const RID &p_body_b, const Transform3D &p_frame_b, bool p_parallel) {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id() || (p_joint.is_valid() && !joint_owner.owns(p_joint)) ||
			!valid_axis_frame(p_frame_a) || !valid_axis_frame(p_frame_b)) {
		return RID();
	}
	auto *a = body_owner.get_or_null(p_body_a);
	auto *b = body_owner.get_or_null(p_body_b);
	const auto *previous = joint_owner.get_or_null(p_joint);
	if (a == b || (p_body_a.is_valid() && !a) || (p_body_b.is_valid() && !b) || axis_body_locked(a) || axis_body_locked(b) ||
			(previous && (axis_body_locked(previous->get_body_a()) || axis_body_locked(previous->get_body_b())))) {
		return RID();
	}
	Box3DJointImpl3D *joint;
	if (p_parallel) {
		joint = memnew(ParallelJoint(a, b, p_frame_a, p_frame_b));
	} else {
		joint = memnew(MotionLockJoint(a, b, p_frame_a, p_frame_b));
	}
	RID rid = p_joint;
	if (rid.is_valid()) {
		_joint_clear(rid);
		joint_owner.replace(rid, joint);
	} else {
		rid = joint_owner.make_rid(joint);
	}
	joint->set_rid(rid);
	joint->rebuild();
	return rid;
}

RID Box3DPhysicsServer3D::parallel_joint_create(const RID &p_body_a, const Transform3D &p_frame_a, const RID &p_body_b, const Transform3D &p_frame_b) {
	return _bind_axis_joint(RID(), p_body_a, p_frame_a, p_body_b, p_frame_b, true);
}

bool Box3DPhysicsServer3D::parallel_joint_make(const RID &p_joint, const RID &p_body_a, const Transform3D &p_frame_a, const RID &p_body_b, const Transform3D &p_frame_b) {
	return p_joint.is_valid() && _bind_axis_joint(p_joint, p_body_a, p_frame_a, p_body_b, p_frame_b, true).is_valid();
}

bool Box3DPhysicsServer3D::parallel_joint_set_frames(const RID &p_joint, const Transform3D &p_frame_a, const Transform3D &p_frame_b) {
	auto *joint = dynamic_cast<ParallelJoint *>(_get_native_joint(p_joint));
	return joint && joint->set_frames(p_frame_a, p_frame_b);
}

RID Box3DPhysicsServer3D::motion_lock_joint_create(const RID &p_body_a, const Transform3D &p_frame_a, const RID &p_body_b, const Transform3D &p_frame_b) {
	return _bind_axis_joint(RID(), p_body_a, p_frame_a, p_body_b, p_frame_b, false);
}

bool Box3DPhysicsServer3D::motion_lock_joint_make(const RID &p_joint, const RID &p_body_a, const Transform3D &p_frame_a, const RID &p_body_b, const Transform3D &p_frame_b) {
	return p_joint.is_valid() && _bind_axis_joint(p_joint, p_body_a, p_frame_a, p_body_b, p_frame_b, false).is_valid();
}

bool Box3DPhysicsServer3D::motion_lock_joint_set_frames(const RID &p_joint, const Transform3D &p_frame_a, const Transform3D &p_frame_b) {
	auto *joint = dynamic_cast<MotionLockJoint *>(_get_native_joint(p_joint));
	return joint && joint->set_frames(p_frame_a, p_frame_b);
}

bool Box3DPhysicsServer3D::parallel_joint_set_spring(const RID &p_joint, real_t p_hertz, real_t p_damping_ratio, real_t p_max_torque) {
	auto *joint = dynamic_cast<ParallelJoint *>(_get_native_joint(p_joint));
	if (!joint || !std::isfinite(p_hertz) || p_hertz < 0 || !std::isfinite(p_damping_ratio) || p_damping_ratio < 0 ||
			!std::isfinite(p_max_torque) || p_max_torque < 0) {
		return false;
	}
	joint->settings.hertz = p_hertz;
	joint->settings.dampingRatio = p_damping_ratio;
	joint->settings.maxTorque = p_max_torque;
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		b3ParallelJoint_SetSpringHertz(id, p_hertz);
		b3ParallelJoint_SetSpringDampingRatio(id, p_damping_ratio);
		b3ParallelJoint_SetMaxTorque(id, p_max_torque);
		b3Joint_WakeBodies(id);
	}
	return true;
}

Dictionary Box3DPhysicsServer3D::parallel_joint_get_state(const RID &p_joint) const {
	const auto *joint = dynamic_cast<const ParallelJoint *>(_get_native_joint(p_joint));
	if (!joint) { return Dictionary(); }
	auto state = joint->frame_state();
	const auto id = joint->get_joint_id();
	const bool live = joint->has_joint_id();
	state["hertz"] = live ? b3ParallelJoint_GetSpringHertz(id) : joint->settings.hertz;
	state["damping_ratio"] = live ? b3ParallelJoint_GetSpringDampingRatio(id) : joint->settings.dampingRatio;
	state["max_torque"] = live ? b3ParallelJoint_GetMaxTorque(id) : joint->settings.maxTorque;
	return state;
}

bool Box3DPhysicsServer3D::motion_lock_joint_set_linear_lock(const RID &p_joint, int32_t p_axis, bool p_enabled) {
	auto *joint = dynamic_cast<MotionLockJoint *>(_get_native_joint(p_joint));
	if (!joint) { return false; }
	switch (p_axis) {
		case 0: joint->settings.lockLinearX = p_enabled; break;
		case 1: joint->settings.lockLinearY = p_enabled; break;
		case 2: joint->settings.lockLinearZ = p_enabled; break;
		default: return false;
	}
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		b3MotionLockJoint_EnableLinearLock(id, p_axis, p_enabled);
		b3Joint_WakeBodies(id);
	}
	return true;
}

bool Box3DPhysicsServer3D::motion_lock_joint_set_angular_lock(const RID &p_joint, bool p_enabled) {
	auto *joint = dynamic_cast<MotionLockJoint *>(_get_native_joint(p_joint));
	if (!joint) { return false; }
	joint->settings.lockAngularXY = p_enabled;
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		b3MotionLockJoint_EnableAngularLock(id, p_enabled);
		b3Joint_WakeBodies(id);
	}
	return true;
}

Dictionary Box3DPhysicsServer3D::motion_lock_joint_get_state(const RID &p_joint) const {
	const auto *joint = dynamic_cast<const MotionLockJoint *>(_get_native_joint(p_joint));
	if (!joint) { return Dictionary(); }
	auto state = joint->frame_state();
	const auto id = joint->get_joint_id();
	const bool live = joint->has_joint_id();
	state["lock_linear_x"] = live ? b3MotionLockJoint_IsLinearLockEnabled(id, 0) : joint->settings.lockLinearX;
	state["lock_linear_y"] = live ? b3MotionLockJoint_IsLinearLockEnabled(id, 1) : joint->settings.lockLinearY;
	state["lock_linear_z"] = live ? b3MotionLockJoint_IsLinearLockEnabled(id, 2) : joint->settings.lockLinearZ;
	state["lock_angular_xy"] = live ? b3MotionLockJoint_IsAngularLockEnabled(id) : joint->settings.lockAngularXY;
	return state;
}
