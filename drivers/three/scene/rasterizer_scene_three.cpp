/**************************************************************************/
/*  rasterizer_scene_three.cpp                                            */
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

#include "rasterizer_scene_three.h"

#ifdef GLES3_ENABLED

#include "core/config/project_settings.h"
#include "drivers/gles3/storage/config.h"
#include "drivers/gles3/storage/light_storage.h"
#include "drivers/gles3/storage/material_storage.h"
#include "drivers/gles3/storage/mesh_storage.h"
#include "drivers/gles3/storage/render_scene_buffers_gles3.h"
#include "drivers/gles3/storage/texture_storage.h"
#include "drivers/three/runtime/three_runtime.h"
#include "servers/rendering/rendering_server.h"
#include "servers/rendering/rendering_server_globals.h"

RasterizerSceneThree *RasterizerSceneThree::singleton = nullptr;

static const char *BRIDGE = "iron/bridge";

/* Geometry instances */

RenderGeometryInstance *RasterizerSceneThree::geometry_instance_create(RID p_base) {
	RSE::InstanceType type = RSG::utilities->get_base_type(p_base);
	ERR_FAIL_COND_V(!((1 << type) & RSE::INSTANCE_GEOMETRY_MASK), nullptr);

	GeometryInstanceThree *ginstance = memnew(GeometryInstanceThree);
	ginstance->data = memnew(GeometryInstanceThree::Data);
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
				GeometryInstanceThree *gi = static_cast<GeometryInstanceThree *>(p_tracker->userdata);
				gi->dirty = true;
				gi->data->dirty_dependencies = true;
			} break;
			default: {
			} break;
		}
	};
	ginstance->data->dependency_tracker.deleted_callback = [](const RID &p_dependency, DependencyTracker *p_tracker) {
		GeometryInstanceThree *gi = static_cast<GeometryInstanceThree *>(p_tracker->userdata);
		gi->dirty = true;
		gi->data->dirty_dependencies = true;
	};

	return ginstance;
}

float RasterizerSceneThree::GeometryInstanceThree::get_alpha(const Vector3 &p_camera_position) const {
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

void RasterizerSceneThree::geometry_instance_free(RenderGeometryInstance *p_geometry_instance) {
	GeometryInstanceThree *ginstance = static_cast<GeometryInstanceThree *>(p_geometry_instance);
	ERR_FAIL_NULL(ginstance);
	if (ginstance->sent) {
		pending_freed_instances.push_back(ginstance->id);
	} else {
		instance_ids.release(ginstance->id);
	}
	memdelete(ginstance->data);
	memdelete(ginstance);
}

/* Sky */

RID RasterizerSceneThree::sky_allocate() {
	return sky_owner.allocate_rid();
}

void RasterizerSceneThree::sky_initialize(RID p_rid) {
	sky_owner.initialize_rid(p_rid);
	Sky *sky = sky_owner.get_or_null(p_rid);
	sky->id = sky_ids.allocate();
}

void RasterizerSceneThree::sky_set_radiance_size(RID p_sky, int p_radiance_size) {
	Sky *sky = sky_owner.get_or_null(p_sky);
	ERR_FAIL_NULL(sky);
	ERR_FAIL_COND_MSG(p_radiance_size < 32 || p_radiance_size > 2048, "Sky radiance size must be between 32 and 2048");
	sky->radiance_size = p_radiance_size;
}

void RasterizerSceneThree::sky_set_mode(RID p_sky, RSE::SkyMode p_mode) {
	Sky *sky = sky_owner.get_or_null(p_sky);
	ERR_FAIL_NULL(sky);
	sky->mode = p_mode;
}

void RasterizerSceneThree::sky_set_material(RID p_sky, RID p_material) {
	Sky *sky = sky_owner.get_or_null(p_sky);
	ERR_FAIL_NULL(sky);
	if (sky->material != p_material) {
		sky->material = p_material;
		sky->version++;
	}
}

bool RasterizerSceneThree::free(RID p_rid) {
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
		GLES3::LightStorage::get_singleton()->light_instance_free(p_rid);
	} else if (RSG::camera_attributes->owns_camera_attributes(p_rid)) {
		RSG::camera_attributes->camera_attributes_free(p_rid);
	} else if (is_compositor(p_rid)) {
		compositor_free(p_rid);
	} else {
		return false;
	}
	return true;
}

void RasterizerSceneThree::set_time(double p_time, double p_step) {
	time = p_time;
	time_step = p_step;
}

Ref<RenderSceneBuffers> RasterizerSceneThree::render_buffers_create() {
	Ref<RenderSceneBuffersGLES3> rb;
	rb.instantiate();
	return rb;
}

/* Initialization */

bool RasterizerSceneThree::_initialize() {
	if (initialized) {
		return true;
	}
	if (init_failed) {
		return false;
	}
	ThreeRuntime *runtime = ThreeRuntime::get_singleton();
	ERR_FAIL_NULL_V(runtime, false);
	if (!runtime->is_initialized()) {
		// The embedded modules (including iron/bridge) are registered by the runtime itself.
		Error err = runtime->initialize();
		if (err != OK) {
			ERR_PRINT("RasterizerSceneThree: Could not initialize the three.js runtime, 3D rendering is disabled.");
			init_failed = true;
			return false;
		}
	}
	initialized = true;
	return true;
}

void RasterizerSceneThree::finalize() {
	if (initialized) {
		ThreeRuntime *runtime = ThreeRuntime::get_singleton();
		if (runtime && runtime->is_initialized()) {
			runtime->call(BRIDGE, "dispose");
			for (const KeyValue<RID, TextureSync> &E : synced_textures) {
				runtime->release_external_texture(E.value.handle);
			}
		}
		synced_textures.clear();
		initialized = false;
	}
}

/* Textures */

// Returns a description of a texture for a material ({ h: handle, w, ht }) and makes sure the GL texture has the
// requested sampling state (the engine caches that state per texture, so it goes through the texture itself).
Variant RasterizerSceneThree::_texture_description(RID p_texture, int p_filter, int p_repeat) {
	GLES3::TextureStorage *texture_storage = GLES3::TextureStorage::get_singleton();
	GLES3::Texture *texture = texture_storage->get_texture(p_texture);
	if (!texture || texture->is_proxy || texture->type != GLES3::Texture::TYPE_2D || texture->target != GL_TEXTURE_2D || texture->tex_id == 0) {
		if (texture && texture->is_proxy && texture->proxy_to.is_valid()) {
			return _texture_description(texture->proxy_to, p_filter, p_repeat);
		}
		return Variant();
	}

	ThreeRuntime *runtime = ThreeRuntime::get_singleton();
	TextureSync &sync = synced_textures[p_texture];
	if (sync.handle == 0 || sync.gl_id != texture->tex_id) {
		if (sync.handle != 0) {
			runtime->release_external_texture(sync.handle);
			material_force_version++;
		}
		sync.gl_id = texture->tex_id;
		sync.handle = runtime->wrap_external_texture(texture->tex_id);
	}

	RSE::CanvasItemTextureFilter filter = RSE::CANVAS_ITEM_TEXTURE_FILTER_LINEAR_WITH_MIPMAPS_ANISOTROPIC;
	switch (p_filter) {
		case ShaderLanguage::FILTER_NEAREST:
			filter = RSE::CANVAS_ITEM_TEXTURE_FILTER_NEAREST;
			break;
		case ShaderLanguage::FILTER_LINEAR:
			filter = RSE::CANVAS_ITEM_TEXTURE_FILTER_LINEAR;
			break;
		case ShaderLanguage::FILTER_NEAREST_MIPMAP:
			filter = RSE::CANVAS_ITEM_TEXTURE_FILTER_NEAREST_WITH_MIPMAPS;
			break;
		case ShaderLanguage::FILTER_LINEAR_MIPMAP:
			filter = RSE::CANVAS_ITEM_TEXTURE_FILTER_LINEAR_WITH_MIPMAPS;
			break;
		case ShaderLanguage::FILTER_NEAREST_MIPMAP_ANISOTROPIC:
			filter = RSE::CANVAS_ITEM_TEXTURE_FILTER_NEAREST_WITH_MIPMAPS_ANISOTROPIC;
			break;
		default:
			break;
	}
	RSE::CanvasItemTextureRepeat repeat = p_repeat == ShaderLanguage::REPEAT_DISABLE ? RSE::CANVAS_ITEM_TEXTURE_REPEAT_DISABLED : RSE::CANVAS_ITEM_TEXTURE_REPEAT_ENABLED;
	glBindTexture(GL_TEXTURE_2D, texture->tex_id);
	texture->gl_set_filter(filter);
	texture->gl_set_repeat(repeat);
	glBindTexture(GL_TEXTURE_2D, 0);

	Dictionary d;
	d["h"] = (int64_t)sync.handle;
	d["w"] = texture->width;
	d["ht"] = texture->height;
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

Dictionary RasterizerSceneThree::_material_to_dictionary(RID p_material, int p_depth) {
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
				Variant t = _texture_description(value, u.filter, u.repeat);
				if (t.get_type() != Variant::NIL) {
					Dictionary td = t;
					td["srgb"] = u.hint == ShaderLanguage::ShaderNode::Uniform::HINT_SOURCE_COLOR;
					textures[String(E.key)] = td;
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
				params[String(E.key)] = value;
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

int32_t RasterizerSceneThree::_sync_material(RID p_material, int p_depth) {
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

int32_t RasterizerSceneThree::_sync_mesh(RID p_mesh) {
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
		s["pos"] = arrays[RSE::ARRAY_VERTEX];
		if (arrays[RSE::ARRAY_NORMAL].get_type() != Variant::NIL) {
			s["nrm"] = arrays[RSE::ARRAY_NORMAL];
		}
		if (arrays[RSE::ARRAY_TANGENT].get_type() != Variant::NIL) {
			s["tan"] = arrays[RSE::ARRAY_TANGENT];
		}
		if (arrays[RSE::ARRAY_COLOR].get_type() != Variant::NIL) {
			s["col"] = arrays[RSE::ARRAY_COLOR];
		}
		if (arrays[RSE::ARRAY_TEX_UV].get_type() != Variant::NIL) {
			s["uv"] = arrays[RSE::ARRAY_TEX_UV];
		}
		if (arrays[RSE::ARRAY_TEX_UV2].get_type() != Variant::NIL) {
			s["uv2"] = arrays[RSE::ARRAY_TEX_UV2];
		}
		if (arrays[RSE::ARRAY_BONES].get_type() != Variant::NIL && arrays[RSE::ARRAY_WEIGHTS].get_type() != Variant::NIL) {
			s["bones"] = arrays[RSE::ARRAY_BONES];
			s["weights"] = arrays[RSE::ARRAY_WEIGHTS];
		}
		if (arrays[RSE::ARRAY_INDEX].get_type() != Variant::NIL) {
			s["idx"] = arrays[RSE::ARRAY_INDEX];
		}
		s["aabb"] = sd.aabb;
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
				m["pos"] = shape[RSE::ARRAY_VERTEX];
				if (shape[RSE::ARRAY_NORMAL].get_type() != Variant::NIL) {
					m["nrm"] = shape[RSE::ARRAY_NORMAL];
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

int32_t RasterizerSceneThree::_sync_multimesh(RID p_multimesh) {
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

int32_t RasterizerSceneThree::_sync_skeleton(RID p_skeleton) {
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

void RasterizerSceneThree::_sync_instance(GeometryInstanceThree *p_instance) {
	GLES3::MeshStorage *mesh_storage = GLES3::MeshStorage::get_singleton();
	GLES3::MaterialStorage *material_storage = GLES3::MaterialStorage::get_singleton();

	if (p_instance->is_particles) {
		// GPU particles are not supported.
		p_instance->dirty = false;
		return;
	}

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
	d["xform"] = p_instance->transform;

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

void RasterizerSceneThree::_sync_instance_transform(GeometryInstanceThree *p_instance) {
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
void RasterizerSceneThree::_update_instance(GeometryInstanceThree *p_instance) {
	if (p_instance->dirty || !p_instance->sent) {
		_sync_instance(p_instance);
	} else if (p_instance->get_alpha(camera_position) != p_instance->sent_alpha || p_instance->layer_mask != p_instance->sent_layers) {
		_sync_instance(p_instance);
	} else {
		_sync_instance_transform(p_instance);
	}
}

/* Resource garbage collection */

void RasterizerSceneThree::_sync_gc() {
	GLES3::MeshStorage *mesh_storage = GLES3::MeshStorage::get_singleton();
	GLES3::MaterialStorage *material_storage = GLES3::MaterialStorage::get_singleton();
	GLES3::TextureStorage *texture_storage = GLES3::TextureStorage::get_singleton();
	ThreeRuntime *runtime = ThreeRuntime::get_singleton();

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
			multimesh_ids.release(synced_multimeshes[rid].id);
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
	{
		LocalVector<RID> dead;
		for (const KeyValue<RID, TextureSync> &E : synced_textures) {
			if (!texture_storage->owns_texture(E.key)) {
				dead.push_back(E.key);
			}
		}
		for (const RID &rid : dead) {
			runtime->release_external_texture(synced_textures[rid].handle);
			synced_textures.erase(rid);
			material_force_version++;
		}
	}
}

/* Environment, lights */

Dictionary RasterizerSceneThree::_build_environment(RID p_env, const Color &p_clear_color, Array &r_skies) {
	Dictionary env;
	RSE::EnvironmentBG bg = environment_get_background(p_env);
	env["bg"] = (int)bg;
	Color color = p_clear_color;
	if (bg == RSE::ENV_BG_COLOR) {
		color = environment_get_bg_color(p_env);
	}
	env["color"] = color;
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
	env["skyBasis"] = environment_get_sky_orientation(p_env);

	Dictionary ambient;
	ambient["source"] = (int)environment_get_ambient_source(p_env);
	ambient["color"] = environment_get_ambient_light(p_env);
	ambient["energy"] = environment_get_ambient_light_energy(p_env);
	ambient["skyContribution"] = environment_get_ambient_sky_contribution(p_env);
	env["ambient"] = ambient;

	Dictionary tone;
	tone["mapper"] = (int)environment_get_tone_mapper(p_env);
	tone["exposure"] = environment_get_exposure(p_env);
	tone["white"] = environment_get_white(p_env, false, 1.0f);
	env["tone"] = tone;

	Dictionary fog;
	fog["enabled"] = environment_get_fog_enabled(p_env);
	fog["mode"] = (int)environment_get_fog_mode(p_env);
	fog["color"] = environment_get_fog_light_color(p_env);
	fog["energy"] = environment_get_fog_light_energy(p_env);
	fog["density"] = environment_get_fog_density(p_env);
	fog["begin"] = environment_get_fog_depth_begin(p_env);
	fog["end"] = environment_get_fog_depth_end(p_env);
	env["fog"] = fog;
	return env;
}

void RasterizerSceneThree::_build_lights(const PagedArray<RID> &p_lights, bool p_positional_shadows, const RenderShadowData *p_render_shadows, int p_render_shadow_count, Array &r_lights, Dictionary &r_shadow_casters) {
	GLES3::LightStorage *light_storage = GLES3::LightStorage::get_singleton();

	for (uint32_t i = 0; i < p_lights.size(); i++) {
		RID instance_rid = p_lights[i];
		GLES3::LightInstance *li = light_storage->get_light_instance(instance_rid);
		if (!li || li->light.is_null()) {
			continue;
		}
		RID base = li->light;
		RSE::LightType type = light_storage->light_get_type(base);
		if (type == RSE::LIGHT_AREA) {
			continue;
		}

		int32_t &id = light_instance_ids[instance_rid];
		if (id == 0) {
			id = light_ids.allocate();
		}

		Dictionary l;
		l["id"] = id;
		l["type"] = (int)type;
		l["xform"] = li->transform;
		l["color"] = light_storage->light_get_color(base);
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
		r_lights.push_back(l);
	}

	// Shadow casters of the lights that update their shadows this frame (the JS side keeps the lists).
	HashMap<int32_t, HashSet<int32_t>> casters;
	for (int i = 0; i < p_render_shadow_count; i++) {
		const RenderShadowData &sd = p_render_shadows[i];
		HashMap<RID, int32_t>::Iterator it = light_instance_ids.find(sd.light);
		if (!it) {
			continue;
		}
		HashSet<int32_t> &set = casters[it->value];
		for (uint32_t j = 0; j < sd.instances.size(); j++) {
			GeometryInstanceThree *gi = static_cast<GeometryInstanceThree *>(sd.instances[j]);
			if (gi && !gi->is_particles) {
				// Casters outside of the view are not in the list of visible instances: make sure JS knows them.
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

void RasterizerSceneThree::render_scene(const Ref<RenderSceneBuffers> &p_render_buffers, const CameraData *p_camera_data, const PagedArray<RenderGeometryInstance *> &p_instances, const PagedArray<RID> &p_lights, RID p_environment, RID p_camera_attributes, RID p_compositor, bool p_positional_shadows, RID p_occluder_debug_tex, float p_screen_mesh_lod_threshold, const RenderShadowData *p_render_shadows, int p_render_shadow_count, float p_window_output_max_value, RenderingServerTypes::RenderInfo *r_render_info) {
	Ref<RenderSceneBuffersGLES3> rb = p_render_buffers;
	ERR_FAIL_COND(rb.is_null());
	ERR_FAIL_COND(rb->get_view_count() != p_camera_data->view_count);
	camera_position = p_camera_data->main_transform.origin;

	GLES3::TextureStorage *texture_storage = GLES3::TextureStorage::get_singleton();
	GLES3::RenderTarget *rt = texture_storage->get_render_target(rb->render_target);
	ERR_FAIL_NULL(rt);

	if (!_initialize()) {
		return;
	}
	ThreeRuntime *runtime = ThreeRuntime::get_singleton();

	if (p_camera_data->view_count > 1) {
		WARN_PRINT_ONCE("The three.js renderer does not support multiview rendering.");
		return;
	}

	RENDER_TIMESTAMP("Render 3D Scene (three.js)");

	render_count++;
	if (render_count % 120 == 0) {
		_sync_gc();
	}

	// Output framebuffer: three.js always renders into the default framebuffer we set.
	GLuint fbo = rb->get_render_fbo(-1);
	Size2i internal_size = rb->internal_size;

	frame_updates = FrameUpdates();

	// Resources that changed since the last render.
	{
		GLES3::MeshStorage *mesh_storage = GLES3::MeshStorage::get_singleton();
		GLES3::MaterialStorage *material_storage = GLES3::MaterialStorage::get_singleton();
		// Textures that were recreated (the GL name changed): the materials using them are sent again.
		for (const KeyValue<RID, TextureSync> &E : synced_textures) {
			GLES3::Texture *t = texture_storage->get_texture(E.key);
			if (t && t->tex_id != E.value.gl_id) {
				material_force_version++;
				break;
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
	visible.resize(p_instances.size());
	int visible_count = 0;
	for (uint32_t i = 0; i < p_instances.size(); i++) {
		GeometryInstanceThree *gi = static_cast<GeometryInstanceThree *>(p_instances[i]);
		if (!gi || gi->is_particles) {
			continue;
		}
		_update_instance(gi);
		visible.write[visible_count++] = gi->id;
	}
	visible.resize(visible_count);

	Dictionary frame;
	{
		Dictionary camera;
		camera["world"] = p_camera_data->main_transform;
		camera["proj"] = p_camera_data->main_projection;
		camera["ortho"] = p_camera_data->is_orthogonal;
		camera["near"] = p_camera_data->main_projection.get_z_near();
		camera["far"] = p_camera_data->main_projection.get_z_far();
		frame["camera"] = camera;
	}
	frame["size"] = Vector2i(internal_size);
	if (rt->render_region != Rect2i()) {
		frame["region"] = rt->render_region;
	} else {
		frame["region"] = Variant();
	}
	frame["transparent"] = rt->is_transparent;
	frame["flipY"] = !rt->overridden.color.is_valid();
	frame["time"] = time;
	frame["debug"] = (int)debug_draw;

	Color clear_color = texture_storage->render_target_get_clear_request_color(rb->render_target);
	frame["clear"] = clear_color;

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
	{
		Dictionary settings;
		settings["shadowFilter"] = shadow_filter;
		settings["maxDirectionalShadows"] = max_shadowed_directional_lights;
		settings["pmremSize"] = pmrem_resolution;
		frame["settings"] = settings;
	}
	frame["directionalShadowSize"] = GLES3::LightStorage::get_singleton()->directional_shadow_get_size();
	frame["shadowCasters"] = shadow_casters;
	frame["visible"] = visible;

	frame["meshes"] = frame_updates.meshes;
	frame["materials"] = frame_updates.materials;
	frame["multimeshes"] = frame_updates.multimeshes;
	frame["skeletons"] = frame_updates.skeletons;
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
		freed["instances"] = to_array(pending_freed_instances);
		freed["meshes"] = to_array(pending_freed_meshes);
		freed["materials"] = to_array(pending_freed_materials);
		freed["multimeshes"] = to_array(pending_freed_multimeshes);
		freed["skeletons"] = to_array(pending_freed_skeletons);
		freed["skies"] = to_array(pending_freed_skies);
		freed["lights"] = to_array(pending_freed_lights);
		frame["freed"] = freed;
	}

	// Render into the framebuffer picked by the render buffers (internal/MSAA buffers included).
	runtime->set_default_framebuffer(fbo);
	runtime->set_canvas_size(internal_size.x, internal_size.y);
	runtime->reset_gl_state();

	glBindFramebuffer(GL_FRAMEBUFFER, fbo);
	{
		// ENV_BG_CANVAS and ENV_BG_KEEP keep what is in the render target: copy it to an intermediate buffer.
		GLuint fbo_rt = texture_storage->render_target_get_fbo(rb->render_target);
		if (fbo != fbo_rt && p_environment.is_valid()) {
			RSE::EnvironmentBG bg = environment_get_background(p_environment);
			if ((bg == RSE::ENV_BG_CANVAS || bg == RSE::ENV_BG_KEEP) && internal_size == rb->target_size) {
				glBindFramebuffer(GL_READ_FRAMEBUFFER, fbo_rt);
				glBindFramebuffer(GL_DRAW_FRAMEBUFFER, fbo);
				glBlitFramebuffer(0, 0, internal_size.x, internal_size.y, 0, 0, internal_size.x, internal_size.y, GL_COLOR_BUFFER_BIT, GL_NEAREST);
				glBindFramebuffer(GL_FRAMEBUFFER, fbo);
			}
		}
	}

	Variant stats = runtime->call(BRIDGE, "render", Array({ frame }));
	runtime->run_pending_jobs();

	if (r_render_info) {
		// The statistics of the last render of the viewport (RenderingServer.viewport_get_render_info).
		Dictionary d = stats.get_type() == Variant::DICTIONARY ? Dictionary(stats) : Dictionary();
		int (&visible_info)[RSE::VIEWPORT_RENDER_INFO_MAX] = r_render_info->info[RSE::VIEWPORT_RENDER_INFO_TYPE_VISIBLE];
		int (&shadow_info)[RSE::VIEWPORT_RENDER_INFO_MAX] = r_render_info->info[RSE::VIEWPORT_RENDER_INFO_TYPE_SHADOW];
		visible_info[RSE::VIEWPORT_RENDER_INFO_OBJECTS_IN_FRAME] += visible_count;
		visible_info[RSE::VIEWPORT_RENDER_INFO_PRIMITIVES_IN_FRAME] += (int)d.get("primitives", 0);
		visible_info[RSE::VIEWPORT_RENDER_INFO_DRAW_CALLS_IN_FRAME] += (int)d.get("calls", 0);
		shadow_info[RSE::VIEWPORT_RENDER_INFO_OBJECTS_IN_FRAME] += (int)d.get("shadowObjects", 0);
		shadow_info[RSE::VIEWPORT_RENDER_INFO_PRIMITIVES_IN_FRAME] += (int)d.get("shadowPrimitives", 0);
		shadow_info[RSE::VIEWPORT_RENDER_INFO_DRAW_CALLS_IN_FRAME] += (int)d.get("shadowCalls", 0);
	}

	// Give the GL state back to the engine.
	runtime->reset_gl_state();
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

RasterizerSceneThree::RasterizerSceneThree() {
	singleton = this;
	use_physical_light_units = GLOBAL_GET("rendering/lights_and_shadows/use_physical_light_units");
	shadow_filter = GLOBAL_GET("rendering/three/shadow_filter");
	max_shadowed_directional_lights = GLOBAL_GET("rendering/three/max_shadowed_directional_lights");
	pmrem_resolution = GLOBAL_GET("rendering/three/pmrem_resolution");
}

RasterizerSceneThree::~RasterizerSceneThree() {
	finalize();
	singleton = nullptr;
}

#endif // GLES3_ENABLED
