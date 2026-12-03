#pragma once

#include <godot_cpp/classes/engine.hpp>
#include <godot_cpp/classes/physics_server2d_extension.hpp>
#include <godot_cpp/templates/hash_set.hpp>
#include <godot_cpp/templates/rid_owner.hpp>

#include "bodies/box2d_area_2d.h"
#include "bodies/box2d_body_2d.h"
#include "joints/box2d_joint_2d.h"
#include "spaces/box2d_space_2d.h"

#include "box2d_globals.h"
#include "box2d_project_settings.h"

using namespace godot;

class Box2DPhysicsServer2D : public PhysicsServer2DExtension {
	GDCLASS(Box2DPhysicsServer2D, PhysicsServer2DExtension);

public:
	bool space_set_execution_mode(const RID &p_space, int32_t p_mode);
	int32_t space_get_execution_mode(const RID &p_space) const;
	uint64_t space_get_last_step_thread_id(const RID &p_space) const;

	void space_enable_sleeping(const RID &p_space, bool p_enabled);
	bool space_is_sleeping_enabled(const RID &p_space) const;
	void space_enable_continuous(const RID &p_space, bool p_enabled);
	bool space_is_continuous_enabled(const RID &p_space) const;
	void space_enable_warm_starting(const RID &p_space, bool p_enabled);
	bool space_is_warm_starting_enabled(const RID &p_space) const;
	void space_set_restitution_threshold(const RID &p_space, real_t p_value);
	real_t space_get_restitution_threshold(const RID &p_space) const;
	void space_set_hit_event_threshold(const RID &p_space, real_t p_value);
	real_t space_get_hit_event_threshold(const RID &p_space) const;
	void space_set_maximum_linear_speed(const RID &p_space, real_t p_value);
	real_t space_get_maximum_linear_speed(const RID &p_space) const;
	Dictionary space_get_profile(const RID &p_space) const;
	Dictionary space_get_counters(const RID &p_space) const;

	void space_set_substeps(const RID &p_space, int32_t p_value);
	int32_t space_get_substeps(const RID &p_space) const;
	void space_set_contact_tuning(const RID &p_space, const Vector3 &p_value);
	Vector3 space_get_contact_tuning(const RID &p_space) const;
	void space_set_joint_tuning(const RID &p_space, const Vector2 &p_value);
	Vector2 space_get_joint_tuning(const RID &p_space) const;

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
	uint64_t body_get_shape_generation(const RID &p_body, int32_t p_index) const;
	bool body_is_shape_generation_valid(const RID &p_body, uint64_t p_generation) const;
	Variant body_get_shape_instance_transform(const RID &p_body, uint64_t p_generation) const;
	bool body_set_shape_instance_transform(const RID &p_body, uint64_t p_generation, const Transform2D &p_transform);
	bool body_set_shape_instance_disabled(const RID &p_body, uint64_t p_generation, bool p_disabled);

	bool object_set_collision_filter(const RID &p_object, uint64_t p_category, uint64_t p_mask, int32_t p_group);
	Dictionary object_get_collision_filter(const RID &p_object) const;
	Array space_intersect_point64(const RID &p_space, const Vector2 &p_position, uint64_t p_mask, bool p_bodies, bool p_areas, const TypedArray<RID> &p_exclude, int32_t p_max_results) const;
	Dictionary space_intersect_ray64(const RID &p_space, const Vector2 &p_from, const Vector2 &p_to, uint64_t p_mask, bool p_bodies, bool p_areas, const TypedArray<RID> &p_exclude, bool p_hit_from_inside) const;

	Array space_intersect_shape64(const RID &p_space, const Ref<PhysicsShapeQueryParameters2D> &p_parameters, uint64_t p_mask, int32_t p_max_results) const;
	Array space_cast_shape64(const RID &p_space, const Ref<PhysicsShapeQueryParameters2D> &p_parameters, uint64_t p_mask, int32_t p_max_results) const;

	bool body_enable_hit_events(const RID &p_body, bool p_enabled);
	bool body_are_hit_events_enabled(const RID &p_body) const;
	Array space_get_contact_hit_events(const RID &p_space) const;

	void space_explode(const RID &p_space, const Vector2 &p_position, real_t p_radius, real_t p_falloff, real_t p_impulse_density, uint64_t p_collision_mask);
	PackedVector2Array body_collide_shape_contacts(const RID &p_body, int32_t p_body_shape, const RID &p_shape, const Transform2D &p_transform, const Vector2 &p_motion, int32_t p_max_results);
	PackedVector2Array space_get_debug_contacts(const RID &p_space) const;
	static Box2DPhysicsServer2D *get_singleton();

	RID _world_boundary_shape_create() override;
	RID _separation_ray_shape_create() override;
	RID _segment_shape_create() override;
	RID _circle_shape_create() override;
	RID _rectangle_shape_create() override;
	RID _capsule_shape_create() override;
	RID _convex_polygon_shape_create() override;
	RID _concave_polygon_shape_create() override;
	void _shape_set_data(const RID &p_shape, const Variant &p_data) override;
	void _shape_set_custom_solver_bias(const RID &p_shape, float p_bias) override;
	PhysicsServer2D::ShapeType _shape_get_type(const RID &p_shape) const override;
	Variant _shape_get_data(const RID &p_shape) const override;
	float _shape_get_custom_solver_bias(const RID &p_shape) const override;
	bool _shape_collide(const RID &p_shape_A, const Transform2D &p_xform_A, const Vector2 &p_motion_A, const RID &p_shape_B, const Transform2D &p_xform_B, const Vector2 &p_motion_B, void *p_results, int32_t p_result_max, int32_t *p_result_count) override;

	RID _space_create() override;
	void _space_set_active(const RID &p_space, bool p_active) override;
	bool _space_is_active(const RID &p_space) const override;
	void _space_set_param(const RID &p_space, PhysicsServer2D::SpaceParameter p_param, float p_value) override;
	float _space_get_param(const RID &p_space, PhysicsServer2D::SpaceParameter p_param) const override;
	PhysicsDirectSpaceState2D *_space_get_direct_state(const RID &p_space) override;
	void _space_set_debug_contacts(const RID &p_space, int32_t p_max_contacts) override;
	PackedVector2Array _space_get_contacts(const RID &p_space) const override;
	int32_t _space_get_contact_count(const RID &p_space) const override;

	Array space_get_body_move_events(const RID &p_space) const;
	Array space_get_body_motion_events(const RID &p_space) const;

	RID _area_create() override;
	void _area_set_space(const RID &p_area, const RID &p_space) override;
	RID _area_get_space(const RID &p_area) const override;
	void _area_add_shape(const RID &p_area, const RID &p_shape, const Transform2D &p_transform, bool p_disabled) override;
	void _area_set_shape(const RID &p_area, int32_t p_shape_idx, const RID &p_shape) override;
	void _area_set_shape_transform(const RID &p_area, int32_t p_shape_idx, const Transform2D &p_transform) override;
	void _area_set_shape_disabled(const RID &p_area, int32_t p_shape_idx, bool p_disabled) override;
	int32_t _area_get_shape_count(const RID &p_area) const override;
	RID _area_get_shape(const RID &p_area, int32_t p_shape_idx) const override;
	Transform2D _area_get_shape_transform(const RID &p_area, int32_t p_shape_idx) const override;
	void _area_remove_shape(const RID &p_area, int32_t p_shape_idx) override;
	void _area_clear_shapes(const RID &p_area) override;
	void _area_attach_object_instance_id(const RID &p_area, uint64_t p_id) override;
	uint64_t _area_get_object_instance_id(const RID &p_area) const override;
	void _area_attach_canvas_instance_id(const RID &p_area, uint64_t p_id) override;
	uint64_t _area_get_canvas_instance_id(const RID &p_area) const override;
	void _area_set_param(const RID &p_area, PhysicsServer2D::AreaParameter p_param, const Variant &p_value) override;
	void _area_set_transform(const RID &p_area, const Transform2D &p_transform) override;
	Variant _area_get_param(const RID &p_area, PhysicsServer2D::AreaParameter p_param) const override;
	Transform2D _area_get_transform(const RID &p_area) const override;
	void _area_set_collision_layer(const RID &p_area, uint32_t p_layer) override;
	uint32_t _area_get_collision_layer(const RID &p_area) const override;
	void _area_set_collision_mask(const RID &p_area, uint32_t p_mask) override;
	uint32_t _area_get_collision_mask(const RID &p_area) const override;
	void _area_set_monitorable(const RID &p_area, bool p_monitorable) override;
	void _area_set_pickable(const RID &p_area, bool p_pickable) override;
	void _area_set_monitor_callback(const RID &p_area, const Callable &p_callback) override;
	void _area_set_area_monitor_callback(const RID &p_area, const Callable &p_callback) override;

	RID _body_create() override;
	void _body_set_space(const RID &p_body, const RID &p_space) override;
	RID _body_get_space(const RID &p_body) const override;
	void _body_set_mode(const RID &p_body, PhysicsServer2D::BodyMode p_mode) override;
	PhysicsServer2D::BodyMode _body_get_mode(const RID &p_body) const override;

	void body_set_user_data(const RID &p_body, const Variant &p_variant) const;
	Variant body_get_user_data(const RID &p_body) const;

	void _body_add_shape(const RID &p_body, const RID &p_shape, const Transform2D &p_transform, bool p_disabled) override;
	void _body_set_shape(const RID &p_body, int32_t p_shape_idx, const RID &p_shape) override;
	void _body_set_shape_transform(const RID &p_body, int32_t p_shape_idx, const Transform2D &p_transform) override;
	int32_t _body_get_shape_count(const RID &p_body) const override;
	RID _body_get_shape(const RID &p_body, int32_t p_shape_idx) const override;
	Transform2D _body_get_shape_transform(const RID &p_body, int32_t p_shape_idx) const override;
	void _body_set_shape_disabled(const RID &p_body, int32_t p_shape_idx, bool p_disabled) override;
	void _body_set_shape_as_one_way_collision(const RID &p_body, int32_t p_shape_idx, bool p_enable, float p_margin, const Vector2 &p_direction) override;
	void _body_remove_shape(const RID &p_body, int32_t p_shape_idx) override;
	void _body_clear_shapes(const RID &p_body) override;
	void _body_attach_object_instance_id(const RID &p_body, uint64_t p_id) override;
	uint64_t _body_get_object_instance_id(const RID &p_body) const override;
	void _body_attach_canvas_instance_id(const RID &p_body, uint64_t p_id) override;
	uint64_t _body_get_canvas_instance_id(const RID &p_body) const override;

	void _body_set_continuous_collision_detection_mode(const RID &p_body, PhysicsServer2D::CCDMode p_mode) override;
	PhysicsServer2D::CCDMode _body_get_continuous_collision_detection_mode(const RID &p_body) const override;
	void _body_set_collision_layer(const RID &p_body, uint32_t p_layer) override;
	uint32_t _body_get_collision_layer(const RID &p_body) const override;
	void _body_set_collision_mask(const RID &p_body, uint32_t p_mask) override;
	uint32_t _body_get_collision_mask(const RID &p_body) const override;
	void _body_set_collision_priority(const RID &p_body, float p_priority) override;
	float _body_get_collision_priority(const RID &p_body) const override;
	void _body_set_param(const RID &p_body, PhysicsServer2D::BodyParameter p_param, const Variant &p_value) override;
	Variant _body_get_param(const RID &p_body, PhysicsServer2D::BodyParameter p_param) const override;
	void _body_reset_mass_properties(const RID &p_body) override;
	void _body_set_state(const RID &p_body, PhysicsServer2D::BodyState p_state, const Variant &p_value) override;
	Variant _body_get_state(const RID &p_body, PhysicsServer2D::BodyState p_state) const override;

	void _body_apply_central_impulse(const RID &p_body, const Vector2 &p_impulse) override;
	void _body_apply_torque_impulse(const RID &p_body, float p_impulse) override;
	void _body_apply_impulse(const RID &p_body, const Vector2 &p_impulse, const Vector2 &p_position) override;
	void _body_apply_central_force(const RID &p_body, const Vector2 &p_force) override;
	void _body_apply_force(const RID &p_body, const Vector2 &p_force, const Vector2 &p_position) override;
	void _body_apply_torque(const RID &p_body, float p_torque) override;
	void _body_add_constant_central_force(const RID &p_body, const Vector2 &p_force) override;
	void _body_add_constant_force(const RID &p_body, const Vector2 &p_force, const Vector2 &p_position) override;
	void _body_add_constant_torque(const RID &p_body, float p_torque) override;
	void _body_set_constant_force(const RID &p_body, const Vector2 &p_force) override;
	Vector2 _body_get_constant_force(const RID &p_body) const override;
	virtual void _body_set_constant_torque(const RID &p_body, float p_torque) override;
	float _body_get_constant_torque(const RID &p_body) const override;
	void _body_set_axis_velocity(const RID &p_body, const Vector2 &p_axis_velocity) override;
	void _body_add_collision_exception(const RID &p_body, const RID &p_excepted_body) override;
	void _body_remove_collision_exception(const RID &p_body, const RID &p_excepted_body) override;
	TypedArray<RID> _body_get_collision_exceptions(const RID &p_body) const override;
	void _body_set_max_contacts_reported(const RID &p_body, int32_t p_amount) override;
	int32_t _body_get_max_contacts_reported(const RID &p_body) const override;
	void _body_set_contacts_reported_depth_threshold(const RID &p_body, float p_threshold) override;
	float _body_get_contacts_reported_depth_threshold(const RID &p_body) const override;
	void _body_set_omit_force_integration(const RID &p_body, bool p_enable) override;
	bool _body_is_omitting_force_integration(const RID &p_body) const override;
	void _body_set_state_sync_callback(const RID &p_body, const Callable &p_callable) override;
	void _body_set_force_integration_callback(const RID &p_body, const Callable &p_callable, const Variant &p_userdata) override;

	bool _body_collide_shape(const RID &p_body, int32_t p_body_shape, const RID &p_shape, const Transform2D &p_shape_xform, const Vector2 &p_motion, void *p_results, int32_t p_result_max, int32_t *p_result_count) override;

	void _body_set_pickable(const RID &p_body, bool p_pickable) override;
	PhysicsDirectBodyState2D *_body_get_direct_state(const RID &p_body) override;
	bool _body_test_motion(const RID &p_body, const Transform2D &p_from, const Vector2 &p_motion, float p_margin, bool p_collide_separation_ray, bool p_recovery_as_collision, PhysicsServer2DExtensionMotionResult *p_result) const override;

	RID _joint_create() override;
	void _joint_clear(const RID &p_joint) override;
	void _joint_set_param(const RID &p_joint, PhysicsServer2D::JointParam p_param, float p_value) override;
	float _joint_get_param(const RID &p_joint, PhysicsServer2D::JointParam p_param) const override;
	void _joint_disable_collisions_between_bodies(const RID &p_joint, bool p_disable) override;
	bool _joint_is_disabled_collisions_between_bodies(const RID &p_joint) const override;

	void _joint_make_pin(const RID &p_joint, const Vector2 &p_anchor, const RID &p_body_a, const RID &p_body_b) override;
	void _joint_make_groove(const RID &p_joint, const Vector2 &p_a_groove1, const Vector2 &p_a_groove2, const Vector2 &p_b_anchor, const RID &p_body_a, const RID &p_body_b) override;
	void _joint_make_damped_spring(const RID &p_joint, const Vector2 &p_anchor_a, const Vector2 &p_anchor_b, const RID &p_body_a, const RID &p_body_b) override;

	void _pin_joint_set_flag(const RID &p_joint, PhysicsServer2D::PinJointFlag p_flag, bool p_enabled) override;
	bool _pin_joint_get_flag(const RID &p_joint, PhysicsServer2D::PinJointFlag p_flag) const override;
	void _pin_joint_set_param(const RID &p_joint, PhysicsServer2D::PinJointParam p_param, float p_value) override;
	float _pin_joint_get_param(const RID &p_joint, PhysicsServer2D::PinJointParam p_param) const override;

	virtual void _damped_spring_joint_set_param(const RID &p_joint, PhysicsServer2D::DampedSpringParam p_param, float p_value) override;
	virtual float _damped_spring_joint_get_param(const RID &p_joint, PhysicsServer2D::DampedSpringParam p_param) const override;
	PhysicsServer2D::JointType _joint_get_type(const RID &p_joint) const override;

	void _free_rid(const RID &p_rid) override;
	void _set_active(bool p_active) override;
	void _init() override;
	void _step(float p_step) override;
	void _sync() override {};
	void _flush_queries() override;
	void _end_sync() override {};
	void _finish() override;
	bool _is_flushing_queries() const override;
	int32_t _get_process_info(PhysicsServer2D::ProcessInfo p_process_info) override;

	Box2DPhysicsServer2D();
	~Box2DPhysicsServer2D();

	Box2DShape2D *get_shape(const RID &p_rid) const { return shape_owner.get_or_null(p_rid); }

private:
	static void _bind_methods();

	bool active = true;
	bool flushing_queries;

	LocalVector<Box2DBody2D *> bodies_to_delete;
	LocalVector<Box2DArea2D *> areas_to_delete;

	mutable RID_PtrOwner<Box2DSpace2D> space_owner;
	mutable RID_PtrOwner<Box2DBody2D> body_owner;
	mutable RID_PtrOwner<Box2DArea2D> area_owner;
	mutable RID_PtrOwner<Box2DShape2D> shape_owner;
	mutable RID_PtrOwner<Box2DJoint2D> joint_owner;

	HashSet<Box2DSpace2D *> active_spaces;

	static Box2DPhysicsServer2D *singleton;
};
