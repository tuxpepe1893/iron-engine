#pragma once

#include "box2d_concave_polygon_shape_2d.h"
#include "../bodies/box2d_collision_object_2d.h"
#include <box2d/constants.h>

// Keep the usual concave segment pairs for Godot shape queries. Live fixtures
// use a native chain so adjacent faces share ghost vertices in the solver.
class Box2DTerrainChainShape2D final : public Box2DConcavePolygonShape2D {
	PackedVector2Array points;
	PackedVector2Array ghosts;
	bool loop = false;

	bool prepare(const Transform2D &p_transform, LocalVector<b2Vec2> &r_points, b2ChainDef &r_def) const {
		auto valid = [](b2Vec2 p) { return b2IsValidVec2(p) && b2LengthSquared(p) < B2_HUGE * B2_HUGE; };
		auto separated = [](b2Vec2 a, b2Vec2 b) { return b2DistanceSquared(a, b) > B2_LINEAR_SLOP * B2_LINEAR_SLOP; };
		const int n = points.size();
		r_points.resize(n);
		for (int i = 0; i < n; ++i) {
			r_points[i] = to_box2d(p_transform.xform(points[i]));
			if (!valid(r_points[i]) || (i && !separated(r_points[i - 1], r_points[i]))) { return false; }
		}
		r_def.isLoop = loop;
		r_def.points = r_points.ptr();
		r_def.pointCount = n;
		if (loop) { return separated(r_points[n - 1], r_points[0]); }
		if (ghosts.is_empty()) {
			r_def.ghost1 = b2Add(r_points[0], b2Sub(r_points[0], r_points[1]));
			r_def.ghost2 = b2Add(r_points[n - 1], b2Sub(r_points[n - 1], r_points[n - 2]));
		} else {
			r_def.ghost1 = to_box2d(p_transform.xform(ghosts[0]));
			r_def.ghost2 = to_box2d(p_transform.xform(ghosts[1]));
		}
		return valid(r_def.ghost1) && valid(r_def.ghost2) &&
				separated(r_def.ghost1, r_points[0]) && separated(r_def.ghost2, r_points[n - 1]);
	}

public:
	int get_terrain_segment_count() const override { return loop ? points.size() : points.size() - 1; }

	bool initialize(const PackedVector2Array &p_points, bool p_loop, const PackedVector2Array &p_ghosts) {
		if (p_points.size() < (p_loop ? 3 : 2) || p_points.size() > 65536 ||
				(!p_ghosts.is_empty() && (p_loop || p_ghosts.size() != 2))) { return false; }
		points = p_points;
		ghosts = p_ghosts;
		loop = p_loop;
		LocalVector<b2Vec2> vertices;
		b2ChainDef def = b2DefaultChainDef();
		if (!prepare(Transform2D(), vertices, def)) { return false; }
		PackedVector2Array pairs;
		pairs.resize(2 * get_terrain_segment_count());
		for (int i = 0; i < get_terrain_segment_count(); ++i) {
			pairs.set(2 * i, points[i]);
			pairs.set(2 * i + 1, points[(i + 1) % points.size()]);
		}
		data = pairs;
		return true;
	}

	void add_to_body(Box2DShapeInstance *p_instance) const override {
		auto *object = p_instance->get_collision_object();
		if (!object->is_body()) { return; }
		LocalVector<b2Vec2> vertices;
		b2ChainDef def = b2DefaultChainDef();
		if (!prepare(p_instance->get_global_transform(), vertices, def)) { return; }
		const b2ShapeDef fixture = p_instance->get_shape_def();
		def.userData = p_instance;
		def.filter = fixture.filter;
		def.enableSensorEvents = fixture.enableSensorEvents;
		def.materialCount = 1;
		def.materials = &fixture.material;
		const b2ChainId chain = b2CreateChain(object->get_body_id(), &def);
		if (B2_IS_NON_NULL(chain)) { p_instance->attach_terrain(chain, fixture); }
	}
};
