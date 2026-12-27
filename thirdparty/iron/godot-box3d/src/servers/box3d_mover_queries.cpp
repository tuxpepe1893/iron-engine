#include "box3d_physics_server_3d.hpp"

#include "../misc/box3d_shape_proxy.hpp"
#include "../misc/type_conversions.hpp"
#include "../shapes/box3d_shape_impl_3d.hpp"
#include "../objects/box3d_body_impl_3d.hpp"
#include "../spaces/box3d_space_3d.hpp"

#include <box3d/box3d.h>
#include <box3d/collision.h>
#include <box3d/constants.h>
#include <godot_cpp/classes/os.hpp>
#include <godot_cpp/templates/hash_set.hpp>
#include <godot_cpp/templates/local_vector.hpp>

namespace {

constexpr int MAX_MOVER_PLANES = 4096;

bool valid_vector(const Vector3 &p_vector) {
	return p_vector.is_finite() && p_vector.length_squared() < B3_HUGE * B3_HUGE;
}

bool valid_pose(const Transform3D &p_transform) {
	const Basis &basis = p_transform.basis;
	return valid_vector(p_transform.origin) && basis.is_finite() && basis.determinant() > 0 &&
			(basis.transposed() * basis).is_equal_approx(Basis());
}

bool make_mover(const Vector3 &p_origin, const Vector3 &p_a, const Vector3 &p_b, real_t p_radius, b3Capsule &r_capsule) {
	if (!valid_vector(p_origin) || !valid_vector(p_a) || !valid_vector(p_b) || !(p_radius > 0 && p_radius < B3_HUGE) ||
			p_a.distance_to(p_b) < B3_MIN_CAPSULE_LENGTH) {
		return false;
	}
	r_capsule = { godot_to_b3(p_a), godot_to_b3(p_b), float(p_radius) };
	return true;
}

Dictionary mover_hit(const Box3DBodyImpl3D *p_body, b3ShapeId p_shape) {
	Dictionary hit;
	const int index = p_body->find_shape_index(p_shape);
	hit["rid"] = p_body->get_rid();
	hit["collider_id"] = p_body->get_instance_id();
	hit["shape"] = index;
	hit["generation"] = p_body->get_shape_generation(index);
	return hit;
}

Dictionary mover_plane(const Box3DBodyImpl3D *p_body, b3ShapeId p_shape, const b3PlaneResult &p_result, const Vector3 &p_origin) {
	Dictionary hit = mover_hit(p_body, p_shape);
	// The contact point is relative to the query origin. The plane constrains displacement, not position.
	hit["point"] = p_origin + b3_to_godot(p_result.point);
	hit["plane"] = b3_to_godot(p_result.plane);
	hit["triangle_index"] = p_result.triangleIndex;
	hit["child_index"] = p_result.childIndex;
	hit["material_index"] = p_result.materialIndex;
	return hit;
}

struct MoverQuery {
	HashSet<RID> excluded;
	Vector3 origin;
	int limit;
	Array hits;

	MoverQuery(const TypedArray<RID> &p_exclude, const Vector3 &p_origin, int p_limit) : origin(p_origin), limit(p_limit) {
		for (int i = 0; i < p_exclude.size(); ++i) {
			excluded.insert(p_exclude[i]);
		}
	}

	const Box3DBodyImpl3D *filter(b3ShapeId p_shape) const {
		auto *object = static_cast<Box3DShapedObjectImpl3D *>(b3Body_GetUserData(b3Shape_GetBody(p_shape)));
		auto *body = dynamic_cast<Box3DBodyImpl3D *>(object);
		return body && !excluded.has(body->get_rid()) ? body : nullptr;
	}

	static bool accept(b3ShapeId p_shape, void *p_context) {
		return static_cast<MoverQuery *>(p_context)->filter(p_shape) != nullptr;
	}

	static bool collect(b3ShapeId p_shape, const b3PlaneResult *p_planes, int p_count, void *p_context) {
		auto &query = *static_cast<MoverQuery *>(p_context);
		const auto *body = query.filter(p_shape);
		if (body) {
			for (int i = 0; i < p_count && query.hits.size() < query.limit; ++i) {
				query.hits.push_back(mover_plane(body, p_shape, p_planes[i], query.origin));
			}
		}
		return query.hits.size() < query.limit;
	}
};

const Box3DBodyImpl3D *query_body(const Box3DPhysicsServer3D &p_server, const RID &p_body, const Transform3D &p_pose, uint64_t p_mask) {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id() || !p_mask || !valid_pose(p_pose)) {
		return nullptr;
	}
	const auto *body = p_server.get_body(p_body);
	if (!body || !body->has_body_id() || !body->get_space() || body->get_space()->is_locked() || !b3Body_IsValid(body->get_body_id())) {
		return nullptr;
	}
	return body;
}

bool valid_body_cast(const Vector3 &p_translation, real_t p_max_fraction) {
	return valid_vector(p_translation) && p_translation.length_squared() > 0 && p_max_fraction > 0 && p_max_fraction <= 1;
}

bool valid_query_shape(const Box3DShapeImpl3D *p_shape, const Transform3D &p_transform, real_t p_margin) {
	return p_shape && p_shape->get_type() != PhysicsServer3D::SHAPE_SEPARATION_RAY &&
			valid_pose(p_transform) && p_margin >= 0 && p_margin < B3_HUGE;
}

bool valid_proxy(const Box3DShapeProxy3D &p_query) {
	const auto &proxy = p_query.get_proxy();
	if (!p_query.is_supported() || proxy.count <= 0 || proxy.count > B3_MAX_SHAPE_CAST_POINTS ||
			!(proxy.radius >= 0 && proxy.radius < B3_HUGE)) {
		return false;
	}
	for (int i = 0; i < proxy.count; ++i) {
		if (!valid_vector(b3_to_godot(proxy.points[i]))) { return false; }
	}
	return true;
}

Dictionary body_cast_hit(const Box3DBodyImpl3D *p_body, const b3BodyCastResult &p_hit) {
	if (!p_hit.hit || !b3Shape_IsValid(p_hit.shapeId)) { return {}; }
	Dictionary hit = mover_hit(p_body, p_hit.shapeId);
	hit["position"] = b3_to_godot(p_hit.point);
	hit["normal"] = b3_to_godot(p_hit.normal);
	hit["fraction"] = p_hit.fraction;
	hit["triangle_index"] = p_hit.triangleIndex;
	hit["material_id"] = p_hit.userMaterialId;
	hit["iterations"] = p_hit.iterations;
	return hit;
}

} // namespace

Dictionary Box3DPhysicsServer3D::body_cast_ray_at_pose(const RID &p_body, const Transform3D &p_pose, const Vector3 &p_from, const Vector3 &p_to, uint64_t p_mask, real_t p_max_fraction) const {
	const auto *body = query_body(*this, p_body, p_pose, p_mask);
	const Vector3 translation = p_to - p_from;
	if (!body || !valid_vector(p_from) || !valid_vector(p_to) || !valid_body_cast(translation, p_max_fraction)) { return {}; }
	return body_cast_hit(body, b3Body_CastRay(body->get_body_id(), godot_to_b3(p_from), godot_to_b3(translation),
			godot_to_b3_query_filter(p_mask), float(p_max_fraction), godot_to_b3_transform(p_pose)));
}

Dictionary Box3DPhysicsServer3D::body_cast_shape_at_pose(const RID &p_body, const Transform3D &p_pose, const RID &p_shape, const Transform3D &p_transform, const Vector3 &p_translation, uint64_t p_mask, real_t p_margin, real_t p_max_fraction, bool p_can_encroach) const {
	const auto *body = query_body(*this, p_body, p_pose, p_mask);
	if (!body || !valid_body_cast(p_translation, p_max_fraction)) { return {}; }
	const auto *shape = get_shape(p_shape);
	if (!valid_query_shape(shape, p_transform, p_margin)) { return {}; }
	// Box3D transforms the body into the query origin's frame. Rotate the proxy
	// points here, but supply their world origin only once to the native query.
	const Box3DShapeProxy3D query(shape, Transform3D(p_transform.basis, Vector3()), p_margin);
	if (!valid_proxy(query)) { return {}; }
	return body_cast_hit(body, b3Body_CastShape(body->get_body_id(), godot_to_b3(p_transform.origin), &query.get_proxy(),
			godot_to_b3(p_translation), godot_to_b3_query_filter(p_mask), float(p_max_fraction), p_can_encroach, godot_to_b3_transform(p_pose)));
}

bool Box3DPhysicsServer3D::body_overlaps_shape_at_pose(const RID &p_body, const Transform3D &p_pose, const RID &p_shape, const Transform3D &p_transform, uint64_t p_mask, real_t p_margin) const {
	const auto *body = query_body(*this, p_body, p_pose, p_mask);
	if (!body) { return false; }
	const auto *shape = get_shape(p_shape);
	if (!valid_query_shape(shape, p_transform, p_margin)) { return false; }
	const Box3DShapeProxy3D query(shape, Transform3D(p_transform.basis, Vector3()), p_margin);
	return valid_proxy(query) && b3Body_OverlapShape(body->get_body_id(), godot_to_b3(p_transform.origin), &query.get_proxy(),
			godot_to_b3_query_filter(p_mask), godot_to_b3_transform(p_pose));
}

real_t Box3DPhysicsServer3D::space_cast_mover(const RID &p_space, const Vector3 &p_origin, const Vector3 &p_center_a, const Vector3 &p_center_b, real_t p_radius, const Vector3 &p_translation, uint64_t p_mask, const TypedArray<RID> &p_exclude) const {
	b3Capsule capsule;
	if (!space_is_mutable(p_space) || !valid_vector(p_translation) || !make_mover(p_origin, p_center_a, p_center_b, p_radius, capsule)) {
		return -1;
	}
	MoverQuery query(p_exclude, p_origin, 0);
	return b3World_CastMover(space_owner.get_or_null(p_space)->get_world_id(), godot_to_b3(p_origin), &capsule,
			godot_to_b3(p_translation), godot_to_b3_query_filter(p_mask), MoverQuery::accept, &query);
}

Array Box3DPhysicsServer3D::space_collide_mover(const RID &p_space, const Vector3 &p_origin, const Vector3 &p_center_a, const Vector3 &p_center_b, real_t p_radius, uint64_t p_mask, const TypedArray<RID> &p_exclude, int32_t p_max_results) const {
	b3Capsule capsule;
	if (!space_is_mutable(p_space) || p_max_results < 1 || p_max_results > MAX_MOVER_PLANES || !make_mover(p_origin, p_center_a, p_center_b, p_radius, capsule)) {
		return Array();
	}
	MoverQuery query(p_exclude, p_origin, p_max_results);
	b3World_CollideMover(space_owner.get_or_null(p_space)->get_world_id(), godot_to_b3(p_origin), &capsule,
			godot_to_b3_query_filter(p_mask), MoverQuery::collect, &query);
	return query.hits;
}

Array Box3DPhysicsServer3D::body_collide_mover(const RID &p_body, const Vector3 &p_origin, const Vector3 &p_center_a, const Vector3 &p_center_b, real_t p_radius, const Transform3D &p_pose, uint64_t p_mask, int32_t p_max_results) const {
	Array hits;
	b3Capsule capsule;
	if (OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id() || !valid_pose(p_pose) ||
			p_max_results < 1 || p_max_results > MAX_MOVER_PLANES || !make_mover(p_origin, p_center_a, p_center_b, p_radius, capsule)) {
		return hits;
	}
	const auto *body = body_owner.get_or_null(p_body);
	if (!body || !body->has_body_id() || !body->get_space() || body->get_space()->is_locked()) {
		return hits;
	}
	LocalVector<b3BodyPlaneResult> planes;
	planes.resize(p_max_results);
	const int count = b3Body_CollideMover(body->get_body_id(), planes.ptr(), p_max_results, godot_to_b3(p_origin),
			&capsule, godot_to_b3_query_filter(p_mask), godot_to_b3_transform(p_pose));
	for (int i = 0; i < count; ++i) {
		hits.push_back(mover_plane(body, planes[i].shapeId, planes[i].result, p_origin));
	}
	return hits;
}

Dictionary Box3DPhysicsServer3D::body_time_of_impact_mover(const RID &p_body, const Vector3 &p_origin, const Vector3 &p_center_a, const Vector3 &p_center_b, real_t p_radius, const Vector3 &p_translation, const Transform3D &p_start, const Transform3D &p_end, uint64_t p_mask) const {
	b3Capsule capsule;
	if (OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id() || !valid_pose(p_start) || !valid_pose(p_end) ||
			!valid_vector(p_translation) || !make_mover(p_origin, p_center_a, p_center_b, p_radius, capsule)) {
		return Dictionary();
	}
	const auto *body = body_owner.get_or_null(p_body);
	if (!body || !body->has_body_id() || !body->get_space() || body->get_space()->is_locked()) {
		return Dictionary();
	}
	const auto result = b3Body_TimeOfImpactMover(body->get_body_id(), godot_to_b3(p_origin), &capsule, godot_to_b3(p_translation),
			godot_to_b3_query_filter(p_mask), godot_to_b3_transform(p_start), godot_to_b3_transform(p_end));
	if (B3_IS_NULL(result.shapeId) || result.fraction >= 1) {
		return Dictionary();
	}
	Dictionary hit = mover_hit(body, result.shapeId);
	hit["point"] = b3_to_godot(result.point);
	hit["normal"] = b3_to_godot(result.normal);
	hit["fraction"] = result.fraction;
	return hit;
}

Dictionary Box3DPhysicsServer3D::mover_solve_planes(const Vector3 &p_target_delta, const Vector3 &p_velocity, const PackedVector4Array &p_planes, const PackedFloat32Array &p_push_limits, const PackedByteArray &p_clip_velocity) const {
	const int count = p_planes.size();
	if (count > MAX_MOVER_PLANES || count != p_push_limits.size() || count != p_clip_velocity.size() || !valid_vector(p_target_delta) || !valid_vector(p_velocity)) {
		return Dictionary();
	}
	LocalVector<b3CollisionPlane> planes;
	planes.resize(count);
	for (int i = 0; i < count; ++i) {
		const Vector4 plane = p_planes[i];
		const b3Vec3 normal = godot_to_b3(Vector3(plane.x, plane.y, plane.z));
		const float limit = p_push_limits[i];
		if (!plane.is_finite() || !b3IsNormalized(normal) || Math::abs(plane.w) >= B3_HUGE || !Math::is_finite(limit) || limit < 0) {
			return Dictionary();
		}
		planes[i] = { { normal, float(plane.w) }, limit, 0, p_clip_velocity[i] != 0 };
	}
	const auto result = b3SolvePlanes(godot_to_b3(p_target_delta), planes.ptr(), count);
	const auto velocity = b3ClipVector(godot_to_b3(p_velocity), planes.ptr(), count);
	PackedFloat32Array pushes;
	pushes.resize(count);
	for (int i = 0; i < count; ++i) {
		pushes.set(i, planes[i].push);
	}
	Dictionary response;
	response["delta"] = b3_to_godot(result.delta);
	response["velocity"] = b3_to_godot(velocity);
	response["pushes"] = pushes;
	response["iterations"] = result.iterationCount;
	return response;
}
