#include <godot_cpp/classes/os.hpp>
#include <godot_cpp/classes/node.hpp>
#include <cmath>
#include <godot_cpp/classes/physics_shape_query_parameters3d.hpp>
#include "../spaces/box3d_query_filter_3d.hpp"
#include "box3d_physics_server_3d.hpp"

#include "../joints/box3d_cone_twist_joint_impl_3d.hpp"
#include "../joints/box3d_filter_joint_impl_3d.hpp"
#include "../joints/box3d_generic_6dof_joint_impl_3d.hpp"
#include "../joints/box3d_hinge_joint_impl_3d.hpp"
#include "../joints/box3d_joint_impl_3d.hpp"
#include "../joints/box3d_pin_joint_impl_3d.hpp"
#include "../joints/box3d_slider_joint_impl_3d.hpp"
#include "../joints/box3d_spherical_joint_impl_3d.hpp"
#include "../misc/type_conversions.hpp"
#include "../objects/box3d_area_impl_3d.hpp"
#include "../objects/box3d_body_impl_3d.hpp"
#include "../objects/box3d_physics_direct_body_state_3d.hpp"
#include "../objects/box3d_shaped_object_impl_3d.hpp"
#include "../objects/box3d_soft_body_impl_3d.hpp"
#include "../shapes/box3d_box_shape_impl_3d.hpp"
#include "../shapes/box3d_capsule_shape_impl_3d.hpp"
#include "../shapes/box3d_concave_polygon_shape_impl_3d.hpp"
#include "../shapes/box3d_convex_polygon_shape_impl_3d.hpp"
#include "../shapes/box3d_cylinder_shape_impl_3d.hpp"
#include "../shapes/box3d_heightmap_shape_impl_3d.hpp"
#include "../shapes/box3d_separation_ray_shape_impl_3d.hpp"
#include "../shapes/box3d_shape_impl_3d.hpp"
#include "../shapes/box3d_sphere_shape_impl_3d.hpp"
#include "../shapes/box3d_world_boundary_shape_impl_3d.hpp"
#include "../spaces/box3d_physics_direct_space_state_3d.hpp"
#include "../spaces/box3d_space_3d.hpp"

#include <box3d/box3d.h>
#include <box3d/constants.h>

Box3DPhysicsServer3D* Box3DPhysicsServer3D::singleton = nullptr;

Box3DPhysicsServer3D::Box3DPhysicsServer3D() {
	singleton = this;
}

Box3DPhysicsServer3D::~Box3DPhysicsServer3D() {
	if (singleton == this) {
		singleton = nullptr;
	}
}

Box3DShapedObjectImpl3D* Box3DPhysicsServer3D::_get_shaped_object(const RID& p_rid) const {
	if (Box3DBodyImpl3D* body = body_owner.get_or_null(p_rid)) {
		return body;
	}
	if (Box3DAreaImpl3D* area = area_owner.get_or_null(p_rid)) {
		return area;
	}
	return nullptr;
}

void Box3DPhysicsServer3D::_clear_collision_exceptions(Box3DBodyImpl3D* p_body) {
	for (const KeyValue<RID, Box3DFilterJointImpl3D*>& entry : p_body->get_collision_exceptions()) {
		memdelete(entry.value);
	}
	p_body->get_collision_exceptions().clear();

	// Exceptions are stored one-sided, so other bodies may still reference this one.
	const RID rid = p_body->get_rid();
	for (Box3DBodyImpl3D* other : bodies_with_exceptions) {
		if (other == p_body) {
			continue;
		}
		HashMap<RID, Box3DFilterJointImpl3D*>::Iterator entry = other->get_collision_exceptions().find(rid);
		if (entry) {
			memdelete(entry->value);
			other->get_collision_exceptions().remove(entry);
		}
	}
	bodies_with_exceptions.erase(p_body);
}

RID Box3DPhysicsServer3D::_resolve_area_rid(const RID& p_rid) const {
	const Box3DSpace3D* space = space_owner.get_or_null(p_rid);
	if (space == nullptr) {
		return p_rid;
	}
	const Box3DAreaImpl3D* default_area = space->get_default_area();
	ERR_FAIL_NULL_V(default_area, p_rid);
	return default_area->get_rid();
}

// --- Shapes ---

RID Box3DPhysicsServer3D::_world_boundary_shape_create() {
	auto* shape = memnew(Box3DWorldBoundaryShapeImpl3D);
	const RID rid = shape_owner.make_rid(shape);
	shape->set_rid(rid);
	return rid;
}

RID Box3DPhysicsServer3D::_separation_ray_shape_create() {
	auto* shape = memnew(Box3DSeparationRayShapeImpl3D);
	const RID rid = shape_owner.make_rid(shape);
	shape->set_rid(rid);
	return rid;
}

RID Box3DPhysicsServer3D::_sphere_shape_create() {
	auto* shape = memnew(Box3DSphereShapeImpl3D);
	const RID rid = shape_owner.make_rid(shape);
	shape->set_rid(rid);
	return rid;
}

RID Box3DPhysicsServer3D::_box_shape_create() {
	auto* shape = memnew(Box3DBoxShapeImpl3D);
	const RID rid = shape_owner.make_rid(shape);
	shape->set_rid(rid);
	return rid;
}

RID Box3DPhysicsServer3D::_capsule_shape_create() {
	auto* shape = memnew(Box3DCapsuleShapeImpl3D);
	const RID rid = shape_owner.make_rid(shape);
	shape->set_rid(rid);
	return rid;
}

RID Box3DPhysicsServer3D::_cylinder_shape_create() {
	auto* shape = memnew(Box3DCylinderShapeImpl3D);
	const RID rid = shape_owner.make_rid(shape);
	shape->set_rid(rid);
	return rid;
}

RID Box3DPhysicsServer3D::_convex_polygon_shape_create() {
	auto* shape = memnew(Box3DConvexPolygonShapeImpl3D);
	const RID rid = shape_owner.make_rid(shape);
	shape->set_rid(rid);
	return rid;
}

RID Box3DPhysicsServer3D::_concave_polygon_shape_create() {
	auto* shape = memnew(Box3DConcavePolygonShapeImpl3D);
	const RID rid = shape_owner.make_rid(shape);
	shape->set_rid(rid);
	return rid;
}

RID Box3DPhysicsServer3D::_heightmap_shape_create() {
	auto* shape = memnew(Box3DHeightMapShapeImpl3D);
	const RID rid = shape_owner.make_rid(shape);
	shape->set_rid(rid);
	return rid;
}

RID Box3DPhysicsServer3D::_custom_shape_create() {
	ERR_FAIL_V_MSG(RID(), "Box3D: custom shapes are not supported.");
}

void Box3DPhysicsServer3D::_shape_set_data(const RID& p_shape, const Variant& p_data) {
	Box3DShapeImpl3D* shape = shape_owner.get_or_null(p_shape);
	ERR_FAIL_NULL(shape);
	shape->notify_owners_shape_data_will_change();
	shape->set_data(p_data);
	shape->notify_owners_shape_data_changed();
}

void Box3DPhysicsServer3D::_shape_set_custom_solver_bias(const RID& p_shape, real_t p_bias) {
	Box3DShapeImpl3D* shape = shape_owner.get_or_null(p_shape);
	ERR_FAIL_NULL(shape);
	ERR_FAIL_COND(!std::isfinite(p_bias) || p_bias < 0.0 || p_bias > 1.0);
	if (shape->get_custom_solver_bias() == p_bias) {
		return;
	}
	shape->notify_owners_shape_data_will_change();
	shape->set_custom_solver_bias(p_bias);
	shape->notify_owners_shape_data_changed();
}

void Box3DPhysicsServer3D::_shape_set_margin(const RID& p_shape, real_t p_margin) {
	// No Box3D equivalent (Box3D shapes have no configurable collision margin).
}

real_t Box3DPhysicsServer3D::_shape_get_margin(const RID& p_shape) const {
	return 0.0;
}

PhysicsServer3D::ShapeType Box3DPhysicsServer3D::_shape_get_type(const RID& p_shape) const {
	Box3DShapeImpl3D* shape = shape_owner.get_or_null(p_shape);
	ERR_FAIL_NULL_V(shape, PhysicsServer3D::SHAPE_CUSTOM);
	return shape->get_type();
}

Variant Box3DPhysicsServer3D::_shape_get_data(const RID& p_shape) const {
	Box3DShapeImpl3D* shape = shape_owner.get_or_null(p_shape);
	ERR_FAIL_NULL_V(shape, Variant());
	return shape->get_data();
}

real_t Box3DPhysicsServer3D::_shape_get_custom_solver_bias(const RID& p_shape) const {
	Box3DShapeImpl3D* shape = shape_owner.get_or_null(p_shape);
	ERR_FAIL_NULL_V(shape, 0.0);
	return shape->get_custom_solver_bias();
}

// --- Space ---

RID Box3DPhysicsServer3D::_space_create() {
	if (b3GetWorldCount() >= B3_MAX_WORLDS) { return RID(); }
	auto* space = memnew(Box3DSpace3D);
	const RID rid = space_owner.make_rid(space);
	space->set_rid(rid);

	const RID default_area_rid = _area_create();
	Box3DAreaImpl3D* default_area = area_owner.get_or_null(default_area_rid);
	ERR_FAIL_NULL_V(default_area, rid);
	default_area->set_default_area(true);
	default_area->set_space(space);
	space->set_default_area(default_area);

	return rid;
}

void Box3DPhysicsServer3D::_space_set_active(const RID& p_space, bool p_active) {
	Box3DSpace3D* space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	space->set_active(p_active);
	if (p_active) {
		active_spaces.insert(space);
	} else {
		active_spaces.erase(space);
	}
}

bool Box3DPhysicsServer3D::_space_is_active(const RID& p_space) const {
	Box3DSpace3D* space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, false);
	return space->is_active();
}

void Box3DPhysicsServer3D::_space_set_param(const RID& p_space, PhysicsServer3D::SpaceParameter p_param, real_t p_value) {
	if (p_param == PhysicsServer3D::SPACE_PARAM_BODY_LINEAR_VELOCITY_SLEEP_THRESHOLD || p_param == PhysicsServer3D::SPACE_PARAM_BODY_ANGULAR_VELOCITY_SLEEP_THRESHOLD) {
		const Vector2 current = space_get_sleep_thresholds(p_space);
		ERR_FAIL_COND(current.x < 0);
		ERR_FAIL_COND(!space_set_sleep_thresholds(p_space, p_param == PhysicsServer3D::SPACE_PARAM_BODY_LINEAR_VELOCITY_SLEEP_THRESHOLD ? p_value : current.x, p_param == PhysicsServer3D::SPACE_PARAM_BODY_ANGULAR_VELOCITY_SLEEP_THRESHOLD ? p_value : current.y));
		return;
	}
	if (p_param == PhysicsServer3D::SPACE_PARAM_CONTACT_MAX_ALLOWED_PENETRATION) {
		ERR_FAIL_COND(!space_set_allowed_penetration(p_space, p_value));
		return;
	}
	if (p_param == PhysicsServer3D::SPACE_PARAM_BODY_TIME_TO_SLEEP) {
		ERR_FAIL_COND(!space_set_time_to_sleep(p_space, p_value));
		return;
	}
	Box3DSpace3D* space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(!space->set_param(p_param, p_value));
}

real_t Box3DPhysicsServer3D::_space_get_param(const RID& p_space, PhysicsServer3D::SpaceParameter p_param) const {
	if (p_param == PhysicsServer3D::SPACE_PARAM_BODY_LINEAR_VELOCITY_SLEEP_THRESHOLD) { return space_get_sleep_thresholds(p_space).x; }
	if (p_param == PhysicsServer3D::SPACE_PARAM_BODY_ANGULAR_VELOCITY_SLEEP_THRESHOLD) { return space_get_sleep_thresholds(p_space).y; }
	if (p_param == PhysicsServer3D::SPACE_PARAM_CONTACT_MAX_ALLOWED_PENETRATION) { return space_get_allowed_penetration(p_space); }
	if (p_param == PhysicsServer3D::SPACE_PARAM_BODY_TIME_TO_SLEEP) {
		return space_get_time_to_sleep(p_space);
	}
	Box3DSpace3D* space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, 0.0);
	return space->get_param(p_param);
}

PhysicsDirectSpaceState3D* Box3DPhysicsServer3D::_space_get_direct_state(const RID& p_space) {
	Box3DSpace3D* space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, nullptr);
	return space->get_direct_state();
}

void Box3DPhysicsServer3D::_space_set_debug_contacts(const RID& p_space, int32_t p_max_contacts) {
	ERR_FAIL_COND(p_max_contacts < 0 || p_max_contacts > 65536);
	Box3DSpace3D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	space->set_max_debug_contacts(p_max_contacts);
}

PackedVector3Array Box3DPhysicsServer3D::_space_get_contacts(const RID& p_space) const {
	Box3DSpace3D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, PackedVector3Array());
	return space->get_debug_contacts();
}

int32_t Box3DPhysicsServer3D::_space_get_contact_count(const RID& p_space) const {
	Box3DSpace3D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, 0);
	return space->get_debug_contact_count();
}

// --- Areas ---

RID Box3DPhysicsServer3D::_area_create() {
	auto* area = memnew(Box3DAreaImpl3D);
	const RID rid = area_owner.make_rid(area);
	area->set_rid(rid);
	return rid;
}

void Box3DPhysicsServer3D::_area_set_space(const RID& p_area, const RID& p_space) {
	Box3DAreaImpl3D* area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL(area);
	Box3DSpace3D* old_space = area->get_space();
	Box3DSpace3D* space = space_owner.get_or_null(p_space);
	if (old_space == space) {
		return;
	}
	if (old_space != nullptr) {
		old_space->unregister_area(area);
	}
	area->set_space(space);
	if (space != nullptr) {
		space->register_area(area);
	}
}

RID Box3DPhysicsServer3D::_area_get_space(const RID& p_area) const {
	Box3DAreaImpl3D* area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL_V(area, RID());
	Box3DSpace3D* space = area->get_space();
	return space != nullptr ? space->get_rid() : RID();
}

void Box3DPhysicsServer3D::_area_add_shape(const RID& p_area, const RID& p_shape, const Transform3D& p_transform, bool p_disabled) {
	Box3DAreaImpl3D* area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL(area);
	Box3DShapeImpl3D* shape = shape_owner.get_or_null(p_shape);
	ERR_FAIL_NULL(shape);
	area->add_shape(shape, p_transform, p_disabled);
}

void Box3DPhysicsServer3D::_area_set_shape(const RID& p_area, int32_t p_shape_idx, const RID& p_shape) {
	Box3DAreaImpl3D* area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL(area);
	Box3DShapeImpl3D* shape = shape_owner.get_or_null(p_shape);
	ERR_FAIL_NULL(shape);
	area->set_shape(p_shape_idx, shape);
}

void Box3DPhysicsServer3D::_area_set_shape_transform(const RID& p_area, int32_t p_shape_idx, const Transform3D& p_transform) {
	Box3DAreaImpl3D* area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL(area);
	area->set_shape_transform(p_shape_idx, p_transform);
}

void Box3DPhysicsServer3D::_area_set_shape_disabled(const RID& p_area, int32_t p_shape_idx, bool p_disabled) {
	Box3DAreaImpl3D* area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL(area);
	area->set_shape_disabled(p_shape_idx, p_disabled);
}

int32_t Box3DPhysicsServer3D::_area_get_shape_count(const RID& p_area) const {
	Box3DAreaImpl3D* area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL_V(area, 0);
	return area->get_shape_count();
}

RID Box3DPhysicsServer3D::_area_get_shape(const RID& p_area, int32_t p_shape_idx) const {
	Box3DAreaImpl3D* area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL_V(area, RID());
	Box3DShapeImpl3D* shape = area->get_shape(p_shape_idx);
	return shape != nullptr ? shape->get_rid() : RID();
}

Transform3D Box3DPhysicsServer3D::_area_get_shape_transform(const RID& p_area, int32_t p_shape_idx) const {
	Box3DAreaImpl3D* area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL_V(area, Transform3D());
	return area->get_shape_transform(p_shape_idx);
}

void Box3DPhysicsServer3D::_area_remove_shape(const RID& p_area, int32_t p_shape_idx) {
	Box3DAreaImpl3D* area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL(area);
	area->remove_shape(p_shape_idx);
}

void Box3DPhysicsServer3D::_area_clear_shapes(const RID& p_area) {
	Box3DAreaImpl3D* area = area_owner.get_or_null(p_area);
	ERR_FAIL_NULL(area);
	area->clear_shapes();
}

void Box3DPhysicsServer3D::_area_attach_object_instance_id(const RID& p_area, uint64_t p_id) {
	Box3DAreaImpl3D* area = area_owner.get_or_null(_resolve_area_rid(p_area));
	ERR_FAIL_NULL(area);
	area->set_instance_id(p_id);
}

uint64_t Box3DPhysicsServer3D::_area_get_object_instance_id(const RID& p_area) const {
	Box3DAreaImpl3D* area = area_owner.get_or_null(_resolve_area_rid(p_area));
	ERR_FAIL_NULL_V(area, 0);
	return area->get_instance_id();
}

void Box3DPhysicsServer3D::_area_set_param(const RID& p_area, PhysicsServer3D::AreaParameter p_param, const Variant& p_value) {
	Box3DAreaImpl3D* area = area_owner.get_or_null(_resolve_area_rid(p_area));
	ERR_FAIL_NULL(area);
	area->set_param(p_param, p_value);
}

void Box3DPhysicsServer3D::_area_set_transform(const RID& p_area, const Transform3D& p_transform) {
	Box3DAreaImpl3D* area = area_owner.get_or_null(_resolve_area_rid(p_area));
	ERR_FAIL_NULL(area);
	area->set_transform(p_transform);
}

Variant Box3DPhysicsServer3D::_area_get_param(const RID& p_area, PhysicsServer3D::AreaParameter p_param) const {
	Box3DAreaImpl3D* area = area_owner.get_or_null(_resolve_area_rid(p_area));
	ERR_FAIL_NULL_V(area, Variant());
	return area->get_param(p_param);
}

Transform3D Box3DPhysicsServer3D::_area_get_transform(const RID& p_area) const {
	Box3DAreaImpl3D* area = area_owner.get_or_null(_resolve_area_rid(p_area));
	ERR_FAIL_NULL_V(area, Transform3D());
	return area->get_transform();
}

void Box3DPhysicsServer3D::_area_set_collision_layer(const RID& p_area, uint32_t p_layer) {
	Box3DAreaImpl3D* area = area_owner.get_or_null(_resolve_area_rid(p_area));
	ERR_FAIL_NULL(area);
	area->set_collision_layer(p_layer);
}

uint32_t Box3DPhysicsServer3D::_area_get_collision_layer(const RID& p_area) const {
	Box3DAreaImpl3D* area = area_owner.get_or_null(_resolve_area_rid(p_area));
	ERR_FAIL_NULL_V(area, 0);
	return area->get_collision_layer();
}

void Box3DPhysicsServer3D::_area_set_collision_mask(const RID& p_area, uint32_t p_mask) {
	Box3DAreaImpl3D* area = area_owner.get_or_null(_resolve_area_rid(p_area));
	ERR_FAIL_NULL(area);
	area->set_collision_mask(p_mask);
}

uint32_t Box3DPhysicsServer3D::_area_get_collision_mask(const RID& p_area) const {
	Box3DAreaImpl3D* area = area_owner.get_or_null(_resolve_area_rid(p_area));
	ERR_FAIL_NULL_V(area, 0);
	return area->get_collision_mask();
}

void Box3DPhysicsServer3D::_area_set_monitorable(const RID& p_area, bool p_monitorable) {
	Box3DAreaImpl3D* area = area_owner.get_or_null(_resolve_area_rid(p_area));
	ERR_FAIL_NULL(area);
	area->set_monitorable(p_monitorable);
}

void Box3DPhysicsServer3D::_area_set_ray_pickable(const RID& p_area, bool p_enable) {
	Box3DAreaImpl3D *area = area_owner.get_or_null(_resolve_area_rid(p_area));
	ERR_FAIL_NULL(area);
	area->set_ray_pickable(p_enable);
}

void Box3DPhysicsServer3D::_area_set_monitor_callback(const RID& p_area, const Callable& p_callback) {
	Box3DAreaImpl3D* area = area_owner.get_or_null(_resolve_area_rid(p_area));
	ERR_FAIL_NULL(area);
	area->set_body_monitor_callback(p_callback);
}

void Box3DPhysicsServer3D::_area_set_area_monitor_callback(const RID& p_area, const Callable& p_callback) {
	Box3DAreaImpl3D* area = area_owner.get_or_null(_resolve_area_rid(p_area));
	ERR_FAIL_NULL(area);
	area->set_area_monitor_callback(p_callback);
}

// --- Bodies ---

RID Box3DPhysicsServer3D::_body_create() {
	auto* body = memnew(Box3DBodyImpl3D);
	const RID rid = body_owner.make_rid(body);
	body->set_rid(rid);
	return rid;
}

void Box3DPhysicsServer3D::_body_set_space(const RID& p_body, const RID& p_space) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	Box3DSpace3D* old_space = body->get_space();
	Box3DSpace3D* space = space_owner.get_or_null(p_space);
	if (old_space == space) {
		return;
	}
	if (old_space != nullptr) {
		old_space->unregister_body(body);
	}
	body->set_space(space);
	if (space != nullptr) {
		space->register_body(body);
	}
	for (auto* owner : bodies_with_exceptions) {
		for (const auto& exception : owner->get_collision_exceptions()) {
			auto* joint = exception.value;
			if (joint->get_body_a() == body || joint->get_body_b() == body) {
				joint->rebuild();
			}
		}
	}
	for (const RID& rid : joint_owner.get_owned_list()) {
		auto* joint = joint_owner.get_or_null(rid);
		if (joint && (joint->get_body_a() == body || joint->get_body_b() == body)) {
			joint->rebuild();
		}
	}
}

RID Box3DPhysicsServer3D::_body_get_space(const RID& p_body) const {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, RID());
	Box3DSpace3D* space = body->get_space();
	return space != nullptr ? space->get_rid() : RID();
}

void Box3DPhysicsServer3D::_body_set_mode(const RID& p_body, PhysicsServer3D::BodyMode p_mode) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_mode(p_mode);
}

PhysicsServer3D::BodyMode Box3DPhysicsServer3D::_body_get_mode(const RID& p_body) const {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, PhysicsServer3D::BODY_MODE_STATIC);
	return body->get_mode();
}

void Box3DPhysicsServer3D::_body_add_shape(const RID& p_body, const RID& p_shape, const Transform3D& p_transform, bool p_disabled) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	Box3DShapeImpl3D* shape = shape_owner.get_or_null(p_shape);
	ERR_FAIL_NULL(shape);
	body->add_shape(shape, p_transform, p_disabled);
}

void Box3DPhysicsServer3D::_body_set_shape(const RID& p_body, int32_t p_shape_idx, const RID& p_shape) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	Box3DShapeImpl3D* shape = shape_owner.get_or_null(p_shape);
	ERR_FAIL_NULL(shape);
	body->set_shape(p_shape_idx, shape);
}

void Box3DPhysicsServer3D::_body_set_shape_transform(const RID& p_body, int32_t p_shape_idx, const Transform3D& p_transform) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_shape_transform(p_shape_idx, p_transform);
}

void Box3DPhysicsServer3D::_body_set_shape_disabled(const RID& p_body, int32_t p_shape_idx, bool p_disabled) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_shape_disabled(p_shape_idx, p_disabled);
}

int32_t Box3DPhysicsServer3D::_body_get_shape_count(const RID& p_body) const {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0);
	return body->get_shape_count();
}

RID Box3DPhysicsServer3D::_body_get_shape(const RID& p_body, int32_t p_shape_idx) const {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, RID());
	Box3DShapeImpl3D* shape = body->get_shape(p_shape_idx);
	return shape != nullptr ? shape->get_rid() : RID();
}

Transform3D Box3DPhysicsServer3D::_body_get_shape_transform(const RID& p_body, int32_t p_shape_idx) const {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, Transform3D());
	return body->get_shape_transform(p_shape_idx);
}

void Box3DPhysicsServer3D::_body_remove_shape(const RID& p_body, int32_t p_shape_idx) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->remove_shape(p_shape_idx);
}

void Box3DPhysicsServer3D::_body_clear_shapes(const RID& p_body) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->clear_shapes();
}

void Box3DPhysicsServer3D::_body_attach_object_instance_id(const RID& p_body, uint64_t p_id) {
	if (auto *soft = soft_body_owner.get_or_null(p_body)) {
		soft->set_instance_id(p_id);
		return;
	}
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_instance_id(p_id);
}

uint64_t Box3DPhysicsServer3D::_body_get_object_instance_id(const RID& p_body) const {
	if (auto *soft = soft_body_owner.get_or_null(p_body)) {
		return soft->instance_id;
	}
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0);
	return body->get_instance_id();
}

void Box3DPhysicsServer3D::_body_set_enable_continuous_collision_detection(const RID& p_body, bool p_enable) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_ccd_enabled(p_enable);
}

bool Box3DPhysicsServer3D::_body_is_continuous_collision_detection_enabled(const RID& p_body) const {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, false);
	return body->is_ccd_enabled();
}

void Box3DPhysicsServer3D::_body_set_collision_layer(const RID& p_body, uint32_t p_layer) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_collision_layer(p_layer);
}

uint32_t Box3DPhysicsServer3D::_body_get_collision_layer(const RID& p_body) const {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0);
	return body->get_collision_layer();
}

void Box3DPhysicsServer3D::_body_set_collision_mask(const RID& p_body, uint32_t p_mask) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_collision_mask(p_mask);
}

uint32_t Box3DPhysicsServer3D::_body_get_collision_mask(const RID& p_body) const {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0);
	return body->get_collision_mask();
}

void Box3DPhysicsServer3D::_body_set_collision_priority(const RID& p_body, real_t p_priority) {
	ERR_FAIL_COND(!std::isfinite(p_priority) || p_priority < 0.0);
	Box3DBodyImpl3D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_collision_priority(p_priority);
}

real_t Box3DPhysicsServer3D::_body_get_collision_priority(const RID& p_body) const {
	Box3DBodyImpl3D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0.0);
	return body->get_collision_priority();
}

void Box3DPhysicsServer3D::_body_set_user_flags(const RID& p_body, uint32_t p_flags) {
	auto *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->user_flags = p_flags;
}

uint32_t Box3DPhysicsServer3D::_body_get_user_flags(const RID& p_body) const {
	const auto *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0);
	return body->user_flags;
}

void Box3DPhysicsServer3D::_body_set_param(const RID& p_body, PhysicsServer3D::BodyParameter p_param, const Variant& p_value) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	switch (p_param) {
		case PhysicsServer3D::BODY_PARAM_BOUNCE:
			body->set_bounce(p_value);
			break;
		case PhysicsServer3D::BODY_PARAM_FRICTION:
			body->set_friction(p_value);
			break;
		case PhysicsServer3D::BODY_PARAM_MASS:
			body->set_mass(p_value);
			break;
		case PhysicsServer3D::BODY_PARAM_INERTIA:
			body->set_inertia(p_value);
			break;
		case PhysicsServer3D::BODY_PARAM_CENTER_OF_MASS:
			body->set_center_of_mass(p_value);
			break;
		case PhysicsServer3D::BODY_PARAM_GRAVITY_SCALE:
			body->set_gravity_scale(p_value);
			break;
		case PhysicsServer3D::BODY_PARAM_LINEAR_DAMP_MODE:
			body->set_linear_damp_mode((PhysicsServer3D::BodyDampMode)(int)p_value);
			break;
		case PhysicsServer3D::BODY_PARAM_ANGULAR_DAMP_MODE:
			body->set_angular_damp_mode((PhysicsServer3D::BodyDampMode)(int)p_value);
			break;
		case PhysicsServer3D::BODY_PARAM_LINEAR_DAMP:
			body->set_linear_damping(p_value);
			break;
		case PhysicsServer3D::BODY_PARAM_ANGULAR_DAMP:
			body->set_angular_damping(p_value);
			break;
		default:
			break;
	}
}

Variant Box3DPhysicsServer3D::_body_get_param(const RID& p_body, PhysicsServer3D::BodyParameter p_param) const {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, Variant());
	switch (p_param) {
		case PhysicsServer3D::BODY_PARAM_BOUNCE:
			return body->get_bounce();
		case PhysicsServer3D::BODY_PARAM_FRICTION:
			return body->get_friction();
		case PhysicsServer3D::BODY_PARAM_MASS:
			return body->get_mass();
		case PhysicsServer3D::BODY_PARAM_INERTIA:
			return body->get_inertia();
		case PhysicsServer3D::BODY_PARAM_CENTER_OF_MASS:
			return body->get_center_of_mass();
		case PhysicsServer3D::BODY_PARAM_GRAVITY_SCALE:
			return body->get_gravity_scale();
		case PhysicsServer3D::BODY_PARAM_LINEAR_DAMP_MODE:
			return body->get_linear_damp_mode();
		case PhysicsServer3D::BODY_PARAM_ANGULAR_DAMP_MODE:
			return body->get_angular_damp_mode();
		case PhysicsServer3D::BODY_PARAM_LINEAR_DAMP:
			return body->get_linear_damping();
		case PhysicsServer3D::BODY_PARAM_ANGULAR_DAMP:
			return body->get_angular_damping();
		default:
			return Variant();
	}
}

void Box3DPhysicsServer3D::_body_reset_mass_properties(const RID& p_body) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->apply_mass_from_shapes();
}

void Box3DPhysicsServer3D::_body_set_state(const RID& p_body, PhysicsServer3D::BodyState p_state, const Variant& p_value) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	switch (p_state) {
		case PhysicsServer3D::BODY_STATE_TRANSFORM:
			body->set_transform(p_value);
			break;
		case PhysicsServer3D::BODY_STATE_LINEAR_VELOCITY:
			body->set_linear_velocity(p_value);
			break;
		case PhysicsServer3D::BODY_STATE_ANGULAR_VELOCITY:
			body->set_angular_velocity(p_value);
			break;
		case PhysicsServer3D::BODY_STATE_SLEEPING:
			body->set_sleeping(p_value);
			break;
		case PhysicsServer3D::BODY_STATE_CAN_SLEEP:
			body->set_sleep_enabled(p_value);
			break;
		default:
			break;
	}
}

Variant Box3DPhysicsServer3D::_body_get_state(const RID& p_body, PhysicsServer3D::BodyState p_state) const {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, Variant());
	switch (p_state) {
		case PhysicsServer3D::BODY_STATE_TRANSFORM:
			return body->get_transform();
		case PhysicsServer3D::BODY_STATE_LINEAR_VELOCITY:
			return body->get_linear_velocity();
		case PhysicsServer3D::BODY_STATE_ANGULAR_VELOCITY:
			return body->get_angular_velocity();
		case PhysicsServer3D::BODY_STATE_SLEEPING:
			return body->is_sleeping();
		case PhysicsServer3D::BODY_STATE_CAN_SLEEP:
			return body->is_sleep_enabled();
		default:
			return Variant();
	}
}

void Box3DPhysicsServer3D::_body_apply_central_impulse(const RID& p_body, const Vector3& p_impulse) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->apply_central_impulse(p_impulse);
}

void Box3DPhysicsServer3D::_body_apply_impulse(const RID& p_body, const Vector3& p_impulse, const Vector3& p_position) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->apply_impulse(p_impulse, p_position);
}

void Box3DPhysicsServer3D::_body_apply_torque_impulse(const RID& p_body, const Vector3& p_impulse) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->apply_torque_impulse(p_impulse);
}

void Box3DPhysicsServer3D::_body_apply_central_force(const RID& p_body, const Vector3& p_force) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->apply_central_force(p_force);
}

void Box3DPhysicsServer3D::_body_apply_force(const RID& p_body, const Vector3& p_force, const Vector3& p_position) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->apply_force(p_force, p_position);
}

void Box3DPhysicsServer3D::_body_apply_torque(const RID& p_body, const Vector3& p_torque) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->apply_torque(p_torque);
}

void Box3DPhysicsServer3D::_body_add_constant_central_force(const RID& p_body, const Vector3& p_force) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->add_constant_central_force(p_force);
}

void Box3DPhysicsServer3D::_body_add_constant_force(const RID& p_body, const Vector3& p_force, const Vector3& p_position) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->add_constant_force(p_force, p_position);
}

void Box3DPhysicsServer3D::_body_add_constant_torque(const RID& p_body, const Vector3& p_torque) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->add_constant_torque(p_torque);
}

void Box3DPhysicsServer3D::_body_set_constant_force(const RID& p_body, const Vector3& p_force) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_constant_force(p_force);
}

Vector3 Box3DPhysicsServer3D::_body_get_constant_force(const RID& p_body) const {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, Vector3());
	return body->get_constant_force();
}

void Box3DPhysicsServer3D::_body_set_constant_torque(const RID& p_body, const Vector3& p_torque) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_constant_torque(p_torque);
}

Vector3 Box3DPhysicsServer3D::_body_get_constant_torque(const RID& p_body) const {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, Vector3());
	return body->get_constant_torque();
}

void Box3DPhysicsServer3D::_body_set_axis_velocity(const RID& p_body, const Vector3& p_axis_velocity) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	const Vector3 axis = p_axis_velocity.normalized();
	Vector3 velocity = body->get_linear_velocity();
	velocity -= axis * axis.dot(velocity);
	velocity += p_axis_velocity;
	body->set_linear_velocity(velocity);
}

void Box3DPhysicsServer3D::_body_set_axis_lock(const RID& p_body, PhysicsServer3D::BodyAxis p_axis, bool p_lock) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_axis_lock(p_axis, p_lock);
}

bool Box3DPhysicsServer3D::_body_is_axis_locked(const RID& p_body, PhysicsServer3D::BodyAxis p_axis) const {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, false);
	return body->get_axis_lock(p_axis);
}

void Box3DPhysicsServer3D::_body_add_collision_exception(const RID& p_body, const RID& p_excepted_body) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	Box3DBodyImpl3D* excepted = body_owner.get_or_null(p_excepted_body);
	ERR_FAIL_NULL(body);
	ERR_FAIL_NULL(excepted);
	ERR_FAIL_COND(body == excepted);
	if (body->get_collision_exceptions().has(p_excepted_body)) {
		return;
	}

	auto* joint = memnew(Box3DFilterJointImpl3D(body, excepted));
	joint->rebuild();

	// Godot records the exception on the requesting body only, matching GodotBody3D, even
	// though the filter joint it backs stops collision in both directions.
	body->get_collision_exceptions().insert(p_excepted_body, joint);
	bodies_with_exceptions.insert(body);
}

void Box3DPhysicsServer3D::_body_remove_collision_exception(const RID& p_body, const RID& p_excepted_body) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);

	HashMap<RID, Box3DFilterJointImpl3D*>::Iterator entry = body->get_collision_exceptions().find(p_excepted_body);
	if (!entry) {
		return;
	}
	Box3DFilterJointImpl3D* joint = entry->value;
	body->get_collision_exceptions().remove(entry);
	// Re-enabling first makes Box3D re-query the broad-phase, so a pair that is already
	// overlapping regains a contact instead of staying interpenetrated.
	joint->set_collision_disabled(false);
	memdelete(joint);

	if (body->get_collision_exceptions().is_empty()) {
		bodies_with_exceptions.erase(body);
	}
}

TypedArray<RID> Box3DPhysicsServer3D::_body_get_collision_exceptions(const RID& p_body) const {
	TypedArray<RID> exceptions;
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, exceptions);
	for (const KeyValue<RID, Box3DFilterJointImpl3D*>& entry : body->get_collision_exceptions()) {
		exceptions.push_back(entry.key);
	}
	return exceptions;
}

void Box3DPhysicsServer3D::_body_set_max_contacts_reported(const RID& p_body, int32_t p_amount) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_max_contacts_reported(p_amount);
}

int32_t Box3DPhysicsServer3D::_body_get_max_contacts_reported(const RID& p_body) const {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0);
	return body->get_max_contacts_reported();
}

void Box3DPhysicsServer3D::_body_set_contacts_reported_depth_threshold(const RID& p_body, real_t p_threshold) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	ERR_FAIL_COND(!std::isfinite(p_threshold) || p_threshold < 0.0);
	body->set_contact_depth_threshold(p_threshold);
}

real_t Box3DPhysicsServer3D::_body_get_contacts_reported_depth_threshold(const RID& p_body) const {
	const Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0.0);
	return body->get_contact_depth_threshold();
}

void Box3DPhysicsServer3D::_body_set_omit_force_integration(const RID& p_body, bool p_enable) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_omit_force_integration(p_enable);
}

bool Box3DPhysicsServer3D::_body_is_omitting_force_integration(const RID& p_body) const {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, false);
	return body->is_omitting_force_integration();
}

void Box3DPhysicsServer3D::_body_set_state_sync_callback(const RID& p_body, const Callable& p_callable) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_state_sync_callback(p_callable);
}

void Box3DPhysicsServer3D::_body_set_force_integration_callback(const RID& p_body, const Callable& p_callable, const Variant& p_userdata) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_force_integration_callback(p_callable, p_userdata);
}

void Box3DPhysicsServer3D::_body_set_ray_pickable(const RID& p_body, bool p_enable) {
	Box3DBodyImpl3D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_ray_pickable(p_enable);
}

bool Box3DPhysicsServer3D::_body_test_motion(
		const RID& p_body,
		const Transform3D& p_from,
		const Vector3& p_motion,
		real_t p_margin,
		int32_t p_max_collisions,
		bool p_collide_separation_ray,
		bool p_recovery_as_collision,
		PhysicsServer3DExtensionMotionResult* p_result) const {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, false);
	Box3DSpace3D* space = body->get_space();
	ERR_FAIL_NULL_V(space, false);

	return space->get_direct_state()->test_body_motion(
			*body,
			p_from,
			p_motion,
			p_margin,
			p_max_collisions,
			p_collide_separation_ray,
			p_recovery_as_collision,
			p_result);
}

PhysicsDirectBodyState3D* Box3DPhysicsServer3D::_body_get_direct_state(const RID& p_body) {
	Box3DBodyImpl3D* body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, nullptr);
	if (!body->has_body_id()) {
		return nullptr;
	}
	return body->get_direct_state_or_null();
}

// --- Joints ---

RID Box3DPhysicsServer3D::_joint_create() {
	// Placeholder RID: the concrete Box3DJointImpl3D is only constructed once
	// _joint_make_pin/_joint_make_hinge/_joint_make_slider is called (see below), since
	// only then are the joint type and both body RIDs known.
	const RID rid = joint_owner.make_rid(nullptr);
	return rid;
}

void Box3DPhysicsServer3D::_joint_clear(const RID& p_joint) {
	Box3DJointImpl3D* joint = joint_owner.get_or_null(p_joint);
	if (joint != nullptr) {
		memdelete(joint);
		joint_owner.replace(p_joint, nullptr);
	}
}

void Box3DPhysicsServer3D::_joint_make_pin(const RID& p_joint, const RID& p_body_a, const Vector3& p_local_a, const RID& p_body_b, const Vector3& p_local_b) {
	ERR_FAIL_COND(!joint_owner.owns(p_joint));
	_joint_clear(p_joint);

	Box3DBodyImpl3D* body_a = body_owner.get_or_null(p_body_a);
	Box3DBodyImpl3D* body_b = body_owner.get_or_null(p_body_b);
	// PinJoint3D reconfigures itself as each NodePath property is assigned, so body A can
	// be temporarily empty; keep the placeholder until it exists. An empty body B is a
	// valid world-anchored pin.
	if (body_a == nullptr) {
		return;
	}
	ERR_FAIL_COND(p_body_b.is_valid() && body_b == nullptr);
	ERR_FAIL_COND(body_a == body_b);

	auto* joint = memnew(Box3DPinJointImpl3D(body_a, body_b, Transform3D(Basis(), p_local_a), Transform3D(Basis(), p_local_b)));
	joint->set_rid(p_joint);
	joint_owner.replace(p_joint, joint);
	joint->rebuild();
}

void Box3DPhysicsServer3D::_pin_joint_set_param(const RID& p_joint, PhysicsServer3D::PinJointParam p_param, real_t p_value) {
	ERR_FAIL_COND(!joint_owner.owns(p_joint));
	Box3DJointImpl3D* base_joint = joint_owner.get_or_null(p_joint);
	if (base_joint == nullptr) {
		return;
	}
	auto* joint = dynamic_cast<Box3DPinJointImpl3D*>(base_joint);
	ERR_FAIL_NULL(joint);
	joint->set_param(p_param, p_value);
}

real_t Box3DPhysicsServer3D::_pin_joint_get_param(const RID& p_joint, PhysicsServer3D::PinJointParam p_param) const {
	auto* joint = dynamic_cast<Box3DPinJointImpl3D*>(joint_owner.get_or_null(p_joint));
	ERR_FAIL_NULL_V(joint, 0.0);
	return joint->get_param(p_param);
}

void Box3DPhysicsServer3D::_pin_joint_set_local_a(const RID& p_joint, const Vector3& p_local_a) {
	auto* joint = dynamic_cast<Box3DPinJointImpl3D*>(joint_owner.get_or_null(p_joint));
	// PinJoint3D writes its anchors before naming its bodies, so the joint may not exist
	// yet; _joint_make_pin receives the same anchors and applies them.
	if (joint == nullptr) {
		return;
	}
	joint->set_local_frame_a(Transform3D(joint->get_local_frame_a().basis, p_local_a));
}

Vector3 Box3DPhysicsServer3D::_pin_joint_get_local_a(const RID& p_joint) const {
	auto* joint = dynamic_cast<Box3DPinJointImpl3D*>(joint_owner.get_or_null(p_joint));
	if (joint == nullptr) {
		return Vector3();
	}
	return joint->get_local_frame_a().origin;
}

void Box3DPhysicsServer3D::_pin_joint_set_local_b(const RID& p_joint, const Vector3& p_local_b) {
	auto* joint = dynamic_cast<Box3DPinJointImpl3D*>(joint_owner.get_or_null(p_joint));
	// See _pin_joint_set_local_a.
	if (joint == nullptr) {
		return;
	}
	joint->set_local_frame_b(Transform3D(joint->get_local_frame_b().basis, p_local_b));
}

Vector3 Box3DPhysicsServer3D::_pin_joint_get_local_b(const RID& p_joint) const {
	auto* joint = dynamic_cast<Box3DPinJointImpl3D*>(joint_owner.get_or_null(p_joint));
	if (joint == nullptr) {
		return Vector3();
	}
	return joint->get_local_frame_b().origin;
}

void Box3DPhysicsServer3D::_joint_make_hinge(const RID& p_joint, const RID& p_body_a, const Transform3D& p_hinge_a, const RID& p_body_b, const Transform3D& p_hinge_b) {
	_joint_clear(p_joint);

	Box3DBodyImpl3D* body_a = body_owner.get_or_null(p_body_a);
	Box3DBodyImpl3D* body_b = body_owner.get_or_null(p_body_b);
	ERR_FAIL_NULL(body_a);
	ERR_FAIL_COND(p_body_b.is_valid() && body_b == nullptr);
	ERR_FAIL_COND(body_a == body_b);

	// Box3D's revolute joint rotates about the LOCAL Z axis of the joint frames; Godot's
	// HingeJoint3D convention uses local Z as the hinge axis too (the incoming p_hinge_a/b
	// transforms are the joint frames as Godot core builds them for HingeJoint3D), so no
	// remap is required here.
	auto* joint = memnew(Box3DHingeJointImpl3D(body_a, body_b, p_hinge_a, p_hinge_b));
	joint->set_rid(p_joint);
	joint_owner.replace(p_joint, joint);
	joint->rebuild();
}

void Box3DPhysicsServer3D::_joint_make_hinge_simple(const RID& p_joint, const RID& p_body_a, const Vector3& p_pivot_a, const Vector3& p_axis_a, const RID& p_body_b, const Vector3& p_pivot_b, const Vector3& p_axis_b) {
	_joint_clear(p_joint);

	Box3DBodyImpl3D* body_a = body_owner.get_or_null(p_body_a);
	Box3DBodyImpl3D* body_b = body_owner.get_or_null(p_body_b);
	ERR_FAIL_NULL(body_a);
	ERR_FAIL_COND(p_body_b.is_valid() && body_b == nullptr);
	ERR_FAIL_COND(body_a == body_b);

	// Build a joint-frame basis that maps local Z to the given hinge axis (shortest-arc
	// rotation from +Z), since Box3D's revolute joint always rotates about local Z.
	const Vector3 z_axis(0, 0, 1);
	const Quaternion rotation_a = Quaternion(z_axis, p_axis_a.normalized());
	const Quaternion rotation_b = Quaternion(z_axis, p_axis_b.normalized());

	const Transform3D frame_a(Basis(rotation_a), p_pivot_a);
	const Transform3D frame_b(Basis(rotation_b), p_pivot_b);

	auto* joint = memnew(Box3DHingeJointImpl3D(body_a, body_b, frame_a, frame_b));
	joint->set_rid(p_joint);
	joint_owner.replace(p_joint, joint);
	joint->rebuild();
}

void Box3DPhysicsServer3D::_hinge_joint_set_param(const RID& p_joint, PhysicsServer3D::HingeJointParam p_param, real_t p_value) {
	auto* joint = dynamic_cast<Box3DHingeJointImpl3D*>(joint_owner.get_or_null(p_joint));
	ERR_FAIL_NULL(joint);
	joint->set_param(p_param, p_value);
}

real_t Box3DPhysicsServer3D::_hinge_joint_get_param(const RID& p_joint, PhysicsServer3D::HingeJointParam p_param) const {
	auto* joint = dynamic_cast<Box3DHingeJointImpl3D*>(joint_owner.get_or_null(p_joint));
	ERR_FAIL_NULL_V(joint, 0.0);
	return joint->get_param(p_param);
}

void Box3DPhysicsServer3D::_hinge_joint_set_flag(const RID& p_joint, PhysicsServer3D::HingeJointFlag p_flag, bool p_enabled) {
	auto* joint = dynamic_cast<Box3DHingeJointImpl3D*>(joint_owner.get_or_null(p_joint));
	ERR_FAIL_NULL(joint);
	joint->set_flag(p_flag, p_enabled);
}

bool Box3DPhysicsServer3D::_hinge_joint_get_flag(const RID& p_joint, PhysicsServer3D::HingeJointFlag p_flag) const {
	auto* joint = dynamic_cast<Box3DHingeJointImpl3D*>(joint_owner.get_or_null(p_joint));
	ERR_FAIL_NULL_V(joint, false);
	return joint->get_flag(p_flag);
}

void Box3DPhysicsServer3D::_joint_make_slider(const RID& p_joint, const RID& p_body_a, const Transform3D& p_local_ref_a, const RID& p_body_b, const Transform3D& p_local_ref_b) {
	_joint_clear(p_joint);

	Box3DBodyImpl3D* body_a = body_owner.get_or_null(p_body_a);
	Box3DBodyImpl3D* body_b = body_owner.get_or_null(p_body_b);
	ERR_FAIL_NULL(body_a);
	ERR_FAIL_COND(p_body_b.is_valid() && body_b == nullptr);
	ERR_FAIL_COND(body_a == body_b);

	// Box3D's prismatic joint slides along the LOCAL X axis of local frame A, matching
	// Godot's SliderJoint3D convention (which also slides along local X), so no axis
	// remap is required here.
	auto* joint = memnew(Box3DSliderJointImpl3D(body_a, body_b, p_local_ref_a, p_local_ref_b));
	joint->set_rid(p_joint);
	joint_owner.replace(p_joint, joint);
	joint->rebuild();
}

void Box3DPhysicsServer3D::_slider_joint_set_param(const RID& p_joint, PhysicsServer3D::SliderJointParam p_param, real_t p_value) {
	auto* joint = dynamic_cast<Box3DSliderJointImpl3D*>(joint_owner.get_or_null(p_joint));
	ERR_FAIL_NULL(joint);
	joint->set_param(p_param, p_value);
}

real_t Box3DPhysicsServer3D::_slider_joint_get_param(const RID& p_joint, PhysicsServer3D::SliderJointParam p_param) const {
	auto* joint = dynamic_cast<Box3DSliderJointImpl3D*>(joint_owner.get_or_null(p_joint));
	ERR_FAIL_NULL_V(joint, 0.0);
	return joint->get_param(p_param);
}

void Box3DPhysicsServer3D::_joint_make_cone_twist(const RID& p_joint, const RID& p_body_a, const Transform3D& p_local_ref_a, const RID& p_body_b, const Transform3D& p_local_ref_b) {
	_joint_clear(p_joint);
	Box3DBodyImpl3D* body_a = body_owner.get_or_null(p_body_a);
	Box3DBodyImpl3D* body_b = body_owner.get_or_null(p_body_b);
	ERR_FAIL_NULL(body_a);
	ERR_FAIL_COND(p_body_b.is_valid() && body_b == nullptr);
	ERR_FAIL_COND(body_a == body_b);
	auto* joint = memnew(Box3DConeTwistJointImpl3D(body_a, body_b, p_local_ref_a, p_local_ref_b));
	joint->set_rid(p_joint);
	joint_owner.replace(p_joint, joint);
	joint->rebuild();
}

void Box3DPhysicsServer3D::_cone_twist_joint_set_param(const RID& p_joint, PhysicsServer3D::ConeTwistJointParam p_param, real_t p_value) {
	auto* joint = dynamic_cast<Box3DConeTwistJointImpl3D*>(joint_owner.get_or_null(p_joint));
	ERR_FAIL_NULL(joint);
	joint->set_param(p_param, p_value);
}

real_t Box3DPhysicsServer3D::_cone_twist_joint_get_param(const RID& p_joint, PhysicsServer3D::ConeTwistJointParam p_param) const {
	auto* joint = dynamic_cast<Box3DConeTwistJointImpl3D*>(joint_owner.get_or_null(p_joint));
	ERR_FAIL_NULL_V(joint, 0.0);
	return joint->get_param(p_param);
}

void Box3DPhysicsServer3D::_joint_make_generic_6dof(const RID& p_joint, const RID& p_body_a, const Transform3D& p_local_ref_a, const RID& p_body_b, const Transform3D& p_local_ref_b) {
	_joint_clear(p_joint);
	auto *a = body_owner.get_or_null(p_body_a);
	auto *b = body_owner.get_or_null(p_body_b);
	ERR_FAIL_NULL(a);
	ERR_FAIL_COND(p_body_b.is_valid() && b == nullptr);
	ERR_FAIL_COND(a == b);
	auto *joint = memnew(Box3DGeneric6DOFJointImpl3D(a, b, p_local_ref_a, p_local_ref_b));
	joint->set_rid(p_joint);
	joint_owner.replace(p_joint, joint);
	joint->rebuild();
}

void Box3DPhysicsServer3D::_generic_6dof_joint_set_param(const RID& p_joint, Vector3::Axis p_axis, PhysicsServer3D::G6DOFJointAxisParam p_param, real_t p_value) {
	auto *joint = dynamic_cast<Box3DGeneric6DOFJointImpl3D *>(joint_owner.get_or_null(p_joint));
	ERR_FAIL_NULL(joint);
	joint->set_param(p_axis, p_param, p_value);
}

real_t Box3DPhysicsServer3D::_generic_6dof_joint_get_param(const RID& p_joint, Vector3::Axis p_axis, PhysicsServer3D::G6DOFJointAxisParam p_param) const {
	auto *joint = dynamic_cast<Box3DGeneric6DOFJointImpl3D *>(joint_owner.get_or_null(p_joint));
	ERR_FAIL_NULL_V(joint, 0.0);
	return joint->get_param(p_axis, p_param);
}

void Box3DPhysicsServer3D::_generic_6dof_joint_set_flag(const RID& p_joint, Vector3::Axis p_axis, PhysicsServer3D::G6DOFJointAxisFlag p_flag, bool p_enable) {
	auto *joint = dynamic_cast<Box3DGeneric6DOFJointImpl3D *>(joint_owner.get_or_null(p_joint));
	ERR_FAIL_NULL(joint);
	joint->set_flag(p_axis, p_flag, p_enable);
}

bool Box3DPhysicsServer3D::_generic_6dof_joint_get_flag(const RID& p_joint, Vector3::Axis p_axis, PhysicsServer3D::G6DOFJointAxisFlag p_flag) const {
	auto *joint = dynamic_cast<Box3DGeneric6DOFJointImpl3D *>(joint_owner.get_or_null(p_joint));
	ERR_FAIL_NULL_V(joint, false);
	return joint->get_flag(p_axis, p_flag);
}

PhysicsServer3D::JointType Box3DPhysicsServer3D::_joint_get_type(const RID& p_joint) const {
	Box3DJointImpl3D* joint = joint_owner.get_or_null(p_joint);
	if (joint == nullptr) {
		return PhysicsServer3D::JOINT_TYPE_MAX;
	}
	return joint->get_type();
}

void Box3DPhysicsServer3D::_joint_set_solver_priority(const RID& p_joint, int32_t p_priority) {
	// No Box3D equivalent.
}

int32_t Box3DPhysicsServer3D::_joint_get_solver_priority(const RID& p_joint) const {
	return 0;
}

void Box3DPhysicsServer3D::_joint_disable_collisions_between_bodies(const RID& p_joint, bool p_disable) {
	ERR_FAIL_COND(!joint_owner.owns(p_joint));
	Box3DJointImpl3D* joint = joint_owner.get_or_null(p_joint);
	if (joint == nullptr) {
		return;
	}
	joint->set_collision_disabled(p_disable);
}

bool Box3DPhysicsServer3D::_joint_is_disabled_collisions_between_bodies(const RID& p_joint) const {
	Box3DJointImpl3D* joint = joint_owner.get_or_null(p_joint);
	ERR_FAIL_NULL_V(joint, false);
	return joint->is_collision_disabled();
}

// --- Deformable meshes in the Box3D world ---

RID Box3DPhysicsServer3D::_soft_body_create() {
	auto *body = memnew(Box3DSoftBodyImpl3D);
	const RID rid = soft_body_owner.make_rid(body);
	body->rid = rid;
	return rid;
}

void Box3DPhysicsServer3D::_soft_body_update_rendering_server(const RID& p_body, PhysicsServer3DRenderingServerHandler* p_rendering_server_handler) {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->update_rendering(p_rendering_server_handler);
}

void Box3DPhysicsServer3D::_soft_body_set_space(const RID& p_body, const RID& p_space) {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_space(space_owner.get_or_null(p_space));
}

RID Box3DPhysicsServer3D::_soft_body_get_space(const RID& p_body) const {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, RID());
	return body->space ? body->space->get_rid() : RID();
}

void Box3DPhysicsServer3D::_soft_body_set_ray_pickable(const RID& p_body, bool p_enable) {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_ray_pickable(p_enable);
}

void Box3DPhysicsServer3D::_soft_body_set_collision_layer(const RID& p_body, uint32_t p_layer) {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->layer = p_layer;
	body->configure();
}

uint32_t Box3DPhysicsServer3D::_soft_body_get_collision_layer(const RID& p_body) const {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0);
	return body->layer;
}

void Box3DPhysicsServer3D::_soft_body_set_collision_mask(const RID& p_body, uint32_t p_mask) {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->mask = p_mask;
	body->configure();
}

uint32_t Box3DPhysicsServer3D::_soft_body_get_collision_mask(const RID& p_body) const {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0);
	return body->mask;
}

void Box3DPhysicsServer3D::_soft_body_add_collision_exception(const RID& p_body, const RID& p_excepted_body) {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->exceptions.insert(p_excepted_body);
	body->configure();
}

void Box3DPhysicsServer3D::_soft_body_remove_collision_exception(const RID& p_body, const RID& p_excepted_body) {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->exceptions.erase(p_excepted_body);
	body->configure();
}

TypedArray<RID> Box3DPhysicsServer3D::_soft_body_get_collision_exceptions(const RID& p_body) const {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, TypedArray<RID>());
	TypedArray<RID> result;
	for (const RID &rid : body->exceptions) {
		result.push_back(rid);
	}
	return result;
}

void Box3DPhysicsServer3D::_soft_body_set_state(const RID& p_body, PhysicsServer3D::BodyState p_state, const Variant& p_variant) {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	if (p_state == PhysicsServer3D::BODY_STATE_TRANSFORM) {
		body->set_transform(p_variant);
	}
}

Variant Box3DPhysicsServer3D::_soft_body_get_state(const RID& p_body, PhysicsServer3D::BodyState p_state) const {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, Variant());
	return p_state == PhysicsServer3D::BODY_STATE_TRANSFORM ? Variant(body->transform) : Variant();
}

void Box3DPhysicsServer3D::_soft_body_set_transform(const RID& p_body, const Transform3D& p_transform) {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_transform(p_transform);
}

void Box3DPhysicsServer3D::_soft_body_set_simulation_precision(const RID& p_body, int32_t p_simulation_precision) {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	ERR_FAIL_COND(p_simulation_precision < 1 || p_simulation_precision > 64);
	body->precision = p_simulation_precision;
}

int32_t Box3DPhysicsServer3D::_soft_body_get_simulation_precision(const RID& p_body) const {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0);
	return body->precision;
}

void Box3DPhysicsServer3D::_soft_body_set_total_mass(const RID& p_body, real_t p_total_mass) {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	ERR_FAIL_COND(!Math::is_finite(p_total_mass) || p_total_mass < 0 || p_total_mass == 0);
	body->mass = p_total_mass;
	body->configure();
}

real_t Box3DPhysicsServer3D::_soft_body_get_total_mass(const RID& p_body) const {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0.0);
	return body->mass;
}

void Box3DPhysicsServer3D::_soft_body_set_linear_stiffness(const RID& p_body, real_t p_stiffness) {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	ERR_FAIL_COND(!Math::is_finite(p_stiffness) || p_stiffness < 0 || p_stiffness > 1);
	body->stiffness = p_stiffness;
	body->configure();
}

real_t Box3DPhysicsServer3D::_soft_body_get_linear_stiffness(const RID& p_body) const {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0.0);
	return body->stiffness;
}

void Box3DPhysicsServer3D::_soft_body_set_pressure_coefficient(const RID& p_body, real_t p_pressure_coefficient) {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	ERR_FAIL_COND(!Math::is_finite(p_pressure_coefficient) || p_pressure_coefficient < 0);
	body->pressure = p_pressure_coefficient;
	body->configure();
}

real_t Box3DPhysicsServer3D::_soft_body_get_pressure_coefficient(const RID& p_body) const {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0.0);
	return body->pressure;
}

void Box3DPhysicsServer3D::_soft_body_set_damping_coefficient(const RID& p_body, real_t p_damping_coefficient) {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	ERR_FAIL_COND(!Math::is_finite(p_damping_coefficient) || p_damping_coefficient < 0);
	body->damping = p_damping_coefficient;
	body->configure();
}

real_t Box3DPhysicsServer3D::_soft_body_get_damping_coefficient(const RID& p_body) const {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0.0);
	return body->damping;
}

void Box3DPhysicsServer3D::_soft_body_set_drag_coefficient(const RID& p_body, real_t p_drag_coefficient) {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	ERR_FAIL_COND(!Math::is_finite(p_drag_coefficient) || p_drag_coefficient < 0);
	body->drag = p_drag_coefficient;
	body->configure();
}

real_t Box3DPhysicsServer3D::_soft_body_get_drag_coefficient(const RID& p_body) const {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0.0);
	return body->drag;
}

void Box3DPhysicsServer3D::_soft_body_set_mesh(const RID& p_body, const RID& p_mesh) {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_mesh(p_mesh);
}

AABB Box3DPhysicsServer3D::_soft_body_get_bounds(const RID& p_body) const {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, AABB());
	return body->bounds();
}

void Box3DPhysicsServer3D::_soft_body_move_point(const RID& p_body, int32_t p_point_index, const Vector3& p_global_position) {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->move_point(p_point_index, p_global_position);
}

Vector3 Box3DPhysicsServer3D::_soft_body_get_point_global_position(const RID& p_body, int32_t p_point_index) const {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, Vector3());
	return body->point_position(p_point_index);
}

void Box3DPhysicsServer3D::_soft_body_remove_all_pinned_points(const RID& p_body) {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->unpin_all();
}

void Box3DPhysicsServer3D::_soft_body_pin_point(const RID& p_body, int32_t p_point_index, bool p_pin) {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->pin_point(p_point_index, p_pin);
}

bool Box3DPhysicsServer3D::_soft_body_is_point_pinned(const RID& p_body, int32_t p_point_index) const {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, false);
	return body->is_pinned(p_point_index);
}

// --- Lifecycle ---

void Box3DPhysicsServer3D::_free_rid(const RID& p_rid) {
	if (auto *body = soft_body_owner.get_or_null(p_rid)) {
		memdelete(body);
		soft_body_owner.free(p_rid);
		return;
	}

	// Joints and shapes free before bodies/areas that reference them; bodies/areas free
	// before shapes they hold (mirrors JoltPhysicsServer3DExtension::_free_rid's ordering).
	if (joint_owner.owns(p_rid)) {
		if (Box3DJointImpl3D* joint = joint_owner.get_or_null(p_rid)) {
			memdelete(joint);
		}
		// _joint_clear() keeps a null placeholder so the RID can be rebound.
		// Free the owned RID even when no concrete joint remains.
		joint_owner.free(p_rid);
		return;
	}

	if (Box3DBodyImpl3D* body = body_owner.get_or_null(p_rid)) {
		_clear_collision_exceptions(body);
		for (const RID& rid : joint_owner.get_owned_list()) {
			if (auto* joint = joint_owner.get_or_null(rid)) {
				joint->remove_body(body);
			}
		}
		if (Box3DSpace3D* space = body->get_space()) {
			space->unregister_body(body);
		}
		memdelete(body);
		body_owner.free(p_rid);
		return;
	}

	if (Box3DAreaImpl3D* area = area_owner.get_or_null(p_rid)) {
		if (Box3DSpace3D* space = area->get_space()) {
			space->unregister_area(area);
		}
		memdelete(area);
		area_owner.free(p_rid);
		return;
	}

	if (Box3DShapeImpl3D* shape = shape_owner.get_or_null(p_rid)) {
		shape->remove_self();
		memdelete(shape);
		shape_owner.free(p_rid);
		return;
	}

	if (Box3DSpace3D* space = space_owner.get_or_null(p_rid)) {
		// A callback can release its own world. Keep the executing space alive until
		// every flush call has unwound; deleting it here would access freed memory.
		if (_is_flushing_queries()) {
			deferred_space_frees.push_back(p_rid);
			return;
		}
		for (const RID &soft_rid : soft_body_owner.get_owned_list()) {
			auto *body = soft_body_owner.get_or_null(soft_rid);
			if (body->space == space) {
				body->set_space(nullptr);
			}
		}
		for (const RID& body_rid : body_owner.get_owned_list()) {
			if (body_owner.get_or_null(body_rid)->get_space() == space) {
				_body_set_space(body_rid, RID());
			}
		}
		for (const RID& area_rid : area_owner.get_owned_list()) {
			if (area_owner.get_or_null(area_rid)->get_space() == space) {
				_area_set_space(area_rid, RID());
			}
		}
		Box3DAreaImpl3D* default_area = space->get_default_area();
		if (default_area != nullptr) {
			const RID default_area_rid = default_area->get_rid();
			space->unregister_area(default_area);
			memdelete(default_area);
			area_owner.free(default_area_rid);
		}
		active_spaces.erase(space);
		memdelete(space);
		space_owner.free(p_rid);
		return;
	}
}

void Box3DPhysicsServer3D::_set_active(bool p_active) {
	active = p_active;
}

void Box3DPhysicsServer3D::_init() {
}

void Box3DPhysicsServer3D::_step(real_t p_step) {
	if (!active) {
		return;
	}
	for (Box3DSpace3D* space : active_spaces) {
		for (const RID &rid : joint_owner.get_owned_list()) {
			auto *joint = dynamic_cast<Box3DGeneric6DOFJointImpl3D *>(joint_owner.get_or_null(rid));
			if (joint && joint->get_body_a() && joint->get_body_a()->get_space() == space) {
				joint->solve(p_step);
			}
		}
		int substeps = space->get_substeps();
		for (const RID &rid : soft_body_owner.get_owned_list()) {
			auto *body = soft_body_owner.get_or_null(rid);
			if (body->space == space) {
				substeps = MAX(substeps, body->precision);
				body->pre_step();
			}
		}
		space->step((float)p_step, substeps);
	}
}

void Box3DPhysicsServer3D::_sync() {
}

void Box3DPhysicsServer3D::_flush_queries() {
	if (!active) {
		return;
	}
	flushing_queries = true;
	LocalVector<RID> spaces;
	for (Box3DSpace3D* space : active_spaces) {
		spaces.push_back(space->get_rid());
	}
	for (const RID& rid : spaces) {
		Box3DSpace3D* space = space_owner.get_or_null(rid);
		if (space != nullptr && space->is_active()) {
			space->flush_queries();
		}
	}
	flushing_queries = false;
	LocalVector<RID> frees(std::move(deferred_space_frees));
	for (const RID& rid : frees) {
		_free_rid(rid);
	}
}

void Box3DPhysicsServer3D::_end_sync() {
}

void Box3DPhysicsServer3D::_finish() {
}

bool Box3DPhysicsServer3D::_is_flushing_queries() const {
	return flushing_queries;
}

int32_t Box3DPhysicsServer3D::_get_process_info(PhysicsServer3D::ProcessInfo p_process_info) {
	int32_t total = 0;
	for (const Box3DSpace3D* space : active_spaces) {
		const b3Counters counters = b3World_GetCounters(space->get_world_id());
		switch (p_process_info) {
			case PhysicsServer3D::INFO_ACTIVE_OBJECTS:
				total += b3World_GetAwakeBodyCount(space->get_world_id());
				break;
			case PhysicsServer3D::INFO_COLLISION_PAIRS:
				total += counters.contactCount;
				break;
			case PhysicsServer3D::INFO_ISLAND_COUNT:
				total += counters.islandCount;
				break;
			default:
				break;
		}
	}
	return total;
}

void Box3DPhysicsServer3D::_soft_body_set_shrinking_factor(const RID &p_body, float p_value) {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	ERR_FAIL_COND(!Math::is_finite(p_value));
	body->set_shrinking(p_value);
}
float Box3DPhysicsServer3D::_soft_body_get_shrinking_factor(const RID &p_body) const {
	auto *body = soft_body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, 0);
	return (float)body->shrinking;
}
void Box3DPhysicsServer3D::_generic_6dof_joint_set_angular_target_rotation(const RID &p_joint, const Quaternion &p_rotation) {
	auto *joint = dynamic_cast<Box3DGeneric6DOFJointImpl3D *>(joint_owner.get_or_null(p_joint));
	ERR_FAIL_NULL(joint);
	ERR_FAIL_COND(!p_rotation.is_finite() || p_rotation.length_squared() <= CMP_EPSILON);
	joint->angular_target = p_rotation.normalized();
	joint->has_angular_target = true;
}
Quaternion Box3DPhysicsServer3D::_generic_6dof_joint_get_angular_target_rotation(const RID &p_joint) const {
	auto *joint = dynamic_cast<Box3DGeneric6DOFJointImpl3D *>(joint_owner.get_or_null(p_joint));
	ERR_FAIL_NULL_V(joint, Quaternion());
	return joint->get_angular_target();
}

Array Box3DPhysicsServer3D::space_get_body_motion_events(const RID &p_space) const {
	Box3DSpace3D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, {});
	Array results;
	for (const auto &event : space->get_body_motion_events()) {
		const Box3DBodyImpl3D *body = body_owner.get_or_null(event.body);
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

void Box3DPhysicsServer3D::body_set_user_data(const RID &p_body, const Variant &p_data) {
	Box3DBodyImpl3D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL(body);
	body->set_user_data(p_data);
}

Variant Box3DPhysicsServer3D::body_get_user_data(const RID &p_body) const {
	Box3DBodyImpl3D *body = body_owner.get_or_null(p_body);
	ERR_FAIL_NULL_V(body, Variant());
	return body->get_user_data();
}

// Native geometry-weighted explosion. Positions and lengths use engine units.
void Box3DPhysicsServer3D::space_explode(const RID &p_space, const Vector3 &p_position, real_t p_radius, real_t p_falloff, real_t p_impulse_density, uint64_t p_collision_mask) {
	ERR_FAIL_COND(!p_position.is_finite() || !std::isfinite(p_radius) || !std::isfinite(p_falloff) || !std::isfinite(p_impulse_density));
	ERR_FAIL_COND(p_radius < 0 || p_falloff < 0);
	Box3DSpace3D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	b3ExplosionDef def = b3DefaultExplosionDef();
	def.position = godot_to_b3(p_position);
	def.radius = p_radius;
	def.falloff = p_falloff;
	def.impulsePerArea = p_impulse_density;
	def.maskBits = p_collision_mask;
	b3World_Explode(space->get_world_id(), &def);
}

b3ShapeId Box3DPhysicsServer3D::_get_dynamic_shape(const RID &p_body, uint64_t p_generation) const {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return b3_nullShapeId; }
	const auto *body = body_owner.get_or_null(p_body);
	if (!body || !body->has_body_id()) { return b3_nullShapeId; }
	const auto *space = body->get_space();
	if (!space || space->is_locked() || space->get_last_step() <= 0) { return b3_nullShapeId; }
	const int index = body->find_shape_generation(p_generation);
	if (index < 0 || !body->has_shape_id(index)) { return b3_nullShapeId; }
	const b3ShapeId shape = body->get_shape_id(index);
	if (!b3Shape_IsValid(shape) || b3Body_GetType(body->get_body_id()) != b3_dynamicBody || !b3Body_IsEnabled(body->get_body_id())) { return b3_nullShapeId; }
	const b3ShapeType type = b3Shape_GetType(shape);
	return type == b3_sphereShape || type == b3_capsuleShape || type == b3_hullShape ? shape : b3_nullShapeId;
}

bool Box3DPhysicsServer3D::body_apply_shape_wind(const RID &p_body, uint64_t p_generation, const Vector3 &p_wind, real_t p_drag, real_t p_lift, bool p_wake) {
	if (!p_wind.is_finite() || !std::isfinite(p_drag) || p_drag < 0 || !std::isfinite(p_lift)) { return false; }
	const b3ShapeId shape = _get_dynamic_shape(p_body, p_generation);
	if (B3_IS_NULL(shape)) { return false; }
	b3Shape_ApplyWind(shape, godot_to_b3(p_wind), p_drag, p_lift, p_wake);
	return true;
}

bool Box3DPhysicsServer3D::body_apply_shape_buoyancy(const RID &p_body, uint64_t p_generation, const Vector3 &p_water_normal, const Vector3 &p_water_position, real_t p_density, const Vector3 &p_water_velocity, real_t p_linear_drag, real_t p_angular_drag, bool p_wake) {
	if (!p_water_normal.is_finite() || !b3IsNormalized(godot_to_b3(p_water_normal)) || !p_water_position.is_finite() || !p_water_velocity.is_finite()) { return false; }
	if (!std::isfinite(p_density) || p_density < 0 || !std::isfinite(p_linear_drag) || p_linear_drag < 0 || !std::isfinite(p_angular_drag) || p_angular_drag < 0) { return false; }
	const b3ShapeId shape = _get_dynamic_shape(p_body, p_generation);
	if (B3_IS_NULL(shape)) { return false; }
	b3Shape_ApplyBuoyancy(shape, godot_to_b3(p_water_normal), godot_to_b3(p_water_position), p_density, godot_to_b3(p_water_velocity), p_linear_drag, p_angular_drag, p_wake);
	return true;
}

uint64_t Box3DPhysicsServer3D::body_get_shape_generation(const RID &p_body, int32_t p_index) const {
	Box3DBodyImpl3D *body = body_owner.get_or_null(p_body);
	return body ? body->get_shape_generation(p_index) : 0;
}

bool Box3DPhysicsServer3D::body_is_shape_generation_valid(const RID &p_body, uint64_t p_generation) const {
	Box3DBodyImpl3D *body = body_owner.get_or_null(p_body);
	return body && body->find_shape_generation(p_generation) >= 0;
}

Variant Box3DPhysicsServer3D::body_get_shape_instance_transform(const RID &p_body, uint64_t p_generation) const {
	Box3DBodyImpl3D *body = body_owner.get_or_null(p_body);
	if (!body || (body->get_space() && body->get_space()->is_locked())) { return Variant(); }
	const int index = body->find_shape_generation(p_generation);
	return index >= 0 ? Variant(body->get_shape_transform(index)) : Variant();
}

bool Box3DPhysicsServer3D::body_set_shape_instance_transform(const RID &p_body, uint64_t p_generation, const Transform3D &p_transform) {
	if (!p_transform.is_finite() || p_transform.basis.determinant() == 0) { return false; }
	Box3DBodyImpl3D *body = body_owner.get_or_null(p_body);
	if (!body || (body->get_space() && body->get_space()->is_locked())) { return false; }
	const int index = body->find_shape_generation(p_generation);
	if (index < 0) { return false; }
	body->set_shape_transform(index, p_transform);
	return true;
}

bool Box3DPhysicsServer3D::body_set_shape_instance_disabled(const RID &p_body, uint64_t p_generation, bool p_disabled) {
	Box3DBodyImpl3D *body = body_owner.get_or_null(p_body);
	if (!body || (body->get_space() && body->get_space()->is_locked())) { return false; }
	const int index = body->find_shape_generation(p_generation);
	if (index < 0) { return false; }
	body->set_shape_disabled(index, p_disabled);
	return true;
}

bool Box3DPhysicsServer3D::body_enable_hit_events(const RID &p_body, bool p_enabled) {
	auto *body = body_owner.get_or_null(p_body);
	if (!body || (body->get_space() && body->get_space()->is_locked())) { return false; }
	body->set_hit_events_enabled(p_enabled);
	return true;
}

bool Box3DPhysicsServer3D::body_are_hit_events_enabled(const RID &p_body) const {
	const auto *body = body_owner.get_or_null(p_body);
	return body && body->get_hit_events_enabled();
}

Box3DJointImpl3D *Box3DPhysicsServer3D::_get_native_joint(const RID &p_joint) const {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return nullptr; }
	auto *joint = joint_owner.get_or_null(p_joint);
	// The adapter solves generic 6DOF itself. Its native filter joint has no physical reaction.
	if (!joint || !joint->get_body_a() || joint->get_type() == PhysicsServer3D::JOINT_TYPE_6DOF) { return nullptr; }
	const auto *space = joint->get_body_a()->get_space();
	return space && space->is_locked() ? nullptr : joint;
}

bool Box3DPhysicsServer3D::spherical_joint_set_motor(const RID &p_joint, bool p_enabled, const Vector3 &p_velocity, real_t p_max_torque) {
	if (!p_velocity.is_finite() || !std::isfinite(p_max_torque) || p_max_torque < 0) { return false; }
	auto *joint = dynamic_cast<Box3DSphericalJointImpl3D *>(_get_native_joint(p_joint));
	if (!joint) { return false; }
	joint->set_motor(p_enabled, p_velocity, p_max_torque);
	return true;
}

bool Box3DPhysicsServer3D::spherical_joint_set_spring(const RID &p_joint, bool p_enabled, const Quaternion &p_target, real_t p_hertz, real_t p_damping_ratio) {
	if (!p_target.is_finite() || !p_target.is_normalized() || !std::isfinite(p_hertz) || p_hertz < 0 ||
			!std::isfinite(p_damping_ratio) || p_damping_ratio < 0) { return false; }
	auto *joint = dynamic_cast<Box3DSphericalJointImpl3D *>(_get_native_joint(p_joint));
	if (!joint) { return false; }
	joint->set_spring(p_enabled, p_target.normalized(), p_hertz, p_damping_ratio);
	return true;
}

Dictionary Box3DPhysicsServer3D::spherical_joint_get_drive(const RID &p_joint) const {
	const auto *joint = dynamic_cast<const Box3DSphericalJointImpl3D *>(_get_native_joint(p_joint));
	return joint ? joint->get_drive() : Dictionary();
}

bool Box3DPhysicsServer3D::hinge_joint_set_motor(const RID &p_joint, bool p_enabled, real_t p_speed, real_t p_max_torque) {
	if (!std::isfinite(p_speed) || !std::isfinite(p_max_torque) || p_max_torque < 0) { return false; }
	auto *hinge = dynamic_cast<Box3DHingeJointImpl3D *>(_get_native_joint(p_joint));
	if (!hinge) { return false; }
	hinge->set_motor(p_enabled, p_speed, p_max_torque);
	return true;
}

bool Box3DPhysicsServer3D::hinge_joint_set_spring(const RID &p_joint, bool p_enabled, real_t p_target, real_t p_hertz, real_t p_damping_ratio, real_t p_max_torque) {
	if (!std::isfinite(p_target) || std::abs(p_target) > B3_PI || !std::isfinite(p_hertz) || p_hertz < 0 ||
			!std::isfinite(p_damping_ratio) || p_damping_ratio < 0 || !std::isfinite(p_max_torque) || p_max_torque < 0) { return false; }
	auto *hinge = dynamic_cast<Box3DHingeJointImpl3D *>(_get_native_joint(p_joint));
	if (!hinge) { return false; }
	hinge->set_spring(p_enabled, p_target, p_hertz, p_damping_ratio, p_max_torque);
	return true;
}

Dictionary Box3DPhysicsServer3D::hinge_joint_get_drive(const RID &p_joint) const {
	const auto *hinge = dynamic_cast<const Box3DHingeJointImpl3D *>(_get_native_joint(p_joint));
	return hinge ? hinge->get_drive() : Dictionary();
}

Array Box3DPhysicsServer3D::body_get_native_joints(const RID &p_body) const {
	Array result;
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return result; }
	const auto *body = body_owner.get_or_null(p_body);
	if (!body || !body->has_body_id() || !body->get_space() || body->get_space()->is_locked()) { return result; }
	const auto id = body->get_body_id();
	const int count = b3Body_GetJointCount(id);
	if (count <= 0) { return result; }
	Vector<b3JointId> ids;
	ids.resize(count);
	const int written = b3Body_GetJoints(id, ids.ptrw(), count);
	for (int i = 0; i < written; ++i) {
		// Collision exceptions and the adapter's 6DOF solver use internal filters.
		if (b3Joint_GetType(ids[i]) == b3_filterJoint) { continue; }
		const auto *joint = static_cast<const Box3DJointImpl3D *>(b3Joint_GetUserData(ids[i]));
		if (joint && joint->get_rid().is_valid() && joint_owner.get_or_null(joint->get_rid()) == joint &&
				B3_ID_EQUALS(joint->get_joint_id(), ids[i])) {
			result.push_back(joint->get_rid());
		}
	}
	return result;
}

Dictionary Box3DPhysicsServer3D::joint_get_native_state(const RID &p_joint) const {
	Dictionary result;
	const auto *joint = _get_native_joint(p_joint);
	if (!joint || !joint->has_joint_id()) { return result; }
	const auto id = joint->get_joint_id();
	const auto type = b3Joint_GetType(id);
	if (type == b3_filterJoint) { return result; }
	// Native A can be a world anchor even though the adapter stores the real body first.
	auto endpoint = [joint](b3BodyId p_id) {
		const auto *a = joint->get_body_a();
		const auto *b = joint->get_body_b();
		if (a && B3_ID_EQUALS(a->get_body_id(), p_id)) { return a->get_rid(); }
		if (b && B3_ID_EQUALS(b->get_body_id(), p_id)) { return b->get_rid(); }
		return RID();
	};
	result["type"] = int(type);
	result["body_a"] = endpoint(b3Joint_GetBodyA(id));
	result["body_b"] = endpoint(b3Joint_GetBodyB(id));
	result["frame_a"] = b3_to_godot(b3Joint_GetLocalFrameA(id));
	result["frame_b"] = b3_to_godot(b3Joint_GetLocalFrameB(id));
	result["awake"] = b3Joint_IsAwake(id);
	result["collide_connected"] = b3Joint_GetCollideConnected(id);
	float hertz, damping;
	b3Joint_GetConstraintTuning(id, &hertz, &damping);
	result["hertz"] = hertz;
	result["damping_ratio"] = damping;
	result["force_threshold"] = b3Joint_GetForceThreshold(id);
	result["torque_threshold"] = b3Joint_GetTorqueThreshold(id);
	result["linear_separation"] = b3Joint_GetLinearSeparation(id);
	// Box3D asserts for wheels because this metric is not defined for steering.
	if (type != b3_wheelJoint) {
		result["angular_separation"] = b3Joint_GetAngularSeparation(id);
	}
	return result;
}

bool Box3DPhysicsServer3D::joint_wake_bodies(const RID &p_joint) {
	const auto *joint = _get_native_joint(p_joint);
	if (!joint || !joint->has_joint_id()) { return false; }
	b3Joint_WakeBodies(joint->get_joint_id());
	return true;
}

Dictionary Box3DPhysicsServer3D::joint_get_reaction(const RID &p_joint) const {
	Dictionary result;
	const auto *joint = _get_native_joint(p_joint);
	if (!joint || !joint->has_joint_id()) { return result; }
	const b3JointId id = joint->get_joint_id();
	result["force"] = b3_to_godot(b3Joint_GetConstraintForce(id));
	result["torque"] = b3_to_godot(b3Joint_GetConstraintTorque(id));
	return result;
}

bool Box3DPhysicsServer3D::slider_joint_set_limits(const RID &p_joint, bool p_enabled, real_t p_lower, real_t p_upper) {
	if (!std::isfinite(p_lower) || !std::isfinite(p_upper) || p_lower > p_upper) { return false; }
	auto *slider = dynamic_cast<Box3DSliderJointImpl3D *>(_get_native_joint(p_joint));
	if (!slider) { return false; }
	slider->set_limits(p_enabled, p_lower, p_upper);
	return true;
}

bool Box3DPhysicsServer3D::slider_joint_set_motor(const RID &p_joint, bool p_enabled, real_t p_speed, real_t p_max_force) {
	if (!std::isfinite(p_speed) || !std::isfinite(p_max_force) || p_max_force < 0) { return false; }
	auto *slider = dynamic_cast<Box3DSliderJointImpl3D *>(_get_native_joint(p_joint));
	if (!slider) { return false; }
	slider->set_motor(p_enabled, p_speed, p_max_force);
	return true;
}

bool Box3DPhysicsServer3D::slider_joint_set_spring(const RID &p_joint, bool p_enabled, real_t p_target, real_t p_hertz, real_t p_damping_ratio) {
	if (!std::isfinite(p_target) || !std::isfinite(p_hertz) || p_hertz < 0 || !std::isfinite(p_damping_ratio) || p_damping_ratio < 0) { return false; }
	auto *slider = dynamic_cast<Box3DSliderJointImpl3D *>(_get_native_joint(p_joint));
	if (!slider) { return false; }
	slider->set_spring(p_enabled, p_target, p_hertz, p_damping_ratio);
	return true;
}

Dictionary Box3DPhysicsServer3D::slider_joint_get_drive(const RID &p_joint) const {
	const auto *slider = dynamic_cast<const Box3DSliderJointImpl3D *>(_get_native_joint(p_joint));
	return slider ? slider->get_drive() : Dictionary();
}

bool Box3DPhysicsServer3D::joint_set_event_thresholds(const RID &p_joint, real_t p_force, real_t p_torque) {
	if (!std::isfinite(p_force) || p_force < 0 || !std::isfinite(p_torque) || p_torque < 0) { return false; }
	auto *joint = _get_native_joint(p_joint);
	if (!joint) { return false; }
	joint->set_event_thresholds(p_force, p_torque);
	return true;
}

Vector2 Box3DPhysicsServer3D::joint_get_event_thresholds(const RID &p_joint) const {
	const auto *joint = _get_native_joint(p_joint);
	return joint ? joint->get_event_thresholds() : Vector2(-1, -1);
}

Array Box3DPhysicsServer3D::space_get_joint_events(const RID &p_space) const {
	Array result;
	if (!space_is_mutable(p_space)) { return result; }
	const auto *space = space_owner.get_or_null(p_space);
	for (const auto &event : space->get_joint_events()) {
		const auto *joint = joint_owner.get_or_null(event.joint);
		if (!joint || !joint->has_joint_id() || !B3_ID_EQUALS(joint->get_joint_id(), event.native_id)) { continue; }
		Dictionary entry;
		entry["joint"] = event.joint;
		entry["force"] = event.force;
		entry["torque"] = event.torque;
		result.push_back(entry);
	}
	return result;
}

Array Box3DPhysicsServer3D::space_get_contact_hit_events(const RID &p_space) const {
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

void Box3DPhysicsServer3D::space_set_hit_event_threshold(const RID &p_space, real_t p_value) {
	ERR_FAIL_COND(!std::isfinite(p_value) || p_value < 0);
	const auto *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	b3World_SetHitEventThreshold(space->get_world_id(), p_value);
}

real_t Box3DPhysicsServer3D::space_get_hit_event_threshold(const RID &p_space) const {
	const auto *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, 0);
	ERR_FAIL_COND_V(space->is_locked(), 0);
	return b3World_GetHitEventThreshold(space->get_world_id());
}

bool Box3DPhysicsServer3D::object_set_collision_filter(const RID &p_object, uint64_t p_category, uint64_t p_mask, int32_t p_group) {
	Box3DShapedObjectImpl3D *object = body_owner.get_or_null(p_object);
	if (!object) { object = area_owner.get_or_null(p_object); }
	if (!object || (object->get_space() && object->get_space()->is_locked())) { return false; }
	object->set_collision_filter(p_category, p_mask, p_group);
	return true;
}

Dictionary Box3DPhysicsServer3D::object_get_collision_filter(const RID &p_object) const {
	Box3DShapedObjectImpl3D *object = body_owner.get_or_null(p_object);
	if (!object) { object = area_owner.get_or_null(p_object); }
	Dictionary result;
	if (!object || (object->get_space() && object->get_space()->is_locked())) { return result; }
	result["category"] = object->get_collision_layer();
	result["mask"] = object->get_collision_mask();
	result["group"] = object->get_collision_group();
	return result;
}

Dictionary Box3DPhysicsServer3D::box3d_query_identity(RID p_rid, int p_index) {
	auto *server = Box3DPhysicsServer3D::get_singleton();
	Box3DShapedObjectImpl3D *object = server->get_body(p_rid);
	const bool is_area = object == nullptr;
	if (!object) { object = server->get_area(p_rid); }
	Dictionary result;
	if (!object) { return result; }
	result["rid"] = p_rid;
	result["collider_id"] = object->get_instance_id();
	result["shape"] = p_index;
	result["generation"] = object->get_shape_generation(p_index);
	result["is_area"] = is_area;
	// Initial overlaps have no unique triangle. Return the attachment's default.
	const bool live = p_index >= 0 && p_index < object->get_shape_count() && object->has_shape_id(p_index);
	result["material_id"] = live ? b3Shape_GetSurfaceMaterial(object->get_shape_id(p_index)).userMaterialId : uint64_t(0);
	return result;
}

Array Box3DPhysicsServer3D::space_intersect_point64(const RID &p_space, const Vector3 &p_position, uint64_t p_mask, bool p_bodies, bool p_areas, const TypedArray<RID> &p_exclude, int32_t p_max_results, bool p_static_tree_only) const {
	Array result;
	if (p_static_tree_only && !space_is_mutable(p_space)) { return result; }
	const auto *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, result);
	ERR_FAIL_COND_V(space->is_locked() || !p_position.is_finite() || p_max_results < 0 || p_max_results > 65536, result);
	if (!p_max_results || !p_mask || (!p_bodies && !p_areas)) { return result; }
	Box3DQueryFilter3D filter(p_mask, p_bodies, p_areas);
	for (int i = 0; i < p_exclude.size(); ++i) { filter.exclude.insert(p_exclude[i]); }
	LocalVector<PhysicsServer3DExtensionShapeResult> hits;
	hits.resize(p_max_results);
	const int count = space->get_direct_state()->intersect_point_filtered(p_position, filter, hits.ptr(), p_max_results, p_static_tree_only);
	for (int i = 0; i < count; ++i) { result.push_back(box3d_query_identity(hits[i].rid, hits[i].shape)); }
	return result;
}

Dictionary Box3DPhysicsServer3D::space_intersect_ray64(const RID &p_space, const Vector3 &p_from, const Vector3 &p_to, uint64_t p_mask, bool p_bodies, bool p_areas, const TypedArray<RID> &p_exclude, bool p_hit_from_inside) const {
	Dictionary result;
	const auto *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, result);
	ERR_FAIL_COND_V(space->is_locked() || !p_from.is_finite() || !p_to.is_finite(), result);
	if (!p_mask || (!p_bodies && !p_areas)) { return result; }
	Box3DQueryFilter3D filter(p_mask, p_bodies, p_areas);
	for (int i = 0; i < p_exclude.size(); ++i) { filter.exclude.insert(p_exclude[i]); }
	PhysicsServer3DExtensionRayResult hit{};
	uint64_t material = 0;
	if (!space->get_direct_state()->intersect_ray_filtered(p_from, p_to, filter, p_hit_from_inside, &hit, &material)) { return result; }
	result = box3d_query_identity(hit.rid, hit.shape);
	if (!hit.normal.is_zero_approx()) { result["material_id"] = material; }
	result["face_index"] = hit.face_index;
	result["position"] = hit.position;
	result["normal"] = hit.normal;
	result["fraction"] = p_from == p_to ? 0.0 : p_from.distance_to(hit.position) / p_from.distance_to(p_to);
	return result;
}

static bool box3d_valid_query_parameters(const Ref<PhysicsShapeQueryParameters3D> &p_parameters) {
	return p_parameters.is_valid() && p_parameters->get_transform().is_finite() && p_parameters->get_transform().basis.determinant() != 0 &&
		p_parameters->get_motion().is_finite() && std::isfinite(p_parameters->get_margin()) && p_parameters->get_margin() >= 0;
}

Array Box3DPhysicsServer3D::space_overlap_shape64(const RID &p_space, const Ref<PhysicsShapeQueryParameters3D> &p_parameters, uint64_t p_mask, int32_t p_max_results, bool p_static_tree_only) const {
	Array result;
	if (p_static_tree_only && !space_is_mutable(p_space)) { return result; }
	const auto *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, result);
	ERR_FAIL_COND_V(space->is_locked() || !box3d_valid_query_parameters(p_parameters) || p_parameters->get_motion() != Vector3() || p_max_results < 0 || p_max_results > 65536, result);
	if (!p_max_results || !p_mask) { return result; }
	Box3DQueryFilter3D filter(p_mask, p_parameters->is_collide_with_bodies_enabled(), p_parameters->is_collide_with_areas_enabled());
	const TypedArray<RID> exclude = p_parameters->get_exclude();
	for (int i = 0; i < exclude.size(); ++i) { filter.exclude.insert(exclude[i]); }
	LocalVector<PhysicsServer3DExtensionShapeResult> hits;
	hits.resize(p_max_results);
	const int count = space->get_direct_state()->overlap_shape_filtered(p_parameters->get_shape_rid(), p_parameters->get_transform(), p_parameters->get_margin(), filter, hits.ptr(), p_max_results, p_static_tree_only);
	for (int i = 0; i < count; ++i) { result.push_back(box3d_query_identity(hits[i].rid, hits[i].shape)); }
	return result;
}

// The common walk probe only needs the wall fraction. Avoid allocating two query
// resources, result dictionaries and a managed overlap list on every grounded step.
// -1 means no lift (miss, initial overlap or walkable face). -2 requests the full
// hierarchy-aware scene trace, including when a child collider obscures the result.
real_t Box3DPhysicsServer3D::body_probe_step_wall(const RID &p_body, const RID &p_capsule, const Vector3 &p_from, const Vector3 &p_to, uint64_t p_mask, real_t p_floor_cos) const {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) {
		return -2;
	}
	auto *body = get_body(p_body);
	auto *space = body ? body->get_space() : nullptr;
	const Vector3 motion = p_to - p_from;
	if (!space || space->is_locked() || !body->get_instance_id() || !p_from.is_finite() || !motion.is_finite() ||
			!std::isfinite(p_floor_cos) || !dynamic_cast<Box3DCapsuleShapeImpl3D *>(get_shape(p_capsule))) {
		return -2;
	}
	if (!p_mask) {
		return -1;
	}
	auto needs_hierarchy = [body](uint64_t other) {
		if (!other) {
			return false;
		}
		auto *owner = Object::cast_to<Node>(ObjectDB::get_instance(body->get_instance_id()));
		auto *node = Object::cast_to<Node>(ObjectDB::get_instance(other));
		return !owner || !node || owner == node || owner->is_ancestor_of(node);
	};

	auto *state = space->get_direct_state();
	const Transform3D transform(Basis(), p_from);
	Box3DQueryFilter3D filter(p_mask, true, false);
	filter.exclude.insert(p_body);
	PhysicsServer3DExtensionShapeResult overlap{};
	if (state->overlap_shape_filtered(p_capsule, transform, 0, filter, &overlap, 1)) {
		return needs_hierarchy(overlap.collider_id) ? -2 : -1;
	}
	if (motion == Vector3()) {
		return -1;
	}
	PhysicsServer3DExtensionShapeRestInfo hit{};
	float safe = 1, unsafe = 1;
	if (!state->cast_shape_filtered(p_capsule, transform, motion, 0, filter, &safe, &unsafe, &hit)) {
		return -2;
	}
	if (!hit.rid.is_valid()) {
		return -1;
	}
	if (needs_hierarchy(hit.collider_id)) {
		return -2;
	}
	return hit.normal.y >= p_floor_cos ? -1 : unsafe;
}

Dictionary Box3DPhysicsServer3D::space_cast_shape64(const RID &p_space, const Ref<PhysicsShapeQueryParameters3D> &p_parameters, uint64_t p_mask) const {
	Dictionary result;
	const auto *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, result);
	ERR_FAIL_COND_V(space->is_locked() || !box3d_valid_query_parameters(p_parameters), result);
	if (!p_mask) { return result; }
	Box3DQueryFilter3D filter(p_mask, p_parameters->is_collide_with_bodies_enabled(), p_parameters->is_collide_with_areas_enabled());
	const TypedArray<RID> exclude = p_parameters->get_exclude();
	for (int i = 0; i < exclude.size(); ++i) { filter.exclude.insert(exclude[i]); }
	PhysicsServer3DExtensionShapeRestInfo hit{};
	float safe = 1, unsafe = 1;
	uint64_t material = 0;
	if (!space->get_direct_state()->cast_shape_filtered(p_parameters->get_shape_rid(), p_parameters->get_transform(), p_parameters->get_motion(), p_parameters->get_margin(), filter, &safe, &unsafe, &hit, &material) || !hit.rid.is_valid()) { return result; }
	result = box3d_query_identity(hit.rid, hit.shape);
	result["material_id"] = material;
	result["position"] = hit.point;
	result["normal"] = hit.normal;
	result["fraction"] = unsafe;
	return result;
}

bool Box3DPhysicsServer3D::space_set_execution_mode(const RID &p_space, int32_t p_mode) {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return false; }
	auto *space = space_owner.get_or_null(p_space);
	return space && space->set_execution_mode(p_mode);
}
int32_t Box3DPhysicsServer3D::space_get_execution_mode(const RID &p_space) const {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return -1; }
	const auto *space = space_owner.get_or_null(p_space);
	return space ? space->get_execution_mode() : -1;
}
uint64_t Box3DPhysicsServer3D::space_get_last_step_thread_id(const RID &p_space) const {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return 0; }
	const auto *space = space_owner.get_or_null(p_space);
	return space ? space->get_last_step_thread_id() : 0;
}


void Box3DPhysicsServer3D::space_enable_sleeping(const RID &p_space, bool p_enabled) {
	ERR_FAIL_COND(OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id());
	Box3DSpace3D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	b3World_EnableSleeping(space->get_world_id(), p_enabled);
}

bool Box3DPhysicsServer3D::space_is_sleeping_enabled(const RID &p_space) const {
	ERR_FAIL_COND_V(OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id(), false);
	Box3DSpace3D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, false);
	ERR_FAIL_COND_V(space->is_locked(), false);
	return b3World_IsSleepingEnabled(space->get_world_id());
}

void Box3DPhysicsServer3D::space_enable_continuous(const RID &p_space, bool p_enabled) {
	ERR_FAIL_COND(OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id());
	Box3DSpace3D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	b3World_EnableContinuous(space->get_world_id(), p_enabled);
}

bool Box3DPhysicsServer3D::space_is_continuous_enabled(const RID &p_space) const {
	ERR_FAIL_COND_V(OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id(), false);
	Box3DSpace3D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, false);
	ERR_FAIL_COND_V(space->is_locked(), false);
	return b3World_IsContinuousEnabled(space->get_world_id());
}

void Box3DPhysicsServer3D::space_enable_warm_starting(const RID &p_space, bool p_enabled) {
	ERR_FAIL_COND(OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id());
	Box3DSpace3D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	b3World_EnableWarmStarting(space->get_world_id(), p_enabled);
}

bool Box3DPhysicsServer3D::space_is_warm_starting_enabled(const RID &p_space) const {
	ERR_FAIL_COND_V(OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id(), false);
	Box3DSpace3D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, false);
	ERR_FAIL_COND_V(space->is_locked(), false);
	return b3World_IsWarmStartingEnabled(space->get_world_id());
}

bool Box3DPhysicsServer3D::space_set_restitution_iterations(const RID &p_space, int64_t p_iterations) {
	if (p_iterations < 0 || p_iterations > B3_MAX_RESTITUTION_ITERATIONS || !space_is_mutable(p_space)) { return false; }
	b3World_SetRestitutionIterations(space_owner.get_or_null(p_space)->get_world_id(), static_cast<int>(p_iterations));
	return true;
}

int32_t Box3DPhysicsServer3D::space_get_restitution_iterations(const RID &p_space) const {
	if (!space_is_mutable(p_space)) { return -1; }
	return b3World_GetRestitutionIterations(space_owner.get_or_null(p_space)->get_world_id());
}

bool Box3DPhysicsServer3D::space_enable_restitution_propagation(const RID &p_space, bool p_enabled) {
	if (!space_is_mutable(p_space)) { return false; }
	b3World_EnableRestitutionPropagation(space_owner.get_or_null(p_space)->get_world_id(), p_enabled);
	return true;
}

bool Box3DPhysicsServer3D::space_is_restitution_propagation_enabled(const RID &p_space) const {
	return space_is_mutable(p_space) && b3World_IsRestitutionPropagationEnabled(space_owner.get_or_null(p_space)->get_world_id());
}

bool Box3DPhysicsServer3D::space_set_isotropic_inertia_tolerance(const RID &p_space, real_t p_tolerance) {
	if (!std::isfinite(p_tolerance) || p_tolerance < 0 || p_tolerance > 1 || !space_is_mutable(p_space)) { return false; }
	b3World_SetIsotropicInertiaTolerance(space_owner.get_or_null(p_space)->get_world_id(), static_cast<float>(p_tolerance));
	return true;
}

real_t Box3DPhysicsServer3D::space_get_isotropic_inertia_tolerance(const RID &p_space) const {
	if (!space_is_mutable(p_space)) { return -1; }
	return b3World_GetIsotropicInertiaTolerance(space_owner.get_or_null(p_space)->get_world_id());
}

Box3DSpace3D *Box3DPhysicsServer3D::_recording_space(const RID &p_space) const {
	if (!space_is_mutable(p_space)) { return nullptr; }
	auto *space = space_owner.get_or_null(p_space);
	return b3World_IsValid(space->get_world_id()) ? space : nullptr;
}

bool Box3DPhysicsServer3D::space_start_recording(const RID &p_space) {
	auto *space = _recording_space(p_space);
	return space && space->start_recording();
}

bool Box3DPhysicsServer3D::space_stop_recording(const RID &p_space) {
	auto *space = _recording_space(p_space);
	return space && space->stop_recording();
}

bool Box3DPhysicsServer3D::space_clear_recording(const RID &p_space) {
	auto *space = _recording_space(p_space);
	return space && space->clear_recording();
}

bool Box3DPhysicsServer3D::space_replay_seek(const RID &p_space, int32_t p_frame) {
	auto *space = _recording_space(p_space);
	auto *player = space ? space->get_replay_player() : nullptr;
	if (!player || p_frame < 0 || p_frame > b3RecPlayer_GetFrameCount(player)) { return false; }
	b3RecPlayer_SeekFrame(player, p_frame);
	return b3RecPlayer_GetFrame(player) == p_frame;
}

bool Box3DPhysicsServer3D::space_replay_step(const RID &p_space) {
	auto *space = _recording_space(p_space);
	auto *player = space ? space->get_replay_player() : nullptr;
	// Beyond the final Step, the stream can contain mutators for an unfinished frame.
	if (!player || b3RecPlayer_GetFrame(player) >= b3RecPlayer_GetFrameCount(player)) { return false; }
	return b3RecPlayer_StepFrame(player);
}

bool Box3DPhysicsServer3D::space_replay_restart(const RID &p_space) {
	auto *space = _recording_space(p_space);
	auto *player = space ? space->get_replay_player() : nullptr;
	if (!player) { return false; }
	b3RecPlayer_Restart(player);
	return b3RecPlayer_GetFrame(player) == 0;
}

Dictionary Box3DPhysicsServer3D::space_get_recording_info(const RID &p_space) const {
	auto *space = _recording_space(p_space);
	return space ? space->get_recording_info() : Dictionary();
}

Dictionary Box3DPhysicsServer3D::space_get_replay_query(const RID &p_space, int32_t p_index) const {
	auto *space = _recording_space(p_space);
	auto *player = space ? space->get_replay_player() : nullptr;
	if (!player || p_index < 0 || p_index >= b3RecPlayer_GetFrameQueryCount(player)) { return Dictionary(); }

	const auto query = b3RecPlayer_GetFrameQuery(player, p_index);
	// Iron shares query codes across physics backends. The native enums differ.
	int type;
	switch (query.type) {
		case b3_recQueryOverlapAABB: type = 0; break;
		case b3_recQueryOverlapShape: type = 1; break;
		case b3_recQueryCastRay: type = 2; break;
		case b3_recQueryCastShape: type = 3; break;
		case b3_recQueryCollideMover: type = 4; break;
		case b3_recQueryCastRayClosest: type = 5; break;
		case b3_recQueryCastMover: type = 6; break;
		default: return Dictionary();
	}
	Dictionary result;
	result["type"] = type;
	result["category_bits"] = query.filter.categoryBits;
	result["mask_bits"] = query.filter.maskBits;
	result["bounds"] = b3_to_godot(query.aabb);
	result["origin"] = b3_to_godot(query.origin);
	result["translation"] = b3_to_godot(query.translation);
	result["hits"] = query.hitCount;
	result["id"] = query.id;
	result["name"] = query.name ? String::utf8(query.name) : String();
	result["key"] = query.key;
	return result;
}

Dictionary Box3DPhysicsServer3D::space_get_replay_query_hit(const RID &p_space, int32_t p_index, int32_t p_hit) const {
	auto *space = _recording_space(p_space);
	auto *player = space ? space->get_replay_player() : nullptr;
	if (!player || p_index < 0 || p_index >= b3RecPlayer_GetFrameQueryCount(player)) { return Dictionary(); }
	const auto query = b3RecPlayer_GetFrameQuery(player, p_index);
	if (p_hit < 0 || p_hit >= query.hitCount) { return Dictionary(); }

	const auto hit = b3RecPlayer_GetFrameQueryHit(player, p_index, p_hit);
	// Overlaps and mover planes reuse native scratch without filling cast geometry.
	const bool has_geometry = query.type == b3_recQueryCastRay || query.type == b3_recQueryCastRayClosest || query.type == b3_recQueryCastShape;
	Dictionary result;
	result["point"] = has_geometry ? b3_to_godot(hit.point) : Vector3();
	result["normal"] = has_geometry ? b3_to_godot(hit.normal) : Vector3();
	result["fraction"] = has_geometry ? hit.fraction : 0.0f;
	// The shape may have been destroyed since the query. Never dereference this token.
	result["shape"] = b3StoreShapeId(hit.shape);
	return result;
}

Variant Box3DPhysicsServer3D::space_get_replay_body_transform(const RID &p_space, int32_t p_index) const {
	auto *space = _recording_space(p_space);
	auto *player = space ? space->get_replay_player() : nullptr;
	if (!player || p_index < 0 || p_index >= b3RecPlayer_GetBodyCount(player)) { return Variant(); }
	// Replay ordinals can reference destroyed bodies and IDs are remapped on seek.
	const b3BodyId body = b3RecPlayer_GetBodyId(player, p_index);
	if (B3_IS_NULL(body) || !b3Body_IsValid(body)) { return Variant(); }
	return b3_to_godot(b3Body_GetTransform(body));
}

Variant Box3DPhysicsServer3D::space_get_bounds(const RID &p_space) const {
	if (!space_is_mutable(p_space)) { return Variant(); }
	return b3_to_godot(b3World_GetBounds(space_owner.get_or_null(p_space)->get_world_id()));
}

void Box3DPhysicsServer3D::space_set_restitution_threshold(const RID &p_space, real_t p_value) {
	ERR_FAIL_COND(OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id());
	ERR_FAIL_COND(!std::isfinite(p_value) || p_value < 0);
	Box3DSpace3D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	b3World_SetRestitutionThreshold(space->get_world_id(), p_value);
}

real_t Box3DPhysicsServer3D::space_get_restitution_threshold(const RID &p_space) const {
	ERR_FAIL_COND_V(OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id(), 0);
	Box3DSpace3D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, 0);
	ERR_FAIL_COND_V(space->is_locked(), 0);
	return b3World_GetRestitutionThreshold(space->get_world_id());
}

void Box3DPhysicsServer3D::space_set_maximum_linear_speed(const RID &p_space, real_t p_value) {
	ERR_FAIL_COND(OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id());
	ERR_FAIL_COND(!std::isfinite(p_value) || p_value <= 0);
	Box3DSpace3D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	b3World_SetMaximumLinearSpeed(space->get_world_id(), p_value);
}

real_t Box3DPhysicsServer3D::space_get_maximum_linear_speed(const RID &p_space) const {
	ERR_FAIL_COND_V(OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id(), 0);
	Box3DSpace3D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, 0);
	ERR_FAIL_COND_V(space->is_locked(), 0);
	return b3World_GetMaximumLinearSpeed(space->get_world_id());
}

void Box3DPhysicsServer3D::space_set_substeps(const RID &p_space, int32_t p_value) {
	ERR_FAIL_COND(OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id());
	ERR_FAIL_COND(p_value < 1 || p_value > 64);
	Box3DSpace3D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	space->set_substeps(p_value);
}

int32_t Box3DPhysicsServer3D::space_get_substeps(const RID &p_space) const {
	ERR_FAIL_COND_V(OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id(), 0);
	Box3DSpace3D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, int32_t());
	ERR_FAIL_COND_V(space->is_locked(), int32_t());
	return space->get_substeps();
}

void Box3DPhysicsServer3D::space_set_contact_tuning(const RID &p_space, const Vector3 &p_value) {
	ERR_FAIL_COND(OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id());
	ERR_FAIL_COND(!p_value.is_finite() || p_value.x < 0 || p_value.y < 0 || p_value.z < 0);
	Box3DSpace3D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL(space);
	ERR_FAIL_COND(space->is_locked());
	space->set_contact_tuning(p_value);
}

Vector3 Box3DPhysicsServer3D::space_get_contact_tuning(const RID &p_space) const {
	ERR_FAIL_COND_V(OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id(), Vector3());
	Box3DSpace3D *space = space_owner.get_or_null(p_space);
	ERR_FAIL_NULL_V(space, Vector3());
	ERR_FAIL_COND_V(space->is_locked(), Vector3());
	return space->get_contact_tuning();
}

Dictionary Box3DPhysicsServer3D::space_get_profile(const RID &p_space) const {
	Dictionary result;
	if (!space_is_mutable(p_space)) { return result; }
	const b3WorldId world = space_owner.get_or_null(p_space)->get_world_id();
	const b3Profile data = b3World_GetProfile(world);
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

Dictionary Box3DPhysicsServer3D::space_get_counters(const RID &p_space) const {
	Dictionary result;
	if (!space_is_mutable(p_space)) { return result; }
	const b3WorldId world = space_owner.get_or_null(p_space)->get_world_id();
	const b3Counters data = b3World_GetCounters(world);
	result["byteCount"] = data.byteCount;
	result["bodyCount"] = data.bodyCount;
	result["shapeCount"] = data.shapeCount;
	result["contactCount"] = data.contactCount;
	result["jointCount"] = data.jointCount;
	result["islandCount"] = data.islandCount;
	result["stackUsed"] = data.stackUsed;
	result["arenaCapacity"] = data.arenaCapacity;
	result["staticTreeHeight"] = data.staticTreeHeight;
	result["treeHeight"] = data.treeHeight;
	result["satCallCount"] = data.satCallCount;
	result["satCacheHitCount"] = data.satCacheHitCount;
	result["taskCount"] = data.taskCount;
	result["enqueueCount"] = data.enqueueCount;
	PackedInt32Array colorCounts;
	for (int count : data.colorCounts) { colorCounts.push_back(count); }
	result["colorCounts"] = colorCounts;
	PackedInt32Array manifoldCounts;
	for (int count : data.manifoldCounts) { manifoldCounts.push_back(count); }
	result["manifoldCounts"] = manifoldCounts;
	result["awakeContactCount"] = data.awakeContactCount;
	result["recycledContactCount"] = data.recycledContactCount;
	result["distanceIterations"] = data.distanceIterations;
	result["pushBackIterations"] = data.pushBackIterations;
	result["rootIterations"] = data.rootIterations;
	result["awakeBodyCount"] = b3World_GetAwakeBodyCount(world);
	return result;
}

Dictionary Box3DPhysicsServer3D::space_get_max_capacity(const RID &p_space) const {
	Dictionary result;
	if (!space_is_mutable(p_space)) { return result; }
	const b3WorldId world = space_owner.get_or_null(p_space)->get_world_id();
	const b3Capacity data = b3World_GetMaxCapacity(world);
	result["staticShapeCount"] = data.staticShapeCount;
	result["dynamicShapeCount"] = data.dynamicShapeCount;
	result["staticBodyCount"] = data.staticBodyCount;
	result["dynamicBodyCount"] = data.dynamicBodyCount;
	result["contactCount"] = data.contactCount;
	return result;
}

int Box3DPhysicsServer3D::space_get_worker_count(const RID &p_space) const {
	if (!space_is_mutable(p_space)) { return 0; }
	return b3World_GetWorkerCount(space_owner.get_or_null(p_space)->get_world_id());
}

bool Box3DPhysicsServer3D::space_set_worker_count(const RID &p_space, int32_t p_count) {
	if (p_count < 1 || p_count > B3_MAX_WORKERS || !space_is_mutable(p_space)) { return false; }
	const b3WorldId world = space_owner.get_or_null(p_space)->get_world_id();
	b3World_SetWorkerCount(world, p_count);
	return b3World_GetWorkerCount(world) == p_count;
}

bool Box3DPhysicsServer3D::space_is_mutable(const RID &p_space) const {
	if (OS::get_singleton()->get_thread_caller_id() != OS::get_singleton()->get_main_thread_id()) { return false; }
	const auto *space = space_owner.get_or_null(p_space);
	return space && !space->is_locked();
}


bool Box3DPhysicsServer3D::space_set_allowed_penetration(const RID &p_space, real_t p_distance) {
	if (!std::isfinite(p_distance) || p_distance < 0 || !std::isfinite((float)p_distance)) { return false; }
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return false; }
	Box3DSpace3D *space = space_owner.get_or_null(p_space);
	return space && !space->is_locked() && b3World_SetAllowedPenetration(space->get_world_id(), (float)p_distance);
}

real_t Box3DPhysicsServer3D::space_get_allowed_penetration(const RID &p_space) const {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return -1; }
	const Box3DSpace3D *space = space_owner.get_or_null(p_space);
	return space && !space->is_locked() ? b3World_GetAllowedPenetration(space->get_world_id()) : -1;
}

bool Box3DPhysicsServer3D::space_set_time_to_sleep(const RID &p_space, real_t p_seconds) {
	if (!std::isfinite(p_seconds) || p_seconds < 0 || !std::isfinite((float)p_seconds)) { return false; }
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return false; }
	Box3DSpace3D *space = space_owner.get_or_null(p_space);
	return space && !space->is_locked() && b3World_SetTimeToSleep(space->get_world_id(), (float)p_seconds);
}

real_t Box3DPhysicsServer3D::space_get_time_to_sleep(const RID &p_space) const {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return -1; }
	const Box3DSpace3D *space = space_owner.get_or_null(p_space);
	return space && !space->is_locked() ? b3World_GetTimeToSleep(space->get_world_id()) : -1;
}


bool Box3DPhysicsServer3D::space_set_sleep_thresholds(const RID &p_space, real_t p_linear, real_t p_angular) {
	if (!std::isfinite(p_linear) || !std::isfinite(p_angular) || p_linear < 0 || p_angular < 0) { return false; }
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return false; }
	auto *space = space_owner.get_or_null(p_space);
	return space && !space->is_locked() && b3World_SetSleepThresholds(space->get_world_id(), (float)p_linear, (float)p_angular);
}

Vector2 Box3DPhysicsServer3D::space_get_sleep_thresholds(const RID &p_space) const {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return Vector2(-1, -1); }
	const auto *space = space_owner.get_or_null(p_space);
	return space && !space->is_locked() ? Vector2(b3World_GetLinearSleepThreshold(space->get_world_id()), b3World_GetAngularSleepThreshold(space->get_world_id())) : Vector2(-1, -1);
}

bool Box3DPhysicsServer3D::body_set_sleep_threshold(const RID &p_body, real_t p_value) {
	if (!std::isfinite(p_value) || p_value < 0 || !std::isfinite((float)p_value)) { return false; }
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return false; }
	auto *body = body_owner.get_or_null(p_body);
	if (!body || (body->get_space() && body->get_space()->is_locked())) { return false; }
	body->set_sleep_threshold(p_value);
	return true;
}

real_t Box3DPhysicsServer3D::body_get_sleep_threshold(const RID &p_body) const {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return -1; }
	const auto *body = body_owner.get_or_null(p_body);
	return body && (!body->get_space() || !body->get_space()->is_locked()) ? body->get_sleep_threshold() : -1;
}

bool Box3DPhysicsServer3D::body_set_use_world_sleep_thresholds(const RID &p_body, bool p_enabled) {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return false; }
	auto *body = body_owner.get_or_null(p_body);
	if (!body || (body->get_space() && body->get_space()->is_locked())) { return false; }
	body->set_use_world_sleep_thresholds(p_enabled);
	return true;
}

int32_t Box3DPhysicsServer3D::body_get_use_world_sleep_thresholds(const RID &p_body) const {
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return -1; }
	const auto *body = body_owner.get_or_null(p_body);
	return body && (!body->get_space() || !body->get_space()->is_locked()) ? int32_t(body->get_use_world_sleep_thresholds()) : -1;
}
