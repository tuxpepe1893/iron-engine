#include "box3d_world_boundary_shape_impl_3d.hpp"

void Box3DWorldBoundaryShapeImpl3D::set_data(const Variant& p_data) {
	ERR_FAIL_COND(p_data.get_type() != Variant::PLANE);
	plane = p_data;
}

AABB Box3DWorldBoundaryShapeImpl3D::get_aabb() const {
	// Match the reference resource bounds; native collision uses the analytic plane.
	return AABB(Vector3(-1e15, -1e15, -1e15), Vector3(2e15, 2e15, 2e15));
}

bool Box3DWorldBoundaryShapeImpl3D::get_transformed_plane(const Transform3D &p_transform, Plane &r_plane) const {
	if (!plane.is_finite() || plane.normal.length_squared() == 0 || !p_transform.is_finite() || p_transform.basis.determinant() == 0) {
		return false;
	}
	r_plane = p_transform.xform(plane);
	return r_plane.is_finite() && r_plane.normal.length_squared() > 0;
}
