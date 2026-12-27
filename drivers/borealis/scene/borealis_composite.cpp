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

// The mask and lookup tables share a linear, clamped sampler so the same
// texture can still use a different filter or repeat mode in other materials.
GLuint BorealisComposite::get_linear_sampler() {
	if (!linear_sampler) {
		glGenSamplers(1, &linear_sampler);
		glSamplerParameteri(linear_sampler, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
		glSamplerParameteri(linear_sampler, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
		glSamplerParameteri(linear_sampler, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
		glSamplerParameteri(linear_sampler, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);
		glSamplerParameteri(linear_sampler, GL_TEXTURE_WRAP_R, GL_CLAMP_TO_EDGE);
	}
	return linear_sampler;
}

// Downsample before extracting highlights. Generate the lower resolutions from
// the thresholded image so isolated highlights survive the wider blur levels.
bool BorealisComposite::prepare_glow(const Params &p_params) {
	const Size2i size(MAX(1, texture_size.x / 2), MAX(1, texture_size.y / 2));
	const int last = MIN(6, Image::get_image_required_mipmaps(size.x, size.y, Image::FORMAT_RGBAH));
	if (!glow_texture) {
		glGenTextures(1, &glow_texture);
		glGenFramebuffers(1, &glow_fbo);
	}
	glBindFramebuffer(GL_FRAMEBUFFER, glow_fbo);
	glActiveTexture(GL_TEXTURE1);
	glBindTexture(GL_TEXTURE_2D, glow_texture);
	if (glow_size != size) {
		glTexImage2D(GL_TEXTURE_2D, 0, GL_RGBA16F, size.x, size.y, 0, GL_RGBA, GL_HALF_FLOAT, nullptr);
		glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAX_LEVEL, last);
		glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR_MIPMAP_NEAREST);
		glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
		glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
		glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);
		glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, glow_texture, 0);
		if (glCheckFramebufferStatus(GL_FRAMEBUFFER) != GL_FRAMEBUFFER_COMPLETE) {
			glBindTexture(GL_TEXTURE_2D, 0);
			glActiveTexture(GL_TEXTURE0);
			glow_size = Size2i();
			WARN_PRINT_ONCE("Borealis glow requires a renderable half-float color buffer.");
			return false;
		}
		glow_size = size;
	}
	// Do not sample the active color attachment during the extraction pass.
	glBindTexture(GL_TEXTURE_2D, 0);
	glActiveTexture(GL_TEXTURE0);
	glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
	glViewport(0, 0, size.x, size.y);
	glDisable(GL_BLEND);
	const auto variant = BorealisCompositeShaderGLES3::MODE_DEFAULT;
	shader.version_set_uniform(BorealisCompositeShaderGLES3::SRC_RECT, Vector4(0, 0, 1, 1), shader_version, variant);
	shader.version_set_uniform(BorealisCompositeShaderGLES3::GLOW_PASS, 1, shader_version, variant);
	shader.version_set_uniform(BorealisCompositeShaderGLES3::GLOW_THRESHOLD, p_params.glow_threshold, shader_version, variant);
	GLES3::CopyEffects::get_singleton()->draw_screen_triangle();

	glActiveTexture(GL_TEXTURE1);
	glBindTexture(GL_TEXTURE_2D, glow_texture);
	glGenerateMipmap(GL_TEXTURE_2D);
	glActiveTexture(GL_TEXTURE0);
	if (p_params.glow_map) {
		glActiveTexture(GL_TEXTURE2);
		glBindTexture(GL_TEXTURE_2D, p_params.glow_map);
		glBindSampler(2, get_linear_sampler());
		glActiveTexture(GL_TEXTURE0);
	}
	shader.version_set_uniform(BorealisCompositeShaderGLES3::MASK_STRENGTH, p_params.glow_map ? p_params.glow_map_strength : 0.0f, shader_version, variant);
	shader.version_set_uniform(BorealisCompositeShaderGLES3::GLOW_BICUBIC, p_params.glow_bicubic ? 1 : 0, shader_version, variant);
	const float *levels = p_params.glow_levels.ptr();
	shader.version_set_uniform(BorealisCompositeShaderGLES3::GLOW_WEIGHTS_A, levels[0], levels[1], levels[2], levels[3], shader_version, variant);
	shader.version_set_uniform(BorealisCompositeShaderGLES3::GLOW_WEIGHTS_B, levels[4], levels[5], levels[6], float(last), shader_version, variant);
	shader.version_set_uniform(BorealisCompositeShaderGLES3::GLOW_GAIN, p_params.glow_strength, p_params.glow_intensity, p_params.glow_mix, shader_version, variant);
	shader.version_set_uniform(BorealisCompositeShaderGLES3::GLOW_MODE, p_params.glow_blend_mode, shader_version, variant);
	return true;
}

void BorealisComposite::ScreenBuffer::clear() {
	if (texture) {
		glDeleteFramebuffers(1, &fbo);
		glDeleteTextures(1, &texture);
		texture = 0;
		fbo = 0;
		size = Size2i();
	}
}

// Keep linear depth with visibility or radiance for edge-aware reconstruction.
bool BorealisComposite::prepare_screen_buffer(const Params &p_params, ScreenEffect p_effect) {
	const bool indirect = p_effect == ScreenEffect::INDIRECT;
	const bool reflection = p_effect == ScreenEffect::REFLECTION;
	ScreenBuffer &buffer = reflection ? reflection_buffer : (indirect ? indirect_buffer : occlusion_buffer);
	const GLenum unit = reflection ? GL_TEXTURE8 : (indirect ? GL_TEXTURE5 : GL_TEXTURE4);
	const bool half_size = reflection ? p_params.ssr_half : (indirect ? p_params.il_half : p_params.ao_half);
	const int step = half_size ? 2 : 1;
	const Size2i size((texture_size.x + step - 1) / step, (texture_size.y + step - 1) / step);
	if (!buffer.texture) {
		glGenTextures(1, &buffer.texture);
		glGenFramebuffers(1, &buffer.fbo);
	}
	glBindFramebuffer(GL_FRAMEBUFFER, buffer.fbo);
	glActiveTexture(unit);
	glBindTexture(GL_TEXTURE_2D, buffer.texture);
	if (buffer.size != size) {
		glTexImage2D(GL_TEXTURE_2D, 0, GL_RGBA16F, size.x, size.y, 0, GL_RGBA, GL_HALF_FLOAT, nullptr);
		glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_NEAREST);
		glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_NEAREST);
		glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
		glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);
		glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, buffer.texture, 0);
		if (glCheckFramebufferStatus(GL_FRAMEBUFFER) != GL_FRAMEBUFFER_COMPLETE) {
			glBindTexture(GL_TEXTURE_2D, 0);
			glActiveTexture(GL_TEXTURE0);
			buffer.size = Size2i();
			WARN_PRINT_ONCE("Borealis screen-space lighting requires renderable half-float color.");
			return false;
		}
		buffer.size = size;
	}
	glBindTexture(GL_TEXTURE_2D, 0);
	glActiveTexture(GL_TEXTURE0);
	glViewport(0, 0, size.x, size.y);
	glDisable(GL_BLEND);
	const auto variant = BorealisCompositeShaderGLES3::MODE_DEFAULT;
	shader.version_set_uniform(BorealisCompositeShaderGLES3::SRC_RECT, Vector4(0, 0, 1, 1), shader_version, variant);
	shader.version_set_uniform(BorealisCompositeShaderGLES3::AO_PASS, reflection ? 5 : (indirect ? 4 : 1), shader_version, variant);
	shader.version_set_uniform(BorealisCompositeShaderGLES3::AO_PROJECTION, p_params.ao_projection, shader_version, variant);
	if (reflection) {
		shader.version_set_uniform(BorealisCompositeShaderGLES3::SSR_SIZE, Vector2(size.x, size.y), shader_version, variant);
		shader.version_set_uniform(BorealisCompositeShaderGLES3::SSR_SETTINGS, p_params.ssr_settings, shader_version, variant);
	} else if (indirect) {
		shader.version_set_uniform(BorealisCompositeShaderGLES3::IL_SETTINGS, p_params.il_settings, shader_version, variant);
		shader.version_set_uniform(BorealisCompositeShaderGLES3::IL_FILTER, p_params.il_filter, shader_version, variant);
		shader.version_set_uniform(BorealisCompositeShaderGLES3::IL_FADE, p_params.il_fade, shader_version, variant);
	} else {
		shader.version_set_uniform(BorealisCompositeShaderGLES3::AO_SETTINGS, p_params.ao_settings, shader_version, variant);
		shader.version_set_uniform(BorealisCompositeShaderGLES3::AO_FILTER, p_params.ao_filter, shader_version, variant);
		shader.version_set_uniform(BorealisCompositeShaderGLES3::AO_FADE, p_params.ao_fade, shader_version, variant);
	}
	GLES3::CopyEffects::get_singleton()->draw_screen_triangle();
	glActiveTexture(unit);
	glBindTexture(GL_TEXTURE_2D, buffer.texture);
	glActiveTexture(GL_TEXTURE0);
	return true;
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
	glDisable(GL_DEPTH_TEST);
	glDisable(GL_CULL_FACE);
	glDisable(GL_SCISSOR_TEST);
	glDepthMask(GL_FALSE);
	glColorMask(GL_TRUE, GL_TRUE, GL_TRUE, GL_TRUE);
	if (!shader.version_bind_shader(shader_version, BorealisCompositeShaderGLES3::MODE_DEFAULT)) {
		glBindTexture(GL_TEXTURE_2D, 0);
		return;
	}
	const BorealisCompositeShaderGLES3::ShaderVariant variant = BorealisCompositeShaderGLES3::MODE_DEFAULT;
	shader.version_set_uniform(BorealisCompositeShaderGLES3::TONE_MAPPER, p_params.tone_mapper, shader_version, variant);
	shader.version_set_uniform(BorealisCompositeShaderGLES3::EXPOSURE, p_params.exposure, shader_version, variant);
	const bool depth_enabled = (p_params.focus_camera.w > 0 || p_params.ao_filter.z > 0 || p_params.il_filter.z > 0 || p_params.ssr_settings.x > 0) && (p_output.flags & BOREALIS_OUTPUT_FLAG_DEPTH);
	if (depth_enabled) {
		const int64_t pitch = p_output.row_pitch ? p_output.row_pitch : int64_t(image_size.x) * bytes_per_pixel;
		const uint8_t *depth = static_cast<const uint8_t *>(p_output.pixels) + pitch * image_size.y;
		glActiveTexture(GL_TEXTURE3);
		if (!depth_texture) {
			glGenTextures(1, &depth_texture);
		}
		glBindTexture(GL_TEXTURE_2D, depth_texture);
		if (depth_size != image_size) {
			glTexImage2D(GL_TEXTURE_2D, 0, GL_R32F, image_size.x, image_size.y, 0, GL_RED, GL_FLOAT, depth);
			glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_NEAREST);
			glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_NEAREST);
			glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
			glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);
			depth_size = image_size;
		} else {
			glTexSubImage2D(GL_TEXTURE_2D, 0, 0, 0, image_size.x, image_size.y, GL_RED, GL_FLOAT, depth);
		}
		glActiveTexture(GL_TEXTURE0);
		shader.version_set_uniform(BorealisCompositeShaderGLES3::FOCUS_PLANES, p_params.focus_planes, shader_version, variant);
		shader.version_set_uniform(BorealisCompositeShaderGLES3::FOCUS_OPTIONS, float(8 + 8 * p_params.focus_quality), float(p_params.focus_shape), p_params.focus_jitter ? 1.0f : 0.0f, shader_version, variant);
	}
	shader.version_set_uniform(BorealisCompositeShaderGLES3::FOCUS_CAMERA, p_params.focus_camera, shader_version, variant);
	const bool occlusion = depth_enabled && p_params.ao_filter.z > 0 && prepare_screen_buffer(p_params, ScreenEffect::OCCLUSION);
	const bool indirect = depth_enabled && p_params.il_filter.z > 0 && prepare_screen_buffer(p_params, ScreenEffect::INDIRECT);
	const bool reflections = depth_enabled && p_params.ssr_settings.x > 0 && prepare_screen_buffer(p_params, ScreenEffect::REFLECTION);
	shader.version_set_uniform(BorealisCompositeShaderGLES3::SSR_PASS, reflections ? 1 : 0, shader_version, variant);
	shader.version_set_uniform(BorealisCompositeShaderGLES3::IL_PASS, indirect ? (p_params.il_debug ? 2 : 1) : 0, shader_version, variant);
	shader.version_set_uniform(BorealisCompositeShaderGLES3::AO_PASS, occlusion ? (p_params.ao_debug ? 3 : 2) : 0, shader_version, variant);
	const bool glow = !p_params.ao_debug && !p_params.il_debug && p_params.glow_levels.size() == 7 && prepare_glow(p_params);
	glBindFramebuffer(GL_FRAMEBUFFER, p_target_fbo);
	glViewport(mapping.dest.position.x, mapping.dest.position.y, mapping.dest.size.x, mapping.dest.size.y);
	if (p_params.blend) {
		glEnable(GL_BLEND);
		glBlendFuncSeparate(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA, GL_ONE, GL_ONE_MINUS_SRC_ALPHA);
	} else {
		glDisable(GL_BLEND);
	}
	if (glow) {
		glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, filter);
	}
	shader.version_set_uniform(BorealisCompositeShaderGLES3::GLOW_PASS, glow ? 2 : 0, shader_version, variant);
	shader.version_set_uniform(BorealisCompositeShaderGLES3::SRC_RECT, mapping.src_rect, shader_version, variant);
	shader.version_set_uniform(BorealisCompositeShaderGLES3::WHITE, p_params.white, shader_version, variant);
	shader.version_set_uniform(BorealisCompositeShaderGLES3::ADJUSTMENTS, p_params.brightness, p_params.contrast, p_params.saturation, p_params.adjustments_enabled ? 1.0f : 0.0f, shader_version, variant);
	shader.version_set_uniform(BorealisCompositeShaderGLES3::OUTPUT_SRGB, p_params.output_srgb ? 1 : 0, shader_version, variant);
	const GLuint lut_unit = p_params.lut_1d ? 6 : 7;
	const GLenum lut_target = p_params.lut_1d ? GL_TEXTURE_2D : GL_TEXTURE_3D;
	if (p_params.color_lut) {
		glActiveTexture(GL_TEXTURE0 + lut_unit);
		glBindTexture(lut_target, p_params.color_lut);
		glBindSampler(lut_unit, get_linear_sampler());
	}
	shader.version_set_uniform(BorealisCompositeShaderGLES3::LUT_MODE, p_params.color_lut ? (p_params.lut_1d ? 1 : 3) : 0, shader_version, variant);
	GLES3::CopyEffects::get_singleton()->draw_screen_triangle();

	if (p_params.color_lut) {
		glBindSampler(lut_unit, 0);
		glBindTexture(lut_target, 0);
		glActiveTexture(GL_TEXTURE0);
	}
	if (reflections) {
		glActiveTexture(GL_TEXTURE8);
		glBindTexture(GL_TEXTURE_2D, 0);
		glActiveTexture(GL_TEXTURE0);
	}
	if (indirect) {
		glActiveTexture(GL_TEXTURE5);
		glBindTexture(GL_TEXTURE_2D, 0);
		glActiveTexture(GL_TEXTURE0);
	}
	if (occlusion) {
		glActiveTexture(GL_TEXTURE4);
		glBindTexture(GL_TEXTURE_2D, 0);
		glActiveTexture(GL_TEXTURE0);
	}
	if (depth_enabled) {
		glActiveTexture(GL_TEXTURE3);
		glBindTexture(GL_TEXTURE_2D, 0);
		glActiveTexture(GL_TEXTURE0);
	}
	if (glow) {
		if (p_params.glow_map) {
			glActiveTexture(GL_TEXTURE2);
			glBindSampler(2, 0);
			glBindTexture(GL_TEXTURE_2D, 0);
		}
		glActiveTexture(GL_TEXTURE1);
		glBindTexture(GL_TEXTURE_2D, 0);
		glActiveTexture(GL_TEXTURE0);
	}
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
	occlusion_buffer.clear();
	indirect_buffer.clear();
	reflection_buffer.clear();
	if (depth_texture) {
		glDeleteTextures(1, &depth_texture);
	}
	if (linear_sampler) {
		glDeleteSamplers(1, &linear_sampler);
	}
	if (glow_texture) {
		glDeleteFramebuffers(1, &glow_fbo);
		glDeleteTextures(1, &glow_texture);
	}
	if (texture != 0) {
		glDeleteTextures(1, &texture);
	}
}

#endif // GLES3_ENABLED
