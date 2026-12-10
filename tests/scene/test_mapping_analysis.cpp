/**************************************************************************/
/*  test_mapping_analysis.cpp                                             */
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

TEST_FORCE_LINK(test_mapping_analysis)

#ifdef TOOLS_ENABLED

#include "core/config/engine.h"
#include "core/io/dir_access.h"
#include "core/io/file_access.h"
#include "core/os/os.h"
#include "editor/import/3d/resource_importer_obj.h"
#include "editor/scene/3d/mapping/mapping_analysis.h"
#include "editor/scene/3d/mapping/mapping_decal.h"
#include "editor/scene/3d/mapping/mapping_exchange.h"
#include "scene/resources/material.h"
#ifdef MODULE_GLTF_ENABLED
#include "modules/gltf/editor/editor_scene_importer_gltf.h"
#endif // MODULE_GLTF_ENABLED

// Map analysis (cost report, hidden faces), nodraw faces, decal placement on a face, and the
// import and export of mesh files.
namespace TestMappingAnalysis {

static MappingAnalysis::Source source(const String &p_name, const AABB &p_box, const Transform3D &p_transform = Transform3D()) {
	return { p_name, PolygonMesh::create_box(p_box), p_transform };
}

TEST_CASE("[MappingAnalysis] The report counts faces, triangles and material use") {
	Ref<StandardMaterial3D> brick;
	brick.instantiate();
	brick->set_name("brick");
	Ref<PolygonMesh> wall = PolygonMesh::create_box(AABB(Vector3(), Vector3(4, 2, 1)));
	wall->set_face_material({ 0, 1 }, brick);
	Vector<MappingAnalysis::Source> sources;
	sources.push_back({ "Wall", wall, Transform3D() });
	sources.push_back(source("Crate", AABB(Vector3(), Vector3(1, 1, 1)), Transform3D(Basis::from_scale(Vector3(2, 2, 2)), Vector3(10, 0, 0))));
	MappingAnalysis::Report report = MappingAnalysis::analyze(sources);
	CHECK(report.faces == 12);
	CHECK(report.vertices == 16);
	CHECK(report.triangles == 24); // Quads.
	REQUIRE(report.meshes.size() == 2);
	for (const MappingAnalysis::MeshCost &m : report.meshes) {
		CHECK(m.faces == 6);
		CHECK(m.triangles == 12);
		if (m.name == "Wall") {
			CHECK(m.materials == 2); // brick and the default.
		} else {
			CHECK(m.materials == 1);
			CHECK(m.size.is_equal_approx(Vector3(2, 2, 2))); // As placed.
		}
	}
	REQUIRE(report.materials.size() == 2);
	for (const MappingAnalysis::MaterialUse &u : report.materials) {
		if (u.name == "brick") {
			CHECK(u.faces == 2);
			CHECK(u.meshes == 1);
			CHECK(u.area == doctest::Approx(wall->get_face_area(0) + wall->get_face_area(1)));
		} else {
			CHECK(u.name == "(default)");
			CHECK(u.faces == 10);
			CHECK(u.meshes == 2);
		}
	}
	String text = report.to_text();
	CHECK(text.contains("12 faces"));
	CHECK(text.contains("brick"));
	CHECK(text.contains("Wall"));
}

TEST_CASE("[MappingAnalysis] Faces buried in or pressed against solids are hidden") {
	// A crate standing on a floor: its underside lies on the floor's top face, which is flush with it.
	Vector<MappingAnalysis::Source> sources;
	sources.push_back(source("Floor", AABB(Vector3(-5, -1, -5), Vector3(10, 1, 10))));
	sources.push_back(source("Crate", AABB(Vector3(0, 0, 0), Vector3(1, 1, 1))));
	// A block sunk into the floor: only its top shows.
	sources.push_back(source("Sunk", AABB(Vector3(2, -0.8, 2), Vector3(1, 0.8, 1))));
	Vector<Vector<int>> hidden = MappingAnalysis::find_hidden_faces(sources);
	REQUIRE(hidden.size() == 3);
	// Each box face is told by its normal.
	auto normals = [&](int p_source) {
		Vector<Vector3> n;
		for (int f : hidden[p_source]) {
			n.push_back(sources[p_source].mesh->get_face_normal(f));
		}
		return n;
	};
	// The floor is solid all round except where the crate sits: nothing of it is enclosed by others
	// (the crate does not cover the floor's top, and the sunk block lies inside the floor).
	CHECK(hidden[0].is_empty());
	// The crate's underside is pressed against the floor: only it is hidden.
	REQUIRE(hidden[1].size() == 1);
	CHECK(normals(1)[0].is_equal_approx(Vector3(0, -1, 0)));
	// The sunk block is buried: its sides and bottom lie inside the floor, its top is free.
	REQUIRE(hidden[2].size() == 5);
	for (const Vector3 &n : normals(2)) {
		CHECK_FALSE(n.is_equal_approx(Vector3(0, 1, 0)));
	}
}

TEST_CASE("[MappingAnalysis] Translucent and nodraw faces do not hide others") {
	Ref<StandardMaterial3D> glass;
	glass.instantiate();
	glass->set_transparency(BaseMaterial3D::TRANSPARENCY_ALPHA);
	Ref<PolygonMesh> floor = PolygonMesh::create_box(AABB(Vector3(-5, -1, -5), Vector3(10, 1, 10)));
	for (int f = 0; f < floor->get_face_count(); f++) {
		floor->set_face_material({ f }, glass);
	}
	Vector<MappingAnalysis::Source> sources;
	sources.push_back({ "Glass", floor, Transform3D() });
	sources.push_back(source("Crate", AABB(Vector3(0, 0, 0), Vector3(1, 1, 1))));
	CHECK(MappingAnalysis::find_hidden_faces(sources)[1].is_empty());

	// Faces already nodraw are not reported again.
	Ref<PolygonMesh> solid = PolygonMesh::create_box(AABB(Vector3(-5, -1, -5), Vector3(10, 1, 10)));
	Ref<PolygonMesh> crate = PolygonMesh::create_box(AABB(Vector3(0, 0, 0), Vector3(1, 1, 1)));
	sources.clear();
	sources.push_back({ "Floor", solid, Transform3D() });
	sources.push_back({ "Crate", crate, Transform3D() });
	Vector<int> found = MappingAnalysis::find_hidden_faces(sources)[1];
	REQUIRE(found.size() == 1);
	crate->set_face_material(found, PolygonMesh::create_nodraw_material());
	CHECK(MappingAnalysis::find_hidden_faces(sources)[1].is_empty());
}

TEST_CASE("[PolygonMesh] Nodraw faces are drawn in the editor and left out of the game") {
	Ref<PolygonMesh> mesh = PolygonMesh::create_box(AABB(Vector3(), Vector3(1, 1, 1)));
	mesh->set_face_material({ 2 }, PolygonMesh::create_nodraw_material());
	CHECK(mesh->find_nodraw_faces() == Vector<int>({ 2 }));
	CHECK_FALSE(PolygonMesh::is_nodraw_material(Ref<Material>()));

	auto triangles = [&]() {
		return mesh->bake_mesh()->get_faces().size();
	};
	bool was_editor = Engine::get_singleton()->is_editor_hint();
	Engine::get_singleton()->set_editor_hint(true);
	CHECK(triangles() == 12);
	Engine::get_singleton()->set_editor_hint(false);
	CHECK(triangles() == 10);
	CHECK(mesh->get_collision_faces().size() == 36); // Still collides.
	Engine::get_singleton()->set_editor_hint(was_editor);
}

TEST_CASE("[MappingDecal] A decal lies on the clicked face, facing out of it") {
	// A 4 x 2 x 1 box turned 90 degrees about Z and moved: the face with the +Y normal now faces -X.
	Ref<PolygonMesh> mesh = PolygonMesh::create_box(AABB(Vector3(), Vector3(4, 2, 1)));
	Transform3D t(Basis::from_euler(Vector3(0, 0, Math::PI / 2)), Vector3(10, 0, 0));
	int top = -1;
	for (int f = 0; f < mesh->get_face_count(); f++) {
		if (mesh->get_face_normal(f).is_equal_approx(Vector3(0, 1, 0))) {
			top = f;
		}
	}
	REQUIRE(top >= 0);
	Vector3 hit = t.xform(Vector3(1, 2, 0.25));
	MappingDecal::Plan plan = MappingDecal::plan(mesh, top, t, hit, 0.5, 0.25, false);
	CHECK(plan.transform.origin.is_equal_approx(hit));
	CHECK(plan.transform.basis.get_column(1).is_equal_approx(Vector3(-1, 0, 0)));
	CHECK(plan.transform.basis.determinant() == doctest::Approx(1));
	CHECK(plan.transform.basis.is_orthogonal());
	CHECK(plan.size.is_equal_approx(Vector3(0.5, 0.25, 0.5)));

	// Fit to the face: as large as the face, centered on it, whatever was clicked.
	MappingDecal::Plan fit = MappingDecal::plan(mesh, top, t, hit, 0.5, 0.25, true);
	CHECK(fit.transform.origin.is_equal_approx(t.xform(Vector3(2, 2, 0.5))));
	CHECK(fit.size.y == doctest::Approx(0.25));
	CHECK(MAX(fit.size.x, fit.size.z) == doctest::Approx(4));
	CHECK(MIN(fit.size.x, fit.size.z) == doctest::Approx(1));
}

// Writes the file and removes it again when it goes out of scope.
struct TempFile {
	String path;
	TempFile(const String &p_name) :
			path(OS::get_singleton()->get_cache_path().path_join(p_name)) {}
	~TempFile() { DirAccess::remove_absolute(path); }
};

TEST_CASE("[MappingExchange] An exported OBJ imports as the same polygon mesh") {
	Ref<EditorOBJImporter> importer;
	importer.instantiate();
	ResourceImporterScene::add_scene_importer(importer);
	Ref<PolygonMesh> box = PolygonMesh::create_box(AABB(Vector3(), Vector3(2, 3, 4)));
	TempFile file("iron_exchange_test.obj");
	{
		Ref<FileAccess> f = FileAccess::open(file.path, FileAccess::WRITE);
		REQUIRE(f.is_valid());
		f->store_string(PolygonMesh::export_obj({ box }, { "Crate" }, { Transform3D(Basis(), Vector3(5, 0, 0)) }));
	}
	Vector<MappingExchange::ImportedMesh> meshes;
	CHECK(MappingExchange::import_file(file.path, meshes) == OK);
	ResourceImporterScene::remove_scene_importer(importer);
	REQUIRE(meshes.size() == 1);
	Ref<PolygonMesh> imported = meshes[0].mesh;
	// Triangles are welded and merged back into the box's six quads.
	CHECK(imported->get_vertex_count() == 8);
	CHECK(imported->get_face_count() == 6);
	CHECK(imported->get_aabb().is_equal_approx(AABB(Vector3(5, 0, 0), Vector3(2, 3, 4))));
}

#ifdef MODULE_GLTF_ENABLED
TEST_CASE("[MappingExchange] An exported glTF imports as the same polygon meshes, in world space") {
	Ref<EditorSceneFormatImporterGLTF> importer;
	importer.instantiate();
	ResourceImporterScene::add_scene_importer(importer);
	Ref<PolygonMesh> box = PolygonMesh::create_box(AABB(Vector3(), Vector3(2, 3, 4)));
	Ref<PolygonMesh> wedge = PolygonMesh::create_wedge(AABB(Vector3(), Vector3(1, 1, 1)));
	for (const char *name : { "iron_exchange_test.glb", "iron_exchange_test.gltf" }) {
		TempFile file(name);
		CHECK(MappingExchange::export_gltf({ box, wedge }, { "Crate", "Ramp" }, { Transform3D(Basis(), Vector3(5, 0, 0)), Transform3D() }, file.path) == OK);
		Vector<MappingExchange::ImportedMesh> meshes;
		CHECK(MappingExchange::import_file(file.path, meshes) == OK);
		REQUIRE(meshes.size() == 2);
		for (const MappingExchange::ImportedMesh &m : meshes) {
			if (m.name == "Crate") {
				CHECK(m.mesh->get_vertex_count() == 8);
				CHECK(m.mesh->get_face_count() == 6);
				CHECK(m.mesh->get_aabb().is_equal_approx(AABB(Vector3(), Vector3(2, 3, 4))));
				CHECK(m.transform.origin.is_equal_approx(Vector3(5, 0, 0)));
			} else {
				CHECK(m.name == "Ramp");
				CHECK(m.mesh->get_vertex_count() == wedge->get_vertex_count());
				CHECK(m.mesh->get_face_count() == wedge->get_face_count());
			}
		}
		if (file.path.ends_with(".gltf")) {
			DirAccess::remove_absolute(file.path.get_basename() + ".bin");
		}
	}
	ResourceImporterScene::remove_scene_importer(importer);
}
#endif // MODULE_GLTF_ENABLED

TEST_CASE("[MappingExchange] A file with no importer is refused") {
	Vector<MappingExchange::ImportedMesh> meshes;
	ERR_PRINT_OFF;
	CHECK(MappingExchange::import_file("res://missing.xyz", meshes) == ERR_FILE_UNRECOGNIZED);
	ERR_PRINT_ON;
	CHECK(meshes.is_empty());
}

} // namespace TestMappingAnalysis

#endif // TOOLS_ENABLED
