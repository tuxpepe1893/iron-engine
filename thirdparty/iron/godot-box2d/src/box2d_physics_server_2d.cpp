#include <godot_cpp/classes/os.hpp>
#include "box2d_physics_server_2d.h"

#include "joints/box2d_damped_spring_joint_2d.h"
#include "joints/box2d_groove_joint_2d.h"
#include "joints/box2d_pin_joint_2d.h"
#include "shapes/box2d_capsule_shape_2d.h"
#include "shapes/box2d_circle_shape_2d.h"
#include "shapes/box2d_concave_polygon_shape_2d.h"
#include "shapes/box2d_convex_polygon_shape_2d.h"
#include "shapes/box2d_rectangle_shape_2d.h"
#include "shapes/box2d_segment_shape_2d.h"
#include "shapes/box2d_separation_ray_shape_2d.h"
#include "shapes/box2d_shape_pair.h"
#include "shapes/box2d_world_boundary_shape_2d.h"

#include "spaces/box2d_query.h"

#include <godot_cpp/classes/physics_shape_query_parameters2d.hpp>

#include <cmath>

namespace {
constexpr char PHYSICS_SERVER_NAME[] = "Box2DPhysicsServer2D";

bool query_primitives(const Box2DShape2D *p_shape, const Transform2D &p_transform, LocalVector<Box2DShapePrimitive> &r_primitives) {
	const Variant data = p_shape->get_data();
	switch (p_shape->get_type()) {
		case PhysicsServer2D::SHAPE_WORLD_BOUNDARY: {
			b2Plane plane;
			if (!Box2DWorldBoundaryShape2D::make_plane(p_transform, data, plane)) {
				return false;
			}
			r_primitives.push_back(plane);
			break;
		}
		case PhysicsServer2D::SHAPE_CIRCLE: {
			b2Circle circle;
			if (!Box2DCircleShape2D::make_circle(p_transform, data, circle)) {
				return false;
			}
			r_primitives.push_back(circle);
			break;
		}
		case PhysicsServer2D::SHAPE_CAPSULE: {
			b2Capsule capsule;
			if (!Box2DCapsuleShape2D::make_capsule(p_transform, data, capsule)) {
				return false;
			}
			r_primitives.push_back(capsule);
			break;
		}
		case PhysicsServer2D::SHAPE_RECTANGLE: {
			b2Polygon polygon;
			if (!Box2DRectangleShape2D::make_rectangle(p_transform, data, polygon)) {
				return false;
			}
			r_primitives.push_back(polygon);
			break;
		}
		case PhysicsServer2D::SHAPE_CONVEX_POLYGON: {
			LocalVector<b2Polygon> polygons;
			if (!Box2DConvexPolygonShape2D::make_polygons(p_transform, data, polygons)) {
				return false;
			}
			for (const b2Polygon &polygon : polygons) {
				r_primitives.push_back(polygon);
			}
			break;
		}
		case PhysicsServer2D::SHAPE_SEGMENT: {
			b2Segment segment;
			if (!Box2DSegmentShape2D::make_segment(p_transform, data, segment)) {
				return false;
			}
			r_primitives.push_back(segment);
			break;
		}
		case PhysicsServer2D::SHAPE_CONCAVE_POLYGON: {
			ERR_FAIL_COND_V(data.get_type() != Variant::PACKED_VECTOR2_ARRAY, false);
			const PackedVector2Array points = data;
			ERR_FAIL_COND_V(points.size() % 2 != 0, false);
			for (int i = 0; i < points.size(); i += 2) {
				r_primitives.push_back(b2Segment{ to_box2d(p_transform.xform(points[i])), to_box2d(p_transform.xform(points[i + 1])) });
			}
			break;
		}
		default:
			ERR_FAIL_V_MSG(false, "Box2D: shape-pair queries do not yet support this shape type.");
	}
	return true;
}

bool query_separation_ray(const Box2DShape2D *p_ray, const Transform2D &p_ray_transform, const Vector2 &p_motion,
		const Box2DShape2D *p_other, const Transform2D &p_other_transform, Vector2 &r_ray_point, Vector2 &r_other_point) {
	const Variant data = p_ray->get_data();
	ERR_FAIL_COND_V(data.get_type() != Variant::DICTIONARY, false);
	const Dictionary parameters = data;
	ERR_FAIL_COND_V(!parameters.has("length") || !parameters.has("slide_on_slope"), false);
	const float length = parameters["length"];
	ERR_FAIL_COND_V(!std::isfinite(length) || length < 0, false);
	if (Math::is_zero_approx(p_other_transform.determinant())) {
		return false;
	}
	const Vector2 from = p_ray_transform.get_origin();
	Vector2 to = p_ray_transform.xform(Vector2(0, length));
	const Vector2 direction = (to - from).normalized();
	to += direction * MAX(0.0f, float(direction.dot(p_motion)));
	if (from == to) {
		return false;
	}
	// Intersect in the target's local space, preserving affine transforms of
	// circles and capsules. Target motion is not part of separation-ray queries.
	const Transform2D inverse = p_other_transform.affine_inverse();
	b2RayCastInput input = {};
	input.origin = to_box2d(inverse.xform(from));
	input.translation = to_box2d(inverse.basis_xform(to - from));
	input.maxFraction = 1.0f;
	LocalVector<Box2DShapePrimitive> primitives;
	b2CastOutput nearest = {};
	if (p_other->get_type() == PhysicsServer2D::SHAPE_CONVEX_POLYGON) {
		LocalVector<b2Vec2> hull;
		if (!Box2DConvexPolygonShape2D::make_hull(Transform2D(), p_other->get_data(), hull)) {
			return false;
		}
		nearest = box2d_shape_pair::ray_cast_hull(input, hull.ptr(), hull.size());
	} else if (!query_primitives(p_other, Transform2D(), primitives)) {
		return false;
	}
	for (const Box2DShapePrimitive &primitive : primitives) {
		b2CastOutput hit = {};
		switch (primitive.type) {
			case b2_circleShape:
				hit = b2CastRayCircle(&primitive.circle, &input);
				break;
			case b2_capsuleShape:
				hit = b2CastRayCapsule(&primitive.capsule, &input);
				break;
			case b2_polygonShape:
				hit = b2CastRayPolygon(&primitive.polygon, &input);
				break;
			case b2_segmentShape:
				hit = b2CastRaySegment(&primitive.segment, &input, false);
				break;
			default:
				break;
		}
		// Initial containment and outward-facing hits do not separate a ray.
		if (hit.hit && to_godot(b2Neg(input.translation)).dot(Vector2(hit.normal.x, hit.normal.y)) >= CMP_EPSILON) {
			nearest = hit;
			input.maxFraction = hit.fraction;
		}
	}
	if (!nearest.hit || to_godot(b2Neg(input.translation)).dot(Vector2(nearest.normal.x, nearest.normal.y)) < CMP_EPSILON) {
		return false;
	}
	r_ray_point = to;
	r_other_point = p_other_transform.xform(to_godot(nearest.point));
	if (bool(parameters["slide_on_slope"])) {
		const Vector2 normal(nearest.normal.x, nearest.normal.y);
		const Vector2 global_normal = inverse.basis_xform_inv(normal).normalized();
		r_other_point = to + global_normal * r_other_point.distance_to(to);
	}
	return true;
}
} //namespace

void Box2DPhysicsServer2D::_bind_methods() {
	ClassDB::bind_method(D_METHOD("space_set_execution_mode", "space", "mode"), &Box2DPhysicsServer2D::space_set_execution_mode);
	ClassDB::bind_method(D_METHOD("space_get_execution_mode", "space"), &Box2DPhysicsServer2D::space_get_execution_mode);
	ClassDB::bind_method(D_METHOD("space_get_last_step_thread_id", "space"), &Box2DPhysicsServer2D::space_get_last_step_thread_id);

	ClassDB::bind_method(D_METHOD("object_set_collision_filter", "object", "category", "mask", "group"), &Box2DPhysicsServer2D::object_set_collision_filter);
	ClassDB::bind_method(D_METHOD("object_get_collision_filter", "object"), &Box2DPhysicsServer2D::object_get_collision_filter);
	ClassDB::bind_method(D_METHOD("space_intersect_point64", "space", "position", "mask", "bodies", "areas", "exclude", "max_results"), &Box2DPhysicsServer2D::space_intersect_point64);
	ClassDB::bind_method(D_METHOD("space_intersect_ray64", "space", "from", "to", "mask", "bodies", "areas", "exclude", "hit_from_inside"), &Box2DPhysicsServer2D::space_intersect_ray64);
	ClassDB::bind_method(D_METHOD("space_intersect_shape64", "space", "parameters", "mask", "max_results"), &Box2DPhysicsServer2D::space_intersect_shape64);
	ClassDB::bind_method(D_METHOD("space_cast_shape64", "space", "parameters", "mask", "max_results"), &Box2DPhysicsServer2D::space_cast_shape64);
	ClassDB::bind_method(D_METHOD("body_enable_hit_events", "body", "enabled"), &Box2DPhysicsServer2D::body_enable_hit_events);
	ClassDB::bind_method(D_METHOD("body_are_hit_events_enabled", "body"), &Box2DPhysicsServer2D::body_are_hit_events_enabled);
	ClassDB::bind_method(D_METHOD("space_get_contact_hit_events", "space"), &Box2DPhysicsServer2D::space_get_contact_hit_events);
	ClassDB::bind_method(D_METHOD("body_get_shape_generation", "body", "index"), &Box2DPhysicsServer2D::body_get_shape_generation);
	ClassDB::bind_method(D_METHOD("body_is_shape_generation_valid", "body", "generation"), &Box2DPhysicsServer2D::body_is_shape_generation_valid);
	ClassDB::bind_method(D_METHOD("body_get_shape_instance_transform", "body", "generation"), &Box2DPhysicsServer2D::body_get_shape_instance_transform);
	ClassDB::bind_method(D_METHOD("body_set_shape_instance_transform", "body", "generation", "transform"), &Box2DPhysicsServer2D::body_set_shape_instance_transform);
	ClassDB::bind_method(D_METHOD("body_set_shape_instance_disabled", "body", "generation", "disabled"), &Box2DPhysicsServer2D::body_set_shape_instance_disabled);
	ClassDB::bind_method(D_METHOD("space_is_mutable", "space"), &Box2DPhysicsServer2D::space_is_mutable);
	ClassDB::bind_method(D_METHOD("space_set_sleep_thresholds", "space", "linear", "angular"), &Box2DPhysicsServer2D::space_set_sleep_thresholds);
	ClassDB::bind_method(D_METHOD("space_get_sleep_thresholds", "space"), &Box2DPhysicsServer2D::space_get_sleep_thresholds);
	ClassDB::bind_method(D_METHOD("body_set_sleep_threshold", "body", "value"), &Box2DPhysicsServer2D::body_set_sleep_threshold);
	ClassDB::bind_method(D_METHOD("body_get_sleep_threshold", "body"), &Box2DPhysicsServer2D::body_get_sleep_threshold);
	ClassDB::bind_method(D_METHOD("body_set_use_world_sleep_thresholds", "body", "enabled"), &Box2DPhysicsServer2D::body_set_use_world_sleep_thresholds);
	ClassDB::bind_method(D_METHOD("body_get_use_world_sleep_thresholds", "body"), &Box2DPhysicsServer2D::body_get_use_world_sleep_thresholds);
	ClassDB::bind_method(D_METHOD("space_set_allowed_penetration", "space", "distance"), &Box2DPhysicsServer2D::space_set_allowed_penetration);
	ClassDB::bind_method(D_METHOD("space_get_allowed_penetration", "space"), &Box2DPhysicsServer2D::space_get_allowed_penetration);
	ClassDB::bind_method(D_METHOD("space_set_time_to_sleep", "space", "seconds"), &Box2DPhysicsServer2D::space_set_time_to_sleep);
	ClassDB::bind_method(D_METHOD("space_get_time_to_sleep", "space"), &Box2DPhysicsServer2D::space_get_time_to_sleep);
	ClassDB::bind_method(D_METHOD("space_set_substeps", "space", "value"), &Box2DPhysicsServer2D::space_set_substeps);
	ClassDB::bind_method(D_METHOD("space_get_substeps", "space"), &Box2DPhysicsServer2D::space_get_substeps);
	ClassDB::bind_method(D_METHOD("space_set_contact_tuning", "space", "value"), &Box2DPhysicsServer2D::space_set_contact_tuning);
	ClassDB::bind_method(D_METHOD("space_get_contact_tuning", "space"), &Box2DPhysicsServer2D::space_get_contact_tuning);
	ClassDB::bind_method(D_METHOD("space_set_joint_tuning", "space", "value"), &Box2DPhysicsServer2D::space_set_joint_tuning);
	ClassDB::bind_method(D_METHOD("space_get_joint_tuning", "space"), &Box2DPhysicsServer2D::space_get_joint_tuning);
	ClassDB::bind_method(D_METHOD("space_enable_sleeping", "space", "enabled"), &Box2DPhysicsServer2D::space_enable_sleeping);
	ClassDB::bind_method(D_METHOD("space_is_sleeping_enabled", "space"), &Box2DPhysicsServer2D::space_is_sleeping_enabled);
	ClassDB::bind_method(D_METHOD("space_enable_continuous", "space", "enabled"), &Box2DPhysicsServer2D::space_enable_continuous);
	ClassDB::bind_method(D_METHOD("space_is_continuous_enabled", "space"), &Box2DPhysicsServer2D::space_is_continuous_enabled);
	ClassDB::bind_method(D_METHOD("space_enable_warm_starting", "space", "enabled"), &Box2DPhysicsServer2D::space_enable_warm_starting);
	ClassDB::bind_method(D_METHOD("space_is_warm_starting_enabled", "space"), &Box2DPhysicsServer2D::space_is_warm_starting_enabled);
	ClassDB::bind_method(D_METHOD("space_set_restitution_threshold", "space", "value"), &Box2DPhysicsServer2D::space_set_restitution_threshold);
	ClassDB::bind_method(D_METHOD("space_get_restitution_threshold", "space"), &Box2DPhysicsServer2D::space_get_restitution_threshold);
	ClassDB::bind_method(D_METHOD("space_set_hit_event_threshold", "space", "value"), &Box2DPhysicsServer2D::space_set_hit_event_threshold);
	ClassDB::bind_method(D_METHOD("space_get_hit_event_threshold", "space"), &Box2DPhysicsServer2D::space_get_hit_event_threshold);
	ClassDB::bind_method(D_METHOD("space_set_maximum_linear_speed", "space", "value"), &Box2DPhysicsServer2D::space_set_maximum_linear_speed);
	ClassDB::bind_method(D_METHOD("space_get_maximum_linear_speed", "space"), &Box2DPhysicsServer2D::space_get_maximum_linear_speed);
	ClassDB::bind_method(D_METHOD("space_get_profile", "space"), &Box2DPhysicsServer2D::space_get_profile);
	ClassDB::bind_method(D_METHOD("space_get_counters", "space"), &Box2DPhysicsServer2D::space_get_counters);
	ClassDB::bind_method(D_METHOD("space_set_debug_contacts", "space", "max_contacts"), &Box2DPhysicsServer2D::_space_set_debug_contacts);
	ClassDB::bind_method(D_METHOD("space_get_debug_contacts", "space"), &Box2DPhysicsServer2D::space_get_debug_contacts);
	ClassDB::bind_method(D_METHOD("body_collide_shape_contacts", "body", "body_shape", "shape", "transform", "motion", "max_results"), &Box2DPhysicsServer2D::body_collide_shape_contacts);
	ClassDB::bind_method(D_METHOD("space_explode", "space", "position", "radius", "falloff", "impulse_density", "collision_mask"), &Box2DPhysicsServer2D::space_explode);
	ClassDB::bind_method(D_METHOD("space_get_body_move_events", "space"), &Box2DPhysicsServer2D::space_get_body_move_events);
	ClassDB::bind_method(D_METHOD("space_get_body_motion_events", "space"), &Box2DPhysicsServer2D::space_get_body_motion_events);
	ClassDB::bind_method(D_METHOD("body_set_user_data", "body", "data"), &Box2DPhysicsServer2D::body_set_user_data);
	ClassDB::bind_method(D_METHOD("body_get_user_data", "body"), &Box2DPhysicsServer2D::body_get_user_data);
}

Box2DPhysicsServer2D::Box2DPhysicsServer2D() {
	Engine *engine = Engine::get_singleton();

	if (engine->has_singleton(PHYSICS_SERVER_NAME)) {
		engine->unregister_singleton(PHYSICS_SERVER_NAME);
	}

	engine->register_singleton(PHYSICS_SERVER_NAME, this);
}

Box2DPhysicsServer2D::~Box2DPhysicsServer2D() {
	Engine::get_singleton()->unregister_singleton(PHYSICS_SERVER_NAME);
}

Box2DPhysicsServer2D *Box2DPhysicsServer2D::get_singleton() {
	static auto *instance = dynamic_cast<Box2DPhysicsServer2D *>(PhysicsServer2D::get_singleton());
	return instance;
}

// Shape API
RID Box2DPhysicsServer2D::_world_boundary_shape_create() {
	Box2DWorldBoundaryShape2D *shape = memnew(Box2DWorldBoundaryShape2D);
	RID rid = shape_owner.make_rid(shape);
	shape->set_rid(rid);
	return rid;
}

RID Box2DPhysicsServer2D::_separation_ray_shape_create() {
	Box2DSeparationRayShape2D *shape = memnew(Box2DSeparationRayShape2D);
	RID rid = shape_owner.make_rid(shape);
	shape->set_rid(rid);
	return rid;
}

RID Box2DPhysicsServer2D::_segment_shape_create() {
	Box2DSegmentShape2D *shape = memnew(Box2DSegmentShape2D);
	RID rid = shape_owner.make_rid(shape);
	shape->set_rid(rid);
	return rid;
}

RID Box2DPhysicsServer2D::_circle_shape_create() {
	Box2DCircleShape2D *shape = memnew(Box2DCircleShape2D);
	RID rid = shape_owner.make_rid(shape);
	shape->set_rid(rid);
	return rid;
}

RID Box2DPhysicsServer2D::_rectangle_shape_create() {
	Box2DRectangleShape2D *shape = memnew(Box2DRectangleShape2D);
	RID rid = shape_owner.make_rid(shape);
	shape->set_rid(rid);
	return rid;
}

RID Box2DPhysicsServer2D::_capsule_shape_create() {
	Box2DCapsuleShape2D *shape = memnew(Box2DCapsuleShape2D);
	RID rid = shape_owner.make_rid(shape);
	shape->set_rid(rid);
	return rid;
}

RID Box2DPhysicsServer2D::_convex_polygon_shape_create() {
	Box2DConvexPolygonShape2D *shape = memnew(Box2DConvexPolygonShape2D);
	RID rid = shape_owner.make_rid(shape);
	shape->set_rid(rid);
	return rid;
}

RID Box2DPhysicsServer2D::_concave_polygon_shape_create() {
	Box2DConcavePolygonShape2D *shape = memnew(Box2DConcavePolygonShape2D);
	RID rid = shape_owner.make_rid(shape);
	shape->set_rid(rid);
	return rid;
}

void Box2DPhysicsServer2D::_shape_set_data(const RID &p_shape, const Variant &p_data) {
	Box2DShape2D *shape = shape_owner.get_or_null(p_shape);
	ERR_FAIL_NULL(shape);
	shape->set_data(p_data);
}

void Box2DPhysicsServer2D::_shape_set_custom_solver_bias(const RID &p_shape, float p_bias) {
	Box2DShape2D *shape = shape_owner.get_or_null(p_shape);
	ERR_FAIL_NULL(shape);
	ERR_FAIL_COND(!std::isfinite(p_bias) || p_bias < 0.0f || p_bias > 1.0f);
	shape->set_custom_solver_bias(p_bias);
}

PhysicsServer2D::ShapeType Box2DPhysicsServer2D::_shape_get_type(const RID &p_shape) const {
	Box2DShape2D *shape = shape_owner.get_or_null(p_shape);
	ERR_FAIL_NULL_V(shape, PhysicsServer2D::ShapeType::SHAPE_CUSTOM);
	return shape->get_type();
}

Variant Box2DPhysicsServer2D::_shape_get_data(const RID &p_shape) const {
	Box2DShape2D *shape = shape_owner.get_or_null(p_shape);
	ERR_FAIL_NULL_V(shape, Variant());
	return shape->get_data();
}

float Box2DPhysicsServer2D::_shape_get_custom_solver_bias(const RID &p_shape) const {
	Box2DShape2D *shape = shape_owner.get_or_null(p_shape);
	ERR_FAIL_NULL_V(shape, 0.0f);
	return (float)shape->get_custom_solver_bias();
}

bool Box2DPhysicsServer2D::_shape_collide(
		const RID &p_shape_A,
		const Transform2D &p_xform_A,
		const Vector2 &p_motion_A,
		const RID &p_shape_B,
		const Transform2D &p_xform_B,
		const Vector2 &p_motion_B,
		void *p_results,
		int32_t p_result_max,
		int32_t *p_result_count) {
	ERR_FAIL_NULL_V(p_result_count, false);
	*p_result_count = 0;
	ERR_FAIL_COND_V(p_result_max < 0 || (p_result_max > 0 && !p_results), false);
	ERR_FAIL_COND_V(!p_motion_A.is_finite() || !p_motion_B.is_finite() || !p_xform_A.is_finite() || !p_xform_B.is_finite(), false);
	const Box2DShape2D *shape_a = shape_owner.get_or_null(p_shape_A);
	const Box2DShape2D *shape_b = shape_owner.get_or_null(p_shape_B);
	ERR_FAIL_NULL_V(shape_a, false);
	ERR_FAIL_NULL_V(shape_b, false);
	const bool ray_a = shape_a->get_type() == PhysicsServer2D::SHAPE_SEPARATION_RAY;
	const bool ray_b = shape_b->get_type() == PhysicsServer2D::SHAPE_SEPARATION_RAY;
	const bool plane_a = shape_a->get_type() == PhysicsServer2D::SHAPE_WORLD_BOUNDARY;
	const bool plane_b = shape_b->get_type() == PhysicsServer2D::SHAPE_WORLD_BOUNDARY;
	if (plane_a && plane_b) {
		return false;
	}
	if ((plane_a || plane_b) && (ray_a || ray_b)) {
		// The reference solver gives boundaries precedence over separation rays.
		// Select the ray support endpoint, then apply only the finite shape motion.
		b2Plane plane;
		if (!Box2DWorldBoundaryShape2D::make_plane(plane_a ? p_xform_A : p_xform_B,
					(plane_a ? shape_a : shape_b)->get_data(), plane)) {
			return false;
		}
		const auto *ray = ray_a ? shape_a : shape_b;
		const Transform2D &xf = ray_a ? p_xform_A : p_xform_B;
		const Dictionary parameters = ray->get_data();
		ERR_FAIL_COND_V(!parameters.has("length"), false);
		const float length = parameters["length"];
		ERR_FAIL_COND_V(!std::isfinite(length) || length < 0, false);
		if (Math::is_zero_approx(xf.determinant())) {
			return false;
		}
		const Vector2 direction = xf.affine_inverse().basis_xform(Vector2(-plane.normal.x, -plane.normal.y));
		const b2Vec2 point = to_box2d(xf.xform(Vector2(0, direction.y > 0 ? length : 0)));
		box2d_shape_pair::Contacts contacts;
		if (!box2d_shape_pair::half_space_contacts(plane, { &point, 1 }, to_box2d(ray_a ? p_motion_A : p_motion_B), contacts)) {
			return false;
		}
		if (p_result_max > 0) {
			if (plane_b) {
				box2d_shape_pair::reverse_contacts(contacts);
			}
			auto *results = static_cast<Vector2 *>(p_results);
			results[0] = to_godot(contacts.points[0]);
			results[1] = to_godot(contacts.points[1]);
			*p_result_count = 1;
		}
		return true;
	}
	if (ray_a || ray_b) {
		if (ray_a && ray_b) {
			return false;
		}
		Vector2 ray_point, other_point;
		const bool hit = ray_a
				? query_separation_ray(shape_a, p_xform_A, p_motion_A, shape_b, p_xform_B, ray_point, other_point)
				: query_separation_ray(shape_b, p_xform_B, p_motion_B, shape_a, p_xform_A, ray_point, other_point);
		if (hit && p_result_max > 0) {
			auto *results = static_cast<Vector2 *>(p_results);
			results[0] = ray_a ? ray_point : other_point;
			results[1] = ray_a ? other_point : ray_point;
			*p_result_count = 1;
		}
		return hit;
	}
	LocalVector<Box2DShapePrimitive> primitives_a, primitives_b;
	LocalVector<b2Vec2> hull_a, hull_b;
	const bool convex_a = shape_a->get_type() == PhysicsServer2D::SHAPE_CONVEX_POLYGON;
	const bool convex_b = shape_b->get_type() == PhysicsServer2D::SHAPE_CONVEX_POLYGON;
	const bool valid_a = convex_a ? Box2DConvexPolygonShape2D::make_hull(p_xform_A, shape_a->get_data(), hull_a) : query_primitives(shape_a, p_xform_A, primitives_a);
	const bool valid_b = convex_b ? Box2DConvexPolygonShape2D::make_hull(p_xform_B, shape_b->get_data(), hull_b) : query_primitives(shape_b, p_xform_B, primitives_b);
	if (!valid_a || !valid_b) {
		return false;
	}
	auto *results = static_cast<Vector2 *>(p_results);
	bool collided = false;
	for (int ai = 0; ai < (convex_a ? 1 : int(primitives_a.size())); ++ai) {
		const b2ShapeProxy native_a = (convex_a || plane_a) ? b2ShapeProxy{} : primitives_a[ai].get_proxy();
		const box2d_shape_pair::ProxyView a = convex_a ? box2d_shape_pair::ProxyView(hull_a.ptr(), hull_a.size()) : box2d_shape_pair::ProxyView(native_a);
		for (int bi = 0; bi < (convex_b ? 1 : int(primitives_b.size())); ++bi) {
			const b2ShapeProxy native_b = (convex_b || plane_b) ? b2ShapeProxy{} : primitives_b[bi].get_proxy();
			const box2d_shape_pair::ProxyView b = convex_b ? box2d_shape_pair::ProxyView(hull_b.ptr(), hull_b.size()) : box2d_shape_pair::ProxyView(native_b);
			box2d_shape_pair::Contacts contacts;
			bool hit;
			if (plane_a) {
				hit = box2d_shape_pair::half_space_contacts(primitives_a[ai].half_space, b, to_box2d(p_motion_B), contacts);
			} else if (plane_b) {
				hit = box2d_shape_pair::half_space_contacts(primitives_b[bi].half_space, a, to_box2d(p_motion_A), contacts);
				box2d_shape_pair::reverse_contacts(contacts);
			} else {
				hit = box2d_shape_pair::collide(a, to_box2d(p_motion_A), b, to_box2d(p_motion_B), contacts);
			}
			if (!hit) {
				continue;
			}
			collided = true;
			if (p_result_max == 0) {
				return true;
			}
			for (int i = 0; i < contacts.count; ++i) {
				const Vector2 point_a = to_godot(contacts.points[2 * i]);
				const Vector2 point_b = to_godot(contacts.points[2 * i + 1]);
				int slot = *p_result_count;
				if (slot == p_result_max) {
					float shallowest = point_a.distance_squared_to(point_b);
					slot = -1;
					for (int j = 0; j < p_result_max; ++j) {
						float depth = results[2 * j].distance_squared_to(results[2 * j + 1]);
						if (depth < shallowest) {
							shallowest = depth;
							slot = j;
						}
					}
					if (slot < 0) {
						continue;
					}
				} else {
					++*p_result_count;
				}
				results[2 * slot] = point_a;
				results[2 * slot + 1] = point_b;
			}
		}
	}
	return collided;
}

// Space API
RID Box2DPhysicsServer2D::_space_create() {
	Box2DSpace2D *space = memnew(Box2DSpace2D);
	RID rid = space_owner.make_rid(space);
	space->set_rid(rid);

	RID default_area_rid = _area_create();
	Box2DArea2D *default_area = area_owner.get_or_null(default_area_rid);
	ERR_FAIL_NULL_V(default_area, RID());
	space->set_default_area(default_area);
	default_area->set_space(space);

	return rid;
}

void Box2DPhysicsServer2D::_space_set_active(const RID &p_space, bool p_active) {
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);

	if (p_active) {
		active_spaces.insert(space);
	} else {
		active_spaces.erase(space);
	}
}

bool Box2DPhysicsServer2D::_space_is_active(const RID &p_space) const {
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, false);
	return active_spaces.has(space);
}

void Box2DPhysicsServer2D::_space_set_param(const RID &p_space, PhysicsServer2D::SpaceParameter p_param, float p_value) {
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	if (p_param == PhysicsServer2D::SPACE_PARAM_BODY_LINEAR_VELOCITY_SLEEP_THRESHOLD || p_param == PhysicsServer2D::SPACE_PARAM_BODY_ANGULAR_VELOCITY_SLEEP_THRESHOLD) {
		const Vector2 current = space_get_sleep_thresholds(p_space);
		ERR_FAIL_COND(current.x < 0);
		ERR_FAIL_COND(!space_set_sleep_thresholds(p_space, p_param == PhysicsServer2D::SPACE_PARAM_BODY_LINEAR_VELOCITY_SLEEP_THRESHOLD ? p_value : current.x, p_param == PhysicsServer2D::SPACE_PARAM_BODY_ANGULAR_VELOCITY_SLEEP_THRESHOLD ? p_value : current.y));
		return;
	}
	if (p_param == PhysicsServer2D::SPACE_PARAM_CONTACT_MAX_ALLOWED_PENETRATION) {
		ERR_FAIL_COND(!space_set_allowed_penetration(p_space, p_value));
		return;
	}
	if (p_param == PhysicsServer2D::SPACE_PARAM_BODY_TIME_TO_SLEEP) {
		ERR_FAIL_COND(!space_set_time_to_sleep(p_space, p_value));
		return;
	}
	if (p_param == PhysicsServer2D::SPACE_PARAM_SOLVER_ITERATIONS) {
		const int32_t iterations = (int32_t)p_value;
		ERR_FAIL_COND(!std::isfinite(p_value) || iterations < 1 || iterations > 64 || (float)iterations != p_value);
		space->set_substeps(iterations);
		return;
	}
	if (p_param == PhysicsServer2D::SPACE_PARAM_CONTACT_RECYCLE_RADIUS ||
			p_param == PhysicsServer2D::SPACE_PARAM_CONTACT_MAX_SEPARATION ||
			p_param == PhysicsServer2D::SPACE_PARAM_CONTACT_DEFAULT_BIAS ||
			p_param == PhysicsServer2D::SPACE_PARAM_CONSTRAINT_DEFAULT_BIAS) {
		ERR_FAIL_COND(!space->set_standard_param(p_param, p_value));
		return;
	}
	WARN_PRINT_ONCE("Box2D: Godot space parameters are not supported. Any values set will be ignored.");
}

float Box2DPhysicsServer2D::_space_get_param(const RID &p_space, PhysicsServer2D::SpaceParameter p_param) const {
	if (p_param == PhysicsServer2D::SPACE_PARAM_BODY_LINEAR_VELOCITY_SLEEP_THRESHOLD) { return space_get_sleep_thresholds(p_space).x; }
	if (p_param == PhysicsServer2D::SPACE_PARAM_BODY_ANGULAR_VELOCITY_SLEEP_THRESHOLD) { return space_get_sleep_thresholds(p_space).y; }
	if (p_param == PhysicsServer2D::SPACE_PARAM_CONTACT_MAX_ALLOWED_PENETRATION) { return space_get_allowed_penetration(p_space); }
	if (p_param == PhysicsServer2D::SPACE_PARAM_BODY_TIME_TO_SLEEP) {
		return space_get_time_to_sleep(p_space);
	}
	if (p_param == PhysicsServer2D::SPACE_PARAM_SOLVER_ITERATIONS) {
		Box2DSpace2D *space = space_owner.get_or_null(p_space);
		ERR_FAIL_NULL_V(space, 0.0);
		return space->get_substeps();
	}
	if (p_param == PhysicsServer2D::SPACE_PARAM_CONTACT_RECYCLE_RADIUS ||
			p_param == PhysicsServer2D::SPACE_PARAM_CONTACT_MAX_SEPARATION ||
			p_param == PhysicsServer2D::SPACE_PARAM_CONTACT_DEFAULT_BIAS ||
			p_param == PhysicsServer2D::SPACE_PARAM_CONSTRAINT_DEFAULT_BIAS) {
		Box2DSpace2D *space = space_owner.get_or_null(p_space);
		ERR_FAIL_NULL_V(space, 0.0);
		return space->get_standard_param(p_param);
	}
	WARN_PRINT_ONCE("Box2D: Godot space parameters are not supported.");
	return 0.0;
}

PhysicsDirectSpaceState2D *Box2DPhysicsServer2D::_space_get_direct_state(const RID &p_space) {
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, {});
	return space->get_direct_state();
}

void Box2DPhysicsServer2D::_space_set_debug_contacts(const RID &p_space, int32_t p_max_contacts) {
	ERR_FAIL_COND(p_max_contacts < 0 || p_max_contacts > 65536);
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	return space->set_max_debug_contacts(p_max_contacts);
}

PackedVector2Array Box2DPhysicsServer2D::space_get_debug_contacts(const RID &p_space) const {
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, PackedVector2Array());
	PackedVector2Array result = space->get_debug_contacts();
	result.resize(space->get_debug_contact_count());
	return result;
}

PackedVector2Array Box2DPhysicsServer2D::_space_get_contacts(const RID &p_space) const {
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, PackedVector2Array());
	return space->get_debug_contacts();
}

int32_t Box2DPhysicsServer2D::_space_get_contact_count(const RID &p_space) const {
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, 0);
	return space->get_debug_contact_count();
}

Array Box2DPhysicsServer2D::space_get_body_move_events(const RID &p_space) const {
	TracyZoneScoped("Box2DPhysicsServer2D::space_get_body_move_events");
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, {});
	ERR_FAIL_COND_V(space->is_locked(), {});

	b2BodyEvents body_events = b2World_GetBodyEvents(space->get_world_id());

	Array results;
	results.resize(body_events.moveCount * 2);
	int index = 0;

	for (int i = 0; i < body_events.moveCount; ++i) {
		const b2BodyMoveEvent *event = body_events.moveEvents + i;
		if (!b2Body_IsValid(event->bodyId)) {
			continue;
		}
		Box2DCollisionObject2D *object = static_cast<Box2DCollisionObject2D *>(b2Body_GetUserData(event->bodyId));
		if (!object) {
			continue;
		}
		Box2DBody2D *body = object->as_body();
		if (!body) {
			continue;
		}
		results[index++] = body->get_user_data();
		results[index++] = body->get_transform();
	}
	results.resize(index);

	return results;
}

Array Box2DPhysicsServer2D::space_get_body_motion_events(const RID &p_space) const {
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, {});
	ERR_FAIL_COND_V(space->is_locked(), {});
	Array results;
	for (const auto &event : space->get_body_motion_events()) {
		const Box2DBody2D *body = body_owner.get_or_null(event.body);
		if (!body || body->get_space() != space) {
			continue;
		}
		Dictionary result;
		result["body"] = event.body;
		result["transform"] = event.transform;
		result["fell_asleep"] = event.fell_asleep;
		results.push_back(result);
	}
	return results;
}

// Area API
RID Box2DPhysicsServer2D::_area_create() {
	Box2DArea2D *area = memnew(Box2DArea2D);
	RID rid = area_owner.make_rid(area);
	area->set_rid(rid);
	return rid;
}

void Box2DPhysicsServer2D::_area_set_space(const RID &p_area, const RID &p_space) {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL(area);

	Box2DSpace2D *space = nullptr;
	if (p_space.is_valid()) {
		space = space_owner.get_or_null(p_space);
		ERR_FAIL_NULL(space);
	}

	area->set_space(space);
}

RID Box2DPhysicsServer2D::_area_get_space(const RID &p_area) const {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL_V(area, RID());

	Box2DSpace2D *space = area->get_space();
	if (!space) {
		return RID();
	}

	return space->get_rid();
}

void Box2DPhysicsServer2D::_area_add_shape(const RID &p_area, const RID &p_shape, const Transform2D &p_transform, bool p_disabled) {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL(area);

	Box2DShape2D *shape = shape_owner.get_or_null(p_shape);
	ERR_FAIL_NULL(shape);

	area->add_shape(shape, p_transform, p_disabled);
}

void Box2DPhysicsServer2D::_area_set_shape(const RID &p_area, int32_t p_shape_idx, const RID &p_shape) {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL(area);

	Box2DShape2D *shape = shape_owner.get_or_null(p_shape);
	ERR_FAIL_NULL(shape);

	area->set_shape(p_shape_idx, shape);
}

void Box2DPhysicsServer2D::_area_set_shape_transform(const RID &p_area, int32_t p_shape_idx, const Transform2D &p_transform) {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL(area);
	area->set_shape_transform(p_shape_idx, p_transform);
}

void Box2DPhysicsServer2D::_area_set_shape_disabled(const RID &p_area, int32_t p_shape_idx, bool p_disabled) {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL(area);
	area->set_shape_disabled(p_shape_idx, p_disabled);
}

int32_t Box2DPhysicsServer2D::_area_get_shape_count(const RID &p_area) const {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL_V(area, 0);
	return area->get_shape_count();
}

RID Box2DPhysicsServer2D::_area_get_shape(const RID &p_area, int32_t p_shape_idx) const {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL_V(area, RID());
	return area->get_shape_rid(p_shape_idx);
}

Transform2D Box2DPhysicsServer2D::_area_get_shape_transform(const RID &p_area, int32_t p_shape_idx) const {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL_V(area, Transform2D());
	return area->get_shape_transform(p_shape_idx);
}

void Box2DPhysicsServer2D::_area_remove_shape(const RID &p_area, int32_t p_shape_idx) {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL(area);
	area->remove_shape(p_shape_idx);
}

void Box2DPhysicsServer2D::_area_clear_shapes(const RID &p_area) {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL(area);
	area->clear_shapes();
}

void Box2DPhysicsServer2D::_area_attach_object_instance_id(const RID &p_area, uint64_t p_id) {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL(area);
	area->set_instance_id(ObjectID(p_id));
}

uint64_t Box2DPhysicsServer2D::_area_get_object_instance_id(const RID &p_area) const {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL_V(area, ObjectID());
	return area->get_canvas_instance_id();
}

void Box2DPhysicsServer2D::_area_attach_canvas_instance_id(const RID &p_area, uint64_t p_id) {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL(area);
	area->set_canvas_instance_id(ObjectID(p_id));
}

uint64_t Box2DPhysicsServer2D::_area_get_canvas_instance_id(const RID &p_area) const {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL_V(area, ObjectID());
	return area->get_canvas_instance_id();
}

void Box2DPhysicsServer2D::_area_set_param(
		const RID &p_area,
		AreaParameter p_param,
		const Variant &p_value) {
	RID area_rid = p_area;

	if (space_owner.owns(area_rid)) {
		Box2DSpace2D *space = space_owner.get_or_null(area_rid);
		area_rid = space->get_default_area()->get_rid();
	}

	Box2DArea2D *area = area_owner.get_or_null(area_rid);
	ERR_FAIL_NULL(area);

	switch (p_param) {
		case AreaParameter::AREA_PARAM_GRAVITY_OVERRIDE_MODE:
			// TODO: add variant type checks
			area->set_gravity_override_mode((PhysicsServer2D::AreaSpaceOverrideMode)(int)p_value);
			break;
		case AreaParameter::AREA_PARAM_GRAVITY:
			area->set_gravity_strength(p_value);
			break;
		case AreaParameter::AREA_PARAM_GRAVITY_VECTOR:
			area->set_gravity_direction(p_value);
			break;
		case AreaParameter::AREA_PARAM_GRAVITY_IS_POINT:
			area->set_gravity_point_enabled(p_value);
			break;
		case AreaParameter::AREA_PARAM_GRAVITY_POINT_UNIT_DISTANCE:
			area->set_gravity_point_unit_distance(p_value);
			break;
		case AreaParameter::AREA_PARAM_LINEAR_DAMP_OVERRIDE_MODE:
			area->set_linear_damp_override_mode((PhysicsServer2D::AreaSpaceOverrideMode)(int)p_value);
			break;
		case AreaParameter::AREA_PARAM_LINEAR_DAMP:
			area->set_linear_damp(p_value);
			break;
		case AreaParameter::AREA_PARAM_ANGULAR_DAMP_OVERRIDE_MODE:
			area->set_angular_damp_override_mode((PhysicsServer2D::AreaSpaceOverrideMode)(int)p_value);
			break;
		case AreaParameter::AREA_PARAM_ANGULAR_DAMP:
			area->set_angular_damp(p_value);
			break;
		case AreaParameter::AREA_PARAM_PRIORITY:
			area->set_priority(p_value);
			break;
		default:
			break;
	}
}

void Box2DPhysicsServer2D::_area_set_transform(const RID &p_area, const Transform2D &p_transform) {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL(area);
	area->set_transform(p_transform);
}

Variant Box2DPhysicsServer2D::_area_get_param(const RID &p_area, PhysicsServer2D::AreaParameter p_param) const {
	RID area_rid = p_area;

	if (space_owner.owns(area_rid)) {
		Box2DSpace2D *space = space_owner.get_or_null(area_rid);
		area_rid = space->get_default_area()->get_rid();
	}

	Box2DArea2D *area = area_owner.get_or_null(area_rid);
	ERR_FAIL_NULL_V(area, Variant());

	switch (p_param) {
		case AreaParameter::AREA_PARAM_GRAVITY_OVERRIDE_MODE:
			return area->get_gravity_override_mode();
		case AreaParameter::AREA_PARAM_GRAVITY:
			return area->get_gravity_strength();
		case AreaParameter::AREA_PARAM_GRAVITY_VECTOR:
			return area->get_gravity_direction();
		case AreaParameter::AREA_PARAM_GRAVITY_IS_POINT:
			return area->get_gravity_point_enabled();
		case AreaParameter::AREA_PARAM_GRAVITY_POINT_UNIT_DISTANCE:
			return area->get_gravity_point_unit_distance();
		case AreaParameter::AREA_PARAM_LINEAR_DAMP_OVERRIDE_MODE:
			return area->get_linear_damp_override_mode();
		case AreaParameter::AREA_PARAM_LINEAR_DAMP:
			return area->get_linear_damp();
		case AreaParameter::AREA_PARAM_ANGULAR_DAMP_OVERRIDE_MODE:
			return area->get_angular_damp_override_mode();
		case AreaParameter::AREA_PARAM_ANGULAR_DAMP:
			return area->get_angular_damp();
		case AreaParameter::AREA_PARAM_PRIORITY:
			return area->get_priority();
		default:
			ERR_FAIL_V(Variant());
	}
}

Transform2D Box2DPhysicsServer2D::_area_get_transform(const RID &p_area) const {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL_V(area, Transform2D());
	return area->get_transform();
}

void Box2DPhysicsServer2D::_area_set_collision_layer(const RID &p_area, uint32_t p_layer) {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL(area);
	area->set_collision_layer(p_layer);
}

uint32_t Box2DPhysicsServer2D::_area_get_collision_layer(const RID &p_area) const {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL_V(area, 0);
	return area->get_collision_layer();
}

void Box2DPhysicsServer2D::_area_set_collision_mask(const RID &p_area, uint32_t p_mask) {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL(area);
	area->set_collision_mask(p_mask);
}

uint32_t Box2DPhysicsServer2D::_area_get_collision_mask(const RID &p_area) const {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL_V(area, 0);
	return area->get_collision_mask();
}

void Box2DPhysicsServer2D::_area_set_monitorable(const RID &p_area, bool p_monitorable) {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL(area);
	return area->set_monitorable(p_monitorable);
}

void Box2DPhysicsServer2D::_area_set_pickable(const RID &p_area, bool p_pickable) {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL(area);
	area->set_pickable(p_pickable);
}

void Box2DPhysicsServer2D::_body_set_pickable(const RID &p_body, bool p_pickable) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_pickable(p_pickable);
}

bool Box2DPhysicsServer2D::_body_collide_shape(const RID &p_body, int32_t p_body_shape, const RID &p_shape, const Transform2D &p_shape_xform, const Vector2 &p_motion, void *p_results, int32_t p_result_max, int32_t *p_result_count) {
	ERR_FAIL_NULL_V(p_result_count, false);
	*p_result_count = 0;
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, false);
	ERR_FAIL_INDEX_V(p_body_shape, body->get_shape_count(), false);
	return _shape_collide(body->get_shape_rid(p_body_shape), body->get_transform() * body->get_shape_transform(p_body_shape), Vector2(),
			p_shape, p_shape_xform, p_motion, p_results, p_result_max, p_result_count);
}

PackedVector2Array Box2DPhysicsServer2D::body_collide_shape_contacts(const RID &p_body, int32_t p_body_shape, const RID &p_shape, const Transform2D &p_transform, const Vector2 &p_motion, int32_t p_max_results) {
	ERR_FAIL_COND_V(p_max_results < 1 || p_max_results > 4096, PackedVector2Array());
	PackedVector2Array contacts;
	contacts.resize(p_max_results * 2);
	int32_t count = 0;
	_body_collide_shape(p_body, p_body_shape, p_shape, p_transform, p_motion, contacts.ptrw(), p_max_results, &count);
	contacts.resize(count * 2);
	return contacts;
}

void Box2DPhysicsServer2D::_area_set_monitor_callback(const RID &p_area, const Callable &p_callback) {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL(area);
	area->set_body_monitor_callback(p_callback);
}

void Box2DPhysicsServer2D::_area_set_area_monitor_callback(const RID &p_area, const Callable &p_callback) {
	Box2DArea2D *area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL(area);
	area->set_area_monitor_callback(p_callback);
}

// Body API
RID Box2DPhysicsServer2D::_body_create() {
	Box2DBody2D *body = memnew(Box2DBody2D);
	RID rid = body_owner.make_rid(body);
	body->set_rid(rid);
	return rid;
}

void Box2DPhysicsServer2D::_body_set_space(const RID &p_body, const RID &p_space) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);

	Box2DSpace2D *space = nullptr;
	if (p_space.is_valid()) {
		space = space_owner.get_or_null(p_space);
		ERR_FAIL_NULL(space);
	}

	body->set_space(space);
}

RID Box2DPhysicsServer2D::_body_get_space(const RID &p_body) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, RID());

	Box2DSpace2D *space = body->get_space();
	if (!space) {
		return RID();
	}

	return space->get_rid();
}

void Box2DPhysicsServer2D::_body_set_mode(const RID &p_body, BodyMode p_mode) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);

	body->set_mode(p_mode);
}

PhysicsServer2D::BodyMode Box2DPhysicsServer2D::_body_get_mode(const RID &p_body) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, BODY_MODE_STATIC);
	return body->get_mode();
}

void Box2DPhysicsServer2D::body_set_user_data(const RID &p_body, const Variant &p_variant) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_user_data(p_variant);
}

Variant Box2DPhysicsServer2D::body_get_user_data(const RID &p_body) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, Variant());
	return body->get_user_data();
}

void Box2DPhysicsServer2D::_body_add_shape(const RID &p_body, const RID &p_shape, const Transform2D &p_transform, bool p_disabled) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);

	Box2DShape2D *shape = shape_owner.get_or_null(p_shape);
	ERR_FAIL_NULL(shape);

	body->add_shape(shape, p_transform, p_disabled);
}

void Box2DPhysicsServer2D::_body_set_shape(const RID &p_body, int32_t p_shape_idx, const RID &p_shape) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);

	Box2DShape2D *shape = shape_owner.get_or_null(p_shape);
	ERR_FAIL_NULL(shape);

	body->set_shape(p_shape_idx, shape);
}

void Box2DPhysicsServer2D::_body_set_shape_transform(const RID &p_body, int32_t p_shape_idx, const Transform2D &p_transform) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_shape_transform(p_shape_idx, p_transform);
}

int32_t Box2DPhysicsServer2D::_body_get_shape_count(const RID &p_body) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0);
	return body->get_shape_count();
}

RID Box2DPhysicsServer2D::_body_get_shape(const RID &p_body, int32_t p_shape_idx) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, RID());
	return body->get_shape_rid(p_shape_idx);
}

Transform2D Box2DPhysicsServer2D::_body_get_shape_transform(const RID &p_body, int32_t p_shape_idx) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, Transform2D());
	return body->get_shape_transform(p_shape_idx);
}

void Box2DPhysicsServer2D::_body_set_shape_disabled(const RID &p_body, int32_t p_shape_idx, bool p_disabled) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	return body->set_shape_disabled(p_shape_idx, p_disabled);
}

void Box2DPhysicsServer2D::_body_set_shape_as_one_way_collision(const RID &p_body, int32_t p_shape_idx, bool p_enable, float p_margin, const Vector2 &p_direction) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	return body->set_shape_one_way_collision(p_shape_idx, p_enable, p_margin, p_direction);
}

void Box2DPhysicsServer2D::_body_remove_shape(const RID &p_body, int32_t p_shape_idx) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->remove_shape(p_shape_idx);
}

void Box2DPhysicsServer2D::_body_clear_shapes(const RID &p_body) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->clear_shapes();
}

void Box2DPhysicsServer2D::_body_attach_object_instance_id(const RID &p_body, uint64_t p_id) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	return body->set_instance_id(ObjectID(p_id));
}

uint64_t Box2DPhysicsServer2D::_body_get_object_instance_id(const RID &p_body) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, ObjectID());
	return body->get_instance_id();
}

void Box2DPhysicsServer2D::_body_attach_canvas_instance_id(const RID &p_body, uint64_t p_id) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	return body->set_canvas_instance_id(ObjectID(p_id));
}

uint64_t Box2DPhysicsServer2D::_body_get_canvas_instance_id(const RID &p_body) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, ObjectID());
	return body->get_canvas_instance_id();
}

void Box2DPhysicsServer2D::_body_set_continuous_collision_detection_mode(const RID &p_body, PhysicsServer2D::CCDMode p_mode) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);

	body->set_ccd_mode(p_mode);
}

PhysicsServer2D::CCDMode Box2DPhysicsServer2D::_body_get_continuous_collision_detection_mode(const RID &p_body) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, CCDMode::CCD_MODE_DISABLED);
	return body->get_ccd_mode();
}

void Box2DPhysicsServer2D::_body_set_collision_layer(const RID &p_body, uint32_t p_layer) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_collision_layer(p_layer);
}

uint32_t Box2DPhysicsServer2D::_body_get_collision_layer(const RID &p_body) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0);
	return body->get_collision_layer();
}

void Box2DPhysicsServer2D::_body_set_collision_mask(const RID &p_body, uint32_t p_mask) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_collision_mask(p_mask);
}

uint32_t Box2DPhysicsServer2D::_body_get_collision_mask(const RID &p_body) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0);
	return body->get_collision_mask();
}

void Box2DPhysicsServer2D::_body_set_collision_priority(const RID &p_body, float p_priority) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_character_collision_priority(p_priority);
}

float Box2DPhysicsServer2D::_body_get_collision_priority(const RID &p_body) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0.0);
	return body->get_character_collision_priority();
}

void Box2DPhysicsServer2D::_body_set_param(const RID &p_body, PhysicsServer2D::BodyParameter p_param, const Variant &p_value) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);

	switch (p_param) {
		case BodyParameter::BODY_PARAM_BOUNCE:
			body->set_bounce(p_value);
			break;
		case BodyParameter::BODY_PARAM_FRICTION:
			body->set_friction(p_value);
			break;
		case BodyParameter::BODY_PARAM_MASS:
			body->set_mass(p_value);
			break;
		case BodyParameter::BODY_PARAM_INERTIA:
			body->set_inertia(p_value);
			break;
		case BodyParameter::BODY_PARAM_CENTER_OF_MASS:
			body->set_center_of_mass(p_value);
			break;
		case BodyParameter::BODY_PARAM_GRAVITY_SCALE:
			body->set_gravity_scale(p_value);
			break;
		case BodyParameter::BODY_PARAM_LINEAR_DAMP_MODE:
			body->set_linear_damp_mode((BodyDampMode)(int)p_value);
			break;
		case BodyParameter::BODY_PARAM_ANGULAR_DAMP_MODE:
			body->set_angular_damp_mode((BodyDampMode)(int)p_value);
			break;
		case BodyParameter::BODY_PARAM_LINEAR_DAMP:
			body->set_linear_damping(p_value);
			break;
		case BodyParameter::BODY_PARAM_ANGULAR_DAMP:
			body->set_angular_damping(p_value);
			break;
		default:
			break;
	}
}

Variant Box2DPhysicsServer2D::_body_get_param(const RID &p_body, PhysicsServer2D::BodyParameter p_param) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, Variant());

	switch (p_param) {
		case BodyParameter::BODY_PARAM_BOUNCE:
			return body->get_bounce();
		case BodyParameter::BODY_PARAM_FRICTION:
			return body->get_friction();
		case BodyParameter::BODY_PARAM_MASS:
			return body->get_mass();
		case BodyParameter::BODY_PARAM_INERTIA:
			return body->get_inertia();
		case BodyParameter::BODY_PARAM_CENTER_OF_MASS:
			return body->get_center_of_mass();
		case BodyParameter::BODY_PARAM_GRAVITY_SCALE:
			return body->get_gravity_scale();
		case BodyParameter::BODY_PARAM_LINEAR_DAMP_MODE:
			return body->get_linear_damp_mode();
		case BodyParameter::BODY_PARAM_ANGULAR_DAMP_MODE:
			return body->get_angular_damp_mode();
		case BodyParameter::BODY_PARAM_LINEAR_DAMP:
			return body->get_linear_damping();
		case BodyParameter::BODY_PARAM_ANGULAR_DAMP:
			return body->get_angular_damping();
		default:
			return Variant();
	}
}

void Box2DPhysicsServer2D::_body_reset_mass_properties(const RID &p_body) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
}

void Box2DPhysicsServer2D::_body_set_state(const RID &p_body, PhysicsServer2D::BodyState p_state, const Variant &p_value) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);

	switch (p_state) {
		case BodyState::BODY_STATE_TRANSFORM:
			body->set_transform(p_value);
			break;
		case BodyState::BODY_STATE_LINEAR_VELOCITY:
			body->set_linear_velocity(p_value);
			break;
		case BodyState::BODY_STATE_ANGULAR_VELOCITY:
			body->set_angular_velocity(p_value);
			break;
		case BodyState::BODY_STATE_SLEEPING:
			body->set_sleep_state(p_value);
			break;
		case BodyState::BODY_STATE_CAN_SLEEP:
			body->set_sleep_enabled(p_value);
			break;
		default:
			break;
	}
}

Variant Box2DPhysicsServer2D::_body_get_state(const RID &p_body, PhysicsServer2D::BodyState p_state) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, Variant());

	switch (p_state) {
		case BodyState::BODY_STATE_TRANSFORM:
			return body->get_transform();
		case BodyState::BODY_STATE_LINEAR_VELOCITY:
			return body->get_linear_velocity();
		case BodyState::BODY_STATE_ANGULAR_VELOCITY:
			return body->get_angular_velocity();
		case BodyState::BODY_STATE_SLEEPING:
			return body->is_sleeping();
		case BodyState::BODY_STATE_CAN_SLEEP:
			return body->can_sleep();
		default:
			return Variant();
	}
}

void Box2DPhysicsServer2D::_body_apply_central_impulse(const RID &p_body, const Vector2 &p_impulse) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->apply_impulse_center(p_impulse);
}

void Box2DPhysicsServer2D::_body_apply_torque_impulse(const RID &p_body, float p_impulse) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->apply_torque_impulse(p_impulse);
}

void Box2DPhysicsServer2D::_body_apply_impulse(const RID &p_body, const Vector2 &p_impulse, const Vector2 &p_position) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->apply_impulse(p_impulse, p_position);
}

void Box2DPhysicsServer2D::_body_apply_central_force(const RID &p_body, const Vector2 &p_force) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->apply_central_force(p_force);
}

void Box2DPhysicsServer2D::_body_apply_force(const RID &p_body, const Vector2 &p_force, const Vector2 &p_position) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->apply_force(p_force, p_position);
}

void Box2DPhysicsServer2D::_body_apply_torque(const RID &p_body, float p_torque) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->apply_torque(p_torque);
}

void Box2DPhysicsServer2D::_body_add_constant_central_force(const RID &p_body, const Vector2 &p_force) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->add_constant_central_force(p_force);
}

void Box2DPhysicsServer2D::_body_add_constant_force(const RID &p_body, const Vector2 &p_force, const Vector2 &p_position) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->add_constant_force(p_force, p_position);
}

void Box2DPhysicsServer2D::_body_add_constant_torque(const RID &p_body, float p_torque) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->add_constant_torque(p_torque);
}

void Box2DPhysicsServer2D::_body_set_constant_force(const RID &p_body, const Vector2 &p_force) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_constant_force(p_force);
}

Vector2 Box2DPhysicsServer2D::_body_get_constant_force(const RID &p_body) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, Vector2());
	return body->get_constant_force();
}

void Box2DPhysicsServer2D::_body_set_constant_torque(const RID &p_body, float p_torque) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_constant_torque(p_torque);
}

float Box2DPhysicsServer2D::_body_get_constant_torque(const RID &p_body) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0.0);
	return body->get_constant_torque();
}

void Box2DPhysicsServer2D::_body_set_axis_velocity(const RID &p_body, const Vector2 &p_axis_velocity) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	Vector2 axis = p_axis_velocity.normalized();
	Vector2 linear_velocity = body->get_linear_velocity();
	linear_velocity -= axis * axis.dot(linear_velocity);
	linear_velocity += p_axis_velocity;
	body->set_linear_velocity(linear_velocity);
}

void Box2DPhysicsServer2D::_body_add_collision_exception(const RID &p_body, const RID &p_excepted_body) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->add_collision_exception(p_excepted_body);
}

void Box2DPhysicsServer2D::_body_remove_collision_exception(const RID &p_body, const RID &p_excepted_body) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->remove_collision_exception(p_excepted_body);
}

TypedArray<RID> Box2DPhysicsServer2D::_body_get_collision_exceptions(const RID &p_body) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, {});
	return body->get_collision_exceptions();
}

void Box2DPhysicsServer2D::_body_set_max_contacts_reported(const RID &p_body, int32_t p_amount) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_max_contacts_reported(p_amount);
}

int32_t Box2DPhysicsServer2D::_body_get_max_contacts_reported(const RID &p_body) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0);
	return body->get_max_contacts_reported();
}

void Box2DPhysicsServer2D::_body_set_contacts_reported_depth_threshold(const RID &p_body, float p_threshold) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_contact_depth_threshold(p_threshold);
}

float Box2DPhysicsServer2D::_body_get_contacts_reported_depth_threshold(const RID &p_body) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0.0);
	return body->get_contact_depth_threshold();
}

void Box2DPhysicsServer2D::_body_set_omit_force_integration(const RID &p_body, bool p_enable) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_omit_force_integration(p_enable);
}

bool Box2DPhysicsServer2D::_body_is_omitting_force_integration(const RID &p_body) const {
	const Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, false);
	return body->is_omitting_force_integration();
}

void Box2DPhysicsServer2D::_body_set_state_sync_callback(const RID &p_body, const Callable &p_callable) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	return body->set_state_sync_callback(p_callable);
}

void Box2DPhysicsServer2D::_body_set_force_integration_callback(const RID &p_body, const Callable &p_callable, const Variant &p_userdata) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	return body->set_force_integration_callback(p_callable, p_userdata);
}

PhysicsDirectBodyState2D *Box2DPhysicsServer2D::_body_get_direct_state(const RID &p_body) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, nullptr);
	return body->get_direct_state();
}

static thread_local LocalVector<CharacterCollideResult> character_collide_results;

bool Box2DPhysicsServer2D::_body_test_motion(
		const RID &p_body,
		const Transform2D &p_from,
		const Vector2 &p_motion,
		float p_margin,
		bool p_collide_separation_ray,
		bool p_recovery_as_collision,
		PhysicsServer2DExtensionMotionResult *p_result) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, false);

	Transform2D transform = p_from;

	Vector2 recovery = Vector2();

	//1.0f * to_godot(BOX2D_LINEAR_SLOP)
	p_margin = Math::max(p_margin, 0.0001f);

	// 1) Recover from overlaps
	const int iterations = 8;
	const float recover_ratio = 0.5f;
	const float min_contact_depth = to_godot(BOX2D_LINEAR_SLOP);

	bool recovered = false;

	for (int i = 0; i < iterations; i++) {
		int count = body->character_collide(transform, p_margin, character_collide_results, p_motion);

		if (count == 0) {
			break;
		}

		bool any_collided = false;

		for (CharacterCollideResult &collision : character_collide_results) {
			if (collision.depth < min_contact_depth) {
				continue;
			}

			Box2DShapeInstance *shape = collision.other_shape;
			// Separation rays do not participate in one-way filtering in the baseline.
			if (!collision.shape->is_separation_ray() && shape->should_filter_one_way_collision(p_motion, collision.normal, collision.depth)) {
				continue;
			}

			any_collided = true;
			recovered = true;

			float recover_amount = collision.depth * recover_ratio;
			Vector2 recover_step = collision.normal * recover_amount;
			recovery += recover_step;
			transform.set_origin(transform.get_origin() + recover_step);
		}

		if (!any_collided) {
			break;
		}
	}

	// 2) Shape cast
	CharacterCastResult cast_result = body->character_cast(transform, p_margin, p_motion, p_collide_separation_ray);

	if (!p_result) {
		return cast_result.hit || (recovered && p_recovery_as_collision);
	}

	// 3) Get rest info
	// Change from Godot Physics: use the collision information from the shape cast if it exists.
	if (cast_result.hit) {
		// Ray contacts are analytic and already include the requested margin.
		// Native convex casts need a solver-slop backoff; ray casts do not.
		float safe_fraction = cast_result.shape->is_separation_ray() ? cast_result.unsafe_fraction : box2d_compute_safe_fraction(cast_result.unsafe_fraction, p_motion.length());
		Box2DCollisionObject2D *object = cast_result.other_shape->get_collision_object();

		p_result->travel = (p_motion * safe_fraction) + recovery;
		p_result->remainder = p_motion * (1 - safe_fraction);

		p_result->collision_depth = 0.0f;
		p_result->collision_point = cast_result.point;
		p_result->collision_normal = cast_result.normal;

		p_result->collision_safe_fraction = safe_fraction;
		p_result->collision_unsafe_fraction = cast_result.unsafe_fraction;
		p_result->collision_local_shape = cast_result.shape->get_index();

		p_result->collider_id = object->get_instance_id();
		p_result->collider = object->get_rid();
		p_result->collider_shape = cast_result.other_shape->get_index();

		Box2DBody2D *body = object->as_body();
		if (body) {
			p_result->collider_velocity = body->get_velocity_at_point(cast_result.point);
		} else {
			p_result->collider_velocity = Vector2();
		}

		return true;
	} else {
		int deepest_index = -1;

		if (recovered && p_recovery_as_collision) {
			transform.set_origin(transform.get_origin() + p_motion);
			int count = body->character_collide(transform, p_margin, character_collide_results, p_motion);

			for (int i = 0; i < character_collide_results.size(); i++) {
				CharacterCollideResult &collision = character_collide_results[i];
				if (!collision.shape->is_separation_ray() && collision.other_shape->should_filter_one_way_collision(p_motion, collision.normal, collision.depth)) {
					continue;
				}
				if (deepest_index == -1) {
					deepest_index = i;
					continue;
				}
				if (character_collide_results[i].depth > character_collide_results[deepest_index].depth) {
					deepest_index = i;
				}
			}
		}

		if (deepest_index < 0) {
			p_result->travel = p_motion + recovery;
			p_result->remainder = Vector2();
			p_result->collision_safe_fraction = 1.0f;
			p_result->collision_unsafe_fraction = 1.0f;
			p_result->collision_depth = 0.0f;
			return false;
		}

		CharacterCollideResult &rest_collision = character_collide_results[deepest_index];

		p_result->travel = p_motion + recovery;
		p_result->remainder = Vector2();

		p_result->collision_point = rest_collision.point;
		p_result->collision_normal = rest_collision.normal;
		p_result->collision_depth = rest_collision.depth;

		p_result->collision_safe_fraction = 1.0f;
		p_result->collision_unsafe_fraction = 1.0f;
		p_result->collision_local_shape = rest_collision.shape->get_index();

		Box2DCollisionObject2D *object = rest_collision.other_shape->get_collision_object();
		p_result->collider_id = object->get_instance_id();
		p_result->collider = object->get_rid();
		p_result->collider_shape = rest_collision.other_shape->get_index();

		Box2DBody2D *body = object->as_body();
		if (body) {
			p_result->collider_velocity = body->get_velocity_at_point(rest_collision.point);
		} else {
			p_result->collider_velocity = Vector2();
		}

		return true;
	}

	return false;
}

// Joint API
RID Box2DPhysicsServer2D::_joint_create() {
	Box2DJoint2D *joint = memnew(Box2DJoint2D);
	RID joint_rid = joint_owner.make_rid(joint);
	joint->set_rid(joint_rid);
	return joint_rid;
}

void Box2DPhysicsServer2D::_joint_clear(const RID &p_joint) {
	Box2DJoint2D *joint = joint_owner.get_or_null(p_joint);
	ERR_FAIL_NULL(joint);

	if (joint->get_type() != JOINT_TYPE_MAX) {
		Box2DJoint2D *empty_joint = memnew(Box2DJoint2D);
		empty_joint->set_rid(joint->get_rid());

		memdelete(joint);
		joint_owner.replace(p_joint, empty_joint);
	}
}

void Box2DPhysicsServer2D::_joint_set_param(const RID &p_joint, PhysicsServer2D::JointParam p_param, float p_value) {
	Box2DJoint2D *joint = joint_owner.get_or_null(p_joint);
	ERR_FAIL_NULL(joint);

	switch (p_param) {
		case JointParam::JOINT_PARAM_BIAS:
			joint->set_bias(p_value);
			break;
		case JointParam::JOINT_PARAM_MAX_BIAS:
			joint->set_max_bias(p_value);
			break;
		case JointParam::JOINT_PARAM_MAX_FORCE:
			joint->set_max_force(p_value);
			break;
		default:
			break;
	}
}

float Box2DPhysicsServer2D::_joint_get_param(const RID &p_joint, PhysicsServer2D::JointParam p_param) const {
	Box2DJoint2D *joint = joint_owner.get_or_null(p_joint);
	ERR_FAIL_NULL_V(joint, 0.0);

	switch (p_param) {
		case JointParam::JOINT_PARAM_BIAS:
			return joint->get_bias();
		case JointParam::JOINT_PARAM_MAX_BIAS:
			return joint->get_max_bias();
		case JointParam::JOINT_PARAM_MAX_FORCE:
			return joint->get_max_force();
		default:
			ERR_FAIL_V(0.0);
	}
}

void Box2DPhysicsServer2D::_joint_disable_collisions_between_bodies(const RID &p_joint, bool p_disable) {
	Box2DJoint2D *joint = joint_owner.get_or_null(p_joint);
	ERR_FAIL_NULL(joint);
	joint->disable_collisions_between_bodies(p_disable);
}

bool Box2DPhysicsServer2D::_joint_is_disabled_collisions_between_bodies(const RID &p_joint) const {
	Box2DJoint2D *joint = joint_owner.get_or_null(p_joint);
	ERR_FAIL_NULL_V(joint, false);
	return joint->is_disabled_collisions_between_bodies();
}

void Box2DPhysicsServer2D::_joint_make_pin(const RID &p_joint, const Vector2 &p_anchor, const RID &p_body_a, const RID &p_body_b) {
	Box2DJoint2D *old_joint = joint_owner.get_or_null(p_joint);
	ERR_FAIL_NULL(old_joint);

	Box2DBody2D *body_a = body_owner.get_or_null(p_body_a);
	ERR_FAIL_NULL(body_a);

	Box2DBody2D *body_b = body_owner.get_or_null(p_body_b);
	ERR_FAIL_NULL(body_b);
	ERR_FAIL_COND(body_a == body_b);

	Box2DJoint2D *new_joint = memnew(Box2DPinJoint2D(p_anchor, body_a, body_b));
	new_joint->copy_settings_from(old_joint);
	joint_owner.replace(p_joint, new_joint);

	memdelete(old_joint);
}

void Box2DPhysicsServer2D::_joint_make_groove(const RID &p_joint, const Vector2 &p_a_groove1, const Vector2 &p_a_groove2, const Vector2 &p_b_anchor, const RID &p_body_a, const RID &p_body_b) {
	Box2DJoint2D *old_joint = joint_owner.get_or_null(p_joint);
	ERR_FAIL_NULL(old_joint);

	Box2DBody2D *body_a = body_owner.get_or_null(p_body_a);
	ERR_FAIL_NULL(body_a);

	Box2DBody2D *body_b = body_owner.get_or_null(p_body_b);
	ERR_FAIL_NULL(body_b);
	ERR_FAIL_COND(body_a == body_b);

	Box2DJoint2D *new_joint = memnew(Box2DGrooveJoint2D(p_a_groove1, p_a_groove2, p_b_anchor, body_a, body_b));
	new_joint->copy_settings_from(old_joint);
	joint_owner.replace(p_joint, new_joint);

	memdelete(old_joint);
}

void Box2DPhysicsServer2D::_joint_make_damped_spring(const RID &p_joint, const Vector2 &p_anchor_a, const Vector2 &p_anchor_b, const RID &p_body_a, const RID &p_body_b) {
	Box2DJoint2D *old_joint = joint_owner.get_or_null(p_joint);
	ERR_FAIL_NULL(old_joint);

	Box2DBody2D *body_a = body_owner.get_or_null(p_body_a);
	ERR_FAIL_NULL(body_a);

	Box2DBody2D *body_b = body_owner.get_or_null(p_body_b);
	ERR_FAIL_NULL(body_b);
	ERR_FAIL_COND(body_a == body_b);

	Box2DJoint2D *new_joint = memnew(Box2DDampedSpringJoint2D(p_anchor_a, p_anchor_b, body_a, body_b));
	new_joint->copy_settings_from(old_joint);
	joint_owner.replace(p_joint, new_joint);

	memdelete(old_joint);
}

void Box2DPhysicsServer2D::_pin_joint_set_flag(const RID &p_joint, PhysicsServer2D::PinJointFlag p_flag, bool p_enabled) {
	Box2DJoint2D *joint = joint_owner.get_or_null(p_joint);
	ERR_FAIL_NULL(joint);
	ERR_FAIL_COND(joint->get_type() != JOINT_TYPE_PIN);

	Box2DPinJoint2D *pin_joint = static_cast<Box2DPinJoint2D *>(joint);
	switch (p_flag) {
		case PinJointFlag::PIN_JOINT_FLAG_ANGULAR_LIMIT_ENABLED:
			pin_joint->set_limit_enabled(p_enabled);
			break;
		case PinJointFlag::PIN_JOINT_FLAG_MOTOR_ENABLED:
			pin_joint->set_motor_enabled(p_enabled);
			break;
		default:
			break;
	}
}

bool Box2DPhysicsServer2D::_pin_joint_get_flag(const RID &p_joint, PhysicsServer2D::PinJointFlag p_flag) const {
	Box2DJoint2D *joint = joint_owner.get_or_null(p_joint);
	ERR_FAIL_NULL_V(joint, false);
	ERR_FAIL_COND_V(joint->get_type() != JOINT_TYPE_PIN, false);

	Box2DPinJoint2D *pin_joint = static_cast<Box2DPinJoint2D *>(joint);
	switch (p_flag) {
		case PinJointFlag::PIN_JOINT_FLAG_ANGULAR_LIMIT_ENABLED:
			return pin_joint->get_limit_enabled();
		case PinJointFlag::PIN_JOINT_FLAG_MOTOR_ENABLED:
			return pin_joint->get_motor_enabled();
		default:
			ERR_FAIL_V(false);
	}
}

void Box2DPhysicsServer2D::_pin_joint_set_param(const RID &p_joint, PhysicsServer2D::PinJointParam p_param, float p_value) {
	Box2DJoint2D *joint = joint_owner.get_or_null(p_joint);
	ERR_FAIL_NULL(joint);
	ERR_FAIL_COND(joint->get_type() != JOINT_TYPE_PIN);

	Box2DPinJoint2D *pin_joint = static_cast<Box2DPinJoint2D *>(joint);

	switch (p_param) {
		case PinJointParam::PIN_JOINT_LIMIT_UPPER:
			pin_joint->set_upper_limit(p_value);
			break;
		case PinJointParam::PIN_JOINT_LIMIT_LOWER:
			pin_joint->set_lower_limit(p_value);
			break;
		case PinJointParam::PIN_JOINT_MOTOR_TARGET_VELOCITY:
			pin_joint->set_motor_speed(p_value);
			break;
		case PinJointParam::PIN_JOINT_SOFTNESS:
			break;
		default:
			break;
	}
}

float Box2DPhysicsServer2D::_pin_joint_get_param(const RID &p_joint, PhysicsServer2D::PinJointParam p_param) const {
	Box2DJoint2D *joint = joint_owner.get_or_null(p_joint);
	ERR_FAIL_NULL_V(joint, 0.0);
	ERR_FAIL_COND_V(joint->get_type() != JOINT_TYPE_PIN, 0.0);

	Box2DPinJoint2D *pin_joint = static_cast<Box2DPinJoint2D *>(joint);

	switch (p_param) {
		case PinJointParam::PIN_JOINT_LIMIT_UPPER:
			return pin_joint->get_upper_limit();
		case PinJointParam::PIN_JOINT_LIMIT_LOWER:
			return pin_joint->get_lower_limit();
		case PinJointParam::PIN_JOINT_MOTOR_TARGET_VELOCITY:
			return pin_joint->get_motor_speed();
		case PinJointParam::PIN_JOINT_SOFTNESS:
			return 0.0;
		default:
			ERR_FAIL_V(0.0);
	}
}

void Box2DPhysicsServer2D::_damped_spring_joint_set_param(const RID &p_joint, PhysicsServer2D::DampedSpringParam p_param, float p_value) {
	Box2DJoint2D *joint = joint_owner.get_or_null(p_joint);
	ERR_FAIL_NULL(joint);
	ERR_FAIL_COND(joint->get_type() != JOINT_TYPE_DAMPED_SPRING);

	Box2DDampedSpringJoint2D *spring_joint = static_cast<Box2DDampedSpringJoint2D *>(joint);

	switch (p_param) {
		case DampedSpringParam::DAMPED_SPRING_REST_LENGTH:
			spring_joint->set_rest_length(p_value);
			break;
		case DampedSpringParam::DAMPED_SPRING_STIFFNESS:
			spring_joint->set_stiffness(p_value);
			break;
		case DampedSpringParam::DAMPED_SPRING_DAMPING:
			spring_joint->set_damping_ratio(p_value);
			break;
		default:
			break;
	}
}

float Box2DPhysicsServer2D::_damped_spring_joint_get_param(const RID &p_joint, PhysicsServer2D::DampedSpringParam p_param) const {
	Box2DJoint2D *joint = joint_owner.get_or_null(p_joint);
	ERR_FAIL_NULL_V(joint, 0.0);
	ERR_FAIL_COND_V(joint->get_type() != JOINT_TYPE_DAMPED_SPRING, 0.0);

	Box2DDampedSpringJoint2D *spring_joint = static_cast<Box2DDampedSpringJoint2D *>(joint);

	switch (p_param) {
		case DampedSpringParam::DAMPED_SPRING_REST_LENGTH:
			return spring_joint->get_rest_length();
		case DampedSpringParam::DAMPED_SPRING_STIFFNESS:
			return spring_joint->get_stiffness();
		case DampedSpringParam::DAMPED_SPRING_DAMPING:
			return spring_joint->get_damping_ratio();
		default:
			ERR_FAIL_V(0.0);
	}
}

PhysicsServer2D::JointType Box2DPhysicsServer2D::_joint_get_type(const RID &p_joint) const {
	Box2DJoint2D *joint = joint_owner.get_or_null(p_joint);
	ERR_FAIL_NULL_V(joint, JointType::JOINT_TYPE_MAX);
	return joint->get_type();
}

void Box2DPhysicsServer2D::_free_rid(const RID &p_rid) {
	if (shape_owner.owns(p_rid)) {
		Box2DShape2D *shape = shape_owner.get_or_null(p_rid);
		ERR_FAIL_NULL(shape);
		shape_owner.free(p_rid);
		memdelete(shape);
	} else if (body_owner.owns(p_rid)) {
		Box2DBody2D *body = body_owner.get_or_null(p_rid);
		ERR_FAIL_NULL(body);
		body->free();
		body_owner.free(p_rid);
		bodies_to_delete.push_back(body);
		//memdelete(body);
	} else if (area_owner.owns(p_rid)) {
		Box2DArea2D *area = area_owner.get_or_null(p_rid);
		ERR_FAIL_NULL(area);
		area->free();
		area_owner.free(p_rid);
		//memdelete(area);
		areas_to_delete.push_back(area);
	} else if (space_owner.owns(p_rid)) {
		Box2DSpace2D *space = space_owner.get_or_null(p_rid);
		ERR_FAIL_NULL(space);
		Box2DArea2D *default_area = space->get_default_area();
		if (default_area) {
			_free_rid(default_area->get_rid());
		}
		active_spaces.erase(space);
		space_owner.free(p_rid);
		memdelete(space);
	} else if (joint_owner.owns(p_rid)) {
		Box2DJoint2D *joint = joint_owner.get_or_null(p_rid);
		joint_owner.free(p_rid);
		memdelete(joint);
	} else {
		ERR_FAIL_MSG("Attempted to free invalid RID.");
	}
}

void Box2DPhysicsServer2D::_set_active(bool p_active) {
	active = p_active;
}

void Box2DPhysicsServer2D::_init() {
	box2d_set_pixels_per_meter(Box2DProjectSettings::get_pixels_per_meter());
}

void Box2DPhysicsServer2D::_step(float p_step) {
	TracyZoneScoped("Step");

	if (active) {
		for (Box2DSpace2D *active_space : active_spaces) {
			active_space->step(p_step);
		}
	}

	for (Box2DArea2D *p_area : areas_to_delete) {
		memdelete(p_area);
	}
	areas_to_delete.clear();

	for (Box2DBody2D *p_body : bodies_to_delete) {
		memdelete(p_body);
	}
	bodies_to_delete.clear();

#ifdef TRACY_ENABLE
	FrameMark;
#endif
}

void Box2DPhysicsServer2D::_flush_queries() {
	TracyZoneScoped("Flush Queries");

	if (!active) {
		return;
	}

	flushing_queries = true;

	for (Box2DSpace2D *space : active_spaces) {
		space->sync_state();
	}

	flushing_queries = false;
}

void Box2DPhysicsServer2D::_finish() {
	for (Box2DArea2D *area : areas_to_delete) {
		memdelete(area);
	}
	areas_to_delete.clear();
	for (Box2DBody2D *body : bodies_to_delete) {
		memdelete(body);
	}
	bodies_to_delete.clear();
}

bool Box2DPhysicsServer2D::_is_flushing_queries() const {
	return flushing_queries;
}

int32_t Box2DPhysicsServer2D::_get_process_info(ProcessInfo p_process_info) {
	int32_t total = 0;
	for (const Box2DSpace2D *space : active_spaces) {
		const b2WorldId world = space->get_world_id();
		switch (p_process_info) {
			case PhysicsServer2D::INFO_ACTIVE_OBJECTS:
				total += b2World_GetAwakeBodyCount(world);
				break;
			case PhysicsServer2D::INFO_COLLISION_PAIRS:
				total += b2World_GetCounters(world).contactCount;
				break;
			case PhysicsServer2D::INFO_ISLAND_COUNT:
				total += b2World_GetCounters(world).islandCount;
				break;
			default:
				break;
		}
	}
	return total;
}

// Native geometry-weighted explosion. Positions and lengths use engine units.
void Box2DPhysicsServer2D::space_explode(const RID &p_space, const Vector2 &p_position, real_t p_radius, real_t p_falloff, real_t p_impulse_density, uint64_t p_collision_mask) {
	ERR_FAIL_COND(!p_position.is_finite() || !std::isfinite(p_radius) || !std::isfinite(p_falloff) || !std::isfinite(p_impulse_density));
	ERR_FAIL_COND(p_radius < 0 || p_falloff < 0);
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	b2ExplosionDef def = b2DefaultExplosionDef();
	def.position = to_box2d(p_position);
	def.radius = to_box2d(p_radius);
	def.falloff = to_box2d(p_falloff);
	def.impulsePerLength = p_impulse_density;
	def.maskBits = p_collision_mask;
	b2World_Explode(space->get_world_id(), &def);
}


void Box2DPhysicsServer2D::space_enable_sleeping(const RID &p_space, bool p_enabled) {
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	b2World_EnableSleeping(space->get_world_id(), p_enabled);
}

bool Box2DPhysicsServer2D::space_is_sleeping_enabled(const RID &p_space) const {
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, false);
	ERR_FAIL_COND_V(space->is_locked(), false);
	return b2World_IsSleepingEnabled(space->get_world_id());
}

void Box2DPhysicsServer2D::space_enable_continuous(const RID &p_space, bool p_enabled) {
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	b2World_EnableContinuous(space->get_world_id(), p_enabled);
}

bool Box2DPhysicsServer2D::space_is_continuous_enabled(const RID &p_space) const {
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, false);
	ERR_FAIL_COND_V(space->is_locked(), false);
	return b2World_IsContinuousEnabled(space->get_world_id());
}

void Box2DPhysicsServer2D::space_enable_warm_starting(const RID &p_space, bool p_enabled) {
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	b2World_EnableWarmStarting(space->get_world_id(), p_enabled);
}

bool Box2DPhysicsServer2D::space_is_warm_starting_enabled(const RID &p_space) const {
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, false);
	ERR_FAIL_COND_V(space->is_locked(), false);
	return b2World_IsWarmStartingEnabled(space->get_world_id());
}

void Box2DPhysicsServer2D::space_set_restitution_threshold(const RID &p_space, real_t p_value) {
	ERR_FAIL_COND(!std::isfinite(p_value) || p_value < 0);
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	b2World_SetRestitutionThreshold(space->get_world_id(), to_box2d(p_value));
}

real_t Box2DPhysicsServer2D::space_get_restitution_threshold(const RID &p_space) const {
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, 0);
	ERR_FAIL_COND_V(space->is_locked(), 0);
	return to_godot(b2World_GetRestitutionThreshold(space->get_world_id()));
}

void Box2DPhysicsServer2D::space_set_hit_event_threshold(const RID &p_space, real_t p_value) {
	ERR_FAIL_COND(!std::isfinite(p_value) || p_value < 0);
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	b2World_SetHitEventThreshold(space->get_world_id(), to_box2d(p_value));
}

real_t Box2DPhysicsServer2D::space_get_hit_event_threshold(const RID &p_space) const {
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, 0);
	ERR_FAIL_COND_V(space->is_locked(), 0);
	return to_godot(b2World_GetHitEventThreshold(space->get_world_id()));
}

void Box2DPhysicsServer2D::space_set_maximum_linear_speed(const RID &p_space, real_t p_value) {
	ERR_FAIL_COND(!std::isfinite(p_value) || p_value <= 0);
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	b2World_SetMaxLinearSpeed(space->get_world_id(), to_box2d(p_value));
}

real_t Box2DPhysicsServer2D::space_get_maximum_linear_speed(const RID &p_space) const {
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, 0);
	ERR_FAIL_COND_V(space->is_locked(), 0);
	return to_godot(b2World_GetMaxLinearSpeed(space->get_world_id()));
}

Dictionary Box2DPhysicsServer2D::space_get_profile(const RID &p_space) const {
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, Dictionary());
	ERR_FAIL_COND_V(space->is_locked(), Dictionary());
	const b2Profile data = b2World_GetProfile(space->get_world_id());
	Dictionary result;
	result["step"] = data.step;
	result["pairs"] = data.pairs;
	result["collide"] = data.collide;
	result["solve"] = data.solve;
	result["solverSetup"] = data.solverSetup;
	result["constraints"] = data.constraints;
	result["prepareConstraints"] = data.prepareConstraints;
	result["integrateVelocities"] = data.integrateVelocities;
	result["warmStart"] = data.warmStart;
	result["solveImpulses"] = data.solveImpulses;
	result["integratePositions"] = data.integratePositions;
	result["relaxImpulses"] = data.relaxImpulses;
	result["restitution"] = data.restitution;
	result["storeImpulses"] = data.storeImpulses;
	result["splitIslands"] = data.splitIslands;
	result["transforms"] = data.transforms;
	result["sensorHits"] = data.sensorHits;
	result["jointEvents"] = data.jointEvents;
	result["hitEvents"] = data.hitEvents;
	result["refit"] = data.refit;
	result["bullets"] = data.bullets;
	result["sleepIslands"] = data.sleepIslands;
	result["sensors"] = data.sensors;
	return result;
}

Dictionary Box2DPhysicsServer2D::space_get_counters(const RID &p_space) const {
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, Dictionary());
	ERR_FAIL_COND_V(space->is_locked(), Dictionary());
	const b2Counters data = b2World_GetCounters(space->get_world_id());
	Dictionary result;
	result["bodyCount"] = data.bodyCount;
	result["shapeCount"] = data.shapeCount;
	result["contactCount"] = data.contactCount;
	result["jointCount"] = data.jointCount;
	result["islandCount"] = data.islandCount;
	result["stackUsed"] = data.stackUsed;
	result["staticTreeHeight"] = data.staticTreeHeight;
	result["treeHeight"] = data.treeHeight;
	// Box2D reports byteCount as size_t, which Variant cannot take directly on every platform.
	result["byteCount"] = int64_t(data.byteCount);
	result["taskCount"] = data.taskCount;
	PackedInt32Array colors;
	for (int count : data.colorCounts) {
		colors.push_back(count);
	}
	result["colorCounts"] = colors;
	result["awakeBodyCount"] = b2World_GetAwakeBodyCount(space->get_world_id());
	return result;
}

void Box2DPhysicsServer2D::space_set_substeps(const RID &p_space, int32_t p_value) {
	ERR_FAIL_COND(p_value < 1 || p_value > 64);
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	space->set_substeps(p_value);
}

int32_t Box2DPhysicsServer2D::space_get_substeps(const RID &p_space) const {
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, int32_t());
	ERR_FAIL_COND_V(space->is_locked(), int32_t());
	return space->get_substeps();
}

void Box2DPhysicsServer2D::space_set_contact_tuning(const RID &p_space, const Vector3 &p_value) {
	ERR_FAIL_COND(!p_value.is_finite() || p_value.x < 0 || p_value.y < 0 || p_value.z < 0);
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	space->set_contact_tuning(p_value);
}

Vector3 Box2DPhysicsServer2D::space_get_contact_tuning(const RID &p_space) const {
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, Vector3());
	ERR_FAIL_COND_V(space->is_locked(), Vector3());
	return space->get_contact_tuning();
}

void Box2DPhysicsServer2D::space_set_joint_tuning(const RID &p_space, const Vector2 &p_value) {
	ERR_FAIL_COND(!p_value.is_finite() || p_value.x < 0 || p_value.y < 0);
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	space->set_joint_tuning(p_value);
}

Vector2 Box2DPhysicsServer2D::space_get_joint_tuning(const RID &p_space) const {
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, Vector2());
	ERR_FAIL_COND_V(space->is_locked(), Vector2());
	return space->get_joint_tuning();
}

bool Box2DPhysicsServer2D::space_is_mutable(const RID &p_space) const {
	if (OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id()) { return false; }
	const Box2DSpace2D *space = space_owner.get_or_null(p_space);
	return space && !space->is_locked();
}

uint64_t Box2DPhysicsServer2D::body_get_shape_generation(const RID &p_body, int32_t p_index) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	return body ? body->get_shape_generation(p_index) : 0;
}

bool Box2DPhysicsServer2D::body_is_shape_generation_valid(const RID &p_body, uint64_t p_generation) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	return body && body->find_shape_generation(p_generation) >= 0;
}

Variant Box2DPhysicsServer2D::body_get_shape_instance_transform(const RID &p_body, uint64_t p_generation) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	if (!body || (body->get_space() && body->get_space()->is_locked())) { return Variant(); }
	const int index = body->find_shape_generation(p_generation);
	return index >= 0 ? Variant(body->get_shape_transform(index)) : Variant();
}

bool Box2DPhysicsServer2D::body_set_shape_instance_transform(const RID &p_body, uint64_t p_generation, const Transform2D &p_transform) {
	if (!p_transform.is_finite() || p_transform.determinant() == 0) { return false; }
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	if (!body || (body->get_space() && body->get_space()->is_locked())) { return false; }
	const int index = body->find_shape_generation(p_generation);
	if (index < 0) { return false; }
	body->set_shape_transform(index, p_transform);
	return true;
}

bool Box2DPhysicsServer2D::body_set_shape_instance_disabled(const RID &p_body, uint64_t p_generation, bool p_disabled) {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	if (!body || (body->get_space() && body->get_space()->is_locked())) { return false; }
	const int index = body->find_shape_generation(p_generation);
	if (index < 0) { return false; }
	body->set_shape_disabled(index, p_disabled);
	return true;
}

bool Box2DPhysicsServer2D::body_enable_hit_events(const RID &p_body, bool p_enabled) {
	auto *body = body_owner.get_or_null(p_body);
	if (!body || (body->get_space() && body->get_space()->is_locked())) { return false; }
	body->set_hit_events_enabled(p_enabled);
	return true;
}

bool Box2DPhysicsServer2D::body_are_hit_events_enabled(const RID &p_body) const {
	const auto *body = body_owner.get_or_null(p_body);
	return body && body->get_hit_events_enabled();
}

Array Box2DPhysicsServer2D::space_get_contact_hit_events(const RID &p_space) const {
	const auto *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, Array());
	ERR_FAIL_COND_V(space->is_locked(), Array());
	Array result;
	for (const auto &event : space->get_contact_hit_events()) {
		Dictionary entry;
		entry["body_a"] = event.body_a;
		entry["body_b"] = event.body_b;
		entry["generation_a"] = event.generation_a;
		entry["generation_b"] = event.generation_b;
		entry["point"] = event.point;
		entry["normal"] = event.normal;
		entry["approach_speed"] = event.approach_speed;
		entry["material_a"] = event.material_a;
		entry["material_b"] = event.material_b;
		result.push_back(entry);
	}
	return result;
}

// RID owners, rather than native pointers or collision bits, distinguish bodies and areas.
bool Box2DPhysicsServer2D::object_set_collision_filter(const RID &p_object, uint64_t p_category, uint64_t p_mask, int32_t p_group) {
	Box2DCollisionObject2D *object = body_owner.get_or_null(p_object);
	if (!object) { object = area_owner.get_or_null(p_object); }
	if (!object || (object->get_space() && object->get_space()->is_locked())) { return false; }
	object->set_collision_filter(b2Filter{ p_category, p_mask, p_group });
	return true;
}

Dictionary Box2DPhysicsServer2D::object_get_collision_filter(const RID &p_object) const {
	Box2DCollisionObject2D *object = body_owner.get_or_null(p_object);
	if (!object) { object = area_owner.get_or_null(p_object); }
	Dictionary result;
	if (!object || (object->get_space() && object->get_space()->is_locked())) { return result; }
	const b2Filter filter = object->get_collision_filter();
	result["category"] = filter.categoryBits;
	result["mask"] = filter.maskBits;
	result["group"] = filter.groupIndex;
	return result;
}

static Dictionary box2d_query_identity(const Box2DCollisionObject2D *p_object, const Box2DShapeInstance *p_shape) {
	Dictionary result;
	result["rid"] = p_object->get_rid();
	result["collider_id"] = uint64_t(p_object->get_instance_id());
	result["shape"] = p_shape->get_index();
	result["generation"] = p_shape->get_generation();
	result["is_area"] = !p_object->is_body();
	return result;
}

Array Box2DPhysicsServer2D::space_intersect_point64(const RID &p_space, const Vector2 &p_position, uint64_t p_mask, bool p_bodies, bool p_areas, const TypedArray<RID> &p_exclude, int32_t p_max_results) const {
	Array result;
	const auto *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, result);
	ERR_FAIL_COND_V(space->is_locked() || !p_position.is_finite() || p_max_results < 0 || p_max_results > 65536, result);
	if (!p_max_results || !p_mask || (!p_bodies && !p_areas)) { return result; }
	ArrayQueryFilter filter(p_exclude, b2QueryFilter{ UINT64_MAX, p_mask, true }, p_bodies, p_areas);
	LocalVector<ShapeOverlap> hits;
	OverlapQueryCollector collector(p_max_results, filter, hits);
	const b2Vec2 point = to_box2d(p_position);
	const b2ShapeProxy proxy = b2MakeProxy(&point, 1, 0);
	b2World_OverlapShape(space->get_world_id(), b2Vec2_zero, &proxy, filter.box2d_filter, overlap_callback, &collector);
	for (const auto &hit : hits) { result.push_back(box2d_query_identity(hit.object, hit.shape)); }
	return result;
}

Dictionary Box2DPhysicsServer2D::space_intersect_ray64(const RID &p_space, const Vector2 &p_from, const Vector2 &p_to, uint64_t p_mask, bool p_bodies, bool p_areas, const TypedArray<RID> &p_exclude, bool p_hit_from_inside) const {
	Dictionary result;
	const auto *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, result);
	ERR_FAIL_COND_V(space->is_locked() || !p_from.is_finite() || !p_to.is_finite(), result);
	if (!p_mask || (!p_bodies && !p_areas)) { return result; }
	ArrayQueryFilter filter(p_exclude, b2QueryFilter{ UINT64_MAX, p_mask, true }, p_bodies, p_areas);
	if (p_hit_from_inside) {
		LocalVector<ShapeOverlap> overlaps;
		OverlapQueryCollector collector(1, filter, overlaps);
		const b2Vec2 from = to_box2d(p_from);
		const b2ShapeProxy proxy = b2MakeProxy(&from, 1, 0);
		b2World_OverlapShape(space->get_world_id(), b2Vec2_zero, &proxy, filter.box2d_filter, overlap_callback, &collector);
		if (collector.count) {
			result = box2d_query_identity(overlaps[0].object, overlaps[0].shape);
			result["position"] = p_from;
			result["normal"] = Vector2();
			result["fraction"] = 0.0;
			return result;
		}
	}
	if (p_from == p_to) { return result; }
	LocalVector<CastHit> hits;
	CastQueryCollector collector(1, filter, true, hits);
	box2d_cast_ray(space->get_world_id(), to_box2d(p_from), to_box2d(p_to - p_from), filter.box2d_filter, cast_callback, &collector);
	if (hits.is_empty()) { return result; }
	const int index = find_nearest_cast_hit(hits);
	if (index < 0) { return result; }
	const auto &hit = hits[index];
	result = box2d_query_identity(hit.object, hit.shape);
	result["position"] = hit.point;
	result["normal"] = hit.normal;
	result["fraction"] = hit.fraction;
	return result;
}

static bool box2d_valid_query_parameters(const Ref<PhysicsShapeQueryParameters2D> &p_parameters) {
	return p_parameters.is_valid() && p_parameters->get_transform().is_finite() && p_parameters->get_transform().determinant() != 0 &&
		p_parameters->get_motion().is_finite() && std::isfinite(p_parameters->get_margin()) && p_parameters->get_margin() >= 0;
}

Array Box2DPhysicsServer2D::space_intersect_shape64(const RID &p_space, const Ref<PhysicsShapeQueryParameters2D> &p_parameters, uint64_t p_mask, int32_t p_max_results) const {
	Array result;
	const auto *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, result);
	ERR_FAIL_COND_V(space->is_locked() || !box2d_valid_query_parameters(p_parameters) || p_max_results < 0 || p_max_results > 65536, result);
	const auto *shape = shape_owner.get_or_null(p_parameters->get_shape_rid());
	ERR_FAIL_NULL_V(shape, result);
	if (!p_max_results || !p_mask) { return result; }
	ArrayQueryFilter filter(p_parameters->get_exclude(), b2QueryFilter{ UINT64_MAX, p_mask, true }, p_parameters->is_collide_with_bodies_enabled(), p_parameters->is_collide_with_areas_enabled());
	OverlapQuery query(filter);
	query.world = space->get_world_id();
	query.max_results = 65536;
	query.motion = p_parameters->get_motion();
	query.margin = p_parameters->get_margin();
	LocalVector<ShapeOverlap> hits;
	shape->overlap(query, p_parameters->get_transform(), hits);
	HashSet<Box2DShapeInstance *> reported;
	for (const auto &hit : hits) {
		if (reported.has(hit.shape)) { continue; }
		reported.insert(hit.shape);
		result.push_back(box2d_query_identity(hit.object, hit.shape));
		if (result.size() == p_max_results) { break; }
	}
	return result;
}

Array Box2DPhysicsServer2D::space_cast_shape64(const RID &p_space, const Ref<PhysicsShapeQueryParameters2D> &p_parameters, uint64_t p_mask, int32_t p_max_results) const {
	Array result;
	const auto *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, result);
	ERR_FAIL_COND_V(space->is_locked() || !box2d_valid_query_parameters(p_parameters) || p_max_results < 0 || p_max_results > 65536, result);
	const auto *shape = shape_owner.get_or_null(p_parameters->get_shape_rid());
	ERR_FAIL_NULL_V(shape, result);
	if (!p_max_results || !p_mask) { return result; }
	ArrayQueryFilter filter(p_parameters->get_exclude(), b2QueryFilter{ UINT64_MAX, p_mask, true }, p_parameters->is_collide_with_bodies_enabled(), p_parameters->is_collide_with_areas_enabled());
	CastQuery query(filter);
	query.world = space->get_world_id();
	query.max_results = p_max_results;
	query.translation = p_parameters->get_motion();
	query.margin = p_parameters->get_margin();
	query.find_nearest = p_max_results == 1;
	LocalVector<CastHit> hits;
	shape->cast(query, p_parameters->get_transform(), hits);
	hits.sort();
	HashSet<Box2DShapeInstance *> reported;
	for (const auto &hit : hits) {
		if (reported.has(hit.shape)) { continue; }
		reported.insert(hit.shape);
		Dictionary entry = box2d_query_identity(hit.object, hit.shape);
		entry["position"] = hit.point;
		entry["normal"] = hit.normal;
		entry["fraction"] = hit.fraction;
		result.push_back(entry);
		if (result.size() == p_max_results) { break; }
	}
	return result;
}

bool Box2DPhysicsServer2D::space_set_execution_mode(const RID &p_space, int32_t p_mode) {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return false; }
	auto *space = space_owner.get_or_null(p_space);
	return space && space->set_execution_mode(p_mode);
}
int32_t Box2DPhysicsServer2D::space_get_execution_mode(const RID &p_space) const {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return -1; }
	const auto *space = space_owner.get_or_null(p_space);
	return space ? space->get_execution_mode() : -1;
}
uint64_t Box2DPhysicsServer2D::space_get_last_step_thread_id(const RID &p_space) const {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return 0; }
	const auto *space = space_owner.get_or_null(p_space);
	return space ? space->get_last_step_thread_id() : 0;
}


bool Box2DPhysicsServer2D::space_set_allowed_penetration(const RID &p_space, real_t p_distance) {
	if (!std::isfinite(p_distance) || p_distance < 0 || !std::isfinite((float)p_distance)) { return false; }
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return false; }
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	return space && !space->is_locked() && b2World_SetAllowedPenetration(space->get_world_id(), to_box2d((float)p_distance));
}

real_t Box2DPhysicsServer2D::space_get_allowed_penetration(const RID &p_space) const {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return -1; }
	const Box2DSpace2D *space = space_owner.get_or_null(p_space);
	return space && !space->is_locked() ? to_godot(b2World_GetAllowedPenetration(space->get_world_id())) : -1;
}

bool Box2DPhysicsServer2D::space_set_time_to_sleep(const RID &p_space, real_t p_seconds) {
	if (!std::isfinite(p_seconds) || p_seconds < 0 || !std::isfinite((float)p_seconds)) { return false; }
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return false; }
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	return space && !space->is_locked() && b2World_SetTimeToSleep(space->get_world_id(), (float)p_seconds);
}

real_t Box2DPhysicsServer2D::space_get_time_to_sleep(const RID &p_space) const {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return -1; }
	const Box2DSpace2D *space = space_owner.get_or_null(p_space);
	return space && !space->is_locked() ? b2World_GetTimeToSleep(space->get_world_id()) : -1;
}


bool Box2DPhysicsServer2D::space_set_sleep_thresholds(const RID &p_space, real_t p_linear, real_t p_angular) {
	if (!std::isfinite(p_linear) || !std::isfinite(p_angular) || p_linear < 0 || p_angular < 0) { return false; }
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return false; }
	auto *space = space_owner.get_or_null(p_space);
	return space && !space->is_locked() && b2World_SetSleepThresholds(space->get_world_id(), to_box2d((float)p_linear), (float)p_angular);
}

Vector2 Box2DPhysicsServer2D::space_get_sleep_thresholds(const RID &p_space) const {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return Vector2(-1, -1); }
	const auto *space = space_owner.get_or_null(p_space);
	return space && !space->is_locked() ? Vector2(to_godot(b2World_GetLinearSleepThreshold(space->get_world_id())), b2World_GetAngularSleepThreshold(space->get_world_id())) : Vector2(-1, -1);
}

bool Box2DPhysicsServer2D::body_set_sleep_threshold(const RID &p_body, real_t p_value) {
	if (!std::isfinite(p_value) || p_value < 0 || !std::isfinite(to_box2d((float)p_value))) { return false; }
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return false; }
	auto *body = body_owner.get_or_null(p_body);
	if (!body || (body->get_space() && body->get_space()->is_locked())) { return false; }
	body->set_sleep_threshold(p_value);
	return true;
}

real_t Box2DPhysicsServer2D::body_get_sleep_threshold(const RID &p_body) const {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return -1; }
	const auto *body = body_owner.get_or_null(p_body);
	return body && (!body->get_space() || !body->get_space()->is_locked()) ? body->get_sleep_threshold() : -1;
}

bool Box2DPhysicsServer2D::body_set_use_world_sleep_thresholds(const RID &p_body, bool p_enabled) {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return false; }
	auto *body = body_owner.get_or_null(p_body);
	if (!body || (body->get_space() && body->get_space()->is_locked())) { return false; }
	body->set_use_world_sleep_thresholds(p_enabled);
	return true;
}

int32_t Box2DPhysicsServer2D::body_get_use_world_sleep_thresholds(const RID &p_body) const {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return -1; }
	const auto *body = body_owner.get_or_null(p_body);
	return body && (!body->get_space() || !body->get_space()->is_locked()) ? int32_t(body->get_use_world_sleep_thresholds()) : -1;
}
