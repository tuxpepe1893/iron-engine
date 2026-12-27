#include "box2d_collision_object_2d.h"

#include "../box2d_physics_server_2d.h"
#include "../shapes/box2d_separation_ray_shape_2d.h"
#include "../spaces/box2d_space_2d.h"
#include "box2d_body_2d.h"

#include <climits>
#include <godot_cpp/classes/character_body2d.hpp>
#include <godot_cpp/classes/engine.hpp>
#include <godot_cpp/variant/utility_functions.hpp>

Box2DCollisionObject2D::Box2DCollisionObject2D(Type p_type) :
		type(p_type) {
	shape_def.enableSensorEvents = true;
}

void Box2DCollisionObject2D::free() {
	_is_freed = true;
	set_space(nullptr);
}

void Box2DCollisionObject2D::set_space(Box2DSpace2D *p_space) {
	if (space == p_space) {
		return;
	}

	if (b2Body_IsValid(body_id)) {
		b2DestroyBody(body_id);
		// Box2D destroyed all fixtures and parent chains with the body.
		for (auto &shape : shapes) { shape.clear_shape_ids(); }
	}
	body_id = b2_nullBodyId;

	if (space) {
		on_remove_from_space();
	}

	space = p_space;
	if (!space) {
		return;
	}

	ERR_FAIL_COND(space->is_locked());

	// Create body
	body_def.position = to_box2d(current_transform.get_origin());
	body_def.rotation = b2MakeRot(current_transform.get_rotation());

	body_def.userData = this;

	body_id = b2CreateBody(space->get_world_id(), &body_def);

	rebuild_all_shapes();

	on_added_to_space();
}

void Box2DCollisionObject2D::set_mode(PhysicsServer2D::BodyMode p_mode) {
	if (mode == p_mode) {
		return;
	}

	PhysicsServer2D::BodyMode previous_mode = mode;
	mode = p_mode;

	switch (p_mode) {
		case PhysicsServer2D::BODY_MODE_STATIC:
			body_def.type = b2_staticBody;
			if (!in_space()) {
				return;
			}
			b2Body_SetType(body_id, b2BodyType::b2_staticBody);
			break;
		case PhysicsServer2D::BODY_MODE_KINEMATIC:
			body_def.type = b2_kinematicBody;
			if (!in_space()) {
				return;
			}
			b2Body_SetType(body_id, b2BodyType::b2_kinematicBody);
			break;
		case PhysicsServer2D::BODY_MODE_RIGID: {
			body_def.type = b2_dynamicBody;
			body_def.fixedRotation = false;
			if (!in_space()) {
				return;
			}
			b2Body_SetType(body_id, b2BodyType::b2_dynamicBody);
			b2Body_SetFixedRotation(body_id, false);
			break;
		}
		case PhysicsServer2D::BODY_MODE_RIGID_LINEAR: {
			body_def.type = b2_dynamicBody;
			body_def.fixedRotation = true;
			if (!in_space()) {
				return;
			}
			b2Body_SetType(body_id, b2BodyType::b2_dynamicBody);
			b2Body_SetFixedRotation(body_id, true);
			break;
		}
		default:
			return;
	}

	shapes_changed();
}

void Box2DCollisionObject2D::set_collision_filter(const b2Filter &p_filter) {
	shape_def.filter = p_filter;
	if (!in_space()) { return; }
	for (Box2DShapeInstance &shape : shapes) {
		if (!shape.has_filter_override()) {
			for (b2ShapeId id : shape.get_shape_ids()) { b2Shape_SetFilter(id, shape_def.filter); }
		}
	}
}

void Box2DCollisionObject2D::set_collision_layer(uint64_t p_layer) {
	b2Filter filter = shape_def.filter;
	filter.categoryBits = p_layer;
	set_collision_filter(filter);
}

void Box2DCollisionObject2D::set_collision_mask(uint64_t p_mask) {
	b2Filter filter = shape_def.filter;
	filter.maskBits = p_mask;
	set_collision_filter(filter);
}

void Box2DCollisionObject2D::set_transform(const Transform2D &p_transform, bool p_move_kinematic) {
	if (!in_space()) {
		current_transform = p_transform;
		return;
	}

	if (p_transform == current_transform) {
		return;
	}

	Vector2 position = p_transform.get_origin();
	float rotation = p_transform.get_rotation();
	float last_step = space->get_last_step();

	if (body_def.isEnabled && mode == PhysicsServer2D::BODY_MODE_KINEMATIC && (p_move_kinematic || is_animatable_body)) {
		if (last_step <= 0.0) {
			current_transform = p_transform;
			return;
		}

		Vector2 current_position = current_transform.get_origin();
		Vector2 linear = (position - current_position) / last_step;

		b2Rot target_rotation = b2MakeRot(rotation);
		b2Rot current_rotation = b2MakeRot(current_transform.get_rotation());
		float angular = b2RelativeAngle(current_rotation, target_rotation) / last_step;

		b2Body_SetLinearVelocity(body_id, to_box2d(linear));
		b2Body_SetAngularVelocity(body_id, (float)angular);
	} else {
		b2Body_SetTransform(body_id, to_box2d(position), b2MakeRot(rotation));
	}

	bool scale_changed = !current_transform.get_scale().is_equal_approx(p_transform.get_scale());
	bool skew_changed = !Math::is_equal_approx(current_transform.get_skew(), p_transform.get_skew());

	current_transform = p_transform;

	if (!b2Body_IsAwake(body_id)) {
		b2Body_SetAwake(body_id, true);
	}

	if (scale_changed || skew_changed) {
		rebuild_all_shapes();
	}
}

RID Box2DCollisionObject2D::get_shape_rid(int p_index) const {
	ERR_FAIL_INDEX_V(p_index, shapes.size(), RID());
	const Box2DShapeInstance &shape = shapes[p_index];
	Box2DShape2D *inst = shape.get_shape();
	ERR_FAIL_COND_V(!inst, RID());
	return inst->get_rid();
}

void Box2DCollisionObject2D::set_shape_disabled(int p_index, bool p_disabled) {
	ERR_FAIL_INDEX(p_index, shapes.size());
	Box2DShapeInstance &shape = shapes[p_index];
	if (shape.get_disabled() == p_disabled) {
		return;
	}
	shape.set_disabled(p_disabled);
	build_shape(shape, true);
}

void Box2DCollisionObject2D::build_shape(Box2DShapeInstance &p_shape, bool p_shapes_changed) {
	if (!in_space()) {
		return;
	}

	ERR_FAIL_COND(space->is_locked());

	p_shape.build();

	if (p_shapes_changed) {
		shapes_changed();
	}
}

void Box2DCollisionObject2D::rebuild_all_shapes() {
	for (Box2DShapeInstance &shape : shapes) {
		build_shape(shape, false);
	}

	shapes_changed();
}

void Box2DCollisionObject2D::add_shape(Box2DShape2D *p_shape, const Transform2D &p_transform, bool p_disabled) {
	ERR_FAIL_COND(next_shape_generation == 0); // Refuse exhaustion instead of reusing an identity.
	shapes.push_back(Box2DShapeInstance(this, p_shape, p_transform, p_disabled));
	shapes[shapes.size() - 1].set_generation(next_shape_generation++);

	build_shape(shapes[shapes.size() - 1], true);

	reindex_all_shapes();
}

void Box2DCollisionObject2D::set_shape(int p_index, Box2DShape2D *p_shape) {
	ERR_FAIL_INDEX(p_index, shapes.size());
	Box2DShapeInstance &shape = shapes[p_index];
	shape.set_shape(p_shape);
	build_shape(shape, true);
}

void Box2DCollisionObject2D::shape_updated(Box2DShape2D *p_shape) {
	ERR_FAIL_NULL(p_shape);

	for (Box2DShapeInstance &shape : shapes) {
		if (shape.get_shape() == p_shape) {
			build_shape(shape);
		}
	}

	shapes_changed();
}

void Box2DCollisionObject2D::remove_shape(int p_index) {
	ERR_FAIL_INDEX(p_index, shapes.size());

	shapes.remove_at(p_index);

	reindex_all_shapes();

	shapes_changed();
}

void Box2DCollisionObject2D::remove_shape(Box2DShape2D *p_shape) {
	ERR_FAIL_NULL(p_shape);

	for (int i = 0; i < shapes.size(); i++) {
		if (shapes[i].get_shape() == p_shape) {
			shapes.remove_at(i);
			i--;
		}
	}

	reindex_all_shapes();

	shapes_changed();
}

void Box2DCollisionObject2D::clear_shapes() {
	shapes.clear();
	shapes_changed();
}

void Box2DCollisionObject2D::reindex_all_shapes() {
	int index = 0;
	for (Box2DShapeInstance &shape : shapes) {
		shape.set_index(index);
		index++;
	}
}

void Box2DCollisionObject2D::set_shape_transform(int p_index, const Transform2D &p_transform) {
	ERR_FAIL_INDEX(p_index, shapes.size());
	Box2DShapeInstance &shape = shapes[p_index];
	if (shape.get_transform() == p_transform) {
		return;
	}
	shape.set_transform(p_transform);
	build_shape(shape, true);
}

Transform2D Box2DCollisionObject2D::get_shape_transform(int p_index) const {
	ERR_FAIL_INDEX_V(p_index, shapes.size(), Transform2D());
	// TODO: more const references and pointers
	const Box2DShapeInstance &shape = shapes[p_index];
	return shape.get_transform();
}

static bool character_should_report_object(const Box2DCollisionObject2D *self, const Box2DCollisionObject2D *other) {
	if (!self || !other || self == other || !self->is_body() || !other->is_body()) {
		return false;
	}
	if (self->as_body()->is_collision_exception(other->get_rid()) || other->as_body()->is_collision_exception(self->get_rid())) {
		return false;
	}
	const auto *server = Box2DPhysicsServer2D::get_singleton();
	return !server->body_test_motion_is_excluding_body(other->get_rid()) && !server->body_test_motion_is_excluding_object(other->get_instance_id());
}

static bool character_should_report(const Box2DCollisionObject2D *self, b2ShapeId p_other) {
	return character_should_report_object(self, static_cast<Box2DCollisionObject2D *>(b2Body_GetUserData(b2Shape_GetBody(p_other))));
}

struct CharacterRayContext {
	Box2DShapeInstance *source = nullptr;
	Vector2 direction;
	Vector2 tip;
	float base_length = 0.0f;
	float extension = 0.0f;
	bool slide_on_slope = false;
	bool hit = false;
	float unsafe_fraction = 1.0f;
	CharacterCollideResult contact;
};

static float character_ray_callback(b2ShapeId p_shape, b2Vec2 p_point, b2Vec2 p_normal, float p_fraction, void *p_context) {
	auto *ctx = static_cast<CharacterRayContext *>(p_context);
	if (b2Shape_GetType(p_shape) == b2_halfSpaceShape) {
		return -1.0f;
	}
	if (!character_should_report(ctx->source->get_collision_object(), p_shape)) {
		return -1.0f;
	}
	const Vector2 surface_normal = to_godot_normalized(p_normal);
	if (surface_normal.dot(-ctx->direction) < CMP_EPSILON) {
		return -1.0f;
	}
	const float distance = p_fraction * (ctx->base_length + ctx->extension);
	const float depth = Math::max(ctx->base_length - distance, 0.0f);
	const Vector2 normal = ctx->slide_on_slope ? surface_normal : -ctx->direction;
	auto *other = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(p_shape));
	ctx->hit = true;
	ctx->unsafe_fraction = ctx->extension > 0.0f ? Math::max((distance - ctx->base_length) / ctx->extension, 0.0f) : 0.0f;
	const Vector2 point = ctx->slide_on_slope && depth > 0.0f ? ctx->tip + normal * depth : to_godot(p_point);
	ctx->contact = { point, normal, depth, b2_nullShapeId, ctx->source, p_shape, other };
	return p_fraction;
}

static CharacterRayContext character_ray_query(Box2DShapeInstance &p_shape, const Transform2D &p_from, float p_margin,
		const Vector2 &p_motion, bool p_cast, b2WorldId p_world, b2QueryFilter p_filter) {
	CharacterRayContext context;
	const auto *ray = static_cast<Box2DSeparationRayShape2D *>(p_shape.get_shape());
	const Transform2D transform = p_from * p_shape.get_transform();
	const Vector2 span = transform.basis_xform(Vector2(0, ray->get_length() + p_margin));
	context.base_length = span.length();
	if (context.base_length <= CMP_EPSILON) {
		return context;
	}
	context.direction = span / context.base_length;
	context.extension = p_cast ? Math::max(context.direction.dot(p_motion), real_t(0)) : 0.0f;
	context.source = &p_shape;
	context.tip = transform.get_origin() + span;
	context.slide_on_slope = ray->get_slide_on_slope();
	if (!p_cast || context.extension > CMP_EPSILON) {
		box2d_cast_ray(p_world, to_box2d(transform.get_origin()), to_box2d(span + context.direction * context.extension),
				p_filter, character_ray_callback, &context);
	}
	class BoundaryFilter : public QueryFilter {
		const Box2DCollisionObject2D *self;

	public:
		BoundaryFilter(const Box2DCollisionObject2D *p_self, b2QueryFilter p_filter) : self(p_self) { box2d_filter = p_filter; }
		bool is_excluded(const Box2DCollisionObject2D *p_other) const override { return !character_should_report_object(self, p_other); }
	} filter(p_shape.get_collision_object(), p_filter);
	CastQuery query(filter);
	query.world = p_world;
	query.margin = p_margin;
	query.translation = p_cast ? p_motion : Vector2();
	LocalVector<CastHit> hits;
	box2d_query_ray_boundaries(query, transform, ray->get_length(), !p_cast, hits);
	for (const CastHit &hit : hits) {
		const float depth = hit.has_contact_pair ? hit.point.distance_to(hit.query_point) : 0;
		if (context.hit && (p_cast ? hit.fraction >= context.unsafe_fraction : depth <= context.contact.depth)) {
			continue;
		}
		context.hit = true;
		context.unsafe_fraction = hit.fraction;
		context.contact = { hit.point, hit.normal, depth, b2_nullShapeId, &p_shape, hit.shape_id, hit.shape };
	}
	return context;
}

int Box2DCollisionObject2D::character_collide(
		const Transform2D &p_from,
		float p_margin,
		LocalVector<CharacterCollideResult> &p_results, const Vector2 &p_motion) {
	ERR_FAIL_COND_V(!in_space(), 0);

	p_results.clear();

	b2QueryFilter filter = b2DefaultQueryFilter();
	filter.ignoreShapeMask = true;
	// Motion queries use the mover's mask, regardless of the target's mask.
	filter.categoryBits = UINT64_MAX;

	class CharacterQueryFilter : public QueryFilter {
		const Box2DCollisionObject2D *self;
	public:
		CharacterQueryFilter(const Box2DCollisionObject2D *p_self, b2QueryFilter p_filter) : self(p_self) { box2d_filter = p_filter; }
		bool is_excluded(const Box2DCollisionObject2D *p_other) const override { return !character_should_report_object(self, p_other); }
	} query_filter(this, filter);
	OverlapQuery query(query_filter);
	query.world = space->get_world_id();
	query.margin = p_margin;
	query.max_results = INT_MAX;

	// Recover against complete engine shapes. Native fan triangles must not
	// contribute separate corrections or expose their interior contact faces.
	for (Box2DShapeInstance &shape : shapes) {
		if (shape.get_disabled() || shape.is_separation_ray() || shape.get_shape_ids().is_empty()) {
			continue;
		}
		query_filter.box2d_filter.maskBits = shape.get_collision_filter().maskBits;
		LocalVector<ShapeOverlap> overlaps;
		shape.get_shape()->overlap(query, p_from * shape.get_transform(), overlaps);
		for (const ShapeOverlap &overlap : overlaps) {
			if (overlap.contact.point_count == 0) {
				continue;
			}
			const ShapeCollidePoint deepest = overlap.contact.get_deepest_point();
			p_results.push_back(CharacterCollideResult{ deepest.point, overlap.contact.normal, deepest.depth,
					shape.get_shape_ids()[0], &shape, overlap.shape_id, overlap.shape });
		}
	}

	// Separation rays have no native fixture, so visit their engine instances.
	for (Box2DShapeInstance &shape : shapes) {
		if (!shape.is_separation_ray() || shape.get_disabled()) {
			continue;
		}
		filter.maskBits = shape.get_collision_filter().maskBits;
		const auto ray = character_ray_query(shape, p_from, p_margin, p_motion, false, space->get_world_id(), filter);
		if (ray.hit) {
			p_results.push_back(ray.contact);
		}
	}
	return p_results.size();
}

static float character_cast_callback(b2ShapeId shapeId, b2Vec2 point, b2Vec2 normal, float fraction, void *context) {
	auto *ctx = static_cast<Box2DCollisionObject2D::CharacterCastContext *>(context);
	if (!character_should_report(static_cast<Box2DCollisionObject2D *>(b2Body_GetUserData(b2Shape_GetBody(ctx->shape_id))), shapeId)) {
		return -1.0f;
	}

	Box2DShapeInstance *this_shape = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(ctx->shape_id));
	Box2DShapeInstance *other_shape = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(shapeId));

	b2BodyId this_body_id = b2Shape_GetBody(ctx->shape_id);
	b2BodyId other_body_id = b2Shape_GetBody(shapeId);

	if (B2_ID_EQUALS(this_body_id, other_body_id)) {
		return -1.0f;
	}

	if (fraction >= ctx->result.unsafe_fraction) {
		return -1.0f;
	}

	Vector2 godot_normal = to_godot_normalized(normal);

	// ignore non-blocking hits
	if (ctx->motion.length_squared() > 0.0f && ctx->motion.normalized().dot(godot_normal) >= -CMP_EPSILON) {
		return -1.0f;
	}

	// ignore initial overlaps if they can be resolved by moving all the way
	if (fraction == 0.0f) {
		b2Transform xfa = ctx->transform;
		xfa.p += to_box2d(ctx->motion);

		ShapeCollideResult collision = box2d_collide_shapes(ctx->shape, xfa, shapeId, b2Body_GetTransform(other_body_id));
		if (collision.point_count == 0) {
			return -1.0f;
		}
	}

	if (other_shape->has_one_way_collision()) {
		b2Transform xfa = ctx->transform;
		xfa.p += fraction * to_box2d(ctx->motion);
		ShapeCollideResult collision = box2d_collide_shapes(ctx->shape, xfa, shapeId, b2Body_GetTransform(other_body_id));

		if (collision.point_count == 0) {
			return -1.0f;
		}
		if (other_shape->should_filter_one_way_collision(ctx->motion, collision.normal, collision.get_deepest_point().depth)) {
			return -1.0f;
		}
	}

	ctx->result.hit = true;
	ctx->result.point = to_godot(point);
	ctx->result.normal = godot_normal;
	ctx->result.unsafe_fraction = fraction;
	ctx->result.shape_id = ctx->shape_id;
	ctx->result.shape = this_shape;
	ctx->result.other_shape_id = shapeId;
	ctx->result.other_shape = other_shape;

	return fraction;
}

CharacterCastResult Box2DCollisionObject2D::character_cast(const Transform2D &p_from, float p_margin, Vector2 p_motion, bool p_collide_separation_ray) {
	ERR_FAIL_COND_V(!in_space(), {});

	b2QueryFilter filter = b2DefaultQueryFilter();
	filter.ignoreShapeMask = true;
	filter.categoryBits = UINT64_MAX;

	BodyShapeRange range(body_id);
	CharacterCastResult result;

	Vector2 motion = p_motion.normalized() * (p_motion.length() + p_margin);

	for (b2ShapeId shape_id : range) {
		Box2DShapePrimitive shape(shape_id);
		// Boundary motion is ignored by the reference shape-query solver.
		if (shape.type == b2_halfSpaceShape) {
			continue;
		}
		//shape = shape.inflated(p_margin);

		b2Transform xf = to_box2d(p_from);
		b2ShapeProxy proxy = shape.get_proxy();
		proxy = b2MakeOffsetProxy(proxy.points, proxy.count, proxy.radius, xf.p, xf.q);

		filter.maskBits = b2Shape_GetFilter(shape_id).maskBits;
		CharacterCastContext context{ shape_id, xf, shape, result, motion, p_margin };
		b2World_CastShape(space->get_world_id(), b2Pos_zero, &proxy, to_box2d(motion), filter, character_cast_callback, &context);
	}

	for (Box2DShapeInstance &shape : shapes) {
		if (!shape.is_separation_ray() || shape.get_disabled()) {
			continue;
		}
		const auto *ray_shape = static_cast<Box2DSeparationRayShape2D *>(shape.get_shape());
		if (!p_collide_separation_ray && !ray_shape->get_slide_on_slope()) {
			continue;
		}
		filter.maskBits = shape.get_collision_filter().maskBits;
		const auto ray = character_ray_query(shape, p_from, p_margin, p_motion, true, space->get_world_id(), filter);
		if (ray.hit && ray.unsafe_fraction < result.unsafe_fraction) {
			result.hit = true;
			result.point = ray.contact.point;
			result.normal = ray.contact.normal;
			result.unsafe_fraction = ray.unsafe_fraction;
			result.shape_id = b2_nullShapeId;
			result.shape = &shape;
			result.other_shape_id = ray.contact.other_shape_id;
			result.other_shape = ray.contact.other_shape;
		}
	}

	return result;
}
