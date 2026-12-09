// Geometry of the mapping editor's move modes (pivot, resize, shear) and vertex snapping.
//
// Ported from s&box, Facepunch/sbox-public game/addons/tools/Code/Scene/Mesh/
// (Tools/SelectionPivot.cs, MoveModes/PivotMode.cs, ResizeMode.cs, ShearMode.cs, PositionMode.cs).
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#include "mapping_move_modes.h"

Vector<Vector3> MappingMoveModes::pivot_positions(const AABB &p_box) {
	Vector3 mins = p_box.position;
	Vector3 maxs = p_box.position + p_box.size;
	Vector3 center = p_box.get_center();
	Vector<Vector3> r;
	r.push_back(center);
	for (int z = 0; z < 2; z++) {
		for (int y = 0; y < 2; y++) {
			for (int x = 0; x < 2; x++) {
				r.push_back(Vector3(x ? maxs.x : mins.x, y ? maxs.y : mins.y, z ? maxs.z : mins.z));
			}
		}
	}
	r.push_back(Vector3(center.x, center.y, mins.z));
	r.push_back(Vector3(center.x, center.y, maxs.z));
	return r;
}

Vector3 MappingMoveModes::scale_about(const Vector3 &p_point, const Vector3 &p_origin, const Basis &p_basis, const Vector3 &p_scale) {
	return p_origin + p_basis.xform(p_basis.xform_inv(p_point - p_origin) * p_scale);
}

void MappingMoveModes::resize_scale(const AABB &p_box, int p_face, real_t p_coordinate, real_t p_min_size, Vector3 &r_origin, Vector3 &r_scale) {
	ERR_FAIL_INDEX(p_face, 6);
	int axis = p_face / 2;
	AABB box = p_box.abs();
	real_t start = box.position[axis];
	real_t end = start + box.size[axis];
	real_t min_size = MAX(p_min_size, real_t(0));
	if (p_face % 2 == 1) {
		end = MAX(p_coordinate, start + min_size);
	} else {
		start = MIN(p_coordinate, end - min_size);
	}
	r_origin = box.get_center();
	r_scale = Vector3(1, 1, 1);
	if (!Math::is_zero_approx(box.size[axis])) {
		r_scale[axis] = (end - start) / box.size[axis];
	}
	// The face opposite the dragged one stays where it is.
	r_origin[axis] = p_face % 2 == 1 ? box.position[axis] : box.position[axis] + box.size[axis];
}

Vector3 MappingMoveModes::shear_point(const Vector3 &p_point, const Vector3 &p_origin, const Basis &p_basis, int p_shear_axis, int p_constraint_axis, real_t p_factor) {
	Vector3 local = p_basis.xform_inv(p_point - p_origin);
	local[p_shear_axis] += local[p_constraint_axis] * p_factor;
	return p_origin + p_basis.xform(local);
}

real_t MappingMoveModes::shear_factor(real_t p_amount, real_t p_extent) {
	return p_extent < 0.01 ? 0 : 2 * p_amount / p_extent;
}

int MappingMoveModes::shear_constraint_axis(const Vector3 &p_size, int p_shear_axis, int p_constraint_axis) {
	return p_size[p_constraint_axis] < 0.01 ? 3 - p_shear_axis - p_constraint_axis : p_constraint_axis;
}

Vector3 MappingMoveModes::snap_move_to_vertex(const Vector3 &p_origin, const Vector3 &p_delta, const Vector3 &p_target, const Basis &p_basis) {
	Vector3 local = p_basis.xform_inv(p_delta);
	constexpr real_t threshold = 0.001;
	bool active[3] = { Math::abs(local.x) > threshold, Math::abs(local.y) > threshold, Math::abs(local.z) > threshold };
	int count = int(active[0]) + int(active[1]) + int(active[2]);
	Vector3 to_target = p_target - p_origin;
	if (count == 1) {
		Vector3 axis = p_basis.get_column(active[0] ? 0 : (active[1] ? 1 : 2)).normalized();
		return axis * axis.dot(to_target);
	}
	if (count == 2) {
		Vector3 normal = p_basis.get_column(!active[0] ? 0 : (!active[1] ? 1 : 2)).normalized();
		return to_target - normal * normal.dot(to_target);
	}
	if (count == 3) {
		return to_target;
	}
	return p_delta;
}

bool MappingMoveModes::axis_offset(const Vector3 &p_ray_origin, const Vector3 &p_ray_direction, const Vector3 &p_point, const Vector3 &p_axis, real_t &r_offset) {
	real_t b = p_axis.dot(p_ray_direction);
	real_t denom = 1.0 - b * b;
	if (denom < 1e-4) {
		return false;
	}
	Vector3 w = p_point - p_ray_origin;
	r_offset = (b * p_ray_direction.dot(w) - p_axis.dot(w)) / denom;
	return true;
}
