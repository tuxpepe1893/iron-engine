/**************************************************************************/
/*  test_gltf_document.cpp                                                */
/**************************************************************************/
/*                         This file is part of:                          */
/*                             GODOT ENGINE                               */
/*                        https://godotengine.org                         */
/**************************************************************************/
/* Copyright (c) 2014-present Godot Engine contributors (see AUTHORS.md). */
/* Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.                  */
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

TEST_FORCE_LINK(test_gltf_document)

#ifndef _3D_DISABLED

#include "modules/modules_enabled.gen.h" // For gltf.

#ifdef MODULE_GLTF_ENABLED

#include "tests/test_utils.h"

#include "modules/gltf/extensions/gltf_document_extension_convert_importer_mesh.h"
#include "modules/gltf/gltf_document.h"
#include "scene/resources/material.h"

namespace TestGLTFDocument {

struct GLTFArraySize {
	String key;
	int val;
};

struct GLTFKeyValue {
	String key;
	Variant val;
};

struct GLTFTestCase {
	String filename;
	String copyright;
	String generator;
	String version;
	Vector<GLTFArraySize> array_sizes;
	Vector<GLTFArraySize> json_array_sizes;
	Vector<GLTFKeyValue> keyvalues;
};

const GLTFTestCase glTF_test_cases[] = {
	{ "models/cube.gltf",
			"",
			"Khronos glTF Blender I/O v4.3.47",
			"2.0",
			// Here are the array sizes.
			{
					{ "nodes", 1 },
					{ "buffers", 1 },
					{ "buffer_views", 13 },
					{ "accessors", 13 },
					{ "meshes", 1 },
					{ "materials", 2 },
					{ "root_nodes", 1 },
					{ "textures", 0 },
					{ "texture_samplers", 0 },
					{ "images", 0 },
					{ "skins", 0 },
					{ "cameras", 0 },
					{ "lights", 0 },
					{ "skeletons", 0 },
					{ "animations", 1 },
			},
			// Here are the json array sizes.
			{
					{ "scenes", 1 },
					{ "nodes", 1 },
					{ "animations", 1 },
					{ "meshes", 1 },
					{ "accessors", 13 },
					{ "bufferViews", 13 },
					{ "buffers", 1 },
			},
			// Here are the key-value pairs.
			{
					{ "major_version", 2 },
					{ "minor_version", 0 },
					{ "scene_name", "cube" },
					{ "filename", "cube" } } },
	{ "models/suzanne.glb",
			"this is example text",
			"Khronos glTF Blender I/O v4.3.47",
			"2.0",
			// Here are the array sizes.
			{
					{ "glb_data", 68908 },
					{ "nodes", 2 },
					{ "buffers", 1 },
					{ "buffer_views", 5 },
					{ "accessors", 4 },
					{ "meshes", 1 },
					{ "materials", 1 },
					{ "root_nodes", 2 },
					{ "textures", 1 },
					{ "texture_samplers", 1 },
					{ "images", 1 },
					{ "skins", 0 },
					{ "cameras", 1 },
					{ "lights", 0 },
					{ "unique_names", 4 },
					{ "skeletons", 0 },
					{ "animations", 0 },
			},
			// Here are the json array sizes.
			{
					{ "scenes", 1 },
					{ "nodes", 2 },
					{ "cameras", 1 },
					{ "materials", 1 },
					{ "meshes", 1 },
					{ "textures", 1 },
					{ "images", 1 },
					{ "accessors", 4 },
					{ "bufferViews", 5 },
					{ "buffers", 1 },
			},
			// Here are the key-value pairs.
			{
					{ "major_version", 2 },
					{ "minor_version", 0 },
					{ "scene_name", "suzanne" },
					{ "filename", "suzanne" } } },
};

void register_gltf_extension() {
	GLTFDocument::unregister_all_gltf_document_extensions();

	// Ensures meshes become a MeshInstance3D and not an ImporterMeshInstance3D.
	Ref<GLTFDocumentExtensionConvertImporterMesh> extension_GLTFDocumentExtensionConvertImporterMesh;
	extension_GLTFDocumentExtensionConvertImporterMesh.instantiate();
	GLTFDocument::register_gltf_document_extension(extension_GLTFDocumentExtensionConvertImporterMesh);
}

void test_gltf_document_values(Ref<GLTFDocument> &p_gltf_document, Ref<GLTFState> &p_gltf_state, const GLTFTestCase &p_test_case) {
	const Error err = p_gltf_document->append_from_file(TestUtils::get_data_path(p_test_case.filename), p_gltf_state);
	REQUIRE(err == OK);

	for (GLTFArraySize array_size : p_test_case.array_sizes) {
		CHECK_MESSAGE(((Array)(p_gltf_state->getvar(array_size.key))).size() == array_size.val, "Expected \"", array_size.key, "\" to have ", array_size.val, " elements.");
	}

	for (GLTFArraySize array_size : p_test_case.json_array_sizes) {
		CHECK(p_gltf_state->get_json().has(array_size.key));
		CHECK_MESSAGE(((Array)(p_gltf_state->get_json()[array_size.key])).size() == array_size.val, "Expected \"", array_size.key, "\" to have ", array_size.val, " elements.");
	}

	for (GLTFKeyValue key_value : p_test_case.keyvalues) {
		CHECK_MESSAGE(p_gltf_state->getvar(key_value.key) == key_value.val, "Expected \"", key_value.key, "\" to be \"", key_value.val, "\".");
	}

	CHECK(p_gltf_state->get_copyright() == p_test_case.copyright);
	CHECK(((Dictionary)p_gltf_state->get_json()["asset"])["generator"] == p_test_case.generator);
	CHECK(((Dictionary)p_gltf_state->get_json()["asset"])["version"] == p_test_case.version);
}

void test_gltf_save(Node *p_node) {
	Ref<GLTFDocument> gltf_document_save;
	gltf_document_save.instantiate();
	Ref<GLTFState> gltf_state_save;
	gltf_state_save.instantiate();

	gltf_document_save->append_from_scene(p_node, gltf_state_save);

	// Check saving the scene to gltf and glb.
	const Error err_save_gltf = gltf_document_save->write_to_filesystem(gltf_state_save, TestUtils::get_temp_path("cube.gltf"));
	const Error err_save_glb = gltf_document_save->write_to_filesystem(gltf_state_save, TestUtils::get_temp_path("cube.glb"));
	CHECK(err_save_gltf == OK);
	CHECK(err_save_glb == OK);
}

TEST_CASE("[SceneTree][GLTFDocument] Load cube.gltf") {
	register_gltf_extension();

	Ref<GLTFDocument> gltf_document;
	gltf_document.instantiate();
	Ref<GLTFState> gltf_state;
	gltf_state.instantiate();

	test_gltf_document_values(gltf_document, gltf_state, glTF_test_cases[0]);

	Node *node = gltf_document->generate_scene(gltf_state);

	// Check the loaded scene.
	CHECK(node->is_class("Node3D"));
	CHECK(node->get_name() == "cube");

	CHECK(node->get_child(0)->is_class("MeshInstance3D"));
	CHECK(node->get_child(0)->get_name() == "Cube");

	CHECK(node->get_child(1)->is_class("AnimationPlayer"));
	CHECK(node->get_child(1)->get_name() == "AnimationPlayer");

	test_gltf_save(node);

	// Clean up the node.
	memdelete(node);
}

TEST_CASE("[SceneTree][GLTFDocument] Load suzanne.glb") {
	register_gltf_extension();

	Ref<GLTFDocument> gltf_document;
	gltf_document.instantiate();
	Ref<GLTFState> gltf_state;
	gltf_state.instantiate();

	test_gltf_document_values(gltf_document, gltf_state, glTF_test_cases[1]);

	Node *node = gltf_document->generate_scene(gltf_state);

	// Check the loaded scene.
	CHECK(node->is_class("Node3D"));
	CHECK(node->get_name() == "suzanne");

	CHECK(node->get_child(0)->is_class("MeshInstance3D"));
	CHECK(node->get_child(0)->get_name() == "Suzanne");

	CHECK(node->get_child(1)->is_class("Camera3D"));
	CHECK(node->get_child(1)->get_name() == "Camera");

	test_gltf_save(node);

	// Clean up the node.
	memdelete(node);
}

TEST_CASE("[SceneTree][GLTFDocument] Load optional clearcoat scalar factors") {
	Ref<GLTFDocument> gltf_document;
	gltf_document.instantiate();
	Ref<GLTFState> gltf_state;
	gltf_state.instantiate();

	const Error err = gltf_document->append_from_file(TestUtils::get_data_path("models/clearcoat_factors.gltf"), gltf_state);
	REQUIRE(err == OK);

	const Vector<Ref<Material>> &materials = gltf_state->get_materials();
	REQUIRE(materials.size() == 5);
	Ref<StandardMaterial3D> without_extension = materials[0];
	Ref<StandardMaterial3D> default_factors = materials[1];
	Ref<StandardMaterial3D> explicit_factors = materials[2];
	Ref<StandardMaterial3D> default_roughness = materials[3];
	Ref<StandardMaterial3D> textured_coat = materials[4];
	REQUIRE(without_extension.is_valid());
	REQUIRE(default_factors.is_valid());
	REQUIRE(explicit_factors.is_valid());
	REQUIRE(default_roughness.is_valid());
	REQUIRE(textured_coat.is_valid());

	CHECK(!without_extension->get_feature(BaseMaterial3D::FEATURE_CLEARCOAT));
	CHECK(!default_factors->get_feature(BaseMaterial3D::FEATURE_CLEARCOAT));
	CHECK(Math::is_zero_approx(default_factors->get_clearcoat()));
	CHECK(Math::is_zero_approx(default_factors->get_clearcoat_roughness()));
	CHECK(explicit_factors->get_feature(BaseMaterial3D::FEATURE_CLEARCOAT));
	CHECK(Math::is_equal_approx(explicit_factors->get_clearcoat(), 0.75f));
	CHECK(Math::is_equal_approx(explicit_factors->get_clearcoat_roughness(), 0.2f));
	CHECK(default_roughness->get_feature(BaseMaterial3D::FEATURE_CLEARCOAT));
	CHECK(Math::is_equal_approx(default_roughness->get_clearcoat(), 1.0f));
	CHECK(Math::is_zero_approx(default_roughness->get_clearcoat_roughness()));
	CHECK(textured_coat->get_feature(BaseMaterial3D::FEATURE_CLEARCOAT));
	CHECK(textured_coat->get_texture(BaseMaterial3D::TEXTURE_CLEARCOAT).is_valid());
	CHECK(textured_coat->get_texture(BaseMaterial3D::TEXTURE_CLEARCOAT_ROUGHNESS).is_null());
	CHECK(textured_coat->get_texture_by_name("texture_clearcoat_roughness") == textured_coat->get_texture(BaseMaterial3D::TEXTURE_CLEARCOAT));
}

TEST_CASE("[SceneTree][GLTFDocument] Import separate clearcoat maps and UV sets") {
	Ref<GLTFDocument> gltf_document;
	gltf_document.instantiate();
	Ref<GLTFState> gltf_state;
	gltf_state.instantiate();

	const Error err = gltf_document->append_from_file(TestUtils::get_data_path("models/clearcoat_textures.gltf"), gltf_state);
	REQUIRE(err == OK);
	const Vector<Ref<Material>> &materials = gltf_state->get_materials();
	REQUIRE(materials.size() == 9);
	Ref<StandardMaterial3D> separate = materials[1];
	Ref<StandardMaterial3D> coat_uv2 = materials[2];
	Ref<StandardMaterial3D> roughness_uv2 = materials[3];
	Ref<StandardMaterial3D> both_uv2 = materials[4];
	Ref<StandardMaterial3D> normal_unsupported = materials[5];
	Ref<StandardMaterial3D> transform_unsupported = materials[6];
	Ref<StandardMaterial3D> roughness_only = materials[7];
	Ref<StandardMaterial3D> roughness_transform_unsupported = materials[8];
	REQUIRE(separate.is_valid());
	REQUIRE(coat_uv2.is_valid());
	REQUIRE(roughness_uv2.is_valid());
	REQUIRE(both_uv2.is_valid());
	REQUIRE(normal_unsupported.is_valid());
	REQUIRE(transform_unsupported.is_valid());
	REQUIRE(roughness_only.is_valid());
	REQUIRE(roughness_transform_unsupported.is_valid());

	CHECK(separate->get_feature(BaseMaterial3D::FEATURE_CLEARCOAT));
	CHECK(Math::is_equal_approx(separate->get_clearcoat(), 0.75f));
	CHECK(Math::is_equal_approx(separate->get_clearcoat_roughness(), 0.2f));
	CHECK(separate->get_texture(BaseMaterial3D::TEXTURE_CLEARCOAT).is_valid());
	CHECK(separate->get_texture(BaseMaterial3D::TEXTURE_CLEARCOAT_ROUGHNESS).is_valid());
	CHECK(separate->get_texture(BaseMaterial3D::TEXTURE_CLEARCOAT) != separate->get_texture(BaseMaterial3D::TEXTURE_CLEARCOAT_ROUGHNESS));
	CHECK(separate->get_texture_by_name("texture_clearcoat_roughness") == separate->get_texture(BaseMaterial3D::TEXTURE_CLEARCOAT_ROUGHNESS));
	const Ref<Image> coat_image = separate->get_texture(BaseMaterial3D::TEXTURE_CLEARCOAT)->get_image();
	const Ref<Image> roughness_image = separate->get_texture(BaseMaterial3D::TEXTURE_CLEARCOAT_ROUGHNESS)->get_image();
	REQUIRE(coat_image.is_valid());
	REQUIRE(roughness_image.is_valid());
	CHECK(Math::abs(coat_image->get_pixel(0, 0).r - 64.0f / 255.0f) < 0.01f);
	CHECK(Math::abs(roughness_image->get_pixel(0, 0).g - 102.0f / 255.0f) < 0.01f);
	CHECK(Math::abs(roughness_image->get_pixel(0, 0).r - 230.0f / 255.0f) < 0.01f);
	CHECK(!separate->get_flag(BaseMaterial3D::FLAG_CLEARCOAT_ON_UV2));
	CHECK(!separate->get_flag(BaseMaterial3D::FLAG_CLEARCOAT_ROUGHNESS_ON_UV2));

	CHECK(coat_uv2->get_flag(BaseMaterial3D::FLAG_CLEARCOAT_ON_UV2));
	CHECK(!coat_uv2->get_flag(BaseMaterial3D::FLAG_CLEARCOAT_ROUGHNESS_ON_UV2));
	CHECK(!roughness_uv2->get_flag(BaseMaterial3D::FLAG_CLEARCOAT_ON_UV2));
	CHECK(roughness_uv2->get_flag(BaseMaterial3D::FLAG_CLEARCOAT_ROUGHNESS_ON_UV2));
	CHECK(both_uv2->get_flag(BaseMaterial3D::FLAG_CLEARCOAT_ON_UV2));
	CHECK(both_uv2->get_flag(BaseMaterial3D::FLAG_CLEARCOAT_ROUGHNESS_ON_UV2));
	CHECK(int(coat_uv2->get_meta("_gltf_primary_texture_coord")) == 0);
	CHECK(int(coat_uv2->get_meta("_gltf_secondary_texture_coord")) == 1);

	CHECK(normal_unsupported->get_feature(BaseMaterial3D::FEATURE_CLEARCOAT));
	CHECK(normal_unsupported->get_texture(BaseMaterial3D::TEXTURE_CLEARCOAT).is_null());
	CHECK(transform_unsupported->get_feature(BaseMaterial3D::FEATURE_CLEARCOAT));
	CHECK(transform_unsupported->get_texture(BaseMaterial3D::TEXTURE_CLEARCOAT).is_null());
	CHECK(roughness_only->get_feature(BaseMaterial3D::FEATURE_CLEARCOAT));
	CHECK(roughness_only->get_texture(BaseMaterial3D::TEXTURE_CLEARCOAT).is_null());
	CHECK(roughness_only->get_texture(BaseMaterial3D::TEXTURE_CLEARCOAT_ROUGHNESS).is_valid());
	CHECK(roughness_only->get_texture_by_name("texture_clearcoat").is_null());
	CHECK(roughness_transform_unsupported->get_feature(BaseMaterial3D::FEATURE_CLEARCOAT));
	CHECK(roughness_transform_unsupported->get_texture(BaseMaterial3D::TEXTURE_CLEARCOAT).is_null());
	CHECK(roughness_transform_unsupported->get_texture(BaseMaterial3D::TEXTURE_CLEARCOAT_ROUGHNESS).is_null());
	separate->set_texture(BaseMaterial3D::TEXTURE_CLEARCOAT_ROUGHNESS, Ref<Texture2D>());
	CHECK(separate->get_texture_by_name("texture_clearcoat_roughness") == separate->get_texture(BaseMaterial3D::TEXTURE_CLEARCOAT));
}


TEST_CASE("[SceneTree][GLTFDocument] Accept required clearcoat extension now that clearcoat normal maps import") {
	Ref<GLTFDocument> gltf_document;
	gltf_document.instantiate();
	Ref<GLTFState> gltf_state;
	gltf_state.instantiate();

	// KHR_materials_clearcoat is complete now (clearcoatNormalTexture is imported), so it may be a required extension.
	const Error err = gltf_document->append_from_file(TestUtils::get_data_path("models/clearcoat_required.gltf"), gltf_state);
	CHECK(err == OK);
}

} // namespace TestGLTFDocument

#endif // MODULE_GLTF_ENABLED

#endif // _3D_DISABLED
