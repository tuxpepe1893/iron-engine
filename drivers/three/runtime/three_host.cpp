/**************************************************************************/
/*  three_host.cpp                                                        */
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

#include "three_host.h"

#include "drivers/three/runtime/webgl2_binding.h"
#include "drivers/three/three_embedded.gen.h"

#include <chrono>
#include <cstring>

// Module names: "three" is three.module.js, "three.core.js" is its dependency, "iron/<name>" are the modules embedded
// from drivers/three/js plus the ones registered at runtime, and "iron/gl" is native.

static ThreeHost *host_of(JSContext *ctx) {
	return static_cast<ThreeHost *>(JS_GetContextOpaque(ctx));
}

// ---------------------------------------------------------------------------------------------------------------------
// Native functions of the shims.
// ---------------------------------------------------------------------------------------------------------------------

static JSValue native_log(JSContext *ctx, JSValueConst this_val, int argc, JSValueConst *argv) {
	int level = 0;
	if (argc > 0) {
		JS_ToInt32(ctx, &level, argv[0]);
	}
	size_t len = 0;
	const char *str = argc > 1 ? JS_ToCStringLen(ctx, &len, argv[1]) : nullptr;
	if (str) {
		host_of(ctx)->log(level == 2 ? ThreeHost::LOG_ERROR : (level == 1 ? ThreeHost::LOG_WARNING : ThreeHost::LOG_INFO), std::string(str, len));
		JS_FreeCString(ctx, str);
	}
	return JS_UNDEFINED;
}

static JSValue native_now(JSContext *ctx, JSValueConst this_val, int argc, JSValueConst *argv) {
	return JS_NewFloat64(ctx, host_of(ctx)->now_ms());
}

static JSValue native_set_timer(JSContext *ctx, JSValueConst this_val, int argc, JSValueConst *argv) {
	if (argc < 1 || !JS_IsFunction(ctx, argv[0])) {
		return JS_ThrowTypeError(ctx, "setTimeout: the callback must be a function");
	}
	double delay = 0;
	if (argc > 1) {
		JS_ToFloat64(ctx, &delay, argv[1]);
	}
	bool repeat = argc > 2 && JS_ToBool(ctx, argv[2]);
	return JS_NewInt32(ctx, host_of(ctx)->add_timer(argv[0], delay, repeat));
}

static JSValue native_clear_timer(JSContext *ctx, JSValueConst this_val, int argc, JSValueConst *argv) {
	int id = 0;
	if (argc > 0 && JS_ToInt32(ctx, &id, argv[0]) == 0) {
		host_of(ctx)->clear_timer(id);
	}
	return JS_UNDEFINED;
}

static JSValue native_get_context(JSContext *ctx, JSValueConst this_val, int argc, JSValueConst *argv) {
	ThreeHost *host = host_of(ctx);
	if (!host->get_binding()) {
		return JS_NULL;
	}
	return host->get_binding()->create_context(argc > 0 ? argv[0] : JS_UNDEFINED);
}

static JSValue native_canvas_width(JSContext *ctx, JSValueConst this_val, int argc, JSValueConst *argv) {
	ThreeWebGL2Binding *b = host_of(ctx)->get_binding();
	return JS_NewInt32(ctx, b ? b->get_canvas_width() : 0);
}

static JSValue native_canvas_height(JSContext *ctx, JSValueConst this_val, int argc, JSValueConst *argv) {
	ThreeWebGL2Binding *b = host_of(ctx)->get_binding();
	return JS_NewInt32(ctx, b ? b->get_canvas_height() : 0);
}

static JSValue native_set_canvas_size(JSContext *ctx, JSValueConst this_val, int argc, JSValueConst *argv) {
	int w = 0, h = 0;
	if (argc > 1 && JS_ToInt32(ctx, &w, argv[0]) == 0 && JS_ToInt32(ctx, &h, argv[1]) == 0) {
		host_of(ctx)->set_canvas_size(w, h);
	}
	return JS_UNDEFINED;
}

// iron/gl: texture(handle), canvas, context.
static JSValue gl_module_texture(JSContext *ctx, JSValueConst this_val, int argc, JSValueConst *argv) {
	int64_t handle = 0;
	if (argc > 0) {
		JS_ToInt64Ext(ctx, &handle, argv[0]);
	}
	ThreeWebGL2Binding *b = host_of(ctx)->get_binding();
	JSValue tex = b ? b->get_external_texture(handle) : JS_UNDEFINED;
	if (JS_IsUndefined(tex)) {
		return JS_ThrowRangeError(ctx, "iron/gl texture(): invalid texture handle %lld", (long long)handle);
	}
	return tex;
}

static int gl_module_init(JSContext *ctx, JSModuleDef *m) {
	ThreeHost *host = host_of(ctx);
	JS_SetModuleExport(ctx, m, "texture", JS_NewCFunction(ctx, gl_module_texture, "texture", 1));
	JSValue canvas = host->get_canvas();
	JS_SetModuleExport(ctx, m, "canvas", JS_DupValue(ctx, canvas));
	JS_SetModuleExport(ctx, m, "context", host->get_binding()->create_context(canvas));
	return 0;
}

// ---------------------------------------------------------------------------------------------------------------------
// Module loader callbacks.
// ---------------------------------------------------------------------------------------------------------------------

static void promise_rejection_cb(JSContext *ctx, JSValueConst promise, JSValueConst reason, bool is_handled, void *opaque) {
	ThreeHost *host = static_cast<ThreeHost *>(opaque);
	if (is_handled) {
		return;
	}
	std::string message;
	size_t len = 0;
	const char *str = JS_ToCStringLen(ctx, &len, reason);
	if (str) {
		message.assign(str, len);
		JS_FreeCString(ctx, str);
	} else {
		JS_FreeValue(ctx, JS_GetException(ctx));
		message = "<unprintable reason>";
	}
	if (JS_IsObject(reason)) {
		JSValue stack = JS_GetPropertyStr(ctx, reason, "stack");
		if (JS_IsString(stack)) {
			str = JS_ToCStringLen(ctx, &len, stack);
			if (str) {
				message += "\n" + std::string(str, len);
				JS_FreeCString(ctx, str);
			}
		}
		JS_FreeValue(ctx, stack);
	}
	host->log(ThreeHost::LOG_ERROR, "three.js runtime: unhandled promise rejection: " + message);
}

static char *module_normalize_cb(JSContext *ctx, const char *base_name, const char *name, void *opaque) {
	return static_cast<ThreeHost *>(opaque)->normalize_module_name(base_name, name);
}

static JSModuleDef *module_loader_cb(JSContext *ctx, const char *name, void *opaque) {
	return static_cast<ThreeHost *>(opaque)->load_module(name);
}

char *ThreeHost::normalize_module_name(const char *p_base, const char *p_name) {
	std::string n = p_name;
	if (n.compare(0, 2, "./") == 0 || n.compare(0, 3, "../") == 0) {
		std::string base = p_base ? p_base : "";
		size_t slash = base.rfind('/');
		n = (slash == std::string::npos ? std::string() : base.substr(0, slash + 1)) + n;
	}
	// Collapse "." and ".." segments.
	std::vector<std::string> parts;
	size_t pos = 0;
	while (pos <= n.size()) {
		size_t slash = n.find('/', pos);
		std::string part = n.substr(pos, slash == std::string::npos ? std::string::npos : slash - pos);
		if (part == "..") {
			if (!parts.empty()) {
				parts.pop_back();
			}
		} else if (part != "." && !part.empty()) {
			parts.push_back(part);
		}
		if (slash == std::string::npos) {
			break;
		}
		pos = slash + 1;
	}
	n.clear();
	for (size_t i = 0; i < parts.size(); i++) {
		n += (i ? "/" : "") + parts[i];
	}
	if (n == "three.module.js") {
		n = "three";
	} else if (n.size() > 3 && n.compare(0, 4, "iron/") == 0 && n.size() > 7 && n.compare(n.size() - 3, 3, ".js") == 0) {
		n.resize(n.size() - 3);
	}
	return js_strdup(context, n.c_str());
}

bool ThreeHost::find_source(const std::string &p_name, const char *&r_data, size_t &r_size) const {
	auto it = registered_sources.find(p_name);
	if (it != registered_sources.end()) {
		r_data = it->second.c_str();
		r_size = it->second.size();
		return true;
	}
	const char *embedded_name = p_name == "three" ? "three.module.js" : p_name.c_str();
	for (int i = 0; i < three_embedded_module_count; i++) {
		if (strcmp(three_embedded_modules[i].name, embedded_name) == 0) {
			r_data = reinterpret_cast<const char *>(three_embedded_modules[i].data);
			r_size = three_embedded_modules[i].size;
			return true;
		}
	}
	return false;
}

// Compiles a module and returns the module value (to be passed to JS_EvalFunction or freed).
JSValue ThreeHost::compile_module(const std::string &p_name) {
	const char *data = nullptr;
	size_t size = 0;
	if (!find_source(p_name, data, size)) {
		return JS_ThrowReferenceError(context, "could not find module '%s'", p_name.c_str());
	}
	return JS_Eval(context, data, size, p_name.c_str(), JS_EVAL_TYPE_MODULE | JS_EVAL_FLAG_COMPILE_ONLY);
}

JSModuleDef *ThreeHost::load_module(const char *p_name) {
	JSValue val = compile_module(p_name);
	if (JS_IsException(val)) {
		return nullptr;
	}
	JSModuleDef *m = static_cast<JSModuleDef *>(JS_VALUE_GET_PTR(val));
	JS_FreeValue(context, val);
	modules[p_name] = m;
	return m;
}

// Loads and evaluates a module if needed. Reports errors and returns nullptr on failure.
JSModuleDef *ThreeHost::ensure_module(const std::string &p_name) {
	auto it = modules.find(p_name);
	if (it != modules.end()) {
		return it->second;
	}
	JSValue val = compile_module(p_name);
	if (JS_IsException(val)) {
		report_exception(("Could not load module '" + p_name + "'").c_str());
		return nullptr;
	}
	JSModuleDef *m = static_cast<JSModuleDef *>(JS_VALUE_GET_PTR(val));
	modules[p_name] = m;
	JSValue ret = JS_EvalFunction(context, val);
	if (JS_IsException(ret)) {
		modules.erase(p_name);
		report_exception(("Could not evaluate module '" + p_name + "'").c_str());
		return nullptr;
	}
	JSValue settled = settle_promise(ret);
	if (JS_IsException(settled)) {
		modules.erase(p_name);
		log(LOG_ERROR, "three.js runtime: Could not evaluate module '" + p_name + "'");
		return nullptr;
	}
	JS_FreeValue(context, settled);
	return m;
}

// ---------------------------------------------------------------------------------------------------------------------
// Host.
// ---------------------------------------------------------------------------------------------------------------------

ThreeHost::ThreeHost() {
}

ThreeHost::~ThreeHost() {
	finalize();
}

double ThreeHost::now_ms() const {
	using namespace std::chrono;
	double t = (double)duration_cast<microseconds>(steady_clock::now().time_since_epoch()).count() / 1000.0;
	return t - start_time_ms;
}

void ThreeHost::log(LogLevel p_level, const std::string &p_message) {
	if (log_function) {
		log_function(p_level, p_message);
	}
}

void ThreeHost::report_exception(const char *p_what) {
	if (!context) {
		return;
	}
	JSValue exc = JS_GetException(context);
	std::string message;
	std::string stack;
	size_t len = 0;
	const char *str = JS_ToCStringLen(context, &len, exc);
	if (str) {
		message.assign(str, len);
		JS_FreeCString(context, str);
	} else {
		JS_FreeValue(context, JS_GetException(context));
		message = "<exception that cannot be converted to a string>";
	}
	if (JS_IsObject(exc)) {
		JSValue st = JS_GetPropertyStr(context, exc, "stack");
		if (JS_IsString(st)) {
			str = JS_ToCStringLen(context, &len, st);
			if (str) {
				stack.assign(str, len);
				JS_FreeCString(context, str);
			}
		}
		JS_FreeValue(context, st);
	}
	JS_FreeValue(context, exc);
	std::string out = "three.js runtime: ";
	if (p_what) {
		out += std::string(p_what) + ": ";
	}
	out += message;
	if (!stack.empty()) {
		out += "\n" + stack;
	}
	log(LOG_ERROR, out);
}

void ThreeHost::drain_jobs() {
	for (;;) {
		JSContext *job_ctx = nullptr;
		int r = JS_ExecutePendingJob(runtime, &job_ctx);
		if (r == 0) {
			break;
		}
		if (r < 0) {
			report_exception("Unhandled exception in a job");
		}
	}
}

// Runs jobs until the promise settles. Consumes the promise. Returns the result, or JS_EXCEPTION if it was rejected
// (the rejection tracker has logged the reason, there is no pending exception).
JSValue ThreeHost::settle_promise(JSValue p_promise) {
	drain_jobs();
	JSValue result;
	switch (JS_PromiseState(context, p_promise)) {
		case JS_PROMISE_FULFILLED:
			result = JS_PromiseResult(context, p_promise);
			break;
		case JS_PROMISE_REJECTED:
			// The rejection tracker already logged the reason with its stack.
			JS_FreeValue(context, JS_PromiseResult(context, p_promise));
			result = JS_EXCEPTION;
			break;
		default:
			log(LOG_WARNING, "three.js runtime: a promise is still pending after running all jobs (top-level await on something that never resolves?)");
			result = JS_UNDEFINED;
			break;
	}
	JS_FreeValue(context, p_promise);
	return result;
}

bool ThreeHost::install_shims() {
	JSValue native = JS_NewObject(context);
	JS_SetPropertyStr(context, native, "log", JS_NewCFunction(context, native_log, "log", 2));
	JS_SetPropertyStr(context, native, "now", JS_NewCFunction(context, native_now, "now", 0));
	JS_SetPropertyStr(context, native, "setTimer", JS_NewCFunction(context, native_set_timer, "setTimer", 3));
	JS_SetPropertyStr(context, native, "clearTimer", JS_NewCFunction(context, native_clear_timer, "clearTimer", 1));
	JS_SetPropertyStr(context, native, "getContext", JS_NewCFunction(context, native_get_context, "getContext", 1));
	JS_SetPropertyStr(context, native, "canvasWidth", JS_NewCFunction(context, native_canvas_width, "canvasWidth", 0));
	JS_SetPropertyStr(context, native, "canvasHeight", JS_NewCFunction(context, native_canvas_height, "canvasHeight", 0));
	JS_SetPropertyStr(context, native, "setCanvasSize", JS_NewCFunction(context, native_set_canvas_size, "setCanvasSize", 2));

	bool ok = false;
	JSModuleDef *m = ensure_module("iron/shims");
	if (m) {
		JSValue ns = JS_GetModuleNamespace(context, m);
		JSValue install = JS_GetPropertyStr(context, ns, "install");
		JS_FreeValue(context, ns);
		if (JS_IsFunction(context, install)) {
			JSValue ret = JS_Call(context, install, JS_UNDEFINED, 1, &native);
			if (JS_IsException(ret)) {
				report_exception("Installing the browser shims failed");
			} else {
				canvas = ret;
				ok = true;
			}
		} else {
			log(LOG_ERROR, "three.js runtime: iron/shims does not export install()");
		}
		JS_FreeValue(context, install);
	}
	JS_FreeValue(context, native);
	return ok;
}

bool ThreeHost::install_gl_module() {
	JSModuleDef *m = JS_NewCModule(context, "iron/gl", gl_module_init);
	if (!m) {
		report_exception("Creating iron/gl failed");
		return false;
	}
	JS_AddModuleExport(context, m, "texture");
	JS_AddModuleExport(context, m, "canvas");
	JS_AddModuleExport(context, m, "context");
	modules["iron/gl"] = m;
	JSValue ret = JS_EvalFunction(context, JS_DupValue(context, JS_MKPTR(JS_TAG_MODULE, m)));
	if (JS_IsException(ret)) {
		report_exception("Evaluating iron/gl failed");
		return false;
	}
	JSValue settled = settle_promise(ret);
	if (JS_IsException(settled)) {
		return false;
	}
	JS_FreeValue(context, settled);
	return true;
}

bool ThreeHost::initialize() {
	if (runtime) {
		return true;
	}
	start_time_ms = 0;
	start_time_ms = now_ms();

	runtime = JS_NewRuntime();
	if (!runtime) {
		log(LOG_ERROR, "three.js runtime: could not create the QuickJS runtime");
		return false;
	}
	JS_SetMaxStackSize(runtime, 4 * 1024 * 1024);
	JS_SetRuntimeOpaque(runtime, this);
	context = JS_NewContext(runtime);
	if (!context) {
		log(LOG_ERROR, "three.js runtime: could not create the QuickJS context");
		JS_FreeRuntime(runtime);
		runtime = nullptr;
		return false;
	}
	JS_SetContextOpaque(context, this);
	JS_SetModuleLoaderFunc(runtime, module_normalize_cb, module_loader_cb, this);
	JS_SetHostPromiseRejectionTracker(runtime, promise_rejection_cb, this);

	binding = new ThreeWebGL2Binding(context);
	binding->set_default_framebuffer(pending_fbo);
	binding->set_canvas_size(pending_width, pending_height);

	bool ok = install_shims() && install_gl_module();
	if (ok) {
		ok = ensure_module("three") != nullptr;
	}
	for (size_t i = 0; ok && i < registration_order.size(); i++) {
		ok = ensure_module(registration_order[i]) != nullptr;
	}
	if (!ok) {
		finalize();
		return false;
	}
	return true;
}

void ThreeHost::finalize() {
	if (!runtime) {
		return;
	}
	for (Timer &t : timers) {
		JS_FreeValue(context, t.function);
	}
	timers.clear();
	JS_FreeValue(context, canvas);
	canvas = JS_UNDEFINED;
	modules.clear();
	if (binding) {
		// Deletes the remaining GL objects: the GL context must still be current.
		delete binding;
		binding = nullptr;
	}
	JS_FreeContext(context);
	context = nullptr;
	JS_FreeRuntime(runtime);
	runtime = nullptr;
}

bool ThreeHost::register_module(const std::string &p_name, const std::string &p_source) {
	if (modules.count(p_name)) {
		log(LOG_ERROR, "three.js runtime: the module '" + p_name + "' was already loaded and cannot be replaced");
		return false;
	}
	if (!registered_sources.count(p_name)) {
		registration_order.push_back(p_name);
	}
	registered_sources[p_name] = p_source;
	if (runtime) {
		return ensure_module(p_name) != nullptr;
	}
	return true;
}

JSValue ThreeHost::call(const std::string &p_module, const std::string &p_function, int p_argc, JSValueConst *p_argv) {
	if (!runtime) {
		log(LOG_ERROR, "three.js runtime: call() before initialize()");
		return JS_EXCEPTION;
	}
	JSModuleDef *m = ensure_module(p_module);
	if (!m) {
		return JS_EXCEPTION;
	}
	JSValue ns = JS_GetModuleNamespace(context, m);
	JSValue fn = JS_GetPropertyStr(context, ns, p_function.c_str());
	JS_FreeValue(context, ns);
	if (!JS_IsFunction(context, fn)) {
		JS_FreeValue(context, fn);
		log(LOG_ERROR, "three.js runtime: module '" + p_module + "' does not export a function named '" + p_function + "'");
		return JS_EXCEPTION;
	}
	JSValue ret = JS_Call(context, fn, JS_UNDEFINED, p_argc, p_argv);
	JS_FreeValue(context, fn);
	if (JS_IsException(ret)) {
		report_exception((p_module + "." + p_function + "() failed").c_str());
		return ret;
	}
	if (JS_IsPromise(ret)) {
		ret = settle_promise(ret);
		if (JS_IsException(ret)) {
			log(LOG_ERROR, "three.js runtime: " + p_module + "." + p_function + "() rejected");
		}
	}
	return ret;
}

void ThreeHost::set_default_framebuffer(uint32_t p_fbo) {
	pending_fbo = p_fbo;
	if (binding) {
		binding->set_default_framebuffer(p_fbo);
	}
}

uint32_t ThreeHost::get_default_framebuffer() const {
	return binding ? binding->get_default_framebuffer() : pending_fbo;
}

void ThreeHost::set_canvas_size(int p_width, int p_height) {
	pending_width = p_width;
	pending_height = p_height;
	if (binding) {
		binding->set_canvas_size(p_width, p_height);
	}
}

int64_t ThreeHost::wrap_external_texture(uint32_t p_gl_texture) {
	return binding ? binding->wrap_external_texture(p_gl_texture) : 0;
}

void ThreeHost::release_external_texture(int64_t p_handle) {
	if (binding) {
		binding->release_external_texture(p_handle);
	}
}

int ThreeHost::add_timer(JSValueConst p_function, double p_delay_ms, bool p_repeat) {
	Timer t;
	t.id = next_timer_id++;
	double delay = p_delay_ms < 0 ? 0 : p_delay_ms;
	t.due = now_ms() + delay;
	t.interval = p_repeat ? (delay < 1 ? 1 : delay) : -1;
	t.function = JS_DupValue(context, p_function);
	timers.push_back(t);
	return t.id;
}

void ThreeHost::clear_timer(int p_id) {
	for (size_t i = 0; i < timers.size(); i++) {
		if (timers[i].id == p_id) {
			JS_FreeValue(context, timers[i].function);
			timers.erase(timers.begin() + i);
			return;
		}
	}
}

void ThreeHost::run_pending_jobs() {
	if (!runtime) {
		return;
	}
	double now = now_ms();
	std::vector<int> due;
	for (const Timer &t : timers) {
		if (t.due <= now) {
			due.push_back(t.id);
		}
	}
	for (int id : due) {
		for (size_t i = 0; i < timers.size(); i++) {
			if (timers[i].id != id) {
				continue;
			}
			JSValue fn = JS_DupValue(context, timers[i].function);
			if (timers[i].interval < 0) {
				JS_FreeValue(context, timers[i].function);
				timers.erase(timers.begin() + i);
			} else {
				timers[i].due = now + timers[i].interval;
			}
			JSValue ret = JS_Call(context, fn, JS_UNDEFINED, 0, nullptr);
			if (JS_IsException(ret)) {
				report_exception("Exception in a timer callback");
			}
			JS_FreeValue(context, ret);
			JS_FreeValue(context, fn);
			break;
		}
	}
	drain_jobs();
	JS_RunGC(runtime);
	if (binding) {
		binding->collect_garbage_objects();
	}
}
