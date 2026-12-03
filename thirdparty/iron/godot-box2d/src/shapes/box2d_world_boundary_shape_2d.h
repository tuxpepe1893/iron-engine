#pragma once

#include "box2d_shape_2d.h"

class Box2DWorldBoundaryShape2D : public Box2DShape2D {
public:
	void add_to_body(Box2DShapeInstance *p_instance) const override;
	// Godot's world-boundary query solver ignores motion of the boundary itself.
	int cast(const CastQuery &, const Transform2D &, LocalVector<CastHit> &) const override { return 0; }
	int overlap(const OverlapQuery &p_query, const Transform2D &p_transform, LocalVector<ShapeOverlap> &p_results) const override;
	PhysicsServer2D::ShapeType get_type() const override { return PhysicsServer2D::SHAPE_WORLD_BOUNDARY; }
	static bool make_plane(const Transform2D &p_transform, const Variant &p_data, b2Plane &r_plane);
};
