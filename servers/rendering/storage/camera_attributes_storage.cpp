/**************************************************************************/
/*  camera_attributes_storage.cpp                                         */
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

#include "camera_attributes_storage.h"

RendererCameraAttributes *RendererCameraAttributes::singleton = nullptr;

RendererCameraAttributes::RendererCameraAttributes() {
	singleton = this;
}

RendererCameraAttributes::~RendererCameraAttributes() {
	singleton = nullptr;
}

RID RendererCameraAttributes::camera_attributes_allocate() {
	return camera_attributes_owner.allocate_rid();
}

void RendererCameraAttributes::camera_attributes_initialize(RID p_rid) {
	camera_attributes_owner.initialize_rid(p_rid, CameraAttributes());
}

void RendererCameraAttributes::camera_attributes_free(RID p_rid) {
	camera_attributes_owner.free(p_rid);
}

void RendererCameraAttributes::camera_attributes_set_dof_blur_quality(RSE::DOFBlurQuality p_quality, bool p_use_jitter) {
	ERR_FAIL_COND(p_quality < RSE::DOF_BLUR_QUALITY_VERY_LOW || p_quality > RSE::DOF_BLUR_QUALITY_HIGH);
	blur_quality = p_quality;
	blur_jitter = p_use_jitter;
}

void RendererCameraAttributes::camera_attributes_set_dof_blur_bokeh_shape(RSE::DOFBokehShape p_shape) {
	ERR_FAIL_COND(p_shape < RSE::DOF_BOKEH_BOX || p_shape > RSE::DOF_BOKEH_CIRCLE);
	bokeh_shape = p_shape;
}

void RendererCameraAttributes::camera_attributes_set_dof_blur(RID p_camera_attributes, bool p_far_enable, float p_far, float p_far_transition, bool p_near_enable, float p_near, float p_near_transition, float p_amount) {
	CameraAttributes *settings = camera_attributes_owner.get_or_null(p_camera_attributes);
	ERR_FAIL_NULL(settings);
	settings->blur_near = p_near_enable;
	settings->blur_far = p_far_enable;
	settings->near_distance = p_near;
	settings->far_distance = p_far;
	settings->near_transition = p_near_transition;
	settings->far_transition = p_far_transition;
	settings->amount = MAX(p_amount, 0.0f);
}

void RendererCameraAttributes::camera_attributes_set_exposure(RID p_camera_attributes, float p_multiplier, float p_normalization) {
	CameraAttributes *settings = camera_attributes_owner.get_or_null(p_camera_attributes);
	ERR_FAIL_NULL(settings);
	ERR_FAIL_COND(!Math::is_finite(p_multiplier) || !Math::is_finite(p_normalization));
	settings->multiplier = MAX(0.0f, p_multiplier);
	settings->normalization = MAX(0.0f, p_normalization);
}

void RendererCameraAttributes::camera_attributes_set_auto_exposure(RID p_camera_attributes, bool p_enable, float p_min, float p_max, float p_speed, float p_scale) {
	CameraAttributes *settings = camera_attributes_owner.get_or_null(p_camera_attributes);
	ERR_FAIL_NULL(settings);
	ERR_FAIL_COND(!Math::is_finite(p_min) || !Math::is_finite(p_max) || !Math::is_finite(p_speed) || !Math::is_finite(p_scale));
	if (settings->automatic != p_enable) {
		settings->revision++;
	}
	settings->automatic = p_enable;
	settings->min_luminance = MAX(0.0001f, p_min);
	settings->max_luminance = MAX(settings->min_luminance, p_max);
	settings->speed = MAX(0.0f, p_speed);
	settings->scale = MAX(0.0f, p_scale);
}
