/**************************************************************************/
/*  box3d_body_sleep_settings.h                                           */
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

class Box3DBodySleepSettings : public Resource {
	GDCLASS(Box3DBodySleepSettings, Resource);
	bool use_world_thresholds = true;
	bool can_sleep = true;
	real_t native_threshold = 0.05;

protected:
	static void _bind_methods();
	void _validate_property(PropertyInfo &p_property) const {
		if (p_property.name == "native_threshold" && use_world_thresholds) {
			p_property.usage |= PROPERTY_USAGE_READ_ONLY;
		}
	}

public:
	Box3DBodySleepSettings();
	bool apply_to_body(RID p_body) const;
	bool capture_from_body(RID p_body);
	void set_use_world_thresholds(bool p_value) {
		if (use_world_thresholds == p_value) {
			return;
		}
		use_world_thresholds = p_value;
		notify_property_list_changed();
		emit_changed();
	}
	bool get_use_world_thresholds() const { return use_world_thresholds; }
	void set_can_sleep(bool p_value) {
		if (can_sleep == p_value) {
			return;
		}
		can_sleep = p_value;
		emit_changed();
	}
	bool get_can_sleep() const { return can_sleep; }
	void set_native_threshold(real_t p_value) {
		ERR_FAIL_COND(!Math::is_finite(p_value) || p_value < 0);
		if (native_threshold == p_value) {
			return;
		}
		native_threshold = p_value;
		emit_changed();
	}
	real_t get_native_threshold() const { return native_threshold; }
};
