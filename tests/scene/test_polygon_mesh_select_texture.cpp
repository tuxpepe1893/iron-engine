/**************************************************************************/
/*  test_polygon_mesh_select_texture.cpp                                  */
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

TEST_FORCE_LINK(test_polygon_mesh_select_texture)

#include "core/io/image.h"
#include "core/math/rect2.h"
#include "scene/resources/3d/polygon_mesh.h"
#include "scene/resources/image_texture.h"
#include "scene/resources/material.h"

// Selection extras (ribs, shortest paths, select by normal) and texture extras (scale steps,
// hotspot rectangles on materials, the Fast Texture Tool mapping) of PolygonMesh.

namespace TestPolygonMeshSelectTexture {

static const real_t TOL = 0.0001;

// 4 x 4 grid of 1 m quads on y = 0, vertices at integer x and z in [0, 4], faces facing +Y.
static Ref<PolygonMesh> make_grid() {
	return PolygonMesh::create_plane(AABB(Vector3(0, 0, 0), Vector3(4, 0, 4)), 3, 3);
}

static Ref<PolygonMesh> make_box() {
	return PolygonMesh::create_box(AABB(Vector3(-1, -1, -1), Vector3(2, 2, 2)));
}

static int vertex_at(const Ref<PolygonMesh> &p_mesh, const Vector3 &p_position) {
	for (int v = 0; v < p_mesh->get_vertex_count(); v++) {
		if (p_mesh->vertices[v].is_equal_approx(p_position)) {
			return v;
		}
	}
	return -1;
}

static Vector2i edge_at(const Ref<PolygonMesh> &p_mesh, const Vector3 &p_a, const Vector3 &p_b) {
	return PolygonMesh::make_edge(vertex_at(p_mesh, p_a), vertex_at(p_mesh, p_b));
}

// The grid face covering the unit square at (x, z).
static int grid_face(const Ref<PolygonMesh> &p_mesh, int p_x, int p_z) {
	for (int f = 0; f < p_mesh->get_face_count(); f++) {
		if (p_mesh->get_face_center(f).is_equal_approx(Vector3(p_x + 0.5, 0, p_z + 0.5))) {
			return f;
		}
	}
	return -1;
}

static int find_face(const Ref<PolygonMesh> &p_mesh, const Vector3 &p_normal) {
	for (int f = 0; f < p_mesh->get_face_count(); f++) {
		if (p_mesh->get_face_normal(f).dot(p_normal) > 0.99) {
			return f;
		}
	}
	return -1;
}

static void uv_bounds(const Ref<PolygonMesh> &p_mesh, const Vector<int> &p_faces, Vector2 &r_min, Vector2 &r_max) {
	bool first = true;
	for (int f : p_faces) {
		for (const PolygonMesh::Corner &k : p_mesh->faces[f].corners) {
			r_min = first ? k.uv : r_min.min(k.uv);
			r_max = first ? k.uv : r_max.max(k.uv);
			first = false;
		}
	}
}

static Vector2 corner_uv(const Ref<PolygonMesh> &p_mesh, int p_face, int p_vertex) {
	int c = p_mesh->find_corner(p_face, p_vertex);
	REQUIRE(c >= 0);
	return p_mesh->faces[p_face].corners[c].uv;
}

TEST_CASE("[PolygonMesh] Edge ribs run away from both sides of an edge chain") {
	Ref<PolygonMesh> m = make_grid();
	// Spine: the edge from (1, 2) to (2, 2). The quads on either side cross the whole grid in Z.
	Vector<Vector2i> ribs = m->find_edge_ribs({ edge_at(m, Vector3(1, 0, 2), Vector3(2, 0, 2)) });
	CHECK(ribs.size() == 8);
	for (const Vector2i &e : ribs) {
		Vector3 a = m->vertices[e.x];
		Vector3 b = m->vertices[e.y];
		CHECK(Math::is_equal_approx(a.x, b.x));
		CHECK((Math::is_equal_approx(a.x, real_t(1)) || Math::is_equal_approx(a.x, real_t(2))));
		CHECK(Math::is_equal_approx(Math::abs(a.z - b.z), real_t(1)));
	}

	// A chain of two edges gives the ribs of both.
	Vector<Vector2i> chain = m->find_edge_ribs({ edge_at(m, Vector3(1, 0, 2), Vector3(2, 0, 2)), edge_at(m, Vector3(2, 0, 2), Vector3(3, 0, 2)) });
	CHECK(chain.size() == 12);

	// Three edges meeting at one vertex are neither a chain nor a loop: no ribs.
	Vector<Vector2i> branch = m->find_edge_ribs({
			edge_at(m, Vector3(1, 0, 2), Vector3(2, 0, 2)),
			edge_at(m, Vector3(2, 0, 2), Vector3(3, 0, 2)),
			edge_at(m, Vector3(2, 0, 2), Vector3(2, 0, 3)),
	});
	CHECK(branch.is_empty());

	// Missing edges are ignored.
	CHECK(m->find_edge_ribs({ Vector2i(0, 999) }).is_empty());
}

TEST_CASE("[PolygonMesh] Edge ribs stop at triangles and come back around closed rings") {
	// A box: the ring of four side faces is closed, so the walk stops where it started.
	Ref<PolygonMesh> box = make_box();
	Vector2i spine = edge_at(box, Vector3(-1, -1, -1), Vector3(1, -1, -1));
	Vector<Vector2i> ribs = box->find_edge_ribs({ spine });
	// Both faces at the spine (bottom and front) lead around the box: every rib is parallel to the
	// box's Y or Z axis, never along X like the spine.
	CHECK(!ribs.is_empty());
	for (const Vector2i &e : ribs) {
		Vector3 d = box->vertices[e.y] - box->vertices[e.x];
		CHECK(Math::is_zero_approx(d.x));
	}

	// Triangulating the face next to the spine stops the walk on that side.
	Ref<PolygonMesh> grid = make_grid();
	grid->triangulate_faces({ grid_face(grid, 1, 1) });
	Vector<Vector2i> one_side = grid->find_edge_ribs({ edge_at(grid, Vector3(1, 0, 2), Vector3(2, 0, 2)) });
	CHECK(one_side.size() == 4);
	for (const Vector2i &e : one_side) {
		CHECK(grid->vertices[e.x].z >= 2 - TOL);
		CHECK(grid->vertices[e.y].z >= 2 - TOL);
	}
}

TEST_CASE("[PolygonMesh] Shortest vertex, edge and face paths") {
	Ref<PolygonMesh> m = make_grid();

	Vector<int> vpath = m->find_shortest_vertex_path(vertex_at(m, Vector3(0, 0, 0)), vertex_at(m, Vector3(4, 0, 4)));
	REQUIRE(vpath.size() == 9);
	CHECK(vpath[0] == vertex_at(m, Vector3(0, 0, 0)));
	CHECK(vpath[8] == vertex_at(m, Vector3(4, 0, 4)));
	for (int i = 0; i + 1 < vpath.size(); i++) {
		CHECK(m->has_edge(PolygonMesh::make_edge(vpath[i], vpath[i + 1])));
	}
	CHECK(m->find_shortest_vertex_path(vpath[0], vpath[0]).size() == 1);

	Vector2i from = edge_at(m, Vector3(0, 0, 0), Vector3(1, 0, 0));
	Vector2i to = edge_at(m, Vector3(3, 0, 0), Vector3(4, 0, 0));
	Vector<Vector2i> epath = m->find_shortest_edge_path(from, to);
	REQUIRE(epath.size() == 4);
	CHECK(epath[0] == from);
	CHECK(epath[3] == to);
	for (int i = 0; i + 1 < epath.size(); i++) {
		const Vector2i &a = epath[i];
		const Vector2i &b = epath[i + 1];
		CHECK((a.x == b.x || a.x == b.y || a.y == b.x || a.y == b.y));
	}
	// Edge order does not matter.
	CHECK(m->find_shortest_edge_path(Vector2i(from.y, from.x), to).size() == 4);

	int f0 = grid_face(m, 0, 0);
	int f1 = grid_face(m, 3, 3);
	Vector<int> fpath = m->find_shortest_face_path(f0, f1);
	REQUIRE(fpath.size() == 7);
	CHECK(fpath[0] == f0);
	CHECK(fpath[6] == f1);
	for (int i = 0; i + 1 < fpath.size(); i++) {
		CHECK(m->get_face_neighbors(fpath[i]).has(fpath[i + 1]));
	}

	// Hidden faces are walked around; a wall of them blocks the path.
	HashSet<int> skip;
	for (int z = 0; z < 4; z++) {
		skip.insert(grid_face(m, 2, z));
	}
	CHECK(m->find_shortest_face_path(f0, f1, &skip).is_empty());
	skip.erase(grid_face(m, 2, 3));
	Vector<int> around = m->find_shortest_face_path(f0, f1, &skip);
	CHECK(around.size() == 7);
	for (int f : around) {
		CHECK(!skip.has(f));
	}

	// Disconnected parts have no path.
	Ref<PolygonMesh> two = make_box();
	two->merge_mesh(make_box(), Transform3D(Basis(), Vector3(5, 0, 0)));
	CHECK(two->find_shortest_face_path(0, two->get_face_count() - 1).is_empty());
	CHECK(two->find_shortest_vertex_path(0, two->get_vertex_count() - 1).is_empty());
	Vector<Vector2i> edges = two->get_edges();
	CHECK(two->find_shortest_edge_path(edges[0], edges[edges.size() - 1]).is_empty());
	CHECK(m->find_shortest_face_path(-1, 0).is_empty());
}

TEST_CASE("[PolygonMesh] Hidden faces are skipped by connected selection and vertex and edge paths") {
	Ref<PolygonMesh> m = make_grid();
	int f0 = grid_face(m, 0, 0);

	// Hide the column of faces x = 2: the grid splits into two halves for every kind of selection.
	HashSet<int> hidden;
	for (int z = 0; z < 4; z++) {
		hidden.insert(grid_face(m, 2, z));
	}
	Vector<int> connected = m->find_connected_faces(Vector<int>({ f0 }), &hidden);
	CHECK(connected.size() == 8);
	for (int f : connected) {
		CHECK(!hidden.has(f));
	}
	CHECK(m->find_connected_faces(Vector<int>({ f0 })).size() == 16);
	// A hidden seed is not selected.
	CHECK(m->find_connected_faces(Vector<int>({ grid_face(m, 2, 0) }), &hidden).is_empty());

	// The x = 2 vertices also touch visible faces; the vertex flood still stops at the hidden strip.
	Vector<int> verts = m->find_connected_vertices(Vector<int>({ vertex_at(m, Vector3(0, 0, 0)) }), &hidden);
	CHECK(verts.has(vertex_at(m, Vector3(2, 0, 0))));
	CHECK_FALSE(verts.has(vertex_at(m, Vector3(4, 0, 4))));

	// Paths: every edge across the hidden strip belongs to hidden faces only, so the far corner is
	// unreachable, while the same side of the strip still connects along its visible border edges.
	int start = vertex_at(m, Vector3(0, 0, 0));
	int end = vertex_at(m, Vector3(4, 0, 4));
	CHECK(m->find_shortest_vertex_path(start, end).size() == 9);
	CHECK(m->find_shortest_vertex_path(start, end, &hidden).is_empty());
	Vector<int> near = m->find_shortest_vertex_path(start, vertex_at(m, Vector3(2, 0, 4)), &hidden);
	CHECK(near.size() == 7);

	// An edge inside the strip (shared by two hidden faces) is hidden: it can not start or end a path.
	Vector2i inside = edge_at(m, Vector3(2, 0, 1), Vector3(3, 0, 1));
	Vector2i other = edge_at(m, Vector3(0, 0, 0), Vector3(1, 0, 0));
	CHECK(m->find_shortest_edge_path(other, inside).size() > 0);
	CHECK(m->find_shortest_edge_path(other, inside, &hidden).is_empty());
	CHECK(m->find_shortest_edge_path(inside, other, &hidden).is_empty());
}

TEST_CASE("[PolygonMesh] Faces by normal flood fill within the angle") {
	Ref<PolygonMesh> box = make_box();
	int top = find_face(box, Vector3(0, 1, 0));
	REQUIRE(top >= 0);
	CHECK(box->find_faces_by_normal(top, 12) == Vector<int>({ top }));
	// 90 degrees reaches the four sides but not the bottom.
	Vector<int> wide = box->find_faces_by_normal(top, 90);
	CHECK(wide.size() == 5);
	CHECK(!wide.has(find_face(box, Vector3(0, -1, 0))));

	// The same material option leaves out faces with another material.
	Ref<StandardMaterial3D> other;
	other.instantiate();
	box->set_face_material({ find_face(box, Vector3(1, 0, 0)) }, other);
	CHECK(box->find_faces_by_normal(top, 90, true).size() == 4);

	// The flood fill only crosses matching faces: a flat grid with one face tilted.
	Ref<PolygonMesh> grid = make_grid();
	CHECK(grid->find_faces_by_normal(grid_face(grid, 0, 0), 1).size() == 16);
	HashSet<int> hidden;
	hidden.insert(grid_face(grid, 1, 0));
	hidden.insert(grid_face(grid, 1, 1));
	hidden.insert(grid_face(grid, 0, 1));
	CHECK(grid->find_faces_by_normal(grid_face(grid, 0, 0), 1, false, &hidden).size() == 1);
	CHECK(grid->find_faces_by_normal(99).is_empty());
}

TEST_CASE("[PolygonMesh] Texture scale steps multiply the scale") {
	Ref<PolygonMesh> box = make_box();
	int top = find_face(box, Vector3(0, 1, 0));
	box->texture_align_to_grid({ top });
	PolygonMesh::TextureParameters before = box->get_face_texture_parameters(top);
	box->texture_scale_by({ top }, Vector2(2, 0.5));
	PolygonMesh::TextureParameters after = box->get_face_texture_parameters(top);
	CHECK(Math::is_equal_approx(real_t(after.scale.x), real_t(before.scale.x * 2)));
	CHECK(Math::is_equal_approx(real_t(after.scale.y), real_t(before.scale.y * 0.5)));
	CHECK(after.u_axis.is_equal_approx(before.u_axis));
	CHECK(after.v_axis.is_equal_approx(before.v_axis));
	// Zero or negative factors leave that axis alone.
	box->texture_scale_by({ top }, Vector2(0, -1));
	PolygonMesh::TextureParameters same = box->get_face_texture_parameters(top);
	CHECK(Math::is_equal_approx(real_t(same.scale.x), real_t(after.scale.x)));
	CHECK(Math::is_equal_approx(real_t(same.scale.y), real_t(after.scale.y)));
}

TEST_CASE("[PolygonMesh] Hotspot rectangles live on the material") {
	Vector<Rect2> grid = PolygonMesh::make_hotspot_grid(4, 2);
	REQUIRE(grid.size() == 8);
	CHECK(grid[0].is_equal_approx(Rect2(0, 0, 0.25, 0.5)));
	CHECK(grid[7].is_equal_approx(Rect2(0.75, 0.5, 0.25, 0.5)));
	CHECK(PolygonMesh::make_hotspot_grid(0, -3).size() == 1);

	Ref<StandardMaterial3D> material;
	material.instantiate();
	CHECK(PolygonMesh::get_material_hotspot_rects(material).is_empty());
	CHECK(PolygonMesh::get_material_hotspot_rects(Ref<Material>()).is_empty());
	// Rectangles are stored normalized (positive size); empty ones are dropped when read.
	PolygonMesh::set_material_hotspot_rects(material, { Rect2(0.5, 0.5, -0.5, -0.25), Rect2(0, 0, 0, 0.5) });
	Vector<Rect2> rects = PolygonMesh::get_material_hotspot_rects(material);
	REQUIRE(rects.size() == 1);
	CHECK(rects[0].is_equal_approx(Rect2(0, 0.25, 0.5, 0.25)));
	CHECK(material->has_meta(PolygonMesh::HOTSPOT_RECTS_META));
	PolygonMesh::set_material_hotspot_rects(material, Vector<Rect2>());
	CHECK(!material->has_meta(PolygonMesh::HOTSPOT_RECTS_META));

	// Authored rectangles drive hotspot mapping: a 2:1 face picks the 2:1 rectangle.
	Ref<PolygonMesh> m = PolygonMesh::create_plane(AABB(Vector3(0, 0, 0), Vector3(2, 0, 1)));
	PolygonMesh::set_material_hotspot_rects(material, { Rect2(0, 0, 0.5, 0.5), Rect2(0, 0.5, 1, 0.5) });
	m->set_face_material({ 0 }, material);
	m->texture_apply_hotspot({ 0 }, PolygonMesh::get_material_hotspot_rects(m->get_face_material(0)), false, 0);
	Vector2 mn, mx;
	uv_bounds(m, { 0 }, mn, mx);
	CHECK(mn.is_equal_approx(Vector2(0, 0.5)));
	CHECK(mx.is_equal_approx(Vector2(1, 1)));
}

TEST_CASE("[PolygonMesh] Fast Texture Tool square unwrap fits a strip into the rectangle") {
	Ref<PolygonMesh> m = make_grid();
	Vector<int> strip = { grid_face(m, 0, 0), grid_face(m, 1, 0), grid_face(m, 2, 0) };
	Rect2 rect(0.25, 0.5, 0.5, 0.25);
	REQUIRE(m->texture_map_to_rect(strip, rect, PolygonMesh::FAST_TEXTURE_UNWRAP_SQUARE));
	Vector2 mn, mx;
	uv_bounds(m, strip, mn, mx);
	CHECK(mn.is_equal_approx(rect.position));
	CHECK(mx.is_equal_approx(rect.get_end()));
	// Shared vertices get the same UV on both faces: the strip is one island.
	int shared = vertex_at(m, Vector3(1, 0, 0));
	CHECK(corner_uv(m, strip[0], shared).is_equal_approx(corner_uv(m, strip[1], shared)));
	shared = vertex_at(m, Vector3(2, 0, 1));
	CHECK(corner_uv(m, strip[1], shared).is_equal_approx(corner_uv(m, strip[2], shared)));
	// The strip runs along X, so U follows X: the far end of the strip is at one U edge.
	Vector2 start = corner_uv(m, strip[0], vertex_at(m, Vector3(0, 0, 0)));
	Vector2 end = corner_uv(m, strip[2], vertex_at(m, Vector3(3, 0, 0)));
	CHECK(Math::is_equal_approx(Math::abs(end.x - start.x), rect.size.x));
	CHECK(Math::is_equal_approx(end.y, start.y));
	// Not mirrored: U x V points into the face, as with grid alignment.
	for (int f : strip) {
		PolygonMesh::TextureParameters p = m->get_face_texture_parameters(f);
		CHECK(p.u_axis.cross(p.v_axis).dot(m->get_face_normal(f)) < 0);
	}
	Ref<PolygonMesh> grid_aligned = make_grid();
	grid_aligned->texture_align_to_grid({ 0 });
	PolygonMesh::TextureParameters g = grid_aligned->get_face_texture_parameters(0);
	CHECK(g.u_axis.cross(g.v_axis).dot(grid_aligned->get_face_normal(0)) < 0);
}

TEST_CASE("[PolygonMesh] Fast Texture Tool repeat, flips and quarter turn") {
	Ref<PolygonMesh> m = make_grid();
	Vector<int> strip = { grid_face(m, 0, 0), grid_face(m, 1, 0), grid_face(m, 2, 0) };
	// Zero repeat keeps texels square: a 3:1 strip in a square rectangle of a square texture repeats 3 times along U.
	REQUIRE(m->texture_map_to_rect(strip, Rect2(0, 0, 1, 1), PolygonMesh::FAST_TEXTURE_UNWRAP_SQUARE, 0, Vector2(0, 0)));
	Vector2 mn, mx;
	uv_bounds(m, strip, mn, mx);
	CHECK(mx.is_equal_approx(Vector2(3, 1)));
	REQUIRE(m->texture_map_to_rect(strip, Rect2(0, 0, 1, 1), PolygonMesh::FAST_TEXTURE_UNWRAP_SQUARE, 0, Vector2(2, 0)));
	uv_bounds(m, strip, mn, mx);
	CHECK(mx.is_equal_approx(Vector2(2, 2.0 / 3.0)));

	// A quarter turn puts the strip along V.
	REQUIRE(m->texture_map_to_rect(strip, Rect2(0, 0, 1, 1), PolygonMesh::FAST_TEXTURE_UNWRAP_SQUARE, PolygonMesh::FAST_TEXTURE_ALIGN_V, Vector2(0, 0)));
	uv_bounds(m, strip, mn, mx);
	CHECK(mx.is_equal_approx(Vector2(1.0 / 3.0, 1)));

	// Flipping mirrors the layout inside the rectangle.
	REQUIRE(m->texture_map_to_rect(strip, Rect2(0, 0, 1, 1)));
	Vector2 plain = corner_uv(m, strip[0], vertex_at(m, Vector3(0, 0, 0)));
	REQUIRE(m->texture_map_to_rect(strip, Rect2(0, 0, 1, 1), PolygonMesh::FAST_TEXTURE_UNWRAP_SQUARE, PolygonMesh::FAST_TEXTURE_FLIP_HORIZONTAL | PolygonMesh::FAST_TEXTURE_FLIP_VERTICAL));
	Vector2 flipped = corner_uv(m, strip[0], vertex_at(m, Vector3(0, 0, 0)));
	CHECK(flipped.is_equal_approx(Vector2(1, 1) - plain));
}

TEST_CASE("[PolygonMesh] Fast Texture Tool conforming, planar and existing layouts") {
	// The four sides of a 2 m box unfold into one 8 x 2 strip.
	Ref<PolygonMesh> box = make_box();
	Vector<int> sides;
	for (const Vector3 &n : { Vector3(1, 0, 0), Vector3(0, 0, 1), Vector3(-1, 0, 0), Vector3(0, 0, -1) }) {
		sides.push_back(find_face(box, n));
	}
	REQUIRE(box->texture_map_to_rect(sides, Rect2(0, 0, 1, 1), PolygonMesh::FAST_TEXTURE_UNWRAP_CONFORMING, 0, Vector2(0, 0)));
	Vector2 mn, mx;
	uv_bounds(box, sides, mn, mx);
	CHECK(mn.is_equal_approx(Vector2()));
	// The strip runs along U or V depending on the first face's first edge; either way it is 4:1.
	bool along_u = mx.is_equal_approx(Vector2(4, 1));
	CHECK((along_u || mx.is_equal_approx(Vector2(0.25, 1))));
	// A quarter turn swaps it.
	REQUIRE(box->texture_map_to_rect(sides, Rect2(0, 0, 1, 1), PolygonMesh::FAST_TEXTURE_UNWRAP_CONFORMING, PolygonMesh::FAST_TEXTURE_ALIGN_V, Vector2(0, 0)));
	uv_bounds(box, sides, mn, mx);
	CHECK(mx.is_equal_approx(along_u ? Vector2(0.25, 1) : Vector2(4, 1)));

	// Planar mapping projects onto the given axes.
	Ref<PolygonMesh> grid = make_grid();
	Vector<int> two = { grid_face(grid, 0, 0), grid_face(grid, 1, 1) };
	REQUIRE(grid->texture_map_to_rect(two, Rect2(0, 0, 1, 1), PolygonMesh::FAST_TEXTURE_PLANAR, 0, Vector2(1, 1), Vector3(1, 0, 0), Vector3(0, 0, 1)));
	CHECK(corner_uv(grid, two[0], vertex_at(grid, Vector3(0, 0, 0))).is_equal_approx(Vector2(0, 0)));
	CHECK(corner_uv(grid, two[1], vertex_at(grid, Vector3(2, 0, 2))).is_equal_approx(Vector2(1, 1)));
	CHECK(corner_uv(grid, two[1], vertex_at(grid, Vector3(1, 0, 1))).is_equal_approx(Vector2(0.5, 0.5)));

	// Using the existing layout keeps the relative UVs and moves them into the rectangle.
	grid->set_face_uvs(two[0], { Vector2(0, 0), Vector2(2, 0), Vector2(2, 1), Vector2(0, 1) });
	REQUIRE(grid->texture_map_to_rect({ two[0] }, Rect2(0.5, 0.5, 0.5, 0.5), PolygonMesh::FAST_TEXTURE_USE_EXISTING));
	Vector<Vector2> uvs = grid->get_face_uvs(two[0]);
	CHECK(uvs[0].is_equal_approx(Vector2(0.5, 0.5)));
	CHECK(uvs[1].is_equal_approx(Vector2(1, 0.5)));
	CHECK(uvs[2].is_equal_approx(Vector2(1, 1)));

	// Separate pieces are laid out side by side instead of on top of each other.
	Ref<PolygonMesh> apart = make_grid();
	Vector<int> corners = { grid_face(apart, 0, 0), grid_face(apart, 3, 3) };
	REQUIRE(apart->texture_map_to_rect(corners, Rect2(0, 0, 1, 1), PolygonMesh::FAST_TEXTURE_UNWRAP_SQUARE));
	Vector2 a_min, a_max, b_min, b_max;
	uv_bounds(apart, { corners[0] }, a_min, a_max);
	uv_bounds(apart, { corners[1] }, b_min, b_max);
	CHECK((a_max.x <= b_min.x + TOL || b_max.x <= a_min.x + TOL));

	// Nothing to map.
	CHECK(!apart->texture_map_to_rect({ -1, 500 }, Rect2(0, 0, 1, 1)));
}

TEST_CASE("[PolygonMesh] Fast Texture Tool keeps texels square for non-square textures") {
	Ref<Image> image = Image::create_empty(256, 128, false, Image::FORMAT_RGB8);
	Ref<StandardMaterial3D> material;
	material.instantiate();
	material->set_texture(BaseMaterial3D::TEXTURE_ALBEDO, ImageTexture::create_from_image(image));
	Ref<PolygonMesh> m = make_grid();
	int face = grid_face(m, 0, 0);
	m->set_face_material({ face }, material);
	// A square face in a rectangle of 256 x 128 texels: V must repeat twice as often as U.
	REQUIRE(m->texture_map_to_rect({ face }, Rect2(0, 0, 1, 1), PolygonMesh::FAST_TEXTURE_UNWRAP_SQUARE, 0, Vector2(1, 0)));
	Vector2 mn, mx;
	uv_bounds(m, { face }, mn, mx);
	CHECK(mx.is_equal_approx(Vector2(1, 2)));
}

} // namespace TestPolygonMeshSelectTexture
