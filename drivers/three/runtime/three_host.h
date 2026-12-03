/**************************************************************************/
/*  three_host.h                                                          */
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

// The engine independent half of the three.js runtime: one QuickJS runtime and context, the ES module loader
// (embedded three.js and iron/* modules plus runtime registered modules), the browser shims and the WebGL2 binding.
//
// ThreeRuntime (three_runtime.cpp) wraps this class and adds the Godot Variant conversions. This class must not
// include any Godot core header: the standalone headless harness in drivers/three/tests/standalone compiles it
// with nothing but QuickJS and glad.

#include "quickjs.h"

#include <cstdint>
#include <functional>
#include <map>
#include <string>
#include <vector>

class ThreeWebGL2Binding;

class ThreeHost {
public:
	enum LogLevel {
		LOG_INFO,
		LOG_WARNING,
		LOG_ERROR,
	};

	typedef std::function<void(LogLevel p_level, const std::string &p_message)> LogFunction;

	ThreeHost();
	~ThreeHost();

	void set_log_function(const LogFunction &p_log) { log_function = p_log; }

	// Creates the runtime, the shims and the WebGL2 binding (the GL context must be current), then evaluates
	// three.js and every module registered so far. Returns false (after logging) on failure.
	bool initialize();
	void finalize();
	bool is_initialized() const { return runtime != nullptr; }

	// Registers an in-memory ES module. Evaluated immediately when already initialized.
	bool register_module(const std::string &p_name, const std::string &p_source);

	// Calls the exported function p_function of module p_module. Returns a new reference to the result, or
	// JS_EXCEPTION after logging the error (message and stack). Promises returned by the function are awaited.
	JSValue call(const std::string &p_module, const std::string &p_function, int p_argc, JSValueConst *p_argv);

	JSContext *get_context() const { return context; }
	ThreeWebGL2Binding *get_binding() const { return binding; }
	// The fake HTMLCanvasElement (borrowed reference).
	JSValue get_canvas() const { return canvas; }

	void set_default_framebuffer(uint32_t p_fbo);
	uint32_t get_default_framebuffer() const;
	void set_canvas_size(int p_width, int p_height);

	int64_t wrap_external_texture(uint32_t p_gl_texture);
	void release_external_texture(int64_t p_handle);

	// Timers, promise jobs, garbage collection and deferred GL object deletion.
	void run_pending_jobs();

	// Logs the pending exception of the context (message and stack) and clears it.
	void report_exception(const char *p_what = nullptr);
	void log(LogLevel p_level, const std::string &p_message);

	// Module loader internals (called from the QuickJS callbacks).
	char *normalize_module_name(const char *p_base, const char *p_name);
	JSModuleDef *load_module(const char *p_name);

	// Native functions exposed to the shims (called from the QuickJS callbacks).
	double now_ms() const;
	int add_timer(JSValueConst p_function, double p_delay_ms, bool p_repeat);
	void clear_timer(int p_id);

private:
	struct Timer {
		int id;
		double due;
		double interval; // < 0: one shot.
		JSValue function;
	};

	JSRuntime *runtime = nullptr;
	JSContext *context = nullptr;
	ThreeWebGL2Binding *binding = nullptr;
	LogFunction log_function;

	std::map<std::string, std::string> registered_sources;
	std::vector<std::string> registration_order;
	std::map<std::string, JSModuleDef *> modules;
	std::vector<Timer> timers;
	int next_timer_id = 1;
	double start_time_ms = 0;

	uint32_t pending_fbo = 0;
	int pending_width = 300;
	int pending_height = 150;
	JSValue canvas = JS_UNDEFINED;

	JSValue compile_module(const std::string &p_name);
	JSModuleDef *ensure_module(const std::string &p_name);
	bool install_shims();
	bool install_gl_module();
	bool find_source(const std::string &p_name, const char *&r_data, size_t &r_size) const;
	JSValue settle_promise(JSValue p_promise);
	void drain_jobs();
};
