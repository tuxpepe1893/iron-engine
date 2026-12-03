/**************************************************************************/
/*  main.cpp                                                              */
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

// Standalone headless harness for the three.js runtime: no Godot core, only QuickJS, glad and EGL.
//
// Creates a surfaceless EGL context (Mesa), renders the iron/smoke scene (a lit red cube over a blue clear color)
// into a 128x128 FBO through the WebGL2 binding, writes out.ppm and exits non-zero unless the center pixel is
// predominantly red and a corner pixel is blue.
//
// Usage: three_standalone [--gles] [--out FILE] [--test binding_test.js]

#include "drivers/three/runtime/three_gl.h"
#include "drivers/three/runtime/three_host.h"
#include "drivers/three/runtime/webgl2_binding.h"

#include <EGL/egl.h>
#include <EGL/eglext.h>

#include <chrono>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <string>
#include <vector>

static const int SIZE = 128;

#ifndef EGL_PLATFORM_SURFACELESS_MESA
#define EGL_PLATFORM_SURFACELESS_MESA 0x31DD
#endif

struct Pixel {
	int r, g, b, a;
};

static int fail(const char *p_message) {
	fprintf(stderr, "FAIL: %s\n", p_message);
	return 1;
}

// Registers the JS file as iron/binding_test and calls run(): it returns the list of failed checks.
static int run_binding_test(ThreeHost &p_host, const char *p_path) {
	FILE *f = fopen(p_path, "rb");
	if (!f) {
		return fail("cannot read the binding test");
	}
	std::string source;
	char buffer[4096];
	size_t n;
	while ((n = fread(buffer, 1, sizeof(buffer), f)) > 0) {
		source.append(buffer, n);
	}
	fclose(f);
	if (!p_host.register_module("iron/binding_test", source)) {
		return fail("cannot register the binding test");
	}
	JSContext *ctx = p_host.get_context();
	JSValue ret = p_host.call("iron/binding_test", "run", 0, nullptr);
	if (JS_IsException(ret)) {
		return fail("binding test threw");
	}
	int64_t count = 0;
	JS_GetLength(ctx, ret, &count);
	for (int64_t i = 0; i < count; i++) {
		JSValue e = JS_GetPropertyInt64(ctx, ret, i);
		const char *msg = JS_ToCString(ctx, e);
		fprintf(stderr, "binding test FAIL: %s\n", msg ? msg : "?");
		JS_FreeCString(ctx, msg);
		JS_FreeValue(ctx, e);
	}
	JS_FreeValue(ctx, ret);
	p_host.run_pending_jobs();
	printf("binding test: %lld failure(s)\n", (long long)count);
	return count ? 1 : 0;
}

int main(int argc, char **argv) {
	bool gles = false;
	const char *out_path = "out.ppm";
	const char *test_path = nullptr;
	for (int i = 1; i < argc; i++) {
		if (strcmp(argv[i], "--gles") == 0) {
			gles = true;
		} else if (strcmp(argv[i], "--out") == 0 && i + 1 < argc) {
			out_path = argv[++i];
		} else if (strcmp(argv[i], "--test") == 0 && i + 1 < argc) {
			test_path = argv[++i];
		} else {
			fprintf(stderr, "Usage: %s [--gles] [--out FILE] [--test FILE]\n", argv[0]);
			return 2;
		}
	}

	// EGL.
	typedef EGLDisplay (*GetPlatformDisplayEXT)(EGLenum, void *, const EGLint *);
	GetPlatformDisplayEXT get_platform_display = (GetPlatformDisplayEXT)eglGetProcAddress("eglGetPlatformDisplayEXT");
	if (!get_platform_display) {
		return fail("eglGetPlatformDisplayEXT is not available");
	}
	EGLDisplay display = get_platform_display(EGL_PLATFORM_SURFACELESS_MESA, EGL_DEFAULT_DISPLAY, nullptr);
	if (display == EGL_NO_DISPLAY) {
		return fail("no surfaceless EGL display");
	}
	EGLint major = 0, minor = 0;
	if (!eglInitialize(display, &major, &minor)) {
		return fail("eglInitialize failed");
	}
	printf("EGL %d.%d (%s)\n", major, minor, eglQueryString(display, EGL_VENDOR));

	const EGLint config_attribs[] = {
		EGL_RENDERABLE_TYPE, gles ? EGL_OPENGL_ES3_BIT : EGL_OPENGL_BIT,
		EGL_SURFACE_TYPE, EGL_DONT_CARE,
		EGL_RED_SIZE, 8, EGL_GREEN_SIZE, 8, EGL_BLUE_SIZE, 8, EGL_ALPHA_SIZE, 8,
		EGL_NONE
	};
	EGLConfig config = nullptr;
	EGLint config_count = 0;
	if (!eglChooseConfig(display, config_attribs, &config, 1, &config_count) || config_count < 1) {
		return fail("no EGL config");
	}
	if (!eglBindAPI(gles ? EGL_OPENGL_ES_API : EGL_OPENGL_API)) {
		return fail("eglBindAPI failed");
	}
	const EGLint gl_context_attribs[] = {
		EGL_CONTEXT_MAJOR_VERSION, 3,
		EGL_CONTEXT_MINOR_VERSION, 3,
		EGL_CONTEXT_OPENGL_PROFILE_MASK, EGL_CONTEXT_OPENGL_CORE_PROFILE_BIT,
		EGL_NONE
	};
	const EGLint gles_context_attribs[] = {
		EGL_CONTEXT_MAJOR_VERSION, 3,
		EGL_CONTEXT_MINOR_VERSION, 0,
		EGL_NONE
	};
	EGLContext egl_context = eglCreateContext(display, config, EGL_NO_CONTEXT, gles ? gles_context_attribs : gl_context_attribs);
	if (egl_context == EGL_NO_CONTEXT) {
		return fail("eglCreateContext failed");
	}
	if (!eglMakeCurrent(display, EGL_NO_SURFACE, EGL_NO_SURFACE, egl_context)) {
		return fail("eglMakeCurrent failed");
	}

	if (!(gles ? gladLoadGLES2((GLADloadfunc)eglGetProcAddress) : gladLoadGL((GLADloadfunc)eglGetProcAddress))) {
		return fail("gladLoadGL failed");
	}
	printf("GL_VERSION: %s\nGL_RENDERER: %s\n", glGetString(GL_VERSION), glGetString(GL_RENDERER));

	// Render target (the "window framebuffer" of the runtime).
	GLuint color = 0, depth = 0, fbo = 0;
	glGenTextures(1, &color);
	glBindTexture(GL_TEXTURE_2D, color);
	glTexImage2D(GL_TEXTURE_2D, 0, GL_RGBA8, SIZE, SIZE, 0, GL_RGBA, GL_UNSIGNED_BYTE, nullptr);
	glGenRenderbuffers(1, &depth);
	glBindRenderbuffer(GL_RENDERBUFFER, depth);
	glRenderbufferStorage(GL_RENDERBUFFER, GL_DEPTH24_STENCIL8, SIZE, SIZE);
	glGenFramebuffers(1, &fbo);
	glBindFramebuffer(GL_FRAMEBUFFER, fbo);
	glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, color, 0);
	glFramebufferRenderbuffer(GL_FRAMEBUFFER, GL_DEPTH_STENCIL_ATTACHMENT, GL_RENDERBUFFER, depth);
	if (glCheckFramebufferStatus(GL_FRAMEBUFFER) != GL_FRAMEBUFFER_COMPLETE) {
		return fail("incomplete framebuffer");
	}
	glBindFramebuffer(GL_FRAMEBUFFER, 0);

	int result = 0;
	{
		ThreeHost host;
		host.set_log_function([](ThreeHost::LogLevel p_level, const std::string &p_message) {
			fprintf(stderr, "[%s] %s\n", p_level == ThreeHost::LOG_ERROR ? "error" : (p_level == ThreeHost::LOG_WARNING ? "warning" : "log"), p_message.c_str());
		});
		host.set_default_framebuffer(fbo);
		host.set_canvas_size(SIZE, SIZE);

		// A module registered before initialize(), importing the native iron/gl module.
		host.register_module("iron/test_gl", "import { texture } from 'iron/gl';\n"
											 "export function isTexture(handle) { return texture(handle) instanceof WebGLTexture; }\n"
											 "export function echo(v) { return v; }\n");
		if (!host.initialize()) {
			return fail("ThreeHost::initialize failed");
		}
		printf("WebGL2 binding GL flavor: %s\n", host.get_binding()->is_gles() ? "GLES" : "desktop GL");

		JSContext *ctx = host.get_context();
		JSValue args[2] = { JS_NewInt32(ctx, SIZE), JS_NewInt32(ctx, SIZE) };
		JSValue ret = host.call("iron/smoke", "renderTestScene", 2, args);
		if (JS_IsException(ret)) {
			result = fail("iron/smoke renderTestScene() threw");
		}
		JS_FreeValue(ctx, ret);
		{
			auto t0 = std::chrono::steady_clock::now();
			host.run_pending_jobs();
			double ms = std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - t0).count();
			printf("run_pending_jobs (QuickJS GC + deferred GL deletes): %.2f ms\n", ms);
		}

		// Read back before anything else renders into the framebuffer.
		std::vector<unsigned char> pixels(SIZE * SIZE * 4);
		glBindFramebuffer(GL_FRAMEBUFFER, fbo);
		glReadPixels(0, 0, SIZE, SIZE, GL_RGBA, GL_UNSIGNED_BYTE, pixels.data());
		glBindFramebuffer(GL_FRAMEBUFFER, 0);

		// External texture wrapping.
		int64_t handle = host.wrap_external_texture(color);
		JSValue handle_arg = JS_NewInt64(ctx, handle);
		JSValue is_texture = host.call("iron/test_gl", "isTexture", 1, &handle_arg);
		if (JS_IsException(is_texture) || JS_ToBool(ctx, is_texture) != 1) {
			result = fail("iron/gl texture(handle) did not return a WebGLTexture");
		}
		JS_FreeValue(ctx, is_texture);
		JS_FreeValue(ctx, handle_arg);
		host.release_external_texture(handle);

		if (test_path) {
			result |= run_binding_test(host, test_path);
		}

		GLenum error = glGetError();
		if (error != GL_NO_ERROR) {
			fprintf(stderr, "note: glGetError() = 0x%x after rendering\n", error);
		}

		host.finalize();

		FILE *f = fopen(out_path, "wb");
		if (!f) {
			return fail("cannot write the output file");
		}
		fprintf(f, "P6\n%d %d\n255\n", SIZE, SIZE);
		for (int y = SIZE - 1; y >= 0; y--) {
			for (int x = 0; x < SIZE; x++) {
				fwrite(&pixels[(y * SIZE + x) * 4], 1, 3, f);
			}
		}
		fclose(f);

		auto at = [&](int x, int y) {
			const unsigned char *p = &pixels[(y * SIZE + x) * 4];
			return Pixel{ p[0], p[1], p[2], p[3] };
		};
		Pixel center = at(SIZE / 2, SIZE / 2);
		Pixel corner = at(2, 2);
		printf("center pixel: rgba(%d, %d, %d, %d)\n", center.r, center.g, center.b, center.a);
		printf("corner pixel: rgba(%d, %d, %d, %d)\n", corner.r, corner.g, corner.b, corner.a);
		bool center_red = center.r > 100 && center.r > center.g * 3 && center.r > center.b * 3;
		bool corner_blue = corner.b > 200 && corner.r < 40 && corner.g < 40;
		if (!center_red) {
			result = fail("the center pixel is not predominantly red");
		}
		if (!corner_blue) {
			result = fail("the corner pixel is not blue");
		}
	}

	glDeleteFramebuffers(1, &fbo);
	glDeleteRenderbuffers(1, &depth);
	glDeleteTextures(1, &color);
	eglMakeCurrent(display, EGL_NO_SURFACE, EGL_NO_SURFACE, EGL_NO_CONTEXT);
	eglDestroyContext(display, egl_context);
	eglTerminate(display);
	if (result == 0) {
		printf("PASS (%s)\n", gles ? "GLES 3.0" : "GL 3.3 core");
	}
	return result;
}
