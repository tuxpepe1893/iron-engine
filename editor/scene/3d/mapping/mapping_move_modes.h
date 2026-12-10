// Geometry of the mapping editor's move modes (pivot, resize, shear) and vertex snapping, kept
// apart from the viewport input so it can be tested without an editor.
//
// Ported from s&box, Facepunch/sbox-public game/addons/tools/Code/Scene/Mesh/
// (Tools/SelectionPivot.cs, MoveModes/PivotMode.cs, ResizeMode.cs, ShearMode.cs, PositionMode.cs).
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#pragma once

#include "core/math/aabb.h"
#include "core/math/basis.h"
#include "core/templates/vector.h"

class MappingMoveModes {
public:
	// How close to a vertex the cursor has to be, in pixels, before a drag snaps to it.
	static constexpr real_t VERTEX_SNAP_DISTANCE = 8;

	// The positions Previous and Next step through: the center of the box, its eight corners, then
	// the centers of its bottom and top faces (SelectionPivot.GetPositions).
	static Vector<Vector3> pivot_positions(const AABB &p_box);

	// Scales a point about p_origin along the axes of p_basis.
	static Vector3 scale_about(const Vector3 &p_point, const Vector3 &p_origin, const Basis &p_basis, const Vector3 &p_scale);

	// Dragging face p_face of p_box (in the space of the resize basis, see MappingModalTool::resize_box)
	// to p_coordinate scales the selection about the opposite face. Axes the face does not touch keep
	// scale 1, and so does a box with no size along the dragged axis.
	static void resize_scale(const AABB &p_box, int p_face, real_t p_coordinate, real_t p_min_size, Vector3 &r_origin, Vector3 &r_scale);

	// Slides a point along p_shear_axis by its distance from p_origin along p_constraint_axis times
	// p_factor (ShearMode: points further along the constraint axis slide further). Axes are 0..2
	// of p_basis.
	static Vector3 shear_point(const Vector3 &p_point, const Vector3 &p_origin, const Basis &p_basis, int p_shear_axis, int p_constraint_axis, real_t p_factor);
	// The factor that moves the far face of a box of p_extent along the constraint axis by p_amount.
	// Zero when the box has no extent to shear against.
	static real_t shear_factor(real_t p_amount, real_t p_extent);
	// The axis a shear is measured along: the handle's, or the remaining one when the box is flat along it (s&box ShearMode.ApplyShear).
	static int shear_constraint_axis(const Vector3 &p_size, int p_shear_axis, int p_constraint_axis);

	// A drag of the selection from p_origin by p_delta, snapped to a vertex at p_target: the target
	// is projected onto the axis or plane the drag moves along in p_basis (PositionMode). Returns the
	// snapped delta; a drag that has not moved is returned as it is.
	static Vector3 snap_move_to_vertex(const Vector3 &p_origin, const Vector3 &p_delta, const Vector3 &p_target, const Basis &p_basis);

	// Where along the line through p_point with direction p_axis the view ray comes closest, as an
	// offset from p_point. False when the ray runs along the axis.
	static bool axis_offset(const Vector3 &p_ray_origin, const Vector3 &p_ray_direction, const Vector3 &p_point, const Vector3 &p_axis, real_t &r_offset);
};
