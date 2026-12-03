#include "box2d_convex_polygon_shape_2d.h"
#include "../bodies/box2d_collision_object_2d.h"
#include <godot_cpp/classes/geometry2d.hpp>
#include <cfloat>
#include <climits>

void Box2DConvexPolygonShape2D::add_to_body(Box2DShapeInstance *p_instance) const {
	LocalVector<b2Polygon> polygons;
	if (!make_polygons(p_instance->get_global_transform(), data, polygons)) {
		return;
	}
	if (polygons.size() > 1) {
		LocalVector<b2Vec2> hull;
		if (!make_hull(p_instance->get_global_transform(), data, hull)) {
			return;
		}
		p_instance->set_convex_hull(std::move(hull));
	}
	b2ShapeDef definition = p_instance->get_shape_def();
	if (polygons.size() > 1) {
		definition.enablePreSolveEvents = true;
	}
	for (const b2Polygon &polygon : polygons) {
		p_instance->add_shape_id(b2CreatePolygonShape(p_instance->get_collision_object()->get_body_id(), &definition, &polygon));
	}
}

int Box2DConvexPolygonShape2D::cast(const CastQuery &p_query, const Transform2D &p_transform, LocalVector<CastHit> &p_results) const {
	LocalVector<b2Polygon> polygons;
	if (p_query.max_results <= 0 || !make_polygons(p_transform, data, polygons)) {
		return 0;
	}
	// Ignore an initially overlapping engine shape across every native fan piece.
	// Other shapes on the same body remain eligible for later hits.
	CastQuery query = p_query;
	HashSet<Box2DShapeInstance *> initial_overlaps;
	if (query.ignore_intial_overlaps && !query.initial_overlaps) {
		OverlapQuery initial_query(query.filter);
		initial_query.world = query.world;
		initial_query.margin = query.margin;
		initial_query.max_results = INT_MAX;
		LocalVector<ShapeOverlap> overlaps;
		overlap(initial_query, p_transform, overlaps);
		for (const ShapeOverlap &overlap : overlaps) {
			initial_overlaps.insert(overlap.shape);
		}
		query.initial_overlaps = &initial_overlaps;
	}
	LocalVector<CastHit> hits;
	for (const b2Polygon &polygon : polygons) {
		LocalVector<CastHit> piece_hits;
		box2d_cast_shape(polygon, query, piece_hits);
		for (const CastHit &hit : piece_hits) {
			int duplicate = -1;
			for (int i = 0; i < hits.size(); ++i) {
				if (hits[i].shape == hit.shape) {
					duplicate = i;
					break;
				}
			}
			if (duplicate < 0) {
				hits.push_back(hit);
			} else if (hit.fraction < hits[duplicate].fraction) {
				hits[duplicate] = hit;
			}
		}
	}
	if (hits.is_empty()) {
		return 0;
	}
	if (p_query.find_nearest) {
		p_results.push_back(hits[find_nearest_cast_hit(hits)]);
		return 1;
	}
	int count = MIN(int(hits.size()), p_query.max_results);
	for (int i = 0; i < count; ++i) {
		p_results.push_back(hits[i]);
	}
	return count;
}

int Box2DConvexPolygonShape2D::overlap(const OverlapQuery &p_query, const Transform2D &p_transform, LocalVector<ShapeOverlap> &p_results) const {
	LocalVector<b2Vec2> hull;
	if (!make_hull(p_transform, data, hull)) {
		return 0;
	}
	return box2d_overlap_hull(hull, p_query, p_results);
}

bool Box2DConvexPolygonShape2D::make_hull(const Transform2D &p_transform, const Variant &p_data, LocalVector<b2Vec2> &r_points) {
	const Variant::Type type = p_data.get_type();
	PackedVector2Array points;
	if (type == Variant::PACKED_VECTOR2_ARRAY) {
		points = p_data;
	} else {
#ifdef REAL_T_IS_DOUBLE
		ERR_FAIL_COND_V(type != Variant::PACKED_FLOAT64_ARRAY, false);
		const PackedFloat64Array values = p_data;
#else
		ERR_FAIL_COND_V(type != Variant::PACKED_FLOAT32_ARRAY, false);
		const PackedFloat32Array values = p_data;
#endif
		ERR_FAIL_COND_V(values.size() % 4 != 0, false);
		points.resize(values.size() / 4);
		for (int i = 0; i < points.size(); ++i) {
			points[i] = Vector2(values[4 * i], values[4 * i + 1]);
		}
	}
	ERR_FAIL_COND_V(points.size() < 3, false);
	for (int i = 0; i < points.size(); ++i) {
		points[i] = p_transform.xform(points[i]);
		ERR_FAIL_COND_V(!points[i].is_finite(), false);
	}
	points = Geometry2D::get_singleton()->convex_hull(points);
	// Geometry2D closes the hull by repeating the first vertex.
	if (points.size() > 1 && points[0] == points[points.size() - 1]) {
		points.resize(points.size() - 1);
	}
	ERR_FAIL_COND_V(points.size() < 3, false);

	for (const Vector2 &point : points) {
		r_points.push_back(to_box2d(point));
	}
	return true;
}

bool Box2DConvexPolygonShape2D::make_polygons(const Transform2D &p_transform, const Variant &p_data, LocalVector<b2Polygon> &r_polygons) {
	LocalVector<b2Vec2> points;
	if (!make_hull(p_transform, p_data, points)) {
		return false;
	}

	// Use one native polygon when it fits. Larger hulls use an interior fan;
	// every native piece has one outer edge and shares the engine shape identity.
	b2Vec2 center = b2Vec2_zero;
	for (b2Vec2 point : points) {
		center = b2MulAdd(center, 1.0f / points.size(), point);
	}
	const int pieces = points.size() <= B2_MAX_POLYGON_VERTICES ? 1 : points.size();
	for (int piece = 0; piece < pieces; ++piece) {
		b2Polygon polygon = {};
		if (pieces == 1) {
			polygon.count = points.size();
			for (int i = 0; i < polygon.count; ++i) {
				polygon.vertices[i] = points[i];
			}
		} else {
			polygon.count = 3;
			polygon.vertices[0] = center;
			polygon.vertices[1] = points[piece];
			polygon.vertices[2] = points[(piece + 1) % points.size()];
		}
		for (int i = 0; i < polygon.count; ++i) {
			const b2Vec2 edge = b2Sub(polygon.vertices[(i + 1) % polygon.count], polygon.vertices[i]);
			ERR_FAIL_COND_V(b2LengthSquared(edge) <= FLT_EPSILON * FLT_EPSILON, false);
			polygon.normals[i] = b2Normalize(b2CrossVS(edge, 1.0f));
		}
		polygon.centroid = b2ComputePolygonMass(&polygon, 1.0f).center;
		r_polygons.push_back(polygon);
	}
	return true;
}
