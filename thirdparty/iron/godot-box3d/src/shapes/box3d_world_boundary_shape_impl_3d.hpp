#pragma once

#include "box3d_shape_impl_3d.hpp"

#include <godot_cpp/variant/plane.hpp>
#include <godot_cpp/variant/transform3d.hpp>

// An analytic unbounded solid on the negative side of the transformed plane.
class Box3DWorldBoundaryShapeImpl3D final : public Box3DShapeImpl3D {
public:
	ShapeType get_type() const override { return PhysicsServer3D::SHAPE_WORLD_BOUNDARY; }

	Variant get_data() const override { return plane; }

	void set_data(const Variant& p_data) override;

	AABB get_aabb() const override;

	Plane get_plane() const { return plane; }

	bool get_transformed_plane(const Transform3D &p_transform, Plane &r_plane) const;

private:
	Plane plane = Plane(Vector3(0, 1, 0), 0);
};
