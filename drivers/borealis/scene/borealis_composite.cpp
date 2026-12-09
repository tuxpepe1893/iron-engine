/**************************************************************************/
/*  borealis_composite.cpp                                              */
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

#include "borealis_composite.h"

#ifdef GLES3_ENABLED

#include "drivers/gles3/effects/copy_effects.h"

BorealisComposite::Mapping BorealisComposite::compute_mapping(const Size2i &p_target_size, const Rect2i &p_region, const Size2i &p_image_size, bool p_flip_y, bool p_bottom_up) {
	Mapping m;
	const bool has_region = p_region.size.x > 0 && p_region.size.y > 0;
	m.dest = has_region ? p_region : Rect2i(Point2i(), p_target_size);

	// Row r of the render target shows image row r when the engine renders upside down (flip_y), else image row H - 1 - r.
	// An image whose row 0 is the bottom flips once more.
	const bool flip = (!p_flip_y) != p_bottom_up;

	// Rectangle of the image (in 0..1, row 0 at 0) that lands on the destination, before the flip.
	Vector2 offset(0, 0);
	Vector2 span(1, 1);
	if (has_region && p_image_size == p_target_size && p_image_size != p_region.size) {
		// The image covers the whole target: only the part below the region is used.
		offset = Vector2(p_region.position) / Vector2(p_target_size);
		span = Vector2(p_region.size) / Vector2(p_target_size);
	}
	if (flip) {
		offset.y = 1.0f - offset.y;
		span.y = -span.y;
	}
	m.src_rect = Vector4(offset.x, offset.y, span.x, span.y);
	m.one_to_one = p_image_size == m.dest.size;
	return m;
}

void BorealisComposite::draw(const BorealisRenderOutput &p_output, GLuint p_target_fbo, const Size2i &p_target_size, const Rect2i &p_region, const Params &p_params) {
	ERR_FAIL_NULL(p_output.pixels);
	ERR_FAIL_COND(p_output.format != 0);
	ERR_FAIL_COND(p_output.width <= 0 || p_output.height <= 0);

	const Size2i image_size(p_output.width, p_output.height);
	const Mapping mapping = compute_mapping(p_target_size, p_region, image_size, p_params.flip_y, (p_output.flags & BOREALIS_OUTPUT_FLAG_BOTTOM_UP) != 0);

	// Upload.
	glActiveTexture(GL_TEXTURE0);
	if (texture == 0) {
		glGenTextures(1, &texture);
	}
	glBindTexture(GL_TEXTURE_2D, texture);
	glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_BASE_LEVEL, 0);
	glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAX_LEVEL, 0);
	const GLint filter = mapping.one_to_one ? GL_NEAREST : GL_LINEAR;
	glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, filter);
	glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, filter);
	glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
	glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);

	const int64_t bytes_per_pixel = 8;
	glPixelStorei(GL_UNPACK_ALIGNMENT, 1);
	const bool tight = p_output.row_pitch == 0 || p_output.row_pitch == (int64_t)image_size.x * bytes_per_pixel;
	if (!tight) {
		ERR_FAIL_COND(p_output.row_pitch % bytes_per_pixel != 0);
		glPixelStorei(GL_UNPACK_ROW_LENGTH, (GLint)(p_output.row_pitch / bytes_per_pixel));
	}
	if (texture_size != image_size) {
		glTexImage2D(GL_TEXTURE_2D, 0, GL_RGBA16F, image_size.x, image_size.y, 0, GL_RGBA, GL_HALF_FLOAT, p_output.pixels);
		texture_size = image_size;
	} else {
		glTexSubImage2D(GL_TEXTURE_2D, 0, 0, 0, image_size.x, image_size.y, GL_RGBA, GL_HALF_FLOAT, p_output.pixels);
	}
	if (!tight) {
		glPixelStorei(GL_UNPACK_ROW_LENGTH, 0);
	}
	glPixelStorei(GL_UNPACK_ALIGNMENT, 4);

	// Draw.
	glBindFramebuffer(GL_FRAMEBUFFER, p_target_fbo);
	glViewport(mapping.dest.position.x, mapping.dest.position.y, mapping.dest.size.x, mapping.dest.size.y);
	glDisable(GL_DEPTH_TEST);
	glDisable(GL_CULL_FACE);
	glDisable(GL_SCISSOR_TEST);
	glDepthMask(GL_FALSE);
	glColorMask(GL_TRUE, GL_TRUE, GL_TRUE, GL_TRUE);
	if (p_params.blend) {
		glEnable(GL_BLEND);
		glBlendFuncSeparate(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA, GL_ONE, GL_ONE_MINUS_SRC_ALPHA);
	} else {
		glDisable(GL_BLEND);
	}

	if (!shader.version_bind_shader(shader_version, BorealisCompositeShaderGLES3::MODE_DEFAULT)) {
		glBindTexture(GL_TEXTURE_2D, 0);
		return;
	}
	const BorealisCompositeShaderGLES3::ShaderVariant variant = BorealisCompositeShaderGLES3::MODE_DEFAULT;
	shader.version_set_uniform(BorealisCompositeShaderGLES3::SRC_RECT, mapping.src_rect, shader_version, variant);
	shader.version_set_uniform(BorealisCompositeShaderGLES3::TONE_MAPPER, p_params.tone_mapper, shader_version, variant);
	shader.version_set_uniform(BorealisCompositeShaderGLES3::EXPOSURE, p_params.exposure, shader_version, variant);
	shader.version_set_uniform(BorealisCompositeShaderGLES3::WHITE, p_params.white, shader_version, variant);
	shader.version_set_uniform(BorealisCompositeShaderGLES3::ADJUSTMENTS, p_params.brightness, p_params.contrast, p_params.saturation, p_params.adjustments_enabled ? 1.0f : 0.0f, shader_version, variant);
	shader.version_set_uniform(BorealisCompositeShaderGLES3::OUTPUT_SRGB, p_params.output_srgb ? 1 : 0, shader_version, variant);
	GLES3::CopyEffects::get_singleton()->draw_screen_triangle();

	glBindTexture(GL_TEXTURE_2D, 0);
	glDisable(GL_BLEND);
}

BorealisComposite::BorealisComposite() {
	shader.initialize();
	shader_version = shader.version_create();
}

BorealisComposite::~BorealisComposite() {
	if (shader_version.is_valid()) {
		shader.version_free(shader_version);
	}
	if (texture != 0) {
		glDeleteTextures(1, &texture);
	}
}

#endif // GLES3_ENABLED
