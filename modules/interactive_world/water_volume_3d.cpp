/**************************************************************************/
/*  water_volume_3d.cpp                                                   */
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

#include "water_volume_3d.h"

#include "core/config/engine.h"
#include "core/config/project_settings.h"
#include "core/object/class_db.h"
#include "scene/3d/mesh_instance_3d.h"
#include "scene/3d/physics/collision_shape_3d.h"
#include "scene/3d/physics/rigid_body_3d.h"
#include "scene/resources/3d/box_shape_3d.h"
#include "scene/resources/3d/primitive_meshes.h"
#include "scene/resources/mesh.h"

// The Borealis renderer cannot run custom spatial shaders or read the screen and depth textures, so the water is
// drawn with two StandardMaterial3D meshes and no scene depth: an animated surface (the waves are displaced on the
// CPU, the same function as get_surface_height()) and a tinted box that colors the volume below it.
static const real_t wave_update_interval = 1.0 / 20.0;

WaterVolume3D::WaterVolume3D() {
	set_collision_layer(0);
	set_collision_mask(3);
	volume_shape = memnew(CollisionShape3D);
	add_child(volume_shape, false, INTERNAL_MODE_FRONT);
	surface = memnew(MeshInstance3D);
	surface->set_name("WaterSurface");
	surface->set_extra_cull_margin(2);
	surface->set_cast_shadows_setting(GeometryInstance3D::SHADOW_CASTING_SETTING_OFF);
	add_child(surface, false, INTERNAL_MODE_FRONT);
	underwater = memnew(MeshInstance3D);
	underwater->set_name("UnderwaterFog");
	underwater->set_cast_shadows_setting(GeometryInstance3D::SHADOW_CASTING_SETTING_OFF);
	add_child(underwater, false, INTERNAL_MODE_FRONT);
	surface_material.instantiate();
	surface_material->set_transparency(BaseMaterial3D::TRANSPARENCY_ALPHA);
	surface_material->set_cull_mode(BaseMaterial3D::CULL_DISABLED);
	surface_material->set_roughness(.08);
	surface_material->set_metallic(0);
	surface_material->set_specular(.8);
	surface->set_material_override(surface_material);
	underwater_material.instantiate();
	underwater_material->set_transparency(BaseMaterial3D::TRANSPARENCY_ALPHA);
	underwater_material->set_shading_mode(BaseMaterial3D::SHADING_MODE_UNSHADED);
	underwater_material->set_cull_mode(BaseMaterial3D::CULL_FRONT);
	underwater_material->set_render_priority(10);
	underwater->set_material_override(underwater_material);
	set_water_color(water_color);
	set_absorption(absorption);
	rebuild();
	set_physics_process_internal(true);
}
void WaterVolume3D::set_size(const Vector3 &value) {
	ERR_FAIL_COND(!value.is_finite() || value.x < .1 || value.y < .1 || value.z < .1);
	size = value;
	rebuild();
}
void WaterVolume3D::rebuild() {
	if (!surface) {
		return;
	}
	Ref<BoxShape3D> shape;
	shape.instantiate();
	shape->set_size(size);
	volume_shape->set_shape(shape);
	volume_shape->set_position(Vector3(0, -size.y * .5, 0));
	surface_mesh.instantiate();
	surface->set_mesh(surface_mesh);
	update_surface_mesh();
	Ref<BoxMesh> box;
	box.instantiate();
	box->set_size(size);
	underwater->set_mesh(box);
	underwater->set_position(Vector3(0, -size.y * .5, 0));
	update_materials();
}
void WaterVolume3D::update_surface_mesh() {
	if (surface_mesh.is_null()) {
		return;
	}
	const int cells_x = CLAMP(int(size.x), 8, 64), cells_z = CLAMP(int(size.z), 8, 64);
	const int columns = cells_x + 1, rows = cells_z + 1;
	PackedVector3Array vertices, normals;
	PackedVector2Array uvs;
	PackedInt32Array indices;
	vertices.resize(columns * rows);
	normals.resize(columns * rows);
	uvs.resize(columns * rows);
	Vector3 *vertex_ptr = vertices.ptrw();
	Vector3 *normal_ptr = normals.ptrw();
	Vector2 *uv_ptr = uvs.ptrw();
	for (int z = 0; z < rows; z++) {
		for (int x = 0; x < columns; x++) {
			const real_t px = (real_t(x) / cells_x - .5) * size.x, pz = (real_t(z) / cells_z - .5) * size.z;
			const real_t a = px * .65 + pz * .23 + time * 1.4;
			const real_t b = px * -.31 + pz * .81 + time * 1.05;
			const int i = x + z * columns;
			vertex_ptr[i] = Vector3(px, wave_height * (Math::sin(a) * .65 + Math::sin(b) * .35), pz);
			normal_ptr[i] = Vector3(-wave_height * (Math::cos(a) * .4225 - Math::cos(b) * .1085), 1, -wave_height * (Math::cos(a) * .1495 + Math::cos(b) * .2835)).normalized();
			uv_ptr[i] = Vector2(real_t(x) / cells_x, real_t(z) / cells_z);
		}
	}
	indices.resize(cells_x * cells_z * 6);
	int32_t *index_ptr = indices.ptrw();
	for (int z = 0; z < cells_z; z++) {
		for (int x = 0; x < cells_x; x++) {
			const int i = x + z * columns;
			// Clockwise seen from above, like the engine's front faces.
			index_ptr[0] = i;
			index_ptr[1] = i + 1;
			index_ptr[2] = i + columns;
			index_ptr[3] = i + 1;
			index_ptr[4] = i + columns + 1;
			index_ptr[5] = i + columns;
			index_ptr += 6;
		}
	}
	Array arrays;
	arrays.resize(Mesh::ARRAY_MAX);
	arrays[Mesh::ARRAY_VERTEX] = vertices;
	arrays[Mesh::ARRAY_NORMAL] = normals;
	arrays[Mesh::ARRAY_TEX_UV] = uvs;
	arrays[Mesh::ARRAY_INDEX] = indices;
	surface_mesh->clear_surfaces();
	surface_mesh->add_surface_from_arrays(Mesh::PRIMITIVE_TRIANGLES, arrays);
}
void WaterVolume3D::update_materials() {
	if (surface_material.is_null() || underwater_material.is_null()) {
		return;
	}
	// Without scene depth the absorption can only tint the whole volume: deeper volumes are more opaque.
	Color surface_color = water_color;
	surface_color.a = CLAMP(.35 + absorption * 2, .35, .85);
	surface_material->set_albedo(surface_color);
	Color volume_color = water_color;
	volume_color.a = CLAMP(1 - Math::exp(-absorption * size.y), .05, .85);
	underwater_material->set_albedo(volume_color);
}
void WaterVolume3D::set_water_color(const Color &value) {
	water_color = value;
	update_materials();
}
void WaterVolume3D::set_wave_height(real_t value) {
	wave_height = CLAMP(value, 0.0, 2.0);
	update_surface_mesh();
}
void WaterVolume3D::set_absorption(real_t value) {
	absorption = CLAMP(value, .001, 5.0);
	update_materials();
}
real_t WaterVolume3D::get_surface_height(const Vector3 &point) const {
	Vector3 p = to_local(point);
	real_t height = wave_height * (Math::sin(p.x * .65 + p.z * .23 + time * 1.4) * .65 + Math::sin(p.x * -.31 + p.z * .81 + time * 1.05) * .35);
	return to_global(Vector3(p.x, height, p.z)).y;
}
real_t WaterVolume3D::get_water_depth(const Vector3 &point) const {
	Vector3 p = to_local(point);
	if (Math::abs(p.x) > size.x * .5 || Math::abs(p.z) > size.z * .5 || p.y < -size.y) {
		return 0;
	}
	return MAX(0.0, get_surface_height(point) - point.y);
}
bool WaterVolume3D::contains_point(const Vector3 &point) const {
	return point.is_finite() && get_water_depth(point) > 0;
}
void WaterVolume3D::simulate(real_t delta) {
	time += delta * wave_speed;
	wave_accumulator += delta;
	if (wave_accumulator >= wave_update_interval && wave_height > 0 && wave_speed > 0) {
		wave_accumulator = 0;
		update_surface_mesh();
	}
	TypedArray<Node3D> bodies = get_overlapping_bodies();
	real_t default_gravity = GLOBAL_GET("physics/3d/default_gravity");
	for (int i = 0; i < bodies.size(); i++) {
		RigidBody3D *body = Object::cast_to<RigidBody3D>(bodies[i]);
		if (!body || body->is_freeze_enabled()) {
			continue;
		}
		AABB bounds;
		bool found = false;
		for (int j = 0; j < body->get_child_count(); j++) {
			CollisionShape3D *collision = Object::cast_to<CollisionShape3D>(body->get_child(j));
			if (!collision || collision->is_disabled() || collision->get_shape().is_null()) {
				continue;
			}
			AABB box = collision->get_transform().xform(collision->get_shape()->get_debug_mesh()->get_aabb());
			bounds = found ? bounds.merge(box) : box;
			found = true;
		}
		if (!found) {
			continue;
		}
		real_t volume = bounds.size.x * bounds.size.y * bounds.size.z * Math::abs(body->get_global_basis().determinant());
		real_t height = MAX(.05, body->get_global_transform().xform(bounds).size.y);
		real_t wet = 0;
		for (int z = -1; z <= 1; z += 2) {
			for (int x = -1; x <= 1; x += 2) {
				Vector3 point = body->to_global(bounds.get_center() + Vector3(x * bounds.size.x * .3, 0, z * bounds.size.z * .3));
				Vector3 local = to_local(point);
				if (Math::abs(local.x) > size.x * .5 || Math::abs(local.z) > size.z * .5) {
					continue;
				}
				real_t submerged = CLAMP((get_surface_height(point) - point.y + height * .5) / height, 0.0, 1.0);
				wet += submerged * .25;
				real_t force = MIN(fluid_density * volume * .25 * default_gravity * submerged, body->get_mass() * 10);
				Vector3 offset = point - body->get_global_position();
				Vector3 velocity = body->get_linear_velocity() + body->get_angular_velocity().cross(offset);
				// Damp each buoyancy column near its equilibrium, including angular motion.
				// This avoids repeatedly launching light, large props out of the surface.
				real_t damping = 2 * Math::sqrt(fluid_density * volume * default_gravity / MAX(.05, body->get_mass() * height));
				force -= velocity.y * body->get_mass() * .25 * MIN(damping, 1.0 / MAX(delta, .001)) * MIN(1.0, submerged * 5);
				force = CLAMP(force, -body->get_mass() * 15, body->get_mass() * 10);
				body->apply_force(Vector3(0, force, 0), offset);
			}
		}
		body->apply_central_force(-body->get_linear_velocity() * body->get_mass() * MIN(linear_drag * wet, 1.0 / MAX(delta, .001)));
		body->apply_torque(-body->get_angular_velocity() * body->get_mass() * angular_drag * wet);
	}
}
void WaterVolume3D::_notification(int what) {
	if (what == NOTIFICATION_ENTER_TREE) {
		add_to_group("water_volumes");
	}
	if (what == NOTIFICATION_INTERNAL_PHYSICS_PROCESS && !Engine::get_singleton()->is_editor_hint()) {
		simulate(get_physics_process_delta_time());
	}
}
void WaterVolume3D::_bind_methods() {
#define WATER_PROPERTY(type, name) \
	ClassDB::bind_method(D_METHOD("set_" #name, "value"), &WaterVolume3D::set_##name); \
	ClassDB::bind_method(D_METHOD("get_" #name), &WaterVolume3D::get_##name); \
	ADD_PROPERTY(PropertyInfo(type, #name), "set_" #name, "get_" #name)
	WATER_PROPERTY(Variant::VECTOR3, size);
	WATER_PROPERTY(Variant::COLOR, water_color);
	WATER_PROPERTY(Variant::FLOAT, fluid_density);
	WATER_PROPERTY(Variant::FLOAT, linear_drag);
	WATER_PROPERTY(Variant::FLOAT, angular_drag);
	WATER_PROPERTY(Variant::FLOAT, wave_height);
	WATER_PROPERTY(Variant::FLOAT, wave_speed);
	WATER_PROPERTY(Variant::FLOAT, absorption);
#undef WATER_PROPERTY
	ClassDB::bind_method(D_METHOD("get_surface_height", "world_position"), &WaterVolume3D::get_surface_height);
	ClassDB::bind_method(D_METHOD("get_water_depth", "world_position"), &WaterVolume3D::get_water_depth);
	ClassDB::bind_method(D_METHOD("contains_point", "world_position"), &WaterVolume3D::contains_point);
}
