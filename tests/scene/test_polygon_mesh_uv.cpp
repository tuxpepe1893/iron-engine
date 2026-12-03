/**************************************************************************/
/*  test_polygon_mesh_uv.cpp                                              */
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

TEST_FORCE_LINK(test_polygon_mesh_uv)

#include "core/math/basis.h"
#include "core/math/rect2.h"
#include "core/math/transform_3d.h"
#include "scene/resources/3d/polygon_mesh.h"
#include "scene/resources/material.h"

namespace TestPolygonMeshUV {

static const real_t TOL = 0.0001;

static Ref<PolygonMesh> make_box(real_t p_half = 1) {
	return PolygonMesh::create_box(AABB(Vector3(-p_half, -p_half, -p_half), Vector3(p_half * 2, p_half * 2, p_half * 2)));
}

static Vector<int> all_faces(const Ref<PolygonMesh> &p_mesh) {
	Vector<int> r;
	for (int i = 0; i < p_mesh->get_face_count(); i++) {
		r.push_back(i);
	}
	return r;
}

static int find_face(const Ref<PolygonMesh> &p_mesh, const Vector3 &p_normal) {
	for (int f = 0; f < p_mesh->get_face_count(); f++) {
		if (p_mesh->get_face_normal(f).dot(p_normal.normalized()) > 0.99) {
			return f;
		}
	}
	return -1;
}

static Vector2 uv_at(const Ref<PolygonMesh> &p_mesh, int p_face, const Vector3 &p_position) {
	for (const PolygonMesh::Corner &k : p_mesh->faces[p_face].corners) {
		if (p_mesh->vertices[k.vertex].is_equal_approx(p_position)) {
			return k.uv;
		}
	}
	FAIL_CHECK("No corner at the position.");
	return Vector2(Math::NaN, Math::NaN);
}

static void uv_bounds(const Ref<PolygonMesh> &p_mesh, int p_face, Vector2 &r_min, Vector2 &r_max) {
	bool first = true;
	for (const PolygonMesh::Corner &k : p_mesh->faces[p_face].corners) {
		r_min = first ? k.uv : r_min.min(k.uv);
		r_max = first ? k.uv : r_max.max(k.uv);
		first = false;
	}
}

static bool eq(real_t p_a, real_t p_b) {
	return Math::abs(p_a - p_b) < TOL;
}

static bool approx(const Vector2 &p_a, const Vector2 &p_b) {
	return p_a.distance_to(p_b) < TOL;
}

static bool approx(const Vector3 &p_a, const Vector3 &p_b) {
	return p_a.distance_to(p_b) < TOL;
}

TEST_CASE("[PolygonMesh][UV] Grid alignment on every box side") {
	Ref<PolygonMesh> mesh = make_box();
	mesh->texture_align_to_grid(all_faces(mesh));
	// Default material: 512 texels at 1/256 m per texel, so u = 0.5 * dot(u_axis, p).
	int top = find_face(mesh, Vector3(0, 1, 0));
	int bottom = find_face(mesh, Vector3(0, -1, 0));
	int px = find_face(mesh, Vector3(1, 0, 0));
	int nx = find_face(mesh, Vector3(-1, 0, 0));
	int pz = find_face(mesh, Vector3(0, 0, 1));
	int nz = find_face(mesh, Vector3(0, 0, -1));
	REQUIRE(top >= 0);
	REQUIRE(bottom >= 0);
	REQUIRE(px >= 0);
	REQUIRE(nx >= 0);
	REQUIRE(pz >= 0);
	REQUIRE(nz >= 0);

	// Floors and ceilings: u along +X, v along +Z.
	CHECK(approx(uv_at(mesh, top, Vector3(1, 1, 1)), Vector2(0.5, 0.5)));
	CHECK(approx(uv_at(mesh, top, Vector3(-1, 1, -1)), Vector2(-0.5, -0.5)));
	CHECK(approx(uv_at(mesh, bottom, Vector3(1, -1, 1)), Vector2(0.5, 0.5)));
	// Walls facing +X: u along -Z, v along -Y.
	CHECK(approx(uv_at(mesh, px, Vector3(1, 1, 1)), Vector2(-0.5, -0.5)));
	CHECK(approx(uv_at(mesh, px, Vector3(1, -1, -1)), Vector2(0.5, 0.5)));
	// Walls facing -X: u along +Z.
	CHECK(approx(uv_at(mesh, nx, Vector3(-1, 1, 1)), Vector2(0.5, -0.5)));
	// Walls facing +Z: u along +X; texture top (v = smaller) is up.
	CHECK(approx(uv_at(mesh, pz, Vector3(1, 1, 1)), Vector2(0.5, -0.5)));
	CHECK(approx(uv_at(mesh, pz, Vector3(-1, -1, 1)), Vector2(-0.5, 0.5)));
	// Walls facing -Z: u along -X.
	CHECK(approx(uv_at(mesh, nz, Vector3(1, 1, -1)), Vector2(-0.5, -0.5)));

	PolygonMesh::TextureParameters params = mesh->get_face_texture_parameters(pz);
	CHECK(approx(params.u_axis, Vector3(1, 0, 0)));
	CHECK(approx(params.v_axis, Vector3(0, -1, 0)));
	CHECK(eq(params.scale.x, PolygonMesh::DEFAULT_TEXTURE_SCALE));
	CHECK(eq(params.scale.y, PolygonMesh::DEFAULT_TEXTURE_SCALE));
	CHECK(approx(params.offset, Vector2()));

	// New faces get grid UVs at the default scale.
	Ref<PolygonMesh> quad;
	quad.instantiate();
	int a = quad->add_vertex(Vector3(0, 1, 0));
	int b = quad->add_vertex(Vector3(2, 1, 0));
	int c = quad->add_vertex(Vector3(2, 0, 0));
	int d = quad->add_vertex(Vector3(0, 0, 0));
	int f = quad->add_face(Vector<int>({ a, b, c, d }));
	CHECK(quad->get_face_normal(f).is_equal_approx(Vector3(0, 0, 1)));
	CHECK(approx(uv_at(quad, f, Vector3(2, 0, 0)), Vector2(1, 0)));
	CHECK(eq(quad->get_face_texture_parameters(f).scale.x, PolygonMesh::DEFAULT_TEXTURE_SCALE));
	CHECK(quad->is_valid());
}

TEST_CASE("[PolygonMesh][UV] Grid alignment through a transform") {
	Ref<PolygonMesh> mesh = make_box();
	int top = find_face(mesh, Vector3(0, 1, 0));
	mesh->texture_align_to_grid(all_faces(mesh), Transform3D(Basis(), Vector3(0.5, 0, 0)));
	CHECK(approx(uv_at(mesh, top, Vector3(1, 1, 1)), Vector2(0.75, 0.5)));

	// Rotated 90 degrees about Y, the local +X face faces world -Z: u along world -X.
	int px = find_face(mesh, Vector3(1, 0, 0));
	mesh->texture_align_to_grid(Vector<int>({ px }), Transform3D(Basis(Vector3(0, 1, 0), Math::PI * 0.5), Vector3()));
	// Local (1, 1, 1) is world (1, 1, -1).
	CHECK(approx(uv_at(mesh, px, Vector3(1, 1, 1)), Vector2(-0.5, -0.5)));
	CHECK(approx(uv_at(mesh, px, Vector3(1, -1, -1)), Vector2(0.5, 0.5)));
}

TEST_CASE("[PolygonMesh][UV] Parameters and UVs round trip on a rotated, scaled face") {
	Basis basis = Basis::from_euler(Vector3(0.3, 0.5, 0.2));
	Ref<PolygonMesh> mesh;
	mesh.instantiate();
	Vector3 origin(1, 2, 3);
	Vector<int> ids;
	const Vector2 corners[4] = { Vector2(0, 0), Vector2(0, 1.5), Vector2(2, 1.5), Vector2(2, 0) };
	for (const Vector2 &c : corners) {
		ids.push_back(mesh->add_vertex(origin + basis.get_column(0) * c.x + basis.get_column(1) * c.y));
	}
	int f = mesh->add_face(ids);
	REQUIRE(f >= 0);

	// Axes in the face plane, rotated 30 degrees within it.
	real_t angle = Math::deg_to_rad(30.0);
	PolygonMesh::TextureParameters params;
	params.u_axis = basis.get_column(0) * Math::cos(angle) + basis.get_column(1) * Math::sin(angle);
	params.v_axis = basis.get_column(0) * Math::sin(angle) - basis.get_column(1) * Math::cos(angle);
	params.scale = Vector2(0.01, 0.02);
	params.offset = Vector2(10, -20);
	mesh->set_face_texture_parameters(f, params);

	PolygonMesh::TextureParameters back = mesh->get_face_texture_parameters(f);
	CHECK(approx(back.u_axis, params.u_axis));
	CHECK(approx(back.v_axis, params.v_axis));
	CHECK(back.scale.is_equal_approx(params.scale));
	CHECK(back.offset.distance_to(params.offset) < 0.01);

	// UVs follow the formula.
	Vector3 p = mesh->vertices[ids[2]];
	Vector2 expected((params.u_axis.dot(p) / params.scale.x + params.offset.x) / 512, (params.v_axis.dot(p) / params.scale.y + params.offset.y) / 512);
	CHECK(approx(uv_at(mesh, f, p), expected));

	// UVs -> parameters -> UVs keeps every corner.
	Vector<Vector2> uvs = mesh->get_face_uvs(f);
	mesh->set_face_texture_parameters(f, mesh->get_face_texture_parameters(f));
	Vector<Vector2> again = mesh->get_face_uvs(f);
	REQUIRE(again.size() == uvs.size());
	for (int i = 0; i < uvs.size(); i++) {
		CHECK(approx(again[i], uvs[i]));
	}
}

TEST_CASE("[PolygonMesh][UV] Align to face on a slope") {
	Ref<PolygonMesh> mesh = PolygonMesh::create_wedge(AABB(Vector3(0, 0, 0), Vector3(2, 1, 2)));
	int slope = -1;
	for (int f = 0; f < mesh->get_face_count(); f++) {
		Vector3 n = mesh->get_face_normal(f);
		if (n.y > 0.1 && n.z > 0.1) {
			slope = f;
		}
	}
	REQUIRE(slope >= 0);
	CHECK(mesh->get_face_normal(slope).is_equal_approx(Vector3(0, 2, 1).normalized()));

	mesh->texture_align_to_face(Vector<int>({ slope }));
	PolygonMesh::TextureParameters params = mesh->get_face_texture_parameters(slope);
	Vector3 down_slope = Vector3(0, -1, 2).normalized();
	CHECK(approx(params.u_axis, Vector3(1, 0, 0)));
	CHECK(approx(params.v_axis, down_slope));
	CHECK(eq(params.scale.x, PolygonMesh::DEFAULT_TEXTURE_SCALE));
	CHECK(eq(params.scale.y, PolygonMesh::DEFAULT_TEXTURE_SCALE));
	// The top edge of the slope at z = 0, y = 1.
	CHECK(approx(uv_at(mesh, slope, Vector3(2, 1, 0)), Vector2(1, down_slope.dot(Vector3(2, 1, 0)) * 0.5)));
	// The slope is 2.236 m long, so the v range covers 2.236 / 2 texture repeats (unstretched).
	Vector2 mn, mx;
	uv_bounds(mesh, slope, mn, mx);
	CHECK(eq(mx.y - mn.y, real_t(Math::sqrt(5.0) * 0.5)));

	// Aligning again changes nothing.
	Vector<Vector2> uvs = mesh->get_face_uvs(slope);
	mesh->texture_align_to_face(Vector<int>({ slope }));
	Vector<Vector2> again = mesh->get_face_uvs(slope);
	for (int i = 0; i < uvs.size(); i++) {
		CHECK(approx(again[i], uvs[i]));
	}
	// Grid alignment projects along Y: v is stretched along the slope, and is idempotent too.
	mesh->texture_align_to_grid(Vector<int>({ slope }));
	CHECK(approx(uv_at(mesh, slope, Vector3(2, 1, 0)), Vector2(1, 0)));
	CHECK(approx(uv_at(mesh, slope, Vector3(0, 0, 2)), Vector2(0, 1)));
	mesh->texture_align_to_grid(Vector<int>({ slope }));
	CHECK(approx(uv_at(mesh, slope, Vector3(0, 0, 2)), Vector2(0, 1)));
}

TEST_CASE("[PolygonMesh][UV] Justify and fit") {
	// A 1 m box face covers half a texture at the default scale.
	Ref<PolygonMesh> mesh = make_box(0.5);
	int pz = find_face(mesh, Vector3(0, 0, 1));
	REQUIRE(pz >= 0);
	Vector<int> sel({ pz });
	Vector2 mn, mx;

	mesh->texture_justify(sel, PolygonMesh::TEXTURE_JUSTIFY_LEFT);
	uv_bounds(mesh, pz, mn, mx);
	CHECK(eq(mn.x, 0));
	CHECK(eq(mx.x, 0.5));

	mesh->texture_justify(sel, PolygonMesh::TEXTURE_JUSTIFY_RIGHT);
	uv_bounds(mesh, pz, mn, mx);
	CHECK(eq(mn.x, 0.5));
	CHECK(eq(mx.x, 1));

	mesh->texture_justify(sel, PolygonMesh::TEXTURE_JUSTIFY_TOP);
	uv_bounds(mesh, pz, mn, mx);
	CHECK(eq(mn.y, 0));
	CHECK(eq(mx.y, 0.5));
	// Texture top at the top of the wall.
	CHECK(eq(uv_at(mesh, pz, Vector3(0.5, 0.5, 0.5)).y, 0));

	mesh->texture_justify(sel, PolygonMesh::TEXTURE_JUSTIFY_BOTTOM);
	uv_bounds(mesh, pz, mn, mx);
	CHECK(eq(mn.y, 0.5));
	CHECK(eq(mx.y, 1));

	mesh->texture_justify(sel, PolygonMesh::TEXTURE_JUSTIFY_CENTER);
	uv_bounds(mesh, pz, mn, mx);
	CHECK(mn.is_equal_approx(Vector2(0.25, 0.25)));
	CHECK(mx.is_equal_approx(Vector2(0.75, 0.75)));

	// Fit on a 3 x 1 face.
	Ref<PolygonMesh> wide = PolygonMesh::create_box(AABB(Vector3(0, 0, 0), Vector3(3, 1, 1)));
	int face = find_face(wide, Vector3(0, 0, 1));
	REQUIRE(face >= 0);
	wide->texture_fit(Vector<int>({ face }));
	uv_bounds(wide, face, mn, mx);
	CHECK(mn.is_equal_approx(Vector2(0, 0)));
	CHECK(mx.is_equal_approx(Vector2(1, 1)));
	wide->texture_justify(Vector<int>({ face }), PolygonMesh::TEXTURE_JUSTIFY_FIT);
	uv_bounds(wide, face, mn, mx);
	CHECK(mn.is_equal_approx(Vector2(0, 0)));
	CHECK(mx.is_equal_approx(Vector2(1, 1)));
	wide->texture_fit(Vector<int>({ face }), Vector2(2, 3));
	uv_bounds(wide, face, mn, mx);
	CHECK(mn.is_equal_approx(Vector2(0, 0)));
	CHECK(mx.is_equal_approx(Vector2(2, 3)));

	// Fit as a group: two quads side by side share one repeat.
	Ref<PolygonMesh> plane = PolygonMesh::create_plane(AABB(Vector3(0, 0, 0), Vector3(2, 0, 1)), 1, 0);
	REQUIRE(plane->get_face_count() == 2);
	plane->texture_fit(all_faces(plane), Vector2(1, 1), true);
	for (int f = 0; f < 2; f++) {
		uv_bounds(plane, f, mn, mx);
		CHECK(eq(mx.x - mn.x, 0.5));
		CHECK(eq(mx.y - mn.y, 1));
		bool left = plane->get_face_center(f).x < 1;
		CHECK(eq(mn.x, left ? 0 : 0.5));
	}
	CHECK(plane->is_valid());
}

TEST_CASE("[PolygonMesh][UV] Shift, scale, rotate and offset") {
	Ref<PolygonMesh> mesh = make_box();
	int pz = find_face(mesh, Vector3(0, 0, 1));
	REQUIRE(pz >= 0);
	Vector<int> sel({ pz });
	Vector2 base = uv_at(mesh, pz, Vector3(1, 1, 1));
	CHECK(approx(base, Vector2(0.5, -0.5)));

	mesh->texture_shift(sel, Vector2(64, -128));
	CHECK(approx(uv_at(mesh, pz, Vector3(1, 1, 1)), base + Vector2(0.125, -0.25)));
	CHECK(approx(mesh->get_face_texture_parameters(pz).offset, Vector2(64, -128)));

	mesh->texture_set_offset(sel, Vector2(128, 256));
	CHECK(approx(uv_at(mesh, pz, Vector3(1, 1, 1)), base + Vector2(0.25, 0.5)));

	mesh->texture_set_offset(sel, Vector2());
	mesh->texture_scale(sel, Vector2(PolygonMesh::DEFAULT_TEXTURE_SCALE * 2, PolygonMesh::DEFAULT_TEXTURE_SCALE));
	CHECK(approx(uv_at(mesh, pz, Vector3(1, 1, 1)), Vector2(0.25, -0.5)));
	CHECK(eq(mesh->get_face_texture_parameters(pz).scale.x, PolygonMesh::DEFAULT_TEXTURE_SCALE * 2));

	mesh->texture_scale(sel, Vector2(PolygonMesh::DEFAULT_TEXTURE_SCALE, PolygonMesh::DEFAULT_TEXTURE_SCALE));
	// u = +X, v = -Y; rotating 90 degrees about u x v = -Z gives u = -Y, v = -X.
	mesh->texture_rotate(sel, 90);
	PolygonMesh::TextureParameters params = mesh->get_face_texture_parameters(pz);
	CHECK(approx(params.u_axis, Vector3(0, -1, 0)));
	CHECK(approx(params.v_axis, Vector3(-1, 0, 0)));
	CHECK(approx(uv_at(mesh, pz, Vector3(1, 1, 1)), Vector2(-0.5, -0.5)));
	CHECK(approx(uv_at(mesh, pz, Vector3(1, -1, 1)), Vector2(0.5, -0.5)));
	mesh->texture_rotate(sel, -90);
	CHECK(approx(uv_at(mesh, pz, Vector3(1, 1, 1)), base));
	CHECK(mesh->is_valid());
}

TEST_CASE("[PolygonMesh][UV] Wrap across a box edge") {
	Ref<PolygonMesh> mesh = make_box();
	int top = find_face(mesh, Vector3(0, 1, 0));
	int front = find_face(mesh, Vector3(0, 0, 1));
	int bottom = find_face(mesh, Vector3(0, -1, 0));
	int right = find_face(mesh, Vector3(1, 0, 0));
	mesh->texture_rotate(Vector<int>({ top }), 30);
	mesh->texture_shift(Vector<int>({ top }), Vector2(37, 11));

	CHECK_FALSE(mesh->texture_wrap_from_face(top, bottom));
	CHECK(mesh->texture_wrap_from_face(top, front));
	const Vector3 edge[2] = { Vector3(-1, 1, 1), Vector3(1, 1, 1) };
	for (const Vector3 &p : edge) {
		CHECK(approx(uv_at(mesh, front, p), uv_at(mesh, top, p)));
	}
	// The wrapped texture keeps the source scale and lies in the target plane.
	PolygonMesh::TextureParameters params = mesh->get_face_texture_parameters(front);
	CHECK(eq(params.scale.x, PolygonMesh::DEFAULT_TEXTURE_SCALE));
	CHECK(Math::is_zero_approx(params.u_axis.z));
	CHECK(Math::is_zero_approx(params.v_axis.z));

	// From a neighbor: with the top, bottom and back excluded only the front is left.
	int back = find_face(mesh, Vector3(0, 0, -1));
	CHECK(mesh->texture_wrap_from_neighbor(right, Vector<int>({ top, bottom, back })));
	const Vector3 right_edge[2] = { Vector3(1, 1, 1), Vector3(1, -1, 1) };
	for (const Vector3 &p : right_edge) {
		CHECK(approx(uv_at(mesh, right, p), uv_at(mesh, front, p)));
	}
	CHECK_FALSE(mesh->texture_wrap_from_neighbor(right, mesh->get_face_neighbors(right)));
	CHECK(mesh->is_valid());
}

TEST_CASE("[PolygonMesh][UV] Average vertex UVs") {
	Ref<PolygonMesh> mesh = make_box();
	int corner = -1;
	for (int v = 0; v < mesh->get_vertex_count(); v++) {
		if (mesh->vertices[v].is_equal_approx(Vector3(1, 1, 1))) {
			corner = v;
		}
	}
	REQUIRE(corner >= 0);
	// Move one face by whole repeats; averaging takes them out first.
	int top = find_face(mesh, Vector3(0, 1, 0));
	Vector<Vector2> uvs = mesh->get_face_uvs(top);
	for (int i = 0; i < uvs.size(); i++) {
		uvs.write[i] += Vector2(3, -2);
	}
	mesh->set_face_uvs(top, uvs);

	mesh->texture_average_vertex_uvs(Vector<int>({ corner }));
	Vector<int> faces = mesh->get_vertex_faces(corner);
	REQUIRE(faces.size() == 3);
	Vector2 first = mesh->faces[faces[0]].corners[mesh->find_corner(faces[0], corner)].uv;
	for (int f : faces) {
		CHECK(approx(mesh->faces[f].corners[mesh->find_corner(f, corner)].uv, first));
	}
	// The whole-repeat shift of the top face was taken out before averaging.
	CHECK(Math::abs(first.x) <= 1);
	CHECK(Math::abs(first.y) <= 1);
}

TEST_CASE("[PolygonMesh][UV] Hotspot picks the rectangle with the matching aspect") {
	Ref<PolygonMesh> mesh;
	mesh.instantiate();
	// A 4 x 1 wall facing +Z and a 1 x 4 one beside it.
	int a = mesh->add_vertex(Vector3(0, 1, 0));
	int b = mesh->add_vertex(Vector3(4, 1, 0));
	int c = mesh->add_vertex(Vector3(4, 0, 0));
	int d = mesh->add_vertex(Vector3(0, 0, 0));
	int wide = mesh->add_face(Vector<int>({ a, b, c, d }));
	int e = mesh->add_vertex(Vector3(10, 4, 0));
	int f = mesh->add_vertex(Vector3(11, 4, 0));
	int g = mesh->add_vertex(Vector3(11, 0, 0));
	int h = mesh->add_vertex(Vector3(10, 0, 0));
	int tall = mesh->add_face(Vector<int>({ e, f, g, h }));
	REQUIRE(mesh->get_face_normal(wide).is_equal_approx(Vector3(0, 0, 1)));
	REQUIRE(mesh->get_face_normal(tall).is_equal_approx(Vector3(0, 0, 1)));

	// A 4:1 strip and a square, in UV space of a 512 x 512 texture.
	Vector<Rect2> rects({ Rect2(0.5, 0.25, 0.5, 0.5), Rect2(0, 0, 1, 0.25) });
	mesh->texture_apply_hotspot(Vector<int>({ wide, tall }), rects, true);
	Vector2 mn, mx;
	uv_bounds(mesh, wide, mn, mx);
	CHECK(mn.is_equal_approx(Vector2(0, 0)));
	CHECK(mx.is_equal_approx(Vector2(1, 0.25)));
	// Upright: the top-left corner maps to the rectangle's top-left.
	CHECK(approx(uv_at(mesh, wide, Vector3(0, 1, 0)), Vector2(0, 0)));
	CHECK(approx(uv_at(mesh, wide, Vector3(4, 0, 0)), Vector2(1, 0.25)));
	// The tall face uses the strip turned a quarter.
	uv_bounds(mesh, tall, mn, mx);
	CHECK(mn.is_equal_approx(Vector2(0, 0)));
	CHECK(mx.is_equal_approx(Vector2(1, 0.25)));

	// Without rotation the tall face takes the square.
	mesh->texture_apply_hotspot(Vector<int>({ tall }), rects, false);
	uv_bounds(mesh, tall, mn, mx);
	CHECK(mn.is_equal_approx(Vector2(0.5, 0.25)));
	CHECK(mx.is_equal_approx(Vector2(1, 0.75)));
}

TEST_CASE("[PolygonMesh][UV] Automatic unwrap packs islands into 0-1") {
	Ref<PolygonMesh> mesh = make_box();
	mesh->texture_generate_uvs(all_faces(mesh));
	LocalVector<Rect2> islands;
	for (int f = 0; f < mesh->get_face_count(); f++) {
		Vector2 mn, mx;
		uv_bounds(mesh, f, mn, mx);
		CHECK(mn.x >= -TOL);
		CHECK(mn.y >= -TOL);
		CHECK(mx.x <= 1 + TOL);
		CHECK(mx.y <= 1 + TOL);
		// Square faces stay square.
		CHECK(eq(mx.x - mn.x, mx.y - mn.y));
		CHECK(mx.x - mn.x > 0.1);
		islands.push_back(Rect2(mn, mx - mn));
	}
	for (uint32_t i = 0; i < islands.size(); i++) {
		for (uint32_t j = i + 1; j < islands.size(); j++) {
			CHECK_FALSE(islands[i].grow(-TOL).intersects(islands[j].grow(-TOL)));
		}
	}
	CHECK(mesh->is_valid());
}

TEST_CASE("[SceneTree][PolygonMesh][UV] Materials, face UVs and paint") {
	Ref<PolygonMesh> mesh = make_box();
	int top = find_face(mesh, Vector3(0, 1, 0));
	Vector<Vector2> before = mesh->get_face_uvs(top);

	Ref<StandardMaterial3D> material;
	material.instantiate();
	mesh->set_face_material(Vector<int>({ top }), material);
	CHECK(mesh->get_face_material(top) == material);
	CHECK(mesh->get_face_material(find_face(mesh, Vector3(0, -1, 0))).is_null());
	// No albedo texture: the same 512 texel default, so the UVs stay.
	Vector<Vector2> after = mesh->get_face_uvs(top);
	for (int i = 0; i < before.size(); i++) {
		CHECK(approx(after[i], before[i]));
	}

	Vector<Vector2> uvs({ Vector2(0, 0), Vector2(1, 0), Vector2(1, 1), Vector2(0, 1) });
	mesh->set_face_uvs(top, uvs);
	CHECK(mesh->get_face_uvs(top) == uvs);

	int v = mesh->faces[top].corners[0].vertex;
	int other = -1;
	for (int i = 0; i < mesh->get_vertex_count(); i++) {
		if (mesh->find_corner(top, i) < 0) {
			other = i;
		}
	}
	REQUIRE(other >= 0);
	mesh->set_vertex_color(v, Color(1, 0, 0));
	CHECK(mesh->get_vertex_color(v) == Color(1, 0, 0));
	CHECK(mesh->get_vertex_color(other) == Color(1, 1, 1));
	for (int f : mesh->get_vertex_faces(v)) {
		CHECK(mesh->faces[f].corners[mesh->find_corner(f, v)].color == Color(1, 0, 0));
	}
	mesh->set_vertex_blend(v, Color(0, 1, 0, 0));
	CHECK(mesh->get_vertex_blend(v) == Color(0, 1, 0, 0));
	CHECK(mesh->get_vertex_blend(other) == Color(1, 0, 0, 0));

	mesh->set_face_color(Vector<int>({ top }), Color(0, 0, 1));
	for (const PolygonMesh::Corner &k : mesh->faces[top].corners) {
		CHECK(k.color == Color(0, 0, 1));
	}
	// Corners of other faces on the painted vertex keep their color.
	for (int f : mesh->get_vertex_faces(v)) {
		if (f != top) {
			CHECK(mesh->faces[f].corners[mesh->find_corner(f, v)].color == Color(1, 0, 0));
		}
	}
	CHECK(mesh->is_valid());
}

} // namespace TestPolygonMeshUV
