#include "box3d_physics_server_3d.hpp"

#include "../misc/type_conversions.hpp"
#include "../objects/box3d_body_impl_3d.hpp"
#include "../shapes/box3d_shape_impl_3d.hpp"
#include "../spaces/box3d_space_3d.hpp"

#include <box3d/box3d.h>
#include <godot_cpp/classes/os.hpp>

namespace {

int surface_index(const Box3DBodyImpl3D *p_body, uint64_t p_generation) {
	if (!p_body || (p_body->get_space() && p_body->get_space()->is_locked())) {
		return -1;
	}
	const int index = p_body->find_shape_generation(p_generation);
	if (index < 0 || !p_body->get_shape(index) || p_body->get_shape(index)->get_type() == PhysicsServer3D::SHAPE_SEPARATION_RAY) {
		return -1;
	}
	return index;
}

int mesh_index(const Box3DBodyImpl3D *p_body, uint64_t p_generation) {
	const int index = surface_index(p_body, p_generation);
	if (index < 0) { return -1; }
	const auto type = p_body->get_shape(index)->get_type();
	return type == PhysicsServer3D::SHAPE_CONCAVE_POLYGON || type == PhysicsServer3D::SHAPE_HEIGHTMAP ? index : -1;
}

int mass_index(const Box3DBodyImpl3D *p_body, uint64_t p_generation) {
	const int index = surface_index(p_body, p_generation);
	if (index < 0) { return -1; }
	switch (p_body->get_shape(index)->get_type()) {
		case PhysicsServer3D::SHAPE_SPHERE:
		case PhysicsServer3D::SHAPE_CAPSULE:
		case PhysicsServer3D::SHAPE_BOX:
		case PhysicsServer3D::SHAPE_CYLINDER:
		case PhysicsServer3D::SHAPE_CONVEX_POLYGON:
			return index;
		default:
			return -1;
	}
}

template <int Axis>
float lookup_material(float, uint64_t p_a, float, uint64_t p_b, void *p_context) {
	const auto &pairs = *static_cast<const Box3DSpace3D::MaterialPairs *>(p_context);
	const auto it = pairs.find(Box3DSpace3D::pair_key(p_a, p_b));
	// Negative values ask Box3D to run its normal mixer.
	return it == pairs.end() ? -1.0f : float(it->second[Axis]);
}

bool update_mixers(Box3DSpace3D *p_space, bool p_enabled) {
	// Changes to callback state are not part of the native recording stream.
	p_space->stop_recording();
	return Box3DSpace3D::configure_material_mixers(p_space->get_world_id(), p_enabled ? &p_space->material_pairs : nullptr);
}

} // namespace

bool Box3DSpace3D::configure_material_mixers(b3WorldId p_world, MaterialPairs *p_pairs) {
	// Register again on edits to refresh contacts even when the callbacks stay the same.
	return b3World_SetFrictionCallbackWithContext(p_world, p_pairs ? lookup_material<0> : nullptr, p_pairs) &&
			b3World_SetRestitutionCallbackWithContext(p_world, p_pairs ? lookup_material<1> : nullptr, p_pairs);
}

bool Box3DPhysicsServer3D::space_set_material_pair(const RID &p_space, uint64_t p_material_a, uint64_t p_material_b, real_t p_friction, real_t p_restitution) {
	if (!space_is_mutable(p_space) || !Math::is_finite(float(p_friction)) || p_friction < 0 ||
			!Math::is_finite(float(p_restitution)) || p_restitution < 0) { return false; }
	auto *space = space_owner.get_or_null(p_space);
	if (!update_mixers(space, true)) { return false; }
	space->material_pairs[Box3DSpace3D::pair_key(p_material_a, p_material_b)] = Vector2(p_friction, p_restitution);
	return true;
}

Variant Box3DPhysicsServer3D::space_get_material_pair(const RID &p_space, uint64_t p_material_a, uint64_t p_material_b) const {
	if (!space_is_mutable(p_space)) { return {}; }
	const auto &pairs = space_owner.get_or_null(p_space)->material_pairs;
	const auto it = pairs.find(Box3DSpace3D::pair_key(p_material_a, p_material_b));
	return it == pairs.end() ? Variant() : Variant(it->second);
}

bool Box3DPhysicsServer3D::space_clear_material_pair(const RID &p_space, uint64_t p_material_a, uint64_t p_material_b) {
	if (!space_is_mutable(p_space)) { return false; }
	auto *space = space_owner.get_or_null(p_space);
	auto &pairs = space->material_pairs;
	const auto it = pairs.find(Box3DSpace3D::pair_key(p_material_a, p_material_b));
	if (it == pairs.end() || !update_mixers(space, pairs.size() > 1)) { return false; }
	pairs.erase(it);
	return true;
}

bool Box3DPhysicsServer3D::body_set_shape_events(const RID &p_body, uint64_t p_generation, bool p_contacts, bool p_hits, bool p_sensors) {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return false; }
	auto *body = body_owner.get_or_null(p_body);
	const int index = surface_index(body, p_generation);
	if (index < 0) { return false; }
	body->set_shape_events(index, { p_contacts, p_hits, p_sensors, true });
	return true;
}

bool Box3DPhysicsServer3D::body_reset_shape_events(const RID &p_body, uint64_t p_generation) {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return false; }
	auto *body = body_owner.get_or_null(p_body);
	const int index = surface_index(body, p_generation);
	if (index < 0) { return false; }
	body->set_shape_events(index, {});
	return true;
}

Dictionary Box3DPhysicsServer3D::body_get_shape_events(const RID &p_body, uint64_t p_generation) const {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return {}; }
	auto *body = body_owner.get_or_null(p_body);
	const int index = surface_index(body, p_generation);
	if (index < 0) { return {}; }
	const auto events = body->get_shape_events(index);
	Dictionary result;
	result["contacts"] = events.contacts;
	result["hits"] = events.hits;
	result["sensors"] = events.sensors;
	result["overridden"] = events.overridden;
	return result;
}

Dictionary Box3DPhysicsServer3D::body_get_shape_mass_data(const RID &p_body, uint64_t p_generation) const {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return {}; }
	const auto *body = body_owner.get_or_null(p_body);
	const int index = mass_index(body, p_generation);
	if (index < 0) { return {}; }
	const bool live = body->has_shape_id(index);
	const b3MassData data = live ? b3Shape_ComputeMassData(body->get_shape_id(index)) : b3MassData{};
	Dictionary result;
	result["live"] = live;
	result["density"] = body->get_shape_density(index);
	result["mass"] = data.mass;
	result["center"] = b3_to_godot(data.center);
	result["inertia"] = Basis(b3_to_godot(data.inertia.cx), b3_to_godot(data.inertia.cy), b3_to_godot(data.inertia.cz));
	return result;
}

bool Box3DPhysicsServer3D::body_set_shape_density(const RID &p_body, uint64_t p_generation, real_t p_density) {
	const auto *os = OS::get_singleton();
	// Reserve headroom for volume, squared dimensions and inverse mass in float arithmetic.
	if (os->get_thread_caller_id() != os->get_main_thread_id() || !Math::is_finite(p_density) ||
			(p_density != 0 && (p_density < 1e-9f || p_density > 1e9f))) {
		return false;
	}
	auto *body = body_owner.get_or_null(p_body);
	const int index = mass_index(body, p_generation);
	if (index < 0) { return false; }
	body->set_shape_density(index, float(p_density));
	return true;
}

bool Box3DPhysicsServer3D::body_set_mesh_material_slots(const RID &p_body, uint64_t p_generation, const PackedByteArray &p_slots) {
	if (OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id()) { return false; }
	auto *body = body_owner.get_or_null(p_body);
	const int index = mesh_index(body, p_generation);
	return index >= 0 && body->set_mesh_slots(index, p_slots);
}

Variant Box3DPhysicsServer3D::body_get_mesh_material_slots(const RID &p_body, uint64_t p_generation) const {
	if (OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id()) { return {}; }
	const auto *body = body_owner.get_or_null(p_body);
	const int index = mesh_index(body, p_generation);
	if (index < 0) { return {}; }
	return body->get_mesh_slots(index);
}

bool Box3DPhysicsServer3D::body_set_shape_surface_material(const RID &p_body, uint64_t p_generation, real_t p_friction, real_t p_restitution, real_t p_rolling_resistance, const Vector3 &p_tangent_velocity, uint64_t p_user_material_id, int64_t p_custom_color, int32_t p_slot) {
	if (OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id() ||
			!Math::is_finite(float(p_friction)) || p_friction < 0 || !Math::is_finite(float(p_restitution)) || p_restitution < 0 ||
			!Math::is_finite(float(p_rolling_resistance)) || p_rolling_resistance < 0 || !p_tangent_velocity.is_finite() ||
			p_custom_color < 0 || p_custom_color > UINT32_MAX) {
		return false;
	}
	auto *body = body_owner.get_or_null(p_body);
	const int index = surface_index(body, p_generation);
	if (index < 0 || p_slot < 0 || p_slot >= body->slot_count(index)) {
		return false;
	}
	b3SurfaceMaterial material = b3DefaultSurfaceMaterial();
	material.friction = float(p_friction);
	material.restitution = float(p_restitution);
	material.rollingResistance = float(p_rolling_resistance);
	material.tangentVelocity = godot_to_b3(p_tangent_velocity);
	material.userMaterialId = p_user_material_id;
	material.customColor = uint32_t(p_custom_color);
	body->set_shape_surface(index, &material, p_slot);
	return true;
}

bool Box3DPhysicsServer3D::body_clear_shape_surface_material(const RID &p_body, uint64_t p_generation, int32_t p_slot) {
	if (OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id()) {
		return false;
	}
	auto *body = body_owner.get_or_null(p_body);
	const int index = surface_index(body, p_generation);
	if (index < 0 || p_slot < 0 || p_slot >= body->slot_count(index)) {
		return false;
	}
	body->set_shape_surface(index, nullptr, p_slot);
	return true;
}

Dictionary Box3DPhysicsServer3D::body_get_shape_surface_material(const RID &p_body, uint64_t p_generation, int32_t p_slot) const {
	Dictionary result;
	if (OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id()) {
		return result;
	}
	const auto *body = body_owner.get_or_null(p_body);
	const int index = surface_index(body, p_generation);
	if (index < 0 || p_slot < 0 || p_slot >= body->slot_count(index)) {
		return result;
	}
	bool overridden = false;
	const auto material = body->get_shape_surface(index, overridden, p_slot);
	result["overridden"] = overridden;
	result["live"] = body->has_shape_id(index);
	result["friction"] = material.friction;
	result["restitution"] = material.restitution;
	result["rolling_resistance"] = material.rollingResistance;
	result["tangent_velocity"] = b3_to_godot(material.tangentVelocity);
	result["user_material_id"] = material.userMaterialId;
	result["custom_color"] = material.customColor;
	return result;
}
