/**************************************************************************/
/*  test_gltf_pbr_next.h                                                  */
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

#pragma once

#include "test_gltf.h"

#ifdef TOOLS_ENABLED

namespace TestGltf {

static Ref<StandardMaterial3D> pbr_next_material_of(Node *p_root, const String &p_node) {
	MeshInstance3D *mesh = Object::cast_to<MeshInstance3D>(p_root->find_child(p_node, true, true));
	CHECK_MESSAGE(mesh != nullptr, String("Mesh not found: " + p_node).utf8().get_data());
	return mesh == nullptr ? Ref<StandardMaterial3D>() : Ref<StandardMaterial3D>(mesh->get_active_material(0));
}

TEST_CASE("[SceneTree][Node][PbrNext] GLTF KHR_materials_ior and KHR_materials_specular import") {
	init("gltf_pbr_next_specular", "res://");
	Node *loaded = gltf_import("res://pbr_next_specular.gltf");
	REQUIRE_MESSAGE(loaded != nullptr, "Failed to load glTF.");

	SUBCASE("All parameters are imported") {
		Ref<StandardMaterial3D> mat = pbr_next_material_of(loaded, "Full");
		REQUIRE(mat.is_valid());
		CHECK(mat->get_feature(BaseMaterial3D::FEATURE_SPECULAR_TINT));
		CHECK(mat->get_specular_strength() == doctest::Approx(0.6).epsilon(1e-6));
		// IOR 1.7: F0 = ((1.7 - 1) / (1.7 + 1))^2 = 0.16 * s^2.
		const double f0 = Math::pow((1.7 - 1.0) / (1.7 + 1.0), 2.0);
		CHECK(mat->get_specular() == doctest::Approx(Math::sqrt(f0 / 0.16)).epsilon(1e-6));
		const Color linear = mat->get_specular_color().srgb_to_linear();
		CHECK(linear.r == doctest::Approx(0.9).epsilon(1e-5));
		CHECK(linear.g == doctest::Approx(0.5).epsilon(1e-5));
		CHECK(linear.b == doctest::Approx(0.25).epsilon(1e-5));
		CHECK(mat->get_texture(BaseMaterial3D::TEXTURE_SPECULAR_STRENGTH).is_valid());
		CHECK(mat->get_texture(BaseMaterial3D::TEXTURE_SPECULAR_COLOR).is_valid());
	}

	SUBCASE("Malformed input falls back to scalars instead of failing") {
		ERR_PRINT_OFF;
		Ref<StandardMaterial3D> mat = pbr_next_material_of(loaded, "Malformed");
		ERR_PRINT_ON;
		REQUIRE(mat.is_valid());
		CHECK(mat->get_feature(BaseMaterial3D::FEATURE_SPECULAR_TINT));
		CHECK(mat->get_specular_strength() == doctest::Approx(0.3).epsilon(1e-6));
		// A color factor with two components is rejected, the default stays.
		CHECK(mat->get_specular_color().is_equal_approx(Color(1, 1, 1)));
		// A texture without an index and a texture with a negative UV set are not imported.
		CHECK(mat->get_texture(BaseMaterial3D::TEXTURE_SPECULAR_STRENGTH).is_null());
		CHECK(mat->get_texture(BaseMaterial3D::TEXTURE_SPECULAR_COLOR).is_null());
	}

	SUBCASE("An ior of 1.0 means no dielectric reflectance") {
		Ref<StandardMaterial3D> mat = pbr_next_material_of(loaded, "IorOnly");
		REQUIRE(mat.is_valid());
		CHECK(mat->get_specular() == doctest::Approx(0.0).epsilon(1e-6));
		CHECK_FALSE(mat->get_feature(BaseMaterial3D::FEATURE_SPECULAR_TINT));
	}

	memdelete(loaded);
}

TEST_CASE("[SceneTree][Node][PbrNext] BaseMaterial3D specular tint glTF round trip") {
	init("gltf_pbr_next_specular_roundtrip");
	Ref<StandardMaterial3D> source;
	source.instantiate();
	source->set_albedo(Color(0.4, 0.5, 0.6));
	source->set_specular(0.8);
	source->set_feature(BaseMaterial3D::FEATURE_SPECULAR_TINT, true);
	source->set_specular_strength(0.45);
	source->set_specular_color(Color(0.8, 0.3, 0.6));

	Ref<BoxMesh> box;
	box.instantiate();
	MeshInstance3D *mesh_instance = memnew(MeshInstance3D);
	mesh_instance->set_name("Box");
	mesh_instance->set_mesh(box);
	mesh_instance->set_material_override(source);
	Node3D *root = memnew(Node3D);
	root->add_child(mesh_instance);
	mesh_instance->set_owner(root);

	Node *loaded = gltf_export_then_import(root, "gltf_pbr_next_specular_roundtrip");
	REQUIRE(loaded != nullptr);
	Ref<StandardMaterial3D> mat = pbr_next_material_of(loaded, "Box");
	REQUIRE(mat.is_valid());
	CHECK(mat->get_feature(BaseMaterial3D::FEATURE_SPECULAR_TINT));
	CHECK(mat->get_specular() == doctest::Approx(0.8).epsilon(1e-6));
	CHECK(mat->get_specular_strength() == doctest::Approx(0.45).epsilon(1e-6));
	CHECK(mat->get_specular_color().r == doctest::Approx(0.8).epsilon(1e-5));
	CHECK(mat->get_specular_color().g == doctest::Approx(0.3).epsilon(1e-5));
	CHECK(mat->get_specular_color().b == doctest::Approx(0.6).epsilon(1e-5));

	memdelete(loaded);
	memdelete(root);
}

TEST_CASE("[SceneTree][Node][PbrNext] GLTF sheen, iridescence, transmission, volume and dispersion import") {
	init("gltf_pbr_next_layers", "res://");
	Node *loaded = gltf_import("res://pbr_next_layers.gltf");
	REQUIRE_MESSAGE(loaded != nullptr, "Failed to load glTF.");

	SUBCASE("Sheen") {
		Ref<StandardMaterial3D> mat = pbr_next_material_of(loaded, "Sheen");
		REQUIRE(mat.is_valid());
		CHECK(mat->get_feature(BaseMaterial3D::FEATURE_SHEEN));
		const Color linear = mat->get_sheen_color().srgb_to_linear();
		CHECK(linear.r == doctest::Approx(0.8).epsilon(1e-5));
		CHECK(linear.g == doctest::Approx(0.4).epsilon(1e-5));
		CHECK(linear.b == doctest::Approx(0.2).epsilon(1e-5));
		CHECK(mat->get_sheen_roughness() == doctest::Approx(0.35).epsilon(1e-6));
		CHECK(mat->get_texture(BaseMaterial3D::TEXTURE_SHEEN_COLOR).is_valid());
		CHECK(mat->get_texture(BaseMaterial3D::TEXTURE_SHEEN_ROUGHNESS).is_valid());
	}

	SUBCASE("Iridescence") {
		Ref<StandardMaterial3D> mat = pbr_next_material_of(loaded, "Iridescence");
		REQUIRE(mat.is_valid());
		CHECK(mat->get_feature(BaseMaterial3D::FEATURE_IRIDESCENCE));
		CHECK(mat->get_iridescence_factor() == doctest::Approx(0.8).epsilon(1e-6));
		CHECK(mat->get_iridescence_ior() == doctest::Approx(1.6).epsilon(1e-6));
		CHECK(mat->get_iridescence_thickness_min() == doctest::Approx(150.0).epsilon(1e-6));
		CHECK(mat->get_iridescence_thickness_max() == doctest::Approx(550.0).epsilon(1e-6));
		CHECK(mat->get_texture(BaseMaterial3D::TEXTURE_IRIDESCENCE).is_valid());
		CHECK(mat->get_texture(BaseMaterial3D::TEXTURE_IRIDESCENCE_THICKNESS).is_valid());
	}

	SUBCASE("Transmission, volume, dispersion and the clearcoat normal map") {
		Ref<StandardMaterial3D> mat = pbr_next_material_of(loaded, "Glass");
		REQUIRE(mat.is_valid());
		CHECK(mat->get_feature(BaseMaterial3D::FEATURE_TRANSMISSION));
		CHECK(mat->get_transmission_factor() == doctest::Approx(0.9).epsilon(1e-6));
		CHECK(mat->get_texture(BaseMaterial3D::TEXTURE_TRANSMISSION).is_valid());
		CHECK(mat->get_feature(BaseMaterial3D::FEATURE_VOLUME));
		CHECK(mat->get_volume_thickness() == doctest::Approx(0.25).epsilon(1e-6));
		CHECK(mat->get_volume_attenuation_distance() == doctest::Approx(0.5).epsilon(1e-6));
		CHECK(mat->get_volume_attenuation_color().g == doctest::Approx(0.5).epsilon(1e-6));
		CHECK(mat->get_texture(BaseMaterial3D::TEXTURE_THICKNESS).is_valid());
		CHECK(mat->get_feature(BaseMaterial3D::FEATURE_DISPERSION));
		CHECK(mat->get_dispersion_amount() == doctest::Approx(2.5).epsilon(1e-6));
		const double f0 = Math::pow((1.45 - 1.0) / (1.45 + 1.0), 2.0);
		CHECK(mat->get_specular() == doctest::Approx(Math::sqrt(f0 / 0.16)).epsilon(1e-6));
		CHECK(mat->get_feature(BaseMaterial3D::FEATURE_CLEARCOAT_NORMAL));
		CHECK(mat->get_clearcoat_normal_scale() == doctest::Approx(0.7).epsilon(1e-6));
	}

	SUBCASE("Malformed input falls back to scalars instead of failing") {
		ERR_PRINT_OFF;
		Ref<StandardMaterial3D> mat = pbr_next_material_of(loaded, "Malformed");
		ERR_PRINT_ON;
		REQUIRE(mat.is_valid());
		// A sheen color with one component, a texture without an index, with an index that does not exist: all scalar fallbacks.
		CHECK_FALSE(mat->get_feature(BaseMaterial3D::FEATURE_SHEEN));
		CHECK(mat->get_texture(BaseMaterial3D::TEXTURE_SHEEN_COLOR).is_null());
		CHECK(mat->get_texture(BaseMaterial3D::TEXTURE_SHEEN_ROUGHNESS).is_null());
		// A negative UV set and a texture transform are not representable.
		CHECK(mat->get_feature(BaseMaterial3D::FEATURE_IRIDESCENCE));
		CHECK(mat->get_texture(BaseMaterial3D::TEXTURE_IRIDESCENCE).is_null());
		CHECK(mat->get_feature(BaseMaterial3D::FEATURE_TRANSMISSION));
		CHECK(mat->get_texture(BaseMaterial3D::TEXTURE_TRANSMISSION).is_null());
		// A negative attenuation distance and a malformed attenuation color keep the defaults (no attenuation, white).
		CHECK(mat->get_feature(BaseMaterial3D::FEATURE_VOLUME));
		CHECK(Math::is_inf(mat->get_volume_attenuation_distance()));
		CHECK(mat->get_volume_attenuation_color().is_equal_approx(Color(1, 1, 1)));
		CHECK_FALSE(mat->get_feature(BaseMaterial3D::FEATURE_DISPERSION));
	}

	memdelete(loaded);
}

TEST_CASE("[SceneTree][Node][PbrNext] BaseMaterial3D sheen, iridescence, transmission, volume and dispersion glTF round trip") {
	init("gltf_pbr_next_layers_roundtrip");
	Ref<StandardMaterial3D> source;
	source.instantiate();
	source->set_albedo(Color(0.4, 0.5, 0.6));
	source->set_feature(BaseMaterial3D::FEATURE_SHEEN, true);
	source->set_sheen_color(Color(0.7, 0.3, 0.5));
	source->set_sheen_roughness(0.45);
	source->set_feature(BaseMaterial3D::FEATURE_IRIDESCENCE, true);
	source->set_iridescence_factor(0.65);
	source->set_iridescence_ior(1.75);
	source->set_iridescence_thickness_min(180.0);
	source->set_iridescence_thickness_max(620.0);
	source->set_feature(BaseMaterial3D::FEATURE_TRANSMISSION, true);
	source->set_transmission_factor(0.85);
	source->set_feature(BaseMaterial3D::FEATURE_VOLUME, true);
	source->set_volume_thickness(0.3);
	source->set_volume_attenuation_color(Color(0.8, 0.45, 0.2));
	source->set_volume_attenuation_distance(0.6);
	source->set_feature(BaseMaterial3D::FEATURE_DISPERSION, true);
	source->set_dispersion_amount(4.0);

	Ref<BoxMesh> box;
	box.instantiate();
	MeshInstance3D *mesh_instance = memnew(MeshInstance3D);
	mesh_instance->set_name("Box");
	mesh_instance->set_mesh(box);
	mesh_instance->set_material_override(source);
	Node3D *root = memnew(Node3D);
	root->add_child(mesh_instance);
	mesh_instance->set_owner(root);

	Node *loaded = gltf_export_then_import(root, "gltf_pbr_next_layers_roundtrip");
	REQUIRE(loaded != nullptr);
	Ref<StandardMaterial3D> mat = pbr_next_material_of(loaded, "Box");
	REQUIRE(mat.is_valid());
	CHECK(mat->get_feature(BaseMaterial3D::FEATURE_SHEEN));
	CHECK(mat->get_sheen_color().r == doctest::Approx(0.7).epsilon(1e-5));
	CHECK(mat->get_sheen_color().g == doctest::Approx(0.3).epsilon(1e-5));
	CHECK(mat->get_sheen_color().b == doctest::Approx(0.5).epsilon(1e-5));
	CHECK(mat->get_sheen_roughness() == doctest::Approx(0.45).epsilon(1e-6));
	CHECK(mat->get_feature(BaseMaterial3D::FEATURE_IRIDESCENCE));
	CHECK(mat->get_iridescence_factor() == doctest::Approx(0.65).epsilon(1e-6));
	CHECK(mat->get_iridescence_ior() == doctest::Approx(1.75).epsilon(1e-6));
	CHECK(mat->get_iridescence_thickness_min() == doctest::Approx(180.0).epsilon(1e-6));
	CHECK(mat->get_iridescence_thickness_max() == doctest::Approx(620.0).epsilon(1e-6));
	CHECK(mat->get_feature(BaseMaterial3D::FEATURE_TRANSMISSION));
	CHECK(mat->get_transmission_factor() == doctest::Approx(0.85).epsilon(1e-6));
	CHECK(mat->get_feature(BaseMaterial3D::FEATURE_VOLUME));
	CHECK(mat->get_volume_thickness() == doctest::Approx(0.3).epsilon(1e-6));
	CHECK(mat->get_volume_attenuation_distance() == doctest::Approx(0.6).epsilon(1e-6));
	CHECK(mat->get_volume_attenuation_color().r == doctest::Approx(0.8).epsilon(1e-6));
	CHECK(mat->get_volume_attenuation_color().g == doctest::Approx(0.45).epsilon(1e-6));
	CHECK(mat->get_volume_attenuation_color().b == doctest::Approx(0.2).epsilon(1e-6));
	CHECK(mat->get_feature(BaseMaterial3D::FEATURE_DISPERSION));
	CHECK(mat->get_dispersion_amount() == doctest::Approx(4.0).epsilon(1e-6));

	memdelete(loaded);
	memdelete(root);
}

TEST_CASE("[PbrNext] BaseMaterial3D layers are off by default and keep the glTF defaults") {
	Ref<StandardMaterial3D> material;
	material.instantiate();
	for (const BaseMaterial3D::Feature feature : { BaseMaterial3D::FEATURE_SHEEN, BaseMaterial3D::FEATURE_IRIDESCENCE, BaseMaterial3D::FEATURE_TRANSMISSION, BaseMaterial3D::FEATURE_VOLUME, BaseMaterial3D::FEATURE_DISPERSION, BaseMaterial3D::FEATURE_CLEARCOAT_NORMAL, BaseMaterial3D::FEATURE_SPECULAR_TINT }) {
		CHECK_FALSE(material->get_feature(feature));
	}
	CHECK(material->get_sheen_color().is_equal_approx(Color(1, 1, 1)));
	CHECK(material->get_sheen_roughness() == doctest::Approx(0.5));
	CHECK(material->get_iridescence_factor() == doctest::Approx(1.0));
	CHECK(material->get_iridescence_ior() == doctest::Approx(1.3));
	CHECK(material->get_iridescence_thickness_min() == doctest::Approx(100.0));
	CHECK(material->get_iridescence_thickness_max() == doctest::Approx(400.0));
	CHECK(material->get_transmission_factor() == doctest::Approx(1.0));
	CHECK(material->get_volume_thickness() == doctest::Approx(0.0));
	CHECK(Math::is_inf(material->get_volume_attenuation_distance()));
	CHECK(material->get_volume_attenuation_color().is_equal_approx(Color(1, 1, 1)));
	CHECK(material->get_dispersion_amount() == doctest::Approx(0.0));
	// MaterialKey stores the features in 32 bits.
	CHECK(BaseMaterial3D::FEATURE_MAX <= 32);
}

} // namespace TestGltf

#endif // TOOLS_ENABLED
