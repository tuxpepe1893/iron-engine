/**************************************************************************/
/*  box3d_body_sleep_settings.cpp                                         */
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

#include "box3d_body_sleep_settings.h"

#include "core/config/project_settings.h"
#include "core/object/class_db.h"
#include "servers/physics_3d/physics_server_3d.h"

Box3DBodySleepSettings::Box3DBodySleepSettings() {
}

void Box3DBodySleepSettings::_bind_methods() {
	ClassDB::bind_method(D_METHOD("apply_to_body", "body"), &Box3DBodySleepSettings::apply_to_body);
	ClassDB::bind_method(D_METHOD("capture_from_body", "body"), &Box3DBodySleepSettings::capture_from_body);
	ClassDB::bind_method(D_METHOD("set_use_world_thresholds", "value"), &Box3DBodySleepSettings::set_use_world_thresholds);
	ClassDB::bind_method(D_METHOD("get_use_world_thresholds"), &Box3DBodySleepSettings::get_use_world_thresholds);
	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "use_world_thresholds"), "set_use_world_thresholds", "get_use_world_thresholds");
	ClassDB::bind_method(D_METHOD("set_can_sleep", "value"), &Box3DBodySleepSettings::set_can_sleep);
	ClassDB::bind_method(D_METHOD("get_can_sleep"), &Box3DBodySleepSettings::get_can_sleep);
	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "can_sleep"), "set_can_sleep", "get_can_sleep");
	ClassDB::bind_method(D_METHOD("set_native_threshold", "value"), &Box3DBodySleepSettings::set_native_threshold);
	ClassDB::bind_method(D_METHOD("get_native_threshold"), &Box3DBodySleepSettings::get_native_threshold);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "native_threshold", PROPERTY_HINT_RANGE, "0,100,0.001,or_greater,suffix:m/s"), "set_native_threshold", "get_native_threshold");
}

bool Box3DBodySleepSettings::apply_to_body(RID p_body) const {
	PhysicsServer3D *server = PhysicsServer3D::get_singleton();
	ERR_FAIL_NULL_V(server, false);
	if (!bool(server->call("body_set_sleep_threshold", p_body, native_threshold))) {
		return false;
	}
	if (!bool(server->call("body_set_use_world_sleep_thresholds", p_body, use_world_thresholds))) {
		return false;
	}
	server->body_set_state(p_body, PhysicsServer3DEnums::BODY_STATE_CAN_SLEEP, can_sleep);
	return true;
}

bool Box3DBodySleepSettings::capture_from_body(RID p_body) {
	PhysicsServer3D *server = PhysicsServer3D::get_singleton();
	ERR_FAIL_NULL_V(server, false);
	const real_t threshold = server->call("body_get_sleep_threshold", p_body);
	const int mode = server->call("body_get_use_world_sleep_thresholds", p_body);
	if (threshold < 0 || mode < 0) {
		return false;
	}
	native_threshold = threshold;
	set_use_world_thresholds(mode == 1);
	can_sleep = server->body_get_state(p_body, PhysicsServer3DEnums::BODY_STATE_CAN_SLEEP);
	emit_changed();
	return true;
}
