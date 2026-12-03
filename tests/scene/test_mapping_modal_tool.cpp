/**************************************************************************/
/*  test_mapping_modal_tool.cpp                                           */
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

TEST_FORCE_LINK(test_mapping_modal_tool)

#ifdef TOOLS_ENABLED

#include "editor/scene/3d/mapping/mapping_modal_tool.h"

// The mapping editor's modal tools without the viewport: what each tool builds from its settings
// and points, and the helpers behind the block adjust stage, merge by edge, align to normal and
// rotate.
namespace TestMappingModalTool {

// Box from (-1, -1, -1) to (1, 1, 1), faces pointing out. Vertex i has x = bit 0, y = bit 1, z = bit 2.
static Ref<PolygonMesh> make_box(const Vector3 &p_min = Vector3(-1, -1, -1), const Vector3 &p_max = Vector3(1, 1, 1)) {
	Ref<PolygonMesh> m;
	m.instantiate();
	for (int i = 0; i < 8; i++) {
		m->add_vertex(Vector3(i & 1 ? p_max.x : p_min.x, i & 2 ? p_max.y : p_min.y, i & 4 ? p_max.z : p_min.z));
	}
	const int quads[6][4] = { { 0, 1, 3, 2 }, { 4, 5, 7, 6 }, { 0, 1, 5, 4 }, { 2, 3, 7, 6 }, { 0, 2, 6, 4 }, { 1, 3, 7, 5 } };
	Vector3 center = (p_min + p_max) * 0.5;
	for (const auto &q : quads) {
		int f = m->add_face(Vector<int>({ q[0], q[1], q[2], q[3] }));
		if (m->get_face_normal(f).dot(m->get_face_center(f) - center) < 0) {
			m->faces[f].corners.reverse();
		}
	}
	m->changed();
	return m;
}

// Quad in the XZ plane: (x0, z0), (x1, z0), (x1, z1), (x0, z1). Returns its first vertex.
static int add_quad(const Ref<PolygonMesh> &p_mesh, real_t p_x0, real_t p_x1, real_t p_z0, real_t p_z1) {
	int a = p_mesh->add_vertex(Vector3(p_x0, 0, p_z0));
	p_mesh->add_vertex(Vector3(p_x1, 0, p_z0));
	p_mesh->add_vertex(Vector3(p_x1, 0, p_z1));
	p_mesh->add_vertex(Vector3(p_x0, 0, p_z1));
	p_mesh->add_face(Vector<int>({ a, a + 1, a + 2, a + 3 }));
	return a;
}

TEST_CASE("[MappingModalTool] Bevel rebuilds from the original") {
	Ref<PolygonMesh> box = make_box();
	MappingModalTool tool;
	tool.settings.bevel_width = 0.25;
	REQUIRE(tool.begin_bevel(box, { PolygonMesh::make_edge(0, 1) }));
	CHECK(tool.is_editing_mesh());
	CHECK(tool.can_apply());

	Ref<PolygonMesh> chamfer = tool.build();
	REQUIRE(chamfer.is_valid());
	CHECK(chamfer->get_face_count() == 7);
	CHECK(box->get_face_count() == 6); // The mesh handed in is not touched.

	// Changing the settings rebuilds from the original, not from the last result.
	tool.settings.bevel_segments = 3;
	tool.settings.bevel_soft = true;
	Vector<Vector2i> inner;
	Ref<PolygonMesh> rounded = tool.build(nullptr, &inner);
	REQUIRE(rounded.is_valid());
	CHECK(rounded->get_face_count() == 9);
	CHECK(inner.size() == 2);

	tool.cancel();
	CHECK_FALSE(tool.is_active());
	CHECK_FALSE(tool.begin_bevel(box, Vector<Vector2i>()));
}

TEST_CASE("[MappingModalTool] Bridge edges with steps") {
	Ref<PolygonMesh> mesh;
	mesh.instantiate();
	int a = add_quad(mesh, 0, 1, 0, 1);
	int b = add_quad(mesh, 3, 4, 0, 1);
	mesh->changed();
	Vector2i side_a = PolygonMesh::make_edge(a + 1, a + 2); // x = 1.
	Vector2i side_b = PolygonMesh::make_edge(b, b + 3); // x = 3.

	MappingModalTool tool;
	tool.settings.bridge_steps = 4;
	REQUIRE(tool.begin_bridge_edges(mesh, { side_a, side_b }));
	Vector<int> new_faces;
	Ref<PolygonMesh> result = tool.build(nullptr, nullptr, &new_faces);
	REQUIRE(result.is_valid());
	CHECK(result->get_face_count() == 6);
	CHECK(new_faces.size() == 4);

	tool.settings.bridge_steps = 1;
	result = tool.build();
	REQUIRE(result.is_valid());
	CHECK(result->get_face_count() == 3);

	// One group, or groups of different sizes, cannot be bridged.
	CHECK_FALSE(tool.begin_bridge_edges(mesh, { side_a }));
	CHECK_FALSE(tool.begin_bridge_edges(mesh, { side_a, side_b, PolygonMesh::make_edge(b + 1, b + 2) }));
	CHECK_FALSE(tool.is_active());
}

TEST_CASE("[MappingModalTool] Edge cut points and loop cut") {
	Ref<PolygonMesh> mesh;
	mesh.instantiate();
	add_quad(mesh, 0, 2, 0, 2);
	mesh->changed();

	MappingModalTool tool;
	REQUIRE(tool.begin_edge_cut(mesh));
	CHECK_FALSE(tool.can_apply());
	// The first point must be on an edge or a corner.
	CHECK_FALSE(tool.can_add_cut_point(Vector3(1, 0, 1)));
	CHECK_FALSE(tool.can_add_cut_point(Vector3(5, 0, 5)));
	tool.add_point(Vector3(1, 0, 0));
	tool.add_point(Vector3(1, 0, 2));
	CHECK(tool.get_points().size() == 2);
	Vector<Vector2i> new_edges;
	Ref<PolygonMesh> cut = tool.build(nullptr, &new_edges);
	REQUIRE(cut.is_valid());
	CHECK(cut->get_face_count() == 2);
	CHECK(new_edges.size() == 1);
	tool.remove_last_point();
	CHECK(tool.get_points().size() == 1);

	// Loop mode cuts the ring of quads through an edge.
	Ref<PolygonMesh> box = make_box();
	REQUIRE(tool.begin_edge_cut(box));
	tool.set_loop_mode(true);
	CHECK_FALSE(tool.can_apply());
	tool.set_loop_hover(PolygonMesh::make_edge(0, 1), 0.25);
	CHECK(tool.can_apply());
	bool closed = false;
	CHECK(tool.get_loop_preview(&closed).size() == 4);
	CHECK(closed);
	Ref<PolygonMesh> looped = tool.build();
	REQUIRE(looped.is_valid());
	CHECK(looped->get_face_count() == 10);
	// Loop mode is kept when the next cut starts.
	REQUIRE(tool.begin_edge_cut(box));
	CHECK(tool.is_loop_mode());
}

TEST_CASE("[MappingModalTool] Polygon outline") {
	MappingModalTool tool;
	tool.settings.polygon_height = 2;
	tool.begin_polygon(Transform3D(Basis(), Vector3(0, 1, 0)));
	CHECK_FALSE(tool.add_point(Vector3(0, 1, 0)));
	CHECK_FALSE(tool.add_point(Vector3(2, 5, 0))); // Projected onto the plane.
	CHECK(tool.get_points()[1].is_equal_approx(Vector3(2, 1, 0)));
	CHECK_FALSE(tool.add_point(Vector3(2, 1, 2)));
	CHECK_FALSE(tool.add_point(Vector3(0, 1, 2)));
	CHECK(tool.add_point(Vector3(0, 1, 0), 0.1)); // Clicking the first point closes it.
	CHECK(tool.is_closed());

	Ref<PolygonMesh> mesh = tool.build();
	REQUIRE(mesh.is_valid());
	CHECK(mesh->get_face_count() == 6);
	CHECK(tool.get_result_transform().origin.is_equal_approx(Vector3(0, 1, 0)));
	AABB world = tool.get_result_transform().xform(mesh->get_aabb());
	CHECK(world.size.is_equal_approx(Vector3(2, 2, 2)));
	CHECK(tool.get_result_name() == "Polygon");

	// A bow tie cannot be built.
	tool.begin_polygon(Transform3D());
	tool.add_point(Vector3(0, 0, 0));
	tool.add_point(Vector3(2, 0, 2));
	tool.add_point(Vector3(2, 0, 0));
	tool.add_point(Vector3(0, 0, 2));
	String error;
	CHECK(tool.build(&error).is_null());
	CHECK_FALSE(error.is_empty());
}

static real_t wall_width(MappingModalTool::WallAlignment p_alignment, bool p_reverse) {
	MappingModalTool tool;
	tool.settings.wall_height = 3;
	tool.settings.wall_thickness = 0.5;
	tool.settings.wall_alignment = p_alignment;
	tool.begin_wall(Transform3D());
	Vector<Vector3> square = { Vector3(0, 0, 0), Vector3(4, 0, 0), Vector3(4, 0, 4), Vector3(0, 0, 4) };
	if (p_reverse) {
		square.reverse();
	}
	for (const Vector3 &p : square) {
		tool.add_point(p);
	}
	CHECK(tool.add_point(square[0], 0.1));
	Ref<PolygonMesh> mesh = tool.build();
	REQUIRE(mesh.is_valid());
	AABB world = tool.get_result_transform().xform(mesh->get_aabb());
	CHECK(world.size.y == doctest::Approx(3));
	return world.size.x;
}

TEST_CASE("[MappingModalTool] Wall alignment") {
	for (bool reverse : { false, true }) {
		CHECK(wall_width(MappingModalTool::WALL_ALIGN_CENTER, reverse) == doctest::Approx(4.5));
		CHECK(wall_width(MappingModalTool::WALL_ALIGN_INSIDE, reverse) == doctest::Approx(5));
		CHECK(wall_width(MappingModalTool::WALL_ALIGN_OUTSIDE, reverse) == doctest::Approx(4));
	}
}

TEST_CASE("[MappingModalTool] Cable") {
	MappingModalTool tool;
	tool.settings.cable_radius = 0.1;
	tool.begin_cable();
	CHECK_FALSE(tool.is_editing_mesh());
	tool.add_point(Vector3(1, 2, 3));
	CHECK_FALSE(tool.can_apply());
	tool.add_point(Vector3(5, 2, 3));
	tool.add_point(Vector3(5, 2, 3)); // Same point twice is ignored.
	CHECK(tool.get_points().size() == 2);
	REQUIRE(tool.can_apply());
	Ref<PolygonMesh> mesh = tool.build();
	REQUIRE(mesh.is_valid());
	CHECK(tool.get_result_transform().origin.is_equal_approx(Vector3(1, 2, 3)));
	AABB world = tool.get_result_transform().xform(mesh->get_aabb());
	CHECK(world.position.x == doctest::Approx(1));
	CHECK(world.size.x == doctest::Approx(4));
	CHECK(world.size.y == doctest::Approx(0.2).epsilon(0.05));
	CHECK(tool.get_cable_path().size() >= 2);
	tool.remove_last_point();
	CHECK_FALSE(tool.can_apply());
}

TEST_CASE("[MappingModalTool] Extrude along path") {
	Ref<PolygonMesh> mesh;
	mesh.instantiate();
	int a = add_quad(mesh, 0, 1, 0, 1);
	mesh->changed();
	Vector<Vector2i> loop;
	for (int i = 0; i < 4; i++) {
		loop.push_back(PolygonMesh::make_edge(a + i, a + (i + 1) % 4));
	}
	Transform3D placed(Basis(), Vector3(10, 0, 0));

	MappingModalTool tool;
	REQUIRE(tool.begin_path_extrude(mesh, placed, loop));
	CHECK(tool.get_profile().size() == 4);
	// The path starts at the profile's center, in world space.
	REQUIRE(tool.get_points().size() == 1);
	CHECK(tool.get_points()[0].is_equal_approx(Vector3(10.5, 0, 0.5)));
	tool.remove_last_point();
	CHECK(tool.get_points().size() == 1);
	CHECK_FALSE(tool.can_apply());

	tool.add_point(Vector3(10.5, 3, 0.5));
	Ref<PolygonMesh> tube = tool.build();
	REQUIRE(tube.is_valid());
	CHECK(tube->get_face_count() == 4);
	AABB world = tool.get_result_transform().xform(tube->get_aabb());
	CHECK(world.size.is_equal_approx(Vector3(1, 3, 1)));

	// An open chain sweeps into a strip; branching edges are refused.
	REQUIRE(tool.begin_path_extrude(mesh, Transform3D(), { loop[0], loop[1] }));
	tool.add_point(tool.get_points()[0] + Vector3(0, 2, 0));
	Ref<PolygonMesh> strip = tool.build();
	REQUIRE(strip.is_valid());
	CHECK(strip->get_face_count() == 2);

	Ref<PolygonMesh> box = make_box();
	CHECK_FALSE(tool.begin_path_extrude(box, Transform3D(), { PolygonMesh::make_edge(0, 1), PolygonMesh::make_edge(0, 2), PolygonMesh::make_edge(0, 4) }));
}

TEST_CASE("[MappingModalTool] Block resize handles") {
	AABB box(Vector3(0, 0, 0), Vector3(2, 2, 2));
	CHECK(MappingModalTool::get_box_face_center(box, 1).is_equal_approx(Vector3(2, 1, 1)));
	CHECK(MappingModalTool::get_box_face_center(box, 2).is_equal_approx(Vector3(1, 0, 1)));

	AABB wider = MappingModalTool::resize_box(box, 1, 5);
	CHECK(wider.position.is_equal_approx(Vector3(0, 0, 0)));
	CHECK(wider.size.is_equal_approx(Vector3(5, 2, 2)));
	AABB lower = MappingModalTool::resize_box(box, 2, -1);
	CHECK(lower.position.is_equal_approx(Vector3(0, -1, 0)));
	CHECK(lower.size.is_equal_approx(Vector3(2, 3, 2)));
	// A face cannot pass the opposite one.
	AABB flat = MappingModalTool::resize_box(box, 5, -3, 0.5);
	CHECK(flat.position.z == doctest::Approx(0));
	CHECK(flat.size.z == doctest::Approx(0.5));
	AABB thin = MappingModalTool::resize_box(box, 4, 10, 0.5);
	CHECK(thin.position.z == doctest::Approx(1.5));
	CHECK(thin.size.z == doctest::Approx(0.5));
}

TEST_CASE("[MappingModalTool] Touching groups") {
	Vector<Ref<PolygonMesh>> meshes = { make_box(), make_box(), make_box(), make_box() };
	// 0 and 1 share a face, 2 is far away, 3 touches 1 only through its moved transform.
	Vector<Transform3D> xforms = {
		Transform3D(),
		Transform3D(Basis(), Vector3(2, 0, 0)),
		Transform3D(Basis(), Vector3(20, 0, 0)),
		Transform3D(Basis(), Vector3(4.005, 0, 0)),
	};
	Vector<Vector<int>> groups = MappingModalTool::find_touching_groups(meshes, xforms, 0.01);
	REQUIRE(groups.size() == 1);
	CHECK(groups[0] == Vector<int>({ 0, 1, 3 }));

	// Closer than the threshold only.
	xforms.write[3] = Transform3D(Basis(), Vector3(4.05, 0, 0));
	groups = MappingModalTool::find_touching_groups(meshes, xforms, 0.01);
	REQUIRE(groups.size() == 1);
	CHECK(groups[0] == Vector<int>({ 0, 1 }));

	xforms.write[1] = Transform3D(Basis(), Vector3(9, 0, 0));
	CHECK(MappingModalTool::find_touching_groups(meshes, xforms, 0.01).is_empty());
}

TEST_CASE("[MappingModalTool] Align to normal and rotate") {
	Basis scaled = Basis().scaled(Vector3(2, 2, 2));
	Basis aligned = MappingModalTool::align_to_normal(scaled, Vector3(1, 0, 0));
	CHECK(aligned.get_column(1).normalized().is_equal_approx(Vector3(1, 0, 0)));
	CHECK(aligned.get_column(2).normalized().is_equal_approx(Vector3(0, 0, 1))); // Forward kept.
	CHECK(aligned.get_scale().is_equal_approx(Vector3(2, 2, 2)));
	CHECK(aligned.determinant() > 0);

	// Up along the old forward axis: still a right-handed basis with up on the normal.
	Basis tipped = MappingModalTool::align_to_normal(Basis(), Vector3(0, 0, 1));
	CHECK(tipped.get_column(1).is_equal_approx(Vector3(0, 0, 1)));
	CHECK(tipped.determinant() == doctest::Approx(1));

	Transform3D t(Basis(), Vector3(3, 0, 0));
	Transform3D r = MappingModalTool::rotate_about(t, Vector3(2, 0, 0), Vector3(0, 1, 0), 90);
	CHECK(r.origin.is_equal_approx(Vector3(2, 0, -1)));
	CHECK(r.basis.get_column(0).is_equal_approx(Vector3(0, 0, -1)));
	CHECK(MappingModalTool::rotate_about(t, Vector3(), Vector3(), 90).is_equal_approx(t));
}

} // namespace TestMappingModalTool

#endif // TOOLS_ENABLED
