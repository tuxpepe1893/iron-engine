#include "box3d_physics_server_3d.hpp"

#include "../joints/box3d_joint_impl_3d.hpp"
#include "../misc/type_conversions.hpp"
#include "../objects/box3d_body_impl_3d.hpp"
#include "../spaces/box3d_space_3d.hpp"

#include <box3d/box3d.h>
#include <godot_cpp/classes/os.hpp>
#include <cmath>

namespace {
struct TireField {
	const char *name;
	float b3TireJointDef::*member;
};

constexpr TireField tire_fields[] = {
	{ "radius", &b3TireJointDef::radius },
	{ "half_width", &b3TireJointDef::halfWidth },
	{ "max_suspension_length", &b3TireJointDef::maxSuspensionLength },
	{ "rest_length", &b3TireJointDef::restLength },
	{ "suspension_hertz", &b3TireJointDef::suspensionHertz },
	{ "suspension_damping_ratio", &b3TireJointDef::suspensionDampingRatio },
	{ "bump_damping_ratio", &b3TireJointDef::bumpDampingRatio },
	{ "max_suspension_force", &b3TireJointDef::maxSuspensionForce },
	{ "bump_stop_hertz", &b3TireJointDef::bumpStopHertz },
	{ "bump_stop_damping_ratio", &b3TireJointDef::bumpStopDampingRatio },
	{ "lateral_friction", &b3TireJointDef::lateralFriction },
	{ "rolling_friction", &b3TireJointDef::rollingFriction },
	{ "rolling_resistance", &b3TireJointDef::rollingResistance },
	{ "brake_force", &b3TireJointDef::brakeForce },
	{ "tire_force_height", &b3TireJointDef::tireForceHeight },
};

bool parse_tire_settings(const Dictionary &p_settings, b3TireJointDef &r_def) {
	int matched = 0;
	for (const auto &field : tire_fields) {
		if (!p_settings.has(field.name)) { continue; }
		const Variant value = p_settings[field.name];
		if (value.get_type() != Variant::FLOAT && value.get_type() != Variant::INT) { return false; }
		const float number = value;
		if (!std::isfinite(number) || (number < 0 && field.member != &b3TireJointDef::tireForceHeight)) { return false; }
		r_def.*(field.member) = number;
		++matched;
	}
	if (p_settings.has("impulses")) {
		const Variant value = p_settings["impulses"];
		if (value.get_type() != Variant::VECTOR4) { return false; }
		const Vector4 impulses = value;
		if (!impulses.is_finite() || impulses.x < 0 || impulses.y < 0) { return false; }
		r_def.suspensionImpulse = impulses.x;
		r_def.stopImpulse = impulses.y;
		r_def.lateralImpulse = impulses.z;
		r_def.rollingImpulse = impulses.w;
		++matched;
	}
	return matched == p_settings.size() && r_def.halfWidth <= r_def.radius;
}

bool tire_body_locked(const Box3DBodyImpl3D *p_body) {
	return p_body && p_body->get_space() && p_body->get_space()->is_locked();
}

bool valid_tire_mount(const Transform3D &p_mount) {
	return p_mount.is_finite() && p_mount.basis.is_orthonormal() && p_mount.basis.determinant() > 0;
}

class TireJoint final : public Box3DJointImpl3D {
public:
	// The adapter provides its optional world anchor in slot B. Native tires
	// expect the road in slot A, so reverse only the body IDs at creation.
	TireJoint(Box3DBodyImpl3D *p_support, Box3DBodyImpl3D *p_chassis, const Transform3D &p_mount, const b3TireJointDef &p_def) :
			Box3DJointImpl3D(p_chassis, p_support, Transform3D(), p_mount), settings(p_def) {
		// A tire models one contact. Preserve collisions between the chassis and road.
		set_collision_disabled(false);
	}

	void set_contact(const Vector3 &p_point, const Vector3 &p_normal) {
		local_frame_a.origin = p_point;
		const b3Vec3 normal = godot_to_b3(p_normal.normalized());
		local_normal = b3InvRotateVector(support_rotation(), normal);
		if (has_joint_id()) {
			b3TireJoint_SetContact(get_joint_id(), godot_to_b3(p_point), normal);
			b3Joint_WakeBodies(get_joint_id());
		}
	}

	void set_brake(float p_force) {
		settings.brakeForce = p_force;
		if (has_joint_id()) {
			b3TireJoint_SetBrakeForce(get_joint_id(), p_force);
			b3Joint_WakeBodies(get_joint_id());
		}
	}

	Dictionary state() const {
		const auto id = get_joint_id();
		const bool live = has_joint_id();
		Dictionary data;
		data["live"] = live;
		data["point"] = local_frame_a.origin;
		data["mount"] = local_frame_b;
		data["normal"] = b3_to_godot(live ? b3TireJoint_GetNormal(id) : b3RotateVector(support_rotation(), local_normal));
		for (const auto &field : tire_fields) {
			data[field.name] = settings.*(field.member);
		}
		if (live) {
			data["brake_force"] = b3TireJoint_GetBrakeForce(id);
			data["suspension_length"] = b3TireJoint_GetSuspensionLength(id);
			data["normal_force"] = b3TireJoint_GetNormalForce(id);
			data["lateral_force"] = b3TireJoint_GetLateralForce(id);
			data["rolling_force"] = b3TireJoint_GetRollingForce(id);
			data["saturated"] = b3TireJoint_IsSaturated(id);
			data["impulses"] = Vector4(b3TireJoint_GetSuspensionImpulse(id), b3TireJoint_GetStopImpulse(id),
					b3TireJoint_GetLateralImpulse(id), b3TireJoint_GetRollingImpulse(id));
		}
		return data;
	}

private:
	b3TireJointDef settings;
	b3Vec3 local_normal = b3Vec3_axisY;

	b3Quat support_rotation() const {
		const auto *support = get_body_b();
		if (!support) { return b3Quat_identity; }
		if (support->has_body_id()) { return b3Body_GetRotation(support->get_body_id()); }
		return godot_to_b3(support->get_transform().basis.get_rotation_quaternion());
	}

	b3JointId _create_joint_id(b3WorldId p_world, b3BodyId p_chassis, b3BodyId p_support, b3Transform p_point, b3Transform p_mount) override {
		auto def = settings;
		def.base.bodyIdA = p_support;
		def.base.bodyIdB = p_chassis;
		def.base.localFrameA = p_point;
		def.base.localFrameB = p_mount;
		def.base.collideConnected = !is_collision_disabled();
		def.normal = b3Normalize(b3RotateVector(b3Body_GetRotation(p_support), local_normal));
		const auto id = b3CreateTireJoint(p_world, &def);
		// Never transfer an initial warm start across space changes.
		settings.suspensionImpulse = settings.stopImpulse = settings.lateralImpulse = settings.rollingImpulse = 0;
		return id;
	}
};
} // namespace

RID Box3DPhysicsServer3D::tire_joint_create(const RID &p_support, const Vector3 &p_point, const Vector3 &p_normal, const RID &p_chassis, const Transform3D &p_mount, const Dictionary &p_settings) {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return RID(); }
	const RID rid = _joint_create();
	if (!tire_joint_make(rid, p_support, p_point, p_normal, p_chassis, p_mount, p_settings)) {
		joint_owner.free(rid);
		return RID();
	}
	return rid;
}

bool Box3DPhysicsServer3D::tire_joint_make(const RID &p_joint, const RID &p_support, const Vector3 &p_point, const Vector3 &p_normal, const RID &p_chassis, const Transform3D &p_mount, const Dictionary &p_settings) {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id() || !joint_owner.owns(p_joint) || !p_point.is_finite() ||
			!p_normal.is_finite() || !p_normal.is_normalized() || !valid_tire_mount(p_mount)) {
		return false;
	}
	auto *support = body_owner.get_or_null(p_support);
	auto *chassis = body_owner.get_or_null(p_chassis);
	const auto *previous = joint_owner.get_or_null(p_joint);
	if (!chassis || (p_support.is_valid() && !support) || support == chassis || tire_body_locked(chassis) || tire_body_locked(support) ||
			(previous && (tire_body_locked(previous->get_body_a()) || tire_body_locked(previous->get_body_b())))) {
		return false;
	}
	b3TireJointDef def = b3DefaultTireJointDef();
	if (!parse_tire_settings(p_settings, def)) { return false; }
	auto *joint = memnew(TireJoint(support, chassis, p_mount, def));
	joint->set_contact(p_point, p_normal);
	_joint_clear(p_joint);
	joint->set_rid(p_joint);
	joint_owner.replace(p_joint, joint);
	joint->rebuild();
	return true;
}

bool Box3DPhysicsServer3D::tire_joint_set_contact(const RID &p_joint, const Vector3 &p_point, const Vector3 &p_normal) {
	auto *joint = dynamic_cast<TireJoint *>(_get_native_joint(p_joint));
	if (!joint || !p_point.is_finite() || !p_normal.is_finite() || !p_normal.is_normalized()) { return false; }
	joint->set_contact(p_point, p_normal);
	return true;
}

bool Box3DPhysicsServer3D::tire_joint_set_mount(const RID &p_joint, const Transform3D &p_mount) {
	auto *joint = dynamic_cast<TireJoint *>(_get_native_joint(p_joint));
	if (!joint || !valid_tire_mount(p_mount)) { return false; }
	joint->set_local_frame_b(p_mount);
	if (joint->has_joint_id()) { b3Joint_WakeBodies(joint->get_joint_id()); }
	return true;
}

bool Box3DPhysicsServer3D::tire_joint_set_brake_force(const RID &p_joint, real_t p_force) {
	auto *joint = dynamic_cast<TireJoint *>(_get_native_joint(p_joint));
	if (!joint || !std::isfinite(p_force) || p_force < 0) { return false; }
	joint->set_brake(p_force);
	return true;
}

Dictionary Box3DPhysicsServer3D::tire_joint_get_state(const RID &p_joint) const {
	const auto *joint = dynamic_cast<const TireJoint *>(_get_native_joint(p_joint));
	return joint ? joint->state() : Dictionary();
}
