#include <box2d/constants.h>
#include "../../box2d/src/engine_material.h"
#include "../../box2d/src/engine_mover.h"
#include <algorithm>
#include <climits>
#include <cfloat>
#include <godot_cpp/classes/os.hpp>
#include "box2d_physics_server_2d.h"

#include "joints/box2d_character_joint_2d.h"
#include "joints/box2d_damped_spring_joint_2d.h"
#include "joints/box2d_groove_joint_2d.h"
#include "joints/box2d_motion_lock_joint_2d.h"
#include "joints/box2d_motor_joint_2d.h"
#include "joints/box2d_pin_joint_2d.h"
#include "joints/box2d_prismatic_joint_2d.h"
#include "joints/box2d_weld_joint_2d.h"
#include "shapes/box2d_capsule_shape_2d.h"
#include "shapes/box2d_circle_shape_2d.h"
#include "shapes/box2d_concave_polygon_shape_2d.h"
#include "shapes/box2d_convex_polygon_shape_2d.h"
#include "shapes/box2d_rectangle_shape_2d.h"
#include "shapes/box2d_segment_shape_2d.h"
#include "shapes/box2d_separation_ray_shape_2d.h"
#include "shapes/box2d_shape_pair.h"
#include "shapes/box2d_world_boundary_shape_2d.h"
#include "shapes/box2d_terrain_chain_shape_2d.h"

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
	ClassDB::bind_method(D_METHOD("terrain_chain_shape_create", "points", "loop", "ghosts"), &Box2DPhysicsServer2D::terrain_chain_shape_create, DEFVAL(false), DEFVAL(PackedVector2Array()));
	ClassDB::bind_method(D_METHOD("space_set_execution_mode", "space", "mode"), &Box2DPhysicsServer2D::space_set_execution_mode);
	ClassDB::bind_method(D_METHOD("space_get_execution_mode", "space"), &Box2DPhysicsServer2D::space_get_execution_mode);
	ClassDB::bind_method(D_METHOD("space_get_last_step_thread_id", "space"), &Box2DPhysicsServer2D::space_get_last_step_thread_id);

	ClassDB::bind_method(D_METHOD("object_set_collision_filter", "object", "category", "mask", "group"), &Box2DPhysicsServer2D::object_set_collision_filter);
	ClassDB::bind_method(D_METHOD("area_get_shape_overlaps", "area", "generation", "max_results"), &Box2DPhysicsServer2D::area_get_shape_overlaps);
	ClassDB::bind_method(D_METHOD("object_set_shape_collision_filter", "object", "generation", "category", "mask", "group"), &Box2DPhysicsServer2D::object_set_shape_collision_filter);
	ClassDB::bind_method(D_METHOD("object_reset_shape_collision_filter", "object", "generation"), &Box2DPhysicsServer2D::object_reset_shape_collision_filter);
	ClassDB::bind_method(D_METHOD("object_get_shape_collision_filter", "object", "generation"), &Box2DPhysicsServer2D::object_get_shape_collision_filter);
	ClassDB::bind_method(D_METHOD("object_get_shape_generation", "object", "index"), &Box2DPhysicsServer2D::object_get_shape_generation);
	ClassDB::bind_method(D_METHOD("object_get_shape_aabb", "object", "generation"), &Box2DPhysicsServer2D::object_get_shape_aabb);
	ClassDB::bind_method(D_METHOD("object_query_shape_point", "object", "generation", "point"), &Box2DPhysicsServer2D::object_query_shape_point);
	ClassDB::bind_method(D_METHOD("object_cast_shape_ray", "object", "generation", "from", "to"), &Box2DPhysicsServer2D::object_cast_shape_ray);
	ClassDB::bind_method(D_METHOD("object_get_collision_filter", "object"), &Box2DPhysicsServer2D::object_get_collision_filter);
	ClassDB::bind_method(D_METHOD("body_cast_ray_at_pose", "body", "pose", "from", "to", "mask", "max_fraction"), &Box2DPhysicsServer2D::body_cast_ray_at_pose);
	ClassDB::bind_method(D_METHOD("body_cast_shape_at_pose", "body", "pose", "shape", "transform", "translation", "mask", "margin", "max_fraction", "can_encroach"), &Box2DPhysicsServer2D::body_cast_shape_at_pose);
	ClassDB::bind_method(D_METHOD("body_overlaps_shape_at_pose", "body", "pose", "shape", "transform", "mask", "margin"), &Box2DPhysicsServer2D::body_overlaps_shape_at_pose);
	ClassDB::bind_method(D_METHOD("space_cast_mover", "space", "origin", "center_a", "center_b", "radius", "translation", "mask", "exclude"), &Box2DPhysicsServer2D::space_cast_mover);
	ClassDB::bind_method(D_METHOD("space_collide_mover", "space", "origin", "center_a", "center_b", "radius", "mask", "exclude", "max_results"), &Box2DPhysicsServer2D::space_collide_mover);
	ClassDB::bind_method(D_METHOD("mover_solve_planes", "target_delta", "velocity", "planes", "push_limits", "clip_velocity"), &Box2DPhysicsServer2D::mover_solve_planes);
	ClassDB::bind_method(D_METHOD("space_intersect_point64", "space", "position", "mask", "bodies", "areas", "exclude", "max_results"), &Box2DPhysicsServer2D::space_intersect_point64);
	ClassDB::bind_method(D_METHOD("space_intersect_ray64", "space", "from", "to", "mask", "bodies", "areas", "exclude", "hit_from_inside"), &Box2DPhysicsServer2D::space_intersect_ray64);
	ClassDB::bind_method(D_METHOD("space_intersect_shape64", "space", "parameters", "mask", "max_results"), &Box2DPhysicsServer2D::space_intersect_shape64);
	ClassDB::bind_method(D_METHOD("space_intersect_ray_all64", "space", "from", "to", "mask", "bodies", "areas", "exclude", "max_results", "static_tree_only"), &Box2DPhysicsServer2D::space_intersect_ray_all64);
	ClassDB::bind_method(D_METHOD("space_cast_shape_all64", "space", "parameters", "mask", "max_results", "static_tree_only"), &Box2DPhysicsServer2D::space_cast_shape_all64);
	ClassDB::bind_method(D_METHOD("space_cast_shape64", "space", "parameters", "mask", "max_results"), &Box2DPhysicsServer2D::space_cast_shape64);
	ClassDB::bind_method(D_METHOD("body_enable_hit_events", "body", "enabled"), &Box2DPhysicsServer2D::body_enable_hit_events);
	ClassDB::bind_method(D_METHOD("body_are_hit_events_enabled", "body"), &Box2DPhysicsServer2D::body_are_hit_events_enabled);
	ClassDB::bind_method(D_METHOD("space_get_sensor_events", "space", "object"), &Box2DPhysicsServer2D::space_get_sensor_events, DEFVAL(RID()));
	ClassDB::bind_method(D_METHOD("space_get_contact_events", "space", "body"), &Box2DPhysicsServer2D::space_get_contact_events, DEFVAL(RID()));
	ClassDB::bind_method(D_METHOD("space_get_touching_pairs", "space", "body"), &Box2DPhysicsServer2D::space_get_touching_pairs, DEFVAL(RID()));
	ClassDB::bind_method(D_METHOD("space_get_contact_hit_events", "space"), &Box2DPhysicsServer2D::space_get_contact_hit_events);
	ClassDB::bind_method(D_METHOD("body_apply_shape_wind", "body", "generation", "wind", "drag", "lift", "wake"), &Box2DPhysicsServer2D::body_apply_shape_wind);
	ClassDB::bind_method(D_METHOD("body_apply_shape_buoyancy", "body", "generation", "water_normal", "water_position", "density", "water_velocity", "linear_drag", "angular_drag", "wake"), &Box2DPhysicsServer2D::body_apply_shape_buoyancy);
	ClassDB::bind_method(D_METHOD("body_get_contact_manifolds", "body", "generation", "max_results"), &Box2DPhysicsServer2D::body_get_contact_manifolds);
	ClassDB::bind_method(D_METHOD("body_get_shape_generation", "body", "index"), &Box2DPhysicsServer2D::body_get_shape_generation);
	ClassDB::bind_method(D_METHOD("body_is_shape_generation_valid", "body", "generation"), &Box2DPhysicsServer2D::body_is_shape_generation_valid);
	ClassDB::bind_method(D_METHOD("body_set_shape_density", "body", "generation", "density"), &Box2DPhysicsServer2D::body_set_shape_density);
	ClassDB::bind_method(D_METHOD("body_set_shape_events", "body", "generation", "contacts", "hits", "sensors"), &Box2DPhysicsServer2D::body_set_shape_events);
	ClassDB::bind_method(D_METHOD("body_reset_shape_events", "body", "generation"), &Box2DPhysicsServer2D::body_reset_shape_events);
	ClassDB::bind_method(D_METHOD("body_get_shape_events", "body", "generation"), &Box2DPhysicsServer2D::body_get_shape_events);
	ClassDB::bind_method(D_METHOD("body_get_shape_mass_data", "body", "generation"), &Box2DPhysicsServer2D::body_get_shape_mass_data);
	ClassDB::bind_method(D_METHOD("body_get_shape_geometry", "body", "generation"), &Box2DPhysicsServer2D::body_get_shape_geometry);
	ClassDB::bind_method(D_METHOD("body_query_shape_point", "body", "generation", "point"), &Box2DPhysicsServer2D::body_query_shape_point);
	ClassDB::bind_method(D_METHOD("body_cast_shape_ray", "body", "generation", "from", "to"), &Box2DPhysicsServer2D::body_cast_shape_ray);
	ClassDB::bind_method(D_METHOD("body_set_shape_material", "body", "generation", "friction", "restitution", "rolling_resistance", "tangent_speed", "material_id", "custom_color", "segment"), &Box2DPhysicsServer2D::body_set_shape_material, DEFVAL(-1));
	ClassDB::bind_method(D_METHOD("body_set_shape_conveyor_speed", "body", "generation", "speed"), &Box2DPhysicsServer2D::body_set_shape_conveyor_speed);
	ClassDB::bind_method(D_METHOD("body_reset_shape_material", "body", "generation", "segment"), &Box2DPhysicsServer2D::body_reset_shape_material, DEFVAL(-1));
	ClassDB::bind_method(D_METHOD("body_get_shape_material", "body", "generation", "segment"), &Box2DPhysicsServer2D::body_get_shape_material, DEFVAL(-1));
	ClassDB::bind_method(D_METHOD("body_get_shape_instance_transform", "body", "generation"), &Box2DPhysicsServer2D::body_get_shape_instance_transform);
	ClassDB::bind_method(D_METHOD("body_set_shape_instance_transform", "body", "generation", "transform"), &Box2DPhysicsServer2D::body_set_shape_instance_transform);
	ClassDB::bind_method(D_METHOD("body_set_shape_instance_disabled", "body", "generation", "disabled"), &Box2DPhysicsServer2D::body_set_shape_instance_disabled);
	ClassDB::bind_method(D_METHOD("space_is_mutable", "space"), &Box2DPhysicsServer2D::space_is_mutable);
	ClassDB::bind_method(D_METHOD("space_set_sleep_thresholds", "space", "linear", "angular"), &Box2DPhysicsServer2D::space_set_sleep_thresholds);
	ClassDB::bind_method(D_METHOD("space_get_sleep_thresholds", "space"), &Box2DPhysicsServer2D::space_get_sleep_thresholds);
	ClassDB::bind_method(D_METHOD("body_set_collision_tuning", "body", "safety_factor", "allow_fast_rotation", "enable_contact_recycling"), &Box2DPhysicsServer2D::body_set_collision_tuning);
	ClassDB::bind_method(D_METHOD("body_get_collision_tuning", "body"), &Box2DPhysicsServer2D::body_get_collision_tuning);
	ClassDB::bind_method(D_METHOD("body_set_simulation_enabled", "body", "enabled"), &Box2DPhysicsServer2D::body_set_simulation_enabled);
	ClassDB::bind_method(D_METHOD("body_get_simulation_enabled", "body"), &Box2DPhysicsServer2D::body_get_simulation_enabled);
	ClassDB::bind_method(D_METHOD("body_predict_trajectory", "body", "steps", "delta", "impulse", "offset", "stop_on_contact"), &Box2DPhysicsServer2D::body_predict_trajectory, DEFVAL(Vector2()), DEFVAL(Vector2()), DEFVAL(false));
	ClassDB::bind_method(D_METHOD("body_get_motion_state", "body"), &Box2DPhysicsServer2D::body_get_motion_state);
	ClassDB::bind_method(D_METHOD("body_set_target_transform", "body", "target", "time_step", "wake"), &Box2DPhysicsServer2D::body_set_target_transform);
	ClassDB::bind_method(D_METHOD("body_get_point_velocity", "body", "point", "local"), &Box2DPhysicsServer2D::body_get_point_velocity);
	ClassDB::bind_method(D_METHOD("body_clear_forces", "body"), &Box2DPhysicsServer2D::body_clear_forces);
	ClassDB::bind_method(D_METHOD("body_get_motion_bounds", "body"), &Box2DPhysicsServer2D::body_get_motion_bounds);
	ClassDB::bind_method(D_METHOD("body_set_sleep_threshold", "body", "value"), &Box2DPhysicsServer2D::body_set_sleep_threshold);
	ClassDB::bind_method(D_METHOD("body_get_sleep_threshold", "body"), &Box2DPhysicsServer2D::body_get_sleep_threshold);
	ClassDB::bind_method(D_METHOD("body_set_ignore_speculative_contacts", "body", "enabled"), &Box2DPhysicsServer2D::body_set_ignore_speculative_contacts);
	ClassDB::bind_method(D_METHOD("body_get_ignore_speculative_contacts", "body"), &Box2DPhysicsServer2D::body_get_ignore_speculative_contacts);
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
	ClassDB::bind_method(D_METHOD("joint_make_mover", "joint", "body_a", "body_b"), &Box2DPhysicsServer2D::joint_make_mover);
	ClassDB::bind_method(D_METHOD("mover_joint_set_velocity", "joint", "velocity", "max_force"), &Box2DPhysicsServer2D::mover_joint_set_velocity);
	ClassDB::bind_method(D_METHOD("mover_joint_get_drive", "joint"), &Box2DPhysicsServer2D::mover_joint_get_drive);
	ClassDB::bind_method(D_METHOD("joint_make_pogo", "joint", "ground", "body", "contact", "anchor", "axis", "normal", "rest_length", "hertz", "damping_ratio", "max_tension_force", "max_compression_force", "impulse", "speed"), &Box2DPhysicsServer2D::joint_make_pogo);
	ClassDB::bind_method(D_METHOD("pogo_joint_set_spring", "joint", "rest_length", "hertz", "damping_ratio"), &Box2DPhysicsServer2D::pogo_joint_set_spring);
	ClassDB::bind_method(D_METHOD("pogo_joint_get_drive", "joint"), &Box2DPhysicsServer2D::pogo_joint_get_drive);
	ClassDB::bind_method(D_METHOD("joint_make_motion_lock", "joint", "anchor", "axis", "body_a", "body_b", "lock_x", "lock_y", "lock_rotation"), &Box2DPhysicsServer2D::joint_make_motion_lock);
	ClassDB::bind_method(D_METHOD("motion_lock_joint_set_locks", "joint", "lock_x", "lock_y", "lock_rotation"), &Box2DPhysicsServer2D::motion_lock_joint_set_locks);
	ClassDB::bind_method(D_METHOD("motion_lock_joint_get_state", "joint"), &Box2DPhysicsServer2D::motion_lock_joint_get_state);
	ClassDB::bind_method(D_METHOD("joint_make_motor", "joint", "anchor", "body_a", "body_b"), &Box2DPhysicsServer2D::joint_make_motor);
	ClassDB::bind_method(D_METHOD("motor_joint_set_velocity", "joint", "linear_velocity", "angular_velocity", "max_force", "max_torque"), &Box2DPhysicsServer2D::motor_joint_set_velocity);
	ClassDB::bind_method(D_METHOD("motor_joint_set_target", "joint", "position", "angle"), &Box2DPhysicsServer2D::motor_joint_set_target);
	ClassDB::bind_method(D_METHOD("motor_joint_set_spring", "joint", "linear_hertz", "linear_damping_ratio", "max_force", "angular_hertz", "angular_damping_ratio", "max_torque"), &Box2DPhysicsServer2D::motor_joint_set_spring);
	ClassDB::bind_method(D_METHOD("motor_joint_get_drive", "joint"), &Box2DPhysicsServer2D::motor_joint_get_drive);
	ClassDB::bind_method(D_METHOD("joint_make_weld", "joint", "anchor", "body_a", "body_b"), &Box2DPhysicsServer2D::joint_make_weld);
	ClassDB::bind_method(D_METHOD("weld_joint_set_tuning", "joint", "linear_hertz", "linear_damping_ratio", "angular_hertz", "angular_damping_ratio"), &Box2DPhysicsServer2D::weld_joint_set_tuning);
	ClassDB::bind_method(D_METHOD("weld_joint_get_tuning", "joint"), &Box2DPhysicsServer2D::weld_joint_get_tuning);
	ClassDB::bind_method(D_METHOD("joint_make_prismatic", "joint", "anchor", "axis", "body_a", "body_b"), &Box2DPhysicsServer2D::joint_make_prismatic);
	ClassDB::bind_method(D_METHOD("prismatic_joint_set_motor", "joint", "enabled", "speed", "max_force"), &Box2DPhysicsServer2D::prismatic_joint_set_motor);
	ClassDB::bind_method(D_METHOD("prismatic_joint_set_limits", "joint", "enabled", "lower", "upper"), &Box2DPhysicsServer2D::prismatic_joint_set_limits);
	ClassDB::bind_method(D_METHOD("prismatic_joint_set_spring", "joint", "enabled", "target", "hertz", "damping_ratio"), &Box2DPhysicsServer2D::prismatic_joint_set_spring);
	ClassDB::bind_method(D_METHOD("prismatic_joint_get_drive", "joint"), &Box2DPhysicsServer2D::prismatic_joint_get_drive);
	ClassDB::bind_method(D_METHOD("groove_joint_get_drive", "joint"), &Box2DPhysicsServer2D::groove_joint_get_drive);
	ClassDB::bind_method(D_METHOD("pin_joint_set_spring", "joint", "enabled", "target_angle", "hertz", "damping_ratio", "max_torque"), &Box2DPhysicsServer2D::pin_joint_set_spring);
	ClassDB::bind_method(D_METHOD("pin_joint_set_motor", "joint", "enabled", "speed", "max_torque"), &Box2DPhysicsServer2D::pin_joint_set_motor);
	ClassDB::bind_method(D_METHOD("distance_joint_set_length", "joint", "length"), &Box2DPhysicsServer2D::distance_joint_set_length);
	ClassDB::bind_method(D_METHOD("distance_joint_set_spring", "joint", "enabled", "hertz", "damping_ratio"), &Box2DPhysicsServer2D::distance_joint_set_spring);
	ClassDB::bind_method(D_METHOD("distance_joint_set_motor", "joint", "enabled", "speed", "max_force"), &Box2DPhysicsServer2D::distance_joint_set_motor);
	ClassDB::bind_method(D_METHOD("distance_joint_set_limits", "joint", "enabled", "lower", "upper"), &Box2DPhysicsServer2D::distance_joint_set_limits);
	ClassDB::bind_method(D_METHOD("distance_joint_set_spring_force_range", "joint", "lower", "upper"), &Box2DPhysicsServer2D::distance_joint_set_spring_force_range);
	ClassDB::bind_method(D_METHOD("distance_joint_enable_spring", "joint", "enabled"), &Box2DPhysicsServer2D::distance_joint_enable_spring);
	ClassDB::bind_method(D_METHOD("pin_joint_get_drive", "joint"), &Box2DPhysicsServer2D::pin_joint_get_drive);
	ClassDB::bind_method(D_METHOD("distance_joint_get_drive", "joint"), &Box2DPhysicsServer2D::distance_joint_get_drive);
	ClassDB::bind_method(D_METHOD("groove_joint_set_limits", "joint", "enabled", "lower", "upper"), &Box2DPhysicsServer2D::groove_joint_set_limits);
	ClassDB::bind_method(D_METHOD("groove_joint_set_motor", "joint", "enabled", "speed", "max_torque"), &Box2DPhysicsServer2D::groove_joint_set_motor);
	ClassDB::bind_method(D_METHOD("groove_joint_set_spring", "joint", "enabled", "hertz", "damping_ratio"), &Box2DPhysicsServer2D::groove_joint_set_spring);
	ClassDB::bind_method(D_METHOD("joint_get_constraint_state", "joint"), &Box2DPhysicsServer2D::joint_get_constraint_state);
	ClassDB::bind_method(D_METHOD("joint_get_event_thresholds", "joint"), &Box2DPhysicsServer2D::joint_get_event_thresholds);
	ClassDB::bind_method(D_METHOD("body_get_native_joints", "body"), &Box2DPhysicsServer2D::body_get_native_joints);
	ClassDB::bind_method(D_METHOD("joint_get_native_state", "joint"), &Box2DPhysicsServer2D::joint_get_native_state);
	ClassDB::bind_method(D_METHOD("joint_wake_bodies", "joint"), &Box2DPhysicsServer2D::joint_wake_bodies);
	ClassDB::bind_method(D_METHOD("joint_set_constraint_tuning", "joint", "hertz", "damping_ratio"), &Box2DPhysicsServer2D::joint_set_constraint_tuning);
	ClassDB::bind_method(D_METHOD("joint_set_event_thresholds", "joint", "force", "torque"), &Box2DPhysicsServer2D::joint_set_event_thresholds);
	ClassDB::bind_method(D_METHOD("space_get_joint_events", "space"), &Box2DPhysicsServer2D::space_get_joint_events);
	ClassDB::bind_method(D_METHOD("space_set_joint_tuning", "space", "value"), &Box2DPhysicsServer2D::space_set_joint_tuning);
	ClassDB::bind_method(D_METHOD("space_get_joint_tuning", "space"), &Box2DPhysicsServer2D::space_get_joint_tuning);
	ClassDB::bind_method(D_METHOD("space_enable_sleeping", "space", "enabled"), &Box2DPhysicsServer2D::space_enable_sleeping);
	ClassDB::bind_method(D_METHOD("space_is_sleeping_enabled", "space"), &Box2DPhysicsServer2D::space_is_sleeping_enabled);
	ClassDB::bind_method(D_METHOD("space_enable_continuous", "space", "enabled"), &Box2DPhysicsServer2D::space_enable_continuous);
	ClassDB::bind_method(D_METHOD("space_is_continuous_enabled", "space"), &Box2DPhysicsServer2D::space_is_continuous_enabled);
	ClassDB::bind_method(D_METHOD("space_enable_warm_starting", "space", "enabled"), &Box2DPhysicsServer2D::space_enable_warm_starting);
	ClassDB::bind_method(D_METHOD("space_is_warm_starting_enabled", "space"), &Box2DPhysicsServer2D::space_is_warm_starting_enabled);
	ClassDB::bind_method(D_METHOD("space_set_restitution_iterations", "space", "iterations"), &Box2DPhysicsServer2D::space_set_restitution_iterations);
	ClassDB::bind_method(D_METHOD("space_get_restitution_iterations", "space"), &Box2DPhysicsServer2D::space_get_restitution_iterations);
	ClassDB::bind_method(D_METHOD("space_enable_restitution_propagation", "space", "enabled"), &Box2DPhysicsServer2D::space_enable_restitution_propagation);
	ClassDB::bind_method(D_METHOD("space_is_restitution_propagation_enabled", "space"), &Box2DPhysicsServer2D::space_is_restitution_propagation_enabled);
	ClassDB::bind_method(D_METHOD("space_get_bounds", "space"), &Box2DPhysicsServer2D::space_get_bounds);
	ClassDB::bind_method(D_METHOD("space_set_restitution_threshold", "space", "value"), &Box2DPhysicsServer2D::space_set_restitution_threshold);
	ClassDB::bind_method(D_METHOD("space_get_restitution_threshold", "space"), &Box2DPhysicsServer2D::space_get_restitution_threshold);
	ClassDB::bind_method(D_METHOD("space_set_hit_event_threshold", "space", "value"), &Box2DPhysicsServer2D::space_set_hit_event_threshold);
	ClassDB::bind_method(D_METHOD("space_get_hit_event_threshold", "space"), &Box2DPhysicsServer2D::space_get_hit_event_threshold);
	ClassDB::bind_method(D_METHOD("space_set_maximum_linear_speed", "space", "value"), &Box2DPhysicsServer2D::space_set_maximum_linear_speed);
	ClassDB::bind_method(D_METHOD("space_get_maximum_linear_speed", "space"), &Box2DPhysicsServer2D::space_get_maximum_linear_speed);
	ClassDB::bind_method(D_METHOD("space_get_max_capacity", "space"), &Box2DPhysicsServer2D::space_get_max_capacity);
	ClassDB::bind_method(D_METHOD("space_get_worker_count", "space"), &Box2DPhysicsServer2D::space_get_worker_count);
	ClassDB::bind_method(D_METHOD("space_set_worker_count", "space", "count"), &Box2DPhysicsServer2D::space_set_worker_count);
	ClassDB::bind_method(D_METHOD("space_get_state_hash", "space"), &Box2DPhysicsServer2D::space_get_state_hash);
	ClassDB::bind_method(D_METHOD("space_set_material_pair", "space", "material_a", "material_b", "friction", "restitution"), &Box2DPhysicsServer2D::space_set_material_pair);
	ClassDB::bind_method(D_METHOD("space_get_material_pair", "space", "material_a", "material_b"), &Box2DPhysicsServer2D::space_get_material_pair);
	ClassDB::bind_method(D_METHOD("space_clear_material_pair", "space", "material_a", "material_b"), &Box2DPhysicsServer2D::space_clear_material_pair);
	ClassDB::bind_method(D_METHOD("space_start_recording", "space"), &Box2DPhysicsServer2D::space_start_recording);
	ClassDB::bind_method(D_METHOD("space_stop_recording", "space"), &Box2DPhysicsServer2D::space_stop_recording);
	ClassDB::bind_method(D_METHOD("space_clear_recording", "space"), &Box2DPhysicsServer2D::space_clear_recording);
	ClassDB::bind_method(D_METHOD("space_replay_seek", "space", "frame"), &Box2DPhysicsServer2D::space_replay_seek);
	ClassDB::bind_method(D_METHOD("space_replay_step", "space"), &Box2DPhysicsServer2D::space_replay_step);
	ClassDB::bind_method(D_METHOD("space_replay_restart", "space"), &Box2DPhysicsServer2D::space_replay_restart);
	ClassDB::bind_method(D_METHOD("space_get_recording_info", "space"), &Box2DPhysicsServer2D::space_get_recording_info);
	ClassDB::bind_method(D_METHOD("space_get_replay_query", "space", "index"), &Box2DPhysicsServer2D::space_get_replay_query);
	ClassDB::bind_method(D_METHOD("space_get_replay_query_hit", "space", "index", "hit"), &Box2DPhysicsServer2D::space_get_replay_query_hit);
	ClassDB::bind_method(D_METHOD("space_get_replay_body_transform", "space", "index"), &Box2DPhysicsServer2D::space_get_replay_body_transform);
	ClassDB::bind_method(D_METHOD("space_get_profile", "space"), &Box2DPhysicsServer2D::space_get_profile);
	ClassDB::bind_method(D_METHOD("space_get_counters", "space"), &Box2DPhysicsServer2D::space_get_counters);
	ClassDB::bind_method(D_METHOD("space_set_debug_contacts", "space", "max_contacts"), &Box2DPhysicsServer2D::space_set_debug_contacts);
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
	ERR_FAIL_COND_MSG(shape->get_terrain_segment_count(), "Terrain chains are immutable. Replace the shape RID to change its path.");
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
		ERR_FAIL_COND(!std::isfinite(p_value) || p_value < 1 || p_value > 64 || std::trunc(p_value) != p_value);
		space->set_substeps((int32_t)p_value);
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

static bool box2d_is_main_thread() {
	const auto *os = OS::get_singleton();
	return os->get_thread_caller_id() == os->get_main_thread_id();
}

RID Box2DPhysicsServer2D::terrain_chain_shape_create(const PackedVector2Array &p_points, bool p_loop, const PackedVector2Array &p_ghosts) {
	if (!box2d_is_main_thread()) { return {}; }
	auto *shape = memnew(Box2DTerrainChainShape2D);
	if (!shape->initialize(p_points, p_loop, p_ghosts)) {
		memdelete(shape);
		return {};
	}
	const RID rid = shape_owner.make_rid(shape);
	shape->set_rid(rid);
	return rid;
}

// The internal virtual can run on the physics thread. Only guard the script-facing entry point.
void Box2DPhysicsServer2D::space_set_debug_contacts(const RID &p_space, int32_t p_max_contacts) {
	if (!space_is_mutable(p_space)) { return; }
	_space_set_debug_contacts(p_space, p_max_contacts);
}

PackedVector2Array Box2DPhysicsServer2D::space_get_debug_contacts(const RID &p_space) const {
	if (!box2d_is_main_thread()) { return {}; }
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, PackedVector2Array());
	ERR_FAIL_COND_V(space->is_locked(), PackedVector2Array());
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
	if (!box2d_is_main_thread()) { return {}; }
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
	if (!box2d_is_main_thread()) { return {}; }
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
	return area->get_instance_id();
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
	if (area->get_space() && area->get_monitorable() != p_monitorable) {
		area->get_space()->mark_monitorability_changed();
	}
	area->set_monitorable(p_monitorable);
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
	ERR_FAIL_COND(body->in_space() && body->get_space()->is_locked());
	body->reset_mass();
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
	if (!body->is_simulation_enabled()) { return false; }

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
Box2DJoint2D *Box2DPhysicsServer2D::_get_live_joint(const RID &p_joint) const {
	if (OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id()) { return nullptr; }
	auto *joint = joint_owner.get_or_null(p_joint);
	if (!joint || !joint->has_joint_id() || joint->get_space()->is_locked()) { return nullptr; }
	return joint;
}

bool Box2DPhysicsServer2D::joint_set_event_thresholds(const RID &p_joint, real_t p_force, real_t p_torque) {
	auto *joint = _get_live_joint(p_joint);
	if (!joint || !std::isfinite(p_force) || p_force < 0 || !std::isfinite(p_torque) || p_torque < 0) { return false; }
	const b2JointId id = joint->get_joint_id();
	b2Joint_SetForceThreshold(id, p_force == FLT_MAX ? FLT_MAX : to_box2d(p_force));
	b2Joint_SetTorqueThreshold(id, p_torque == FLT_MAX ? FLT_MAX : to_box2d_squared(p_torque));
	return true;
}

Vector2 Box2DPhysicsServer2D::joint_get_event_thresholds(const RID &p_joint) const {
	const auto *joint = _get_live_joint(p_joint);
	if (!joint) { return Vector2(-1, -1); }
	const b2JointId id = joint->get_joint_id();
	const float force = b2Joint_GetForceThreshold(id);
	const float torque = b2Joint_GetTorqueThreshold(id);
	return Vector2(force == FLT_MAX ? FLT_MAX : to_godot(force), torque == FLT_MAX ? FLT_MAX : to_godot_squared(torque));
}

Array Box2DPhysicsServer2D::space_get_joint_events(const RID &p_space) const {
	Array result;
	if (!space_is_mutable(p_space)) { return result; }
	const auto *space = space_owner.get_or_null(p_space);
	for (const auto &event : space->get_joint_events()) {
		const auto *joint = joint_owner.get_or_null(event.joint);
		if (!joint || !joint->has_joint_id() || !B2_ID_EQUALS(joint->get_joint_id(), event.native_id)) { continue; }
		Dictionary entry;
		entry["joint"] = event.joint;
		entry["force"] = event.force;
		entry["torque"] = event.torque;
		result.push_back(entry);
	}
	return result;
}

Array Box2DPhysicsServer2D::body_get_native_joints(const RID &p_body) const {
	Array result;
	const auto *body = _get_tunable_body(p_body);
	if (!body || !body->get_space()) { return result; }
	for (const b2JointId id : BodyJointRange(body->get_body_id())) {
		if (b2Joint_GetType(id) == b2_filterJoint) { continue; }
		const auto *joint = static_cast<const Box2DJoint2D *>(b2Joint_GetUserData(id));
		if (joint && joint->get_rid().is_valid() && joint_owner.get_or_null(joint->get_rid()) == joint &&
				B2_ID_EQUALS(joint->get_joint_id(), id)) {
			result.push_back(joint->get_rid());
		}
	}
	return result;
}

Dictionary Box2DPhysicsServer2D::joint_get_native_state(const RID &p_joint) const {
	const auto *joint = _get_live_joint(p_joint);
	if (!joint) { return {}; }
	const b2JointId id = joint->get_joint_id();
	const auto type = b2Joint_GetType(id);
	if (type == b2_filterJoint) { return {}; }

	// Single-body joints may reorder the endpoints. The hidden static world anchor
	// has no user data, so its frame is in world coordinates and its RID is empty.
	auto endpoint = [](b2BodyId p_id) {
		const auto *object = static_cast<const Box2DCollisionObject2D *>(b2Body_GetUserData(p_id));
		return object ? object->get_rid() : RID();
	};
	auto frame = [](b2Transform p_frame) {
		return Transform2D(b2Rot_GetAngle(p_frame.q), to_godot(p_frame.p));
	};
	const b2BodyId a = b2Joint_GetBodyA(id);
	const b2BodyId b = b2Joint_GetBodyB(id);
	Dictionary result = joint_get_constraint_state(p_joint);
	const Vector2 thresholds = joint_get_event_thresholds(p_joint);
	result["type"] = int(type);
	result["body_a"] = endpoint(a);
	result["body_b"] = endpoint(b);
	result["frame_a"] = frame(b2Joint_GetLocalFrameA(id));
	result["frame_b"] = frame(b2Joint_GetLocalFrameB(id));
	result["awake"] = b2Body_IsAwake(a) || b2Body_IsAwake(b);
	result["collide_connected"] = b2Joint_GetCollideConnected(id);
	result["force_threshold"] = thresholds.x;
	result["torque_threshold"] = thresholds.y;
	return result;
}

bool Box2DPhysicsServer2D::joint_wake_bodies(const RID &p_joint) {
	const auto *joint = _get_live_joint(p_joint);
	if (!joint || b2Joint_GetType(joint->get_joint_id()) == b2_filterJoint) { return false; }
	b2Joint_WakeBodies(joint->get_joint_id());
	return true;
}

bool Box2DPhysicsServer2D::joint_set_constraint_tuning(const RID &p_joint, real_t p_hertz, real_t p_damping_ratio) {
	auto *joint = _get_live_joint(p_joint);
	if (!joint || !std::isfinite(p_hertz) || p_hertz < 0 || !std::isfinite(p_damping_ratio) || p_damping_ratio < 0) { return false; }
	b2Joint_SetConstraintTuning(joint->get_joint_id(), p_hertz, p_damping_ratio);
	b2Joint_WakeBodies(joint->get_joint_id());
	return true;
}

Dictionary Box2DPhysicsServer2D::joint_get_constraint_state(const RID &p_joint) const {
	Dictionary result;
	const auto *joint = _get_live_joint(p_joint);
	if (!joint) { return result; }
	const b2JointId id = joint->get_joint_id();
	float hertz, damping;
	b2Joint_GetConstraintTuning(id, &hertz, &damping);
	result["hertz"] = hertz;
	result["damping_ratio"] = damping;
	result["force"] = to_godot(b2Joint_GetConstraintForce(id));
	result["torque"] = to_godot_squared(b2Joint_GetConstraintTorque(id));
	result["linear_separation"] = to_godot(b2Joint_GetLinearSeparation(id));
	result["angular_separation"] = b2Joint_GetAngularSeparation(id);
	return result;
}

bool Box2DPhysicsServer2D::pin_joint_set_spring(const RID &p_joint, bool p_enabled, real_t p_target_angle, real_t p_hertz, real_t p_damping_ratio, real_t p_max_torque) {
	auto *joint = _get_live_joint(p_joint);
	if (!joint || joint->get_type() != JOINT_TYPE_PIN) { return false; }
	const b2JointId id = joint->get_joint_id();
	if (!std::isfinite(p_target_angle) || !std::isfinite(p_hertz) || p_hertz < 0 ||
			!std::isfinite(p_damping_ratio) || p_damping_ratio < 0 || !std::isfinite(p_max_torque) || p_max_torque < 0) { return false; }
	b2RevoluteJoint_SetTargetAngle(id, p_target_angle);
	b2RevoluteJoint_SetSpringHertz(id, p_hertz);
	b2RevoluteJoint_SetSpringDampingRatio(id, p_damping_ratio);
	b2RevoluteJoint_SetMaxSpringTorque(id, p_max_torque == FLT_MAX ? FLT_MAX : to_box2d_squared(p_max_torque));
	b2RevoluteJoint_EnableSpring(id, p_enabled);
	b2Joint_WakeBodies(id);
	return true;
}

bool Box2DPhysicsServer2D::pin_joint_set_motor(const RID &p_joint, bool p_enabled, real_t p_speed, real_t p_max_torque) {
	auto *joint = _get_live_joint(p_joint);
	if (!joint || joint->get_type() != JOINT_TYPE_PIN) { return false; }
	const b2JointId id = joint->get_joint_id();
	if (!std::isfinite(p_speed) || !std::isfinite(p_max_torque) || p_max_torque < 0) { return false; }
	auto *pin = static_cast<Box2DPinJoint2D *>(joint);
	b2RevoluteJoint_SetMaxMotorTorque(id, to_box2d_squared(p_max_torque));
	pin->set_motor_speed(p_speed);
	pin->set_motor_enabled(p_enabled);
	b2Joint_WakeBodies(id);
	return true;
}

bool Box2DPhysicsServer2D::distance_joint_set_length(const RID &p_joint, real_t p_length) {
	auto *joint = _get_live_joint(p_joint);
	if (!joint || joint->get_type() != JOINT_TYPE_DAMPED_SPRING || !b2IsValidFloat(p_length) || p_length <= 0) { return false; }
	static_cast<Box2DDampedSpringJoint2D *>(joint)->set_rest_length(p_length);
	return true;
}

bool Box2DPhysicsServer2D::distance_joint_set_spring(const RID &p_joint, bool p_enabled, real_t p_hertz, real_t p_damping_ratio) {
	auto *joint = _get_live_joint(p_joint);
	if (!joint || joint->get_type() != JOINT_TYPE_DAMPED_SPRING || !b2IsValidFloat(p_hertz) || p_hertz < 0 ||
			!b2IsValidFloat(p_damping_ratio) || p_damping_ratio < 0) { return false; }
	auto *spring = static_cast<Box2DDampedSpringJoint2D *>(joint);
	spring->set_frequency(p_hertz);
	spring->set_damping_ratio(p_damping_ratio);
	b2DistanceJoint_EnableSpring(joint->get_joint_id(), p_enabled);
	return true;
}

bool Box2DPhysicsServer2D::distance_joint_set_motor(const RID &p_joint, bool p_enabled, real_t p_speed, real_t p_max_force) {
	auto *joint = _get_live_joint(p_joint);
	if (!joint || joint->get_type() != JOINT_TYPE_DAMPED_SPRING) { return false; }
	const b2JointId id = joint->get_joint_id();
	if (!std::isfinite(p_speed) || !std::isfinite(p_max_force) || p_max_force < 0) { return false; }
	b2DistanceJoint_SetTargetMotorSpeed(id, to_box2d(p_speed));
	b2DistanceJoint_SetMaxMotorForce(id, to_box2d(p_max_force));
	b2DistanceJoint_EnableMotor(id, p_enabled);
	b2Joint_WakeBodies(id);
	return true;
}

bool Box2DPhysicsServer2D::distance_joint_set_limits(const RID &p_joint, bool p_enabled, real_t p_lower, real_t p_upper) {
	auto *joint = _get_live_joint(p_joint);
	if (!joint || joint->get_type() != JOINT_TYPE_DAMPED_SPRING) { return false; }
	const b2JointId id = joint->get_joint_id();
	if (!std::isfinite(p_lower) || !std::isfinite(p_upper) || p_lower < 0 || p_lower > p_upper) { return false; }
	const float lower = b2ClampFloat(to_box2d(p_lower), B2_LINEAR_SLOP, B2_HUGE);
	const float upper = b2ClampFloat(to_box2d(p_upper), B2_LINEAR_SLOP, B2_HUGE);
	// Equal native limits switch Box2D to a rigid constraint at the rest length,
	// which can be unrelated to the requested limit. Reject before mutating the drive.
	if (p_enabled && lower >= upper) { return false; }
	b2DistanceJoint_SetLimits(id, lower, upper);
	b2DistanceJoint_EnableLimit(id, p_enabled);
	b2Joint_WakeBodies(id);
	return true;
}

bool Box2DPhysicsServer2D::distance_joint_set_spring_force_range(const RID &p_joint, real_t p_lower, real_t p_upper) {
	auto *joint = _get_live_joint(p_joint);
	if (!joint || joint->get_type() != JOINT_TYPE_DAMPED_SPRING) { return false; }
	const b2JointId id = joint->get_joint_id();
	if (!std::isfinite(p_lower) || !std::isfinite(p_upper) || p_lower > p_upper) { return false; }
	b2DistanceJoint_SetSpringForceRange(id, to_box2d(p_lower), to_box2d(p_upper));
	b2Joint_WakeBodies(id);
	return true;
}

bool Box2DPhysicsServer2D::distance_joint_enable_spring(const RID &p_joint, bool p_enabled) {
	auto *joint = _get_live_joint(p_joint);
	if (!joint || joint->get_type() != JOINT_TYPE_DAMPED_SPRING) { return false; }
	const b2JointId id = joint->get_joint_id();
	b2DistanceJoint_EnableSpring(id, p_enabled);
	b2Joint_WakeBodies(id);
	return true;
}

Dictionary Box2DPhysicsServer2D::pin_joint_get_drive(const RID &p_joint) const {
	auto *joint = _get_live_joint(p_joint);
	if (!joint || joint->get_type() != JOINT_TYPE_PIN) { return Dictionary(); }
	const b2JointId id = joint->get_joint_id();
	Dictionary result;
	result["angle"] = b2RevoluteJoint_GetCurrentAngle(id);
	result["speed"] = b2RevoluteJoint_GetCurrentSpeed(id);
	result["motor_enabled"] = b2RevoluteJoint_IsMotorEnabled(id);
	result["motor_speed"] = b2RevoluteJoint_GetTargetMotorSpeed(id);
	result["max_motor_torque"] = to_godot_squared(b2RevoluteJoint_GetMaxMotorTorque(id));
	result["motor_torque"] = to_godot_squared(b2RevoluteJoint_GetCurrentMotorTorque(id));
	result["spring_enabled"] = b2RevoluteJoint_IsSpringEnabled(id);
	result["target_angle"] = b2RevoluteJoint_GetTargetAngle(id);
	result["spring_hertz"] = b2RevoluteJoint_GetSpringHertz(id);
	result["spring_damping_ratio"] = b2RevoluteJoint_GetSpringDampingRatio(id);
	const float cap = b2RevoluteJoint_GetMaxSpringTorque(id);
	result["max_spring_torque"] = cap == FLT_MAX ? FLT_MAX : to_godot_squared(cap);
	result["limits_enabled"] = b2RevoluteJoint_IsLimitEnabled(id);
	result["lower_limit"] = b2RevoluteJoint_GetLowerLimit(id);
	result["upper_limit"] = b2RevoluteJoint_GetUpperLimit(id);
	return result;
}

Dictionary Box2DPhysicsServer2D::distance_joint_get_drive(const RID &p_joint) const {
	auto *joint = _get_live_joint(p_joint);
	if (!joint || joint->get_type() != JOINT_TYPE_DAMPED_SPRING) { return Dictionary(); }
	const b2JointId id = joint->get_joint_id();
	Dictionary result;
	float lower, upper;
	b2DistanceJoint_GetSpringForceRange(id, &lower, &upper);
	result["length"] = to_godot(b2DistanceJoint_GetCurrentLength(id));
	result["rest_length"] = to_godot(b2DistanceJoint_GetRestLength(id));
	result["spring_enabled"] = b2DistanceJoint_IsSpringEnabled(id);
	result["spring_hertz"] = b2DistanceJoint_GetSpringHertz(id);
	result["spring_damping_ratio"] = b2DistanceJoint_GetSpringDampingRatio(id);
	result["spring_force"] = to_godot(b2DistanceJoint_GetSpringForce(id));
	result["lower_spring_force"] = lower == -FLT_MAX ? -FLT_MAX : to_godot(lower);
	result["upper_spring_force"] = upper == FLT_MAX ? FLT_MAX : to_godot(upper);
	result["motor_enabled"] = b2DistanceJoint_IsMotorEnabled(id);
	result["motor_speed"] = to_godot(b2DistanceJoint_GetTargetMotorSpeed(id));
	result["max_motor_force"] = to_godot(b2DistanceJoint_GetMaxMotorForce(id));
	result["motor_force"] = to_godot(b2DistanceJoint_GetCurrentMotorForce(id));
	result["limits_enabled"] = b2DistanceJoint_IsLimitEnabled(id);
	result["lower_limit"] = to_godot(b2DistanceJoint_GetLowerLimit(id));
	result["upper_limit"] = to_godot(b2DistanceJoint_GetUpperLimit(id));
	return result;
}

bool Box2DPhysicsServer2D::joint_make_prismatic(const RID &p_joint, const Vector2 &p_anchor, const Vector2 &p_axis, const RID &p_body_a, const RID &p_body_b) {
	return _make_native_joint(b2_prismaticJoint, p_joint, p_anchor, p_axis, p_body_a, p_body_b);
}

bool Box2DPhysicsServer2D::joint_make_weld(const RID &p_joint, const Vector2 &p_anchor, const RID &p_body_a, const RID &p_body_b) {
	return _make_native_joint(b2_weldJoint, p_joint, p_anchor, Vector2(1, 0), p_body_a, p_body_b);
}

bool Box2DPhysicsServer2D::_make_native_joint(b2JointType p_type, const RID &p_joint, const Vector2 &p_anchor, const Vector2 &p_axis, const RID &p_body_a, const RID &p_body_b, const Box2DPogoSettings *p_pogo) {
	if (!box2d_is_main_thread()) { return false; }
	auto *old_joint = joint_owner.get_or_null(p_joint);
	if (!old_joint || (old_joint->has_joint_id() && old_joint->get_space()->is_locked())) { return false; }
	const b2Vec2 anchor = to_box2d(p_anchor);
	const b2Vec2 axis = b2Normalize({ float(p_axis.x), float(p_axis.y) });
	if (!b2IsValidVec2(anchor) || !b2IsNormalized(axis)) { return false; }

	auto *body_a = p_body_a.is_valid() ? body_owner.get_or_null(p_body_a) : nullptr;
	auto *body_b = p_body_b.is_valid() ? body_owner.get_or_null(p_body_b) : nullptr;
	if (body_a == body_b || (p_body_a.is_valid() && !body_a) || (p_body_b.is_valid() && !body_b)) { return false; }
	// With one endpoint the signed displacement always describes the moving body.
	if (!body_b) {
		body_b = body_a;
		body_a = nullptr;
	}
	auto *space = body_b->get_space();
	if (!space || space->is_locked() || !b2Body_IsValid(body_b->get_body_id()) ||
			(body_a && (body_a->get_space() != space || !b2Body_IsValid(body_a->get_body_id())))) { return false; }

	Box2DJoint2D *joint;
	switch (p_type) {
		case b2_moverJoint:
			joint = memnew(Box2DMoverJoint2D(body_a, body_b));
			break;
		case b2_pogoJoint:
			if (!p_pogo) { return false; }
			joint = memnew(Box2DPogoJoint2D(anchor, axis, *p_pogo, body_a, body_b));
			break;
		case b2_motionLockJoint:
			joint = memnew(Box2DMotionLockJoint2D(anchor, axis, body_a, body_b));
			break;
		case b2_motorJoint:
			joint = memnew(Box2DMotorJoint2D(anchor, body_a, body_b));
			break;
		case b2_prismaticJoint:
			joint = memnew(Box2DPrismaticJoint2D(anchor, axis, body_a, body_b));
			break;
		case b2_weldJoint:
			joint = memnew(Box2DWeldJoint2D(anchor, body_a, body_b));
			break;
		default:
			return false;
	}
	if (!joint->has_joint_id()) {
		memdelete(joint);
		return false;
	}
	joint->copy_settings_from(old_joint);
	joint_owner.replace(p_joint, joint);
	memdelete(old_joint);
	b2Joint_WakeBodies(joint->get_joint_id());
	return true;
}

b2JointId Box2DPhysicsServer2D::_get_native_joint(const RID &p_joint, b2JointType p_type) const {
	const auto *joint = _get_live_joint(p_joint);
	if (!joint) { return b2_nullJointId; }
	const b2JointId id = joint->get_joint_id();
	return b2Joint_GetType(id) == p_type ? id : b2_nullJointId;
}

bool Box2DPhysicsServer2D::joint_make_mover(const RID &p_joint, const RID &p_body_a, const RID &p_body_b) {
	return _make_native_joint(b2_moverJoint, p_joint, Vector2(), Vector2(1, 0), p_body_a, p_body_b);
}

bool Box2DPhysicsServer2D::mover_joint_set_velocity(const RID &p_joint, const Vector2 &p_velocity, const Vector2 &p_max_force) {
	const b2JointId id = _get_native_joint(p_joint, b2_moverJoint);
	const b2Vec2 velocity = to_box2d(p_velocity);
	const b2Vec2 force = to_box2d(p_max_force);
	if (B2_IS_NULL(id) || !b2IsValidVec2(velocity) || !b2IsValidVec2(force) || p_max_force.x < 0 || p_max_force.y < 0) { return false; }
	b2MoverJoint_SetLinearVelocity(id, velocity);
	b2MoverJoint_SetMaxVelocityForce(id, force);
	b2Joint_WakeBodies(id);
	return true;
}

Dictionary Box2DPhysicsServer2D::mover_joint_get_drive(const RID &p_joint) const {
	Dictionary result;
	const b2JointId id = _get_native_joint(p_joint, b2_moverJoint);
	if (B2_IS_NULL(id)) { return result; }
	result["velocity"] = to_godot(b2MoverJoint_GetLinearVelocity(id));
	result["max_force"] = to_godot(b2MoverJoint_GetMaxVelocityForce(id));
	result["current_velocity"] = to_godot(b2Sub(b2Body_GetLinearVelocity(b2Joint_GetBodyB(id)), b2Body_GetLinearVelocity(b2Joint_GetBodyA(id))));
	result["force"] = to_godot(b2Joint_GetConstraintForce(id));
	return result;
}

bool Box2DPhysicsServer2D::joint_make_pogo(const RID &p_joint, const RID &p_ground, const RID &p_body, const Vector2 &p_contact, const Vector2 &p_anchor, const Vector2 &p_axis, const Vector2 &p_normal, real_t p_rest_length, real_t p_hertz, real_t p_damping_ratio, real_t p_max_tension_force, real_t p_max_compression_force, real_t p_impulse, real_t p_speed) {
	if (!box2d_is_main_thread() || !p_body.is_valid()) { return false; }
	Box2DPogoSettings settings;
	settings.contact = to_box2d(p_contact);
	auto &def = settings.def;
	def.normal = to_box2d_normalized(p_normal);
	def.restLength = to_box2d(p_rest_length);
	def.hertz = p_hertz;
	def.dampingRatio = p_damping_ratio;
	def.maxTensionForce = to_box2d(p_max_tension_force);
	def.maxCompressionForce = to_box2d(p_max_compression_force);
	def.impulse = to_box2d(p_impulse);
	def.velocity = to_box2d(p_speed);
	if (!b2IsValidVec2(settings.contact) || !b2IsNormalized(def.normal) ||
			!b2IsValidFloat(def.restLength) || p_rest_length < 0 || !b2IsValidFloat(def.hertz) || p_hertz < 0 ||
			!b2IsValidFloat(def.dampingRatio) || p_damping_ratio < 0 ||
			!b2IsValidFloat(def.maxTensionForce) || p_max_tension_force < 0 ||
			!b2IsValidFloat(def.maxCompressionForce) || p_max_compression_force < 0 ||
			!b2IsValidFloat(def.impulse) || !b2IsValidFloat(def.velocity)) { return false; }
	if (def.hertz == 0) {
		def.impulse = 0;
		def.velocity = 0;
	}
	return _make_native_joint(b2_pogoJoint, p_joint, p_anchor, p_axis, p_ground, p_body, &settings);
}

bool Box2DPhysicsServer2D::pogo_joint_set_spring(const RID &p_joint, real_t p_rest_length, real_t p_hertz, real_t p_damping_ratio) {
	const b2JointId id = _get_native_joint(p_joint, b2_pogoJoint);
	if (B2_IS_NULL(id) || !b2IsValidFloat(p_rest_length) || p_rest_length < 0 ||
			!b2IsValidFloat(p_hertz) || p_hertz < 0 || !b2IsValidFloat(p_damping_ratio) || p_damping_ratio < 0) { return false; }
	b2PogoJoint_SetRestLength(id, to_box2d(p_rest_length));
	b2PogoJoint_SetSpringHertz(id, p_hertz);
	b2PogoJoint_SetSpringDampingRatio(id, p_damping_ratio);
	b2Joint_WakeBodies(id);
	return true;
}

Dictionary Box2DPhysicsServer2D::pogo_joint_get_drive(const RID &p_joint) const {
	Dictionary result;
	const b2JointId id = _get_native_joint(p_joint, b2_pogoJoint);
	if (B2_IS_NULL(id)) { return result; }
	const auto *joint = static_cast<const Box2DPogoJoint2D *>(b2Joint_GetUserData(id));
	result["normal"] = Vector2(joint->normal.x, joint->normal.y);
	result["max_tension_force"] = to_godot(joint->max_tension_force);
	result["max_compression_force"] = to_godot(joint->max_compression_force);
	result["length"] = to_godot(b2PogoJoint_GetCurrentLength(id));
	result["rest_length"] = to_godot(b2PogoJoint_GetRestLength(id));
	result["hertz"] = b2PogoJoint_GetSpringHertz(id);
	result["damping_ratio"] = b2PogoJoint_GetSpringDampingRatio(id);
	result["impulse"] = to_godot(b2PogoJoint_GetImpulse(id));
	result["speed"] = to_godot(b2PogoJoint_GetCurrentSpeed(id));
	result["force"] = to_godot(b2Joint_GetConstraintForce(id));
	return result;
}

bool Box2DPhysicsServer2D::joint_make_motion_lock(const RID &p_joint, const Vector2 &p_anchor, const Vector2 &p_axis, const RID &p_body_a, const RID &p_body_b, bool p_lock_x, bool p_lock_y, bool p_lock_rotation) {
	if (!_make_native_joint(b2_motionLockJoint, p_joint, p_anchor, p_axis, p_body_a, p_body_b)) { return false; }
	return motion_lock_joint_set_locks(p_joint, p_lock_x, p_lock_y, p_lock_rotation);
}

bool Box2DPhysicsServer2D::motion_lock_joint_set_locks(const RID &p_joint, bool p_lock_x, bool p_lock_y, bool p_lock_rotation) {
	const b2JointId id = _get_native_joint(p_joint, b2_motionLockJoint);
	if (B2_IS_NULL(id)) { return false; }
	b2MotionLockJoint_EnableLinearLock(id, 0, p_lock_x);
	b2MotionLockJoint_EnableLinearLock(id, 1, p_lock_y);
	b2MotionLockJoint_EnableAngularLock(id, p_lock_rotation);
	b2Joint_WakeBodies(id);
	return true;
}

Dictionary Box2DPhysicsServer2D::motion_lock_joint_get_state(const RID &p_joint) const {
	Dictionary result;
	const b2JointId id = _get_native_joint(p_joint, b2_motionLockJoint);
	if (B2_IS_NULL(id)) { return result; }
	const b2BodyId a = b2Joint_GetBodyA(id);
	const b2BodyId b = b2Joint_GetBodyB(id);
	const b2Transform frame_a = b2Joint_GetLocalFrameA(id);
	const b2Transform frame_b = b2Joint_GetLocalFrameB(id);
	const b2Rot rotation = b2MulRot(b2Body_GetRotation(a), frame_a.q);
	const b2Vec2 delta = b2SubPos(b2Body_GetWorldPoint(b, frame_b.p), b2Body_GetWorldPoint(a, frame_a.p));
	result["lock_x"] = b2MotionLockJoint_IsLinearLockEnabled(id, 0);
	result["lock_y"] = b2MotionLockJoint_IsLinearLockEnabled(id, 1);
	result["lock_rotation"] = b2MotionLockJoint_IsAngularLockEnabled(id);
	result["axis"] = Vector2(rotation.c, rotation.s);
	result["translation"] = to_godot(b2InvRotateVector(rotation, delta));
	result["angle"] = b2RelativeAngle(rotation, b2MulRot(b2Body_GetRotation(b), frame_b.q));
	return result;
}

bool Box2DPhysicsServer2D::joint_make_motor(const RID &p_joint, const Vector2 &p_anchor, const RID &p_body_a, const RID &p_body_b) {
	return _make_native_joint(b2_motorJoint, p_joint, p_anchor, Vector2(1, 0), p_body_a, p_body_b);
}

bool Box2DPhysicsServer2D::motor_joint_set_velocity(const RID &p_joint, const Vector2 &p_linear_velocity, real_t p_angular_velocity, real_t p_max_force, real_t p_max_torque) {
	const b2JointId id = _get_native_joint(p_joint, b2_motorJoint);
	const b2Vec2 velocity = to_box2d(p_linear_velocity);
	if (B2_IS_NULL(id) || !b2IsValidVec2(velocity) || !b2IsValidFloat(p_angular_velocity) ||
			!b2IsValidFloat(p_max_force) || p_max_force < 0 || !b2IsValidFloat(p_max_torque) || p_max_torque < 0) { return false; }
	b2MotorJoint_SetLinearVelocity(id, velocity);
	b2MotorJoint_SetAngularVelocity(id, p_angular_velocity);
	b2MotorJoint_SetMaxVelocityForce(id, to_box2d(p_max_force));
	b2MotorJoint_SetMaxVelocityTorque(id, to_box2d_squared(p_max_torque));
	b2Joint_WakeBodies(id);
	return true;
}

bool Box2DPhysicsServer2D::motor_joint_set_target(const RID &p_joint, const Vector2 &p_position, real_t p_angle) {
	const b2JointId id = _get_native_joint(p_joint, b2_motorJoint);
	const b2Vec2 position = to_box2d(p_position);
	if (B2_IS_NULL(id) || !b2IsValidVec2(position) || !b2IsValidFloat(p_angle)) { return false; }
	const b2BodyId reference = b2Joint_GetBodyA(id);
	const b2Transform target = {
		b2Body_GetLocalPoint(reference, b2ToPos(position)),
		b2InvMulRot(b2Body_GetRotation(reference), b2MakeRot(std::remainder(float(p_angle), 2.0f * B2_PI)))
	};
	if (!b2IsValidTransform(target)) { return false; }
	b2Joint_SetLocalFrameA(id, target);
	b2Joint_WakeBodies(id);
	return true;
}

bool Box2DPhysicsServer2D::motor_joint_set_spring(const RID &p_joint, real_t p_linear_hertz, real_t p_linear_damping_ratio, real_t p_max_force, real_t p_angular_hertz, real_t p_angular_damping_ratio, real_t p_max_torque) {
	const b2JointId id = _get_native_joint(p_joint, b2_motorJoint);
	if (B2_IS_NULL(id) || !b2IsValidFloat(p_linear_hertz) || p_linear_hertz < 0 ||
			!b2IsValidFloat(p_linear_damping_ratio) || p_linear_damping_ratio < 0 ||
			!b2IsValidFloat(p_angular_hertz) || p_angular_hertz < 0 ||
			!b2IsValidFloat(p_angular_damping_ratio) || p_angular_damping_ratio < 0 ||
			!b2IsValidFloat(p_max_force) || p_max_force < 0 || !b2IsValidFloat(p_max_torque) || p_max_torque < 0) { return false; }
	b2MotorJoint_SetLinearHertz(id, p_linear_hertz);
	b2MotorJoint_SetLinearDampingRatio(id, p_linear_damping_ratio);
	b2MotorJoint_SetMaxSpringForce(id, to_box2d(p_max_force));
	b2MotorJoint_SetAngularHertz(id, p_angular_hertz);
	b2MotorJoint_SetAngularDampingRatio(id, p_angular_damping_ratio);
	b2MotorJoint_SetMaxSpringTorque(id, to_box2d_squared(p_max_torque));
	b2Joint_WakeBodies(id);
	return true;
}

Dictionary Box2DPhysicsServer2D::motor_joint_get_drive(const RID &p_joint) const {
	Dictionary result;
	const b2JointId id = _get_native_joint(p_joint, b2_motorJoint);
	if (B2_IS_NULL(id)) { return result; }
	const b2BodyId reference = b2Joint_GetBodyA(id);
	const b2BodyId driven = b2Joint_GetBodyB(id);
	const b2Transform target = b2Joint_GetLocalFrameA(id);
	const b2Transform anchor = b2Joint_GetLocalFrameB(id);
	result["target_position"] = to_godot(b2ToVec2(b2Body_GetWorldPoint(reference, target.p)));
	result["target_angle"] = b2Rot_GetAngle(b2MulRot(b2Body_GetRotation(reference), target.q));
	result["position"] = to_godot(b2ToVec2(b2Body_GetWorldPoint(driven, anchor.p)));
	result["angle"] = b2Rot_GetAngle(b2Body_GetRotation(driven));
	result["linear_velocity"] = to_godot(b2MotorJoint_GetLinearVelocity(id));
	result["angular_velocity"] = b2MotorJoint_GetAngularVelocity(id);
	result["max_velocity_force"] = to_godot(b2MotorJoint_GetMaxVelocityForce(id));
	result["max_velocity_torque"] = to_godot_squared(b2MotorJoint_GetMaxVelocityTorque(id));
	result["linear_hertz"] = b2MotorJoint_GetLinearHertz(id);
	result["linear_damping_ratio"] = b2MotorJoint_GetLinearDampingRatio(id);
	result["max_spring_force"] = to_godot(b2MotorJoint_GetMaxSpringForce(id));
	result["angular_hertz"] = b2MotorJoint_GetAngularHertz(id);
	result["angular_damping_ratio"] = b2MotorJoint_GetAngularDampingRatio(id);
	result["max_spring_torque"] = to_godot_squared(b2MotorJoint_GetMaxSpringTorque(id));
	return result;
}

bool Box2DPhysicsServer2D::weld_joint_set_tuning(const RID &p_joint, real_t p_linear_hertz, real_t p_linear_damping_ratio, real_t p_angular_hertz, real_t p_angular_damping_ratio) {
	const b2JointId id = _get_native_joint(p_joint, b2_weldJoint);
	if (B2_IS_NULL(id) || !b2IsValidFloat(p_linear_hertz) || p_linear_hertz < 0 ||
			!b2IsValidFloat(p_linear_damping_ratio) || p_linear_damping_ratio < 0 ||
			!b2IsValidFloat(p_angular_hertz) || p_angular_hertz < 0 ||
			!b2IsValidFloat(p_angular_damping_ratio) || p_angular_damping_ratio < 0) { return false; }
	b2WeldJoint_SetLinearHertz(id, p_linear_hertz);
	b2WeldJoint_SetLinearDampingRatio(id, p_linear_damping_ratio);
	b2WeldJoint_SetAngularHertz(id, p_angular_hertz);
	b2WeldJoint_SetAngularDampingRatio(id, p_angular_damping_ratio);
	b2Joint_WakeBodies(id);
	return true;
}

Dictionary Box2DPhysicsServer2D::weld_joint_get_tuning(const RID &p_joint) const {
	Dictionary result;
	const b2JointId id = _get_native_joint(p_joint, b2_weldJoint);
	if (B2_IS_NULL(id)) { return result; }
	result["linear_hertz"] = b2WeldJoint_GetLinearHertz(id);
	result["linear_damping_ratio"] = b2WeldJoint_GetLinearDampingRatio(id);
	result["angular_hertz"] = b2WeldJoint_GetAngularHertz(id);
	result["angular_damping_ratio"] = b2WeldJoint_GetAngularDampingRatio(id);
	return result;
}

bool Box2DPhysicsServer2D::prismatic_joint_set_motor(const RID &p_joint, bool p_enabled, real_t p_speed, real_t p_max_force) {
	const b2JointId id = _get_native_joint(p_joint, b2_prismaticJoint);
	if (B2_IS_NULL(id) || !b2IsValidFloat(p_speed) || !b2IsValidFloat(p_max_force) || p_max_force < 0) { return false; }
	b2PrismaticJoint_SetTargetMotorSpeed(id, to_box2d(p_speed));
	b2PrismaticJoint_SetMaxMotorForce(id, to_box2d(p_max_force));
	b2PrismaticJoint_EnableMotor(id, p_enabled);
	b2Joint_WakeBodies(id);
	return true;
}

bool Box2DPhysicsServer2D::prismatic_joint_set_limits(const RID &p_joint, bool p_enabled, real_t p_lower, real_t p_upper) {
	const b2JointId id = _get_native_joint(p_joint, b2_prismaticJoint);
	if (B2_IS_NULL(id) || !b2IsValidFloat(p_lower) || !b2IsValidFloat(p_upper) || p_lower > p_upper) { return false; }
	b2PrismaticJoint_SetLimits(id, to_box2d(p_lower), to_box2d(p_upper));
	b2PrismaticJoint_EnableLimit(id, p_enabled);
	b2Joint_WakeBodies(id);
	return true;
}

bool Box2DPhysicsServer2D::prismatic_joint_set_spring(const RID &p_joint, bool p_enabled, real_t p_target, real_t p_hertz, real_t p_damping_ratio) {
	const b2JointId id = _get_native_joint(p_joint, b2_prismaticJoint);
	if (B2_IS_NULL(id) || !b2IsValidFloat(p_target) || !b2IsValidFloat(p_hertz) || p_hertz < 0 ||
			!b2IsValidFloat(p_damping_ratio) || p_damping_ratio < 0) { return false; }
	b2PrismaticJoint_SetTargetTranslation(id, to_box2d(p_target));
	b2PrismaticJoint_SetSpringHertz(id, p_hertz);
	b2PrismaticJoint_SetSpringDampingRatio(id, p_damping_ratio);
	b2PrismaticJoint_EnableSpring(id, p_enabled);
	b2Joint_WakeBodies(id);
	return true;
}

Dictionary Box2DPhysicsServer2D::prismatic_joint_get_drive(const RID &p_joint) const {
	Dictionary result;
	const b2JointId id = _get_native_joint(p_joint, b2_prismaticJoint);
	if (B2_IS_NULL(id)) { return result; }
	result["translation"] = to_godot(b2PrismaticJoint_GetCurrentTranslation(id));
	result["speed"] = to_godot(b2PrismaticJoint_GetCurrentSpeed(id));
	result["motor_enabled"] = b2PrismaticJoint_IsMotorEnabled(id);
	result["motor_speed"] = to_godot(b2PrismaticJoint_GetTargetMotorSpeed(id));
	result["max_motor_force"] = to_godot(b2PrismaticJoint_GetMaxMotorForce(id));
	result["motor_force"] = to_godot(b2PrismaticJoint_GetCurrentMotorForce(id));
	result["spring_enabled"] = b2PrismaticJoint_IsSpringEnabled(id);
	result["target_translation"] = to_godot(b2PrismaticJoint_GetTargetTranslation(id));
	result["hertz"] = b2PrismaticJoint_GetSpringHertz(id);
	result["damping_ratio"] = b2PrismaticJoint_GetSpringDampingRatio(id);
	result["limits_enabled"] = b2PrismaticJoint_IsLimitEnabled(id);
	result["lower_limit"] = to_godot(b2PrismaticJoint_GetLowerLimit(id));
	result["upper_limit"] = to_godot(b2PrismaticJoint_GetUpperLimit(id));
	return result;
}

bool Box2DPhysicsServer2D::groove_joint_set_limits(const RID &p_joint, bool p_enabled, real_t p_lower, real_t p_upper) {
	const b2JointId id = _get_native_joint(p_joint, b2_wheelJoint);
	if (B2_IS_NULL(id) || !b2IsValidFloat(p_lower) || !b2IsValidFloat(p_upper) || p_lower > p_upper) { return false; }
	b2WheelJoint_SetLimits(id, to_box2d(p_lower), to_box2d(p_upper));
	b2WheelJoint_EnableLimit(id, p_enabled);
	b2Joint_WakeBodies(id);
	return true;
}

bool Box2DPhysicsServer2D::groove_joint_set_motor(const RID &p_joint, bool p_enabled, real_t p_speed, real_t p_max_torque) {
	auto *joint = _get_live_joint(p_joint);
	if (!joint || joint->get_type() != JOINT_TYPE_GROOVE || !std::isfinite(p_speed) || !std::isfinite(p_max_torque) || p_max_torque < 0) { return false; }
	const b2JointId id = joint->get_joint_id();
	b2WheelJoint_SetTargetMotorSpeed(id, p_speed);
	b2WheelJoint_SetMaxMotorTorque(id, to_box2d_squared(p_max_torque));
	b2WheelJoint_EnableMotor(id, p_enabled);
	b2Joint_WakeBodies(id);
	return true;
}

bool Box2DPhysicsServer2D::groove_joint_set_spring(const RID &p_joint, bool p_enabled, real_t p_hertz, real_t p_damping_ratio) {
	auto *joint = _get_live_joint(p_joint);
	if (!joint || joint->get_type() != JOINT_TYPE_GROOVE || !std::isfinite(p_hertz) || p_hertz < 0 || !std::isfinite(p_damping_ratio) || p_damping_ratio < 0) { return false; }
	const b2JointId id = joint->get_joint_id();
	b2WheelJoint_SetSpringHertz(id, p_hertz);
	b2WheelJoint_SetSpringDampingRatio(id, p_damping_ratio);
	b2WheelJoint_EnableSpring(id, p_enabled);
	b2Joint_WakeBodies(id);
	return true;
}

Dictionary Box2DPhysicsServer2D::groove_joint_get_drive(const RID &p_joint) const {
	Dictionary result;
	const auto *joint = _get_live_joint(p_joint);
	if (!joint || joint->get_type() != JOINT_TYPE_GROOVE) { return result; }
	const b2JointId id = joint->get_joint_id();
	result["motor_enabled"] = b2WheelJoint_IsMotorEnabled(id);
	result["speed"] = b2WheelJoint_GetTargetMotorSpeed(id);
	result["max_torque"] = to_godot_squared(b2WheelJoint_GetMaxMotorTorque(id));
	result["motor_torque"] = to_godot_squared(b2WheelJoint_GetCurrentMotorTorque(id));
	result["spring_enabled"] = b2WheelJoint_IsSpringEnabled(id);
	result["hertz"] = b2WheelJoint_GetSpringHertz(id);
	result["damping_ratio"] = b2WheelJoint_GetSpringDampingRatio(id);
	result["limits_enabled"] = b2WheelJoint_IsLimitEnabled(id);
	result["lower_limit"] = to_godot(b2WheelJoint_GetLowerLimit(id));
	result["upper_limit"] = to_godot(b2WheelJoint_GetUpperLimit(id));
	return result;
}

RID Box2DPhysicsServer2D::_joint_create() {
	Box2DJoint2D *joint = memnew(Box2DJoint2D);
	RID joint_rid = joint_owner.make_rid(joint);
	joint->set_rid(joint_rid);
	return joint_rid;
}

void Box2DPhysicsServer2D::_joint_clear(const RID &p_joint) {
	Box2DJoint2D *joint = joint_owner.get_or_null(p_joint);
	ERR_FAIL_NULL(joint);

	// Native-only joints use JOINT_TYPE_MAX but still have a space.
	if (joint->get_type() != JOINT_TYPE_MAX || joint->get_space()) {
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

	Box2DBody2D *body_b = p_body_b.is_valid() ? body_owner.get_or_null(p_body_b) : nullptr;
	ERR_FAIL_COND(p_body_b.is_valid() && !body_b);
	ERR_FAIL_COND(body_a == body_b || !p_anchor.is_finite());
	ERR_FAIL_COND(!body_a->in_space() || body_a->get_space()->is_locked());
	ERR_FAIL_COND(body_b && body_a->get_space() != body_b->get_space());

	Box2DJoint2D *new_joint = memnew(Box2DPinJoint2D(p_anchor, body_a, body_b));
	new_joint->copy_settings_from(old_joint);
	joint_owner.replace(p_joint, new_joint);

	memdelete(old_joint);
}

void Box2DPhysicsServer2D::_joint_make_groove(const RID &p_joint, const Vector2 &p_a_groove1, const Vector2 &p_a_groove2, const Vector2 &p_b_anchor, const RID &p_body_a, const RID &p_body_b) {
	Box2DJoint2D *old_joint = joint_owner.get_or_null(p_joint);
	ERR_FAIL_NULL(old_joint);

	Box2DBody2D *body_a = p_body_a.is_valid() ? body_owner.get_or_null(p_body_a) : nullptr;
	Box2DBody2D *body_b = p_body_b.is_valid() ? body_owner.get_or_null(p_body_b) : nullptr;
	ERR_FAIL_COND((p_body_a.is_valid() && !body_a) || (p_body_b.is_valid() && !body_b) || body_a == body_b);
	auto *space = (body_a ? body_a : body_b)->get_space();
	ERR_FAIL_COND(!space || space->is_locked() || (body_b && body_b->get_space() != space));
	ERR_FAIL_COND(!p_a_groove1.is_finite() || !p_a_groove2.is_finite() || !p_b_anchor.is_finite() || p_a_groove1.is_equal_approx(p_a_groove2));

	Box2DJoint2D *new_joint = memnew(Box2DGrooveJoint2D(p_a_groove1, p_a_groove2, p_b_anchor, body_a, body_b));
	new_joint->copy_settings_from(old_joint);
	joint_owner.replace(p_joint, new_joint);

	memdelete(old_joint);
}

void Box2DPhysicsServer2D::_joint_make_damped_spring(const RID &p_joint, const Vector2 &p_anchor_a, const Vector2 &p_anchor_b, const RID &p_body_a, const RID &p_body_b) {
	Box2DJoint2D *old_joint = joint_owner.get_or_null(p_joint);
	ERR_FAIL_NULL(old_joint);

	Box2DBody2D *body_a = p_body_a.is_valid() ? body_owner.get_or_null(p_body_a) : nullptr;
	Box2DBody2D *body_b = p_body_b.is_valid() ? body_owner.get_or_null(p_body_b) : nullptr;
	ERR_FAIL_COND((p_body_a.is_valid() && !body_a) || (p_body_b.is_valid() && !body_b) || body_a == body_b);
	auto *space = (body_a ? body_a : body_b)->get_space();
	ERR_FAIL_COND(!space || space->is_locked() || (body_b && body_b->get_space() != space));
	ERR_FAIL_COND(!p_anchor_a.is_finite() || !p_anchor_b.is_finite());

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
	ERR_FAIL_COND(joint->get_type() != JOINT_TYPE_PIN || !std::isfinite(p_value));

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
			pin_joint->set_softness(p_value);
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
			return pin_joint->get_softness();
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
	if (!box2d_is_main_thread()) { return; }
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
	if (!box2d_is_main_thread()) { return; }
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	b2World_EnableSleeping(space->get_world_id(), p_enabled);
}

bool Box2DPhysicsServer2D::space_is_sleeping_enabled(const RID &p_space) const {
	if (!box2d_is_main_thread()) { return {}; }
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, false);
	ERR_FAIL_COND_V(space->is_locked(), false);
	return b2World_IsSleepingEnabled(space->get_world_id());
}

void Box2DPhysicsServer2D::space_enable_continuous(const RID &p_space, bool p_enabled) {
	if (!box2d_is_main_thread()) { return; }
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	b2World_EnableContinuous(space->get_world_id(), p_enabled);
}

bool Box2DPhysicsServer2D::space_is_continuous_enabled(const RID &p_space) const {
	if (!box2d_is_main_thread()) { return {}; }
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, false);
	ERR_FAIL_COND_V(space->is_locked(), false);
	return b2World_IsContinuousEnabled(space->get_world_id());
}

void Box2DPhysicsServer2D::space_enable_warm_starting(const RID &p_space, bool p_enabled) {
	if (!box2d_is_main_thread()) { return; }
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	b2World_EnableWarmStarting(space->get_world_id(), p_enabled);
}

bool Box2DPhysicsServer2D::space_is_warm_starting_enabled(const RID &p_space) const {
	if (!box2d_is_main_thread()) { return {}; }
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, false);
	ERR_FAIL_COND_V(space->is_locked(), false);
	return b2World_IsWarmStartingEnabled(space->get_world_id());
}

bool Box2DPhysicsServer2D::space_set_restitution_iterations(const RID &p_space, int32_t p_iterations) {
	if (p_iterations < 0 || p_iterations > B2_MAX_RESTITUTION_ITERATIONS || !space_is_mutable(p_space)) { return false; }
	b2World_SetRestitutionIterations(space_owner.get_or_null(p_space)->get_world_id(), p_iterations);
	return true;
}

int32_t Box2DPhysicsServer2D::space_get_restitution_iterations(const RID &p_space) const {
	if (!space_is_mutable(p_space)) { return -1; }
	return b2World_GetRestitutionIterations(space_owner.get_or_null(p_space)->get_world_id());
}

bool Box2DPhysicsServer2D::space_enable_restitution_propagation(const RID &p_space, bool p_enabled) {
	if (!space_is_mutable(p_space)) { return false; }
	b2World_EnableRestitutionPropagation(space_owner.get_or_null(p_space)->get_world_id(), p_enabled);
	return true;
}

bool Box2DPhysicsServer2D::space_is_restitution_propagation_enabled(const RID &p_space) const {
	return space_is_mutable(p_space) && b2World_IsRestitutionPropagationEnabled(space_owner.get_or_null(p_space)->get_world_id());
}

Variant Box2DPhysicsServer2D::space_get_bounds(const RID &p_space) const {
	if (!space_is_mutable(p_space)) { return Variant(); }
	const b2AABB bounds = b2World_GetBounds(space_owner.get_or_null(p_space)->get_world_id());
	const Vector2 origin = to_godot(bounds.lowerBound);
	return Rect2(origin, to_godot(bounds.upperBound) - origin);
}

void Box2DPhysicsServer2D::space_set_restitution_threshold(const RID &p_space, real_t p_value) {
	if (!box2d_is_main_thread()) { return; }
	ERR_FAIL_COND(!std::isfinite(p_value) || p_value < 0);
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	b2World_SetRestitutionThreshold(space->get_world_id(), to_box2d(p_value));
}

real_t Box2DPhysicsServer2D::space_get_restitution_threshold(const RID &p_space) const {
	if (!box2d_is_main_thread()) { return {}; }
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, 0);
	ERR_FAIL_COND_V(space->is_locked(), 0);
	return to_godot(b2World_GetRestitutionThreshold(space->get_world_id()));
}

void Box2DPhysicsServer2D::space_set_hit_event_threshold(const RID &p_space, real_t p_value) {
	if (!box2d_is_main_thread()) { return; }
	ERR_FAIL_COND(!std::isfinite(p_value) || p_value < 0);
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	b2World_SetHitEventThreshold(space->get_world_id(), to_box2d(p_value));
}

real_t Box2DPhysicsServer2D::space_get_hit_event_threshold(const RID &p_space) const {
	if (!box2d_is_main_thread()) { return {}; }
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, 0);
	ERR_FAIL_COND_V(space->is_locked(), 0);
	return to_godot(b2World_GetHitEventThreshold(space->get_world_id()));
}

void Box2DPhysicsServer2D::space_set_maximum_linear_speed(const RID &p_space, real_t p_value) {
	if (!box2d_is_main_thread()) { return; }
	ERR_FAIL_COND(!std::isfinite(p_value) || p_value <= 0);
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	b2World_SetMaxLinearSpeed(space->get_world_id(), to_box2d(p_value));
}

real_t Box2DPhysicsServer2D::space_get_maximum_linear_speed(const RID &p_space) const {
	if (!box2d_is_main_thread()) { return {}; }
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, 0);
	ERR_FAIL_COND_V(space->is_locked(), 0);
	return to_godot(b2World_GetMaxLinearSpeed(space->get_world_id()));
}

Dictionary Box2DPhysicsServer2D::space_get_max_capacity(const RID &p_space) const {
	if (!space_is_mutable(p_space)) { return {}; }
	const b2Capacity data = b2World_GetMaxCapacity(space_owner.get_or_null(p_space)->get_world_id());
	Dictionary result;
	result["staticShapeCount"] = data.staticShapeCount;
	result["dynamicShapeCount"] = data.dynamicShapeCount;
	result["staticBodyCount"] = data.staticBodyCount;
	result["dynamicBodyCount"] = data.dynamicBodyCount;
	result["contactCount"] = data.contactCount;
	result["arenaByteCount"] = data.arenaByteCount;
	return result;
}

int Box2DPhysicsServer2D::space_get_worker_count(const RID &p_space) const {
	if (!space_is_mutable(p_space)) { return 0; }
	return b2World_GetWorkerCount(space_owner.get_or_null(p_space)->get_world_id());
}

bool Box2DPhysicsServer2D::space_set_worker_count(const RID &p_space, int32_t p_count) {
	if (p_count < 1 || p_count > B2_MAX_WORKERS || !space_is_mutable(p_space)) { return false; }
	const b2WorldId world = space_owner.get_or_null(p_space)->get_world_id();
	b2World_SetWorkerCount(world, p_count);
	return b2World_GetWorkerCount(world) == p_count;
}

Variant Box2DPhysicsServer2D::space_get_state_hash(const RID &p_space) const {
	if (!space_is_mutable(p_space)) { return {}; }
	return b2World_GetStateHash(space_owner.get_or_null(p_space)->get_world_id());
}

static bool box2d_lookup_material_pair(uint64_t a, uint64_t b, float *friction, float *restitution, void *context) {
	const auto &pairs = static_cast<const Box2DSpace2D *>(context)->material_pairs;
	auto it = pairs.find(Box2DSpace2D::pair_key(a, b));
	if (it == pairs.end()) { return false; }
	*friction = it->second.x;
	*restitution = it->second.y;
	return true;
}

bool Box2DPhysicsServer2D::space_set_material_pair(const RID &p_space, uint64_t p_material_a, uint64_t p_material_b, real_t p_friction, real_t p_restitution) {
	if (!space_is_mutable(p_space) || !b2IsValidFloat(p_friction) || p_friction < 0 ||
			!b2IsValidFloat(p_restitution) || p_restitution < 0) { return false; }
	auto *space = space_owner.get_or_null(p_space);
	// Pair overrides are host-side state outside the native recording stream.
	space->stop_recording();
	if (!b2World_SetMaterialPairCallback(space->get_world_id(), box2d_lookup_material_pair, space)) { return false; }
	space->material_pairs[Box2DSpace2D::pair_key(p_material_a, p_material_b)] = Vector2(p_friction, p_restitution);
	return true;
}

Variant Box2DPhysicsServer2D::space_get_material_pair(const RID &p_space, uint64_t p_material_a, uint64_t p_material_b) const {
	if (!space_is_mutable(p_space)) { return Variant(); }
	const auto &pairs = space_owner.get_or_null(p_space)->material_pairs;
	auto it = pairs.find(Box2DSpace2D::pair_key(p_material_a, p_material_b));
	return it == pairs.end() ? Variant() : Variant(it->second);
}

bool Box2DPhysicsServer2D::space_clear_material_pair(const RID &p_space, uint64_t p_material_a, uint64_t p_material_b) {
	if (!space_is_mutable(p_space)) { return false; }
	// Keep the callback installed to restore the usual mixing rules on recycled contacts.
	auto *space = space_owner.get_or_null(p_space);
	auto it = space->material_pairs.find(Box2DSpace2D::pair_key(p_material_a, p_material_b));
	if (it == space->material_pairs.end()) { return false; }
	space->stop_recording();
	space->material_pairs.erase(it);
	return true;
}

bool Box2DPhysicsServer2D::space_start_recording(const RID &p_space) {
	if (!space_is_mutable(p_space)) { return false; }
	return space_owner.get_or_null(p_space)->start_recording();
}

bool Box2DPhysicsServer2D::space_stop_recording(const RID &p_space) {
	if (!space_is_mutable(p_space)) { return false; }
	return space_owner.get_or_null(p_space)->stop_recording();
}

bool Box2DPhysicsServer2D::space_clear_recording(const RID &p_space) {
	if (!space_is_mutable(p_space)) { return false; }
	return space_owner.get_or_null(p_space)->clear_recording();
}

bool Box2DPhysicsServer2D::space_replay_seek(const RID &p_space, int64_t p_frame) {
	if (!space_is_mutable(p_space)) { return false; }
	return space_owner.get_or_null(p_space)->replay_seek(p_frame);
}

bool Box2DPhysicsServer2D::space_replay_step(const RID &p_space) {
	if (!space_is_mutable(p_space)) { return false; }
	return space_owner.get_or_null(p_space)->replay_step();
}

bool Box2DPhysicsServer2D::space_replay_restart(const RID &p_space) {
	if (!space_is_mutable(p_space)) { return false; }
	return space_owner.get_or_null(p_space)->replay_restart();
}

Dictionary Box2DPhysicsServer2D::space_get_recording_info(const RID &p_space) const {
	if (!space_is_mutable(p_space)) { return {}; }
	return space_owner.get_or_null(p_space)->get_recording_info();
}

Dictionary Box2DPhysicsServer2D::space_get_replay_query(const RID &p_space, int64_t p_index) const {
	if (!space_is_mutable(p_space)) { return {}; }
	return space_owner.get_or_null(p_space)->get_replay_query(p_index);
}

Dictionary Box2DPhysicsServer2D::space_get_replay_query_hit(const RID &p_space, int64_t p_index, int64_t p_hit) const {
	if (!space_is_mutable(p_space)) { return {}; }
	return space_owner.get_or_null(p_space)->get_replay_query_hit(p_index, p_hit);
}

Variant Box2DPhysicsServer2D::space_get_replay_body_transform(const RID &p_space, int64_t p_index) const {
	if (!space_is_mutable(p_space)) { return {}; }
	return space_owner.get_or_null(p_space)->get_replay_body_transform(p_index);
}

Dictionary Box2DPhysicsServer2D::space_get_profile(const RID &p_space) const {
	if (!space_is_mutable(p_space)) { return {}; }
	const auto *space = space_owner.get_or_null(p_space);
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
	if (!space_is_mutable(p_space)) { return {}; }
	const auto *space = space_owner.get_or_null(p_space);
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
	result["enqueueCount"] = data.enqueueCount;
	result["awakeContactCount"] = data.awakeContactCount;
	result["recycledContactCount"] = data.recycledContactCount;
	PackedInt32Array colors;
	for (int count : data.colorCounts) {
		colors.push_back(count);
	}
	result["colorCounts"] = colors;
	result["awakeBodyCount"] = b2World_GetAwakeBodyCount(space->get_world_id());
	return result;
}

void Box2DPhysicsServer2D::space_set_substeps(const RID &p_space, int32_t p_value) {
	if (!box2d_is_main_thread()) { return; }
	ERR_FAIL_COND(p_value < 1 || p_value > 64);
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	space->set_substeps(p_value);
}

int32_t Box2DPhysicsServer2D::space_get_substeps(const RID &p_space) const {
	if (!box2d_is_main_thread()) { return {}; }
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, int32_t());
	ERR_FAIL_COND_V(space->is_locked(), int32_t());
	return space->get_substeps();
}

void Box2DPhysicsServer2D::space_set_contact_tuning(const RID &p_space, const Vector3 &p_value) {
	if (!box2d_is_main_thread()) { return; }
	ERR_FAIL_COND(!p_value.is_finite() || p_value.x < 0 || p_value.y < 0 || p_value.z < 0);
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	space->set_contact_tuning(p_value);
}

Vector3 Box2DPhysicsServer2D::space_get_contact_tuning(const RID &p_space) const {
	if (!box2d_is_main_thread()) { return {}; }
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, Vector3());
	ERR_FAIL_COND_V(space->is_locked(), Vector3());
	return space->get_contact_tuning();
}

void Box2DPhysicsServer2D::space_set_joint_tuning(const RID &p_space, const Vector2 &p_value) {
	if (!box2d_is_main_thread()) { return; }
	ERR_FAIL_COND(!p_value.is_finite() || p_value.x < 0 || p_value.y < 0);
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	space->set_joint_tuning(p_value);
}

Vector2 Box2DPhysicsServer2D::space_get_joint_tuning(const RID &p_space) const {
	if (!box2d_is_main_thread()) { return {}; }
	Box2DSpace2D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, Vector2());
	ERR_FAIL_COND_V(space->is_locked(), Vector2());
	return space->get_joint_tuning();
}

bool Box2DPhysicsServer2D::space_is_mutable(const RID &p_space) const {
	if (!box2d_is_main_thread()) { return false; }
	const Box2DSpace2D *space = space_owner.get_or_null(p_space);
	return space && !space->is_locked();
}

const LocalVector<b2ShapeId> *Box2DPhysicsServer2D::_get_query_shapes(const RID &p_object, uint64_t p_generation, bool p_include_areas) const {
	if (!box2d_is_main_thread()) { return nullptr; }
	Box2DCollisionObject2D *object = body_owner.get_or_null(p_object);
	if (!object && p_include_areas) { object = area_owner.get_or_null(p_object); }
	if (!object || !object->get_space() || object->get_space()->is_locked()) { return nullptr; }
	const b2BodyId id = object->get_body_id();
	if (!b2Body_IsValid(id) || !b2Body_IsEnabled(id)) { return nullptr; }
	const auto *shapes = object->get_enabled_shape_ids(p_generation);
	if (!shapes || shapes->is_empty()) { return nullptr; }
	for (const b2ShapeId shape : *shapes) {
		if (!b2Shape_IsValid(shape) || !B2_ID_EQUALS(b2Shape_GetBody(shape), id)) { return nullptr; }
	}
	return shapes;
}

Array Box2DPhysicsServer2D::body_get_contact_manifolds(const RID &p_body, uint64_t p_generation, int32_t p_max_results) const {
	if (!box2d_is_main_thread() || p_max_results < 1 || p_max_results > 4096) { return {}; }
	const auto *body = body_owner.get_or_null(p_body);
	if (!body || !body->get_space() || body->get_space()->is_locked()) { return {}; }
	const b2BodyId id = body->get_body_id();
	if (!b2Body_IsValid(id) || !b2Body_IsEnabled(id)) { return {}; }

	// The body's capacity also bounds every fixture query. Query individual fixtures
	// before applying the result limit so unrelated attachments cannot hide a hit.
	const int capacity = MIN(b2Body_GetContactCapacity(id), p_max_results);
	if (capacity == 0) { return {}; }
	LocalVector<b2ContactData> data;
	data.resize(capacity);
	int count = 0;
	if (p_generation == 0) {
		count = b2Body_GetContactData(id, data.ptr(), capacity);
	} else {
		const auto *shapes = _get_query_shapes(p_body, p_generation);
		if (!shapes) { return {}; }
		for (const b2ShapeId fixture : *shapes) {
			count += b2Shape_GetContactData(fixture, data.ptr() + count, capacity - count);
			if (count == capacity) { break; }
		}
	}

	Array result;
	for (int i = 0; i < count; ++i) {
		const b2ContactData &contact = data[i];
		const auto *a = static_cast<const Box2DShapeInstance *>(b2Shape_GetUserData(contact.shapeIdA));
		const auto *b = static_cast<const Box2DShapeInstance *>(b2Shape_GetUserData(contact.shapeIdB));
		if (!a || !b || !a->get_collision_object() || !b->get_collision_object()) { continue; }
		const b2Manifold &manifold = contact.manifold;
		const b2Pos center_a = b2Body_GetWorldCenter(b2Shape_GetBody(contact.shapeIdA));
		const b2Pos center_b = b2Body_GetWorldCenter(b2Shape_GetBody(contact.shapeIdB));
		Dictionary item;
		item["contact_id"] = Box2DSpace2D::contact_key(contact.contactId);
		item["body_a"] = a->get_collision_object()->get_rid();
		item["generation_a"] = a->get_generation();
		item["material_a"] = b2Shape_GetUserMaterial(contact.shapeIdA);
		item["body_b"] = b->get_collision_object()->get_rid();
		item["generation_b"] = b->get_generation();
		item["material_b"] = b2Shape_GetUserMaterial(contact.shapeIdB);
		item["normal"] = to_godot_normalized(manifold.normal);
		item["rolling_impulse"] = to_godot_squared(manifold.rollingImpulse);
		Array points;
		for (int j = 0; j < manifold.pointCount; ++j) {
			const b2ManifoldPoint &point = manifold.points[j];
			Dictionary sample;
			sample["id"] = point.id;
			sample["persisted"] = point.persisted;
			sample["anchor_a"] = to_godot(b2OffsetPos(center_a, point.anchorA));
			sample["anchor_b"] = to_godot(b2OffsetPos(center_b, point.anchorB));
			sample["separation"] = to_godot(point.separation);
			sample["normal_impulse"] = to_godot(point.normalImpulse);
			sample["tangent_impulse"] = to_godot(point.tangentImpulse);
			sample["total_normal_impulse"] = to_godot(point.totalNormalImpulse);
			points.push_back(sample);
		}
		item["points"] = points;
		result.push_back(item);
	}
	return result;
}

Dictionary Box2DPhysicsServer2D::body_get_shape_geometry(const RID &p_body, uint64_t p_generation) const {
	const auto *shapes = _get_query_shapes(p_body, p_generation);
	if (!shapes) { return {}; }

	// Accumulate mass about the combined centroid using the parallel axis theorem.
	Rect2 bounds;
	bool first = true;
	double mass = 0, center_x = 0, center_y = 0, inertia = 0;
	for (const b2ShapeId shape : *shapes) {
		if (b2Shape_GetType(shape) == b2_halfSpaceShape) { return {}; }
		const b2AABB box = b2Shape_GetBounds(shape);
		const Vector2 lower = to_godot(box.lowerBound);
		const Rect2 piece(lower, to_godot(box.upperBound) - lower);
		bounds = first ? piece : bounds.merge(piece);
		first = false;

		const b2MassData data = b2Shape_ComputeMassData(shape);
		if (data.mass <= 0) { continue; }
		const double dx = data.center.x - center_x;
		const double dy = data.center.y - center_y;
		const double weight = data.mass / (mass + data.mass);
		inertia += data.rotationalInertia + mass * weight * (dx * dx + dy * dy);
		center_x += weight * dx;
		center_y += weight * dy;
		mass += data.mass;
	}
	Dictionary result;
	result["bounds"] = bounds;
	result["mass"] = mass;
	result["center"] = Vector2(center_x, center_y) * BOX2D_PIXELS_PER_METER;
	result["inertia"] = inertia * BOX2D_PIXELS_PER_METER * BOX2D_PIXELS_PER_METER;
	result["piece_count"] = int(shapes->size());
	return result;
}

Dictionary Box2DPhysicsServer2D::body_query_shape_point(const RID &p_body, uint64_t p_generation, const Vector2 &p_point) const {
	if (!box2d_is_main_thread() || !body_owner.owns(p_body)) { return {}; }
	return object_query_shape_point(p_body, p_generation, p_point);
}

Dictionary Box2DPhysicsServer2D::object_query_shape_point(const RID &p_object, uint64_t p_generation, const Vector2 &p_point) const {
	const auto *shapes = _get_query_shapes(p_object, p_generation, true);
	if (!shapes) { return {}; }
	const b2Vec2 point = to_box2d(p_point);
	if (!b2IsValidVec2(point)) { return {}; }

	bool inside = false;
	Vector2 closest;
	real_t distance = 0;
	bool found = false;
	for (const b2ShapeId shape : *shapes) {
		if (b2Shape_TestPoint(shape, b2ToPos(point))) {
			inside = true;
			closest = p_point;
			distance = 0;
			break;
		}
		const Vector2 candidate = to_godot(b2ToVec2(b2Shape_GetClosestPoint(shape, b2ToPos(point))));
		const real_t separation = candidate.distance_to(p_point);
		if (!candidate.is_finite() || !Math::is_finite(separation)) { return {}; }
		if (!found || separation < distance) {
			found = true;
			closest = candidate;
			distance = separation;
		}
	}
	Dictionary result;
	result["inside"] = inside;
	result["closest_point"] = closest;
	result["distance"] = distance;
	return result;
}

Dictionary Box2DPhysicsServer2D::body_cast_shape_ray(const RID &p_body, uint64_t p_generation, const Vector2 &p_from, const Vector2 &p_to) const {
	if (!box2d_is_main_thread() || !body_owner.owns(p_body)) { return {}; }
	return object_cast_shape_ray(p_body, p_generation, p_from, p_to);
}

Dictionary Box2DPhysicsServer2D::object_cast_shape_ray(const RID &p_object, uint64_t p_generation, const Vector2 &p_from, const Vector2 &p_to) const {
	const auto *shapes = _get_query_shapes(p_object, p_generation, true);
	if (!shapes) { return {}; }
	const b2Vec2 origin = to_box2d(p_from);
	const b2Vec2 translation = to_box2d(p_to - p_from);
	const float length = b2Length(translation);
	if (!b2IsValidVec2(origin) || !b2IsValidFloat(length) || length == 0) { return {}; }

	b2WorldCastOutput nearest{};
	for (const b2ShapeId shape : *shapes) {
		const auto hit = b2Shape_CastRay(shape, b2ToPos(origin), translation);
		if (hit.hit && (!nearest.hit || hit.fraction < nearest.fraction)) {
			nearest = hit;
		}
	}
	if (!nearest.hit) { return {}; }
	Dictionary result;
	result["position"] = to_godot(b2ToVec2(nearest.point));
	result["normal"] = Vector2(nearest.normal.x, nearest.normal.y);
	result["fraction"] = nearest.fraction;
	return result;
}

const LocalVector<b2ShapeId> *Box2DPhysicsServer2D::_get_dynamic_shapes(const RID &p_body, uint64_t p_generation) const {
	const auto *shapes = _get_query_shapes(p_body, p_generation);
	if (!shapes) { return nullptr; }
	const auto *body = body_owner.get_or_null(p_body);
	if (body->get_space()->get_last_step() <= 0 || b2Body_GetType(body->get_body_id()) != b2_dynamicBody) { return nullptr; }
	// Validate all pieces of a compound attachment before applying any forces.
	for (const b2ShapeId shape : *shapes) {
		const b2ShapeType type = b2Shape_GetType(shape);
		if (type != b2_circleShape && type != b2_capsuleShape && type != b2_polygonShape) { return nullptr; }
	}
	return shapes;
}

bool Box2DPhysicsServer2D::body_apply_shape_wind(const RID &p_body, uint64_t p_generation, const Vector2 &p_wind, real_t p_drag, real_t p_lift, bool p_wake) {
	const b2Vec2 wind = to_box2d(p_wind);
	if (!b2IsValidVec2(wind) || !b2IsValidFloat(p_drag) || p_drag < 0 || !b2IsValidFloat(p_lift)) { return false; }
	const auto *shapes = _get_dynamic_shapes(p_body, p_generation);
	if (!shapes) { return false; }
	for (const b2ShapeId shape : *shapes) {
		b2Shape_ApplyWind(shape, wind, p_drag, p_lift, p_wake);
	}
	return true;
}

bool Box2DPhysicsServer2D::body_apply_shape_buoyancy(const RID &p_body, uint64_t p_generation, const Vector2 &p_water_normal, const Vector2 &p_water_position, real_t p_density, const Vector2 &p_water_velocity, real_t p_linear_drag, real_t p_angular_drag, bool p_wake) {
	const b2Vec2 normal{ float(p_water_normal.x), float(p_water_normal.y) };
	const b2Pos position = to_box2d(p_water_position);
	const b2Vec2 velocity = to_box2d(p_water_velocity);
	if (!b2IsValidVec2(normal) || !b2IsNormalized(normal) || !b2IsValidPos(position) || !b2IsValidVec2(velocity)) { return false; }
	if (!b2IsValidFloat(p_density) || p_density < 0 || !b2IsValidFloat(p_linear_drag) || p_linear_drag < 0 || !b2IsValidFloat(p_angular_drag) || p_angular_drag < 0) { return false; }
	const auto *shapes = _get_dynamic_shapes(p_body, p_generation);
	if (!shapes) { return false; }
	for (const b2ShapeId shape : *shapes) {
		b2Shape_ApplyBuoyancy(shape, normal, position, p_density, velocity, p_linear_drag, p_angular_drag, p_wake);
	}
	return true;
}

uint64_t Box2DPhysicsServer2D::body_get_shape_generation(const RID &p_body, int32_t p_index) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	return body ? body->get_shape_generation(p_index) : 0;
}

bool Box2DPhysicsServer2D::body_is_shape_generation_valid(const RID &p_body, uint64_t p_generation) const {
	Box2DBody2D *body = body_owner.get_or_null(p_body);
	return body && body->find_shape_generation(p_generation) >= 0;
}

Box2DShapeInstance *Box2DPhysicsServer2D::_get_material_shape(const RID &p_body, uint64_t p_generation) const {
	if (!box2d_is_main_thread()) { return nullptr; }
	auto *body = body_owner.get_or_null(p_body);
	if (!body || (body->get_space() && body->get_space()->is_locked())) { return nullptr; }
	return body->get_shape_instance(p_generation);
}

bool Box2DPhysicsServer2D::body_set_shape_density(const RID &p_body, uint64_t p_generation, real_t p_density) {
	auto *shape = _get_material_shape(p_body, p_generation);
	if (!shape || !shape->supports_density() || !std::isfinite(p_density) ||
			(p_density != 0 && (p_density < 1e-9f || p_density > 1e9f))) { return false; }
	shape->set_density(float(p_density));
	return true;
}

bool Box2DPhysicsServer2D::body_set_shape_events(const RID &p_body, uint64_t p_generation, bool p_contacts, bool p_hits, bool p_sensors) {
	auto *shape = _get_material_shape(p_body, p_generation);
	if (!shape || shape->is_separation_ray()) { return false; }
	shape->set_events({ p_contacts, p_hits, p_sensors, true });
	return true;
}

bool Box2DPhysicsServer2D::body_reset_shape_events(const RID &p_body, uint64_t p_generation) {
	auto *shape = _get_material_shape(p_body, p_generation);
	if (!shape || shape->is_separation_ray()) { return false; }
	shape->set_events({});
	return true;
}

Dictionary Box2DPhysicsServer2D::body_get_shape_events(const RID &p_body, uint64_t p_generation) const {
	auto *shape = _get_material_shape(p_body, p_generation);
	if (!shape || shape->is_separation_ray()) { return {}; }
	const auto events = shape->get_events();
	Dictionary result;
	result["contacts"] = events.contacts;
	result["hits"] = events.hits;
	result["sensors"] = events.sensors;
	result["overridden"] = events.overridden;
	return result;
}

Dictionary Box2DPhysicsServer2D::body_get_shape_mass_data(const RID &p_body, uint64_t p_generation) const {
	auto *shape = _get_material_shape(p_body, p_generation);
	if (!shape || !shape->supports_density()) { return {}; }
	const Dictionary geometry = body_get_shape_geometry(p_body, p_generation);
	const bool live = !geometry.is_empty();
	Dictionary result;
	result["density"] = shape->get_density();
	result["live"] = live;
	result["mass"] = live ? geometry["mass"] : Variant(0.0);
	result["center"] = live ? geometry["center"] : Variant(Vector2());
	result["inertia"] = live ? geometry["inertia"] : Variant(0.0);
	return result;
}

bool Box2DPhysicsServer2D::body_set_shape_material(const RID &p_body, uint64_t p_generation, real_t p_friction, real_t p_restitution, real_t p_rolling_resistance, real_t p_tangent_speed, uint64_t p_material_id, uint32_t p_custom_color, int32_t p_segment) {
	auto *shape = _get_material_shape(p_body, p_generation);
	if (!shape || p_segment < -1 || p_segment >= shape->get_shape()->get_terrain_segment_count() ||
			!b2IsValidFloat(p_friction) || p_friction < 0 || !b2IsValidFloat(p_restitution) || p_restitution < 0 ||
			!b2IsValidFloat(p_rolling_resistance) || p_rolling_resistance < 0 || !b2IsValidFloat(p_tangent_speed)) { return false; }
	b2SurfaceMaterial material = b2DefaultSurfaceMaterial();
	material.friction = p_friction;
	material.restitution = p_restitution;
	material.rollingResistance = p_rolling_resistance;
	material.tangentSpeed = to_box2d(p_tangent_speed);
	material.userMaterialId = p_material_id;
	material.customColor = p_custom_color;
	if (p_segment >= 0) { shape->set_segment_material(p_segment, &material); }
	else { shape->set_material(material, true); }
	return true;
}

bool Box2DPhysicsServer2D::body_set_shape_conveyor_speed(const RID &p_body, uint64_t p_generation, real_t p_speed) {
	auto *shape = _get_material_shape(p_body, p_generation);
	if (!shape || !b2IsValidFloat(p_speed)) { return false; }
	auto material = shape->get_material();
	material.tangentSpeed = to_box2d(p_speed);
	shape->set_material(material, shape->has_material_override());
	return true;
}

bool Box2DPhysicsServer2D::body_reset_shape_material(const RID &p_body, uint64_t p_generation, int32_t p_segment) {
	auto *shape = _get_material_shape(p_body, p_generation);
	if (!shape || p_segment < -1 || p_segment >= shape->get_shape()->get_terrain_segment_count()) { return false; }
	if (p_segment >= 0) { shape->set_segment_material(p_segment, nullptr); }
	else { shape->set_material(b2SurfaceMaterial{}, false); }
	return true;
}

Dictionary Box2DPhysicsServer2D::body_get_shape_material(const RID &p_body, uint64_t p_generation, int32_t p_segment) const {
	auto *shape = _get_material_shape(p_body, p_generation);
	if (!shape || p_segment < -1 || p_segment >= shape->get_shape()->get_terrain_segment_count()) { return {}; }
	const auto material = shape->get_segment_material(p_segment);
	Dictionary result;
	result["overridden"] = p_segment >= 0 ? shape->has_segment_material(p_segment) : shape->has_material_override();
	result["friction"] = material.friction;
	result["restitution"] = material.restitution;
	result["rolling_resistance"] = material.rollingResistance;
	result["tangent_speed"] = to_godot(material.tangentSpeed);
	result["material_id"] = material.userMaterialId;
	result["custom_color"] = material.customColor;
	return result;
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

namespace {

bool matches_body(const Box2DSpace2D::ContactPair &p_pair, const RID &p_body) {
	return !p_body.is_valid() || p_pair.body_a == p_body || p_pair.body_b == p_body;
}

Dictionary contact_pair(const Box2DSpace2D::ContactPair &p_pair) {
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

Array Box2DPhysicsServer2D::space_get_sensor_events(const RID &p_space, const RID &p_object) const {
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

Array Box2DPhysicsServer2D::space_get_contact_events(const RID &p_space, const RID &p_body) const {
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

Array Box2DPhysicsServer2D::space_get_touching_pairs(const RID &p_space, const RID &p_body) const {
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

Array Box2DPhysicsServer2D::space_get_contact_hit_events(const RID &p_space) const {
	if (!box2d_is_main_thread()) { return {}; }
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

static Dictionary box2d_query_identity(const Box2DCollisionObject2D *p_object, const Box2DShapeInstance *p_shape, b2ShapeId p_id = b2_nullShapeId) {
	Dictionary result;
	result["segment_index"] = p_shape->terrain_index(p_id);
	result["rid"] = p_object->get_rid();
	result["collider_id"] = uint64_t(p_object->get_instance_id());
	result["shape"] = p_shape->get_index();
	result["generation"] = p_shape->get_generation();
	result["is_area"] = !p_object->is_body();
	return result;
}

Box2DShapeInstance *Box2DPhysicsServer2D::_get_filter_shape(const RID &p_object, uint64_t p_generation) const {
	if (!box2d_is_main_thread()) { return nullptr; }
	Box2DCollisionObject2D *object = body_owner.get_or_null(p_object);
	if (!object) { object = area_owner.get_or_null(p_object); }
	if (!object || (object->get_space() && object->get_space()->is_locked())) { return nullptr; }
	return object->get_shape_instance(p_generation);
}

bool Box2DPhysicsServer2D::object_set_shape_collision_filter(const RID &p_object, uint64_t p_generation, uint64_t p_category, uint64_t p_mask, int32_t p_group) {
	auto *shape = _get_filter_shape(p_object, p_generation);
	if (!shape) { return false; }
	shape->set_collision_filter(b2Filter{ p_category, p_mask, p_group }, true);
	return true;
}

bool Box2DPhysicsServer2D::object_reset_shape_collision_filter(const RID &p_object, uint64_t p_generation) {
	auto *shape = _get_filter_shape(p_object, p_generation);
	if (!shape) { return false; }
	shape->set_collision_filter(b2Filter{}, false);
	return true;
}

Dictionary Box2DPhysicsServer2D::object_get_shape_collision_filter(const RID &p_object, uint64_t p_generation) const {
	auto *shape = _get_filter_shape(p_object, p_generation);
	if (!shape) { return {}; }
	const b2Filter filter = shape->get_collision_filter();
	Dictionary result;
	result["category"] = filter.categoryBits;
	result["mask"] = filter.maskBits;
	result["group"] = filter.groupIndex;
	result["overridden"] = shape->has_filter_override();
	return result;
}

uint64_t Box2DPhysicsServer2D::object_get_shape_generation(const RID &p_object, int32_t p_index) const {
	if (!box2d_is_main_thread()) { return 0; }
	const Box2DCollisionObject2D *object = body_owner.get_or_null(p_object);
	if (!object) { object = area_owner.get_or_null(p_object); }
	if (!object || (object->get_space() && object->get_space()->is_locked())) { return 0; }
	return object->get_shape_generation(p_index);
}

Variant Box2DPhysicsServer2D::object_get_shape_aabb(const RID &p_object, uint64_t p_generation) const {
	const auto *shapes = _get_query_shapes(p_object, p_generation, true);
	if (!shapes) { return Variant(); }
	Rect2 bounds;
	bool first = true;
	for (const b2ShapeId shape : *shapes) {
		if (b2Shape_GetType(shape) == b2_halfSpaceShape) { return Variant(); }
		const b2AABB box = b2Shape_GetBounds(shape);
		const Vector2 lower = to_godot(box.lowerBound);
		const Rect2 piece(lower, to_godot(box.upperBound) - lower);
		bounds = first ? piece : bounds.merge(piece);
		first = false;
	}
	return bounds;
}

Array Box2DPhysicsServer2D::area_get_shape_overlaps(const RID &p_area, uint64_t p_generation, int32_t p_max_results) const {
	if (!box2d_is_main_thread() || p_max_results < 1 || p_max_results > 65536 || !area_owner.owns(p_area)) { return {}; }
	const auto *sensors = _get_query_shapes(p_area, p_generation, true);
	if (!sensors) { return {}; }

	Array result;
	HashSet<Box2DShapeInstance *> seen;
	LocalVector<b2ShapeId> visitors;
	for (const b2ShapeId sensor : *sensors) {
		const int capacity = b2Shape_GetSensorCapacity(sensor);
		if (capacity == 0) { continue; }
		// A compound attachment can overlap several sensor pieces. Fetch all
		// fixture IDs before limiting results to unique, live attachments.
		visitors.resize(capacity);
		const int count = b2Shape_GetSensorData(sensor, visitors.ptr(), capacity);
		for (int i = 0; i < count; ++i) {
			// The native snapshot can still reference shapes removed after the step.
			if (!b2Shape_IsValid(visitors[i])) { continue; }
			auto *shape = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(visitors[i]));
			if (!shape || seen.has(shape) || shape->is_separation_ray()) { continue; }
			const auto *object = shape->get_collision_object();
			if (!object || (object->is_area() && !object->as_area()->get_monitorable())) { continue; }
			seen.insert(shape);
			result.push_back(box2d_query_identity(object, shape));
			if (result.size() == p_max_results) { return result; }
		}
	}
	return result;
}

namespace {

constexpr int MAX_MOVER_PLANES = 4096;

bool valid_mover_vector(b2Vec2 p_value) {
	return b2IsValidVec2(p_value) && b2LengthSquared(p_value) < B2_HUGE * B2_HUGE;
}

bool make_mover(const Vector2 &p_origin, const Vector2 &p_center_a, const Vector2 &p_center_b, real_t p_radius, b2Capsule &r_capsule) {
	r_capsule = { to_box2d(p_center_a), to_box2d(p_center_b), to_box2d(p_radius) };
	return valid_mover_vector(to_box2d(p_origin)) && valid_mover_vector(r_capsule.center1) &&
			valid_mover_vector(r_capsule.center2) && b2Distance(r_capsule.center1, r_capsule.center2) >= B2_LINEAR_SLOP &&
			r_capsule.radius > 2.0f * B2_LINEAR_SLOP && r_capsule.radius < B2_HUGE;
}

struct MoverQuery2D {
	HashSet<const Box2DShapeInstance *> tested_hulls;
	b2Capsule capsule;
	HashSet<RID> excluded;
	Vector2 origin;
	int limit;
	Array hits;

	MoverQuery2D(const TypedArray<RID> &p_exclude, const Vector2 &p_origin, const b2Capsule &p_capsule, int p_limit) : capsule(p_capsule), origin(p_origin), limit(p_limit) {
		for (int i = 0; i < p_exclude.size(); ++i) {
			excluded.insert(p_exclude[i]);
		}
	}

	const Box2DShapeInstance *filter(b2ShapeId p_shape) const {
		const auto *shape = static_cast<const Box2DShapeInstance *>(b2Shape_GetUserData(p_shape));
		if (!shape || shape->is_separation_ray() || b2Shape_IsSensor(p_shape)) { return nullptr; }
		const auto *object = shape->get_collision_object();
		return object && object->is_body() && !excluded.has(object->get_rid()) ? shape : nullptr;
	}

	static bool accept(b2ShapeId p_shape, void *p_context) {
		return static_cast<MoverQuery2D *>(p_context)->filter(p_shape) != nullptr;
	}

	static bool collect(b2ShapeId p_shape, const b2PlaneResult *p_result, void *p_context) {
		auto &query = *static_cast<MoverQuery2D *>(p_context);
		const auto *shape = query.filter(p_shape);
		if (!shape || !p_result->hit) { return true; }
		b2Plane plane = p_result->plane;
		b2Vec2 point = p_result->point;
		const auto &hull = shape->get_convex_hull();
		if (!hull.is_empty()) {
			// A large convex attachment is a fan of native triangles. Resolve its outer hull
			// once so partition edges cannot consume result slots or multiply soft pushes.
			if (query.tested_hulls.has(shape)) { return true; }
			query.tested_hulls.insert(shape);
			const b2Transform transform = b2ToRelativeTransform(b2Body_GetTransform(b2Shape_GetBody(p_shape)), b2ToPos(to_box2d(query.origin)));
			const b2Vec2 centers[] = { b2InvTransformPoint(transform, query.capsule.center1), b2InvTransformPoint(transform, query.capsule.center2) };
			box2d_shape_pair::Contacts contacts;
			if (!box2d_shape_pair::collide({ hull.ptr(), int(hull.size()) }, b2Vec2_zero,
						{ centers, 2, query.capsule.radius }, b2Vec2_zero, contacts)) { return true; }
			point = b2TransformPoint(transform, contacts.points[0]);
			plane.normal = b2RotateVector(transform.q, contacts.normal);
			plane.offset = b2Dot(contacts.normal, b2Sub(contacts.points[0], contacts.points[1]));
		}
		// A degenerate deep overlap can have no usable separation normal.
		if (!b2IsNormalized(plane.normal) || !b2IsValidFloat(plane.offset)) { return true; }
		Dictionary hit = box2d_query_identity(shape->get_collision_object(), shape, p_shape);
		hit["point"] = query.origin + to_godot(point);
		hit["normal"] = Vector2(plane.normal.x, plane.normal.y);
		hit["offset"] = to_godot(plane.offset);
		hit["material_id"] = b2Shape_GetUserMaterial(p_shape);
		query.hits.push_back(hit);
		return query.hits.size() < query.limit;
	}
};

} // namespace

namespace {

bool valid_pose(const Transform2D &p_transform) {
	return p_transform.is_finite() && valid_mover_vector(to_box2d(p_transform.get_origin())) &&
			Math::is_equal_approx(p_transform[0].length_squared(), real_t(1)) &&
			Math::is_equal_approx(p_transform[1].length_squared(), real_t(1)) &&
			Math::is_zero_approx(p_transform[0].dot(p_transform[1])) && p_transform.determinant() > 0;
}

bool pose_query_target(const Box2DBody2D *p_body, const Transform2D &p_pose, uint64_t p_mask) {
	return p_body && p_body->get_space() && p_body->is_simulation_enabled() && p_mask != 0 && valid_pose(p_pose);
}

bool pose_probes(const Box2DShape2D *p_shape, const Transform2D &p_local, real_t p_margin, LocalVector<b2ShapeProxy> &r_probes) {
	if (!p_shape || !std::isfinite(p_margin) || p_margin < 0 || !valid_pose(p_local)) { return false; }
	switch (p_shape->get_type()) {
		case PhysicsServer2D::SHAPE_CIRCLE:
		case PhysicsServer2D::SHAPE_CAPSULE:
		case PhysicsServer2D::SHAPE_RECTANGLE:
		case PhysicsServer2D::SHAPE_CONVEX_POLYGON:
		case PhysicsServer2D::SHAPE_SEGMENT:
			break;
		default:
			return false;
	}
	LocalVector<Box2DShapePrimitive> primitives;
	if (!query_primitives(p_shape, p_local, primitives)) { return false; }
	for (const auto &piece : primitives) {
		b2ShapeProxy proxy = piece.get_proxy();
		proxy.radius += to_box2d(p_margin);
		if (!(proxy.radius >= 0 && proxy.radius < B2_HUGE)) { return false; }
		for (int i = 0; i < proxy.count; ++i) {
			if (!valid_mover_vector(proxy.points[i])) { return false; }
		}
		r_probes.push_back(proxy);
	}
	return !r_probes.is_empty();
}

b2CastOutput pose_ray(const Box2DShapePrimitive &p_target, const b2RayCastInput &p_ray) {
	switch (p_target.type) {
		case b2_circleShape: return b2CastRayCircle(&p_target.circle, &p_ray);
		case b2_capsuleShape: return b2CastRayCapsule(&p_target.capsule, &p_ray);
		case b2_polygonShape: return b2CastRayPolygon(&p_target.polygon, &p_ray);
		case b2_segmentShape: return b2CastRaySegment(&p_target.segment, &p_ray, false);
		case b2_chainSegmentShape: return b2CastRaySegment(&p_target.chain_segment.segment, &p_ray, true);
		case b2_halfSpaceShape: return b2HalfSpace_RayCast(p_target.half_space, &p_ray);
		default: return {};
	}
}

// The native fixture geometry already includes attachment offsets and the body's
// baked scale. Work in the requested rigid frame, never moving a broad-phase proxy.
Dictionary pose_cast(const Box2DBody2D *p_body, const Transform2D &p_pose, Vector2 p_from, Vector2 p_translation,
		real_t p_max_fraction, const LocalVector<b2ShapeProxy> &p_probes, bool p_can_encroach, uint64_t p_mask) {
	const Transform2D inverse = p_pose.inverse();
	const b2RayCastInput ray{ to_box2d(inverse.xform(p_from)), to_box2d(inverse.basis_xform(p_translation)), float(p_max_fraction) };
	if (!valid_mover_vector(ray.origin) || !valid_mover_vector(ray.translation) || b2LengthSquared(ray.translation) == 0 ||
			!(ray.maxFraction > 0 && p_max_fraction <= 1)) { return {}; }

	const Box2DShapeInstance *nearest = nullptr;
	b2ShapeId nearest_id = b2_nullShapeId;
	b2CastOutput hit{};
	uint64_t material = 0;
	for (const b2ShapeId id : BodyShapeRange(p_body->get_body_id())) {
		auto *shape = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(id));
		if (!shape || shape->is_separation_ray() || !(b2Shape_GetFilter(id).categoryBits & p_mask)) { continue; }
		const Box2DShapePrimitive target(id);
		auto consider = [&](const b2CastOutput &p_hit) {
			if (p_hit.hit && (!nearest || p_hit.fraction < hit.fraction)) {
				hit = p_hit;
				nearest = shape;
				nearest_id = id;
				material = b2Shape_GetUserMaterial(id);
			}
		};
		if (p_probes.is_empty()) {
			const auto &hull = shape->get_convex_hull();
			if (hull.is_empty()) {
				consider(pose_ray(target, ray));
			} else if (B2_ID_EQUALS(id, shape->get_shape_ids()[0])) {
				// A large polygon's internal partition edges must not produce ray hits.
				consider(box2d_shape_pair::ray_cast_hull(ray, hull.ptr(), hull.size()));
			}
		}
		for (const b2ShapeProxy &probe : p_probes) {
			if (target.type == b2_halfSpaceShape) {
				consider(b2HalfSpace_Cast(target.half_space, { probe.points, probe.count, probe.radius }, ray.translation, ray.maxFraction));
			} else {
				const b2ShapeCastPairInput input{ target.get_proxy(), probe, b2Transform_identity, ray.translation, ray.maxFraction, p_can_encroach };
				consider(b2CastShape(&input));
			}
		}
		if (nearest && hit.fraction == 0) { break; }
	}
	if (!nearest) { return {}; }
	Dictionary result = box2d_query_identity(p_body, nearest, nearest_id);
	result["position"] = p_pose.xform(to_godot(hit.point));
	result["normal"] = p_pose.basis_xform(Vector2(hit.normal.x, hit.normal.y));
	result["fraction"] = hit.fraction;
	result["iterations"] = hit.iterations;
	result["material_id"] = material;
	return result;
}

} // namespace

Dictionary Box2DPhysicsServer2D::body_cast_ray_at_pose(const RID &p_body, const Transform2D &p_pose, const Vector2 &p_from, const Vector2 &p_to, uint64_t p_mask, real_t p_max_fraction) const {
	const auto *body = _get_tunable_body(p_body);
	if (!pose_query_target(body, p_pose, p_mask)) { return {}; }
	return pose_cast(body, p_pose, p_from, p_to - p_from, p_max_fraction, {}, false, p_mask);
}

Dictionary Box2DPhysicsServer2D::body_cast_shape_at_pose(const RID &p_body, const Transform2D &p_pose, const RID &p_shape, const Transform2D &p_transform, const Vector2 &p_translation, uint64_t p_mask, real_t p_margin, real_t p_max_fraction, bool p_can_encroach) const {
	const auto *body = _get_tunable_body(p_body);
	if (!pose_query_target(body, p_pose, p_mask) || !valid_pose(p_transform)) { return {}; }
	LocalVector<b2ShapeProxy> probes;
	if (!pose_probes(shape_owner.get_or_null(p_shape), p_pose.inverse() * p_transform, p_margin, probes)) { return {}; }
	return pose_cast(body, p_pose, p_transform.get_origin(), p_translation, p_max_fraction, probes, p_can_encroach, p_mask);
}

bool Box2DPhysicsServer2D::body_overlaps_shape_at_pose(const RID &p_body, const Transform2D &p_pose, const RID &p_shape, const Transform2D &p_transform, uint64_t p_mask, real_t p_margin) const {
	const auto *body = _get_tunable_body(p_body);
	if (!pose_query_target(body, p_pose, p_mask) || !valid_pose(p_transform)) { return false; }
	LocalVector<b2ShapeProxy> probes;
	if (!pose_probes(shape_owner.get_or_null(p_shape), p_pose.inverse() * p_transform, p_margin, probes)) { return false; }
	for (const b2ShapeId id : BodyShapeRange(body->get_body_id())) {
		auto *shape = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(id));
		if (!shape || shape->is_separation_ray() || !(b2Shape_GetFilter(id).categoryBits & p_mask)) { continue; }
		const Box2DShapePrimitive target(id);
		for (const b2ShapeProxy &probe : probes) {
			if (target.type == b2_halfSpaceShape) {
				box2d_shape_pair::Contacts contacts;
				if (box2d_shape_pair::half_space_contacts(target.half_space, probe, b2Vec2_zero, contacts)) { return true; }
			} else {
				const b2DistanceInput input{ target.get_proxy(), probe, b2Transform_identity, true };
				b2SimplexCache cache{};
				if (b2ComputeShapeDistance(&input, &cache, nullptr, 0).distance == 0) { return true; }
			}
		}
	}
	return false;
}

real_t Box2DPhysicsServer2D::space_cast_mover(const RID &p_space, const Vector2 &p_origin, const Vector2 &p_center_a, const Vector2 &p_center_b, real_t p_radius, const Vector2 &p_translation, uint64_t p_mask, const TypedArray<RID> &p_exclude) const {
	if (!space_is_mutable(p_space)) { return -1; }
	b2Capsule capsule;
	const b2Vec2 translation = to_box2d(p_translation);
	if (!valid_mover_vector(translation) || !make_mover(p_origin, p_center_a, p_center_b, p_radius, capsule)) { return -1; }
	if (!p_mask || b2LengthSquared(translation) == 0) { return 1; }
	MoverQuery2D query(p_exclude, p_origin, capsule, 0);
	return b2World_CastMoverFiltered(space_owner.get_or_null(p_space)->get_world_id(), b2ToPos(to_box2d(p_origin)), &capsule,
			translation, b2QueryFilter{ UINT64_MAX, p_mask, true }, MoverQuery2D::accept, &query);
}

Array Box2DPhysicsServer2D::space_collide_mover(const RID &p_space, const Vector2 &p_origin, const Vector2 &p_center_a, const Vector2 &p_center_b, real_t p_radius, uint64_t p_mask, const TypedArray<RID> &p_exclude, int32_t p_max_results) const {
	b2Capsule capsule;
	if (!space_is_mutable(p_space) || !p_mask || p_max_results < 1 || p_max_results > MAX_MOVER_PLANES ||
			!make_mover(p_origin, p_center_a, p_center_b, p_radius, capsule)) { return {}; }
	MoverQuery2D query(p_exclude, p_origin, capsule, p_max_results);
	b2World_CollideMover(space_owner.get_or_null(p_space)->get_world_id(), b2ToPos(to_box2d(p_origin)), &capsule,
			b2QueryFilter{ UINT64_MAX, p_mask, true }, MoverQuery2D::collect, &query);
	return query.hits;
}

Dictionary Box2DPhysicsServer2D::mover_solve_planes(const Vector2 &p_target_delta, const Vector2 &p_velocity, const PackedVector3Array &p_planes, const PackedFloat32Array &p_push_limits, const PackedByteArray &p_clip_velocity) const {
	if (!box2d_is_main_thread() || p_planes.size() > MAX_MOVER_PLANES || p_planes.size() != p_push_limits.size() ||
			p_planes.size() != p_clip_velocity.size() || !valid_mover_vector(to_box2d(p_target_delta)) ||
			!valid_mover_vector(to_box2d(p_velocity))) { return {}; }
	const int count = p_planes.size();
	LocalVector<b2CollisionPlane> planes;
	planes.resize(count);
	for (int i = 0; i < count; ++i) {
		const Vector3 plane = p_planes[i];
		const b2Vec2 normal = { float(plane.x), float(plane.y) };
		const float offset = to_box2d(plane.z);
		const float limit = p_push_limits[i];
		if (!plane.is_finite() || !b2IsNormalized(normal) || Math::abs(offset) >= B2_HUGE ||
				!b2IsValidFloat(limit) || limit < 0) { return {}; }
		planes[i] = { { normal, offset }, limit == FLT_MAX ? FLT_MAX : to_box2d(limit), 0, p_clip_velocity[i] != 0 };
	}
	const auto result = b2SolvePlanes(to_box2d(p_target_delta), planes.ptr(), count);
	const auto velocity = b2ClipVector(to_box2d(p_velocity), planes.ptr(), count);
	PackedFloat32Array pushes;
	pushes.resize(count);
	for (int i = 0; i < count; ++i) {
		pushes.set(i, to_godot(planes[i].push));
	}
	Dictionary response;
	response["delta"] = count == 0 ? p_target_delta : to_godot(result.delta);
	response["velocity"] = count == 0 ? p_velocity : to_godot(velocity);
	response["pushes"] = pushes;
	response["iterations"] = result.iterationCount;
	return response;
}

Array Box2DPhysicsServer2D::space_intersect_point64(const RID &p_space, const Vector2 &p_position, uint64_t p_mask, bool p_bodies, bool p_areas, const TypedArray<RID> &p_exclude, int32_t p_max_results) const {
	if (!box2d_is_main_thread()) { return {}; }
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
	for (const auto &hit : hits) { result.push_back(box2d_query_identity(hit.object, hit.shape, hit.shape_id)); }
	return result;
}

Dictionary Box2DPhysicsServer2D::space_intersect_ray64(const RID &p_space, const Vector2 &p_from, const Vector2 &p_to, uint64_t p_mask, bool p_bodies, bool p_areas, const TypedArray<RID> &p_exclude, bool p_hit_from_inside) const {
	if (!box2d_is_main_thread()) { return {}; }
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
			result = box2d_query_identity(overlaps[0].object, overlaps[0].shape, overlaps[0].shape_id);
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
	result = box2d_query_identity(hit.object, hit.shape, hit.shape_id);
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
	if (!box2d_is_main_thread()) { return {}; }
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
		result.push_back(box2d_query_identity(hit.object, hit.shape, hit.shape_id));
		if (result.size() == p_max_results) { break; }
	}
	return result;
}

static Array box2d_sorted_cast_hits(LocalVector<CastHit> &p_hits, int32_t p_limit, bool p_static_only) {
	Array result;
	if (p_hits.is_empty()) { return result; }
	// Box2D traverses by tree, not distance. Break ties by stable attachment identity.
	std::sort(p_hits.ptr(), p_hits.ptr() + p_hits.size(), [](const CastHit &a, const CastHit &b) {
		if (a.fraction != b.fraction) { return a.fraction < b.fraction; }
		if (a.object != b.object) { return a.object->get_rid().get_id() < b.object->get_rid().get_id(); }
		return a.shape->get_generation() < b.shape->get_generation();
	});
	HashSet<Box2DShapeInstance *> reported;
	for (const auto &hit : p_hits) {
		if (p_static_only && (!hit.object->is_body() || !hit.object->is_static() ||
				hit.shape->get_shape()->get_type() == PhysicsServer2D::SHAPE_WORLD_BOUNDARY)) { continue; }
		if (reported.has(hit.shape)) { continue; }
		reported.insert(hit.shape);
		Dictionary entry = box2d_query_identity(hit.object, hit.shape, hit.shape_id);
		entry["position"] = hit.point;
		entry["normal"] = hit.normal;
		entry["fraction"] = hit.fraction;
		entry["material_id"] = hit.shape->get_segment_material(hit.shape->terrain_index(hit.shape_id)).userMaterialId;
		result.push_back(entry);
		if (result.size() == p_limit) { break; }
	}
	return result;
}

Array Box2DPhysicsServer2D::space_intersect_ray_all64(const RID &p_space, const Vector2 &p_from, const Vector2 &p_to, uint64_t p_mask, bool p_bodies, bool p_areas, const TypedArray<RID> &p_exclude, int32_t p_max_results, bool p_static_tree_only) const {
	if (!space_is_mutable(p_space) || !p_mask || p_max_results < 1 || p_max_results > 65536 ||
			!valid_mover_vector(to_box2d(p_from)) || !valid_mover_vector(to_box2d(p_to)) ||
			!valid_mover_vector(to_box2d(p_to - p_from)) || p_from == p_to) { return {}; }
	ArrayQueryFilter filter(p_exclude, b2QueryFilter{ UINT64_MAX, p_mask, true }, p_bodies, p_areas && !p_static_tree_only);
	LocalVector<CastHit> hits;
	CastQueryCollector collector(INT_MAX, filter, false, hits);
	collector.ignore_initial_overlaps = true;
	box2d_cast_ray(space_owner.get_or_null(p_space)->get_world_id(), to_box2d(p_from), to_box2d(p_to - p_from),
			filter.box2d_filter, cast_callback, &collector);
	return box2d_sorted_cast_hits(hits, p_max_results, p_static_tree_only);
}

Array Box2DPhysicsServer2D::space_cast_shape_all64(const RID &p_space, const Ref<PhysicsShapeQueryParameters2D> &p_parameters, uint64_t p_mask, int32_t p_max_results, bool p_static_tree_only) const {
	if (!space_is_mutable(p_space) || !p_mask || p_max_results < 1 || p_max_results > 65536 ||
			!box2d_valid_query_parameters(p_parameters) || !valid_mover_vector(to_box2d(p_parameters->get_motion())) ||
			!valid_mover_vector(to_box2d(p_parameters->get_transform().get_origin())) ||
			p_parameters->get_motion() == Vector2() || to_box2d(p_parameters->get_margin()) >= B2_HUGE) { return {}; }
	const auto *shape = shape_owner.get_or_null(p_parameters->get_shape_rid());
	if (!shape) { return {}; }
	switch (shape->get_type()) {
		case PhysicsServer2D::SHAPE_CIRCLE:
		case PhysicsServer2D::SHAPE_CAPSULE:
		case PhysicsServer2D::SHAPE_RECTANGLE:
		case PhysicsServer2D::SHAPE_CONVEX_POLYGON:
		case PhysicsServer2D::SHAPE_SEGMENT:
			break;
		default:
			return {};
	}
	ArrayQueryFilter filter(p_parameters->get_exclude(), b2QueryFilter{ UINT64_MAX, p_mask, true },
			p_parameters->is_collide_with_bodies_enabled(), p_parameters->is_collide_with_areas_enabled() && !p_static_tree_only);
	CastQuery query(filter);
	query.world = space_owner.get_or_null(p_space)->get_world_id();
	query.max_results = INT_MAX;
	query.translation = p_parameters->get_motion();
	query.margin = p_parameters->get_margin();
	query.find_nearest = false;
	query.ignore_intial_overlaps = true;
	LocalVector<CastHit> hits;
	shape->cast(query, p_parameters->get_transform(), hits);
	return box2d_sorted_cast_hits(hits, p_max_results, p_static_tree_only);
}

Array Box2DPhysicsServer2D::space_cast_shape64(const RID &p_space, const Ref<PhysicsShapeQueryParameters2D> &p_parameters, uint64_t p_mask, int32_t p_max_results) const {
	if (!box2d_is_main_thread()) { return {}; }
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
	query.max_results = p_max_results == 1 ? 1 : INT_MAX;
	query.translation = p_parameters->get_motion();
	query.margin = p_parameters->get_margin();
	query.find_nearest = p_max_results == 1;
	LocalVector<CastHit> hits;
	shape->cast(query, p_parameters->get_transform(), hits);
	return box2d_sorted_cast_hits(hits, p_max_results, false);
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

Box2DBody2D *Box2DPhysicsServer2D::_get_tunable_body(const RID &p_body) const {
	if (!box2d_is_main_thread()) { return nullptr; }
	auto *body = body_owner.get_or_null(p_body);
	if (!body || (body->get_space() && (body->get_space()->is_locked() || !b2Body_IsValid(body->get_body_id())))) { return nullptr; }
	return body;
}

bool Box2DPhysicsServer2D::body_set_collision_tuning(const RID &p_body, real_t p_safety_factor, bool p_allow_fast_rotation, bool p_enable_contact_recycling) {
	if (!std::isfinite(float(p_safety_factor)) || p_safety_factor < 0) { return false; }
	auto *body = _get_tunable_body(p_body);
	if (!body) { return false; }
	body->set_collision_tuning(float(p_safety_factor), p_allow_fast_rotation, p_enable_contact_recycling);
	return true;
}

Dictionary Box2DPhysicsServer2D::body_get_collision_tuning(const RID &p_body) const {
	const auto *body = _get_tunable_body(p_body);
	if (!body) { return {}; }
	Dictionary result;
	result["safety_factor"] = body->get_safety_factor();
	result["allow_fast_rotation"] = body->is_fast_rotation_allowed();
	result["enable_contact_recycling"] = body->is_contact_recycling_enabled();
	result["bullet"] = body->in_space() ? b2Body_IsBullet(body->get_body_id()) : body->get_bullet();
	result["live"] = body->in_space();
	return result;
}

bool Box2DPhysicsServer2D::body_set_simulation_enabled(const RID &p_body, bool p_enabled) {
	auto *body = _get_tunable_body(p_body);
	if (!body) { return false; }
	body->set_simulation_enabled(p_enabled);
	return true;
}

Variant Box2DPhysicsServer2D::body_get_simulation_enabled(const RID &p_body) const {
	const auto *body = _get_tunable_body(p_body);
	if (!body) { return Variant(); }
	return body->in_space() ? b2Body_IsEnabled(body->get_body_id()) : body->is_simulation_enabled();
}

Array Box2DPhysicsServer2D::body_predict_trajectory(const RID &p_body, int32_t p_steps, real_t p_delta, const Vector2 &p_impulse, const Vector2 &p_offset, bool p_stop_on_contact) const {
	const auto *body = _get_tunable_body(p_body);
	if (!body || !body->is_dynamic() || !body->get_space() || !body->is_simulation_enabled() ||
			p_steps < 1 || p_steps > 600 || !(p_delta >= 0.00001f && p_delta <= 1) ||
			!valid_mover_vector(to_box2d(p_impulse)) || !valid_mover_vector(to_box2d(p_offset))) { return {}; }
	return body->get_space()->predict_trajectory(body->get_body_id(), p_steps, float(p_delta), to_box2d(p_impulse),
			to_box2d(p_offset), p_stop_on_contact, box2d_lookup_material_pair);
}

Dictionary Box2DPhysicsServer2D::body_get_motion_state(const RID &p_body) const {
	const auto *body = _get_tunable_body(p_body);
	if (!body || !body->get_space()) { return {}; }
	const b2BodyId id = body->get_body_id();
	const b2WorldTransform pose = b2Body_GetTransform(id);
	Dictionary result;
	result["transform"] = Transform2D(b2Rot_GetAngle(pose.q), to_godot(b2ToVec2(pose.p)));
	result["linear_velocity"] = to_godot(b2Body_GetLinearVelocity(id));
	result["angular_velocity"] = b2Body_GetAngularVelocity(id);
	result["local_center"] = to_godot(b2Body_GetLocalCenter(id));
	result["world_center"] = to_godot(b2ToVec2(b2Body_GetWorldCenter(id)));
	result["mass"] = b2Body_GetMass(id);
	result["inertia"] = to_godot_squared(b2Body_GetRotationalInertia(id));
	result["linear_damping"] = b2Body_GetLinearDamping(id);
	result["angular_damping"] = b2Body_GetAngularDamping(id);
	result["gravity_scale"] = b2Body_GetGravityScale(id);
	result["fixed_rotation"] = b2Body_IsFixedRotation(id);
	result["sleep_enabled"] = b2Body_IsSleepingEnabled(id);
	result["awake"] = b2Body_IsAwake(id);
	return result;
}

bool Box2DPhysicsServer2D::body_set_target_transform(const RID &p_body, const Transform2D &p_target, real_t p_time_step, bool p_wake) {
	const auto *body = _get_tunable_body(p_body);
	const float dt = float(p_time_step);
	if (!body || !body->get_space() || !valid_pose(p_target) || !b2IsValidFloat(dt) || dt <= 0) { return false; }
	const b2BodyId id = body->get_body_id();
	if (b2Body_GetType(id) == b2_staticBody || !b2Body_IsEnabled(id) || (!p_wake && !b2Body_IsAwake(id))) { return false; }

	// Guard the native reciprocal and center-of-mass velocity before modifying the body.
	const b2WorldTransform target = b2MakeWorldTransform(to_box2d(p_target));
	const b2WorldTransform frame{ target.p, b2Body_IsFixedRotation(id) ? b2Body_GetRotation(id) : target.q };
	const b2Vec2 delta = b2SubPos(b2TransformWorldPoint(frame, b2Body_GetLocalCenter(id)), b2Body_GetWorldCenter(id));
	if (!b2IsValidFloat(1.0f / dt) || !valid_mover_vector(b2MulSV(1.0f / dt, delta)) ||
			!b2IsValidFloat(b2RelativeAngle(b2Body_GetRotation(id), frame.q) / dt)) { return false; }
	b2Body_SetTargetTransform(id, target, dt, p_wake);
	// Box2D leaves a sleeping body asleep when the requested movement is below its threshold.
	return b2Body_IsAwake(id);
}

Variant Box2DPhysicsServer2D::body_get_point_velocity(const RID &p_body, const Vector2 &p_point, bool p_local) const {
	const auto *body = _get_tunable_body(p_body);
	const b2Vec2 point = to_box2d(p_point);
	if (!body || !body->get_space() || !valid_mover_vector(point)) { return {}; }
	const b2BodyId id = body->get_body_id();
	const b2Vec2 velocity = p_local ? b2Body_GetLocalPointVelocity(id, point) : b2Body_GetWorldPointVelocity(id, b2ToPos(point));
	return to_godot(velocity);
}

bool Box2DPhysicsServer2D::body_clear_forces(const RID &p_body) {
	const auto *body = _get_tunable_body(p_body);
	if (!body || !body->get_space() || b2Body_GetType(body->get_body_id()) != b2_dynamicBody) { return false; }
	// Persistent Godot forces are stored separately and reapplied at the start of each step.
	b2Body_ClearForces(body->get_body_id());
	return true;
}

Dictionary Box2DPhysicsServer2D::body_get_motion_bounds(const RID &p_body) const {
	const auto *body = _get_tunable_body(p_body);
	if (!body || !body->in_space()) { return {}; }
	const auto id = body->get_body_id();
	if (!b2Body_IsEnabled(id) || b2Body_GetType(id) == b2_staticBody || b2Body_GetShapeCount(id) == 0 || b2Body_GetMinExtent(id) >= B2_HUGE) {
		return {};
	}
	for (const b2ShapeId shape : BodyShapeRange(id)) {
		if (b2Shape_GetType(shape) == b2_halfSpaceShape) { return {}; }
	}
	const b2AABB bounds = b2Body_ComputeBounds(id);
	const Vector2 origin = to_godot(bounds.lowerBound);
	Dictionary result;
	result["bounds"] = Rect2(origin, to_godot(bounds.upperBound) - origin);
	result["world_center"] = to_godot(b2Body_GetWorldCenter(id));
	result["min_extent"] = to_godot(b2Body_GetMinExtent(id));
	result["max_extent"] = to_godot(b2Body_GetMaxExtent(id));
	result["max_extent_origin"] = to_godot(b2Body_GetMaxExtentFromOrigin(id));
	return result;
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

bool Box2DPhysicsServer2D::body_set_ignore_speculative_contacts(const RID &p_body, bool p_enabled) {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return false; }
	auto *body = body_owner.get_or_null(p_body);
	if (!body || (body->get_space() && body->get_space()->is_locked())) { return false; }
	body->set_ignore_speculative_contacts(p_enabled);
	return true;
}

int32_t Box2DPhysicsServer2D::body_get_ignore_speculative_contacts(const RID &p_body) const {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return -1; }
	const auto *body = body_owner.get_or_null(p_body);
	return body && (!body->get_space() || !body->get_space()->is_locked()) ? int32_t(body->get_ignore_speculative_contacts()) : -1;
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
