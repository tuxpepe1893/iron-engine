#include "box3d_physics_server_3d.hpp"

#include "../joints/box3d_joint_impl_3d.hpp"
#include "../misc/type_conversions.hpp"
#include "../objects/box3d_body_impl_3d.hpp"
#include "../spaces/box3d_space_3d.hpp"

#include <box3d/box3d.h>
#include <godot_cpp/classes/os.hpp>
#include <cmath>

namespace {
bool valid_character_frame(const Transform3D &p_frame) {
	return p_frame.is_finite() && p_frame.basis.is_orthonormal() && p_frame.basis.determinant() > 0;
}

bool character_body_locked(const Box3DBodyImpl3D *p_body) {
	return p_body && p_body->get_space() && p_body->get_space()->is_locked();
}

bool valid_character_setting(real_t p_value) {
	return std::isfinite(p_value) && p_value >= 0;
}

class CharacterJoint : public Box3DJointImpl3D {
public:
	// The adapter requires a real first body and creates a world anchor for
	// an absent second body. Box3D requires the character in native slot B.
	// Reverse the body pointers only. Frames always retain native A/B order.
	CharacterJoint(Box3DBodyImpl3D *p_support, Box3DBodyImpl3D *p_character, const Transform3D &p_frame_a, const Transform3D &p_frame_b) :
			Box3DJointImpl3D(p_character, p_support, p_frame_a, p_frame_b) {
		set_collision_disabled(true);
	}

	bool set_frames(const Transform3D &p_frame_a, const Transform3D &p_frame_b) {
		if (!valid_character_frame(p_frame_a) || !valid_character_frame(p_frame_b)) { return false; }
		set_local_frame_a(p_frame_a);
		set_local_frame_b(p_frame_b);
		if (has_joint_id()) { b3Joint_WakeBodies(get_joint_id()); }
		return true;
	}

protected:
	void configure(b3JointDef &def, b3BodyId p_character, b3BodyId p_support, b3Transform p_frame_a, b3Transform p_frame_b) const {
		def.bodyIdA = p_support;
		def.bodyIdB = p_character;
		def.localFrameA = p_frame_a;
		def.localFrameB = p_frame_b;
		def.collideConnected = !is_collision_disabled();
	}
};

class PogoJoint final : public CharacterJoint {
public:
	using CharacterJoint::CharacterJoint;
	b3PogoJointDef settings = b3DefaultPogoJointDef();

private:
	b3JointId _create_joint_id(b3WorldId p_world, b3BodyId p_character, b3BodyId p_support, b3Transform p_frame_a, b3Transform p_frame_b) override {
		auto def = settings;
		configure(def.base, p_character, p_support, p_frame_a, p_frame_b);
		const auto id = b3CreatePogoJoint(p_world, &def);
		// A warm start belongs only to the first attachment, never to a later world.
		settings.impulse = 0;
		settings.velocity = 0;
		return id;
	}
};

class MoverJoint final : public CharacterJoint {
public:
	using CharacterJoint::CharacterJoint;
	b3MoverJointDef settings = b3DefaultMoverJointDef();

private:
	b3JointId _create_joint_id(b3WorldId p_world, b3BodyId p_character, b3BodyId p_support, b3Transform p_frame_a, b3Transform p_frame_b) override {
		auto def = settings;
		configure(def.base, p_character, p_support, p_frame_a, p_frame_b);
		return b3CreateMoverJoint(p_world, &def);
	}
};
} // namespace

RID Box3DPhysicsServer3D::_bind_character_joint(const RID &p_joint, const RID &p_support, const Transform3D &p_frame_a, const RID &p_character, const Transform3D &p_frame_b, bool p_pogo, real_t p_impulse, real_t p_velocity) {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id() || (p_joint.is_valid() && !joint_owner.owns(p_joint)) ||
			!valid_character_frame(p_frame_a) || !valid_character_frame(p_frame_b) || !std::isfinite(p_impulse) || !std::isfinite(p_velocity)) {
		return RID();
	}
	auto *support = body_owner.get_or_null(p_support);
	auto *character = body_owner.get_or_null(p_character);
	const auto *previous = joint_owner.get_or_null(p_joint);
	if (!character || (p_support.is_valid() && !support) || character == support ||
			character_body_locked(character) || character_body_locked(support) ||
			(previous && (character_body_locked(previous->get_body_a()) || character_body_locked(previous->get_body_b())))) {
		return RID();
	}
	CharacterJoint *joint;
	if (p_pogo) {
		auto *pogo = memnew(PogoJoint(support, character, p_frame_a, p_frame_b));
		pogo->settings.impulse = p_impulse;
		pogo->settings.velocity = p_velocity;
		joint = pogo;
	} else {
		joint = memnew(MoverJoint(support, character, p_frame_a, p_frame_b));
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

RID Box3DPhysicsServer3D::pogo_joint_create(const RID &p_support, const Transform3D &p_frame_a, const RID &p_character, const Transform3D &p_frame_b, real_t p_impulse, real_t p_velocity) {
	return _bind_character_joint(RID(), p_support, p_frame_a, p_character, p_frame_b, true, p_impulse, p_velocity);
}

bool Box3DPhysicsServer3D::pogo_joint_make(const RID &p_joint, const RID &p_support, const Transform3D &p_frame_a, const RID &p_character, const Transform3D &p_frame_b, real_t p_impulse, real_t p_velocity) {
	return p_joint.is_valid() && _bind_character_joint(p_joint, p_support, p_frame_a, p_character, p_frame_b, true, p_impulse, p_velocity).is_valid();
}

bool Box3DPhysicsServer3D::pogo_joint_set_frames(const RID &p_joint, const Transform3D &p_frame_a, const Transform3D &p_frame_b) {
	auto *joint = dynamic_cast<PogoJoint *>(_get_native_joint(p_joint));
	return joint && joint->set_frames(p_frame_a, p_frame_b);
}

bool Box3DPhysicsServer3D::pogo_joint_set_spring(const RID &p_joint, real_t p_rest_length, real_t p_hertz, real_t p_damping_ratio) {
	auto *joint = dynamic_cast<PogoJoint *>(_get_native_joint(p_joint));
	if (!joint || !valid_character_setting(p_rest_length) || !valid_character_setting(p_hertz) || !valid_character_setting(p_damping_ratio)) { return false; }
	joint->settings.restLength = p_rest_length;
	joint->settings.hertz = p_hertz;
	joint->settings.dampingRatio = p_damping_ratio;
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		b3PogoJoint_SetRestLength(id, p_rest_length);
		b3PogoJoint_SetSpringHertz(id, p_hertz);
		b3PogoJoint_SetSpringDampingRatio(id, p_damping_ratio);
		b3Joint_WakeBodies(id);
	}
	return true;
}

bool Box3DPhysicsServer3D::pogo_joint_set_force_limits(const RID &p_joint, real_t p_max_tension, real_t p_max_compression) {
	auto *joint = dynamic_cast<PogoJoint *>(_get_native_joint(p_joint));
	if (!joint || !valid_character_setting(p_max_tension) || !valid_character_setting(p_max_compression)) { return false; }
	joint->settings.maxTensionForce = p_max_tension;
	joint->settings.maxCompressionForce = p_max_compression;
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		b3PogoJoint_SetMaxTensionForce(id, p_max_tension);
		b3PogoJoint_SetMaxCompressionForce(id, p_max_compression);
		b3Joint_WakeBodies(id);
	}
	return true;
}

bool Box3DPhysicsServer3D::pogo_joint_set_normal(const RID &p_joint, const Vector3 &p_normal) {
	auto *joint = dynamic_cast<PogoJoint *>(_get_native_joint(p_joint));
	if (!joint || !p_normal.is_finite() || !p_normal.is_normalized()) { return false; }
	joint->settings.normal = godot_to_b3(p_normal.normalized());
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		b3PogoJoint_SetNormal(id, joint->settings.normal);
		b3Joint_WakeBodies(id);
	}
	return true;
}

Dictionary Box3DPhysicsServer3D::pogo_joint_get_state(const RID &p_joint) const {
	const auto *joint = dynamic_cast<const PogoJoint *>(_get_native_joint(p_joint));
	Dictionary state;
	if (!joint) { return state; }
	const auto id = joint->get_joint_id();
	const bool live = joint->has_joint_id();
	const auto &def = joint->settings;
	state["live"] = live;
	state["frame_a"] = joint->get_local_frame_a();
	state["frame_b"] = joint->get_local_frame_b();
	state["normal"] = b3_to_godot(live ? b3PogoJoint_GetNormal(id) : def.normal);
	state["rest_length"] = live ? b3PogoJoint_GetRestLength(id) : def.restLength;
	state["hertz"] = live ? b3PogoJoint_GetSpringHertz(id) : def.hertz;
	state["damping_ratio"] = live ? b3PogoJoint_GetSpringDampingRatio(id) : def.dampingRatio;
	state["max_tension"] = live ? b3PogoJoint_GetMaxTensionForce(id) : def.maxTensionForce;
	state["max_compression"] = live ? b3PogoJoint_GetMaxCompressionForce(id) : def.maxCompressionForce;
	if (live) {
		state["current_length"] = b3PogoJoint_GetCurrentLength(id);
		state["speed"] = b3PogoJoint_GetCurrentSpeed(id);
		state["impulse"] = b3PogoJoint_GetImpulse(id);
	}
	return state;
}

RID Box3DPhysicsServer3D::mover_joint_create(const RID &p_support, const Transform3D &p_frame_a, const RID &p_character, const Transform3D &p_frame_b) {
	return _bind_character_joint(RID(), p_support, p_frame_a, p_character, p_frame_b, false, 0, 0);
}

bool Box3DPhysicsServer3D::mover_joint_make(const RID &p_joint, const RID &p_support, const Transform3D &p_frame_a, const RID &p_character, const Transform3D &p_frame_b) {
	return p_joint.is_valid() && _bind_character_joint(p_joint, p_support, p_frame_a, p_character, p_frame_b, false, 0, 0).is_valid();
}

bool Box3DPhysicsServer3D::mover_joint_set_frames(const RID &p_joint, const Transform3D &p_frame_a, const Transform3D &p_frame_b) {
	auto *joint = dynamic_cast<MoverJoint *>(_get_native_joint(p_joint));
	return joint && joint->set_frames(p_frame_a, p_frame_b);
}

bool Box3DPhysicsServer3D::mover_joint_set_velocity(const RID &p_joint, const Vector3 &p_velocity, real_t p_max_force) {
	auto *joint = dynamic_cast<MoverJoint *>(_get_native_joint(p_joint));
	if (!joint || !p_velocity.is_finite() || !valid_character_setting(p_max_force)) { return false; }
	joint->settings.linearVelocity = godot_to_b3(p_velocity);
	joint->settings.maxForce = p_max_force;
	if (joint->has_joint_id()) {
		const auto id = joint->get_joint_id();
		b3MoverJoint_SetLinearVelocity(id, joint->settings.linearVelocity);
		b3MoverJoint_SetMaxVelocityForce(id, p_max_force);
		b3Joint_WakeBodies(id);
	}
	return true;
}

Dictionary Box3DPhysicsServer3D::mover_joint_get_state(const RID &p_joint) const {
	const auto *joint = dynamic_cast<const MoverJoint *>(_get_native_joint(p_joint));
	Dictionary state;
	if (!joint) { return state; }
	const auto id = joint->get_joint_id();
	const bool live = joint->has_joint_id();
	state["live"] = live;
	state["frame_a"] = joint->get_local_frame_a();
	state["frame_b"] = joint->get_local_frame_b();
	state["velocity"] = b3_to_godot(live ? b3MoverJoint_GetLinearVelocity(id) : joint->settings.linearVelocity);
	state["max_force"] = live ? b3MoverJoint_GetMaxVelocityForce(id) : joint->settings.maxForce;
	if (live) {
		const auto a = b3Joint_GetBodyA(id);
		const auto b = b3Joint_GetBodyB(id);
		const auto up = b3RotateVector(b3MulQuat(b3Body_GetRotation(b), b3Joint_GetLocalFrameB(id).q), b3Vec3_axisY);
		const auto relative = b3Sub(b3Body_GetLinearVelocity(b), b3Body_GetLinearVelocity(a));
		state["actual_velocity"] = b3_to_godot(b3MulSub(relative, b3Dot(relative, up), up));
	}
	return state;
}
