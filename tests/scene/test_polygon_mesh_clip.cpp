/**************************************************************************/
/*  test_polygon_mesh_clip.cpp                                            */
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

TEST_FORCE_LINK(test_polygon_mesh_clip)

#include "core/variant/typed_array.h"
#include "scene/resources/3d/polygon_mesh.h"

namespace TestPolygonMeshClip {

static Ref<PolygonMesh> make_box(const Vector3 &p_position = Vector3(-1, -1, -1), const Vector3 &p_size = Vector3(2, 2, 2)) {
	return PolygonMesh::create_box(AABB(p_position, p_size));
}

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
		CHECK(p_mesh->get_face_normal(f).dot(p_mesh->get_face_center(f) - center) > 0);
	}
}

TEST_CASE("[PolygonMesh][Clip] Clip a box in half with a cap") {
	Ref<PolygonMesh> m = make_box();
	CHECK(m->clip(Plane(Vector3(0, 1, 0), 0), PolygonMesh::CLIP_KEEP_FRONT, true));
	CHECK(m->is_valid());
	CHECK(m->get_face_count() == 6);
	CHECK(m->get_vertex_count() == 8);
	CHECK(is_closed(m));
	CHECK(m->get_aabb().is_equal_approx(AABB(Vector3(-1, 0, -1), Vector3(2, 1, 2))));
	CHECK(Math::is_equal_approx(volume(m), real_t(4)));
	check_outward(m);
	int cap = find_face(m, Vector3(0, -1, 0));
	REQUIRE(cap >= 0);
	CHECK(Math::is_equal_approx(m->get_face_area(cap), real_t(4)));

	Ref<PolygonMesh> back = make_box();
	CHECK(back->clip(Plane(Vector3(0, 1, 0), 0.5), PolygonMesh::CLIP_KEEP_BACK, true));
	CHECK(is_closed(back));
	CHECK(back->get_aabb().is_equal_approx(AABB(Vector3(-1, -1, -1), Vector3(2, 1.5, 2))));
	CHECK(Math::is_equal_approx(volume(back), real_t(6)));
	check_outward(back);
}

TEST_CASE("[PolygonMesh][Clip] Caps are grid-aligned through the given transform") {
	const Transform3D placed(Basis(), Vector3(0.3, 0.7, 0.1));
	Ref<PolygonMesh> m = make_box();
	CHECK(m->clip(Plane(Vector3(0, 1, 0), 0), PolygonMesh::CLIP_KEEP_FRONT, true, Vector<int>(), placed));
	int cap = find_face(m, Vector3(0, -1, 0));
	REQUIRE(cap >= 0);
	Vector<Vector2> clipped_uvs = m->get_face_uvs(cap);
	m->texture_align_to_grid(Vector<int>({ cap }), placed);
	CHECK(m->get_face_uvs(cap) == clipped_uvs);
	m->texture_align_to_grid(Vector<int>({ cap }));
	CHECK(m->get_face_uvs(cap) != clipped_uvs);

	Ref<PolygonMesh> front = make_box();
	Ref<PolygonMesh> back = front->split(Plane(Vector3(0, 1, 0), 0), true, placed);
	REQUIRE(back.is_valid());
	int back_cap = find_face(back, Vector3(0, 1, 0));
	REQUIRE(back_cap >= 0);
	Vector<Vector2> back_uvs = back->get_face_uvs(back_cap);
	back->texture_align_to_grid(Vector<int>({ back_cap }), placed);
	CHECK(back->get_face_uvs(back_cap) == back_uvs);
}

TEST_CASE("[PolygonMesh][Clip] Clip without a cap leaves an open loop") {
	Ref<PolygonMesh> m = make_box();
	CHECK(m->clip(Plane(Vector3(0, 1, 0), 0), PolygonMesh::CLIP_KEEP_FRONT, false));
	CHECK(m->is_valid());
	CHECK(m->get_face_count() == 5);
	Vector<Vector2i> open = m->find_open_edges();
	CHECK(open.size() == 4);
	for (const Vector2i &e : open) {
		CHECK(Math::is_zero_approx(m->get_vertex_position(e.x).y));
		CHECK(Math::is_zero_approx(m->get_vertex_position(e.y).y));
	}
	// Each open vertex has exactly two open edges: one closed loop.
	for (int v : m->edges_to_vertices(open)) {
		int count = 0;
		for (const Vector2i &e : open) {
			count += (e.x == v || e.y == v) ? 1 : 0;
		}
		CHECK(count == 2);
	}
}

TEST_CASE("[PolygonMesh][Clip] Keep both halves") {
	Ref<PolygonMesh> joined = make_box();
	CHECK(joined->clip(Plane(Vector3(1, 0, 0), 0.25), PolygonMesh::CLIP_KEEP_BOTH, false));
	CHECK(joined->get_face_count() == 10);
	CHECK(joined->get_vertex_count() == 12);
	CHECK(is_closed(joined));
	CHECK(Math::is_equal_approx(volume(joined), real_t(8)));

	Ref<PolygonMesh> capped = make_box();
	CHECK(capped->clip(Plane(Vector3(1, 0, 0), 0.25), PolygonMesh::CLIP_KEEP_BOTH, true));
	CHECK(capped->is_valid());
	CHECK(capped->get_face_count() == 12);
	CHECK(capped->get_vertex_count() == 16);
	CHECK(is_closed(capped));
	CHECK(Math::is_equal_approx(volume(capped), real_t(8)));
	TypedArray<PolygonMesh> halves = capped->separate_islands();
	CHECK(halves.size() == 2);
}

TEST_CASE("[PolygonMesh][Clip] Split") {
	Ref<PolygonMesh> front = make_box();
	Ref<PolygonMesh> back = front->split(Plane(Vector3(0, 0, 1), -0.5));
	REQUIRE(back.is_valid());
	CHECK(is_closed(front));
	CHECK(is_closed(back));
	CHECK(front->get_aabb().is_equal_approx(AABB(Vector3(-1, -1, -0.5), Vector3(2, 2, 1.5))));
	CHECK(back->get_aabb().is_equal_approx(AABB(Vector3(-1, -1, -1), Vector3(2, 2, 0.5))));
	CHECK(Math::is_equal_approx(volume(front), real_t(6)));
	CHECK(Math::is_equal_approx(volume(back), real_t(2)));
}

TEST_CASE("[PolygonMesh][Clip] Mirror with weld") {
	// An open half box mirrored back into a whole one.
	Ref<PolygonMesh> half = make_box();
	half->clip(Plane(Vector3(1, 0, 0), 0), PolygonMesh::CLIP_KEEP_FRONT, false);
	CHECK(half->get_face_count() == 5);
	half->mirror(Plane(Vector3(1, 0, 0), 0), true, 0.001);
	CHECK(half->is_valid());
	CHECK(half->get_face_count() == 10);
	CHECK(half->get_vertex_count() == 12);
	CHECK(is_closed(half));
	CHECK(half->get_aabb().is_equal_approx(AABB(Vector3(-1, -1, -1), Vector3(2, 2, 2))));
	CHECK(Math::is_equal_approx(volume(half), real_t(8)));

	// A box touching the plane: the face on the plane is dropped from both halves.
	Ref<PolygonMesh> touching = make_box(Vector3(0, -1, -1), Vector3(2, 2, 2));
	touching->mirror(Plane(Vector3(1, 0, 0), 0), true, 0.001);
	CHECK(touching->get_face_count() == 10);
	CHECK(touching->get_vertex_count() == 12);
	CHECK(is_closed(touching));
	CHECK(touching->get_aabb().is_equal_approx(AABB(Vector3(-2, -1, -1), Vector3(4, 2, 2))));
	CHECK(Math::is_equal_approx(volume(touching), real_t(16)));

	// Without the original the mesh is just reflected, still wound outward.
	Ref<PolygonMesh> moved = make_box(Vector3(1, 0, 0), Vector3(1, 1, 1));
	moved->mirror(Plane(Vector3(1, 0, 0), 0), false);
	CHECK(moved->get_face_count() == 6);
	CHECK(moved->get_aabb().is_equal_approx(AABB(Vector3(-2, 0, 0), Vector3(1, 1, 1))));
	CHECK(Math::is_equal_approx(volume(moved), real_t(1)));
}

TEST_CASE("[PolygonMesh][Clip] Boolean subtract") {
	Ref<PolygonMesh> m = make_box();
	// A notch through the top face.
	Ref<PolygonMesh> cutter = make_box(Vector3(-0.5, 0.5, -0.5), Vector3(1, 1, 1));
	CHECK(m->boolean(cutter, Transform3D(), PolygonMesh::BOOLEAN_SUBTRACT));
	CHECK(m->is_valid());
	CHECK(is_closed(m));
	CHECK(Math::is_equal_approx(volume(m), real_t(7.5), real_t(0.001)));
	CHECK(m->get_aabb().is_equal_approx(AABB(Vector3(-1, -1, -1), Vector3(2, 2, 2))));
	// The notch floor faces up.
	bool floor = false;
	for (int f = 0; f < m->get_face_count(); f++) {
		if (m->get_face_center(f).is_equal_approx(Vector3(0, 0.5, 0))) {
			floor = m->get_face_normal(f).is_equal_approx(Vector3(0, 1, 0));
		}
	}
	CHECK(floor);

	// A cutter placed by the transform, entirely inside: leaves a cavity.
	Ref<PolygonMesh> hollow = make_box();
	Ref<PolygonMesh> small = make_box(Vector3(-0.25, -0.25, -0.25), Vector3(0.5, 0.5, 0.5));
	CHECK(hollow->boolean(small, Transform3D(Basis(), Vector3(0.25, 0, 0)), PolygonMesh::BOOLEAN_SUBTRACT));
	CHECK(is_closed(hollow));
	CHECK(hollow->get_face_count() == 12);
	CHECK(Math::is_equal_approx(volume(hollow), real_t(8 - 0.125), real_t(0.001)));
	CHECK(hollow->separate_islands().size() == 2);
}

TEST_CASE("[PolygonMesh][Clip] Boolean union and intersect") {
	Transform3D offset(Basis(), Vector3(1, 0.5, 0.25));
	Ref<PolygonMesh> u = make_box();
	CHECK(u->boolean(make_box(), offset, PolygonMesh::BOOLEAN_UNION));
	CHECK(u->is_valid());
	CHECK(is_closed(u));
	CHECK(Math::is_equal_approx(volume(u), real_t(16 - 2.625), real_t(0.001)));
	CHECK(u->get_aabb().is_equal_approx(AABB(Vector3(-1, -1, -1), Vector3(3, 2.5, 2.25))));

	Ref<PolygonMesh> i = make_box();
	CHECK(i->boolean(make_box(), offset, PolygonMesh::BOOLEAN_INTERSECT));
	CHECK(i->is_valid());
	CHECK(is_closed(i));
	CHECK(i->get_face_count() == 6);
	CHECK(i->get_vertex_count() == 8);
	CHECK(Math::is_equal_approx(volume(i), real_t(2.625), real_t(0.001)));
	CHECK(i->get_aabb().is_equal_approx(AABB(Vector3(0, -0.5, -0.75), Vector3(1, 1.5, 1.75))));
	check_outward(i);

	// Disjoint operands.
	Transform3D far(Basis(), Vector3(10, 0, 0));
	Ref<PolygonMesh> du = make_box();
	CHECK(du->boolean(make_box(), far, PolygonMesh::BOOLEAN_UNION));
	CHECK(du->get_face_count() == 12);
	Ref<PolygonMesh> di = make_box();
	CHECK(di->boolean(make_box(), far, PolygonMesh::BOOLEAN_INTERSECT));
	CHECK(di->get_face_count() == 0);
}

TEST_CASE("[PolygonMesh][Clip] Merge mesh") {
	Ref<PolygonMesh> m = make_box();
	Transform3D mirrored(Basis().scaled(Vector3(-1, 1, 1)), Vector3(5, 0, 0));
	m->merge_mesh(make_box(), mirrored);
	CHECK(m->get_face_count() == 12);
	CHECK(m->get_vertex_count() == 16);
	CHECK(is_closed(m));
	// The mirrored copy is rewound so it still faces outward.
	CHECK(Math::is_equal_approx(volume(m), real_t(16)));
}

TEST_CASE("[PolygonMesh][Clip] Apply transform with and without texture lock") {
	Ref<PolygonMesh> locked = make_box();
	int top = find_face(locked, Vector3(0, 1, 0));
	for (PolygonMesh::Corner &k : locked->faces[top].corners) {
		Vector3 p = locked->vertices[k.vertex];
		k.uv = Vector2(p.x, p.z) * 0.5;
	}
	Ref<PolygonMesh> world = locked->duplicate_mesh();
	Vector<Vector2> uvs_before = locked->get_face_uvs(top);

	Transform3D move(Basis(), Vector3(2, 0, 0));
	locked->apply_transform(move, true);
	CHECK(locked->get_aabb().is_equal_approx(AABB(Vector3(1, -1, -1), Vector3(2, 2, 2))));
	CHECK(locked->get_face_uvs(top) == uvs_before);

	world->apply_transform(move, false);
	CHECK(world->get_aabb().is_equal_approx(AABB(Vector3(1, -1, -1), Vector3(2, 2, 2))));
	// The texture stays where it was in space.
	for (const PolygonMesh::Corner &k : world->faces[top].corners) {
		Vector3 p = world->vertices[k.vertex];
		CHECK(k.uv.is_equal_approx(Vector2(p.x, p.z) * 0.5));
	}
	CHECK(world->get_face_uvs(top) != uvs_before);

	// A mirroring transform keeps the faces wound outward.
	Ref<PolygonMesh> flipped = make_box();
	flipped->apply_transform(Transform3D(Basis().scaled(Vector3(1, -2, 1)), Vector3()), true);
	CHECK(Math::is_equal_approx(volume(flipped), real_t(16)));
	CHECK(is_closed(flipped));
}

TEST_CASE("[PolygonMesh][Clip] Separate islands") {
	Ref<PolygonMesh> m = make_box();
	m->merge_mesh(make_box(), Transform3D(Basis(), Vector3(5, 0, 0)));
	TypedArray<PolygonMesh> islands = m->separate_islands();
	REQUIRE(islands.size() == 2);
	for (int i = 0; i < islands.size(); i++) {
		Ref<PolygonMesh> island = islands[i];
		REQUIRE(island.is_valid());
		CHECK(island->get_face_count() == 6);
		CHECK(island->get_vertex_count() == 8);
		CHECK(is_closed(island));
		CHECK(Math::is_equal_approx(volume(island), real_t(8)));
	}
	Ref<PolygonMesh> second = islands[1];
	CHECK(second->get_aabb().is_equal_approx(AABB(Vector3(4, -1, -1), Vector3(2, 2, 2))));
}

} // namespace TestPolygonMeshClip
