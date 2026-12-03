/**************************************************************************/
/*  test_polygon_mesh_brush.cpp                                           */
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

TEST_FORCE_LINK(test_polygon_mesh_brush)

#include "core/math/transform_3d.h"
#include "scene/resources/3d/polygon_mesh_brush.h"
#include "scene/resources/material.h"

namespace TestPolygonMeshBrush {

// A 4 x 4 m floor at y = 0 with a vertex every meter (25 vertices, 16 quads).
static Ref<PolygonMesh> make_floor() {
	return PolygonMesh::create_plane(AABB(Vector3(-2, 0, -2), Vector3(4, 0, 4)), 3, 3);
}

static int find_vertex(const Ref<PolygonMesh> &p_mesh, const Vector3 &p_position) {
	for (int v = 0; v < p_mesh->get_vertex_count(); v++) {
		if (p_mesh->vertices[v].is_equal_approx(p_position)) {
			return v;
		}
	}
	return -1;
}

static Ref<PolygonMeshBrush> make_brush(real_t p_radius = 1.0, real_t p_strength = 1.0, real_t p_hardness = 1.0) {
	Ref<PolygonMeshBrush> brush;
	brush.instantiate();
	brush->set_radius(p_radius);
	brush->set_strength(p_strength);
	brush->set_hardness(p_hardness);
	return brush;
}

TEST_CASE("[SceneTree][PolygonMeshBrush] Falloff follows hardness") {
	Ref<PolygonMeshBrush> brush = make_brush(2.0, 1.0, 0.5);
	CHECK(brush->get_falloff(0.0) == doctest::Approx(1.0));
	CHECK(brush->get_falloff(1.0) == doctest::Approx(1.0));
	CHECK(brush->get_falloff(1.5) == doctest::Approx(0.5));
	CHECK(brush->get_falloff(2.0) == doctest::Approx(0.0));
	CHECK(brush->get_falloff(3.0) == doctest::Approx(0.0));
	brush->set_hardness(0.0);
	CHECK(brush->get_falloff(1.0) == doctest::Approx(0.5));
	brush->set_hardness(1.0);
	CHECK(brush->get_falloff(1.99) == doctest::Approx(1.0));
	brush->set_hardness(4.0);
	CHECK(brush->get_hardness() == doctest::Approx(1.0));
}

TEST_CASE("[SceneTree][PolygonMeshBrush] Paint channels respect the mask") {
	Color c = PolygonMeshBrush::apply_paint(Color(1, 1, 1, 1), Color(1, 0, 0, 0), Color(1, 1, 1, 0), 0.5);
	CHECK(c.is_equal_approx(Color(1, 0.5, 0.5, 1)));
	c = PolygonMeshBrush::apply_paint(Color(1, 0, 0, 0), Color(0, 1, 0, 0), Color(0, 1, 0, 0), 1.0);
	CHECK(c.is_equal_approx(Color(1, 1, 0, 0)));
}

TEST_CASE("[SceneTree][PolygonMeshBrush] Color paint, erase and backfaces") {
	Ref<PolygonMesh> mesh = make_floor();
	REQUIRE(mesh->get_face_normal(0).is_equal_approx(Vector3(0, 1, 0)));
	int center = find_vertex(mesh, Vector3(0, 0, 0));
	int edge = find_vertex(mesh, Vector3(2, 0, 2));
	REQUIRE(center >= 0);
	REQUIRE(edge >= 0);
	Ref<PolygonMeshBrush> brush = make_brush(0.5);
	brush->set_color(Color(1, 0, 0));

	// Seen from below, the floor faces away: nothing is painted unless backfaces are allowed.
	CHECK(brush->paint(mesh, Transform3D(), Vector3(), Vector3(0, -1, 0)) == 0);
	brush->set_paint_backfacing(true);
	CHECK(brush->paint(mesh, Transform3D(), Vector3(), Vector3(0, -1, 0)) == 4);
	brush->set_paint_backfacing(false);

	CHECK(mesh->get_vertex_color(center).is_equal_approx(Color(1, 0, 0)));
	CHECK(mesh->get_vertex_color(edge).is_equal_approx(Color(1, 1, 1)));
	CHECK(brush->paint(mesh, Transform3D(), Vector3(), Vector3(0, 1, 0), true) == 4);
	CHECK(mesh->get_vertex_color(center).is_equal_approx(Color(1, 1, 1)));

	// The transform places the mesh: paint at the moved center.
	Transform3D moved(Basis(), Vector3(10, 0, 0));
	CHECK(brush->paint(mesh, moved, Vector3(10, 0, 0), Vector3(0, 1, 0)) == 4);
	CHECK(mesh->get_vertex_color(center).is_equal_approx(Color(1, 0, 0)));
}

TEST_CASE("[SceneTree][PolygonMeshBrush] Strokes drop dabs by spacing") {
	Ref<PolygonMesh> mesh = make_floor();
	int center = find_vertex(mesh, Vector3(0, 0, 0));
	Ref<PolygonMeshBrush> brush = make_brush(0.5, 0.5);
	brush->set_spacing(0.2);
	brush->set_color(Color(0, 0, 0));
	brush->begin_stroke(mesh, Transform3D(), Vector3(), Vector3(0, 1, 0));
	CHECK(brush->is_stroke_active());
	CHECK(brush->paint(mesh, Transform3D(), Vector3(), Vector3(0, 1, 0)) > 0);
	CHECK(mesh->get_vertex_color(center).r == doctest::Approx(0.5));
	CHECK(brush->paint(mesh, Transform3D(), Vector3(0.05, 0, 0), Vector3(0, 1, 0)) == 0);
	CHECK(brush->paint(mesh, Transform3D(), Vector3(0.1, 0, 0), Vector3(0, 1, 0)) == 0);
	CHECK(brush->paint(mesh, Transform3D(), Vector3(0.0, 0, 0), Vector3(0, 1, 0)) > 0);
	CHECK(mesh->get_vertex_color(center).r == doctest::Approx(0.25));
	brush->end_stroke();
	CHECK_FALSE(brush->is_stroke_active());
}

TEST_CASE("[SceneTree][PolygonMeshBrush] Blend channels and limits") {
	Ref<PolygonMesh> mesh = make_floor();
	Ref<StandardMaterial3D> stone;
	stone.instantiate();
	int center = find_vertex(mesh, Vector3(0, 0, 0));
	Vector<int> around = mesh->get_vertex_faces(center);
	REQUIRE(around.size() == 4);
	mesh->set_face_material({ around[0] }, stone);

	Ref<PolygonMeshBrush> brush = make_brush(0.5);
	brush->set_paint_mode(PolygonMeshBrush::PAINT_BLEND);
	brush->set_blend(Color(0, 0, 1, 0));
	brush->set_blend_channels(PolygonMeshBrush::BLEND_CHANNEL_B);

	// Only the stone face's corner may change.
	brush->set_limit_to_material(true);
	brush->set_material(stone);
	CHECK(brush->paint(mesh, Transform3D(), Vector3(), Vector3(0, 1, 0)) == 1);
	int c0 = mesh->find_corner(around[0], center);
	int c1 = mesh->find_corner(around[1], center);
	CHECK(mesh->faces[around[0]].corners[c0].blend.is_equal_approx(Color(1, 0, 1, 0)));
	CHECK(mesh->faces[around[1]].corners[c1].blend.is_equal_approx(Color(1, 0, 0, 0)));
	brush->set_limit_to_material(false);

	// A face limit allows the corners of that face only.
	brush->set_limit_mode(PolygonMeshBrush::LIMIT_FACES);
	brush->set_limit_faces({ around[1] });
	CHECK(brush->is_face_allowed(mesh, around[1]));
	CHECK(brush->is_corner_allowed(mesh, around[1], c1));
	CHECK_FALSE(brush->is_corner_allowed(mesh, around[2], mesh->find_corner(around[2], center)));
	CHECK(brush->paint(mesh, Transform3D(), Vector3(), Vector3(0, 1, 0)) == 1);
	CHECK(mesh->faces[around[1]].corners[c1].blend.is_equal_approx(Color(1, 0, 1, 0)));

	// A vertex limit allows every corner on the vertex.
	brush->set_limit_mode(PolygonMeshBrush::LIMIT_VERTICES);
	brush->set_limit_vertices({ center });
	brush->set_blend(Color(0, 1, 0, 0));
	brush->set_blend_channels(PolygonMeshBrush::BLEND_CHANNEL_R | PolygonMeshBrush::BLEND_CHANNEL_G | PolygonMeshBrush::BLEND_CHANNEL_B | PolygonMeshBrush::BLEND_CHANNEL_A);
	CHECK(brush->paint(mesh, Transform3D(), Vector3(), Vector3(0, 1, 0)) == 4);
	CHECK(mesh->get_vertex_blend(center).is_equal_approx(Color(0, 1, 0, 0)));

	// An edge limit allows the corners around both of its vertices.
	brush->set_limit_mode(PolygonMeshBrush::LIMIT_EDGES);
	int right = find_vertex(mesh, Vector3(1, 0, 0));
	TypedArray<Vector2i> edges;
	edges.push_back(PolygonMesh::make_edge(center, right));
	brush->set_limit_edges(edges);
	CHECK(brush->is_vertex_allowed(mesh, right));
	CHECK_FALSE(brush->is_vertex_allowed(mesh, find_vertex(mesh, Vector3(-1, 0, 0))));
	CHECK(brush->get_brush_vertices(mesh, Transform3D(), Vector3(), Vector3(0, 1, 0), 2.0).size() == 2);
}

TEST_CASE("[SceneTree][PolygonMeshBrush] Raise, lower, flatten and normal modes") {
	Ref<PolygonMesh> mesh = make_floor();
	int center = find_vertex(mesh, Vector3(0, 0, 0));
	int side = find_vertex(mesh, Vector3(1, 0, 0));
	Ref<PolygonMeshBrush> brush = make_brush(1.5, 0.5, 1.0);
	brush->set_displace_amplitude(0.4);
	brush->set_spacing(0.0);
	brush->set_normal_mode(PolygonMeshBrush::NORMAL_STROKE);
	Vector3 up(0, 1, 0);
	brush->begin_stroke(mesh, Transform3D(), Vector3(), up);
	CHECK(brush->displace(mesh, Transform3D(), Vector3(), up, Vector3(0, 5, 0), -up) == 9);
	CHECK(mesh->vertices[center].y == doctest::Approx(0.2));
	CHECK(mesh->vertices[side].y == doctest::Approx(0.2));
	brush->end_stroke();

	// Ctrl lowers.
	CHECK(brush->displace(mesh, Transform3D(), Vector3(), up, Vector3(0, 5, 0), -up, true) == 9);
	CHECK(mesh->vertices[center].y == doctest::Approx(0.0));

	// Flatten toward the plane under the stroke start; raise-only leaves points above it.
	brush->displace(mesh, Transform3D(), Vector3(), up, Vector3(0, 5, 0), -up);
	brush->set_displace_mode(PolygonMeshBrush::DISPLACE_FLATTEN);
	brush->set_strength(1.0);
	brush->set_flatten_mode(PolygonMeshBrush::FLATTEN_RAISE_ONLY);
	brush->begin_stroke(mesh, Transform3D(), Vector3(), up);
	CHECK(brush->displace(mesh, Transform3D(), Vector3(), up, Vector3(0, 5, 0), -up) == 0);
	brush->set_flatten_mode(PolygonMeshBrush::FLATTEN_CENTER);
	CHECK(brush->displace(mesh, Transform3D(), Vector3(), up, Vector3(0, 5, 0), -up) == 9);
	CHECK(mesh->vertices[center].y == doctest::Approx(0.0));
	brush->end_stroke();

	// World axes become mesh-local directions; the view normal points at the camera.
	Transform3D turned(Basis(Vector3(0, 0, 1), Math::PI / 2), Vector3());
	brush->set_normal_mode(PolygonMeshBrush::NORMAL_X);
	CHECK(brush->get_displace_normal(mesh, turned, Vector3(), Vector3(1, 0, 0), Vector3()).is_equal_approx(Vector3(0, -1, 0)));
	brush->set_normal_mode(PolygonMeshBrush::NORMAL_VIEW);
	CHECK(brush->get_displace_normal(mesh, Transform3D(), Vector3(), up, Vector3(0, 0, -1)).is_equal_approx(Vector3(0, 0, 1)));
	brush->set_normal_mode(PolygonMeshBrush::NORMAL_AVERAGE);
	CHECK(brush->get_displace_normal(mesh, Transform3D(), Vector3(), up, Vector3()).is_equal_approx(up));
}

TEST_CASE("[SceneTree][PolygonMeshBrush] Smooth, pinch, move and vertex limits") {
	Ref<PolygonMesh> mesh = make_floor();
	int center = find_vertex(mesh, Vector3(0, 0, 0));
	int side = find_vertex(mesh, Vector3(1, 0, 0));
	Vector3 up(0, 1, 0);

	// Smoothing a spike pulls it back toward its neighbours.
	mesh->vertices[center].y = 1.0;
	Ref<PolygonMeshBrush> brush = make_brush(0.5, 1.0, 1.0);
	CHECK(brush->displace(mesh, Transform3D(), Vector3(0, 1, 0), up, Vector3(0, 5, 0), -up, false, true) == 1);
	CHECK(mesh->vertices[center].y == doctest::Approx(0.0));

	// Pinch pulls toward the brush center, never past it.
	brush->set_radius(1.5);
	brush->set_displace_mode(PolygonMeshBrush::DISPLACE_PINCH);
	brush->set_strength(0.25);
	brush->displace(mesh, Transform3D(), Vector3(), up, Vector3(0, 5, 0), -up);
	CHECK(mesh->vertices[side].x == doctest::Approx(0.9));
	CHECK(mesh->vertices[center].is_equal_approx(Vector3()));
	brush->displace(mesh, Transform3D(), Vector3(), up, Vector3(0, 5, 0), -up, true);
	CHECK(mesh->vertices[side].x == doctest::Approx(1.0));

	// Move drags along the plane facing the camera, here 0.5 m along x.
	brush->set_displace_mode(PolygonMeshBrush::DISPLACE_MOVE);
	brush->set_limit_mode(PolygonMeshBrush::LIMIT_VERTICES);
	brush->set_limit_vertices({ center });
	brush->begin_stroke(mesh, Transform3D(), Vector3(), up);
	CHECK(brush->displace(mesh, Transform3D(), Vector3(), up, Vector3(0.5, 0, 5), Vector3(0, 0, -1)) == 1);
	CHECK(mesh->vertices[center].is_equal_approx(Vector3(0.5, 0, 0)));
	CHECK(mesh->vertices[side].x == doctest::Approx(1.0));
	brush->end_stroke();
}

TEST_CASE("[SceneTree][PolygonMeshBrush] Fills: flood, invert, reset, noise, curvature, occlusion") {
	Ref<PolygonMesh> mesh = make_floor();
	Ref<PolygonMeshBrush> brush = make_brush();
	brush->set_color(Color(1, 0, 0));
	CHECK(brush->fill(mesh) == 64);
	CHECK(mesh->get_vertex_color(0).is_equal_approx(Color(1, 0, 0)));
	CHECK(brush->invert_fill(mesh) == 64);
	CHECK(mesh->get_vertex_color(0).is_equal_approx(Color(0, 1, 1)));
	CHECK(brush->reset_fill(mesh) == 64);
	CHECK(mesh->get_vertex_color(0).is_equal_approx(Color(1, 1, 1)));

	// Noise is deterministic, varied and in range.
	real_t lo = 1, hi = 0;
	for (int i = 0; i < 64; i++) {
		real_t n = PolygonMeshBrush::perlin_noise(Vector3(i * 0.37, i * 0.11, i * 0.53));
		lo = MIN(lo, n);
		hi = MAX(hi, n);
		CHECK(n == doctest::Approx(PolygonMeshBrush::perlin_noise(Vector3(i * 0.37, i * 0.11, i * 0.53))));
	}
	CHECK(lo >= 0.0);
	CHECK(hi <= 1.0);
	CHECK(hi - lo > 0.3);
	brush->set_fill_mode(PolygonMeshBrush::FILL_NOISE);
	brush->set_noise_contrast(1.0);
	brush->set_noise_scale(0.7);
	brush->set_noise_seed(3);
	brush->fill(mesh);
	bool any_red = false, any_white = false;
	for (int v = 0; v < mesh->get_vertex_count(); v++) {
		Color c = mesh->get_vertex_color(v);
		any_red = any_red || c.g < 0.5;
		any_white = any_white || c.g > 0.5;
	}
	CHECK(any_red);
	CHECK(any_white);

	// Curvature paints convex corners of a box but not a flat floor.
	brush->set_fill_mode(PolygonMeshBrush::FILL_CURVATURE);
	brush->reset_fill(mesh);
	CHECK(brush->fill(mesh) == 0);
	Ref<PolygonMesh> box = PolygonMesh::create_box(AABB(Vector3(-1, -1, -1), Vector3(2, 2, 2)));
	CHECK(brush->get_curvature_falloff(box, 0) == doctest::Approx(1.0));
	brush->set_curvature_angle(180);
	CHECK(brush->get_curvature_falloff(box, 0) == doctest::Approx(0.5));

	// Occlusion: a wall standing at the floor's +x edge darkens the vertices next to it only.
	Ref<PolygonMesh> wall = PolygonMesh::create_box(AABB(Vector3(2, 0, -2), Vector3(0.5, 2, 4)));
	Array occluders;
	occluders.push_back(wall);
	occluders.push_back(Transform3D());
	brush->set_occlusion_radius(1.0);
	CHECK(brush->get_occlusion_falloff(mesh, Transform3D(), Vector3(1.9, 0, 0), Vector3(0, 1, 0), occluders) > 0.5);
	CHECK(brush->get_occlusion_falloff(mesh, Transform3D(), Vector3(-2, 0, 0), Vector3(0, 1, 0), occluders) == doctest::Approx(0.0));
	brush->set_fill_mode(PolygonMeshBrush::FILL_OCCLUSION);
	brush->reset_fill(mesh);
	brush->fill(mesh, Transform3D(), occluders);
	// The edge vertex touches the wall: rays leaving through the wall's far side count.
	CHECK(mesh->get_vertex_color(find_vertex(mesh, Vector3(2, 0, 0))).g < 0.75);
	CHECK(mesh->get_vertex_color(find_vertex(mesh, Vector3(-2, 0, 0))).is_equal_approx(Color(1, 1, 1)));
}

} // namespace TestPolygonMeshBrush
