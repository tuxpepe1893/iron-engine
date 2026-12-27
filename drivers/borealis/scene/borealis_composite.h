/**************************************************************************/
/*  borealis_composite.h                                                */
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

#ifdef GLES3_ENABLED

#include "drivers/borealis/borealis_backend.h"
#include "drivers/borealis/scene/borealis_composite.glsl.gen.h"

#include "core/math/rect2i.h"
#include "core/math/vector2i.h"
#include "core/math/vector4.h"
#include "core/object/ref_counted.h"
#include "core/templates/rid.h"

#include <platform_gl.h>

// Draws the image the Borealis backend rendered (RGBA16F, linear, scene referred) into the render target of the
// viewport: applies Godot's tone mapper, exposure, white point and environment adjustments, encodes sRGB like the rest
// of the compatibility renderer and handles the region and the vertical flip.
class BorealisComposite {
public:
	struct Params {
		// RSE::EnvironmentToneMapper (0 linear, 1 reinhard, 2 filmic, 3 aces, 4 agx).
		int tone_mapper = 0;
		float exposure = 1.0f;
		float white = 1.0f;
		// Empty levels disable the HDR glow pass.
		Vector<float> glow_levels;
		Vector4 focus_planes;
		Vector4 focus_camera;
		Vector4 ao_settings; // radius, intensity, power, horizon
		Vector4 ao_projection;
		Vector4 ao_filter; // detail, edge sharpness, samples, filter width
		Vector2 ao_fade;
		bool ao_debug = false;
		bool ao_half = false;
		Vector4 il_settings;
		Vector4 il_filter;
		Vector2 il_fade;
		bool il_debug = false;
		bool il_half = false;
		Vector4 ssr_settings; // steps, thickness, fade in, fade out
		bool ssr_half = false;
		int focus_quality = 0;
		int focus_shape = 0;
		bool focus_jitter = false;
		GLuint glow_map = 0;
		float glow_map_strength = 0.0f;
		bool glow_bicubic = false;
		float glow_strength = 1.0f;
		float glow_intensity = 1.0f;
		float glow_mix = 0.0f;
		int glow_blend_mode = 0;
		Vector4 glow_threshold; // HDR threshold, transition width, bloom floor, luminance cap.
		bool adjustments_enabled = false;
		GLuint color_lut = 0;
		bool lut_1d = false;
		float brightness = 1.0f;
		float contrast = 1.0f;
		float saturation = 1.0f;
		// The render target holds sRGB encoded colors.
		bool output_srgb = true;
		// The engine renders upside down for this target (row 0 of the target texture is the top of the image).
		bool flip_y = true;
		// Keep what is in the target where the image is transparent (ENV_BG_CANVAS, ENV_BG_KEEP).
		bool blend = false;
	};

	// Where the image goes and what part of it is used.
	struct Mapping {
		// Viewport rectangle in the render target (GL window coordinates).
		Rect2i dest;
		// Source texture coordinates: (x, y) of the destination's lower left corner, (z, w) the span over the
		// destination. A negative span flips the image.
		Vector4 src_rect;
		// The source is sampled 1:1, so nearest filtering is exact.
		bool one_to_one = false;
	};

	// The pure geometry of draw(), kept apart for tests. p_region is the sub rectangle of the target to render into (empty:
	// the whole target). The image has either the size of the region or the size of the whole target (then only the
	// region is used). p_bottom_up: row 0 of the image is its bottom (BOREALIS_OUTPUT_FLAG_BOTTOM_UP).
	static Mapping compute_mapping(const Size2i &p_target_size, const Rect2i &p_region, const Size2i &p_image_size, bool p_flip_y, bool p_bottom_up);

private:
	BorealisCompositeShaderGLES3 shader;
	RID shader_version;
	GLuint texture = 0;
	Size2i texture_size;
	struct ScreenBuffer {
		GLuint texture = 0;
		GLuint fbo = 0;
		Size2i size;
		void clear();
	};
	ScreenBuffer occlusion_buffer;
	ScreenBuffer indirect_buffer;
	ScreenBuffer reflection_buffer;
	enum class ScreenEffect { OCCLUSION, INDIRECT, REFLECTION };
	bool prepare_screen_buffer(const Params &p_params, ScreenEffect p_effect);
	GLuint depth_texture = 0;
	Size2i depth_size;
	GLuint glow_texture = 0;
	GLuint glow_fbo = 0;
	GLuint linear_sampler = 0;
	GLuint get_linear_sampler();
	Size2i glow_size;
	bool prepare_glow(const Params &p_params);

public:
	// Draws into the framebuffer p_target_fbo, which has the size p_target_size.
	void draw(const BorealisRenderOutput &p_output, GLuint p_target_fbo, const Size2i &p_target_size, const Rect2i &p_region, const Params &p_params);

	BorealisComposite();
	~BorealisComposite();
};

#endif // GLES3_ENABLED
