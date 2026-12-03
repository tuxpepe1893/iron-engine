/**************************************************************************/
/*  test_scene_mapping.cpp                                                */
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

TEST_FORCE_LINK(test_scene_mapping)

#ifdef TOOLS_ENABLED
#include "core/io/resource_loader.h"
#include "core/io/resource_saver.h"
#include "editor/scene/3d/mapping/mapping_editor_plugin.h"
#include "editor/scene/3d/scene_mapping_geometry.h"
#include "scene/3d/mesh_instance_3d.h"
#include "scene/3d/physics/collision_shape_3d.h"
#include "scene/3d/physics/static_body_3d.h"
#include "scene/resources/3d/concave_polygon_shape_3d.h"
#include "tests/test_utils.h"

namespace TestSceneMapping {

static void check_geometry(const SceneMappingGeometry &g) {
	CHECK(g.is_valid());
	for (int fi = 0; fi < g.faces.size(); fi++) {
		Vector<int> tris = g.triangles(fi);
		CHECK(tris.size() == (g.faces[fi].vertices.size() - 2) * 3);
		for (int i = 0; i < tris.size(); i += 3) {
			Vector3 a = g.vertices[g.faces[fi].vertices[tris[i]]];
			Vector3 b = g.vertices[g.faces[fi].vertices[tris[i + 1]]];
			Vector3 c = g.vertices[g.faces[fi].vertices[tris[i + 2]]];
			CHECK((c - a).cross(b - a).dot(g.normal(fi)) > 0);
		}
	}
}

TEST_CASE("[SceneMapping] Box winding and editable serialization") {
	SceneMappingGeometry g = SceneMappingGeometry::box();
	CHECK(g.vertices.size() == 8);
	CHECK(g.faces.size() == 6);
	check_geometry(g);
	for (int fi = 0; fi < g.faces.size(); fi++) {
		Vector3 center;
		for (int v : g.faces[fi].vertices) {
			center += g.vertices[v];
		}
		CHECK(center.dot(g.normal(fi)) > 0);
	}
	g.colors.write[0] = Color(1, 0, 0);
	g.faces.write[0].uv.write[0] = Vector2(2, 3);
	Ref<ArrayMesh> mesh = g.to_mesh();
	SceneMappingGeometry restored = SceneMappingGeometry::from_mesh(mesh);
	CHECK(restored.vertices == g.vertices);
	CHECK(restored.colors == g.colors);
	CHECK(restored.faces[0].uv == g.faces[0].uv);
	CHECK(mesh->get_faces().size() == 12);
	String path = TestUtils::get_temp_path("mapping_roundtrip.res");
	CHECK(ResourceSaver::save(mesh, path) == OK);
	Ref<Mesh> loaded = ResourceLoader::load(path, "", ResourceFormatLoader::CACHE_MODE_IGNORE);
	REQUIRE(loaded.is_valid());
	restored = SceneMappingGeometry::from_mesh(loaded);
	CHECK(restored.faces.size() == 6);
	CHECK(restored.colors[0] == Color(1, 0, 0));
	CHECK(restored.faces[0].uv[0] == Vector2(2, 3));
}

TEST_CASE("[SceneMapping] Extrusion retains a closed box and snapshots") {
	SceneMappingGeometry g = SceneMappingGeometry::box();
	Ref<ArrayMesh> before = g.to_mesh();
	g.extrude(Vector<int>({ 4 }), 2);
	CHECK(g.faces.size() == 10);
	CHECK(g.vertices.size() == 12);
	CHECK(g.vertices[g.faces[4].vertices[0]].y == 3);
	check_geometry(g);
	HashMap<uint64_t, int> incidence;
	for (const auto &f : g.faces) {
		for (int i = 0; i < f.vertices.size(); i++) {
			int a = f.vertices[i], b = f.vertices[(i + 1) % f.vertices.size()];
			uint64_t k = (uint64_t(MIN(a, b)) << 32) | uint32_t(MAX(a, b));
			incidence[k]++;
		}
	}
	for (const auto &e : incidence) {
		CHECK(e.value == 2);
	}
	SceneMappingGeometry old = SceneMappingGeometry::from_mesh(before);
	CHECK(old.vertices.size() == 8);
	CHECK(old.faces.size() == 6);
	CHECK(old.vertices[3].y == 1);
}

TEST_CASE("[SceneMapping] Inset and subdivision preserve valid UV topology") {
	SceneMappingGeometry inset = SceneMappingGeometry::box();
	inset.inset(Vector<int>({ 4 }), 0.25);
	CHECK(inset.faces.size() == 10);
	CHECK(inset.vertices[inset.faces[4].vertices[0]].is_equal_approx(Vector3(-0.75, 1, -0.75)));
	check_geometry(inset);
	SceneMappingGeometry g = SceneMappingGeometry::box();
	g.subdivide(Vector<int>({ 0, 1, 2, 3, 4, 5 }));
	CHECK(g.faces.size() == 24);
	CHECK(g.vertices.size() == 26);
	check_geometry(g);
	SceneMappingGeometry restored = SceneMappingGeometry::from_mesh(g.to_mesh());
	CHECK(restored.faces.size() == 24);
	g.erase_faces(Vector<int>({ 0, 1, 2 }));
	CHECK(g.faces.size() == 21);
	SceneMappingGeometry partial = SceneMappingGeometry::box();
	partial.subdivide(Vector<int>({ 4 }));
	CHECK(partial.faces[0].vertices.size() == 5);
	CHECK(partial.faces[1].vertices.size() == 5);
	CHECK(partial.faces[5].vertices.size() == 4);
	CHECK(partial.is_valid());
	SceneMappingGeometry empty = SceneMappingGeometry::box();
	empty.erase_faces(Vector<int>({ 0, 1, 2, 3, 4, 5 }));
	CHECK(empty.is_valid());
	CHECK(empty.to_mesh()->get_surface_count() == 0);
	CHECK(SceneMappingGeometry::from_mesh(empty.to_mesh()).faces.is_empty());
}

TEST_CASE("[SceneMapping] Primitives and invalid metadata") {
	for (int type = 0; type < 4; type++) {
		SceneMappingGeometry g = SceneMappingGeometry::primitive(type);
		CHECK(g.is_valid());
		CHECK(g.to_mesh()->get_surface_count() > 0);
	}
	SceneMappingGeometry g = SceneMappingGeometry::box();
	g.faces.write[0].vertices.write[0] = 9000;
	CHECK_FALSE(g.is_valid());
	Ref<ArrayMesh> mesh = SceneMappingGeometry::box().to_mesh();
	Dictionary invalid;
	invalid["version"] = 1;
	mesh->set_meta("_iron_mapping", invalid);
	SceneMappingGeometry recovered = SceneMappingGeometry::from_mesh(mesh);
	CHECK(recovered.is_valid());
	CHECK(recovered.faces.size() == 12);
}

TEST_CASE("[SceneMapping] New primitives start in front of the camera") {
	Transform3D camera;
	camera.origin = Vector3(0, 2, 5);
	CHECK(MappingEditorPlugin::primitive_placement(camera, Transform3D(), false, 1.0).origin.is_equal_approx(Vector3(0, 2, 1)));
	CHECK(MappingEditorPlugin::primitive_placement(camera, Transform3D(), true, 0.5).origin.is_equal_approx(Vector3(0, 2, 1)));
	Transform3D shifted;
	shifted.origin = Vector3(0, 2.3, 5);
	CHECK(MappingEditorPlugin::primitive_placement(shifted, Transform3D(), true, 0.5).origin.is_equal_approx(Vector3(0, 2.5, 1)));
	Transform3D root;
	root.origin = Vector3(10, 0, 0);
	CHECK(MappingEditorPlugin::primitive_placement(camera, root, false, 1.0).origin.is_equal_approx(Vector3(-10, 2, 1)));
}

TEST_CASE("[SceneMapping] Hammer layout uses perspective, top, front and side views") {
	Dictionary current;
	Array viewports;
	Dictionary first;
	first["position"] = Vector3(1, 2, 3);
	first["distance"] = 7.0;
	viewports.push_back(first);
	current["viewports"] = viewports;
	Dictionary state = MappingEditorPlugin::make_hammer_layout_state(current);
	CHECK(int(state["viewport_mode"]) == 4);
	Array views = state["viewports"];
	REQUIRE(views.size() == 4);
	const bool ortho[4] = { false, true, true, true };
	const int types[4] = { 0, 1, 5, 3 }; // User, top, front, left.
	for (int i = 0; i < 4; i++) {
		Dictionary view = views[i];
		CHECK(bool(view["orthogonal"]) == ortho[i]);
		CHECK(int(view["view_type"]) == types[i]);
	}
	// The camera focus of existing views is kept.
	CHECK(Vector3(Dictionary(views[0])["position"]) == Vector3(1, 2, 3));
	CHECK(double(Dictionary(views[0])["distance"]) == doctest::Approx(7.0));
	CHECK(double(Dictionary(views[1])["x_rotation"]) == doctest::Approx(Math::PI / 2.0));
}

TEST_CASE("[SceneTree][SceneMapping] Edited mesh produces static collision") {
	SceneMappingGeometry g = SceneMappingGeometry::box();
	g.extrude(Vector<int>({ 4 }), 1);
	MeshInstance3D *node = memnew(MeshInstance3D);
	node->set_mesh(g.to_mesh());
	Node *body = node->create_trimesh_collision_node();
	REQUIRE(body != nullptr);
	StaticBody3D *static_body = Object::cast_to<StaticBody3D>(body);
	REQUIRE(static_body != nullptr);
	REQUIRE(static_body->get_child_count() == 1);
	CollisionShape3D *cshape = Object::cast_to<CollisionShape3D>(static_body->get_child(0));
	REQUIRE(cshape != nullptr);
	Ref<ConcavePolygonShape3D> concave = cshape->get_shape();
	REQUIRE(concave.is_valid());
	CHECK(concave->get_faces().size() == 60);
	memdelete(body);
	memdelete(node);
}

} // namespace TestSceneMapping
#endif
