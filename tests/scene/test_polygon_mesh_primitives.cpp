/**************************************************************************/
/*  test_polygon_mesh_primitives.cpp                                      */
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

TEST_FORCE_LINK(test_polygon_mesh_primitives)

#include "core/templates/hash_set.h"
#include "tests/test_tools.h"
#include "scene/resources/3d/polygon_mesh.h"
#include "scene/resources/3d/primitive_meshes.h"
#include "scene/resources/material.h"
#include "scene/resources/mesh.h"

#ifdef TOOLS_ENABLED
#include "editor/scene/3d/scene_mapping_geometry.h"
#endif // TOOLS_ENABLED

namespace TestPolygonMeshPrimitives {

static const AABB BOUNDS(Vector3(-1, 0.5, 2), Vector3(3, 2, 1.5));

static bool aabb_matches(const AABB &p_a, const AABB &p_b) {
	return p_a.position.distance_to(p_b.position) < 0.0001 && p_a.size.distance_to(p_b.size) < 0.0001;
}

static Vector3 vertex_center(const Ref<PolygonMesh> &p_mesh) {
	Vector3 c;
	for (const Vector3 &v : p_mesh->vertices) {
		c += v;
	}
	return p_mesh->vertices.is_empty() ? c : c / p_mesh->vertices.size();
}

// Every edge has exactly two faces, the faces have non-zero normals, and the area-weighted
// normals cancel (a closed, consistently outward-oriented surface).
static void check_closed(const Ref<PolygonMesh> &p_mesh) {
	REQUIRE(p_mesh.is_valid());
	CHECK(p_mesh->is_valid());
	CHECK(p_mesh->get_face_count() > 0);
	CHECK(p_mesh->find_open_edges().is_empty());
	int bad_edges = 0;
	for (const Vector2i &e : p_mesh->get_edges()) {
		if (p_mesh->get_edge_faces(e).size() != 2) {
			bad_edges++;
		}
	}
	CHECK(bad_edges == 0);
	Vector3 sum;
	real_t area = 0;
	for (int f = 0; f < p_mesh->get_face_count(); f++) {
		CHECK(p_mesh->get_face_normal(f).length() > 0.5);
		sum += p_mesh->get_face_normal(f) * p_mesh->get_face_area(f);
		area += p_mesh->get_face_area(f);
	}
	CHECK(sum.length() < 0.0001 * MAX(real_t(1), area));
	// Positive enclosed volume (divergence theorem): normals point out, not in.
	real_t volume = 0;
	for (int f = 0; f < p_mesh->get_face_count(); f++) {
		volume += p_mesh->get_face_center(f).dot(p_mesh->get_face_normal(f)) * p_mesh->get_face_area(f) / 3;
	}
	CHECK(volume > 0);
}

static void check_convex_outward(const Ref<PolygonMesh> &p_mesh) {
	Vector3 center = vertex_center(p_mesh);
	int inward = 0;
	for (int f = 0; f < p_mesh->get_face_count(); f++) {
		if (p_mesh->get_face_normal(f).dot(p_mesh->get_face_center(f) - center) <= 0) {
			inward++;
		}
	}
	CHECK(inward == 0);
}

// Grid UVs: every face has a mapping at the default scale.
static void check_grid_uvs(const Ref<PolygonMesh> &p_mesh) {
	for (int f = 0; f < p_mesh->get_face_count(); f++) {
		bool varies = false;
		for (const PolygonMesh::Corner &k : p_mesh->faces[f].corners) {
			varies = varies || !k.uv.is_equal_approx(p_mesh->faces[f].corners[0].uv);
		}
		CHECK(varies);
	}
}

TEST_CASE("[SceneTree][PolygonMesh][Primitives] Box, hollow box and wedge") {
	Ref<PolygonMesh> box = PolygonMesh::create_box(BOUNDS);
	CHECK(box->get_vertex_count() == 8);
	CHECK(box->get_face_count() == 6);
	for (int f = 0; f < 6; f++) {
		CHECK(box->faces[f].corners.size() == 4);
	}
	check_closed(box);
	check_convex_outward(box);
	check_grid_uvs(box);
	CHECK(aabb_matches(box->get_aabb(), BOUNDS));

	Ref<StandardMaterial3D> material;
	material.instantiate();
	Ref<PolygonMesh> textured = PolygonMesh::create_box(BOUNDS, material);
	CHECK(textured->get_material_count() == 1);
	CHECK(textured->get_face_material(0) == material);

	Ref<PolygonMesh> hollow = PolygonMesh::create_hollow_box(BOUNDS, 0.25);
	CHECK(hollow->get_vertex_count() == 16);
	CHECK(hollow->get_face_count() == 12);
	check_closed(hollow);
	CHECK(aabb_matches(hollow->get_aabb(), BOUNDS));
	// Inner faces face the hollow, outer ones face away from it.
	Vector3 center = BOUNDS.get_center();
	for (int f = 0; f < hollow->get_face_count(); f++) {
		Vector3 c = hollow->get_face_center(f);
		Vector3 n = hollow->get_face_normal(f);
		bool outer = false;
		for (int a = 0; a < 3; a++) {
			outer = outer || Math::is_equal_approx(c[a], BOUNDS.position[a]) || Math::is_equal_approx(c[a], BOUNDS.get_end()[a]);
		}
		CHECK((n.dot(c - center) > 0) == outer);
	}

	Ref<PolygonMesh> wedge = PolygonMesh::create_wedge(BOUNDS);
	CHECK(wedge->get_vertex_count() == 6);
	CHECK(wedge->get_face_count() == 5);
	check_closed(wedge);
	check_convex_outward(wedge);
	check_grid_uvs(wedge);
	CHECK(aabb_matches(wedge->get_aabb(), BOUNDS));
}

TEST_CASE("[PolygonMesh][Primitives] Boxes far from the origin weld their corners") {
	// The weld grid is 0.1 mm; 32-bit grid keys overflowed past about 200 m.
	Ref<PolygonMesh> box = PolygonMesh::create_box(AABB(Vector3(500000, -300000, 250000), Vector3(4, 4, 4)));
	CHECK(box->is_valid());
	CHECK(box->get_vertex_count() == 8);
	CHECK(box->get_face_count() == 6);
}

TEST_CASE("[PolygonMesh][Primitives] Round primitives") {
	Ref<PolygonMesh> cylinder = PolygonMesh::create_cylinder(BOUNDS, 12);
	CHECK(cylinder->get_vertex_count() == 24);
	CHECK(cylinder->get_face_count() == 14);
	check_closed(cylinder);
	check_convex_outward(cylinder);
	check_grid_uvs(cylinder);
	CHECK(aabb_matches(cylinder->get_aabb(), BOUNDS));

	Ref<PolygonMesh> odd = PolygonMesh::create_cylinder(BOUNDS, 5);
	check_closed(odd);
	CHECK(aabb_matches(odd->get_aabb(), BOUNDS));

	Ref<PolygonMesh> tube = PolygonMesh::create_cylinder(BOUNDS, 12, false);
	CHECK(tube->get_face_count() == 12);
	CHECK(tube->find_open_edges().size() == 24);
	CHECK(tube->is_valid());

	Ref<PolygonMesh> cone = PolygonMesh::create_cone(BOUNDS, 8);
	CHECK(cone->get_vertex_count() == 9);
	CHECK(cone->get_face_count() == 9);
	check_closed(cone);
	check_convex_outward(cone);
	CHECK(aabb_matches(cone->get_aabb(), BOUNDS));

	Ref<PolygonMesh> sphere = PolygonMesh::create_sphere(BOUNDS, 8, 6);
	CHECK(sphere->get_vertex_count() == 2 + 8 * 5);
	CHECK(sphere->get_face_count() == 8 * 6);
	check_closed(sphere);
	check_convex_outward(sphere);
	check_grid_uvs(sphere);
	CHECK(aabb_matches(sphere->get_aabb(), BOUNDS));

	Ref<PolygonMesh> torus = PolygonMesh::create_torus(BOUNDS, 12, 8, 0.25);
	CHECK(torus->get_vertex_count() == 96);
	CHECK(torus->get_face_count() == 96);
	check_closed(torus);
	CHECK(aabb_matches(torus->get_aabb(), BOUNDS));
}

TEST_CASE("[PolygonMesh][Primitives] Counts above the maximum are reported and capped") {
	const int max = PolygonMesh::MAX_PRIMITIVE_COUNT;
	ErrorDetector errors;
	Ref<PolygonMesh> at_max = PolygonMesh::create_cylinder(BOUNDS, max);
	CHECK_FALSE(errors.has_error);
	CHECK(at_max->get_face_count() == max + 2);

	ERR_PRINT_OFF;
	Ref<PolygonMesh> cylinder = PolygonMesh::create_cylinder(BOUNDS, 100000000);
	CHECK(errors.has_error);
	CHECK(cylinder->get_face_count() == max + 2);
	CHECK(PolygonMesh::create_cone(BOUNDS, 1 << 30)->get_face_count() == max + 1);
	Ref<PolygonMesh> sphere = PolygonMesh::create_sphere(BOUNDS, 1 << 30, 1 << 30);
	CHECK(sphere->get_face_count() == max * max);
	CHECK(PolygonMesh::create_torus(BOUNDS, 1 << 30, 1 << 30)->get_face_count() == max * max);
	CHECK(PolygonMesh::create_stairs(BOUNDS, 1 << 30)->is_valid());
	CHECK(PolygonMesh::create_arch(BOUNDS, 1 << 30, 0.2)->is_valid());
	CHECK(PolygonMesh::create_plane(BOUNDS, 1 << 30, 1 << 30)->get_face_count() == (max + 1) * (max + 1));
	ERR_PRINT_ON;
}

TEST_CASE("[PolygonMesh][Primitives] Stairs, arch and doorway") {
	Ref<PolygonMesh> stairs = PolygonMesh::create_stairs(BOUNDS, 4);
	CHECK(stairs->get_vertex_count() == 20);
	CHECK(stairs->get_face_count() == 12);
	check_closed(stairs);
	check_grid_uvs(stairs);
	CHECK(aabb_matches(stairs->get_aabb(), BOUNDS));
	// Treads face up, the first riser faces +Z at the front.
	int treads = 0;
	for (int f = 0; f < stairs->get_face_count(); f++) {
		if (stairs->get_face_normal(f).is_equal_approx(Vector3(0, 1, 0))) {
			treads++;
		}
	}
	CHECK(treads == 4);

	Ref<PolygonMesh> steps = PolygonMesh::create_stairs(BOUNDS, 4, false);
	CHECK(steps->get_vertex_count() == 32);
	CHECK(steps->get_face_count() == 24);
	check_closed(steps);
	CHECK(aabb_matches(steps->get_aabb(), BOUNDS));

	Ref<PolygonMesh> arch = PolygonMesh::create_arch(BOUNDS, 8, 0.3);
	CHECK(arch->get_vertex_count() == 36);
	CHECK(arch->get_face_count() == 34);
	check_closed(arch);
	check_grid_uvs(arch);
	CHECK(aabb_matches(arch->get_aabb(), BOUNDS));

	Ref<PolygonMesh> shallow = PolygonMesh::create_arch(BOUNDS, 6, 0.2, 90);
	check_closed(shallow);
	CHECK(aabb_matches(shallow->get_aabb(), BOUNDS));

	Ref<PolygonMesh> ring = PolygonMesh::create_arch(BOUNDS, 8, 0.3, 360);
	CHECK(ring->get_vertex_count() == 32);
	CHECK(ring->get_face_count() == 32);
	check_closed(ring);
	CHECK(aabb_matches(ring->get_aabb(), BOUNDS));

	AABB wall(Vector3(0, 0, 0), Vector3(4, 3, 0.5));
	Ref<PolygonMesh> door = PolygonMesh::create_doorway(wall, Vector2(1, 2));
	CHECK(door->get_face_count() == 22);
	check_closed(door);
	check_grid_uvs(door);
	CHECK(aabb_matches(door->get_aabb(), wall));
	// No face covers the opening: a ray through it hits nothing.
	for (int f = 0; f < door->get_face_count(); f++) {
		Vector3 n = door->get_face_normal(f);
		if (Math::abs(n.z) > 0.9) {
			Vector3 c = door->get_face_center(f);
			CHECK_FALSE((c.x > 1.6 && c.x < 2.4 && c.y < 1.9));
		}
	}

	Ref<PolygonMesh> arched = PolygonMesh::create_doorway(wall, Vector2(1, 2), true, 8);
	CHECK(arched->get_face_count() == 45);
	check_closed(arched);
	CHECK(aabb_matches(arched->get_aabb(), wall));
}

TEST_CASE("[PolygonMesh][Primitives] Plane, outline and walls") {
	Ref<PolygonMesh> plane = PolygonMesh::create_plane(AABB(Vector3(-1, 0, -1), Vector3(3, 0, 4)), 2, 3);
	CHECK(plane->get_face_count() == 12);
	CHECK(plane->get_vertex_count() == 20);
	CHECK(plane->find_open_edges().size() == 14);
	for (int f = 0; f < plane->get_face_count(); f++) {
		CHECK(plane->get_face_normal(f).is_equal_approx(Vector3(0, 1, 0)));
	}
	CHECK(aabb_matches(plane->get_aabb(), AABB(Vector3(-1, 0, -1), Vector3(3, 0, 4))));
	check_grid_uvs(plane);

	// An L shape, given in both windings.
	Vector<Vector2> outline({ Vector2(0, 0), Vector2(2, 0), Vector2(2, 1), Vector2(1, 1), Vector2(1, 2), Vector2(0, 2) });
	for (int pass = 0; pass < 2; pass++) {
		Vector<Vector2> points = outline;
		if (pass == 1) {
			points.reverse();
		}
		Ref<PolygonMesh> prism = PolygonMesh::create_from_outline(points, 2);
		CHECK(prism->get_vertex_count() == 12);
		CHECK(prism->get_face_count() == 8);
		check_closed(prism);
		check_grid_uvs(prism);
		CHECK(aabb_matches(prism->get_aabb(), AABB(Vector3(0, 0, 0), Vector3(2, 2, 2))));
		int up = 0;
		for (int f = 0; f < prism->get_face_count(); f++) {
			if (prism->get_face_normal(f).is_equal_approx(Vector3(0, 1, 0))) {
				up++;
				CHECK(Math::is_equal_approx(prism->get_face_center(f).y, 2));
			}
		}
		CHECK(up == 1);
	}
	Ref<PolygonMesh> flat = PolygonMesh::create_from_outline(outline, 0);
	CHECK(flat->get_face_count() == 1);
	CHECK(flat->get_face_normal(0).is_equal_approx(Vector3(0, 1, 0)));

	Ref<PolygonMesh> open_walls = PolygonMesh::create_walls(Vector<Vector2>({ Vector2(0, 0), Vector2(4, 0), Vector2(4, 3) }), 3, 0.2, false);
	CHECK(open_walls->get_vertex_count() == 12);
	CHECK(open_walls->get_face_count() == 10);
	check_closed(open_walls);
	CHECK(aabb_matches(open_walls->get_aabb(), AABB(Vector3(-0.0, 0, -0.1), Vector3(4.1, 3, 3.1))));

	for (int pass = 0; pass < 2; pass++) {
		Vector<Vector2> square({ Vector2(0, 0), Vector2(4, 0), Vector2(4, 4), Vector2(0, 4) });
		if (pass == 1) {
			square.reverse();
		}
		Ref<PolygonMesh> room = PolygonMesh::create_walls(square, 3, 0.2, true);
		CHECK(room->get_vertex_count() == 16);
		CHECK(room->get_face_count() == 16);
		check_closed(room);
		CHECK(aabb_matches(room->get_aabb(), AABB(Vector3(-0.1, 0, -0.1), Vector3(4.2, 3, 4.2))));
	}
}

TEST_CASE("[SceneTree][PolygonMesh][Primitives] Import a triangle mesh") {
	Ref<BoxMesh> box_mesh;
	box_mesh.instantiate();
	box_mesh->set_size(Vector3(2, 1, 3));

	Ref<PolygonMesh> merged = PolygonMesh::create_from_mesh(box_mesh, true);
	CHECK(merged->get_vertex_count() == 8);
	CHECK(merged->get_face_count() == 6);
	for (int f = 0; f < merged->get_face_count(); f++) {
		CHECK(merged->faces[f].corners.size() == 4);
	}
	check_closed(merged);
	check_convex_outward(merged);
	CHECK(aabb_matches(merged->get_aabb(), AABB(Vector3(-1, -0.5, -1.5), Vector3(2, 1, 3))));
	// Per-corner UVs survive: the corners of each face map to four distinct UVs.
	for (int f = 0; f < merged->get_face_count(); f++) {
		HashSet<Vector2> uvs;
		for (const PolygonMesh::Corner &k : merged->faces[f].corners) {
			uvs.insert(k.uv);
		}
		CHECK(uvs.size() == 4);
	}

	Ref<PolygonMesh> triangles = PolygonMesh::create_from_mesh(box_mesh, false);
	CHECK(triangles->get_vertex_count() == 8);
	CHECK(triangles->get_face_count() == 12);
	check_closed(triangles);

	// A subdivided plane merges into one polygon, dropping the straight-through border vertices.
	Ref<PlaneMesh> plane_mesh;
	plane_mesh.instantiate();
	plane_mesh->set_subdivide_width(3);
	plane_mesh->set_subdivide_depth(3);
	Ref<PolygonMesh> plane = PolygonMesh::create_from_mesh(plane_mesh, true);
	CHECK(plane->get_face_count() == 1);
	CHECK(plane->get_vertex_count() == 4);
	CHECK(plane->get_face_normal(0).is_equal_approx(Vector3(0, 1, 0)));
	CHECK(plane->is_valid());
}

#ifdef TOOLS_ENABLED
TEST_CASE("[SceneTree][PolygonMesh][Primitives] Legacy mapping meshes") {
	SceneMappingGeometry g = SceneMappingGeometry::box();
	g.colors.write[0] = Color(1, 0, 0);
	g.faces.write[0].uv.write[0] = Vector2(2, 3);
	Ref<ArrayMesh> legacy = g.to_mesh();
	REQUIRE(legacy.is_valid());

	Ref<PolygonMesh> mesh = PolygonMesh::create_from_legacy_mapping_mesh(legacy);
	CHECK(mesh->get_vertex_count() == 8);
	CHECK(mesh->get_face_count() == 6);
	check_closed(mesh);
	check_convex_outward(mesh);
	for (int f = 0; f < g.faces.size(); f++) {
		REQUIRE(mesh->faces[f].corners.size() == uint32_t(g.faces[f].vertices.size()));
		for (int i = 0; i < g.faces[f].vertices.size(); i++) {
			CHECK(mesh->faces[f].corners[i].vertex == g.faces[f].vertices[i]);
			CHECK(mesh->faces[f].corners[i].uv == g.faces[f].uv[i]);
			CHECK(mesh->faces[f].corners[i].color == g.colors[g.faces[f].vertices[i]]);
		}
	}
	CHECK(mesh->get_vertex_color(0) == Color(1, 0, 0));
	CHECK(mesh->get_aabb().is_equal_approx(AABB(Vector3(-1, -1, -1), Vector3(2, 2, 2))));

	// Without the meta the triangles are imported and merged back into quads. The edited
	// corner above breaks the affine UV mapping of face 0, so start from an unedited box.
	Ref<ArrayMesh> plain = SceneMappingGeometry::box().to_mesh();
	plain->remove_meta("_iron_mapping");
	Ref<PolygonMesh> imported = PolygonMesh::create_from_legacy_mapping_mesh(plain);
	CHECK(imported->get_vertex_count() == 8);
	CHECK(imported->get_face_count() == 6);
	check_closed(imported);
}
#endif // TOOLS_ENABLED

} // namespace TestPolygonMeshPrimitives
