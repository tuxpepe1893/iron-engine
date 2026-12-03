#pragma once

#include <box3d/types.h>
#include <godot_cpp/templates/local_vector.hpp>
#include <godot_cpp/variant/transform3d.hpp>

using namespace godot;
class Box3DShapeImpl3D;

struct Box3DShapeContact {
	Vector3 point_query;
	Vector3 point_collider;
	Vector3 normal; // Out of the collider, toward the query.
	real_t depth = 0;
};

void box3d_shape_contacts(const b3ShapeProxy &p_query, const Box3DShapeImpl3D *p_other,
		const Transform3D &p_transform, LocalVector<Box3DShapeContact> &r_contacts, int p_capacity = 32);

void box3d_world_boundary_contacts(const Box3DShapeImpl3D *p_boundary, const Transform3D &p_boundary_transform,
		const Box3DShapeImpl3D *p_other, const Transform3D &p_other_transform,
		LocalVector<Box3DShapeContact> &r_contacts, int p_capacity = 32);
