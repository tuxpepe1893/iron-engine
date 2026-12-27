#include "box3d_physics_server_3d.hpp"

#include "../misc/type_conversions.hpp"
#include "../objects/box3d_body_impl_3d.hpp"
#include "../spaces/box3d_space_3d.hpp"

#include <box3d/box3d.h>
#include <godot_cpp/classes/os.hpp>

namespace {

Box3DBodyImpl3D *tunable_body(const Box3DPhysicsServer3D &p_server, const RID &p_body) {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) {
		return nullptr;
	}
	auto *body = p_server.get_body(p_body);
	if (!body || (body->get_space() && body->get_space()->is_locked()) ||
			(body->has_body_id() && !b3Body_IsValid(body->get_body_id()))) {
		return nullptr;
	}
	return body;
}

} // namespace

bool Box3DPhysicsServer3D::body_set_simulation_enabled(const RID &p_body, bool p_enabled) {
	auto *body = tunable_body(*this, p_body);
	if (!body) { return false; }
	body->set_simulation_enabled(p_enabled);
	return true;
}

Variant Box3DPhysicsServer3D::body_get_simulation_enabled(const RID &p_body) const {
	const auto *body = tunable_body(*this, p_body);
	if (!body) { return {}; }
	return body->has_body_id() ? b3Body_IsEnabled(body->get_body_id()) : body->is_simulation_enabled();
}

bool Box3DPhysicsServer3D::body_set_collision_tuning(const RID &p_body, real_t p_safety_factor, bool p_allow_fast_rotation, bool p_enable_contact_recycling) {
	if (!Math::is_finite(float(p_safety_factor)) || p_safety_factor < 0) {
		return false;
	}
	auto *body = tunable_body(*this, p_body);
	if (!body) {
		return false;
	}
	body->set_collision_tuning(float(p_safety_factor), p_allow_fast_rotation, p_enable_contact_recycling);
	return true;
}

Dictionary Box3DPhysicsServer3D::body_get_collision_tuning(const RID &p_body) const {
	Dictionary result;
	const auto *body = tunable_body(*this, p_body);
	if (!body) {
		return result;
	}
	result["safety_factor"] = body->get_safety_factor();
	result["allow_fast_rotation"] = body->is_fast_rotation_allowed();
	result["enable_contact_recycling"] = body->is_contact_recycling_enabled();
	result["bullet"] = body->has_body_id() ? b3Body_IsBullet(body->get_body_id()) : body->is_ccd_enabled();
	result["live"] = body->has_body_id();
	return result;
}

Dictionary Box3DPhysicsServer3D::body_get_motion_state(const RID &p_body) const {
	const auto *body = tunable_body(*this, p_body);
	if (!body || !body->has_body_id()) { return {}; }
	const auto id = body->get_body_id();
	const auto inertia = b3Body_GetLocalRotationalInertia(id);
	Dictionary state;
	state["transform"] = b3_to_godot(b3Body_GetTransform(id));
	state["linear_velocity"] = b3_to_godot(b3Body_GetLinearVelocity(id));
	state["angular_velocity"] = b3_to_godot(b3Body_GetAngularVelocity(id));
	state["local_center"] = b3_to_godot(b3Body_GetLocalCenter(id));
	state["world_center"] = b3_to_godot(b3Body_GetWorldCenter(id));
	state["mass"] = b3Body_GetMass(id);
	state["inertia"] = Basis(b3_to_godot(inertia.cx), b3_to_godot(inertia.cy), b3_to_godot(inertia.cz));
	state["linear_damping"] = b3Body_GetLinearDamping(id);
	state["angular_damping"] = b3Body_GetAngularDamping(id);
	state["gravity_scale"] = b3Body_GetGravityScale(id);
	state["fixed_rotation"] = b3Body_IsFixedRotation(id);
	state["sleep_enabled"] = b3Body_IsSleepEnabled(id);
	state["awake"] = b3Body_IsAwake(id);
	return state;
}

bool Box3DPhysicsServer3D::body_set_target_transform(const RID &p_body, const Transform3D &p_target, real_t p_time_step, bool p_wake) {
	auto *body = tunable_body(*this, p_body);
	const float dt = float(p_time_step);
	if (!body || !body->has_body_id() || !Math::is_finite(dt) || dt <= 0 || !Math::is_finite((2.0f / dt) * (2.0f / dt)) ||
			!p_target.is_finite() || !p_target.basis.is_orthonormal() || p_target.basis.determinant() <= 0 ||
			p_target.origin.length_squared() >= B3_HUGE * B3_HUGE) {
		return false;
	}
	const auto id = body->get_body_id();
	if (b3Body_GetType(id) == b3_staticBody || !b3Body_IsEnabled(id)) { return false; }

	// The target is for the body origin. Box3D computes velocity at the center of mass.
	const auto target = godot_to_b3_transform(p_target);
	const auto center = b3TransformWorldPoint(target, b3Body_GetLocalCenter(id));
	const auto velocity = b3MulSV(1.0f / dt, b3SubPos(center, b3Body_GetWorldCenter(id)));
	if (!b3IsValidWorldTransform(target) || !b3IsValidVec3(velocity) || !Math::is_finite(b3LengthSquared(velocity))) { return false; }
	b3Body_SetTargetTransform(id, target, dt, p_wake);
	if (!b3Body_IsAwake(id)) { return false; }
	body->accept_target_velocity();
	return true;
}

Variant Box3DPhysicsServer3D::body_get_point_velocity(const RID &p_body, const Vector3 &p_point, bool p_local) const {
	const auto *body = tunable_body(*this, p_body);
	if (!body || !body->has_body_id() || !p_point.is_finite() || p_point.length_squared() >= B3_HUGE * B3_HUGE) { return {}; }
	const auto id = body->get_body_id();
	const auto point = godot_to_b3(p_point);
	const auto velocity = p_local ? b3Body_GetLocalPointVelocity(id, point) : b3Body_GetWorldPointVelocity(id, point);
	if (!b3IsValidVec3(velocity)) { return {}; }
	return b3_to_godot(velocity);
}

bool Box3DPhysicsServer3D::body_clear_forces(const RID &p_body) {
	auto *body = tunable_body(*this, p_body);
	if (!body || !body->has_body_id() || b3Body_GetType(body->get_body_id()) != b3_dynamicBody) { return false; }
	body->clear_applied_forces();
	return true;
}

Dictionary Box3DPhysicsServer3D::body_get_motion_bounds(const RID &p_body) const {
	Dictionary result;
	const auto *body = tunable_body(*this, p_body);
	if (!body || !body->has_body_id()) {
		return result;
	}
	const auto id = body->get_body_id();
	// Box3D leaves the extent of static and empty bodies at its sentinel value.
	if (b3Body_GetType(id) == b3_staticBody || b3Body_GetShapeCount(id) == 0 || b3Body_GetMinExtent(id) >= B3_HUGE) {
		return result;
	}
	for (int i = 0; i < body->get_shape_count(); ++i) {
		if (body->has_shape_id(i) && b3Shape_GetType(body->get_shape_id(i)) == b3_halfSpaceShape) {
			return result;
		}
	}
	result["bounds"] = b3_to_godot(b3Body_ComputeAABB(id));
	result["world_center"] = b3_to_godot(b3Body_GetWorldCenter(id));
	result["min_extent"] = b3Body_GetMinExtent(id);
	result["max_extent"] = b3_to_godot(b3Body_GetMaxExtent(id));
	result["max_extent_origin"] = b3_to_godot(b3Body_GetMaxExtentOrigin(id));
	return result;
}
