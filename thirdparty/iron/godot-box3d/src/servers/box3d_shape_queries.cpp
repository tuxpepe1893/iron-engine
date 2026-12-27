#include "box3d_physics_server_3d.hpp"

#include "../misc/box3d_shape_point.hpp"
#include "../misc/type_conversions.hpp"
#include "../objects/box3d_area_impl_3d.hpp"
#include "../objects/box3d_body_impl_3d.hpp"
#include "../spaces/box3d_space_3d.hpp"

#include <godot_cpp/classes/os.hpp>

namespace {

Box3DShapedObjectImpl3D *query_owner(const Box3DPhysicsServer3D &p_server, const RID &p_rid) {
	if (OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id()) {
		return nullptr;
	}
	Box3DShapedObjectImpl3D *object = p_server.get_body(p_rid);
	if (!object) {
		object = p_server.get_area(p_rid);
	}
	return object && object->get_space() && object->get_space()->is_locked() ? nullptr : object;
}

b3ShapeId live_shape(const Box3DShapedObjectImpl3D *p_object, uint64_t p_generation) {
	if (!p_object || !p_object->get_space() || !p_generation) {
		return b3_nullShapeId;
	}
	const int index = p_object->find_shape_generation(p_generation);
	if (index < 0 || !p_object->has_shape_id(index)) {
		return b3_nullShapeId;
	}
	const auto shape = p_object->get_shape_id(index);
	return b3Shape_IsValid(shape) ? shape : b3_nullShapeId;
}

} // namespace

bool Box3DPhysicsServer3D::object_set_shape_collision_filter(const RID &p_object, uint64_t p_generation, uint64_t p_category, uint64_t p_mask, int32_t p_group) {
	auto *object = query_owner(*this, p_object);
	const int index = object ? object->find_shape_generation(p_generation) : -1;
	if (index < 0) { return false; }
	const auto filter = godot_to_b3_filter(p_category, p_mask, p_group);
	object->set_shape_filter(index, &filter);
	return true;
}

bool Box3DPhysicsServer3D::object_reset_shape_collision_filter(const RID &p_object, uint64_t p_generation) {
	auto *object = query_owner(*this, p_object);
	const int index = object ? object->find_shape_generation(p_generation) : -1;
	if (index < 0) { return false; }
	object->set_shape_filter(index, nullptr);
	return true;
}

Dictionary Box3DPhysicsServer3D::object_get_shape_collision_filter(const RID &p_object, uint64_t p_generation) const {
	const auto *object = query_owner(*this, p_object);
	const int index = object ? object->find_shape_generation(p_generation) : -1;
	if (index < 0) { return {}; }
	const auto filter = object->get_shape_filter(index);
	Dictionary result;
	result["category"] = filter.categoryBits;
	result["mask"] = filter.maskBits;
	result["group"] = filter.groupIndex;
	result["overridden"] = object->has_shape_filter_override(index);
	return result;
}

uint64_t Box3DPhysicsServer3D::object_get_shape_generation(const RID &p_object, int32_t p_index) const {
	const auto *object = query_owner(*this, p_object);
	return object ? object->get_shape_generation(p_index) : 0;
}

Variant Box3DPhysicsServer3D::object_get_shape_aabb(const RID &p_object, uint64_t p_generation) const {
	const auto id = live_shape(query_owner(*this, p_object), p_generation);
	if (B3_IS_NULL(id) || b3Shape_GetType(id) == b3_halfSpaceShape) {
		return Variant();
	}
	return b3_to_godot(b3Shape_GetAABB(id));
}

Dictionary Box3DPhysicsServer3D::object_cast_shape_ray(const RID &p_object, uint64_t p_generation, const Vector3 &p_from, const Vector3 &p_to) const {
	Dictionary hit;
	const auto id = live_shape(query_owner(*this, p_object), p_generation);
	const auto delta = p_to - p_from;
	if (B3_IS_NULL(id) || !p_from.is_finite() || !delta.is_finite() || delta == Vector3()) {
		return hit;
	}
	const auto result = b3Shape_RayCast(id, godot_to_b3(p_from), godot_to_b3(delta));
	if (!result.hit) {
		return hit;
	}
	hit["position"] = b3_to_godot(result.point);
	hit["normal"] = b3_to_godot(result.normal);
	hit["fraction"] = result.fraction;
	hit["iterations"] = result.iterations;
	hit["triangle_index"] = result.triangleIndex;
	hit["child_index"] = result.childIndex;
	hit["material_index"] = result.materialIndex;
	const int slot = result.materialIndex;
	hit["material_id"] = slot > 0 && slot < b3Shape_GetMeshMaterialCount(id) ?
			b3Shape_GetMeshSurfaceMaterial(id, slot).userMaterialId : b3Shape_GetSurfaceMaterial(id).userMaterialId;
	return hit;
}

Dictionary Box3DPhysicsServer3D::object_query_shape_point(const RID &p_object, uint64_t p_generation, const Vector3 &p_point) const {
	Dictionary result;
	const auto id = live_shape(query_owner(*this, p_object), p_generation);
	b3Vec3 closest{};
	bool inside = false;
	if (B3_IS_NULL(id) || !p_point.is_finite() || !box3d_shape_point(id, godot_to_b3(p_point), closest, inside)) {
		return result;
	}
	result["inside"] = inside;
	result["closest_point"] = b3_to_godot(closest);
	result["distance"] = p_point.distance_to(b3_to_godot(closest));
	return result;
}

Array Box3DPhysicsServer3D::area_get_shape_overlaps(const RID &p_area, uint64_t p_generation, int32_t p_max_results) const {
	const auto *area = dynamic_cast<Box3DAreaImpl3D *>(query_owner(*this, p_area));
	const auto id = live_shape(area, p_generation);
	if (B3_IS_NULL(id) || !b3Shape_IsSensor(id) || p_max_results < 1 || p_max_results > 65536) {
		return Array();
	}
	return area->get_space()->get_sensor_visitors(area, id, p_max_results);
}
