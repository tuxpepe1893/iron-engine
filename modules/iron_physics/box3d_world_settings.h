/**************************************************************************/
/*  box3d_world_settings.h                                                */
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

class Box3DWorldSettings : public Resource {
	GDCLASS(Box3DWorldSettings, Resource);
	real_t linear_sleep_threshold = 0.1;
	real_t angular_sleep_threshold = Math::deg_to_rad(8.0);
	real_t time_to_sleep = 0.5;
	real_t allowed_penetration = 0.01;
	real_t contact_default_bias = 0.8;
	real_t contact_max_separation = 0.05;
	real_t contact_recycle_radius = 0.01;
	bool sleeping_enabled = true;
	bool continuous_enabled = true;
	bool warm_starting_enabled = true;
	int substeps = 4;
	real_t maximum_linear_speed = 400.0;
	real_t restitution_threshold = 1.0;
	real_t hit_event_threshold = 1.0;
	real_t contact_hertz = 30.0;
	real_t contact_damping_ratio = 10.0;
	real_t contact_push_speed = 3.0;

protected:
	static void _bind_methods();

public:
	Box3DWorldSettings();
	bool apply_to_space(RID p_space) const;
	bool capture_from_space(RID p_space);
	void set_linear_sleep_threshold(real_t p_value) {
		ERR_FAIL_COND(!Math::is_finite(p_value) || p_value < 0);
		if (linear_sleep_threshold == p_value) {
			return;
		}
		linear_sleep_threshold = p_value;
		emit_changed();
	}
	real_t get_linear_sleep_threshold() const { return linear_sleep_threshold; }
	void set_angular_sleep_threshold(real_t p_value) {
		ERR_FAIL_COND(!Math::is_finite(p_value) || p_value < 0);
		if (angular_sleep_threshold == p_value) {
			return;
		}
		angular_sleep_threshold = p_value;
		emit_changed();
	}
	real_t get_angular_sleep_threshold() const { return angular_sleep_threshold; }
	void set_allowed_penetration(real_t p_value) {
		ERR_FAIL_COND(!Math::is_finite(p_value) || p_value < 0);
		if (allowed_penetration == p_value) {
			return;
		}
		allowed_penetration = p_value;
		emit_changed();
	}
	real_t get_allowed_penetration() const { return allowed_penetration; }
	void set_contact_default_bias(real_t p_value) {
		ERR_FAIL_COND(!Math::is_finite(p_value) || p_value < 0 || p_value > 1.0);
		if (contact_default_bias == p_value) {
			return;
		}
		contact_default_bias = p_value;
		emit_changed();
	}
	real_t get_contact_default_bias() const { return contact_default_bias; }
	void set_contact_max_separation(real_t p_value) {
		ERR_FAIL_COND(!Math::is_finite(p_value) || p_value < 0 || p_value > std::numeric_limits<float>::max());
		if (contact_max_separation == p_value) {
			return;
		}
		contact_max_separation = p_value;
		emit_changed();
	}
	real_t get_contact_max_separation() const { return contact_max_separation; }
	void set_contact_recycle_radius(real_t p_value) {
		ERR_FAIL_COND(!Math::is_finite(p_value) || p_value < 0 || p_value > std::numeric_limits<float>::max());
		if (contact_recycle_radius == p_value) {
			return;
		}
		contact_recycle_radius = p_value;
		emit_changed();
	}
	real_t get_contact_recycle_radius() const { return contact_recycle_radius; }
	void set_time_to_sleep(real_t p_value) {
		ERR_FAIL_COND(!Math::is_finite(p_value) || p_value < 0);
		if (time_to_sleep == p_value) {
			return;
		}
		time_to_sleep = p_value;
		emit_changed();
	}
	real_t get_time_to_sleep() const { return time_to_sleep; }
	void set_sleeping_enabled(bool p_value) {
		if (sleeping_enabled == p_value) {
			return;
		}
		sleeping_enabled = p_value;
		emit_changed();
	}
	bool get_sleeping_enabled() const { return sleeping_enabled; }
	void set_continuous_enabled(bool p_value) {
		if (continuous_enabled == p_value) {
			return;
		}
		continuous_enabled = p_value;
		emit_changed();
	}
	bool get_continuous_enabled() const { return continuous_enabled; }
	void set_warm_starting_enabled(bool p_value) {
		if (warm_starting_enabled == p_value) {
			return;
		}
		warm_starting_enabled = p_value;
		emit_changed();
	}
	bool get_warm_starting_enabled() const { return warm_starting_enabled; }
	void set_substeps(int p_value) {
		ERR_FAIL_COND(p_value < 1 || p_value > 64);
		if (substeps == p_value) {
			return;
		}
		substeps = p_value;
		emit_changed();
	}
	int get_substeps() const { return substeps; }
	void set_maximum_linear_speed(real_t p_value) {
		ERR_FAIL_COND(!Math::is_finite(p_value) || p_value <= 0);
		if (maximum_linear_speed == p_value) {
			return;
		}
		maximum_linear_speed = p_value;
		emit_changed();
	}
	real_t get_maximum_linear_speed() const { return maximum_linear_speed; }
	void set_restitution_threshold(real_t p_value) {
		ERR_FAIL_COND(!Math::is_finite(p_value) || p_value < 0);
		if (restitution_threshold == p_value) {
			return;
		}
		restitution_threshold = p_value;
		emit_changed();
	}
	real_t get_restitution_threshold() const { return restitution_threshold; }
	void set_hit_event_threshold(real_t p_value) {
		ERR_FAIL_COND(!Math::is_finite(p_value) || p_value < 0);
		if (hit_event_threshold == p_value) {
			return;
		}
		hit_event_threshold = p_value;
		emit_changed();
	}
	real_t get_hit_event_threshold() const { return hit_event_threshold; }
	void set_contact_hertz(real_t p_value) {
		ERR_FAIL_COND(!Math::is_finite(p_value) || p_value < 0);
		if (contact_hertz == p_value) {
			return;
		}
		contact_hertz = p_value;
		emit_changed();
	}
	real_t get_contact_hertz() const { return contact_hertz; }
	void set_contact_damping_ratio(real_t p_value) {
		ERR_FAIL_COND(!Math::is_finite(p_value) || p_value < 0);
		if (contact_damping_ratio == p_value) {
			return;
		}
		contact_damping_ratio = p_value;
		emit_changed();
	}
	real_t get_contact_damping_ratio() const { return contact_damping_ratio; }
	void set_contact_push_speed(real_t p_value) {
		ERR_FAIL_COND(!Math::is_finite(p_value) || p_value < 0);
		if (contact_push_speed == p_value) {
			return;
		}
		contact_push_speed = p_value;
		emit_changed();
	}
	real_t get_contact_push_speed() const { return contact_push_speed; }
};
