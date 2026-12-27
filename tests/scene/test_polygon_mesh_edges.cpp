/**************************************************************************/
/*  test_polygon_mesh_edges.cpp                                           */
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

TEST_FORCE_LINK(test_polygon_mesh_edges)

#include "scene/resources/3d/polygon_mesh.h"
#include "scene/resources/material.h"

namespace TestPolygonMeshEdges {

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

static bool normals_outward(const Ref<PolygonMesh> &p_mesh, const Vector3 &p_center) {
	for (int f = 0; f < p_mesh->get_face_count(); f++) {
		if (p_mesh->get_face_normal(f).dot(p_mesh->get_face_center(f) - p_center) <= 0) {
			return false;
		}
	}
	return true;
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

static int count_faces_with_corners(const Ref<PolygonMesh> &p_mesh, int p_corners) {
	int n = 0;
	for (int f = 0; f < p_mesh->get_face_count(); f++) {
		n += int(p_mesh->faces[f].corners.size()) == p_corners ? 1 : 0;
	}
	return n;
}

TEST_CASE("[PolygonMesh][Edges] Test box is closed with outward normals") {
	Ref<PolygonMesh> m = make_box();
	CHECK(m->is_valid());
	CHECK(is_closed(m));
	CHECK(normals_outward(m, Vector3()));
	CHECK(volume(m) == doctest::Approx(8.0));
}

TEST_CASE("[PolygonMesh][Edges] Weld coincident vertices of two stacked boxes") {
	Ref<PolygonMesh> m;
	m.instantiate();
	add_box(m, Vector3(-1, -1, -1), Vector3(1, 1, 1));
	add_box(m, Vector3(-1, 1, -1), Vector3(1, 3, 1));
	REQUIRE(m->get_vertex_count() == 16);
	REQUIRE(m->get_face_count() == 12);

	CHECK(m->weld_vertices(Vector<int>(), 0.01) == 8);
	CHECK(m->is_valid());
	CHECK(m->get_vertex_count() == 12);
	// The two touching faces enclosed nothing and are gone.
	CHECK(m->get_face_count() == 10);
	CHECK(is_closed(m));
	CHECK(normals_outward(m, Vector3(0, 1, 0)));
	CHECK(volume(m) == doctest::Approx(16.0));

	// Nothing else is close enough.
	CHECK(m->weld_vertices(Vector<int>(), 0.01) == 0);
}

TEST_CASE("[PolygonMesh][Edges] Merge the top of a box to its center") {
	Ref<PolygonMesh> m = make_box();
	int v = m->merge_vertices(Vector<int>({ 2, 3, 6, 7 }), PolygonMesh::MERGE_TARGET_CENTER);
	REQUIRE(v >= 0);
	CHECK(m->is_valid());
	CHECK(m->get_vertex_position(v).is_equal_approx(Vector3(0, 1, 0)));
	CHECK(m->get_vertex_count() == 5);
	// The top face collapsed; the sides became triangles of a pyramid.
	CHECK(m->get_face_count() == 5);
	CHECK(count_faces_with_corners(m, 3) == 4);
	CHECK(is_closed(m));
	CHECK(normals_outward(m, Vector3(0, -0.5, 0)));
	CHECK(volume(m) == doctest::Approx(8.0 / 3.0));
}

TEST_CASE("[PolygonMesh][Edges] Connect vertices splits a quad into two") {
	Ref<PolygonMesh> m;
	m.instantiate();
	add_quad(m, 0, 1, 0, 1);
	CHECK_FALSE(m->connect_vertices(0, 1)); // Already an edge.
	CHECK(m->connect_vertices(0, 2));
	CHECK(m->is_valid());
	CHECK(m->get_face_count() == 2);
	CHECK(m->get_vertex_count() == 4);
	CHECK(count_faces_with_corners(m, 3) == 2);
	CHECK(m->has_edge(Vector2i(0, 2)));
	CHECK(m->get_edge_faces(Vector2i(0, 2)).size() == 2);
	for (int f = 0; f < 2; f++) {
		CHECK(m->get_face_normal(f).is_equal_approx(Vector3(0, 1, 0)));
		CHECK(m->get_face_area(f) == doctest::Approx(0.5));
	}

	Ref<PolygonMesh> list;
	list.instantiate();
	add_quad(list, 0, 1, 0, 1);
	CHECK(list->connect_vertex_list(Vector<int>({ 1, 3 })) == 1);
	CHECK(list->get_face_count() == 2);
}

TEST_CASE("[PolygonMesh][Edges] Dissolve vertices") {
	SUBCASE("Vertex in the middle of an edge") {
		Ref<PolygonMesh> m = make_box();
		int v = m->split_edge(Vector2i(2, 3));
		REQUIRE(v == 8);
		m->dissolve_vertices(Vector<int>({ v }));
		CHECK(m->is_valid());
		CHECK(m->get_vertex_count() == 8);
		CHECK(m->get_face_count() == 6);
		CHECK(count_faces_with_corners(m, 4) == 6);
		CHECK(is_closed(m));
		CHECK(volume(m) == doctest::Approx(8.0));
	}
	SUBCASE("Box corner merges its three faces") {
		Ref<PolygonMesh> m = make_box();
		m->dissolve_vertices(Vector<int>({ 7 }));
		CHECK(m->is_valid());
		CHECK(m->get_vertex_count() == 7);
		CHECK(m->get_face_count() == 4);
		CHECK(count_faces_with_corners(m, 6) == 1);
		CHECK(find_vertex(m, Vector3(1, 1, 1)) == -1);
		CHECK(is_closed(m));
	}
}

TEST_CASE("[PolygonMesh][Edges] Split a shared edge") {
	Ref<PolygonMesh> m = make_box();
	Vector<int> faces_before = m->get_edge_faces(Vector2i(2, 3));
	REQUIRE(faces_before.size() == 2);
	int v = m->split_edge(Vector2i(2, 3), 0.25);
	REQUIRE(v == 8);
	CHECK(m->get_vertex_position(v).is_equal_approx(Vector3(-0.5, 1, -1)));
	for (int f : faces_before) {
		CHECK(m->faces[f].corners.size() == 5);
		CHECK(m->find_corner(f, v) >= 0);
	}
	CHECK_FALSE(m->has_edge(Vector2i(2, 3)));
	CHECK(m->get_edge_faces(Vector2i(2, v)).size() == 2);
	CHECK(m->get_edge_faces(Vector2i(3, v)).size() == 2);
	CHECK(is_closed(m));
	CHECK(volume(m) == doctest::Approx(8.0));

	Ref<PolygonMesh> multi = make_box();
	Vector<int> cuts = multi->split_edges(Vector<Vector2i>({ Vector2i(0, 1) }), 3);
	REQUIRE(cuts.size() == 3);
	CHECK(multi->get_vertex_position(cuts[0]).is_equal_approx(Vector3(-0.5, -1, -1)));
	CHECK(multi->get_vertex_position(cuts[1]).is_equal_approx(Vector3(0, -1, -1)));
	CHECK(multi->get_vertex_position(cuts[2]).is_equal_approx(Vector3(0.5, -1, -1)));
	CHECK(is_closed(multi));
}

TEST_CASE("[PolygonMesh][Edges] Connect edges cuts a ring around a box") {
	Ref<PolygonMesh> m = make_box();
	// The four edges along X form a ring through the faces at z = -1, y = 1, z = 1 and y = -1.
	Vector<Vector2i> ring({ Vector2i(0, 1), Vector2i(2, 3), Vector2i(4, 5), Vector2i(6, 7) });
	Vector<Vector2i> new_edges;
	CHECK(m->connect_edges(ring, &new_edges));
	CHECK(m->is_valid());
	CHECK(new_edges.size() == 4);
	CHECK(m->get_vertex_count() == 12);
	CHECK(m->get_face_count() == 10);
	CHECK(count_faces_with_corners(m, 4) == 10);
	for (const Vector2i &e : new_edges) {
		CHECK(m->get_vertex_position(e.x).x == doctest::Approx(0.0));
		CHECK(m->get_vertex_position(e.y).x == doctest::Approx(0.0));
		CHECK(m->get_edge_faces(e).size() == 2);
	}
	CHECK(is_closed(m));
	CHECK(normals_outward(m, Vector3()));
	CHECK(volume(m) == doctest::Approx(8.0));
}

TEST_CASE("[PolygonMesh][Edges] Collapse an edge") {
	Ref<PolygonMesh> m = make_box();
	m->collapse_edges(Vector<Vector2i>({ Vector2i(2, 3) }));
	CHECK(m->is_valid());
	CHECK(m->get_vertex_count() == 7);
	CHECK(m->get_face_count() == 6);
	CHECK(count_faces_with_corners(m, 3) == 2);
	CHECK(find_vertex(m, Vector3(0, 1, -1)) >= 0);
	CHECK(is_closed(m));
	CHECK(normals_outward(m, Vector3()));
}

TEST_CASE("[PolygonMesh][Edges] Dissolve edges") {
	SUBCASE("Two coplanar quads become one") {
		Ref<PolygonMesh> m;
		m.instantiate();
		for (int i = 0; i < 3; i++) {
			m->add_vertex(Vector3(i, 0, 0));
		}
		for (int i = 0; i < 3; i++) {
			m->add_vertex(Vector3(i, 0, 1));
		}
		m->add_face(Vector<int>({ 0, 1, 4, 3 }));
		m->add_face(Vector<int>({ 1, 2, 5, 4 }));
		REQUIRE(m->get_face_normal(0).is_equal_approx(Vector3(0, 1, 0)));
		m->dissolve_edges(Vector<Vector2i>({ Vector2i(1, 4) }));
		CHECK(m->is_valid());
		CHECK(m->get_face_count() == 1);
		// The edge's ends were left between collinear edges and were removed.
		CHECK(m->faces[0].corners.size() == 4);
		CHECK(m->get_vertex_count() == 4);
		CHECK(m->get_face_area(0) == doctest::Approx(2.0));
		CHECK(m->get_face_normal(0).is_equal_approx(Vector3(0, 1, 0)));
	}
	SUBCASE("Box edge") {
		Ref<PolygonMesh> m = make_box();
		m->dissolve_edges(Vector<Vector2i>({ Vector2i(2, 3) }));
		CHECK(m->is_valid());
		CHECK(m->get_face_count() == 5);
		CHECK(m->get_vertex_count() == 8);
		CHECK(count_faces_with_corners(m, 6) == 1);
		CHECK_FALSE(m->has_edge(Vector2i(2, 3)));
		CHECK(is_closed(m));
	}
}

TEST_CASE("[PolygonMesh][Edges] Bevel one box edge") {
	const real_t d = 0.25;
	SUBCASE("One segment") {
		Ref<PolygonMesh> m = make_box();
		Vector<int> new_faces;
		CHECK(m->bevel_edges(Vector<Vector2i>({ Vector2i(2, 3) }), d, 1, PolygonMesh::BEVEL_SHAPE_LINEAR, &new_faces));
		CHECK(m->is_valid());
		CHECK(m->get_face_count() == 7);
		CHECK(m->get_vertex_count() == 10);
		REQUIRE(new_faces.size() == 1);
		CHECK(m->get_face_normal(new_faces[0]).is_equal_approx(Vector3(0, 1, -1).normalized()));
		CHECK(m->get_face_area(new_faces[0]) == doctest::Approx(2.0 * d * Math::SQRT2));
		// The end faces gained the chamfer corner.
		CHECK(count_faces_with_corners(m, 5) == 2);
		CHECK(find_vertex(m, Vector3(-1, 1 - d, -1)) >= 0);
		CHECK(find_vertex(m, Vector3(1, 1, -1 + d)) >= 0);
		CHECK(find_vertex(m, Vector3(1, 1, -1)) == -1);
		CHECK(is_closed(m));
		CHECK(normals_outward(m, Vector3()));
		CHECK(volume(m) == doctest::Approx(8.0 - d * d));
	}
	SUBCASE("Width measured across the bevel") {
		Ref<PolygonMesh> m = make_box();
		Vector<int> new_faces;
		REQUIRE(m->bevel_edges(Vector<Vector2i>({ Vector2i(2, 3) }), d, 1, PolygonMesh::BEVEL_SHAPE_LINEAR, &new_faces, true));
		REQUIRE(new_faces.size() == 1);
		CHECK(m->get_face_area(new_faces[0]) == doctest::Approx(2.0 * d));
		CHECK(find_vertex(m, Vector3(-1, 1 - d / Math::SQRT2, -1)) >= 0);
		CHECK(is_closed(m));
	}
	SUBCASE("Three round segments") {
		Ref<PolygonMesh> m = make_box();
		Vector<int> new_faces;
		CHECK(m->bevel_edges(Vector<Vector2i>({ Vector2i(2, 3) }), d, 3, PolygonMesh::BEVEL_SHAPE_ROUND, &new_faces));
		CHECK(m->is_valid());
		CHECK(new_faces.size() == 3);
		CHECK(m->get_face_count() == 9);
		CHECK(m->get_vertex_count() == 14);
		CHECK(count_faces_with_corners(m, 7) == 2);
		// Every vertex of the strip lies on the rounding cylinder.
		for (int f : new_faces) {
			for (const PolygonMesh::Corner &c : m->faces[f].corners) {
				Vector3 p = m->get_vertex_position(c.vertex);
				CHECK(Vector2(p.y - (1 - d), p.z - (-1 + d)).length() == doctest::Approx(d));
			}
		}
		CHECK(is_closed(m));
		CHECK(normals_outward(m, Vector3()));
		// Three segments of 30 degrees keep 3/4 of the corner square.
		CHECK(volume(m) == doctest::Approx(8.0 - 0.5 * d * d));
	}
	SUBCASE("Three linear segments") {
		Ref<PolygonMesh> m = make_box();
		CHECK(m->bevel_edges(Vector<Vector2i>({ Vector2i(2, 3) }), d, 3, PolygonMesh::BEVEL_SHAPE_LINEAR));
		CHECK(m->get_face_count() == 9);
		CHECK(is_closed(m));
		CHECK(volume(m) == doctest::Approx(8.0 - d * d));
	}
}

TEST_CASE("[PolygonMesh][Edges] Bevel loops and every edge of a box") {
	const real_t d = 0.2;
	SUBCASE("Top loop") {
		Ref<PolygonMesh> m = make_box();
		Vector<Vector2i> top({ Vector2i(2, 3), Vector2i(3, 7), Vector2i(6, 7), Vector2i(2, 6) });
		CHECK(m->bevel_edges(top, d, 1));
		CHECK(m->get_face_count() == 10);
		CHECK(m->get_vertex_count() == 12);
		CHECK(find_vertex(m, Vector3(1 - d, 1, 1 - d)) >= 0);
		CHECK(find_vertex(m, Vector3(1, 1 - d, 1)) >= 0);
		CHECK(is_closed(m));
		CHECK(normals_outward(m, Vector3()));
	}
	SUBCASE("All edges, chamfered") {
		Ref<PolygonMesh> m = make_box();
		CHECK(m->bevel_edges(m->get_edges(), d, 1));
		// 6 inset faces, 12 strips and 8 corner triangles.
		CHECK(m->get_face_count() == 26);
		CHECK(m->get_vertex_count() == 24);
		CHECK(count_faces_with_corners(m, 3) == 8);
		CHECK(is_closed(m));
		CHECK(normals_outward(m, Vector3()));
	}
	SUBCASE("All edges, rounded") {
		Ref<PolygonMesh> m = make_box();
		CHECK(m->bevel_edges(m->get_edges(), d, 2, PolygonMesh::BEVEL_SHAPE_ROUND));
		// 6 inset faces, 24 strip rows and a fan of six triangles at each corner.
		CHECK(m->get_face_count() == 78);
		CHECK(m->get_vertex_count() == 56);
		CHECK(is_closed(m));
		CHECK(normals_outward(m, Vector3()));
		// Corner fan centers lie on the corner sphere.
		CHECK(find_vertex(m, Vector3(1, 1, 1) - Vector3(d, d, d) + Vector3(1, 1, 1).normalized() * d) >= 0);
	}
}

TEST_CASE("[PolygonMesh][Edges] A bevel corner cap takes the material of the strips around it") {
	// s&box PolygonMesh.Bevel.cs gives the face that fills a bevel vertex the material of the bevel face beside it.
	Ref<PolygonMesh> m = make_box();
	Vector<Ref<Material>> materials;
	for (int f = 0; f < m->get_face_count(); f++) {
		Ref<StandardMaterial3D> material;
		material.instantiate();
		materials.push_back(material);
		m->set_face_material(Vector<int>({ f }), material);
	}
	REQUIRE(m->bevel_edges(m->get_edges(), 0.2, 1));
	int caps = 0;
	for (int f = 0; f < m->get_face_count(); f++) {
		if (m->faces[f].corners.size() != 3) {
			continue;
		}
		caps++;
		// The strips beside the cap share an edge with it; the cap has the material of one of them.
		HashSet<int> beside;
		for (int g = 0; g < m->get_face_count(); g++) {
			int shared = 0;
			for (const PolygonMesh::Corner &c : m->faces[g].corners) {
				for (const PolygonMesh::Corner &d : m->faces[f].corners) {
					shared += c.vertex == d.vertex ? 1 : 0;
				}
			}
			if (g != f && shared == 2 && m->faces[g].corners.size() == 4) {
				beside.insert(m->faces[g].material);
			}
		}
		CHECK_MESSAGE(beside.has(m->faces[f].material), "corner cap ", f);
	}
	CHECK(caps == 8);
}

TEST_CASE("[PolygonMesh][Edges] Bevel a box corner") {
	Ref<PolygonMesh> m = make_box();
	Vector<int> new_vertices;
	CHECK(m->bevel_vertices(Vector<int>({ 7 }), 0.5, &new_vertices));
	CHECK(new_vertices.size() == 3);
	CHECK(m->get_vertex_count() == 10);
	CHECK(m->get_face_count() == 7);
	CHECK(count_faces_with_corners(m, 3) == 1);
	CHECK(find_vertex(m, Vector3(1, 1, 0.5)) >= 0);
	CHECK(is_closed(m));
	CHECK(normals_outward(m, Vector3()));
}

TEST_CASE("[PolygonMesh][Edges] Bridge open edges of two quads") {
	Ref<PolygonMesh> m;
	m.instantiate();
	add_quad(m, 0, 1, 0, 1); // Vertices 0-3, open edge (1, 2) at x = 1.
	add_quad(m, 2, 3, 0, 1); // Vertices 4-7, open edge (4, 7) at x = 2.
	Vector<int> new_faces;
	CHECK(m->bridge_edges(Vector<Vector2i>({ Vector2i(1, 2) }), Vector<Vector2i>({ Vector2i(4, 7) }), 1, &new_faces));
	CHECK(m->is_valid());
	REQUIRE(new_faces.size() == 1);
	CHECK(m->get_face_count() == 3);
	CHECK(m->get_vertex_count() == 8);
	CHECK(m->get_face_normal(new_faces[0]).is_equal_approx(Vector3(0, 1, 0)));
	CHECK(m->get_face_area(new_faces[0]) == doctest::Approx(1.0));
	CHECK(m->get_edge_faces(Vector2i(1, 2)).size() == 2);
	CHECK(m->get_edge_faces(Vector2i(4, 7)).size() == 2);

	Ref<PolygonMesh> steps;
	steps.instantiate();
	add_quad(steps, 0, 1, 0, 1);
	add_quad(steps, 2, 3, 0, 1);
	CHECK(steps->bridge_edges(Vector<Vector2i>({ Vector2i(1, 2) }), Vector<Vector2i>({ Vector2i(4, 7) }), 2));
	CHECK(steps->get_face_count() == 4);
	CHECK(steps->get_vertex_count() == 10);
	CHECK(find_vertex(steps, Vector3(1.5, 0, 0)) >= 0);
	for (int f = 0; f < steps->get_face_count(); f++) {
		CHECK(steps->get_face_normal(f).is_equal_approx(Vector3(0, 1, 0)));
	}
	CHECK(total_area(steps) == doctest::Approx(3.0));
}

TEST_CASE("[PolygonMesh][Edges] Extend and extrude open edges of a quad") {
	Ref<PolygonMesh> m;
	m.instantiate();
	add_quad(m, 0, 1, 0, 1);
	Vector<Vector2i> new_edges;
	CHECK(m->extend_edges(Vector<Vector2i>({ Vector2i(1, 2) }), 0.5, &new_edges));
	CHECK(m->is_valid());
	REQUIRE(new_edges.size() == 1);
	CHECK(m->get_face_count() == 2);
	CHECK(m->get_vertex_count() == 6);
	CHECK(m->get_vertex_position(new_edges[0].x).x == doctest::Approx(1.5));
	CHECK(m->get_vertex_position(new_edges[0].y).x == doctest::Approx(1.5));
	CHECK(m->get_face_normal(1).is_equal_approx(Vector3(0, 1, 0)));
	CHECK(m->get_face_area(1) == doctest::Approx(0.5));
	CHECK(m->get_edge_faces(Vector2i(1, 2)).size() == 2);
	// The texture continues across the old edge.
	for (int v : { 1, 2 }) {
		CHECK(m->faces[0].corners[m->find_corner(0, v)].uv.is_equal_approx(m->faces[1].corners[m->find_corner(1, v)].uv));
	}

	Ref<PolygonMesh> e;
	e.instantiate();
	add_quad(e, 0, 1, 0, 1);
	CHECK(e->extrude_edges(Vector<Vector2i>({ Vector2i(1, 2) }), Vector3(0, 1, 0)));
	CHECK(e->get_face_count() == 2);
	CHECK(find_vertex(e, Vector3(1, 1, 0)) >= 0);
	CHECK(find_vertex(e, Vector3(1, 1, 1)) >= 0);
	// The wall continues the floor's winding, so its front faces back over the floor.
	CHECK(e->get_face_normal(1).is_equal_approx(Vector3(-1, 0, 0)));
}

TEST_CASE("[PolygonMesh][Edges] Merging keeps a double-sided card") {
	// Two faces on the same four vertices, back to back, from before the merge: collapsing one
	// edge turns both into triangles, and they stay (only pairs the merge creates are removed).
	Ref<PolygonMesh> m;
	m.instantiate();
	int a = m->add_vertex(Vector3(0, 0, 0));
	int b = m->add_vertex(Vector3(0, 0, 1));
	int c = m->add_vertex(Vector3(1, 0, 1));
	int d = m->add_vertex(Vector3(1, 0, 0));
	m->add_face(Vector<int>({ a, b, c, d }));
	m->add_face(Vector<int>({ d, c, b, a }));
	REQUIRE(m->get_face_count() == 2);
	CHECK(m->merge_vertices(Vector<int>({ a, b })) >= 0);
	CHECK(m->get_face_count() == 2);
	CHECK(m->get_vertex_count() == 3);
	CHECK(m->get_face_vertices(0).size() == 3);
	CHECK(m->get_face_vertices(1).size() == 3);
}

TEST_CASE("[PolygonMesh][Edges] Extruding a reflex border corner goes outward") {
	// An L-shaped open face. Its inner corner at (1, 0, 1) is reflex: the bisector of its two
	// edges points into the face, so the new vertex must go the other way, into the notch.
	Ref<PolygonMesh> m;
	m.instantiate();
	Vector<int> loop;
	for (const Vector3 &p : { Vector3(0, 0, 0), Vector3(2, 0, 0), Vector3(2, 0, 1), Vector3(1, 0, 1), Vector3(1, 0, 2), Vector3(0, 0, 2) }) {
		loop.push_back(m->add_vertex(p));
	}
	int f = m->add_face(loop);
	if (m->get_face_normal(f).y < 0) {
		m->flip_faces(Vector<int>({ f }));
	}
	Vector<int> created;
	CHECK(m->extrude_vertices(Vector<int>({ loop[3] }), 0.5, 0.25, &created));
	CHECK(m->is_valid());
	CHECK(m->get_face_count() == 2);
	bool outward = false;
	bool inward = false;
	for (int v : created) {
		const Vector3 p = m->get_vertex_position(v);
		outward = outward || (p.x > 1.2 && p.z > 1.2);
		inward = inward || (p.x < 0.9 && p.z < 0.9);
	}
	CHECK(outward);
	CHECK_FALSE(inward);
}

TEST_CASE("[PolygonMesh][Edges] Merge two open edges") {
	Ref<PolygonMesh> m;
	m.instantiate();
	add_quad(m, 0, 1, 0, 1);
	add_quad(m, 1.1, 2.1, 0, 1);
	CHECK(m->merge_edges(Vector2i(1, 2), Vector2i(4, 7)));
	CHECK(m->is_valid());
	CHECK(m->get_vertex_count() == 6);
	CHECK(m->get_face_count() == 2);
	int a = find_vertex(m, Vector3(1.05, 0, 0));
	int b = find_vertex(m, Vector3(1.05, 0, 1));
	REQUIRE(a >= 0);
	REQUIRE(b >= 0);
	CHECK(m->get_edge_faces(Vector2i(a, b)).size() == 2);
	CHECK(m->find_open_edges().size() == 6);
}

TEST_CASE("[PolygonMesh][Edges] Fill the hole left by a removed box face") {
	Ref<PolygonMesh> m = make_box();
	int top = -1;
	for (int f = 0; f < m->get_face_count(); f++) {
		if (m->get_face_normal(f).is_equal_approx(Vector3(0, 1, 0))) {
			top = f;
		}
	}
	REQUIRE(top >= 0);
	m->remove_faces(Vector<int>({ top }));
	CHECK_FALSE(is_closed(m));
	CHECK(m->find_open_edges().size() == 4);
	int f = m->fill_hole(Vector2i(2, 3));
	REQUIRE(f >= 0);
	CHECK(m->is_valid());
	CHECK(m->get_face_count() == 6);
	CHECK(m->faces[f].corners.size() == 4);
	CHECK(m->get_face_normal(f).is_equal_approx(Vector3(0, 1, 0)));
	CHECK(is_closed(m));
	CHECK(volume(m) == doctest::Approx(8.0));
	CHECK(m->fill_hole(Vector2i(2, 3)) == -1); // No longer open.
}

TEST_CASE("[PolygonMesh][Edges] Arch an open edge") {
	Ref<PolygonMesh> m;
	m.instantiate();
	add_quad(m, 0, 2, 0, 1); // Open edge (2, 3) along z = 1; outward is +Z.
	CHECK(m->arch_edges(Vector<Vector2i>({ Vector2i(2, 3) }), 0.5, 4));
	CHECK(m->is_valid());
	CHECK(m->get_vertex_count() == 7);
	CHECK(m->faces[0].corners.size() == 7);
	// The middle of the arch is p_height out from the edge, in the face plane.
	CHECK(find_vertex(m, Vector3(1, 0, 1.5)) >= 0);
	for (int i = 4; i < 7; i++) {
		Vector3 p = m->get_vertex_position(i);
		CHECK(p.y == doctest::Approx(0.0));
		CHECK(p.z > 1.0);
	}
	CHECK(m->get_face_normal(0).is_equal_approx(Vector3(0, 1, 0)));
	CHECK(m->get_face_area(0) > 2.0);

	// Edges between two faces are left alone.
	Ref<PolygonMesh> box = make_box();
	CHECK_FALSE(box->arch_edges(Vector<Vector2i>({ Vector2i(2, 3) }), 0.5, 4));
}

TEST_CASE("[PolygonMesh][Edges] Cut a face with a polyline") {
	SUBCASE("Edge to edge through an interior point") {
		Ref<PolygonMesh> m;
		m.instantiate();
		add_quad(m, 0, 2, 0, 2);
		Vector<Vector2i> new_edges;
		CHECK(m->cut_face(0, Vector<Vector3>({ Vector3(1, 0, 0), Vector3(1.2, 0, 1), Vector3(1, 0, 2) }), &new_edges));
		CHECK(m->is_valid());
		CHECK(m->get_face_count() == 2);
		CHECK(m->get_vertex_count() == 7);
		CHECK(new_edges.size() == 2);
		for (const Vector2i &e : new_edges) {
			CHECK(m->get_edge_faces(e).size() == 2);
		}
		CHECK(total_area(m) == doctest::Approx(4.0));
		CHECK(m->get_face_normal(0).is_equal_approx(Vector3(0, 1, 0)));
		CHECK(m->get_face_normal(1).is_equal_approx(Vector3(0, 1, 0)));
	}
	SUBCASE("Corner to edge") {
		Ref<PolygonMesh> m;
		m.instantiate();
		add_quad(m, 0, 2, 0, 2);
		CHECK(m->cut_face(0, Vector<Vector3>({ Vector3(0, 0, 0), Vector3(2, 0, 1) })));
		CHECK(m->get_face_count() == 2);
		CHECK(m->get_vertex_count() == 5);
		CHECK(count_faces_with_corners(m, 3) == 1);
		CHECK(total_area(m) == doctest::Approx(4.0));
	}
	SUBCASE("Points outside the face change nothing") {
		Ref<PolygonMesh> m;
		m.instantiate();
		add_quad(m, 0, 2, 0, 2);
		CHECK_FALSE(m->cut_face(0, Vector<Vector3>({ Vector3(1, 0, 0), Vector3(5, 0, 5) })));
		CHECK(m->get_face_count() == 1);
		CHECK(m->get_vertex_count() == 4);
	}
}

// Two 1 m quads side by side on y = 0: x in [0, 1] and [1, 2], z in [0, 1]. Vertices 0..5 are
// (0,0), (1,0), (2,0), (0,1), (1,1), (2,1) as (x, z); both faces face +Y.
static Ref<PolygonMesh> make_strip() {
	Ref<PolygonMesh> m;
	m.instantiate();
	int v[6];
	for (int i = 0; i < 6; i++) {
		v[i] = m->add_vertex(Vector3(i % 3, 0, i / 3));
	}
	m->add_face(Vector<int>({ v[0], v[1], v[4], v[3] }));
	m->add_face(Vector<int>({ v[1], v[2], v[5], v[4] }));
	if (m->get_face_normal(0).y < 0) {
		for (PolygonMesh::Face &f : m->faces) {
			f.corners.reverse();
		}
	}
	m->changed();
	return m;
}

TEST_CASE("[PolygonMesh][Edges] Connect vertex path checks its input") {
	Ref<PolygonMesh> m = make_strip();
	CHECK(m->can_connect_vertex_path(Vector<int>()) == PolygonMesh::CONNECT_INVALID_VERTICES);
	CHECK(m->can_connect_vertex_path(Vector<int>({ 0 })) == PolygonMesh::CONNECT_INVALID_VERTICES);
	CHECK(m->can_connect_vertex_path(Vector<int>({ 0, 0 })) == PolygonMesh::CONNECT_INVALID_VERTICES);
	CHECK(m->can_connect_vertex_path(Vector<int>({ 0, 99 })) == PolygonMesh::CONNECT_INVALID_VERTICES);
	CHECK(m->can_connect_vertex_path(Vector<int>({ -1, 1 })) == PolygonMesh::CONNECT_INVALID_VERTICES);
	// Already joined by an edge.
	CHECK(m->can_connect_vertex_path(Vector<int>({ 0, 1 })) == PolygonMesh::CONNECT_ALREADY_CONNECTED);
	CHECK(m->can_connect_vertex_path(Vector<int>({ 0, 1, 2 })) == PolygonMesh::CONNECT_ALREADY_CONNECTED);
	CHECK_FALSE(m->connect_vertex_path(Vector<int>({ 0, 1 })));
	CHECK(m->get_face_count() == 2);
	// Checking changes nothing.
	CHECK(m->can_connect_vertex_path(Vector<int>({ 0, 4 })) == PolygonMesh::CONNECT_SUCCESS);
	CHECK(m->get_face_count() == 2);
	CHECK(m->get_vertex_count() == 6);

	// Meshes with no common face have no path.
	Ref<PolygonMesh> apart;
	apart.instantiate();
	add_quad(apart, 0, 1, 0, 1);
	add_quad(apart, 5, 6, 5, 6);
	CHECK(apart->can_connect_vertex_path(Vector<int>({ 0, 6 })) == PolygonMesh::CONNECT_NO_SHARED_FACE);
	CHECK_FALSE(apart->connect_vertex_path(Vector<int>({ 0, 6 })));
	CHECK(apart->get_face_count() == 2);
}

TEST_CASE("[PolygonMesh][Edges] Connect vertex path cuts across several faces") {
	Ref<PolygonMesh> m = make_strip();
	// (0,0) to (2,1) passes through the middle of the shared edge at (1, 0.5).
	REQUIRE(m->can_connect_vertex_path(Vector<int>({ 0, 5 })) == PolygonMesh::CONNECT_SUCCESS);
	CHECK(m->connect_vertex_path(Vector<int>({ 0, 5 })));
	CHECK(m->is_valid());
	CHECK(m->get_vertex_count() == 7);
	CHECK(m->get_face_count() == 4);
	int mid = 6;
	CHECK(m->get_vertex_position(mid).is_equal_approx(Vector3(1, 0, 0.5)));
	CHECK(m->has_edge(PolygonMesh::make_edge(0, mid)));
	CHECK(m->has_edge(PolygonMesh::make_edge(mid, 5)));
	// The shared edge was split in two, so both faces use the new vertex.
	CHECK(m->get_vertex_faces(mid).size() == 4);
	CHECK(total_area(m) == doctest::Approx(2.0));
	for (int f = 0; f < m->get_face_count(); f++) {
		CHECK(m->get_face_normal(f).is_equal_approx(Vector3(0, 1, 0)));
	}
	// The same path again has nothing left to create.
	CHECK(m->can_connect_vertex_path(Vector<int>({ 0, 5 })) == PolygonMesh::CONNECT_ALREADY_CONNECTED);
	CHECK_FALSE(m->connect_vertex_path(Vector<int>({ 0, 5 })));
	CHECK(m->get_face_count() == 4);
}

TEST_CASE("[PolygonMesh][Edges] Connect vertex path through a corner vertex") {
	Ref<PolygonMesh> m = make_strip();
	// (0,0) -> (2,0) runs along the existing edges through (1,0), so there is nothing to cut.
	CHECK(m->can_connect_vertex_path(Vector<int>({ 0, 2 })) == PolygonMesh::CONNECT_ALREADY_CONNECTED);
	// A path through three vertices cuts each leg: (0,1) -> (1,0) -> (2,1) is a V of two diagonals.
	CHECK(m->connect_vertex_path(Vector<int>({ 3, 1, 5 })));
	CHECK(m->is_valid());
	CHECK(m->get_face_count() == 4);
	CHECK(m->get_vertex_count() == 6);
	CHECK(m->has_edge(PolygonMesh::make_edge(3, 1)));
	CHECK(m->has_edge(PolygonMesh::make_edge(1, 5)));
}

TEST_CASE("[PolygonMesh][Edges] Connect vertex path closes a loop only when the open path adds nothing") {
	Ref<PolygonMesh> m = make_strip();
	// 0 -> 1 -> 4 already exist as edges, so the closing leg 4 -> 0 is the one that gets cut.
	REQUIRE(m->can_connect_vertex_path(Vector<int>({ 0, 1, 4 })) == PolygonMesh::CONNECT_SUCCESS);
	CHECK(m->connect_vertex_path(Vector<int>({ 0, 1, 4 })));
	CHECK(m->has_edge(PolygonMesh::make_edge(0, 4)));
	CHECK(m->get_face_count() == 3);
	CHECK(m->can_connect_vertex_path(Vector<int>({ 0, 1, 4 })) == PolygonMesh::CONNECT_ALREADY_CONNECTED);
}

TEST_CASE("[PolygonMesh][Edges] Connect vertex path bends over a fold between faces") {
	// A floor quad (y = 0, x in [0, 4], facing up) and a wall quad rising from its x = 4 edge, facing back over the floor. The wall's top edge
	// gets a vertex at z = 0.5 so there is a target in the middle of the wall.
	Ref<PolygonMesh> m;
	m.instantiate();
	int a = m->add_vertex(Vector3(0, 0, 0));
	int b = m->add_vertex(Vector3(4, 0, 0));
	int c = m->add_vertex(Vector3(4, 0, 1));
	int d = m->add_vertex(Vector3(0, 0, 1));
	int e = m->add_vertex(Vector3(4, 1, 0));
	int f = m->add_vertex(Vector3(4, 1, 1));
	int floor_face = m->add_face(Vector<int>({ a, b, c, d }));
	int wall_face = m->add_face(Vector<int>({ b, e, f, c }));
	if (m->get_face_normal(floor_face).y < 0) {
		m->faces[floor_face].corners.reverse();
	}
	if (m->get_face_normal(wall_face).x > 0) {
		m->faces[wall_face].corners.reverse();
	}
	m->changed();
	int target = m->split_edge(Vector2i(e, f));
	REQUIRE(target >= 0);
	REQUIRE(m->get_vertex_position(target).is_equal_approx(Vector3(4, 1, 0.5)));

	REQUIRE(m->can_connect_vertex_path(Vector<int>({ a, target })) == PolygonMesh::CONNECT_SUCCESS);
	CHECK(m->connect_vertex_path(Vector<int>({ a, target })));
	CHECK(m->is_valid());
	// The cut meets the fold at (1, 0, 0.5) and carries on up the wall.
	int crossing = -1;
	for (int v = 0; v < m->get_vertex_count(); v++) {
		if (m->get_vertex_position(v).is_equal_approx(Vector3(4, 0, 0.5))) {
			crossing = v;
		}
	}
	REQUIRE(crossing >= 0);
	CHECK(m->has_edge(PolygonMesh::make_edge(a, crossing)));
	CHECK(m->has_edge(PolygonMesh::make_edge(crossing, target)));
	CHECK(m->get_face_count() == 4);
	for (int fi = 0; fi < m->get_face_count(); fi++) {
		Vector3 n = m->get_face_normal(fi);
		CHECK((n.is_equal_approx(Vector3(0, 1, 0)) || n.is_equal_approx(Vector3(-1, 0, 0))));
	}
}

TEST_CASE("[PolygonMesh][Export] OBJ export writes polygons, uvs, normals and materials") {
	Ref<PolygonMesh> m = make_box();
	String obj = m->to_obj("My Box");
	CHECK(obj.contains("o My_Box\n"));
	CHECK(obj.count("\nv ") == 8);
	CHECK(obj.count("\nvt ") == 24);
	CHECK(obj.count("\nvn ") == 6);
	CHECK(obj.count("\nf ") == 6);
	CHECK(obj.contains("usemtl default\n"));
	// Faces wind counter-clockwise for OBJ: the first face's normal, recomputed from the OBJ order, points outward.
	Vector<String> lines = obj.split("\n");
	Vector<Vector3> positions;
	String first_face;
	for (const String &line : lines) {
		if (line.begins_with("v ")) {
			Vector<String> p = line.split(" ");
			positions.push_back(Vector3(p[1].to_float(), p[2].to_float(), p[3].to_float()));
		} else if (line.begins_with("f ") && first_face.is_empty()) {
			first_face = line;
		}
	}
	REQUIRE(positions.size() == 8);
	Vector<String> parts = first_face.split(" ");
	REQUIRE(parts.size() == 5);
	Vector3 p0 = positions[parts[1].get_slicec('/', 0).to_int() - 1];
	Vector3 p1 = positions[parts[2].get_slicec('/', 0).to_int() - 1];
	Vector3 p2 = positions[parts[3].get_slicec('/', 0).to_int() - 1];
	Vector3 normal = (p1 - p0).cross(p2 - p0).normalized();
	CHECK(normal.dot(p0) > 0);

	// Several meshes share one file, with the vertex indices continuing.
	Vector<Ref<PolygonMesh>> meshes;
	meshes.push_back(m);
	meshes.push_back(make_box());
	String two = PolygonMesh::export_obj(meshes, Vector<String>({ "a", "b" }), Vector<Transform3D>({ Transform3D(), Transform3D(Basis(), Vector3(10, 0, 0)) }));
	CHECK(two.count("\no ") == 2);
	CHECK(two.count("\nv ") == 16);
	CHECK(two.contains("\nv 11"));
	CHECK(two.contains(" 9/"));
}

} // namespace TestPolygonMeshEdges
