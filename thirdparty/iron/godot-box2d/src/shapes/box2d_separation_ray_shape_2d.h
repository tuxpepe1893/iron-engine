#pragma once

#include "../box2d_globals.h"
#include "box2d_shape_2d.h"

class Box2DSeparationRayShape2D : public Box2DShape2D {
public:
	void add_to_body(Box2DShapeInstance *p_instance) const override;

	int cast(const CastQuery &p_query, const Transform2D &p_transform, LocalVector<CastHit> &p_results) const override;
	int overlap(const OverlapQuery &p_query, const Transform2D &p_transform, LocalVector<ShapeOverlap> &p_results) const override;

	PhysicsServer2D::ShapeType get_type() const override { return PhysicsServer2D::ShapeType::SHAPE_SEPARATION_RAY; }

	float get_length() const { return data.get_type() == Variant::DICTIONARY ? float(Dictionary(data).get("length", 0.0f)) : 0.0f; }
	bool get_slide_on_slope() const { return data.get_type() == Variant::DICTIONARY && bool(Dictionary(data).get("slide_on_slope", false)); }

	static bool make_separation_ray(const Transform2D &p_transform, const Variant &p_data, b2Segment &p_segment);
};

// Shared by direct-space and character separation-ray queries.
void box2d_query_ray_boundaries(const CastQuery &p_query, const Transform2D &p_transform, float p_length, bool p_overlap, LocalVector<CastHit> &p_results);
