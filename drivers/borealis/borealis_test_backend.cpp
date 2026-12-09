/**************************************************************************/
/*  borealis_test_backend.cpp                                           */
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

#include "borealis_test_backend.h"

#include "core/math/math_funcs.h"
#include "core/string/print_string.h"
#include "core/templates/local_vector.h"
#include "core/variant/dictionary.h"

static BorealisTestBackend::Mode test_mode = BorealisTestBackend::MODE_GRADIENT;
static float test_constant[3] = { 0, 0, 0 };
static LocalVector<uint16_t> test_pixels;

void BorealisTestBackend::gradient_pixel(int p_x, int p_y, int p_width, int p_height, float r_rgba[4]) {
	r_rgba[0] = p_width > 1 ? 2.0f * p_x / (p_width - 1) : 0.0f;
	r_rgba[1] = p_height > 1 ? (float)p_y / (p_height - 1) : 0.0f;
	r_rgba[2] = 0.25f;
	r_rgba[3] = 1.0f;
}

static bool test_initialize(const char *p_content_root, const char *p_native_dir, const char *p_cache_dir, const Variant *p_settings) {
	Dictionary settings = *p_settings;
	print_line(vformat("BOREALIS_TEST initialize content_root='%s' native_dir='%s' cache_dir='%s' shadow_filter=%s max_shadowed_directional_lights=%s", String::utf8(p_content_root), String::utf8(p_native_dir), String::utf8(p_cache_dir), settings.get("shadow_filter", -1), settings.get("max_shadowed_directional_lights", -1)));
	return true;
}

static int array_size(const Dictionary &p_frame, const char *p_key) {
	Variant v = p_frame.get(p_key, Variant());
	if (v.get_type() == Variant::ARRAY) {
		return Array(v).size();
	}
	return -1;
}

static bool test_render(const Variant *p_frame, BorealisRenderOutput *r_output, BorealisRenderStats *r_stats) {
	Dictionary frame = *p_frame;
	PackedInt32Array size = frame.get("size", PackedInt32Array());
	if (size.size() != 2) {
		return false;
	}
	int width = size[0];
	int height = size[1];
	PackedInt32Array region = frame.get("region", PackedInt32Array());
	if (region.size() == 4) {
		width = region[2];
		height = region[3];
	}
	Dictionary camera = frame.get("camera", Dictionary());
	print_line(vformat("BOREALIS_TEST frame size=%dx%d region=%s meshes=%d materials=%d instances=%d visible=%d textures=%d lights=%d camera_world=%d camera_proj=%d flipY=%s", size[0], size[1], region.size() == 4 ? vformat("%d,%d,%d,%d", region[0], region[1], region[2], region[3]) : String("none"), array_size(frame, "meshes"), array_size(frame, "materials"), array_size(frame, "instances"), PackedInt32Array(frame.get("visible", PackedInt32Array())).size(), array_size(frame, "textures"), array_size(frame, "lights"), Variant(camera.get("world", PackedFloat32Array())).operator PackedFloat32Array().size(), Variant(camera.get("proj", PackedFloat32Array())).operator PackedFloat32Array().size(), String(frame.get("flipY", false) ? "true" : "false")));

	test_pixels.resize((size_t)width * height * 4);
	const bool bottom_up = test_mode == BorealisTestBackend::MODE_GRADIENT_BOTTOM_UP;
	for (int row = 0; row < height; row++) {
		// Row `row` of the memory is image row `row`, or `height - 1 - row` if the image is stored bottom-up.
		const int y = bottom_up ? height - 1 - row : row;
		for (int x = 0; x < width; x++) {
			float rgba[4];
			if (test_mode == BorealisTestBackend::MODE_CONSTANT) {
				rgba[0] = test_constant[0];
				rgba[1] = test_constant[1];
				rgba[2] = test_constant[2];
				rgba[3] = 1.0f;
			} else {
				BorealisTestBackend::gradient_pixel(x, y, width, height, rgba);
			}
			for (int c = 0; c < 4; c++) {
				test_pixels[((size_t)row * width + x) * 4 + c] = Math::make_half_float(rgba[c]);
			}
		}
	}
	r_output->width = width;
	r_output->height = height;
	r_output->format = 0;
	r_output->flags = bottom_up ? BOREALIS_OUTPUT_FLAG_BOTTOM_UP : 0;
	r_output->pixels = test_pixels.ptr();
	r_output->row_pitch = (int64_t)width * 8;
	r_stats->calls = 1;
	r_stats->primitives = 2;
	return true;
}

static void test_free_resources(const Variant *p_freed) {
}

static void test_shutdown() {
	print_line("BOREALIS_TEST shutdown");
}

BorealisBackendFunctions BorealisTestBackend::make_functions(Mode p_mode, const float p_constant[3]) {
	test_mode = p_mode;
	for (int i = 0; i < 3; i++) {
		test_constant[i] = p_constant ? p_constant[i] : 0.0f;
	}
	BorealisBackendFunctions f;
	f.initialize = test_initialize;
	f.render = test_render;
	f.free_resources = test_free_resources;
	f.shutdown = test_shutdown;
	return f;
}

bool BorealisTestBackend::parse_mode(const String &p_value, Mode &r_mode, float r_constant[3]) {
	if (p_value == "gradient") {
		r_mode = MODE_GRADIENT;
		return true;
	}
	if (p_value == "gradient_bottom_up") {
		r_mode = MODE_GRADIENT_BOTTOM_UP;
		return true;
	}
	if (p_value.begins_with("constant:")) {
		Vector<double> values = p_value.substr(9).split_floats(",");
		if (values.size() != 3) {
			return false;
		}
		r_mode = MODE_CONSTANT;
		for (int i = 0; i < 3; i++) {
			r_constant[i] = values[i];
		}
		return true;
	}
	return false;
}

