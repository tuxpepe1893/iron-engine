/**************************************************************************/
/*  test_mapping_move_modes.cpp                                           */
/**************************************************************************/
/*                         This file is part of:                          */
/*                              IRON ENGINE                               */
/*               https://github.com/tuxpepe1893/iron-engine               */
/**************************************************************************/
/* Copyright (c) 2026-present David Tatikashvili and                      */
/*                           Iron Engine contributors (see AUTHORS.md).   */
/*                                                                        */
/* Permission is hereby granted, free of charge, to any person obtaining  */
/* a copy of this software and associated documentation files (the        */
/* "Software"), to deal in the Software without restriction, including    */
/* without limitation the rights to use, copy, modify, merge, publish,    */
/* distribute, sublicense, and/or sell copies of the Software, and to     */
/* permit persons to whom the Software is furnished to do so, subject to  */
/* the following conditions:                                              */
/*                                                                        */
/* The above copyright notice and this permission notice shall be         */
/* included in all copies or substantial portions of the Software.        */
/*                                                                        */
/* THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,        */
/* EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF     */
/* MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. */
/* IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY   */
/* CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,   */
/* TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE      */
/* SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.                 */
/**************************************************************************/

#include "tests/test_macros.h"

TEST_FORCE_LINK(test_mapping_move_modes)

#ifdef TOOLS_ENABLED

#include "editor/scene/3d/mapping/mapping_move_modes.h"

// The geometry behind the mapping editor's pivot, resize and shear modes and vertex snapping.
namespace TestMappingMoveModes {

TEST_CASE("[MappingMoveModes] Pivot positions") {
	Vector<Vector3> positions = MappingMoveModes::pivot_positions(AABB(Vector3(0, 0, 0), Vector3(2, 4, 6)));
	REQUIRE(positions.size() == 11);
	CHECK(positions[0].is_equal_approx(Vector3(1, 2, 3)));
	CHECK(positions[1].is_equal_approx(Vector3(0, 0, 0)));
	CHECK(positions[8].is_equal_approx(Vector3(2, 4, 6)));
	CHECK(positions[9].is_equal_approx(Vector3(1, 2, 0)));
	CHECK(positions[10].is_equal_approx(Vector3(1, 2, 6)));
}

TEST_CASE("[MappingMoveModes] Scale about a point in a basis") {
	Vector3 p = MappingMoveModes::scale_about(Vector3(3, 1, 0), Vector3(1, 1, 0), Basis(), Vector3(2, 1, 1));
	CHECK(p.is_equal_approx(Vector3(5, 1, 0)));
	// Along axes turned a quarter around Y, X scaling stretches world Z.
	Basis turned(Vector3(0, 1, 0), Math::PI / 2);
	Vector3 q = MappingMoveModes::scale_about(Vector3(0, 0, -2), Vector3(), turned, Vector3(2, 1, 1));
	CHECK(q.is_equal_approx(Vector3(0, 0, -4)));
}

TEST_CASE("[MappingMoveModes] Resize keeps the opposite face") {
	AABB box(Vector3(0, 0, 0), Vector3(2, 2, 2));
	Vector3 origin, scale;
	// Dragging the +X face out to 6 triples the width about the -X face.
	MappingMoveModes::resize_scale(box, 1, 6, 0.001, origin, scale);
	CHECK(origin.x == doctest::Approx(0));
	CHECK(scale.is_equal_approx(Vector3(3, 1, 1)));
	CHECK(MappingMoveModes::scale_about(Vector3(2, 1, 1), origin, Basis(), scale).is_equal_approx(Vector3(6, 1, 1)));
	CHECK(MappingMoveModes::scale_about(Vector3(0, 1, 1), origin, Basis(), scale).is_equal_approx(Vector3(0, 1, 1)));
	// The -Z face scales about the +Z face and cannot pass it.
	MappingMoveModes::resize_scale(box, 4, 5, 0.5, origin, scale);
	CHECK(origin.z == doctest::Approx(2));
	CHECK(scale.z == doctest::Approx(0.25));
	// A selection that is flat along the axis cannot be resized along it.
	MappingMoveModes::resize_scale(AABB(Vector3(), Vector3(2, 0, 2)), 3, 3, 0.001, origin, scale);
	CHECK(scale.is_equal_approx(Vector3(1, 1, 1)));
}

TEST_CASE("[MappingMoveModes] Shear slides along one axis by the position along another") {
	Vector3 origin(0, 1, 0);
	// Shear X by Y with factor 0.5: a point 2 above the origin slides 1 along X.
	Vector3 p = MappingMoveModes::shear_point(Vector3(0, 3, 0), origin, Basis(), 0, 1, 0.5);
	CHECK(p.is_equal_approx(Vector3(1, 3, 0)));
	CHECK(MappingMoveModes::shear_point(origin, origin, Basis(), 0, 1, 0.5).is_equal_approx(origin));
	CHECK(MappingMoveModes::shear_point(Vector3(0, -1, 0), origin, Basis(), 0, 1, 0.5).is_equal_approx(Vector3(-1, -1, 0)));
	// The far face of a box 4 tall moves by the dragged amount.
	real_t factor = MappingMoveModes::shear_factor(1.5, 4);
	CHECK(MappingMoveModes::shear_point(Vector3(0, 2, 0), Vector3(), Basis(), 0, 1, factor).x == doctest::Approx(1.5));
	CHECK(MappingMoveModes::shear_factor(1, 0.001) == doctest::Approx(0));
	// A box flat along the bar's axis is measured along the remaining one.
	CHECK(MappingMoveModes::shear_constraint_axis(Vector3(2, 0, 3), 0, 1) == 2);
	CHECK(MappingMoveModes::shear_constraint_axis(Vector3(2, 4, 3), 0, 1) == 1);
}

TEST_CASE("[MappingMoveModes] Vertex snap follows the axes of the drag") {
	Vector3 origin(1, 1, 1);
	Vector3 target(5, 7, 9);
	// Dragged along X only: the move slides to the target's X.
	CHECK(MappingMoveModes::snap_move_to_vertex(origin, Vector3(2, 0, 0), target, Basis()).is_equal_approx(Vector3(4, 0, 0)));
	// Along X and Y: onto the target's plane of constant Z.
	CHECK(MappingMoveModes::snap_move_to_vertex(origin, Vector3(2, 2, 0), target, Basis()).is_equal_approx(Vector3(4, 6, 0)));
	// Along all three: onto the vertex.
	CHECK(MappingMoveModes::snap_move_to_vertex(origin, Vector3(1, 1, 1), target, Basis()).is_equal_approx(Vector3(4, 6, 8)));
	// No drag yet: nothing to snap.
	CHECK(MappingMoveModes::snap_move_to_vertex(origin, Vector3(), target, Basis()).is_equal_approx(Vector3()));
}

TEST_CASE("[MappingMoveModes] Closest point of a view ray to an axis") {
	real_t offset = 0;
	// A ray along -Z through x=3 meets the X axis line through the origin at x=3.
	REQUIRE(MappingMoveModes::axis_offset(Vector3(3, 0, 5), Vector3(0, 0, -1), Vector3(1, 0, 0), Vector3(1, 0, 0), offset));
	CHECK(offset == doctest::Approx(2));
	// A ray running along the axis has no closest point.
	CHECK_FALSE(MappingMoveModes::axis_offset(Vector3(0, 0, 5), Vector3(1, 0, 0), Vector3(), Vector3(1, 0, 0), offset));
}

} // namespace TestMappingMoveModes

#endif // TOOLS_ENABLED
