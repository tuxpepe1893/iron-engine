/**************************************************************************/
/*  test_polygon_mesh_level.cpp                                           */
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

TEST_FORCE_LINK(test_polygon_mesh_level)

#include "core/config/engine.h"
#include "scene/3d/polygon_mesh_compiler_3d.h"
#include "scene/3d/polygon_mesh_instance_3d.h"
#include "scene/main/scene_tree.h"
#include "scene/main/window.h"
#include "scene/resources/material.h"

// Map-level features: lightmap UV2 storage, tint, hide-in-game and the map compiler.
namespace TestPolygonMeshLevel {

static Ref<PolygonMesh> make_box(const Vector3 &p_center = Vector3(), real_t p_half = 1) {
	return PolygonMesh::create_box(AABB(p_center - Vector3(p_half, p_half, p_half), Vector3(p_half, p_half, p_half) * 2));
}

static bool has_uv2(const Ref<ArrayMesh> &p_mesh) {
	return p_mesh->get_surface_count() > 0 && (p_mesh->surface_get_format(0) & Mesh::ARRAY_FORMAT_TEX_UV2);
}

static void fake_uv2(const Ref<PolygonMesh> &p_mesh) {
	// Stand-in for an unwrap: UV2 from the face index, stored the way generate_lightmap_uv2() does.
	Dictionary data = p_mesh->get_data();
	PackedVector2Array uv2s;
	for (int f = 0; f < p_mesh->get_face_count(); f++) {
		for (uint32_t c = 0; c < p_mesh->faces[f].corners.size(); c++) {
			uv2s.push_back(Vector2(real_t(f) / p_mesh->get_face_count(), real_t(c) / 4));
		}
	}
	data["lightmap_uv2"] = uv2s;
	data["lightmap_size_hint"] = Vector2i(32, 16);
	data["lightmap_geometry_hash"] = int64_t(p_mesh->get_geometry_hash());
	p_mesh->set_data(data);
}

TEST_CASE("[SceneTree][PolygonMesh] Lightmap UV2 is stored per corner and baked") {
	Ref<PolygonMesh> mesh = make_box();
	CHECK_FALSE(mesh->has_lightmap_uv2());
	CHECK_FALSE(has_uv2(mesh->bake_mesh()));

	fake_uv2(mesh);
	REQUIRE(mesh->has_lightmap_uv2());
	CHECK(mesh->is_lightmap_uv2_current());
	CHECK(mesh->get_lightmap_size_hint() == Size2i(32, 16));
	Ref<ArrayMesh> baked = mesh->bake_mesh();
	CHECK(has_uv2(baked));
	CHECK(baked->get_lightmap_size_hint() == Size2i(32, 16));

	// Round trip through the data dictionary (scenes and undo), and copies.
	Ref<PolygonMesh> copy;
	copy.instantiate();
	copy->set_data(mesh->get_data());
	CHECK(copy->has_lightmap_uv2());
	CHECK(copy->faces[3].corners[2].uv2.is_equal_approx(mesh->faces[3].corners[2].uv2));
	CHECK(mesh->duplicate_mesh()->is_lightmap_uv2_current());

	// Geometry edits make it stale; paint does not.
	mesh->set_face_color({ 0 }, Color(1, 0, 0));
	CHECK(mesh->is_lightmap_uv2_current());
	mesh->vertices[0] += Vector3(0.1, 0, 0);
	mesh->changed();
	CHECK(mesh->has_lightmap_uv2());
	CHECK_FALSE(mesh->is_lightmap_uv2_current());

	mesh->clear_lightmap_uv2();
	CHECK_FALSE(mesh->has_lightmap_uv2());
	CHECK_FALSE(mesh->get_data().has("lightmap_uv2"));
}

TEST_CASE("[SceneTree][PolygonMesh] Lightmap UV2 unwrap") {
	Ref<PolygonMesh> mesh = make_box();
	if (!PolygonMesh::is_lightmap_unwrap_available()) {
		CHECK(mesh->generate_lightmap_uv2(0.1) == ERR_UNAVAILABLE);
		return;
	}
	REQUIRE(mesh->generate_lightmap_uv2(0.1) == OK);
	CHECK(mesh->is_lightmap_uv2_current());
	CHECK(mesh->get_lightmap_size_hint().x > 0);
	// Every corner lands inside the unit square, and the six faces do not share one spot.
	HashSet<Vector2> spots;
	for (const PolygonMesh::Face &f : mesh->faces) {
		Vector2 center;
		for (const PolygonMesh::Corner &k : f.corners) {
			CHECK(k.uv2.x >= 0.0);
			CHECK(k.uv2.x <= 1.0);
			CHECK(k.uv2.y >= 0.0);
			CHECK(k.uv2.y <= 1.0);
			center += k.uv2;
		}
		spots.insert((center / f.corners.size() * 100).round());
	}
	CHECK(spots.size() == 6);
}

TEST_CASE("[SceneTree][PolygonMeshInstance3D] Tint and hide in game") {
	PolygonMeshInstance3D *node = memnew(PolygonMeshInstance3D);
	node->set_polygon_mesh(make_box());
	node->set_tint(Color(0.5, 0.25, 1.0));
	SceneTree::get_singleton()->get_root()->add_child(node);
	PackedColorArray colors = node->get_baked_mesh()->surface_get_arrays(0)[Mesh::ARRAY_COLOR];
	REQUIRE(colors.size() > 0);
	// Vertex colors are stored as 8 bits per channel.
	CHECK(colors[0].r == doctest::Approx(0.5).epsilon(0.01));
	CHECK(colors[0].g == doctest::Approx(0.25).epsilon(0.01));
	CHECK(colors[0].b == doctest::Approx(1.0).epsilon(0.01));

	// In the game a hide-in-game mesh renders nothing but keeps its collision.
	bool editor = Engine::get_singleton()->is_editor_hint();
	Engine::get_singleton()->set_editor_hint(false);
	node->set_hide_in_game(true);
	node->rebuild();
	CHECK(node->get_baked_mesh()->get_surface_count() == 0);
	CHECK(node->get_collision_rid().is_valid());
	Node3D *baked_node = node->create_baked_node();
	CHECK(Object::cast_to<MeshInstance3D>(baked_node)->get_mesh().is_null());
	CHECK(baked_node->get_child_count() == 1);
	memdelete(baked_node);

	// In the editor it renders, without UV2 so lightmap bakes leave it out.
	fake_uv2(node->get_polygon_mesh());
	Engine::get_singleton()->set_editor_hint(true);
	node->rebuild();
	CHECK(node->get_baked_mesh()->get_surface_count() > 0);
	CHECK_FALSE(has_uv2(node->get_baked_mesh()));
	node->set_hide_in_game(false);
	node->rebuild();
	CHECK(has_uv2(node->get_baked_mesh()));
	Engine::get_singleton()->set_editor_hint(editor);
	memdelete(node);
}

TEST_CASE("[SceneTree][PolygonMeshCompiler3D] Compiles sources into chunks") {
	bool editor = Engine::get_singleton()->is_editor_hint();
	Engine::get_singleton()->set_editor_hint(false);

	PolygonMeshCompiler3D *compiler = memnew(PolygonMeshCompiler3D);
	compiler->set_chunk_size(10);
	Node3D *group = memnew(Node3D);
	compiler->add_child(group);
	Ref<StandardMaterial3D> red;
	red.instantiate();
	PolygonMeshInstance3D *a = memnew(PolygonMeshInstance3D);
	a->set_polygon_mesh(make_box(Vector3(1, 1, 1)));
	PolygonMeshInstance3D *b = memnew(PolygonMeshInstance3D);
	b->set_polygon_mesh(make_box(Vector3(4, 1, 1)));
	b->get_polygon_mesh()->set_face_material({ 0 }, red);
	PolygonMeshInstance3D *far = memnew(PolygonMeshInstance3D);
	far->set_polygon_mesh(make_box());
	far->set_position(Vector3(25, 0, 0));
	far->set_collision_type(PolygonMeshInstance3D::COLLISION_HULL);
	PolygonMeshInstance3D *clip = memnew(PolygonMeshInstance3D);
	clip->set_polygon_mesh(make_box(Vector3(2, 1, 5)));
	clip->set_hide_in_game(true);
	clip->set_collision_layer(2);
	group->add_child(a);
	group->add_child(b);
	compiler->add_child(far);
	compiler->add_child(clip);
	for (PolygonMeshInstance3D *n : { a, b }) {
		fake_uv2(n->get_polygon_mesh());
	}
	SceneTree::get_singleton()->get_root()->add_child(compiler);

	// Compiled when ready, in the game.
	REQUIRE(compiler->is_compiled());
	CHECK(compiler->get_sources().size() == 4);
	for (PolygonMeshInstance3D *n : { a, b, far, clip }) {
		CHECK(n->is_compiled());
		CHECK(n->get_compiler() == compiler);
		CHECK(n->get_baked_mesh()->get_surface_count() == 0);
		CHECK_FALSE(n->get_collision_rid().is_valid());
	}
	// a, b and the clip share chunk (0, 0, 0); far is in chunk (2, 0, 0). The clip renders nothing.
	REQUIRE(compiler->get_chunk_count() == 2);
	CHECK(compiler->get_chunk_cell(0) == Vector3i(0, 0, 0));
	CHECK(compiler->get_chunk_cell(1) == Vector3i(2, 0, 0));
	Ref<ArrayMesh> chunk = compiler->get_chunk_mesh(0);
	CHECK(chunk->get_surface_count() == 2); // Fallback material and red.
	int triangles = 0;
	for (int s = 0; s < chunk->get_surface_count(); s++) {
		triangles += PackedInt32Array(chunk->surface_get_arrays(s)[Mesh::ARRAY_INDEX]).size() / 3;
	}
	CHECK(triangles == 24);
	CHECK(compiler->get_chunk_instance(0).is_valid());

	// Two lightmapped sources share chunk 0: two tiles side by side, inside the unit square.
	CHECK(has_uv2(chunk));
	CHECK(chunk->get_lightmap_size_hint() == Size2i(64, 16));
	PackedVector2Array uv2 = chunk->surface_get_arrays(0)[Mesh::ARRAY_TEX_UV2];
	for (const Vector2 &u : uv2) {
		CHECK(u.x >= 0.0);
		CHECK(u.x <= 1.0);
	}
	CHECK_FALSE(has_uv2(compiler->get_chunk_mesh(1))); // far has no UV2.
	Array bake = compiler->get_bake_meshes();
	CHECK(bake.size() == 4);
	CHECK(Ref<Mesh>(bake[0]).is_valid());
	CHECK(Ref<Mesh>(bake[2]).is_null());

	// Bodies: chunk 0 layer 1 (a, b), chunk 0 layer 2 (clip), chunk 2 (far).
	CHECK(compiler->get_body_count() == 3);

	// Clearing gives the sources back.
	compiler->clear();
	CHECK_FALSE(compiler->is_compiled());
	CHECK(compiler->get_chunk_count() == 0);
	CHECK_FALSE(a->is_compiled());
	CHECK(a->get_baked_mesh()->get_surface_count() > 0);
	CHECK(a->get_collision_rid().is_valid());
	CHECK(clip->get_baked_mesh()->get_surface_count() == 0); // Still hidden in the game.
	CHECK(clip->get_collision_rid().is_valid());

	// Compiling again and removing a source releases it.
	compiler->compile();
	CHECK(a->is_compiled());
	group->remove_child(a);
	CHECK_FALSE(a->is_compiled());
	compiler->compile();
	CHECK(compiler->get_sources().size() == 3);
	memdelete(a);

	// In the editor the compiler only compiles with compile_in_editor.
	Engine::get_singleton()->set_editor_hint(true);
	compiler->clear();
	CHECK_FALSE(compiler->is_active());
	compiler->set_compile_in_editor(true);
	CHECK(compiler->is_compiled());
	compiler->set_compile_in_editor(false);
	CHECK_FALSE(compiler->is_compiled());
	CHECK(b->get_baked_mesh()->get_surface_count() > 0);

	Engine::get_singleton()->set_editor_hint(editor);
	memdelete(compiler);
}

} // namespace TestPolygonMeshLevel
