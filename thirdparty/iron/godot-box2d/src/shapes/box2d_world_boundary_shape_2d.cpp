#include "box2d_world_boundary_shape_2d.h"

#include "../bodies/box2d_collision_object_2d.h"
#include "../spaces/box2d_space_2d.h"

#include <cmath>

bool Box2DWorldBoundaryShape2D::make_plane(const Transform2D &p_transform, const Variant &p_data, b2Plane &r_plane) {
	ERR_FAIL_COND_V(p_data.get_type() != Variant::ARRAY, false);
	const Array data = p_data;
	ERR_FAIL_COND_V(data.size() != 2 || data[0].get_type() != Variant::VECTOR2, false);
	const Vector2 normal = data[0];
	const real_t distance = data[1];
	ERR_FAIL_COND_V(!normal.is_finite() || normal.is_zero_approx() || !std::isfinite(distance), false);
	// Match Godot's boundary transform convention for scale/skew as well as
	// rotations: transform its normal and a point on the plane separately.
	const Vector2 transformed_normal = p_transform.basis_xform(normal).normalized();
	const Vector2 point = p_transform.xform(normal * distance);
	r_plane = { to_box2d_normalized(transformed_normal), to_box2d(float(transformed_normal.dot(point))) };
	return b2HalfSpace_Normalize(&r_plane);
}

void Box2DWorldBoundaryShape2D::add_to_body(Box2DShapeInstance *p_instance) const {
	b2Plane plane;
	if (!make_plane(p_instance->get_global_transform(), data, plane)) {
		return;
	}
	b2ShapeDef definition = p_instance->get_shape_def();
	auto *owner = p_instance->get_collision_object();
	p_instance->add_shape_id(owner->get_space()->create_boundary(owner->get_body_id(), definition, plane));
}

int Box2DWorldBoundaryShape2D::overlap(const OverlapQuery &p_query, const Transform2D &p_transform, LocalVector<ShapeOverlap> &p_results) const {
	b2Plane plane;
	if (!make_plane(p_transform, data, plane)) {
		return 0;
	}
	return box2d_overlap_shape(Box2DShapePrimitive(plane), p_query, p_results);
}
