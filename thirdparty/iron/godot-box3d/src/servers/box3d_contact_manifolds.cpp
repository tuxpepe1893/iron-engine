#include "box3d_physics_server_3d.hpp"

#include "../misc/type_conversions.hpp"
#include "../objects/box3d_body_impl_3d.hpp"
#include "../spaces/box3d_space_3d.hpp"

#include <box3d/box3d.h>
#include <box3d/collision.h>
#include <godot_cpp/classes/os.hpp>
#include <godot_cpp/templates/local_vector.hpp>

namespace {

struct ContactSide {
	RID body;
	uint64_t generation = 0;
	uint64_t material = 0;
	b3Pos center{};
	b3ShapeId mesh_id = b3_nullShapeId;

	uint64_t surface_at(int p_triangle) const {
		if (p_triangle < 0 || B3_IS_NULL(mesh_id)) { return material; }
		const auto *mesh = b3Shape_GetMesh(mesh_id).data;
		if (!mesh || p_triangle >= mesh->triangleCount) { return material; }
		const auto *slots = b3GetMeshMaterialIndices(mesh);
		if (!slots || slots[p_triangle] >= b3Shape_GetMeshMaterialCount(mesh_id)) { return material; }
		return b3Shape_GetMeshSurfaceMaterial(mesh_id, slots[p_triangle]).userMaterialId;
	}

	bool resolve(b3ShapeId p_shape, const Box3DSpace3D *p_space) {
		if (!b3Shape_IsValid(p_shape)) {
			return false;
		}
		const b3BodyId id = b3Shape_GetBody(p_shape);
		auto *object = static_cast<Box3DShapedObjectImpl3D *>(b3Body_GetUserData(id));
		const auto *owner = dynamic_cast<const Box3DBodyImpl3D *>(object);
		if (!owner || owner->get_space() != p_space) {
			return false;
		}
		generation = owner->get_shape_generation(owner->find_shape_index(p_shape));
		body = owner->get_rid();
		material = b3Shape_GetSurfaceMaterial(p_shape).userMaterialId;
		if (b3Shape_GetType(p_shape) == b3_meshShape) { mesh_id = p_shape; }
		center = b3Body_GetWorldCenter(id);
		return generation != 0;
	}
};

Dictionary snapshot_point(const b3ManifoldPoint &p_point, const ContactSide &p_a, const ContactSide &p_b) {
	Dictionary sample;
	sample["id"] = p_point.featureId;
	sample["persisted"] = p_point.persisted;
	sample["anchor_a"] = b3_to_godot(b3OffsetPos(p_a.center, p_point.anchorA));
	sample["anchor_b"] = b3_to_godot(b3OffsetPos(p_b.center, p_point.anchorB));
	sample["separation"] = p_point.separation;
	sample["normal_impulse"] = p_point.normalImpulse;
	sample["total_normal_impulse"] = p_point.totalNormalImpulse;
	sample["normal_velocity"] = p_point.normalVelocity;
	sample["triangle_index"] = p_point.triangleIndex;
	sample["material_a"] = p_a.surface_at(p_point.triangleIndex);
	sample["material_b"] = p_b.surface_at(p_point.triangleIndex);
	sample["triangle_feature"] = int32_t(p_point.triangleFeature);
	sample["mesh_flags"] = int32_t(p_point.meshFlags);
	return sample;
}

} // namespace

Array Box3DPhysicsServer3D::body_get_contact_manifolds(const RID &p_body, uint64_t p_generation, int32_t p_max_results) const {
	Array result;
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id() || p_max_results < 1 || p_max_results > 4096) {
		return result;
	}
	const auto *body = body_owner.get_or_null(p_body);
	if (!body || !body->get_space() || body->get_space()->is_locked() || !body->has_body_id()) {
		return result;
	}
	const auto id = body->get_body_id();
	if (!b3Body_IsValid(id) || !b3Body_IsEnabled(id)) {
		return result;
	}
	b3ShapeId shape = b3_nullShapeId;
	if (p_generation != 0) {
		const int index = body->find_shape_generation(p_generation);
		if (index < 0 || !body->has_shape_id(index)) {
			return result;
		}
		shape = body->get_shape_id(index);
		if (!b3Shape_IsValid(shape)) {
			return result;
		}
	}

	// Select the attachment before limiting pairs. A mesh contact can supply
	// several manifolds, so apply the public limit again when flattening.
	const int capacity = MIN(p_max_results, B3_IS_NULL(shape) ? b3Body_GetContactCapacity(id) : b3Shape_GetContactCapacity(shape));
	if (capacity <= 0) {
		return result;
	}
	LocalVector<b3ContactData> pairs;
	pairs.resize(capacity);
	const int count = B3_IS_NULL(shape) ? b3Body_GetContactData(id, pairs.ptr(), capacity) : b3Shape_GetContactData(shape, pairs.ptr(), capacity);
	// Each pair borrows a native manifold array. Copy its fields now and never
	// retain a pointer across callbacks, body changes or a subsequent step.
	for (int i = 0; i < count && result.size() < p_max_results; ++i) {
		const auto &pair = pairs[i];
		ContactSide a, b;
		if (!pair.manifolds || !a.resolve(pair.shapeIdA, body->get_space()) || !b.resolve(pair.shapeIdB, body->get_space())) {
			continue;
		}
		uint32_t key[3];
		b3StoreContactId(pair.contactId, key);
		for (int m = 0; m < pair.manifoldCount && result.size() < p_max_results; ++m) {
			const b3Manifold &manifold = pair.manifolds[m];
			if (!manifold.pointCount) {
				continue;
			}
			Dictionary item;
			item["space"] = body->get_space()->get_rid();
			item["contact_id"] = (uint64_t(key[2]) << 32) | key[0];
			item["manifold_index"] = m;
			item["body_a"] = a.body;
			item["generation_a"] = a.generation;
			item["material_a"] = a.material;
			item["body_b"] = b.body;
			item["generation_b"] = b.generation;
			item["material_b"] = b.material;
			item["normal"] = b3_to_godot(manifold.normal);
			item["friction_impulse"] = b3_to_godot(manifold.frictionImpulse);
			item["rolling_impulse"] = b3_to_godot(manifold.rollingImpulse);
			item["twist_impulse"] = manifold.twistImpulse;
			Array points;
			for (int j = 0; j < manifold.pointCount; ++j) {
				points.push_back(snapshot_point(manifold.points[j], a, b));
			}
			item["points"] = points;
			result.push_back(item);
		}
	}
	return result;
}
