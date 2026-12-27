/**************************************************************************/
/*  particles_storage.cpp                                                 */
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

#include "particles_storage.h"

#ifdef GLES3_ENABLED

#include "drivers/gles3/storage/config.h"
#include "drivers/gles3/storage/material_storage.h"
#include "drivers/gles3/storage/mesh_storage.h"
#include "drivers/gles3/storage/texture_storage.h"
#include "drivers/gles3/storage/utilities.h"
#include "servers/rendering/rendering_server_globals.h"

#include <cfloat>

using namespace GLES3;

ParticlesStorage *ParticlesStorage::singleton = nullptr;

ParticlesStorage *ParticlesStorage::get_singleton() {
	return singleton;
}

ParticlesStorage::ParticlesStorage() {
	singleton = this;
	GLES3::MaterialStorage *material_storage = GLES3::MaterialStorage::get_singleton();

	{
		String global_defines;
		global_defines += "#define GLOBAL_SHADER_UNIFORM_TEXTURE_WIDTH_SHIFT " + itos(GLES3::GlobalShaderUniforms::TEXTURE_WIDTH_SHIFT) + "\n";
		material_storage->shaders.particles_process_shader.initialize(global_defines, 1);
	}
	{
		// default material and shader for particles shader
		particles_shader.default_shader = material_storage->shader_allocate();
		material_storage->shader_initialize(particles_shader.default_shader);
		material_storage->shader_set_code(particles_shader.default_shader, R"(
// Default particles shader.

shader_type particles;

void process() {
	COLOR = vec4(1.0);
}
)");
		particles_shader.default_material = material_storage->material_allocate();
		material_storage->material_initialize(particles_shader.default_material);
		material_storage->material_set_shader(particles_shader.default_material, particles_shader.default_shader);
	}
	{
		particles_shader.copy_shader.initialize();
		particles_shader.copy_shader_version = particles_shader.copy_shader.version_create();
	}
}

ParticlesStorage::~ParticlesStorage() {
	singleton = nullptr;
	GLES3::MaterialStorage *material_storage = GLES3::MaterialStorage::get_singleton();

	material_storage->material_free(particles_shader.default_material);
	material_storage->shader_free(particles_shader.default_shader);
	particles_shader.copy_shader.version_free(particles_shader.copy_shader_version);
}

/* PARTICLES */

RID ParticlesStorage::particles_allocate() {
	return particles_owner.allocate_rid();
}

void ParticlesStorage::particles_initialize(RID p_rid) {
	particles_owner.initialize_rid(p_rid);
}

void ParticlesStorage::particles_free(RID p_rid) {
	Particles *particles = particles_owner.get_or_null(p_rid);

	particles->dependency.deleted_notify(p_rid);
	particles->update_list.remove_from_list();

	_particles_free_data(particles);
	particles_owner.free(p_rid);
}

void ParticlesStorage::particles_set_mode(RID p_particles, RSE::ParticlesMode p_mode) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);
	if (particles->mode == p_mode) {
		return;
	}

	_particles_free_data(particles);

	particles->emissions.clear();
	particles->next_emission = 0;
	particles->mode = p_mode;
}

void ParticlesStorage::particles_set_emitting(RID p_particles, bool p_emitting) {
	ERR_FAIL_COND_MSG(GLES3::Config::get_singleton()->disable_particles_workaround, "Due to driver bugs, GPUParticles are not supported on Adreno 3XX devices. Please use CPUParticles instead.");

	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);

	particles->emitting = p_emitting;
}

bool ParticlesStorage::particles_get_emitting(RID p_particles) {
	if (GLES3::Config::get_singleton()->disable_particles_workaround) {
		return false;
	}

	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL_V(particles, false);

	return particles->emitting;
}

void ParticlesStorage::_particles_free_data(Particles *particles) {
	particles->userdata_count = 0;
	particles->instance_buffer_size_cache = 0;
	particles->instance_buffer_stride_cache = 0;
	particles->num_attrib_arrays_cache = 0;
	particles->process_buffer_stride_cache = 0;

	if (particles->front_process_buffer != 0) {
		glDeleteVertexArrays(1, &particles->front_vertex_array);
		GLES3::Utilities::get_singleton()->buffer_free_data(particles->front_process_buffer);
		GLES3::Utilities::get_singleton()->buffer_free_data(particles->front_instance_buffer);
		particles->front_vertex_array = 0;
		particles->front_process_buffer = 0;
		particles->front_instance_buffer = 0;

		glDeleteVertexArrays(1, &particles->back_vertex_array);
		GLES3::Utilities::get_singleton()->buffer_free_data(particles->back_process_buffer);
		GLES3::Utilities::get_singleton()->buffer_free_data(particles->back_instance_buffer);
		particles->back_vertex_array = 0;
		particles->back_process_buffer = 0;
		particles->back_instance_buffer = 0;
	}

	if (particles->sort_buffer != 0) {
		GLES3::Utilities::get_singleton()->buffer_free_data(particles->last_frame_buffer);
		GLES3::Utilities::get_singleton()->buffer_free_data(particles->sort_buffer);
		particles->last_frame_buffer = 0;
		particles->sort_buffer = 0;
		particles->sort_buffer_filled = false;
		particles->last_frame_buffer_filled = false;
	}

	if (particles->frame_params_ubo != 0) {
		GLES3::Utilities::get_singleton()->buffer_free_data(particles->frame_params_ubo);
		particles->frame_params_ubo = 0;
	}
}

void ParticlesStorage::particles_set_amount(RID p_particles, int p_amount) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);

	if (particles->amount == p_amount) {
		return;
	}

	_particles_free_data(particles);

	particles->emissions.clear();
	particles->next_emission = 0;
	particles->amount = p_amount;

	particles->prev_ticks = 0;
	particles->phase = 0;
	particles->prev_phase = 0;
	particles->clear = true;

	particles->dependency.changed_notify(Dependency::DEPENDENCY_CHANGED_PARTICLES);
}

void ParticlesStorage::particles_set_amount_ratio(RID p_particles, float p_amount_ratio) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);

	particles->amount_ratio = p_amount_ratio;
}

void ParticlesStorage::particles_set_lifetime(RID p_particles, double p_lifetime) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);
	particles->lifetime = p_lifetime;
}

void ParticlesStorage::particles_set_one_shot(RID p_particles, bool p_one_shot) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);
	particles->one_shot = p_one_shot;
}

void ParticlesStorage::particles_set_pre_process_time(RID p_particles, double p_time) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);
	particles->pre_process_time = p_time;
}

void ParticlesStorage::particles_request_process_time(RID p_particles, real_t p_request_process_time, real_t p_request_process_time_residual) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);
	particles->request_process_time = p_request_process_time;
	particles->request_process_time_residual = p_request_process_time_residual;
}

void ParticlesStorage::particles_set_seed(RID p_particles, uint32_t p_seed) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);
	particles->random_seed = p_seed;
}

void ParticlesStorage::particles_set_explosiveness_ratio(RID p_particles, real_t p_ratio) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);
	particles->explosiveness = p_ratio;
}
void ParticlesStorage::particles_set_randomness_ratio(RID p_particles, real_t p_ratio) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);
	particles->randomness = p_ratio;
}

void ParticlesStorage::particles_set_custom_aabb(RID p_particles, const AABB &p_aabb) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);
	particles->custom_aabb = p_aabb;
	particles->dependency.changed_notify(Dependency::DEPENDENCY_CHANGED_AABB);
}

void ParticlesStorage::particles_set_speed_scale(RID p_particles, double p_scale) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);

	particles->speed_scale = p_scale;
}
void ParticlesStorage::particles_set_use_local_coordinates(RID p_particles, bool p_enable) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);

	particles->use_local_coords = p_enable;
	particles->dependency.changed_notify(Dependency::DEPENDENCY_CHANGED_PARTICLES);
}

void ParticlesStorage::particles_set_fixed_fps(RID p_particles, int p_fps) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);

	particles->fixed_fps = p_fps;

	_particles_free_data(particles);

	particles->prev_ticks = 0;
	particles->phase = 0;
	particles->prev_phase = 0;
	particles->clear = true;

	particles->dependency.changed_notify(Dependency::DEPENDENCY_CHANGED_PARTICLES);
}

void ParticlesStorage::particles_set_interpolate(RID p_particles, bool p_enable) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);

	particles->interpolate = p_enable;
}

void ParticlesStorage::particles_set_fractional_delta(RID p_particles, bool p_enable) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);

	particles->fractional_delta = p_enable;
}

void ParticlesStorage::particles_set_trails(RID p_particles, bool p_enable, double p_length) {
	if (p_enable) {
		WARN_PRINT_ONCE_ED("The Compatibility renderer does not support particle trails.");
	}
}

void ParticlesStorage::particles_set_trail_bind_poses(RID p_particles, const Vector<Transform3D> &p_bind_poses) {
	if (p_bind_poses.size() != 0) {
		WARN_PRINT_ONCE_ED("The Compatibility renderer does not support particle trails.");
	}
}

void ParticlesStorage::particles_set_collision_base_size(RID p_particles, real_t p_size) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);

	particles->collision_base_size = p_size;
}

void ParticlesStorage::particles_set_transform_align(RID p_particles, RSE::ParticlesTransformAlign p_transform_align) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);

	particles->transform_align = p_transform_align;
}

void ParticlesStorage::particles_set_transform_align_channel_filter(RID p_particles, RSE::ParticlesTransformAlignCustomSrc p_channel_filter) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);

	particles->transform_align_channel_filter = p_channel_filter;
}

void ParticlesStorage::particles_set_transform_align_axis(RID p_particles, RSE::ParticlesTransformAlignAxis p_rotation_axis) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);

	particles->transform_align_axis = p_rotation_axis;
}

void ParticlesStorage::particles_set_process_material(RID p_particles, RID p_material) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);

	particles->process_material = p_material;
	particles->dependency.changed_notify(Dependency::DEPENDENCY_CHANGED_PARTICLES); //the instance buffer may have changed
}

RID ParticlesStorage::particles_get_process_material(RID p_particles) const {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL_V(particles, RID());

	return particles->process_material;
}

void ParticlesStorage::particles_set_draw_order(RID p_particles, RSE::ParticlesDrawOrder p_order) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);

	particles->draw_order = p_order;
}

void ParticlesStorage::particles_set_draw_passes(RID p_particles, int p_passes) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);

	particles->draw_passes.resize(p_passes);
}

void ParticlesStorage::particles_set_draw_pass_mesh(RID p_particles, int p_pass, RID p_mesh) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);
	ERR_FAIL_INDEX(p_pass, particles->draw_passes.size());
	particles->draw_passes.write[p_pass] = p_mesh;
	particles->dependency.changed_notify(Dependency::DEPENDENCY_CHANGED_PARTICLES);
}

void ParticlesStorage::particles_restart(RID p_particles) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);

	particles->emissions.clear();
	particles->next_emission = 0;
	particles->restart_request = true;
}

void ParticlesStorage::particles_set_subemitter(RID p_particles, RID p_subemitter_particles) {
	Particles *source = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(source);
	if (p_subemitter_particles.is_valid()) {
		Particles *target = particles_owner.get_or_null(p_subemitter_particles);
		ERR_FAIL_NULL(target);
		if (source->mode != RSE::PARTICLES_MODE_3D || target->mode != RSE::PARTICLES_MODE_3D) {
			WARN_PRINT_ONCE_ED("Particle sub-emitters require two 3D emitters.");
			return;
		}
		// A cycle would keep emitting indefinitely even after the root stops.
		for (Particles *node = target; node; node = particles_owner.get_or_null(node->sub_emitter)) {
			ERR_FAIL_COND_MSG(node == source, "Particle sub-emitter cycle.");
			if (node->sub_emitter.is_null()) {
				break;
			}
		}
		target->emitting = false;
	}
	source->sub_emitter = p_subemitter_particles;
}

void ParticlesStorage::particles_emit(RID p_particles, const Transform3D &p_transform, const Vector3 &p_velocity, const Color &p_color, const Color &p_custom, uint32_t p_emit_flags) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);
	ERR_FAIL_COND(particles->amount <= 0);
	if (particles->mode != RSE::PARTICLES_MODE_3D) {
		WARN_PRINT_ONCE_ED("The Compatibility renderer does not support manually emitting 2D particles.");
		return;
	}
	if (particles->emissions.size() >= (uint32_t)particles->amount) {
		return;
	}
	if (particles->emitting || particles->inactive) {
		particles->clear = true;
		particles->emitting = false;
		particles->next_emission = 0;
	}
	particles->inactive = false;
	particles->inactive_time = 0;
	Particles::Emission emission = {};
	const Basis basis = (p_emit_flags & RSE::PARTICLES_EMIT_FLAG_ROTATION_SCALE) ? p_transform.basis : Basis();
	for (int row = 0; row < 3; row++) {
		for (int col = 0; col < 3; col++) {
			emission.xform[row * 4 + col] = basis[row][col];
		}
		emission.xform[row * 4 + 3] = (p_emit_flags & RSE::PARTICLES_EMIT_FLAG_POSITION) ? p_transform.origin[row] : 0;
		emission.velocity[row] = (p_emit_flags & RSE::PARTICLES_EMIT_FLAG_VELOCITY) ? p_velocity[row] : 0;
	}
	for (int i = 0; i < 4; i++) {
		emission.color[i] = (p_emit_flags & RSE::PARTICLES_EMIT_FLAG_COLOR) ? p_color[i] : 1;
		emission.custom[i] = (p_emit_flags & RSE::PARTICLES_EMIT_FLAG_CUSTOM) ? p_custom[i] : 0;
	}
	// Low bits 0..2 are simulation flags. Bits 3..7 hold the supplied fields,
	// and bit 8 requests a one-time shader restart, including on a clear frame.
	emission.flags = 0x100u | ((p_emit_flags & 31u) << 3);
	particles->emissions.push_back(emission);
	particles_request_process(p_particles);
}

void ParticlesStorage::particles_request_process(RID p_particles) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);

	if (!particles->dirty) {
		particles->dirty = true;

		if (!particles->update_list.in_list()) {
			particle_update_list.add(&particles->update_list);
		}
	}
}

AABB ParticlesStorage::particles_get_current_aabb(RID p_particles) {
	const Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL_V(particles, AABB());

	const bool is_3d = particles->mode == RSE::PARTICLES_MODE_3D;
	const GLuint read_buffer = is_3d ? particles->front_instance_buffer : (particles->sort_buffer_filled ? particles->sort_buffer : particles->back_instance_buffer);
	if (!read_buffer || particles->inactive) {
		return AABB();
	}
	Vector<uint8_t> buffer = Utilities::buffer_get_data(GL_ARRAY_BUFFER, read_buffer, particles->instance_buffer_size_cache);
	ERR_FAIL_COND_V(buffer.size() != (int)particles->instance_buffer_size_cache, AABB());

	AABB aabb;
	bool first = true;
	// The 2D copy shader already brings world positions into local space.
	const Transform3D inv = is_3d && !particles->use_local_coords ? particles->emission_transform.affine_inverse() : Transform3D();
	for (int i = 0; i < particles->amount; i++) {
		const float *row = reinterpret_cast<const float *>(buffer.ptr() + i * particles->instance_buffer_stride_cache);
		if (row[3] == -FLT_MAX || (row[0] == 0 && row[1] == 0 && row[2] == 0)) {
			continue;
		}
		const Vector3 pos = inv.xform(Vector3(row[3], row[7], is_3d ? row[11] : 0));
		if (first) {
			aabb.position = pos;
			first = false;
		} else {
			aabb.expand_to(pos);
		}
	}
	if (first) {
		return AABB();
	}

	float longest_axis_size = 0;
	for (int i = 0; i < particles->draw_passes.size(); i++) {
		if (particles->draw_passes[i].is_valid()) {
			AABB maabb = MeshStorage::get_singleton()->mesh_get_aabb(particles->draw_passes[i], RID());
			longest_axis_size = MAX(maabb.get_longest_axis_size(), longest_axis_size);
		}
	}

	aabb.grow_by(longest_axis_size);

	return aabb;
}

AABB ParticlesStorage::particles_get_aabb(RID p_particles) const {
	const Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL_V(particles, AABB());

	return particles->custom_aabb;
}

void ParticlesStorage::particles_set_emission_transform(RID p_particles, const Transform3D &p_transform) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);

	particles->emission_transform = p_transform;
}

void ParticlesStorage::particles_set_emitter_velocity(RID p_particles, const Vector3 &p_velocity) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);

	particles->emitter_velocity = p_velocity;
}

void ParticlesStorage::particles_set_interp_to_end(RID p_particles, float p_interp) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);

	particles->interp_to_end = p_interp;
}

int ParticlesStorage::particles_get_draw_passes(RID p_particles) const {
	const Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL_V(particles, 0);

	return particles->draw_passes.size();
}

RID ParticlesStorage::particles_get_draw_pass_mesh(RID p_particles, int p_pass) const {
	const Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL_V(particles, RID());
	ERR_FAIL_INDEX_V(p_pass, particles->draw_passes.size(), RID());

	return particles->draw_passes[p_pass];
}

void ParticlesStorage::particles_set_canvas_sdf_collision(RID p_particles, bool p_enable, const Transform2D &p_xform, const Rect2 &p_to_screen, GLuint p_texture) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);
	particles->has_sdf_collision = p_enable;
	particles->sdf_collision_transform = p_xform;
	particles->sdf_collision_to_screen = p_to_screen;
	particles->sdf_collision_texture = p_texture;
}

// Does one step of processing particles by reading from back_process_buffer and writing to front_process_buffer.
void ParticlesStorage::_particles_process(Particles *p_particles, double p_delta) {
	GLES3::TextureStorage *texture_storage = GLES3::TextureStorage::get_singleton();
	GLES3::MaterialStorage *material_storage = GLES3::MaterialStorage::get_singleton();

	double new_phase = Math::fmod(p_particles->phase + (p_delta / p_particles->lifetime), 1.0);

	//update current frame
	ParticlesFrameParams frame_params = {};

	if (p_particles->clear) {
		p_particles->cycle_number = 0;
	} else if (new_phase < p_particles->phase) {
		if (p_particles->one_shot) {
			p_particles->emitting = false;
		}
		p_particles->cycle_number++;
	}

	frame_params.emitting = p_particles->emitting;
	frame_params.system_phase = new_phase;
	frame_params.prev_system_phase = p_particles->phase;

	p_particles->phase = new_phase;

	frame_params.time = RSG::rasterizer->get_total_time();
	frame_params.delta = p_delta;
	frame_params.random_seed = p_particles->random_seed;
	frame_params.explosiveness = p_particles->explosiveness;
	frame_params.randomness = p_particles->randomness;

	if (p_particles->use_local_coords) {
		GLES3::MaterialStorage::store_transform(Transform3D(), frame_params.emission_transform);
	} else {
		GLES3::MaterialStorage::store_transform(p_particles->emission_transform, frame_params.emission_transform);
	}

	frame_params.cycle = p_particles->cycle_number;
	frame_params.frame = p_particles->frame_counter++;
	frame_params.amount_ratio = p_particles->amount_ratio;
	frame_params.pad1 = 0;
	frame_params.pad2 = 0;
	frame_params.interp_to_end = p_particles->interp_to_end;
	frame_params.emitter_velocity[0] = p_particles->emitter_velocity.x;
	frame_params.emitter_velocity[1] = p_particles->emitter_velocity.y;
	frame_params.emitter_velocity[2] = p_particles->emitter_velocity.z;

	{ // Canvas SDF and 3D particle fields.

		frame_params.collider_count = 0;
		frame_params.particle_size = p_particles->collision_base_size;

		GLuint collision_heightmap_texture = 0;

		if (p_particles->has_sdf_collision && p_particles->sdf_collision_texture != 0) {
			Transform2D xform = p_particles->sdf_collision_transform; //will use dotproduct manually so invert beforehand

			if (!p_particles->use_local_coords) {
				Transform2D emission;
				emission.columns[0] = Vector2(p_particles->emission_transform.basis.get_column(0).x, p_particles->emission_transform.basis.get_column(0).y);
				emission.columns[1] = Vector2(p_particles->emission_transform.basis.get_column(1).x, p_particles->emission_transform.basis.get_column(1).y);
				emission.set_origin(Vector2(p_particles->emission_transform.origin.x, p_particles->emission_transform.origin.y));
				xform = xform * emission.affine_inverse();
			}

			Transform2D revert = xform.affine_inverse();
			frame_params.collider_count = 1;
			frame_params.colliders[0].transform[0] = xform.columns[0][0];
			frame_params.colliders[0].transform[1] = xform.columns[0][1];
			frame_params.colliders[0].transform[2] = 0;
			frame_params.colliders[0].transform[3] = xform.columns[2][0];

			frame_params.colliders[0].transform[4] = xform.columns[1][0];
			frame_params.colliders[0].transform[5] = xform.columns[1][1];
			frame_params.colliders[0].transform[6] = 0;
			frame_params.colliders[0].transform[7] = xform.columns[2][1];

			frame_params.colliders[0].transform[8] = revert.columns[0][0];
			frame_params.colliders[0].transform[9] = revert.columns[0][1];
			frame_params.colliders[0].transform[10] = 0;
			frame_params.colliders[0].transform[11] = revert.columns[2][0];

			frame_params.colliders[0].transform[12] = revert.columns[1][0];
			frame_params.colliders[0].transform[13] = revert.columns[1][1];
			frame_params.colliders[0].transform[14] = 0;
			frame_params.colliders[0].transform[15] = revert.columns[2][1];

			frame_params.colliders[0].extents[0] = p_particles->sdf_collision_to_screen.size.x;
			frame_params.colliders[0].extents[1] = p_particles->sdf_collision_to_screen.size.y;
			frame_params.colliders[0].extents[2] = p_particles->sdf_collision_to_screen.position.x;
			frame_params.colliders[0].scale = p_particles->sdf_collision_to_screen.position.y;

			frame_params.colliders[0].type = ParticlesFrameParams::COLLISION_TYPE_2D_SDF;
			collision_heightmap_texture = p_particles->sdf_collision_texture;
		}

		Transform3D to_particles;
		const bool local = p_particles->use_local_coords;
		const bool invertible = !local || p_particles->emission_transform.basis.determinant() != 0;
		if (local && invertible && !p_particles->fields.is_empty()) {
			to_particles = p_particles->emission_transform.affine_inverse();
		}

		for (const auto &entry : p_particles->fields) {
			const ParticlesCollision *field = particles_collision_owner.get_or_null(entry.value.base);
			const Transform3D *world = collision_transforms.getptr(entry.key);
			if (!invertible || !field || !world || !(field->cull_mask & entry.value.layers) || world->basis.determinant() == 0) {
				continue;
			}

			Transform3D transform = local ? to_particles * *world : *world;
			const Vector3 scale = transform.basis.get_scale().abs();
			transform.basis.orthonormalize();
			const bool sphere = field->type == RSE::PARTICLES_COLLISION_TYPE_SPHERE_ATTRACT || field->type == RSE::PARTICLES_COLLISION_TYPE_SPHERE_COLLIDE;
			const real_t radius = field->radius * (scale.x + scale.y + scale.z) / 3;
			const Vector3 extents = sphere ? Vector3(radius, radius, radius) : field->extents * scale;
			if (extents[extents.min_axis_index()] <= 0) {
				continue;
			}

			if (field->type == RSE::PARTICLES_COLLISION_TYPE_SPHERE_ATTRACT || field->type == RSE::PARTICLES_COLLISION_TYPE_BOX_ATTRACT) {
				if (frame_params.attractor_count >= ParticlesFrameParams::MAX_ATTRACTORS) {
					continue;
				}
				auto &attr = frame_params.attractors[frame_params.attractor_count++];
				GLES3::MaterialStorage::store_transform(transform, attr.transform);
				attr.type = sphere ? ParticlesFrameParams::ATTRACTOR_TYPE_SPHERE : ParticlesFrameParams::ATTRACTOR_TYPE_BOX;
				attr.strength = field->attractor_strength;
				attr.attenuation = field->attractor_attenuation;
				attr.directionality = field->attractor_directionality;
				for (int axis = 0; axis < 3; axis++) {
					attr.extents[axis] = extents[axis];
				}
			} else if (field->type == RSE::PARTICLES_COLLISION_TYPE_SPHERE_COLLIDE || field->type == RSE::PARTICLES_COLLISION_TYPE_BOX_COLLIDE) {
				if (frame_params.collider_count >= ParticlesFrameParams::MAX_COLLIDERS) {
					continue;
				}
				auto &col = frame_params.colliders[frame_params.collider_count++];
				GLES3::MaterialStorage::store_transform(transform, col.transform);
				col.type = sphere ? ParticlesFrameParams::COLLISION_TYPE_SPHERE : ParticlesFrameParams::COLLISION_TYPE_BOX;
				for (int axis = 0; axis < 3; axis++) {
					col.extents[axis] = extents[axis];
				}
			}
		}

		// Bind heightmap or SDF texture.
		GLuint heightmap = collision_heightmap_texture;
		if (heightmap == 0) {
			GLES3::Texture *tex = texture_storage->get_texture(texture_storage->texture_gl_get_default(GLES3::DEFAULT_GL_TEXTURE_BLACK));
			heightmap = tex->tex_id;
		}
		glActiveTexture(GL_TEXTURE0);
		glBindTexture(GL_TEXTURE_2D, heightmap);
	}

	if (p_particles->frame_params_ubo == 0) {
		glGenBuffers(1, &p_particles->frame_params_ubo);
		glBindBufferBase(GL_UNIFORM_BUFFER, PARTICLES_FRAME_UNIFORM_LOCATION, p_particles->frame_params_ubo);
		GLES3::Utilities::get_singleton()->buffer_allocate_data(GL_UNIFORM_BUFFER, p_particles->frame_params_ubo, sizeof(ParticlesFrameParams), &frame_params, GL_STREAM_DRAW, "Particle Frame UBO");
	} else {
		// Update per-frame UBO.
		glBindBufferBase(GL_UNIFORM_BUFFER, PARTICLES_FRAME_UNIFORM_LOCATION, p_particles->frame_params_ubo);
		glBufferData(GL_UNIFORM_BUFFER, sizeof(ParticlesFrameParams), &frame_params, GL_STREAM_DRAW);
	}

	// Get shader and set shader uniforms;
	ParticleProcessMaterialData *m = static_cast<ParticleProcessMaterialData *>(material_storage->material_get_data(p_particles->process_material, RSE::SHADER_PARTICLES));
	if (!m) {
		m = static_cast<ParticleProcessMaterialData *>(material_storage->material_get_data(particles_shader.default_material, RSE::SHADER_PARTICLES));
	}

	ERR_FAIL_NULL(m);

	ParticlesShaderGLES3::ShaderVariant variant = ParticlesShaderGLES3::MODE_DEFAULT;

	uint32_t specialization = 0;
	for (uint32_t i = 0; i < PARTICLES_MAX_USERDATAS; i++) {
		if (m->shader_data->userdatas_used[i]) {
			specialization |= ParticlesShaderGLES3::USERDATA1_USED << i;
		}
	}

	if (p_particles->mode == RSE::PARTICLES_MODE_3D) {
		specialization |= ParticlesShaderGLES3::MODE_3D;
		if (p_particles->capture_sub_emissions) {
			specialization |= ParticlesShaderGLES3::SUB_EMISSION;
		}
	}

	RID version = particles_shader.default_shader_version;
	if (m->shader_data->version.is_valid() && m->shader_data->valid) {
		// Bind material uniform buffer and textures.
		m->bind_uniforms();
		version = m->shader_data->version;
	}

	bool success = material_storage->shaders.particles_process_shader.version_bind_shader(version, variant, specialization);
	if (!success) {
		return;
	}

	material_storage->shaders.particles_process_shader.version_set_uniform(ParticlesShaderGLES3::LIFETIME, p_particles->lifetime, version, variant, specialization);
	material_storage->shaders.particles_process_shader.version_set_uniform(ParticlesShaderGLES3::CLEAR, p_particles->clear, version, variant, specialization);
	material_storage->shaders.particles_process_shader.version_set_uniform(ParticlesShaderGLES3::TOTAL_PARTICLES, uint32_t(p_particles->amount), version, variant, specialization);
	material_storage->shaders.particles_process_shader.version_set_uniform(ParticlesShaderGLES3::USE_FRACTIONAL_DELTA, p_particles->fractional_delta, version, variant, specialization);

	if (!p_particles->emissions.is_empty()) {
		// Upload at most two contiguous ranges when the write wraps. Never
		// read back the simulation buffer, and clear any shader USERDATA slots.
		static_assert(sizeof(Particles::Emission) == 24 * sizeof(float));
		const uint32_t stride = p_particles->process_buffer_stride_cache;
		const uint32_t count = p_particles->emissions.size();
		const uint32_t start = p_particles->next_emission;
		const uint32_t first = MIN(count, (uint32_t)p_particles->amount - start);
		PackedByteArray records;
		records.resize_initialized(count * stride);
		uint8_t *dst = records.ptrw();
		for (const Particles::Emission &emission : p_particles->emissions) {
			memcpy(dst, &emission, sizeof(emission));
			dst += stride;
		}
		glBindBuffer(GL_ARRAY_BUFFER, p_particles->back_process_buffer);
		glBufferSubData(GL_ARRAY_BUFFER, start * stride, first * stride, records.ptr());
		if (first < count) {
			glBufferSubData(GL_ARRAY_BUFFER, 0, (count - first) * stride, records.ptr() + first * stride);
		}
		glBindBuffer(GL_ARRAY_BUFFER, 0);
		p_particles->next_emission = (start + count) % p_particles->amount;
		p_particles->emissions.clear();
	}

	p_particles->clear = false;

	p_particles->has_collision_cache = m->shader_data->uses_collision;

	glBindVertexArray(p_particles->back_vertex_array);

	glBindBufferBase(GL_TRANSFORM_FEEDBACK_BUFFER, 0, p_particles->front_process_buffer);

	glBeginTransformFeedback(GL_POINTS);
	glDrawArrays(GL_POINTS, 0, p_particles->amount);
	glEndTransformFeedback();

	glBindBufferBase(GL_TRANSFORM_FEEDBACK_BUFFER, 0, 0);
	glBindVertexArray(0);

	SWAP(p_particles->front_process_buffer, p_particles->back_process_buffer);
	SWAP(p_particles->front_vertex_array, p_particles->back_vertex_array);
	if (p_particles->capture_sub_emissions) {
		_collect_sub_emissions(p_particles);
	}
}

void ParticlesStorage::_collect_sub_emissions(Particles *p_particles) {
	Particles *target = particles_owner.get_or_null(p_particles->sub_emitter);
	if (!target || target->amount <= 0 || target->mode != RSE::PARTICLES_MODE_3D) {
		return;
	}
	LocalVector<SubEmission> &pending = pending_sub_emissions[p_particles->sub_emitter];
	const uint32_t capacity = uint32_t(target->amount);
	if (pending.size() >= capacity) {
		return;
	}
	Transform3D to_target = p_particles->use_local_coords ? p_particles->emission_transform : Transform3D();
	if (target->use_local_coords) {
		if (target->emission_transform.basis.determinant() == 0) {
			return;
		}
		to_target = target->emission_transform.affine_inverse() * to_target;
	}
	// Read once per simulation step, even for particles that died this step.
	// The final six vec4s are separate from the parent's live attributes.
	const uint32_t stride = p_particles->process_buffer_stride_cache;
	const uint32_t bytes = stride * p_particles->amount;
	Vector<uint8_t> data = Utilities::buffer_get_data(GL_ARRAY_BUFFER, p_particles->back_process_buffer, bytes);
	ERR_FAIL_COND(data.size() != int(bytes));
	for (int i = 0; i < p_particles->amount && pending.size() < capacity; i++) {
		float request[24];
		memcpy(request, data.ptr() + (i + 1) * stride - sizeof(request), sizeof(request));
		const uint32_t packed = uint32_t(request[7]);
		const uint32_t count = MIN(packed >> 5, capacity - pending.size());
		if (!count) {
			continue;
		}
		SubEmission event;
		event.flags = packed & 31u;
		event.color = Color(request[0], request[1], request[2], request[3]);
		event.velocity = to_target.basis.xform(Vector3(request[4], request[5], request[6]));
		event.custom = Color(request[8], request[9], request[10], request[11]);
		Transform3D xform;
		for (int row = 0; row < 3; row++) {
			const float *values = request + 12 + row * 4;
			xform.basis[row] = Vector3(values[0], values[1], values[2]);
			xform.origin[row] = values[3];
		}
		event.transform = to_target * xform;
		for (uint32_t j = 0; j < count; j++) {
			pending.push_back(event);
		}
	}
}

void ParticlesStorage::_particles_update_buffers(Particles *particles) {
	GLES3::MaterialStorage *material_storage = GLES3::MaterialStorage::get_singleton();
	uint32_t userdata_count = 0;

	if (particles->process_material.is_valid()) {
		GLES3::ParticleProcessMaterialData *material_data = static_cast<GLES3::ParticleProcessMaterialData *>(material_storage->material_get_data(particles->process_material, RSE::SHADER_PARTICLES));
		if (material_data && material_data->shader_data->version.is_valid() && material_data->shader_data->valid) {
			userdata_count = material_data->shader_data->userdata_count;
		}
	}

	bool capture = particles->mode == RSE::PARTICLES_MODE_3D && particles_owner.owns(particles->sub_emitter);
	// GLES 3 guarantees 64 interleaved transform feedback components.
	if (capture && userdata_count > 4) {
		WARN_PRINT_ONCE_ED("3D particle sub-emitters support at most four USERDATA attributes.");
		capture = false;
	}
	if (userdata_count != particles->userdata_count || capture != particles->capture_sub_emissions) {
		// Mismatch userdata, re-create buffers.
		_particles_free_data(particles);
		particles->restart_request = true;
	}

	if (particles->amount > 0 && particles->front_process_buffer == 0) {
		int total_amount = particles->amount;

		particles->userdata_count = userdata_count;
		particles->capture_sub_emissions = capture;

		static_assert(sizeof(ParticleInstanceData2D) == sizeof(float) * 4 * 3, "The instance data is a 2D transform plus the packed color and custom data.");
		const bool is_3d = particles->mode == RSE::PARTICLES_MODE_3D;
		particles->instance_buffer_stride_cache = is_3d ? sizeof(ParticleInstanceData3D) : sizeof(ParticleInstanceData2D);
		particles->instance_buffer_size_cache = particles->instance_buffer_stride_cache * total_amount;
		particles->num_attrib_arrays_cache = (is_3d ? 6 : 5) + userdata_count;
		particles->process_buffer_stride_cache = sizeof(float) * 4 * (particles->num_attrib_arrays_cache + (capture ? 6 : 0));

		PackedByteArray data;
		data.resize_initialized(particles->process_buffer_stride_cache * total_amount);

		PackedByteArray instance_data;
		instance_data.resize_initialized(particles->instance_buffer_size_cache);

		{
			glGenVertexArrays(1, &particles->front_vertex_array);
			glBindVertexArray(particles->front_vertex_array);
			glGenBuffers(1, &particles->front_process_buffer);
			glGenBuffers(1, &particles->front_instance_buffer);

			glBindBuffer(GL_ARRAY_BUFFER, particles->front_process_buffer);
			GLES3::Utilities::get_singleton()->buffer_allocate_data(GL_ARRAY_BUFFER, particles->front_process_buffer, particles->process_buffer_stride_cache * total_amount, data.ptr(), GL_DYNAMIC_COPY, "Particles front process buffer");

			for (uint32_t j = 0; j < particles->num_attrib_arrays_cache; j++) {
				glEnableVertexAttribArray(j);
				glVertexAttribPointer(j, 4, GL_FLOAT, GL_FALSE, particles->process_buffer_stride_cache, CAST_INT_TO_UCHAR_PTR(sizeof(float) * 4 * j));
			}
			glBindVertexArray(0);

			glBindBuffer(GL_ARRAY_BUFFER, particles->front_instance_buffer);
			GLES3::Utilities::get_singleton()->buffer_allocate_data(GL_ARRAY_BUFFER, particles->front_instance_buffer, particles->instance_buffer_size_cache, instance_data.ptr(), GL_DYNAMIC_COPY, "Particles front instance buffer");
		}

		{
			glGenVertexArrays(1, &particles->back_vertex_array);
			glBindVertexArray(particles->back_vertex_array);
			glGenBuffers(1, &particles->back_process_buffer);
			glGenBuffers(1, &particles->back_instance_buffer);

			glBindBuffer(GL_ARRAY_BUFFER, particles->back_process_buffer);
			GLES3::Utilities::get_singleton()->buffer_allocate_data(GL_ARRAY_BUFFER, particles->back_process_buffer, particles->process_buffer_stride_cache * total_amount, data.ptr(), GL_DYNAMIC_COPY, "Particles back process buffer");

			for (uint32_t j = 0; j < particles->num_attrib_arrays_cache; j++) {
				glEnableVertexAttribArray(j);
				glVertexAttribPointer(j, 4, GL_FLOAT, GL_FALSE, particles->process_buffer_stride_cache, CAST_INT_TO_UCHAR_PTR(sizeof(float) * 4 * j));
			}
			glBindVertexArray(0);

			glBindBuffer(GL_ARRAY_BUFFER, particles->back_instance_buffer);
			GLES3::Utilities::get_singleton()->buffer_allocate_data(GL_ARRAY_BUFFER, particles->back_instance_buffer, particles->instance_buffer_size_cache, instance_data.ptr(), GL_DYNAMIC_COPY, "Particles back instance buffer");
		}
		glBindBuffer(GL_ARRAY_BUFFER, 0);
	}
}

void ParticlesStorage::_particles_allocate_history_buffers(Particles *particles) {
	if (particles->sort_buffer == 0) {
		glGenBuffers(1, &particles->last_frame_buffer);
		glBindBuffer(GL_ARRAY_BUFFER, particles->last_frame_buffer);
		GLES3::Utilities::get_singleton()->buffer_allocate_data(GL_ARRAY_BUFFER, particles->last_frame_buffer, particles->instance_buffer_size_cache, nullptr, GL_DYNAMIC_READ, "Particles last frame buffer");

		glGenBuffers(1, &particles->sort_buffer);
		glBindBuffer(GL_ARRAY_BUFFER, particles->sort_buffer);
		GLES3::Utilities::get_singleton()->buffer_allocate_data(GL_ARRAY_BUFFER, particles->sort_buffer, particles->instance_buffer_size_cache, nullptr, GL_DYNAMIC_READ, "Particles sort buffer");

		particles->sort_buffer_filled = false;
		particles->last_frame_buffer_filled = false;
		glBindBuffer(GL_ARRAY_BUFFER, 0);
	}
}
bool ParticlesStorage::_particles_update_instance_buffer(Particles *particles, const Vector3 &p_axis, const Vector3 &p_up_axis) {
	ParticlesCopyShaderGLES3::ShaderVariant variant = ParticlesCopyShaderGLES3::MODE_DEFAULT;

	uint64_t specialization = 0;
	if (particles->mode == RSE::ParticlesMode::PARTICLES_MODE_3D) {
		specialization |= ParticlesCopyShaderGLES3::MODE_3D;
	}

	bool success = particles_shader.copy_shader.version_bind_shader(particles_shader.copy_shader_version, variant, specialization);
	if (!success) {
		return false;
	}

	// Affect 2D only.
	if (particles->use_local_coords || particles->mode == RSE::PARTICLES_MODE_3D) {
		// In local mode, particle positions are calculated locally (relative to the node position)
		// and they're also drawn locally.
		// It works as expected, so we just pass an identity transform.
		particles_shader.copy_shader.version_set_uniform(ParticlesCopyShaderGLES3::INV_EMISSION_TRANSFORM, Transform3D(), particles_shader.copy_shader_version, variant, specialization);
	} else {
		// In global mode, particle positions are calculated globally (relative to the canvas origin)
		// but they're drawn locally.
		// So, we need to pass the inverse of the emission transform to bring the
		// particles to local coordinates before drawing.
		Transform3D inv = particles->emission_transform.affine_inverse();
		particles_shader.copy_shader.version_set_uniform(ParticlesCopyShaderGLES3::INV_EMISSION_TRANSFORM, inv, particles_shader.copy_shader_version, variant, specialization);
	}

	particles_shader.copy_shader.version_set_uniform(ParticlesCopyShaderGLES3::FRAME_REMAINDER, particles->interpolate ? particles->frame_remainder : 0.0, particles_shader.copy_shader_version, variant, specialization);
	particles_shader.copy_shader.version_set_uniform(ParticlesCopyShaderGLES3::ALIGN_MODE, uint32_t(particles->transform_align), particles_shader.copy_shader_version, variant, specialization);
	particles_shader.copy_shader.version_set_uniform(ParticlesCopyShaderGLES3::ALIGN_UP, p_up_axis, particles_shader.copy_shader_version, variant, specialization);
	particles_shader.copy_shader.version_set_uniform(ParticlesCopyShaderGLES3::SORT_DIRECTION, p_axis, particles_shader.copy_shader_version, variant, specialization);
	particles_shader.copy_shader.version_set_uniform(ParticlesCopyShaderGLES3::ALIGN_AXIS, uint32_t(particles->transform_align_axis), particles_shader.copy_shader_version, variant, specialization);
	particles_shader.copy_shader.version_set_uniform(ParticlesCopyShaderGLES3::ALIGN_CHANNEL_FILTER, uint32_t(particles->transform_align_channel_filter), particles_shader.copy_shader_version, variant, specialization);

	glBindVertexArray(particles->back_vertex_array);
	glBindBufferRange(GL_TRANSFORM_FEEDBACK_BUFFER, 0, particles->front_instance_buffer, 0, particles->instance_buffer_size_cache);
	glBeginTransformFeedback(GL_POINTS);

	if (particles->draw_order == RSE::PARTICLES_DRAW_ORDER_LIFETIME) {
		uint32_t lifetime_split = (MIN(int(particles->amount * particles->phase), particles->amount - 1) + 1) % particles->amount;
		uint32_t stride = particles->process_buffer_stride_cache;

		glBindBuffer(GL_ARRAY_BUFFER, particles->back_process_buffer);

		// Offset VBO so you render starting at the newest particle.
		if (particles->amount - lifetime_split > 0) {
			glEnableVertexAttribArray(0); // Color.
			glVertexAttribPointer(0, 4, GL_FLOAT, GL_FALSE, stride, CAST_INT_TO_UCHAR_PTR(stride * lifetime_split + sizeof(float) * 4 * 0));
			glEnableVertexAttribArray(1); // .xyz: velocity. .z: flags.
			glVertexAttribPointer(1, 4, GL_FLOAT, GL_FALSE, stride, CAST_INT_TO_UCHAR_PTR(stride * lifetime_split + sizeof(float) * 4 * 1));
			glEnableVertexAttribArray(2); // Custom.
			glVertexAttribPointer(2, 4, GL_FLOAT, GL_FALSE, stride, CAST_INT_TO_UCHAR_PTR(stride * lifetime_split + sizeof(float) * 4 * 2));
			glEnableVertexAttribArray(3); // Xform1.
			glVertexAttribPointer(3, 4, GL_FLOAT, GL_FALSE, stride, CAST_INT_TO_UCHAR_PTR(stride * lifetime_split + sizeof(float) * 4 * 3));
			glEnableVertexAttribArray(4); // Xform2.
			glVertexAttribPointer(4, 4, GL_FLOAT, GL_FALSE, stride, CAST_INT_TO_UCHAR_PTR(stride * lifetime_split + sizeof(float) * 4 * 4));
			if (particles->mode == RSE::PARTICLES_MODE_3D) {
				glEnableVertexAttribArray(5); // Xform3.
				glVertexAttribPointer(5, 4, GL_FLOAT, GL_FALSE, stride, CAST_INT_TO_UCHAR_PTR(stride * lifetime_split + sizeof(float) * 4 * 5));
			}

			uint32_t to_draw = particles->amount - lifetime_split;
			glDrawArrays(GL_POINTS, 0, to_draw);
		}

		// Then render from index 0 up intil the newest particle.
		if (lifetime_split > 0) {
			glEndTransformFeedback();
			// Now output to the second portion of the instance buffer.
			glBindBufferRange(GL_TRANSFORM_FEEDBACK_BUFFER, 0, particles->front_instance_buffer, particles->instance_buffer_stride_cache * (particles->amount - lifetime_split), particles->instance_buffer_stride_cache * (lifetime_split));
			glBeginTransformFeedback(GL_POINTS);
			// Reset back to normal.
			for (uint32_t j = 0; j < particles->num_attrib_arrays_cache; j++) {
				glEnableVertexAttribArray(j);
				glVertexAttribPointer(j, 4, GL_FLOAT, GL_FALSE, stride, CAST_INT_TO_UCHAR_PTR(sizeof(float) * 4 * j));
			}

			glDrawArrays(GL_POINTS, 0, lifetime_split);
		}
	} else {
		glDrawArrays(GL_POINTS, 0, particles->amount);
	}

	glEndTransformFeedback();
	glBindBufferRange(GL_TRANSFORM_FEEDBACK_BUFFER, 0, 0, 0, 0);
	glBindVertexArray(0);
	glBindBuffer(GL_ARRAY_BUFFER, 0);
	return true;
}

PackedFloat32Array ParticlesStorage::particles_get_instances_3d(RID p_particles, const Basis &p_camera, bool &r_local) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL_V(particles, PackedFloat32Array());
	r_local = particles->use_local_coords;
	if (particles->mode != RSE::PARTICLES_MODE_3D || particles->inactive || !particles->back_process_buffer || particles->amount <= 0) {
		return PackedFloat32Array();
	}

	// Simulation uses transform feedback. Build a separate view-facing transform
	// for each camera without advancing the simulation or touching its state.
	Vector3 axis = p_camera.get_column(2).normalized();
	Vector3 up = p_camera.get_column(1).normalized();
	if (r_local) {
		const Basis inv = particles->emission_transform.basis.inverse();
		axis = inv.xform(axis).normalized();
		up = inv.xform(up).normalized();
	}
	glEnable(GL_RASTERIZER_DISCARD);
	const bool copied = _particles_update_instance_buffer(particles, axis, up);
	glDisable(GL_RASTERIZER_DISCARD);
	if (!copied) {
		return PackedFloat32Array();
	}

	// Borealis and GLES3 do not share buffers. Read once per view for all
	// draw passes, dropping inactive slots before crossing the managed boundary.
	Vector<uint8_t> buffer = Utilities::buffer_get_data(GL_ARRAY_BUFFER, particles->front_instance_buffer, particles->instance_buffer_size_cache);
	ERR_FAIL_COND_V(buffer.size() != (int)particles->instance_buffer_size_cache, PackedFloat32Array());
	const ParticleInstanceData3D *rows = reinterpret_cast<const ParticleInstanceData3D *>(buffer.ptr());
	LocalVector<int> indices;
	indices.reserve(particles->amount);
	const bool reverse = particles->draw_order == RSE::PARTICLES_DRAW_ORDER_REVERSE_LIFETIME;
	const int split = MIN(int(particles->amount * particles->phase), particles->amount - 1);
	for (int i = 0; i < particles->amount; i++) {
		const int index = reverse ? (split + particles->amount - i) % particles->amount : i;
		const float *xform = rows[index].xform;
		if (xform[3] == -FLT_MAX || (xform[0] == 0 && xform[1] == 0 && xform[2] == 0)) {
			continue;
		}
		indices.push_back(index);
	}
	if (particles->draw_order == RSE::PARTICLES_DRAW_ORDER_VIEW_DEPTH) {
		struct DepthOrder {
			const ParticleInstanceData3D *rows;
			Vector3 axis;
			real_t depth(int p_index) const {
				const float *v = rows[p_index].xform;
				return axis.dot(Vector3(v[3], v[7], v[11]));
			}
			bool operator()(int p_a, int p_b) const { return depth(p_a) < depth(p_b); }
		};
		SortArray<int, DepthOrder> sorter;
		sorter.compare = { rows, axis };
		sorter.sort(indices.ptr(), indices.size());
	}

	PackedFloat32Array result;
	result.resize(indices.size() * 16);
	float *dst = result.ptrw();
	for (int index : indices) {
		const ParticleInstanceData3D &row = rows[index];
		memcpy(dst, row.xform, sizeof(row.xform));
		uint16_t color[4];
		memcpy(color, row.color, sizeof(color));
		for (int channel = 0; channel < 4; channel++) {
			dst[12 + channel] = Math::half_to_float(color[channel]);
		}
		dst += 16;
	}
	return result;
}

void ParticlesStorage::update_particles() {
	if (!particle_update_list.first()) {
		// Return early to avoid unnecessary state changes.
		return;
	}

	RENDER_TIMESTAMP("Update GPUParticles");
	glEnable(GL_RASTERIZER_DISCARD);
	glBindFramebuffer(GL_FRAMEBUFFER, GLES3::TextureStorage::system_fbo);

	glActiveTexture(GL_TEXTURE0 + GLES3::Config::get_singleton()->max_texture_image_units - 2);
	glBindTexture(GL_TEXTURE_2D, GLES3::MaterialStorage::get_singleton()->global_shader_parameters_get_texture());

	while (particle_update_list.first()) {
		// Use transform feedback to process particles.

		Particles *particles = particle_update_list.first()->self();

		particles->update_list.remove_from_list();
		particles->dirty = false;

		_particles_update_buffers(particles);

		if (particles->restart_request) {
			particles->prev_ticks = 0;
			particles->phase = 0;
			particles->prev_phase = 0;
			particles->clear = true;
			particles->restart_request = false;
			particles->frame_remainder = 0.0;
		}

		if (particles->inactive && !particles->emitting) {
			//go next
			continue;
		}

		if (particles->emitting) {
			if (particles->inactive) {
				//restart system from scratch
				particles->prev_ticks = 0;
				particles->phase = 0;
				particles->prev_phase = 0;
				particles->clear = true;
			}
			particles->inactive = false;
			particles->inactive_time = 0;
		} else {
			particles->inactive_time += particles->speed_scale * RSG::rasterizer->get_frame_delta_time();
			if (particles->inactive_time > particles->lifetime * 1.2) {
				particles->inactive = true;
				continue;
			}
		}

		// Copy the instance buffer that was last used into the last_frame buffer.
		// sort_buffer should now be 2 frames out of date.
		if (particles->mode == RSE::PARTICLES_MODE_2D && particles->draw_order == RSE::PARTICLES_DRAW_ORDER_REVERSE_LIFETIME) {
			_particles_allocate_history_buffers(particles);
			SWAP(particles->last_frame_buffer, particles->sort_buffer);

			glBindBuffer(GL_COPY_READ_BUFFER, particles->back_instance_buffer);
			glBindBuffer(GL_COPY_WRITE_BUFFER, particles->last_frame_buffer);
			glCopyBufferSubData(GL_COPY_READ_BUFFER, GL_COPY_WRITE_BUFFER, 0, 0, particles->instance_buffer_size_cache);

			// Last frame's last_frame turned into this frame's sort buffer.
			particles->sort_buffer_filled = particles->last_frame_buffer_filled;
			particles->sort_buffer_phase = particles->last_frame_phase;
			particles->last_frame_buffer_filled = true;
			particles->last_frame_phase = particles->phase;
			glBindBuffer(GL_COPY_READ_BUFFER, 0);
			glBindBuffer(GL_COPY_WRITE_BUFFER, 0);
		}

		int fixed_fps = 0;
		if (particles->fixed_fps > 0) {
			fixed_fps = particles->fixed_fps;
		}

		// Request process and pre-process block
		{
			float todo = particles->clear ? particles->pre_process_time : 0;
			todo = todo > particles->request_process_time ? todo : particles->request_process_time;
			todo = todo > particles->request_process_time_residual ? todo : particles->request_process_time_residual;

			if (todo > 0.0) {
				real_t frame_time;
				if (fixed_fps > 0) {
					frame_time = 1.0 / fixed_fps;
				} else {
					frame_time = 1.0 / 30.0;
				}

				float tmp_scale = particles->speed_scale;
				// We need this otherwise the speed scale of the particle system influences the `todo`.
				particles->speed_scale = 1.0;
				if (particles->clear) {
					todo = particles->pre_process_time;
					while (todo > 0.00001) {
						_particles_process(particles, frame_time > todo ? todo : frame_time);
						todo -= frame_time;
					}
				}
				if (particles->request_process_time > 0.0) {
					todo = particles->request_process_time;
					while (todo > 0.0) {
						_particles_process(particles, frame_time > todo ? todo : frame_time);
						todo -= frame_time;
					}
				}
				if (particles->request_process_time_residual > 0.0) {
					particles->emitting = false;
					todo = particles->request_process_time_residual;
					while (todo > 0.0) {
						_particles_process(particles, frame_time > todo ? todo : frame_time);
						todo -= frame_time;
					}
				}
				particles->speed_scale = tmp_scale;
			}

			particles->request_process_time = 0.0;
			particles->request_process_time_residual = 0.0;
		}

		double time_scale = MAX(particles->speed_scale, 0.0);

		if (fixed_fps > 0) {
			double frame_time = 1.0 / fixed_fps;
			double delta = RSG::rasterizer->get_frame_delta_time();
			if (delta > 0.1) { //avoid recursive stalls if fps goes below 10
				delta = 0.1;
			} else if (delta < 0.0) {
				delta = 0.0;
			}
			double todo = particles->frame_remainder + delta * time_scale;

			while (todo >= frame_time) {
				_particles_process(particles, frame_time);
				todo -= frame_time;
			}

			particles->frame_remainder = todo;

		} else {
			_particles_process(particles, RSG::rasterizer->get_frame_delta_time() * time_scale);
		}

		if (particles->request_process_time > 0.0) {
			double frame_time;
			if (fixed_fps > 0) {
				frame_time = 1.0 / fixed_fps;
			} else {
				frame_time = 1.0 / 30.0;
			}
			float tmp_scale = particles->speed_scale;
			particles->speed_scale = 1.0;
			double todo = particles->request_process_time;
			while (todo >= 0) {
				_particles_process(particles, frame_time);
				todo -= frame_time;
			}
			particles->speed_scale = tmp_scale;
			particles->request_process_time = 0.0;
		}

		// The 3D copy shader needs each viewport's camera for billboarding.
		if (particles->mode == RSE::PARTICLES_MODE_3D) {
			particles->last_change = RSG::rasterizer->get_frame_number();
			continue;
		}

		// Copy particles to instance buffer and pack Color/Custom.
		_particles_update_instance_buffer(particles);

		if (particles->draw_order == RSE::PARTICLES_DRAW_ORDER_REVERSE_LIFETIME && particles->sort_buffer_filled) {
			_particles_reverse_lifetime_sort(particles);
		}

		SWAP(particles->front_instance_buffer, particles->back_instance_buffer);
		particles->last_change = RSG::rasterizer->get_frame_number();

		// At the end of update, the back_buffer contains the most up-to-date-information to read from.

		particles->dependency.changed_notify(Dependency::DEPENDENCY_CHANGED_AABB);
	}

	glDisable(GL_RASTERIZER_DISCARD);

	// Deliver after draining the list. A child runs on the next update, never
	// twice in one frame, independent of the order of parents and children.
	for (const KeyValue<RID, LocalVector<SubEmission>> &entry : pending_sub_emissions) {
		for (const SubEmission &event : entry.value) {
			particles_emit(entry.key, event.transform, event.velocity, event.color, event.custom, event.flags);
		}
	}
	pending_sub_emissions.clear();
}

void ParticlesStorage::_particles_reverse_lifetime_sort(Particles *particles) {
	glBindBuffer(GL_ARRAY_BUFFER, particles->sort_buffer);

	ParticleInstanceData2D *particle_array;
	uint32_t buffer_size = particles->amount * sizeof(ParticleInstanceData2D);
	particle_array = static_cast<ParticleInstanceData2D *>(glMapBufferRange(GL_ARRAY_BUFFER, 0, buffer_size, GL_MAP_READ_BIT | GL_MAP_WRITE_BIT));

	ERR_FAIL_NULL(particle_array);

	uint32_t lifetime_split = (MIN(int(particles->amount * particles->sort_buffer_phase), particles->amount - 1) + 1) % particles->amount;
	for (uint32_t i = 0; i < lifetime_split / 2; i++) {
		SWAP(particle_array[i], particle_array[lifetime_split - i - 1]);
	}

	for (uint32_t i = 0; i < (particles->amount - lifetime_split) / 2; i++) {
		SWAP(particle_array[lifetime_split + i], particle_array[particles->amount - 1 - i]);
	}

	glUnmapBuffer(GL_ARRAY_BUFFER);
	glBindBuffer(GL_ARRAY_BUFFER, 0);
}

Dependency *ParticlesStorage::particles_get_dependency(RID p_particles) const {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL_V(particles, nullptr);

	return &particles->dependency;
}

bool ParticlesStorage::particles_is_inactive(RID p_particles) const {
	const Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL_V(particles, false);
	return !particles->emitting && particles->inactive;
}

/* PARTICLES COLLISION API */

RID ParticlesStorage::particles_collision_allocate() {
	return particles_collision_owner.allocate_rid();
}
void ParticlesStorage::particles_collision_initialize(RID p_rid) {
	particles_collision_owner.initialize_rid(p_rid, ParticlesCollision());
}

void ParticlesStorage::particles_collision_free(RID p_rid) {
	ParticlesCollision *particles_collision = particles_collision_owner.get_or_null(p_rid);

	particles_collision->dependency.deleted_notify(p_rid);
	particles_collision_owner.free(p_rid);
}

void ParticlesStorage::particles_add_collision(RID p_particles, RID p_instance, RID p_collision, uint32_t p_layers) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);
	particles->fields.insert(p_instance, Particles::Field{ p_collision, p_layers });
}

void ParticlesStorage::particles_remove_collision(RID p_particles, RID p_instance) {
	Particles *particles = particles_owner.get_or_null(p_particles);
	ERR_FAIL_NULL(particles);
	particles->fields.erase(p_instance);
}

void ParticlesStorage::particles_collision_set_instance_transform(RID p_instance, const Transform3D &p_transform) {
	collision_transforms.insert(p_instance, p_transform);
}

void ParticlesStorage::particles_collision_remove_instance(RID p_instance) {
	collision_transforms.erase(p_instance);
}

AABB ParticlesStorage::particles_collision_get_aabb(RID p_collision) const {
	const ParticlesCollision *field = particles_collision_owner.get_or_null(p_collision);
	ERR_FAIL_NULL_V(field, AABB());
	switch (field->type) {
		case RSE::PARTICLES_COLLISION_TYPE_SPHERE_COLLIDE:
		case RSE::PARTICLES_COLLISION_TYPE_SPHERE_ATTRACT: {
			const Vector3 half(field->radius, field->radius, field->radius);
			return AABB(-half, half * 2);
		}
		case RSE::PARTICLES_COLLISION_TYPE_BOX_COLLIDE:
		case RSE::PARTICLES_COLLISION_TYPE_BOX_ATTRACT:
			return AABB(-field->extents, field->extents * 2);
		default:
			return AABB();
	}
}

void ParticlesStorage::particles_collision_set_collision_type(RID p_particles_collision, RSE::ParticlesCollisionType p_type) {
	ParticlesCollision *field = particles_collision_owner.get_or_null(p_particles_collision);
	ERR_FAIL_NULL(field);
	if (field->type != p_type) {
		field->type = p_type;
		field->dependency.changed_notify(Dependency::DEPENDENCY_CHANGED_AABB);
	}
}

void ParticlesStorage::particles_collision_set_cull_mask(RID p_particles_collision, uint32_t p_cull_mask) {
	ParticlesCollision *field = particles_collision_owner.get_or_null(p_particles_collision);
	ERR_FAIL_NULL(field);
	field->cull_mask = p_cull_mask;
}

void ParticlesStorage::particles_collision_set_sphere_radius(RID p_particles_collision, real_t p_radius) {
	ParticlesCollision *field = particles_collision_owner.get_or_null(p_particles_collision);
	ERR_FAIL_NULL(field);
	if (field->radius != p_radius) {
		field->radius = p_radius;
		field->dependency.changed_notify(Dependency::DEPENDENCY_CHANGED_AABB);
	}
}

void ParticlesStorage::particles_collision_set_box_extents(RID p_particles_collision, const Vector3 &p_extents) {
	ParticlesCollision *field = particles_collision_owner.get_or_null(p_particles_collision);
	ERR_FAIL_NULL(field);
	if (field->extents != p_extents) {
		field->extents = p_extents;
		field->dependency.changed_notify(Dependency::DEPENDENCY_CHANGED_AABB);
	}
}

void ParticlesStorage::particles_collision_set_attractor_strength(RID p_particles_collision, real_t p_strength) {
	ParticlesCollision *field = particles_collision_owner.get_or_null(p_particles_collision);
	ERR_FAIL_NULL(field);
	field->attractor_strength = p_strength;
}

void ParticlesStorage::particles_collision_set_attractor_directionality(RID p_particles_collision, real_t p_directionality) {
	ParticlesCollision *field = particles_collision_owner.get_or_null(p_particles_collision);
	ERR_FAIL_NULL(field);
	field->attractor_directionality = p_directionality;
}

void ParticlesStorage::particles_collision_set_attractor_attenuation(RID p_particles_collision, real_t p_curve) {
	ParticlesCollision *field = particles_collision_owner.get_or_null(p_particles_collision);
	ERR_FAIL_NULL(field);
	field->attractor_attenuation = p_curve;
}

void ParticlesStorage::particles_collision_set_field_texture(RID p_particles_collision, RID p_texture) {
	WARN_PRINT_ONCE_ED("3D particle SDF collisions and vector field attractors are unsupported.");
}

Dependency *ParticlesStorage::particles_collision_get_dependency(RID p_particles_collision) const {
	ParticlesCollision *pc = particles_collision_owner.get_or_null(p_particles_collision);
	ERR_FAIL_NULL_V(pc, nullptr);

	return &pc->dependency;
}

#endif // GLES3_ENABLED
