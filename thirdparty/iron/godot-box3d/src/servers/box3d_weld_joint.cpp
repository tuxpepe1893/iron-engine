#include "box3d_physics_server_3d.hpp"

#include "../joints/box3d_joint_impl_3d.hpp"
#include "../objects/box3d_body_impl_3d.hpp"
#include "../spaces/box3d_space_3d.hpp"

#include <box3d/box3d.h>
#include <godot_cpp/classes/os.hpp>
#include <cmath>

namespace {
class WeldJoint final : public Box3DJointImpl3D {
public:
	b3WeldJointDef settings = b3DefaultWeldJointDef();

	WeldJoint(Box3DBodyImpl3D *p_a, Box3DBodyImpl3D *p_b, const Transform3D &p_frame_a, const Transform3D &p_frame_b) :
			Box3DJointImpl3D(p_a, p_b, p_frame_a, p_frame_b) {
		set_collision_disabled(true);
	}

private:
	b3JointId _create_joint_id(b3WorldId p_world, b3BodyId p_a, b3BodyId p_b, b3Transform p_frame_a, b3Transform p_frame_b) override {
		b3WeldJointDef def = settings;
		def.base.bodyIdA = p_a;
		def.base.bodyIdB = p_b;
		def.base.localFrameA = p_frame_a;
		def.base.localFrameB = p_frame_b;
		def.base.collideConnected = !is_collision_disabled();
		return b3CreateWeldJoint(p_world, &def);
	}
};

bool valid_weld_frame(const Transform3D &p_frame) {
	return p_frame.is_finite() && p_frame.basis.is_orthonormal() && p_frame.basis.determinant() > 0;
}

bool weld_body_locked(const Box3DBodyImpl3D *p_body) {
	return p_body && p_body->get_space() && p_body->get_space()->is_locked();
}

bool valid_weld_spring(real_t p_hertz, real_t p_damping_ratio) {
	return std::isfinite(p_hertz) && p_hertz >= 0 && std::isfinite(p_damping_ratio) && p_damping_ratio >= 0;
}
} // namespace

RID Box3DPhysicsServer3D::weld_joint_create(const RID &p_body_a, const Transform3D &p_frame_a, const RID &p_body_b, const Transform3D &p_frame_b) {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return RID(); }
	const RID rid = _joint_create();
	if (!weld_joint_make(rid, p_body_a, p_frame_a, p_body_b, p_frame_b)) {
		joint_owner.free(rid);
		return RID();
	}
	return rid;
}

bool Box3DPhysicsServer3D::weld_joint_make(const RID &p_joint, const RID &p_body_a, const Transform3D &p_frame_a, const RID &p_body_b, const Transform3D &p_frame_b) {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id() || !joint_owner.owns(p_joint) ||
			!valid_weld_frame(p_frame_a) || !valid_weld_frame(p_frame_b)) {
		return false;
	}
	auto *a = body_owner.get_or_null(p_body_a);
	auto *b = body_owner.get_or_null(p_body_b);
	const auto *previous = joint_owner.get_or_null(p_joint);
	if (!a || (p_body_b.is_valid() && !b) || a == b || weld_body_locked(a) || weld_body_locked(b) ||
			(previous && (weld_body_locked(previous->get_body_a()) || weld_body_locked(previous->get_body_b())))) {
		return false;
	}
	auto *joint = memnew(WeldJoint(a, b, p_frame_a, p_frame_b));
	_joint_clear(p_joint);
	joint->set_rid(p_joint);
	joint_owner.replace(p_joint, joint);
	joint->rebuild();
	return true;
}

bool Box3DPhysicsServer3D::weld_joint_set_linear_spring(const RID &p_joint, real_t p_hertz, real_t p_damping_ratio) {
	auto *joint = dynamic_cast<WeldJoint *>(_get_native_joint(p_joint));
	if (!joint || !valid_weld_spring(p_hertz, p_damping_ratio)) { return false; }
	joint->settings.linearHertz = p_hertz;
	joint->settings.linearDampingRatio = p_damping_ratio;
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		b3WeldJoint_SetLinearHertz(id, p_hertz);
		b3WeldJoint_SetLinearDampingRatio(id, p_damping_ratio);
		b3Joint_WakeBodies(id);
	}
	return true;
}

bool Box3DPhysicsServer3D::weld_joint_set_angular_spring(const RID &p_joint, real_t p_hertz, real_t p_damping_ratio) {
	auto *joint = dynamic_cast<WeldJoint *>(_get_native_joint(p_joint));
	if (!joint || !valid_weld_spring(p_hertz, p_damping_ratio)) { return false; }
	joint->settings.angularHertz = p_hertz;
	joint->settings.angularDampingRatio = p_damping_ratio;
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		b3WeldJoint_SetAngularHertz(id, p_hertz);
		b3WeldJoint_SetAngularDampingRatio(id, p_damping_ratio);
		b3Joint_WakeBodies(id);
	}
	return true;
}

Dictionary Box3DPhysicsServer3D::weld_joint_get_state(const RID &p_joint) const {
	const auto *joint = dynamic_cast<const WeldJoint *>(_get_native_joint(p_joint));
	Dictionary state;
	if (!joint) { return state; }
	const auto id = joint->get_joint_id();
	const bool live = joint->has_joint_id();
	const auto &def = joint->settings;
	state["live"] = live;
	state["linear_hertz"] = live ? b3WeldJoint_GetLinearHertz(id) : def.linearHertz;
	state["linear_damping_ratio"] = live ? b3WeldJoint_GetLinearDampingRatio(id) : def.linearDampingRatio;
	state["angular_hertz"] = live ? b3WeldJoint_GetAngularHertz(id) : def.angularHertz;
	state["angular_damping_ratio"] = live ? b3WeldJoint_GetAngularDampingRatio(id) : def.angularDampingRatio;
	if (live) {
		// The native separation getters omit soft constraints and compare body
		// rotations. Measure the actual anchor frames even for compliant welds.
		const auto a = b3Joint_GetBodyA(id);
		const auto b = b3Joint_GetBodyB(id);
		const auto fa = b3Joint_GetLocalFrameA(id);
		const auto fb = b3Joint_GetLocalFrameB(id);
		const auto qa = b3MulQuat(b3Body_GetRotation(a), fa.q);
		const auto qb = b3MulQuat(b3Body_GetRotation(b), fb.q);
		const auto delta = b3InvMulQuat(qa, qb);
		state["linear_separation"] = b3Length(b3SubPos(b3Body_GetWorldPoint(b, fb.p), b3Body_GetWorldPoint(a, fa.p)));
		state["angular_separation"] = b3GetQuatAngle(delta.s < 0 ? b3NegateQuat(delta) : delta);
	}
	return state;
}
