/**************************************************************************/
/*  three_runtime.h                                                       */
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

// Three.js runtime: QuickJS-ng hosting three.js on a native WebGL2 binding.
//
// This header is the CONTRACT shared by the three.js runtime (drivers/three/runtime) and the
// three.js scene renderer (drivers/three/scene). Keep the public API stable; extend it, don't change it.
//
// Threading: every method must be called on the rendering thread with the engine's GL context current.

#include "core/string/ustring.h"
#include "core/variant/array.h"
#include "core/variant/variant.h"

#include <cstdint>

class ThreeRuntime {
	static ThreeRuntime *singleton;

public:
	static ThreeRuntime *get_singleton() { return singleton; }

	// Creates the QuickJS runtime and context, installs the browser shims (console, performance.now,
	// self/globalThis, a fake HTMLCanvasElement, TextDecoder) and the WebGL2RenderingContext bound to the
	// current GL context, then evaluates three.js (exposed as the ES module "three") and every module
	// registered with register_module() before initialize() ("iron/bridge" is registered by the scene renderer).
	Error initialize();
	void finalize();
	bool is_initialized() const;

	// Registers an in-memory ES module that scripts can import by p_name (for example "iron/bridge").
	// Modules registered after initialize() are evaluated immediately.
	Error register_module(const String &p_name, const String &p_source);

	// Calls the exported function p_function of module p_module with p_args converted to JS values:
	// null/bool/int/float/String/StringName -> primitives; Vector2/3/4, Color, Quaternion -> arrays;
	// Transform3D -> 16-float column-major array (three.js Matrix4.fromArray layout); Projection -> 16-float array;
	// Packed*Array -> the matching typed array (copied); Array -> array; Dictionary -> plain object.
	// The return value is converted back (numbers -> float or int, typed arrays -> Packed*Array, objects -> Dictionary).
	// JS exceptions are reported with ERR_PRINT (message + stack) and return Variant().
	Variant call(const String &p_module, const String &p_function, const Array &p_args = Array());

	// The GL framebuffer object that WebGL2RenderingContext.bindFramebuffer(target, null) binds.
	// The scene renderer sets this to the render target FBO before each render; 0 means the window framebuffer.
	void set_default_framebuffer(uint32_t p_fbo);
	uint32_t get_default_framebuffer() const;

	// The size reported by the fake canvas (canvas.width/height, drawingBufferWidth/Height).
	void set_canvas_size(int p_width, int p_height);

	// Wraps an existing GL texture name as a JS WebGLTexture object (not owned: deleteTexture on it is a no-op)
	// and returns a handle usable with call() as an int argument through the "iron/gl" module's texture(handle).
	int64_t wrap_external_texture(uint32_t p_gl_texture);
	void release_external_texture(int64_t p_handle);

	// Runs the QuickJS garbage collector and pending jobs (promises). Call once per frame after rendering.
	void run_pending_jobs();

	// Extension of the contract: puts the GL state that three.js caches (bindings, blend/depth/stencil, pixel
	// store...) back to the WebGL defaults. Call after other GL code ran on the same context, together with
	// WebGLRenderer.resetState() on the JS side. initialize() already calls it once.
	void reset_gl_state();

	ThreeRuntime();
	~ThreeRuntime();
};
