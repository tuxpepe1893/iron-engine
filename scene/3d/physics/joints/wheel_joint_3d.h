/**************************************************************************/
/*  wheel_joint_3d.h                                                      */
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

#pragma once

#include "joint_3d.h"

class WheelJoint3D : public Joint3D {
	GDCLASS(WheelJoint3D, Joint3D);

	bool suspension_enabled = true;
	real_t suspension_hertz = 4.0;
	real_t suspension_damping_ratio = 0.8;

	bool suspension_limits_enabled = true;
	Vector2 suspension_limits_range = Vector2(-0.2, 0.2);

	bool spin_motor_enabled = false;
	real_t spin_motor_speed = 0.0;
	real_t spin_motor_max_torque = 30.0;

	bool steering_enabled = false;
	real_t steering_target_angle = 0.0;
	real_t steering_hertz = 5.0;
	real_t steering_damping_ratio = 0.9;
	real_t steering_max_torque = 60.0;

	bool steering_limits_enabled = true;
	Vector2 steering_limits_range = Vector2(-0.5, 0.5);

	void _apply_suspension();
	void _apply_suspension_limits();
	void _apply_spin_motor();
	void _apply_steering();
	void _apply_steering_limits();

protected:
	static void _bind_methods();
	String _validate_joint(PhysicsBody3D *p_body_a, PhysicsBody3D *p_body_b) const override;
	void _configure_joint(RID p_joint, PhysicsBody3D *p_body_a, PhysicsBody3D *p_body_b) override;

public:
	void set_suspension_enabled(bool p_value);
	bool get_suspension_enabled() const { return suspension_enabled; }
	void set_suspension_hertz(real_t p_value);
	real_t get_suspension_hertz() const { return suspension_hertz; }
	void set_suspension_damping_ratio(real_t p_value);
	real_t get_suspension_damping_ratio() const { return suspension_damping_ratio; }

	void set_suspension_limits_enabled(bool p_value);
	bool get_suspension_limits_enabled() const { return suspension_limits_enabled; }
	void set_suspension_limits_range(const Vector2 &p_value);
	Vector2 get_suspension_limits_range() const { return suspension_limits_range; }

	void set_spin_motor_enabled(bool p_value);
	bool get_spin_motor_enabled() const { return spin_motor_enabled; }
	void set_spin_motor_speed(real_t p_value);
	real_t get_spin_motor_speed() const { return spin_motor_speed; }
	void set_spin_motor_max_torque(real_t p_value);
	real_t get_spin_motor_max_torque() const { return spin_motor_max_torque; }

	void set_steering_enabled(bool p_value);
	bool get_steering_enabled() const { return steering_enabled; }
	void set_steering_target_angle(real_t p_value);
	real_t get_steering_target_angle() const { return steering_target_angle; }
	void set_steering_hertz(real_t p_value);
	real_t get_steering_hertz() const { return steering_hertz; }
	void set_steering_damping_ratio(real_t p_value);
	real_t get_steering_damping_ratio() const { return steering_damping_ratio; }
	void set_steering_max_torque(real_t p_value);
	real_t get_steering_max_torque() const { return steering_max_torque; }

	void set_steering_limits_enabled(bool p_value);
	bool get_steering_limits_enabled() const { return steering_limits_enabled; }
	void set_steering_limits_range(const Vector2 &p_value);
	Vector2 get_steering_limits_range() const { return steering_limits_range; }
};
