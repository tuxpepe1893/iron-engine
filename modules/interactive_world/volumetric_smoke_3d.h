/**************************************************************************/
/*  volumetric_smoke_3d.h                                                 */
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
#include "scene/3d/node_3d.h"
#include "scene/resources/material.h"

class MultiMesh;
class MultiMeshInstance3D;

class VolumetricSmoke3D : public Node3D {
	GDCLASS(VolumetricSmoke3D, Node3D);
	int resolution = 24;
	real_t radius = 5, duration = 18, age = 0, accumulator = 0;
	bool active = false;
	uint32_t collision_mask = 1;
	NodePath light_source;
	Color smoke_color = Color(0.64, 0.62, 0.57);
	Vector<float> density, cleared;
	Vector<int> distance;
	real_t light_tint = 1;
	MultiMeshInstance3D *puffs = nullptr;
	Ref<MultiMesh> multimesh;
	Ref<StandardMaterial3D> material;
	int index(int x, int y, int z) const { return x + resolution * (y + resolution * z); }
	Vector3 cell_position(int x, int y, int z) const;
	void upload();
	void update_material();
	void simulate(real_t p_delta);

protected:
	static void _bind_methods();
	void _notification(int p_what);

public:
	void set_radius(real_t p_radius);
	real_t get_radius() const { return radius; }
	void set_duration(real_t p_duration) { duration = CLAMP(p_duration, 1.0, 120.0); }
	real_t get_duration() const { return duration; }
	void set_resolution(int p_resolution);
	int get_resolution() const { return resolution; }
	void set_smoke_color(const Color &p_color);
	Color get_smoke_color() const { return smoke_color; }
	void set_collision_mask(uint32_t p_mask) { collision_mask = p_mask; }
	uint32_t get_collision_mask() const { return collision_mask; }
	void set_light_source(const NodePath &p_path) { light_source = p_path; }
	NodePath get_light_source() const { return light_source; }
	void emit_smoke();
	void clear_sphere(const Vector3 &p_position, real_t p_radius, real_t p_seconds = 1.5);
	void clear_segment(const Vector3 &p_from, const Vector3 &p_to, real_t p_radius = 0.2, real_t p_seconds = 0.5);
	real_t sample_density(const Vector3 &p_position) const;
	real_t get_total_density() const;
	bool is_active() const { return active; }
	VolumetricSmoke3D();
};
