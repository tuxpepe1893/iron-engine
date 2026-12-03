/**************************************************************************/
/*  webgl2_binding.h                                                      */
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

// QuickJS implementation of WebGL2RenderingContext on top of the current OpenGL (3.3 core) or OpenGL ES (3.0) context.
//
// This file and webgl2_binding.cpp must not include any Godot core header: the standalone headless harness in
// drivers/three/tests/standalone compiles them with nothing but QuickJS and glad.

#include "quickjs.h"

#include <cstdint>

struct ThreeWebGL2State;

class ThreeWebGL2Binding {
	ThreeWebGL2State *state = nullptr;

public:
	// Registers the WebGL classes (WebGLBuffer, WebGLTexture, ...) on the context and detects the GL flavor.
	// The GL context must be current and the GL function pointers loaded.
	explicit ThreeWebGL2Binding(JSContext *p_ctx);
	// Deletes every GL object that is still alive. The GL context must still be current.
	~ThreeWebGL2Binding();

	// Returns a new reference to the (single) WebGL2RenderingContext object. p_canvas becomes gl.canvas.
	JSValue create_context(JSValueConst p_canvas);

	// The framebuffer bound by bindFramebuffer(target, null). 0 is the window framebuffer.
	void set_default_framebuffer(uint32_t p_fbo);
	uint32_t get_default_framebuffer() const;

	// drawingBufferWidth / drawingBufferHeight.
	void set_canvas_size(int p_width, int p_height);
	int get_canvas_width() const;
	int get_canvas_height() const;

	// Wraps an existing GL texture name (not owned: deleteTexture on it is a no-op). Returns a handle > 0.
	int64_t wrap_external_texture(uint32_t p_gl_texture);
	// Returns a new reference to the WebGLTexture of a handle, or undefined if the handle is invalid.
	JSValue get_external_texture(int64_t p_handle) const;
	void release_external_texture(int64_t p_handle);

	// Deletes the GL names of objects whose JS wrappers were garbage collected without an explicit delete*().
	// Call after JS_RunGC() with the GL context current.
	void collect_garbage_objects();

	// Puts the GL state that three.js caches back to the WebGL defaults (call after other GL code ran).
	void reset_gl_state();

	bool is_gles() const;
	// "OpenGL ES 3.0 Mesa ..." style GL_VERSION string.
	const char *get_gl_version_string() const;

	ThreeWebGL2Binding(const ThreeWebGL2Binding &) = delete;
	ThreeWebGL2Binding &operator=(const ThreeWebGL2Binding &) = delete;
};
