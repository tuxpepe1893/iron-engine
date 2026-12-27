#include "box2d_shape_instance.h"

#include "../bodies/box2d_collision_object_2d.h"

Box2DShapeInstance::Box2DShapeInstance(
		Box2DCollisionObject2D *p_object,
		Box2DShape2D *p_shape,
		const Transform2D &p_transform,
		bool p_disabled) :
		object(p_object),
		shape(p_shape),
		transform(p_transform),
		disabled(p_disabled) {
	ERR_FAIL_NULL(shape);
	shape->add_object_reference(object);
	shape_type = shape->get_type();
}

Box2DShapeInstance::~Box2DShapeInstance() {
	if (!shape || !object) {
		return;
	}
	shape->remove_from_body(this);
	shape->remove_object_reference(object);
}

Box2DShapeInstance::Box2DShapeInstance(Box2DShapeInstance &&p_other) noexcept {
	*this = std::move(p_other);
}

Box2DShapeInstance &Box2DShapeInstance::operator=(Box2DShapeInstance &&p_other) noexcept {
	if (this == &p_other) {
		return *this;
	}
	if (shape && object) {
		shape->remove_from_body(this);
		shape->remove_object_reference(object);
	}
	generation = p_other.generation;
	p_other.generation = 0;
	object = p_other.object;
	shape = p_other.shape;
	shape_type = p_other.shape_type;
	shape_ids = std::move(p_other.shape_ids);
	terrain = std::move(p_other.terrain);
	convex_hull = std::move(p_other.convex_hull);
	transform = p_other.transform;
	disabled = p_other.disabled;
	filter_overridden = p_other.filter_overridden;
	filter_override = p_other.filter_override;
	events = p_other.events;
	density = p_other.density;
	material_overridden = p_other.material_overridden;
	material_override = p_other.material_override;
	one_way_collision = p_other.one_way_collision;
	one_way_collision_direction = p_other.one_way_collision_direction;
	one_way_collision_margin = p_other.one_way_collision_margin;
	set_index(p_other.index);
	p_other.object = nullptr;
	p_other.shape = nullptr;
	return *this;
}

void Box2DShapeInstance::set_index(int p_index) {
	index = p_index;
	// LocalVector can relocate its storage. Rebind native callbacks to the new
	// address after insertion, removal and moves, before the next physics step.
	for (b2ShapeId id : shape_ids) {
		if (b2Shape_IsValid(id)) {
			b2Shape_SetUserData(id, this);
		}
	}
}

void Box2DShapeInstance::set_shape(Box2DShape2D *p_shape) {
	if (shape == p_shape) {
		return;
	}
	if (shape && object) {
		shape->remove_from_body(this);
		shape->remove_object_reference(object);
	}
	terrain.reset();
	shape = p_shape;
	shape_type = shape->get_type();
	shape->add_object_reference(object);
}

void Box2DShapeInstance::build() {
	ERR_FAIL_COND(!shape);
	ERR_FAIL_COND(!object);

	shape->remove_from_body(this);

	if (disabled) {
		return;
	}

	shape->add_to_body(this);
}

Transform2D Box2DShapeInstance::get_global_transform() const {
	Transform2D parent_transform = object->get_transform();
	return get_global_transform_with_parent_transform(parent_transform);
}

Transform2D Box2DShapeInstance::get_global_transform_with_parent_transform(const Transform2D &p_parent_transform) const {
	Transform2D parent_scale_and_skew = Transform2D(0.0, p_parent_transform.get_scale(), p_parent_transform.get_skew(), Vector2());
	return parent_scale_and_skew * transform;
}

b2Filter Box2DShapeInstance::get_collision_filter() const {
	return filter_overridden ? filter_override : object->get_collision_filter();
}

void Box2DShapeInstance::set_collision_filter(const b2Filter &p_filter, bool p_override) {
	filter_overridden = p_override;
	filter_override = p_filter;
	if (!object->in_space() || disabled) { return; }

	const b2Filter filter = get_collision_filter();
	for (b2ShapeId id : shape_ids) {
		b2Shape_SetFilter(id, filter);
	}
}

bool Box2DShapeInstance::supports_density() const {
	switch (shape_type) {
		case PhysicsServer2D::SHAPE_CIRCLE:
		case PhysicsServer2D::SHAPE_CAPSULE:
		case PhysicsServer2D::SHAPE_RECTANGLE:
		case PhysicsServer2D::SHAPE_CONVEX_POLYGON:
			return true;
		default:
			return false;
	}
}

void Box2DShapeInstance::set_density(float p_density) {
	if (density == p_density) { return; }
	density = p_density;
	if (!object->in_space() || disabled || shape_ids.is_empty()) { return; }

	// Update every piece before recomputing mass once through the engine.
	for (b2ShapeId id : shape_ids) {
		b2Shape_SetDensity(id, density, false);
	}
	if (object->is_dynamic()) {
		b2Body_SetAwake(object->get_body_id(), true);
		object->shapes_changed();
	}
}

b2SurfaceMaterial Box2DShapeInstance::get_material() const {
	if (material_overridden) { return material_override; }
	// Conveyor speed can be set alone while friction and bounce still follow the body.
	b2SurfaceMaterial result = object->get_shape_def().material;
	result.tangentSpeed = material_override.tangentSpeed;
	return result;
}

void Box2DShapeInstance::attach_terrain(b2ChainId p_chain, const b2ShapeDef &p_fixture) {
	if (!terrain) { terrain = std::make_unique<Terrain>(); }
	terrain->chain = p_chain;
	shape_ids.resize(b2Chain_GetSegmentCount(p_chain));
	b2Chain_GetSegments(p_chain, shape_ids.ptr(), shape_ids.size());
	for (uint32_t i = 0; i < shape_ids.size(); ++i) {
		const auto id = shape_ids[i];
		terrain->indices.insert(b2StoreShapeId(id), int(i));
		if (p_fixture.enableContactEvents) { b2Shape_EnableContactEvents(id, true); }
		if (p_fixture.enableHitEvents) { b2Shape_EnableHitEvents(id, true); }
		if (p_fixture.enablePreSolveEvents) { b2Shape_EnablePreSolveEvents(id, true); }
	}
	for (const auto &entry : terrain->materials) {
		b2Chain_SetSurfaceMaterial(p_chain, &entry.value, entry.key);
	}
}

bool Box2DShapeInstance::destroy_terrain() {
	if (!terrain) { return false; }
	if (B2_IS_NON_NULL(terrain->chain) && b2Chain_IsValid(terrain->chain)) { b2DestroyChain(terrain->chain); }
	clear_shape_ids();
	return true;
}

int Box2DShapeInstance::terrain_index(b2ShapeId p_id) const {
	const int *index = terrain ? terrain->indices.getptr(b2StoreShapeId(p_id)) : nullptr;
	return index ? *index : -1;
}

b2SurfaceMaterial Box2DShapeInstance::get_segment_material(int p_index) const {
	const auto *material = terrain ? terrain->materials.getptr(p_index) : nullptr;
	return material ? *material : get_material();
}

void Box2DShapeInstance::set_segment_material(int p_index, const b2SurfaceMaterial *p_material) {
	if (!terrain) { terrain = std::make_unique<Terrain>(); }
	if (p_material) {
		terrain->materials.insert(p_index, *p_material);
	} else {
		terrain->materials.erase(p_index);
	}
	if (!object->in_space() || B2_IS_NULL(terrain->chain)) { return; }
	const auto material = get_segment_material(p_index);
	b2Chain_SetSurfaceMaterial(terrain->chain, &material, p_index);
	b2Body_WakeTouching(object->get_body_id());
}

void Box2DShapeInstance::set_material(const b2SurfaceMaterial &p_material, bool p_override) {
	material_overridden = p_override;
	material_override = p_material;
	if (!object->get_space() || disabled || shape_ids.is_empty()) { return; }

	const b2SurfaceMaterial material = get_material();
	if (terrain) {
		b2Chain_SetAllSurfaceMaterials(terrain->chain, &material);
		for (const auto &entry : terrain->materials) {
			b2Chain_SetSurfaceMaterial(terrain->chain, &entry.value, entry.key);
		}
	} else {
		for (const b2ShapeId id : shape_ids) { b2Shape_SetSurfaceMaterial(id, &material); }
	}

	// An existing sleeping contact must respond when its support starts moving.
	const b2BodyId body = object->get_body_id();
	if (b2Body_GetType(body) == b2_dynamicBody) { b2Body_SetAwake(body, true); }
	b2Body_WakeTouching(body);
}

Box2DShapeInstance::EventFlags Box2DShapeInstance::get_events() const {
	if (events.overridden) { return events; }
	const auto def = object->get_shape_def();
	return { def.enableContactEvents, def.enableHitEvents, def.enableSensorEvents, false };
}

void Box2DShapeInstance::set_events(EventFlags p_events) {
	events = p_events;
	if (!object->in_space() || disabled) { return; }
	const auto effective = get_events();
	for (b2ShapeId id : shape_ids) {
		b2Shape_EnableContactEvents(id, effective.contacts);
		b2Shape_EnableHitEvents(id, effective.hits);
		b2Shape_EnableSensorEvents(id, effective.sensors);
	}
}

b2ShapeDef Box2DShapeInstance::get_shape_def() {
	b2ShapeDef shape_def = object->get_shape_def();
	shape_def.filter = get_collision_filter();
	if (events.overridden) {
		shape_def.enableContactEvents = events.contacts;
		shape_def.enableHitEvents = events.hits;
		shape_def.enableSensorEvents = events.sensors;
	}
	shape_def.density = density;
	shape_def.material = get_material();
	shape_def.userData = this;
	shape_def.customSolverBias = (float)shape->get_custom_solver_bias();
	return shape_def;
}

bool Box2DShapeInstance::should_filter_one_way_collision(const Vector2 &p_motion, const Vector2 &p_normal, float p_depth) const {
	ERR_FAIL_COND_V(!shape, false);
	ERR_FAIL_COND_V(!object, false);

	if (!has_one_way_collision()) {
		return false;
	}

	const Transform2D world_transform = object->get_transform() * transform;
	Vector2 one_way_normal = -world_transform.basis_xform(one_way_collision_direction).normalized();
	float max_allowed_depth = p_motion.length() * Math::max(p_motion.normalized().dot(one_way_normal), real_t(0.0f)) + get_one_way_collision_margin();
	if (p_normal.dot(one_way_normal) <= 0.0f || p_depth > max_allowed_depth) {
		return true;
	}

	return false;
}
