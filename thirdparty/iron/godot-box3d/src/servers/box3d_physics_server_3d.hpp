#pragma once

#include "../containers/rid_owner.hpp"

#include <box3d/id.h>

#include <godot_cpp/classes/physics_direct_body_state3d.hpp>
#include <godot_cpp/classes/physics_shape_query_parameters3d.hpp>
#include <godot_cpp/classes/physics_direct_space_state3d.hpp>
#include <godot_cpp/classes/physics_server3d_extension.hpp>
#include <godot_cpp/classes/physics_server3d_rendering_server_handler.hpp>

using namespace godot;

class Box3DAreaImpl3D;
class Box3DBodyImpl3D;
class Box3DSoftBodyImpl3D;
class Box3DJointImpl3D;
class Box3DShapeImpl3D;
class Box3DShapedObjectImpl3D;
class Box3DSpace3D;

// Entry point for every PhysicsServer3D virtual. Owns all RID registries and drives
// _step()/_flush_queries() across every active Box3DSpace3D.
class Box3DPhysicsServer3D final : public PhysicsServer3DExtension {
	GDCLASS(Box3DPhysicsServer3D, PhysicsServer3DExtension)

public:
	void space_enable_sleeping(const RID &p_space, bool p_enabled);
	bool space_is_sleeping_enabled(const RID &p_space) const;
	void space_enable_continuous(const RID &p_space, bool p_enabled);
	bool space_is_continuous_enabled(const RID &p_space) const;
	void space_enable_warm_starting(const RID &p_space, bool p_enabled);
	bool space_is_warm_starting_enabled(const RID &p_space) const;
	bool space_set_restitution_iterations(const RID &p_space, int64_t p_iterations);
	int32_t space_get_restitution_iterations(const RID &p_space) const;
	bool space_enable_restitution_propagation(const RID &p_space, bool p_enabled);
	bool space_is_restitution_propagation_enabled(const RID &p_space) const;
	bool space_set_isotropic_inertia_tolerance(const RID &p_space, real_t p_tolerance);
	real_t space_get_isotropic_inertia_tolerance(const RID &p_space) const;
	bool space_start_recording(const RID &p_space);
	bool space_stop_recording(const RID &p_space);
	bool space_clear_recording(const RID &p_space);
	bool space_replay_seek(const RID &p_space, int32_t p_frame);
	bool space_replay_step(const RID &p_space);
	bool space_replay_restart(const RID &p_space);
	Dictionary space_get_recording_info(const RID &p_space) const;
	Dictionary space_get_replay_query(const RID &p_space, int32_t p_index) const;
	Dictionary space_get_replay_query_hit(const RID &p_space, int32_t p_index, int32_t p_hit) const;
	Variant space_get_replay_body_transform(const RID &p_space, int32_t p_index) const;
	Variant space_get_bounds(const RID &p_space) const;
	void space_set_restitution_threshold(const RID &p_space, real_t p_value);
	real_t space_get_restitution_threshold(const RID &p_space) const;
	void space_set_maximum_linear_speed(const RID &p_space, real_t p_value);
	real_t space_get_maximum_linear_speed(const RID &p_space) const;
	void space_set_substeps(const RID &p_space, int32_t p_value);
	int32_t space_get_substeps(const RID &p_space) const;
	void space_set_contact_tuning(const RID &p_space, const Vector3 &p_value);
	Vector3 space_get_contact_tuning(const RID &p_space) const;
	bool space_set_material_pair(const RID &p_space, uint64_t p_material_a, uint64_t p_material_b, real_t p_friction, real_t p_restitution);
	Variant space_get_material_pair(const RID &p_space, uint64_t p_material_a, uint64_t p_material_b) const;
	bool space_clear_material_pair(const RID &p_space, uint64_t p_material_a, uint64_t p_material_b);
	Dictionary space_get_profile(const RID &p_space) const;
	Dictionary space_get_counters(const RID &p_space) const;
	Dictionary space_get_max_capacity(const RID &p_space) const;
	int space_get_worker_count(const RID &p_space) const;
	bool space_set_worker_count(const RID &p_space, int32_t p_count);
	bool space_is_mutable(const RID &p_space) const;
	bool space_set_sleep_thresholds(const RID &p_space, real_t p_linear, real_t p_angular);
	Vector2 space_get_sleep_thresholds(const RID &p_space) const;
	bool body_set_simulation_enabled(const RID &p_body, bool p_enabled);
	Variant body_get_simulation_enabled(const RID &p_body) const;
	bool body_set_collision_tuning(const RID &p_body, real_t p_safety_factor, bool p_allow_fast_rotation, bool p_enable_contact_recycling);
	Dictionary body_get_collision_tuning(const RID &p_body) const;
	Dictionary body_get_motion_state(const RID &p_body) const;
	bool body_set_target_transform(const RID &p_body, const Transform3D &p_target, real_t p_time_step, bool p_wake);
	Variant body_get_point_velocity(const RID &p_body, const Vector3 &p_point, bool p_local) const;
	bool body_clear_forces(const RID &p_body);
	Dictionary body_get_motion_bounds(const RID &p_body) const;
	Array body_get_contact_manifolds(const RID &p_body, uint64_t p_generation, int32_t p_max_results) const;
	bool body_set_sleep_threshold(const RID &p_body, real_t p_value);
	real_t body_get_sleep_threshold(const RID &p_body) const;
	bool body_set_use_world_sleep_thresholds(const RID &p_body, bool p_enabled);
	int32_t body_get_use_world_sleep_thresholds(const RID &p_body) const;
	bool space_set_allowed_penetration(const RID &p_space, real_t p_distance);
	real_t space_get_allowed_penetration(const RID &p_space) const;
	bool space_set_time_to_sleep(const RID &p_space, real_t p_seconds);
	real_t space_get_time_to_sleep(const RID &p_space) const;
	bool space_set_execution_mode(const RID &p_space, int32_t p_mode);
	int32_t space_get_execution_mode(const RID &p_space) const;
	uint64_t space_get_last_step_thread_id(const RID &p_space) const;

	bool body_apply_shape_wind(const RID &p_body, uint64_t p_generation, const Vector3 &p_wind, real_t p_drag, real_t p_lift, bool p_wake);
	bool body_apply_shape_buoyancy(const RID &p_body, uint64_t p_generation, const Vector3 &p_water_normal, const Vector3 &p_water_position, real_t p_density, const Vector3 &p_water_velocity, real_t p_linear_drag, real_t p_angular_drag, bool p_wake);
	uint64_t body_get_shape_generation(const RID &p_body, int32_t p_index) const;
	bool body_is_shape_generation_valid(const RID &p_body, uint64_t p_generation) const;
	bool body_set_mesh_material_slots(const RID &p_body, uint64_t p_generation, const PackedByteArray &p_slots);
	Variant body_get_mesh_material_slots(const RID &p_body, uint64_t p_generation) const;
	bool body_set_shape_surface_material(const RID &p_body, uint64_t p_generation, real_t p_friction, real_t p_restitution, real_t p_rolling_resistance, const Vector3 &p_tangent_velocity, uint64_t p_user_material_id, int64_t p_custom_color, int32_t p_slot);
	bool body_clear_shape_surface_material(const RID &p_body, uint64_t p_generation, int32_t p_slot);
	bool body_set_shape_events(const RID &p_body, uint64_t p_generation, bool p_contacts, bool p_hits, bool p_sensors);
	bool body_reset_shape_events(const RID &p_body, uint64_t p_generation);
	Dictionary body_get_shape_events(const RID &p_body, uint64_t p_generation) const;
	Dictionary body_get_shape_mass_data(const RID &p_body, uint64_t p_generation) const;
	bool body_set_shape_density(const RID &p_body, uint64_t p_generation, real_t p_density);
	Dictionary body_get_shape_surface_material(const RID &p_body, uint64_t p_generation, int32_t p_slot) const;
	bool object_set_shape_collision_filter(const RID &p_object, uint64_t p_generation, uint64_t p_category, uint64_t p_mask, int32_t p_group);
	bool object_reset_shape_collision_filter(const RID &p_object, uint64_t p_generation);
	Dictionary object_get_shape_collision_filter(const RID &p_object, uint64_t p_generation) const;
	uint64_t object_get_shape_generation(const RID &p_object, int32_t p_index) const;
	Variant object_get_shape_aabb(const RID &p_object, uint64_t p_generation) const;
	Dictionary object_cast_shape_ray(const RID &p_object, uint64_t p_generation, const Vector3 &p_from, const Vector3 &p_to) const;
	Dictionary object_query_shape_point(const RID &p_object, uint64_t p_generation, const Vector3 &p_point) const;
	Array area_get_shape_overlaps(const RID &p_area, uint64_t p_generation, int32_t p_max_results) const;
	Variant body_get_shape_instance_transform(const RID &p_body, uint64_t p_generation) const;
	bool body_set_shape_instance_transform(const RID &p_body, uint64_t p_generation, const Transform3D &p_transform);
	bool body_set_shape_instance_disabled(const RID &p_body, uint64_t p_generation, bool p_disabled);

	bool object_set_collision_filter(const RID &p_object, uint64_t p_category, uint64_t p_mask, int32_t p_group);
	Dictionary object_get_collision_filter(const RID &p_object) const;
	real_t space_cast_mover(const RID &p_space, const Vector3 &p_origin, const Vector3 &p_center_a, const Vector3 &p_center_b, real_t p_radius, const Vector3 &p_translation, uint64_t p_mask, const TypedArray<RID> &p_exclude) const;
	Array space_collide_mover(const RID &p_space, const Vector3 &p_origin, const Vector3 &p_center_a, const Vector3 &p_center_b, real_t p_radius, uint64_t p_mask, const TypedArray<RID> &p_exclude, int32_t p_max_results) const;
	Dictionary body_cast_ray_at_pose(const RID &p_body, const Transform3D &p_pose, const Vector3 &p_from, const Vector3 &p_to, uint64_t p_mask, real_t p_max_fraction) const;
	Dictionary body_cast_shape_at_pose(const RID &p_body, const Transform3D &p_pose, const RID &p_shape, const Transform3D &p_transform, const Vector3 &p_translation, uint64_t p_mask, real_t p_margin, real_t p_max_fraction, bool p_can_encroach) const;
	bool body_overlaps_shape_at_pose(const RID &p_body, const Transform3D &p_pose, const RID &p_shape, const Transform3D &p_transform, uint64_t p_mask, real_t p_margin) const;
	Array body_collide_mover(const RID &p_body, const Vector3 &p_origin, const Vector3 &p_center_a, const Vector3 &p_center_b, real_t p_radius, const Transform3D &p_pose, uint64_t p_mask, int32_t p_max_results) const;
	Dictionary body_time_of_impact_mover(const RID &p_body, const Vector3 &p_origin, const Vector3 &p_center_a, const Vector3 &p_center_b, real_t p_radius, const Vector3 &p_translation, const Transform3D &p_start, const Transform3D &p_end, uint64_t p_mask) const;
	Dictionary mover_solve_planes(const Vector3 &p_target_delta, const Vector3 &p_velocity, const PackedVector4Array &p_planes, const PackedFloat32Array &p_push_limits, const PackedByteArray &p_clip_velocity) const;
	Array space_intersect_point64(const RID &p_space, const Vector3 &p_position, uint64_t p_mask, bool p_bodies, bool p_areas, const TypedArray<RID> &p_exclude, int32_t p_max_results, bool p_static_tree_only) const;
	Array space_overlap_static_aabb64(const RID &p_space, const AABB &p_bounds, uint64_t p_mask, const TypedArray<RID> &p_exclude, int32_t p_max_results) const;
	Array space_intersect_ray_all64(const RID &p_space, const Vector3 &p_from, const Vector3 &p_to, uint64_t p_mask, bool p_bodies, bool p_areas, const TypedArray<RID> &p_exclude, int32_t p_max_results, bool p_static_tree_only) const;
	Array space_cast_shape_all64(const RID &p_space, const Ref<PhysicsShapeQueryParameters3D> &p_parameters, uint64_t p_mask, int32_t p_max_results, bool p_static_tree_only) const;
	Dictionary space_intersect_ray64(const RID &p_space, const Vector3 &p_from, const Vector3 &p_to, uint64_t p_mask, bool p_bodies, bool p_areas, const TypedArray<RID> &p_exclude, bool p_hit_from_inside) const;

	Array space_overlap_shape64(const RID &p_space, const Ref<PhysicsShapeQueryParameters3D> &p_parameters, uint64_t p_mask, int32_t p_max_results, bool p_static_tree_only) const;
	real_t body_probe_step_wall(const RID &p_body, const RID &p_capsule, const Vector3 &p_from, const Vector3 &p_to, uint64_t p_mask, real_t p_floor_cos) const;
	Dictionary space_cast_shape64(const RID &p_space, const Ref<PhysicsShapeQueryParameters3D> &p_parameters, uint64_t p_mask) const;

	bool body_enable_hit_events(const RID &p_body, bool p_enabled);
	bool body_are_hit_events_enabled(const RID &p_body) const;
	bool spherical_joint_set_motor(const RID &p_joint, bool p_enabled, const Vector3 &p_velocity, real_t p_max_torque);
	bool spherical_joint_set_spring(const RID &p_joint, bool p_enabled, const Quaternion &p_target, real_t p_hertz, real_t p_damping_ratio);
	Dictionary spherical_joint_get_drive(const RID &p_joint) const;
	bool hinge_joint_set_motor(const RID &p_joint, bool p_enabled, real_t p_speed, real_t p_max_torque);
	bool hinge_joint_set_spring(const RID &p_joint, bool p_enabled, real_t p_target, real_t p_hertz, real_t p_damping_ratio, real_t p_max_torque);
	Dictionary hinge_joint_get_drive(const RID &p_joint) const;
	Array body_get_native_joints(const RID &p_body) const;
	Dictionary joint_get_native_state(const RID &p_joint) const;
	bool joint_wake_bodies(const RID &p_joint);
	Dictionary joint_get_reaction(const RID &p_joint) const;
	bool slider_joint_set_limits(const RID &p_joint, bool p_enabled, real_t p_lower, real_t p_upper);
	RID pogo_joint_create(const RID &p_support, const Transform3D &p_frame_a, const RID &p_character, const Transform3D &p_frame_b, real_t p_impulse, real_t p_velocity);
	bool pogo_joint_make(const RID &p_joint, const RID &p_support, const Transform3D &p_frame_a, const RID &p_character, const Transform3D &p_frame_b, real_t p_impulse, real_t p_velocity);
	bool pogo_joint_set_frames(const RID &p_joint, const Transform3D &p_frame_a, const Transform3D &p_frame_b);
	bool pogo_joint_set_spring(const RID &p_joint, real_t p_rest_length, real_t p_hertz, real_t p_damping_ratio);
	bool pogo_joint_set_force_limits(const RID &p_joint, real_t p_max_tension, real_t p_max_compression);
	bool pogo_joint_set_normal(const RID &p_joint, const Vector3 &p_normal);
	Dictionary pogo_joint_get_state(const RID &p_joint) const;
	RID mover_joint_create(const RID &p_support, const Transform3D &p_frame_a, const RID &p_character, const Transform3D &p_frame_b);
	bool mover_joint_make(const RID &p_joint, const RID &p_support, const Transform3D &p_frame_a, const RID &p_character, const Transform3D &p_frame_b);
	bool mover_joint_set_frames(const RID &p_joint, const Transform3D &p_frame_a, const Transform3D &p_frame_b);
	bool mover_joint_set_velocity(const RID &p_joint, const Vector3 &p_velocity, real_t p_max_force);
	Dictionary mover_joint_get_state(const RID &p_joint) const;
	RID parallel_joint_create(const RID &p_body_a, const Transform3D &p_frame_a, const RID &p_body_b, const Transform3D &p_frame_b);
	bool parallel_joint_make(const RID &p_joint, const RID &p_body_a, const Transform3D &p_frame_a, const RID &p_body_b, const Transform3D &p_frame_b);
	bool parallel_joint_set_frames(const RID &p_joint, const Transform3D &p_frame_a, const Transform3D &p_frame_b);
	RID motion_lock_joint_create(const RID &p_body_a, const Transform3D &p_frame_a, const RID &p_body_b, const Transform3D &p_frame_b);
	bool motion_lock_joint_make(const RID &p_joint, const RID &p_body_a, const Transform3D &p_frame_a, const RID &p_body_b, const Transform3D &p_frame_b);
	bool motion_lock_joint_set_frames(const RID &p_joint, const Transform3D &p_frame_a, const Transform3D &p_frame_b);
	bool parallel_joint_set_spring(const RID &p_joint, real_t p_hertz, real_t p_damping_ratio, real_t p_max_torque);
	Dictionary parallel_joint_get_state(const RID &p_joint) const;
	bool motion_lock_joint_set_linear_lock(const RID &p_joint, int32_t p_axis, bool p_enabled);
	bool motion_lock_joint_set_angular_lock(const RID &p_joint, bool p_enabled);
	Dictionary motion_lock_joint_get_state(const RID &p_joint) const;
	RID motor_joint_create(const RID &p_body_a, const Transform3D &p_frame_a, const RID &p_body_b, const Transform3D &p_frame_b);
	bool motor_joint_make(const RID &p_joint, const RID &p_body_a, const Transform3D &p_frame_a, const RID &p_body_b, const Transform3D &p_frame_b);
	bool motor_joint_set_frames(const RID &p_joint, const Transform3D &p_frame_a, const Transform3D &p_frame_b);
	bool motor_joint_set_linear_velocity(const RID &p_joint, const Vector3 &p_velocity, real_t p_max_force);
	bool motor_joint_set_linear_spring(const RID &p_joint, real_t p_hertz, real_t p_damping_ratio, real_t p_max_force);
	bool motor_joint_set_angular_velocity(const RID &p_joint, const Vector3 &p_velocity, real_t p_max_torque);
	bool motor_joint_set_angular_spring(const RID &p_joint, real_t p_hertz, real_t p_damping_ratio, real_t p_max_torque);
	Dictionary motor_joint_get_state(const RID &p_joint) const;
	RID tire_joint_create(const RID &p_support, const Vector3 &p_point, const Vector3 &p_normal, const RID &p_chassis, const Transform3D &p_mount, const Dictionary &p_settings);
	bool tire_joint_make(const RID &p_joint, const RID &p_support, const Vector3 &p_point, const Vector3 &p_normal, const RID &p_chassis, const Transform3D &p_mount, const Dictionary &p_settings);
	bool tire_joint_set_contact(const RID &p_joint, const Vector3 &p_point, const Vector3 &p_normal);
	bool tire_joint_set_mount(const RID &p_joint, const Transform3D &p_mount);
	bool tire_joint_set_brake_force(const RID &p_joint, real_t p_force);
	Dictionary tire_joint_get_state(const RID &p_joint) const;
	RID weld_joint_create(const RID &p_body_a, const Transform3D &p_frame_a, const RID &p_body_b, const Transform3D &p_frame_b);
	bool weld_joint_make(const RID &p_joint, const RID &p_body_a, const Transform3D &p_frame_a, const RID &p_body_b, const Transform3D &p_frame_b);
	bool weld_joint_set_linear_spring(const RID &p_joint, real_t p_hertz, real_t p_damping_ratio);
	bool weld_joint_set_angular_spring(const RID &p_joint, real_t p_hertz, real_t p_damping_ratio);
	Dictionary weld_joint_get_state(const RID &p_joint) const;
	bool wheel_joint_make(const RID &p_joint, const RID &p_chassis, const Transform3D &p_frame_a, const RID &p_wheel, const Transform3D &p_frame_b);
	RID wheel_joint_create(const RID &p_chassis, const Transform3D &p_frame_a, const RID &p_wheel, const Transform3D &p_frame_b);
	bool wheel_joint_set_suspension(const RID &p_joint, bool p_enabled, real_t p_suspension_hertz, real_t p_suspension_damping_ratio);
	bool wheel_joint_set_suspension_limits(const RID &p_joint, bool p_enabled, real_t p_lower, real_t p_upper);
	bool wheel_joint_set_spin_motor(const RID &p_joint, bool p_enabled, real_t p_spin_speed, real_t p_max_spin_torque);
	bool wheel_joint_set_steering(const RID &p_joint, bool p_enabled, real_t p_target_steering_angle, real_t p_steering_hertz, real_t p_steering_damping_ratio, real_t p_max_steering_torque);
	bool wheel_joint_set_steering_limits(const RID &p_joint, bool p_enabled, real_t p_lower, real_t p_upper);
	Dictionary wheel_joint_get_state(const RID &p_joint) const;
	RID distance_joint_create(const RID &p_body_a, const Vector3 &p_local_a, const RID &p_body_b, const Vector3 &p_local_b, real_t p_length);
	bool distance_joint_make(const RID &p_joint, const RID &p_body_a, const Vector3 &p_local_a, const RID &p_body_b, const Vector3 &p_local_b, real_t p_length);
	bool distance_joint_set_length(const RID &p_joint, real_t p_length);
	bool distance_joint_set_spring(const RID &p_joint, bool p_enabled, real_t p_hertz, real_t p_damping_ratio);
	bool distance_joint_set_spring_force_range(const RID &p_joint, real_t p_lower, real_t p_upper);
	bool distance_joint_set_limits(const RID &p_joint, bool p_enabled, real_t p_lower, real_t p_upper);
	bool distance_joint_set_motor(const RID &p_joint, bool p_enabled, real_t p_speed, real_t p_max_force);
	Dictionary distance_joint_get_drive(const RID &p_joint) const;
	bool slider_joint_set_motor(const RID &p_joint, bool p_enabled, real_t p_speed, real_t p_max_force);
	bool slider_joint_set_spring(const RID &p_joint, bool p_enabled, real_t p_target, real_t p_hertz, real_t p_damping_ratio);
	Dictionary slider_joint_get_drive(const RID &p_joint) const;
	bool joint_set_event_thresholds(const RID &p_joint, real_t p_force, real_t p_torque);
	Vector2 joint_get_event_thresholds(const RID &p_joint) const;
	Array space_get_joint_events(const RID &p_space) const;
	Array space_get_sensor_events(const RID &p_space, const RID &p_object) const;
	Array space_get_contact_events(const RID &p_space, const RID &p_body) const;
	Array space_get_touching_pairs(const RID &p_space, const RID &p_body) const;
	Array space_get_contact_hit_events(const RID &p_space) const;
	void space_set_hit_event_threshold(const RID &p_space, real_t p_value);
	real_t space_get_hit_event_threshold(const RID &p_space) const;

	void space_explode(const RID &p_space, const Vector3 &p_position, real_t p_radius, real_t p_falloff, real_t p_impulse_density, uint64_t p_collision_mask);
	Array space_get_body_motion_events(const RID &p_space) const;
	void body_set_user_data(const RID &p_body, const Variant &p_data);
	Variant body_get_user_data(const RID &p_body) const;
	static Box3DPhysicsServer3D* get_singleton() { return singleton; }

	Box3DPhysicsServer3D();

	~Box3DPhysicsServer3D() override;

	Box3DShapeImpl3D* get_shape(const RID& p_rid) const { return shape_owner.get_or_null(p_rid); }

	Box3DBodyImpl3D* get_body(const RID& p_rid) const { return body_owner.get_or_null(p_rid); }

	Box3DAreaImpl3D* get_area(const RID& p_rid) const { return area_owner.get_or_null(p_rid); }

	Box3DSpace3D* get_space(const RID& p_rid) const { return space_owner.get_or_null(p_rid); }

	Box3DJointImpl3D* get_joint(const RID& p_rid) const { return joint_owner.get_or_null(p_rid); }

	void _soft_body_set_shrinking_factor(const RID &p_body, float p_value) override;
	float _soft_body_get_shrinking_factor(const RID &p_body) const override;
	void _generic_6dof_joint_set_angular_target_rotation(const RID &p_joint, const Quaternion &p_rotation) override;
	Quaternion _generic_6dof_joint_get_angular_target_rotation(const RID &p_joint) const override;

	// --- Shapes ---
	RID _world_boundary_shape_create() override;
	RID _separation_ray_shape_create() override;
	RID _sphere_shape_create() override;
	RID _box_shape_create() override;
	RID _capsule_shape_create() override;
	RID _cylinder_shape_create() override;
	RID _convex_polygon_shape_create() override;
	RID _concave_polygon_shape_create() override;
	RID _heightmap_shape_create() override;
	RID _custom_shape_create() override;

	void _shape_set_data(const RID& p_shape, const Variant& p_data) override;
	void _shape_set_custom_solver_bias(const RID& p_shape, real_t p_bias) override;
	void _shape_set_margin(const RID& p_shape, real_t p_margin) override;
	real_t _shape_get_margin(const RID& p_shape) const override;
	PhysicsServer3D::ShapeType _shape_get_type(const RID& p_shape) const override;
	Variant _shape_get_data(const RID& p_shape) const override;
	real_t _shape_get_custom_solver_bias(const RID& p_shape) const override;

	// --- Space ---
	RID _space_create() override;
	void _space_set_active(const RID& p_space, bool p_active) override;
	bool _space_is_active(const RID& p_space) const override;
	void _space_set_param(const RID& p_space, PhysicsServer3D::SpaceParameter p_param, real_t p_value) override;
	real_t _space_get_param(const RID& p_space, PhysicsServer3D::SpaceParameter p_param) const override;
	PhysicsDirectSpaceState3D* _space_get_direct_state(const RID& p_space) override;
	void _space_set_debug_contacts(const RID& p_space, int32_t p_max_contacts) override;
	PackedVector3Array _space_get_contacts(const RID& p_space) const override;
	int32_t _space_get_contact_count(const RID& p_space) const override;

	// --- Areas ---
	RID _area_create() override;
	void _area_set_space(const RID& p_area, const RID& p_space) override;
	RID _area_get_space(const RID& p_area) const override;
	void _area_add_shape(const RID& p_area, const RID& p_shape, const Transform3D& p_transform, bool p_disabled) override;
	void _area_set_shape(const RID& p_area, int32_t p_shape_idx, const RID& p_shape) override;
	void _area_set_shape_transform(const RID& p_area, int32_t p_shape_idx, const Transform3D& p_transform) override;
	void _area_set_shape_disabled(const RID& p_area, int32_t p_shape_idx, bool p_disabled) override;
	int32_t _area_get_shape_count(const RID& p_area) const override;
	RID _area_get_shape(const RID& p_area, int32_t p_shape_idx) const override;
	Transform3D _area_get_shape_transform(const RID& p_area, int32_t p_shape_idx) const override;
	void _area_remove_shape(const RID& p_area, int32_t p_shape_idx) override;
	void _area_clear_shapes(const RID& p_area) override;
	void _area_attach_object_instance_id(const RID& p_area, uint64_t p_id) override;
	uint64_t _area_get_object_instance_id(const RID& p_area) const override;
	void _area_set_param(const RID& p_area, PhysicsServer3D::AreaParameter p_param, const Variant& p_value) override;
	void _area_set_transform(const RID& p_area, const Transform3D& p_transform) override;
	Variant _area_get_param(const RID& p_area, PhysicsServer3D::AreaParameter p_param) const override;
	Transform3D _area_get_transform(const RID& p_area) const override;
	void _area_set_collision_layer(const RID& p_area, uint32_t p_layer) override;
	uint32_t _area_get_collision_layer(const RID& p_area) const override;
	void _area_set_collision_mask(const RID& p_area, uint32_t p_mask) override;
	uint32_t _area_get_collision_mask(const RID& p_area) const override;
	void _area_set_monitorable(const RID& p_area, bool p_monitorable) override;
	void _area_set_ray_pickable(const RID& p_area, bool p_enable) override;
	void _area_set_monitor_callback(const RID& p_area, const Callable& p_callback) override;
	void _area_set_area_monitor_callback(const RID& p_area, const Callable& p_callback) override;

	// --- Bodies ---
	RID _body_create() override;
	void _body_set_space(const RID& p_body, const RID& p_space) override;
	RID _body_get_space(const RID& p_body) const override;
	void _body_set_mode(const RID& p_body, PhysicsServer3D::BodyMode p_mode) override;
	PhysicsServer3D::BodyMode _body_get_mode(const RID& p_body) const override;
	void _body_add_shape(const RID& p_body, const RID& p_shape, const Transform3D& p_transform, bool p_disabled) override;
	void _body_set_shape(const RID& p_body, int32_t p_shape_idx, const RID& p_shape) override;
	void _body_set_shape_transform(const RID& p_body, int32_t p_shape_idx, const Transform3D& p_transform) override;
	void _body_set_shape_disabled(const RID& p_body, int32_t p_shape_idx, bool p_disabled) override;
	int32_t _body_get_shape_count(const RID& p_body) const override;
	RID _body_get_shape(const RID& p_body, int32_t p_shape_idx) const override;
	Transform3D _body_get_shape_transform(const RID& p_body, int32_t p_shape_idx) const override;
	void _body_remove_shape(const RID& p_body, int32_t p_shape_idx) override;
	void _body_clear_shapes(const RID& p_body) override;
	void _body_attach_object_instance_id(const RID& p_body, uint64_t p_id) override;
	uint64_t _body_get_object_instance_id(const RID& p_body) const override;
	void _body_set_enable_continuous_collision_detection(const RID& p_body, bool p_enable) override;
	bool _body_is_continuous_collision_detection_enabled(const RID& p_body) const override;
	void _body_set_collision_layer(const RID& p_body, uint32_t p_layer) override;
	uint32_t _body_get_collision_layer(const RID& p_body) const override;
	void _body_set_collision_mask(const RID& p_body, uint32_t p_mask) override;
	uint32_t _body_get_collision_mask(const RID& p_body) const override;
	void _body_set_collision_priority(const RID& p_body, real_t p_priority) override;
	real_t _body_get_collision_priority(const RID& p_body) const override;
	void _body_set_user_flags(const RID& p_body, uint32_t p_flags) override;
	uint32_t _body_get_user_flags(const RID& p_body) const override;
	void _body_set_param(const RID& p_body, PhysicsServer3D::BodyParameter p_param, const Variant& p_value) override;
	Variant _body_get_param(const RID& p_body, PhysicsServer3D::BodyParameter p_param) const override;
	void _body_reset_mass_properties(const RID& p_body) override;
	void _body_set_state(const RID& p_body, PhysicsServer3D::BodyState p_state, const Variant& p_value) override;
	Variant _body_get_state(const RID& p_body, PhysicsServer3D::BodyState p_state) const override;
	void _body_apply_central_impulse(const RID& p_body, const Vector3& p_impulse) override;
	void _body_apply_impulse(const RID& p_body, const Vector3& p_impulse, const Vector3& p_position) override;
	void _body_apply_torque_impulse(const RID& p_body, const Vector3& p_impulse) override;
	void _body_apply_central_force(const RID& p_body, const Vector3& p_force) override;
	void _body_apply_force(const RID& p_body, const Vector3& p_force, const Vector3& p_position) override;
	void _body_apply_torque(const RID& p_body, const Vector3& p_torque) override;
	void _body_add_constant_central_force(const RID& p_body, const Vector3& p_force) override;
	void _body_add_constant_force(const RID& p_body, const Vector3& p_force, const Vector3& p_position) override;
	void _body_add_constant_torque(const RID& p_body, const Vector3& p_torque) override;
	void _body_set_constant_force(const RID& p_body, const Vector3& p_force) override;
	Vector3 _body_get_constant_force(const RID& p_body) const override;
	void _body_set_constant_torque(const RID& p_body, const Vector3& p_torque) override;
	Vector3 _body_get_constant_torque(const RID& p_body) const override;
	void _body_set_axis_velocity(const RID& p_body, const Vector3& p_axis_velocity) override;
	void _body_set_axis_lock(const RID& p_body, PhysicsServer3D::BodyAxis p_axis, bool p_lock) override;
	bool _body_is_axis_locked(const RID& p_body, PhysicsServer3D::BodyAxis p_axis) const override;
	void _body_add_collision_exception(const RID& p_body, const RID& p_excepted_body) override;
	void _body_remove_collision_exception(const RID& p_body, const RID& p_excepted_body) override;
	TypedArray<RID> _body_get_collision_exceptions(const RID& p_body) const override;
	void _body_set_max_contacts_reported(const RID& p_body, int32_t p_amount) override;
	int32_t _body_get_max_contacts_reported(const RID& p_body) const override;
	void _body_set_contacts_reported_depth_threshold(const RID& p_body, real_t p_threshold) override;
	real_t _body_get_contacts_reported_depth_threshold(const RID& p_body) const override;
	void _body_set_omit_force_integration(const RID& p_body, bool p_enable) override;
	bool _body_is_omitting_force_integration(const RID& p_body) const override;
	void _body_set_state_sync_callback(const RID& p_body, const Callable& p_callable) override;
	void _body_set_force_integration_callback(const RID& p_body, const Callable& p_callable, const Variant& p_userdata) override;
	void _body_set_ray_pickable(const RID& p_body, bool p_enable) override;

	bool _body_test_motion(
			const RID& p_body,
			const Transform3D& p_from,
			const Vector3& p_motion,
			real_t p_margin,
			int32_t p_max_collisions,
			bool p_collide_separation_ray,
			bool p_recovery_as_collision,
			PhysicsServer3DExtensionMotionResult* p_result) const override;

	PhysicsDirectBodyState3D* _body_get_direct_state(const RID& p_body) override;

	// --- Joints ---
	RID _joint_create() override;
	void _joint_clear(const RID& p_joint) override;

	void _joint_make_pin(const RID& p_joint, const RID& p_body_a, const Vector3& p_local_a, const RID& p_body_b, const Vector3& p_local_b) override;
	void _pin_joint_set_param(const RID& p_joint, PhysicsServer3D::PinJointParam p_param, real_t p_value) override;
	real_t _pin_joint_get_param(const RID& p_joint, PhysicsServer3D::PinJointParam p_param) const override;
	void _pin_joint_set_local_a(const RID& p_joint, const Vector3& p_local_a) override;
	Vector3 _pin_joint_get_local_a(const RID& p_joint) const override;
	void _pin_joint_set_local_b(const RID& p_joint, const Vector3& p_local_b) override;
	Vector3 _pin_joint_get_local_b(const RID& p_joint) const override;

	void _joint_make_hinge(const RID& p_joint, const RID& p_body_a, const Transform3D& p_hinge_a, const RID& p_body_b, const Transform3D& p_hinge_b) override;
	void _joint_make_hinge_simple(const RID& p_joint, const RID& p_body_a, const Vector3& p_pivot_a, const Vector3& p_axis_a, const RID& p_body_b, const Vector3& p_pivot_b, const Vector3& p_axis_b) override;
	void _hinge_joint_set_param(const RID& p_joint, PhysicsServer3D::HingeJointParam p_param, real_t p_value) override;
	real_t _hinge_joint_get_param(const RID& p_joint, PhysicsServer3D::HingeJointParam p_param) const override;
	void _hinge_joint_set_flag(const RID& p_joint, PhysicsServer3D::HingeJointFlag p_flag, bool p_enabled) override;
	bool _hinge_joint_get_flag(const RID& p_joint, PhysicsServer3D::HingeJointFlag p_flag) const override;

	void _joint_make_slider(const RID& p_joint, const RID& p_body_a, const Transform3D& p_local_ref_a, const RID& p_body_b, const Transform3D& p_local_ref_b) override;
	void _slider_joint_set_param(const RID& p_joint, PhysicsServer3D::SliderJointParam p_param, real_t p_value) override;
	real_t _slider_joint_get_param(const RID& p_joint, PhysicsServer3D::SliderJointParam p_param) const override;

	// Non-goal joint types: create nothing and warn loudly rather than silently no-op.
	void _joint_make_cone_twist(const RID& p_joint, const RID& p_body_a, const Transform3D& p_local_ref_a, const RID& p_body_b, const Transform3D& p_local_ref_b) override;
	void _cone_twist_joint_set_param(const RID& p_joint, PhysicsServer3D::ConeTwistJointParam p_param, real_t p_value) override;
	real_t _cone_twist_joint_get_param(const RID& p_joint, PhysicsServer3D::ConeTwistJointParam p_param) const override;

	void _joint_make_generic_6dof(const RID& p_joint, const RID& p_body_a, const Transform3D& p_local_ref_a, const RID& p_body_b, const Transform3D& p_local_ref_b) override;
	void _generic_6dof_joint_set_param(const RID& p_joint, Vector3::Axis p_axis, PhysicsServer3D::G6DOFJointAxisParam p_param, real_t p_value) override;
	real_t _generic_6dof_joint_get_param(const RID& p_joint, Vector3::Axis p_axis, PhysicsServer3D::G6DOFJointAxisParam p_param) const override;
	void _generic_6dof_joint_set_flag(const RID& p_joint, Vector3::Axis p_axis, PhysicsServer3D::G6DOFJointAxisFlag p_flag, bool p_enable) override;
	bool _generic_6dof_joint_get_flag(const RID& p_joint, Vector3::Axis p_axis, PhysicsServer3D::G6DOFJointAxisFlag p_flag) const override;

	PhysicsServer3D::JointType _joint_get_type(const RID& p_joint) const override;
	void _joint_set_solver_priority(const RID& p_joint, int32_t p_priority) override;
	int32_t _joint_get_solver_priority(const RID& p_joint) const override;
	void _joint_disable_collisions_between_bodies(const RID& p_joint, bool p_disable) override;
	bool _joint_is_disabled_collisions_between_bodies(const RID& p_joint) const override;

	// --- Soft bodies (non-goal: return invalid RID / no-op) ---
	RID _soft_body_create() override;
	void _soft_body_update_rendering_server(const RID& p_body, PhysicsServer3DRenderingServerHandler* p_rendering_server_handler) override;
	void _soft_body_set_space(const RID& p_body, const RID& p_space) override;
	RID _soft_body_get_space(const RID& p_body) const override;
	void _soft_body_set_ray_pickable(const RID& p_body, bool p_enable) override;
	void _soft_body_set_collision_layer(const RID& p_body, uint32_t p_layer) override;
	uint32_t _soft_body_get_collision_layer(const RID& p_body) const override;
	void _soft_body_set_collision_mask(const RID& p_body, uint32_t p_mask) override;
	uint32_t _soft_body_get_collision_mask(const RID& p_body) const override;
	void _soft_body_add_collision_exception(const RID& p_body, const RID& p_excepted_body) override;
	void _soft_body_remove_collision_exception(const RID& p_body, const RID& p_excepted_body) override;
	TypedArray<RID> _soft_body_get_collision_exceptions(const RID& p_body) const override;
	void _soft_body_set_state(const RID& p_body, PhysicsServer3D::BodyState p_state, const Variant& p_variant) override;
	Variant _soft_body_get_state(const RID& p_body, PhysicsServer3D::BodyState p_state) const override;
	void _soft_body_set_transform(const RID& p_body, const Transform3D& p_transform) override;
	void _soft_body_set_simulation_precision(const RID& p_body, int32_t p_simulation_precision) override;
	int32_t _soft_body_get_simulation_precision(const RID& p_body) const override;
	void _soft_body_set_total_mass(const RID& p_body, real_t p_total_mass) override;
	real_t _soft_body_get_total_mass(const RID& p_body) const override;
	void _soft_body_set_linear_stiffness(const RID& p_body, real_t p_stiffness) override;
	real_t _soft_body_get_linear_stiffness(const RID& p_body) const override;
	void _soft_body_set_pressure_coefficient(const RID& p_body, real_t p_pressure_coefficient) override;
	real_t _soft_body_get_pressure_coefficient(const RID& p_body) const override;
	void _soft_body_set_damping_coefficient(const RID& p_body, real_t p_damping_coefficient) override;
	real_t _soft_body_get_damping_coefficient(const RID& p_body) const override;
	void _soft_body_set_drag_coefficient(const RID& p_body, real_t p_drag_coefficient) override;
	real_t _soft_body_get_drag_coefficient(const RID& p_body) const override;
	void _soft_body_set_mesh(const RID& p_body, const RID& p_mesh) override;
	AABB _soft_body_get_bounds(const RID& p_body) const override;
	void _soft_body_move_point(const RID& p_body, int32_t p_point_index, const Vector3& p_global_position) override;
	Vector3 _soft_body_get_point_global_position(const RID& p_body, int32_t p_point_index) const override;
	void _soft_body_remove_all_pinned_points(const RID& p_body) override;
	void _soft_body_pin_point(const RID& p_body, int32_t p_point_index, bool p_pin) override;
	bool _soft_body_is_point_pinned(const RID& p_body, int32_t p_point_index) const override;

	void _free_rid(const RID& p_rid) override;

	void _set_active(bool p_active) override;
	void _init() override;
	void _step(real_t p_step) override;
	void _sync() override;
	void _flush_queries() override;
	void _end_sync() override;
	void _finish() override;
	bool _is_flushing_queries() const override;
	int32_t _get_process_info(PhysicsServer3D::ProcessInfo p_process_info) override;

protected:
	static void _bind_methods() {
		ClassDB::bind_method(D_METHOD("space_enable_sleeping", "space", "enabled"), &Box3DPhysicsServer3D::space_enable_sleeping);
		ClassDB::bind_method(D_METHOD("space_is_sleeping_enabled", "space"), &Box3DPhysicsServer3D::space_is_sleeping_enabled);
		ClassDB::bind_method(D_METHOD("space_enable_continuous", "space", "enabled"), &Box3DPhysicsServer3D::space_enable_continuous);
		ClassDB::bind_method(D_METHOD("space_is_continuous_enabled", "space"), &Box3DPhysicsServer3D::space_is_continuous_enabled);
		ClassDB::bind_method(D_METHOD("space_enable_warm_starting", "space", "enabled"), &Box3DPhysicsServer3D::space_enable_warm_starting);
		ClassDB::bind_method(D_METHOD("space_is_warm_starting_enabled", "space"), &Box3DPhysicsServer3D::space_is_warm_starting_enabled);
		ClassDB::bind_method(D_METHOD("space_set_restitution_iterations", "space", "iterations"), &Box3DPhysicsServer3D::space_set_restitution_iterations);
		ClassDB::bind_method(D_METHOD("space_get_restitution_iterations", "space"), &Box3DPhysicsServer3D::space_get_restitution_iterations);
		ClassDB::bind_method(D_METHOD("space_enable_restitution_propagation", "space", "enabled"), &Box3DPhysicsServer3D::space_enable_restitution_propagation);
		ClassDB::bind_method(D_METHOD("space_is_restitution_propagation_enabled", "space"), &Box3DPhysicsServer3D::space_is_restitution_propagation_enabled);
		ClassDB::bind_method(D_METHOD("space_set_isotropic_inertia_tolerance", "space", "tolerance"), &Box3DPhysicsServer3D::space_set_isotropic_inertia_tolerance);
		ClassDB::bind_method(D_METHOD("space_get_isotropic_inertia_tolerance", "space"), &Box3DPhysicsServer3D::space_get_isotropic_inertia_tolerance);
		ClassDB::bind_method(D_METHOD("space_start_recording", "space"), &Box3DPhysicsServer3D::space_start_recording);
		ClassDB::bind_method(D_METHOD("space_stop_recording", "space"), &Box3DPhysicsServer3D::space_stop_recording);
		ClassDB::bind_method(D_METHOD("space_clear_recording", "space"), &Box3DPhysicsServer3D::space_clear_recording);
		ClassDB::bind_method(D_METHOD("space_replay_seek", "space", "frame"), &Box3DPhysicsServer3D::space_replay_seek);
		ClassDB::bind_method(D_METHOD("space_replay_step", "space"), &Box3DPhysicsServer3D::space_replay_step);
		ClassDB::bind_method(D_METHOD("space_replay_restart", "space"), &Box3DPhysicsServer3D::space_replay_restart);
		ClassDB::bind_method(D_METHOD("space_get_recording_info", "space"), &Box3DPhysicsServer3D::space_get_recording_info);
		ClassDB::bind_method(D_METHOD("space_get_replay_query", "space", "index"), &Box3DPhysicsServer3D::space_get_replay_query);
		ClassDB::bind_method(D_METHOD("space_get_replay_query_hit", "space", "index", "hit"), &Box3DPhysicsServer3D::space_get_replay_query_hit);
		ClassDB::bind_method(D_METHOD("space_get_replay_body_transform", "space", "index"), &Box3DPhysicsServer3D::space_get_replay_body_transform);
		ClassDB::bind_method(D_METHOD("space_get_bounds", "space"), &Box3DPhysicsServer3D::space_get_bounds);
		ClassDB::bind_method(D_METHOD("space_set_restitution_threshold", "space", "value"), &Box3DPhysicsServer3D::space_set_restitution_threshold);
		ClassDB::bind_method(D_METHOD("space_get_restitution_threshold", "space"), &Box3DPhysicsServer3D::space_get_restitution_threshold);
		ClassDB::bind_method(D_METHOD("space_set_maximum_linear_speed", "space", "value"), &Box3DPhysicsServer3D::space_set_maximum_linear_speed);
		ClassDB::bind_method(D_METHOD("space_get_maximum_linear_speed", "space"), &Box3DPhysicsServer3D::space_get_maximum_linear_speed);
		ClassDB::bind_method(D_METHOD("space_set_substeps", "space", "value"), &Box3DPhysicsServer3D::space_set_substeps);
		ClassDB::bind_method(D_METHOD("space_get_substeps", "space"), &Box3DPhysicsServer3D::space_get_substeps);
		ClassDB::bind_method(D_METHOD("space_set_contact_tuning", "space", "value"), &Box3DPhysicsServer3D::space_set_contact_tuning);
		ClassDB::bind_method(D_METHOD("space_get_contact_tuning", "space"), &Box3DPhysicsServer3D::space_get_contact_tuning);
		ClassDB::bind_method(D_METHOD("space_set_material_pair", "space", "material_a", "material_b", "friction", "restitution"), &Box3DPhysicsServer3D::space_set_material_pair);
		ClassDB::bind_method(D_METHOD("space_get_material_pair", "space", "material_a", "material_b"), &Box3DPhysicsServer3D::space_get_material_pair);
		ClassDB::bind_method(D_METHOD("space_clear_material_pair", "space", "material_a", "material_b"), &Box3DPhysicsServer3D::space_clear_material_pair);
		ClassDB::bind_method(D_METHOD("space_get_profile", "space"), &Box3DPhysicsServer3D::space_get_profile);
		ClassDB::bind_method(D_METHOD("space_get_counters", "space"), &Box3DPhysicsServer3D::space_get_counters);
		ClassDB::bind_method(D_METHOD("space_get_max_capacity", "space"), &Box3DPhysicsServer3D::space_get_max_capacity);
		ClassDB::bind_method(D_METHOD("space_get_worker_count", "space"), &Box3DPhysicsServer3D::space_get_worker_count);
		ClassDB::bind_method(D_METHOD("space_set_worker_count", "space", "count"), &Box3DPhysicsServer3D::space_set_worker_count);
		ClassDB::bind_method(D_METHOD("space_is_mutable", "space"), &Box3DPhysicsServer3D::space_is_mutable);
	ClassDB::bind_method(D_METHOD("space_set_sleep_thresholds", "space", "linear", "angular"), &Box3DPhysicsServer3D::space_set_sleep_thresholds);
	ClassDB::bind_method(D_METHOD("space_get_sleep_thresholds", "space"), &Box3DPhysicsServer3D::space_get_sleep_thresholds);
	ClassDB::bind_method(D_METHOD("body_set_simulation_enabled", "body", "enabled"), &Box3DPhysicsServer3D::body_set_simulation_enabled);
	ClassDB::bind_method(D_METHOD("body_get_simulation_enabled", "body"), &Box3DPhysicsServer3D::body_get_simulation_enabled);
	ClassDB::bind_method(D_METHOD("body_set_collision_tuning", "body", "safety_factor", "allow_fast_rotation", "enable_contact_recycling"), &Box3DPhysicsServer3D::body_set_collision_tuning);
	ClassDB::bind_method(D_METHOD("body_get_collision_tuning", "body"), &Box3DPhysicsServer3D::body_get_collision_tuning);
	ClassDB::bind_method(D_METHOD("body_get_motion_state", "body"), &Box3DPhysicsServer3D::body_get_motion_state);
	ClassDB::bind_method(D_METHOD("body_set_target_transform", "body", "target", "time_step", "wake"), &Box3DPhysicsServer3D::body_set_target_transform);
	ClassDB::bind_method(D_METHOD("body_get_point_velocity", "body", "point", "local"), &Box3DPhysicsServer3D::body_get_point_velocity);
	ClassDB::bind_method(D_METHOD("body_clear_forces", "body"), &Box3DPhysicsServer3D::body_clear_forces);
	ClassDB::bind_method(D_METHOD("body_get_motion_bounds", "body"), &Box3DPhysicsServer3D::body_get_motion_bounds);
	ClassDB::bind_method(D_METHOD("body_get_contact_manifolds", "body", "generation", "max_results"), &Box3DPhysicsServer3D::body_get_contact_manifolds);
	ClassDB::bind_method(D_METHOD("body_set_sleep_threshold", "body", "value"), &Box3DPhysicsServer3D::body_set_sleep_threshold);
	ClassDB::bind_method(D_METHOD("body_get_sleep_threshold", "body"), &Box3DPhysicsServer3D::body_get_sleep_threshold);
	ClassDB::bind_method(D_METHOD("body_set_use_world_sleep_thresholds", "body", "enabled"), &Box3DPhysicsServer3D::body_set_use_world_sleep_thresholds);
	ClassDB::bind_method(D_METHOD("body_get_use_world_sleep_thresholds", "body"), &Box3DPhysicsServer3D::body_get_use_world_sleep_thresholds);
	ClassDB::bind_method(D_METHOD("space_set_allowed_penetration", "space", "distance"), &Box3DPhysicsServer3D::space_set_allowed_penetration);
	ClassDB::bind_method(D_METHOD("space_get_allowed_penetration", "space"), &Box3DPhysicsServer3D::space_get_allowed_penetration);
	ClassDB::bind_method(D_METHOD("space_set_time_to_sleep", "space", "seconds"), &Box3DPhysicsServer3D::space_set_time_to_sleep);
	ClassDB::bind_method(D_METHOD("space_get_time_to_sleep", "space"), &Box3DPhysicsServer3D::space_get_time_to_sleep);
	ClassDB::bind_method(D_METHOD("space_set_execution_mode", "space", "mode"), &Box3DPhysicsServer3D::space_set_execution_mode);
	ClassDB::bind_method(D_METHOD("space_get_execution_mode", "space"), &Box3DPhysicsServer3D::space_get_execution_mode);
	ClassDB::bind_method(D_METHOD("space_get_last_step_thread_id", "space"), &Box3DPhysicsServer3D::space_get_last_step_thread_id);

		ClassDB::bind_method(D_METHOD("object_set_collision_filter", "object", "category", "mask", "group"), &Box3DPhysicsServer3D::object_set_collision_filter);
		ClassDB::bind_method(D_METHOD("object_get_collision_filter", "object"), &Box3DPhysicsServer3D::object_get_collision_filter);
		ClassDB::bind_method(D_METHOD("space_cast_mover", "space", "origin", "center_a", "center_b", "radius", "translation", "mask", "exclude"), &Box3DPhysicsServer3D::space_cast_mover);
		ClassDB::bind_method(D_METHOD("space_collide_mover", "space", "origin", "center_a", "center_b", "radius", "mask", "exclude", "max_results"), &Box3DPhysicsServer3D::space_collide_mover);
		ClassDB::bind_method(D_METHOD("body_cast_ray_at_pose", "body", "pose", "from", "to", "mask", "max_fraction"), &Box3DPhysicsServer3D::body_cast_ray_at_pose);
		ClassDB::bind_method(D_METHOD("body_cast_shape_at_pose", "body", "pose", "shape", "transform", "translation", "mask", "margin", "max_fraction", "can_encroach"), &Box3DPhysicsServer3D::body_cast_shape_at_pose);
		ClassDB::bind_method(D_METHOD("body_overlaps_shape_at_pose", "body", "pose", "shape", "transform", "mask", "margin"), &Box3DPhysicsServer3D::body_overlaps_shape_at_pose);
		ClassDB::bind_method(D_METHOD("body_collide_mover", "body", "origin", "center_a", "center_b", "radius", "pose", "mask", "max_results"), &Box3DPhysicsServer3D::body_collide_mover);
		ClassDB::bind_method(D_METHOD("body_time_of_impact_mover", "body", "origin", "center_a", "center_b", "radius", "translation", "start", "end", "mask"), &Box3DPhysicsServer3D::body_time_of_impact_mover);
		ClassDB::bind_method(D_METHOD("mover_solve_planes", "target_delta", "velocity", "planes", "push_limits", "clip_velocity"), &Box3DPhysicsServer3D::mover_solve_planes);
		ClassDB::bind_method(D_METHOD("space_intersect_point64", "space", "position", "mask", "bodies", "areas", "exclude", "max_results", "static_tree_only"), &Box3DPhysicsServer3D::space_intersect_point64, DEFVAL(false));
		ClassDB::bind_method(D_METHOD("space_overlap_static_aabb64", "space", "bounds", "mask", "exclude", "max_results"), &Box3DPhysicsServer3D::space_overlap_static_aabb64);
		ClassDB::bind_method(D_METHOD("space_intersect_ray_all64", "space", "from", "to", "mask", "bodies", "areas", "exclude", "max_results", "static_tree_only"), &Box3DPhysicsServer3D::space_intersect_ray_all64);
		ClassDB::bind_method(D_METHOD("space_cast_shape_all64", "space", "parameters", "mask", "max_results", "static_tree_only"), &Box3DPhysicsServer3D::space_cast_shape_all64);
		ClassDB::bind_method(D_METHOD("space_intersect_ray64", "space", "from", "to", "mask", "bodies", "areas", "exclude", "hit_from_inside"), &Box3DPhysicsServer3D::space_intersect_ray64);
		ClassDB::bind_method(D_METHOD("space_overlap_shape64", "space", "parameters", "mask", "max_results", "static_tree_only"), &Box3DPhysicsServer3D::space_overlap_shape64, DEFVAL(false));
		ClassDB::bind_method(D_METHOD("body_probe_step_wall", "body", "capsule", "from", "to", "mask", "floor_cos"), &Box3DPhysicsServer3D::body_probe_step_wall);
		ClassDB::bind_method(D_METHOD("space_cast_shape64", "space", "parameters", "mask"), &Box3DPhysicsServer3D::space_cast_shape64);
		ClassDB::bind_method(D_METHOD("body_set_contacts_reported_depth_threshold", "body", "threshold"), &Box3DPhysicsServer3D::_body_set_contacts_reported_depth_threshold);
		ClassDB::bind_method(D_METHOD("body_get_contacts_reported_depth_threshold", "body"), &Box3DPhysicsServer3D::_body_get_contacts_reported_depth_threshold);
		ClassDB::bind_method(D_METHOD("body_enable_hit_events", "body", "enabled"), &Box3DPhysicsServer3D::body_enable_hit_events);
		ClassDB::bind_method(D_METHOD("body_are_hit_events_enabled", "body"), &Box3DPhysicsServer3D::body_are_hit_events_enabled);
		ClassDB::bind_method(D_METHOD("spherical_joint_set_motor", "joint", "enabled", "velocity", "max_torque"), &Box3DPhysicsServer3D::spherical_joint_set_motor);
		ClassDB::bind_method(D_METHOD("spherical_joint_set_spring", "joint", "enabled", "target", "hertz", "damping_ratio"), &Box3DPhysicsServer3D::spherical_joint_set_spring);
		ClassDB::bind_method(D_METHOD("spherical_joint_get_drive", "joint"), &Box3DPhysicsServer3D::spherical_joint_get_drive);
		ClassDB::bind_method(D_METHOD("hinge_joint_set_motor", "joint", "enabled", "speed", "max_torque"), &Box3DPhysicsServer3D::hinge_joint_set_motor);
		ClassDB::bind_method(D_METHOD("hinge_joint_set_spring", "joint", "enabled", "target", "hertz", "damping_ratio", "max_torque"), &Box3DPhysicsServer3D::hinge_joint_set_spring);
		ClassDB::bind_method(D_METHOD("hinge_joint_get_drive", "joint"), &Box3DPhysicsServer3D::hinge_joint_get_drive);
		ClassDB::bind_method(D_METHOD("body_get_native_joints", "body"), &Box3DPhysicsServer3D::body_get_native_joints);
		ClassDB::bind_method(D_METHOD("joint_get_native_state", "joint"), &Box3DPhysicsServer3D::joint_get_native_state);
		ClassDB::bind_method(D_METHOD("joint_wake_bodies", "joint"), &Box3DPhysicsServer3D::joint_wake_bodies);
		ClassDB::bind_method(D_METHOD("joint_get_reaction", "joint"), &Box3DPhysicsServer3D::joint_get_reaction);
		ClassDB::bind_method(D_METHOD("slider_joint_set_limits", "joint", "enabled", "lower", "upper"), &Box3DPhysicsServer3D::slider_joint_set_limits);
		ClassDB::bind_method(D_METHOD("pogo_joint_create", "support", "frame_a", "character", "frame_b", "impulse", "velocity"), &Box3DPhysicsServer3D::pogo_joint_create, DEFVAL(0.0), DEFVAL(0.0));
		ClassDB::bind_method(D_METHOD("pogo_joint_make", "joint", "support", "frame_a", "character", "frame_b", "impulse", "velocity"), &Box3DPhysicsServer3D::pogo_joint_make, DEFVAL(0.0), DEFVAL(0.0));
		ClassDB::bind_method(D_METHOD("pogo_joint_set_frames", "joint", "frame_a", "frame_b"), &Box3DPhysicsServer3D::pogo_joint_set_frames);
		ClassDB::bind_method(D_METHOD("pogo_joint_set_spring", "joint", "rest_length", "hertz", "damping_ratio"), &Box3DPhysicsServer3D::pogo_joint_set_spring);
		ClassDB::bind_method(D_METHOD("pogo_joint_set_force_limits", "joint", "max_tension", "max_compression"), &Box3DPhysicsServer3D::pogo_joint_set_force_limits);
		ClassDB::bind_method(D_METHOD("pogo_joint_set_normal", "joint", "normal"), &Box3DPhysicsServer3D::pogo_joint_set_normal);
		ClassDB::bind_method(D_METHOD("pogo_joint_get_state", "joint"), &Box3DPhysicsServer3D::pogo_joint_get_state);
		ClassDB::bind_method(D_METHOD("mover_joint_create", "support", "frame_a", "character", "frame_b"), &Box3DPhysicsServer3D::mover_joint_create);
		ClassDB::bind_method(D_METHOD("mover_joint_make", "joint", "support", "frame_a", "character", "frame_b"), &Box3DPhysicsServer3D::mover_joint_make);
		ClassDB::bind_method(D_METHOD("mover_joint_set_frames", "joint", "frame_a", "frame_b"), &Box3DPhysicsServer3D::mover_joint_set_frames);
		ClassDB::bind_method(D_METHOD("mover_joint_set_velocity", "joint", "velocity", "max_force"), &Box3DPhysicsServer3D::mover_joint_set_velocity);
		ClassDB::bind_method(D_METHOD("mover_joint_get_state", "joint"), &Box3DPhysicsServer3D::mover_joint_get_state);
		ClassDB::bind_method(D_METHOD("parallel_joint_create", "body_a", "frame_a", "body_b", "frame_b"), &Box3DPhysicsServer3D::parallel_joint_create);
		ClassDB::bind_method(D_METHOD("parallel_joint_make", "joint", "body_a", "frame_a", "body_b", "frame_b"), &Box3DPhysicsServer3D::parallel_joint_make);
		ClassDB::bind_method(D_METHOD("parallel_joint_set_frames", "joint", "frame_a", "frame_b"), &Box3DPhysicsServer3D::parallel_joint_set_frames);
		ClassDB::bind_method(D_METHOD("motion_lock_joint_create", "body_a", "frame_a", "body_b", "frame_b"), &Box3DPhysicsServer3D::motion_lock_joint_create);
		ClassDB::bind_method(D_METHOD("motion_lock_joint_make", "joint", "body_a", "frame_a", "body_b", "frame_b"), &Box3DPhysicsServer3D::motion_lock_joint_make);
		ClassDB::bind_method(D_METHOD("motion_lock_joint_set_frames", "joint", "frame_a", "frame_b"), &Box3DPhysicsServer3D::motion_lock_joint_set_frames);
		ClassDB::bind_method(D_METHOD("parallel_joint_set_spring", "joint", "hertz", "damping_ratio", "max_torque"), &Box3DPhysicsServer3D::parallel_joint_set_spring);
		ClassDB::bind_method(D_METHOD("parallel_joint_get_state", "joint"), &Box3DPhysicsServer3D::parallel_joint_get_state);
		ClassDB::bind_method(D_METHOD("motion_lock_joint_set_linear_lock", "joint", "axis", "enabled"), &Box3DPhysicsServer3D::motion_lock_joint_set_linear_lock);
		ClassDB::bind_method(D_METHOD("motion_lock_joint_set_angular_lock", "joint", "enabled"), &Box3DPhysicsServer3D::motion_lock_joint_set_angular_lock);
		ClassDB::bind_method(D_METHOD("motion_lock_joint_get_state", "joint"), &Box3DPhysicsServer3D::motion_lock_joint_get_state);
		ClassDB::bind_method(D_METHOD("motor_joint_create", "body_a", "frame_a", "body_b", "frame_b"), &Box3DPhysicsServer3D::motor_joint_create);
		ClassDB::bind_method(D_METHOD("motor_joint_make", "joint", "body_a", "frame_a", "body_b", "frame_b"), &Box3DPhysicsServer3D::motor_joint_make);
		ClassDB::bind_method(D_METHOD("motor_joint_set_frames", "joint", "frame_a", "frame_b"), &Box3DPhysicsServer3D::motor_joint_set_frames);
		ClassDB::bind_method(D_METHOD("motor_joint_set_linear_velocity", "joint", "velocity", "max_force"), &Box3DPhysicsServer3D::motor_joint_set_linear_velocity);
		ClassDB::bind_method(D_METHOD("motor_joint_set_linear_spring", "joint", "hertz", "damping_ratio", "max_force"), &Box3DPhysicsServer3D::motor_joint_set_linear_spring);
		ClassDB::bind_method(D_METHOD("motor_joint_set_angular_velocity", "joint", "velocity", "max_torque"), &Box3DPhysicsServer3D::motor_joint_set_angular_velocity);
		ClassDB::bind_method(D_METHOD("motor_joint_set_angular_spring", "joint", "hertz", "damping_ratio", "max_torque"), &Box3DPhysicsServer3D::motor_joint_set_angular_spring);
		ClassDB::bind_method(D_METHOD("motor_joint_get_state", "joint"), &Box3DPhysicsServer3D::motor_joint_get_state);
		ClassDB::bind_method(D_METHOD("tire_joint_create", "support", "point", "normal", "chassis", "mount", "settings"), &Box3DPhysicsServer3D::tire_joint_create, DEFVAL(Dictionary()));
		ClassDB::bind_method(D_METHOD("tire_joint_make", "joint", "support", "point", "normal", "chassis", "mount", "settings"), &Box3DPhysicsServer3D::tire_joint_make, DEFVAL(Dictionary()));
		ClassDB::bind_method(D_METHOD("tire_joint_set_contact", "joint", "point", "normal"), &Box3DPhysicsServer3D::tire_joint_set_contact);
		ClassDB::bind_method(D_METHOD("tire_joint_set_mount", "joint", "mount"), &Box3DPhysicsServer3D::tire_joint_set_mount);
		ClassDB::bind_method(D_METHOD("tire_joint_set_brake_force", "joint", "force"), &Box3DPhysicsServer3D::tire_joint_set_brake_force);
		ClassDB::bind_method(D_METHOD("tire_joint_get_state", "joint"), &Box3DPhysicsServer3D::tire_joint_get_state);
		ClassDB::bind_method(D_METHOD("weld_joint_create", "body_a", "frame_a", "body_b", "frame_b"), &Box3DPhysicsServer3D::weld_joint_create);
		ClassDB::bind_method(D_METHOD("weld_joint_make", "joint", "body_a", "frame_a", "body_b", "frame_b"), &Box3DPhysicsServer3D::weld_joint_make);
		ClassDB::bind_method(D_METHOD("weld_joint_set_linear_spring", "joint", "hertz", "damping_ratio"), &Box3DPhysicsServer3D::weld_joint_set_linear_spring);
		ClassDB::bind_method(D_METHOD("weld_joint_set_angular_spring", "joint", "hertz", "damping_ratio"), &Box3DPhysicsServer3D::weld_joint_set_angular_spring);
		ClassDB::bind_method(D_METHOD("weld_joint_get_state", "joint"), &Box3DPhysicsServer3D::weld_joint_get_state);
		ClassDB::bind_method(D_METHOD("wheel_joint_make", "joint", "chassis", "frame_a", "wheel", "frame_b"), &Box3DPhysicsServer3D::wheel_joint_make);
		ClassDB::bind_method(D_METHOD("wheel_joint_create", "chassis", "frame_a", "wheel", "frame_b"), &Box3DPhysicsServer3D::wheel_joint_create);
		ClassDB::bind_method(D_METHOD("wheel_joint_set_suspension", "joint", "enabled", "suspension_hertz", "suspension_damping_ratio"), &Box3DPhysicsServer3D::wheel_joint_set_suspension);
		ClassDB::bind_method(D_METHOD("wheel_joint_set_suspension_limits", "joint", "enabled", "lower", "upper"), &Box3DPhysicsServer3D::wheel_joint_set_suspension_limits);
		ClassDB::bind_method(D_METHOD("wheel_joint_set_spin_motor", "joint", "enabled", "spin_speed", "max_spin_torque"), &Box3DPhysicsServer3D::wheel_joint_set_spin_motor);
		ClassDB::bind_method(D_METHOD("wheel_joint_set_steering", "joint", "enabled", "target_steering_angle", "steering_hertz", "steering_damping_ratio", "max_steering_torque"), &Box3DPhysicsServer3D::wheel_joint_set_steering);
		ClassDB::bind_method(D_METHOD("wheel_joint_set_steering_limits", "joint", "enabled", "lower", "upper"), &Box3DPhysicsServer3D::wheel_joint_set_steering_limits);
		ClassDB::bind_method(D_METHOD("wheel_joint_get_state", "joint"), &Box3DPhysicsServer3D::wheel_joint_get_state);
		ClassDB::bind_method(D_METHOD("distance_joint_create", "body_a", "local_a", "body_b", "local_b", "length"), &Box3DPhysicsServer3D::distance_joint_create);
		ClassDB::bind_method(D_METHOD("distance_joint_make", "joint", "body_a", "local_a", "body_b", "local_b", "length"), &Box3DPhysicsServer3D::distance_joint_make);
		ClassDB::bind_method(D_METHOD("distance_joint_set_length", "joint", "length"), &Box3DPhysicsServer3D::distance_joint_set_length);
		ClassDB::bind_method(D_METHOD("distance_joint_set_spring", "joint", "enabled", "hertz", "damping_ratio"), &Box3DPhysicsServer3D::distance_joint_set_spring);
		ClassDB::bind_method(D_METHOD("distance_joint_set_spring_force_range", "joint", "lower", "upper"), &Box3DPhysicsServer3D::distance_joint_set_spring_force_range);
		ClassDB::bind_method(D_METHOD("distance_joint_set_limits", "joint", "enabled", "lower", "upper"), &Box3DPhysicsServer3D::distance_joint_set_limits);
		ClassDB::bind_method(D_METHOD("distance_joint_set_motor", "joint", "enabled", "speed", "max_force"), &Box3DPhysicsServer3D::distance_joint_set_motor);
		ClassDB::bind_method(D_METHOD("distance_joint_get_drive", "joint"), &Box3DPhysicsServer3D::distance_joint_get_drive);
		ClassDB::bind_method(D_METHOD("slider_joint_set_motor", "joint", "enabled", "speed", "max_force"), &Box3DPhysicsServer3D::slider_joint_set_motor);
		ClassDB::bind_method(D_METHOD("slider_joint_set_spring", "joint", "enabled", "target", "hertz", "damping_ratio"), &Box3DPhysicsServer3D::slider_joint_set_spring);
		ClassDB::bind_method(D_METHOD("slider_joint_get_drive", "joint"), &Box3DPhysicsServer3D::slider_joint_get_drive);
		ClassDB::bind_method(D_METHOD("joint_set_event_thresholds", "joint", "force", "torque"), &Box3DPhysicsServer3D::joint_set_event_thresholds);
		ClassDB::bind_method(D_METHOD("joint_get_event_thresholds", "joint"), &Box3DPhysicsServer3D::joint_get_event_thresholds);
		ClassDB::bind_method(D_METHOD("space_get_joint_events", "space"), &Box3DPhysicsServer3D::space_get_joint_events);
		ClassDB::bind_method(D_METHOD("space_get_sensor_events", "space", "object"), &Box3DPhysicsServer3D::space_get_sensor_events, DEFVAL(RID()));
		ClassDB::bind_method(D_METHOD("space_get_contact_events", "space", "body"), &Box3DPhysicsServer3D::space_get_contact_events, DEFVAL(RID()));
		ClassDB::bind_method(D_METHOD("space_get_touching_pairs", "space", "body"), &Box3DPhysicsServer3D::space_get_touching_pairs, DEFVAL(RID()));
		ClassDB::bind_method(D_METHOD("space_get_contact_hit_events", "space"), &Box3DPhysicsServer3D::space_get_contact_hit_events);
		ClassDB::bind_method(D_METHOD("space_set_hit_event_threshold", "space", "value"), &Box3DPhysicsServer3D::space_set_hit_event_threshold);
		ClassDB::bind_method(D_METHOD("space_get_hit_event_threshold", "space"), &Box3DPhysicsServer3D::space_get_hit_event_threshold);
		ClassDB::bind_method(D_METHOD("body_apply_shape_wind", "body", "generation", "wind", "drag", "lift", "wake"), &Box3DPhysicsServer3D::body_apply_shape_wind);
		ClassDB::bind_method(D_METHOD("body_apply_shape_buoyancy", "body", "generation", "water_normal", "water_position", "density", "water_velocity", "linear_drag", "angular_drag", "wake"), &Box3DPhysicsServer3D::body_apply_shape_buoyancy);
		ClassDB::bind_method(D_METHOD("body_get_shape_generation", "body", "index"), &Box3DPhysicsServer3D::body_get_shape_generation);
		ClassDB::bind_method(D_METHOD("body_is_shape_generation_valid", "body", "generation"), &Box3DPhysicsServer3D::body_is_shape_generation_valid);
		ClassDB::bind_method(D_METHOD("body_set_mesh_material_slots", "body", "generation", "slots"), &Box3DPhysicsServer3D::body_set_mesh_material_slots);
		ClassDB::bind_method(D_METHOD("body_get_mesh_material_slots", "body", "generation"), &Box3DPhysicsServer3D::body_get_mesh_material_slots);
		ClassDB::bind_method(D_METHOD("body_set_shape_surface_material", "body", "generation", "friction", "restitution", "rolling_resistance", "tangent_velocity", "user_material_id", "custom_color", "slot"), &Box3DPhysicsServer3D::body_set_shape_surface_material, DEFVAL(0));
		ClassDB::bind_method(D_METHOD("body_clear_shape_surface_material", "body", "generation", "slot"), &Box3DPhysicsServer3D::body_clear_shape_surface_material, DEFVAL(0));
		ClassDB::bind_method(D_METHOD("body_set_shape_events", "body", "generation", "contacts", "hits", "sensors"), &Box3DPhysicsServer3D::body_set_shape_events);
		ClassDB::bind_method(D_METHOD("body_reset_shape_events", "body", "generation"), &Box3DPhysicsServer3D::body_reset_shape_events);
		ClassDB::bind_method(D_METHOD("body_get_shape_events", "body", "generation"), &Box3DPhysicsServer3D::body_get_shape_events);
		ClassDB::bind_method(D_METHOD("body_get_shape_mass_data", "body", "generation"), &Box3DPhysicsServer3D::body_get_shape_mass_data);
		ClassDB::bind_method(D_METHOD("body_set_shape_density", "body", "generation", "density"), &Box3DPhysicsServer3D::body_set_shape_density);
		ClassDB::bind_method(D_METHOD("body_get_shape_surface_material", "body", "generation", "slot"), &Box3DPhysicsServer3D::body_get_shape_surface_material, DEFVAL(0));
		ClassDB::bind_method(D_METHOD("object_set_shape_collision_filter", "object", "generation", "category", "mask", "group"), &Box3DPhysicsServer3D::object_set_shape_collision_filter);
		ClassDB::bind_method(D_METHOD("object_reset_shape_collision_filter", "object", "generation"), &Box3DPhysicsServer3D::object_reset_shape_collision_filter);
		ClassDB::bind_method(D_METHOD("object_get_shape_collision_filter", "object", "generation"), &Box3DPhysicsServer3D::object_get_shape_collision_filter);
		ClassDB::bind_method(D_METHOD("object_get_shape_generation", "object", "index"), &Box3DPhysicsServer3D::object_get_shape_generation);
		ClassDB::bind_method(D_METHOD("object_get_shape_aabb", "object", "generation"), &Box3DPhysicsServer3D::object_get_shape_aabb);
		ClassDB::bind_method(D_METHOD("object_cast_shape_ray", "object", "generation", "from", "to"), &Box3DPhysicsServer3D::object_cast_shape_ray);
		ClassDB::bind_method(D_METHOD("object_query_shape_point", "object", "generation", "point"), &Box3DPhysicsServer3D::object_query_shape_point);
		ClassDB::bind_method(D_METHOD("area_get_shape_overlaps", "area", "generation", "max_results"), &Box3DPhysicsServer3D::area_get_shape_overlaps);
		ClassDB::bind_method(D_METHOD("body_get_shape_instance_transform", "body", "generation"), &Box3DPhysicsServer3D::body_get_shape_instance_transform);
		ClassDB::bind_method(D_METHOD("body_set_shape_instance_transform", "body", "generation", "transform"), &Box3DPhysicsServer3D::body_set_shape_instance_transform);
		ClassDB::bind_method(D_METHOD("body_set_shape_instance_disabled", "body", "generation", "disabled"), &Box3DPhysicsServer3D::body_set_shape_instance_disabled);
		ClassDB::bind_method(D_METHOD("space_set_debug_contacts", "space", "max_contacts"), &Box3DPhysicsServer3D::_space_set_debug_contacts);
		ClassDB::bind_method(D_METHOD("space_get_debug_contacts", "space"), &Box3DPhysicsServer3D::_space_get_contacts);
		ClassDB::bind_method(D_METHOD("space_explode", "space", "position", "radius", "falloff", "impulse_density", "collision_mask"), &Box3DPhysicsServer3D::space_explode);
		ClassDB::bind_method(D_METHOD("space_get_body_motion_events", "space"), &Box3DPhysicsServer3D::space_get_body_motion_events);
		ClassDB::bind_method(D_METHOD("body_set_user_data", "body", "data"), &Box3DPhysicsServer3D::body_set_user_data);
		ClassDB::bind_method(D_METHOD("body_get_user_data", "body"), &Box3DPhysicsServer3D::body_get_user_data);
	}

private:
	Box3DSpace3D *_recording_space(const RID &p_space) const;
	static Dictionary box3d_query_identity(RID p_rid, int p_index);
	RID _bind_axis_joint(const RID &p_joint, const RID &p_body_a, const Transform3D &p_frame_a, const RID &p_body_b, const Transform3D &p_frame_b, bool p_parallel);
	RID _bind_character_joint(const RID &p_joint, const RID &p_support, const Transform3D &p_frame_a, const RID &p_character, const Transform3D &p_frame_b, bool p_pogo, real_t p_impulse, real_t p_velocity);
	Box3DJointImpl3D *_get_native_joint(const RID &p_joint) const;
	b3ShapeId _get_dynamic_shape(const RID &p_body, uint64_t p_generation) const;
	Box3DShapedObjectImpl3D* _get_shaped_object(const RID& p_rid) const;

	// Godot passes a space RID to the area API to reach that space's default area.
	RID _resolve_area_rid(const RID& p_rid) const;

	// Destroys every collision exception referencing a body, both directions.
	void _clear_collision_exceptions(Box3DBodyImpl3D* p_body);

	static Box3DPhysicsServer3D* singleton;

	RID_PtrOwner<Box3DSpace3D> space_owner;
	RID_PtrOwner<Box3DSoftBodyImpl3D> soft_body_owner;
	RID_PtrOwner<Box3DBodyImpl3D> body_owner;
	RID_PtrOwner<Box3DAreaImpl3D> area_owner;
	RID_PtrOwner<Box3DShapeImpl3D> shape_owner;
	RID_PtrOwner<Box3DJointImpl3D> joint_owner;

	HashSet<Box3DSpace3D*> active_spaces;
	LocalVector<RID> deferred_space_frees;
	bool flushing_queries = false;
	// Narrows the reverse lookup when freeing a body, since exceptions are stored one-sided.
	HashSet<Box3DBodyImpl3D*> bodies_with_exceptions;
	bool active = true;
};
