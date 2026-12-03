/**************************************************************************/
/*  gltf_pbr_next_material.cpp                                            */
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

// glTF material extensions of the PBR-Next material model (KHR_materials_ior, KHR_materials_specular, ...).
// They are member functions of GLTFDocument so that they can reuse its texture and sampler bookkeeping, but live
// in their own file so gltf_document.cpp only gets two hooks.

#include "../gltf_document.h"

#include "core/config/project_settings.h"
#include "scene/resources/image_texture.h"

namespace {

static inline void set_texture_name(const Ref<Texture2D> &p_texture, const String &p_path, const String &p_mat_name, const String &p_suffix) {
	if (p_texture->get_name().is_empty()) {
		if (p_path.is_empty()) {
			p_texture->set_name(p_mat_name + p_suffix);
		} else {
			p_texture->set_name(p_path.get_file().get_basename());
		}
	}
}

// BaseMaterial3D stores specular as s with a dielectric F0 of 0.16 * s^2 (s = 0.5 is an IOR of 1.5).
static inline float ior_to_specular(float p_ior) {
	if (p_ior < 1.0f) {
		return 0.0f; // glTF only allows ior >= 1 (and the special value 0, which means "use the default").
	}
	const float root = (p_ior - 1.0f) / (p_ior + 1.0f); // sqrt(F0)
	return root / 0.4f; // sqrt(F0 / 0.16)
}

static inline float specular_to_ior(float p_specular) {
	const float root = CLAMP(0.4f * p_specular, 0.0f, 0.9999f);
	return (1.0f + root) / (1.0f - root);
}

} // namespace

// Imports the texture p_key of an extension dictionary into p_param. BaseMaterial3D has one filter, one repeat mode and
// one UV transform per material and the new textures can only use the first UV set, so everything else falls back to
// the scalar factor with a warning, as the clearcoat importer does.
bool GLTFDocument::_pbr_next_import_texture(Ref<GLTFState> p_state, const Dictionary &p_extension, const char *p_key, const char *p_extension_name, BaseMaterial3D::TextureParam p_param, Ref<BaseMaterial3D> p_material, int &r_primary_uv, int p_texture_type, float *r_scale) {
	if (!p_extension.has(p_key)) {
		return false;
	}
	const Variant info_variant = p_extension[p_key];
	if (info_variant.get_type() != Variant::DICTIONARY) {
		WARN_PRINT(vformat("glTF: %s.%s is not an object; using its scalar factor only.", p_extension_name, p_key));
		return false;
	}
	const Dictionary texture_dict = info_variant;
	const Variant::Type index_type = texture_dict.has("index") ? Variant(texture_dict["index"]).get_type() : Variant::NIL;
	if (index_type != Variant::INT && index_type != Variant::FLOAT) {
		WARN_PRINT(vformat("glTF: %s.%s has no texture index; using its scalar factor only.", p_extension_name, p_key));
		return false;
	}
	const int index = texture_dict["index"];
	if (index < 0 || index >= p_state->textures.size()) {
		WARN_PRINT(vformat("glTF: %s.%s refers to texture %d which does not exist; using its scalar factor only.", p_extension_name, p_key, index));
		return false;
	}
	int tex_coord = texture_dict.get("texCoord", 0);
	if (texture_dict.has("extensions")) {
		const Dictionary texture_extensions = texture_dict["extensions"];
		if (texture_extensions.has("KHR_texture_transform")) {
			const Dictionary transform = texture_extensions["KHR_texture_transform"];
			tex_coord = transform.get("texCoord", tex_coord);
			if (transform.has("offset") || transform.has("scale") || transform.has("rotation")) {
				// BaseMaterial3D has one UV transform for all its textures (the one of the base color texture): the extension's texture can
				// share it, a different one cannot be represented.
				Vector2 offset(0, 0);
				Vector2 scale(1, 1);
				if (transform.has("offset") && transform["offset"].get_type() == Variant::ARRAY && Array(transform["offset"]).size() == 2) {
					const Array a = transform["offset"];
					offset = Vector2(a[0], a[1]);
				}
				if (transform.has("scale") && transform["scale"].get_type() == Variant::ARRAY && Array(transform["scale"]).size() == 2) {
					const Array a = transform["scale"];
					scale = Vector2(a[0], a[1]);
				}
				const float rotation = transform.get("rotation", 0.0);
				const Vector3 material_offset = p_material->get_uv1_offset();
				const Vector3 material_scale = p_material->get_uv1_scale();
				const bool shared = Math::is_zero_approx(rotation) && offset.is_equal_approx(Vector2(material_offset.x, material_offset.y)) && scale.is_equal_approx(Vector2(material_scale.x, material_scale.y));
				if (!shared) {
					WARN_PRINT(vformat("glTF: %s.%s uses a separate texture transform that BaseMaterial3D cannot represent; using its scalar factor only.", p_extension_name, p_key));
					return false;
				}
			}
		}
	}
	if (tex_coord < 0) {
		WARN_PRINT(vformat("glTF: %s.%s has an invalid UV set; using its scalar factor only.", p_extension_name, p_key));
		return false;
	}
	if (r_primary_uv == -1) {
		r_primary_uv = tex_coord;
	} else if (tex_coord != r_primary_uv) {
		WARN_PRINT(vformat("glTF: %s.%s uses UV set %d but the material's textures use UV set %d; BaseMaterial3D cannot represent that for this texture, using its scalar factor only.", p_extension_name, p_key, tex_coord, r_primary_uv));
		return false;
	}
	const Ref<Texture2D> texture = _get_texture(p_state, index, p_texture_type);
	if (texture.is_null()) {
		return false;
	}
	if (r_scale != nullptr) {
		*r_scale = texture_dict.get("scale", 1.0);
	}
	p_material->set_texture(p_param, texture);
	return true;
}

void GLTFDocument::_pbr_next_parse_material(Ref<GLTFState> p_state, const Dictionary &p_material_dict, Ref<BaseMaterial3D> p_material, int &r_primary_uv, int &r_secondary_uv) {
	// The setting is registered by the module, but a project can be set up without it (tests); default to importing.
	if (ProjectSettings::get_singleton()->has_setting("rendering/pbr_next/gltf/import_extensions") && !(bool)GLOBAL_GET("rendering/pbr_next/gltf/import_extensions")) {
		return;
	}
	if (!p_material_dict.has("extensions")) {
		return;
	}
	const Variant extensions_variant = p_material_dict["extensions"];
	if (extensions_variant.get_type() != Variant::DICTIONARY) {
		return;
	}
	const Dictionary extensions = extensions_variant;

	if (extensions.has("KHR_materials_ior")) {
		const Dictionary ior_dict = extensions["KHR_materials_ior"];
		const float ior = ior_dict.get("ior", 1.5);
		if (ior >= 1.0f) {
			p_material->set_specular(ior_to_specular(ior));
		} else if (ior != 0.0f) {
			WARN_PRINT(vformat("glTF: KHR_materials_ior has the invalid ior %f; using the default of 1.5.", ior));
		}
	}

	if (extensions.has("KHR_materials_clearcoat") && extensions["KHR_materials_clearcoat"].get_type() == Variant::DICTIONARY) {
		// The factor, the roughness and their textures are imported by GLTFDocument itself.
		const Dictionary coat_dict = extensions["KHR_materials_clearcoat"];
		float scale = 1.0f;
		if (_pbr_next_import_texture(p_state, coat_dict, "clearcoatNormalTexture", "KHR_materials_clearcoat", BaseMaterial3D::TEXTURE_CLEARCOAT_NORMAL, p_material, r_primary_uv, TEXTURE_TYPE_NORMAL, &scale)) {
			p_material->set_feature(BaseMaterial3D::FEATURE_CLEARCOAT_NORMAL, true);
			p_material->set_clearcoat_normal_scale(scale);
		}
	}

	if (extensions.has("KHR_materials_specular")) {
		const Dictionary specular_dict = extensions["KHR_materials_specular"];
		p_material->set_feature(BaseMaterial3D::FEATURE_SPECULAR_TINT, true);
		p_material->set_specular_strength(specular_dict.get("specularFactor", 1.0));
		if (specular_dict.has("specularColorFactor")) {
			const Array color = specular_dict["specularColorFactor"];
			if (color.size() == 3) {
				// The glTF factor is linear, the material stores colors in sRGB.
				p_material->set_specular_color(Color(color[0], color[1], color[2]).linear_to_srgb());
			} else {
				WARN_PRINT("glTF: KHR_materials_specular.specularColorFactor must have three components; using white.");
			}
		}
		_pbr_next_import_texture(p_state, specular_dict, "specularTexture", "KHR_materials_specular", BaseMaterial3D::TEXTURE_SPECULAR_STRENGTH, p_material, r_primary_uv);
		_pbr_next_import_texture(p_state, specular_dict, "specularColorTexture", "KHR_materials_specular", BaseMaterial3D::TEXTURE_SPECULAR_COLOR, p_material, r_primary_uv);
	}

	// Reads a linear RGB color factor, or returns p_default with a warning when it is malformed.
	auto read_color = [](const Dictionary &p_dict, const char *p_key, const char *p_extension_name, const Color &p_default) -> Color {
		if (!p_dict.has(p_key)) {
			return p_default;
		}
		const Variant value = p_dict[p_key];
		if (value.get_type() != Variant::ARRAY || Array(value).size() != 3) {
			WARN_PRINT(vformat("glTF: %s.%s must have three components; using its default.", p_extension_name, p_key));
			return p_default;
		}
		const Array color = value;
		return Color(color[0], color[1], color[2]);
	};

	if (extensions.has("KHR_materials_sheen") && extensions["KHR_materials_sheen"].get_type() == Variant::DICTIONARY) {
		const Dictionary sheen_dict = extensions["KHR_materials_sheen"];
		const Color color = read_color(sheen_dict, "sheenColorFactor", "KHR_materials_sheen", Color(0, 0, 0));
		p_material->set_sheen_color(color.linear_to_srgb());
		p_material->set_sheen_roughness(sheen_dict.get("sheenRoughnessFactor", 0.0));
		const bool color_texture = _pbr_next_import_texture(p_state, sheen_dict, "sheenColorTexture", "KHR_materials_sheen", BaseMaterial3D::TEXTURE_SHEEN_COLOR, p_material, r_primary_uv);
		_pbr_next_import_texture(p_state, sheen_dict, "sheenRoughnessTexture", "KHR_materials_sheen", BaseMaterial3D::TEXTURE_SHEEN_ROUGHNESS, p_material, r_primary_uv);
		// A black sheen color without a texture is the glTF default and has no effect.
		p_material->set_feature(BaseMaterial3D::FEATURE_SHEEN, color_texture || color.r > 0.0f || color.g > 0.0f || color.b > 0.0f);
	}

	if (extensions.has("KHR_materials_iridescence") && extensions["KHR_materials_iridescence"].get_type() == Variant::DICTIONARY) {
		const Dictionary iridescence_dict = extensions["KHR_materials_iridescence"];
		const float factor = iridescence_dict.get("iridescenceFactor", 0.0);
		p_material->set_iridescence_factor(factor);
		p_material->set_iridescence_ior(MAX(1.0f, (float)iridescence_dict.get("iridescenceIor", 1.3)));
		const float thickness_min = iridescence_dict.get("iridescenceThicknessMinimum", 100.0);
		const float thickness_max = iridescence_dict.get("iridescenceThicknessMaximum", 400.0);
		p_material->set_iridescence_thickness_min(MAX(0.0f, thickness_min));
		p_material->set_iridescence_thickness_max(MAX(0.0f, thickness_max));
		const bool factor_texture = _pbr_next_import_texture(p_state, iridescence_dict, "iridescenceTexture", "KHR_materials_iridescence", BaseMaterial3D::TEXTURE_IRIDESCENCE, p_material, r_primary_uv);
		_pbr_next_import_texture(p_state, iridescence_dict, "iridescenceThicknessTexture", "KHR_materials_iridescence", BaseMaterial3D::TEXTURE_IRIDESCENCE_THICKNESS, p_material, r_primary_uv);
		p_material->set_feature(BaseMaterial3D::FEATURE_IRIDESCENCE, factor > 0.0f || factor_texture);
	}

	if (extensions.has("KHR_materials_transmission") && extensions["KHR_materials_transmission"].get_type() == Variant::DICTIONARY) {
		const Dictionary transmission_dict = extensions["KHR_materials_transmission"];
		const float factor = transmission_dict.get("transmissionFactor", 0.0);
		p_material->set_transmission_factor(factor);
		const bool factor_texture = _pbr_next_import_texture(p_state, transmission_dict, "transmissionTexture", "KHR_materials_transmission", BaseMaterial3D::TEXTURE_TRANSMISSION, p_material, r_primary_uv);
		p_material->set_feature(BaseMaterial3D::FEATURE_TRANSMISSION, factor > 0.0f || factor_texture);
	}

	if (extensions.has("KHR_materials_volume") && extensions["KHR_materials_volume"].get_type() == Variant::DICTIONARY) {
		const Dictionary volume_dict = extensions["KHR_materials_volume"];
		const float thickness = volume_dict.get("thicknessFactor", 0.0);
		p_material->set_volume_thickness(MAX(0.0f, thickness));
		const float distance = volume_dict.get("attenuationDistance", Math::INF);
		if (distance > 0.0f) {
			p_material->set_volume_attenuation_distance(distance);
		} else {
			WARN_PRINT(vformat("glTF: KHR_materials_volume has the invalid attenuationDistance %f; using no attenuation.", distance));
		}
		p_material->set_volume_attenuation_color(read_color(volume_dict, "attenuationColor", "KHR_materials_volume", Color(1, 1, 1)));
		const bool thickness_texture = _pbr_next_import_texture(p_state, volume_dict, "thicknessTexture", "KHR_materials_volume", BaseMaterial3D::TEXTURE_THICKNESS, p_material, r_primary_uv);
		p_material->set_feature(BaseMaterial3D::FEATURE_VOLUME, thickness > 0.0f || thickness_texture);
	}

	if (extensions.has("KHR_materials_dispersion") && extensions["KHR_materials_dispersion"].get_type() == Variant::DICTIONARY) {
		const Dictionary dispersion_dict = extensions["KHR_materials_dispersion"];
		const float dispersion = dispersion_dict.get("dispersion", 0.0);
		p_material->set_dispersion_amount(MAX(0.0f, dispersion));
		p_material->set_feature(BaseMaterial3D::FEATURE_DISPERSION, dispersion > 0.0f);
	}
}

void GLTFDocument::_pbr_next_serialize_material(Ref<GLTFState> p_state, const Ref<BaseMaterial3D> &p_material, const String &p_name, Dictionary &r_extensions) {
	if (p_material.is_null()) {
		return;
	}
	const float specular = p_material->get_specular();
	if (!Math::is_equal_approx(specular, 0.5f)) {
		Dictionary ior_dict;
		ior_dict["ior"] = specular_to_ior(specular);
		r_extensions["KHR_materials_ior"] = ior_dict;
		p_state->add_used_extension("KHR_materials_ior");
	}

	if (p_material->get_feature(BaseMaterial3D::FEATURE_CLEARCOAT) && p_material->get_clearcoat() > 0.0f) {
		Dictionary coat_dict;
		coat_dict["clearcoatFactor"] = p_material->get_clearcoat();
		coat_dict["clearcoatRoughnessFactor"] = p_material->get_clearcoat_roughness();
		if (_image_format != "None") {
			Ref<Texture2D> coat_texture = p_material->get_texture(BaseMaterial3D::TEXTURE_CLEARCOAT);
			Ref<Texture2D> roughness_texture = p_material->get_texture(BaseMaterial3D::TEXTURE_CLEARCOAT_ROUGHNESS);
			if (roughness_texture.is_null()) {
				roughness_texture = coat_texture; // Packed: factor in R, roughness in G.
			}
			const struct {
				Ref<Texture2D> texture;
				const char *key;
				const char *suffix;
			} textures[] = {
				{ coat_texture, "clearcoatTexture", "_clearcoat" },
				{ roughness_texture, "clearcoatRoughnessTexture", "_clearcoat_roughness" },
			};
			for (const auto &entry : textures) {
				if (entry.texture.is_null() || entry.texture->get_image().is_null()) {
					continue;
				}
				set_texture_name(entry.texture, entry.texture->get_path(), p_name, entry.suffix);
				const GLTFTextureIndex index = _set_texture(p_state, entry.texture, p_material->get_texture_filter(), p_material->get_flag(BaseMaterial3D::FLAG_USE_TEXTURE_REPEAT));
				if (index != -1) {
					Dictionary texture_dict;
					texture_dict["index"] = index;
					coat_dict[entry.key] = texture_dict;
				}
			}
			Ref<Texture2D> normal_texture = p_material->get_texture(BaseMaterial3D::TEXTURE_CLEARCOAT_NORMAL);
			if (p_material->get_feature(BaseMaterial3D::FEATURE_CLEARCOAT_NORMAL) && normal_texture.is_valid() && normal_texture->get_image().is_valid()) {
				// Restore the blue channel of RG packed normal maps, as the material normal map export does.
				Ref<Image> img = normal_texture->get_image()->duplicate();
				if (img->is_compressed()) {
					img->decompress();
				}
				img->convert(Image::FORMAT_RGBA8);
				for (int y = 0; y < img->get_height(); y++) {
					for (int x = 0; x < img->get_width(); x++) {
						Color c = img->get_pixel(x, y);
						const Vector2 rg = Vector2(c.r, c.g) * 2.0f - Vector2(1.0f, 1.0f);
						c.b = Math::sqrt(MAX(0.0f, 1.0f - rg.dot(rg)));
						img->set_pixel(x, y, c);
					}
				}
				Ref<ImageTexture> converted;
				converted.instantiate();
				converted->set_image(img);
				set_texture_name(converted, normal_texture->get_path(), p_name, "_clearcoat_normal");
				const GLTFTextureIndex index = _set_texture(p_state, converted, p_material->get_texture_filter(), p_material->get_flag(BaseMaterial3D::FLAG_USE_TEXTURE_REPEAT));
				if (index != -1) {
					Dictionary texture_dict;
					texture_dict["index"] = index;
					texture_dict["scale"] = p_material->get_clearcoat_normal_scale();
					coat_dict["clearcoatNormalTexture"] = texture_dict;
				}
			}
		}
		r_extensions["KHR_materials_clearcoat"] = coat_dict;
		p_state->add_used_extension("KHR_materials_clearcoat");
	}

	if (p_material->get_feature(BaseMaterial3D::FEATURE_SPECULAR_TINT)) {
		Dictionary specular_dict;
		if (!Math::is_equal_approx(p_material->get_specular_strength(), 1.0f)) {
			specular_dict["specularFactor"] = p_material->get_specular_strength();
		}
		const Color color = p_material->get_specular_color().srgb_to_linear();
		if (!color.is_equal_approx(Color(1, 1, 1))) {
			Array arr = { color.r, color.g, color.b };
			specular_dict["specularColorFactor"] = arr;
		}
		if (_image_format != "None") {
			const struct {
				BaseMaterial3D::TextureParam param;
				const char *key;
				const char *suffix;
			} textures[] = {
				{ BaseMaterial3D::TEXTURE_SPECULAR_STRENGTH, "specularTexture", "_specular" },
				{ BaseMaterial3D::TEXTURE_SPECULAR_COLOR, "specularColorTexture", "_specular_color" },
			};
			for (const auto &entry : textures) {
				Ref<Texture2D> texture = p_material->get_texture(entry.param);
				if (texture.is_null() || texture->get_image().is_null()) {
					continue;
				}
				set_texture_name(texture, texture->get_path(), p_name, entry.suffix);
				const GLTFTextureIndex index = _set_texture(p_state, texture, p_material->get_texture_filter(), p_material->get_flag(BaseMaterial3D::FLAG_USE_TEXTURE_REPEAT));
				if (index != -1) {
					Dictionary texture_dict;
					texture_dict["index"] = index;
					Dictionary texture_extensions = _serialize_texture_transform_uv1(p_material);
					if (!texture_extensions.is_empty()) {
						texture_dict["extensions"] = texture_extensions;
						p_state->use_khr_texture_transform = true;
					}
					specular_dict[entry.key] = texture_dict;
				}
			}
		}
		r_extensions["KHR_materials_specular"] = specular_dict;
		p_state->add_used_extension("KHR_materials_specular");
	}

	// Writes the texture of p_param as the glTF texture info p_key of p_dict (UV1 and its transform only, like the material).
	auto export_texture = [&](Dictionary &p_dict, BaseMaterial3D::TextureParam p_param, const char *p_key, const char *p_suffix) {
		if (_image_format == "None") {
			return;
		}
		Ref<Texture2D> texture = p_material->get_texture(p_param);
		if (texture.is_null() || texture->get_image().is_null()) {
			return;
		}
		set_texture_name(texture, texture->get_path(), p_name, p_suffix);
		const GLTFTextureIndex index = _set_texture(p_state, texture, p_material->get_texture_filter(), p_material->get_flag(BaseMaterial3D::FLAG_USE_TEXTURE_REPEAT));
		if (index != -1) {
			Dictionary texture_dict;
			texture_dict["index"] = index;
			Dictionary texture_extensions = _serialize_texture_transform_uv1(p_material);
			if (!texture_extensions.is_empty()) {
				texture_dict["extensions"] = texture_extensions;
				p_state->use_khr_texture_transform = true;
			}
			p_dict[p_key] = texture_dict;
		}
	};

	if (p_material->get_feature(BaseMaterial3D::FEATURE_SHEEN)) {
		Dictionary sheen_dict;
		const Color color = p_material->get_sheen_color().srgb_to_linear();
		Array color_array = { color.r, color.g, color.b };
		sheen_dict["sheenColorFactor"] = color_array;
		sheen_dict["sheenRoughnessFactor"] = p_material->get_sheen_roughness();
		export_texture(sheen_dict, BaseMaterial3D::TEXTURE_SHEEN_COLOR, "sheenColorTexture", "_sheen_color");
		export_texture(sheen_dict, BaseMaterial3D::TEXTURE_SHEEN_ROUGHNESS, "sheenRoughnessTexture", "_sheen_roughness");
		r_extensions["KHR_materials_sheen"] = sheen_dict;
		p_state->add_used_extension("KHR_materials_sheen");
	}

	if (p_material->get_feature(BaseMaterial3D::FEATURE_IRIDESCENCE)) {
		Dictionary iridescence_dict;
		iridescence_dict["iridescenceFactor"] = p_material->get_iridescence_factor();
		iridescence_dict["iridescenceIor"] = p_material->get_iridescence_ior();
		iridescence_dict["iridescenceThicknessMinimum"] = p_material->get_iridescence_thickness_min();
		iridescence_dict["iridescenceThicknessMaximum"] = p_material->get_iridescence_thickness_max();
		export_texture(iridescence_dict, BaseMaterial3D::TEXTURE_IRIDESCENCE, "iridescenceTexture", "_iridescence");
		export_texture(iridescence_dict, BaseMaterial3D::TEXTURE_IRIDESCENCE_THICKNESS, "iridescenceThicknessTexture", "_iridescence_thickness");
		r_extensions["KHR_materials_iridescence"] = iridescence_dict;
		p_state->add_used_extension("KHR_materials_iridescence");
	}

	if (p_material->get_feature(BaseMaterial3D::FEATURE_TRANSMISSION)) {
		Dictionary transmission_dict;
		transmission_dict["transmissionFactor"] = p_material->get_transmission_factor();
		export_texture(transmission_dict, BaseMaterial3D::TEXTURE_TRANSMISSION, "transmissionTexture", "_transmission");
		r_extensions["KHR_materials_transmission"] = transmission_dict;
		p_state->add_used_extension("KHR_materials_transmission");

		if (p_material->get_feature(BaseMaterial3D::FEATURE_VOLUME)) {
			Dictionary volume_dict;
			volume_dict["thicknessFactor"] = p_material->get_volume_thickness();
			if (Math::is_finite(p_material->get_volume_attenuation_distance())) {
				volume_dict["attenuationDistance"] = p_material->get_volume_attenuation_distance();
			}
			const Color attenuation = p_material->get_volume_attenuation_color();
			if (!attenuation.is_equal_approx(Color(1, 1, 1))) {
				Array attenuation_array = { attenuation.r, attenuation.g, attenuation.b };
				volume_dict["attenuationColor"] = attenuation_array;
			}
			export_texture(volume_dict, BaseMaterial3D::TEXTURE_THICKNESS, "thicknessTexture", "_thickness");
			r_extensions["KHR_materials_volume"] = volume_dict;
			p_state->add_used_extension("KHR_materials_volume");

			if (p_material->get_feature(BaseMaterial3D::FEATURE_DISPERSION) && p_material->get_dispersion_amount() > 0.0f) {
				Dictionary dispersion_dict;
				dispersion_dict["dispersion"] = p_material->get_dispersion_amount();
				r_extensions["KHR_materials_dispersion"] = dispersion_dict;
				p_state->add_used_extension("KHR_materials_dispersion");
			}
		}
	}
}
