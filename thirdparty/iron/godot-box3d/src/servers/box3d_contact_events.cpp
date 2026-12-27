#include "box3d_physics_server_3d.hpp"

#include "../spaces/box3d_space_3d.hpp"

namespace {

bool matches_body(const Box3DSpace3D::ContactPair &p_pair, const RID &p_body) {
	return !p_body.is_valid() || p_pair.body_a == p_body || p_pair.body_b == p_body;
}

Dictionary contact_pair(const Box3DSpace3D::ContactPair &p_pair) {
	Dictionary result;
	result["contact_id"] = p_pair.contact_id;
	result["begin_step"] = p_pair.begin_step;
	result["body_a"] = p_pair.body_a;
	result["body_b"] = p_pair.body_b;
	result["generation_a"] = p_pair.generation_a;
	result["generation_b"] = p_pair.generation_b;
	result["instance_id_a"] = p_pair.instance_id_a;
	result["instance_id_b"] = p_pair.instance_id_b;
	result["material_a"] = p_pair.material_a;
	result["material_b"] = p_pair.material_b;
	return result;
}

} // namespace

Array Box3DPhysicsServer3D::space_get_sensor_events(const RID &p_space, const RID &p_object) const {
	Array result;
	if (!space_is_mutable(p_space)) {
		return result;
	}
	const auto *space = space_owner.get_or_null(p_space);
	for (const auto &event : space->get_sensor_events()) {
		const auto &pair = event.pair;
		if (p_object.is_valid() && pair.area != p_object && pair.visitor != p_object) {
			continue;
		}
		Dictionary item;
		item["step"] = event.step;
		item["began"] = event.began;
		item["begin_step"] = pair.begin_step;
		item["area"] = pair.area;
		item["visitor"] = pair.visitor;
		item["sensor_generation"] = pair.sensor_generation;
		item["visitor_generation"] = pair.visitor_generation;
		item["area_instance_id"] = pair.area_instance_id;
		item["visitor_instance_id"] = pair.visitor_instance_id;
		item["visitor_is_area"] = pair.visitor_is_area;
		result.push_back(item);
	}
	return result;
}

Array Box3DPhysicsServer3D::space_get_contact_events(const RID &p_space, const RID &p_body) const {
	Array result;
	if (!space_is_mutable(p_space)) {
		return result;
	}
	const auto *space = space_owner.get_or_null(p_space);
	for (const auto &event : space->get_contact_events()) {
		// Historical RID comparison also works for a body freed before its end event.
		if (matches_body(event.pair, p_body)) {
			Dictionary item = contact_pair(event.pair);
			item["step"] = event.step;
			item["began"] = event.began;
			result.push_back(item);
		}
	}
	return result;
}

Array Box3DPhysicsServer3D::space_get_touching_pairs(const RID &p_space, const RID &p_body) const {
	Array result;
	if (!space_is_mutable(p_space)) {
		return result;
	}
	const auto *space = space_owner.get_or_null(p_space);
	for (const auto &pair : space->get_touching_pairs()) {
		if (matches_body(pair.value, p_body)) {
			result.push_back(contact_pair(pair.value));
		}
	}
	return result;
}
