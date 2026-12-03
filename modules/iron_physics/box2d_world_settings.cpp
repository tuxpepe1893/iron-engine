/**************************************************************************/
/*  box2d_world_settings.cpp                                              */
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

#include "box2d_world_settings.h"

#include "core/config/project_settings.h"
#include "core/object/class_db.h"
#include "servers/physics_2d/physics_server_2d.h"

Box2DWorldSettings::Box2DWorldSettings() {
	ProjectSettings *settings = ProjectSettings::get_singleton();
	if (settings) {
		set_linear_sleep_threshold(settings->get_setting("physics/2d/sleep_threshold_linear", 2.0));
		set_angular_sleep_threshold(settings->get_setting("physics/2d/sleep_threshold_angular", Math::deg_to_rad(8.0)));
	}
	if (!settings) {
		return;
	}
	set_allowed_penetration(settings->get_setting("physics/2d/solver/contact_max_allowed_penetration", 0.3));
	set_time_to_sleep(settings->get_setting("physics/2d/time_before_sleep", 0.5));
	const real_t pixels = settings->get_setting("physics/box_2d/pixels_per_meter", 100.0);
	maximum_linear_speed = 400.0 * pixels;
	restitution_threshold = pixels;
	hit_event_threshold = pixels;
	contact_push_speed = 3.0 * pixels;
	substeps = settings->get_setting("physics/box_2d/substeps", 4);
	contact_hertz = settings->get_setting("physics/box_2d/solver/contact_hertz", 30.0);
	contact_damping_ratio = settings->get_setting("physics/box_2d/solver/contact_damping_ratio", 10.0);
	joint_hertz = settings->get_setting("physics/box_2d/solver/joint_hertz", 60.0);
	joint_damping_ratio = settings->get_setting("physics/box_2d/solver/joint_damping_ratio", 2.0);
}

void Box2DWorldSettings::_bind_methods() {
	ClassDB::bind_method(D_METHOD("set_allowed_penetration", "value"), &Box2DWorldSettings::set_allowed_penetration);
	ClassDB::bind_method(D_METHOD("get_allowed_penetration"), &Box2DWorldSettings::get_allowed_penetration);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "allowed_penetration", PROPERTY_HINT_RANGE, "0,10,0.001,or_greater"), "set_allowed_penetration", "get_allowed_penetration");
	ClassDB::bind_method(D_METHOD("set_linear_sleep_threshold", "value"), &Box2DWorldSettings::set_linear_sleep_threshold);
	ClassDB::bind_method(D_METHOD("get_linear_sleep_threshold"), &Box2DWorldSettings::get_linear_sleep_threshold);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "linear_sleep_threshold", PROPERTY_HINT_RANGE, "0,100,0.001,or_greater"), "set_linear_sleep_threshold", "get_linear_sleep_threshold");
	ClassDB::bind_method(D_METHOD("set_angular_sleep_threshold", "value"), &Box2DWorldSettings::set_angular_sleep_threshold);
	ClassDB::bind_method(D_METHOD("get_angular_sleep_threshold"), &Box2DWorldSettings::get_angular_sleep_threshold);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "angular_sleep_threshold", PROPERTY_HINT_RANGE, "0,90,0.1,radians_as_degrees,or_greater"), "set_angular_sleep_threshold", "get_angular_sleep_threshold");
	ClassDB::bind_method(D_METHOD("set_time_to_sleep", "value"), &Box2DWorldSettings::set_time_to_sleep);
	ClassDB::bind_method(D_METHOD("get_time_to_sleep"), &Box2DWorldSettings::get_time_to_sleep);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "time_to_sleep", PROPERTY_HINT_RANGE, "0,5,0.01,or_greater,suffix:s"), "set_time_to_sleep", "get_time_to_sleep");
	ClassDB::bind_method(D_METHOD("apply_to_space", "space"), &Box2DWorldSettings::apply_to_space);
	ClassDB::bind_method(D_METHOD("capture_from_space", "space"), &Box2DWorldSettings::capture_from_space);
	ClassDB::bind_method(D_METHOD("set_sleeping_enabled", "value"), &Box2DWorldSettings::set_sleeping_enabled);
	ClassDB::bind_method(D_METHOD("get_sleeping_enabled"), &Box2DWorldSettings::get_sleeping_enabled);
	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "sleeping_enabled"), "set_sleeping_enabled", "get_sleeping_enabled");
	ClassDB::bind_method(D_METHOD("set_continuous_enabled", "value"), &Box2DWorldSettings::set_continuous_enabled);
	ClassDB::bind_method(D_METHOD("get_continuous_enabled"), &Box2DWorldSettings::get_continuous_enabled);
	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "continuous_enabled"), "set_continuous_enabled", "get_continuous_enabled");
	ClassDB::bind_method(D_METHOD("set_warm_starting_enabled", "value"), &Box2DWorldSettings::set_warm_starting_enabled);
	ClassDB::bind_method(D_METHOD("get_warm_starting_enabled"), &Box2DWorldSettings::get_warm_starting_enabled);
	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "warm_starting_enabled"), "set_warm_starting_enabled", "get_warm_starting_enabled");
	ClassDB::bind_method(D_METHOD("set_substeps", "value"), &Box2DWorldSettings::set_substeps);
	ClassDB::bind_method(D_METHOD("get_substeps"), &Box2DWorldSettings::get_substeps);
	ADD_PROPERTY(PropertyInfo(Variant::INT, "substeps", PROPERTY_HINT_RANGE, "1,64,1"), "set_substeps", "get_substeps");
	ClassDB::bind_method(D_METHOD("set_maximum_linear_speed", "value"), &Box2DWorldSettings::set_maximum_linear_speed);
	ClassDB::bind_method(D_METHOD("get_maximum_linear_speed"), &Box2DWorldSettings::get_maximum_linear_speed);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "maximum_linear_speed", PROPERTY_HINT_RANGE, "0,100000,0.01,or_greater"), "set_maximum_linear_speed", "get_maximum_linear_speed");
	ClassDB::bind_method(D_METHOD("set_restitution_threshold", "value"), &Box2DWorldSettings::set_restitution_threshold);
	ClassDB::bind_method(D_METHOD("get_restitution_threshold"), &Box2DWorldSettings::get_restitution_threshold);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "restitution_threshold", PROPERTY_HINT_RANGE, "0,100000,0.01,or_greater"), "set_restitution_threshold", "get_restitution_threshold");
	ClassDB::bind_method(D_METHOD("set_hit_event_threshold", "value"), &Box2DWorldSettings::set_hit_event_threshold);
	ClassDB::bind_method(D_METHOD("get_hit_event_threshold"), &Box2DWorldSettings::get_hit_event_threshold);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "hit_event_threshold", PROPERTY_HINT_RANGE, "0,100000,0.01,or_greater"), "set_hit_event_threshold", "get_hit_event_threshold");
	ClassDB::bind_method(D_METHOD("set_contact_hertz", "value"), &Box2DWorldSettings::set_contact_hertz);
	ClassDB::bind_method(D_METHOD("get_contact_hertz"), &Box2DWorldSettings::get_contact_hertz);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "contact_hertz", PROPERTY_HINT_RANGE, "0,100000,0.01,or_greater"), "set_contact_hertz", "get_contact_hertz");
	ClassDB::bind_method(D_METHOD("set_contact_damping_ratio", "value"), &Box2DWorldSettings::set_contact_damping_ratio);
	ClassDB::bind_method(D_METHOD("get_contact_damping_ratio"), &Box2DWorldSettings::get_contact_damping_ratio);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "contact_damping_ratio", PROPERTY_HINT_RANGE, "0,100000,0.01,or_greater"), "set_contact_damping_ratio", "get_contact_damping_ratio");
	ClassDB::bind_method(D_METHOD("set_contact_push_speed", "value"), &Box2DWorldSettings::set_contact_push_speed);
	ClassDB::bind_method(D_METHOD("get_contact_push_speed"), &Box2DWorldSettings::get_contact_push_speed);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "contact_push_speed", PROPERTY_HINT_RANGE, "0,100000,0.01,or_greater"), "set_contact_push_speed", "get_contact_push_speed");
	ClassDB::bind_method(D_METHOD("set_joint_hertz", "value"), &Box2DWorldSettings::set_joint_hertz);
	ClassDB::bind_method(D_METHOD("get_joint_hertz"), &Box2DWorldSettings::get_joint_hertz);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "joint_hertz", PROPERTY_HINT_RANGE, "0,100000,0.01,or_greater"), "set_joint_hertz", "get_joint_hertz");
	ClassDB::bind_method(D_METHOD("set_joint_damping_ratio", "value"), &Box2DWorldSettings::set_joint_damping_ratio);
	ClassDB::bind_method(D_METHOD("get_joint_damping_ratio"), &Box2DWorldSettings::get_joint_damping_ratio);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "joint_damping_ratio", PROPERTY_HINT_RANGE, "0,100000,0.01,or_greater"), "set_joint_damping_ratio", "get_joint_damping_ratio");
}

bool Box2DWorldSettings::apply_to_space(RID p_space) const {
	PhysicsServer2D *server = PhysicsServer2D::get_singleton();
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
	server->call("space_enable_sleeping", p_space, sleeping_enabled);
	server->call("space_enable_continuous", p_space, continuous_enabled);
	server->call("space_enable_warm_starting", p_space, warm_starting_enabled);
	server->call("space_set_substeps", p_space, substeps);
	server->call("space_set_maximum_linear_speed", p_space, maximum_linear_speed);
	server->call("space_set_restitution_threshold", p_space, restitution_threshold);
	server->call("space_set_hit_event_threshold", p_space, hit_event_threshold);
	server->call("space_set_contact_tuning", p_space, Vector3(contact_hertz, contact_damping_ratio, contact_push_speed));
	server->call("space_set_joint_tuning", p_space, Vector2(joint_hertz, joint_damping_ratio));
	return true;
}

bool Box2DWorldSettings::capture_from_space(RID p_space) {
	PhysicsServer2D *server = PhysicsServer2D::get_singleton();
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
	const Vector2 joint = server->call("space_get_joint_tuning", p_space);
	joint_hertz = joint.x;
	joint_damping_ratio = joint.y;
	emit_changed();
	return true;
}
