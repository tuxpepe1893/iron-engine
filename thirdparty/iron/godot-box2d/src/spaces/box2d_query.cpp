
#include "box2d_query.h"

#include "../bodies/box2d_collision_object_2d.h"
#include "../shapes/box2d_convex_polygon_shape_2d.h"

#include <cfloat>
#include <climits>

bool QueryFilter::is_excluded(const Box2DCollisionObject2D *p_object) const {
	return p_object->is_body() ? !collide_bodies : !collide_areas;
}

bool BodyQueryFilter::is_excluded(const Box2DCollisionObject2D *p_object) const {
	return !p_object->is_body() || B2_ID_EQUALS(p_object->get_body_id(), body_id);
}

bool SpaceStateQueryFilter::is_excluded(const Box2DCollisionObject2D *p_object) const {
	return QueryFilter::is_excluded(p_object) || space_state->is_body_excluded_from_query(p_object->get_rid());
}

bool ArrayQueryFilter::is_excluded(const Box2DCollisionObject2D *p_object) const {
	return QueryFilter::is_excluded(p_object) || exclude.has(p_object->get_rid());
}

int box2d_cast_shape(const Box2DShapePrimitive &p_shape, const CastQuery &p_query, LocalVector<CastHit> &p_results) {
	CastQuery query = p_query;
	HashSet<Box2DShapeInstance *> initial_overlaps;
	if (query.ignore_intial_overlaps && !query.initial_overlaps) {
		OverlapQuery initial_query(query.filter);
		initial_query.world = query.world;
		initial_query.margin = query.margin;
		initial_query.max_results = INT_MAX;
		LocalVector<ShapeOverlap> overlaps;
		box2d_overlap_shape(p_shape, initial_query, overlaps);
		for (const ShapeOverlap &overlap : overlaps) {
			initial_overlaps.insert(overlap.shape);
		}
		query.initial_overlaps = &initial_overlaps;
	}
	CastQueryCollector collector(query, p_results);
	b2ShapeProxy proxy = p_shape.inflated(p_query.margin).get_proxy();
	b2World_CastShape(p_query.world, b2Pos_zero, &proxy, to_box2d(p_query.translation), p_query.filter.box2d_filter, cast_callback, &collector);
	return collector.count;
}

static bool contact_overlap_callback(b2ShapeId shapeId, void *context);

static int overlap_contacts(const OverlapQuery &p_query, OverlapQueryCollector &collector) {
	const box2d_shape_pair::ProxyView proxy = collector.source;
	const bool plane = collector.shape.type == b2_halfSpaceShape;
	if (p_query.max_results <= 0 || (!plane && proxy.count == 0)) {
		return 0;
	}
	const b2Vec2 motion = to_box2d(p_query.motion);
	// This is only a candidate query, never a finite collision representation.
	b2AABB bounds = plane ? b2AABB{ { -FLT_MAX / 8, -FLT_MAX / 8 }, { FLT_MAX / 8, FLT_MAX / 8 } } : b2AABB{ proxy.points[0], proxy.points[0] };
	for (int i = 0; i < proxy.count; ++i) {
		bounds.lowerBound = b2Min(bounds.lowerBound, b2Min(proxy.points[i], b2Add(proxy.points[i], motion)));
		bounds.upperBound = b2Max(bounds.upperBound, b2Max(proxy.points[i], b2Add(proxy.points[i], motion)));
	}
	bounds.lowerBound = b2Sub(bounds.lowerBound, b2Vec2{ proxy.radius, proxy.radius });
	bounds.upperBound = b2Add(bounds.upperBound, b2Vec2{ proxy.radius, proxy.radius });
	b2World_OverlapAABB(p_query.world, b2Pos_zero, bounds, p_query.filter.box2d_filter, contact_overlap_callback, &collector);
	return collector.count;
}

int box2d_overlap_shape(const Box2DShapePrimitive &p_shape, const OverlapQuery &p_query, LocalVector<ShapeOverlap> &p_results) {
	OverlapQueryCollector collector(p_query, p_results, p_shape.type == b2_halfSpaceShape ? p_shape : p_shape.inflated(p_query.margin));
	return overlap_contacts(p_query, collector);
}

int box2d_overlap_hull(const LocalVector<b2Vec2> &p_hull, const OverlapQuery &p_query, LocalVector<ShapeOverlap> &p_results) {
	OverlapQueryCollector collector(p_query.max_results, p_query.filter, p_results);
	collector.motion = p_query.motion;
	collector.source = { p_hull.ptr(), int(p_hull.size()), to_box2d(p_query.margin) };
	return overlap_contacts(p_query, collector);
}

/// context = OverlapQueryCollector
static bool contact_overlap_callback(b2ShapeId shapeId, void *context) {
	OverlapQueryCollector *collector = static_cast<OverlapQueryCollector *>(context);
	b2BodyId body_id = b2Shape_GetBody(shapeId);
	Box2DCollisionObject2D *object = static_cast<Box2DCollisionObject2D *>(b2Body_GetUserData(body_id));
	Box2DShapeInstance *shape = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(shapeId));

	if (!collector->filter.is_excluded(object)) {
		const bool source_plane = collector->shape.type == b2_halfSpaceShape;
		const bool target_plane = b2Shape_GetType(shapeId) == b2_halfSpaceShape;
		if (source_plane && target_plane) {
			return true;
		}
		const b2Transform transform = b2Body_GetTransform(body_id);
		LocalVector<b2Vec2> hull;
		b2ShapeProxy target = {};
		box2d_shape_pair::ProxyView target_view;
		if (shape->get_shape()->get_type() == PhysicsServer2D::SHAPE_CONVEX_POLYGON) {
			for (Box2DShapeInstance *tested : collector->tested_convex) {
				if (tested == shape) {
					return true;
				}
			}
			collector->tested_convex.push_back(shape);
			if (!Box2DConvexPolygonShape2D::make_hull(shape->get_global_transform(), shape->get_shape()->get_data(), hull)) {
				return true;
			}
			for (b2Vec2 &point : hull) {
				point = b2TransformPoint(transform, point);
			}
			target_view = { hull.ptr(), int(hull.size()) };
		} else if (!target_plane) {
			target = Box2DShapePrimitive(shapeId).get_proxy();
			target = b2MakeOffsetProxy(target.points, target.count, target.radius, transform.p, transform.q);
			target_view = target;
		}
		box2d_shape_pair::Contacts contacts;
		bool hit;
		if (source_plane) {
			hit = box2d_shape_pair::half_space_contacts(collector->shape.half_space, target_view, b2Vec2_zero, contacts);
		} else if (target_plane) {
			b2Plane plane = b2Shape_GetHalfSpace(shapeId);
			plane.normal = b2RotateVector(transform.q, plane.normal);
			plane.offset += b2Dot(plane.normal, transform.p);
			hit = box2d_shape_pair::half_space_contacts(plane, collector->source, to_box2d(collector->motion), contacts);
			box2d_shape_pair::reverse_contacts(contacts);
		} else {
			hit = box2d_shape_pair::collide(collector->source, to_box2d(collector->motion), target_view, b2Vec2_zero, contacts);
		}
		if (!hit) {
			return true;
		}
		ShapeOverlap overlap{ object, shape, shapeId, collector->shape };
		for (int i = 0; i < contacts.count; ++i) {
			const Vector2 a = to_godot(contacts.points[2 * i]);
			const Vector2 b = to_godot(contacts.points[2 * i + 1]);
			const Vector2 separation = b - a;
			overlap.contact.normal = separation.normalized();
			overlap.contact.points[i] = { b, separation.length() };
		}
		overlap.contact.point_count = contacts.count;
		collector->results.push_back(overlap);
		collector->count++;
	}

	return collector->count < collector->max_results;
}

// Native point/inside-ray overlap queries already performed narrow-phase tests.
bool overlap_callback(b2ShapeId shapeId, void *context) {
	auto *collector = static_cast<OverlapQueryCollector *>(context);
	auto *object = static_cast<Box2DCollisionObject2D *>(b2Body_GetUserData(b2Shape_GetBody(shapeId)));
	if (!collector->filter.is_excluded(object)) {
		auto *shape = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(shapeId));
		for (const ShapeOverlap &existing : collector->results) {
			if (existing.shape == shape) {
				return true;
			}
		}
		collector->results.push_back(ShapeOverlap{ object, shape, shapeId, collector->shape });
		++collector->count;
	}
	return collector->count < collector->max_results;
}

/// context = CastQueryCollector
float cast_callback(b2ShapeId shapeId, b2Vec2 point, b2Vec2 normal, float fraction, void *context) {
	CastQueryCollector *collector = static_cast<CastQueryCollector *>(context);

	b2BodyId body_id = b2Shape_GetBody(shapeId);
	Box2DCollisionObject2D *object = static_cast<Box2DCollisionObject2D *>(b2Body_GetUserData(body_id));
	Box2DShapeInstance *shape = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(shapeId));

	if (collector->filter.is_excluded(object)) {
		return -1;
	}

	if (collector->ignore_initial_overlaps && (fraction <= 0.0f || (collector->initial_overlaps && collector->initial_overlaps->has(shape)))) {
		return -1;
	}

	collector->results.push_back(CastHit{ object, shape, shapeId, to_godot(point), to_godot_normalized(normal), fraction });
	collector->count++;

	if (collector->find_nearest) {
		return fraction;
	} else if (collector->results.size() >= collector->max_results) {
		return 0;
	}

	return 1;
}

int find_nearest_cast_hit(LocalVector<CastHit> &p_results) {
	ERR_FAIL_COND_V(p_results.size() == 0, -1);
	int nearest_index = 0;
	for (int i = 0; i < p_results.size(); i++) {
		if (p_results[i].fraction < p_results[nearest_index].fraction) {
			nearest_index = i;
		}
	}
	return nearest_index;
}

void box2d_cast_ray(b2WorldId p_world, b2Vec2 p_origin, b2Vec2 p_translation, b2QueryFilter p_filter, b2CastResultCallbackFcn *p_callback, void *p_context) {
	struct HullRayContext {
		b2RayCastInput input;
		b2CastResultCallbackFcn *callback;
		void *context;
		LocalVector<Box2DShapeInstance *> tested;
	} context{ { p_origin, p_translation, 1.0f }, p_callback, p_context, {} };
	b2World_CastRay(p_world, p_origin, p_translation, p_filter, [](b2ShapeId shape_id, b2Vec2 point, b2Vec2 normal, float fraction, void *opaque) -> float {
		auto &ctx = *static_cast<HullRayContext *>(opaque);
		auto *shape = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(shape_id));
		if (shape->get_shape()->get_type() == PhysicsServer2D::SHAPE_CONVEX_POLYGON) {
			for (Box2DShapeInstance *tested : ctx.tested) {
				if (tested == shape) {
					return -1.0f;
				}
			}
			ctx.tested.push_back(shape);
			LocalVector<b2Vec2> hull;
			if (!Box2DConvexPolygonShape2D::make_hull(shape->get_global_transform(), shape->get_shape()->get_data(), hull)) {
				return -1.0f;
			}
			const b2Transform transform = b2Body_GetTransform(b2Shape_GetBody(shape_id));
			b2RayCastInput input = ctx.input;
			input.origin = b2InvTransformPoint(transform, input.origin);
			input.translation = b2InvRotateVector(transform.q, input.translation);
			const b2CastOutput hit = box2d_shape_pair::ray_cast_hull(input, hull.ptr(), hull.size());
			if (!hit.hit) {
				return -1.0f;
			}
			point = b2TransformPoint(transform, hit.point);
			normal = b2RotateVector(transform.q, hit.normal);
			fraction = hit.fraction;
		}
		return ctx.callback(shape_id, point, normal, fraction, ctx.context);
	}, &context);
}
