#pragma once

#include "../containers/rid_owner.hpp"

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
	void space_set_restitution_threshold(const RID &p_space, real_t p_value);
	real_t space_get_restitution_threshold(const RID &p_space) const;
	void space_set_maximum_linear_speed(const RID &p_space, real_t p_value);
	real_t space_get_maximum_linear_speed(const RID &p_space) const;
	void space_set_substeps(const RID &p_space, int32_t p_value);
	int32_t space_get_substeps(const RID &p_space) const;
	void space_set_contact_tuning(const RID &p_space, const Vector3 &p_value);
	Vector3 space_get_contact_tuning(const RID &p_space) const;
	bool space_is_mutable(const RID &p_space) const;
	bool space_set_sleep_thresholds(const RID &p_space, real_t p_linear, real_t p_angular);
	Vector2 space_get_sleep_thresholds(const RID &p_space) const;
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

	uint64_t body_get_shape_generation(const RID &p_body, int32_t p_index) const;
	bool body_is_shape_generation_valid(const RID &p_body, uint64_t p_generation) const;
	Variant body_get_shape_instance_transform(const RID &p_body, uint64_t p_generation) const;
	bool body_set_shape_instance_transform(const RID &p_body, uint64_t p_generation, const Transform3D &p_transform);
	bool body_set_shape_instance_disabled(const RID &p_body, uint64_t p_generation, bool p_disabled);

	bool object_set_collision_filter(const RID &p_object, uint64_t p_category, uint64_t p_mask, int32_t p_group);
	Dictionary object_get_collision_filter(const RID &p_object) const;
	Array space_intersect_point64(const RID &p_space, const Vector3 &p_position, uint64_t p_mask, bool p_bodies, bool p_areas, const TypedArray<RID> &p_exclude, int32_t p_max_results) const;
	Dictionary space_intersect_ray64(const RID &p_space, const Vector3 &p_from, const Vector3 &p_to, uint64_t p_mask, bool p_bodies, bool p_areas, const TypedArray<RID> &p_exclude, bool p_hit_from_inside) const;

	Array space_overlap_shape64(const RID &p_space, const Ref<PhysicsShapeQueryParameters3D> &p_parameters, uint64_t p_mask, int32_t p_max_results) const;
	Dictionary space_cast_shape64(const RID &p_space, const Ref<PhysicsShapeQueryParameters3D> &p_parameters, uint64_t p_mask) const;

	bool body_enable_hit_events(const RID &p_body, bool p_enabled);
	bool body_are_hit_events_enabled(const RID &p_body) const;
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
		ClassDB::bind_method(D_METHOD("space_set_restitution_threshold", "space", "value"), &Box3DPhysicsServer3D::space_set_restitution_threshold);
		ClassDB::bind_method(D_METHOD("space_get_restitution_threshold", "space"), &Box3DPhysicsServer3D::space_get_restitution_threshold);
		ClassDB::bind_method(D_METHOD("space_set_maximum_linear_speed", "space", "value"), &Box3DPhysicsServer3D::space_set_maximum_linear_speed);
		ClassDB::bind_method(D_METHOD("space_get_maximum_linear_speed", "space"), &Box3DPhysicsServer3D::space_get_maximum_linear_speed);
		ClassDB::bind_method(D_METHOD("space_set_substeps", "space", "value"), &Box3DPhysicsServer3D::space_set_substeps);
		ClassDB::bind_method(D_METHOD("space_get_substeps", "space"), &Box3DPhysicsServer3D::space_get_substeps);
		ClassDB::bind_method(D_METHOD("space_set_contact_tuning", "space", "value"), &Box3DPhysicsServer3D::space_set_contact_tuning);
		ClassDB::bind_method(D_METHOD("space_get_contact_tuning", "space"), &Box3DPhysicsServer3D::space_get_contact_tuning);
		ClassDB::bind_method(D_METHOD("space_is_mutable", "space"), &Box3DPhysicsServer3D::space_is_mutable);
	ClassDB::bind_method(D_METHOD("space_set_sleep_thresholds", "space", "linear", "angular"), &Box3DPhysicsServer3D::space_set_sleep_thresholds);
	ClassDB::bind_method(D_METHOD("space_get_sleep_thresholds", "space"), &Box3DPhysicsServer3D::space_get_sleep_thresholds);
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
		ClassDB::bind_method(D_METHOD("space_intersect_point64", "space", "position", "mask", "bodies", "areas", "exclude", "max_results"), &Box3DPhysicsServer3D::space_intersect_point64);
		ClassDB::bind_method(D_METHOD("space_intersect_ray64", "space", "from", "to", "mask", "bodies", "areas", "exclude", "hit_from_inside"), &Box3DPhysicsServer3D::space_intersect_ray64);
		ClassDB::bind_method(D_METHOD("space_overlap_shape64", "space", "parameters", "mask", "max_results"), &Box3DPhysicsServer3D::space_overlap_shape64);
		ClassDB::bind_method(D_METHOD("space_cast_shape64", "space", "parameters", "mask"), &Box3DPhysicsServer3D::space_cast_shape64);
		ClassDB::bind_method(D_METHOD("body_enable_hit_events", "body", "enabled"), &Box3DPhysicsServer3D::body_enable_hit_events);
		ClassDB::bind_method(D_METHOD("body_are_hit_events_enabled", "body"), &Box3DPhysicsServer3D::body_are_hit_events_enabled);
		ClassDB::bind_method(D_METHOD("space_get_contact_hit_events", "space"), &Box3DPhysicsServer3D::space_get_contact_hit_events);
		ClassDB::bind_method(D_METHOD("space_set_hit_event_threshold", "space", "value"), &Box3DPhysicsServer3D::space_set_hit_event_threshold);
		ClassDB::bind_method(D_METHOD("space_get_hit_event_threshold", "space"), &Box3DPhysicsServer3D::space_get_hit_event_threshold);
		ClassDB::bind_method(D_METHOD("body_get_shape_generation", "body", "index"), &Box3DPhysicsServer3D::body_get_shape_generation);
		ClassDB::bind_method(D_METHOD("body_is_shape_generation_valid", "body", "generation"), &Box3DPhysicsServer3D::body_is_shape_generation_valid);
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
