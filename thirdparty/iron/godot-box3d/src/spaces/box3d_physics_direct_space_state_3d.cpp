#include "box3d_physics_direct_space_state_3d.hpp"

#include "../../../box3d/src/half_space.h"

#include "../misc/box3d_recovery_geometry.hpp"
#include "../misc/box3d_shape_contacts.hpp"
#include "../misc/box3d_shape_proxy.hpp"
#include "../misc/type_conversions.hpp"
#include "../objects/box3d_area_impl_3d.hpp"
#include "../objects/box3d_body_impl_3d.hpp"
#include "../objects/box3d_shaped_object_impl_3d.hpp"
#include "../servers/box3d_physics_server_3d.hpp"
#include "../shapes/box3d_separation_ray_shape_impl_3d.hpp"
#include "../shapes/box3d_shape_impl_3d.hpp"
#include "../shapes/box3d_world_boundary_shape_impl_3d.hpp"
#include "box3d_query_filter_3d.hpp"
#include "box3d_space_3d.hpp"

#include <box3d/box3d.h>
#include <box3d/collision.h>
#include <box3d/constants.h>
#include <godot_cpp/classes/physics_shape_query_parameters3d.hpp>
#include <algorithm>
#include <optional>
#include <vector>

namespace {

struct OverlapContext {
	const Box3DQueryFilter3D* filter = nullptr;
	PhysicsServer3DExtensionShapeResult* results = nullptr;
	int32_t max_results = 0;
	int32_t count = 0;
	const Box3DShapeImpl3D *boundary = nullptr;
	Transform3D boundary_transform;
};

bool should_report(b3ShapeId p_shape_id, const Box3DQueryFilter3D& p_filter, Box3DShapedObjectImpl3D*& r_object) {
	if (p_filter.ignore_world_boundaries && b3Shape_GetType(p_shape_id) == b3_halfSpaceShape) {
		return false;
	}
	auto* object = static_cast<Box3DShapedObjectImpl3D*>(b3Body_GetUserData(b3Shape_GetBody(p_shape_id)));
	if (object == nullptr) {
		return false;
	}
	if (p_filter.pick_ray && !object->is_ray_pickable()) {
		return false;
	}
	if (p_filter.motion_body != nullptr) {
		// Read both exception maps in place. This query is synchronous, so no
		// temporary RID set is needed for the moving body or its exceptions.
		const auto *moving = p_filter.motion_body;
		if (object == moving || !p_filter.collide_with_bodies) {
			return false;
		}
		auto *body = dynamic_cast<Box3DBodyImpl3D *>(object);
		if (!body || moving->get_collision_exceptions().has(body->get_rid()) ||
				body->get_collision_exceptions().has(moving->get_rid())) {
			return false;
		}
		const auto *server = Box3DPhysicsServer3D::get_singleton();
		if (server->body_test_motion_is_excluding_body(body->get_rid()) || server->body_test_motion_is_excluding_object(body->get_instance_id())) {
			return false;
		}
	} else {
		const bool is_area = dynamic_cast<Box3DAreaImpl3D *>(object) != nullptr;
		if (is_area ? !p_filter.collide_with_areas : !p_filter.collide_with_bodies) {
			return false;
		}
	}
	if (p_filter.should_exclude(object->get_rid())) {
		return false;
	}
	r_object = object;
	return true;
}

bool overlap_result_fcn(b3ShapeId p_shape_id, void* p_context) {
	auto* ctx = static_cast<OverlapContext*>(p_context);
	if (ctx->count >= ctx->max_results) {
		return false;
	}

	Box3DShapedObjectImpl3D* object = nullptr;
	if (!should_report(p_shape_id, *ctx->filter, object)) {
		return true;
	}

	const int index = object->find_shape_index(p_shape_id);
	if (ctx->boundary != nullptr) {
		if (index < 0) {
			return true;
		}
		LocalVector<Box3DShapeContact> contacts;
		box3d_world_boundary_contacts(ctx->boundary, ctx->boundary_transform, object->get_shape(index),
				object->get_transform() * object->get_shape_transform(index), contacts, 1);
		if (contacts.is_empty()) {
			return true;
		}
	}

	PhysicsServer3DExtensionShapeResult& result = ctx->results[ctx->count];
	result.rid = object->get_rid();
	result.collider_id = object->get_instance_id();
	result.shape = index;
	ctx->count++;
	return true;
}

struct CollideShapeContext {
	const Box3DQueryFilter3D* filter = nullptr;
	const b3ShapeProxy* query_proxy = nullptr;
	Vector3* results = nullptr;
	int32_t max_results = 0;
	int32_t count = 0;
	const Box3DShapeImpl3D *boundary = nullptr;
	Transform3D boundary_transform;
};

// Reports the closest points between the query shape and one overlapping shape. Godot wants
// world-space pairs, and b3ShapeDistance runs in frame A, which is world space here because
// Box3DShapeProxy3D already bakes the transform into its points.
bool collide_shape_result_fcn(b3ShapeId p_shape_id, void* p_context) {
	auto* ctx = static_cast<CollideShapeContext*>(p_context);
	if (ctx->count >= ctx->max_results) {
		return false;
	}

	Box3DShapedObjectImpl3D* object = nullptr;
	if (!should_report(p_shape_id, *ctx->filter, object)) {
		return true;
	}

	const Transform3D object_transform = object->get_transform();
	for (int32_t i = 0; i < object->get_shape_count(); i++) {
		if (!object->has_shape_id(i) || !B3_ID_EQUALS(object->get_shape_id(i), p_shape_id)) {
			continue;
		}

		LocalVector<Box3DShapeContact> contacts;
		if (ctx->boundary != nullptr) {
			box3d_world_boundary_contacts(ctx->boundary, ctx->boundary_transform, object->get_shape(i),
					object_transform * object->get_shape_transform(i), contacts, ctx->max_results - ctx->count);
		} else {
		box3d_shape_contacts(*ctx->query_proxy, object->get_shape(i), object_transform * object->get_shape_transform(i), contacts, ctx->max_results - ctx->count);
		}
		for (const auto &contact : contacts) {
			ctx->results[ctx->count * 2] = contact.point_query;
			ctx->results[ctx->count * 2 + 1] = contact.point_collider;
			ctx->count++;
		}
		return true;
	}
	return true;
}

struct RecoveryContact {
	Box3DShapeContact contact;
	Box3DShapedObjectImpl3D *object;
	int collider_shape;
	int local_shape;
	real_t priority;
};

struct RecoveryContext {
	const Box3DQueryFilter3D *filter;
	const b3ShapeProxy *proxy = nullptr;
	int local_shape = 0;
	const Box3DShapeImpl3D *boundary = nullptr;
	Transform3D boundary_transform;
	LocalVector<Box3DShapeContact> scratch;
	LocalVector<RecoveryContact> contacts;
	real_t total_priority = 0;

	void append(const Box3DShapeContact &p_contact, Box3DShapedObjectImpl3D *p_object, int p_index) {
		// should_report admits only bodies when motion_body is present.
		const auto *body = filter->motion_body ? static_cast<Box3DBodyImpl3D *>(p_object) : dynamic_cast<Box3DBodyImpl3D *>(p_object);
		const real_t priority = body ? body->get_collision_priority() : real_t(1);
		total_priority += priority;
		contacts.push_back({ p_contact, p_object, p_index, local_shape, priority });
	}
};

bool recovery_result_fcn(b3ShapeId p_shape, void *p_context) {
	auto *ctx = static_cast<RecoveryContext *>(p_context);
	Box3DShapedObjectImpl3D *object = nullptr;
	if (!should_report(p_shape, *ctx->filter, object)) {
		return true;
	}
	const int index = object->find_shape_index(p_shape);
	if (index < 0) {
		return true;
	}
	ctx->scratch.clear();
	if (ctx->boundary != nullptr) {
		box3d_world_boundary_contacts(ctx->boundary, ctx->boundary_transform, object->get_shape(index),
				object->get_transform() * object->get_shape_transform(index), ctx->scratch);
	} else {
		box3d_shape_contacts(*ctx->proxy, object->get_shape(index), object->get_transform() * object->get_shape_transform(index), ctx->scratch);
	}
	for (const auto &contact : ctx->scratch) {
		ctx->append(contact, object, index);
	}
	return true;
}

struct RayContext {
	bool ray_query = false;
	Vector3 ray_origin;
	int face_index = -1;
	uint64_t material = 0;
	const Box3DQueryFilter3D* filter = nullptr;
	bool discard_initial_hit = false;
	Vector3 motion;
	bool discard_nonblocking = false;
	bool has_hit = false;
	b3ShapeId shape_id = b3_nullShapeId;
	Box3DShapedObjectImpl3D *object = nullptr;
	b3Pos point{};
	b3Vec3 normal{};
	float fraction = 1.0f;
};

struct MotionCollisionData {
	Box3DShapedObjectImpl3D *object = nullptr;
	Vector3 position;
	Vector3 normal;
	real_t depth = 0.0;
	float fraction = 1.0f;
	int32_t local_shape = -1;
	int32_t collider_shape = -1;
	// A cast hit at the unsafe fraction, i.e. a contact that limited the motion.
	bool blocking = false;
};

void append_motion_collision(LocalVector<MotionCollisionData> &r_collisions, MotionCollisionData p_collision) {
	if (p_collision.object == nullptr || p_collision.normal.length_squared() < CMP_EPSILON * CMP_EPSILON) {
		return;
	}
	p_collision.normal.normalize();
	for (MotionCollisionData &existing : r_collisions) {
		if (existing.object == p_collision.object && existing.local_shape == p_collision.local_shape &&
				existing.collider_shape == p_collision.collider_shape && existing.normal.dot(p_collision.normal) > 0.99) {
			// Keep the earliest hit's geometry, but never lose a cast fraction, the
			// deepest recovery depth or the blocking flag when a duplicate merges in.
			const real_t depth = MAX(existing.depth, p_collision.depth);
			const float fraction = MIN(existing.fraction, p_collision.fraction);
			const bool blocking = existing.blocking || p_collision.blocking;
			if (p_collision.fraction < existing.fraction ||
					(p_collision.fraction == existing.fraction && p_collision.depth > existing.depth)) {
				existing = p_collision;
			}
			existing.depth = depth;
			existing.fraction = fraction;
			existing.blocking = blocking;
			return;
		}
	}
	r_collisions.push_back(p_collision);
}

struct MotionCastContext : RayContext {
	LocalVector<MotionCollisionData> *collisions = nullptr;
	int32_t local_shape = -1;
	// Live query fixture for contact refinement. Box3D casts hit anything within
	// linear slop, which snags coplanar seams; Godot hits on touch.
	b3ShapeId query_shape = b3_nullShapeId;
	b3Transform query_transform{};
	float margin = 0.0f;
};

float motion_cast_result_fcn(b3ShapeId p_shape_id, b3Pos p_point, b3Vec3 p_normal, float p_fraction, uint64_t, int, int, void *p_context) {
	auto *ctx = static_cast<MotionCastContext *>(p_context);
	Box3DShapedObjectImpl3D *object = nullptr;
	if (!should_report(p_shape_id, *ctx->filter, object)) {
		return -1.0f;
	}
	// Recovery handles degenerate initial overlaps, but a valid blocking contact
	// at fraction zero must still stop motion into a wall.
	if ((p_fraction <= CMP_EPSILON && b3LengthSquared(p_normal) < 0.25f) ||
			b3_to_godot(p_normal).dot(ctx->motion) >= -CMP_EPSILON) {
		return -1.0f;
	}
	float fraction = p_fraction;
	b3Vec3 normal = p_normal;
	b3Pos point = p_point;
	// Refinement needs target geometry; a world boundary (half-space) keeps the native hit.
	if (B3_IS_NON_NULL(ctx->query_shape) && b3Shape_GetType(p_shape_id) != b3_halfSpaceShape) {
		Box3DRecoveryContact contact{};
		fraction = box3d_cast_to_contact(
				ctx->query_shape, ctx->query_transform, godot_to_b3(ctx->motion), p_shape_id, ctx->margin, contact);
		if (fraction < 0.0f) {
			return -1.0f;
		}
		normal = contact.normal;
		point = contact.point;
	}
	if (ctx->collisions) {
		MotionCollisionData collision;
		collision.object = object;
		collision.position = b3_to_godot(point);
		collision.normal = b3_to_godot(normal);
		collision.fraction = fraction;
		collision.local_shape = ctx->local_shape;
		collision.collider_shape = object->find_shape_index(p_shape_id);
		append_motion_collision(*ctx->collisions, collision);
	}
	if (ctx->has_hit && fraction >= ctx->fraction) {
		return ctx->fraction;
	}
	ctx->has_hit = true;
	ctx->shape_id = p_shape_id;
	ctx->object = object;
	ctx->point = point;
	ctx->normal = normal;
	ctx->fraction = fraction;
	return fraction;
}

void fill_motion_collision(const MotionCollisionData &p_source, PhysicsServer3DExtensionMotionCollision &r_target) {
	r_target.position = p_source.position;
	r_target.normal = p_source.normal;
	r_target.depth = p_source.depth;
	r_target.local_shape = p_source.local_shape;
	r_target.collider = p_source.object->get_rid();
	r_target.collider_id = p_source.object->get_instance_id();
	r_target.collider_shape = p_source.collider_shape;
	r_target.collider_velocity = Vector3();
	r_target.collider_angular_velocity = Vector3();
	if (auto *body = dynamic_cast<Box3DBodyImpl3D *>(p_source.object)) {
		r_target.collider_velocity = body->get_velocity_at_point(p_source.position);
		r_target.collider_angular_velocity = body->get_angular_velocity();
	}
}

// A two-sided mesh can hide a farther front face behind the first back face.
// Only in that case, query the mesh BVH again for the nearest original triangle.
struct FrontFaceCast {
	const b3MeshTriangle *triangles;
	b3Vec3 start, delta;
	float fraction;
	int face = -1;
	b3Vec3 normal{};

	static bool visit(b3Vec3 a, b3Vec3 b, b3Vec3 c, int p_index, void *p_context) {
		auto &cast = *static_cast<FrontFaceCast *>(p_context);
		const auto &tri = cast.triangles[p_index];
		if (tri.index2 < tri.index3) { return true; }
		const auto ab = b3Sub(b, a);
		const auto ac = b3Sub(c, a);
		const auto p = b3Cross(cast.delta, ac);
		const float det = b3Dot(ab, p);
		if (det <= 0) { return true; }
		const auto t = b3Sub(cast.start, a);
		const float u = b3Dot(t, p);
		if (u < 0 || u > det) { return true; }
		const auto q = b3Cross(t, ab);
		const float v = b3Dot(cast.delta, q);
		if (v < 0 || u + v > det) { return true; }
		const float fraction = b3Dot(ac, q) / det;
		if (fraction > 0 && fraction < cast.fraction) {
			cast.fraction = fraction;
			cast.face = tri.index1 / 3;
			cast.normal = b3Normalize(b3Cross(ab, ac));
		}
		return true;
	}
};

float cast_result_fcn(b3ShapeId p_shape_id, b3Pos p_point, b3Vec3 p_normal, float p_fraction, uint64_t p_material, int p_triangle, int, void* p_context) {
	auto* ctx = static_cast<RayContext*>(p_context);

	Box3DShapedObjectImpl3D* object = nullptr;
	if (!should_report(p_shape_id, *ctx->filter, object)) {
		return -1.0f;
	}

	int face = -1;
	if (ctx->ray_query && p_triangle >= 0 && b3Shape_GetType(p_shape_id) == b3_meshShape) {
		const int index = object->find_shape_index(p_shape_id);
		if (index >= 0) {
			const bool concave = object->get_shape(index)->get_type() == PhysicsServer3D::SHAPE_CONCAVE_POLYGON;
			const auto mesh = b3Shape_GetMesh(p_shape_id);
			const auto *triangles = b3GetMeshTriangles(mesh.data);
			const auto &triangle = triangles[p_triangle];
			// BVH sorting changes triangle order but our unwelded vertex triples stay intact.
			face = concave ? triangle.index1 / 3 : -1;
			if (!ctx->filter->hit_back_faces && triangle.index2 < triangle.index3) {
				const auto pose = b3Body_GetTransform(b3Shape_GetBody(p_shape_id));
				const auto start = b3InvTransformPoint(pose, godot_to_b3(ctx->ray_origin));
				const auto delta = b3InvRotateVector(pose.q, godot_to_b3(ctx->motion));
				FrontFaceCast cast{ triangles, start, delta, ctx->fraction };
				const auto end = b3MulAdd(start, ctx->fraction, delta);
				b3QueryMesh(&mesh, { b3Min(start, end), b3Max(start, end) }, FrontFaceCast::visit, &cast);
				if (cast.face < 0) { return -1.0f; }
				face = concave ? cast.face : -1;
				p_fraction = cast.fraction;
				p_normal = b3RotateVector(pose.q, cast.normal);
				p_point = godot_to_b3(ctx->ray_origin + ctx->motion * p_fraction);
			}
		}
	}
	if (ctx->discard_nonblocking && b3_to_godot(p_normal).dot(ctx->motion) >= -CMP_EPSILON) {
		return -1.0f;
	}
	if (ctx->discard_initial_hit && p_fraction == 0.0f) {
		return -1.0f;
	}
	if (ctx->has_hit && p_fraction > ctx->fraction) {
		return ctx->fraction;
	}
	ctx->has_hit = true;
	ctx->face_index = face;
	ctx->material = p_material;
	ctx->shape_id = p_shape_id;
	ctx->object = object;
	ctx->point = p_point;
	ctx->normal = p_normal;
	ctx->fraction = p_fraction;
	return p_fraction;
}


struct BoundaryCastContext {
	Plane plane;
	Vector3 motion;
	RayContext *result;
};

bool boundary_cast_result_fcn(b3ShapeId p_shape_id, void *p_context) {
	auto *ctx = static_cast<BoundaryCastContext *>(p_context);
	Box3DShapedObjectImpl3D *object = nullptr;
	if (!should_report(p_shape_id, *ctx->result->filter, object)) {
		return true;
	}
	const int index = object->find_shape_index(p_shape_id);
	if (index < 0) {
		return true;
	}
	Box3DShapeProxy3D finite(object->get_shape(index), object->get_transform() * object->get_shape_transform(index));
	if (!finite.is_supported()) {
		return true;
	}
	const b3CastOutput hit = b3HalfSpace_Cast({ godot_to_b3(ctx->plane.normal), float(ctx->plane.d) }, finite.get_proxy(),
			godot_to_b3(-ctx->motion), ctx->result->fraction);
	if (hit.hit) {
		const Vector3 point = b3_to_godot(hit.point) + ctx->motion * hit.fraction;
		cast_result_fcn(p_shape_id, godot_to_b3(point), b3Neg(hit.normal), hit.fraction, b3Shape_GetSurfaceMaterial(p_shape_id).userMaterialId, -1, -1, ctx->result);
	}
	return true;
}

void query_boundary_candidates(b3WorldId p_world, b3QueryFilter p_filter, b3OverlapResultFcn *p_callback, void *p_context, bool p_static_tree_only = false) {
	const float bound = FLT_MAX / 16.0f;
	const auto overlap = p_static_tree_only ? b3World_OverlapAABB_Static : b3World_OverlapAABB;
	overlap(p_world, { { -bound, -bound, -bound }, { bound, bound, bound } }, p_filter, p_callback, p_context);
}

// The broad phase reports hits in traversal order. Keep a bounded max-heap so
// a later, nearer attachment always displaces the farthest retained hit.
struct CastEntry {
	Box3DShapedObjectImpl3D *object;
	int index;
	b3Pos point;
	b3Vec3 normal;
	float fraction;
	uint64_t material;
	int triangle;
	int child;

	bool operator<(const CastEntry &p_other) const {
		if (fraction != p_other.fraction) { return fraction < p_other.fraction; }
		if (object != p_other.object) { return object->get_rid().get_id() < p_other.object->get_rid().get_id(); }
		return index < p_other.index;
	}
};

struct CastList {
	const Box3DQueryFilter3D &filter;
	int limit;
	std::vector<CastEntry> hits;

	static float collect(b3ShapeId p_shape, b3Pos p_point, b3Vec3 p_normal, float p_fraction,
			uint64_t p_material, int p_triangle, int p_child, void *p_context) {
		auto &ctx = *static_cast<CastList *>(p_context);
		Box3DShapedObjectImpl3D *object = nullptr;
		if (!(p_fraction > 0 && p_fraction <= 1) || !should_report(p_shape, ctx.filter, object)) { return -1; }
		const int index = object->find_shape_index(p_shape);
		if (index < 0) { return -1; }
		CastEntry entry{ object, index, p_point, p_normal, p_fraction, p_material, p_triangle, p_child };
		auto &hits = ctx.hits;
		if (int(hits.size()) < ctx.limit) {
			hits.push_back(entry);
			std::push_heap(hits.begin(), hits.end());
		} else if (entry < hits.front()) {
			std::pop_heap(hits.begin(), hits.end());
			hits.back() = entry;
			std::push_heap(hits.begin(), hits.end());
		}
		return int(hits.size()) == ctx.limit ? hits.front().fraction : 1.0f;
	}

	Array sorted() {
		std::sort_heap(hits.begin(), hits.end());
		Array results;
		for (const auto &hit : hits) {
			Dictionary item;
			item["rid"] = hit.object->get_rid();
			item["collider_id"] = hit.object->get_instance_id();
			item["shape"] = hit.index;
			item["generation"] = hit.object->get_shape_generation(hit.index);
			item["is_area"] = dynamic_cast<Box3DAreaImpl3D *>(hit.object) != nullptr;
			item["position"] = b3_to_godot(hit.point);
			item["normal"] = b3_to_godot(hit.normal);
			item["fraction"] = hit.fraction;
			item["material_id"] = hit.material;
			item["triangle_index"] = hit.triangle;
			item["child_index"] = hit.child;
			results.push_back(item);
		}
		return results;
	}
};

bool valid_cast_vector(const Vector3 &p_vector) {
	return p_vector.is_finite() && p_vector.length_squared() < B3_HUGE * B3_HUGE;
}

} // namespace

Array Box3DPhysicsServer3D::space_overlap_static_aabb64(const RID &p_space, const AABB &p_bounds, uint64_t p_mask, const TypedArray<RID> &p_exclude, int32_t p_max_results) const {
	Array result;
	if (!space_is_mutable(p_space) || !p_mask || p_max_results < 1 || p_max_results > 65536 ||
			!valid_cast_vector(p_bounds.position) || !valid_cast_vector(p_bounds.get_end()) || !b3IsValidAABB(godot_to_b3(p_bounds))) {
		return result;
	}

	Box3DQueryFilter3D filter(p_mask, true, false);
	for (int i = 0; i < p_exclude.size(); ++i) { filter.exclude.insert(p_exclude[i]); }
	LocalVector<PhysicsServer3DExtensionShapeResult> hits;
	hits.resize(p_max_results);
	OverlapContext context;
	context.filter = &filter;
	context.results = hits.ptr();
	context.max_results = p_max_results;
	b3World_OverlapAABB_Static(get_space(p_space)->get_world_id(), godot_to_b3(p_bounds), filter.filter, overlap_result_fcn, &context);
	for (int i = 0; i < context.count; ++i) { result.push_back(box3d_query_identity(hits[i].rid, hits[i].shape)); }
	return result;
}

Array Box3DPhysicsServer3D::space_intersect_ray_all64(const RID &p_space, const Vector3 &p_from, const Vector3 &p_to, uint64_t p_mask, bool p_bodies, bool p_areas, const TypedArray<RID> &p_exclude, int32_t p_max_results, bool p_static_tree_only) const {
	const Vector3 motion = p_to - p_from;
	if (!space_is_mutable(p_space) || !p_mask || (!p_bodies && !p_areas) || p_max_results < 1 || p_max_results > 65536 ||
			!valid_cast_vector(p_from) || !valid_cast_vector(p_to) || !valid_cast_vector(motion) || motion.length_squared() == 0) {
		return {};
	}
	Box3DQueryFilter3D filter(p_mask, p_bodies, p_areas);
	for (int i = 0; i < p_exclude.size(); ++i) { filter.exclude.insert(p_exclude[i]); }
	CastList list{ filter, p_max_results, {} };
	const auto cast = p_static_tree_only ? b3World_CastRay_Static : b3World_CastRay;
	cast(get_space(p_space)->get_world_id(), godot_to_b3(p_from), godot_to_b3(motion), filter.filter, CastList::collect, &list);
	return list.sorted();
}

Array Box3DPhysicsServer3D::space_cast_shape_all64(const RID &p_space, const Ref<PhysicsShapeQueryParameters3D> &p_parameters, uint64_t p_mask, int32_t p_max_results, bool p_static_tree_only) const {
	if (!space_is_mutable(p_space) || !p_mask || p_max_results < 1 || p_max_results > 65536 || p_parameters.is_null()) { return {}; }
	const auto transform = p_parameters->get_transform();
	const auto motion = p_parameters->get_motion();
	const auto margin = p_parameters->get_margin();
	if (!valid_cast_vector(transform.origin) || !transform.basis.is_finite() || transform.basis.determinant() == 0 ||
			!valid_cast_vector(motion) || motion.length_squared() == 0 || !(margin >= 0 && margin < B3_HUGE)) { return {}; }
	const auto *shape = get_shape(p_parameters->get_shape_rid());
	if (!shape || shape->get_type() == PhysicsServer3D::SHAPE_SEPARATION_RAY) { return {}; }
	// Keep probe vertices relative to the start, then supply its world origin separately.
	Box3DShapeProxy3D query(shape, Transform3D(transform.basis, Vector3()), margin);
	const auto &proxy = query.get_proxy();
	if (!query.is_supported() || proxy.count <= 0 || proxy.count > B3_MAX_SHAPE_CAST_POINTS ||
			!(proxy.radius >= 0 && proxy.radius < B3_HUGE)) { return {}; }
	for (int i = 0; i < proxy.count; ++i) {
		if (!valid_cast_vector(b3_to_godot(proxy.points[i]))) { return {}; }
	}
	Box3DQueryFilter3D filter(p_mask, p_parameters->is_collide_with_bodies_enabled(), p_parameters->is_collide_with_areas_enabled());
	const TypedArray<RID> exclude = p_parameters->get_exclude();
	for (int i = 0; i < exclude.size(); ++i) { filter.exclude.insert(exclude[i]); }
	CastList list{ filter, p_max_results, {} };
	const auto cast = p_static_tree_only ? b3World_CastShape_Static : b3World_CastShape;
	cast(get_space(p_space)->get_world_id(), godot_to_b3(transform.origin), &proxy, godot_to_b3(motion), filter.filter, CastList::collect, &list);
	return list.sorted();
}

bool Box3DPhysicsDirectSpaceState3D::_intersect_ray(
		const Vector3& p_from,
		const Vector3& p_to,
		uint32_t p_collision_mask,
		bool p_collide_with_bodies,
		bool p_collide_with_areas,
		bool p_hit_from_inside,
		bool p_hit_back_faces,
		bool p_pick_ray,
		PhysicsServer3DExtensionRayResult* p_result) {
	ERR_FAIL_NULL_V(space, false);

	Box3DQueryFilter3D filter(p_collision_mask, p_collide_with_bodies, p_collide_with_areas);
	filter.direct_state = this;
	filter.pick_ray = p_pick_ray;
	filter.hit_back_faces = p_hit_back_faces;
	return intersect_ray_filtered(p_from, p_to, filter, p_hit_from_inside, p_result);
}

bool Box3DPhysicsDirectSpaceState3D::intersect_ray_filtered(const Vector3 &p_from, const Vector3 &p_to, const Box3DQueryFilter3D &filter, bool p_hit_from_inside, PhysicsServer3DExtensionRayResult *p_result, uint64_t *r_material) {
	RayContext context;
	context.filter = &filter;
	context.discard_initial_hit = !p_hit_from_inside;
	context.ray_query = true;
	context.ray_origin = p_from;
	context.motion = p_to - p_from;
	p_result->face_index = -1;

	if (p_hit_from_inside) {
		PhysicsServer3DExtensionShapeResult overlap{};
		const b3Vec3 point = godot_to_b3(p_from);
		b3ShapeProxy proxy;
		proxy.points = &point;
		proxy.count = 1;
		proxy.radius = 0.0f;
		OverlapContext overlap_context;
		overlap_context.filter = &filter;
		overlap_context.results = &overlap;
		overlap_context.max_results = 1;
		b3World_OverlapShape(space->get_world_id(), b3Vec3_zero, &proxy, filter.filter, overlap_result_fcn, &overlap_context);
		if (overlap_context.count > 0) {
			p_result->position = p_from;
			p_result->normal = Vector3();
			p_result->rid = overlap.rid;
			p_result->collider_id = overlap.collider_id;
			p_result->shape = overlap.shape;
			return true;
		}
	}

	const b3Vec3 origin = godot_to_b3(p_from);
	const b3Vec3 translation = godot_to_b3(p_to - p_from);

	b3World_CastRay(space->get_world_id(), origin, translation, filter.filter, cast_result_fcn, &context);

	if (!context.has_hit) {
		return false;
	}

	auto *object = context.object;
	if (r_material) { *r_material = context.material; }
	p_result->face_index = context.face_index;
	p_result->position = b3_to_godot(context.point);
	p_result->normal = b3_to_godot(context.normal);
	p_result->rid = object->get_rid();
	p_result->collider_id = object->get_instance_id();
	p_result->shape = object->find_shape_index(context.shape_id);
	return true;
}

int32_t Box3DPhysicsDirectSpaceState3D::_intersect_point(
		const Vector3& p_position,
		uint32_t p_collision_mask,
		bool p_collide_with_bodies,
		bool p_collide_with_areas,
		PhysicsServer3DExtensionShapeResult* p_results,
		int32_t p_max_results) {
	ERR_FAIL_NULL_V(space, 0);

	Box3DQueryFilter3D filter(p_collision_mask, p_collide_with_bodies, p_collide_with_areas);
	filter.direct_state = this;
	return intersect_point_filtered(p_position, filter, p_results, p_max_results);
}

int32_t Box3DPhysicsDirectSpaceState3D::intersect_point_filtered(const Vector3 &p_position, const Box3DQueryFilter3D &filter, PhysicsServer3DExtensionShapeResult *p_results, int32_t p_max_results, bool p_static_tree_only) {

	const b3Vec3 point = godot_to_b3(p_position);
	b3ShapeProxy proxy;
	proxy.points = &point;
	proxy.count = 1;
	proxy.radius = 0.0f;

	OverlapContext context;
	context.filter = &filter;
	context.results = p_results;
	context.max_results = p_max_results;

	const auto overlap = p_static_tree_only ? b3World_OverlapShape_Static : b3World_OverlapShape;
	overlap(space->get_world_id(), b3Vec3_zero, &proxy, filter.filter, overlap_result_fcn, &context);

	return context.count;
}

int32_t Box3DPhysicsDirectSpaceState3D::_intersect_shape(
		const RID& p_shape_rid,
		const Transform3D& p_transform,
		const Vector3& p_motion,
		real_t p_margin,
		uint32_t p_collision_mask,
		bool p_collide_with_bodies,
		bool p_collide_with_areas,
		PhysicsServer3DExtensionShapeResult* p_results,
		int32_t p_max_results) {
	Box3DQueryFilter3D filter(p_collision_mask, p_collide_with_bodies, p_collide_with_areas);
	filter.direct_state = this;
	return overlap_shape_filtered(p_shape_rid, p_transform, p_margin, filter, p_results, p_max_results);
}

int32_t Box3DPhysicsDirectSpaceState3D::overlap_shape_filtered(const RID &p_shape_rid, const Transform3D &p_transform, real_t p_margin, Box3DQueryFilter3D filter, PhysicsServer3DExtensionShapeResult *p_results, int32_t p_max_results, bool p_static_tree_only) {
	ERR_FAIL_NULL_V(space, 0);

	Box3DShapeImpl3D* shape = Box3DPhysicsServer3D::get_singleton()->get_shape(p_shape_rid);
	ERR_FAIL_NULL_V(shape, 0);

	const Box3DShapeProxy3D shape_proxy(shape, p_transform);
	const bool boundary = shape->get_type() == PhysicsServer3D::SHAPE_WORLD_BOUNDARY;
	if (!shape_proxy.is_supported() && !boundary) {
		return 0;
	}

	filter.ignore_world_boundaries = shape->get_type() == PhysicsServer3D::SHAPE_SEPARATION_RAY;

	OverlapContext context;
	context.filter = &filter;
	context.results = p_results;
	context.max_results = p_max_results;

	b3ShapeProxy proxy = shape_proxy.get_proxy();
	proxy.radius += MAX(float(p_margin), 0.0f);
	if (boundary) {
		context.boundary = shape;
		context.boundary_transform = p_transform;
		query_boundary_candidates(space->get_world_id(), filter.filter, overlap_result_fcn, &context, p_static_tree_only);
	} else {
		const auto overlap = p_static_tree_only ? b3World_OverlapShape_Static : b3World_OverlapShape;
		overlap(space->get_world_id(), b3Vec3_zero, &proxy, filter.filter, overlap_result_fcn, &context);
	}

	return context.count;
}

bool Box3DPhysicsDirectSpaceState3D::_cast_motion(
		const RID& p_shape_rid,
		const Transform3D& p_transform,
		const Vector3& p_motion,
		real_t p_margin,
		uint32_t p_collision_mask,
		bool p_collide_with_bodies,
		bool p_collide_with_areas,
		float* p_closest_safe,
		float* p_closest_unsafe,
		PhysicsServer3DExtensionShapeRestInfo* p_info) {
	Box3DQueryFilter3D filter(p_collision_mask, p_collide_with_bodies, p_collide_with_areas);
	filter.direct_state = this;
	return cast_shape_filtered(p_shape_rid, p_transform, p_motion, p_margin, filter, p_closest_safe, p_closest_unsafe, p_info);
}

bool Box3DPhysicsDirectSpaceState3D::cast_shape_filtered(const RID &p_shape_rid, const Transform3D &p_transform, const Vector3 &p_motion, real_t p_margin, const Box3DQueryFilter3D &filter, float *p_closest_safe, float *p_closest_unsafe, PhysicsServer3DExtensionShapeRestInfo *p_info, uint64_t *r_material) {
	ERR_FAIL_NULL_V(space, false);

	Box3DShapeImpl3D* shape = Box3DPhysicsServer3D::get_singleton()->get_shape(p_shape_rid);
	ERR_FAIL_NULL_V(shape, false);

	const Box3DShapeProxy3D shape_proxy(shape, p_transform);
	const auto *boundary = dynamic_cast<const Box3DWorldBoundaryShapeImpl3D *>(shape);
	if (!shape_proxy.is_supported() && boundary == nullptr) {
		*p_closest_safe = 1.0;
		*p_closest_unsafe = 1.0;
		return false;
	}


	RayContext context;
	context.filter = &filter;

	context.discard_initial_hit = true;
	b3ShapeProxy proxy = shape_proxy.get_proxy();
	proxy.radius += MAX(float(p_margin), 0.0f);
	if (boundary != nullptr) {
		BoundaryCastContext boundary_context;
		boundary_context.motion = p_motion;
		boundary_context.result = &context;
		if (boundary->get_transformed_plane(p_transform, boundary_context.plane)) {
			query_boundary_candidates(space->get_world_id(), filter.filter, boundary_cast_result_fcn, &boundary_context);
		}
	} else {
	b3World_CastShape(space->get_world_id(), b3Vec3_zero, &proxy, godot_to_b3(p_motion), filter.filter, cast_result_fcn, &context);
	}

	if (!context.has_hit) {
		*p_closest_safe = 1.0;
		*p_closest_unsafe = 1.0;
		return true;
	}

	*p_closest_safe = context.fraction;
	*p_closest_unsafe = context.fraction;
	if (r_material) { *r_material = context.material; }
	if (p_info != nullptr) {
		auto *object = context.object;
		p_info->point = b3_to_godot(context.point);
		p_info->normal = b3_to_godot(context.normal);
		p_info->rid = object->get_rid();
		p_info->collider_id = object->get_instance_id();
		p_info->shape = object->find_shape_index(context.shape_id);
		p_info->linear_velocity = Vector3();
		if (auto *body = dynamic_cast<Box3DBodyImpl3D *>(object)) {
			p_info->linear_velocity = body->get_velocity_at_point(p_info->point);
		}
	}
	return true;
}

bool Box3DPhysicsDirectSpaceState3D::_collide_shape(
		const RID& p_shape_rid,
		const Transform3D& p_transform,
		const Vector3& p_motion,
		real_t p_margin,
		uint32_t p_collision_mask,
		bool p_collide_with_bodies,
		bool p_collide_with_areas,
		void* p_results,
		int32_t p_max_results,
		int32_t* p_result_count) {
	*p_result_count = 0;
	ERR_FAIL_NULL_V(space, false);
	if (p_max_results <= 0) {
		return false;
	}

	Box3DShapeImpl3D* shape = Box3DPhysicsServer3D::get_singleton()->get_shape(p_shape_rid);
	ERR_FAIL_NULL_V(shape, false);

	const Box3DShapeProxy3D shape_proxy(shape, p_transform);
	const bool boundary = shape->get_type() == PhysicsServer3D::SHAPE_WORLD_BOUNDARY;
	if (!shape_proxy.is_supported() && !boundary) {
		return false;
	}

	Box3DQueryFilter3D filter(p_collision_mask, p_collide_with_bodies, p_collide_with_areas);
	filter.direct_state = this;
	filter.ignore_world_boundaries = shape->get_type() == PhysicsServer3D::SHAPE_SEPARATION_RAY;

	CollideShapeContext context;
	context.filter = &filter;
	b3ShapeProxy proxy = shape_proxy.get_proxy();
	proxy.radius += MAX(float(p_margin), 0.0f);
	context.query_proxy = &proxy;
	context.results = static_cast<Vector3*>(p_results);
	context.max_results = p_max_results;

	if (boundary) {
		context.boundary = shape;
		context.boundary_transform = p_transform;
		query_boundary_candidates(space->get_world_id(), filter.filter, collide_shape_result_fcn, &context);
	} else {
	b3World_OverlapShape(
			space->get_world_id(), b3Vec3_zero, &proxy, filter.filter, collide_shape_result_fcn, &context);
	}

	*p_result_count = context.count;
	return context.count > 0;
}

bool Box3DPhysicsDirectSpaceState3D::_rest_info(
		const RID& p_shape_rid,
		const Transform3D& p_transform,
		const Vector3& p_motion,
		real_t p_margin,
		uint32_t p_collision_mask,
		bool p_collide_with_bodies,
		bool p_collide_with_areas,
		PhysicsServer3DExtensionShapeRestInfo* p_info) {
	ERR_FAIL_NULL_V(space, false);

	Box3DShapeImpl3D* shape = Box3DPhysicsServer3D::get_singleton()->get_shape(p_shape_rid);
	ERR_FAIL_NULL_V(shape, false);

	const Box3DShapeProxy3D shape_proxy(shape, p_transform);
	const bool boundary = shape->get_type() == PhysicsServer3D::SHAPE_WORLD_BOUNDARY;
	if (!shape_proxy.is_supported() && !boundary) {
		return false;
	}

	Box3DQueryFilter3D filter(p_collision_mask, p_collide_with_bodies, p_collide_with_areas);
	filter.direct_state = this;
	filter.ignore_world_boundaries = shape->get_type() == PhysicsServer3D::SHAPE_SEPARATION_RAY;

	b3ShapeProxy proxy = shape_proxy.get_proxy();
	proxy.radius += MAX(float(p_margin), 0.0f);
	RecoveryContext context;
	context.filter = &filter;
	context.proxy = &proxy;
	const auto &contacts = context.contacts;
	if (boundary) {
		context.boundary = shape;
		context.boundary_transform = p_transform;
		query_boundary_candidates(space->get_world_id(), filter.filter, recovery_result_fcn, &context);
	} else {
	b3World_OverlapShape(space->get_world_id(), b3Vec3_zero, &proxy, filter.filter, recovery_result_fcn, &context);
	}
	if (contacts.is_empty()) {
		return false;
	}
	const RecoveryContact *deepest = &contacts[0];
	for (const auto &contact : contacts) {
		if (contact.contact.depth > deepest->contact.depth) {
			deepest = &contact;
		}
	}
	auto *object = deepest->object;
	p_info->point = deepest->contact.point_collider;
	p_info->normal = deepest->contact.normal;
	p_info->rid = object->get_rid();
	p_info->collider_id = object->get_instance_id();
	p_info->shape = deepest->collider_shape;
	if (auto *body = dynamic_cast<Box3DBodyImpl3D *>(object)) {
		p_info->linear_velocity = body->get_velocity_at_point(p_info->point);
	}

	return true;
}

Vector3 Box3DPhysicsDirectSpaceState3D::_get_closest_point_to_object_volume(const RID& p_object, const Vector3& p_point) const {
	Box3DShapedObjectImpl3D* object = Box3DPhysicsServer3D::get_singleton()->get_body(p_object);
	if (object == nullptr) {
		object = Box3DPhysicsServer3D::get_singleton()->get_area(p_object);
	}
	if (object == nullptr || !object->has_body_id()) {
		return p_point;
	}

	b3Vec3 result_point{};
	b3Body_GetClosestPoint(object->get_body_id(), &result_point, godot_to_b3(p_point));
	return b3_to_godot(result_point);
}

bool Box3DPhysicsDirectSpaceState3D::test_body_motion(
		Box3DShapedObjectImpl3D &p_body,
		const Transform3D &p_transform,
		const Vector3 &p_motion,
		real_t p_margin,
		int32_t p_max_collisions,
		bool p_collide_separation_ray,
		bool p_recovery_as_collision,
		PhysicsServer3DExtensionMotionResult *p_result) const {
	ERR_FAIL_NULL_V(space, false);

	const bool moving = !p_motion.is_zero_approx();
	if (!p_result && !moving && !p_recovery_as_collision) {
		return false;
	}
	const int32_t shape_count = p_body.get_shape_count();
	if (shape_count == 0) {
		if (p_result) {
			p_result->travel = p_motion;
			p_result->remainder = Vector3();
			p_result->collision_depth = 0.0f;
			p_result->collision_safe_fraction = 1.0f;
			p_result->collision_unsafe_fraction = 1.0f;
			p_result->collision_count = 0;
		}
		return false;
	}

	Box3DQueryFilter3D filter;
	filter.motion_body = dynamic_cast<Box3DBodyImpl3D *>(&p_body);
	if (!filter.motion_body) {
		filter.exclude.insert(p_body.get_rid());
	}
	const bool report_contacts = p_result && p_max_collisions > 0;
	const bool report_recovery = report_contacts && p_recovery_as_collision;
	const real_t margin = MAX(p_margin, real_t(0.001));
	Transform3D recovered_transform = p_transform;
	Vector3 recovery;
	LocalVector<MotionCollisionData> recovery_collisions;
	bool has_recovery = false;
	RecoveryContext ctx;
	ctx.filter = &filter;
	// For a single solid attachment the final overlap and sweep use exactly
	// the same point cloud. Keep its owner alive until the pose or shape changes.
	std::optional<Box3DShapeProxy3D> cached_proxy;
	int cached_index = -1;
	auto proxy_for = [&](int p_index, const Box3DShapeImpl3D *p_shape) -> const Box3DShapeProxy3D & {
		if (cached_index != p_index) {
			cached_proxy.emplace(p_shape, recovered_transform * p_body.get_shape_transform(p_index), margin);
			cached_index = p_index;
		}
		return *cached_proxy;
	};

	// Relaxation removes 40% of the remaining overlap per pass. Eight passes
	// leave millimeters of penetration even against a single flat floor.
	for (int attempt = 0; attempt < 16; attempt++) {
		ctx.contacts.clear();
		ctx.total_priority = 0;
		for (int i = 0; i < shape_count; i++) {
			ctx.local_shape = i;
			if (p_body.is_shape_disabled(i)) {
				continue;
			}
			filter.set_collision_mask(p_body.get_shape_filter(i).maskBits);
			auto *shape = p_body.get_shape(i);
			if (auto *ray = dynamic_cast<Box3DSeparationRayShapeImpl3D *>(shape)) {
				const Transform3D pose = recovered_transform * p_body.get_shape_transform(i);
				const Vector3 end = pose.xform(Vector3(0, 0, ray->get_length()));
				filter.ignore_world_boundaries = true;
				RayContext hit;
				hit.filter = &filter;
				hit.discard_initial_hit = true;
				b3World_CastRay(space->get_world_id(), godot_to_b3(pose.origin), godot_to_b3(end - pose.origin), filter.filter, cast_result_fcn, &hit);
				filter.ignore_world_boundaries = false;
				if (hit.has_hit) {
					const Vector3 normal = ray->get_slide_on_slope() ? b3_to_godot(hit.normal) : (pose.origin - end).normalized();
					const Vector3 point = b3_to_godot(hit.point);
					const int index = report_recovery ? hit.object->find_shape_index(hit.shape_id) : -1;
					ctx.append({ end, point, normal, MAX(normal.dot(point - end), real_t(0)) }, hit.object, index);
				}
				continue;
			}
			const auto &shape_proxy = proxy_for(i, shape);
			if (!shape_proxy.is_supported()) {
				continue;
			}
			ctx.proxy = &shape_proxy.get_proxy();
			b3World_OverlapShape(space->get_world_id(), b3Vec3_zero, ctx.proxy, filter.filter, recovery_result_fcn, &ctx);
		}
		Vector3 correction;
		const real_t priority_normalization = Math::is_zero_approx(ctx.total_priority) ? 1.0 : (real_t)ctx.contacts.size() / ctx.total_priority;
		for (const auto &entry : ctx.contacts) {
			const auto &contact = entry.contact;
			if (contact.depth > CMP_EPSILON) {
				if (!p_result && p_recovery_as_collision) {
					return true;
				}
				has_recovery = true;
				if (report_recovery) {
					MotionCollisionData collision;
					collision.object = entry.object;
					collision.position = contact.point_collider;
					collision.normal = contact.normal;
					collision.depth = contact.depth;
					collision.local_shape = entry.local_shape;
					collision.collider_shape = entry.collider_shape;
					append_motion_collision(recovery_collisions, collision);
				}
			}
			const real_t depth = contact.depth - correction.dot(contact.normal);
			if (depth > CMP_EPSILON) {
				correction += contact.normal * depth * 0.4 * entry.priority * priority_normalization;
			}
		}
		if (correction.length_squared() < CMP_EPSILON * CMP_EPSILON) {
			break;
		}
		recovery += correction;
		recovered_transform.origin += correction;
		cached_index = -1;
	}

	MotionCastContext context;
	context.filter = &filter;
	LocalVector<MotionCollisionData> cast_collisions;
	const int32_t cast_count = moving ? shape_count : 0;
	for (int32_t i = 0; i < cast_count; ++i) {
		if (p_body.is_shape_disabled(i)) {
			continue;
		}
		filter.set_collision_mask(p_body.get_shape_filter(i).maskBits);
		auto *shape = p_body.get_shape(i);
		if (auto *ray = dynamic_cast<Box3DSeparationRayShapeImpl3D *>(shape)) {
			if (!p_collide_separation_ray && !ray->get_slide_on_slope()) {
				continue;
			}
		}
		const auto &shape_proxy = proxy_for(i, shape);
		if (!shape_proxy.is_supported()) {
			continue;
		}
		MotionCastContext candidate;
		candidate.filter = &filter;
		candidate.motion = p_motion;
		candidate.collisions = report_contacts ? &cast_collisions : nullptr;
		candidate.local_shape = i;
		candidate.query_shape = p_body.get_shape_id(i);
		candidate.query_transform = godot_to_b3_transform(recovered_transform);
		candidate.margin = (float)margin;
		b3ShapeProxy proxy = shape_proxy.get_proxy();
		b3World_CastShape(space->get_world_id(), b3Vec3_zero, &proxy, godot_to_b3(p_motion), filter.filter, motion_cast_result_fcn, &candidate);
		if (candidate.has_hit && (!context.has_hit || candidate.fraction < context.fraction)) {
			if (!p_result) {
				return true;
			}
			context = candidate;
		}
	}

	const bool collided = context.has_hit || (has_recovery && p_recovery_as_collision);
	if (!p_result) {
		return collided;
	}
	p_result->collision_count = 0;
	p_result->collision_depth = 0.0f;
	const float unsafe_fraction = context.has_hit ? CLAMP(context.fraction, 0.0f, 1.0f) : 1.0f;
	const float motion_length = context.has_hit ? (float)p_motion.length() : 0.0f;
	const float safe_backoff_fraction = context.has_hit && motion_length > CMP_EPSILON ?
			MIN(1.0f, MAX((float)margin, B3_LINEAR_SLOP) / motion_length) : 0.0f;
	const float safe_fraction = context.has_hit ? MAX(0.0f, unsafe_fraction - safe_backoff_fraction) : 1.0f;
	p_result->travel = recovery + p_motion * safe_fraction;
	p_result->remainder = p_motion * (1.0f - safe_fraction);
	p_result->collision_safe_fraction = safe_fraction;
	p_result->collision_unsafe_fraction = unsafe_fraction;
	if (!report_contacts || !collided) {
		return collided;
	}

	LocalVector<MotionCollisionData> reported_collisions;
	if (context.has_hit) {
		for (MotionCollisionData collision : cast_collisions) {
			if (collision.fraction <= unsafe_fraction + 0.001f) {
				// Godot reports rest depth at the unsafe position, where a blocking
				// contact sits about one margin deep. A zero depth would rank the hit
				// below resting recovery contacts, and CharacterBody3D takes its floor
				// normal from the deepest floor collision.
				collision.blocking = true;
				collision.depth = MAX(collision.depth, margin);
				append_motion_collision(reported_collisions, collision);
			}
		}
	}
	if (has_recovery && p_recovery_as_collision) {
		for (const MotionCollisionData &collision : recovery_collisions) {
			append_motion_collision(reported_collisions, collision);
		}
	}
	// Contacts that limited the motion come first, the one opposing the motion
	// most leading: CharacterBody3D slides along collisions[0]. A resting floor
	// contact listed first leaves the slide pointing into a ramp or ledge.
	const auto reported_before = [&p_motion](const MotionCollisionData &a, const MotionCollisionData &b) {
		if (a.blocking != b.blocking) {
			return a.blocking;
		}
		if (a.blocking) {
			const real_t a_opposition = a.normal.dot(p_motion);
			const real_t b_opposition = b.normal.dot(p_motion);
			if (!Math::is_equal_approx(a_opposition, b_opposition)) {
				return a_opposition < b_opposition;
			}
		} else if (!Math::is_equal_approx(a.depth, b.depth)) {
			return a.depth > b.depth;
		}
		return a.fraction < b.fraction;
	};
	// Only the selected prefix can reach the caller. Keep the original selection
	// order (including ties) without sorting the discarded suffix.
	const int32_t collision_limit = MIN(MIN(p_max_collisions, 32), (int32_t)reported_collisions.size());
	for (uint32_t i = 0; i < (uint32_t)collision_limit; i++) {
		uint32_t best = i;
		for (uint32_t j = i + 1; j < reported_collisions.size(); j++) {
			if (reported_before(reported_collisions[j], reported_collisions[best])) {
				best = j;
			}
		}
		if (best != i) {
			SWAP(reported_collisions[i], reported_collisions[best]);
		}
	}
	for (int32_t i = 0; i < collision_limit; i++) {
		fill_motion_collision(reported_collisions[i], p_result->collisions[i]);
		p_result->collision_depth = MAX(p_result->collision_depth, reported_collisions[i].depth);
	}
	p_result->collision_count = collision_limit;

	return collided;
}
