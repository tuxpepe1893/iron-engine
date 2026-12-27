/**************************************************************************/
/*  rasterizer_scene_borealis.cpp                                            */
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

#include "rasterizer_scene_borealis.h"

#ifdef GLES3_ENABLED

#include "core/config/project_settings.h"
#include "core/os/os.h"
#include "drivers/borealis/borealis_test_backend.h"
#include "drivers/borealis/scene/borealis_composite.h"
#include "drivers/borealis/scene/borealis_texture_data.h"
#include "drivers/gles3/storage/config.h"
#include "drivers/gles3/storage/light_storage.h"
#include "drivers/gles3/storage/material_storage.h"
#include "drivers/gles3/storage/mesh_storage.h"
#include "drivers/gles3/storage/particles_storage.h"
#include "drivers/gles3/storage/render_scene_buffers_gles3.h"
#include "drivers/gles3/storage/texture_storage.h"

#include "servers/rendering/renderer_compositor.h"
#include "servers/rendering/rendering_server.h"
#include "servers/rendering/rendering_server_globals.h"

RasterizerSceneBorealis *RasterizerSceneBorealis::singleton = nullptr;

/* Wire types */

static PackedFloat32Array color_to_array(const Color &p_color) {
	PackedFloat32Array a;
	a.resize(4);
	float *w = a.ptrw();
	w[0] = p_color.r;
	w[1] = p_color.g;
	w[2] = p_color.b;
	w[3] = p_color.a;
	return a;
}

static PackedFloat32Array projection_to_array(const Projection &p_projection) {
	PackedFloat32Array a;
	a.resize(16);
	float *w = a.ptrw();
	for (int c = 0; c < 4; c++) {
		for (int r = 0; r < 4; r++) {
			w[c * 4 + r] = p_projection.columns[c][r];
		}
	}
	return a;
}

static PackedFloat32Array basis_to_array(const Basis &p_basis) {
	PackedFloat32Array a;
	a.resize(9);
	float *w = a.ptrw();
	for (int c = 0; c < 3; c++) {
		Vector3 col = p_basis.get_column(c);
		w[c * 3 + 0] = col.x;
		w[c * 3 + 1] = col.y;
		w[c * 3 + 2] = col.z;
	}
	return a;
}

static PackedFloat32Array aabb_to_array(const AABB &p_aabb) {
	PackedFloat32Array a;
	a.resize(6);
	float *w = a.ptrw();
	w[0] = p_aabb.position.x;
	w[1] = p_aabb.position.y;
	w[2] = p_aabb.position.z;
	w[3] = p_aabb.size.x;
	w[4] = p_aabb.size.y;
	w[5] = p_aabb.size.z;
	return a;
}

static PackedInt32Array ints_to_array(std::initializer_list<int32_t> p_values) {
	PackedInt32Array a;
	for (int32_t v : p_values) {
		a.push_back(v);
	}
	return a;
}

// Vertex arrays of a surface as flat float arrays (3 floats per Vector3, 2 per Vector2, 4 per Color).
static Variant flatten_array(const Variant &p_array) {
	switch (p_array.get_type()) {
		case Variant::PACKED_VECTOR3_ARRAY: {
			PackedVector3Array v = p_array;
			PackedFloat32Array a;
			a.resize(v.size() * 3);
			float *w = a.ptrw();
			for (int i = 0; i < v.size(); i++) {
				w[i * 3 + 0] = v[i].x;
				w[i * 3 + 1] = v[i].y;
				w[i * 3 + 2] = v[i].z;
			}
			return a;
		}
		case Variant::PACKED_VECTOR2_ARRAY: {
			PackedVector2Array v = p_array;
			PackedFloat32Array a;
			a.resize(v.size() * 2);
			float *w = a.ptrw();
			for (int i = 0; i < v.size(); i++) {
				w[i * 2 + 0] = v[i].x;
				w[i * 2 + 1] = v[i].y;
			}
			return a;
		}
		case Variant::PACKED_COLOR_ARRAY: {
			PackedColorArray v = p_array;
			PackedFloat32Array a;
			a.resize(v.size() * 4);
			float *w = a.ptrw();
			for (int i = 0; i < v.size(); i++) {
				w[i * 4 + 0] = v[i].r;
				w[i * 4 + 1] = v[i].g;
				w[i * 4 + 2] = v[i].b;
				w[i * 4 + 3] = v[i].a;
			}
			return a;
		}
		default:
			return p_array;
	}
}

// Shader parameter values: scalars stay, vectors and colors become float arrays.
static Variant param_to_wire(const Variant &p_value) {
	switch (p_value.get_type()) {
		case Variant::VECTOR2: {
			Vector2 v = p_value;
			return PackedFloat32Array({ v.x, v.y });
		}
		case Variant::VECTOR3: {
			Vector3 v = p_value;
			return PackedFloat32Array({ v.x, v.y, v.z });
		}
		case Variant::VECTOR4: {
			Vector4 v = p_value;
			return PackedFloat32Array({ v.x, v.y, v.z, v.w });
		}
		case Variant::COLOR:
			return color_to_array(p_value);
		case Variant::VECTOR2I: {
			Vector2i v = p_value;
			return PackedFloat32Array({ (float)v.x, (float)v.y });
		}
		case Variant::VECTOR3I: {
			Vector3i v = p_value;
			return PackedFloat32Array({ (float)v.x, (float)v.y, (float)v.z });
		}
		case Variant::VECTOR4I: {
			Vector4i v = p_value;
			return PackedFloat32Array({ (float)v.x, (float)v.y, (float)v.z, (float)v.w });
		}
		default:
			return p_value;
	}
}

/* Geometry instances */

RenderGeometryInstance *RasterizerSceneBorealis::geometry_instance_create(RID p_base) {
	RSE::InstanceType type = RSG::utilities->get_base_type(p_base);
	ERR_FAIL_COND_V(!((1 << type) & RSE::INSTANCE_GEOMETRY_MASK), nullptr);

	GeometryInstanceBorealis *ginstance = memnew(GeometryInstanceBorealis);
	ginstance->data = memnew(GeometryInstanceBorealis::Data);
	ginstance->id = instance_ids.allocate();

	ginstance->data->base = p_base;
	ginstance->data->base_type = type;
	ginstance->data->dirty_dependencies = true;
	ginstance->is_multimesh = type == RSE::INSTANCE_MULTIMESH;
	ginstance->is_particles = type == RSE::INSTANCE_PARTICLES;
	ginstance->data->dependency_tracker.userdata = ginstance;
	ginstance->data->dependency_tracker.changed_callback = [](Dependency::DependencyChangedNotification p_notification, DependencyTracker *p_tracker) {
		switch (p_notification) {
			case Dependency::DEPENDENCY_CHANGED_MATERIAL:
			case Dependency::DEPENDENCY_CHANGED_MESH:
			case Dependency::DEPENDENCY_CHANGED_MULTIMESH:
			case Dependency::DEPENDENCY_CHANGED_MULTIMESH_VISIBLE_INSTANCES:
			case Dependency::DEPENDENCY_CHANGED_SKELETON_DATA: {
				GeometryInstanceBorealis *gi = static_cast<GeometryInstanceBorealis *>(p_tracker->userdata);
				gi->dirty = true;
				gi->data->dirty_dependencies = true;
			} break;
			default: {
			} break;
		}
	};
	ginstance->data->dependency_tracker.deleted_callback = [](const RID &p_dependency, DependencyTracker *p_tracker) {
		GeometryInstanceBorealis *gi = static_cast<GeometryInstanceBorealis *>(p_tracker->userdata);
		gi->dirty = true;
		gi->data->dirty_dependencies = true;
	};

	return ginstance;
}

float RasterizerSceneBorealis::GeometryInstanceBorealis::get_alpha(const Vector3 &p_camera_position) const {
	float alpha = force_alpha * parent_fade_alpha;
	if (fade_near || fade_far) {
		const float distance = p_camera_position.distance_to(transformed_aabb.get_center());
		if (fade_near) {
			alpha *= Math::smoothstep(fade_near_begin, fade_near_end, distance);
		}
		if (fade_far) {
			alpha *= 1.0f - Math::smoothstep(fade_far_begin, fade_far_end, distance);
		}
	}
	return alpha;
}

void RasterizerSceneBorealis::geometry_instance_free(RenderGeometryInstance *p_geometry_instance) {
	GeometryInstanceBorealis *ginstance = static_cast<GeometryInstanceBorealis *>(p_geometry_instance);
	ERR_FAIL_NULL(ginstance);
	for (const auto &pass : ginstance->particle_passes) {
		if (pass.instance) {
			pending_freed_instances.push_back(pass.instance);
			pending_freed_multimeshes.push_back(pass.multimesh);
		}
	}
	if (ginstance->sent) {
		pending_freed_instances.push_back(ginstance->id);
	} else {
		instance_ids.release(ginstance->id);
	}
	memdelete(ginstance->data);
	memdelete(ginstance);
}

/* Sky */

RID RasterizerSceneBorealis::sky_allocate() {
	return sky_owner.allocate_rid();
}

void RasterizerSceneBorealis::sky_initialize(RID p_rid) {
	sky_owner.initialize_rid(p_rid);
	Sky *sky = sky_owner.get_or_null(p_rid);
	sky->id = sky_ids.allocate();
}

void RasterizerSceneBorealis::sky_set_radiance_size(RID p_sky, int p_radiance_size) {
	Sky *sky = sky_owner.get_or_null(p_sky);
	ERR_FAIL_NULL(sky);
	ERR_FAIL_COND_MSG(p_radiance_size < 32 || p_radiance_size > 2048, "Sky radiance size must be between 32 and 2048");
	sky->radiance_size = p_radiance_size;
}

void RasterizerSceneBorealis::sky_set_mode(RID p_sky, RSE::SkyMode p_mode) {
	Sky *sky = sky_owner.get_or_null(p_sky);
	ERR_FAIL_NULL(sky);
	sky->mode = p_mode;
}

void RasterizerSceneBorealis::sky_set_material(RID p_sky, RID p_material) {
	Sky *sky = sky_owner.get_or_null(p_sky);
	ERR_FAIL_NULL(sky);
	if (sky->material != p_material) {
		sky->material = p_material;
		sky->version++;
	}
}

bool RasterizerSceneBorealis::free(RID p_rid) {
	if (is_environment(p_rid)) {
		environment_free(p_rid);
	} else if (sky_owner.owns(p_rid)) {
		Sky *sky = sky_owner.get_or_null(p_rid);
		ERR_FAIL_NULL_V(sky, false);
		pending_freed_skies.push_back(sky->id);
		sky_owner.free(p_rid);
	} else if (GLES3::LightStorage::get_singleton()->owns_light_instance(p_rid)) {
		HashMap<RID, int32_t>::Iterator it = light_instance_ids.find(p_rid);
		if (it) {
			pending_freed_lights.push_back(it->value);
			light_instance_ids.remove(it);
		}
		if (const AreaSamples *samples = area_samples.getptr(p_rid)) {
			for (int32_t id : samples->ids) {
				if (id != 0) {
					pending_freed_lights.push_back(id);
				}
			}
			area_samples.erase(p_rid);
		}
		GLES3::LightStorage::get_singleton()->light_instance_free(p_rid);
	} else if (RSG::camera_attributes->owns_camera_attributes(p_rid)) {
		RSG::camera_attributes->camera_attributes_free(p_rid);
	} else {
		return false;
	}
	return true;
}

void RasterizerSceneBorealis::set_time(double p_time, double p_step) {
	time = p_time;
	time_step = p_step;
}

Ref<RenderSceneBuffers> RasterizerSceneBorealis::render_buffers_create() {
	Ref<RenderSceneBuffersGLES3> rb;
	rb.instantiate();
	return rb;
}

/* Initialization */

Dictionary RasterizerSceneBorealis::_settings_dictionary() const {
	Dictionary settings;
	settings["shadow_filter"] = shadow_filter;
	settings["max_shadowed_directional_lights"] = max_shadowed_directional_lights;
	settings["reflection_resolution"] = reflection_resolution;
	settings["validation"] = validation;
	return settings;
}

bool RasterizerSceneBorealis::_initialize() {
	if (initialized) {
		return true;
	}
	if (init_failed) {
		return false;
	}
	const BorealisBackendFunctions *functions = borealis_backend_get();
#ifdef DEBUG_ENABLED
	{
		// Debug builds: IRON_BOREALIS_TEST_BACKEND selects a fake backend (drivers/borealis/borealis_test_backend.h). It
		// takes priority over the real backend, which modules/mono registers whenever .NET is available.
		const String test_value = OS::get_singleton()->get_environment("IRON_BOREALIS_TEST_BACKEND");
		BorealisTestBackend::Mode mode;
		float constant[3] = { 0, 0, 0 };
		if (test_value == "none") {
			functions = nullptr;
		} else if (!test_value.is_empty() && BorealisTestBackend::parse_mode(test_value, mode, constant)) {
			const BorealisBackendFunctions test_functions = BorealisTestBackend::make_functions(mode, constant);
			borealis_backend_register(&test_functions);
			functions = borealis_backend_get();
		}
	}
#endif
	if (!functions) {
		// The backend is registered once .NET started (modules/mono). Without it (no .NET, headless, the managed
		// renderer is missing) nothing is drawn.
		ERR_PRINT_ONCE("Borealis: no 3D renderer backend is registered, 3D is not drawn. Either this build has no .NET module, or the Borealis folder (GodotSharp/Borealis in the editor, <data folder>/Borealis in an exported game) is missing or failed to load.");
		return false;
	}
	const BorealisBackendPaths &paths = borealis_backend_get_paths();
	Variant settings = _settings_dictionary();
	if (!functions->initialize(paths.content_root.utf8().get_data(), paths.native_dir.utf8().get_data(), paths.cache_dir.utf8().get_data(), &settings)) {
		ERR_PRINT("RasterizerSceneBorealis: Could not initialize the Borealis renderer (see the output above), 3D rendering is disabled.");
		init_failed = true;
		return false;
	}
	backend = functions;
	if (!composite) {
		composite = memnew(BorealisComposite);
	}
	initialized = true;
	return true;
}

void RasterizerSceneBorealis::finalize() {
	if (initialized) {
		if (backend && backend->shutdown) {
			backend->shutdown();
		}
		backend = nullptr;
		synced_textures.clear();
		synced_textures_srgb.clear();
		initialized = false;
	}
	if (composite) {
		memdelete(composite);
		composite = nullptr;
	}
}

/* Textures */

int32_t RasterizerSceneBorealis::_sync_texture(RID p_texture, bool p_srgb, int p_depth) {
	GLES3::TextureStorage *texture_storage = GLES3::TextureStorage::get_singleton();
	GLES3::Texture *texture = texture_storage->get_texture(p_texture);
	if (!texture) {
		return 0;
	}
	if (texture->is_proxy) {
		if (texture->proxy_to.is_valid() && p_depth < 4) {
			return _sync_texture(texture->proxy_to, p_srgb, p_depth + 1);
		}
		return 0;
	}
	if (texture->tex_id == 0 || texture->width <= 0 || texture->height <= 0) {
		return 0;
	}

	// The pixels of the textures that are drawn into (viewport textures) change without notice: refresh them from time to time.
	const uint64_t version = texture->version + (texture->is_render_target ? render_count / 30 : 0);

	TextureSync &sync = (p_srgb ? synced_textures_srgb : synced_textures)[p_texture];
	if (sync.id == 0) {
		sync.id = texture_ids.allocate();
		sync.sent_version = 0;
	}
	if (sync.sent_version == version && sync.gl_id == texture->tex_id) {
		return sync.valid ? sync.id : 0;
	}
	sync.srgb = p_srgb;
	sync.sent_version = version;
	sync.gl_id = texture->tex_id;
	sync.valid = false;

	Vector<Ref<Image>> images;
	String type = "2d";
	switch (texture->type) {
		case GLES3::Texture::TYPE_2D: {
			images.push_back(texture_storage->texture_2d_get(p_texture));
		} break;
		case GLES3::Texture::TYPE_LAYERED: {
			type = texture->layered_type == RSE::TEXTURE_LAYERED_CUBEMAP ? "cube" : "array";
			for (int i = 0; i < texture->layers; i++) {
				images.push_back(texture_storage->texture_2d_layer_get(p_texture, i));
			}
		} break;
		case GLES3::Texture::TYPE_3D: {
			type = "3d";
			images = texture_storage->texture_3d_get(p_texture);
		} break;
	}

	BorealisTexturePack pack;
	if (!borealis_pack_images(images, pack)) {
		WARN_PRINT_ONCE(vformat("Borealis: could not read back the pixels of the texture '%s' (%d x %d), it is drawn without it.", texture->path, texture->width, texture->height));
		return 0;
	}

	Dictionary d;
	d["id"] = sync.id;
	d["version"] = (int64_t)version;
	d["type"] = type;
	d["width"] = pack.width;
	d["height"] = pack.height;
	d["layers"] = pack.layers;
	d["format"] = pack.format;
	// True once a material samples the texture with the source_color hint (the bytes are then sRGB encoded).
	d["srgb"] = sync.srgb;
	d["mipmaps"] = pack.mipmaps;
	d["data"] = pack.data;
	frame_updates.textures.push_back(d);
	sync.valid = true;
	return sync.id;
}

// Describes a texture of a material ({ id, filter, repeat }) and makes sure the backend has its pixels. Returns a null
// Variant for textures that cannot be sent.
Variant RasterizerSceneBorealis::_texture_description(RID p_texture, bool p_srgb, int p_filter, int p_repeat) {
	int32_t id = _sync_texture(p_texture, p_srgb);
	if (id == 0) {
		return Variant();
	}
	Dictionary d;
	d["id"] = id;
	d["srgb"] = p_srgb;
	// Sampler state of the shader uniform (ShaderLanguage::TextureFilter, TextureRepeat); optional extension of the protocol.
	d["filter"] = p_filter;
	d["repeat"] = p_repeat;
	return d;
}

/* Materials */

static const char *blend_mode_name(GLES3::SceneShaderData::BlendMode p_mode) {
	switch (p_mode) {
		case GLES3::SceneShaderData::BLEND_MODE_ADD:
			return "add";
		case GLES3::SceneShaderData::BLEND_MODE_SUB:
			return "sub";
		case GLES3::SceneShaderData::BLEND_MODE_MUL:
			return "mul";
		case GLES3::SceneShaderData::BLEND_MODE_PREMULT_ALPHA:
			return "premul";
		default:
			return "mix";
	}
}

Dictionary RasterizerSceneBorealis::_material_to_dictionary(RID p_material, int p_depth) {
	GLES3::MaterialStorage *material_storage = GLES3::MaterialStorage::get_singleton();
	GLES3::Material *material = material_storage->get_material(p_material);

	Dictionary d;
	bool valid = material && material->shader && material->shader->data;
	d["valid"] = false;
	d["next"] = -1;
	d["priority"] = 0;
	Dictionary flags;
	d["flags"] = flags;
	if (!valid) {
		return d;
	}

	GLES3::ShaderData *shader_data = material->shader->data;
	d["valid"] = true;
	d["code"] = material->shader->code;
	d["priority"] = (int)material->priority;
	if (material->next_pass.is_valid() && p_depth < 4) {
		d["next"] = _sync_material(material->next_pass, p_depth + 1);
	}

	if (GLES3::SceneShaderData *scene_data = dynamic_cast<GLES3::SceneShaderData *>(shader_data)) {
		d["valid"] = scene_data->valid;
		flags["blend"] = blend_mode_name(scene_data->blend_mode);
		flags["depthDraw"] = scene_data->depth_draw == GLES3::SceneShaderData::DEPTH_DRAW_DISABLED ? "never" : (scene_data->depth_draw == GLES3::SceneShaderData::DEPTH_DRAW_ALWAYS ? "always" : "opaque");
		flags["depthTest"] = scene_data->depth_test == GLES3::SceneShaderData::DEPTH_TEST_DISABLED ? "disabled" : (scene_data->depth_test == GLES3::SceneShaderData::DEPTH_TEST_ENABLED_INVERTED ? "inverted" : "enabled");
		flags["cull"] = scene_data->cull_mode == RSE::CULL_MODE_DISABLED ? "disabled" : (scene_data->cull_mode == RSE::CULL_MODE_FRONT ? "front" : "back");
		flags["unshaded"] = scene_data->unshaded;
		flags["alpha"] = scene_data->uses_alpha || scene_data->uses_blend_alpha;
		flags["alphaClip"] = scene_data->uses_alpha_clip;
		flags["color"] = scene_data->uses_color;
		flags["pointSize"] = scene_data->uses_point_size;
		flags["usesPosition"] = scene_data->uses_position;
		flags["wireframe"] = scene_data->wireframe;
		flags["screenTexture"] = scene_data->uses_screen_texture;
	}

	Dictionary params;
	Dictionary hints;
	Dictionary textures;
	for (const KeyValue<StringName, ShaderLanguage::ShaderNode::Uniform> &E : shader_data->uniforms) {
		const ShaderLanguage::ShaderNode::Uniform &u = E.value;
		if (u.scope != ShaderLanguage::ShaderNode::Uniform::SCOPE_LOCAL) {
			continue;
		}
		Variant value;
		HashMap<StringName, Variant>::Iterator it = material->params.find(E.key);
		if (it) {
			value = it->value;
		} else if (!u.is_texture()) {
			value = shader_data->get_default_parameter(E.key);
		}
		if (u.is_texture()) {
			if (value.get_type() == Variant::RID) {
				// For a sampler the shader language keeps source_color in `use_color`, apart from `hint` (which holds one of
				// hint_default_black, hint_normal, ...): `hint == HINT_SOURCE_COLOR` is never true for a sampler, and a
				// second hint must not change what the first says. The managed side gets every hint of the uniform.
				Variant t = _texture_description(value, u.use_color, u.filter, u.repeat);
				if (t.get_type() != Variant::NIL) {
					textures[String(E.key)] = t;
				}
				String texture_hints = u.use_color ? String("source_color") : String();
				const String other_hint = ShaderLanguage::get_uniform_hint_name(u.hint);
				if (!other_hint.is_empty()) {
					texture_hints += (texture_hints.is_empty() ? "" : ",") + other_hint;
				}
				if (!texture_hints.is_empty()) {
					hints[String(E.key)] = texture_hints;
				}
			}
			continue;
		}
		switch (value.get_type()) {
			case Variant::BOOL:
			case Variant::INT:
			case Variant::FLOAT:
			case Variant::VECTOR2:
			case Variant::VECTOR3:
			case Variant::VECTOR4:
			case Variant::COLOR:
			case Variant::VECTOR2I:
			case Variant::VECTOR3I:
			case Variant::VECTOR4I: {
				params[String(E.key)] = param_to_wire(value);
				if (u.hint == ShaderLanguage::ShaderNode::Uniform::HINT_SOURCE_COLOR) {
					hints[String(E.key)] = "source_color";
				}
			} break;
			default:
				break;
		}
	}
	d["params"] = params;
	d["hints"] = hints;
	d["textures"] = textures;
	return d;
}

int32_t RasterizerSceneBorealis::_sync_material(RID p_material, int p_depth) {
	if (p_material.is_null()) {
		return -1;
	}
	GLES3::MaterialStorage *material_storage = GLES3::MaterialStorage::get_singleton();
	GLES3::Material *material = material_storage->get_material(p_material);
	if (!material) {
		return -1;
	}
	MaterialSync &sync = synced_materials[p_material];
	if (sync.id == 0) {
		sync.id = material_ids.allocate();
		sync.version = 0;
	}
	if (sync.version != material->version || sync.forced_version != material_force_version) {
		sync.version = material->version;
		sync.forced_version = material_force_version;
		Dictionary d = _material_to_dictionary(p_material, p_depth);
		d["id"] = sync.id;
		frame_updates.materials.push_back(d);
	}
	return sync.id;
}

/* Meshes */

int32_t RasterizerSceneBorealis::_sync_mesh(RID p_mesh) {
	GLES3::MeshStorage *mesh_storage = GLES3::MeshStorage::get_singleton();
	GLES3::Mesh *mesh = mesh_storage->get_mesh(p_mesh);
	if (!mesh) {
		return 0;
	}
	MeshSync &sync = synced_meshes[p_mesh];
	if (sync.id == 0) {
		sync.id = mesh_ids.allocate();
		sync.version = 0;
	}
	if (sync.version == mesh->version) {
		return sync.id;
	}
	sync.version = mesh->version;

	RenderingServer *rs = RenderingServer::get_singleton();
	RendererMeshStorage *rms = mesh_storage;

	Dictionary d;
	d["id"] = sync.id;
	d["bsRelative"] = mesh->blend_shape_mode == RSE::BLEND_SHAPE_MODE_RELATIVE;
	Array surfaces;
	for (uint32_t i = 0; i < mesh->surface_count; i++) {
		RenderingServerTypes::SurfaceData sd = rms->mesh_get_surface(p_mesh, (int)i);
		// Surfaces that cannot be drawn stay as null entries: surface indices have to match the ones of the instances.
		if (sd.vertex_count == 0 || (sd.format & RSE::ARRAY_FLAG_USE_2D_VERTICES) || sd.primitive >= RSE::PRIMITIVE_MAX) {
			surfaces.push_back(Variant());
			continue;
		}
		Array arrays = rs->mesh_create_arrays_from_surface_data(sd);
		if (arrays.size() < RSE::ARRAY_MAX || arrays[RSE::ARRAY_VERTEX].get_type() == Variant::NIL) {
			surfaces.push_back(Variant());
			continue;
		}
		Dictionary s;
		s["prim"] = (int)sd.primitive;
		s["pos"] = flatten_array(arrays[RSE::ARRAY_VERTEX]);
		if (arrays[RSE::ARRAY_NORMAL].get_type() != Variant::NIL) {
			s["nrm"] = flatten_array(arrays[RSE::ARRAY_NORMAL]);
		}
		if (arrays[RSE::ARRAY_TANGENT].get_type() != Variant::NIL) {
			s["tan"] = arrays[RSE::ARRAY_TANGENT];
		}
		if (arrays[RSE::ARRAY_COLOR].get_type() != Variant::NIL) {
			s["col"] = flatten_array(arrays[RSE::ARRAY_COLOR]);
		}
		if (arrays[RSE::ARRAY_TEX_UV].get_type() != Variant::NIL) {
			s["uv"] = flatten_array(arrays[RSE::ARRAY_TEX_UV]);
		}
		if (arrays[RSE::ARRAY_TEX_UV2].get_type() != Variant::NIL) {
			s["uv2"] = flatten_array(arrays[RSE::ARRAY_TEX_UV2]);
		}
		if (arrays[RSE::ARRAY_BONES].get_type() != Variant::NIL && arrays[RSE::ARRAY_WEIGHTS].get_type() != Variant::NIL) {
			s["bones"] = arrays[RSE::ARRAY_BONES];
			s["weights"] = arrays[RSE::ARRAY_WEIGHTS];
		}
		if (arrays[RSE::ARRAY_INDEX].get_type() != Variant::NIL) {
			s["idx"] = arrays[RSE::ARRAY_INDEX];
		}
		s["aabb"] = aabb_to_array(sd.aabb);
		s["mat"] = _sync_material(mesh->surfaces[i]->material);

		if (mesh->blend_shape_count > 0 && (sd.primitive == RSE::PRIMITIVE_TRIANGLES || sd.primitive == RSE::PRIMITIVE_TRIANGLE_STRIP)) {
			TypedArray<Array> shapes = rs->mesh_surface_get_blend_shape_arrays(p_mesh, (int)i);
			Array morph;
			for (int j = 0; j < shapes.size(); j++) {
				Array shape = shapes[j];
				if (shape.size() <= RSE::ARRAY_NORMAL || shape[RSE::ARRAY_VERTEX].get_type() == Variant::NIL) {
					continue;
				}
				Dictionary m;
				m["pos"] = flatten_array(shape[RSE::ARRAY_VERTEX]);
				if (shape[RSE::ARRAY_NORMAL].get_type() != Variant::NIL) {
					m["nrm"] = flatten_array(shape[RSE::ARRAY_NORMAL]);
				}
				morph.push_back(m);
			}
			if (!morph.is_empty()) {
				s["morph"] = morph;
			}
		}
		surfaces.push_back(s);
	}
	d["surfaces"] = surfaces;
	frame_updates.meshes.push_back(d);
	return sync.id;
}

int32_t RasterizerSceneBorealis::_sync_multimesh(RID p_multimesh) {
	GLES3::MeshStorage *mesh_storage = GLES3::MeshStorage::get_singleton();
	GLES3::MultiMesh *multimesh = mesh_storage->get_multimesh(p_multimesh);
	if (!multimesh) {
		return 0;
	}
	MultiMeshSync &sync = synced_multimeshes[p_multimesh];
	if (sync.id == 0) {
		sync.id = multimesh_ids.allocate();
		sync.version = 0;
	}
	int32_t mesh_id = multimesh->mesh.is_valid() ? _sync_mesh(multimesh->mesh) : 0;
	if (sync.version == multimesh->version && sync.mesh_id == mesh_id) {
		return sync.id;
	}
	sync.version = multimesh->version;
	sync.mesh_id = mesh_id;

	Dictionary d;
	d["id"] = sync.id;
	d["mesh"] = mesh_id;
	int capacity = multimesh->instances;
	int count = mesh_storage->multimesh_get_instances_to_draw(p_multimesh);
	bool is_3d = multimesh->xform_format == RSE::MULTIMESH_TRANSFORM_3D;
	d["capacity"] = is_3d ? capacity : 0;
	d["count"] = is_3d ? count : 0;
	uint32_t stride = 12 + (multimesh->uses_colors ? 4 : 0) + (multimesh->uses_custom_data ? 4 : 0);
	d["stride"] = (int)stride;
	d["hasColor"] = multimesh->uses_colors;
	d["colorOffset"] = 12;
	if (is_3d && capacity > 0) {
		d["data"] = mesh_storage->_multimesh_get_buffer(p_multimesh);
	} else {
		d["data"] = PackedFloat32Array();
	}
	frame_updates.multimeshes.push_back(d);
	return sync.id;
}

int32_t RasterizerSceneBorealis::_sync_skeleton(RID p_skeleton) {
	GLES3::MeshStorage *mesh_storage = GLES3::MeshStorage::get_singleton();
	GLES3::Skeleton *skeleton = mesh_storage->get_skeleton(p_skeleton);
	if (!skeleton || skeleton->use_2d || skeleton->size == 0) {
		return 0;
	}
	SkeletonSync &sync = synced_skeletons[p_skeleton];
	if (sync.id == 0) {
		sync.id = skeleton_ids.allocate();
		sync.version = 0;
	}
	if (sync.version == skeleton->version) {
		return sync.id;
	}
	sync.version = skeleton->version;
	Dictionary d;
	d["id"] = sync.id;
	PackedFloat32Array bones;
	bones.resize(skeleton->size * 12);
	memcpy(bones.ptrw(), skeleton->data.ptr(), sizeof(float) * skeleton->size * 12);
	d["bones"] = bones;
	frame_updates.skeletons.push_back(d);
	return sync.id;
}

/* Instances */

static PackedFloat32Array transform_to_array(const Transform3D &p_transform) {
	PackedFloat32Array a;
	a.resize(16);
	float *w = a.ptrw();
	for (int c = 0; c < 3; c++) {
		Vector3 col = p_transform.basis.get_column(c);
		w[c * 4 + 0] = col.x;
		w[c * 4 + 1] = col.y;
		w[c * 4 + 2] = col.z;
		w[c * 4 + 3] = 0.0f;
	}
	w[12] = p_transform.origin.x;
	w[13] = p_transform.origin.y;
	w[14] = p_transform.origin.z;
	w[15] = 1.0f;
	return a;
}

// A particle draw pass is a multimesh in the Borealis frame protocol. Reuse its
// IDs as particles move, and share the camera-specific data with all passes.
void RasterizerSceneBorealis::_sync_particles(GeometryInstanceBorealis *p_instance) {
	if (p_instance->particle_view == render_count) {
		return; // Already submitted for this view, possibly by a shadow caster.
	}
	p_instance->particle_view = render_count;
	auto &passes = p_instance->particle_passes;
	for (auto &pass : passes) {
		pass.visible = false;
	}
	GLES3::ParticlesStorage *storage = GLES3::ParticlesStorage::get_singleton();
	const RID base = p_instance->data->base;
	if (storage->particles_is_inactive(base)) {
		return;
	}
	storage->particles_request_process(base);
	bool local = false;
	PackedFloat32Array rows = storage->particles_get_instances_3d(base, particle_camera, local);
	const Transform3D transform = local ? p_instance->transform : Transform3D();
	const int count = rows.size() / 16;
	const int pass_count = storage->particles_get_draw_passes(base);
	const float alpha = p_instance->get_alpha(camera_position);
	const int32_t material = _sync_material(p_instance->data->material_override);
	const int32_t overlay = _sync_material(p_instance->data->material_overlay);

	if ((int)passes.size() < pass_count) {
		passes.resize(pass_count);
	}
	for (int i = 0; i < (int)passes.size(); i++) {
		auto &pass = passes[i];
		const RID mesh = i < pass_count ? storage->particles_get_draw_pass_mesh(base, i) : RID();
		if (!mesh.is_valid() || !GLES3::MeshStorage::get_singleton()->owns_mesh(mesh)) {
			if (pass.instance) {
				pending_freed_instances.push_back(pass.instance);
				pending_freed_multimeshes.push_back(pass.multimesh);
				pass = {};
			}
			continue;
		}
		const int32_t mesh_id = _sync_mesh(mesh);
		if (!mesh_id || (!count && !pass.instance)) {
			continue;
		}
		if (!pass.instance) {
			pass.instance = instance_ids.allocate();
			pass.multimesh = multimesh_ids.allocate();
		}

		Dictionary mm;
		mm["id"] = pass.multimesh;
		mm["mesh"] = mesh_id;
		mm["count"] = count;
		mm["capacity"] = count;
		mm["stride"] = 16;
		mm["hasColor"] = true;
		mm["colorOffset"] = 12;
		mm["data"] = rows;
		frame_updates.multimeshes.push_back(mm);

		if (pass.mesh != mesh_id || pass.material != material || pass.overlay != overlay || p_instance->sent_alpha != alpha || p_instance->sent_layers != p_instance->layer_mask) {
			Dictionary d;
			d["id"] = pass.instance;
			d["mesh"] = mesh_id;
			d["mm"] = pass.multimesh;
			d["override"] = material;
			d["overlay"] = overlay;
			d["layers"] = (int64_t)p_instance->layer_mask;
			d["alpha"] = alpha;
			d["xform"] = transform_to_array(transform);
			frame_updates.instances.push_back(d);
			pass.mesh = mesh_id;
			pass.material = material;
			pass.overlay = overlay;
		} else if (p_instance->sent_transform != transform) {
			frame_updates.moved_ids.push_back(pass.instance);
			frame_updates.moved_transforms.append_array(transform_to_array(transform));
		}
		pass.visible = count > 0;
	}
	p_instance->sent_alpha = alpha;
	p_instance->sent_transform = transform;
	p_instance->sent_layers = p_instance->layer_mask;
}

void RasterizerSceneBorealis::_sync_instance(GeometryInstanceBorealis *p_instance) {
	GLES3::MeshStorage *mesh_storage = GLES3::MeshStorage::get_singleton();
	GLES3::MaterialStorage *material_storage = GLES3::MaterialStorage::get_singleton();

	bool track = p_instance->data->dirty_dependencies;
	if (track) {
		p_instance->data->dependency_tracker.update_begin();
		RSG::utilities->base_update_dependency(p_instance->data->base, &p_instance->data->dependency_tracker);
	}

	Dictionary d;
	d["id"] = p_instance->id;
	RID mesh = p_instance->data->base;
	int32_t multimesh_id = 0;
	if (p_instance->is_multimesh) {
		multimesh_id = _sync_multimesh(p_instance->data->base);
		mesh = mesh_storage->multimesh_get_mesh(p_instance->data->base);
		if (track && mesh.is_valid()) {
			RSG::utilities->base_update_dependency(mesh, &p_instance->data->dependency_tracker);
		}
	}
	d["mesh"] = mesh.is_valid() ? _sync_mesh(mesh) : 0;
	d["mm"] = multimesh_id;

	Vector<RID> &surface_materials = p_instance->data->surface_materials;
	PackedInt32Array mats;
	mats.resize(surface_materials.size());
	for (int i = 0; i < surface_materials.size(); i++) {
		mats.write[i] = _sync_material(surface_materials[i]);
		if (track && surface_materials[i].is_valid()) {
			material_storage->material_update_dependency(surface_materials[i], &p_instance->data->dependency_tracker);
		}
	}
	d["mats"] = mats;
	d["override"] = _sync_material(p_instance->data->material_override);
	d["overlay"] = _sync_material(p_instance->data->material_overlay);
	if (track) {
		if (p_instance->data->material_override.is_valid()) {
			material_storage->material_update_dependency(p_instance->data->material_override, &p_instance->data->dependency_tracker);
		}
		if (p_instance->data->material_overlay.is_valid()) {
			material_storage->material_update_dependency(p_instance->data->material_overlay, &p_instance->data->dependency_tracker);
		}
	}

	int32_t skeleton_id = 0;
	if (p_instance->data->skeleton.is_valid() && mesh_storage->skeleton_is_valid(p_instance->data->skeleton)) {
		skeleton_id = _sync_skeleton(p_instance->data->skeleton);
		if (track) {
			mesh_storage->skeleton_update_dependency(p_instance->data->skeleton, &p_instance->data->dependency_tracker);
		}
	}
	d["skel"] = skeleton_id;

	Vector<float> blend_weights;
	if (p_instance->mesh_instance.is_valid()) {
		GLES3::MeshInstance *mi = mesh_storage->get_mesh_instance(p_instance->mesh_instance);
		if (mi && mi->blend_weights.size() > 0) {
			blend_weights.resize(mi->blend_weights.size());
			memcpy(blend_weights.ptrw(), mi->blend_weights.ptr(), sizeof(float) * mi->blend_weights.size());
			PackedFloat32Array bw;
			bw.resize(blend_weights.size());
			memcpy(bw.ptrw(), blend_weights.ptr(), sizeof(float) * blend_weights.size());
			d["bw"] = bw;
		}
	}
	p_instance->sent_blend_weights = blend_weights;

	float alpha = p_instance->get_alpha(camera_position);
	d["alpha"] = alpha;
	d["layers"] = (int64_t)p_instance->layer_mask;
	d["xform"] = transform_to_array(p_instance->transform);

	if (track) {
		p_instance->data->dependency_tracker.update_end();
		p_instance->data->dirty_dependencies = false;
	}

	p_instance->sent = true;
	p_instance->dirty = false;
	p_instance->sent_transform = p_instance->transform;
	p_instance->sent_alpha = alpha;
	p_instance->sent_layers = p_instance->layer_mask;
	frame_updates.instances.push_back(d);
}

void RasterizerSceneBorealis::_sync_instance_transform(GeometryInstanceBorealis *p_instance) {
	// Blend weights change without notification: compare them.
	if (p_instance->mesh_instance.is_valid()) {
		GLES3::MeshInstance *mi = GLES3::MeshStorage::get_singleton()->get_mesh_instance(p_instance->mesh_instance);
		if (mi) {
			bool same = (int)mi->blend_weights.size() == p_instance->sent_blend_weights.size();
			for (uint32_t i = 0; same && i < mi->blend_weights.size(); i++) {
				same = mi->blend_weights[i] == p_instance->sent_blend_weights[i];
			}
			if (!same) {
				p_instance->dirty = true;
				_sync_instance(p_instance);
				return;
			}
		}
	}
	if (p_instance->transform != p_instance->sent_transform) {
		p_instance->sent_transform = p_instance->transform;
		frame_updates.moved_ids.push_back(p_instance->id);
		PackedFloat32Array a = transform_to_array(p_instance->transform);
		frame_updates.moved_transforms.append_array(a);
	}
}

// Sends what changed of an instance since it was last sent.
void RasterizerSceneBorealis::_update_instance(GeometryInstanceBorealis *p_instance) {
	if (p_instance->dirty || !p_instance->sent) {
		_sync_instance(p_instance);
	} else if (p_instance->get_alpha(camera_position) != p_instance->sent_alpha || p_instance->layer_mask != p_instance->sent_layers) {
		_sync_instance(p_instance);
	} else {
		_sync_instance_transform(p_instance);
	}
}

/* Resource garbage collection */

void RasterizerSceneBorealis::_sync_gc() {
	GLES3::MeshStorage *mesh_storage = GLES3::MeshStorage::get_singleton();
	GLES3::MaterialStorage *material_storage = GLES3::MaterialStorage::get_singleton();
	GLES3::TextureStorage *texture_storage = GLES3::TextureStorage::get_singleton();
	{
		LocalVector<RID> dead;
		for (const KeyValue<RID, MeshSync> &E : synced_meshes) {
			if (!mesh_storage->owns_mesh(E.key)) {
				dead.push_back(E.key);
			}
		}
		for (const RID &rid : dead) {
			pending_freed_meshes.push_back(synced_meshes[rid].id);
			mesh_ids.release(synced_meshes[rid].id);
			synced_meshes.erase(rid);
		}
	}
	{
		LocalVector<RID> dead;
		for (const KeyValue<RID, MaterialSync> &E : synced_materials) {
			if (!material_storage->get_material(E.key)) {
				dead.push_back(E.key);
			}
		}
		for (const RID &rid : dead) {
			pending_freed_materials.push_back(synced_materials[rid].id);
			material_ids.release(synced_materials[rid].id);
			synced_materials.erase(rid);
		}
	}
	{
		LocalVector<RID> dead;
		for (const KeyValue<RID, MultiMeshSync> &E : synced_multimeshes) {
			if (!mesh_storage->owns_multimesh(E.key)) {
				dead.push_back(E.key);
			}
		}
		for (const RID &rid : dead) {
			pending_freed_multimeshes.push_back(synced_multimeshes[rid].id);
			synced_multimeshes.erase(rid);
		}
	}
	{
		LocalVector<RID> dead;
		for (const KeyValue<RID, SkeletonSync> &E : synced_skeletons) {
			if (!mesh_storage->owns_skeleton(E.key)) {
				dead.push_back(E.key);
			}
		}
		for (const RID &rid : dead) {
			pending_freed_skeletons.push_back(synced_skeletons[rid].id);
			skeleton_ids.release(synced_skeletons[rid].id);
			synced_skeletons.erase(rid);
		}
	}
	for (HashMap<RID, TextureSync> *map : { &synced_textures, &synced_textures_srgb }) {
		LocalVector<RID> dead;
		for (const KeyValue<RID, TextureSync> &E : *map) {
			if (!texture_storage->owns_texture(E.key)) {
				dead.push_back(E.key);
			}
		}
		for (const RID &rid : dead) {
			pending_freed_textures.push_back((*map)[rid].id);
			texture_ids.release((*map)[rid].id);
			map->erase(rid);
			material_force_version++;
		}
	}
}

/* Environment, lights */

Dictionary RasterizerSceneBorealis::_build_environment(RID p_env, const Color &p_clear_color, Array &r_skies) {
	Dictionary env;
	RSE::EnvironmentBG bg = environment_get_background(p_env);
	env["bg"] = (int)bg;
	Color color = p_clear_color;
	if (bg == RSE::ENV_BG_COLOR) {
		color = environment_get_bg_color(p_env);
	}
	env["color"] = color_to_array(color);
	env["bgEnergy"] = environment_get_bg_energy_multiplier(p_env) * environment_get_bg_intensity(p_env);

	RID sky_rid = environment_get_sky(p_env);
	int32_t sky_id = 0;
	Sky *sky = sky_owner.get_or_null(sky_rid);
	if (sky && sky->material.is_valid()) {
		sky_id = sky->id;
		GLES3::Material *material = GLES3::MaterialStorage::get_singleton()->get_material(sky->material);
		uint64_t version = (material ? material->version : 0) * 1000003ULL + sky->version + material_force_version * 7919ULL;
		if (sky->sent_version != version) {
			sky->sent_version = version;
			Dictionary sd;
			sd["id"] = sky->id;
			sd["version"] = (int64_t)version;
			sd["material"] = _material_to_dictionary(sky->material, 4);
			r_skies.push_back(sd);
		}
	}
	env["sky"] = sky_id;
	env["skyBasis"] = basis_to_array(environment_get_sky_orientation(p_env));

	Dictionary ambient;
	ambient["source"] = (int)environment_get_ambient_source(p_env);
	ambient["color"] = color_to_array(environment_get_ambient_light(p_env));
	ambient["energy"] = environment_get_ambient_light_energy(p_env);
	ambient["skyContribution"] = environment_get_ambient_sky_contribution(p_env);
	ambient["reflectionSource"] = (int)environment_get_reflection_source(p_env);
	env["ambient"] = ambient;

	Dictionary tone;
	tone["mapper"] = (int)environment_get_tone_mapper(p_env);
	tone["exposure"] = environment_get_exposure(p_env);
	tone["white"] = environment_get_white(p_env, false, 1.0f);
	env["tone"] = tone;

	Dictionary fog;
	fog["enabled"] = environment_get_fog_enabled(p_env);
	fog["mode"] = (int)environment_get_fog_mode(p_env);
	fog["color"] = color_to_array(environment_get_fog_light_color(p_env));
	fog["energy"] = environment_get_fog_light_energy(p_env);
	fog["density"] = environment_get_fog_density(p_env);
	fog["begin"] = environment_get_fog_depth_begin(p_env);
	fog["end"] = environment_get_fog_depth_end(p_env);
	env["fog"] = fog;
	return env;
}

// Downsample once per image revision. Reuse the same linear RGB emission
// samples for every view until the texture changes or the light is freed.
void RasterizerSceneBorealis::AreaSamples::update_texture(RID p_texture) {
	GLES3::TextureStorage *storage = GLES3::TextureStorage::get_singleton();
	const GLES3::Texture *source = p_texture.is_valid() ? storage->get_texture(p_texture) : nullptr;
	if (!source || source->is_render_target || source->type != GLES3::Texture::TYPE_2D || !source->tex_id) {
		if (texture.is_valid() || !ids[0]) {
			for (Color &color : colors) {
				color = Color(1, 1, 1);
			}
			texture = RID();
		}
		return;
	}
	if (texture == p_texture && version == source->version && gl_id == source->tex_id) {
		return;
	}
	texture = p_texture;
	version = source->version;
	gl_id = source->tex_id;
	Ref<Image> original = storage->texture_2d_get(p_texture);
	Ref<Image> image;
	if (original.is_valid() && !original->is_empty()) {
		image = original->duplicate();
		if (image->is_compressed() && image->decompress() != OK) {
			image.unref();
		}
	}
	if (image.is_valid()) {
		const bool hdr = image->get_format() >= Image::FORMAT_RF && image->get_format() <= Image::FORMAT_RGBE9995;
		image->convert(Image::FORMAT_RGBH);
		if (!hdr) {
			image->srgb_to_linear();
		}
		image->resize(SIDE, SIDE, Image::INTERPOLATE_TRILINEAR);
	}
	for (int i = 0; i < COUNT; i++) {
		colors[i] = image.is_valid() ? image->get_pixel(i % SIDE, i / SIDE) : Color(1, 1, 1);
	}
}

void RasterizerSceneBorealis::_build_lights(const PagedArray<RID> &p_lights, bool p_positional_shadows, const RenderShadowData *p_render_shadows, int p_render_shadow_count, Array &r_lights, Dictionary &r_shadow_casters) {
	GLES3::LightStorage *light_storage = GLES3::LightStorage::get_singleton();

	for (uint32_t i = 0; i < p_lights.size(); i++) {
		RID instance_rid = p_lights[i];
		GLES3::LightInstance *li = light_storage->get_light_instance(instance_rid);
		if (!li || li->light.is_null()) {
			continue;
		}
		RID base = li->light;
		RSE::LightType type = light_storage->light_get_type(base);
		Dictionary l;
		l["type"] = (int)type;
		l["xform"] = transform_to_array(li->transform);
		l["color"] = color_to_array(light_storage->light_get_color(base));
		float energy = light_storage->light_get_param(base, RSE::LIGHT_PARAM_ENERGY);
		if (use_physical_light_units) {
			energy *= light_storage->light_get_param(base, RSE::LIGHT_PARAM_INTENSITY);
		}
		if (light_storage->light_is_negative(base)) {
			energy = -energy;
		}
		l["energy"] = energy;
		l["range"] = light_storage->light_get_param(base, RSE::LIGHT_PARAM_RANGE);
		l["attenuation"] = light_storage->light_get_param(base, RSE::LIGHT_PARAM_ATTENUATION);
		l["spotAngle"] = light_storage->light_get_param(base, RSE::LIGHT_PARAM_SPOT_ANGLE);
		l["spotAttenuation"] = light_storage->light_get_param(base, RSE::LIGHT_PARAM_SPOT_ATTENUATION);
		l["size"] = light_storage->light_get_param(base, RSE::LIGHT_PARAM_SIZE);
		// The viewport can disable the shadows of the positional lights (empty positional shadow atlas).
		l["shadow"] = light_storage->light_has_shadow(base) && (type == RSE::LIGHT_DIRECTIONAL || p_positional_shadows);
		l["shadowOpacity"] = light_storage->light_get_param(base, RSE::LIGHT_PARAM_SHADOW_OPACITY);
		l["shadowBias"] = light_storage->light_get_param(base, RSE::LIGHT_PARAM_SHADOW_BIAS);
		l["shadowNormalBias"] = light_storage->light_get_param(base, RSE::LIGHT_PARAM_SHADOW_NORMAL_BIAS);
		l["shadowBlur"] = light_storage->light_get_param(base, RSE::LIGHT_PARAM_SHADOW_BLUR);
		l["shadowMaxDistance"] = light_storage->light_get_param(base, RSE::LIGHT_PARAM_SHADOW_MAX_DISTANCE);
		l["skyMode"] = type == RSE::LIGHT_DIRECTIONAL ? (int)light_storage->light_directional_get_sky_mode(base) : 0;
		if (type == RSE::LIGHT_AREA) {
			const GLES3::Light *area = light_storage->get_light(base);
			const Vector2 size = area->area_size;
			if (size.x <= 0 || size.y <= 0 || energy == 0) {
				continue;
			}
			AreaSamples &samples = area_samples[instance_rid];
			samples.update_texture(area->area_texture);
			const Color tint = area->color.srgb_to_linear();
			// Integrate the emitting rectangle with one cosine lobe at each
			// cell center. The backend bins these like other positional lights.
			l["type"] = (int)RSE::LIGHT_SPOT;
			l["spotAngle"] = 89.0;
			l["spotAttenuation"] = 1.0;
			l["shadow"] = false;
			l["energy"] = energy * (area->area_normalize_energy ? 1.0 : size.x * size.y) / AreaSamples::COUNT;
			for (int j = 0; j < AreaSamples::COUNT; j++) {
				if (!samples.ids[j]) {
					samples.ids[j] = light_ids.allocate();
				}
				const float u = (j % AreaSamples::SIDE + 0.5f) / AreaSamples::SIDE;
				const float v = (j / AreaSamples::SIDE + 0.5f) / AreaSamples::SIDE;
				Transform3D transform = li->transform;
				transform.origin = li->transform.xform(Vector3((u - 0.5f) * size.x, (0.5f - v) * size.y, 0));
				Dictionary sample = l.duplicate();
				sample["id"] = samples.ids[j];
				sample["xform"] = transform_to_array(transform);
				sample["color"] = color_to_array((tint * samples.colors[j]).linear_to_srgb());
				r_lights.push_back(sample);
			}
			continue;
		}

		int32_t &id = light_instance_ids[instance_rid];
		if (id == 0) {
			id = light_ids.allocate();
		}
		l["id"] = id;
		r_lights.push_back(l);
	}

	// Shadow casters of the lights that update their shadows this frame (the backend keeps the lists).
	HashMap<int32_t, HashSet<int32_t>> casters;
	for (int i = 0; i < p_render_shadow_count; i++) {
		const RenderShadowData &sd = p_render_shadows[i];
		HashMap<RID, int32_t>::Iterator it = light_instance_ids.find(sd.light);
		if (!it) {
			continue;
		}
		HashSet<int32_t> &set = casters[it->value];
		for (uint32_t j = 0; j < sd.instances.size(); j++) {
			GeometryInstanceBorealis *gi = static_cast<GeometryInstanceBorealis *>(sd.instances[j]);
			if (gi && gi->is_particles) {
				_sync_particles(gi);
				for (const auto &pass : gi->particle_passes) {
					if (pass.visible) {
						set.insert(pass.instance);
					}
				}
			} else if (gi) {
				// Casters outside of the view are not in the list of visible instances: make sure the backend knows them.
				_update_instance(gi);
				set.insert(gi->id);
			}
		}
	}
	for (const KeyValue<int32_t, HashSet<int32_t>> &E : casters) {
		PackedInt32Array ids;
		for (const int32_t &v : E.value) {
			ids.push_back(v);
		}
		r_shadow_casters[String::num_int64(E.key)] = ids;
	}
}

/* Rendering */

// Meter the scene-referred readback, before tone mapping or glow. A fixed grid
// bounds CPU cost and uses the same data as the composite, including row padding.
static float meter_luminance(const BorealisRenderOutput &p_image) {
	if (!p_image.pixels || p_image.format != 0 || p_image.width <= 0 || p_image.height <= 0) {
		return 1.0f;
	}
	const int64_t tight = int64_t(p_image.width) * 8;
	const int64_t stride = p_image.row_pitch ? p_image.row_pitch : tight;
	if (stride < tight) {
		return 1.0f;
	}
	const int nx = MIN(64, p_image.width);
	const int ny = MIN(64, p_image.height);
	double total = 0;
	int samples = 0;
	for (int y = 0; y < ny; y++) {
		const int64_t row = (2 * y + 1) * int64_t(p_image.height) / (2 * ny);
		const uint8_t *line = static_cast<const uint8_t *>(p_image.pixels) + row * stride;
		for (int x = 0; x < nx; x++) {
			const int64_t column = (2 * x + 1) * int64_t(p_image.width) / (2 * nx);
			uint16_t rgb[3];
			memcpy(rgb, line + column * 8, sizeof(rgb));
			const float luma = Math::half_to_float(rgb[0]) * 0.2126f + Math::half_to_float(rgb[1]) * 0.7152f + Math::half_to_float(rgb[2]) * 0.0722f;
			if (Math::is_finite(luma)) {
				total += std::log(MAX(0.0001f, luma));
				samples++;
			}
		}
	}
	return samples ? float(std::exp(total / samples)) : 1.0f;
}

void RasterizerSceneBorealis::environment_set_ssao_quality(RSE::EnvironmentSSAOQuality p_quality, bool p_half_size, float p_adaptive_target, int p_blur_passes, float p_fadeout_from, float p_fadeout_to) {
	ERR_FAIL_COND(p_quality < RSE::ENV_SSAO_QUALITY_VERY_LOW || p_quality > RSE::ENV_SSAO_QUALITY_ULTRA);
	const int samples[] = { 6, 10, 16, 24, 24 + int(16 * CLAMP(p_adaptive_target, 0.0f, 1.0f)) };
	ao_samples = samples[p_quality];
	ao_half = p_half_size;
	ao_blur = CLAMP(p_blur_passes, 0, 6);
	ao_fade = Vector2(p_fadeout_from, MAX(p_fadeout_to, p_fadeout_from + 0.001f));
}

void RasterizerSceneBorealis::environment_set_ssil_quality(RSE::EnvironmentSSILQuality p_quality, bool p_half_size, float p_adaptive_target, int p_blur_passes, float p_fadeout_from, float p_fadeout_to) {
	ERR_FAIL_COND(p_quality < RSE::ENV_SSIL_QUALITY_VERY_LOW || p_quality > RSE::ENV_SSIL_QUALITY_ULTRA);
	const int samples[] = { 6, 10, 16, 24, 24 + int(16 * CLAMP(p_adaptive_target, 0.0f, 1.0f)) };
	il_samples = samples[p_quality];
	il_half = p_half_size;
	il_blur = CLAMP(p_blur_passes, 0, 6);
	il_fade = Vector2(p_fadeout_from, MAX(p_fadeout_to, p_fadeout_from + 0.001f));
}

void RasterizerSceneBorealis::render_scene(const Ref<RenderSceneBuffers> &p_render_buffers, const CameraData *p_camera_data, const PagedArray<RenderGeometryInstance *> &p_instances, const PagedArray<RID> &p_lights, const LocalVector<RenderDecalData> &p_decals, RID p_environment, RID p_camera_attributes, bool p_positional_shadows, RID p_occluder_debug_tex, float p_screen_mesh_lod_threshold, const RenderShadowData *p_render_shadows, int p_render_shadow_count, float p_window_output_max_value, RenderingServerTypes::RenderInfo *r_render_info) {
	Ref<RenderSceneBuffersGLES3> rb = p_render_buffers;
	ERR_FAIL_COND(rb.is_null());
	ERR_FAIL_COND(rb->get_view_count() != p_camera_data->view_count);
	camera_position = p_camera_data->main_transform.origin;
	particle_camera = p_camera_data->main_transform.basis;

	GLES3::TextureStorage *texture_storage = GLES3::TextureStorage::get_singleton();
	GLES3::RenderTarget *rt = texture_storage->get_render_target(rb->render_target);
	ERR_FAIL_NULL(rt);

	if (!_initialize()) {
		return;
	}
	if (p_camera_data->view_count > 1) {
		WARN_PRINT_ONCE("The Borealis renderer does not support multiview rendering.");
		return;
	}

	RENDER_TIMESTAMP("Render 3D Scene (Borealis)");

	render_count++;
	if (render_count % 120 == 0) {
		_sync_gc();
	}

	// Output framebuffer: the image of the backend is drawn into the framebuffer picked by the render buffers.
	GLuint fbo = rb->get_render_fbo(-1);
	Size2i internal_size = rb->internal_size;

	frame_updates = FrameUpdates();

	// Resources that changed since the last render.
	{
		GLES3::MeshStorage *mesh_storage = GLES3::MeshStorage::get_singleton();
		GLES3::MaterialStorage *material_storage = GLES3::MaterialStorage::get_singleton();
		
		// ImageTexture::update changes the texture without changing its materials.
		// Poll the concrete RIDs already tracked by _sync_texture. Skip proxies
		// here because resolving a new target could invalidate the iteration.
		for (HashMap<RID, TextureSync> *map : { &synced_textures, &synced_textures_srgb }) {
			for (const KeyValue<RID, TextureSync> &entry : *map) {
				const GLES3::Texture *texture = texture_storage->get_texture(entry.key);
				if (texture && !texture->is_proxy) {
					_sync_texture(entry.key, map == &synced_textures_srgb);
				}
			}
		}
		for (KeyValue<RID, MeshSync> &E : synced_meshes) {
			GLES3::Mesh *m = mesh_storage->get_mesh(E.key);
			if (m && m->version != E.value.version) {
				_sync_mesh(E.key);
			}
		}
		for (KeyValue<RID, MaterialSync> &E : synced_materials) {
			GLES3::Material *m = material_storage->get_material(E.key);
			if (m && (m->version != E.value.version || E.value.forced_version != material_force_version)) {
				_sync_material(E.key);
			}
		}
		for (KeyValue<RID, MultiMeshSync> &E : synced_multimeshes) {
			GLES3::MultiMesh *m = mesh_storage->get_multimesh(E.key);
			if (m && m->version != E.value.version) {
				_sync_multimesh(E.key);
			}
		}
		for (KeyValue<RID, SkeletonSync> &E : synced_skeletons) {
			GLES3::Skeleton *s = mesh_storage->get_skeleton(E.key);
			if (s && s->version != E.value.version) {
				_sync_skeleton(E.key);
			}
		}
	}

	PackedInt32Array visible;
	for (uint32_t i = 0; i < p_instances.size(); i++) {
		GeometryInstanceBorealis *gi = static_cast<GeometryInstanceBorealis *>(p_instances[i]);
		if (!gi) {
			continue;
		}
		if (gi->is_particles) {
			_sync_particles(gi);
			for (const auto &pass : gi->particle_passes) {
				if (pass.visible) {
					visible.push_back(pass.instance);
				}
			}
		} else {
			_update_instance(gi);
			visible.push_back(gi->id);
		}
	}

	Dictionary frame;
	{
		Dictionary camera;
		camera["world"] = transform_to_array(p_camera_data->main_transform);
			camera["proj"] = projection_to_array(p_camera_data->main_projection);
		camera["ortho"] = p_camera_data->is_orthogonal;
		camera["near"] = p_camera_data->main_projection.get_z_near();
		camera["far"] = p_camera_data->main_projection.get_z_far();
		frame["camera"] = camera;
	}
	frame["size"] = ints_to_array({ internal_size.x, internal_size.y });
	if (rt->render_region != Rect2i()) {
		frame["region"] = ints_to_array({ rt->render_region.position.x, rt->render_region.position.y, rt->render_region.size.x, rt->render_region.size.y });
	} else {
		frame["region"] = Variant();
	}
	frame["transparent"] = rt->is_transparent;
	const RendererCameraAttributes::CameraAttributes *camera = p_camera_attributes.is_valid() ? RSG::camera_attributes->get_camera_attributes(p_camera_attributes) : nullptr;
	const bool focus = camera && debug_draw == RSE::VIEWPORT_DEBUG_DRAW_DISABLED && camera->amount > 0.0f && (camera->blur_near || camera->blur_far);
	const bool occlusion = (debug_draw == RSE::VIEWPORT_DEBUG_DRAW_DISABLED || debug_draw == RSE::VIEWPORT_DEBUG_DRAW_SSAO) && p_environment.is_valid() && environment_get_ssao_enabled(p_environment);
	const bool indirect = (debug_draw == RSE::VIEWPORT_DEBUG_DRAW_DISABLED || debug_draw == RSE::VIEWPORT_DEBUG_DRAW_SSIL) && p_environment.is_valid() && environment_get_ssil_enabled(p_environment);
	const bool reflections = debug_draw == RSE::VIEWPORT_DEBUG_DRAW_DISABLED && p_environment.is_valid() && environment_get_ssr_enabled(p_environment);
	frame["readDepth"] = focus || occlusion || indirect || reflections;
	frame["flipY"] = !rt->overridden.color.is_valid();
	frame["time"] = (float)time;
	frame["debug"] = (int)debug_draw;

	Color clear_color = texture_storage->render_target_get_clear_request_color(rb->render_target);
	frame["clear"] = color_to_array(clear_color);

	Array skies;
	if (p_environment.is_valid() && debug_draw != RSE::VIEWPORT_DEBUG_DRAW_OVERDRAW) {
		frame["env"] = _build_environment(p_environment, clear_color, skies);
	} else {
		frame["env"] = Variant();
	}
	frame["skies"] = skies;

	Array lights;
	Dictionary shadow_casters;
	if (debug_draw != RSE::VIEWPORT_DEBUG_DRAW_UNSHADED) {
		_build_lights(p_lights, p_positional_shadows, p_render_shadows, p_render_shadow_count, lights, shadow_casters);
	}
	frame["lights"] = lights;

	Array decals;
	for (const RenderDecalData &entry : p_decals) {
		const GLES3::Decal *decal = texture_storage->get_decal(entry.base);
		if (!decal || !decal->cull_mask) {
			continue;
		}
		Color tint = decal->modulate;
		float coverage = 1.0f;
		if (decal->distance_fade) {
			const float beyond = p_camera_data->main_transform.origin.distance_to(entry.transform.origin) - decal->distance_fade_begin;
			if (beyond > 0) {
				if (beyond >= decal->distance_fade_length) {
					continue;
				}
				coverage = 1.0f - beyond / decal->distance_fade_length;
			}
		}
		tint.a *= coverage;
		int32_t albedo = _sync_texture(decal->textures[RSE::DECAL_TEXTURE_ALBEDO], true);
		int32_t emission = _sync_texture(decal->textures[RSE::DECAL_TEXTURE_EMISSION], true);
		if (!albedo && !emission) {
			continue;
		}
		// Borealis projects along +X with UV = 0.5 - local.yz. Rotate Godot's
		// -Y projection and XZ footprint into that basis before space conversion.
		const Basis box = entry.transform.basis.scaled_local(decal->size);
		const Basis projection(box.get_column(0), -box.get_column(2), box.get_column(1));
		Dictionary d;
		d["xform"] = transform_to_array(Transform3D(projection, entry.transform.origin));
		d["order"] = (int64_t)entry.instance_id;
		d["albedo"] = albedo;
		d["emission"] = emission;
		d["normal"] = albedo ? _sync_texture(decal->textures[RSE::DECAL_TEXTURE_NORMAL], false) : 0;
		d["orm"] = albedo ? _sync_texture(decal->textures[RSE::DECAL_TEXTURE_ORM], false) : 0;
		d["color"] = color_to_array(tint);
		d["energy"] = decal->emission_energy * coverage;
		d["mix"] = decal->albedo_mix;
		d["mask"] = (int64_t)decal->cull_mask;
		d["above"] = decal->upper_fade;
		d["below"] = decal->lower_fade;
		d["normalFade"] = decal->normal_fade;
		decals.push_back(d);
	}
	frame["decals"] = decals;
	{
		frame["settings"] = _settings_dictionary();
	}
	frame["directionalShadowSize"] = GLES3::LightStorage::get_singleton()->directional_shadow_get_size();
	frame["shadowCasters"] = shadow_casters;
	frame["visible"] = visible;

	frame["meshes"] = frame_updates.meshes;
	frame["materials"] = frame_updates.materials;
	frame["multimeshes"] = frame_updates.multimeshes;
	frame["skeletons"] = frame_updates.skeletons;
	frame["textures"] = frame_updates.textures;
	frame["instances"] = frame_updates.instances;
	{
		Dictionary moved;
		moved["ids"] = frame_updates.moved_ids;
		moved["xforms"] = frame_updates.moved_transforms;
		frame["moved"] = moved;
	}
	{
		Dictionary freed;
		auto to_array = [](LocalVector<int32_t> &p_ids) {
			PackedInt32Array a;
			for (int32_t id : p_ids) {
				a.push_back(id);
			}
			p_ids.clear();
			return a;
		};
		for (int32_t id : pending_freed_instances) {
			instance_ids.release(id);
		}
		for (int32_t id : pending_freed_multimeshes) {
			multimesh_ids.release(id);
		}
		freed["instances"] = to_array(pending_freed_instances);
		freed["meshes"] = to_array(pending_freed_meshes);
		freed["materials"] = to_array(pending_freed_materials);
		freed["multimeshes"] = to_array(pending_freed_multimeshes);
		freed["skeletons"] = to_array(pending_freed_skeletons);
			freed["textures"] = to_array(pending_freed_textures);
		freed["skies"] = to_array(pending_freed_skies);
		for (int32_t id : pending_freed_lights) {
			light_ids.release(id);
		}
		freed["lights"] = to_array(pending_freed_lights);
		frame["freed"] = freed;
	}

	glBindFramebuffer(GL_FRAMEBUFFER, fbo);
	bool keep_target = false;
	if (p_environment.is_valid()) {
		RSE::EnvironmentBG bg = environment_get_background(p_environment);
		keep_target = bg == RSE::ENV_BG_CANVAS || bg == RSE::ENV_BG_KEEP;
		// ENV_BG_CANVAS and ENV_BG_KEEP keep what is in the render target: copy it to an intermediate buffer.
		GLuint fbo_rt = texture_storage->render_target_get_fbo(rb->render_target);
		if (fbo != fbo_rt && keep_target && internal_size == rb->target_size) {
			glBindFramebuffer(GL_READ_FRAMEBUFFER, fbo_rt);
			glBindFramebuffer(GL_DRAW_FRAMEBUFFER, fbo);
			glBlitFramebuffer(0, 0, internal_size.x, internal_size.y, 0, 0, internal_size.x, internal_size.y, GL_COLOR_BUFFER_BIT, GL_NEAREST);
			glBindFramebuffer(GL_FRAMEBUFFER, fbo);
		}
	}

	BorealisRenderOutput output;
	BorealisRenderStats stats;
	Variant frame_variant = frame;
	bool rendered = backend->render(&frame_variant, &output, &stats) && output.pixels != nullptr;
	if (!rendered) {
		ERR_PRINT_ONCE("RasterizerSceneBorealis: The Borealis renderer failed to render a frame (see the output above).");
	} else {
		// Tone mapping, exposure and adjustments of the environment (debug draw modes that replace the shading skip them).
		BorealisComposite::Params params;
		if (p_environment.is_valid() && debug_draw != RSE::VIEWPORT_DEBUG_DRAW_OVERDRAW) {
			params.tone_mapper = (int)environment_get_tone_mapper(p_environment);
			params.exposure = environment_get_exposure(p_environment);
			if (environment_get_glow_enabled(p_environment)) {
				params.glow_levels = environment_get_glow_levels(p_environment);
				params.glow_bicubic = glow_bicubic;
				const RID map = environment_get_glow_map(p_environment);
				const GLES3::Texture *mask = map.is_valid() ? texture_storage->get_texture(map) : nullptr;
				if (mask && mask->target == GL_TEXTURE_2D && !mask->is_render_target) {
					params.glow_map = mask->tex_id;
					params.glow_map_strength = environment_get_glow_map_strength(p_environment);
				}
				params.glow_strength = environment_get_glow_strength(p_environment);
				params.glow_intensity = environment_get_glow_intensity(p_environment);
				params.glow_mix = environment_get_glow_mix(p_environment);
				params.glow_blend_mode = (int)environment_get_glow_blend_mode(p_environment);
				params.glow_threshold = Vector4(environment_get_glow_hdr_bleed_threshold(p_environment), environment_get_glow_hdr_bleed_scale(p_environment), environment_get_glow_bloom(p_environment), environment_get_glow_hdr_luminance_cap(p_environment));
			}
			params.white = environment_get_white(p_environment, false, 1.0f);
			params.adjustments_enabled = environment_get_adjustments_enabled(p_environment);
			params.brightness = environment_get_adjustments_brightness(p_environment);
			params.contrast = environment_get_adjustments_contrast(p_environment);
			params.saturation = environment_get_adjustments_saturation(p_environment);
			if (params.adjustments_enabled) {
				const RID correction = environment_get_color_correction(p_environment);
				const GLES3::Texture *lut = correction.is_valid() ? texture_storage->get_texture(correction) : nullptr;
				params.lut_1d = environment_get_use_1d_color_correction(p_environment);
				if (lut && !lut->is_render_target && lut->target == (params.lut_1d ? GL_TEXTURE_2D : GL_TEXTURE_3D)) {
					params.color_lut = lut->tex_id;
				}
			}
		}
		if (camera && debug_draw != RSE::VIEWPORT_DEBUG_DRAW_OVERDRAW) {
			params.exposure *= camera->multiplier * camera->normalization;
			if (camera->automatic) {
				const float target = CLAMP(meter_luminance(output), camera->min_luminance, camera->max_luminance);
				if (rb->metered_attributes != p_camera_attributes || rb->exposure_revision != camera->revision) {
					rb->adapted_luminance = target;
					rb->metered_attributes = p_camera_attributes;
					rb->exposure_revision = camera->revision;
				} else {
					const double dt = MAX(0.0, RSG::rasterizer->get_frame_delta_time());
					const float weight = float(-std::expm1(-camera->speed * dt));
					rb->adapted_luminance = CLAMP(Math::lerp(rb->adapted_luminance, target, weight), camera->min_luminance, camera->max_luminance);
				}
				params.exposure *= camera->scale / rb->adapted_luminance;
			} else {
				rb->metered_attributes = RID();
			}
		} else {
			rb->metered_attributes = RID();
		}
		if ((occlusion || indirect || reflections) && (output.flags & BOREALIS_OUTPUT_FLAG_DEPTH)) {
			const Projection &projection = p_camera_data->main_projection;
			params.focus_camera = Vector4(projection.get_z_near(), projection.get_z_far(), p_camera_data->is_orthogonal ? 1.0f : 0.0f, 0.0f);
			params.ao_projection = Vector4(projection[0][0], projection[1][1], p_camera_data->is_orthogonal ? -projection[3][0] : projection[2][0], p_camera_data->is_orthogonal ? -projection[3][1] : projection[2][1]);
			if (reflections) {
				params.ssr_settings = Vector4(CLAMP(environment_get_ssr_max_steps(p_environment), 1, 512), environment_get_ssr_depth_tolerance(p_environment), environment_get_ssr_fade_in(p_environment), environment_get_ssr_fade_out(p_environment));
				params.ssr_half = ssr_half;
			}
			if (occlusion) {
				params.ao_settings = Vector4(environment_get_ssao_radius(p_environment), environment_get_ssao_intensity(p_environment), environment_get_ssao_power(p_environment), environment_get_ssao_horizon(p_environment));
				params.ao_filter = Vector4(environment_get_ssao_detail(p_environment), environment_get_ssao_sharpness(p_environment), ao_samples, ao_blur);
				params.ao_fade = ao_fade;
				params.ao_debug = debug_draw == RSE::VIEWPORT_DEBUG_DRAW_SSAO;
				params.ao_half = ao_half;
			}
			if (indirect) {
				params.il_settings = Vector4(environment_get_ssil_radius(p_environment), environment_get_ssil_intensity(p_environment), environment_get_ssil_normal_rejection(p_environment), 0);
				params.il_filter = Vector4(0, environment_get_ssil_sharpness(p_environment), il_samples, il_blur);
				params.il_fade = il_fade;
				params.il_debug = debug_draw == RSE::VIEWPORT_DEBUG_DRAW_SSIL;
				params.il_half = il_half;
			}
		}
		if (focus && (output.flags & BOREALIS_OUTPUT_FLAG_DEPTH)) {
			const Projection &projection = p_camera_data->main_projection;
			params.focus_planes = Vector4(camera->blur_near ? camera->near_distance : -1.0f, camera->near_transition, camera->blur_far ? camera->far_distance : -1.0f, camera->far_transition);
			params.focus_camera = Vector4(projection.get_z_near(), projection.get_z_far(), p_camera_data->is_orthogonal ? 1.0f : 0.0f, MIN(32.0f, 32.0f * camera->amount));
			params.focus_quality = (int)RSG::camera_attributes->blur_quality;
			params.focus_shape = (int)RSG::camera_attributes->bokeh_shape;
			params.focus_jitter = RSG::camera_attributes->blur_jitter;
		}
		params.flip_y = !rt->overridden.color.is_valid();
		params.output_srgb = params.flip_y && !rt->hdr;
		params.blend = keep_target;
		composite->draw(output, fbo, internal_size, rt->render_region, params);
	}

	if (r_render_info && rendered) {
		// The statistics of the last render of the viewport (RenderingServer.viewport_get_render_info).
		int (&visible_info)[RSE::VIEWPORT_RENDER_INFO_MAX] = r_render_info->info[RSE::VIEWPORT_RENDER_INFO_TYPE_VISIBLE];
		int (&shadow_info)[RSE::VIEWPORT_RENDER_INFO_MAX] = r_render_info->info[RSE::VIEWPORT_RENDER_INFO_TYPE_SHADOW];
		visible_info[RSE::VIEWPORT_RENDER_INFO_OBJECTS_IN_FRAME] += (int)visible.size();
		visible_info[RSE::VIEWPORT_RENDER_INFO_PRIMITIVES_IN_FRAME] += (int)stats.primitives;
		visible_info[RSE::VIEWPORT_RENDER_INFO_DRAW_CALLS_IN_FRAME] += (int)stats.calls;
		shadow_info[RSE::VIEWPORT_RENDER_INFO_OBJECTS_IN_FRAME] += (int)stats.shadow_objects;
		shadow_info[RSE::VIEWPORT_RENDER_INFO_PRIMITIVES_IN_FRAME] += (int)stats.shadow_primitives;
		shadow_info[RSE::VIEWPORT_RENDER_INFO_DRAW_CALLS_IN_FRAME] += (int)stats.shadow_calls;
	}

	// Give the GL state back to the engine.
	glBindVertexArray(0);
	glActiveTexture(GL_TEXTURE0);

	// Resolve MSAA and scaling.
	{
		Size2i target_size = rb->target_size;
		GLuint fbo_msaa_3d = rb->get_msaa3d_fbo();
		bool msaa_needs_resolve = rb->get_msaa_needs_resolve();
		GLuint fbo_int = rb->get_internal_fbo();
		GLuint fbo_rt = texture_storage->render_target_get_fbo(rb->render_target);

		if (fbo_msaa_3d != 0 && msaa_needs_resolve) {
			glBindFramebuffer(GL_READ_FRAMEBUFFER, fbo_msaa_3d);
			glBindFramebuffer(GL_DRAW_FRAMEBUFFER, fbo_int != 0 ? fbo_int : fbo_rt);
			glBlitFramebuffer(0, 0, internal_size.x, internal_size.y, 0, 0, internal_size.x, internal_size.y, GL_COLOR_BUFFER_BIT | GL_DEPTH_BUFFER_BIT, GL_NEAREST);
		}
		if (fbo_int != 0) {
			GLenum filter = rb->scaling_3d_mode == RSE::VIEWPORT_SCALING_3D_MODE_NEAREST ? GL_NEAREST : GL_LINEAR;
			glBindFramebuffer(GL_READ_FRAMEBUFFER, fbo_int);
			glBindFramebuffer(GL_DRAW_FRAMEBUFFER, fbo_rt);
			glBlitFramebuffer(0, 0, internal_size.x, internal_size.y, 0, 0, target_size.x, target_size.y, GL_COLOR_BUFFER_BIT, filter);
			glBlitFramebuffer(0, 0, internal_size.x, internal_size.y, 0, 0, target_size.x, target_size.y, GL_DEPTH_BUFFER_BIT, GL_NEAREST);
		}
		glBindFramebuffer(GL_FRAMEBUFFER, fbo_rt);
	}

	texture_storage->render_target_disable_clear_request(rb->render_target);
}

RasterizerSceneBorealis::RasterizerSceneBorealis() {
	singleton = this;
	use_physical_light_units = GLOBAL_GET("rendering/lights_and_shadows/use_physical_light_units");
	shadow_filter = GLOBAL_GET("rendering/borealis/shadow_filter");
	max_shadowed_directional_lights = GLOBAL_GET("rendering/borealis/max_shadowed_directional_lights");
	reflection_resolution = GLOBAL_GET("rendering/borealis/reflection_resolution");
	validation = GLOBAL_GET("rendering/borealis/validation");
}

RasterizerSceneBorealis::~RasterizerSceneBorealis() {
	finalize();
	singleton = nullptr;
}

#endif // GLES3_ENABLED
