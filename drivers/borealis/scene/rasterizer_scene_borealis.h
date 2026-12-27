/**************************************************************************/
/*  rasterizer_scene_borealis.h                                              */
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

#pragma once

#ifdef GLES3_ENABLED

// The Borealis 3D scene renderer. A thin, generic data pump: it keeps the engine side bookkeeping (geometry instances,
// sky and environment RIDs, change detection) and hands plain data (Dictionaries, typed arrays, integer ids) to the
// managed Borealis renderer through the BorealisBackendFunctions registered by modules/mono, which owns all scene
// logic: materials, lights, shadows, sky and the render loop. The image it returns (RGBA16F, linear) is tone mapped and
// drawn into the render target by BorealisComposite. See drivers/borealis/README.md for the protocol.

#include "core/io/image.h"
#include "drivers/borealis/borealis_backend.h"
#include "core/templates/hash_map.h"
#include "core/templates/local_vector.h"
#include "core/templates/rid_owner.h"
#include "core/variant/dictionary.h"
#include "core/variant/typed_array.h"
#include "servers/rendering/renderer_scene_render.h"

class BorealisComposite;
class RenderSceneBuffersGLES3;

class RasterizerSceneBorealis : public RendererSceneRender {
	static RasterizerSceneBorealis *singleton;

public:
	class GeometryInstanceBorealis : public RenderGeometryInstanceBase {
	public:
		int32_t id = 0;
		// The structure (base, materials, skeleton...) has to be sent again.
		bool dirty = true;
		// Last state sent to the backend.
		bool sent = false;
		Transform3D sent_transform;
		float sent_alpha = 1.0;
		uint32_t sent_layers = 0;
		Vector<float> sent_blend_weights;
		uint64_t sent_skeleton_version = 0;

		bool is_multimesh = false;
		bool is_particles = false;
		struct ParticlePass {
			int32_t instance = 0;
			int32_t multimesh = 0;
			int32_t mesh = 0;
			int32_t material = 0;
			int32_t overlay = 0;
			bool visible = false;
		};
		LocalVector<ParticlePass> particle_passes;
		uint64_t particle_view = 0;

		virtual void _mark_dirty() override { dirty = true; }

		// Opacity of the instance: GeometryInstance3D.transparency, the visibility range fade of the parent and the
		// fade range of the instance itself (VISIBILITY_RANGE_FADE_SELF), which depends on the camera distance.
		float get_alpha(const Vector3 &p_camera_position) const;
	};

private:
	/* Ids handed to the backend. */

	struct IdPool {
		LocalVector<int32_t> free_ids;
		int32_t next = 1;
		int32_t allocate() {
			if (!free_ids.is_empty()) {
				int32_t id = free_ids[free_ids.size() - 1];
				free_ids.resize(free_ids.size() - 1);
				return id;
			}
			return next++;
		}
		void release(int32_t p_id) { free_ids.push_back(p_id); }
	};

	IdPool instance_ids;
	IdPool mesh_ids;
	IdPool material_ids;
	IdPool multimesh_ids;
	IdPool skeleton_ids;
	IdPool texture_ids;
	IdPool light_ids;
	IdPool sky_ids;

	// What was sent to the backend for each engine resource (resources are sent again when their version changes).
	struct MeshSync {
		int32_t id = 0;
		uint64_t version = 0;
	};
	struct MaterialSync {
		int32_t id = 0;
		uint64_t version = 0;
		uint64_t forced_version = 0;
	};
	struct MultiMeshSync {
		int32_t id = 0;
		uint64_t version = 0;
		int32_t mesh_id = 0;
	};
	struct SkeletonSync {
		int32_t id = 0;
		uint64_t version = 0;
	};
	struct TextureSync {
		int32_t id = 0;
		// Texture version (GLES3::Texture::version) last sent, and the GL name it had.
		uint64_t sent_version = 0;
		uint32_t gl_id = 0;
		// Sent at least once, and not failed since.
		bool valid = false;
		// The entry of the source_color uses (synced_textures_srgb): the bytes are sRGB encoded.
		bool srgb = false;
	};

	HashMap<RID, MeshSync> synced_meshes;
	HashMap<RID, MaterialSync> synced_materials;
	HashMap<RID, MultiMeshSync> synced_multimeshes;
	HashMap<RID, SkeletonSync> synced_skeletons;
	// A texture sampled by both a source_color and a linear uniform is sent twice (one entry per encoding), so that
	// neither use sees the other's colour space.
	HashMap<RID, TextureSync> synced_textures;
	HashMap<RID, TextureSync> synced_textures_srgb;
	HashMap<RID, int32_t> light_instance_ids;
	struct AreaSamples {
		static constexpr int SIDE = 3;
		static constexpr int COUNT = SIDE * SIDE;
		int32_t ids[COUNT] = {};
		Color colors[COUNT];
		RID texture;
		uint64_t version = 0;
		uint32_t gl_id = 0;
		void update_texture(RID p_texture);
	};
	HashMap<RID, AreaSamples> area_samples;

	// Resources and instance changes collected during the current render_scene() call. Everything is handed to the
	// backend through one call.
	struct FrameUpdates {
		Array meshes;
		Array materials;
		Array multimeshes;
		Array skeletons;
		Array textures;
		Array instances;
		PackedInt32Array moved_ids;
		PackedFloat32Array moved_transforms;
	} frame_updates;

	// Ids of freed resources, sent with the next render.
	LocalVector<int32_t> pending_freed_instances;
	LocalVector<int32_t> pending_freed_meshes;
	LocalVector<int32_t> pending_freed_materials;
	LocalVector<int32_t> pending_freed_multimeshes;
	LocalVector<int32_t> pending_freed_skeletons;
	LocalVector<int32_t> pending_freed_textures;
	LocalVector<int32_t> pending_freed_skies;
	LocalVector<int32_t> pending_freed_lights;

	// Bumped to send all materials again.
	uint64_t material_force_version = 1;

	uint64_t render_count = 0;
	bool initialized = false;
	bool init_failed = false;
	bool use_physical_light_units = false;
	// rendering/borealis/* (restart required), sent to the backend in every frame.
	int shadow_filter = 1;
	int max_shadowed_directional_lights = 2;
	int reflection_resolution = 256;
	bool validation = false;
	// Copies the project settings to a Dictionary (keys without the "rendering/borealis/" prefix).
	Dictionary _settings_dictionary() const;

	BorealisComposite *composite = nullptr;
	bool glow_bicubic = false;
	int ao_samples = 16;
	bool ao_half = true;
	int ao_blur = 2;
	Vector2 ao_fade = Vector2(50.0f, 300.0f);
	int il_samples = 16;
	bool il_half = true;
	bool ssr_half = true;
	int il_blur = 2;
	Vector2 il_fade = Vector2(50.0f, 300.0f);
	const BorealisBackendFunctions *backend = nullptr;
	double time = 0.0;
	double time_step = 0.0;
	RSE::ViewportDebugDraw debug_draw = RSE::VIEWPORT_DEBUG_DRAW_DISABLED;

	/* Sky */

	struct Sky {
		int32_t id = 0;
		RID material;
		RSE::SkyMode mode = RSE::SKY_MODE_AUTOMATIC;
		int radiance_size = 256;
		uint64_t version = 1;
		uint64_t sent_version = 0;
	};
	mutable RID_Owner<Sky, true> sky_owner;

	bool _initialize();
	void _sync_gc();

	// Makes sure the pixels of the texture are known to the backend (queued in frame_updates.textures when new or
	// changed) and returns its id, 0 if it cannot be sent.
	int32_t _sync_texture(RID p_texture, bool p_srgb, int p_depth = 0);
	Variant _texture_description(RID p_texture, bool p_srgb, int p_filter, int p_repeat);
	int32_t _sync_material(RID p_material, int p_depth = 0);
	int32_t _sync_mesh(RID p_mesh);
	int32_t _sync_multimesh(RID p_multimesh);
	int32_t _sync_skeleton(RID p_skeleton);
	void _sync_instance(GeometryInstanceBorealis *p_instance);
	void _sync_instance_transform(GeometryInstanceBorealis *p_instance);
	void _update_instance(GeometryInstanceBorealis *p_instance);

	// Position of the camera of the viewport being rendered (the fade ranges of the instances depend on it).
	Basis particle_camera;
	void _sync_particles(GeometryInstanceBorealis *p_instance);
	Vector3 camera_position;
	Dictionary _material_to_dictionary(RID p_material, int p_depth);
	Dictionary _build_environment(RID p_env, const Color &p_clear_color, Array &r_skies);
	void _build_lights(const PagedArray<RID> &p_lights, bool p_positional_shadows, const RenderShadowData *p_render_shadows, int p_render_shadow_count, Array &r_lights, Dictionary &r_shadow_casters);

public:
	static RasterizerSceneBorealis *get_singleton() { return singleton; }

	/* Geometry Instance */

	virtual RenderGeometryInstance *geometry_instance_create(RID p_base) override;
	virtual void geometry_instance_free(RenderGeometryInstance *p_geometry_instance) override;

	/* Pipelines */

	virtual void mesh_generate_pipelines(RID p_mesh, bool p_background_compilation) override {}
	virtual uint32_t get_pipeline_compilations(RSE::PipelineSource p_source) override { return 0; }

	/* SDFGI */

	virtual void sdfgi_set_debug_probe_select(const Vector3 &p_position, const Vector3 &p_dir) override {}

	/* Sky */

	virtual RID sky_allocate() override;
	virtual void sky_initialize(RID p_rid) override;
	virtual void sky_set_radiance_size(RID p_sky, int p_radiance_size) override;
	virtual void sky_set_mode(RID p_sky, RSE::SkyMode p_mode) override;
	virtual void sky_set_material(RID p_sky, RID p_material) override;
	virtual Ref<Image> sky_bake_panorama(RID p_sky, float p_energy, bool p_bake_irradiance, const Size2i &p_size) override { return Ref<Image>(); }

	/* Environment (the data lives in RendererSceneRender, the rendering related settings are ignored). */

	virtual void environment_set_volumetric_fog_volume_size(int p_size, int p_depth) override {}
	virtual void environment_set_volumetric_fog_filter_active(bool p_enable) override {}
	virtual void environment_glow_set_use_bicubic_upscale(bool p_enable) override { glow_bicubic = p_enable; }
	virtual void environment_set_ssr_half_size(bool p_half_size) override { ssr_half = p_half_size; }
	virtual void environment_set_ssr_roughness_quality(RSE::EnvironmentSSRRoughnessQuality p_quality) override {}
	virtual void environment_set_ssao_quality(RSE::EnvironmentSSAOQuality p_quality, bool p_half_size, float p_adaptive_target, int p_blur_passes, float p_fadeout_from, float p_fadeout_to) override;
	virtual void environment_set_ssil_quality(RSE::EnvironmentSSILQuality p_quality, bool p_half_size, float p_adaptive_target, int p_blur_passes, float p_fadeout_from, float p_fadeout_to) override;
	virtual void environment_set_sdfgi_ray_count(RSE::EnvironmentSDFGIRayCount p_ray_count) override {}
	virtual void environment_set_sdfgi_frames_to_converge(RSE::EnvironmentSDFGIFramesToConverge p_frames) override {}
	virtual void environment_set_sdfgi_frames_to_update_light(RSE::EnvironmentSDFGIFramesToUpdateLight p_update) override {}
	virtual Ref<Image> environment_bake_panorama(RID p_env, bool p_bake_irradiance, const Size2i &p_size) override { return Ref<Image>(); }

	virtual void positional_soft_shadow_filter_set_quality(RSE::ShadowQuality p_quality) override {}
	virtual void directional_soft_shadow_filter_set_quality(RSE::ShadowQuality p_quality) override {}

	/* Fog volumes, VoxelGI: unsupported. */

	virtual void voxel_gi_set_quality(RSE::VoxelGIQuality) override {}

	/* Rendering */

	virtual void render_scene(const Ref<RenderSceneBuffers> &p_render_buffers, const CameraData *p_camera_data, const PagedArray<RenderGeometryInstance *> &p_instances, const PagedArray<RID> &p_lights, const LocalVector<RenderDecalData> &p_decals, RID p_environment, RID p_camera_attributes, bool p_positional_shadows, RID p_occluder_debug_tex, float p_screen_mesh_lod_threshold, const RenderShadowData *p_render_shadows, int p_render_shadow_count, float p_window_output_max_value, RenderingServerTypes::RenderInfo *r_render_info = nullptr) override;
	virtual void render_material(const Transform3D &p_cam_transform, const Projection &p_cam_projection, bool p_cam_orthogonal, const PagedArray<RenderGeometryInstance *> &p_instances, RID p_framebuffer, const Rect2i &p_region) override {}

	virtual void set_time(double p_time, double p_step) override;
	virtual void set_debug_draw_mode(RSE::ViewportDebugDraw p_debug_draw) override { debug_draw = p_debug_draw; }

	virtual Ref<RenderSceneBuffers> render_buffers_create() override;
	virtual void gi_set_use_half_resolution(bool p_enable) override {}

	virtual void screen_space_roughness_limiter_set_active(bool p_enable, float p_amount, float p_limit) override {}
	virtual bool screen_space_roughness_limiter_is_active() const override { return false; }

	virtual void sub_surface_scattering_set_quality(RSE::SubSurfaceScatteringQuality p_quality) override {}
	virtual void sub_surface_scattering_set_scale(float p_scale, float p_depth_scale) override {}

	virtual TypedArray<Image> bake_render_uv2(RID p_base, const TypedArray<RID> &p_material_overrides, const Size2i &p_image_size) override { return TypedArray<Image>(); }
	virtual PackedByteArray bake_render_area_light_atlas(const TypedArray<RID> &p_area_light_textures, const TypedArray<Rect2> &p_area_light_atlas_texture_rects, const Size2i &p_size, int p_mipmaps) override { return PackedByteArray(); }

	virtual bool free(RID p_rid) override;
	virtual void update() override {}

	virtual void decals_set_filter(RSE::DecalFilter p_filter) override {}
	virtual void light_projectors_set_filter(RSE::LightProjectorFilter p_filter) override {}
	virtual void lightmaps_set_bicubic_filter(bool p_enable) override {}
	virtual void material_set_use_debanding(bool p_enable) override {}

	// Releases the backend (called by RasterizerGLES3 before the GL context goes away).
	void finalize();

	RasterizerSceneBorealis();
	~RasterizerSceneBorealis();
};

#endif // GLES3_ENABLED
