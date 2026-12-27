/**************************************************************************/
/*  box3d_world_settings.cpp                                              */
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

#include "box3d_world_settings.h"

#include "core/config/project_settings.h"
#include "core/object/class_db.h"
#include "servers/physics_3d/physics_server_3d.h"

Box3DWorldSettings::Box3DWorldSettings() {
	ProjectSettings *settings = ProjectSettings::get_singleton();
	if (settings) {
		set_linear_sleep_threshold(settings->get_setting("physics/3d/sleep_threshold_linear", 0.1));
		set_angular_sleep_threshold(settings->get_setting("physics/3d/sleep_threshold_angular", Math::deg_to_rad(8.0)));
		set_allowed_penetration(settings->get_setting("physics/3d/solver/contact_max_allowed_penetration", 0.01));
		set_contact_default_bias(settings->get_setting("physics/3d/solver/default_contact_bias", 0.8));
		set_contact_max_separation(settings->get_setting("physics/3d/solver/contact_max_separation", 0.05));
		set_contact_recycle_radius(settings->get_setting("physics/3d/solver/contact_recycle_radius", 0.01));
		set_time_to_sleep(settings->get_setting("physics/3d/time_before_sleep", 0.5));
	}
}

void Box3DWorldSettings::_bind_methods() {
	ClassDB::bind_method(D_METHOD("set_allowed_penetration", "value"), &Box3DWorldSettings::set_allowed_penetration);
	ClassDB::bind_method(D_METHOD("get_allowed_penetration"), &Box3DWorldSettings::get_allowed_penetration);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "allowed_penetration", PROPERTY_HINT_RANGE, "0,10,0.001,or_greater"), "set_allowed_penetration", "get_allowed_penetration");
	ClassDB::bind_method(D_METHOD("set_contact_default_bias", "value"), &Box3DWorldSettings::set_contact_default_bias);
	ClassDB::bind_method(D_METHOD("get_contact_default_bias"), &Box3DWorldSettings::get_contact_default_bias);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "contact_default_bias", PROPERTY_HINT_RANGE, "0,1,0.001"), "set_contact_default_bias", "get_contact_default_bias");
	ClassDB::bind_method(D_METHOD("set_contact_max_separation", "value"), &Box3DWorldSettings::set_contact_max_separation);
	ClassDB::bind_method(D_METHOD("get_contact_max_separation"), &Box3DWorldSettings::get_contact_max_separation);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "contact_max_separation", PROPERTY_HINT_RANGE, "0,0.1,0.001,or_greater,suffix:m"), "set_contact_max_separation", "get_contact_max_separation");
	ClassDB::bind_method(D_METHOD("set_contact_recycle_radius", "value"), &Box3DWorldSettings::set_contact_recycle_radius);
	ClassDB::bind_method(D_METHOD("get_contact_recycle_radius"), &Box3DWorldSettings::get_contact_recycle_radius);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "contact_recycle_radius", PROPERTY_HINT_RANGE, "0,0.1,0.001,or_greater,suffix:m"), "set_contact_recycle_radius", "get_contact_recycle_radius");
	ClassDB::bind_method(D_METHOD("set_linear_sleep_threshold", "value"), &Box3DWorldSettings::set_linear_sleep_threshold);
	ClassDB::bind_method(D_METHOD("get_linear_sleep_threshold"), &Box3DWorldSettings::get_linear_sleep_threshold);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "linear_sleep_threshold", PROPERTY_HINT_RANGE, "0,100,0.001,or_greater"), "set_linear_sleep_threshold", "get_linear_sleep_threshold");
	ClassDB::bind_method(D_METHOD("set_angular_sleep_threshold", "value"), &Box3DWorldSettings::set_angular_sleep_threshold);
	ClassDB::bind_method(D_METHOD("get_angular_sleep_threshold"), &Box3DWorldSettings::get_angular_sleep_threshold);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "angular_sleep_threshold", PROPERTY_HINT_RANGE, "0,90,0.1,radians_as_degrees,or_greater"), "set_angular_sleep_threshold", "get_angular_sleep_threshold");
	ClassDB::bind_method(D_METHOD("set_time_to_sleep", "value"), &Box3DWorldSettings::set_time_to_sleep);
	ClassDB::bind_method(D_METHOD("get_time_to_sleep"), &Box3DWorldSettings::get_time_to_sleep);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "time_to_sleep", PROPERTY_HINT_RANGE, "0,5,0.01,or_greater,suffix:s"), "set_time_to_sleep", "get_time_to_sleep");
	ClassDB::bind_method(D_METHOD("apply_to_space", "space"), &Box3DWorldSettings::apply_to_space);
	ClassDB::bind_method(D_METHOD("capture_from_space", "space"), &Box3DWorldSettings::capture_from_space);
	ClassDB::bind_method(D_METHOD("set_sleeping_enabled", "value"), &Box3DWorldSettings::set_sleeping_enabled);
	ClassDB::bind_method(D_METHOD("get_sleeping_enabled"), &Box3DWorldSettings::get_sleeping_enabled);
	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "sleeping_enabled"), "set_sleeping_enabled", "get_sleeping_enabled");
	ClassDB::bind_method(D_METHOD("set_continuous_enabled", "value"), &Box3DWorldSettings::set_continuous_enabled);
	ClassDB::bind_method(D_METHOD("get_continuous_enabled"), &Box3DWorldSettings::get_continuous_enabled);
	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "continuous_enabled"), "set_continuous_enabled", "get_continuous_enabled");
	ClassDB::bind_method(D_METHOD("set_warm_starting_enabled", "value"), &Box3DWorldSettings::set_warm_starting_enabled);
	ClassDB::bind_method(D_METHOD("get_warm_starting_enabled"), &Box3DWorldSettings::get_warm_starting_enabled);
	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "warm_starting_enabled"), "set_warm_starting_enabled", "get_warm_starting_enabled");
	ClassDB::bind_method(D_METHOD("set_substeps", "value"), &Box3DWorldSettings::set_substeps);
	ClassDB::bind_method(D_METHOD("get_substeps"), &Box3DWorldSettings::get_substeps);
	ADD_PROPERTY(PropertyInfo(Variant::INT, "substeps", PROPERTY_HINT_RANGE, "1,64,1"), "set_substeps", "get_substeps");
	ClassDB::bind_method(D_METHOD("set_maximum_linear_speed", "value"), &Box3DWorldSettings::set_maximum_linear_speed);
	ClassDB::bind_method(D_METHOD("get_maximum_linear_speed"), &Box3DWorldSettings::get_maximum_linear_speed);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "maximum_linear_speed", PROPERTY_HINT_RANGE, "0,100000,0.01,or_greater"), "set_maximum_linear_speed", "get_maximum_linear_speed");
	ClassDB::bind_method(D_METHOD("set_restitution_threshold", "value"), &Box3DWorldSettings::set_restitution_threshold);
	ClassDB::bind_method(D_METHOD("get_restitution_threshold"), &Box3DWorldSettings::get_restitution_threshold);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "restitution_threshold", PROPERTY_HINT_RANGE, "0,100000,0.01,or_greater"), "set_restitution_threshold", "get_restitution_threshold");
	ClassDB::bind_method(D_METHOD("set_hit_event_threshold", "value"), &Box3DWorldSettings::set_hit_event_threshold);
	ClassDB::bind_method(D_METHOD("get_hit_event_threshold"), &Box3DWorldSettings::get_hit_event_threshold);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "hit_event_threshold", PROPERTY_HINT_RANGE, "0,100000,0.01,or_greater"), "set_hit_event_threshold", "get_hit_event_threshold");
	ClassDB::bind_method(D_METHOD("set_contact_hertz", "value"), &Box3DWorldSettings::set_contact_hertz);
	ClassDB::bind_method(D_METHOD("get_contact_hertz"), &Box3DWorldSettings::get_contact_hertz);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "contact_hertz", PROPERTY_HINT_RANGE, "0,100000,0.01,or_greater"), "set_contact_hertz", "get_contact_hertz");
	ClassDB::bind_method(D_METHOD("set_contact_damping_ratio", "value"), &Box3DWorldSettings::set_contact_damping_ratio);
	ClassDB::bind_method(D_METHOD("get_contact_damping_ratio"), &Box3DWorldSettings::get_contact_damping_ratio);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "contact_damping_ratio", PROPERTY_HINT_RANGE, "0,100000,0.01,or_greater"), "set_contact_damping_ratio", "get_contact_damping_ratio");
	ClassDB::bind_method(D_METHOD("set_contact_push_speed", "value"), &Box3DWorldSettings::set_contact_push_speed);
	ClassDB::bind_method(D_METHOD("get_contact_push_speed"), &Box3DWorldSettings::get_contact_push_speed);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "contact_push_speed", PROPERTY_HINT_RANGE, "0,100000,0.01,or_greater"), "set_contact_push_speed", "get_contact_push_speed");
}

bool Box3DWorldSettings::apply_to_space(RID p_space) const {
	PhysicsServer3D *server = PhysicsServer3D::get_singleton();
	ERR_FAIL_NULL_V(server, false);
	ERR_FAIL_COND_V(!server->has_method("space_is_mutable"), false);
	if (!bool(server->call("space_is_mutable", p_space))) {
		return false;
	}
	if (!bool(server->call("space_set_sleep_thresholds", p_space, linear_sleep_threshold, angular_sleep_threshold))) {
		return false;
	}
	if (!bool(server->call("space_set_time_to_sleep", p_space, time_to_sleep))) {
		return false;
	}
	if (!bool(server->call("space_set_allowed_penetration", p_space, allowed_penetration))) {
		return false;
	}
	server->space_set_param(p_space, PS3DE::SPACE_PARAM_CONTACT_DEFAULT_BIAS, contact_default_bias);
	server->space_set_param(p_space, PS3DE::SPACE_PARAM_CONTACT_MAX_SEPARATION, contact_max_separation);
	server->space_set_param(p_space, PS3DE::SPACE_PARAM_CONTACT_RECYCLE_RADIUS, contact_recycle_radius);
	server->call("space_enable_sleeping", p_space, sleeping_enabled);
	server->call("space_enable_continuous", p_space, continuous_enabled);
	server->call("space_enable_warm_starting", p_space, warm_starting_enabled);
	server->call("space_set_substeps", p_space, substeps);
	server->call("space_set_maximum_linear_speed", p_space, maximum_linear_speed);
	server->call("space_set_restitution_threshold", p_space, restitution_threshold);
	server->call("space_set_hit_event_threshold", p_space, hit_event_threshold);
	server->call("space_set_contact_tuning", p_space, Vector3(contact_hertz, contact_damping_ratio, contact_push_speed));
	return true;
}

bool Box3DWorldSettings::capture_from_space(RID p_space) {
	PhysicsServer3D *server = PhysicsServer3D::get_singleton();
	ERR_FAIL_NULL_V(server, false);
	ERR_FAIL_COND_V(!server->has_method("space_is_mutable"), false);
	if (!bool(server->call("space_is_mutable", p_space))) {
		return false;
	}
	const real_t penetration = server->call("space_get_allowed_penetration", p_space);
	if (penetration < 0) {
		return false;
	}
	const real_t delay = server->call("space_get_time_to_sleep", p_space);
	if (delay < 0) {
		return false;
	}
	const Vector2 thresholds = server->call("space_get_sleep_thresholds", p_space);
	if (thresholds.x < 0 || thresholds.y < 0) {
		return false;
	}
	linear_sleep_threshold = thresholds.x;
	angular_sleep_threshold = thresholds.y;
	time_to_sleep = delay;
	allowed_penetration = penetration;
	contact_default_bias = server->space_get_param(p_space, PS3DE::SPACE_PARAM_CONTACT_DEFAULT_BIAS);
	contact_max_separation = server->space_get_param(p_space, PS3DE::SPACE_PARAM_CONTACT_MAX_SEPARATION);
	contact_recycle_radius = server->space_get_param(p_space, PS3DE::SPACE_PARAM_CONTACT_RECYCLE_RADIUS);
	sleeping_enabled = server->call("space_is_sleeping_enabled", p_space);
	continuous_enabled = server->call("space_is_continuous_enabled", p_space);
	warm_starting_enabled = server->call("space_is_warm_starting_enabled", p_space);
	substeps = server->call("space_get_substeps", p_space);
	maximum_linear_speed = server->call("space_get_maximum_linear_speed", p_space);
	restitution_threshold = server->call("space_get_restitution_threshold", p_space);
	hit_event_threshold = server->call("space_get_hit_event_threshold", p_space);
	const Vector3 contact = server->call("space_get_contact_tuning", p_space);
	contact_hertz = contact.x;
	contact_damping_ratio = contact.y;
	contact_push_speed = contact.z;
	emit_changed();
	return true;
}
