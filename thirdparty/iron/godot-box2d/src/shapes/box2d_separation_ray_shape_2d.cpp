#include "box2d_separation_ray_shape_2d.h"
#include "../bodies/box2d_collision_object_2d.h"

void Box2DSeparationRayShape2D::add_to_body(Box2DShapeInstance *p_instance) const {
	// This shape only exists in character movement queries
}

bool Box2DSeparationRayShape2D::make_separation_ray(const Transform2D &p_transform, const Variant &p_data, b2Segment &p_segment) {
	Variant::Type type = p_data.get_type();
	ERR_FAIL_COND_V(type != Variant::DICTIONARY, false);

	Dictionary dict = p_data;

	Rect2 rect;
	rect.position = Vector2();
	rect.size = Vector2(0, 1) * static_cast<float>(dict["length"]);

	p_segment.point1 = to_box2d(p_transform.xform(rect.position));
	p_segment.point2 = to_box2d(p_transform.xform(rect.size));

	return true;
}
namespace {
struct RayQueryContext {
	const CastQuery &query;
	LocalVector<CastHit> &results;
	int first_result;
	Vector2 tip;
	Vector2 direction;
	float base_length;
	float extension;
	bool slide_on_slope;
};

float separation_query_callback(b2ShapeId p_shape, b2Vec2 p_point, b2Vec2 p_normal, float p_fraction, void *p_context) {
	auto *ctx = static_cast<RayQueryContext *>(p_context);
	// Boundaries use support-point queries, including rays wholly inside them.
	if (b2Shape_GetType(p_shape) == b2_halfSpaceShape) {
		return -1.0f;
	}
	auto *object = static_cast<Box2DCollisionObject2D *>(b2Body_GetUserData(b2Shape_GetBody(p_shape)));
	if (!object || ctx->query.filter.is_excluded(object)) {
		return -1.0f;
	}
	const Vector2 normal = to_godot_normalized(p_normal);
	if (normal.dot(-ctx->direction) < CMP_EPSILON) {
		return -1.0f;
	}
	const float distance = p_fraction * (ctx->base_length + ctx->extension);
	if (ctx->query.ignore_intial_overlaps && distance <= ctx->base_length) {
		return -1.0f;
	}
	CastHit hit;
	hit.object = object;
	hit.shape = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(p_shape));
	hit.shape_id = p_shape;
	hit.normal = ctx->slide_on_slope ? normal : -ctx->direction;
	hit.query_point = ctx->tip;
	hit.point = ctx->slide_on_slope ? ctx->tip + hit.normal * (ctx->base_length + ctx->extension - distance) : to_godot(p_point);
	hit.has_contact_pair = true;
	hit.fraction = ctx->extension > 0.0f ? Math::max((distance - ctx->base_length) / ctx->extension, 0.0f) : 0.0f;
	if (ctx->query.find_nearest && ctx->results.size() > ctx->first_result) {
		ctx->results[ctx->first_result] = hit;
	} else {
		ctx->results.push_back(hit);
	}
	if (ctx->query.find_nearest) {
		return p_fraction;
	}
	return int(ctx->results.size()) - ctx->first_result >= ctx->query.max_results ? 0.0f : 1.0f;
}
} // namespace

// Query only the global boundaries here; finite targets keep the ray solver.
void box2d_query_ray_boundaries(const CastQuery &p_query, const Transform2D &p_transform, float p_length, bool p_overlap, LocalVector<CastHit> &p_results) {
	if (Math::is_zero_approx(p_transform.determinant())) {
		return;
	}
	struct Context {
		const CastQuery &query;
		const Transform2D &transform;
		float length;
		bool overlap;
		LocalVector<CastHit> &results;
	} context{ p_query, p_transform, p_length, p_overlap, p_results };
	const b2Vec2 base = to_box2d(p_transform.get_origin());
	const b2Vec2 tip = to_box2d(p_transform.xform(Vector2(0, p_length + p_query.margin)));
	const b2Vec2 motion = to_box2d(p_query.translation);
	b2AABB bounds{ b2Min(base, tip), b2Max(base, tip) };
	bounds.lowerBound = b2Min(bounds.lowerBound, b2Add(bounds.lowerBound, motion));
	bounds.upperBound = b2Max(bounds.upperBound, b2Add(bounds.upperBound, motion));
	const auto callback = [](b2ShapeId id, void *opaque) -> bool {
		if (b2Shape_GetType(id) != b2_halfSpaceShape) {
			return true;
		}
		auto &ctx = *static_cast<Context *>(opaque);
		const b2BodyId body = b2Shape_GetBody(id);
		auto *object = static_cast<Box2DCollisionObject2D *>(b2Body_GetUserData(body));
		if (!object || ctx.query.filter.is_excluded(object)) {
			return true;
		}
		auto *shape = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(id));
		if (ctx.query.initial_overlaps && ctx.query.initial_overlaps->has(shape)) {
			return true;
		}
		b2Plane plane = b2Shape_GetHalfSpace(id);
		const b2Transform transform = b2Body_GetTransform(body);
		plane.normal = b2RotateVector(transform.q, plane.normal);
		plane.offset += b2Dot(plane.normal, transform.p);
		const Vector2 direction = ctx.transform.affine_inverse().basis_xform(Vector2(-plane.normal.x, -plane.normal.y));
		const float support = direction.y > 0 ? ctx.length + ctx.query.margin : 0;
		const b2Vec2 point = to_box2d(ctx.transform.xform(Vector2(0, support)));
		CastHit hit;
		hit.object = object;
		hit.shape = shape;
		hit.shape_id = id;
		hit.normal = to_godot_normalized(plane.normal);
		if (ctx.overlap) {
			box2d_shape_pair::Contacts contacts;
			if (!box2d_shape_pair::half_space_contacts(plane, { &point, 1 }, to_box2d(ctx.query.translation), contacts)) {
				return true;
			}
			hit.point = to_godot(contacts.points[0]);
			hit.query_point = to_godot(contacts.points[1]);
			hit.has_contact_pair = true;
			hit.fraction = 0;
		} else {
			const b2CastOutput cast = b2HalfSpace_Cast(plane, { &point, 1, 0 }, to_box2d(ctx.query.translation), 1);
			if (!cast.hit) {
				return true;
			}
			hit.point = to_godot(cast.point);
			hit.fraction = cast.fraction;
		}
		ctx.results.push_back(hit);
		return true;
	};
	b2World_OverlapAABB(p_query.world, b2Pos_zero, bounds, p_query.filter.box2d_filter, callback, &context);
}

namespace {
void append_hits(const CastQuery &p_query, const LocalVector<CastHit> &p_hits, LocalVector<CastHit> &p_results) {
	if (p_hits.is_empty()) {
		return;
	}
	if (p_query.find_nearest) {
		int nearest = 0;
		for (int i = 1; i < p_hits.size(); ++i) {
			if (p_hits[i].fraction < p_hits[nearest].fraction) {
				nearest = i;
			}
		}
		p_results.push_back(p_hits[nearest]);
	} else {
		for (int i = 0; i < p_hits.size() && i < p_query.max_results; ++i) {
			p_results.push_back(p_hits[i]);
		}
	}
}
} // namespace

int Box2DSeparationRayShape2D::cast(const CastQuery &p_query, const Transform2D &p_transform, LocalVector<CastHit> &p_results) const {
	if (p_query.max_results <= 0) {
		return 0;
	}
	const Vector2 span = p_transform.basis_xform(Vector2(0, get_length() + p_query.margin));
	const float length = span.length();
	if (length <= CMP_EPSILON) {
		return 0;
	}
	const Vector2 direction = span / length;
	const float extension = Math::max(direction.dot(p_query.translation), real_t(0));
	const Vector2 translation = span + direction * extension;
	const int first_result = p_results.size();
	LocalVector<CastHit> hits;
	RayQueryContext context{ p_query, hits, 0, p_transform.get_origin() + translation, direction, length, extension, get_slide_on_slope() };
	box2d_cast_ray(p_query.world, to_box2d(p_transform.get_origin()), to_box2d(translation), p_query.filter.box2d_filter, separation_query_callback, &context);
	box2d_query_ray_boundaries(p_query, p_transform, get_length(), false, hits);
	append_hits(p_query, hits, p_results);
	return p_results.size() - first_result;
}

int Box2DSeparationRayShape2D::overlap(const OverlapQuery &p_query, const Transform2D &p_transform, LocalVector<ShapeOverlap> &p_results) const {
	CastQuery query(p_query.filter);
	query.world = p_query.world;
	query.translation = p_query.motion;
	query.max_results = p_query.max_results;
	query.find_nearest = p_query.max_results == 1;
	query.margin = p_query.margin;
	LocalVector<CastHit> hits;
	// Cast only against finite shapes here; plane overlap evaluates the support
	// at the motion endpoint and also accepts initial containment.
	const Vector2 span = p_transform.basis_xform(Vector2(0, get_length() + p_query.margin));
	const float length = span.length();
	if (length > CMP_EPSILON) {
		const Vector2 direction = span / length;
		const float extension = Math::max(direction.dot(p_query.motion), real_t(0));
		const Vector2 translation = span + direction * extension;
		RayQueryContext context{ query, hits, 0, p_transform.get_origin() + translation, direction, length, extension, get_slide_on_slope() };
		box2d_cast_ray(query.world, to_box2d(p_transform.get_origin()), to_box2d(translation), query.filter.box2d_filter, separation_query_callback, &context);
	}
	box2d_query_ray_boundaries(query, p_transform, get_length(), true, hits);
	int count = 0;
	for (const CastHit &hit : hits) {
		if (count >= p_query.max_results) {
			break;
		}
		const float depth = hit.query_point.distance_to(hit.point);
		if (depth <= CMP_EPSILON) {
			continue;
		}
		ShapeOverlap overlap;
		overlap.object = hit.object;
		overlap.shape = hit.shape;
		overlap.shape_id = hit.shape_id;
		overlap.contact.point_count = 1;
		overlap.contact.normal = hit.normal;
		overlap.contact.points[0] = { hit.point, depth };
		p_results.push_back(overlap);
		++count;
	}
	return count;
}
