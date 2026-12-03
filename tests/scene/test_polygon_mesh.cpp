/**************************************************************************/
/*  test_polygon_mesh.cpp                                                 */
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

TEST_FORCE_LINK(test_polygon_mesh)

#include "core/io/file_access.h"
#include "core/io/resource_loader.h"
#include "core/io/resource_saver.h"
#include "core/object/undo_redo.h"
#include "scene/3d/polygon_mesh_instance_3d.h"
#include "scene/main/scene_tree.h"
#include "scene/main/window.h"
#include "scene/resources/3d/concave_polygon_shape_3d.h"
#include "scene/resources/3d/convex_polygon_shape_3d.h"
#include "scene/resources/material.h"
#include "scene/resources/packed_scene.h"
#include "servers/physics_3d/physics_server_3d.h"
#include "tests/test_utils.h"

namespace TestPolygonMesh {

static Ref<PolygonMesh> make_box(const Ref<Material> &p_material = Ref<Material>()) {
	return PolygonMesh::create_box(AABB(Vector3(-1, -1, -1), Vector3(2, 2, 2)), p_material);
}

static int count_triangles(const Ref<ArrayMesh> &p_mesh) {
	int count = 0;
	for (int s = 0; s < p_mesh->get_surface_count(); s++) {
		Array arrays = p_mesh->surface_get_arrays(s);
		PackedInt32Array indices = arrays[Mesh::ARRAY_INDEX];
		PackedVector3Array positions = arrays[Mesh::ARRAY_VERTEX];
		count += (indices.is_empty() ? positions.size() : indices.size()) / 3;
	}
	return count;
}

TEST_CASE("[PolygonMesh] Data dictionary round trip keeps every attribute") {
	Ref<PolygonMesh> mesh = make_box();
	mesh->set_vertex_color(0, Color(1, 0, 0));
	mesh->set_vertex_blend(1, Color(0, 1, 0, 0));
	mesh->set_edge_smoothing(Vector<Vector2i>({ mesh->get_edges()[0] }), PolygonMesh::EDGE_SMOOTHING_HARD);
	PolygonMesh::TextureParameters params = mesh->get_face_texture_parameters(2);
	params.offset = Vector2(32, 16);
	mesh->set_face_texture_parameters(2, params);

	Dictionary data = mesh->get_data();
	CHECK(int(data["version"]) == PolygonMesh::DATA_VERSION);
	Ref<PolygonMesh> copy;
	copy.instantiate();
	copy->set_data(data);
	CHECK(copy->get_vertex_count() == 8);
	CHECK(copy->get_face_count() == 6);
	CHECK(copy->get_vertex_color(0).is_equal_approx(Color(1, 0, 0)));
	CHECK(copy->get_vertex_blend(1).is_equal_approx(Color(0, 1, 0, 0)));
	CHECK(copy->get_edge_smoothing(mesh->get_edges()[0]) == PolygonMesh::EDGE_SMOOTHING_HARD);
	for (int f = 0; f < 6; f++) {
		CHECK(copy->get_face_vertices(f) == mesh->get_face_vertices(f));
		Vector<Vector2> a = copy->get_face_uvs(f);
		Vector<Vector2> b = mesh->get_face_uvs(f);
		REQUIRE(a.size() == b.size());
		for (int i = 0; i < a.size(); i++) {
			CHECK(a[i].is_equal_approx(b[i]));
		}
	}
	CHECK(copy->get_data() == data);
}

TEST_CASE("[PolygonMesh] Invalid data is rejected without corrupting the mesh") {
	Ref<PolygonMesh> mesh = make_box();
	Dictionary bad = mesh->get_data();
	PackedInt32Array face_vertices = bad["face_vertices"];
	face_vertices.set(0, 99);
	bad["face_vertices"] = face_vertices;
	ERR_PRINT_OFF;
	mesh->set_data(bad);
	ERR_PRINT_ON;
	CHECK(mesh->is_valid());
}

TEST_CASE("[PolygonMesh] Undo and redo restore snapshots") {
	Ref<PolygonMesh> mesh = make_box();
	UndoRedo *ur = memnew(UndoRedo);
	Dictionary before = mesh->get_data();
	REQUIRE(mesh->extrude_faces(Vector<int>({ 0 }), 1.0));
	mesh->changed();
	Dictionary after = mesh->get_data();
	CHECK(mesh->get_face_count() == 10);

	// Same pattern as the mapping editor: the change is applied, then recorded.
	ur->create_action("Extrude");
	ur->add_do_method(Callable(mesh.ptr(), "set_data").bind(after));
	ur->add_undo_method(Callable(mesh.ptr(), "set_data").bind(before));
	ur->commit_action(false);
	CHECK(mesh->get_face_count() == 10);
	ur->undo();
	CHECK(mesh->get_face_count() == 6);
	CHECK(mesh->get_data() == before);
	ur->redo();
	CHECK(mesh->get_face_count() == 10);
	CHECK(mesh->get_data() == after);
	memdelete(ur);
}

TEST_CASE("[SceneTree][PolygonMesh] Resource saves and loads as text and binary") {
	Ref<StandardMaterial3D> red;
	red.instantiate();
	red->set_albedo(Color(1, 0, 0));
	Ref<PolygonMesh> mesh = make_box(red);
	mesh->set_face_material(Vector<int>({ 0 }), Ref<Material>());
	mesh->set_smoothing_angle(25);
	for (const String &ext : { String("tres"), String("res") }) {
		String path = TestUtils::get_temp_path("polygon_mesh_roundtrip." + ext);
		REQUIRE(ResourceSaver::save(mesh, path) == OK);
		Ref<PolygonMesh> loaded = ResourceLoader::load(path, "", ResourceFormatLoader::CACHE_MODE_IGNORE);
		REQUIRE(loaded.is_valid());
		CHECK(loaded->get_data() == mesh->get_data());
		CHECK(loaded->get_material_count() == mesh->get_material_count());
		CHECK(loaded->get_face_material(0).is_null());
		Ref<StandardMaterial3D> m = loaded->get_face_material(1);
		REQUIRE(m.is_valid());
		CHECK(m->get_albedo().is_equal_approx(Color(1, 0, 0)));
		CHECK(loaded->get_smoothing_angle() == doctest::Approx(25));
	}
}

TEST_CASE("[SceneTree][PolygonMesh] Bake produces surfaces per material and collision") {
	Ref<StandardMaterial3D> a;
	a.instantiate();
	Ref<StandardMaterial3D> b;
	b.instantiate();
	Ref<PolygonMesh> mesh = make_box(a);
	mesh->set_face_material(Vector<int>({ 0, 1 }), b);
	Ref<ArrayMesh> baked = mesh->bake_mesh();
	REQUIRE(baked.is_valid());
	CHECK(baked->get_surface_count() == 2);
	CHECK(count_triangles(baked) == 12);
	CHECK(baked->get_aabb().is_equal_approx(AABB(Vector3(-1, -1, -1), Vector3(2, 2, 2))));
	CHECK(baked->surface_get_material(0) == a);
	CHECK(baked->surface_get_material(1) == b);

	// Box corners are 90 degrees, above the default smoothing angle, so normals are flat.
	Array arrays = baked->surface_get_arrays(0);
	PackedVector3Array normals = arrays[Mesh::ARRAY_NORMAL];
	for (const Vector3 &n : normals) {
		CHECK(n.abs().max_axis_index() == n.abs().max_axis_index());
		CHECK(Math::is_equal_approx(n.abs()[n.abs().max_axis_index()], 1));
	}
	CHECK(!PackedVector4Array(arrays[Mesh::ARRAY_TANGENT]).is_empty());

	CHECK(mesh->get_collision_faces().size() == 36);
	Ref<ConcavePolygonShape3D> concave = mesh->bake_collision_shape();
	REQUIRE(concave.is_valid());
	CHECK(concave->get_faces().size() == 36);
	Ref<ConvexPolygonShape3D> convex = mesh->bake_convex_shape();
	REQUIRE(convex.is_valid());
	CHECK(convex->get_points().size() >= 8);

	// Skipped faces leave the render mesh only.
	HashSet<int> skip;
	skip.insert(0);
	Ref<ArrayMesh> partial;
	partial.instantiate();
	mesh->bake_into(partial, Ref<Material>(), &skip);
	CHECK(count_triangles(partial) == 10);
}

TEST_CASE("[SceneTree][PolygonMeshInstance3D] Node bakes render mesh and static collision") {
	PolygonMeshInstance3D *node = memnew(PolygonMeshInstance3D);
	node->set_polygon_mesh(make_box());
	SceneTree::get_singleton()->get_root()->add_child(node);

	Ref<ArrayMesh> baked = node->get_baked_mesh();
	REQUIRE(baked.is_valid());
	CHECK(node->get_mesh() == baked);
	CHECK(count_triangles(baked) == 12);
	// Faces without a material use the fallback material.
	CHECK(baked->surface_get_material(0).is_valid());
	CHECK(node->get_collision_rid().is_valid());
	Ref<ConcavePolygonShape3D> shape = node->get_collision_shape();
	REQUIRE(shape.is_valid());
	CHECK(shape->get_faces().size() == 36);

	// Editing the polygon mesh rebuilds both.
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	REQUIRE(mesh->extrude_faces(Vector<int>({ 0 }), 1.0));
	mesh->changed();
	node->rebuild();
	CHECK(count_triangles(node->get_baked_mesh()) == 20);
	shape = node->get_collision_shape();
	CHECK(shape->get_faces().size() == 60);

	// Editor face hiding affects rendering only.
	node->set_editor_hidden_faces(PackedInt32Array({ 0 }));
	node->rebuild();
	CHECK(count_triangles(node->get_baked_mesh()) == 18);
	CHECK(Ref<ConcavePolygonShape3D>(node->get_collision_shape())->get_faces().size() == 60);
	node->set_editor_hidden_faces(PackedInt32Array());
	node->rebuild();

	node->set_collision_type(PolygonMeshInstance3D::COLLISION_HULL);
	node->rebuild();
	CHECK(Ref<ConvexPolygonShape3D>(node->get_collision_shape()).is_valid());
	node->set_collision_type(PolygonMeshInstance3D::COLLISION_NONE);
	node->rebuild();
	CHECK_FALSE(node->get_collision_rid().is_valid());

	// Plain nodes for export pipelines.
	node->set_collision_type(PolygonMeshInstance3D::COLLISION_MESH);
	Node3D *baked_node = node->create_baked_node();
	REQUIRE(baked_node != nullptr);
	CHECK(baked_node->get_child_count() == 1);
	memdelete(baked_node);
	memdelete(node);
}

TEST_CASE("[SceneTree][PolygonMeshInstance3D] Packed scenes store the polygon mesh, not the baked mesh") {
	Node3D *root = memnew(Node3D);
	PolygonMeshInstance3D *node = memnew(PolygonMeshInstance3D);
	node->set_name("Room");
	root->add_child(node);
	node->set_owner(root);
	node->set_polygon_mesh(PolygonMesh::create_hollow_box(AABB(Vector3(-2, 0, -2), Vector3(4, 3, 4)), 0.25));
	SceneTree::get_singleton()->get_root()->add_child(root);

	Ref<PackedScene> packed;
	packed.instantiate();
	REQUIRE(packed->pack(root) == OK);
	String path = TestUtils::get_temp_path("polygon_mesh_scene.tscn");
	REQUIRE(ResourceSaver::save(packed, path) == OK);
	Ref<FileAccess> f = FileAccess::open(path, FileAccess::READ);
	REQUIRE(f.is_valid());
	String text = f->get_as_text();
	CHECK(text.contains("PolygonMesh"));
	CHECK_FALSE(text.contains("ArrayMesh"));

	Ref<PackedScene> loaded = ResourceLoader::load(path, "", ResourceFormatLoader::CACHE_MODE_IGNORE);
	REQUIRE(loaded.is_valid());
	Node *instance = loaded->instantiate();
	REQUIRE(instance != nullptr);
	SceneTree::get_singleton()->get_root()->add_child(instance);
	PolygonMeshInstance3D *restored = Object::cast_to<PolygonMeshInstance3D>(instance->get_node(NodePath("Room")));
	REQUIRE(restored != nullptr);
	CHECK(restored->get_polygon_mesh()->get_data() == node->get_polygon_mesh()->get_data());
	CHECK(count_triangles(restored->get_baked_mesh()) == 24);
	CHECK(restored->get_collision_rid().is_valid());
	memdelete(instance);
	memdelete(root);
}

TEST_CASE("[SceneTree][PolygonMeshInstance3D] Legacy mapping meshes migrate on load") {
	// Earlier mapping tools stored the editable data as "_iron_mapping" meta on an ArrayMesh; the Zen builds
	// named it "_zen_mapping", which is still read.
	for (const char *meta_name : { "_iron_mapping", "_zen_mapping" }) {
		Ref<ArrayMesh> legacy = make_box()->bake_mesh();
		Dictionary meta;
		meta["version"] = 1;
		PackedVector3Array vertices;
		for (int i = 0; i < 8; i++) {
			vertices.push_back(Vector3(i & 1 ? 1 : -1, i & 2 ? 1 : -1, i & 4 ? 1 : -1));
		}
		meta["vertices"] = vertices;
		Array faces;
		const int quads[6][4] = { { 0, 2, 3, 1 }, { 4, 5, 7, 6 }, { 0, 1, 5, 4 }, { 2, 6, 7, 3 }, { 0, 4, 6, 2 }, { 1, 3, 7, 5 } };
		for (const auto &q : quads) {
			Dictionary face;
			face["vertices"] = PackedInt32Array({ q[0], q[1], q[2], q[3] });
			faces.push_back(face);
		}
		meta["faces"] = faces;
		legacy->set_meta(meta_name, meta);

		PolygonMeshInstance3D *node = memnew(PolygonMeshInstance3D);
		node->set_mesh(legacy);
		SceneTree::get_singleton()->get_root()->add_child(node);
		REQUIRE(node->get_polygon_mesh().is_valid());
		CHECK(node->get_polygon_mesh()->get_face_count() == 6);
		CHECK(node->get_polygon_mesh()->get_vertex_count() == 8);
		CHECK(node->get_mesh() == node->get_baked_mesh());
		memdelete(node);
	}
}

} // namespace TestPolygonMesh
