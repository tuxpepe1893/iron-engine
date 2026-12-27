/**************************************************************************/
/*  wheel_joint_3d.cpp                                                    */
/**************************************************************************/
/*                         This file is part of:                          */
/*                             GODOT ENGINE                               */
/*                        https://godotengine.org                         */
/**************************************************************************/
/* Copyright (c) 2014-present Godot Engine contributors (see AUTHORS.md). */
/* Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.                  */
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

#include "wheel_joint_3d.h"

#include "core/object/class_db.h"

String WheelJoint3D::_validate_joint(PhysicsBody3D *p_body_a, PhysicsBody3D *p_body_b) const {
	if (!p_body_a || !p_body_b) {
		return RTR("Assign the chassis to Node A and the wheel to Node B.");
	}
	if (!PhysicsServer3D::get_singleton()->has_method("wheel_joint_make")) {
		return RTR("WheelJoint3D requires the Box3D physics server.");
	}
	if (!get_global_basis().is_rotation() || !p_body_a->get_global_basis().is_rotation() || !p_body_b->get_global_basis().is_rotation()) {
		return RTR("Use unit scale for the joint, the chassis and the wheel. Resize their shapes instead.");
	}
	return String();
}

void WheelJoint3D::_configure_joint(RID p_joint, PhysicsBody3D *p_body_a, PhysicsBody3D *p_body_b) {
	// Box3D uses X for travel and Z for spin. Map travel to scene-local up.
	const Transform3D mount = get_global_transform() * Transform3D(Basis(Vector3(0, 0, 1), Math::PI / 2), Vector3());
	const Transform3D frame_a = p_body_a->get_global_transform().inverse() * mount;
	const Transform3D frame_b = p_body_b->get_global_transform().inverse() * mount;
	const bool made = PhysicsServer3D::get_singleton()->call("wheel_joint_make", p_joint, p_body_a->get_rid(), frame_a, p_body_b->get_rid(), frame_b);
	ERR_FAIL_COND_MSG(!made, "Could not create Box3D wheel joint.");
	_apply_suspension();
	_apply_suspension_limits();
	_apply_spin_motor();
	_apply_steering();
	_apply_steering_limits();
}

void WheelJoint3D::_apply_suspension() {
	if (is_configured()) {
		PhysicsServer3D::get_singleton()->call("wheel_joint_set_suspension", get_rid(), suspension_enabled, suspension_hertz, suspension_damping_ratio);
	}
}

void WheelJoint3D::set_suspension_enabled(bool p_value) {
	if (suspension_enabled == p_value) {
		return;
	}
	suspension_enabled = p_value;
	_apply_suspension();
	update_gizmos();
}

void WheelJoint3D::set_suspension_hertz(real_t p_value) {
	ERR_FAIL_COND(!Math::is_finite(p_value) || p_value < 0);
	if (suspension_hertz == p_value) {
		return;
	}
	suspension_hertz = p_value;
	_apply_suspension();
	update_gizmos();
}

void WheelJoint3D::set_suspension_damping_ratio(real_t p_value) {
	ERR_FAIL_COND(!Math::is_finite(p_value) || p_value < 0);
	if (suspension_damping_ratio == p_value) {
		return;
	}
	suspension_damping_ratio = p_value;
	_apply_suspension();
	update_gizmos();
}

void WheelJoint3D::_apply_suspension_limits() {
	if (is_configured()) {
		PhysicsServer3D::get_singleton()->call("wheel_joint_set_suspension_limits", get_rid(), suspension_limits_enabled, suspension_limits_range.x, suspension_limits_range.y);
	}
}

void WheelJoint3D::set_suspension_limits_enabled(bool p_value) {
	if (suspension_limits_enabled == p_value) {
		return;
	}
	suspension_limits_enabled = p_value;
	_apply_suspension_limits();
	update_gizmos();
}

void WheelJoint3D::set_suspension_limits_range(const Vector2 &p_value) {
	ERR_FAIL_COND(!p_value.is_finite() || p_value.x > p_value.y);
	if (suspension_limits_range == p_value) {
		return;
	}
	suspension_limits_range = p_value;
	_apply_suspension_limits();
	update_gizmos();
}

void WheelJoint3D::_apply_spin_motor() {
	if (is_configured()) {
		PhysicsServer3D::get_singleton()->call("wheel_joint_set_spin_motor", get_rid(), spin_motor_enabled, spin_motor_speed, spin_motor_max_torque);
	}
}

void WheelJoint3D::set_spin_motor_enabled(bool p_value) {
	if (spin_motor_enabled == p_value) {
		return;
	}
	spin_motor_enabled = p_value;
	_apply_spin_motor();
	update_gizmos();
}

void WheelJoint3D::set_spin_motor_speed(real_t p_value) {
	ERR_FAIL_COND(!Math::is_finite(p_value));
	if (spin_motor_speed == p_value) {
		return;
	}
	spin_motor_speed = p_value;
	_apply_spin_motor();
	update_gizmos();
}

void WheelJoint3D::set_spin_motor_max_torque(real_t p_value) {
	ERR_FAIL_COND(!Math::is_finite(p_value) || p_value < 0);
	if (spin_motor_max_torque == p_value) {
		return;
	}
	spin_motor_max_torque = p_value;
	_apply_spin_motor();
	update_gizmos();
}

void WheelJoint3D::_apply_steering() {
	if (is_configured()) {
		PhysicsServer3D::get_singleton()->call("wheel_joint_set_steering", get_rid(), steering_enabled, steering_target_angle, steering_hertz, steering_damping_ratio, steering_max_torque);
	}
}

void WheelJoint3D::set_steering_enabled(bool p_value) {
	if (steering_enabled == p_value) {
		return;
	}
	steering_enabled = p_value;
	_apply_steering();
	update_gizmos();
}

void WheelJoint3D::set_steering_target_angle(real_t p_value) {
	ERR_FAIL_COND(!Math::is_finite(p_value));
	if (steering_target_angle == p_value) {
		return;
	}
	steering_target_angle = p_value;
	_apply_steering();
	update_gizmos();
}

void WheelJoint3D::set_steering_hertz(real_t p_value) {
	ERR_FAIL_COND(!Math::is_finite(p_value) || p_value < 0);
	if (steering_hertz == p_value) {
		return;
	}
	steering_hertz = p_value;
	_apply_steering();
	update_gizmos();
}

void WheelJoint3D::set_steering_damping_ratio(real_t p_value) {
	ERR_FAIL_COND(!Math::is_finite(p_value) || p_value < 0);
	if (steering_damping_ratio == p_value) {
		return;
	}
	steering_damping_ratio = p_value;
	_apply_steering();
	update_gizmos();
}

void WheelJoint3D::set_steering_max_torque(real_t p_value) {
	ERR_FAIL_COND(!Math::is_finite(p_value) || p_value < 0);
	if (steering_max_torque == p_value) {
		return;
	}
	steering_max_torque = p_value;
	_apply_steering();
	update_gizmos();
}

void WheelJoint3D::_apply_steering_limits() {
	if (is_configured()) {
		PhysicsServer3D::get_singleton()->call("wheel_joint_set_steering_limits", get_rid(), steering_limits_enabled, steering_limits_range.x, steering_limits_range.y);
	}
}

void WheelJoint3D::set_steering_limits_enabled(bool p_value) {
	if (steering_limits_enabled == p_value) {
		return;
	}
	steering_limits_enabled = p_value;
	_apply_steering_limits();
	update_gizmos();
}

void WheelJoint3D::set_steering_limits_range(const Vector2 &p_value) {
	ERR_FAIL_COND(!p_value.is_finite() || p_value.x > p_value.y);
	if (steering_limits_range == p_value) {
		return;
	}
	steering_limits_range = p_value;
	_apply_steering_limits();
	update_gizmos();
}

void WheelJoint3D::_bind_methods() {
	ADD_GROUP("Suspension", "suspension_");
	ClassDB::bind_method(D_METHOD("set_suspension_enabled", "value"), &WheelJoint3D::set_suspension_enabled);
	ClassDB::bind_method(D_METHOD("get_suspension_enabled"), &WheelJoint3D::get_suspension_enabled);
	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "suspension_enabled"), "set_suspension_enabled", "get_suspension_enabled");
	ClassDB::bind_method(D_METHOD("set_suspension_hertz", "value"), &WheelJoint3D::set_suspension_hertz);
	ClassDB::bind_method(D_METHOD("get_suspension_hertz"), &WheelJoint3D::get_suspension_hertz);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "suspension_hertz", PROPERTY_HINT_RANGE, "0,60,0.01,or_greater,suffix:Hz"), "set_suspension_hertz", "get_suspension_hertz");
	ClassDB::bind_method(D_METHOD("set_suspension_damping_ratio", "value"), &WheelJoint3D::set_suspension_damping_ratio);
	ClassDB::bind_method(D_METHOD("get_suspension_damping_ratio"), &WheelJoint3D::get_suspension_damping_ratio);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "suspension_damping_ratio", PROPERTY_HINT_RANGE, "0,2,0.01,or_greater"), "set_suspension_damping_ratio", "get_suspension_damping_ratio");

	ADD_GROUP("Suspension Limits", "suspension_limits_");
	ClassDB::bind_method(D_METHOD("set_suspension_limits_enabled", "value"), &WheelJoint3D::set_suspension_limits_enabled);
	ClassDB::bind_method(D_METHOD("get_suspension_limits_enabled"), &WheelJoint3D::get_suspension_limits_enabled);
	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "suspension_limits_enabled"), "set_suspension_limits_enabled", "get_suspension_limits_enabled");
	ClassDB::bind_method(D_METHOD("set_suspension_limits_range", "value"), &WheelJoint3D::set_suspension_limits_range);
	ClassDB::bind_method(D_METHOD("get_suspension_limits_range"), &WheelJoint3D::get_suspension_limits_range);
	ADD_PROPERTY(PropertyInfo(Variant::VECTOR2, "suspension_limits_range"), "set_suspension_limits_range", "get_suspension_limits_range");

	ADD_GROUP("Spin Motor", "spin_motor_");
	ClassDB::bind_method(D_METHOD("set_spin_motor_enabled", "value"), &WheelJoint3D::set_spin_motor_enabled);
	ClassDB::bind_method(D_METHOD("get_spin_motor_enabled"), &WheelJoint3D::get_spin_motor_enabled);
	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "spin_motor_enabled"), "set_spin_motor_enabled", "get_spin_motor_enabled");
	ClassDB::bind_method(D_METHOD("set_spin_motor_speed", "value"), &WheelJoint3D::set_spin_motor_speed);
	ClassDB::bind_method(D_METHOD("get_spin_motor_speed"), &WheelJoint3D::get_spin_motor_speed);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "spin_motor_speed", PROPERTY_HINT_RANGE, "-200,200,0.01,or_less,or_greater,suffix:rad/s"), "set_spin_motor_speed", "get_spin_motor_speed");
	ClassDB::bind_method(D_METHOD("set_spin_motor_max_torque", "value"), &WheelJoint3D::set_spin_motor_max_torque);
	ClassDB::bind_method(D_METHOD("get_spin_motor_max_torque"), &WheelJoint3D::get_spin_motor_max_torque);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "spin_motor_max_torque", PROPERTY_HINT_RANGE, "0,1000,0.01,or_greater,suffix:N·m"), "set_spin_motor_max_torque", "get_spin_motor_max_torque");

	ADD_GROUP("Steering", "steering_");
	ClassDB::bind_method(D_METHOD("set_steering_enabled", "value"), &WheelJoint3D::set_steering_enabled);
	ClassDB::bind_method(D_METHOD("get_steering_enabled"), &WheelJoint3D::get_steering_enabled);
	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "steering_enabled"), "set_steering_enabled", "get_steering_enabled");
	ClassDB::bind_method(D_METHOD("set_steering_target_angle", "value"), &WheelJoint3D::set_steering_target_angle);
	ClassDB::bind_method(D_METHOD("get_steering_target_angle"), &WheelJoint3D::get_steering_target_angle);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "steering_target_angle", PROPERTY_HINT_RANGE, "-180,180,0.1,radians_as_degrees"), "set_steering_target_angle", "get_steering_target_angle");
	ClassDB::bind_method(D_METHOD("set_steering_hertz", "value"), &WheelJoint3D::set_steering_hertz);
	ClassDB::bind_method(D_METHOD("get_steering_hertz"), &WheelJoint3D::get_steering_hertz);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "steering_hertz", PROPERTY_HINT_RANGE, "0,60,0.01,or_greater,suffix:Hz"), "set_steering_hertz", "get_steering_hertz");
	ClassDB::bind_method(D_METHOD("set_steering_damping_ratio", "value"), &WheelJoint3D::set_steering_damping_ratio);
	ClassDB::bind_method(D_METHOD("get_steering_damping_ratio"), &WheelJoint3D::get_steering_damping_ratio);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "steering_damping_ratio", PROPERTY_HINT_RANGE, "0,2,0.01,or_greater"), "set_steering_damping_ratio", "get_steering_damping_ratio");
	ClassDB::bind_method(D_METHOD("set_steering_max_torque", "value"), &WheelJoint3D::set_steering_max_torque);
	ClassDB::bind_method(D_METHOD("get_steering_max_torque"), &WheelJoint3D::get_steering_max_torque);
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "steering_max_torque", PROPERTY_HINT_RANGE, "0,1000,0.01,or_greater,suffix:N·m"), "set_steering_max_torque", "get_steering_max_torque");

	ADD_GROUP("Steering Limits", "steering_limits_");
	ClassDB::bind_method(D_METHOD("set_steering_limits_enabled", "value"), &WheelJoint3D::set_steering_limits_enabled);
	ClassDB::bind_method(D_METHOD("get_steering_limits_enabled"), &WheelJoint3D::get_steering_limits_enabled);
	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "steering_limits_enabled"), "set_steering_limits_enabled", "get_steering_limits_enabled");
	ClassDB::bind_method(D_METHOD("set_steering_limits_range", "value"), &WheelJoint3D::set_steering_limits_range);
	ClassDB::bind_method(D_METHOD("get_steering_limits_range"), &WheelJoint3D::get_steering_limits_range);
	ADD_PROPERTY(PropertyInfo(Variant::VECTOR2, "steering_limits_range"), "set_steering_limits_range", "get_steering_limits_range");
}
