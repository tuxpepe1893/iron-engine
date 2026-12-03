/**************************************************************************/
/*  box_physics_collision_filter.h                                        */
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

#include "core/io/resource.h"

class BoxPhysicsCollisionFilter : public Resource {
	GDCLASS(BoxPhysicsCollisionFilter, Resource);
	uint64_t category_bits = 1;
	uint64_t mask_bits = 1;
	int32_t group_index = 0;
	bool apply(Object *p_server, RID p_object) const;
	bool capture(Object *p_server, RID p_object);

protected:
	static void _bind_methods();

public:
	void set_category_bits(uint64_t p_bits);
	uint64_t get_category_bits() const { return category_bits; }
	void set_mask_bits(uint64_t p_bits);
	uint64_t get_mask_bits() const { return mask_bits; }
	void set_category_low(uint32_t p_bits) { set_category_bits((category_bits & 0xffffffff00000000ULL) | p_bits); }
	uint32_t get_category_low() const { return uint32_t(category_bits); }
	void set_category_high(uint32_t p_bits) { set_category_bits((category_bits & 0xffffffffULL) | (uint64_t(p_bits) << 32)); }
	uint32_t get_category_high() const { return uint32_t(category_bits >> 32); }
	void set_mask_low(uint32_t p_bits) { set_mask_bits((mask_bits & 0xffffffff00000000ULL) | p_bits); }
	uint32_t get_mask_low() const { return uint32_t(mask_bits); }
	void set_mask_high(uint32_t p_bits) { set_mask_bits((mask_bits & 0xffffffffULL) | (uint64_t(p_bits) << 32)); }
	uint32_t get_mask_high() const { return uint32_t(mask_bits >> 32); }
	void set_group_index(int32_t p_index);
	int32_t get_group_index() const { return group_index; }
	void set_category_bit(int p_layer, bool p_enabled);
	bool get_category_bit(int p_layer) const;
	void set_mask_bit(int p_layer, bool p_enabled);
	bool get_mask_bit(int p_layer) const;
	bool apply_to_object_2d(RID p_object) const;
	bool apply_to_object_3d(RID p_object) const;
	bool capture_from_object_2d(RID p_object);
	bool capture_from_object_3d(RID p_object);
};
