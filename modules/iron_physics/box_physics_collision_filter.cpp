/**************************************************************************/
/*  box_physics_collision_filter.cpp                                      */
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

#include "box_physics_collision_filter.h"

#include "core/object/class_db.h"
#include "servers/physics_2d/physics_server_2d.h"
#include "servers/physics_3d/physics_server_3d.h"

void BoxPhysicsCollisionFilter::_bind_methods() {
	ClassDB::bind_method(D_METHOD("set_category_bits", "bits"), &BoxPhysicsCollisionFilter::set_category_bits);
	ClassDB::bind_method(D_METHOD("get_category_bits"), &BoxPhysicsCollisionFilter::get_category_bits);
	ClassDB::bind_method(D_METHOD("set_mask_bits", "bits"), &BoxPhysicsCollisionFilter::set_mask_bits);
	ClassDB::bind_method(D_METHOD("get_mask_bits"), &BoxPhysicsCollisionFilter::get_mask_bits);
	ClassDB::bind_method(D_METHOD("set_category_low", "bits"), &BoxPhysicsCollisionFilter::set_category_low);
	ClassDB::bind_method(D_METHOD("get_category_low"), &BoxPhysicsCollisionFilter::get_category_low);
	ClassDB::bind_method(D_METHOD("set_category_high", "bits"), &BoxPhysicsCollisionFilter::set_category_high);
	ClassDB::bind_method(D_METHOD("get_category_high"), &BoxPhysicsCollisionFilter::get_category_high);
	ClassDB::bind_method(D_METHOD("set_mask_low", "bits"), &BoxPhysicsCollisionFilter::set_mask_low);
	ClassDB::bind_method(D_METHOD("get_mask_low"), &BoxPhysicsCollisionFilter::get_mask_low);
	ClassDB::bind_method(D_METHOD("set_mask_high", "bits"), &BoxPhysicsCollisionFilter::set_mask_high);
	ClassDB::bind_method(D_METHOD("get_mask_high"), &BoxPhysicsCollisionFilter::get_mask_high);
	ClassDB::bind_method(D_METHOD("set_group_index", "index"), &BoxPhysicsCollisionFilter::set_group_index);
	ClassDB::bind_method(D_METHOD("get_group_index"), &BoxPhysicsCollisionFilter::get_group_index);
	ClassDB::bind_method(D_METHOD("set_category_bit", "layer", "enabled"), &BoxPhysicsCollisionFilter::set_category_bit);
	ClassDB::bind_method(D_METHOD("get_category_bit", "layer"), &BoxPhysicsCollisionFilter::get_category_bit);
	ClassDB::bind_method(D_METHOD("set_mask_bit", "layer", "enabled"), &BoxPhysicsCollisionFilter::set_mask_bit);
	ClassDB::bind_method(D_METHOD("get_mask_bit", "layer"), &BoxPhysicsCollisionFilter::get_mask_bit);
	ClassDB::bind_method(D_METHOD("apply_to_object_2d", "object"), &BoxPhysicsCollisionFilter::apply_to_object_2d);
	ClassDB::bind_method(D_METHOD("apply_to_object_3d", "object"), &BoxPhysicsCollisionFilter::apply_to_object_3d);
	ClassDB::bind_method(D_METHOD("capture_from_object_2d", "object"), &BoxPhysicsCollisionFilter::capture_from_object_2d);
	ClassDB::bind_method(D_METHOD("capture_from_object_3d", "object"), &BoxPhysicsCollisionFilter::capture_from_object_3d);

	// EditorPropertyFlags is 32-bit. Two independent fields expose all 64 bits
	// without truncation, signed decimal values, or shifts beyond its width.
	const String low = "1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,31,32";
	const String high = "33,34,35,36,37,38,39,40,41,42,43,44,45,46,47,48,49,50,51,52,53,54,55,56,57,58,59,60,61,62,63,64";
	ADD_PROPERTY(PropertyInfo(Variant::INT, "category_low", PROPERTY_HINT_FLAGS, low), "set_category_low", "get_category_low");
	ADD_PROPERTY(PropertyInfo(Variant::INT, "category_high", PROPERTY_HINT_FLAGS, high), "set_category_high", "get_category_high");
	ADD_PROPERTY(PropertyInfo(Variant::INT, "mask_low", PROPERTY_HINT_FLAGS, low), "set_mask_low", "get_mask_low");
	ADD_PROPERTY(PropertyInfo(Variant::INT, "mask_high", PROPERTY_HINT_FLAGS, high), "set_mask_high", "get_mask_high");
	ADD_PROPERTY(PropertyInfo(Variant::INT, "group_index", PROPERTY_HINT_RANGE, "-2147483648,2147483647,1"), "set_group_index", "get_group_index");
}

void BoxPhysicsCollisionFilter::set_category_bits(uint64_t p_bits) {
	if (category_bits != p_bits) {
		category_bits = p_bits;
		emit_changed();
	}
}

void BoxPhysicsCollisionFilter::set_mask_bits(uint64_t p_bits) {
	if (mask_bits != p_bits) {
		mask_bits = p_bits;
		emit_changed();
	}
}

void BoxPhysicsCollisionFilter::set_group_index(int32_t p_index) {
	if (group_index != p_index) {
		group_index = p_index;
		emit_changed();
	}
}

void BoxPhysicsCollisionFilter::set_category_bit(int p_layer, bool p_enabled) {
	ERR_FAIL_COND(p_layer < 1 || p_layer > 64);
	const uint64_t bit = uint64_t(1) << (p_layer - 1);
	set_category_bits(p_enabled ? category_bits | bit : category_bits & ~bit);
}

bool BoxPhysicsCollisionFilter::get_category_bit(int p_layer) const {
	ERR_FAIL_COND_V(p_layer < 1 || p_layer > 64, false);
	return (category_bits & (uint64_t(1) << (p_layer - 1))) != 0;
}

void BoxPhysicsCollisionFilter::set_mask_bit(int p_layer, bool p_enabled) {
	ERR_FAIL_COND(p_layer < 1 || p_layer > 64);
	const uint64_t bit = uint64_t(1) << (p_layer - 1);
	set_mask_bits(p_enabled ? mask_bits | bit : mask_bits & ~bit);
}

bool BoxPhysicsCollisionFilter::get_mask_bit(int p_layer) const {
	ERR_FAIL_COND_V(p_layer < 1 || p_layer > 64, false);
	return (mask_bits & (uint64_t(1) << (p_layer - 1))) != 0;
}

bool BoxPhysicsCollisionFilter::apply(Object *p_server, RID p_object) const {
	if (!p_server || !p_server->has_method("object_set_collision_filter")) {
		return false;
	}
	return p_server->call("object_set_collision_filter", p_object, category_bits, mask_bits, group_index);
}

bool BoxPhysicsCollisionFilter::capture(Object *p_server, RID p_object) {
	if (!p_server || !p_server->has_method("object_get_collision_filter")) {
		return false;
	}
	const Dictionary filter = p_server->call("object_get_collision_filter", p_object);
	if (filter.is_empty()) {
		return false;
	}
	const uint64_t category = filter["category"];
	const uint64_t mask = filter["mask"];
	const int32_t group = filter["group"];
	if (category_bits != category || mask_bits != mask || group_index != group) {
		category_bits = category;
		mask_bits = mask;
		group_index = group;
		emit_changed();
	}
	return true;
}

bool BoxPhysicsCollisionFilter::apply_to_object_2d(RID p_object) const {
	return apply(PhysicsServer2D::get_singleton(), p_object);
}
bool BoxPhysicsCollisionFilter::apply_to_object_3d(RID p_object) const {
	return apply(PhysicsServer3D::get_singleton(), p_object);
}
bool BoxPhysicsCollisionFilter::capture_from_object_2d(RID p_object) {
	return capture(PhysicsServer2D::get_singleton(), p_object);
}
bool BoxPhysicsCollisionFilter::capture_from_object_3d(RID p_object) {
	return capture(PhysicsServer3D::get_singleton(), p_object);
}
