/**************************************************************************/
/*  test_mapping_selection.cpp                                            */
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

TEST_FORCE_LINK(test_mapping_selection)

#ifdef TOOLS_ENABLED

#include "editor/scene/3d/mapping/mapping_selection.h"

// Lasso and box selection of the mapping editor: point in polygon, select-through (occlusion),
// partial selection and the add/remove rules of s&box EditorTool.ApplyDragSelection.

namespace TestMappingSelection {

static Ref<PolygonMesh> make_box() {
	return PolygonMesh::create_box(AABB(Vector3(-1, -1, -1), Vector3(2, 2, 2)));
}

// A 100 x 100 px view from (0, 0, 5) looking down -Z at the box.
static MappingScreenProjection make_view(bool p_orthogonal = false) {
	MappingScreenProjection view;
	view.camera = Transform3D(Basis(), Vector3(0, 0, 5));
	view.viewport_size = Size2(100, 100);
	view.orthogonal = p_orthogonal;
	view.projection = p_orthogonal ? Projection::create_orthogonal_aspect(4, 1, 0.05, 100) : Projection::create_perspective(75, 1, 0.05, 100);
	return view;
}

static Vector<Vector2> whole_screen() {
	return { Vector2(-10, -10), Vector2(110, -10), Vector2(110, 110), Vector2(-10, 110) };
}

static int count_vertices_at_z(const Ref<PolygonMesh> &p_mesh, const Vector<int> &p_ids, real_t p_z) {
	int n = 0;
	for (int v : p_ids) {
		n += Math::is_equal_approx(p_mesh->vertices[v].z, p_z) ? 1 : 0;
	}
	return n;
}

TEST_CASE("[MappingSelection] Point in polygon") {
	Vector<Vector2> square = { Vector2(0, 0), Vector2(10, 0), Vector2(10, 10), Vector2(0, 10) };
	CHECK(MappingSelection::is_point_in_polygon(Vector2(5, 5), square));
	CHECK_FALSE(MappingSelection::is_point_in_polygon(Vector2(15, 5), square));
	// A concave "C": the notch is outside.
	Vector<Vector2> c = { Vector2(0, 0), Vector2(10, 0), Vector2(10, 3), Vector2(3, 3), Vector2(3, 7), Vector2(10, 7), Vector2(10, 10), Vector2(0, 10) };
	CHECK(MappingSelection::is_point_in_polygon(Vector2(1, 5), c));
	CHECK_FALSE(MappingSelection::is_point_in_polygon(Vector2(6, 5), c));
	CHECK_FALSE(MappingSelection::is_point_in_polygon(Vector2(1, 1), { Vector2(0, 0), Vector2(5, 5) }));
}

TEST_CASE("[MappingSelection] Projection matches the camera") {
	MappingScreenProjection view = make_view();
	Vector2 screen;
	REQUIRE(view.project(Vector3(0, 0, 0), screen));
	CHECK(screen.is_equal_approx(Vector2(50, 50)));
	REQUIRE(view.project(Vector3(1, 1, 1), screen));
	CHECK(screen.x > 50);
	CHECK(screen.y < 50);
	CHECK_FALSE(view.project(Vector3(0, 0, 6), screen));
}

TEST_CASE("[MappingSelection] Occlusion by the mesh's own faces") {
	Ref<PolygonMesh> box = make_box();
	MappingScreenProjection view = make_view();
	CHECK_FALSE(MappingSelection::is_occluded(box, Transform3D(), view, Vector3(1, 1, 1)));
	CHECK(MappingSelection::is_occluded(box, Transform3D(), view, Vector3(1, 1, -1)));
	// Hiding the faces in front of the back vertex makes it visible.
	HashSet<int> hidden;
	for (int f = 0; f < box->get_face_count(); f++) {
		hidden.insert(f);
	}
	CHECK_FALSE(MappingSelection::is_occluded(box, Transform3D(), view, Vector3(1, 1, -1), &hidden));
	// Orthogonal views trace along the view direction.
	CHECK(MappingSelection::is_occluded(box, Transform3D(), make_view(true), Vector3(1, 1, -1)));
}

TEST_CASE("[MappingSelection] Lasso with and without select-through") {
	Ref<PolygonMesh> box = make_box();
	MappingScreenProjection view = make_view();
	const Transform3D t;

	Vector<int> verts = MappingSelection::select_in_polygon(box, MappingSelection::ELEMENT_VERTICES, t, view, whole_screen(), true, false);
	CHECK(verts.size() == 4);
	CHECK(count_vertices_at_z(box, verts, 1) == 4);
	CHECK(MappingSelection::select_in_polygon(box, MappingSelection::ELEMENT_VERTICES, t, view, whole_screen(), true, true).size() == 8);

	// Faces: all visible vertices inside, or any for partial.
	CHECK(MappingSelection::select_in_polygon(box, MappingSelection::ELEMENT_FACES, t, view, whole_screen(), false, false).size() == 1);
	CHECK(MappingSelection::select_in_polygon(box, MappingSelection::ELEMENT_FACES, t, view, whole_screen(), true, false).size() == 5);
	CHECK(MappingSelection::select_in_polygon(box, MappingSelection::ELEMENT_FACES, t, view, whole_screen(), false, true).size() == 6);

	CHECK(MappingSelection::select_in_polygon(box, MappingSelection::ELEMENT_EDGES, t, view, whole_screen(), false, false).size() == 4);
	CHECK(MappingSelection::select_in_polygon(box, MappingSelection::ELEMENT_EDGES, t, view, whole_screen(), true, false).size() == 8);
	CHECK(MappingSelection::select_in_polygon(box, MappingSelection::ELEMENT_EDGES, t, view, whole_screen(), false, true).size() == 12);

	// Hidden faces are never selected.
	HashSet<int> hidden;
	hidden.insert(0);
	Vector<int> faces = MappingSelection::select_in_polygon(box, MappingSelection::ELEMENT_FACES, t, view, whole_screen(), false, true, &hidden);
	CHECK(faces.size() == 5);
	CHECK_FALSE(faces.has(0));
}

TEST_CASE("[MappingSelection] Partial lasso over one corner") {
	Ref<PolygonMesh> box = make_box();
	MappingScreenProjection view = make_view();
	Vector2 corner;
	REQUIRE(view.project(Vector3(1, -1, 1), corner));
	Vector<Vector2> lasso = { corner + Vector2(-3, -3), corner + Vector2(3, -3), corner + Vector2(3, 3), corner + Vector2(-3, 3) };
	Vector<int> verts = MappingSelection::select_in_polygon(box, MappingSelection::ELEMENT_VERTICES, Transform3D(), view, lasso, true, true);
	REQUIRE(verts.size() == 1);
	CHECK(box->vertices[verts[0]].is_equal_approx(Vector3(1, -1, 1)));
	// The three faces at the corner are partly inside.
	CHECK(MappingSelection::select_in_polygon(box, MappingSelection::ELEMENT_FACES, Transform3D(), view, lasso, true, true).size() == 3);
	CHECK(MappingSelection::select_in_polygon(box, MappingSelection::ELEMENT_FACES, Transform3D(), view, lasso, false, true).is_empty());
	// The mesh transform is applied: moved away, nothing is inside.
	CHECK(MappingSelection::select_in_polygon(box, MappingSelection::ELEMENT_VERTICES, Transform3D(Basis(), Vector3(10, 0, 0)), view, lasso, true, true).is_empty());
}

TEST_CASE("[MappingSelection] Box selection frustum") {
	Ref<PolygonMesh> box = make_box();
	MappingScreenProjection view = make_view();
	// Keep x > 0.5 only.
	Vector<Plane> frustum = { Plane(Vector3(-1, 0, 0), -0.5) };
	Vector<int> verts = MappingSelection::select_in_frustum(box, MappingSelection::ELEMENT_VERTICES, Transform3D(), view, frustum, true, false);
	CHECK(verts.size() == 2);
	CHECK(count_vertices_at_z(box, verts, 1) == 2);
	CHECK(MappingSelection::select_in_frustum(box, MappingSelection::ELEMENT_VERTICES, Transform3D(), view, frustum, true, true).size() == 4);
	// Only the +X face has every vertex inside.
	Vector<int> faces = MappingSelection::select_in_frustum(box, MappingSelection::ELEMENT_FACES, Transform3D(), view, frustum, false, true);
	REQUIRE(faces.size() == 1);
	CHECK(box->get_face_normal(faces[0]).is_equal_approx(Vector3(1, 0, 0)));
}

TEST_CASE("[MappingSelection] Drag selection rules") {
	Vector<int> current = { 1, 2, 3 };
	Vector<int> inside = { 3, 4 };
	CHECK(MappingSelection::apply_drag_selection(current, inside, false, false) == Vector<int>({ 3, 4 }));
	CHECK(MappingSelection::apply_drag_selection(current, inside, true, false) == Vector<int>({ 1, 2, 3, 4 }));
	CHECK(MappingSelection::apply_drag_selection(current, inside, true, true) == Vector<int>({ 1, 2 }));
	CHECK(MappingSelection::apply_drag_selection(current, inside, false, true) == Vector<int>({ 1, 2 }));
}

} // namespace TestMappingSelection

#endif // TOOLS_ENABLED
