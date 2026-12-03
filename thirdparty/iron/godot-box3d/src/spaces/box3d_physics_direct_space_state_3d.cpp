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
	const bool is_area = dynamic_cast<Box3DAreaImpl3D*>(object) != nullptr;
	if (is_area && !p_filter.collide_with_areas) {
		return false;
	}
	if (!is_area && !p_filter.collide_with_bodies) {
		return false;
	}
	if (p_filter.should_exclude(object->get_rid())) {
		return false;
	}
	if (p_filter.motion_body != nullptr) {
		// Body motion shares filters across recovery, separation rays, and casts.
		// Both bodies' exceptions and the current query's full-width object IDs
		// apply before a native hit can shorten motion or push recovery.
		auto* body = dynamic_cast<Box3DBodyImpl3D*>(object);
		if (body == nullptr || body->get_collision_exceptions().has(p_filter.motion_body->get_rid())) {
			return false;
		}
		const auto* server = Box3DPhysicsServer3D::get_singleton();
		if (server->body_test_motion_is_excluding_body(body->get_rid()) || server->body_test_motion_is_excluding_object(body->get_instance_id())) {
			return false;
		}
	}
	r_object = object;
	return true;
}

bool overlap_result_fcn(b3ShapeId p_shape_id, void* p_context) {
	auto* ctx = static_cast<OverlapContext*>(p_context);
	if (ctx->count >= ctx->max_results) {
		return false;
	}

	const b3BodyId body_id = b3Shape_GetBody(p_shape_id);
	Box3DShapedObjectImpl3D* object = nullptr;
	if (!should_report(p_shape_id, *ctx->filter, object)) {
		return true;
	}

	if (ctx->boundary != nullptr) {
		const int index = object->find_shape_index(p_shape_id);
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
	result.shape = object->find_shape_index(p_shape_id);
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

	const b3BodyId body_id = b3Shape_GetBody(p_shape_id);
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
	b3ShapeId shape;
	int local_shape;
};
struct RecoveryContext {
	const Box3DQueryFilter3D *filter;
	const b3ShapeProxy *proxy;
	LocalVector<RecoveryContact> *contacts;
	int local_shape;
	const Box3DShapeImpl3D *boundary = nullptr;
	Transform3D boundary_transform;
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
	LocalVector<Box3DShapeContact> contacts;
	if (ctx->boundary != nullptr) {
		box3d_world_boundary_contacts(ctx->boundary, ctx->boundary_transform, object->get_shape(index),
				object->get_transform() * object->get_shape_transform(index), contacts);
	} else {
	box3d_shape_contacts(*ctx->proxy, object->get_shape(index), object->get_transform() * object->get_shape_transform(index), contacts);
	}
	for (const auto &contact : contacts) {
		ctx->contacts->push_back({ contact, p_shape, ctx->local_shape });
	}
	return true;
}

struct RayContext {
	const Box3DQueryFilter3D* filter = nullptr;
	bool discard_initial_hit = false;
	Vector3 motion;
	bool discard_nonblocking = false;
	bool has_hit = false;
	b3ShapeId shape_id = b3_nullShapeId;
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
	MotionCollisionData collision;
	collision.object = object;
	collision.position = b3_to_godot(point);
	collision.normal = b3_to_godot(normal);
	collision.fraction = fraction;
	collision.local_shape = ctx->local_shape;
	collision.collider_shape = object->find_shape_index(p_shape_id);
	append_motion_collision(*ctx->collisions, collision);
	if (ctx->has_hit && fraction >= ctx->fraction) {
		return ctx->fraction;
	}
	ctx->has_hit = true;
	ctx->shape_id = p_shape_id;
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

float cast_result_fcn(b3ShapeId p_shape_id, b3Pos p_point, b3Vec3 p_normal, float p_fraction, uint64_t, int, int, void* p_context) {
	auto* ctx = static_cast<RayContext*>(p_context);

	const b3BodyId body_id = b3Shape_GetBody(p_shape_id);
	Box3DShapedObjectImpl3D* object = nullptr;
	if (!should_report(p_shape_id, *ctx->filter, object)) {
		return -1.0f;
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
	ctx->shape_id = p_shape_id;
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
		cast_result_fcn(p_shape_id, godot_to_b3(point), b3Neg(hit.normal), hit.fraction, 0, -1, -1, ctx->result);
	}
	return true;
}

void query_boundary_candidates(b3WorldId p_world, b3QueryFilter p_filter, b3OverlapResultFcn *p_callback, void *p_context) {
	const float bound = FLT_MAX / 16.0f;
	b3World_OverlapAABB(p_world, { { -bound, -bound, -bound }, { bound, bound, bound } }, p_filter, p_callback, p_context);
}

} // namespace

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
	return intersect_ray_filtered(p_from, p_to, filter, p_hit_from_inside, p_result);
}

bool Box3DPhysicsDirectSpaceState3D::intersect_ray_filtered(const Vector3 &p_from, const Vector3 &p_to, const Box3DQueryFilter3D &filter, bool p_hit_from_inside, PhysicsServer3DExtensionRayResult *p_result) {
	RayContext context;
	context.filter = &filter;
	context.discard_initial_hit = !p_hit_from_inside;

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

	const b3BodyId body_id = b3Shape_GetBody(context.shape_id);
	auto* object = static_cast<Box3DShapedObjectImpl3D*>(b3Body_GetUserData(body_id));
	if (object == nullptr) {
		return false;
	}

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

int32_t Box3DPhysicsDirectSpaceState3D::intersect_point_filtered(const Vector3 &p_position, const Box3DQueryFilter3D &filter, PhysicsServer3DExtensionShapeResult *p_results, int32_t p_max_results) {

	const b3Vec3 point = godot_to_b3(p_position);
	b3ShapeProxy proxy;
	proxy.points = &point;
	proxy.count = 1;
	proxy.radius = 0.0f;

	OverlapContext context;
	context.filter = &filter;
	context.results = p_results;
	context.max_results = p_max_results;

	b3World_OverlapShape(space->get_world_id(), b3Vec3_zero, &proxy, filter.filter, overlap_result_fcn, &context);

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

int32_t Box3DPhysicsDirectSpaceState3D::overlap_shape_filtered(const RID &p_shape_rid, const Transform3D &p_transform, real_t p_margin, Box3DQueryFilter3D filter, PhysicsServer3DExtensionShapeResult *p_results, int32_t p_max_results) {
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
		query_boundary_candidates(space->get_world_id(), filter.filter, overlap_result_fcn, &context);
	} else {
	b3World_OverlapShape(space->get_world_id(), b3Vec3_zero, &proxy, filter.filter, overlap_result_fcn, &context);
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

bool Box3DPhysicsDirectSpaceState3D::cast_shape_filtered(const RID &p_shape_rid, const Transform3D &p_transform, const Vector3 &p_motion, real_t p_margin, const Box3DQueryFilter3D &filter, float *p_closest_safe, float *p_closest_unsafe, PhysicsServer3DExtensionShapeRestInfo *p_info) {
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
	if (p_info != nullptr) {
		const b3BodyId body_id = b3Shape_GetBody(context.shape_id);
		auto *object = static_cast<Box3DShapedObjectImpl3D *>(b3Body_GetUserData(body_id));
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

	LocalVector<RecoveryContact> contacts;
	b3ShapeProxy proxy = shape_proxy.get_proxy();
	proxy.radius += MAX(float(p_margin), 0.0f);
	RecoveryContext context{ &filter, &proxy, &contacts, 0 };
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
	const b3BodyId body_id = b3Shape_GetBody(deepest->shape);
	auto *object = static_cast<Box3DShapedObjectImpl3D *>(b3Body_GetUserData(body_id));
	p_info->point = deepest->contact.point_collider;
	p_info->normal = deepest->contact.normal;
	p_info->rid = object->get_rid();
	p_info->collider_id = object->get_instance_id();
	p_info->shape = object->find_shape_index(deepest->shape);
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

	PhysicsServer3DExtensionMotionResult unused{};
	if (p_result == nullptr) {
		p_result = &unused;
	}
	p_result->travel = Vector3();
	p_result->remainder = p_motion;
	p_result->collision_depth = 0.0f;
	p_result->collision_safe_fraction = 1.0f;
	p_result->collision_unsafe_fraction = 1.0f;
	p_result->collision_count = 0;

	if (p_body.get_shape_count() == 0) {
		p_result->travel = p_motion;
		p_result->remainder = Vector3();
		return false;
	}

	Box3DQueryFilter3D filter;
	filter.set_collision_mask(p_body.get_collision_mask());
	filter.exclude.insert(p_body.get_rid());
	if (auto* body = dynamic_cast<Box3DBodyImpl3D*>(&p_body)) {
		filter.motion_body = body;
		for (const auto& exception : body->get_collision_exceptions()) {
			filter.exclude.insert(exception.key);
		}
	}

	const real_t margin = MAX(p_margin, real_t(0.001));
	Transform3D recovered_transform = p_transform;
	Vector3 recovery;
	LocalVector<MotionCollisionData> recovery_collisions;
	bool has_recovery = false;
	// Relaxation removes 40% of the remaining overlap per pass. Eight passes
	// leave millimeters of penetration even against a single flat floor.
	for (int attempt = 0; attempt < 16; attempt++) {
		LocalVector<RecoveryContact> contacts;
		for (int i = 0; i < p_body.get_shape_count(); i++) {
			if (p_body.is_shape_disabled(i)) {
				continue;
			}
			if (auto *ray = dynamic_cast<Box3DSeparationRayShapeImpl3D *>(p_body.get_shape(i))) {
				const Transform3D pose = recovered_transform * p_body.get_shape_transform(i);
				const Vector3 end = pose.xform(Vector3(0, 0, ray->get_length()));
				Box3DQueryFilter3D ray_filter = filter;
				ray_filter.ignore_world_boundaries = true;
				RayContext hit;
				hit.filter = &ray_filter;
				hit.discard_initial_hit = true;
				b3World_CastRay(space->get_world_id(), godot_to_b3(pose.origin), godot_to_b3(end - pose.origin), filter.filter, cast_result_fcn, &hit);
				if (hit.has_hit) {
					const Vector3 normal = ray->get_slide_on_slope() ? b3_to_godot(hit.normal) : (pose.origin - end).normalized();
					const Vector3 point = b3_to_godot(hit.point);
					contacts.push_back({ { end, point, normal, MAX(normal.dot(point - end), real_t(0)) }, hit.shape_id, i });
				}
				continue;
			}
			Box3DShapeProxy3D shape_proxy(p_body.get_shape(i), recovered_transform * p_body.get_shape_transform(i), margin);
			if (!shape_proxy.is_supported()) {
				continue;
			}
			b3ShapeProxy proxy = shape_proxy.get_proxy();
			RecoveryContext ctx{ &filter, &proxy, &contacts, i };
			b3World_OverlapShape(space->get_world_id(), b3Vec3_zero, &proxy, filter.filter, recovery_result_fcn, &ctx);
		}
		Vector3 correction;
		real_t total_priority = 0.0;
		for (const auto &entry : contacts) {
			const b3BodyId body_id = b3Shape_GetBody(entry.shape);
			auto *object = static_cast<Box3DShapedObjectImpl3D *>(b3Body_GetUserData(body_id));
			auto *body = dynamic_cast<Box3DBodyImpl3D *>(object);
			total_priority += body != nullptr ? body->get_collision_priority() : 1.0;
		}
		const real_t priority_normalization = Math::is_zero_approx(total_priority) ? 1.0 : (real_t)contacts.size() / total_priority;
		for (const auto &entry : contacts) {
			const auto &contact = entry.contact;
			if (contact.depth > CMP_EPSILON) {
				auto *object = static_cast<Box3DShapedObjectImpl3D *>(b3Body_GetUserData(b3Shape_GetBody(entry.shape)));
				MotionCollisionData collision;
				collision.object = object;
				collision.position = contact.point_collider;
				collision.normal = contact.normal;
				collision.depth = contact.depth;
				collision.local_shape = entry.local_shape;
				collision.collider_shape = object->find_shape_index(entry.shape);
				append_motion_collision(recovery_collisions, collision);
			}
			has_recovery |= contact.depth > CMP_EPSILON;
			const real_t depth = contact.depth - correction.dot(contact.normal);
			if (depth > CMP_EPSILON) {
				const b3BodyId body_id = b3Shape_GetBody(entry.shape);
				auto *object = static_cast<Box3DShapedObjectImpl3D *>(b3Body_GetUserData(body_id));
				auto *body = dynamic_cast<Box3DBodyImpl3D *>(object);
				const real_t priority = body != nullptr ? body->get_collision_priority() : 1.0;
				correction += contact.normal * depth * 0.4 * priority * priority_normalization;
			}
		}
		if (correction.length_squared() < CMP_EPSILON * CMP_EPSILON) {
			break;
		}
		recovery += correction;
		recovered_transform.origin += correction;
	}

	MotionCastContext context;
	context.filter = &filter;
	LocalVector<MotionCollisionData> cast_collisions;
	for (int32_t i = 0; i < p_body.get_shape_count() && !p_motion.is_zero_approx(); ++i) {
		if (p_body.is_shape_disabled(i)) {
			continue;
		}
		if (auto *ray = dynamic_cast<Box3DSeparationRayShapeImpl3D *>(p_body.get_shape(i))) {
			if (!p_collide_separation_ray && !ray->get_slide_on_slope()) {
				continue;
			}
		}
		const Box3DShapeProxy3D shape_proxy(p_body.get_shape(i), recovered_transform * p_body.get_shape_transform(i), margin);
		if (!shape_proxy.is_supported()) {
			continue;
		}
		MotionCastContext candidate;
		candidate.filter = &filter;
		candidate.motion = p_motion;
		candidate.collisions = &cast_collisions;
		candidate.local_shape = i;
		candidate.query_shape = p_body.get_shape_id(i);
		candidate.query_transform = godot_to_b3_transform(recovered_transform);
		candidate.margin = (float)margin;
		b3ShapeProxy proxy = shape_proxy.get_proxy();
		b3World_CastShape(space->get_world_id(), b3Vec3_zero, &proxy, godot_to_b3(p_motion), filter.filter, motion_cast_result_fcn, &candidate);
		if (candidate.has_hit && (!context.has_hit || candidate.fraction < context.fraction)) {
			context = candidate;
		}
	}

	const float unsafe_fraction = context.has_hit ? CLAMP(context.fraction, 0.0f, 1.0f) : 1.0f;
	const float motion_length = (float)p_motion.length();
	const float safe_backoff_fraction = context.has_hit && motion_length > CMP_EPSILON ?
			MIN(1.0f, MAX((float)margin, B3_LINEAR_SLOP) / motion_length) : 0.0f;
	const float safe_fraction = context.has_hit ? MAX(0.0f, unsafe_fraction - safe_backoff_fraction) : 1.0f;
	p_result->travel = recovery + p_motion * safe_fraction;
	p_result->remainder = p_motion * (1.0f - safe_fraction);
	p_result->collision_safe_fraction = safe_fraction;
	p_result->collision_unsafe_fraction = unsafe_fraction;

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
	for (uint32_t i = 0; i < reported_collisions.size(); i++) {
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
	const int32_t collision_limit = MAX(0, MIN(MIN(p_max_collisions, 32), (int32_t)reported_collisions.size()));
	for (int32_t i = 0; i < collision_limit; i++) {
		fill_motion_collision(reported_collisions[i], p_result->collisions[i]);
		p_result->collision_depth = MAX(p_result->collision_depth, reported_collisions[i].depth);
	}
	p_result->collision_count = collision_limit;

	return context.has_hit || (has_recovery && p_recovery_as_collision);
}
