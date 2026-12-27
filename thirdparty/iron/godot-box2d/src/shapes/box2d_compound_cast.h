#pragma once

#include "box2d_shape_2d.h"
#include <climits>

template <typename T>
int box2d_cast_pieces(const Box2DShape2D &p_shape, const LocalVector<T> &p_pieces, const CastQuery &p_query, const Transform2D &p_transform, LocalVector<CastHit> &p_results) {
	// Ignore an initially overlapping engine shape across every source piece.
	// Other shapes on the same body remain eligible for later hits.
	CastQuery query = p_query;
	HashSet<Box2DShapeInstance *> initial_overlaps;
	if (query.ignore_intial_overlaps && !query.initial_overlaps) {
		OverlapQuery initial_query(query.filter);
		initial_query.world = query.world;
		initial_query.margin = query.margin;
		initial_query.max_results = INT_MAX;
		LocalVector<ShapeOverlap> overlaps;
		p_shape.overlap(initial_query, p_transform, overlaps);
		for (const ShapeOverlap &overlap : overlaps) {
			initial_overlaps.insert(overlap.shape);
		}
		query.initial_overlaps = &initial_overlaps;
	}
	LocalVector<CastHit> hits;
	for (const T &piece : p_pieces) {
		LocalVector<CastHit> piece_hits;
		box2d_cast_shape(piece, query, piece_hits);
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
