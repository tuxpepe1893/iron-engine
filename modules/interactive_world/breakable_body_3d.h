/**************************************************************************/
/*  breakable_body_3d.h                                                   */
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
#include "scene/3d/physics/rigid_body_3d.h"
#include "scene/resources/3d/shape_3d.h"
#include "scene/resources/material.h"
#include "scene/resources/mesh.h"

class BreakableBody3D : public RigidBody3D {
	GDCLASS(BreakableBody3D, RigidBody3D);

public:
	enum FracturePattern { BLOCKS,
		PALLET,
		GLASS };

private:
	real_t health = 40, fragment_lifetime = 20, fragment_age = 0;
	uint32_t fragment_layer = 1, fragment_mask = 1;
	Vector3 fracture_size = Vector3(1, 1, 1), fracture_center;
	FracturePattern pattern = BLOCKS;
	Ref<Material> fragment_material;
	bool broken = false;
	int fragment_count = 0;
	Vector<ObjectID> fragments;
	void create_fragment(const Ref<Mesh> &p_mesh, const Ref<Shape3D> &p_shape, const Vector3 &p_center, real_t p_mass, const Vector3 &p_impulse, const Vector3 &p_hit);

protected:
	static void _bind_methods();
	void _notification(int p_what);

public:
	void set_health(real_t p_health) { health = MAX(0.0, p_health); }
	real_t get_health() const { return health; }
	void set_fracture_size(const Vector3 &p_size) { fracture_size = p_size.max(Vector3(0.01, 0.01, 0.01)); }
	Vector3 get_fracture_size() const { return fracture_size; }
	void set_fracture_center(const Vector3 &p_center) { fracture_center = p_center; }
	Vector3 get_fracture_center() const { return fracture_center; }
	void set_fracture_pattern(FracturePattern p_pattern) { pattern = p_pattern; }
	FracturePattern get_fracture_pattern() const { return pattern; }
	void set_fragment_material(const Ref<Material> &p_material) { fragment_material = p_material; }
	Ref<Material> get_fragment_material() const { return fragment_material; }
	void set_fragment_lifetime(real_t p_time) { fragment_lifetime = CLAMP(p_time, 1.0, 120.0); }
	real_t get_fragment_lifetime() const { return fragment_lifetime; }
	bool is_broken() const { return broken; }
	int get_fragment_count() const { return fragment_count; }
	void apply_damage(real_t p_damage, const Vector3 &p_impulse = Vector3(), const Vector3 &p_hit = Vector3());
	void break_apart(const Vector3 &p_impulse = Vector3(), const Vector3 &p_hit = Vector3());
};
VARIANT_ENUM_CAST(BreakableBody3D::FracturePattern);
