/**************************************************************************/
/*  test_polygon_mesh_faces.cpp                                           */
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

TEST_FORCE_LINK(test_polygon_mesh_faces)

#include "core/templates/hash_set.h"
#include "scene/resources/3d/polygon_mesh.h"

namespace TestPolygonMeshFaces {

static Ref<PolygonMesh> make_box() {
	return PolygonMesh::create_box(AABB(Vector3(-1, -1, -1), Vector3(2, 2, 2)));
}

// Every edge is shared by exactly two face corners.
static bool is_closed(const Ref<PolygonMesh> &p_mesh) {
	Vector<Vector2i> edges = p_mesh->get_edges();
	if (edges.is_empty()) {
		return false;
	}
	for (const Vector2i &e : edges) {
		const LocalVector<PolygonMesh::HalfEdge> *hes = p_mesh->get_edge_half_edges(e);
		if (!hes || hes->size() != 2) {
			return false;
		}
	}
	return true;
}

// Signed volume; positive when the faces wind clockwise seen from outside.
static real_t volume(const Ref<PolygonMesh> &p_mesh) {
	real_t v = 0;
	for (int f = 0; f < p_mesh->get_face_count(); f++) {
		Vector<int> tris = p_mesh->triangulate_face(f);
		const LocalVector<PolygonMesh::Corner> &cs = p_mesh->faces[f].corners;
		for (int i = 0; i + 2 < tris.size(); i += 3) {
			Vector3 a = p_mesh->vertices[cs[tris[i]].vertex];
			Vector3 b = p_mesh->vertices[cs[tris[i + 1]].vertex];
			Vector3 c = p_mesh->vertices[cs[tris[i + 2]].vertex];
			v -= a.dot(b.cross(c)) / 6.0;
		}
	}
	return v;
}

static int find_face(const Ref<PolygonMesh> &p_mesh, const Vector3 &p_normal) {
	for (int f = 0; f < p_mesh->get_face_count(); f++) {
		if (p_mesh->get_face_normal(f).dot(p_normal) > 0.999) {
			return f;
		}
	}
	return -1;
}

static void check_outward(const Ref<PolygonMesh> &p_mesh) {
	Vector3 center = p_mesh->get_aabb().get_center();
	for (int f = 0; f < p_mesh->get_face_count(); f++) {
		if (p_mesh->get_face_area(f) > CMP_EPSILON) {
			CHECK(p_mesh->get_face_normal(f).dot(p_mesh->get_face_center(f) - center) > 0);
		}
	}
}

// A flat strip of p_count unit quads along +X in the XZ plane, facing +Y.
static Ref<PolygonMesh> make_strip(int p_count) {
	Ref<PolygonMesh> m;
	m.instantiate();
	for (int i = 0; i <= p_count; i++) {
		m->add_vertex(Vector3(i, 0, 0));
		m->add_vertex(Vector3(i, 0, 1));
	}
	for (int i = 0; i < p_count; i++) {
		int a = i * 2, b = i * 2 + 1, c = i * 2 + 3, d = i * 2 + 2;
		int f = m->add_face(Vector<int>({ a, b, c, d }));
		if (m->get_face_normal(f).y < 0) {
			m->flip_faces(Vector<int>({ f }));
		}
	}
	return m;
}

TEST_CASE("[PolygonMesh][Faces] Extrude one box face") {
	Ref<PolygonMesh> m = make_box();
	int top = find_face(m, Vector3(0, 1, 0));
	REQUIRE(top >= 0);
	Vector<int> caps, sides;
	CHECK(m->extrude_faces(Vector<int>({ top }), 0.5, &caps, &sides));
	CHECK(m->is_valid());
	CHECK(m->get_face_count() == 10);
	CHECK(m->get_vertex_count() == 12);
	CHECK(is_closed(m));
	// The cap keeps its index; the walls are appended.
	CHECK(caps == Vector<int>({ top }));
	CHECK(sides == Vector<int>({ 6, 7, 8, 9 }));
	CHECK(m->get_face_center(top).is_equal_approx(Vector3(0, 1.5, 0)));
	CHECK(m->get_face_normal(top).is_equal_approx(Vector3(0, 1, 0)));
	CHECK(Math::is_equal_approx(volume(m), real_t(10)));
	check_outward(m);
}

TEST_CASE("[PolygonMesh][Faces] Extrude by zero offset keeps indices and adds walls") {
	Ref<PolygonMesh> m = make_box();
	int front = find_face(m, Vector3(0, 0, 1));
	REQUIRE(front >= 0);
	Vector<int> caps, sides;
	CHECK(m->extrude_faces_by_offset(Vector<int>({ front }), Vector3(), &caps, &sides));
	CHECK(m->is_valid());
	CHECK(caps == Vector<int>({ front }));
	CHECK(sides.size() == 4);
	CHECK(m->get_face_count() == 10);
	for (int f : sides) {
		CHECK(f >= 6);
		CHECK(Math::is_zero_approx(m->get_face_area(f)));
	}
	CHECK(is_closed(m));
	// Dragging the cap afterwards opens the walls.
	for (int v : m->get_face_vertices(front)) {
		m->set_vertex_position(v, m->get_vertex_position(v) + Vector3(0, 0, 1));
	}
	CHECK(Math::is_equal_approx(volume(m), real_t(12)));
}

TEST_CASE("[PolygonMesh][Faces] Extrude two adjacent faces as a region") {
	Ref<PolygonMesh> m = make_box();
	int top = find_face(m, Vector3(0, 1, 0));
	int right = find_face(m, Vector3(1, 0, 0));
	REQUIRE(top >= 0);
	REQUIRE(right >= 0);
	Vector<int> caps, sides;
	CHECK(m->extrude_faces(Vector<int>({ top, right }), 0.5, &caps, &sides));
	CHECK(m->is_valid());
	// No wall along the shared edge: 3 + 3 boundary edges.
	CHECK(sides.size() == 6);
	CHECK(m->get_face_count() == 12);
	CHECK(m->get_vertex_count() == 14);
	CHECK(is_closed(m));
	CHECK(m->get_aabb().is_equal_approx(AABB(Vector3(-1, -1, -1), Vector3(2.5, 2.5, 2))));
	CHECK(Math::is_equal_approx(m->get_face_plane(top).d, real_t(1.5)));
	CHECK(Math::is_equal_approx(m->get_face_plane(right).d, real_t(1.5)));
	CHECK(volume(m) > 8);
}

TEST_CASE("[PolygonMesh][Faces] Inset region and individual") {
	Ref<PolygonMesh> region = make_strip(2);
	Vector<int> inner;
	CHECK(region->inset_faces(Vector<int>({ 0, 1 }), 0.1, false, &inner));
	CHECK(region->is_valid());
	CHECK(inner == Vector<int>({ 0, 1 }));
	CHECK(region->get_face_count() == 8);
	CHECK(region->get_vertex_count() == 12);
	CHECK(Math::is_equal_approx(region->get_face_area(0), real_t(0.72)));
	CHECK(Math::is_equal_approx(region->get_face_area(1), real_t(0.72)));
	// The two inner faces still share their middle edge.
	HashSet<int> shared;
	for (int v : region->get_face_vertices(0)) {
		shared.insert(v);
	}
	int common = 0;
	for (int v : region->get_face_vertices(1)) {
		common += shared.has(v) ? 1 : 0;
	}
	CHECK(common == 2);
	real_t total = 0;
	for (int f = 0; f < region->get_face_count(); f++) {
		total += region->get_face_area(f);
		CHECK(region->get_face_normal(f).y > 0.999);
	}
	CHECK(Math::is_equal_approx(total, real_t(2)));

	Ref<PolygonMesh> individual = make_strip(2);
	CHECK(individual->inset_faces(Vector<int>({ 0, 1 }), 0.1, true, &inner));
	CHECK(inner == Vector<int>({ 0, 1 }));
	CHECK(individual->get_face_count() == 10);
	CHECK(individual->get_vertex_count() == 14);
	CHECK(Math::is_equal_approx(individual->get_face_area(0), real_t(0.64)));
	CHECK(Math::is_equal_approx(individual->get_face_area(1), real_t(0.64)));

	// Insetting a box face keeps the box closed.
	Ref<PolygonMesh> box = make_box();
	int top = find_face(box, Vector3(0, 1, 0));
	CHECK(box->inset_faces(Vector<int>({ top }), 0.25));
	CHECK(box->get_face_count() == 10);
	CHECK(is_closed(box));
	CHECK(Math::is_equal_approx(box->get_face_area(top), real_t(2.25)));
}

TEST_CASE("[PolygonMesh][Faces] Inset clamped to a collapse welds the ring") {
	// A 2 x 1 quad inset by more than half its width: the inner face shrinks to a line, which
	// is welded away, and the connecting quads along the long sides become triangles.
	Ref<PolygonMesh> m;
	m.instantiate();
	int a = m->add_vertex(Vector3(0, 0, 0));
	int b = m->add_vertex(Vector3(0, 0, 1));
	int c = m->add_vertex(Vector3(2, 0, 1));
	int d = m->add_vertex(Vector3(2, 0, 0));
	int f = m->add_face(Vector<int>({ a, b, c, d }));
	if (m->get_face_normal(f).y < 0) {
		m->flip_faces(Vector<int>({ f }));
	}
	Vector<int> inner = Vector<int>({ 99 });
	CHECK(m->inset_faces(Vector<int>({ f }), 5, false, &inner));
	CHECK(m->is_valid());
	CHECK(inner.is_empty());
	CHECK(m->get_face_count() == 4);
	CHECK(m->get_vertex_count() == 6);
	real_t total = 0;
	for (int i = 0; i < m->get_face_count(); i++) {
		total += m->get_face_area(i);
		CHECK(m->get_face_normal(i).y > 0.999);
	}
	CHECK(Math::is_equal_approx(total, real_t(2)));
}

TEST_CASE("[PolygonMesh][Faces] Inset that changes nothing does not weld the mesh") {
	// A closed box has no border to inset. The second box touches it, so it has vertices on the
	// same positions; they must stay separate.
	Ref<PolygonMesh> m = make_box();
	const int box_faces = m->get_face_count();
	m->merge_mesh(make_box(), Transform3D(Basis(), Vector3(2, 0, 0)));
	const int vertex_count = m->get_vertex_count();
	Vector<int> all;
	for (int i = 0; i < box_faces; i++) {
		all.push_back(i);
	}
	Vector<int> inner;
	CHECK_FALSE(m->inset_faces(all, 0.25, false, &inner));
	CHECK(m->get_vertex_count() == vertex_count);
	CHECK(m->get_face_count() == box_faces * 2);
}

TEST_CASE("[PolygonMesh][Faces] Flip and flip all") {
	Ref<PolygonMesh> m = make_box();
	int top = find_face(m, Vector3(0, 1, 0));
	Vector<Vector2> uvs_before = m->get_face_uvs(top);
	m->flip_faces(Vector<int>({ top }));
	CHECK(m->get_face_normal(top).is_equal_approx(Vector3(0, -1, 0)));
	CHECK(m->get_face_uvs(top).size() == uvs_before.size());
	m->flip_faces(Vector<int>({ top }));
	CHECK(m->get_face_normal(top).is_equal_approx(Vector3(0, 1, 0)));
	CHECK(m->get_face_uvs(top) == uvs_before);

	m->flip_all_faces();
	CHECK(is_closed(m));
	CHECK(Math::is_equal_approx(volume(m), real_t(-8)));
	m->flip_all_faces();
	CHECK(Math::is_equal_approx(volume(m), real_t(8)));
}

TEST_CASE("[PolygonMesh][Faces] Detach") {
	Ref<PolygonMesh> m = make_box();
	int top = find_face(m, Vector3(0, 1, 0));
	Vector<int> detached;
	m->detach_faces(Vector<int>({ top }), &detached);
	CHECK(detached == Vector<int>({ top }));
	CHECK(m->get_vertex_count() == 12);
	CHECK(m->get_face_count() == 6);
	CHECK(m->find_open_edges().size() == 8);
	for (int v : m->get_face_vertices(top)) {
		CHECK(m->get_vertex_faces(v).size() == 1);
	}
	CHECK(m->get_face_center(top).is_equal_approx(Vector3(0, 1, 0)));
}

TEST_CASE("[PolygonMesh][Faces] Combine two coplanar faces") {
	Ref<PolygonMesh> m = make_strip(2);
	int combined = m->combine_faces(Vector<int>({ 0, 1 }));
	CHECK(combined == 0);
	CHECK(m->is_valid());
	CHECK(m->get_face_count() == 1);
	// The vertices left in the middle of the long edges are removed.
	CHECK(m->faces[0].corners.size() == 4);
	CHECK(m->get_vertex_count() == 4);
	CHECK(Math::is_equal_approx(m->get_face_area(0), real_t(2)));
	CHECK(m->get_face_normal(0).y > 0.999);

	// Faces at an angle are not combined.
	Ref<PolygonMesh> box = make_box();
	int top = find_face(box, Vector3(0, 1, 0));
	int right = find_face(box, Vector3(1, 0, 0));
	CHECK(box->combine_faces(Vector<int>({ top, right })) == -1);
	CHECK(box->get_face_count() == 6);
}

TEST_CASE("[PolygonMesh][Faces] Collapse") {
	Ref<PolygonMesh> m = make_box();
	int top = find_face(m, Vector3(0, 1, 0));
	m->collapse_faces(Vector<int>({ top }));
	CHECK(m->is_valid());
	CHECK(m->get_face_count() == 5);
	CHECK(m->get_vertex_count() == 5);
	CHECK(is_closed(m));
	CHECK(m->get_aabb().is_equal_approx(AABB(Vector3(-1, -1, -1), Vector3(2, 2, 2))));
	bool apex = false;
	for (int v = 0; v < m->get_vertex_count(); v++) {
		apex = apex || m->get_vertex_position(v).is_equal_approx(Vector3(0, 1, 0));
	}
	CHECK(apex);
	// A pyramid over the bottom face.
	CHECK(Math::is_equal_approx(volume(m), real_t(8.0 / 3.0)));
}

TEST_CASE("[PolygonMesh][Faces] Triangulate a box") {
	Ref<PolygonMesh> m = make_box();
	Vector<int> all;
	for (int f = 0; f < m->get_face_count(); f++) {
		all.push_back(f);
	}
	m->triangulate_faces(all);
	CHECK(m->is_valid());
	CHECK(m->get_face_count() == 12);
	CHECK(m->get_vertex_count() == 8);
	for (int f = 0; f < m->get_face_count(); f++) {
		CHECK(m->faces[f].corners.size() == 3);
	}
	CHECK(is_closed(m));
	CHECK(Math::is_equal_approx(volume(m), real_t(8)));
	check_outward(m);
}

TEST_CASE("[PolygonMesh][Faces] Quad slice") {
	Ref<PolygonMesh> m = make_strip(1);
	Vector<int> sliced;
	m->quad_slice_faces(Vector<int>({ 0 }), 1, 1, &sliced);
	CHECK(sliced.size() == 4);
	CHECK(m->get_face_count() == 4);
	CHECK(m->get_vertex_count() == 9);
	for (int f = 0; f < 4; f++) {
		CHECK(Math::is_equal_approx(m->get_face_area(f), real_t(0.25)));
		CHECK(m->get_face_normal(f).y > 0.999);
	}

	Ref<PolygonMesh> m3 = make_strip(1);
	m3->quad_slice_faces(Vector<int>({ 0 }), 2, 2, &sliced);
	CHECK(sliced.size() == 9);
	CHECK(m3->get_vertex_count() == 16);
	for (int f = 0; f < 9; f++) {
		CHECK(Math::is_equal_approx(m3->get_face_area(f), real_t(1.0 / 9.0)));
	}

	// Slicing a box face splits the neighbouring edges as well: no T-junctions.
	Ref<PolygonMesh> box = make_box();
	int top = find_face(box, Vector3(0, 1, 0));
	box->quad_slice_faces(Vector<int>({ top }), 1, 1, &sliced);
	CHECK(sliced.size() == 4);
	CHECK(sliced[0] == top);
	CHECK(box->get_face_count() == 9);
	CHECK(box->get_vertex_count() == 13);
	CHECK(is_closed(box));
	CHECK(Math::is_equal_approx(volume(box), real_t(8)));
}

TEST_CASE("[PolygonMesh][Faces] Subdivide flat and smooth") {
	Ref<PolygonMesh> one = make_box();
	int top = find_face(one, Vector3(0, 1, 0));
	one->subdivide_faces(Vector<int>({ top }), false);
	CHECK(one->get_face_count() == 9);
	CHECK(one->get_vertex_count() == 13);
	CHECK(is_closed(one));
	CHECK(Math::is_equal_approx(volume(one), real_t(8)));

	Vector<int> all({ 0, 1, 2, 3, 4, 5 });
	Ref<PolygonMesh> flat = make_box();
	flat->subdivide_faces(all, false);
	CHECK(flat->get_face_count() == 24);
	CHECK(flat->get_vertex_count() == 26);
	CHECK(is_closed(flat));
	CHECK(flat->get_aabb().is_equal_approx(AABB(Vector3(-1, -1, -1), Vector3(2, 2, 2))));
	CHECK(Math::is_equal_approx(volume(flat), real_t(8)));

	Ref<PolygonMesh> smooth = make_box();
	smooth->subdivide_faces(all, true);
	CHECK(smooth->is_valid());
	CHECK(smooth->get_face_count() == 24);
	CHECK(smooth->get_vertex_count() == 26);
	CHECK(is_closed(smooth));
	// Catmull-Clark pulls the corners in: every point ends up near the unit sphere.
	real_t min_r = 10, max_r = 0;
	for (int v = 0; v < smooth->get_vertex_count(); v++) {
		real_t r = smooth->get_vertex_position(v).length();
		min_r = MIN(min_r, r);
		max_r = MAX(max_r, r);
	}
	CHECK(min_r > 0.9);
	CHECK(max_r < 1.1);
	CHECK(Math::is_equal_approx(max_r, real_t(Math::sqrt(0.75 * 0.75 * 2.0)), real_t(0.001)));
	CHECK(volume(smooth) < 8);
	CHECK(volume(smooth) > 3);
}

TEST_CASE("[PolygonMesh][Faces] Thicken a quad into a box") {
	Ref<PolygonMesh> m = make_strip(1);
	Vector<int> result;
	CHECK(m->thicken_faces(Vector<int>({ 0 }), 0.25, &result));
	CHECK(result == Vector<int>({ 0 }));
	CHECK(m->is_valid());
	CHECK(m->get_face_count() == 6);
	CHECK(m->get_vertex_count() == 8);
	CHECK(is_closed(m));
	CHECK(m->get_aabb().is_equal_approx(AABB(Vector3(0, -0.25, 0), Vector3(1, 0.25, 1))));
	CHECK(Math::is_equal_approx(volume(m), real_t(0.25)));
	check_outward(m);

	// Faces of a closed mesh have no open border and are left alone.
	Ref<PolygonMesh> box = make_box();
	CHECK_FALSE(box->thicken_faces(Vector<int>({ 0 }), 0.25));
	CHECK(box->get_face_count() == 6);
}

TEST_CASE("[PolygonMesh][Faces] Duplicate") {
	Ref<PolygonMesh> m = make_box();
	int top = find_face(m, Vector3(0, 1, 0));
	Vector<int> copies;
	m->duplicate_faces(Vector<int>({ top }), Vector3(0, 2, 0), &copies);
	CHECK(copies == Vector<int>({ 6 }));
	CHECK(m->get_face_count() == 7);
	CHECK(m->get_vertex_count() == 12);
	CHECK(m->get_face_center(6).is_equal_approx(Vector3(0, 3, 0)));
	CHECK(m->get_face_normal(6).is_equal_approx(Vector3(0, 1, 0)));
	CHECK(m->get_face_uvs(6) == m->get_face_uvs(top));
	CHECK(m->find_open_edges().size() == 4);
}

} // namespace TestPolygonMeshFaces
