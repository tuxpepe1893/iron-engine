/**************************************************************************/
/*  three_runtime.cpp                                                     */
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

#include "three_runtime.h"

#include "core/error/error_macros.h"
#include "core/math/math_funcs.h"
#include "core/string/print_string.h"
#include "core/variant/dictionary.h"
#include "drivers/three/runtime/three_host.h"
#include "drivers/three/runtime/webgl2_binding.h"

#include <cstring>
#include <vector>

ThreeRuntime *ThreeRuntime::singleton = nullptr;

static ThreeHost *host = nullptr;

// ---------------------------------------------------------------------------------------------------------------------
// Variant <-> JS conversions.
// ---------------------------------------------------------------------------------------------------------------------

static const int MAX_CONVERSION_DEPTH = 32;

static JSValue string_to_js(JSContext *ctx, const String &p_string) {
	CharString utf8 = p_string.utf8();
	return JS_NewStringLen(ctx, utf8.get_data(), utf8.length());
}

static JSValue floats_to_js_array(JSContext *ctx, const double *p_values, int p_count) {
	JSValue arr = JS_NewArray(ctx);
	for (int i = 0; i < p_count; i++) {
		JS_SetPropertyUint32(ctx, arr, i, JS_NewFloat64(ctx, p_values[i]));
	}
	return arr;
}

static JSValue ints_to_js_array(JSContext *ctx, const int64_t *p_values, int p_count) {
	JSValue arr = JS_NewArray(ctx);
	for (int i = 0; i < p_count; i++) {
		JS_SetPropertyUint32(ctx, arr, i, JS_NewInt64(ctx, p_values[i]));
	}
	return arr;
}

// Creates `new <TypedArray>(buffer)` with a copy of the data.
static JSValue new_typed_array(JSContext *ctx, JSTypedArrayEnum p_type, const void *p_data, size_t p_count, size_t p_element_size) {
	static const uint8_t empty = 0;
	JSValue buffer = JS_NewArrayBufferCopy(ctx, p_count ? static_cast<const uint8_t *>(p_data) : &empty, p_count * p_element_size);
	if (JS_IsException(buffer)) {
		return buffer;
	}
	JSValue arr = JS_NewTypedArray(ctx, 1, &buffer, p_type);
	JS_FreeValue(ctx, buffer);
	return arr;
}

static JSValue variant_to_js(JSContext *ctx, const Variant &p_value, int p_depth) {
	if (p_depth > MAX_CONVERSION_DEPTH) {
		WARN_PRINT("ThreeRuntime: Variant nesting is too deep (cyclic Array or Dictionary?), passing null.");
		return JS_NULL;
	}
	switch (p_value.get_type()) {
		case Variant::NIL:
			return JS_NULL;
		case Variant::BOOL:
			return JS_NewBool(ctx, (bool)p_value);
		case Variant::INT:
			return JS_NewInt64(ctx, (int64_t)p_value);
		case Variant::FLOAT:
			return JS_NewFloat64(ctx, (double)p_value);
		case Variant::STRING:
		case Variant::STRING_NAME:
		case Variant::NODE_PATH:
			return string_to_js(ctx, p_value);

		case Variant::VECTOR2: {
			Vector2 v = p_value;
			const double a[] = { v.x, v.y };
			return floats_to_js_array(ctx, a, 2);
		}
		case Variant::VECTOR2I: {
			Vector2i v = p_value;
			const int64_t a[] = { v.x, v.y };
			return ints_to_js_array(ctx, a, 2);
		}
		case Variant::VECTOR3: {
			Vector3 v = p_value;
			const double a[] = { v.x, v.y, v.z };
			return floats_to_js_array(ctx, a, 3);
		}
		case Variant::VECTOR3I: {
			Vector3i v = p_value;
			const int64_t a[] = { v.x, v.y, v.z };
			return ints_to_js_array(ctx, a, 3);
		}
		case Variant::VECTOR4: {
			Vector4 v = p_value;
			const double a[] = { v.x, v.y, v.z, v.w };
			return floats_to_js_array(ctx, a, 4);
		}
		case Variant::VECTOR4I: {
			Vector4i v = p_value;
			const int64_t a[] = { v.x, v.y, v.z, v.w };
			return ints_to_js_array(ctx, a, 4);
		}
		case Variant::COLOR: {
			Color v = p_value;
			const double a[] = { v.r, v.g, v.b, v.a };
			return floats_to_js_array(ctx, a, 4);
		}
		case Variant::QUATERNION: {
			Quaternion v = p_value;
			const double a[] = { v.x, v.y, v.z, v.w };
			return floats_to_js_array(ctx, a, 4);
		}
		case Variant::PLANE: {
			Plane v = p_value;
			const double a[] = { v.normal.x, v.normal.y, v.normal.z, v.d };
			return floats_to_js_array(ctx, a, 4);
		}
		case Variant::RECT2: {
			Rect2 v = p_value;
			const double a[] = { v.position.x, v.position.y, v.size.x, v.size.y };
			return floats_to_js_array(ctx, a, 4);
		}
		case Variant::RECT2I: {
			Rect2i v = p_value;
			const int64_t a[] = { v.position.x, v.position.y, v.size.x, v.size.y };
			return ints_to_js_array(ctx, a, 4);
		}
		case Variant::AABB: {
			AABB v = p_value;
			const double a[] = { v.position.x, v.position.y, v.position.z, v.size.x, v.size.y, v.size.z };
			return floats_to_js_array(ctx, a, 6);
		}
		case Variant::TRANSFORM2D: {
			Transform2D v = p_value;
			const double a[] = { v[0].x, v[0].y, v[1].x, v[1].y, v[2].x, v[2].y };
			return floats_to_js_array(ctx, a, 6);
		}
		case Variant::BASIS: {
			// Column-major, like Matrix3.fromArray.
			Basis v = p_value;
			double a[9];
			for (int c = 0; c < 3; c++) {
				Vector3 col = v.get_column(c);
				a[c * 3 + 0] = col.x;
				a[c * 3 + 1] = col.y;
				a[c * 3 + 2] = col.z;
			}
			return floats_to_js_array(ctx, a, 9);
		}
		case Variant::TRANSFORM3D: {
			// Column-major 4x4 (Matrix4.fromArray layout).
			Transform3D v = p_value;
			double a[16];
			for (int c = 0; c < 3; c++) {
				Vector3 col = v.basis.get_column(c);
				a[c * 4 + 0] = col.x;
				a[c * 4 + 1] = col.y;
				a[c * 4 + 2] = col.z;
				a[c * 4 + 3] = 0.0;
			}
			a[12] = v.origin.x;
			a[13] = v.origin.y;
			a[14] = v.origin.z;
			a[15] = 1.0;
			return floats_to_js_array(ctx, a, 16);
		}
		case Variant::PROJECTION: {
			Projection v = p_value;
			double a[16];
			for (int c = 0; c < 4; c++) {
				for (int r = 0; r < 4; r++) {
					a[c * 4 + r] = v.columns[c][r];
				}
			}
			return floats_to_js_array(ctx, a, 16);
		}

		case Variant::PACKED_BYTE_ARRAY: {
			PackedByteArray v = p_value;
			return new_typed_array(ctx, JS_TYPED_ARRAY_UINT8, v.ptr(), v.size(), 1);
		}
		case Variant::PACKED_INT32_ARRAY: {
			PackedInt32Array v = p_value;
			return new_typed_array(ctx, JS_TYPED_ARRAY_INT32, v.ptr(), v.size(), sizeof(int32_t));
		}
		case Variant::PACKED_INT64_ARRAY: {
			PackedInt64Array v = p_value;
			return new_typed_array(ctx, JS_TYPED_ARRAY_BIG_INT64, v.ptr(), v.size(), sizeof(int64_t));
		}
		case Variant::PACKED_FLOAT32_ARRAY: {
			PackedFloat32Array v = p_value;
			return new_typed_array(ctx, JS_TYPED_ARRAY_FLOAT32, v.ptr(), v.size(), sizeof(float));
		}
		case Variant::PACKED_FLOAT64_ARRAY: {
			PackedFloat64Array v = p_value;
			return new_typed_array(ctx, JS_TYPED_ARRAY_FLOAT64, v.ptr(), v.size(), sizeof(double));
		}
		case Variant::PACKED_VECTOR2_ARRAY: {
			PackedVector2Array v = p_value;
			std::vector<float> data;
			data.reserve(v.size() * 2);
			for (const Vector2 &e : v) {
				data.push_back(e.x);
				data.push_back(e.y);
			}
			return new_typed_array(ctx, JS_TYPED_ARRAY_FLOAT32, data.data(), data.size(), sizeof(float));
		}
		case Variant::PACKED_VECTOR3_ARRAY: {
			PackedVector3Array v = p_value;
			std::vector<float> data;
			data.reserve(v.size() * 3);
			for (const Vector3 &e : v) {
				data.push_back(e.x);
				data.push_back(e.y);
				data.push_back(e.z);
			}
			return new_typed_array(ctx, JS_TYPED_ARRAY_FLOAT32, data.data(), data.size(), sizeof(float));
		}
		case Variant::PACKED_VECTOR4_ARRAY: {
			PackedVector4Array v = p_value;
			std::vector<float> data;
			data.reserve(v.size() * 4);
			for (const Vector4 &e : v) {
				data.push_back(e.x);
				data.push_back(e.y);
				data.push_back(e.z);
				data.push_back(e.w);
			}
			return new_typed_array(ctx, JS_TYPED_ARRAY_FLOAT32, data.data(), data.size(), sizeof(float));
		}
		case Variant::PACKED_COLOR_ARRAY: {
			PackedColorArray v = p_value;
			std::vector<float> data;
			data.reserve(v.size() * 4);
			for (const Color &e : v) {
				data.push_back(e.r);
				data.push_back(e.g);
				data.push_back(e.b);
				data.push_back(e.a);
			}
			return new_typed_array(ctx, JS_TYPED_ARRAY_FLOAT32, data.data(), data.size(), sizeof(float));
		}
		case Variant::PACKED_STRING_ARRAY: {
			PackedStringArray v = p_value;
			JSValue arr = JS_NewArray(ctx);
			for (int i = 0; i < v.size(); i++) {
				JS_SetPropertyUint32(ctx, arr, i, string_to_js(ctx, v[i]));
			}
			return arr;
		}

		case Variant::ARRAY: {
			Array a = p_value;
			JSValue arr = JS_NewArray(ctx);
			for (int i = 0; i < a.size(); i++) {
				JS_SetPropertyUint32(ctx, arr, i, variant_to_js(ctx, a[i], p_depth + 1));
			}
			return arr;
		}
		case Variant::DICTIONARY: {
			Dictionary d = p_value;
			JSValue obj = JS_NewObject(ctx);
			for (const KeyValue<Variant, Variant> &kv : d) {
				CharString key = String(kv.key).utf8();
				JS_SetPropertyStr(ctx, obj, key.get_data(), variant_to_js(ctx, kv.value, p_depth + 1));
			}
			return obj;
		}

		default:
			// Objects, Callables, RIDs...: no JS counterpart. Pass the string form so that nothing is lost silently.
			WARN_PRINT(vformat("ThreeRuntime: Variant type '%s' has no JS counterpart, passing its string form.", Variant::get_type_name(p_value.get_type())));
			return string_to_js(ctx, p_value.operator String());
	}
}

struct TypedView {
	const uint8_t *ptr = nullptr;
	size_t byte_length = 0;
	size_t bytes_per_element = 1;
};

static bool get_typed_view(JSContext *ctx, JSValueConst p_val, TypedView &r_view) {
	if (JS_IsArrayBuffer(p_val)) {
		size_t size = 0;
		uint8_t *p = JS_GetArrayBuffer(ctx, &size, p_val);
		r_view.ptr = p;
		r_view.byte_length = size;
		r_view.bytes_per_element = 1;
		return p != nullptr || size == 0;
	}
	size_t offset = 0, length = 0, bpe = 1;
	JSValue buffer = JS_GetTypedArrayBuffer(ctx, p_val, &offset, &length, &bpe);
	if (JS_IsException(buffer)) {
		JS_FreeValue(ctx, JS_GetException(ctx));
		return false;
	}
	size_t size = 0;
	uint8_t *p = JS_GetArrayBuffer(ctx, &size, buffer);
	JS_FreeValue(ctx, buffer);
	r_view.ptr = p ? p + offset : nullptr;
	r_view.byte_length = length;
	r_view.bytes_per_element = bpe;
	return p != nullptr || length == 0;
}

template <typename T, typename Source>
static Variant widen_to_packed_int(const TypedView &p_view) {
	size_t count = p_view.byte_length / sizeof(Source);
	T out;
	out.resize(count);
	for (size_t i = 0; i < count; i++) {
		Source s;
		memcpy(&s, p_view.ptr + i * sizeof(Source), sizeof(Source));
		out.write[i] = s;
	}
	return out;
}

static Variant js_to_variant(JSContext *ctx, JSValueConst p_val, int p_depth) {
	if (p_depth > MAX_CONVERSION_DEPTH) {
		WARN_PRINT("ThreeRuntime: JS value nesting is too deep (cyclic object?), returning null.");
		return Variant();
	}
	if (JS_IsNull(p_val) || JS_IsUndefined(p_val)) {
		return Variant();
	}
	if (JS_IsBool(p_val)) {
		return Variant((bool)JS_ToBool(ctx, p_val));
	}
	if (JS_IsNumber(p_val)) {
		if (JS_VALUE_GET_TAG(p_val) == JS_TAG_INT) {
			return Variant((int64_t)JS_VALUE_GET_INT(p_val));
		}
		double d = 0;
		JS_ToFloat64(ctx, &d, p_val);
		return Variant(d);
	}
	if (JS_IsBigInt(p_val)) {
		int64_t i = 0;
		JS_ToBigInt64(ctx, &i, p_val);
		return Variant(i);
	}
	if (JS_IsString(p_val)) {
		size_t len = 0;
		const char *s = JS_ToCStringLen(ctx, &len, p_val);
		String out = s ? String::utf8(s, (int)len) : String();
		if (s) {
			JS_FreeCString(ctx, s);
		}
		return out;
	}
	if (!JS_IsObject(p_val) || JS_IsFunction(ctx, p_val)) {
		return Variant();
	}

	if (JS_IsArrayBuffer(p_val)) {
		TypedView view;
		if (!get_typed_view(ctx, p_val, view)) {
			return Variant();
		}
		PackedByteArray out;
		out.resize(view.byte_length);
		if (view.byte_length) {
			memcpy(out.ptrw(), view.ptr, view.byte_length);
		}
		return out;
	}

	int typed = JS_GetTypedArrayType(p_val);
	if (typed >= 0) {
		TypedView view;
		if (!get_typed_view(ctx, p_val, view)) {
			return Variant();
		}
		switch (typed) {
			case JS_TYPED_ARRAY_UINT8C:
			case JS_TYPED_ARRAY_UINT8:
			case JS_TYPED_ARRAY_INT8: {
				PackedByteArray out;
				out.resize(view.byte_length);
				if (view.byte_length) {
					memcpy(out.ptrw(), view.ptr, view.byte_length);
				}
				return out;
			}
			case JS_TYPED_ARRAY_INT16:
				return widen_to_packed_int<PackedInt32Array, int16_t>(view);
			case JS_TYPED_ARRAY_UINT16:
				return widen_to_packed_int<PackedInt32Array, uint16_t>(view);
			case JS_TYPED_ARRAY_INT32:
				return widen_to_packed_int<PackedInt32Array, int32_t>(view);
			case JS_TYPED_ARRAY_UINT32:
				return widen_to_packed_int<PackedInt64Array, uint32_t>(view);
			case JS_TYPED_ARRAY_BIG_INT64:
			case JS_TYPED_ARRAY_BIG_UINT64:
				return widen_to_packed_int<PackedInt64Array, int64_t>(view);
			case JS_TYPED_ARRAY_FLOAT16: {
				size_t count = view.byte_length / sizeof(uint16_t);
				PackedFloat32Array out;
				out.resize(count);
				for (size_t i = 0; i < count; i++) {
					uint16_t h;
					memcpy(&h, view.ptr + i * sizeof(uint16_t), sizeof(uint16_t));
					out.write[i] = Math::half_to_float(h);
				}
				return out;
			}
			case JS_TYPED_ARRAY_FLOAT32: {
				PackedFloat32Array out;
				out.resize(view.byte_length / sizeof(float));
				if (view.byte_length) {
					memcpy(out.ptrw(), view.ptr, out.size() * sizeof(float));
				}
				return out;
			}
			case JS_TYPED_ARRAY_FLOAT64: {
				PackedFloat64Array out;
				out.resize(view.byte_length / sizeof(double));
				if (view.byte_length) {
					memcpy(out.ptrw(), view.ptr, out.size() * sizeof(double));
				}
				return out;
			}
			default:
				return Variant();
		}
	}

	if (JS_IsArray(p_val)) {
		int64_t len = 0;
		JS_GetLength(ctx, p_val, &len);
		Array out;
		out.resize((int)len);
		for (int64_t i = 0; i < len; i++) {
			JSValue e = JS_GetPropertyInt64(ctx, p_val, i);
			out[(int)i] = js_to_variant(ctx, e, p_depth + 1);
			JS_FreeValue(ctx, e);
		}
		return out;
	}

	// Plain object -> Dictionary of its own enumerable string keys.
	Dictionary out;
	JSPropertyEnum *props = nullptr;
	uint32_t count = 0;
	if (JS_GetOwnPropertyNames(ctx, &props, &count, p_val, JS_GPN_STRING_MASK | JS_GPN_ENUM_ONLY) < 0) {
		JS_FreeValue(ctx, JS_GetException(ctx));
		return out;
	}
	for (uint32_t i = 0; i < count; i++) {
		const char *key = JS_AtomToCString(ctx, props[i].atom);
		JSValue e = JS_GetProperty(ctx, p_val, props[i].atom);
		if (key) {
			out[String::utf8(key)] = js_to_variant(ctx, e, p_depth + 1);
			JS_FreeCString(ctx, key);
		}
		JS_FreeValue(ctx, e);
	}
	JS_FreePropertyEnum(ctx, props, count);
	return out;
}

// ---------------------------------------------------------------------------------------------------------------------
// ThreeRuntime.
// ---------------------------------------------------------------------------------------------------------------------

static std::string to_std_string(const String &p_string) {
	CharString utf8 = p_string.utf8();
	return std::string(utf8.get_data(), utf8.length());
}

Error ThreeRuntime::initialize() {
	ERR_FAIL_NULL_V(host, ERR_UNCONFIGURED);
	if (host->is_initialized()) {
		return OK;
	}
	return host->initialize() ? OK : ERR_CANT_CREATE;
}

void ThreeRuntime::finalize() {
	if (host) {
		host->finalize();
	}
}

bool ThreeRuntime::is_initialized() const {
	return host && host->is_initialized();
}

Error ThreeRuntime::register_module(const String &p_name, const String &p_source) {
	ERR_FAIL_NULL_V(host, ERR_UNCONFIGURED);
	return host->register_module(to_std_string(p_name), to_std_string(p_source)) ? OK : ERR_CANT_CREATE;
}

Variant ThreeRuntime::call(const String &p_module, const String &p_function, const Array &p_args) {
	ERR_FAIL_NULL_V(host, Variant());
	ERR_FAIL_COND_V_MSG(!host->is_initialized(), Variant(), "ThreeRuntime::call() requires initialize() first.");
	JSContext *ctx = host->get_context();

	std::vector<JSValue> args;
	args.reserve(p_args.size());
	for (int i = 0; i < p_args.size(); i++) {
		args.push_back(variant_to_js(ctx, p_args[i], 0));
	}
	JSValue ret = host->call(to_std_string(p_module), to_std_string(p_function), (int)args.size(), args.data());
	for (JSValue &a : args) {
		JS_FreeValue(ctx, a);
	}
	if (JS_IsException(ret)) {
		return Variant();
	}
	Variant out = js_to_variant(ctx, ret, 0);
	JS_FreeValue(ctx, ret);
	return out;
}

void ThreeRuntime::set_default_framebuffer(uint32_t p_fbo) {
	if (host) {
		host->set_default_framebuffer(p_fbo);
	}
}

uint32_t ThreeRuntime::get_default_framebuffer() const {
	return host ? host->get_default_framebuffer() : 0;
}

void ThreeRuntime::set_canvas_size(int p_width, int p_height) {
	if (host) {
		host->set_canvas_size(p_width, p_height);
	}
}

int64_t ThreeRuntime::wrap_external_texture(uint32_t p_gl_texture) {
	return host ? host->wrap_external_texture(p_gl_texture) : 0;
}

void ThreeRuntime::release_external_texture(int64_t p_handle) {
	if (host) {
		host->release_external_texture(p_handle);
	}
}

void ThreeRuntime::run_pending_jobs() {
	if (host) {
		host->run_pending_jobs();
	}
}

void ThreeRuntime::reset_gl_state() {
	if (host && host->get_binding()) {
		host->get_binding()->reset_gl_state();
	}
}

ThreeRuntime::ThreeRuntime() {
	ERR_FAIL_COND_MSG(singleton != nullptr, "ThreeRuntime singleton already exists.");
	singleton = this;
	host = new ThreeHost();
	host->set_log_function([](ThreeHost::LogLevel p_level, const std::string &p_message) {
		String message = String::utf8(p_message.c_str(), (int)p_message.size());
		switch (p_level) {
			case ThreeHost::LOG_INFO:
				print_line(message);
				break;
			case ThreeHost::LOG_WARNING:
				WARN_PRINT(message);
				break;
			case ThreeHost::LOG_ERROR:
				ERR_PRINT(message);
				break;
		}
	});
}

ThreeRuntime::~ThreeRuntime() {
	if (singleton == this) {
		finalize();
		delete host;
		host = nullptr;
		singleton = nullptr;
	}
}
