#pragma once

#include "../box2d_globals.h"
#include "../shapes/box2d_shape_pair.h"
#include "box2d_physics_direct_space_state_2d.h"
#include <godot_cpp/templates/local_vector.hpp>
#include <godot_cpp/templates/hash_set.hpp>
#include <godot_cpp/variant/typed_array.hpp>

using namespace godot;

class Box2DShapeInstance;
class Box2DCollisionObject2D;

class QueryFilter {
public:
	QueryFilter() = default;
	QueryFilter(const QueryFilter &) = delete;
	QueryFilter &operator=(const QueryFilter &) = delete;
	b2QueryFilter box2d_filter = b2DefaultQueryFilter();
	bool collide_bodies = true, collide_areas = true;
	virtual bool is_excluded(const Box2DCollisionObject2D *p_object) const;
};

class BodyQueryFilter : public QueryFilter {
public:
	explicit BodyQueryFilter(b2BodyId p_body_id) :
			body_id(p_body_id) {}

	bool is_excluded(const Box2DCollisionObject2D *p_object) const override;

	b2BodyId body_id;
};

class SpaceStateQueryFilter : public QueryFilter {
public:
	explicit SpaceStateQueryFilter(Box2DDirectSpaceState2D *p_space_state, b2QueryFilter p_filter, bool p_bodies, bool p_areas) {
		collide_bodies = p_bodies; collide_areas = p_areas;
		space_state = p_space_state;
		box2d_filter = p_filter;
	}

	bool is_excluded(const Box2DCollisionObject2D *p_object) const override;

	Box2DDirectSpaceState2D *space_state = nullptr;
};

class ArrayQueryFilter : public QueryFilter {
public:
	TypedArray<RID> exclude;

	explicit ArrayQueryFilter(TypedArray<RID> p_exclude, b2QueryFilter p_filter, bool p_bodies = true, bool p_areas = true) {
		box2d_filter = p_filter;
		collide_bodies = p_bodies; collide_areas = p_areas;
		exclude = p_exclude;
	}

	bool is_excluded(const Box2DCollisionObject2D *p_object) const override;
};

struct OverlapQuery {
	Vector2 motion;
	explicit OverlapQuery(const QueryFilter &p_filter) : filter(p_filter) {}
	b2WorldId world;
	const QueryFilter &filter;
	int max_results = 0;
	float margin = 0.0f;
};

struct CastQuery {
	explicit CastQuery(const QueryFilter &p_filter) : filter(p_filter) {}
	b2WorldId world;
	const QueryFilter &filter;
	Vector2 translation;
	int max_results;
	bool find_nearest;
	bool ignore_intial_overlaps = false;
	const HashSet<Box2DShapeInstance *> *initial_overlaps = nullptr;
	float margin = 0.0f;
};

/// Overlap query result
struct ShapeOverlap {
	Box2DCollisionObject2D *object = nullptr;
	Box2DShapeInstance *shape = nullptr;
	b2ShapeId shape_id = b2_nullShapeId;
	Box2DShapePrimitive source_shape = {};
	ShapeCollideResult contact;

	bool operator==(const ShapeOverlap &p_other) const {
		return B2_ID_EQUALS(p_other.shape_id, shape_id);
	}
};

struct CharacterCollideResult {
	Vector2 point = Vector2();
	Vector2 normal = Vector2();
	float depth = 0.0f;
	b2ShapeId shape_id = b2_nullShapeId;
	Box2DShapeInstance *shape = nullptr;
	b2ShapeId other_shape_id = b2_nullShapeId;
	Box2DShapeInstance *other_shape = nullptr;

	bool operator<(const CharacterCollideResult &p_other) const {
		return p_other.depth < p_other.depth;
	}
};

struct CharacterCastResult {
	bool hit = false;
	Vector2 point = Vector2();
	Vector2 normal = Vector2();
	float unsafe_fraction = 1.0f;
	b2ShapeId shape_id = b2_nullShapeId;
	Box2DShapeInstance *shape = nullptr;
	b2ShapeId other_shape_id = b2_nullShapeId;
	Box2DShapeInstance *other_shape = nullptr;
};

/// Cast query result
struct CastHit {
	Box2DCollisionObject2D *object = nullptr;
	Box2DShapeInstance *shape = nullptr;
	b2ShapeId shape_id = b2_nullShapeId;
	Vector2 point = Vector2();
	Vector2 normal = Vector2();
	float fraction = 1.0f;
	bool has_contact_pair = false;
	Vector2 query_point;

	bool operator<(const CastHit &p_other) const {
		return fraction < p_other.fraction;
	}

	bool operator==(const CastHit &p_other) const {
		return B2_ID_EQUALS(p_other.shape_id, shape_id);
	}
};

struct CastQueryCollector {
	int max_results = 0;
	int count = 0;
	bool find_nearest = false;
	bool ignore_initial_overlaps = false;
	const HashSet<Box2DShapeInstance *> *initial_overlaps = nullptr;
	const QueryFilter &filter;
	LocalVector<CastHit> &results;

	explicit CastQueryCollector(const CastQuery &p_query, LocalVector<CastHit> &p_results) :
			results(p_results),
			max_results(p_query.max_results),
			filter(p_query.filter),
			find_nearest(p_query.find_nearest),
			ignore_initial_overlaps(p_query.ignore_intial_overlaps),
			initial_overlaps(p_query.initial_overlaps) {}

	explicit CastQueryCollector(int p_max_results, const QueryFilter &p_filter, bool p_find_nearest, LocalVector<CastHit> &p_results) :
			results(p_results), max_results(p_max_results), filter(p_filter), find_nearest(p_find_nearest) {}
};

struct OverlapQueryCollector {
	int max_results = 0;
	int count = 0;
	const QueryFilter &filter;
	LocalVector<ShapeOverlap> &results;
	Box2DShapePrimitive shape = {};
	b2ShapeProxy proxy = {};
	box2d_shape_pair::ProxyView source;
	LocalVector<Box2DShapeInstance *> tested_convex;
	Vector2 motion;

	explicit OverlapQueryCollector(const OverlapQuery &p_query, LocalVector<ShapeOverlap> &p_results, Box2DShapePrimitive p_shape) :
			results(p_results), max_results(p_query.max_results), filter(p_query.filter), shape(p_shape), proxy(p_shape.type == b2_halfSpaceShape ? b2ShapeProxy{} : p_shape.get_proxy()), source(proxy), motion(p_query.motion) {}

	explicit OverlapQueryCollector(int p_max_results, const QueryFilter &p_filter, LocalVector<ShapeOverlap> &p_results) :
			results(p_results), max_results(p_max_results), filter(p_filter) {}
};

bool overlap_callback(b2ShapeId shapeId, void *context);

float cast_callback(b2ShapeId shapeId, b2Vec2 point, b2Vec2 normal, float fraction, void *context);

int find_nearest_cast_hit(LocalVector<CastHit> &p_results);

int box2d_cast_shape(const Box2DShapePrimitive &p_shape, const CastQuery &p_query, LocalVector<CastHit> &p_results);

int box2d_overlap_shape(const Box2DShapePrimitive &p_shape, const OverlapQuery &p_query, LocalVector<ShapeOverlap> &p_results);

int box2d_overlap_hull(const LocalVector<b2Vec2> &p_hull, const OverlapQuery &p_query, LocalVector<ShapeOverlap> &p_results);

void box2d_cast_ray(b2WorldId p_world, b2Vec2 p_origin, b2Vec2 p_translation, b2QueryFilter p_filter, b2CastResultCallbackFcn *p_callback, void *p_context);
