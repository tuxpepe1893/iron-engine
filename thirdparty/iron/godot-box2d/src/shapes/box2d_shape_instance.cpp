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
	convex_hull = std::move(p_other.convex_hull);
	transform = p_other.transform;
	disabled = p_other.disabled;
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

b2ShapeDef Box2DShapeInstance::get_shape_def() {
	b2ShapeDef shape_def = object->get_shape_def();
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
