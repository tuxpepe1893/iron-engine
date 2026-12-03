/**************************************************************************/
/*  water_volume_3d.h                                                     */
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
#include "scene/3d/physics/area_3d.h"
#include "scene/resources/material.h"
#include "scene/resources/mesh.h"

class CollisionShape3D;
class MeshInstance3D;

// A horizontal water volume. Its origin is the mean surface and depth extends down.
class WaterVolume3D : public Area3D {
	GDCLASS(WaterVolume3D, Area3D);
	Vector3 size = Vector3(20, 5, 20);
	Color water_color = Color(.035, .2, .24);
	real_t fluid_density = 1000, linear_drag = 2.5, angular_drag = 1.5, wave_height = .12, wave_speed = 1, absorption = .12;
	double time = 0;
	CollisionShape3D *volume_shape = nullptr;
	MeshInstance3D *surface = nullptr, *underwater = nullptr;
	double wave_accumulator = 0;
	Ref<ArrayMesh> surface_mesh;
	Ref<StandardMaterial3D> surface_material, underwater_material;
	void rebuild();
	void update_surface_mesh();
	void update_materials();
	void simulate(real_t p_delta);

protected:
	static void _bind_methods();
	void _notification(int p_what);

public:
	WaterVolume3D();
	void set_size(const Vector3 &p_size);
	Vector3 get_size() const { return size; }
	void set_water_color(const Color &p_color);
	Color get_water_color() const { return water_color; }
	void set_fluid_density(real_t p_value) { fluid_density = CLAMP(p_value, 1.0, 20000.0); }
	real_t get_fluid_density() const { return fluid_density; }
	void set_linear_drag(real_t p_value) { linear_drag = CLAMP(p_value, 0.0, 30.0); }
	real_t get_linear_drag() const { return linear_drag; }
	void set_angular_drag(real_t p_value) { angular_drag = CLAMP(p_value, 0.0, 30.0); }
	real_t get_angular_drag() const { return angular_drag; }
	void set_wave_height(real_t p_value);
	real_t get_wave_height() const { return wave_height; }
	void set_wave_speed(real_t p_value) { wave_speed = CLAMP(p_value, 0.0, 5.0); }
	real_t get_wave_speed() const { return wave_speed; }
	void set_absorption(real_t p_value);
	real_t get_absorption() const { return absorption; }
	real_t get_surface_height(const Vector3 &p_world_position) const;
	real_t get_water_depth(const Vector3 &p_world_position) const;
	bool contains_point(const Vector3 &p_world_position) const;
};
