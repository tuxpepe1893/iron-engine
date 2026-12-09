/**************************************************************************/
/*  volumetric_smoke_3d.cpp                                               */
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

#include "volumetric_smoke_3d.h"

#include "core/config/engine.h"
#include "core/object/class_db.h"
#include "scene/3d/light_3d.h"
#include "scene/3d/multimesh_instance_3d.h"
#include "scene/resources/3d/box_shape_3d.h"
#include "scene/resources/3d/primitive_meshes.h"
#include "scene/resources/3d/world_3d.h"
#include "scene/resources/image_texture.h"
#include "scene/resources/multimesh.h"
#include "servers/physics_3d/physics_server_3d.h"

namespace {
real_t smoke_noise(const Vector3 &position) {
	Vector3i cell(Math::floor(position.x), Math::floor(position.y), Math::floor(position.z));
	Vector3 blend = position - Vector3(cell);
	for (int axis = 0; axis < 3; axis++) {
		blend[axis] = blend[axis] * blend[axis] * (3 - 2 * blend[axis]);
	}
	real_t result = 0;
	for (int z = 0; z < 2; z++) {
		for (int y = 0; y < 2; y++) {
			for (int x = 0; x < 2; x++) {
				uint32_t hash = uint32_t(cell.x + x) * 0x8da6b343U ^ uint32_t(cell.y + y) * 0xd8163841U ^ uint32_t(cell.z + z) * 0xcb1ab31fU;
				hash ^= hash >> 13;
				hash *= 0x85ebca6bU;
				hash ^= hash >> 16;
				real_t weight = (x ? blend.x : 1 - blend.x) * (y ? blend.y : 1 - blend.y) * (z ? blend.z : 1 - blend.z);
				result += weight * (hash & 0xffff) / 65535.0;
			}
		}
	}
	return result;
}
} //namespace

// The Borealis renderer cannot run custom spatial shaders, sample 3D textures or read the depth texture, so the smoke
// is not raymarched. The density grid is simulated as before; it is drawn as camera facing soft puffs (one
// MultiMesh instance per block of cells, sized by the density of the block), which needs no scene depth.
static const int max_puffs_per_axis = 12;

VolumetricSmoke3D::VolumetricSmoke3D() {
	Ref<Image> puff_image = Image::create_empty(32, 32, false, Image::FORMAT_RGBA8);
	for (int y = 0; y < 32; y++) {
		for (int x = 0; x < 32; x++) {
			real_t d = Vector2((x + .5) / 16 - 1, (y + .5) / 16 - 1).length();
			real_t falloff = CLAMP(1 - d, 0.0, 1.0);
			puff_image->set_pixel(x, y, Color(1, 1, 1, falloff * falloff * (3 - 2 * falloff)));
		}
	}
	material.instantiate();
	material->set_transparency(BaseMaterial3D::TRANSPARENCY_ALPHA);
	material->set_shading_mode(BaseMaterial3D::SHADING_MODE_UNSHADED);
	material->set_depth_draw_mode(BaseMaterial3D::DEPTH_DRAW_DISABLED);
	material->set_cull_mode(BaseMaterial3D::CULL_DISABLED);
	material->set_billboard_mode(BaseMaterial3D::BILLBOARD_ENABLED);
	material->set_flag(BaseMaterial3D::FLAG_BILLBOARD_KEEP_SCALE, true);
	material->set_texture(BaseMaterial3D::TEXTURE_ALBEDO, ImageTexture::create_from_image(puff_image));
	Ref<QuadMesh> quad;
	quad.instantiate();
	quad->set_size(Vector2(1, 1));
	multimesh.instantiate();
	multimesh->set_transform_format(MultiMesh::TRANSFORM_3D);
	multimesh->set_mesh(quad);
	puffs = memnew(MultiMeshInstance3D);
	puffs->set_name("SmokePuffs");
	puffs->set_multimesh(multimesh);
	puffs->set_material_override(material);
	puffs->set_cast_shadows_setting(GeometryInstance3D::SHADOW_CASTING_SETTING_OFF);
	add_child(puffs, false, INTERNAL_MODE_FRONT);
	set_radius(radius);
	set_smoke_color(smoke_color);
	set_visible(false);
}
void VolumetricSmoke3D::set_radius(real_t p_radius) {
	radius = CLAMP(p_radius, 0.5, 20.0);
	if (active) {
		emit_smoke();
	}
}
void VolumetricSmoke3D::set_resolution(int p_resolution) {
	resolution = CLAMP(p_resolution, 8, 48);
	if (active) {
		emit_smoke();
	}
}
void VolumetricSmoke3D::set_smoke_color(const Color &p_color) {
	smoke_color = p_color;
	update_material();
}
void VolumetricSmoke3D::update_material() {
	Color color = smoke_color;
	color.a = .5;
	// The puffs are unshaded: the colour of the directional light only darkens or brightens the smoke.
	color.r *= light_tint;
	color.g *= light_tint;
	color.b *= light_tint;
	material->set_albedo(color);
}
Vector3 VolumetricSmoke3D::cell_position(int x, int y, int z) const {
	return (Vector3(x + 0.5, y + 0.5, z + 0.5) / resolution - Vector3(0.5, 0.5, 0.5)) * radius * 2;
}
void VolumetricSmoke3D::emit_smoke() {
	ERR_FAIL_COND(!is_inside_tree());
	int count = resolution * resolution * resolution;
	density.resize(count);
	density.fill(0);
	cleared.resize(count);
	cleared.fill(0);
	distance.resize(count);
	distance.fill(-1);
	Ref<BoxShape3D> cell;
	cell.instantiate();
	cell->set_size(Vector3(1, 1, 1) * (radius * 2 / resolution * 0.95));
	auto *space = get_world_3d()->get_direct_space_state();
	PS3DT::ShapeParameters query;
	query.shape_rid = cell->get_rid();
	query.collision_mask = collision_mask;
	PS3DT::ShapeResult result;
	for (int z = 0; z < resolution; z++) {
		for (int y = 0; y < resolution; y++) {
			for (int x = 0; x < resolution; x++) {
				query.transform = get_global_transform();
				query.transform.origin = to_global(cell_position(x, y, z));
				if (space && space->intersect_shape(query, &result, 1)) {
					distance.write[index(x, y, z)] = -2;
				}
			}
		}
	}
	int seed = index(resolution / 2, resolution / 2, resolution / 2);
	if (distance[seed] == -2) { // A grenade often rests against the floor; seed the nearest free cell.
		real_t closest = 1e20;
		for (int z = 0; z < resolution; z++) {
			for (int y = 0; y < resolution; y++) {
				for (int x = 0; x < resolution; x++) {
					if (distance[index(x, y, z)] == -1) {
						real_t d = cell_position(x, y, z).length_squared();
						if (d < closest) {
							closest = d;
							seed = index(x, y, z);
						}
					}
				}
			}
		}
	}
	Vector<int> queue;
	if (distance[seed] != -2) {
		queue.push_back(seed);
		distance.write[seed] = 0;
	}
	for (int next = 0; next < queue.size(); next++) {
		int id = queue[next], x = id % resolution, y = (id / resolution) % resolution, z = id / (resolution * resolution);
		for (int axis = 0; axis < 3; axis++) {
			for (int sign = -1; sign <= 1; sign += 2) {
				Vector3i q(x, y, z);
				q[axis] += sign;
				if (q[axis] < 0 || q[axis] >= resolution) {
					continue;
				}
				int neighbor = index(q.x, q.y, q.z);
				if (distance[neighbor] != -1) {
					continue;
				}
				distance.write[neighbor] = distance[id] + 1;
				queue.push_back(neighbor);
			}
		}
	}
	age = 0;
	active = true;
	set_visible(true);
	set_physics_process_internal(true);
	simulate(0.05);
}
void VolumetricSmoke3D::simulate(real_t dt) {
	if (!light_source.is_empty()) {
		DirectionalLight3D *light = Object::cast_to<DirectionalLight3D>(get_node_or_null(light_source));
		if (light) {
			Color color = light->get_color() * light->get_param(Light3D::PARAM_ENERGY);
			light_tint = .35 + .65 * CLAMP(color.get_luminance(), 0.0f, 1.0f);
			update_material();
		}
	}
	age += dt;
	real_t cell = radius * 2 / resolution;
	for (int z = 0; z < resolution; z++) {
		for (int y = 0; y < resolution; y++) {
			for (int x = 0; x < resolution; x++) {
				int id = index(x, y, z);
				if (distance[id] < 0) {
					continue;
				}
				cleared.write[id] = MAX(0.0f, cleared[id] - (float)dt);
				Vector3 p = cell_position(x, y, z) / radius;
				real_t r = (p * Vector3(1, 0.9, 1)).length();
				real_t arrival = distance[id] * cell / 4.0;
				real_t billow = smoke_noise(p * 3 + Vector3(0, -age * 0.15, age * 0.04));
				real_t noise = 0.4 + 0.6 * smoke_noise(p * 9 + Vector3(age * 0.07, -age * 0.3, 0));
				real_t target = CLAMP((0.77 + billow * 0.25 - r) * 8, 0.0, 1.0) * CLAMP((age - arrival) * 2, 0.0, 1.0) * CLAMP((duration - age) / 3, 0.0, 1.0) * noise;
				if (cleared[id] > 0) {
					target = 0;
				}
				density.write[id] = Math::move_toward(density[id], (float)target, (float)(dt * 1.8));
			}
		}
	}
	upload();
	if (age >= duration) {
		active = false;
		set_visible(false);
		set_physics_process_internal(false);
		emit_signal("finished");
	}
}
void VolumetricSmoke3D::upload() {
	// One puff per block of cells, at most max_puffs_per_axis blocks along each axis.
	const int block = (resolution + max_puffs_per_axis - 1) / max_puffs_per_axis;
	const int blocks = (resolution + block - 1) / block;
	const real_t puff_size = radius * 2 / resolution * block;
	const int capacity = blocks * blocks * blocks;
	if (multimesh->get_instance_count() != capacity) {
		multimesh->set_instance_count(0);
		multimesh->set_instance_count(capacity);
	}
	int visible = 0;
	for (int bz = 0; bz < blocks; bz++) {
		for (int by = 0; by < blocks; by++) {
			for (int bx = 0; bx < blocks; bx++) {
				real_t sum = 0;
				Vector3 center;
				int cells = 0;
				for (int z = bz * block; z < MIN(resolution, (bz + 1) * block); z++) {
					for (int y = by * block; y < MIN(resolution, (by + 1) * block); y++) {
						for (int x = bx * block; x < MIN(resolution, (bx + 1) * block); x++) {
							real_t d = density[index(x, y, z)];
							sum += d;
							center += cell_position(x, y, z) * d;
							cells++;
						}
					}
				}
				real_t average = sum / cells;
				if (average < .04) {
					continue;
				}
				real_t scale = puff_size * (1 + 1.3 * CLAMP(average, 0.0, 1.0));
				multimesh->set_instance_transform(visible++, Transform3D(Basis().scaled(Vector3(scale, scale, scale)), center / sum));
			}
		}
	}
	multimesh->set_visible_instance_count(visible);
}
void VolumetricSmoke3D::clear_segment(const Vector3 &from, const Vector3 &to, real_t r, real_t seconds) {
	if (!active || !from.is_finite() || !to.is_finite()) {
		return;
	}
	r = CLAMP(r, 0.01, 40.0);
	seconds = CLAMP(seconds, 0.0, 30.0);
	Vector3 a = to_local(from), b = to_local(to), ab = b - a;
	real_t length = ab.length_squared();
	for (int z = 0; z < resolution; z++) {
		for (int y = 0; y < resolution; y++) {
			for (int x = 0; x < resolution; x++) {
				Vector3 p = cell_position(x, y, z);
				Vector3 nearest = a + ab * (length > 0 ? CLAMP((p - a).dot(ab) / length, 0.0, 1.0) : 0);
				if (p.distance_squared_to(nearest) <= r * r) {
					int id = index(x, y, z);
					density.write[id] = 0;
					cleared.write[id] = MAX(cleared[id], (float)seconds);
				}
			}
		}
	}
	upload();
}
void VolumetricSmoke3D::clear_sphere(const Vector3 &p, real_t r, real_t seconds) {
	clear_segment(p, p, r, seconds);
}
real_t VolumetricSmoke3D::sample_density(const Vector3 &p) const {
	if (!active) {
		return 0;
	}
	Vector3 q = (to_local(p) / (radius * 2) + Vector3(0.5, 0.5, 0.5)) * resolution;
	if (q.x < 0 || q.y < 0 || q.z < 0 || q.x >= resolution || q.y >= resolution || q.z >= resolution) {
		return 0;
	}
	return density[index(q.x, q.y, q.z)];
}
real_t VolumetricSmoke3D::get_total_density() const {
	real_t sum = 0;
	for (float d : density) {
		sum += d;
	}
	return sum;
}
void VolumetricSmoke3D::_notification(int what) {
	if (what == NOTIFICATION_INTERNAL_PHYSICS_PROCESS && active) {
		accumulator += get_physics_process_delta_time();
		if (accumulator >= 0.05) {
			simulate(MIN(accumulator, 0.2));
			accumulator = 0;
		}
	}
}
void VolumetricSmoke3D::_bind_methods() {
	ClassDB::bind_method(D_METHOD("emit_smoke"), &VolumetricSmoke3D::emit_smoke);
	ClassDB::bind_method(D_METHOD("clear_sphere", "position", "radius", "seconds"), &VolumetricSmoke3D::clear_sphere, DEFVAL(1.5));
	ClassDB::bind_method(D_METHOD("clear_segment", "from", "to", "radius", "seconds"), &VolumetricSmoke3D::clear_segment, DEFVAL(0.2), DEFVAL(0.5));
	ClassDB::bind_method(D_METHOD("sample_density", "position"), &VolumetricSmoke3D::sample_density);
	ClassDB::bind_method(D_METHOD("get_total_density"), &VolumetricSmoke3D::get_total_density);
	ClassDB::bind_method(D_METHOD("is_active"), &VolumetricSmoke3D::is_active);
#define SMOKE_PROPERTY(type, name) \
	ClassDB::bind_method(D_METHOD("set_" #name, "value"), &VolumetricSmoke3D::set_##name); \
	ClassDB::bind_method(D_METHOD("get_" #name), &VolumetricSmoke3D::get_##name); \
	ADD_PROPERTY(PropertyInfo(type, #name), "set_" #name, "get_" #name)
	SMOKE_PROPERTY(Variant::NODE_PATH, light_source);
	SMOKE_PROPERTY(Variant::FLOAT, radius);
	SMOKE_PROPERTY(Variant::FLOAT, duration);
	SMOKE_PROPERTY(Variant::INT, resolution);
	SMOKE_PROPERTY(Variant::COLOR, smoke_color);
	SMOKE_PROPERTY(Variant::INT, collision_mask);
#undef SMOKE_PROPERTY
	ADD_SIGNAL(MethodInfo("finished"));
}
