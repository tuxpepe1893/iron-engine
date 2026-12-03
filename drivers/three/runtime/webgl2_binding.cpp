/**************************************************************************/
/*  webgl2_binding.cpp                                                    */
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

#include "webgl2_binding.h"

#include "drivers/three/runtime/three_gl.h"

#include <algorithm>
#include <cmath>
#include <cstdlib>
#include <cstring>
#include <string>
#include <unordered_map>
#include <unordered_set>
#include <utility>
#include <vector>

// WebGL2RenderingContext for QuickJS.
//
// Design notes:
// - JS-side objects (WebGLBuffer, WebGLTexture, ...) are QuickJS classes whose opaque pointer is a GLObj.
//   `null` is accepted wherever WebGL accepts it and maps to GL name 0.
// - Deleting an object sets its name to 0. When a wrapper is garbage collected without an explicit delete*()
//   its GL name is queued and released by collect_garbage_objects() (finalizers never call GL).
// - The binding targets both desktop GL 3.3 core and GLES 3.0. Differences (GLSL version line, default VAO,
//   point size, optional entry points) are handled here so that three.js can stay unaware of them.

enum WGLKind {
	KIND_BUFFER,
	KIND_TEXTURE,
	KIND_PROGRAM,
	KIND_SHADER,
	KIND_FRAMEBUFFER,
	KIND_RENDERBUFFER,
	KIND_VAO,
	KIND_QUERY,
	KIND_SYNC,
	KIND_UNIFORM_LOCATION,
	KIND_COUNT,
};

static const char *const kind_names[KIND_COUNT] = {
	"WebGLBuffer",
	"WebGLTexture",
	"WebGLProgram",
	"WebGLShader",
	"WebGLFramebuffer",
	"WebGLRenderbuffer",
	"WebGLVertexArrayObject",
	"WebGLQuery",
	"WebGLSync",
	"WebGLUniformLocation",
};

struct GLObj {
	ThreeWebGL2State *state = nullptr;
	int kind = KIND_BUFFER;
	GLuint name = 0;
	GLint location = -1; // Uniform locations.
	GLsync sync = nullptr;
	bool external = false;
	bool deleted = false;
	std::string source; // Shader source as given to shaderSource().
};

struct PendingDelete {
	int kind;
	GLuint name;
	GLsync sync;
};

struct PixelStore {
	int unpack_alignment = 4;
	int unpack_row_length = 0;
	int unpack_skip_pixels = 0;
	int unpack_skip_rows = 0;
	int unpack_skip_images = 0;
	int unpack_image_height = 0;
	int pack_alignment = 4;
	int pack_row_length = 0;
	int pack_skip_pixels = 0;
	int pack_skip_rows = 0;
};

struct ThreeWebGL2State {
	JSContext *js = nullptr;
	int refs = 1;
	bool alive = true;
	bool gles = false;
	uint32_t default_fbo = 0;
	int width = 300;
	int height = 150;
	GLuint default_vao = 0;
	bool unpack_flip_y = false;
	bool unpack_premultiply = false;
	int unpack_colorspace = 0x9244; // BROWSER_DEFAULT_WEBGL
	PixelStore pixel_store;
	JSValue context_obj = JS_UNDEFINED;
	std::unordered_set<GLObj *> live;
	std::vector<PendingDelete> pending;
	std::vector<JSValue> external_textures;
	std::unordered_set<std::string> gl_extensions;
	std::unordered_map<std::string, JSValue> extension_objects;
	std::string version_string;
	std::string vendor_string;
	std::string renderer_string;
	int gl_major = 3;
	int gl_minor = 3;

	bool has_extension(const char *p_name) const { return gl_extensions.count(p_name) > 0; }
};

static void state_release(ThreeWebGL2State *p_state) {
	if (--p_state->refs == 0) {
		delete p_state;
	}
}

static JSClassID class_ids[KIND_COUNT];
static JSClassID context_class_id;

// ---------------------------------------------------------------------------------------------------------------------
// Helpers.
// ---------------------------------------------------------------------------------------------------------------------

#define FN(m_name) static JSValue gl_##m_name([[maybe_unused]] JSContext *ctx, [[maybe_unused]] JSValueConst this_val, [[maybe_unused]] int argc, [[maybe_unused]] JSValueConst *argv, [[maybe_unused]] int magic)
#define ARG(m_i) ((m_i) < argc ? argv[(m_i)] : JS_UNDEFINED)
#define ARG_I(m_i) arg_int(ctx, ARG(m_i))
#define ARG_U(m_i) arg_uint(ctx, ARG(m_i))
#define ARG_I64(m_i) arg_int64(ctx, ARG(m_i))
#define ARG_F(m_i) ((float)arg_double(ctx, ARG(m_i)))
#define ARG_D(m_i) arg_double(ctx, ARG(m_i))
#define ARG_B(m_i) (JS_ToBool(ctx, ARG(m_i)) != 0)
#define STATE() \
	ThreeWebGL2State *s = get_state(ctx, this_val); \
	if (!s) { \
		return JS_EXCEPTION; \
	}
#define OBJ_NAME(m_var, m_i, m_kind) \
	GLuint m_var = 0; \
	if (!arg_name(ctx, ARG(m_i), m_kind, m_var)) { \
		return JS_EXCEPTION; \
	}

static inline int32_t arg_int(JSContext *ctx, JSValueConst v) {
	int32_t r = 0;
	if (JS_VALUE_GET_TAG(v) == JS_TAG_INT) {
		return JS_VALUE_GET_INT(v);
	}
	if (JS_ToInt32(ctx, &r, v) < 0) {
		return 0;
	}
	return r;
}

static inline uint32_t arg_uint(JSContext *ctx, JSValueConst v) {
	uint32_t r = 0;
	if (JS_ToUint32(ctx, &r, v) < 0) {
		return 0;
	}
	return r;
}

static inline int64_t arg_int64(JSContext *ctx, JSValueConst v) {
	int64_t r = 0;
	if (JS_ToInt64Ext(ctx, &r, v) < 0) {
		return 0;
	}
	return r;
}

static inline double arg_double(JSContext *ctx, JSValueConst v) {
	double r = 0;
	if (JS_ToFloat64(ctx, &r, v) < 0) {
		return 0;
	}
	return r;
}

static ThreeWebGL2State *get_state(JSContext *ctx, JSValueConst this_val) {
	ThreeWebGL2State *s = static_cast<ThreeWebGL2State *>(JS_GetOpaque(this_val, context_class_id));
	if (!s) {
		JS_ThrowTypeError(ctx, "Illegal invocation (not a WebGL2RenderingContext)");
		return nullptr;
	}
	return s;
}

class CString {
	JSContext *ctx;
	const char *str;
	size_t len = 0;

public:
	CString(JSContext *p_ctx, JSValueConst p_val) :
			ctx(p_ctx) {
		str = JS_ToCStringLen(p_ctx, &len, p_val);
	}
	~CString() {
		if (str) {
			JS_FreeCString(ctx, str);
		}
	}
	bool valid() const { return str != nullptr; }
	std::string to_std() const { return str ? std::string(str, len) : std::string(); }
};

static JSValue new_object(JSContext *ctx, ThreeWebGL2State *s, int p_kind, GLuint p_name, bool p_external = false) {
	JSValue obj = JS_NewObjectClass(ctx, class_ids[p_kind]);
	if (JS_IsException(obj)) {
		return obj;
	}
	GLObj *o = new GLObj();
	o->state = s;
	o->kind = p_kind;
	o->name = p_name;
	o->external = p_external;
	s->refs++;
	if (!p_external && p_kind != KIND_UNIFORM_LOCATION) {
		s->live.insert(o);
	}
	JS_SetOpaque(obj, o);
	return obj;
}

static GLObj *get_obj(JSValueConst v, int p_kind) {
	return static_cast<GLObj *>(JS_GetOpaque(v, class_ids[p_kind]));
}

// Resolves a WebGL object argument to its GL name. null/undefined map to 0. Returns false with a pending exception
// if the value is not an object of the expected kind.
static bool arg_name(JSContext *ctx, JSValueConst v, int p_kind, GLuint &r_name) {
	r_name = 0;
	if (JS_IsNull(v) || JS_IsUndefined(v)) {
		return true;
	}
	GLObj *o = get_obj(v, p_kind);
	if (!o) {
		JS_ThrowTypeError(ctx, "parameter is not of type '%s'", kind_names[p_kind]);
		return false;
	}
	r_name = o->name;
	return true;
}

static void delete_gl_object(int p_kind, GLuint p_name, GLsync p_sync) {
	switch (p_kind) {
		case KIND_BUFFER:
			glDeleteBuffers(1, &p_name);
			break;
		case KIND_TEXTURE:
			glDeleteTextures(1, &p_name);
			break;
		case KIND_PROGRAM:
			glDeleteProgram(p_name);
			break;
		case KIND_SHADER:
			glDeleteShader(p_name);
			break;
		case KIND_FRAMEBUFFER:
			glDeleteFramebuffers(1, &p_name);
			break;
		case KIND_RENDERBUFFER:
			glDeleteRenderbuffers(1, &p_name);
			break;
		case KIND_VAO:
			glDeleteVertexArrays(1, &p_name);
			break;
		case KIND_QUERY:
			glDeleteQueries(1, &p_name);
			break;
		case KIND_SYNC:
			if (p_sync) {
				glDeleteSync(p_sync);
			}
			break;
		default:
			break;
	}
}

static void obj_finalizer(JSRuntime *rt, JSValue val) {
	GLObj *o = static_cast<GLObj *>(JS_GetOpaque(val, JS_GetClassID(val)));
	if (!o) {
		return;
	}
	ThreeWebGL2State *s = o->state;
	if (o->kind != KIND_UNIFORM_LOCATION) {
		s->live.erase(o);
		if (s->alive && !o->external && !o->deleted && (o->name || o->sync)) {
			s->pending.push_back({ o->kind, o->name, o->sync });
		}
	}
	delete o;
	state_release(s);
}

static void context_finalizer(JSRuntime *rt, JSValue val) {
	ThreeWebGL2State *s = static_cast<ThreeWebGL2State *>(JS_GetOpaque(val, context_class_id));
	if (s) {
		state_release(s);
	}
}

static JSValue throw_illegal_constructor(JSContext *ctx, JSValueConst new_target, int argc, JSValueConst *argv) {
	return JS_ThrowTypeError(ctx, "Illegal constructor");
}

// Views into JS memory.

struct View {
	uint8_t *ptr = nullptr;
	size_t size = 0;
	size_t elem = 1;
};

static bool get_view(JSContext *ctx, JSValueConst v, View &r_view) {
	if (!JS_IsObject(v)) {
		return false;
	}
	if (JS_IsArrayBuffer(v)) {
		size_t sz = 0;
		uint8_t *p = JS_GetArrayBuffer(ctx, &sz, v);
		if (!p && sz != 0) {
			JS_FreeValue(ctx, JS_GetException(ctx));
			return false;
		}
		r_view = { p, sz, 1 };
		return true;
	}
	if (JS_GetTypedArrayType(v) < 0) {
		return false;
	}
	size_t off = 0, len = 0, bpe = 1;
	JSValue buf = JS_GetTypedArrayBuffer(ctx, v, &off, &len, &bpe);
	if (JS_IsException(buf)) {
		JS_FreeValue(ctx, JS_GetException(ctx));
		return false;
	}
	size_t sz = 0;
	uint8_t *p = JS_GetArrayBuffer(ctx, &sz, buf);
	JS_FreeValue(ctx, buf);
	if (!p) {
		if (sz != 0) {
			JS_FreeValue(ctx, JS_GetException(ctx));
			return false;
		}
		r_view = { nullptr, 0, bpe };
		return true;
	}
	r_view = { p + off, len, bpe };
	return true;
}

static JSValue make_typed_array(JSContext *ctx, JSTypedArrayEnum p_type, const void *p_data, size_t p_count, size_t p_elem_size) {
	JSValue len = JS_NewInt64(ctx, (int64_t)p_count);
	JSValue arr = JS_NewTypedArray(ctx, 1, &len, p_type);
	if (JS_IsException(arr) || p_count == 0) {
		return arr;
	}
	View view;
	if (get_view(ctx, arr, view) && view.ptr) {
		memcpy(view.ptr, p_data, p_count * p_elem_size);
	}
	return arr;
}

// Reads the numbers of an array-like (Array or typed array) into a vector.
template <typename T>
static bool read_array_like(JSContext *ctx, JSValueConst v, std::vector<T> &r_out) {
	if (!JS_IsObject(v)) {
		return false;
	}
	JSValue len_val = JS_GetPropertyStr(ctx, v, "length");
	uint32_t len = 0;
	JS_ToUint32(ctx, &len, len_val);
	JS_FreeValue(ctx, len_val);
	r_out.resize(len);
	for (uint32_t i = 0; i < len; i++) {
		JSValue e = JS_GetPropertyUint32(ctx, v, i);
		double d = 0;
		JS_ToFloat64(ctx, &d, e);
		JS_FreeValue(ctx, e);
		r_out[i] = static_cast<T>(d);
	}
	return true;
}

template <typename T>
struct TypedArrayTraits;
template <>
struct TypedArrayTraits<float> {
	static constexpr int type = JS_TYPED_ARRAY_FLOAT32;
};
template <>
struct TypedArrayTraits<int32_t> {
	static constexpr int type = JS_TYPED_ARRAY_INT32;
};
template <>
struct TypedArrayTraits<uint32_t> {
	static constexpr int type = JS_TYPED_ARRAY_UINT32;
};

// Resolves "(data, srcOffset, srcLength)" style arguments of the uniform*v and vertexAttrib*v families.
template <typename T>
static bool get_array_data(JSContext *ctx, JSValueConst v, JSValueConst p_offset, JSValueConst p_length, std::vector<T> &r_tmp, const T *&r_ptr, size_t &r_count) {
	r_ptr = nullptr;
	r_count = 0;
	View view;
	if (JS_GetTypedArrayType(v) == TypedArrayTraits<T>::type && get_view(ctx, v, view)) {
		r_ptr = reinterpret_cast<const T *>(view.ptr);
		r_count = view.size / sizeof(T);
	} else if (read_array_like<T>(ctx, v, r_tmp)) {
		r_ptr = r_tmp.data();
		r_count = r_tmp.size();
	} else {
		JS_ThrowTypeError(ctx, "expected an array");
		return false;
	}
	size_t off = (size_t)arg_uint(ctx, p_offset);
	size_t len = (size_t)arg_uint(ctx, p_length);
	if (off > r_count) {
		off = r_count;
	}
	r_ptr += off;
	r_count -= off;
	if (len != 0 && len < r_count) {
		r_count = len;
	}
	return true;
}

// Pixel format helpers.

static int format_components(GLenum p_format) {
	switch (p_format) {
		case GL_RED:
		case GL_RED_INTEGER:
		case GL_DEPTH_COMPONENT:
			return 1;
		case GL_RG:
		case GL_RG_INTEGER:
			return 2;
		case GL_RGB:
		case GL_RGB_INTEGER:
			return 3;
		case GL_RGBA:
		case GL_RGBA_INTEGER:
			return 4;
		default:
			return 0;
	}
}

// Bytes per pixel of a (format, type) pair, 0 if unknown.
static int pixel_bytes(GLenum p_format, GLenum p_type) {
	switch (p_type) {
		case GL_UNSIGNED_SHORT_5_6_5:
		case GL_UNSIGNED_SHORT_4_4_4_4:
		case GL_UNSIGNED_SHORT_5_5_5_1:
			return 2;
		case GL_UNSIGNED_INT_2_10_10_10_REV:
		case GL_UNSIGNED_INT_10F_11F_11F_REV:
		case GL_UNSIGNED_INT_5_9_9_9_REV:
		case GL_UNSIGNED_INT_24_8:
			return 4;
		case GL_FLOAT_32_UNSIGNED_INT_24_8_REV:
			return 8;
		default:
			break;
	}
	int comps = format_components(p_format);
	if (comps == 0) {
		return 0;
	}
	switch (p_type) {
		case GL_UNSIGNED_BYTE:
		case GL_BYTE:
			return comps;
		case GL_UNSIGNED_SHORT:
		case GL_SHORT:
		case GL_HALF_FLOAT:
			return comps * 2;
		case GL_UNSIGNED_INT:
		case GL_INT:
		case GL_FLOAT:
			return comps * 4;
		default:
			return 0;
	}
}

struct SizedFormat {
	GLenum internal;
	GLenum format;
	GLenum type;
};

static const SizedFormat sized_formats[] = {
	{ GL_R8, GL_RED, GL_UNSIGNED_BYTE },
	{ GL_R8_SNORM, GL_RED, GL_BYTE },
	{ GL_R16F, GL_RED, GL_HALF_FLOAT },
	{ GL_R32F, GL_RED, GL_FLOAT },
	{ GL_R8UI, GL_RED_INTEGER, GL_UNSIGNED_BYTE },
	{ GL_R8I, GL_RED_INTEGER, GL_BYTE },
	{ GL_R16UI, GL_RED_INTEGER, GL_UNSIGNED_SHORT },
	{ GL_R16I, GL_RED_INTEGER, GL_SHORT },
	{ GL_R32UI, GL_RED_INTEGER, GL_UNSIGNED_INT },
	{ GL_R32I, GL_RED_INTEGER, GL_INT },
	{ GL_RG8, GL_RG, GL_UNSIGNED_BYTE },
	{ GL_RG8_SNORM, GL_RG, GL_BYTE },
	{ GL_RG16F, GL_RG, GL_HALF_FLOAT },
	{ GL_RG32F, GL_RG, GL_FLOAT },
	{ GL_RG8UI, GL_RG_INTEGER, GL_UNSIGNED_BYTE },
	{ GL_RG8I, GL_RG_INTEGER, GL_BYTE },
	{ GL_RG16UI, GL_RG_INTEGER, GL_UNSIGNED_SHORT },
	{ GL_RG16I, GL_RG_INTEGER, GL_SHORT },
	{ GL_RG32UI, GL_RG_INTEGER, GL_UNSIGNED_INT },
	{ GL_RG32I, GL_RG_INTEGER, GL_INT },
	{ GL_RGB8, GL_RGB, GL_UNSIGNED_BYTE },
	{ GL_SRGB8, GL_RGB, GL_UNSIGNED_BYTE },
	{ GL_RGB565, GL_RGB, GL_UNSIGNED_SHORT_5_6_5 },
	{ GL_RGB8_SNORM, GL_RGB, GL_BYTE },
	{ GL_R11F_G11F_B10F, GL_RGB, GL_UNSIGNED_INT_10F_11F_11F_REV },
	{ GL_RGB9_E5, GL_RGB, GL_UNSIGNED_INT_5_9_9_9_REV },
	{ GL_RGB16F, GL_RGB, GL_HALF_FLOAT },
	{ GL_RGB32F, GL_RGB, GL_FLOAT },
	{ GL_RGB8UI, GL_RGB_INTEGER, GL_UNSIGNED_BYTE },
	{ GL_RGB8I, GL_RGB_INTEGER, GL_BYTE },
	{ GL_RGB16UI, GL_RGB_INTEGER, GL_UNSIGNED_SHORT },
	{ GL_RGB16I, GL_RGB_INTEGER, GL_SHORT },
	{ GL_RGB32UI, GL_RGB_INTEGER, GL_UNSIGNED_INT },
	{ GL_RGB32I, GL_RGB_INTEGER, GL_INT },
	{ GL_RGBA8, GL_RGBA, GL_UNSIGNED_BYTE },
	{ GL_SRGB8_ALPHA8, GL_RGBA, GL_UNSIGNED_BYTE },
	{ GL_RGBA8_SNORM, GL_RGBA, GL_BYTE },
	{ GL_RGB5_A1, GL_RGBA, GL_UNSIGNED_SHORT_5_5_5_1 },
	{ GL_RGBA4, GL_RGBA, GL_UNSIGNED_SHORT_4_4_4_4 },
	{ GL_RGB10_A2, GL_RGBA, GL_UNSIGNED_INT_2_10_10_10_REV },
	{ GL_RGBA16F, GL_RGBA, GL_HALF_FLOAT },
	{ GL_RGBA32F, GL_RGBA, GL_FLOAT },
	{ GL_RGBA8UI, GL_RGBA_INTEGER, GL_UNSIGNED_BYTE },
	{ GL_RGBA8I, GL_RGBA_INTEGER, GL_BYTE },
	{ GL_RGBA16UI, GL_RGBA_INTEGER, GL_UNSIGNED_SHORT },
	{ GL_RGBA16I, GL_RGBA_INTEGER, GL_SHORT },
	{ GL_RGBA32UI, GL_RGBA_INTEGER, GL_UNSIGNED_INT },
	{ GL_RGBA32I, GL_RGBA_INTEGER, GL_INT },
	{ GL_RGB10_A2UI, GL_RGBA_INTEGER, GL_UNSIGNED_INT_2_10_10_10_REV },
	{ GL_DEPTH_COMPONENT16, GL_DEPTH_COMPONENT, GL_UNSIGNED_SHORT },
	{ GL_DEPTH_COMPONENT24, GL_DEPTH_COMPONENT, GL_UNSIGNED_INT },
	{ GL_DEPTH_COMPONENT32F, GL_DEPTH_COMPONENT, GL_FLOAT },
	{ GL_DEPTH24_STENCIL8, GL_DEPTH_STENCIL, GL_UNSIGNED_INT_24_8 },
	{ GL_DEPTH32F_STENCIL8, GL_DEPTH_STENCIL, GL_FLOAT_32_UNSIGNED_INT_24_8_REV },
	{ GL_RGBA, GL_RGBA, GL_UNSIGNED_BYTE },
	{ GL_RGB, GL_RGB, GL_UNSIGNED_BYTE },
	{ GL_RG, GL_RG, GL_UNSIGNED_BYTE },
	{ GL_RED, GL_RED, GL_UNSIGNED_BYTE },
	{ GL_DEPTH_COMPONENT, GL_DEPTH_COMPONENT, GL_UNSIGNED_INT },
};

static bool sized_format_info(GLenum p_internal, GLenum &r_format, GLenum &r_type) {
	for (const SizedFormat &f : sized_formats) {
		if (f.internal == p_internal) {
			r_format = f.format;
			r_type = f.type;
			return true;
		}
	}
	return false;
}

// Number of bytes GL reads for an unpack of the given size with the current pixel store state.
static size_t required_unpack_size(const PixelStore &p_ps, int p_w, int p_h, int p_d, GLenum p_format, GLenum p_type) {
	int bpp = pixel_bytes(p_format, p_type);
	if (bpp == 0 || p_w <= 0 || p_h <= 0 || p_d <= 0) {
		return 0;
	}
	size_t row_pixels = p_ps.unpack_row_length > 0 ? p_ps.unpack_row_length : p_w;
	size_t align = std::max(1, p_ps.unpack_alignment);
	size_t stride = ((row_pixels * bpp + align - 1) / align) * align;
	size_t image_rows = p_ps.unpack_image_height > 0 ? p_ps.unpack_image_height : p_h;
	size_t start = (size_t)p_ps.unpack_skip_images * image_rows * stride + (size_t)p_ps.unpack_skip_rows * stride + (size_t)p_ps.unpack_skip_pixels * bpp;
	return start + (size_t)(p_d - 1) * image_rows * stride + (size_t)(p_h - 1) * stride + (size_t)p_w * bpp;
}

// Texture sources.

struct TexSource {
	const uint8_t *ptr = nullptr; // CPU data, or a PIXEL_UNPACK_BUFFER offset when `is_offset`.
	size_t size = 0;
	bool has_size = false;
	bool is_offset = false;
	int width = -1;
	int height = -1;
};

// Parses a TexImageSource argument: null, a PBO offset (number), an ArrayBufferView/ArrayBuffer or an ImageData-like
// object ({ width, height, data }). p_src_offset is in elements of the view (WebGL2 srcOffset).
static bool parse_tex_source(JSContext *ctx, JSValueConst v, JSValueConst p_src_offset, TexSource &r_src) {
	if (JS_IsNull(v) || JS_IsUndefined(v)) {
		return true;
	}
	if (JS_IsNumber(v)) {
		r_src.ptr = reinterpret_cast<const uint8_t *>((uintptr_t)arg_int64(ctx, v));
		r_src.is_offset = true;
		return true;
	}
	View view;
	if (get_view(ctx, v, view)) {
		size_t off = (size_t)arg_uint(ctx, p_src_offset) * view.elem;
		if (off > view.size) {
			JS_ThrowRangeError(ctx, "srcOffset is out of range");
			return false;
		}
		r_src.ptr = view.ptr + off;
		r_src.size = view.size - off;
		r_src.has_size = true;
		return true;
	}
	if (JS_IsObject(v)) {
		JSValue data = JS_GetPropertyStr(ctx, v, "data");
		JSValue w = JS_GetPropertyStr(ctx, v, "width");
		JSValue h = JS_GetPropertyStr(ctx, v, "height");
		bool ok = false;
		if (get_view(ctx, data, view) && JS_IsNumber(w) && JS_IsNumber(h)) {
			r_src.ptr = view.ptr;
			r_src.size = view.size;
			r_src.has_size = true;
			r_src.width = arg_int(ctx, w);
			r_src.height = arg_int(ctx, h);
			ok = true;
		}
		JS_FreeValue(ctx, data);
		JS_FreeValue(ctx, w);
		JS_FreeValue(ctx, h);
		if (ok) {
			return true;
		}
	}
	JS_ThrowTypeError(ctx, "unsupported texture source (expected an ArrayBufferView, null, an offset or an ImageData-like { width, height, data } object)");
	return false;
}

// Applies UNPACK_FLIP_Y_WEBGL / UNPACK_PREMULTIPLY_ALPHA_WEBGL to CPU pixel data. Returns the pointer to upload.
static const uint8_t *process_pixels(const ThreeWebGL2State *s, const TexSource &p_src, int p_w, int p_h, int p_d, GLenum p_format, GLenum p_type, std::vector<uint8_t> &r_storage) {
	if (!p_src.ptr || p_src.is_offset || (!s->unpack_flip_y && !s->unpack_premultiply)) {
		return p_src.ptr;
	}
	int bpp = pixel_bytes(p_format, p_type);
	if (bpp == 0 || p_w <= 0 || p_h <= 0 || p_d <= 0 || s->pixel_store.unpack_row_length != 0 || s->pixel_store.unpack_skip_pixels != 0 || s->pixel_store.unpack_skip_rows != 0 || s->pixel_store.unpack_skip_images != 0 || s->pixel_store.unpack_image_height != 0) {
		return p_src.ptr;
	}
	size_t align = std::max(1, s->pixel_store.unpack_alignment);
	size_t stride = (((size_t)p_w * bpp + align - 1) / align) * align;
	size_t total = stride * p_h * p_d;
	if (p_src.has_size && p_src.size < required_unpack_size(s->pixel_store, p_w, p_h, p_d, p_format, p_type)) {
		return p_src.ptr;
	}
	r_storage.assign(p_src.ptr, p_src.ptr + total);
	if (s->unpack_flip_y) {
		for (int z = 0; z < p_d; z++) {
			uint8_t *slice = r_storage.data() + stride * p_h * z;
			const uint8_t *src_slice = p_src.ptr + stride * p_h * z;
			for (int y = 0; y < p_h; y++) {
				memcpy(slice + stride * y, src_slice + stride * (p_h - 1 - y), stride);
			}
		}
	}
	if (s->unpack_premultiply && p_format == GL_RGBA && p_type == GL_UNSIGNED_BYTE) {
		for (int z = 0; z < p_d; z++) {
			for (int y = 0; y < p_h; y++) {
				uint8_t *row = r_storage.data() + stride * (p_h * z + y);
				for (int x = 0; x < p_w; x++) {
					uint8_t *px = row + x * 4;
					px[0] = (uint8_t)((px[0] * px[3] + 127) / 255);
					px[1] = (uint8_t)((px[1] * px[3] + 127) / 255);
					px[2] = (uint8_t)((px[2] * px[3] + 127) / 255);
				}
			}
		}
	}
	return r_storage.data();
}

// Throws a RangeError if CPU data is smaller than what GL would read.
static bool check_unpack_size(JSContext *ctx, const ThreeWebGL2State *s, const TexSource &p_src, int p_w, int p_h, int p_d, GLenum p_format, GLenum p_type) {
	if (!p_src.ptr || p_src.is_offset || !p_src.has_size) {
		return true;
	}
	size_t need = required_unpack_size(s->pixel_store, p_w, p_h, p_d, p_format, p_type);
	if (need > p_src.size) {
		JS_ThrowRangeError(ctx, "texture data is too small (%zu bytes, %zu needed)", p_src.size, need);
		return false;
	}
	return true;
}

static void clear_gl_errors() {
	int guard = 0;
	while (glGetError() != GL_NO_ERROR && guard++ < 16) {
	}
}

// ---------------------------------------------------------------------------------------------------------------------
// Context state and extensions.
// ---------------------------------------------------------------------------------------------------------------------

static std::string gl_string(GLenum p_name) {
	const GLubyte *str = glGetString(p_name);
	return str ? std::string(reinterpret_cast<const char *>(str)) : std::string();
}

static bool supports_float_color(const ThreeWebGL2State *s) {
	return !s->gles || s->has_extension("GL_EXT_color_buffer_float");
}

static bool supports_half_float_color(const ThreeWebGL2State *s) {
	return !s->gles || s->has_extension("GL_EXT_color_buffer_half_float") || s->has_extension("GL_EXT_color_buffer_float");
}

static bool supports_float_linear(const ThreeWebGL2State *s) {
	return !s->gles || s->has_extension("GL_OES_texture_float_linear");
}

static bool supports_anisotropic(const ThreeWebGL2State *s) {
	return s->has_extension("GL_EXT_texture_filter_anisotropic") || s->has_extension("GL_ARB_texture_filter_anisotropic");
}

static bool supports_s3tc(const ThreeWebGL2State *s) {
	return s->has_extension("GL_EXT_texture_compression_s3tc") || s->has_extension("GL_S3_s3tc");
}

static bool supports_s3tc_srgb(const ThreeWebGL2State *s) {
	return s->has_extension("GL_EXT_texture_compression_s3tc_srgb") || (s->has_extension("GL_EXT_texture_sRGB") && supports_s3tc(s));
}

static bool supports_rgtc(const ThreeWebGL2State *s) {
	return (!s->gles && (s->gl_major >= 3)) || s->has_extension("GL_EXT_texture_compression_rgtc") || s->has_extension("GL_ARB_texture_compression_rgtc");
}

static bool supports_bptc(const ThreeWebGL2State *s) {
	return s->has_extension("GL_EXT_texture_compression_bptc") || s->has_extension("GL_ARB_texture_compression_bptc");
}

static bool supports_etc2(const ThreeWebGL2State *s) {
	return s->gles || s->has_extension("GL_ARB_ES3_compatibility") || (s->gl_major > 4 || (s->gl_major == 4 && s->gl_minor >= 3));
}

static bool supports_astc(const ThreeWebGL2State *s) {
	return s->has_extension("GL_KHR_texture_compression_astc_ldr");
}

static const char *const supported_extension_names[] = {
	"EXT_color_buffer_float",
	"EXT_color_buffer_half_float",
	"OES_texture_float_linear",
	"EXT_texture_filter_anisotropic",
	"WEBGL_compressed_texture_s3tc",
	"WEBGL_compressed_texture_s3tc_srgb",
	"EXT_texture_compression_rgtc",
	"EXT_texture_compression_bptc",
	"WEBGL_compressed_texture_etc",
	"WEBGL_compressed_texture_astc",
	"WEBGL_lose_context",
	"WEBGL_debug_renderer_info",
};

static bool extension_supported(const ThreeWebGL2State *s, const std::string &p_name) {
	if (p_name == "EXT_color_buffer_float") {
		return supports_float_color(s);
	} else if (p_name == "EXT_color_buffer_half_float") {
		return supports_half_float_color(s);
	} else if (p_name == "OES_texture_float_linear") {
		return supports_float_linear(s);
	} else if (p_name == "EXT_texture_filter_anisotropic") {
		return supports_anisotropic(s);
	} else if (p_name == "WEBGL_compressed_texture_s3tc") {
		return supports_s3tc(s);
	} else if (p_name == "WEBGL_compressed_texture_s3tc_srgb") {
		return supports_s3tc_srgb(s);
	} else if (p_name == "EXT_texture_compression_rgtc") {
		return supports_rgtc(s);
	} else if (p_name == "EXT_texture_compression_bptc") {
		return supports_bptc(s);
	} else if (p_name == "WEBGL_compressed_texture_etc") {
		return supports_etc2(s);
	} else if (p_name == "WEBGL_compressed_texture_astc") {
		return supports_astc(s);
	} else if (p_name == "WEBGL_lose_context" || p_name == "WEBGL_debug_renderer_info") {
		return true;
	}
	return false;
}

static void set_const(JSContext *ctx, JSValueConst p_obj, const char *p_name, uint32_t p_value) {
	JS_DefinePropertyValueStr(ctx, p_obj, p_name, JS_NewUint32(ctx, p_value), JS_PROP_ENUMERABLE);
}

static JSValue noop_function(JSContext *ctx, JSValueConst this_val, int argc, JSValueConst *argv) {
	return JS_UNDEFINED;
}

static JSValue build_extension_object(JSContext *ctx, const std::string &p_name) {
	JSValue obj = JS_NewObject(ctx);
	if (p_name == "EXT_texture_filter_anisotropic") {
		set_const(ctx, obj, "TEXTURE_MAX_ANISOTROPY_EXT", 0x84FE);
		set_const(ctx, obj, "MAX_TEXTURE_MAX_ANISOTROPY_EXT", 0x84FF);
	} else if (p_name == "WEBGL_compressed_texture_s3tc") {
		set_const(ctx, obj, "COMPRESSED_RGB_S3TC_DXT1_EXT", 0x83F0);
		set_const(ctx, obj, "COMPRESSED_RGBA_S3TC_DXT1_EXT", 0x83F1);
		set_const(ctx, obj, "COMPRESSED_RGBA_S3TC_DXT3_EXT", 0x83F2);
		set_const(ctx, obj, "COMPRESSED_RGBA_S3TC_DXT5_EXT", 0x83F3);
	} else if (p_name == "WEBGL_compressed_texture_s3tc_srgb") {
		set_const(ctx, obj, "COMPRESSED_SRGB_S3TC_DXT1_EXT", 0x8C4C);
		set_const(ctx, obj, "COMPRESSED_SRGB_ALPHA_S3TC_DXT1_EXT", 0x8C4D);
		set_const(ctx, obj, "COMPRESSED_SRGB_ALPHA_S3TC_DXT3_EXT", 0x8C4E);
		set_const(ctx, obj, "COMPRESSED_SRGB_ALPHA_S3TC_DXT5_EXT", 0x8C4F);
	} else if (p_name == "EXT_texture_compression_rgtc") {
		set_const(ctx, obj, "COMPRESSED_RED_RGTC1_EXT", 0x8DBB);
		set_const(ctx, obj, "COMPRESSED_SIGNED_RED_RGTC1_EXT", 0x8DBC);
		set_const(ctx, obj, "COMPRESSED_RED_GREEN_RGTC2_EXT", 0x8DBD);
		set_const(ctx, obj, "COMPRESSED_SIGNED_RED_GREEN_RGTC2_EXT", 0x8DBE);
	} else if (p_name == "EXT_texture_compression_bptc") {
		set_const(ctx, obj, "COMPRESSED_RGBA_BPTC_UNORM_EXT", 0x8E8C);
		set_const(ctx, obj, "COMPRESSED_SRGB_ALPHA_BPTC_UNORM_EXT", 0x8E8D);
		set_const(ctx, obj, "COMPRESSED_RGB_BPTC_SIGNED_FLOAT_EXT", 0x8E8E);
		set_const(ctx, obj, "COMPRESSED_RGB_BPTC_UNSIGNED_FLOAT_EXT", 0x8E8F);
	} else if (p_name == "WEBGL_compressed_texture_etc") {
		set_const(ctx, obj, "COMPRESSED_R11_EAC", 0x9270);
		set_const(ctx, obj, "COMPRESSED_SIGNED_R11_EAC", 0x9271);
		set_const(ctx, obj, "COMPRESSED_RG11_EAC", 0x9272);
		set_const(ctx, obj, "COMPRESSED_SIGNED_RG11_EAC", 0x9273);
		set_const(ctx, obj, "COMPRESSED_RGB8_ETC2", 0x9274);
		set_const(ctx, obj, "COMPRESSED_SRGB8_ETC2", 0x9275);
		set_const(ctx, obj, "COMPRESSED_RGB8_PUNCHTHROUGH_ALPHA1_ETC2", 0x9276);
		set_const(ctx, obj, "COMPRESSED_SRGB8_PUNCHTHROUGH_ALPHA1_ETC2", 0x9277);
		set_const(ctx, obj, "COMPRESSED_RGBA8_ETC2_EAC", 0x9278);
		set_const(ctx, obj, "COMPRESSED_SRGB8_ALPHA8_ETC2_EAC", 0x9279);
	} else if (p_name == "WEBGL_compressed_texture_astc") {
		static const struct {
			const char *name;
			uint32_t base;
		} astc[] = {
			{ "4x4", 0x93B0 }, { "5x4", 0x93B1 }, { "5x5", 0x93B2 }, { "6x5", 0x93B3 }, { "6x6", 0x93B4 }, { "8x5", 0x93B5 }, { "8x6", 0x93B6 },
			{ "8x8", 0x93B7 }, { "10x5", 0x93B8 }, { "10x6", 0x93B9 }, { "10x8", 0x93BA }, { "10x10", 0x93BB }, { "12x10", 0x93BC }, { "12x12", 0x93BD }
		};
		for (const auto &a : astc) {
			set_const(ctx, obj, (std::string("COMPRESSED_RGBA_ASTC_") + a.name + "_KHR").c_str(), a.base);
			set_const(ctx, obj, (std::string("COMPRESSED_SRGB8_ALPHA8_ASTC_") + a.name + "_KHR").c_str(), a.base + 0x20);
		}
	} else if (p_name == "WEBGL_lose_context") {
		JS_SetPropertyStr(ctx, obj, "loseContext", JS_NewCFunction(ctx, noop_function, "loseContext", 0));
		JS_SetPropertyStr(ctx, obj, "restoreContext", JS_NewCFunction(ctx, noop_function, "restoreContext", 0));
	} else if (p_name == "WEBGL_debug_renderer_info") {
		set_const(ctx, obj, "UNMASKED_VENDOR_WEBGL", 0x9245);
		set_const(ctx, obj, "UNMASKED_RENDERER_WEBGL", 0x9246);
	}
	return obj;
}

// ---------------------------------------------------------------------------------------------------------------------
// Buffers.
// ---------------------------------------------------------------------------------------------------------------------

FN(createBuffer) {
	STATE();
	GLuint name = 0;
	glGenBuffers(1, &name);
	return new_object(ctx, s, KIND_BUFFER, name);
}

FN(deleteObject) {
	// magic = kind.
	if (JS_IsNull(ARG(0)) || JS_IsUndefined(ARG(0))) {
		return JS_UNDEFINED;
	}
	GLObj *o = get_obj(ARG(0), magic);
	if (!o) {
		return JS_ThrowTypeError(ctx, "parameter is not of type '%s'", kind_names[magic]);
	}
	if (o->deleted || o->external) {
		return JS_UNDEFINED;
	}
	o->state->live.erase(o);
	delete_gl_object(o->kind, o->name, o->sync);
	o->deleted = true;
	o->name = 0;
	o->sync = nullptr;
	return JS_UNDEFINED;
}

FN(isObject) {
	// magic = kind.
	GLObj *o = JS_IsObject(ARG(0)) ? get_obj(ARG(0), magic) : nullptr;
	return JS_NewBool(ctx, o && !o->deleted && o->name != 0);
}

FN(bindBuffer) {
	OBJ_NAME(buf, 1, KIND_BUFFER);
	glBindBuffer(ARG_U(0), buf);
	return JS_UNDEFINED;
}

FN(bindBufferBase) {
	OBJ_NAME(buf, 2, KIND_BUFFER);
	glBindBufferBase(ARG_U(0), ARG_U(1), buf);
	return JS_UNDEFINED;
}

FN(bindBufferRange) {
	OBJ_NAME(buf, 2, KIND_BUFFER);
	glBindBufferRange(ARG_U(0), ARG_U(1), buf, (GLintptr)ARG_I64(3), (GLsizeiptr)ARG_I64(4));
	return JS_UNDEFINED;
}

// bufferData(target, size | srcData | null, usage [, srcOffset, length])
FN(bufferData) {
	GLenum target = ARG_U(0);
	GLenum usage = ARG_U(2);
	JSValue v = ARG(1);
	if (JS_IsNumber(v)) {
		glBufferData(target, (GLsizeiptr)ARG_I64(1), nullptr, usage);
		return JS_UNDEFINED;
	}
	if (JS_IsNull(v) || JS_IsUndefined(v)) {
		glBufferData(target, 0, nullptr, usage);
		return JS_UNDEFINED;
	}
	View view;
	if (!get_view(ctx, v, view)) {
		return JS_ThrowTypeError(ctx, "bufferData: expected a size or an ArrayBufferView");
	}
	size_t off = (size_t)ARG_U(3) * view.elem;
	size_t len = (size_t)ARG_U(4) * view.elem;
	if (off > view.size) {
		return JS_ThrowRangeError(ctx, "bufferData: srcOffset is out of range");
	}
	size_t size = len ? len : view.size - off;
	if (off + size > view.size) {
		return JS_ThrowRangeError(ctx, "bufferData: length is out of range");
	}
	glBufferData(target, (GLsizeiptr)size, view.ptr ? view.ptr + off : nullptr, usage);
	return JS_UNDEFINED;
}

// bufferSubData(target, dstByteOffset, srcData [, srcOffset, length])
FN(bufferSubData) {
	View view;
	if (!get_view(ctx, ARG(2), view)) {
		return JS_ThrowTypeError(ctx, "bufferSubData: expected an ArrayBufferView");
	}
	size_t off = (size_t)ARG_U(3) * view.elem;
	size_t len = (size_t)ARG_U(4) * view.elem;
	if (off > view.size) {
		return JS_ThrowRangeError(ctx, "bufferSubData: srcOffset is out of range");
	}
	size_t size = len ? len : view.size - off;
	if (off + size > view.size) {
		return JS_ThrowRangeError(ctx, "bufferSubData: length is out of range");
	}
	if (size) {
		glBufferSubData(ARG_U(0), (GLintptr)ARG_I64(1), (GLsizeiptr)size, view.ptr + off);
	}
	return JS_UNDEFINED;
}

// getBufferSubData(target, srcByteOffset, dstBuffer [, dstOffset, length])
FN(getBufferSubData) {
	View view;
	if (!get_view(ctx, ARG(2), view)) {
		return JS_ThrowTypeError(ctx, "getBufferSubData: expected an ArrayBufferView");
	}
	size_t off = (size_t)ARG_U(3) * view.elem;
	size_t len = (size_t)ARG_U(4) * view.elem;
	if (off > view.size) {
		return JS_ThrowRangeError(ctx, "getBufferSubData: dstOffset is out of range");
	}
	size_t size = len ? len : view.size - off;
	if (off + size > view.size) {
		return JS_ThrowRangeError(ctx, "getBufferSubData: length is out of range");
	}
	if (size == 0) {
		return JS_UNDEFINED;
	}
	// glMapBufferRange exists on both GL 3.0+ and GLES 3.0 (glGetBufferSubData is desktop only).
	void *p = glMapBufferRange(ARG_U(0), (GLintptr)ARG_I64(1), (GLsizeiptr)size, GL_MAP_READ_BIT);
	if (p) {
		memcpy(view.ptr + off, p, size);
		glUnmapBuffer(ARG_U(0));
	}
	return JS_UNDEFINED;
}

FN(copyBufferSubData) {
	glCopyBufferSubData(ARG_U(0), ARG_U(1), (GLintptr)ARG_I64(2), (GLintptr)ARG_I64(3), (GLsizeiptr)ARG_I64(4));
	return JS_UNDEFINED;
}

FN(getBufferParameter) {
	GLint v = 0;
	glGetBufferParameteriv(ARG_U(0), ARG_U(1), &v);
	return JS_NewInt32(ctx, v);
}

// ---------------------------------------------------------------------------------------------------------------------
// Vertex arrays and attributes.
// ---------------------------------------------------------------------------------------------------------------------

FN(createVertexArray) {
	STATE();
	GLuint name = 0;
	glGenVertexArrays(1, &name);
	return new_object(ctx, s, KIND_VAO, name);
}

FN(bindVertexArray) {
	STATE();
	OBJ_NAME(vao, 0, KIND_VAO);
	// Desktop core profile has no VAO 0: fall back to the default VAO created at context creation.
	glBindVertexArray(vao == 0 ? s->default_vao : vao);
	return JS_UNDEFINED;
}

FN(enableVertexAttribArray) {
	glEnableVertexAttribArray(ARG_U(0));
	return JS_UNDEFINED;
}

FN(disableVertexAttribArray) {
	glDisableVertexAttribArray(ARG_U(0));
	return JS_UNDEFINED;
}

FN(vertexAttribPointer) {
	glVertexAttribPointer(ARG_U(0), ARG_I(1), ARG_U(2), ARG_B(3) ? GL_TRUE : GL_FALSE, ARG_I(4), reinterpret_cast<const void *>((uintptr_t)ARG_I64(5)));
	return JS_UNDEFINED;
}

FN(vertexAttribIPointer) {
	glVertexAttribIPointer(ARG_U(0), ARG_I(1), ARG_U(2), ARG_I(3), reinterpret_cast<const void *>((uintptr_t)ARG_I64(4)));
	return JS_UNDEFINED;
}

FN(vertexAttribDivisor) {
	glVertexAttribDivisor(ARG_U(0), ARG_U(1));
	return JS_UNDEFINED;
}

// vertexAttrib{1..4}f (magic = N)
FN(vertexAttribNf) {
	GLuint i = ARG_U(0);
	float v[4] = { ARG_F(1), 0, 0, 1 };
	if (magic >= 2) {
		v[1] = ARG_F(2);
	}
	if (magic >= 3) {
		v[2] = ARG_F(3);
	}
	if (magic >= 4) {
		v[3] = ARG_F(4);
	}
	switch (magic) {
		case 1:
			glVertexAttrib1f(i, v[0]);
			break;
		case 2:
			glVertexAttrib2f(i, v[0], v[1]);
			break;
		case 3:
			glVertexAttrib3f(i, v[0], v[1], v[2]);
			break;
		default:
			glVertexAttrib4f(i, v[0], v[1], v[2], v[3]);
			break;
	}
	return JS_UNDEFINED;
}

// vertexAttrib{1..4}fv (magic = N)
FN(vertexAttribNfv) {
	std::vector<float> tmp;
	const float *p = nullptr;
	size_t count = 0;
	if (!get_array_data<float>(ctx, ARG(1), JS_UNDEFINED, JS_UNDEFINED, tmp, p, count)) {
		return JS_EXCEPTION;
	}
	if ((int)count < magic) {
		return JS_ThrowRangeError(ctx, "vertexAttribNfv: array is too small");
	}
	GLuint i = ARG_U(0);
	switch (magic) {
		case 1:
			glVertexAttrib1fv(i, p);
			break;
		case 2:
			glVertexAttrib2fv(i, p);
			break;
		case 3:
			glVertexAttrib3fv(i, p);
			break;
		default:
			glVertexAttrib4fv(i, p);
			break;
	}
	return JS_UNDEFINED;
}

FN(vertexAttribI4i) {
	glVertexAttribI4i(ARG_U(0), ARG_I(1), ARG_I(2), ARG_I(3), ARG_I(4));
	return JS_UNDEFINED;
}

FN(vertexAttribI4ui) {
	glVertexAttribI4ui(ARG_U(0), ARG_U(1), ARG_U(2), ARG_U(3), ARG_U(4));
	return JS_UNDEFINED;
}

FN(vertexAttribI4iv) {
	std::vector<int32_t> tmp;
	const int32_t *p = nullptr;
	size_t count = 0;
	if (!get_array_data<int32_t>(ctx, ARG(1), JS_UNDEFINED, JS_UNDEFINED, tmp, p, count)) {
		return JS_EXCEPTION;
	}
	if (count < 4) {
		return JS_ThrowRangeError(ctx, "vertexAttribI4iv: array is too small");
	}
	glVertexAttribI4iv(ARG_U(0), p);
	return JS_UNDEFINED;
}

FN(vertexAttribI4uiv) {
	std::vector<uint32_t> tmp;
	const uint32_t *p = nullptr;
	size_t count = 0;
	if (!get_array_data<uint32_t>(ctx, ARG(1), JS_UNDEFINED, JS_UNDEFINED, tmp, p, count)) {
		return JS_EXCEPTION;
	}
	if (count < 4) {
		return JS_ThrowRangeError(ctx, "vertexAttribI4uiv: array is too small");
	}
	glVertexAttribI4uiv(ARG_U(0), p);
	return JS_UNDEFINED;
}

FN(getVertexAttrib) {
	GLuint index = ARG_U(0);
	GLenum pname = ARG_U(1);
	switch (pname) {
		case GL_VERTEX_ATTRIB_ARRAY_ENABLED:
		case GL_VERTEX_ATTRIB_ARRAY_NORMALIZED:
		case GL_VERTEX_ATTRIB_ARRAY_INTEGER: {
			GLint v = 0;
			glGetVertexAttribiv(index, pname, &v);
			return JS_NewBool(ctx, v != 0);
		}
		case GL_CURRENT_VERTEX_ATTRIB: {
			float v[4] = { 0, 0, 0, 1 };
			glGetVertexAttribfv(index, pname, v);
			return make_typed_array(ctx, JS_TYPED_ARRAY_FLOAT32, v, 4, sizeof(float));
		}
		case GL_VERTEX_ATTRIB_ARRAY_BUFFER_BINDING:
			return JS_NULL;
		default: {
			GLint v = 0;
			glGetVertexAttribiv(index, pname, &v);
			return JS_NewInt32(ctx, v);
		}
	}
}

FN(getVertexAttribOffset) {
	void *p = nullptr;
	glGetVertexAttribPointerv(ARG_U(0), ARG_U(1), &p);
	return JS_NewInt64(ctx, (int64_t)(uintptr_t)p);
}

// ---------------------------------------------------------------------------------------------------------------------
// Shaders and programs.
// ---------------------------------------------------------------------------------------------------------------------

FN(createShader) {
	STATE();
	GLuint name = glCreateShader(ARG_U(0));
	if (name == 0) {
		return JS_NULL;
	}
	return new_object(ctx, s, KIND_SHADER, name);
}

FN(createProgram) {
	STATE();
	GLuint name = glCreateProgram();
	return new_object(ctx, s, KIND_PROGRAM, name);
}

// Rewrites a `#version 300 es` shader for desktop GL 3.3 core.
static std::string rewrite_glsl_for_desktop(const std::string &p_source) {
	std::string out;
	out.reserve(p_source.size());
	size_t pos = 0;
	bool version_done = false;
	while (pos < p_source.size()) {
		size_t eol = p_source.find('\n', pos);
		size_t end = eol == std::string::npos ? p_source.size() : eol + 1;
		std::string line = p_source.substr(pos, end - pos);
		pos = end;

		size_t first = line.find_first_not_of(" \t");
		bool is_directive = first != std::string::npos && line[first] == '#';
		if (is_directive) {
			size_t word_start = line.find_first_not_of(" \t", first + 1);
			if (word_start != std::string::npos) {
				if (!version_done && line.compare(word_start, 7, "version") == 0) {
					version_done = true;
					if (line.find("300 es", word_start) != std::string::npos || line.find("310 es", word_start) != std::string::npos) {
						line = "#version 330 core\n";
					}
				} else if (line.compare(word_start, 9, "extension") == 0) {
					// Desktop GL 3.3 rejects the ES/WebGL extensions three.js emits (GL_EXT_*, GL_OES_*, GL_ANGLE_*...).
					size_t name_start = line.find_first_not_of(" \t", word_start + 9);
					if (name_start != std::string::npos && line.compare(name_start, 7, "GL_ARB_") != 0) {
						// Keep the line count stable for error messages.
						line = "\n";
					}
				}
			}
		}
		out += line;
	}
	return out;
}

FN(shaderSource) {
	STATE();
	GLObj *o = JS_IsObject(ARG(0)) ? get_obj(ARG(0), KIND_SHADER) : nullptr;
	if (!o) {
		return JS_ThrowTypeError(ctx, "parameter 1 is not of type 'WebGLShader'");
	}
	CString src(ctx, ARG(1));
	if (!src.valid()) {
		return JS_EXCEPTION;
	}
	o->source = src.to_std();
	std::string gl_source = s->gles ? o->source : rewrite_glsl_for_desktop(o->source);
	const GLchar *ptr = gl_source.c_str();
	GLint len = (GLint)gl_source.size();
	glShaderSource(o->name, 1, &ptr, &len);
	return JS_UNDEFINED;
}

FN(getShaderSource) {
	GLObj *o = JS_IsObject(ARG(0)) ? get_obj(ARG(0), KIND_SHADER) : nullptr;
	if (!o) {
		return JS_NULL;
	}
	return JS_NewStringLen(ctx, o->source.data(), o->source.size());
}

FN(compileShader) {
	OBJ_NAME(shader, 0, KIND_SHADER);
	glCompileShader(shader);
	return JS_UNDEFINED;
}

FN(attachShader) {
	OBJ_NAME(program, 0, KIND_PROGRAM);
	OBJ_NAME(shader, 1, KIND_SHADER);
	glAttachShader(program, shader);
	return JS_UNDEFINED;
}

FN(detachShader) {
	OBJ_NAME(program, 0, KIND_PROGRAM);
	OBJ_NAME(shader, 1, KIND_SHADER);
	glDetachShader(program, shader);
	return JS_UNDEFINED;
}

FN(linkProgram) {
	OBJ_NAME(program, 0, KIND_PROGRAM);
	glLinkProgram(program);
	return JS_UNDEFINED;
}

FN(validateProgram) {
	OBJ_NAME(program, 0, KIND_PROGRAM);
	glValidateProgram(program);
	return JS_UNDEFINED;
}

FN(useProgram) {
	OBJ_NAME(program, 0, KIND_PROGRAM);
	glUseProgram(program);
	return JS_UNDEFINED;
}

FN(bindAttribLocation) {
	OBJ_NAME(program, 0, KIND_PROGRAM);
	CString name(ctx, ARG(2));
	if (!name.valid()) {
		return JS_EXCEPTION;
	}
	glBindAttribLocation(program, ARG_U(1), name.to_std().c_str());
	return JS_UNDEFINED;
}

FN(getShaderParameter) {
	OBJ_NAME(shader, 0, KIND_SHADER);
	GLenum pname = ARG_U(1);
	GLint v = 0;
	glGetShaderiv(shader, pname, &v);
	if (pname == GL_COMPILE_STATUS || pname == GL_DELETE_STATUS) {
		return JS_NewBool(ctx, v != 0);
	}
	return JS_NewInt32(ctx, v);
}

FN(getProgramParameter) {
	OBJ_NAME(program, 0, KIND_PROGRAM);
	GLenum pname = ARG_U(1);
	if (pname == 0x91B1) {
		// COMPLETION_STATUS_KHR: linking is synchronous here.
		return JS_TRUE;
	}
	GLint v = 0;
	glGetProgramiv(program, pname, &v);
	if (pname == GL_LINK_STATUS || pname == GL_DELETE_STATUS || pname == GL_VALIDATE_STATUS) {
		return JS_NewBool(ctx, v != 0);
	}
	return JS_NewInt32(ctx, v);
}

FN(getShaderInfoLog) {
	OBJ_NAME(shader, 0, KIND_SHADER);
	GLint len = 0;
	glGetShaderiv(shader, GL_INFO_LOG_LENGTH, &len);
	if (len <= 1) {
		return JS_NewString(ctx, "");
	}
	std::string buf(len, '\0');
	GLsizei written = 0;
	glGetShaderInfoLog(shader, len, &written, &buf[0]);
	return JS_NewStringLen(ctx, buf.data(), written);
}

FN(getProgramInfoLog) {
	OBJ_NAME(program, 0, KIND_PROGRAM);
	GLint len = 0;
	glGetProgramiv(program, GL_INFO_LOG_LENGTH, &len);
	if (len <= 1) {
		return JS_NewString(ctx, "");
	}
	std::string buf(len, '\0');
	GLsizei written = 0;
	glGetProgramInfoLog(program, len, &written, &buf[0]);
	return JS_NewStringLen(ctx, buf.data(), written);
}

FN(getAttachedShaders) {
	OBJ_NAME(program, 0, KIND_PROGRAM);
	// Wrappers for the shaders are not tracked: return an array of the right length with nulls.
	GLint count = 0;
	glGetProgramiv(program, GL_ATTACHED_SHADERS, &count);
	JSValue arr = JS_NewArray(ctx);
	for (GLint i = 0; i < count; i++) {
		JS_SetPropertyUint32(ctx, arr, i, JS_NULL);
	}
	return arr;
}

static JSValue make_active_info(JSContext *ctx, const char *p_name, GLint p_size, GLenum p_type) {
	JSValue obj = JS_NewObject(ctx);
	JS_SetPropertyStr(ctx, obj, "name", JS_NewString(ctx, p_name));
	JS_SetPropertyStr(ctx, obj, "size", JS_NewInt32(ctx, p_size));
	JS_SetPropertyStr(ctx, obj, "type", JS_NewUint32(ctx, p_type));
	return obj;
}

FN(getActiveUniform) {
	OBJ_NAME(program, 0, KIND_PROGRAM);
	GLint max_len = 0;
	glGetProgramiv(program, GL_ACTIVE_UNIFORM_MAX_LENGTH, &max_len);
	std::string buf(std::max(max_len, 1), '\0');
	GLsizei len = 0;
	GLint size = 0;
	GLenum type = 0;
	glGetActiveUniform(program, ARG_U(1), (GLsizei)buf.size(), &len, &size, &type, &buf[0]);
	if (type == 0) {
		return JS_NULL;
	}
	buf.resize(len);
	return make_active_info(ctx, buf.c_str(), size, type);
}

FN(getActiveAttrib) {
	OBJ_NAME(program, 0, KIND_PROGRAM);
	GLint max_len = 0;
	glGetProgramiv(program, GL_ACTIVE_ATTRIBUTE_MAX_LENGTH, &max_len);
	std::string buf(std::max(max_len, 1), '\0');
	GLsizei len = 0;
	GLint size = 0;
	GLenum type = 0;
	glGetActiveAttrib(program, ARG_U(1), (GLsizei)buf.size(), &len, &size, &type, &buf[0]);
	if (type == 0) {
		return JS_NULL;
	}
	buf.resize(len);
	return make_active_info(ctx, buf.c_str(), size, type);
}

FN(getAttribLocation) {
	STATE();
	OBJ_NAME(program, 0, KIND_PROGRAM);
	CString name(ctx, ARG(1));
	if (!name.valid()) {
		return JS_EXCEPTION;
	}
	return JS_NewInt32(ctx, glGetAttribLocation(program, name.to_std().c_str()));
}

FN(getUniformLocation) {
	STATE();
	OBJ_NAME(program, 0, KIND_PROGRAM);
	CString name(ctx, ARG(1));
	if (!name.valid()) {
		return JS_EXCEPTION;
	}
	GLint loc = glGetUniformLocation(program, name.to_std().c_str());
	if (loc < 0) {
		return JS_NULL;
	}
	JSValue obj = new_object(ctx, s, KIND_UNIFORM_LOCATION, program);
	if (JS_IsException(obj)) {
		return obj;
	}
	get_obj(obj, KIND_UNIFORM_LOCATION)->location = loc;
	return obj;
}

FN(getUniformBlockIndex) {
	OBJ_NAME(program, 0, KIND_PROGRAM);
	CString name(ctx, ARG(1));
	if (!name.valid()) {
		return JS_EXCEPTION;
	}
	return JS_NewUint32(ctx, glGetUniformBlockIndex(program, name.to_std().c_str()));
}

FN(uniformBlockBinding) {
	OBJ_NAME(program, 0, KIND_PROGRAM);
	glUniformBlockBinding(program, ARG_U(1), ARG_U(2));
	return JS_UNDEFINED;
}

FN(getActiveUniformBlockParameter) {
	OBJ_NAME(program, 0, KIND_PROGRAM);
	GLenum pname = ARG_U(2);
	if (pname == GL_UNIFORM_BLOCK_ACTIVE_UNIFORM_INDICES) {
		GLint count = 0;
		glGetActiveUniformBlockiv(program, ARG_U(1), GL_UNIFORM_BLOCK_ACTIVE_UNIFORMS, &count);
		std::vector<GLint> v(std::max(count, 0));
		if (count > 0) {
			glGetActiveUniformBlockiv(program, ARG_U(1), pname, v.data());
		}
		return make_typed_array(ctx, JS_TYPED_ARRAY_UINT32, v.data(), v.size(), sizeof(GLint));
	}
	GLint v = 0;
	glGetActiveUniformBlockiv(program, ARG_U(1), pname, &v);
	if (pname == GL_UNIFORM_BLOCK_REFERENCED_BY_VERTEX_SHADER || pname == GL_UNIFORM_BLOCK_REFERENCED_BY_FRAGMENT_SHADER) {
		return JS_NewBool(ctx, v != 0);
	}
	return JS_NewInt32(ctx, v);
}

FN(getActiveUniformBlockName) {
	OBJ_NAME(program, 0, KIND_PROGRAM);
	GLint len = 0;
	glGetActiveUniformBlockiv(program, ARG_U(1), GL_UNIFORM_BLOCK_NAME_LENGTH, &len);
	std::string buf(std::max(len, 1), '\0');
	GLsizei written = 0;
	glGetActiveUniformBlockName(program, ARG_U(1), (GLsizei)buf.size(), &written, &buf[0]);
	return JS_NewStringLen(ctx, buf.data(), written);
}

FN(getUniformIndices) {
	OBJ_NAME(program, 0, KIND_PROGRAM);
	JSValue names = ARG(1);
	JSValue len_val = JS_GetPropertyStr(ctx, names, "length");
	uint32_t n = 0;
	JS_ToUint32(ctx, &n, len_val);
	JS_FreeValue(ctx, len_val);
	std::vector<std::string> strs(n);
	std::vector<const GLchar *> ptrs(n);
	for (uint32_t i = 0; i < n; i++) {
		JSValue e = JS_GetPropertyUint32(ctx, names, i);
		CString cs(ctx, e);
		JS_FreeValue(ctx, e);
		strs[i] = cs.to_std();
		ptrs[i] = strs[i].c_str();
	}
	std::vector<GLuint> indices(n);
	if (n) {
		glGetUniformIndices(program, (GLsizei)n, ptrs.data(), indices.data());
	}
	JSValue arr = JS_NewArray(ctx);
	for (uint32_t i = 0; i < n; i++) {
		JS_SetPropertyUint32(ctx, arr, i, JS_NewUint32(ctx, indices[i]));
	}
	return arr;
}

FN(getActiveUniforms) {
	OBJ_NAME(program, 0, KIND_PROGRAM);
	std::vector<uint32_t> tmp;
	const uint32_t *idx = nullptr;
	size_t n = 0;
	if (!get_array_data<uint32_t>(ctx, ARG(1), JS_UNDEFINED, JS_UNDEFINED, tmp, idx, n)) {
		return JS_EXCEPTION;
	}
	GLenum pname = ARG_U(2);
	std::vector<GLint> out(n);
	if (n) {
		glGetActiveUniformsiv(program, (GLsizei)n, idx, pname, out.data());
	}
	JSValue arr = JS_NewArray(ctx);
	for (size_t i = 0; i < n; i++) {
		if (pname == GL_UNIFORM_IS_ROW_MAJOR) {
			JS_SetPropertyUint32(ctx, arr, (uint32_t)i, JS_NewBool(ctx, out[i] != 0));
		} else {
			JS_SetPropertyUint32(ctx, arr, (uint32_t)i, JS_NewInt32(ctx, out[i]));
		}
	}
	return arr;
}

FN(getShaderPrecisionFormat) {
	STATE();
	GLint range[2] = { 127, 127 };
	GLint precision = 23;
	if (s->gles) {
		glGetShaderPrecisionFormat(ARG_U(0), ARG_U(1), range, &precision);
	} else if (ARG_U(1) >= GL_LOW_INT && ARG_U(1) <= GL_HIGH_INT) {
		range[0] = range[1] = 31;
		precision = 0;
	}
	JSValue obj = JS_NewObject(ctx);
	JS_SetPropertyStr(ctx, obj, "rangeMin", JS_NewInt32(ctx, range[0]));
	JS_SetPropertyStr(ctx, obj, "rangeMax", JS_NewInt32(ctx, range[1]));
	JS_SetPropertyStr(ctx, obj, "precision", JS_NewInt32(ctx, precision));
	return obj;
}

// ---------------------------------------------------------------------------------------------------------------------
// Uniforms.
// ---------------------------------------------------------------------------------------------------------------------

// Returns false if the location is null (the call is then a no-op).
static bool uniform_location(JSContext *ctx, JSValueConst v, GLint &r_loc, bool &r_error) {
	r_error = false;
	if (JS_IsNull(v) || JS_IsUndefined(v)) {
		return false;
	}
	GLObj *o = get_obj(v, KIND_UNIFORM_LOCATION);
	if (!o) {
		JS_ThrowTypeError(ctx, "parameter 1 is not of type 'WebGLUniformLocation'");
		r_error = true;
		return false;
	}
	r_loc = o->location;
	return true;
}

#define UNIFORM_LOC() \
	GLint loc = -1; \
	bool loc_error = false; \
	if (!uniform_location(ctx, ARG(0), loc, loc_error)) { \
		return loc_error ? JS_EXCEPTION : JS_UNDEFINED; \
	}

// uniform{1..4}f (magic = N)
FN(uniformNf) {
	UNIFORM_LOC();
	switch (magic) {
		case 1:
			glUniform1f(loc, ARG_F(1));
			break;
		case 2:
			glUniform2f(loc, ARG_F(1), ARG_F(2));
			break;
		case 3:
			glUniform3f(loc, ARG_F(1), ARG_F(2), ARG_F(3));
			break;
		default:
			glUniform4f(loc, ARG_F(1), ARG_F(2), ARG_F(3), ARG_F(4));
			break;
	}
	return JS_UNDEFINED;
}

// uniform{1..4}i (magic = N)
FN(uniformNi) {
	UNIFORM_LOC();
	switch (magic) {
		case 1:
			glUniform1i(loc, ARG_I(1));
			break;
		case 2:
			glUniform2i(loc, ARG_I(1), ARG_I(2));
			break;
		case 3:
			glUniform3i(loc, ARG_I(1), ARG_I(2), ARG_I(3));
			break;
		default:
			glUniform4i(loc, ARG_I(1), ARG_I(2), ARG_I(3), ARG_I(4));
			break;
	}
	return JS_UNDEFINED;
}

// uniform{1..4}ui (magic = N)
FN(uniformNui) {
	UNIFORM_LOC();
	switch (magic) {
		case 1:
			glUniform1ui(loc, ARG_U(1));
			break;
		case 2:
			glUniform2ui(loc, ARG_U(1), ARG_U(2));
			break;
		case 3:
			glUniform3ui(loc, ARG_U(1), ARG_U(2), ARG_U(3));
			break;
		default:
			glUniform4ui(loc, ARG_U(1), ARG_U(2), ARG_U(3), ARG_U(4));
			break;
	}
	return JS_UNDEFINED;
}

// uniform{1..4}fv(location, data, srcOffset, srcLength) (magic = N)
FN(uniformNfv) {
	UNIFORM_LOC();
	std::vector<float> tmp;
	const float *p = nullptr;
	size_t count = 0;
	if (!get_array_data<float>(ctx, ARG(1), ARG(2), ARG(3), tmp, p, count)) {
		return JS_EXCEPTION;
	}
	GLsizei n = (GLsizei)(count / magic);
	if (n == 0) {
		return JS_UNDEFINED;
	}
	switch (magic) {
		case 1:
			glUniform1fv(loc, n, p);
			break;
		case 2:
			glUniform2fv(loc, n, p);
			break;
		case 3:
			glUniform3fv(loc, n, p);
			break;
		default:
			glUniform4fv(loc, n, p);
			break;
	}
	return JS_UNDEFINED;
}

FN(uniformNiv) {
	UNIFORM_LOC();
	std::vector<int32_t> tmp;
	const int32_t *p = nullptr;
	size_t count = 0;
	if (!get_array_data<int32_t>(ctx, ARG(1), ARG(2), ARG(3), tmp, p, count)) {
		return JS_EXCEPTION;
	}
	GLsizei n = (GLsizei)(count / magic);
	if (n == 0) {
		return JS_UNDEFINED;
	}
	switch (magic) {
		case 1:
			glUniform1iv(loc, n, p);
			break;
		case 2:
			glUniform2iv(loc, n, p);
			break;
		case 3:
			glUniform3iv(loc, n, p);
			break;
		default:
			glUniform4iv(loc, n, p);
			break;
	}
	return JS_UNDEFINED;
}

FN(uniformNuiv) {
	UNIFORM_LOC();
	std::vector<uint32_t> tmp;
	const uint32_t *p = nullptr;
	size_t count = 0;
	if (!get_array_data<uint32_t>(ctx, ARG(1), ARG(2), ARG(3), tmp, p, count)) {
		return JS_EXCEPTION;
	}
	GLsizei n = (GLsizei)(count / magic);
	if (n == 0) {
		return JS_UNDEFINED;
	}
	switch (magic) {
		case 1:
			glUniform1uiv(loc, n, p);
			break;
		case 2:
			glUniform2uiv(loc, n, p);
			break;
		case 3:
			glUniform3uiv(loc, n, p);
			break;
		default:
			glUniform4uiv(loc, n, p);
			break;
	}
	return JS_UNDEFINED;
}

// uniformMatrix{2,3,4}fv and the non-square variants (magic = columns * 10 + rows).
FN(uniformMatrix) {
	UNIFORM_LOC();
	std::vector<float> tmp;
	const float *p = nullptr;
	size_t count = 0;
	if (!get_array_data<float>(ctx, ARG(2), ARG(3), ARG(4), tmp, p, count)) {
		return JS_EXCEPTION;
	}
	int cols = magic / 10;
	int rows = magic % 10;
	GLsizei n = (GLsizei)(count / (size_t)(cols * rows));
	if (n == 0) {
		return JS_UNDEFINED;
	}
	GLboolean t = ARG_B(1) ? GL_TRUE : GL_FALSE;
	switch (magic) {
		case 22:
			glUniformMatrix2fv(loc, n, t, p);
			break;
		case 33:
			glUniformMatrix3fv(loc, n, t, p);
			break;
		case 44:
			glUniformMatrix4fv(loc, n, t, p);
			break;
		case 23:
			glUniformMatrix2x3fv(loc, n, t, p);
			break;
		case 32:
			glUniformMatrix3x2fv(loc, n, t, p);
			break;
		case 24:
			glUniformMatrix2x4fv(loc, n, t, p);
			break;
		case 42:
			glUniformMatrix4x2fv(loc, n, t, p);
			break;
		case 34:
			glUniformMatrix3x4fv(loc, n, t, p);
			break;
		case 43:
			glUniformMatrix4x3fv(loc, n, t, p);
			break;
		default:
			break;
	}
	return JS_UNDEFINED;
}

FN(getUniform) {
	OBJ_NAME(program, 0, KIND_PROGRAM);
	GLObj *lo = JS_IsObject(ARG(1)) ? get_obj(ARG(1), KIND_UNIFORM_LOCATION) : nullptr;
	if (!lo) {
		return JS_ThrowTypeError(ctx, "parameter 2 is not of type 'WebGLUniformLocation'");
	}
	float v[16] = {};
	glGetUniformfv(program, lo->location, v);
	return make_typed_array(ctx, JS_TYPED_ARRAY_FLOAT32, v, 4, sizeof(float));
}

// ---------------------------------------------------------------------------------------------------------------------
// Textures.
// ---------------------------------------------------------------------------------------------------------------------

FN(createTexture) {
	STATE();
	GLuint name = 0;
	glGenTextures(1, &name);
	return new_object(ctx, s, KIND_TEXTURE, name);
}

FN(activeTexture) {
	glActiveTexture(ARG_U(0));
	return JS_UNDEFINED;
}

FN(bindTexture) {
	OBJ_NAME(tex, 1, KIND_TEXTURE);
	glBindTexture(ARG_U(0), tex);
	return JS_UNDEFINED;
}

FN(generateMipmap) {
	glGenerateMipmap(ARG_U(0));
	return JS_UNDEFINED;
}

FN(texParameteri) {
	glTexParameteri(ARG_U(0), ARG_U(1), ARG_I(2));
	return JS_UNDEFINED;
}

FN(texParameterf) {
	glTexParameterf(ARG_U(0), ARG_U(1), ARG_F(2));
	return JS_UNDEFINED;
}

FN(getTexParameter) {
	GLenum pname = ARG_U(1);
	GLint v = 0;
	glGetTexParameteriv(ARG_U(0), pname, &v);
	return JS_NewInt32(ctx, v);
}

FN(pixelStorei) {
	STATE();
	GLenum pname = ARG_U(0);
	int param = ARG_I(1);
	PixelStore &ps = s->pixel_store;
	switch (pname) {
		case 0x9240: // UNPACK_FLIP_Y_WEBGL
			s->unpack_flip_y = param != 0;
			return JS_UNDEFINED;
		case 0x9241: // UNPACK_PREMULTIPLY_ALPHA_WEBGL
			s->unpack_premultiply = param != 0;
			return JS_UNDEFINED;
		case 0x9243: // UNPACK_COLORSPACE_CONVERSION_WEBGL
			s->unpack_colorspace = param;
			return JS_UNDEFINED;
		case GL_UNPACK_ALIGNMENT:
			ps.unpack_alignment = param;
			break;
		case GL_UNPACK_ROW_LENGTH:
			ps.unpack_row_length = param;
			break;
		case GL_UNPACK_SKIP_PIXELS:
			ps.unpack_skip_pixels = param;
			break;
		case GL_UNPACK_SKIP_ROWS:
			ps.unpack_skip_rows = param;
			break;
		case GL_UNPACK_SKIP_IMAGES:
			ps.unpack_skip_images = param;
			break;
		case GL_UNPACK_IMAGE_HEIGHT:
			ps.unpack_image_height = param;
			break;
		case GL_PACK_ALIGNMENT:
			ps.pack_alignment = param;
			break;
		case GL_PACK_ROW_LENGTH:
			ps.pack_row_length = param;
			break;
		case GL_PACK_SKIP_PIXELS:
			ps.pack_skip_pixels = param;
			break;
		case GL_PACK_SKIP_ROWS:
			ps.pack_skip_rows = param;
			break;
		default:
			break;
	}
	glPixelStorei(pname, param);
	return JS_UNDEFINED;
}

// texImage2D(target, level, internalformat, width, height, border, format, type, srcData | offset [, srcOffset])
// texImage2D(target, level, internalformat, format, type, source)
FN(texImage2D) {
	STATE();
	GLenum target = ARG_U(0);
	GLint level = ARG_I(1);
	GLint internal_format = ARG_I(2);
	int w, h, border;
	GLenum format, type;
	TexSource src;
	if (argc >= 9) {
		w = ARG_I(3);
		h = ARG_I(4);
		border = ARG_I(5);
		format = ARG_U(6);
		type = ARG_U(7);
		if (!parse_tex_source(ctx, ARG(8), ARG(9), src)) {
			return JS_EXCEPTION;
		}
	} else {
		format = ARG_U(3);
		type = ARG_U(4);
		border = 0;
		if (!parse_tex_source(ctx, ARG(5), JS_UNDEFINED, src)) {
			return JS_EXCEPTION;
		}
		if (src.width < 0) {
			return JS_ThrowTypeError(ctx, "texImage2D: the source needs width and height");
		}
		w = src.width;
		h = src.height;
	}
	if (!check_unpack_size(ctx, s, src, w, h, 1, format, type)) {
		return JS_EXCEPTION;
	}
	std::vector<uint8_t> storage;
	const uint8_t *ptr = process_pixels(s, src, w, h, 1, format, type, storage);
	glTexImage2D(target, level, internal_format, w, h, border, format, type, ptr);
	return JS_UNDEFINED;
}

// texSubImage2D(target, level, xoffset, yoffset, width, height, format, type, srcData | offset [, srcOffset])
// texSubImage2D(target, level, xoffset, yoffset, format, type, source)
FN(texSubImage2D) {
	STATE();
	GLenum target = ARG_U(0);
	GLint level = ARG_I(1);
	GLint x = ARG_I(2);
	GLint y = ARG_I(3);
	int w, h;
	GLenum format, type;
	TexSource src;
	if (argc >= 9) {
		w = ARG_I(4);
		h = ARG_I(5);
		format = ARG_U(6);
		type = ARG_U(7);
		if (!parse_tex_source(ctx, ARG(8), ARG(9), src)) {
			return JS_EXCEPTION;
		}
	} else {
		format = ARG_U(4);
		type = ARG_U(5);
		if (!parse_tex_source(ctx, ARG(6), JS_UNDEFINED, src)) {
			return JS_EXCEPTION;
		}
		if (src.width < 0) {
			return JS_ThrowTypeError(ctx, "texSubImage2D: the source needs width and height");
		}
		w = src.width;
		h = src.height;
	}
	if (!check_unpack_size(ctx, s, src, w, h, 1, format, type)) {
		return JS_EXCEPTION;
	}
	std::vector<uint8_t> storage;
	const uint8_t *ptr = process_pixels(s, src, w, h, 1, format, type, storage);
	glTexSubImage2D(target, level, x, y, w, h, format, type, ptr);
	return JS_UNDEFINED;
}

// texImage3D(target, level, internalformat, width, height, depth, border, format, type, srcData | offset [, srcOffset])
FN(texImage3D) {
	STATE();
	GLenum target = ARG_U(0);
	GLint level = ARG_I(1);
	GLint internal_format = ARG_I(2);
	int w = ARG_I(3), h = ARG_I(4), d = ARG_I(5), border = ARG_I(6);
	GLenum format = ARG_U(7);
	GLenum type = ARG_U(8);
	TexSource src;
	if (!parse_tex_source(ctx, ARG(9), ARG(10), src)) {
		return JS_EXCEPTION;
	}
	if (!check_unpack_size(ctx, s, src, w, h, d, format, type)) {
		return JS_EXCEPTION;
	}
	std::vector<uint8_t> storage;
	const uint8_t *ptr = process_pixels(s, src, w, h, d, format, type, storage);
	glTexImage3D(target, level, internal_format, w, h, d, border, format, type, ptr);
	return JS_UNDEFINED;
}

// texSubImage3D(target, level, xoffset, yoffset, zoffset, width, height, depth, format, type, srcData | offset [, srcOffset])
FN(texSubImage3D) {
	STATE();
	GLenum target = ARG_U(0);
	GLint level = ARG_I(1);
	GLint x = ARG_I(2), y = ARG_I(3), z = ARG_I(4);
	int w = ARG_I(5), h = ARG_I(6), d = ARG_I(7);
	GLenum format = ARG_U(8);
	GLenum type = ARG_U(9);
	TexSource src;
	if (!parse_tex_source(ctx, ARG(10), ARG(11), src)) {
		return JS_EXCEPTION;
	}
	if (!check_unpack_size(ctx, s, src, w, h, d, format, type)) {
		return JS_EXCEPTION;
	}
	std::vector<uint8_t> storage;
	const uint8_t *ptr = process_pixels(s, src, w, h, d, format, type, storage);
	glTexSubImage3D(target, level, x, y, z, w, h, d, format, type, ptr);
	return JS_UNDEFINED;
}

// Resolves the "(srcData, srcOffset, srcLength)" or "(imageSize, offset)" tail of compressedTex*.
static bool compressed_data(JSContext *ctx, int argc, JSValueConst *argv, int p_index, const void *&r_ptr, GLsizei &r_size) {
	JSValue v = ARG(p_index);
	if (JS_IsNumber(v)) {
		r_size = ARG_I(p_index);
		r_ptr = reinterpret_cast<const void *>((uintptr_t)ARG_I64(p_index + 1));
		return true;
	}
	View view;
	if (!get_view(ctx, v, view)) {
		JS_ThrowTypeError(ctx, "compressed texture data must be an ArrayBufferView");
		return false;
	}
	size_t off = (size_t)ARG_U(p_index + 1) * view.elem;
	size_t len = (size_t)ARG_U(p_index + 2) * view.elem;
	if (off > view.size) {
		JS_ThrowRangeError(ctx, "srcOffset is out of range");
		return false;
	}
	size_t size = len ? len : view.size - off;
	if (off + size > view.size) {
		JS_ThrowRangeError(ctx, "srcLength is out of range");
		return false;
	}
	r_ptr = view.ptr + off;
	r_size = (GLsizei)size;
	return true;
}

FN(compressedTexImage2D) {
	const void *ptr = nullptr;
	GLsizei size = 0;
	if (!compressed_data(ctx, argc, argv, 6, ptr, size)) {
		return JS_EXCEPTION;
	}
	glCompressedTexImage2D(ARG_U(0), ARG_I(1), ARG_U(2), ARG_I(3), ARG_I(4), ARG_I(5), size, ptr);
	return JS_UNDEFINED;
}

FN(compressedTexSubImage2D) {
	const void *ptr = nullptr;
	GLsizei size = 0;
	if (!compressed_data(ctx, argc, argv, 7, ptr, size)) {
		return JS_EXCEPTION;
	}
	glCompressedTexSubImage2D(ARG_U(0), ARG_I(1), ARG_I(2), ARG_I(3), ARG_I(4), ARG_I(5), ARG_U(6), size, ptr);
	return JS_UNDEFINED;
}

FN(compressedTexImage3D) {
	const void *ptr = nullptr;
	GLsizei size = 0;
	if (!compressed_data(ctx, argc, argv, 7, ptr, size)) {
		return JS_EXCEPTION;
	}
	glCompressedTexImage3D(ARG_U(0), ARG_I(1), ARG_U(2), ARG_I(3), ARG_I(4), ARG_I(5), ARG_I(6), size, ptr);
	return JS_UNDEFINED;
}

FN(compressedTexSubImage3D) {
	const void *ptr = nullptr;
	GLsizei size = 0;
	if (!compressed_data(ctx, argc, argv, 9, ptr, size)) {
		return JS_EXCEPTION;
	}
	glCompressedTexSubImage3D(ARG_U(0), ARG_I(1), ARG_I(2), ARG_I(3), ARG_I(4), ARG_I(5), ARG_I(6), ARG_I(7), ARG_U(8), size, ptr);
	return JS_UNDEFINED;
}

FN(copyTexImage2D) {
	glCopyTexImage2D(ARG_U(0), ARG_I(1), ARG_U(2), ARG_I(3), ARG_I(4), ARG_I(5), ARG_I(6), ARG_I(7));
	return JS_UNDEFINED;
}

FN(copyTexSubImage2D) {
	glCopyTexSubImage2D(ARG_U(0), ARG_I(1), ARG_I(2), ARG_I(3), ARG_I(4), ARG_I(5), ARG_I(6), ARG_I(7));
	return JS_UNDEFINED;
}

FN(copyTexSubImage3D) {
	glCopyTexSubImage3D(ARG_U(0), ARG_I(1), ARG_I(2), ARG_I(3), ARG_I(4), ARG_I(5), ARG_I(6), ARG_I(7), ARG_I(8));
	return JS_UNDEFINED;
}

static GLenum cube_face_target(int p_face) {
	return GL_TEXTURE_CUBE_MAP_POSITIVE_X + p_face;
}

// texStorage2D(target, levels, internalformat, width, height)
FN(texStorage2D) {
	GLenum target = ARG_U(0);
	GLsizei levels = ARG_I(1);
	GLenum ifmt = ARG_U(2);
	GLsizei w = ARG_I(3), h = ARG_I(4);
	if (glTexStorage2D) {
		glTexStorage2D(target, levels, ifmt, w, h);
		return JS_UNDEFINED;
	}
	// Desktop GL without ARB_texture_storage: allocate each level with glTexImage2D.
	GLenum format, type;
	if (!sized_format_info(ifmt, format, type)) {
		return JS_ThrowTypeError(ctx, "texStorage2D: unsupported internal format 0x%x", ifmt);
	}
	for (int l = 0; l < levels; l++) {
		GLsizei lw = std::max(1, w >> l), lh = std::max(1, h >> l);
		if (target == GL_TEXTURE_CUBE_MAP) {
			for (int f = 0; f < 6; f++) {
				glTexImage2D(cube_face_target(f), l, ifmt, lw, lh, 0, format, type, nullptr);
			}
		} else {
			glTexImage2D(target, l, ifmt, lw, lh, 0, format, type, nullptr);
		}
	}
	return JS_UNDEFINED;
}

// texStorage3D(target, levels, internalformat, width, height, depth)
FN(texStorage3D) {
	GLenum target = ARG_U(0);
	GLsizei levels = ARG_I(1);
	GLenum ifmt = ARG_U(2);
	GLsizei w = ARG_I(3), h = ARG_I(4), d = ARG_I(5);
	if (glTexStorage3D) {
		glTexStorage3D(target, levels, ifmt, w, h, d);
		return JS_UNDEFINED;
	}
	GLenum format, type;
	if (!sized_format_info(ifmt, format, type)) {
		return JS_ThrowTypeError(ctx, "texStorage3D: unsupported internal format 0x%x", ifmt);
	}
	for (int l = 0; l < levels; l++) {
		GLsizei lw = std::max(1, w >> l), lh = std::max(1, h >> l);
		GLsizei ld = target == GL_TEXTURE_3D ? std::max(1, d >> l) : d;
		glTexImage3D(target, l, ifmt, lw, lh, ld, 0, format, type, nullptr);
	}
	return JS_UNDEFINED;
}

// ---------------------------------------------------------------------------------------------------------------------
// Framebuffers and renderbuffers.
// ---------------------------------------------------------------------------------------------------------------------

FN(createFramebuffer) {
	STATE();
	GLuint name = 0;
	glGenFramebuffers(1, &name);
	return new_object(ctx, s, KIND_FRAMEBUFFER, name);
}

FN(createRenderbuffer) {
	STATE();
	GLuint name = 0;
	glGenRenderbuffers(1, &name);
	return new_object(ctx, s, KIND_RENDERBUFFER, name);
}

FN(bindFramebuffer) {
	STATE();
	OBJ_NAME(fbo, 1, KIND_FRAMEBUFFER);
	if (JS_IsNull(ARG(1)) || JS_IsUndefined(ARG(1))) {
		fbo = s->default_fbo;
	}
	glBindFramebuffer(ARG_U(0), fbo);
	return JS_UNDEFINED;
}

FN(bindRenderbuffer) {
	OBJ_NAME(rbo, 1, KIND_RENDERBUFFER);
	glBindRenderbuffer(ARG_U(0), rbo);
	return JS_UNDEFINED;
}

FN(framebufferTexture2D) {
	OBJ_NAME(tex, 3, KIND_TEXTURE);
	glFramebufferTexture2D(ARG_U(0), ARG_U(1), ARG_U(2), tex, ARG_I(4));
	return JS_UNDEFINED;
}

FN(framebufferTextureLayer) {
	OBJ_NAME(tex, 2, KIND_TEXTURE);
	glFramebufferTextureLayer(ARG_U(0), ARG_U(1), tex, ARG_I(3), ARG_I(4));
	return JS_UNDEFINED;
}

FN(framebufferRenderbuffer) {
	OBJ_NAME(rbo, 3, KIND_RENDERBUFFER);
	glFramebufferRenderbuffer(ARG_U(0), ARG_U(1), ARG_U(2), rbo);
	return JS_UNDEFINED;
}

FN(checkFramebufferStatus) {
	return JS_NewUint32(ctx, glCheckFramebufferStatus(ARG_U(0)));
}

FN(renderbufferStorage) {
	glRenderbufferStorage(ARG_U(0), ARG_U(1), ARG_I(2), ARG_I(3));
	return JS_UNDEFINED;
}

FN(renderbufferStorageMultisample) {
	glRenderbufferStorageMultisample(ARG_U(0), ARG_I(1), ARG_U(2), ARG_I(3), ARG_I(4));
	return JS_UNDEFINED;
}

FN(getRenderbufferParameter) {
	GLint v = 0;
	glGetRenderbufferParameteriv(ARG_U(0), ARG_U(1), &v);
	return JS_NewInt32(ctx, v);
}

FN(getFramebufferAttachmentParameter) {
	GLenum pname = ARG_U(2);
	GLint v = 0;
	glGetFramebufferAttachmentParameteriv(ARG_U(0), ARG_U(1), pname, &v);
	if (pname == GL_FRAMEBUFFER_ATTACHMENT_OBJECT_NAME) {
		return JS_NULL; // The wrappers are not tracked by name.
	}
	return JS_NewInt32(ctx, v);
}

// BACK/COLOR/DEPTH/STENCIL refer to the window framebuffer: translate them when the default framebuffer is an FBO.
static GLenum map_default_attachment(const ThreeWebGL2State *s, GLenum p_attachment) {
	if (s->default_fbo == 0) {
		return p_attachment;
	}
	switch (p_attachment) {
		case GL_BACK:
		case GL_COLOR:
			return GL_COLOR_ATTACHMENT0;
		case GL_DEPTH:
			return GL_DEPTH_ATTACHMENT;
		case GL_STENCIL:
			return GL_STENCIL_ATTACHMENT;
		default:
			return p_attachment;
	}
}

FN(blitFramebuffer) {
	glBlitFramebuffer(ARG_I(0), ARG_I(1), ARG_I(2), ARG_I(3), ARG_I(4), ARG_I(5), ARG_I(6), ARG_I(7), ARG_U(8), ARG_U(9));
	return JS_UNDEFINED;
}

FN(invalidateFramebuffer) {
	STATE();
	std::vector<uint32_t> tmp;
	const uint32_t *p = nullptr;
	size_t count = 0;
	if (!get_array_data<uint32_t>(ctx, ARG(1), JS_UNDEFINED, JS_UNDEFINED, tmp, p, count)) {
		return JS_EXCEPTION;
	}
	std::vector<GLenum> att(count);
	for (size_t i = 0; i < count; i++) {
		att[i] = map_default_attachment(s, p[i]);
	}
	if (glInvalidateFramebuffer && count) {
		glInvalidateFramebuffer(ARG_U(0), (GLsizei)count, att.data());
	}
	return JS_UNDEFINED;
}

FN(invalidateSubFramebuffer) {
	STATE();
	std::vector<uint32_t> tmp;
	const uint32_t *p = nullptr;
	size_t count = 0;
	if (!get_array_data<uint32_t>(ctx, ARG(1), JS_UNDEFINED, JS_UNDEFINED, tmp, p, count)) {
		return JS_EXCEPTION;
	}
	std::vector<GLenum> att(count);
	for (size_t i = 0; i < count; i++) {
		att[i] = map_default_attachment(s, p[i]);
	}
	if (glInvalidateSubFramebuffer && count) {
		glInvalidateSubFramebuffer(ARG_U(0), (GLsizei)count, att.data(), ARG_I(2), ARG_I(3), ARG_I(4), ARG_I(5));
	}
	return JS_UNDEFINED;
}

FN(readBuffer) {
	STATE();
	glReadBuffer(map_default_attachment(s, ARG_U(0)));
	return JS_UNDEFINED;
}

FN(drawBuffers) {
	STATE();
	std::vector<uint32_t> tmp;
	const uint32_t *p = nullptr;
	size_t count = 0;
	if (!get_array_data<uint32_t>(ctx, ARG(0), JS_UNDEFINED, JS_UNDEFINED, tmp, p, count)) {
		return JS_EXCEPTION;
	}
	std::vector<GLenum> bufs(count);
	for (size_t i = 0; i < count; i++) {
		bufs[i] = map_default_attachment(s, p[i]);
	}
	glDrawBuffers((GLsizei)count, bufs.data());
	return JS_UNDEFINED;
}

// readPixels(x, y, width, height, format, type, dstData | offset [, dstOffset])
FN(readPixels) {
	STATE();
	int w = ARG_I(2), h = ARG_I(3);
	GLenum format = ARG_U(4);
	GLenum type = ARG_U(5);
	JSValue dst = ARG(6);
	if (JS_IsNumber(dst)) {
		glReadPixels(ARG_I(0), ARG_I(1), w, h, format, type, reinterpret_cast<void *>((uintptr_t)ARG_I64(6)));
		return JS_UNDEFINED;
	}
	View view;
	if (!get_view(ctx, dst, view)) {
		return JS_ThrowTypeError(ctx, "readPixels: expected an ArrayBufferView or an offset");
	}
	size_t off = (size_t)ARG_U(7) * view.elem;
	if (off > view.size) {
		return JS_ThrowRangeError(ctx, "readPixels: dstOffset is out of range");
	}
	int bpp = pixel_bytes(format, type);
	if (bpp > 0 && w > 0 && h > 0) {
		const PixelStore &ps = s->pixel_store;
		size_t row_pixels = ps.pack_row_length > 0 ? ps.pack_row_length : w;
		size_t align = std::max(1, ps.pack_alignment);
		size_t stride = ((row_pixels * bpp + align - 1) / align) * align;
		size_t need = (size_t)(h - 1) * stride + (size_t)w * bpp + ((size_t)ps.pack_skip_rows * stride + (size_t)ps.pack_skip_pixels * bpp);
		if (need > view.size - off) {
			return JS_ThrowRangeError(ctx, "readPixels: the destination buffer is too small (%zu bytes, %zu needed)", view.size - off, need);
		}
	}
	glReadPixels(ARG_I(0), ARG_I(1), w, h, format, type, view.ptr + off);
	return JS_UNDEFINED;
}

// clearBuffer{fv,iv,uiv}(buffer, drawbuffer, values, srcOffset) (magic: 0 = float, 1 = int, 2 = uint)
FN(clearBufferv) {
	GLenum buffer = ARG_U(0);
	GLint drawbuffer = ARG_I(1);
	if (magic == 0) {
		std::vector<float> tmp;
		const float *p = nullptr;
		size_t count = 0;
		if (!get_array_data<float>(ctx, ARG(2), ARG(3), JS_UNDEFINED, tmp, p, count)) {
			return JS_EXCEPTION;
		}
		glClearBufferfv(buffer, drawbuffer, p);
	} else if (magic == 1) {
		std::vector<int32_t> tmp;
		const int32_t *p = nullptr;
		size_t count = 0;
		if (!get_array_data<int32_t>(ctx, ARG(2), ARG(3), JS_UNDEFINED, tmp, p, count)) {
			return JS_EXCEPTION;
		}
		glClearBufferiv(buffer, drawbuffer, p);
	} else {
		std::vector<uint32_t> tmp;
		const uint32_t *p = nullptr;
		size_t count = 0;
		if (!get_array_data<uint32_t>(ctx, ARG(2), ARG(3), JS_UNDEFINED, tmp, p, count)) {
			return JS_EXCEPTION;
		}
		glClearBufferuiv(buffer, drawbuffer, p);
	}
	return JS_UNDEFINED;
}

FN(clearBufferfi) {
	glClearBufferfi(ARG_U(0), ARG_I(1), ARG_F(2), ARG_I(3));
	return JS_UNDEFINED;
}

// ---------------------------------------------------------------------------------------------------------------------
// Fixed function state.
// ---------------------------------------------------------------------------------------------------------------------

FN(enable) {
	glEnable(ARG_U(0));
	return JS_UNDEFINED;
}

FN(disable) {
	glDisable(ARG_U(0));
	return JS_UNDEFINED;
}

FN(isEnabled) {
	return JS_NewBool(ctx, glIsEnabled(ARG_U(0)) != GL_FALSE);
}

FN(viewport) {
	glViewport(ARG_I(0), ARG_I(1), ARG_I(2), ARG_I(3));
	return JS_UNDEFINED;
}

FN(scissor) {
	glScissor(ARG_I(0), ARG_I(1), ARG_I(2), ARG_I(3));
	return JS_UNDEFINED;
}

FN(clear) {
	glClear(ARG_U(0));
	return JS_UNDEFINED;
}

FN(clearColor) {
	glClearColor(ARG_F(0), ARG_F(1), ARG_F(2), ARG_F(3));
	return JS_UNDEFINED;
}

FN(clearDepth) {
	STATE();
	if (s->gles) {
		glClearDepthf(ARG_F(0));
	} else {
#ifdef GL_API_ENABLED
		glClearDepth(ARG_D(0));
#endif
	}
	return JS_UNDEFINED;
}

FN(depthRange) {
	STATE();
	if (s->gles) {
		glDepthRangef(ARG_F(0), ARG_F(1));
	} else {
#ifdef GL_API_ENABLED
		glDepthRange(ARG_D(0), ARG_D(1));
#endif
	}
	return JS_UNDEFINED;
}

FN(clearStencil) {
	glClearStencil(ARG_I(0));
	return JS_UNDEFINED;
}

FN(colorMask) {
	glColorMask(ARG_B(0), ARG_B(1), ARG_B(2), ARG_B(3));
	return JS_UNDEFINED;
}

FN(depthMask) {
	glDepthMask(ARG_B(0));
	return JS_UNDEFINED;
}

FN(depthFunc) {
	glDepthFunc(ARG_U(0));
	return JS_UNDEFINED;
}

FN(stencilFunc) {
	glStencilFunc(ARG_U(0), ARG_I(1), ARG_U(2));
	return JS_UNDEFINED;
}

FN(stencilFuncSeparate) {
	glStencilFuncSeparate(ARG_U(0), ARG_U(1), ARG_I(2), ARG_U(3));
	return JS_UNDEFINED;
}

FN(stencilMask) {
	glStencilMask(ARG_U(0));
	return JS_UNDEFINED;
}

FN(stencilMaskSeparate) {
	glStencilMaskSeparate(ARG_U(0), ARG_U(1));
	return JS_UNDEFINED;
}

FN(stencilOp) {
	glStencilOp(ARG_U(0), ARG_U(1), ARG_U(2));
	return JS_UNDEFINED;
}

FN(stencilOpSeparate) {
	glStencilOpSeparate(ARG_U(0), ARG_U(1), ARG_U(2), ARG_U(3));
	return JS_UNDEFINED;
}

FN(blendColor) {
	glBlendColor(ARG_F(0), ARG_F(1), ARG_F(2), ARG_F(3));
	return JS_UNDEFINED;
}

FN(blendEquation) {
	glBlendEquation(ARG_U(0));
	return JS_UNDEFINED;
}

FN(blendEquationSeparate) {
	glBlendEquationSeparate(ARG_U(0), ARG_U(1));
	return JS_UNDEFINED;
}

FN(blendFunc) {
	glBlendFunc(ARG_U(0), ARG_U(1));
	return JS_UNDEFINED;
}

FN(blendFuncSeparate) {
	glBlendFuncSeparate(ARG_U(0), ARG_U(1), ARG_U(2), ARG_U(3));
	return JS_UNDEFINED;
}

FN(cullFace) {
	glCullFace(ARG_U(0));
	return JS_UNDEFINED;
}

FN(frontFace) {
	glFrontFace(ARG_U(0));
	return JS_UNDEFINED;
}

FN(lineWidth) {
	glLineWidth(ARG_F(0));
	return JS_UNDEFINED;
}

FN(polygonOffset) {
	glPolygonOffset(ARG_F(0), ARG_F(1));
	return JS_UNDEFINED;
}

FN(sampleCoverage) {
	glSampleCoverage(ARG_F(0), ARG_B(1));
	return JS_UNDEFINED;
}

FN(hint) {
	glHint(ARG_U(0), ARG_U(1));
	return JS_UNDEFINED;
}

FN(flush) {
	glFlush();
	return JS_UNDEFINED;
}

FN(finish) {
	glFinish();
	return JS_UNDEFINED;
}

FN(getError) {
	return JS_NewUint32(ctx, glGetError());
}

// ---------------------------------------------------------------------------------------------------------------------
// Drawing.
// ---------------------------------------------------------------------------------------------------------------------

FN(drawArrays) {
	glDrawArrays(ARG_U(0), ARG_I(1), ARG_I(2));
	return JS_UNDEFINED;
}

FN(drawElements) {
	glDrawElements(ARG_U(0), ARG_I(1), ARG_U(2), reinterpret_cast<const void *>((uintptr_t)ARG_I64(3)));
	return JS_UNDEFINED;
}

FN(drawArraysInstanced) {
	glDrawArraysInstanced(ARG_U(0), ARG_I(1), ARG_I(2), ARG_I(3));
	return JS_UNDEFINED;
}

FN(drawElementsInstanced) {
	glDrawElementsInstanced(ARG_U(0), ARG_I(1), ARG_U(2), reinterpret_cast<const void *>((uintptr_t)ARG_I64(3)), ARG_I(4));
	return JS_UNDEFINED;
}

FN(drawRangeElements) {
	glDrawRangeElements(ARG_U(0), ARG_U(1), ARG_U(2), ARG_I(3), ARG_U(4), reinterpret_cast<const void *>((uintptr_t)ARG_I64(5)));
	return JS_UNDEFINED;
}

// ---------------------------------------------------------------------------------------------------------------------
// Queries and sync objects.
// ---------------------------------------------------------------------------------------------------------------------

FN(createQuery) {
	STATE();
	GLuint name = 0;
	glGenQueries(1, &name);
	return new_object(ctx, s, KIND_QUERY, name);
}

FN(beginQuery) {
	OBJ_NAME(q, 1, KIND_QUERY);
	glBeginQuery(ARG_U(0), q);
	return JS_UNDEFINED;
}

FN(endQuery) {
	glEndQuery(ARG_U(0));
	return JS_UNDEFINED;
}

FN(getQuery) {
	return JS_NULL; // The active query wrapper is not tracked.
}

FN(getQueryParameter) {
	OBJ_NAME(q, 0, KIND_QUERY);
	GLenum pname = ARG_U(1);
	GLuint v = 0;
	glGetQueryObjectuiv(q, pname, &v);
	if (pname == GL_QUERY_RESULT_AVAILABLE) {
		return JS_NewBool(ctx, v != 0);
	}
	return JS_NewUint32(ctx, v);
}

FN(fenceSync) {
	STATE();
	GLsync sync = glFenceSync(ARG_U(0), ARG_U(1));
	if (!sync) {
		return JS_NULL;
	}
	JSValue obj = new_object(ctx, s, KIND_SYNC, 0);
	if (JS_IsException(obj)) {
		glDeleteSync(sync);
		return obj;
	}
	get_obj(obj, KIND_SYNC)->sync = sync;
	return obj;
}

FN(clientWaitSync) {
	GLObj *o = JS_IsObject(ARG(0)) ? get_obj(ARG(0), KIND_SYNC) : nullptr;
	if (!o || !o->sync) {
		return JS_ThrowTypeError(ctx, "parameter 1 is not of type 'WebGLSync'");
	}
	double t = ARG_D(2);
	GLuint64 timeout = t < 0 ? GL_TIMEOUT_IGNORED : (GLuint64)t;
	return JS_NewUint32(ctx, glClientWaitSync(o->sync, ARG_U(1), timeout));
}

FN(waitSync) {
	GLObj *o = JS_IsObject(ARG(0)) ? get_obj(ARG(0), KIND_SYNC) : nullptr;
	if (!o || !o->sync) {
		return JS_ThrowTypeError(ctx, "parameter 1 is not of type 'WebGLSync'");
	}
	glWaitSync(o->sync, 0, GL_TIMEOUT_IGNORED);
	return JS_UNDEFINED;
}

FN(getSyncParameter) {
	GLObj *o = JS_IsObject(ARG(0)) ? get_obj(ARG(0), KIND_SYNC) : nullptr;
	if (!o || !o->sync) {
		return JS_ThrowTypeError(ctx, "parameter 1 is not of type 'WebGLSync'");
	}
	GLint v = 0;
	GLsizei len = 0;
	glGetSynciv(o->sync, ARG_U(1), 1, &len, &v);
	return JS_NewInt32(ctx, v);
}

// ---------------------------------------------------------------------------------------------------------------------
// Context queries.
// ---------------------------------------------------------------------------------------------------------------------

static GLint get_int(GLenum p_pname, GLint p_default = 0) {
	GLint v = p_default;
	glGetIntegerv(p_pname, &v);
	return v;
}

static JSValue int_param(JSContext *ctx, GLenum p_pname) {
	return JS_NewInt32(ctx, get_int(p_pname));
}

static JSValue int_array_param(JSContext *ctx, GLenum p_pname, int p_count) {
	GLint v[4] = {};
	glGetIntegerv(p_pname, v);
	return make_typed_array(ctx, JS_TYPED_ARRAY_INT32, v, p_count, sizeof(GLint));
}

static JSValue float_array_param(JSContext *ctx, GLenum p_pname, int p_count) {
	GLfloat v[4] = {};
	glGetFloatv(p_pname, v);
	return make_typed_array(ctx, JS_TYPED_ARRAY_FLOAT32, v, p_count, sizeof(GLfloat));
}

static JSValue bool_param(JSContext *ctx, GLenum p_pname) {
	GLboolean v = GL_FALSE;
	glGetBooleanv(p_pname, &v);
	return JS_NewBool(ctx, v != GL_FALSE);
}

static JSValue float_param(JSContext *ctx, GLenum p_pname) {
	GLfloat v = 0;
	glGetFloatv(p_pname, &v);
	return JS_NewFloat64(ctx, v);
}

FN(getParameter) {
	STATE();
	GLenum pname = ARG_U(0);
	const PixelStore &ps = s->pixel_store;
	switch (pname) {
		// WebGL specific state.
		case 0x9240:
			return JS_NewBool(ctx, s->unpack_flip_y);
		case 0x9241:
			return JS_NewBool(ctx, s->unpack_premultiply);
		case 0x9243:
			return JS_NewInt32(ctx, s->unpack_colorspace);
		case 0x9245:
			return JS_NewString(ctx, s->vendor_string.c_str());
		case 0x9246:
			return JS_NewString(ctx, s->renderer_string.c_str());
		case GL_UNPACK_ALIGNMENT:
			return JS_NewInt32(ctx, ps.unpack_alignment);
		case GL_UNPACK_ROW_LENGTH:
			return JS_NewInt32(ctx, ps.unpack_row_length);
		case GL_UNPACK_SKIP_PIXELS:
			return JS_NewInt32(ctx, ps.unpack_skip_pixels);
		case GL_UNPACK_SKIP_ROWS:
			return JS_NewInt32(ctx, ps.unpack_skip_rows);
		case GL_UNPACK_SKIP_IMAGES:
			return JS_NewInt32(ctx, ps.unpack_skip_images);
		case GL_UNPACK_IMAGE_HEIGHT:
			return JS_NewInt32(ctx, ps.unpack_image_height);
		case GL_PACK_ALIGNMENT:
			return JS_NewInt32(ctx, ps.pack_alignment);
		case GL_PACK_ROW_LENGTH:
			return JS_NewInt32(ctx, ps.pack_row_length);
		case GL_PACK_SKIP_PIXELS:
			return JS_NewInt32(ctx, ps.pack_skip_pixels);
		case GL_PACK_SKIP_ROWS:
			return JS_NewInt32(ctx, ps.pack_skip_rows);

		// Strings.
		case GL_VERSION: {
			std::string v = std::string("WebGL 2.0 (") + s->version_string + ")";
			return JS_NewString(ctx, v.c_str());
		}
		case GL_VENDOR:
			return JS_NewString(ctx, "WebKit");
		case GL_RENDERER:
			return JS_NewString(ctx, "WebKit WebGL");
		case GL_SHADING_LANGUAGE_VERSION: {
			std::string v = std::string("WebGL GLSL ES 3.00 (") + gl_string(GL_SHADING_LANGUAGE_VERSION) + ")";
			return JS_NewString(ctx, v.c_str());
		}

		// Limits that desktop GL 3.3 core does not expose under the ES2 names.
		case GL_MAX_VERTEX_UNIFORM_VECTORS: {
			if (s->gles) {
				return int_param(ctx, pname);
			}
			return JS_NewInt32(ctx, get_int(GL_MAX_VERTEX_UNIFORM_COMPONENTS) / 4);
		}
		case GL_MAX_FRAGMENT_UNIFORM_VECTORS: {
			if (s->gles) {
				return int_param(ctx, pname);
			}
			return JS_NewInt32(ctx, get_int(GL_MAX_FRAGMENT_UNIFORM_COMPONENTS) / 4);
		}
		case GL_MAX_VARYING_VECTORS: {
			if (s->gles) {
				return int_param(ctx, pname);
			}
			return JS_NewInt32(ctx, std::min(get_int(GL_MAX_VERTEX_OUTPUT_COMPONENTS), get_int(GL_MAX_FRAGMENT_INPUT_COMPONENTS)) / 4);
		}
		case GL_IMPLEMENTATION_COLOR_READ_FORMAT:
		case GL_IMPLEMENTATION_COLOR_READ_TYPE: {
			clear_gl_errors();
			GLint v = 0;
			glGetIntegerv(pname, &v);
			if (glGetError() != GL_NO_ERROR || v == 0) {
				v = pname == GL_IMPLEMENTATION_COLOR_READ_FORMAT ? (GLint)GL_RGBA : (GLint)GL_UNSIGNED_BYTE;
			}
			return JS_NewInt32(ctx, v);
		}
		case 0x84FF: { // MAX_TEXTURE_MAX_ANISOTROPY_EXT
			if (!supports_anisotropic(s)) {
				return JS_NULL;
			}
			return float_param(ctx, pname);
		}

		// Plain integers.
		case GL_MAX_TEXTURE_SIZE:
		case GL_MAX_CUBE_MAP_TEXTURE_SIZE:
		case GL_MAX_VERTEX_ATTRIBS:
		case GL_MAX_COMBINED_TEXTURE_IMAGE_UNITS:
		case GL_MAX_VERTEX_TEXTURE_IMAGE_UNITS:
		case GL_MAX_TEXTURE_IMAGE_UNITS:
		case GL_MAX_RENDERBUFFER_SIZE:
		case GL_SUBPIXEL_BITS:
		case GL_RED_BITS:
		case GL_GREEN_BITS:
		case GL_BLUE_BITS:
		case GL_ALPHA_BITS:
		case GL_DEPTH_BITS:
		case GL_STENCIL_BITS:
		case GL_SAMPLES:
		case GL_SAMPLE_BUFFERS:
		case GL_MAX_SAMPLES:
		case GL_MAX_3D_TEXTURE_SIZE:
		case GL_MAX_ARRAY_TEXTURE_LAYERS:
		case GL_MAX_COLOR_ATTACHMENTS:
		case GL_MAX_DRAW_BUFFERS:
		case GL_MAX_ELEMENTS_INDICES:
		case GL_MAX_ELEMENTS_VERTICES:
		case GL_MAX_UNIFORM_BUFFER_BINDINGS:
		case GL_MAX_VERTEX_UNIFORM_BLOCKS:
		case GL_MAX_FRAGMENT_UNIFORM_BLOCKS:
		case GL_MAX_COMBINED_UNIFORM_BLOCKS:
		case GL_MAX_UNIFORM_BLOCK_SIZE:
		case GL_UNIFORM_BUFFER_OFFSET_ALIGNMENT:
		case GL_MAX_VERTEX_UNIFORM_COMPONENTS:
		case GL_MAX_FRAGMENT_UNIFORM_COMPONENTS:
		case GL_MAX_VERTEX_OUTPUT_COMPONENTS:
		case GL_MAX_FRAGMENT_INPUT_COMPONENTS:
		case GL_MIN_PROGRAM_TEXEL_OFFSET:
		case GL_MAX_PROGRAM_TEXEL_OFFSET:
		case GL_MAX_COMBINED_VERTEX_UNIFORM_COMPONENTS:
		case GL_MAX_COMBINED_FRAGMENT_UNIFORM_COMPONENTS:
		case GL_ACTIVE_TEXTURE:
		case GL_CULL_FACE_MODE:
		case GL_FRONT_FACE:
		case GL_DEPTH_FUNC:
		case GL_STENCIL_FUNC:
		case GL_STENCIL_FAIL:
		case GL_STENCIL_PASS_DEPTH_FAIL:
		case GL_STENCIL_PASS_DEPTH_PASS:
		case GL_STENCIL_REF:
		case GL_STENCIL_VALUE_MASK:
		case GL_STENCIL_WRITEMASK:
		case GL_STENCIL_BACK_FUNC:
		case GL_STENCIL_BACK_FAIL:
		case GL_STENCIL_BACK_PASS_DEPTH_FAIL:
		case GL_STENCIL_BACK_PASS_DEPTH_PASS:
		case GL_STENCIL_BACK_REF:
		case GL_STENCIL_BACK_VALUE_MASK:
		case GL_STENCIL_BACK_WRITEMASK:
		case GL_STENCIL_CLEAR_VALUE:
		case GL_BLEND_SRC_RGB:
		case GL_BLEND_SRC_ALPHA:
		case GL_BLEND_DST_RGB:
		case GL_BLEND_DST_ALPHA:
		case GL_BLEND_EQUATION_RGB:
		case GL_BLEND_EQUATION_ALPHA:
		case GL_GENERATE_MIPMAP_HINT:
		case GL_FRAGMENT_SHADER_DERIVATIVE_HINT:
		case GL_READ_BUFFER:
		case GL_DRAW_BUFFER0:
		case GL_DRAW_BUFFER1:
		case GL_DRAW_BUFFER2:
		case GL_DRAW_BUFFER3:
		case GL_DRAW_BUFFER4:
		case GL_DRAW_BUFFER5:
		case GL_DRAW_BUFFER6:
		case GL_DRAW_BUFFER7:
			return int_param(ctx, pname);

		// Booleans.
		case GL_BLEND:
		case GL_CULL_FACE:
		case GL_DEPTH_TEST:
		case GL_DEPTH_WRITEMASK:
		case GL_DITHER:
		case GL_POLYGON_OFFSET_FILL:
		case GL_SAMPLE_ALPHA_TO_COVERAGE:
		case GL_SAMPLE_COVERAGE:
		case GL_SAMPLE_COVERAGE_INVERT:
		case GL_SCISSOR_TEST:
		case GL_STENCIL_TEST:
		case GL_RASTERIZER_DISCARD:
			return bool_param(ctx, pname);

		// Floats.
		case GL_LINE_WIDTH:
		case GL_POLYGON_OFFSET_FACTOR:
		case GL_POLYGON_OFFSET_UNITS:
		case GL_SAMPLE_COVERAGE_VALUE:
		case GL_DEPTH_CLEAR_VALUE:
		case GL_MAX_TEXTURE_LOD_BIAS:
			return float_param(ctx, pname);

		// Arrays.
		case GL_VIEWPORT:
		case GL_SCISSOR_BOX:
			return int_array_param(ctx, pname, 4);
		case GL_MAX_VIEWPORT_DIMS:
			return int_array_param(ctx, pname, 2);
		case GL_ALIASED_LINE_WIDTH_RANGE:
		case GL_ALIASED_POINT_SIZE_RANGE:
		case GL_DEPTH_RANGE:
			return float_array_param(ctx, pname, 2);
		case GL_BLEND_COLOR:
		case GL_COLOR_CLEAR_VALUE:
			return float_array_param(ctx, pname, 4);
		case GL_COLOR_WRITEMASK: {
			GLboolean v[4] = {};
			glGetBooleanv(pname, v);
			JSValue arr = JS_NewArray(ctx);
			for (int i = 0; i < 4; i++) {
				JS_SetPropertyUint32(ctx, arr, i, JS_NewBool(ctx, v[i] != GL_FALSE));
			}
			return arr;
		}
		case GL_COMPRESSED_TEXTURE_FORMATS: {
			GLint n = get_int(GL_NUM_COMPRESSED_TEXTURE_FORMATS);
			std::vector<GLint> v(std::max(n, 0));
			if (n > 0) {
				glGetIntegerv(pname, v.data());
			}
			return make_typed_array(ctx, JS_TYPED_ARRAY_UINT32, v.data(), v.size(), sizeof(GLint));
		}

		// Bound objects: wrappers are not tracked by name.
		default:
			return JS_NULL;
	}
}

FN(getContextAttributes) {
	JSValue obj = JS_NewObject(ctx);
	JS_SetPropertyStr(ctx, obj, "alpha", JS_TRUE);
	JS_SetPropertyStr(ctx, obj, "depth", JS_TRUE);
	JS_SetPropertyStr(ctx, obj, "stencil", JS_TRUE);
	JS_SetPropertyStr(ctx, obj, "antialias", JS_FALSE);
	JS_SetPropertyStr(ctx, obj, "premultipliedAlpha", JS_TRUE);
	JS_SetPropertyStr(ctx, obj, "preserveDrawingBuffer", JS_FALSE);
	JS_SetPropertyStr(ctx, obj, "powerPreference", JS_NewString(ctx, "default"));
	JS_SetPropertyStr(ctx, obj, "failIfMajorPerformanceCaveat", JS_FALSE);
	JS_SetPropertyStr(ctx, obj, "desynchronized", JS_FALSE);
	return obj;
}

FN(isContextLost) {
	return JS_FALSE;
}

FN(makeXRCompatible) {
	return JS_UNDEFINED;
}

FN(getSupportedExtensions) {
	STATE();
	JSValue arr = JS_NewArray(ctx);
	uint32_t n = 0;
	for (const char *name : supported_extension_names) {
		if (extension_supported(s, name)) {
			JS_SetPropertyUint32(ctx, arr, n++, JS_NewString(ctx, name));
		}
	}
	return arr;
}

FN(getExtension) {
	STATE();
	CString name(ctx, ARG(0));
	if (!name.valid()) {
		return JS_EXCEPTION;
	}
	std::string n = name.to_std();
	if (!extension_supported(s, n)) {
		return JS_NULL;
	}
	auto it = s->extension_objects.find(n);
	if (it == s->extension_objects.end()) {
		it = s->extension_objects.emplace(n, build_extension_object(ctx, n)).first;
	}
	return JS_DupValue(ctx, it->second);
}

FN(getInternalformatParameter) {
	GLenum pname = ARG_U(2);
	if (pname != GL_SAMPLES || !glGetInternalformativ) {
		return make_typed_array(ctx, JS_TYPED_ARRAY_INT32, nullptr, 0, sizeof(GLint));
	}
	GLint count = 0;
	glGetInternalformativ(ARG_U(0), ARG_U(1), GL_NUM_SAMPLE_COUNTS, 1, &count);
	std::vector<GLint> v(std::max(count, 0));
	if (count > 0) {
		glGetInternalformativ(ARG_U(0), ARG_U(1), GL_SAMPLES, count, v.data());
	}
	return make_typed_array(ctx, JS_TYPED_ARRAY_INT32, v.data(), v.size(), sizeof(GLint));
}

// Accessors.

FN(get_drawingBufferWidth) {
	STATE();
	return JS_NewInt32(ctx, s->width);
}

FN(get_drawingBufferHeight) {
	STATE();
	return JS_NewInt32(ctx, s->height);
}

// ---------------------------------------------------------------------------------------------------------------------
// Registration.
// ---------------------------------------------------------------------------------------------------------------------

struct MethodEntry {
	const char *name;
	JSCFunctionMagic *func;
	int nargs;
	int magic;
};

#define M(m_name, m_nargs) \
	{ #m_name, gl_##m_name, m_nargs, 0 }
#define MM(m_name, m_func, m_nargs, m_magic) \
	{ #m_name, gl_##m_func, m_nargs, m_magic }

// clang-format off
static const MethodEntry method_table[] = {
	// Buffers.
	M(createBuffer, 0),
	MM(deleteBuffer, deleteObject, 1, KIND_BUFFER),
	MM(isBuffer, isObject, 1, KIND_BUFFER),
	M(bindBuffer, 2),
	M(bindBufferBase, 3),
	M(bindBufferRange, 5),
	M(bufferData, 3),
	M(bufferSubData, 3),
	M(getBufferSubData, 3),
	M(copyBufferSubData, 5),
	M(getBufferParameter, 2),

	// Vertex arrays.
	M(createVertexArray, 0),
	MM(deleteVertexArray, deleteObject, 1, KIND_VAO),
	MM(isVertexArray, isObject, 1, KIND_VAO),
	M(bindVertexArray, 1),
	M(enableVertexAttribArray, 1),
	M(disableVertexAttribArray, 1),
	M(vertexAttribPointer, 6),
	M(vertexAttribIPointer, 5),
	M(vertexAttribDivisor, 2),
	MM(vertexAttrib1f, vertexAttribNf, 2, 1),
	MM(vertexAttrib2f, vertexAttribNf, 3, 2),
	MM(vertexAttrib3f, vertexAttribNf, 4, 3),
	MM(vertexAttrib4f, vertexAttribNf, 5, 4),
	MM(vertexAttrib1fv, vertexAttribNfv, 2, 1),
	MM(vertexAttrib2fv, vertexAttribNfv, 2, 2),
	MM(vertexAttrib3fv, vertexAttribNfv, 2, 3),
	MM(vertexAttrib4fv, vertexAttribNfv, 2, 4),
	M(vertexAttribI4i, 5),
	M(vertexAttribI4ui, 5),
	M(vertexAttribI4iv, 2),
	M(vertexAttribI4uiv, 2),
	M(getVertexAttrib, 2),
	M(getVertexAttribOffset, 2),

	// Shaders and programs.
	M(createShader, 1),
	MM(deleteShader, deleteObject, 1, KIND_SHADER),
	MM(isShader, isObject, 1, KIND_SHADER),
	M(createProgram, 0),
	MM(deleteProgram, deleteObject, 1, KIND_PROGRAM),
	MM(isProgram, isObject, 1, KIND_PROGRAM),
	M(shaderSource, 2),
	M(getShaderSource, 1),
	M(compileShader, 1),
	M(attachShader, 2),
	M(detachShader, 2),
	M(linkProgram, 1),
	M(validateProgram, 1),
	M(useProgram, 1),
	M(bindAttribLocation, 3),
	M(getShaderParameter, 2),
	M(getProgramParameter, 2),
	M(getShaderInfoLog, 1),
	M(getProgramInfoLog, 1),
	M(getAttachedShaders, 1),
	M(getActiveUniform, 2),
	M(getActiveAttrib, 2),
	M(getAttribLocation, 2),
	M(getUniformLocation, 2),
	M(getUniformBlockIndex, 2),
	M(uniformBlockBinding, 3),
	M(getActiveUniformBlockParameter, 3),
	M(getActiveUniformBlockName, 2),
	M(getUniformIndices, 2),
	M(getActiveUniforms, 3),
	M(getShaderPrecisionFormat, 2),

	// Uniforms.
	MM(uniform1f, uniformNf, 2, 1),
	MM(uniform2f, uniformNf, 3, 2),
	MM(uniform3f, uniformNf, 4, 3),
	MM(uniform4f, uniformNf, 5, 4),
	MM(uniform1i, uniformNi, 2, 1),
	MM(uniform2i, uniformNi, 3, 2),
	MM(uniform3i, uniformNi, 4, 3),
	MM(uniform4i, uniformNi, 5, 4),
	MM(uniform1ui, uniformNui, 2, 1),
	MM(uniform2ui, uniformNui, 3, 2),
	MM(uniform3ui, uniformNui, 4, 3),
	MM(uniform4ui, uniformNui, 5, 4),
	MM(uniform1fv, uniformNfv, 2, 1),
	MM(uniform2fv, uniformNfv, 2, 2),
	MM(uniform3fv, uniformNfv, 2, 3),
	MM(uniform4fv, uniformNfv, 2, 4),
	MM(uniform1iv, uniformNiv, 2, 1),
	MM(uniform2iv, uniformNiv, 2, 2),
	MM(uniform3iv, uniformNiv, 2, 3),
	MM(uniform4iv, uniformNiv, 2, 4),
	MM(uniform1uiv, uniformNuiv, 2, 1),
	MM(uniform2uiv, uniformNuiv, 2, 2),
	MM(uniform3uiv, uniformNuiv, 2, 3),
	MM(uniform4uiv, uniformNuiv, 2, 4),
	MM(uniformMatrix2fv, uniformMatrix, 3, 22),
	MM(uniformMatrix3fv, uniformMatrix, 3, 33),
	MM(uniformMatrix4fv, uniformMatrix, 3, 44),
	MM(uniformMatrix2x3fv, uniformMatrix, 3, 23),
	MM(uniformMatrix3x2fv, uniformMatrix, 3, 32),
	MM(uniformMatrix2x4fv, uniformMatrix, 3, 24),
	MM(uniformMatrix4x2fv, uniformMatrix, 3, 42),
	MM(uniformMatrix3x4fv, uniformMatrix, 3, 34),
	MM(uniformMatrix4x3fv, uniformMatrix, 3, 43),
	M(getUniform, 2),

	// Textures.
	M(createTexture, 0),
	MM(deleteTexture, deleteObject, 1, KIND_TEXTURE),
	MM(isTexture, isObject, 1, KIND_TEXTURE),
	M(activeTexture, 1),
	M(bindTexture, 2),
	M(generateMipmap, 1),
	M(texParameteri, 3),
	M(texParameterf, 3),
	M(getTexParameter, 2),
	M(pixelStorei, 2),
	M(texImage2D, 9),
	M(texSubImage2D, 9),
	M(texImage3D, 10),
	M(texSubImage3D, 11),
	M(compressedTexImage2D, 7),
	M(compressedTexSubImage2D, 8),
	M(compressedTexImage3D, 8),
	M(compressedTexSubImage3D, 10),
	M(copyTexImage2D, 8),
	M(copyTexSubImage2D, 8),
	M(copyTexSubImage3D, 9),
	M(texStorage2D, 5),
	M(texStorage3D, 6),

	// Framebuffers and renderbuffers.
	M(createFramebuffer, 0),
	MM(deleteFramebuffer, deleteObject, 1, KIND_FRAMEBUFFER),
	MM(isFramebuffer, isObject, 1, KIND_FRAMEBUFFER),
	M(createRenderbuffer, 0),
	MM(deleteRenderbuffer, deleteObject, 1, KIND_RENDERBUFFER),
	MM(isRenderbuffer, isObject, 1, KIND_RENDERBUFFER),
	M(bindFramebuffer, 2),
	M(bindRenderbuffer, 2),
	M(framebufferTexture2D, 5),
	M(framebufferTextureLayer, 5),
	M(framebufferRenderbuffer, 4),
	M(checkFramebufferStatus, 1),
	M(renderbufferStorage, 4),
	M(renderbufferStorageMultisample, 5),
	M(getRenderbufferParameter, 2),
	M(getFramebufferAttachmentParameter, 3),
	M(blitFramebuffer, 10),
	M(invalidateFramebuffer, 2),
	M(invalidateSubFramebuffer, 6),
	M(readBuffer, 1),
	M(drawBuffers, 1),
	M(readPixels, 7),
	MM(clearBufferfv, clearBufferv, 3, 0),
	MM(clearBufferiv, clearBufferv, 3, 1),
	MM(clearBufferuiv, clearBufferv, 3, 2),
	M(clearBufferfi, 4),

	// State.
	M(enable, 1),
	M(disable, 1),
	M(isEnabled, 1),
	M(viewport, 4),
	M(scissor, 4),
	M(clear, 1),
	M(clearColor, 4),
	M(clearDepth, 1),
	M(depthRange, 2),
	M(clearStencil, 1),
	M(colorMask, 4),
	M(depthMask, 1),
	M(depthFunc, 1),
	M(stencilFunc, 3),
	M(stencilFuncSeparate, 4),
	M(stencilMask, 1),
	M(stencilMaskSeparate, 2),
	M(stencilOp, 3),
	M(stencilOpSeparate, 4),
	M(blendColor, 4),
	M(blendEquation, 1),
	M(blendEquationSeparate, 2),
	M(blendFunc, 2),
	M(blendFuncSeparate, 4),
	M(cullFace, 1),
	M(frontFace, 1),
	M(lineWidth, 1),
	M(polygonOffset, 2),
	M(sampleCoverage, 2),
	M(hint, 2),
	M(flush, 0),
	M(finish, 0),
	M(getError, 0),

	// Drawing.
	M(drawArrays, 3),
	M(drawElements, 4),
	M(drawArraysInstanced, 4),
	M(drawElementsInstanced, 5),
	M(drawRangeElements, 6),

	// Queries and sync objects.
	M(createQuery, 0),
	MM(deleteQuery, deleteObject, 1, KIND_QUERY),
	MM(isQuery, isObject, 1, KIND_QUERY),
	M(beginQuery, 2),
	M(endQuery, 1),
	M(getQuery, 2),
	M(getQueryParameter, 2),
	M(fenceSync, 2),
	MM(deleteSync, deleteObject, 1, KIND_SYNC),
	MM(isSync, isObject, 1, KIND_SYNC),
	M(clientWaitSync, 3),
	M(waitSync, 3),
	M(getSyncParameter, 2),

	// Context.
	M(getParameter, 1),
	M(getContextAttributes, 0),
	M(isContextLost, 0),
	M(makeXRCompatible, 0),
	M(getSupportedExtensions, 0),
	M(getExtension, 1),
	M(getInternalformatParameter, 3),
};
// clang-format on

#define C(m_name) \
	{ #m_name, (uint32_t)GL_##m_name }

struct ConstantEntry {
	const char *name;
	uint32_t value;
};

// clang-format off
static const ConstantEntry constant_table[] = {
	// Clearing buffers.
	C(DEPTH_BUFFER_BIT), C(STENCIL_BUFFER_BIT), C(COLOR_BUFFER_BIT),
	// Primitives.
	C(POINTS), C(LINES), C(LINE_LOOP), C(LINE_STRIP), C(TRIANGLES), C(TRIANGLE_STRIP), C(TRIANGLE_FAN),
	// Blending.
	C(ZERO), C(ONE), C(SRC_COLOR), C(ONE_MINUS_SRC_COLOR), C(SRC_ALPHA), C(ONE_MINUS_SRC_ALPHA), C(DST_ALPHA), C(ONE_MINUS_DST_ALPHA),
	C(DST_COLOR), C(ONE_MINUS_DST_COLOR), C(SRC_ALPHA_SATURATE), C(FUNC_ADD), C(BLEND_EQUATION), C(BLEND_EQUATION_RGB), C(BLEND_EQUATION_ALPHA),
	C(FUNC_SUBTRACT), C(FUNC_REVERSE_SUBTRACT), C(BLEND_DST_RGB), C(BLEND_SRC_RGB), C(BLEND_DST_ALPHA), C(BLEND_SRC_ALPHA),
	C(CONSTANT_COLOR), C(ONE_MINUS_CONSTANT_COLOR), C(CONSTANT_ALPHA), C(ONE_MINUS_CONSTANT_ALPHA), C(BLEND_COLOR),
	// Buffers.
	C(ARRAY_BUFFER), C(ELEMENT_ARRAY_BUFFER), C(ARRAY_BUFFER_BINDING), C(ELEMENT_ARRAY_BUFFER_BINDING),
	C(STREAM_DRAW), C(STATIC_DRAW), C(DYNAMIC_DRAW), C(BUFFER_SIZE), C(BUFFER_USAGE), C(CURRENT_VERTEX_ATTRIB),
	// Culling and capabilities.
	C(FRONT), C(BACK), C(FRONT_AND_BACK), C(CULL_FACE), C(BLEND), C(DITHER), C(STENCIL_TEST), C(DEPTH_TEST), C(SCISSOR_TEST),
	C(POLYGON_OFFSET_FILL), C(SAMPLE_ALPHA_TO_COVERAGE), C(SAMPLE_COVERAGE),
	// Errors.
	C(NO_ERROR), C(INVALID_ENUM), C(INVALID_VALUE), C(INVALID_OPERATION), C(OUT_OF_MEMORY), C(INVALID_FRAMEBUFFER_OPERATION),
	C(CW), C(CCW),
	// Parameters.
	C(LINE_WIDTH), C(ALIASED_POINT_SIZE_RANGE), C(ALIASED_LINE_WIDTH_RANGE), C(CULL_FACE_MODE), C(FRONT_FACE), C(DEPTH_RANGE),
	C(DEPTH_WRITEMASK), C(DEPTH_CLEAR_VALUE), C(DEPTH_FUNC), C(STENCIL_CLEAR_VALUE), C(STENCIL_FUNC), C(STENCIL_FAIL),
	C(STENCIL_PASS_DEPTH_FAIL), C(STENCIL_PASS_DEPTH_PASS), C(STENCIL_REF), C(STENCIL_VALUE_MASK), C(STENCIL_WRITEMASK),
	C(STENCIL_BACK_FUNC), C(STENCIL_BACK_FAIL), C(STENCIL_BACK_PASS_DEPTH_FAIL), C(STENCIL_BACK_PASS_DEPTH_PASS), C(STENCIL_BACK_REF),
	C(STENCIL_BACK_VALUE_MASK), C(STENCIL_BACK_WRITEMASK), C(VIEWPORT), C(SCISSOR_BOX), C(COLOR_CLEAR_VALUE), C(COLOR_WRITEMASK),
	C(UNPACK_ALIGNMENT), C(PACK_ALIGNMENT), C(MAX_TEXTURE_SIZE), C(MAX_VIEWPORT_DIMS), C(SUBPIXEL_BITS), C(RED_BITS), C(GREEN_BITS),
	C(BLUE_BITS), C(ALPHA_BITS), C(DEPTH_BITS), C(STENCIL_BITS), C(POLYGON_OFFSET_UNITS), C(POLYGON_OFFSET_FACTOR),
	C(TEXTURE_BINDING_2D), C(SAMPLE_BUFFERS), C(SAMPLES), C(SAMPLE_COVERAGE_VALUE), C(SAMPLE_COVERAGE_INVERT),
	C(COMPRESSED_TEXTURE_FORMATS), C(DONT_CARE), C(FASTEST), C(NICEST), C(GENERATE_MIPMAP_HINT),
	// Data types.
	C(BYTE), C(UNSIGNED_BYTE), C(SHORT), C(UNSIGNED_SHORT), C(INT), C(UNSIGNED_INT), C(FLOAT),
	// Pixel formats.
	C(DEPTH_COMPONENT), C(ALPHA), C(RGB), C(RGBA), C(LUMINANCE), C(LUMINANCE_ALPHA),
	// Shaders.
	C(FRAGMENT_SHADER), C(VERTEX_SHADER), C(MAX_VERTEX_ATTRIBS), C(MAX_VERTEX_UNIFORM_VECTORS), C(MAX_VARYING_VECTORS),
	C(MAX_COMBINED_TEXTURE_IMAGE_UNITS), C(MAX_VERTEX_TEXTURE_IMAGE_UNITS), C(MAX_TEXTURE_IMAGE_UNITS), C(MAX_FRAGMENT_UNIFORM_VECTORS),
	C(SHADER_TYPE), C(DELETE_STATUS), C(LINK_STATUS), C(VALIDATE_STATUS), C(ATTACHED_SHADERS), C(ACTIVE_UNIFORMS), C(ACTIVE_ATTRIBUTES),
	C(SHADING_LANGUAGE_VERSION), C(CURRENT_PROGRAM),
	// Depth and stencil functions.
	C(NEVER), C(LESS), C(EQUAL), C(LEQUAL), C(GREATER), C(NOTEQUAL), C(GEQUAL), C(ALWAYS),
	C(KEEP), C(REPLACE), C(INCR), C(DECR), C(INVERT), C(INCR_WRAP), C(DECR_WRAP),
	// Strings.
	C(VENDOR), C(RENDERER), C(VERSION),
	// Textures.
	C(NEAREST), C(LINEAR), C(NEAREST_MIPMAP_NEAREST), C(LINEAR_MIPMAP_NEAREST), C(NEAREST_MIPMAP_LINEAR), C(LINEAR_MIPMAP_LINEAR),
	C(TEXTURE_MAG_FILTER), C(TEXTURE_MIN_FILTER), C(TEXTURE_WRAP_S), C(TEXTURE_WRAP_T), C(TEXTURE_2D), C(TEXTURE), C(TEXTURE_CUBE_MAP),
	C(TEXTURE_BINDING_CUBE_MAP), C(TEXTURE_CUBE_MAP_POSITIVE_X), C(TEXTURE_CUBE_MAP_NEGATIVE_X), C(TEXTURE_CUBE_MAP_POSITIVE_Y),
	C(TEXTURE_CUBE_MAP_NEGATIVE_Y), C(TEXTURE_CUBE_MAP_POSITIVE_Z), C(TEXTURE_CUBE_MAP_NEGATIVE_Z), C(MAX_CUBE_MAP_TEXTURE_SIZE),
	C(ACTIVE_TEXTURE), C(REPEAT), C(CLAMP_TO_EDGE), C(MIRRORED_REPEAT),
	// Uniform types.
	C(FLOAT_VEC2), C(FLOAT_VEC3), C(FLOAT_VEC4), C(INT_VEC2), C(INT_VEC3), C(INT_VEC4), C(BOOL), C(BOOL_VEC2), C(BOOL_VEC3), C(BOOL_VEC4),
	C(FLOAT_MAT2), C(FLOAT_MAT3), C(FLOAT_MAT4), C(SAMPLER_2D), C(SAMPLER_CUBE),
	// Vertex attributes.
	C(VERTEX_ATTRIB_ARRAY_ENABLED), C(VERTEX_ATTRIB_ARRAY_SIZE), C(VERTEX_ATTRIB_ARRAY_STRIDE), C(VERTEX_ATTRIB_ARRAY_TYPE),
	C(VERTEX_ATTRIB_ARRAY_NORMALIZED), C(VERTEX_ATTRIB_ARRAY_POINTER), C(VERTEX_ATTRIB_ARRAY_BUFFER_BINDING),
	C(IMPLEMENTATION_COLOR_READ_TYPE), C(IMPLEMENTATION_COLOR_READ_FORMAT), C(COMPILE_STATUS),
	C(LOW_FLOAT), C(MEDIUM_FLOAT), C(HIGH_FLOAT), C(LOW_INT), C(MEDIUM_INT), C(HIGH_INT),
	// Framebuffers and renderbuffers.
	C(FRAMEBUFFER), C(RENDERBUFFER), C(RGBA4), C(RGB5_A1), C(RGB565), C(DEPTH_COMPONENT16), C(STENCIL_INDEX8), C(DEPTH_STENCIL),
	C(RENDERBUFFER_WIDTH), C(RENDERBUFFER_HEIGHT), C(RENDERBUFFER_INTERNAL_FORMAT), C(RENDERBUFFER_RED_SIZE), C(RENDERBUFFER_GREEN_SIZE),
	C(RENDERBUFFER_BLUE_SIZE), C(RENDERBUFFER_ALPHA_SIZE), C(RENDERBUFFER_DEPTH_SIZE), C(RENDERBUFFER_STENCIL_SIZE),
	C(FRAMEBUFFER_ATTACHMENT_OBJECT_TYPE), C(FRAMEBUFFER_ATTACHMENT_OBJECT_NAME), C(FRAMEBUFFER_ATTACHMENT_TEXTURE_LEVEL),
	C(FRAMEBUFFER_ATTACHMENT_TEXTURE_CUBE_MAP_FACE), C(COLOR_ATTACHMENT0), C(DEPTH_ATTACHMENT), C(STENCIL_ATTACHMENT),
	C(DEPTH_STENCIL_ATTACHMENT), C(NONE), C(FRAMEBUFFER_COMPLETE), C(FRAMEBUFFER_INCOMPLETE_ATTACHMENT),
	C(FRAMEBUFFER_INCOMPLETE_MISSING_ATTACHMENT), C(FRAMEBUFFER_UNSUPPORTED), C(FRAMEBUFFER_BINDING), C(RENDERBUFFER_BINDING),
	C(MAX_RENDERBUFFER_SIZE),
	// WebGL2 state.
	C(READ_BUFFER), C(UNPACK_ROW_LENGTH), C(UNPACK_SKIP_ROWS), C(UNPACK_SKIP_PIXELS), C(PACK_ROW_LENGTH), C(PACK_SKIP_ROWS),
	C(PACK_SKIP_PIXELS), C(COLOR), C(DEPTH), C(STENCIL), C(RED), C(RGB8), C(RGBA8), C(RGB10_A2), C(TEXTURE_BINDING_3D),
	C(UNPACK_SKIP_IMAGES), C(UNPACK_IMAGE_HEIGHT), C(TEXTURE_3D), C(TEXTURE_WRAP_R), C(MAX_3D_TEXTURE_SIZE),
	C(UNSIGNED_INT_2_10_10_10_REV), C(MAX_ELEMENTS_VERTICES), C(MAX_ELEMENTS_INDICES), C(TEXTURE_MIN_LOD), C(TEXTURE_MAX_LOD),
	C(TEXTURE_BASE_LEVEL), C(TEXTURE_MAX_LEVEL), C(MIN), C(MAX), C(DEPTH_COMPONENT24), C(MAX_TEXTURE_LOD_BIAS),
	C(TEXTURE_COMPARE_MODE), C(TEXTURE_COMPARE_FUNC), C(CURRENT_QUERY), C(QUERY_RESULT), C(QUERY_RESULT_AVAILABLE),
	C(STREAM_READ), C(STREAM_COPY), C(STATIC_READ), C(STATIC_COPY), C(DYNAMIC_READ), C(DYNAMIC_COPY), C(MAX_DRAW_BUFFERS),
	C(MAX_FRAGMENT_UNIFORM_COMPONENTS), C(MAX_VERTEX_UNIFORM_COMPONENTS), C(SAMPLER_3D), C(SAMPLER_2D_SHADOW),
	C(FRAGMENT_SHADER_DERIVATIVE_HINT), C(PIXEL_PACK_BUFFER), C(PIXEL_UNPACK_BUFFER), C(PIXEL_PACK_BUFFER_BINDING),
	C(PIXEL_UNPACK_BUFFER_BINDING), C(FLOAT_MAT2x3), C(FLOAT_MAT2x4), C(FLOAT_MAT3x2), C(FLOAT_MAT3x4), C(FLOAT_MAT4x2), C(FLOAT_MAT4x3),
	C(SRGB), C(SRGB8), C(SRGB8_ALPHA8), C(COMPARE_REF_TO_TEXTURE), C(RGBA32F), C(RGB32F), C(RGBA16F), C(RGB16F),
	C(VERTEX_ATTRIB_ARRAY_INTEGER), C(MAX_ARRAY_TEXTURE_LAYERS), C(MIN_PROGRAM_TEXEL_OFFSET), C(MAX_PROGRAM_TEXEL_OFFSET),
	C(MAX_VARYING_COMPONENTS), C(TEXTURE_2D_ARRAY), C(TEXTURE_BINDING_2D_ARRAY), C(R11F_G11F_B10F), C(UNSIGNED_INT_10F_11F_11F_REV),
	C(RGB9_E5), C(UNSIGNED_INT_5_9_9_9_REV), C(TRANSFORM_FEEDBACK_BUFFER_MODE), C(MAX_TRANSFORM_FEEDBACK_SEPARATE_COMPONENTS),
	C(TRANSFORM_FEEDBACK_VARYINGS), C(TRANSFORM_FEEDBACK_BUFFER_START), C(TRANSFORM_FEEDBACK_BUFFER_SIZE),
	C(TRANSFORM_FEEDBACK_PRIMITIVES_WRITTEN), C(RASTERIZER_DISCARD), C(MAX_TRANSFORM_FEEDBACK_INTERLEAVED_COMPONENTS),
	C(MAX_TRANSFORM_FEEDBACK_SEPARATE_ATTRIBS), C(INTERLEAVED_ATTRIBS), C(SEPARATE_ATTRIBS), C(TRANSFORM_FEEDBACK_BUFFER),
	C(TRANSFORM_FEEDBACK_BUFFER_BINDING), C(RGBA32UI), C(RGB32UI), C(RGBA16UI), C(RGB16UI), C(RGBA8UI), C(RGB8UI), C(RGBA32I),
	C(RGB32I), C(RGBA16I), C(RGB16I), C(RGBA8I), C(RGB8I), C(RED_INTEGER), C(RGB_INTEGER), C(RGBA_INTEGER), C(SAMPLER_2D_ARRAY),
	C(SAMPLER_2D_ARRAY_SHADOW), C(SAMPLER_CUBE_SHADOW), C(UNSIGNED_INT_VEC2), C(UNSIGNED_INT_VEC3), C(UNSIGNED_INT_VEC4),
	C(INT_SAMPLER_2D), C(INT_SAMPLER_3D), C(INT_SAMPLER_CUBE), C(INT_SAMPLER_2D_ARRAY), C(UNSIGNED_INT_SAMPLER_2D),
	C(UNSIGNED_INT_SAMPLER_3D), C(UNSIGNED_INT_SAMPLER_CUBE), C(UNSIGNED_INT_SAMPLER_2D_ARRAY), C(DEPTH_COMPONENT32F),
	C(DEPTH32F_STENCIL8), C(FLOAT_32_UNSIGNED_INT_24_8_REV), C(FRAMEBUFFER_ATTACHMENT_COLOR_ENCODING),
	C(FRAMEBUFFER_ATTACHMENT_COMPONENT_TYPE), C(FRAMEBUFFER_ATTACHMENT_RED_SIZE), C(FRAMEBUFFER_ATTACHMENT_GREEN_SIZE),
	C(FRAMEBUFFER_ATTACHMENT_BLUE_SIZE), C(FRAMEBUFFER_ATTACHMENT_ALPHA_SIZE), C(FRAMEBUFFER_ATTACHMENT_DEPTH_SIZE),
	C(FRAMEBUFFER_ATTACHMENT_STENCIL_SIZE), C(FRAMEBUFFER_DEFAULT), C(UNSIGNED_INT_24_8), C(DEPTH24_STENCIL8), C(UNSIGNED_NORMALIZED),
	C(DRAW_FRAMEBUFFER_BINDING), C(READ_FRAMEBUFFER), C(DRAW_FRAMEBUFFER), C(READ_FRAMEBUFFER_BINDING), C(RENDERBUFFER_SAMPLES),
	C(FRAMEBUFFER_ATTACHMENT_TEXTURE_LAYER), C(MAX_COLOR_ATTACHMENTS), C(FRAMEBUFFER_INCOMPLETE_MULTISAMPLE), C(MAX_SAMPLES),
	C(HALF_FLOAT), C(RG), C(RG_INTEGER), C(R8), C(RG8), C(R16F), C(R32F), C(RG16F), C(RG32F), C(R8I), C(R8UI), C(R16I), C(R16UI),
	C(R32I), C(R32UI), C(RG8I), C(RG8UI), C(RG16I), C(RG16UI), C(RG32I), C(RG32UI), C(VERTEX_ARRAY_BINDING), C(R8_SNORM),
	C(RG8_SNORM), C(RGB8_SNORM), C(RGBA8_SNORM), C(SIGNED_NORMALIZED), C(COPY_READ_BUFFER), C(COPY_WRITE_BUFFER),
	C(COPY_READ_BUFFER_BINDING), C(COPY_WRITE_BUFFER_BINDING), C(UNIFORM_BUFFER), C(UNIFORM_BUFFER_BINDING), C(UNIFORM_BUFFER_START),
	C(UNIFORM_BUFFER_SIZE), C(MAX_VERTEX_UNIFORM_BLOCKS), C(MAX_FRAGMENT_UNIFORM_BLOCKS), C(MAX_COMBINED_UNIFORM_BLOCKS),
	C(MAX_UNIFORM_BUFFER_BINDINGS), C(MAX_UNIFORM_BLOCK_SIZE), C(MAX_COMBINED_VERTEX_UNIFORM_COMPONENTS),
	C(MAX_COMBINED_FRAGMENT_UNIFORM_COMPONENTS), C(UNIFORM_BUFFER_OFFSET_ALIGNMENT), C(ACTIVE_UNIFORM_BLOCKS), C(UNIFORM_TYPE),
	C(UNIFORM_SIZE), C(UNIFORM_BLOCK_INDEX), C(UNIFORM_OFFSET), C(UNIFORM_ARRAY_STRIDE), C(UNIFORM_MATRIX_STRIDE),
	C(UNIFORM_IS_ROW_MAJOR), C(UNIFORM_BLOCK_BINDING), C(UNIFORM_BLOCK_DATA_SIZE), C(UNIFORM_BLOCK_ACTIVE_UNIFORMS),
	C(UNIFORM_BLOCK_ACTIVE_UNIFORM_INDICES), C(UNIFORM_BLOCK_REFERENCED_BY_VERTEX_SHADER),
	C(UNIFORM_BLOCK_REFERENCED_BY_FRAGMENT_SHADER), C(INVALID_INDEX), C(MAX_VERTEX_OUTPUT_COMPONENTS),
	C(MAX_FRAGMENT_INPUT_COMPONENTS), C(MAX_SERVER_WAIT_TIMEOUT), C(OBJECT_TYPE), C(SYNC_CONDITION), C(SYNC_STATUS), C(SYNC_FLAGS),
	C(SYNC_FENCE), C(SYNC_GPU_COMMANDS_COMPLETE), C(UNSIGNALED), C(SIGNALED), C(ALREADY_SIGNALED), C(TIMEOUT_EXPIRED),
	C(CONDITION_SATISFIED), C(WAIT_FAILED), C(SYNC_FLUSH_COMMANDS_BIT), C(VERTEX_ATTRIB_ARRAY_DIVISOR), C(ANY_SAMPLES_PASSED),
	C(ANY_SAMPLES_PASSED_CONSERVATIVE), C(SAMPLER_BINDING), C(RGB10_A2UI), C(INT_2_10_10_10_REV), C(TRANSFORM_FEEDBACK),
	C(TRANSFORM_FEEDBACK_PAUSED), C(TRANSFORM_FEEDBACK_ACTIVE), C(TRANSFORM_FEEDBACK_BINDING),

	// WebGL specific constants.
	{ "UNPACK_FLIP_Y_WEBGL", 0x9240 },
	{ "UNPACK_PREMULTIPLY_ALPHA_WEBGL", 0x9241 },
	{ "CONTEXT_LOST_WEBGL", 0x9242 },
	{ "UNPACK_COLORSPACE_CONVERSION_WEBGL", 0x9243 },
	{ "BROWSER_DEFAULT_WEBGL", 0x9244 },
	{ "MAX_CLIENT_WAIT_TIMEOUT_WEBGL", 0x9247 },
	// KHR_parallel_shader_compile (never exposed as an extension, but harmless).
	{ "COMPLETION_STATUS_KHR", 0x91B1 },
};
// clang-format on

// ---------------------------------------------------------------------------------------------------------------------
// Context setup.
// ---------------------------------------------------------------------------------------------------------------------

static void register_classes(JSRuntime *rt) {
	for (int i = 0; i < KIND_COUNT; i++) {
		JS_NewClassID(rt, &class_ids[i]);
		if (!JS_IsRegisteredClass(rt, class_ids[i])) {
			JSClassDef def = {};
			def.class_name = kind_names[i];
			def.finalizer = obj_finalizer;
			JS_NewClass(rt, class_ids[i], &def);
		}
	}
	JS_NewClassID(rt, &context_class_id);
	if (!JS_IsRegisteredClass(rt, context_class_id)) {
		JSClassDef def = {};
		def.class_name = "WebGL2RenderingContext";
		def.finalizer = context_finalizer;
		JS_NewClass(rt, context_class_id, &def);
	}
}

static void define_global_class(JSContext *ctx, const char *p_name, JSClassID p_class_id, JSValue p_proto) {
	JSValue ctor = JS_NewCFunction2(ctx, throw_illegal_constructor, p_name, 0, JS_CFUNC_constructor, 0);
	JS_SetConstructor(ctx, ctor, p_proto);
	JSValue global = JS_GetGlobalObject(ctx);
	JS_SetPropertyStr(ctx, global, p_name, ctor);
	JS_FreeValue(ctx, global);
	JS_SetClassProto(ctx, p_class_id, p_proto);
}

ThreeWebGL2Binding::ThreeWebGL2Binding(JSContext *p_ctx) {
	state = new ThreeWebGL2State();
	state->js = p_ctx;
	register_classes(JS_GetRuntime(p_ctx));

	state->version_string = gl_string(GL_VERSION);
	state->vendor_string = gl_string(GL_VENDOR);
	state->renderer_string = gl_string(GL_RENDERER);
	state->gles = state->version_string.compare(0, 9, "OpenGL ES") == 0;
	{
		const char *v = state->version_string.c_str();
		while (*v && (*v < '0' || *v > '9')) {
			v++;
		}
		state->gl_major = atoi(v);
		while (*v && *v != '.') {
			v++;
		}
		state->gl_minor = *v == '.' ? atoi(v + 1) : 0;
	}

	GLint ext_count = 0;
	glGetIntegerv(GL_NUM_EXTENSIONS, &ext_count);
	for (GLint i = 0; i < ext_count; i++) {
		const GLubyte *e = glGetStringi(GL_EXTENSIONS, i);
		if (e) {
			state->gl_extensions.insert(reinterpret_cast<const char *>(e));
		}
	}
	clear_gl_errors();

	// Classes of the wrapped objects.
	for (int i = 0; i < KIND_COUNT; i++) {
		define_global_class(p_ctx, kind_names[i], class_ids[i], JS_NewObject(p_ctx));
	}

	// The context class: methods and constants live on the prototype like in browsers.
	JSValue proto = JS_NewObject(p_ctx);
	for (const MethodEntry &m : method_table) {
		JS_SetPropertyStr(p_ctx, proto, m.name, JS_NewCFunctionMagic(p_ctx, m.func, m.name, m.nargs, JS_CFUNC_generic_magic, m.magic));
	}
	for (const ConstantEntry &c : constant_table) {
		set_const(p_ctx, proto, c.name, c.value);
	}
	for (int i = 0; i < 32; i++) {
		set_const(p_ctx, proto, ("TEXTURE" + std::to_string(i)).c_str(), GL_TEXTURE0 + i);
	}
	for (int i = 0; i < 16; i++) {
		set_const(p_ctx, proto, ("COLOR_ATTACHMENT" + std::to_string(i)).c_str(), GL_COLOR_ATTACHMENT0 + i);
		set_const(p_ctx, proto, ("DRAW_BUFFER" + std::to_string(i)).c_str(), GL_DRAW_BUFFER0 + i);
	}
	JS_DefinePropertyValueStr(p_ctx, proto, "TIMEOUT_IGNORED", JS_NewInt32(p_ctx, -1), JS_PROP_ENUMERABLE);
	{
		JSAtom atom = JS_NewAtom(p_ctx, "drawingBufferWidth");
		JS_DefinePropertyGetSet(p_ctx, proto, atom, JS_NewCFunctionMagic(p_ctx, gl_get_drawingBufferWidth, "drawingBufferWidth", 0, JS_CFUNC_generic_magic, 0), JS_UNDEFINED, JS_PROP_ENUMERABLE | JS_PROP_CONFIGURABLE);
		JS_FreeAtom(p_ctx, atom);
		atom = JS_NewAtom(p_ctx, "drawingBufferHeight");
		JS_DefinePropertyGetSet(p_ctx, proto, atom, JS_NewCFunctionMagic(p_ctx, gl_get_drawingBufferHeight, "drawingBufferHeight", 0, JS_CFUNC_generic_magic, 0), JS_UNDEFINED, JS_PROP_ENUMERABLE | JS_PROP_CONFIGURABLE);
		JS_FreeAtom(p_ctx, atom);
	}
	JS_SetPropertyStr(p_ctx, proto, "drawingBufferColorSpace", JS_NewString(p_ctx, "srgb"));
	JS_SetPropertyStr(p_ctx, proto, "unpackColorSpace", JS_NewString(p_ctx, "srgb"));
	define_global_class(p_ctx, "WebGL2RenderingContext", context_class_id, proto);

	// Desktop core profile needs a bound VAO for every vertex array call, and behaves differently from WebGL in a few
	// defaults that three.js relies on.
	if (!state->gles) {
		glGenVertexArrays(1, &state->default_vao);
		glBindVertexArray(state->default_vao);
	}
	reset_gl_state();
}

ThreeWebGL2Binding::~ThreeWebGL2Binding() {
	JSContext *ctx = state->js;
	for (GLObj *o : state->live) {
		if (!o->deleted && !o->external) {
			delete_gl_object(o->kind, o->name, o->sync);
			o->deleted = true;
			o->name = 0;
			o->sync = nullptr;
		}
	}
	state->live.clear();
	for (const PendingDelete &p : state->pending) {
		delete_gl_object(p.kind, p.name, p.sync);
	}
	state->pending.clear();
	if (state->default_vao) {
		glDeleteVertexArrays(1, &state->default_vao);
		state->default_vao = 0;
	}
	state->alive = false;
	for (JSValue v : state->external_textures) {
		JS_FreeValue(ctx, v);
	}
	state->external_textures.clear();
	for (auto &e : state->extension_objects) {
		JS_FreeValue(ctx, e.second);
	}
	state->extension_objects.clear();
	JS_FreeValue(ctx, state->context_obj);
	state->context_obj = JS_UNDEFINED;
	state_release(state);
	state = nullptr;
}

JSValue ThreeWebGL2Binding::create_context(JSValueConst p_canvas) {
	JSContext *ctx = state->js;
	if (JS_IsUndefined(state->context_obj)) {
		JSValue obj = JS_NewObjectClass(ctx, context_class_id);
		if (JS_IsException(obj)) {
			return obj;
		}
		state->refs++;
		JS_SetOpaque(obj, state);
		state->context_obj = obj;
	}
	JS_SetPropertyStr(ctx, state->context_obj, "canvas", JS_DupValue(ctx, p_canvas));
	return JS_DupValue(ctx, state->context_obj);
}

void ThreeWebGL2Binding::set_default_framebuffer(uint32_t p_fbo) {
	if (state->default_fbo == p_fbo) {
		return;
	}
	// three.js caches "null" as the bound framebuffer: if the old default is what is bound now, move the binding
	// along so that the cache stays valid.
	GLint bound = 0;
	glGetIntegerv(GL_FRAMEBUFFER_BINDING, &bound);
	if ((uint32_t)bound == state->default_fbo) {
		glBindFramebuffer(GL_FRAMEBUFFER, p_fbo);
	}
	state->default_fbo = p_fbo;
}

uint32_t ThreeWebGL2Binding::get_default_framebuffer() const {
	return state->default_fbo;
}

void ThreeWebGL2Binding::set_canvas_size(int p_width, int p_height) {
	state->width = p_width;
	state->height = p_height;
}

int ThreeWebGL2Binding::get_canvas_width() const {
	return state->width;
}

int ThreeWebGL2Binding::get_canvas_height() const {
	return state->height;
}

int64_t ThreeWebGL2Binding::wrap_external_texture(uint32_t p_gl_texture) {
	JSValue obj = new_object(state->js, state, KIND_TEXTURE, p_gl_texture, true);
	if (JS_IsException(obj)) {
		JS_FreeValue(state->js, JS_GetException(state->js));
		return 0;
	}
	for (size_t i = 0; i < state->external_textures.size(); i++) {
		if (JS_IsUndefined(state->external_textures[i])) {
			state->external_textures[i] = obj;
			return (int64_t)i + 1;
		}
	}
	state->external_textures.push_back(obj);
	return (int64_t)state->external_textures.size();
}

JSValue ThreeWebGL2Binding::get_external_texture(int64_t p_handle) const {
	if (p_handle < 1 || p_handle > (int64_t)state->external_textures.size()) {
		return JS_UNDEFINED;
	}
	return JS_DupValue(state->js, state->external_textures[p_handle - 1]);
}

void ThreeWebGL2Binding::release_external_texture(int64_t p_handle) {
	if (p_handle < 1 || p_handle > (int64_t)state->external_textures.size()) {
		return;
	}
	JS_FreeValue(state->js, state->external_textures[p_handle - 1]);
	state->external_textures[p_handle - 1] = JS_UNDEFINED;
}

void ThreeWebGL2Binding::collect_garbage_objects() {
	for (const PendingDelete &p : state->pending) {
		delete_gl_object(p.kind, p.name, p.sync);
	}
	state->pending.clear();
}

void ThreeWebGL2Binding::reset_gl_state() {
	ThreeWebGL2State *s = state;
	clear_gl_errors();
	glBindBuffer(GL_ARRAY_BUFFER, 0);
	glBindBuffer(GL_PIXEL_PACK_BUFFER, 0);
	glBindBuffer(GL_PIXEL_UNPACK_BUFFER, 0);
	glBindVertexArray(s->default_vao);
	glBindBuffer(GL_ELEMENT_ARRAY_BUFFER, 0);
	glBindFramebuffer(GL_FRAMEBUFFER, s->default_fbo);
	glBindRenderbuffer(GL_RENDERBUFFER, 0);
	glUseProgram(0);
	glActiveTexture(GL_TEXTURE0);
	glDisable(GL_BLEND);
	glDisable(GL_CULL_FACE);
	glDisable(GL_DEPTH_TEST);
	glDisable(GL_STENCIL_TEST);
	glDisable(GL_SCISSOR_TEST);
	glDisable(GL_POLYGON_OFFSET_FILL);
	glDisable(GL_SAMPLE_ALPHA_TO_COVERAGE);
	glDisable(GL_SAMPLE_COVERAGE);
	glDisable(GL_RASTERIZER_DISCARD);
	glEnable(GL_DITHER);
	glColorMask(GL_TRUE, GL_TRUE, GL_TRUE, GL_TRUE);
	glDepthMask(GL_TRUE);
	glStencilMask(0xFFFFFFFF);
	glDepthFunc(GL_LESS);
	glStencilFunc(GL_ALWAYS, 0, 0xFFFFFFFF);
	glStencilOp(GL_KEEP, GL_KEEP, GL_KEEP);
	glBlendFunc(GL_ONE, GL_ZERO);
	glBlendEquation(GL_FUNC_ADD);
	glBlendColor(0, 0, 0, 0);
	glCullFace(GL_BACK);
	glFrontFace(GL_CCW);
	glClearColor(0, 0, 0, 0);
	glClearStencil(0);
	glLineWidth(1);
	glPolygonOffset(0, 0);
	glPixelStorei(GL_UNPACK_ALIGNMENT, 4);
	glPixelStorei(GL_UNPACK_ROW_LENGTH, 0);
	glPixelStorei(GL_UNPACK_SKIP_PIXELS, 0);
	glPixelStorei(GL_UNPACK_SKIP_ROWS, 0);
	glPixelStorei(GL_UNPACK_SKIP_IMAGES, 0);
	glPixelStorei(GL_UNPACK_IMAGE_HEIGHT, 0);
	glPixelStorei(GL_PACK_ALIGNMENT, 4);
	glPixelStorei(GL_PACK_ROW_LENGTH, 0);
	glPixelStorei(GL_PACK_SKIP_PIXELS, 0);
	glPixelStorei(GL_PACK_SKIP_ROWS, 0);
	s->pixel_store = PixelStore();
	s->unpack_flip_y = false;
	s->unpack_premultiply = false;
	if (s->gles) {
		glClearDepthf(1.0f);
	} else {
#ifdef GL_API_ENABLED
		glClearDepth(1.0);
		// WebGL always honors gl_PointSize, filters cube maps seamlessly and does not convert to sRGB on write.
		glEnable(GL_PROGRAM_POINT_SIZE);
		glEnable(GL_TEXTURE_CUBE_MAP_SEAMLESS);
		glDisable(GL_FRAMEBUFFER_SRGB);
#endif
	}
	clear_gl_errors();
}

bool ThreeWebGL2Binding::is_gles() const {
	return state->gles;
}

const char *ThreeWebGL2Binding::get_gl_version_string() const {
	return state->version_string.c_str();
}
