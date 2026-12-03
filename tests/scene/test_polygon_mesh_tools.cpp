/**************************************************************************/
/*  test_polygon_mesh_tools.cpp                                           */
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

TEST_FORCE_LINK(test_polygon_mesh_tools)

#include "scene/resources/3d/polygon_mesh.h"

// The PolygonMesh operations behind the mapping editor's modal tools: interpolated bridges,
// bridging faces, edge and loop cuts, snapping an edge onto another, cables and sweeps.
namespace TestPolygonMeshTools {

static void add_box(const Ref<PolygonMesh> &p_mesh, const Vector3 &p_min, const Vector3 &p_max) {
	int base = p_mesh->get_vertex_count();
	for (int i = 0; i < 8; i++) {
		p_mesh->add_vertex(Vector3(i & 1 ? p_max.x : p_min.x, i & 2 ? p_max.y : p_min.y, i & 4 ? p_max.z : p_min.z));
	}
	const int quads[6][4] = { { 0, 1, 3, 2 }, { 4, 5, 7, 6 }, { 0, 1, 5, 4 }, { 2, 3, 7, 6 }, { 0, 2, 6, 4 }, { 1, 3, 7, 5 } };
	Vector3 center = (p_min + p_max) * 0.5;
	for (const auto &q : quads) {
		int f = p_mesh->add_face(Vector<int>({ base + q[0], base + q[1], base + q[2], base + q[3] }));
		if (p_mesh->get_face_normal(f).dot(p_mesh->get_face_center(f) - center) < 0) {
			p_mesh->faces[f].corners.reverse();
		}
	}
	p_mesh->changed();
}

// Box from (-1, -1, -1) to (1, 1, 1). Vertex i has x = bit 0, y = bit 1, z = bit 2.
static Ref<PolygonMesh> make_box() {
	Ref<PolygonMesh> m;
	m.instantiate();
	add_box(m, Vector3(-1, -1, -1), Vector3(1, 1, 1));
	return m;
}

// Quad in the XZ plane facing +Y: (x0, z0), (x1, z0), (x1, z1), (x0, z1).
static int add_quad(const Ref<PolygonMesh> &p_mesh, real_t p_x0, real_t p_x1, real_t p_z0, real_t p_z1) {
	int a = p_mesh->add_vertex(Vector3(p_x0, 0, p_z0));
	int b = p_mesh->add_vertex(Vector3(p_x1, 0, p_z0));
	int c = p_mesh->add_vertex(Vector3(p_x1, 0, p_z1));
	int d = p_mesh->add_vertex(Vector3(p_x0, 0, p_z1));
	return p_mesh->add_face(Vector<int>({ a, b, c, d }));
}

// Every edge has two half-edges running opposite ways.
static bool is_closed(const Ref<PolygonMesh> &p_mesh) {
	for (const Vector2i &e : p_mesh->get_edges()) {
		const LocalVector<PolygonMesh::HalfEdge> *hes = p_mesh->get_edge_half_edges(e);
		if (!hes || hes->size() != 2) {
			return false;
		}
		Vector2i a = p_mesh->get_half_edge_vertices((*hes)[0]);
		Vector2i b = p_mesh->get_half_edge_vertices((*hes)[1]);
		if (a.x != b.y || a.y != b.x) {
			return false;
		}
	}
	return !p_mesh->get_edges().is_empty();
}

static real_t volume(const Ref<PolygonMesh> &p_mesh) {
	real_t v = 0;
	for (int f = 0; f < p_mesh->get_face_count(); f++) {
		Vector<int> tris = p_mesh->triangulate_face(f);
		const LocalVector<PolygonMesh::Corner> &cs = p_mesh->faces[f].corners;
		for (int i = 0; i + 2 < tris.size(); i += 3) {
			Vector3 a = p_mesh->vertices[cs[tris[i]].vertex];
			Vector3 b = p_mesh->vertices[cs[tris[i + 1]].vertex];
			Vector3 c = p_mesh->vertices[cs[tris[i + 2]].vertex];
			v -= a.dot(b.cross(c));
		}
	}
	return v / 6.0;
}

static real_t total_area(const Ref<PolygonMesh> &p_mesh) {
	real_t a = 0;
	for (int f = 0; f < p_mesh->get_face_count(); f++) {
		a += p_mesh->get_face_area(f);
	}
	return a;
}

static int find_vertex(const Ref<PolygonMesh> &p_mesh, const Vector3 &p_position) {
	for (int i = 0; i < p_mesh->get_vertex_count(); i++) {
		if (p_mesh->get_vertex_position(i).distance_to(p_position) < 0.001) {
			return i;
		}
	}
	return -1;
}

static int find_face(const Ref<PolygonMesh> &p_mesh, const Vector3 &p_normal, const Vector3 &p_center) {
	for (int f = 0; f < p_mesh->get_face_count(); f++) {
		if (p_mesh->get_face_normal(f).is_equal_approx(p_normal) && p_mesh->get_face_center(f).is_equal_approx(p_center)) {
			return f;
		}
	}
	return -1;
}

TEST_CASE("[PolygonMesh][Tools] Interpolated bridge rows follow the bend") {
	Ref<PolygonMesh> straight;
	straight.instantiate();
	add_quad(straight, 0, 1, 0, 1); // Open edge (1, 2) at x = 1, facing +X.
	add_quad(straight, 2, 3, 0, 1); // Open edge (4, 7) at x = 2, facing -X.
	PolygonMesh::BridgeParameters parameters;
	parameters.steps = 2;
	Vector<int> new_faces;
	Vector<Vector2i> new_edges;
	CHECK(straight->bridge_edges_interpolated(Vector<Vector2i>({ Vector2i(1, 2) }), Vector<Vector2i>({ Vector2i(4, 7) }), parameters, &new_faces, &new_edges));
	CHECK(new_faces.size() == 2);
	REQUIRE(new_edges.size() == 1);
	CHECK(straight->get_edge_faces(new_edges[0]).size() == 2);
	CHECK(find_vertex(straight, Vector3(1.5, 0, 0)) >= 0);
	CHECK(total_area(straight) == doctest::Approx(3.0));

	// A bend of the full gap out of the first side moves the middle row to the cubic's midpoint:
	// x = 0.125 * 1 + 0.375 * (1 + 1 / 3 + 1) + 0.375 * (2 - 1 / 3) + 0.125 * 2 = 1.875.
	Ref<PolygonMesh> bent;
	bent.instantiate();
	add_quad(bent, 0, 1, 0, 1);
	add_quad(bent, 2, 3, 0, 1);
	parameters.from_bend = 1;
	CHECK(bent->bridge_edges_interpolated(Vector<Vector2i>({ Vector2i(1, 2) }), Vector<Vector2i>({ Vector2i(4, 7) }), parameters));
	CHECK(find_vertex(bent, Vector3(1.875, 0, 0)) >= 0);
	CHECK(find_vertex(bent, Vector3(1.5, 0, 0)) < 0);
	for (int f = 0; f < bent->get_face_count(); f++) {
		CHECK(bent->get_face_normal(f).is_equal_approx(Vector3(0, 1, 0)));
	}

	SUBCASE("Sides that share a vertex are refused") {
		Ref<PolygonMesh> m;
		m.instantiate();
		add_quad(m, 0, 1, 0, 1);
		CHECK_FALSE(m->bridge_edges_interpolated(Vector<Vector2i>({ Vector2i(0, 1) }), Vector<Vector2i>({ Vector2i(1, 2) }), PolygonMesh::BridgeParameters()));
		CHECK(m->get_face_count() == 1);
	}
}

TEST_CASE("[PolygonMesh][Tools] Bridge faces tunnels between two boxes") {
	Ref<PolygonMesh> m;
	m.instantiate();
	add_box(m, Vector3(-3, -1, -1), Vector3(-1, 1, 1));
	add_box(m, Vector3(1, -1, -1), Vector3(3, 1, 1));
	int a = find_face(m, Vector3(1, 0, 0), Vector3(-1, 0, 0));
	int b = find_face(m, Vector3(-1, 0, 0), Vector3(1, 0, 0));
	REQUIRE(a >= 0);
	REQUIRE(b >= 0);
	PolygonMesh::BridgeParameters parameters;
	parameters.steps = 2;
	Vector<int> new_faces;
	CHECK(m->bridge_faces(Vector<int>({ a, b }), parameters, &new_faces));
	CHECK(new_faces.size() == 8);
	CHECK(m->get_face_count() == 10 + 8);
	CHECK(is_closed(m));
	CHECK(volume(m) == doctest::Approx(24.0));
	for (int f : new_faces) {
		Vector3 c = m->get_face_center(f);
		Vector3 n = m->get_face_normal(f);
		CHECK(Math::is_zero_approx(n.x));
		CHECK(n.dot(Vector3(0, c.y, c.z)) > 0);
	}

	SUBCASE("A twist keeps the tunnel closed") {
		Ref<PolygonMesh> t;
		t.instantiate();
		add_box(t, Vector3(-3, -1, -1), Vector3(-1, 1, 1));
		add_box(t, Vector3(1, -1, -1), Vector3(3, 1, 1));
		PolygonMesh::BridgeParameters twisted;
		twisted.twist = 1;
		CHECK(t->bridge_faces(Vector<int>({ find_face(t, Vector3(1, 0, 0), Vector3(-1, 0, 0)), find_face(t, Vector3(-1, 0, 0), Vector3(1, 0, 0)) }), twisted));
		CHECK(is_closed(t));
	}
	SUBCASE("One region is refused without changes") {
		Ref<PolygonMesh> box = make_box();
		CHECK_FALSE(box->bridge_faces(Vector<int>({ 0 }), parameters));
		CHECK_FALSE(box->bridge_faces(Vector<int>({ 2, 4 }), parameters)); // Adjacent: one region.
		CHECK(box->get_face_count() == 6);
		CHECK(is_closed(box));
	}
}

TEST_CASE("[PolygonMesh][Tools] Cut path across faces") {
	SUBCASE("Across the top and down the back") {
		Ref<PolygonMesh> m = make_box();
		Vector<Vector2i> new_edges;
		CHECK(m->cut_path(Vector<Vector3>({ Vector3(0, 1, -1), Vector3(0, 1, 1), Vector3(0, -1, 1) }), &new_edges));
		CHECK(m->is_valid());
		CHECK(m->get_face_count() == 8);
		CHECK(m->get_vertex_count() == 11);
		CHECK(new_edges.size() == 2);
		CHECK(is_closed(m));
		CHECK(volume(m) == doctest::Approx(8.0));
	}
	SUBCASE("Through a point inside a face") {
		Ref<PolygonMesh> m = make_box();
		Vector<Vector2i> new_edges;
		CHECK(m->cut_path(Vector<Vector3>({ Vector3(0, 1, -1), Vector3(0.2, 1, 0), Vector3(0, 1, 1) }), &new_edges));
		CHECK(m->get_face_count() == 7);
		CHECK(m->get_vertex_count() == 11);
		CHECK(new_edges.size() == 2);
		CHECK(find_vertex(m, Vector3(0.2, 1, 0)) >= 0);
		CHECK(is_closed(m));
	}
	SUBCASE("A single point on an edge splits it") {
		Ref<PolygonMesh> m = make_box();
		CHECK(m->cut_path(Vector<Vector3>({ Vector3(0, 1, -1) })));
		CHECK(m->get_vertex_count() == 9);
		CHECK(m->get_face_count() == 6);
		CHECK(is_closed(m));
	}
	SUBCASE("Points that share no face change nothing") {
		Ref<PolygonMesh> m = make_box();
		CHECK_FALSE(m->cut_path(Vector<Vector3>({ Vector3(0, 1, -1), Vector3(0, -1, 1) })));
		CHECK(m->get_face_count() == 6);
	}
}

TEST_CASE("[PolygonMesh][Tools] Loop cut around a box") {
	Ref<PolygonMesh> m = make_box();
	// Edge 0 -> 1 runs along X at y = -1, z = -1.
	bool closed = false;
	Vector<Vector3> points = m->get_loop_cut_points(Vector2i(0, 1), 0.25, &closed);
	CHECK(closed);
	REQUIRE(points.size() == 4);
	for (const Vector3 &p : points) {
		CHECK(p.x == doctest::Approx(-0.5));
	}
	Vector<Vector2i> new_edges;
	CHECK(m->loop_cut(Vector2i(0, 1), 0.25, &new_edges));
	CHECK(m->get_face_count() == 10);
	CHECK(m->get_vertex_count() == 12);
	CHECK(new_edges.size() == 4);
	CHECK(is_closed(m));
	CHECK(volume(m) == doctest::Approx(8.0));
	CHECK(find_vertex(m, Vector3(-0.5, -1, -1)) >= 0);

	SUBCASE("An open strip stops at its border") {
		Ref<PolygonMesh> strip;
		strip.instantiate();
		add_quad(strip, 0, 1, 0, 1);
		add_quad(strip, 1, 2, 0, 1);
		strip->weld_vertices(Vector<int>(), 0.001);
		int a = find_vertex(strip, Vector3(0, 0, 0));
		int b = find_vertex(strip, Vector3(1, 0, 0));
		bool strip_closed = true;
		Vector<Vector3> strip_points = strip->get_loop_cut_points(Vector2i(a, b), 0.5, &strip_closed);
		CHECK_FALSE(strip_closed);
		CHECK(strip_points.size() == 2);
		CHECK(strip->loop_cut(Vector2i(a, b), 0.5));
		CHECK(strip->get_face_count() == 3);
		CHECK(total_area(strip) == doctest::Approx(2.0));
	}
}

TEST_CASE("[PolygonMesh][Tools] Snap edge to edge keeps direction") {
	Ref<PolygonMesh> m = make_box();
	// Edge 0 -> 1 runs +X at the bottom front; edge 3 -> 2 runs -X at the top front.
	CHECK(m->snap_edge_to_edge(Vector2i(0, 1), Vector2i(3, 2)));
	CHECK(m->get_vertex_position(0).is_equal_approx(Vector3(-1, 1, -1)));
	CHECK(m->get_vertex_position(1).is_equal_approx(Vector3(1, 1, -1)));
	CHECK_FALSE(m->snap_edge_to_edge(Vector2i(0, 1), Vector2i(0, 1)));
	CHECK_FALSE(m->snap_edge_to_edge(Vector2i(0, 7), Vector2i(0, 1)));
}

TEST_CASE("[PolygonMesh][Tools] Cable path and tube") {
	Vector<Vector3> two = { Vector3(0, 0, 0), Vector3(4, 0, 0) };
	CHECK(PolygonMesh::get_cable_path(two, 0, 0).size() == 2);
	Vector<Vector3> sagging = PolygonMesh::get_cable_path(two, 0, 1);
	REQUIRE(sagging.size() == 3);
	CHECK(sagging[1].is_equal_approx(Vector3(2, -1, 0)));
	Vector<Vector3> three = { Vector3(0, 0, 0), Vector3(2, 1, 0), Vector3(4, 0, 0) };
	Vector<Vector3> smooth = PolygonMesh::get_cable_path(three, 2, 0);
	REQUIRE(smooth.size() == 7);
	CHECK(smooth[0].is_equal_approx(three[0]));
	CHECK(smooth[3].is_equal_approx(three[1]));
	CHECK(smooth[6].is_equal_approx(three[2]));

	Ref<PolygonMesh> cable = PolygonMesh::create_cable(two, 0.5, 8, 0, 0, true);
	CHECK(cable->get_vertex_count() == 16);
	CHECK(cable->get_face_count() == 10);
	CHECK(is_closed(cable));
	// An octagon of circumradius r has area 2 * sqrt(2) * r^2.
	CHECK(volume(cable) == doctest::Approx(2.0 * Math::SQRT2 * 0.25 * 4.0).epsilon(0.001));
	CHECK(cable->get_smoothing_angle() == doctest::Approx(180.0));
	for (int f = 0; f < 8; f++) {
		Vector3 c = cable->get_face_center(f);
		CHECK(cable->get_face_normal(f).dot(Vector3(0, c.y, c.z)) > 0);
	}
	Ref<PolygonMesh> open = PolygonMesh::create_cable(three, 0.25, 6, 3, 0.5, false);
	CHECK(open->get_face_count() == (2 * 4) * 6);
	CHECK(open->find_open_edges().size() == 12);
	ERR_PRINT_OFF;
	CHECK(PolygonMesh::create_cable(Vector<Vector3>({ Vector3() }), 1)->get_face_count() == 0);
	ERR_PRINT_ON;
}

TEST_CASE("[PolygonMesh][Tools] Sweep a profile along a path") {
	// Unit square profile around the origin in the YZ plane, swept along a square loop in XZ.
	Vector<Vector3> profile = { Vector3(0, -0.5, -0.5), Vector3(0, 0.5, -0.5), Vector3(0, 0.5, 0.5), Vector3(0, -0.5, 0.5) };
	Vector<Vector3> loop = { Vector3(0, 0, 0), Vector3(4, 0, 0), Vector3(4, 0, 4), Vector3(0, 0, 4), Vector3(0, 0, 0) };
	Ref<PolygonMesh> ring = PolygonMesh::create_sweep(profile, loop, true);
	CHECK(ring->get_face_count() == 16);
	CHECK(ring->get_vertex_count() == 16);
	CHECK(is_closed(ring));
	// Outer 5 x 5 minus inner 3 x 3, one meter tall.
	CHECK(Math::abs(volume(ring)) == doctest::Approx(16.0));

	// An open L-shaped path: rings stay square and the corner ring lies on the bisector.
	Vector<Vector3> path = { Vector3(0, 0, 0), Vector3(4, 0, 0), Vector3(4, 0, 4) };
	Ref<PolygonMesh> elbow = PolygonMesh::create_sweep(profile, path, true);
	CHECK(elbow->get_face_count() == 8);
	CHECK(elbow->get_vertex_count() == 12);
	CHECK(elbow->find_open_edges().size() == 8);
	CHECK(find_vertex(elbow, Vector3(4.5, 0.5, -0.5)) >= 0);
	CHECK(find_vertex(elbow, Vector3(3.5, -0.5, 0.5)) >= 0);
	for (int i = 8; i < 12; i++) {
		CHECK(elbow->get_vertex_position(i).z == doctest::Approx(4.0));
	}

	// An open profile makes a strip; a tilted profile is turned onto the path.
	Vector<Vector3> line = { Vector3(0, 0, -1), Vector3(0, 0, 1) };
	Ref<PolygonMesh> strip = PolygonMesh::create_sweep(line, Vector<Vector3>({ Vector3(0, 0, 0), Vector3(0, 3, 0) }));
	CHECK(strip->get_face_count() == 1);
	CHECK(strip->get_face_area(0) == doctest::Approx(6.0));
	ERR_PRINT_OFF;
	CHECK(PolygonMesh::create_sweep(line, Vector<Vector3>({ Vector3() }))->get_face_count() == 0);
	ERR_PRINT_ON;
}

} // namespace TestPolygonMeshTools
