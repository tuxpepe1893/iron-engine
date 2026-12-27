/**************************************************************************/
/*  panorama_script.cpp                                                   */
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

// Panorama UI: QuickJS-ng runtime and the Panorama JavaScript API ($, Panel objects, GameEvents, Iron bridge).
#include "panorama_script.h"

#include "panorama_panel.h"
#include "panorama_view.h"
#include "quickjs.h"

#include "core/config/engine.h"
#include "core/config/project_settings.h"
#include "core/object/class_db.h"
#include "core/object/object.h"
#include "core/object/ref_counted.h"
#include "core/os/os.h"
#include "core/os/time.h"
#include "core/string/print_string.h"
#include "core/string/translation_server.h"
#include "core/templates/hash_map.h"
#include "core/templates/local_vector.h"
#include "core/templates/pair.h"
#include "core/variant/callable.h"
#include "core/variant/variant.h"
#include "scene/main/node.h"

static JSClassID panel_class_id = 0;
static const uint64_t PANORAMA_SCRIPT_TIMEOUT_USEC = 5000000;

struct PanoramaPanelRef {
	uint64_t uid = 0;
};

struct PanoramaScriptContext {
	JSContext *ctx = nullptr;
	uint64_t context_panel = 0;
	String file;
	HashMap<uint64_t, JSValue> wrappers;
	JSValue game_dispatch = JS_UNDEFINED;
	JSValue iron_wrap = JS_UNDEFINED;
	JSValue panel_proto = JS_UNDEFINED;
	// Engine objects this context was given, by opaque key. Scripts can only name objects through these
	// keys (never raw ObjectIDs). RefCounted objects are kept alive while a JS wrapper for them exists.
	struct IronRef {
		ObjectID id;
		Variant ref;
		int count = 0;
	};
	HashMap<uint64_t, IronRef> iron_refs;
	HashMap<ObjectID, uint64_t> iron_keys;
	uint64_t next_iron_key = 1;
	struct Connection {
		ObjectID object;
		StringName signal;
		Callable callable;
	};
	Vector<Connection> connections;
	bool dead = false;
};

struct PanoramaFnRef {
	JSValue fn = JS_UNDEFINED;
	PanoramaScriptContext *ctx = nullptr;
};

struct PanoramaScriptHostData {
	JSRuntime *rt = nullptr;
	LocalVector<PanoramaScriptContext *> contexts;
	struct Scheduled {
		int handle = 0;
		double time = 0.0;
		JSValue fn = JS_UNDEFINED;
		PanoramaScriptContext *ctx = nullptr;
	};
	LocalVector<Scheduled> scheduled;
	struct Registered {
		int handle = 0;
		String event;
		uint64_t panel = 0;
		JSValue fn = JS_UNDEFINED;
		PanoramaScriptContext *ctx = nullptr;
	};
	LocalVector<Registered> registered;
	LocalVector<Registered> unhandled;
	HashMap<uint64_t, HashMap<String, PanoramaFnRef>> panel_fns;
	int next_handle = 1;
	int call_depth = 0;
	// Host entry points in progress (see PanoramaScriptHostScope). Dead contexts are destroyed only
	// once no script and no entry point is running, so callers never see a context freed under them.
	int scope_depth = 0;
	uint64_t deadline = 0;
	double now = 0.0;
	PanoramaView *view = nullptr;
	LocalVector<Pair<double, uint64_t>> pending_deletes;

	PanoramaView *get_view() const { return view; }
	void _ensure_runtime();
	void _begin_call();
	void _end_call();
	void _report_exception(PanoramaScriptContext *p_context, const String &p_default_file, const String &p_what);
	Variant _eval(PanoramaScriptContext *c, const String &p_source, const String &p_file, int p_first_line, bool *r_ok);
	void _run_jobs();
	void _destroy_context(PanoramaScriptContext *c);
	void _collect_dead_contexts();
	PanoramaScriptContext *create_context(PanoramaPanelData *p_context_panel, const String &p_file);
	PanoramaScriptContext *get_default_context();
	bool run_source(PanoramaScriptContext *p_context, const String &p_source, const String &p_file, int p_first_line);
	Variant eval(PanoramaScriptContext *p_context, const String &p_source, const String &p_file, bool *r_ok);
	Variant call_function(PanoramaScriptContext *c, JSValue p_fn, const Array &p_args, const String &p_what);
	void set_panel_function(uint64_t p_uid, const String &p_event, JSContext *p_ctx, JSValueConst p_fn);
	int schedule(PanoramaScriptContext *c, double p_seconds, JSValueConst p_fn);
	void cancel_scheduled(int p_handle);
	void schedule_delete(uint64_t p_uid, double p_delay);
	int register_handler(PanoramaScriptContext *c, const String &p_event, uint64_t p_panel, JSValueConst p_fn, bool p_unhandled);
	void unregister_unhandled(const String &p_event, int p_handle);
	bool has_panel_event(const PanoramaPanelData *p_panel, const String &p_event) const;
	bool run_panel_event(PanoramaPanelData *p_panel, const String &p_event, const Array &p_args);
	bool has_registered_handler(const String &p_event, const PanoramaPanelData *p_panel) const;
	bool dispatch_registered(const String &p_event, PanoramaPanelData *p_panel, const Array &p_args, bool *r_stopped = nullptr);
	bool has_registered_event(const String &p_event) const;
	bool dispatch_unhandled(const String &p_event, const Array &p_args);
	static bool _has_handle(const LocalVector<Registered> &p_list, int p_handle);
	void deliver_game_event(const String &p_name, const Variant &p_data);
	void process(double p_time);
	void panel_deleted(uint64_t p_uid);
	bool owns_context(const PanoramaScriptContext *p_context, uint64_t p_uid) const;
	void release_panel_context(uint64_t p_uid);
	void clear(bool p_force = false);
};

// Keeps dead contexts alive until the outermost host entry point returns.
struct PanoramaScriptHostScope {
	PanoramaScriptHostData *host = nullptr;
	explicit PanoramaScriptHostScope(PanoramaScriptHostData *p_host) :
			host(p_host) {
		host->scope_depth++;
	}
	~PanoramaScriptHostScope() {
		if (--host->scope_depth == 0) {
			host->_collect_dead_contexts();
		}
	}
};

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

static PanoramaScriptHostData *_host(JSContext *ctx) {
	return (PanoramaScriptHostData *)JS_GetRuntimeOpaque(JS_GetRuntime(ctx));
}

static PanoramaScriptContext *_ctx(JSContext *ctx) {
	return (PanoramaScriptContext *)JS_GetContextOpaque(ctx);
}

static String _js_string(JSContext *ctx, JSValueConst v) {
	size_t len = 0;
	const char *s = JS_ToCStringLen(ctx, &len, v);
	if (!s) {
		JS_FreeValue(ctx, JS_GetException(ctx));
		return String();
	}
	String r = String::utf8(s, (int)len);
	JS_FreeCString(ctx, s);
	return r;
}

static JSValue _js_new_string(JSContext *ctx, const String &p_string) {
	CharString utf8 = p_string.utf8();
	return JS_NewStringLen(ctx, utf8.get_data(), utf8.length());
}

static uint64_t _parse_handle(const String &p_handle) {
	uint64_t v = 0;
	for (int i = 0; i < p_handle.length(); i++) {
		char32_t c = p_handle[i];
		if (c < '0' || c > '9') {
			return 0;
		}
		v = v * 10 + uint64_t(c - '0');
	}
	return v;
}

// Resolves a key handed out by _wrap_object in this context. Unknown keys (forged or released) give null.
static Object *_iron_object(PanoramaScriptContext *c, const String &p_key) {
	if (!c) {
		return nullptr;
	}
	const PanoramaScriptContext::IronRef *r = c->iron_refs.getptr(_parse_handle(p_key));
	return r ? ObjectDB::get_instance(r->id) : nullptr;
}

static int _interrupt_handler(JSContext *ctx, void *opaque) {
	PanoramaScriptHostData *data = (PanoramaScriptHostData *)opaque;
	return data->deadline != 0 && OS::get_singleton()->get_ticks_usec() > data->deadline ? 1 : 0;
}

static void _panel_finalizer(JSRuntime *rt, JSValueConst val) {
	PanoramaPanelRef *ref = (PanoramaPanelRef *)JS_GetOpaque(val, panel_class_id);
	if (ref) {
		memdelete(ref);
	}
}

// Parses "file:line:col" out of a QuickJS stack trace.
static void _location_from_stack(const String &p_stack, String &r_file, int &r_line) {
	for (const String &raw : p_stack.split("\n", false)) {
		String line = raw.strip_edges();
		if (!line.begins_with("at ")) {
			continue;
		}
		String loc = line.substr(3);
		int open = loc.rfind("(");
		if (open >= 0 && loc.ends_with(")")) {
			loc = loc.substr(open + 1, loc.length() - open - 2);
		}
		if (loc == "native") {
			continue;
		}
		int c2 = loc.rfind(":");
		if (c2 < 0) {
			continue;
		}
		int c1 = loc.rfind(":", c2 - 1);
		String file, line_text;
		if (c1 >= 0 && loc.substr(c1 + 1, c2 - c1 - 1).is_valid_int()) {
			file = loc.substr(0, c1);
			line_text = loc.substr(c1 + 1, c2 - c1 - 1);
		} else {
			file = loc.substr(0, c2);
			line_text = loc.substr(c2 + 1);
		}
		if (!line_text.is_valid_int()) {
			continue;
		}
		r_file = file;
		r_line = line_text.to_int();
		return;
	}
}

static void _exception_info(JSContext *ctx, String &r_message, String &r_file, int &r_line) {
	JSValue exc = JS_GetException(ctx);
	r_message = _js_string(ctx, exc);
	if (JS_IsObject(exc)) {
		JSValue stack = JS_GetPropertyStr(ctx, exc, "stack");
		if (JS_IsString(stack)) {
			_location_from_stack(_js_string(ctx, stack), r_file, r_line);
		}
		JS_FreeValue(ctx, stack);
		if (r_line == 0) {
			JSValue ln = JS_GetPropertyStr(ctx, exc, "lineNumber");
			if (JS_IsNumber(ln)) {
				int64_t l = 0;
				JS_ToInt64(ctx, &l, ln);
				r_line = int(l);
			}
			JS_FreeValue(ctx, ln);
		}
	}
	JS_FreeValue(ctx, exc);
}

// ---------------------------------------------------------------------------
// Variant <-> JS
// ---------------------------------------------------------------------------

static JSValue _wrap_panel(JSContext *ctx, PanoramaPanelData *p);
static JSValue _to_js(JSContext *ctx, const Variant &p_value, int p_depth = 0);
static Variant _to_variant(JSContext *ctx, JSValueConst p_value, int p_depth = 0);

static JSValue _wrap_object(JSContext *ctx, Object *p_object) {
	PanoramaScriptContext *c = _ctx(ctx);
	if (!p_object || !c) {
		return JS_NULL;
	}
	PanoramaPanel *panel = Object::cast_to<PanoramaPanel>(p_object);
	if (panel) {
		PanoramaPanelData *d = panel->get_data();
		if (d && d->view == _host(ctx)->get_view()) {
			return _wrap_panel(ctx, d);
		}
		return JS_NULL;
	}
	if (!JS_IsFunction(ctx, c->iron_wrap)) {
		return JS_NULL;
	}
	ObjectID id = p_object->get_instance_id();
	uint64_t key = 0;
	const uint64_t *existing = c->iron_keys.getptr(id);
	if (existing) {
		key = *existing;
	} else {
		key = c->next_iron_key++;
		PanoramaScriptContext::IronRef r;
		r.id = id;
		if (Object::cast_to<RefCounted>(p_object)) {
			r.ref = Variant(p_object);
		}
		c->iron_refs[key] = r;
		c->iron_keys[id] = key;
	}
	c->iron_refs[key].count++;
	JSValue args[2] = { _js_new_string(ctx, String::num_uint64(key)), _js_new_string(ctx, p_object->get_class()) };
	JSValue r = JS_Call(ctx, c->iron_wrap, JS_UNDEFINED, 2, args);
	JS_FreeValue(ctx, args[0]);
	JS_FreeValue(ctx, args[1]);
	return r;
}

static JSValue _to_js(JSContext *ctx, const Variant &v, int p_depth) {
	if (p_depth > 32) {
		return JS_NULL;
	}
	switch (v.get_type()) {
		case Variant::NIL:
			return JS_NULL;
		case Variant::BOOL:
			return JS_NewBool(ctx, bool(v));
		case Variant::INT:
			return JS_NewInt64(ctx, int64_t(v));
		case Variant::FLOAT:
			return JS_NewFloat64(ctx, double(v));
		case Variant::STRING:
		case Variant::STRING_NAME:
		case Variant::NODE_PATH:
			return _js_new_string(ctx, String(v));
		case Variant::VECTOR2:
		case Variant::VECTOR2I: {
			Vector2 p = v;
			JSValue o = JS_NewObject(ctx);
			JS_SetPropertyStr(ctx, o, "x", JS_NewFloat64(ctx, p.x));
			JS_SetPropertyStr(ctx, o, "y", JS_NewFloat64(ctx, p.y));
			return o;
		}
		case Variant::VECTOR3:
		case Variant::VECTOR3I: {
			Vector3 p = v;
			JSValue o = JS_NewObject(ctx);
			JS_SetPropertyStr(ctx, o, "x", JS_NewFloat64(ctx, p.x));
			JS_SetPropertyStr(ctx, o, "y", JS_NewFloat64(ctx, p.y));
			JS_SetPropertyStr(ctx, o, "z", JS_NewFloat64(ctx, p.z));
			return o;
		}
		case Variant::COLOR: {
			Color c = v;
			JSValue o = JS_NewObject(ctx);
			JS_SetPropertyStr(ctx, o, "r", JS_NewFloat64(ctx, c.r));
			JS_SetPropertyStr(ctx, o, "g", JS_NewFloat64(ctx, c.g));
			JS_SetPropertyStr(ctx, o, "b", JS_NewFloat64(ctx, c.b));
			JS_SetPropertyStr(ctx, o, "a", JS_NewFloat64(ctx, c.a));
			return o;
		}
		case Variant::RECT2:
		case Variant::RECT2I: {
			Rect2 r = v;
			JSValue o = JS_NewObject(ctx);
			JS_SetPropertyStr(ctx, o, "x", JS_NewFloat64(ctx, r.position.x));
			JS_SetPropertyStr(ctx, o, "y", JS_NewFloat64(ctx, r.position.y));
			JS_SetPropertyStr(ctx, o, "w", JS_NewFloat64(ctx, r.size.x));
			JS_SetPropertyStr(ctx, o, "h", JS_NewFloat64(ctx, r.size.y));
			return o;
		}
		case Variant::DICTIONARY: {
			Dictionary d = v;
			JSValue o = JS_NewObject(ctx);
			for (const KeyValue<Variant, Variant> &kv : d) {
				CharString key = String(kv.key).utf8();
				JS_SetPropertyStr(ctx, o, key.get_data(), _to_js(ctx, kv.value, p_depth + 1));
			}
			return o;
		}
		case Variant::OBJECT:
			return _wrap_object(ctx, v.get_validated_object());
		default:
			if (v.is_array()) {
				Array a = v;
				JSValue arr = JS_NewArray(ctx);
				for (int i = 0; i < a.size(); i++) {
					JS_SetPropertyUint32(ctx, arr, i, _to_js(ctx, a[i], p_depth + 1));
				}
				return arr;
			}
			return _js_new_string(ctx, String(v));
	}
}

static Variant _to_variant(JSContext *ctx, JSValueConst v, int p_depth) {
	if (p_depth > 32 || JS_IsUndefined(v) || JS_IsNull(v)) {
		return Variant();
	}
	if (JS_IsBool(v)) {
		return bool(JS_ToBool(ctx, v));
	}
	if (JS_IsNumber(v)) {
		double d = 0.0;
		JS_ToFloat64(ctx, &d, v);
		if (Math::is_finite(d) && d == Math::floor(d) && Math::abs(d) < 9007199254740992.0) {
			return int64_t(d);
		}
		return d;
	}
	if (JS_IsString(v)) {
		return _js_string(ctx, v);
	}
	if (JS_IsFunction(ctx, v)) {
		return Variant();
	}
	if (JS_IsObject(v)) {
		PanoramaPanelRef *ref = (PanoramaPanelRef *)JS_GetOpaque(v, panel_class_id);
		if (ref) {
			PanoramaView *view = _host(ctx)->get_view();
			PanoramaPanelData *d = view->get_panel_data(ref->uid);
			return d ? Variant(view->make_handle(d)) : Variant();
		}
		JSValue handle = JS_GetPropertyStr(ctx, v, "__iron_handle");
		if (JS_IsString(handle)) {
			Object *obj = _iron_object(_ctx(ctx), _js_string(ctx, handle));
			JS_FreeValue(ctx, handle);
			return obj ? Variant(obj) : Variant();
		}
		JS_FreeValue(ctx, handle);
		if (JS_IsArray(v)) {
			Array a;
			int64_t len = 0;
			JS_GetLength(ctx, v, &len);
			for (int64_t i = 0; i < len && i < 1000000; i++) {
				JSValue e = JS_GetPropertyUint32(ctx, v, uint32_t(i));
				a.push_back(_to_variant(ctx, e, p_depth + 1));
				JS_FreeValue(ctx, e);
			}
			return a;
		}
		Dictionary d;
		JSPropertyEnum *props = nullptr;
		uint32_t count = 0;
		if (JS_GetOwnPropertyNames(ctx, &props, &count, v, JS_GPN_STRING_MASK | JS_GPN_ENUM_ONLY) == 0) {
			for (uint32_t i = 0; i < count; i++) {
				const char *key = JS_AtomToCString(ctx, props[i].atom);
				JSValue e = JS_GetProperty(ctx, v, props[i].atom);
				if (key) {
					d[String::utf8(key)] = _to_variant(ctx, e, p_depth + 1);
					JS_FreeCString(ctx, key);
				}
				JS_FreeValue(ctx, e);
			}
			JS_FreePropertyEnum(ctx, props, count);
		}
		return d;
	}
	return Variant();
}

static JSValue _wrap_panel(JSContext *ctx, PanoramaPanelData *p) {
	if (!p) {
		return JS_NULL;
	}
	PanoramaScriptContext *c = _ctx(ctx);
	if (!c) {
		return JS_NULL;
	}
	JSValue *existing = c->wrappers.getptr(p->uid);
	if (existing) {
		return JS_DupValue(ctx, *existing);
	}
	JSValue obj = JS_NewObjectClass(ctx, panel_class_id);
	PanoramaPanelRef *ref = memnew(PanoramaPanelRef);
	ref->uid = p->uid;
	JS_SetOpaque(obj, ref);
	c->wrappers[p->uid] = JS_DupValue(ctx, obj);
	return obj;
}

// Resolves a panel argument: a Panel object, or an id string.
static PanoramaPanelData *_arg_panel(JSContext *ctx, JSValueConst v) {
	PanoramaView *view = _host(ctx)->get_view();
	if (JS_IsString(v)) {
		String id = _js_string(ctx, v);
		if (id.begins_with("#")) {
			id = id.substr(1);
		}
		PanoramaScriptContext *c = _ctx(ctx);
		PanoramaPanelData *from = c ? view->get_panel_data(c->context_panel) : nullptr;
		PanoramaPanelData *p = from ? view->find_panel_data(id, from) : nullptr;
		return p ? p : view->find_panel_data(id);
	}
	PanoramaPanelRef *ref = (PanoramaPanelRef *)JS_GetOpaque(v, panel_class_id);
	return ref ? view->get_panel_data(ref->uid) : nullptr;
}

static PanoramaPanelData *_this_panel(JSContext *ctx, JSValueConst this_val) {
	PanoramaPanelRef *ref = (PanoramaPanelRef *)JS_GetOpaque(this_val, panel_class_id);
	return ref ? _host(ctx)->get_view()->get_panel_data(ref->uid) : nullptr;
}

// ---------------------------------------------------------------------------
// Panel methods and properties
// ---------------------------------------------------------------------------

enum PanelMethod {
	PM_ADD_CLASS,
	PM_REMOVE_CLASS,
	PM_TOGGLE_CLASS,
	PM_SET_HAS_CLASS,
	PM_HAS_CLASS,
	PM_ASCENDANT_HAS_CLASS,
	PM_FIND_CHILD,
	PM_FIND_CHILD_TRAVERSE,
	PM_FIND_CHILD_IN_LAYOUT_FILE,
	PM_FIND_CHILDREN_WITH_CLASS_TRAVERSE,
	PM_GET_PARENT,
	PM_SET_PARENT,
	PM_GET_CHILD,
	PM_GET_CHILD_INDEX,
	PM_GET_CHILD_COUNT,
	PM_CHILDREN,
	PM_SET_PANEL_EVENT,
	PM_CLEAR_PANEL_EVENT,
	PM_SET_DIALOG_VARIABLE,
	PM_SET_DIALOG_VARIABLE_INT,
	PM_SET_ATTRIBUTE_STRING,
	PM_GET_ATTRIBUTE_STRING,
	PM_SET_ATTRIBUTE_INT,
	PM_GET_ATTRIBUTE_INT,
	PM_SET_IMAGE,
	PM_LOAD_LAYOUT,
	PM_LOAD_LAYOUT_SNIPPET,
	PM_DELETE_ASYNC,
	PM_REMOVE_AND_DELETE_CHILDREN,
	PM_SET_FOCUS,
	PM_IS_VALID,
	PM_SET_STYLE,
	PM_GET_STYLE,
	PM_SCROLL_TO_TOP,
	PM_SCROLL_TO_BOTTOM,
	PM_GET_SELECTED,
	PM_SET_SELECTED,
	PM_ADD_OPTION,
	PM_REMOVE_ALL_OPTIONS,
	PM_MOVE_CHILD_BEFORE,
	PM_MOVE_CHILD_AFTER,
	PM_IS_SELECTED,
	PM_GET_LAYOUT_FILE,
	PM_TO_STRING,
	// Used by the DOM layer of HTML layouts (names start with "__": not part of the documented API).
	PM_DOM_CHILDREN,
	PM_DOM_QUERY,
	PM_DOM_MATCHES,
	PM_GET_ATTRIBUTES,
	PM_GET_COMPUTED_STYLE,
	PM_GET_CLASSES,
	PM_SET_INNER_HTML,
	PM_REMOVE_NOW,
	PM_SET_ATTR,
	PM_COUNT,
};

struct PanelMethodInfo {
	const char *name;
	int args;
	const char *signature;
	const char *description;
};

static const PanelMethodInfo panel_methods[PM_COUNT] = {
	{ "AddClass", 1, "AddClass(cls)", "Adds a CSS class." },
	{ "RemoveClass", 1, "RemoveClass(cls)", "Removes a CSS class." },
	{ "ToggleClass", 1, "ToggleClass(cls)", "Toggles a CSS class." },
	{ "SetHasClass", 2, "SetHasClass(cls, has)", "Adds or removes a CSS class." },
	{ "BHasClass", 1, "BHasClass(cls) -> bool", "Whether the panel has the class." },
	{ "BAscendantHasClass", 1, "BAscendantHasClass(cls) -> bool", "Whether the panel or an ancestor has the class." },
	{ "FindChild", 1, "FindChild(id) -> Panel|null", "Finds a direct child by id." },
	{ "FindChildTraverse", 1, "FindChildTraverse(id) -> Panel|null", "Finds a descendant by id." },
	{ "FindChildInLayoutFile", 1, "FindChildInLayoutFile(id) -> Panel|null", "Finds a descendant by id within this layout." },
	{ "FindChildrenWithClassTraverse", 1, "FindChildrenWithClassTraverse(cls) -> Panel[]", "All descendants with the class." },
	{ "GetParent", 0, "GetParent() -> Panel|null", "The parent panel." },
	{ "SetParent", 1, "SetParent(panel)", "Moves the panel under another parent." },
	{ "GetChild", 1, "GetChild(index) -> Panel|null", "Child at index." },
	{ "GetChildIndex", 1, "GetChildIndex(child) -> int", "Index of a child, or -1." },
	{ "GetChildCount", 0, "GetChildCount() -> int", "Number of children." },
	{ "Children", 0, "Children() -> Panel[]", "The children." },
	{ "SetPanelEvent", 2, "SetPanelEvent(event, fn)", "Sets the handler for a panel event such as 'onactivate'." },
	{ "ClearPanelEvent", 1, "ClearPanelEvent(event)", "Removes a panel event handler." },
	{ "SetDialogVariable", 2, "SetDialogVariable(name, value)", "Sets a {s:name} text variable." },
	{ "SetDialogVariableInt", 2, "SetDialogVariableInt(name, value)", "Sets a {d:name} text variable." },
	{ "SetAttributeString", 2, "SetAttributeString(name, value)", "Sets a custom attribute." },
	{ "GetAttributeString", 2, "GetAttributeString(name, default) -> string", "Reads a custom attribute." },
	{ "SetAttributeInt", 2, "SetAttributeInt(name, value)", "Sets a custom integer attribute." },
	{ "GetAttributeInt", 2, "GetAttributeInt(name, default) -> int", "Reads a custom integer attribute." },
	{ "SetImage", 1, "SetImage(path)", "Sets the source of an Image panel." },
	{ "BLoadLayout", 3, "BLoadLayout(path, override, partial) -> bool", "Loads a layout file into this panel." },
	{ "BLoadLayoutSnippet", 1, "BLoadLayoutSnippet(name) -> bool", "Instantiates a <snippet> into this panel." },
	{ "DeleteAsync", 1, "DeleteAsync(delaySeconds)", "Deletes the panel after a delay (0 = next frame)." },
	{ "RemoveAndDeleteChildren", 0, "RemoveAndDeleteChildren()", "Deletes all children." },
	{ "SetFocus", 0, "SetFocus()", "Gives the panel keyboard focus." },
	{ "IsValid", 0, "IsValid() -> bool", "False once the panel has been deleted." },
	{ "__setStyle", 2, "__setStyle(property, value)", "Internal: used by panel.style." },
	{ "__getStyle", 1, "__getStyle(property)", "Internal: used by panel.style." },
	{ "ScrollToTop", 0, "ScrollToTop()", "Scrolls an overflow: scroll panel to the top." },
	{ "ScrollToBottom", 0, "ScrollToBottom()", "Scrolls to the bottom." },
	{ "GetSelected", 0, "GetSelected() -> Panel|null", "DropDown: the selected option." },
	{ "SetSelected", 1, "SetSelected(id)", "DropDown: selects an option by id." },
	{ "AddOption", 1, "AddOption(panel)", "DropDown: adds an option panel." },
	{ "RemoveAllOptions", 0, "RemoveAllOptions()", "DropDown: removes every option." },
	{ "MoveChildBefore", 2, "MoveChildBefore(child, before)", "Reorders children." },
	{ "MoveChildAfter", 2, "MoveChildAfter(child, after)", "Reorders children." },
	{ "IsSelected", 0, "IsSelected() -> bool", "Whether the panel is selected (:selected)." },
	{ "GetLayoutFile", 0, "GetLayoutFile() -> string", "The layout file this panel loaded." },
	{ "toString", 0, "toString()", "Debug string." },
	{ "__children", 0, "__children()", "Internal: element children (no widget parts)." },
	{ "__query", 2, "__query(selector, all)", "Internal: querySelector(All)." },
	{ "__matches", 1, "__matches(selector)", "Internal: element.matches." },
	{ "__attrs", 0, "__attrs()", "Internal: every attribute." },
	{ "__computedStyle", 0, "__computedStyle()", "Internal: computed style." },
	{ "__classes", 0, "__classes()", "Internal: CSS classes." },
	{ "__setInnerHTML", 1, "__setInnerHTML(html)", "Internal: innerHTML." },
	{ "__remove", 0, "__remove()", "Internal: removes the element now." },
	{ "__setAttr", 2, "__setAttr(name, value)", "Internal: setAttribute with the XML attribute semantics." },
};

enum PanelProperty {
	PP_ID,
	PP_PANELTYPE,
	PP_TEXT,
	PP_VISIBLE,
	PP_ENABLED,
	PP_CHECKED,
	PP_VALUE,
	PP_MIN,
	PP_MAX,
	PP_HITTEST,
	PP_ACTUALXOFFSET,
	PP_ACTUALYOFFSET,
	PP_ACTUALLAYOUTWIDTH,
	PP_ACTUALLAYOUTHEIGHT,
	PP_CONTENTWIDTH,
	PP_CONTENTHEIGHT,
	PP_DESIREDLAYOUTWIDTH,
	PP_DESIREDLAYOUTHEIGHT,
	PP_SCROLLOFFSET_X,
	PP_SCROLLOFFSET_Y,
	PP_ACTUALUISCALE_X,
	PP_ACTUALUISCALE_Y,
	PP_LAYOUTFILE,
	PP_HTMLTAG,
	PP_COUNT,
};

struct PanelPropertyInfo {
	const char *name;
	bool writable;
	const char *description;
};

static const PanelPropertyInfo panel_properties[PP_COUNT] = {
	{ "id", false, "Panel id." },
	{ "paneltype", false, "Panel type (Label, Button, ...)." },
	{ "text", true, "Text of Label/TextButton/TextEntry (supports #loc tokens and {s:var})." },
	{ "visible", true, "Whether the panel is shown." },
	{ "enabled", true, "Whether the panel accepts input (:disabled when false)." },
	{ "checked", true, "Selected state of ToggleButton/RadioButton." },
	{ "value", true, "Value of Slider/ProgressBar." },
	{ "min", true, "Minimum of Slider/ProgressBar." },
	{ "max", true, "Maximum of Slider/ProgressBar." },
	{ "hittest", true, "Whether the panel receives mouse input." },
	{ "actualxoffset", false, "X position relative to the parent, after layout." },
	{ "actualyoffset", false, "Y position relative to the parent, after layout." },
	{ "actuallayoutwidth", false, "Width after layout." },
	{ "actuallayoutheight", false, "Height after layout." },
	{ "contentwidth", false, "Width of the children's extent." },
	{ "contentheight", false, "Height of the children's extent." },
	{ "desiredlayoutwidth", false, "Width after layout (alias)." },
	{ "desiredlayoutheight", false, "Height after layout (alias)." },
	{ "scrolloffset_x", false, "Horizontal scroll offset." },
	{ "scrolloffset_y", false, "Vertical scroll offset." },
	{ "actualuiscale_x", false, "Accumulated ui-scale." },
	{ "actualuiscale_y", false, "Accumulated ui-scale." },
	{ "layoutfile", false, "Layout file loaded into this panel." },
	{ "htmltag", false, "HTML layouts: the lowercase tag name of the element ('button', 'div', ...)." },
};

// Elements parked by document.createElement before they are appended live under this hidden panel.
static const char *DOM_DETACHED_ID = "__dom_detached";

static bool _in_detached_holder(const PanoramaPanelData *p) {
	for (const PanoramaPanelData *a = p; a; a = a->parent) {
		if (a->id == DOM_DETACHED_ID) {
			return true;
		}
	}
	return false;
}

static JSValue _throw_invalid(JSContext *ctx) {
	return JS_ThrowTypeError(ctx, "Panel is no longer valid (it was deleted)");
}

static void _collect_with_class(PanoramaPanelData *p, const StringName &p_class, LocalVector<PanoramaPanelData *> &r_out) {
	for (PanoramaPanelData *c : p->children) {
		if (c->has_class(p_class)) {
			r_out.push_back(c);
		}
		_collect_with_class(c, p_class, r_out);
	}
}

static PanoramaPanelData *_dropdown_menu(PanoramaPanelData *p) {
	for (PanoramaPanelData *c : p->children) {
		if (c->internal && c->has_class("DropDownMenu")) {
			return c;
		}
	}
	return nullptr;
}

static JSValue _panel_method(JSContext *ctx, JSValueConst this_val, int argc, JSValueConst *argv, int magic) {
	PanoramaScriptHostData *host = _host(ctx);
	PanoramaView *view = host->get_view();
	PanoramaPanelData *p = _this_panel(ctx, this_val);
	if (magic == PM_IS_VALID) {
		return JS_NewBool(ctx, p != nullptr);
	}
	if (magic == PM_TO_STRING) {
		return _js_new_string(ctx, p ? vformat("[Panel %s#%s]", String(p->type), p->id) : String("[Panel (deleted)]"));
	}
	if (!p) {
		return _throw_invalid(ctx);
	}
	auto arg_str = [&](int i) -> String { return i < argc ? _js_string(ctx, argv[i]) : String(); };
	switch (magic) {
		case PM_ADD_CLASS:
			view->panel_set_class(p, arg_str(0), true);
			return JS_UNDEFINED;
		case PM_REMOVE_CLASS:
			view->panel_set_class(p, arg_str(0), false);
			return JS_UNDEFINED;
		case PM_TOGGLE_CLASS:
			view->panel_set_class(p, arg_str(0), !p->has_class(arg_str(0)));
			return JS_UNDEFINED;
		case PM_SET_HAS_CLASS:
			view->panel_set_class(p, arg_str(0), argc > 1 && JS_ToBool(ctx, argv[1]) > 0);
			return JS_UNDEFINED;
		case PM_HAS_CLASS:
			return JS_NewBool(ctx, p->has_class(arg_str(0)));
		case PM_ASCENDANT_HAS_CLASS: {
			StringName cls = arg_str(0);
			for (PanoramaPanelData *a = p; a; a = a->parent) {
				if (a->has_class(cls)) {
					return JS_NewBool(ctx, true);
				}
			}
			return JS_NewBool(ctx, false);
		}
		case PM_FIND_CHILD: {
			String id = arg_str(0);
			for (PanoramaPanelData *c : p->children) {
				if (c->id == id) {
					return _wrap_panel(ctx, c);
				}
			}
			return JS_NULL;
		}
		case PM_FIND_CHILD_TRAVERSE:
		case PM_FIND_CHILD_IN_LAYOUT_FILE: {
			String id = arg_str(0);
			for (PanoramaPanelData *c : p->children) {
				PanoramaPanelData *r = view->find_panel_data(id, c);
				if (r) {
					return _wrap_panel(ctx, r);
				}
			}
			return JS_NULL;
		}
		case PM_FIND_CHILDREN_WITH_CLASS_TRAVERSE: {
			LocalVector<PanoramaPanelData *> found;
			_collect_with_class(p, arg_str(0), found);
			JSValue arr = JS_NewArray(ctx);
			for (uint32_t i = 0; i < found.size(); i++) {
				JS_SetPropertyUint32(ctx, arr, i, _wrap_panel(ctx, found[i]));
			}
			return arr;
		}
		case PM_GET_PARENT:
			return _wrap_panel(ctx, p->parent);
		case PM_SET_PARENT: {
			PanoramaPanelData *parent = argc > 0 ? _arg_panel(ctx, argv[0]) : nullptr;
			view->panel_set_parent(p, parent);
			return JS_UNDEFINED;
		}
		case PM_GET_CHILD: {
			int64_t i = -1;
			if (argc > 0) {
				JS_ToInt64(ctx, &i, argv[0]);
			}
			return i >= 0 && i < int64_t(p->children.size()) ? _wrap_panel(ctx, p->children[i]) : JS_NULL;
		}
		case PM_GET_CHILD_INDEX: {
			PanoramaPanelData *c = argc > 0 ? _arg_panel(ctx, argv[0]) : nullptr;
			for (uint32_t i = 0; i < p->children.size(); i++) {
				if (p->children[i] == c) {
					return JS_NewInt64(ctx, i);
				}
			}
			return JS_NewInt64(ctx, -1);
		}
		case PM_GET_CHILD_COUNT:
			return JS_NewInt64(ctx, p->children.size());
		case PM_CHILDREN: {
			JSValue arr = JS_NewArray(ctx);
			for (uint32_t i = 0; i < p->children.size(); i++) {
				JS_SetPropertyUint32(ctx, arr, i, _wrap_panel(ctx, p->children[i]));
			}
			return arr;
		}
		case PM_SET_PANEL_EVENT: {
			String event = arg_str(0).to_lower();
			if (!event.begins_with("on")) {
				event = "on" + event;
			}
			if (argc < 2 || !JS_IsFunction(ctx, argv[1])) {
				return JS_ThrowTypeError(ctx, "SetPanelEvent expects (event, function)");
			}
			host->set_panel_function(p->uid, event, ctx, argv[1]);
			return JS_UNDEFINED;
		}
		case PM_CLEAR_PANEL_EVENT: {
			String event = arg_str(0).to_lower();
			if (!event.begins_with("on")) {
				event = "on" + event;
			}
			host->set_panel_function(p->uid, event, ctx, JS_UNDEFINED);
			p->event_sources.erase(event);
			return JS_UNDEFINED;
		}
		case PM_SET_DIALOG_VARIABLE:
			view->panel_set_dialog_variable(p, arg_str(0), argc > 1 ? _to_variant(ctx, argv[1]) : Variant());
			return JS_UNDEFINED;
		case PM_SET_DIALOG_VARIABLE_INT: {
			int64_t v = 0;
			if (argc > 1) {
				JS_ToInt64(ctx, &v, argv[1]);
			}
			view->panel_set_dialog_variable(p, arg_str(0), v);
			return JS_UNDEFINED;
		}
		case PM_SET_ATTRIBUTE_STRING:
		case PM_SET_ATTRIBUTE_INT:
			p->attributes[arg_str(0)] = arg_str(1);
			return JS_UNDEFINED;
		case PM_GET_ATTRIBUTE_STRING: {
			String name = arg_str(0);
			if (p->attributes.has(name)) {
				return _js_new_string(ctx, p->attributes[name]);
			}
			return argc > 1 ? JS_DupValue(ctx, argv[1]) : JS_NULL;
		}
		case PM_GET_ATTRIBUTE_INT: {
			String name = arg_str(0);
			if (p->attributes.has(name) && p->attributes[name].is_valid_int()) {
				return JS_NewInt64(ctx, p->attributes[name].to_int());
			}
			return argc > 1 ? JS_DupValue(ctx, argv[1]) : JS_NewInt64(ctx, 0);
		}
		case PM_SET_IMAGE: {
			PanoramaPanelData *cp = view->get_context_panel(p);
			String base = cp && cp->document.is_valid() ? cp->document->path : view->get_layout();
			view->panel_set_image(p, panorama_resolve_path(arg_str(0), base));
			return JS_UNDEFINED;
		}
		case PM_LOAD_LAYOUT:
			return JS_NewBool(ctx, view->panel_load_layout(p, arg_str(0)));
		case PM_LOAD_LAYOUT_SNIPPET:
			return JS_NewBool(ctx, view->panel_load_snippet(p, arg_str(0)));
		case PM_DELETE_ASYNC: {
			double delay = 0.0;
			if (argc > 0) {
				JS_ToFloat64(ctx, &delay, argv[0]);
			}
			host->schedule_delete(p->uid, delay);
			return JS_UNDEFINED;
		}
		case PM_REMOVE_AND_DELETE_CHILDREN:
			for (int i = int(p->children.size()) - 1; i >= 0; i--) {
				if (!p->children[i]->internal) {
					view->delete_panel_data(p->children[i]);
				}
			}
			return JS_UNDEFINED;
		case PM_SET_FOCUS:
			view->panel_set_focus(p);
			return JS_UNDEFINED;
		case PM_SET_STYLE:
			view->panel_set_inline_style(p, arg_str(0), arg_str(1));
			return JS_UNDEFINED;
		case PM_GET_STYLE: {
			String prop = arg_str(0);
			String kebab;
			for (int i = 0; i < prop.length(); i++) {
				if (is_ascii_upper_case(prop[i])) {
					kebab += "-" + String::chr(prop[i]).to_lower();
				} else {
					kebab += prop[i];
				}
			}
			String v = view->panel_get_inline_style(p, kebab);
			if (v.is_empty() && panorama_is_known_property(kebab)) {
				return JS_NULL;
			}
			return _js_new_string(ctx, v);
		}
		case PM_SCROLL_TO_TOP:
			view->panel_set_scroll(p, Vector2());
			return JS_UNDEFINED;
		case PM_SCROLL_TO_BOTTOM:
			view->panel_set_scroll(p, Vector2(0, 1e9));
			return JS_UNDEFINED;
		case PM_GET_SELECTED: {
			PanoramaPanelData *menu = _dropdown_menu(p);
			if (menu) {
				for (PanoramaPanelData *o : menu->children) {
					if (o->id == p->selected_option) {
						return _wrap_panel(ctx, o);
					}
				}
			}
			return JS_NULL;
		}
		case PM_SET_SELECTED:
			view->panel_select_option(p, arg_str(0), true);
			return JS_UNDEFINED;
		case PM_ADD_OPTION: {
			PanoramaPanelData *menu = _dropdown_menu(p);
			PanoramaPanelData *o = argc > 0 ? _arg_panel(ctx, argv[0]) : nullptr;
			if (menu && o) {
				view->panel_set_parent(o, menu);
				if (p->selected_option.is_empty()) {
					view->panel_select_option(p, o->id, false);
				}
			}
			return JS_UNDEFINED;
		}
		case PM_REMOVE_ALL_OPTIONS: {
			PanoramaPanelData *menu = _dropdown_menu(p);
			if (menu) {
				while (!menu->children.is_empty()) {
					view->delete_panel_data(menu->children[menu->children.size() - 1]);
				}
			}
			p->selected_option = String();
			return JS_UNDEFINED;
		}
		case PM_MOVE_CHILD_BEFORE:
		case PM_MOVE_CHILD_AFTER: {
			PanoramaPanelData *c = argc > 0 ? _arg_panel(ctx, argv[0]) : nullptr;
			PanoramaPanelData *ref = argc > 1 ? _arg_panel(ctx, argv[1]) : nullptr;
			if (c && ref && c->parent == p && ref->parent == p && c != ref) {
				int child_index = p->children.find(c);
				int target = p->children.find(ref) + (magic == PM_MOVE_CHILD_AFTER ? 1 : 0);
				if (child_index < target) {
					target--;
				}
				view->panel_move_child(p, c, target);
			}
			return JS_UNDEFINED;
		}
		case PM_IS_SELECTED:
			return JS_NewBool(ctx, p->selected);
		case PM_GET_LAYOUT_FILE:
			return _js_new_string(ctx, p->layout_file);
		case PM_DOM_CHILDREN: {
			JSValue arr = JS_NewArray(ctx);
			uint32_t n = 0;
			for (PanoramaPanelData *c : p->children) {
				if (!c->internal && c->id != DOM_DETACHED_ID) {
					JS_SetPropertyUint32(ctx, arr, n++, _wrap_panel(ctx, c));
				}
			}
			return arr;
		}
		case PM_DOM_QUERY: {
			bool all = argc > 1 && JS_ToBool(ctx, argv[1]) > 0;
			LocalVector<PanoramaPanelData *> found;
			String err;
			view->query_data(arg_str(0), p, found, &err);
			if (!err.is_empty()) {
				return JS_ThrowSyntaxError(ctx, "%s", err.utf8().get_data());
			}
			JSValue arr = all ? JS_NewArray(ctx) : JS_NULL;
			uint32_t n = 0;
			bool inside_holder = _in_detached_holder(p);
			for (PanoramaPanelData *f : found) {
				if (f == p || f->internal || (!inside_holder && _in_detached_holder(f))) {
					continue;
				}
				if (!all) {
					return _wrap_panel(ctx, f);
				}
				JS_SetPropertyUint32(ctx, arr, n++, _wrap_panel(ctx, f));
			}
			return arr;
		}
		case PM_DOM_MATCHES:
			return JS_NewBool(ctx, view->panel_matches(p, arg_str(0)));
		case PM_GET_ATTRIBUTES: {
			JSValue obj = JS_NewObject(ctx);
			for (const KeyValue<String, String> &kv : p->attributes) {
				JS_SetPropertyStr(ctx, obj, kv.key.utf8().get_data(), _js_new_string(ctx, kv.value));
			}
			return obj;
		}
		case PM_GET_COMPUTED_STYLE: {
			view->ensure_updated();
			p = _this_panel(ctx, this_val);
			if (!p) {
				return _throw_invalid(ctx);
			}
			Dictionary d = panorama_style_to_dict(p->style);
			if (p->style.custom_properties.is_valid()) {
				for (const KeyValue<String, String> &kv : p->style.custom_properties->values) {
					d[kv.key] = kv.value;
				}
			}
			return _to_js(ctx, d);
		}
		case PM_GET_CLASSES: {
			JSValue arr = JS_NewArray(ctx);
			for (uint32_t i = 0; i < p->classes.size(); i++) {
				JS_SetPropertyUint32(ctx, arr, i, _js_new_string(ctx, p->classes[i]));
			}
			return arr;
		}
		case PM_SET_INNER_HTML:
			view->panel_set_inner_html(p, arg_str(0));
			return JS_UNDEFINED;
		case PM_REMOVE_NOW:
			view->delete_panel_data(p);
			return JS_UNDEFINED;
		case PM_SET_ATTR:
			view->panel_set_attribute(p, arg_str(0), arg_str(1));
			return JS_UNDEFINED;
	}
	return JS_UNDEFINED;
}

static JSValue _panel_get(JSContext *ctx, JSValueConst this_val, int argc, JSValueConst *argv, int magic) {
	PanoramaView *view = _host(ctx)->get_view();
	PanoramaPanelData *p = _this_panel(ctx, this_val);
	if (!p) {
		return _throw_invalid(ctx);
	}
	if (magic >= PP_ACTUALXOFFSET && magic <= PP_DESIREDLAYOUTHEIGHT) {
		view->ensure_updated();
		p = _this_panel(ctx, this_val);
		if (!p) {
			return _throw_invalid(ctx);
		}
	}
	switch (magic) {
		case PP_ID:
			return _js_new_string(ctx, p->id);
		case PP_PANELTYPE:
			return _js_new_string(ctx, p->type);
		case PP_TEXT:
			return _js_new_string(ctx, p->type == StringName("TextEntry") ? p->text_source : view->panel_get_display_text(p));
		case PP_VISIBLE:
			return JS_NewBool(ctx, p->visible);
		case PP_ENABLED:
			return JS_NewBool(ctx, p->enabled);
		case PP_CHECKED:
			return JS_NewBool(ctx, p->selected);
		case PP_VALUE:
			return JS_NewFloat64(ctx, p->value);
		case PP_MIN:
			return JS_NewFloat64(ctx, p->min_value);
		case PP_MAX:
			return JS_NewFloat64(ctx, p->max_value);
		case PP_HITTEST:
			return JS_NewBool(ctx, p->hittest != 0);
		case PP_ACTUALXOFFSET:
			return JS_NewFloat64(ctx, p->rect.position.x);
		case PP_ACTUALYOFFSET:
			return JS_NewFloat64(ctx, p->rect.position.y);
		case PP_ACTUALLAYOUTWIDTH:
		case PP_DESIREDLAYOUTWIDTH:
			return JS_NewFloat64(ctx, p->rect.size.x);
		case PP_ACTUALLAYOUTHEIGHT:
		case PP_DESIREDLAYOUTHEIGHT:
			return JS_NewFloat64(ctx, p->rect.size.y);
		case PP_CONTENTWIDTH:
			return JS_NewFloat64(ctx, p->content_size.x);
		case PP_CONTENTHEIGHT:
			return JS_NewFloat64(ctx, p->content_size.y);
		case PP_SCROLLOFFSET_X:
			return JS_NewFloat64(ctx, -p->scroll_offset.x);
		case PP_SCROLLOFFSET_Y:
			return JS_NewFloat64(ctx, -p->scroll_offset.y);
		case PP_ACTUALUISCALE_X:
		case PP_ACTUALUISCALE_Y:
			return JS_NewFloat64(ctx, p->scale);
		case PP_LAYOUTFILE:
			return _js_new_string(ctx, p->layout_file);
		case PP_HTMLTAG:
			return _js_new_string(ctx, p->html_tag != StringName() ? String(p->html_tag) : String(p->type).to_lower());
	}
	return JS_UNDEFINED;
}

static JSValue _panel_set(JSContext *ctx, JSValueConst this_val, int argc, JSValueConst *argv, int magic) {
	PanoramaView *view = _host(ctx)->get_view();
	PanoramaPanelData *p = _this_panel(ctx, this_val);
	if (!p) {
		return _throw_invalid(ctx);
	}
	JSValueConst v = argc > 0 ? argv[0] : JS_UNDEFINED;
	double d = 0.0;
	switch (magic) {
		case PP_TEXT:
			view->panel_set_text(p, _js_string(ctx, v));
			break;
		case PP_VISIBLE:
			view->panel_set_visible(p, JS_ToBool(ctx, v) > 0);
			break;
		case PP_ENABLED:
			view->panel_set_enabled(p, JS_ToBool(ctx, v) > 0);
			break;
		case PP_CHECKED:
			view->panel_set_selected(p, JS_ToBool(ctx, v) > 0, false);
			break;
		case PP_VALUE:
			JS_ToFloat64(ctx, &d, v);
			view->panel_set_value(p, d, true);
			break;
		case PP_MIN:
			JS_ToFloat64(ctx, &d, v);
			p->min_value = d;
			view->panel_set_value(p, p->value, false);
			break;
		case PP_MAX:
			JS_ToFloat64(ctx, &d, v);
			p->max_value = d;
			view->panel_set_value(p, p->value, false);
			break;
		case PP_HITTEST:
			p->hittest = JS_ToBool(ctx, v) > 0 ? 1 : 0;
			break;
		default:
			return JS_ThrowTypeError(ctx, "Property '%s' is read-only", panel_properties[magic].name);
	}
	return JS_UNDEFINED;
}

// ---------------------------------------------------------------------------
// Globals ($, GameEvents, Iron)
// ---------------------------------------------------------------------------

enum NativeFunction {
	NF_SELECT,
	NF_MSG,
	NF_CONTEXT_PANEL,
	NF_CREATE_PANEL,
	NF_SCHEDULE,
	NF_CANCEL_SCHEDULED,
	NF_REGISTER_EVENT_HANDLER,
	NF_REGISTER_UNHANDLED,
	NF_UNREGISTER_UNHANDLED,
	NF_DISPATCH_EVENT,
	NF_LOCALIZE,
	NF_LANGUAGE,
	NF_SEND_TO_SERVER,
	NF_SET_GAME_DISPATCHER,
	NF_SET_IRON_WRAPPER,
	NF_IRON_SINGLETON,
	NF_IRON_NODE,
	NF_IRON_GET,
	NF_IRON_SET,
	NF_IRON_CALL,
	NF_IRON_CONNECT,
	NF_IRON_RELEASE,
	NF_PANEL_BY_UID,
	NF_CREATE_ELEMENT,
	NF_FOCUSED,
	NF_POINTER_TARGET,
	NF_COUNT,
};

static const char *native_names[NF_COUNT] = {
	"select", "msg", "contextPanel", "createPanel", "schedule", "cancelScheduled", "registerEventHandler", "registerUnhandled", "unregisterUnhandled", "dispatchEvent", "localize", "language", "sendToServer", "setGameEventDispatcher", "setIronWrapper", "ironSingleton", "ironNode", "ironGet", "ironSet", "ironCall", "ironConnect", "ironRelease", "panelByUid", "createElement", "focused", "pointerTarget"
};

// The Iron bridge is not a sandbox escape hatch: layout scripts may come from content the player did not
// write (mods, downloaded packs), so they never reach engine singletons that grant OS, file, network or
// class-instantiation access, nor methods that change scripts or call arbitrary methods by name.
static const char *iron_denied_classes[] = {
	"OS", "Engine", "ClassDB", "ProjectSettings", "ResourceLoader", "ResourceSaver", "IP", "Marshalls",
	"EngineDebugger", "GDExtensionManager", "FileAccess", "DirAccess", "Thread",
	"HTTPClient", "HTTPRequest", "StreamPeer", "PacketPeer", "PCKPacker", "Expression", "TCPServer",
	"UDPServer", "MultiplayerPeer", "Script", "EditorInterface", nullptr
};
static const char *iron_denied_methods[] = {
	"set_script", "call", "callv", "call_deferred", "set_deferred", "set_indexed", nullptr
};

static bool _iron_class_denied(const Object *p_object) {
	for (int i = 0; iron_denied_classes[i]; i++) {
		if (p_object->is_class(iron_denied_classes[i])) {
			return true;
		}
	}
	return false;
}

static bool _iron_singleton_allowed(const String &p_name) {
	if (!Engine::get_singleton()->has_singleton(p_name)) {
		return false;
	}
	Object *obj = Engine::get_singleton()->get_singleton_object(p_name);
	if (!obj || _iron_class_denied(obj)) {
		return false;
	}
	for (int i = 0; iron_denied_classes[i]; i++) {
		if (p_name == iron_denied_classes[i]) {
			return false;
		}
	}
	if (p_name == "PanoramaServer") {
		return true;
	}
	PackedStringArray allowed = GLOBAL_GET("panorama/scripting/allowed_singletons");
	return allowed.has(p_name);
}

// Freeing the view (or a node above it) while its script runs would free the JS runtime under the caller.
static bool _iron_frees_view(Object *p_object, const String &p_method, PanoramaView *p_view) {
	if (p_method != "free") {
		return false;
	}
	if (p_object == p_view) {
		return true;
	}
	Node *n = Object::cast_to<Node>(p_object);
	return n && p_view && n->is_ancestor_of(p_view);
}

class PanoramaJSCallable : public CallableCustom {
public:
	PanoramaScriptHostData *host = nullptr;
	PanoramaScriptContext *context = nullptr;
	JSValue fn = JS_UNDEFINED;
	ObjectID target;
	uint32_t id = 0;

	static bool compare_equal(const CallableCustom *a, const CallableCustom *b) {
		return static_cast<const PanoramaJSCallable *>(a)->id == static_cast<const PanoramaJSCallable *>(b)->id;
	}
	static bool compare_less(const CallableCustom *a, const CallableCustom *b) {
		return static_cast<const PanoramaJSCallable *>(a)->id < static_cast<const PanoramaJSCallable *>(b)->id;
	}
	virtual uint32_t hash() const override { return id; }
	virtual String get_as_text() const override { return "PanoramaJSCallable"; }
	virtual CompareEqualFunc get_compare_equal_func() const override { return compare_equal; }
	virtual CompareLessFunc get_compare_less_func() const override { return compare_less; }
	virtual ObjectID get_object() const override { return target; }
	virtual bool is_valid() const override { return context && !context->dead; }
	virtual void call(const Variant **p_arguments, int p_argcount, Variant &r_return_value, Callable::CallError &r_call_error) const override {
		r_call_error.error = Callable::CallError::CALL_OK;
		if (!context || context->dead) {
			return;
		}
		Array args;
		for (int i = 0; i < p_argcount; i++) {
			args.push_back(*p_arguments[i]);
		}
		PanoramaScriptHostScope scope(host);
		r_return_value = host->call_function(context, fn, args, "signal callback");
	}
	virtual ~PanoramaJSCallable() {
		// _destroy_context frees fn and clears context first, so this only runs while the JSContext exists.
		if (context && context->ctx) {
			JS_FreeValue(context->ctx, fn);
		}
	}
};

static JSValue _native(JSContext *ctx, JSValueConst this_val, int argc, JSValueConst *argv, int magic) {
	PanoramaScriptHostData *host = _host(ctx);
	PanoramaView *view = host->get_view();
	PanoramaScriptContext *c = _ctx(ctx);
	if (!c || !c->ctx) {
		// A job left over from a destroyed context.
		return JS_UNDEFINED;
	}
	auto arg_str = [&](int i) -> String { return i < argc ? _js_string(ctx, argv[i]) : String(); };
	switch (magic) {
		case NF_SELECT: {
			String sel = arg_str(0).strip_edges();
			PanoramaPanelData *from = view->get_panel_data(c->context_panel);
			if (sel.begins_with("#") && !sel.contains(" ") && !sel.contains(".") && !sel.contains(">")) {
				String id = sel.substr(1);
				PanoramaPanelData *p = from ? view->find_panel_data(id, from) : nullptr;
				return _wrap_panel(ctx, p ? p : view->find_panel_data(id));
			}
			LocalVector<PanoramaPanelData *> found;
			String err;
			view->query_data(sel, nullptr, found, &err);
			if (!err.is_empty()) {
				return JS_ThrowSyntaxError(ctx, "%s", err.utf8().get_data());
			}
			return found.is_empty() ? JS_NULL : _wrap_panel(ctx, found[0]);
		}
		case NF_MSG: {
			int64_t level = 0;
			if (argc > 0) {
				JS_ToInt64(ctx, &level, argv[0]);
			}
			String text = arg_str(1);
			if (level == 0) {
				print_line("[Panorama] " + text);
			} else {
				view->report_error(text, c->file, 0, true);
			}
			return JS_UNDEFINED;
		}
		case NF_CONTEXT_PANEL:
			return _wrap_panel(ctx, view->get_panel_data(c->context_panel));
		case NF_CREATE_PANEL: {
			String type = arg_str(0);
			PanoramaPanelData *parent = argc > 1 ? _arg_panel(ctx, argv[1]) : nullptr;
			if (!parent) {
				return JS_ThrowTypeError(ctx, "$.CreatePanel: invalid parent panel");
			}
			PanoramaPanelData *p = view->create_panel_data(type, parent, arg_str(2));
			if (argc > 3 && JS_IsObject(argv[3])) {
				Dictionary props = _to_variant(ctx, argv[3]);
				for (const KeyValue<Variant, Variant> &kv : props) {
					view->panel_set_attribute(p, kv.key, kv.value);
				}
			}
			return _wrap_panel(ctx, p);
		}
		case NF_SCHEDULE: {
			double seconds = 0.0;
			if (argc > 0) {
				JS_ToFloat64(ctx, &seconds, argv[0]);
			}
			if (argc < 2 || !JS_IsFunction(ctx, argv[1])) {
				return JS_ThrowTypeError(ctx, "$.Schedule expects (seconds, function)");
			}
			return JS_NewInt64(ctx, host->schedule(c, MAX(0.0, seconds), argv[1]));
		}
		case NF_CANCEL_SCHEDULED: {
			int64_t h = 0;
			if (argc > 0) {
				JS_ToInt64(ctx, &h, argv[0]);
			}
			host->cancel_scheduled(int(h));
			return JS_UNDEFINED;
		}
		case NF_REGISTER_EVENT_HANDLER: {
			PanoramaPanelData *p = argc > 1 ? _arg_panel(ctx, argv[1]) : nullptr;
			if (!p || argc < 3 || !JS_IsFunction(ctx, argv[2])) {
				return JS_ThrowTypeError(ctx, "$.RegisterEventHandler expects (event, panel, function)");
			}
			return JS_NewInt64(ctx, host->register_handler(c, arg_str(0), p->uid, argv[2], false));
		}
		case NF_REGISTER_UNHANDLED:
			if (argc < 2 || !JS_IsFunction(ctx, argv[1])) {
				return JS_ThrowTypeError(ctx, "$.RegisterForUnhandledEvent expects (event, function)");
			}
			return JS_NewInt64(ctx, host->register_handler(c, arg_str(0), 0, argv[1], true));
		case NF_UNREGISTER_UNHANDLED: {
			int64_t h = 0;
			if (argc > 1) {
				JS_ToInt64(ctx, &h, argv[1]);
			}
			host->unregister_unhandled(arg_str(0), int(h));
			return JS_UNDEFINED;
		}
		case NF_DISPATCH_EVENT: {
			String event = arg_str(0);
			PanoramaPanelData *p = argc > 1 && !JS_IsNull(argv[1]) && !JS_IsUndefined(argv[1]) ? _arg_panel(ctx, argv[1]) : nullptr;
			Array args = argc > 2 ? Array(_to_variant(ctx, argv[2])) : Array();
			return JS_NewBool(ctx, view->dispatch_event_internal(event, p, args));
		}
		case NF_LOCALIZE: {
			String token = arg_str(0);
			PanoramaPanelData *p = argc > 1 && JS_IsObject(argv[1]) ? _arg_panel(ctx, argv[1]) : nullptr;
			PanoramaPanelData tmp;
			tmp.text_source = token;
			tmp.parent = p;
			return _js_new_string(ctx, view->panel_get_display_text(&tmp));
		}
		case NF_LANGUAGE:
			return _js_new_string(ctx, TranslationServer::get_singleton()->get_locale());
		case NF_SEND_TO_SERVER:
			view->emit_js_event(arg_str(0), argc > 1 ? _to_variant(ctx, argv[1]) : Variant());
			return JS_UNDEFINED;
		case NF_SET_GAME_DISPATCHER:
			JS_FreeValue(ctx, c->game_dispatch);
			c->game_dispatch = argc > 0 ? JS_DupValue(ctx, argv[0]) : JS_UNDEFINED;
			return JS_UNDEFINED;
		case NF_SET_IRON_WRAPPER:
			JS_FreeValue(ctx, c->iron_wrap);
			c->iron_wrap = argc > 0 ? JS_DupValue(ctx, argv[0]) : JS_UNDEFINED;
			return JS_UNDEFINED;
		case NF_IRON_SINGLETON: {
			String name = arg_str(0);
			if (!_iron_singleton_allowed(name)) {
				return JS_ThrowReferenceError(ctx, "Iron.singleton: '%s' is not an engine singleton scripts may use (see panorama/scripting/allowed_singletons)", name.utf8().get_data());
			}
			return _wrap_object(ctx, Engine::get_singleton()->get_singleton_object(name));
		}
		case NF_IRON_NODE: {
			String path = arg_str(0);
			Node *node = view->is_inside_tree() ? view->get_node_or_null(NodePath(path)) : nullptr;
			if (!node) {
				return JS_NULL;
			}
			return _wrap_object(ctx, node);
		}
		case NF_IRON_GET:
		case NF_IRON_SET:
		case NF_IRON_CALL: {
			Object *obj = _iron_object(c, arg_str(0));
			if (!obj) {
				return JS_ThrowReferenceError(ctx, "Iron: the object no longer exists");
			}
			String name = arg_str(1);
			if (_iron_class_denied(obj)) {
				return JS_ThrowTypeError(ctx, "Iron: scripts may not use %s", String(obj->get_class()).utf8().get_data());
			}
			if (magic == NF_IRON_SET && name == "script") {
				return JS_ThrowTypeError(ctx, "Iron: scripts may not replace an object's script");
			}
			if (magic == NF_IRON_CALL) {
				if (_iron_frees_view(obj, name, view)) {
					return JS_ThrowTypeError(ctx, "Iron: a layout script cannot free its own PanoramaView; use queue_free");
				}
				for (int i = 0; iron_denied_methods[i]; i++) {
					if (name == iron_denied_methods[i]) {
						return JS_ThrowTypeError(ctx, "Iron: scripts may not call '%s'", name.utf8().get_data());
					}
				}
			}
			if (magic == NF_IRON_GET) {
				bool valid = false;
				Variant v = obj->get(name, &valid);
				if (!valid) {
					return JS_ThrowReferenceError(ctx, "Iron: %s has no property '%s'", String(obj->get_class()).utf8().get_data(), name.utf8().get_data());
				}
				return _to_js(ctx, v);
			}
			if (magic == NF_IRON_SET) {
				bool valid = false;
				obj->set(name, argc > 2 ? _to_variant(ctx, argv[2]) : Variant(), &valid);
				if (!valid) {
					return JS_ThrowReferenceError(ctx, "Iron: cannot set '%s' on %s", name.utf8().get_data(), String(obj->get_class()).utf8().get_data());
				}
				return JS_UNDEFINED;
			}
			Array args = argc > 2 ? Array(_to_variant(ctx, argv[2])) : Array();
			Vector<Variant> values;
			for (int i = 0; i < args.size(); i++) {
				values.push_back(args[i]);
			}
			LocalVector<const Variant *> ptrs;
			for (int i = 0; i < values.size(); i++) {
				ptrs.push_back(&values[i]);
			}
			Callable::CallError ce;
			Variant r = obj->callp(name, ptrs.ptr(), ptrs.size(), ce);
			if (ce.error != Callable::CallError::CALL_OK) {
				String err = Variant::get_call_error_text(obj, name, ptrs.ptr(), ptrs.size(), ce);
				return JS_ThrowTypeError(ctx, "Iron: %s", err.utf8().get_data());
			}
			return _to_js(ctx, r);
		}
		case NF_IRON_CONNECT: {
			String path = arg_str(0);
			String signal = arg_str(1);
			if (argc < 3 || !JS_IsFunction(ctx, argv[2])) {
				return JS_ThrowTypeError(ctx, "Iron.connect expects (nodePath, signal, function)");
			}
			Object *obj = nullptr;
			if (argc > 0 && JS_IsObject(argv[0])) {
				Variant o = _to_variant(ctx, argv[0]);
				obj = o.get_validated_object();
			} else if (view->is_inside_tree()) {
				obj = view->get_node_or_null(NodePath(path));
			}
			if (!obj && _iron_singleton_allowed(path)) {
				obj = Engine::get_singleton()->get_singleton_object(path);
			}
			if (!obj) {
				return JS_ThrowReferenceError(ctx, "Iron.connect: '%s' not found", path.utf8().get_data());
			}
			if (!obj->has_signal(signal)) {
				return JS_ThrowReferenceError(ctx, "Iron.connect: %s has no signal '%s'", String(obj->get_class()).utf8().get_data(), signal.utf8().get_data());
			}
			static uint32_t next_id = 1;
			PanoramaJSCallable *cc = memnew(PanoramaJSCallable);
			cc->host = host;
			cc->context = c;
			cc->fn = JS_DupValue(ctx, argv[2]);
			cc->target = view->get_instance_id();
			cc->id = next_id++;
			Callable callable(cc);
			obj->connect(signal, callable);
			PanoramaScriptContext::Connection conn;
			conn.object = obj->get_instance_id();
			conn.signal = signal;
			conn.callable = callable;
			c->connections.push_back(conn);
			return JS_UNDEFINED;
		}
		case NF_PANEL_BY_UID: {
			double uid = 0.0;
			if (argc > 0) {
				JS_ToFloat64(ctx, &uid, argv[0]);
			}
			return _wrap_panel(ctx, view->get_panel_data(uint64_t(uid)));
		}
		case NF_FOCUSED:
			return _wrap_panel(ctx, view->get_panel_data(view->get_focus_uid()));
		case NF_POINTER_TARGET:
			return _wrap_panel(ctx, view->get_panel_data(view->get_pointer_target_uid()));
		case NF_CREATE_ELEMENT: {
			PanoramaPanelData *parent = argc > 1 ? _arg_panel(ctx, argv[1]) : nullptr;
			if (!parent) {
				return JS_ThrowTypeError(ctx, "createElement: invalid parent panel");
			}
			Vector<Pair<String, String>> attrs;
			if (argc > 2 && JS_IsObject(argv[2])) {
				Dictionary d = _to_variant(ctx, argv[2]);
				for (const KeyValue<Variant, Variant> &kv : d) {
					attrs.push_back(Pair<String, String>(String(kv.key), String(kv.value)));
				}
			}
			PanoramaPanelData *created = view->panel_create_element(arg_str(0), attrs, parent);
			return _wrap_panel(ctx, created);
		}
		case NF_IRON_RELEASE: {
			// Called by the prelude's FinalizationRegistry once a wrapper is garbage.
			uint64_t key = _parse_handle(arg_str(0));
			PanoramaScriptContext::IronRef *r = c->iron_refs.getptr(key);
			if (r && --r->count <= 0) {
				c->iron_keys.erase(r->id);
				c->iron_refs.erase(key);
			}
			return JS_UNDEFINED;
		}
	}
	return JS_UNDEFINED;
}

static const char *prelude_js = R"JS(
(function (N) {
	'use strict';
	const g = globalThis;
	const $ = function (selector) { return N.select(String(selector)); };
	const join = (args) => args.map((a) => (typeof a === 'object' && a !== null && !(a instanceof Error)) ? (() => { try { return JSON.stringify(a); } catch (e) { return String(a); } })() : String(a)).join(' ');
	$.Msg = (...args) => N.msg(0, join(args));
	$.Warning = (...args) => N.msg(1, join(args));
	$.GetContextPanel = () => N.contextPanel();
	$.CreatePanel = (type, parent, id, props) => N.createPanel(String(type), parent, id == null ? '' : String(id), props || null);
	$.CreatePanelWithProperties = $.CreatePanel;
	$.Schedule = (seconds, fn) => N.schedule(Number(seconds), fn);
	$.CancelScheduled = (handle) => N.cancelScheduled(handle);
	$.RegisterEventHandler = (event, panel, fn) => N.registerEventHandler(String(event), panel, fn);
	$.RegisterForUnhandledEvent = (event, fn) => N.registerUnhandled(String(event), fn);
	$.UnregisterForUnhandledEvent = (event, handle) => N.unregisterUnhandled(String(event), handle);
	$.DispatchEvent = (event, panel, ...args) => N.dispatchEvent(String(event), panel === undefined ? null : panel, args);
	$.DispatchEventAsync = (delay, event, panel, ...args) => N.schedule(Number(delay), () => N.dispatchEvent(String(event), panel === undefined ? null : panel, args));
	$.Each = (collection, fn) => {
		if (collection == null) return;
		if (Array.isArray(collection)) { collection.forEach((v, i) => fn(v, i)); return; }
		for (const k of Object.keys(collection)) fn(collection[k], k);
	};
	$.Localize = (token, panel) => N.localize(String(token), panel || null);
	$.Language = () => N.language();
	g.$ = $;

	const subscriptions = new Map();
	let nextSubscription = 1;
	g.GameEvents = {
		Subscribe(name, fn) { const h = nextSubscription++; subscriptions.set(h, { name: String(name), fn }); return h; },
		Unsubscribe(handle) { subscriptions.delete(handle); },
		SendCustomGameEventToServer(name, data) { N.sendToServer(String(name), data === undefined ? null : data); },
		SendEventClientSide(name, data) { for (const [, s] of subscriptions) if (s.name === name) s.fn(data); },
	};
	N.setGameEventDispatcher((name, data) => {
		for (const [, s] of Array.from(subscriptions)) if (s.name === name) s.fn(data);
	});

	// Each wrapper holds one reference on its engine object; the registry drops it once the wrapper is garbage.
	const ironRegistry = typeof FinalizationRegistry === 'function' ? new FinalizationRegistry((h) => N.ironRelease(h)) : null;
	const wrap = (handle, className) => {
		const o = Object.freeze({
			__iron_handle: handle,
			className,
			get(property) { return N.ironGet(handle, String(property)); },
			set(property, value) { N.ironSet(handle, String(property), value); },
			call(method, ...args) { return N.ironCall(handle, String(method), args); },
			toString() { return '[Iron ' + className + ']'; },
		});
		if (ironRegistry) ironRegistry.register(o, handle);
		return o;
	};
	N.setIronWrapper(wrap);
	g.Iron = {
		singleton: (name) => N.ironSingleton(String(name)),
		node: (path) => N.ironNode(String(path)),
		connect: (target, signal, fn) => N.ironConnect(typeof target === 'string' ? target : target, String(signal), fn),
	};

	const P = N.panelProto;
	Object.defineProperty(P, 'style', {
		configurable: true,
		get() {
			const self = this;
			return new Proxy({}, {
				set(t, k, v) { self.__setStyle(String(k), v == null ? '' : String(v)); return true; },
				get(t, k) { return typeof k === 'string' ? self.__getStyle(k) : undefined; },
			});
		},
	});
	P.SetDialogVariableFloat = function (name, value) { this.SetDialogVariable(name, Number(value)); };
	P.SetDialogVariableLocString = function (name, token) { this.SetDialogVariable(name, $.Localize(token, this)); };
	P.SetPanelSelected = function (selected) { this.checked = !!selected; };
	g.Panel = P;
})
)JS";

// ---------------------------------------------------------------------------
// Host
// ---------------------------------------------------------------------------

void PanoramaScriptHostData::_ensure_runtime() {
	if (rt) {
		return;
	}
	rt = JS_NewRuntime();
	if (!rt) {
		return;
	}
	JS_SetRuntimeOpaque(rt, this);
	JS_SetMemoryLimit(rt, 256 * 1024 * 1024);
	JS_SetMaxStackSize(rt, 1024 * 1024);
	JS_SetInterruptHandler(rt, _interrupt_handler, this);
	JS_NewClassID(rt, &panel_class_id);
	if (!JS_IsRegisteredClass(rt, panel_class_id)) {
		JSClassDef def = {};
		def.class_name = "Panel";
		def.finalizer = _panel_finalizer;
		JS_NewClass(rt, panel_class_id, &def);
	}
}

void PanoramaScriptHostData::_begin_call() {
	if (call_depth++ == 0) {
		deadline = OS::get_singleton()->get_ticks_usec() + PANORAMA_SCRIPT_TIMEOUT_USEC;
	}
}

void PanoramaScriptHostData::_end_call() {
	if (--call_depth == 0) {
		deadline = 0;
	}
}

void PanoramaScriptHostData::_report_exception(PanoramaScriptContext *p_context, const String &p_default_file, const String &p_what) {
	String message, file;
	int line = 0;
	_exception_info(p_context->ctx, message, file, line);
	if (file.is_empty() || file == "<input>") {
		file = p_default_file;
	}
	if (message.contains("interrupted")) {
		message = "Script timed out (more than 5 seconds): " + message;
	}
	view->report_error(p_what.is_empty() ? message : p_what + ": " + message, file, line);
}

PanoramaScriptContext *PanoramaScriptHostData::create_context(PanoramaPanelData *p_context_panel, const String &p_file) {
	_ensure_runtime();
	JSContext *ctx = rt ? JS_NewContext(rt) : nullptr;
	if (!ctx) {
		return nullptr;
	}
	PanoramaScriptContext *c = memnew(PanoramaScriptContext);
	c->ctx = ctx;
	c->context_panel = p_context_panel ? p_context_panel->uid : 0;
	c->file = p_file;
	JS_SetContextOpaque(c->ctx, c);
	contexts.push_back(c);

	// Panel prototype.
	JSValue proto = JS_NewObject(ctx);
	for (int i = 0; i < PM_COUNT; i++) {
		JS_SetPropertyStr(ctx, proto, panel_methods[i].name, JS_NewCFunctionMagic(ctx, _panel_method, panel_methods[i].name, panel_methods[i].args, JS_CFUNC_generic_magic, i));
	}
	for (int i = 0; i < PP_COUNT; i++) {
		JSValue getter = JS_NewCFunctionMagic(ctx, _panel_get, panel_properties[i].name, 0, JS_CFUNC_generic_magic, i);
		JSValue setter = JS_NewCFunctionMagic(ctx, _panel_set, panel_properties[i].name, 1, JS_CFUNC_generic_magic, i);
		JSAtom atom = JS_NewAtom(ctx, panel_properties[i].name);
		JS_DefinePropertyGetSet(ctx, proto, atom, getter, setter, JS_PROP_CONFIGURABLE | JS_PROP_ENUMERABLE);
		JS_FreeAtom(ctx, atom);
	}
	c->panel_proto = JS_DupValue(ctx, proto);
	JS_SetClassProto(ctx, panel_class_id, proto);

	JSValue native = JS_NewObject(ctx);
	for (int i = 0; i < NF_COUNT; i++) {
		JS_SetPropertyStr(ctx, native, native_names[i], JS_NewCFunctionMagic(ctx, _native, native_names[i], 3, JS_CFUNC_generic_magic, i));
	}
	JS_SetPropertyStr(ctx, native, "panelProto", JS_DupValue(ctx, c->panel_proto));
	JSValue fn = JS_Eval(ctx, prelude_js, strlen(prelude_js), "<panorama prelude>", JS_EVAL_TYPE_GLOBAL);
	if (JS_IsException(fn)) {
		_report_exception(c, "<panorama prelude>", "Internal prelude error");
	} else {
		_begin_call();
		JSValue r = JS_Call(ctx, fn, JS_UNDEFINED, 1, &native);
		_end_call();
		if (JS_IsException(r)) {
			_report_exception(c, "<panorama prelude>", "Internal prelude error");
		}
		JS_FreeValue(ctx, r);
	}
	JS_FreeValue(ctx, fn);
	if (p_context_panel && p_context_panel->document.is_valid() && p_context_panel->document->is_html) {
		// HTML layouts get the DOM layer (document, element APIs, timers) on top of the Panorama API.
		String dom = panorama_get_dom_prelude();
		CharString dom_utf8 = dom.utf8();
		JSValue dom_fn = JS_Eval(ctx, dom_utf8.get_data(), dom_utf8.length(), "<panorama dom>", JS_EVAL_TYPE_GLOBAL);
		if (JS_IsException(dom_fn)) {
			_report_exception(c, "<panorama dom>", "Internal DOM prelude error");
		} else {
			_begin_call();
			JSValue r = JS_Call(ctx, dom_fn, JS_UNDEFINED, 1, &native);
			_end_call();
			if (JS_IsException(r)) {
				_report_exception(c, "<panorama dom>", "Internal DOM prelude error");
			}
			JS_FreeValue(ctx, r);
		}
		JS_FreeValue(ctx, dom_fn);
	}
	JS_FreeValue(ctx, native);
	return c;
}

PanoramaScriptContext *PanoramaScriptHostData::get_default_context() {
	for (PanoramaScriptContext *c : contexts) {
		if (!c->dead) {
			return c;
		}
	}
	return nullptr;
}

bool PanoramaScriptHostData::run_source(PanoramaScriptContext *p_context, const String &p_source, const String &p_file, int p_first_line) {
	PanoramaScriptHostScope scope(this);
	bool ok = false;
	_eval(p_context, p_source, p_file, p_first_line, &ok);
	return ok;
}

Variant PanoramaScriptHostData::eval(PanoramaScriptContext *p_context, const String &p_source, const String &p_file, bool *r_ok) {
	PanoramaScriptHostScope scope(this);
	return _eval(p_context, p_source, p_file, 1, r_ok);
}

Variant PanoramaScriptHostData::_eval(PanoramaScriptContext *c, const String &p_source, const String &p_file, int p_first_line, bool *r_ok) {
	if (r_ok) {
		*r_ok = false;
	}
	if (!c || c->dead || !c->ctx) {
		return Variant();
	}
	String source = p_first_line > 1 ? String("\n").repeat(p_first_line - 1) + p_source : p_source;
	CharString utf8 = source.utf8();
	CharString file = p_file.utf8();
	_begin_call();
	JSValue r = JS_Eval(c->ctx, utf8.get_data(), utf8.length(), file.get_data(), JS_EVAL_TYPE_GLOBAL);
	_end_call();
	Variant result;
	if (JS_IsException(r)) {
		_report_exception(c, p_file, String());
	} else {
		result = _to_variant(c->ctx, r);
		if (r_ok) {
			*r_ok = true;
		}
	}
	JS_FreeValue(c->ctx, r);
	_run_jobs();
	return result;
}

void PanoramaScriptHostData::_run_jobs() {
	if (!rt) {
		return;
	}
	for (int i = 0; i < 1000; i++) {
		JSContext *job_ctx = nullptr;
		_begin_call();
		int r = JS_ExecutePendingJob(rt, &job_ctx);
		_end_call();
		if (r <= 0) {
			if (r < 0 && job_ctx) {
				PanoramaScriptContext *c = _ctx(job_ctx);
				if (c) {
					_report_exception(c, c->file, "Unhandled promise job error");
				}
			}
			if (r == 0) {
				break;
			}
		}
	}
}

Variant PanoramaScriptHostData::call_function(PanoramaScriptContext *c, JSValue p_fn, const Array &p_args, const String &p_what) {
	if (!c || c->dead || !c->ctx || !JS_IsFunction(c->ctx, p_fn)) {
		return Variant();
	}
	JSContext *ctx = c->ctx;
	LocalVector<JSValue> args;
	for (int i = 0; i < p_args.size(); i++) {
		args.push_back(_to_js(ctx, p_args[i]));
	}
	JSValue fn = JS_DupValue(ctx, p_fn);
	_begin_call();
	JSValue r = JS_Call(ctx, fn, JS_UNDEFINED, int(args.size()), args.ptr());
	_end_call();
	JS_FreeValue(ctx, fn);
	for (JSValue &a : args) {
		JS_FreeValue(ctx, a);
	}
	Variant result;
	if (JS_IsException(r)) {
		_report_exception(c, c->file, p_what);
		result = Variant();
	} else {
		result = _to_variant(ctx, r);
		if (result.get_type() == Variant::NIL && !JS_IsUndefined(r) && !JS_IsNull(r)) {
			result = true;
		}
	}
	JS_FreeValue(ctx, r);
	_run_jobs();
	return result;
}

void PanoramaScriptHostData::set_panel_function(uint64_t p_uid, const String &p_event, JSContext *p_ctx, JSValueConst p_fn) {
	if (!_ctx(p_ctx)) {
		return;
	}
	HashMap<String, PanoramaFnRef> &fns = panel_fns[p_uid];
	PanoramaFnRef *existing = fns.getptr(p_event);
	if (existing) {
		if (existing->ctx && existing->ctx->ctx) {
			JS_FreeValue(existing->ctx->ctx, existing->fn);
		}
		fns.erase(p_event);
	}
	if (JS_IsFunction(p_ctx, p_fn)) {
		PanoramaFnRef ref;
		ref.fn = JS_DupValue(p_ctx, p_fn);
		ref.ctx = _ctx(p_ctx);
		fns[p_event] = ref;
	}
}

int PanoramaScriptHostData::schedule(PanoramaScriptContext *c, double p_seconds, JSValueConst p_fn) {
	PanoramaScriptHostData::Scheduled s;
	s.handle = next_handle++;
	s.time = view->get_time() + p_seconds;
	s.fn = JS_DupValue(c->ctx, p_fn);
	s.ctx = c;
	scheduled.push_back(s);
	return s.handle;
}

void PanoramaScriptHostData::cancel_scheduled(int p_handle) {
	for (uint32_t i = 0; i < scheduled.size(); i++) {
		if (scheduled[i].handle == p_handle) {
			PanoramaScriptHostData::Scheduled s = scheduled[i];
			scheduled.remove_at(i);
			if (s.ctx && s.ctx->ctx) {
				JS_FreeValue(s.ctx->ctx, s.fn);
			}
			return;
		}
	}
}

void PanoramaScriptHostData::schedule_delete(uint64_t p_uid, double p_delay) {
	PanoramaScriptHostData::Scheduled s;
	s.handle = next_handle++;
	s.time = view->get_time() + MAX(0.0, p_delay);
	s.fn = JS_UNDEFINED;
	s.ctx = nullptr;
	pending_deletes.push_back(Pair<double, uint64_t>(s.time, p_uid));
}

int PanoramaScriptHostData::register_handler(PanoramaScriptContext *c, const String &p_event, uint64_t p_panel, JSValueConst p_fn, bool p_unhandled) {
	PanoramaScriptHostData::Registered r;
	r.handle = next_handle++;
	r.event = p_event;
	r.panel = p_panel;
	r.fn = JS_DupValue(c->ctx, p_fn);
	r.ctx = c;
	(p_unhandled ? unhandled : registered).push_back(r);
	return r.handle;
}

void PanoramaScriptHostData::unregister_unhandled(const String &p_event, int p_handle) {
	for (uint32_t i = 0; i < unhandled.size(); i++) {
		PanoramaScriptHostData::Registered &r = unhandled[i];
		if (r.handle == p_handle && (p_event.is_empty() || r.event == p_event)) {
			if (r.ctx && r.ctx->ctx) {
				JS_FreeValue(r.ctx->ctx, r.fn);
			}
			unhandled.remove_at(i);
			return;
		}
	}
}

bool PanoramaScriptHostData::has_panel_event(const PanoramaPanelData *p_panel, const String &p_event) const {
	if (!p_panel) {
		return false;
	}
	if (p_panel->event_sources.has(p_event)) {
		return true;
	}
	const HashMap<String, PanoramaFnRef> *fns = panel_fns.getptr(p_panel->uid);
	return fns && fns->has(p_event);
}

bool PanoramaScriptHostData::run_panel_event(PanoramaPanelData *p_panel, const String &p_event, const Array &p_args) {
	if (!p_panel) {
		return false;
	}
	PanoramaScriptHostScope scope(this);
	uint64_t uid = p_panel->uid;
	bool handled = false;
	const String *source = p_panel->event_sources.getptr(p_event);
	if (source && !source->strip_edges().is_empty()) {
		PanoramaScriptContext *c = p_panel->script_context;
		if (!c) {
			PanoramaPanelData *cp = view->get_context_panel(p_panel);
			c = cp ? cp->script_context : nullptr;
		}
		if (!c) {
			c = get_default_context();
		}
		if (c && !c->dead) {
			String file = c->file;
			String code = *source;
			bool ok = false;
			_eval(c, code, file, 1, &ok);
			handled = true;
			if (!ok) {
				view->report_error(vformat("in %s handler of panel '%s'", p_event, p_panel->id), file, 0, true);
			}
		}
	}
	if (!view->get_panel_data(uid)) {
		return handled;
	}
	HashMap<String, PanoramaFnRef> *fns = panel_fns.getptr(uid);
	if (fns) {
		PanoramaFnRef *ref = fns->getptr(p_event);
		if (ref && ref->ctx && !ref->ctx->dead) {
			JSValue fn = JS_DupValue(ref->ctx->ctx, ref->fn);
			PanoramaScriptContext *c = ref->ctx;
			call_function(c, fn, p_args, p_event);
			if (c->ctx) {
				JS_FreeValue(c->ctx, fn);
			}
			handled = true;
		}
	}
	return handled;
}

bool PanoramaScriptHostData::has_registered_handler(const String &p_event, const PanoramaPanelData *p_panel) const {
	for (const PanoramaScriptHostData::Registered &r : registered) {
		if (r.panel == p_panel->uid && r.event == p_event) {
			return true;
		}
	}
	return false;
}

bool PanoramaScriptHostData::has_registered_event(const String &p_event) const {
	for (const PanoramaScriptHostData::Registered &r : registered) {
		if (r.event == p_event && r.ctx && !r.ctx->dead) {
			return true;
		}
	}
	return false;
}

bool PanoramaScriptHostData::dispatch_registered(const String &p_event, PanoramaPanelData *p_panel, const Array &p_args, bool *r_stopped) {
	// Bubble from the panel to the root; a handler returning true stops propagation.
	// Handlers may delete panels (p_panel included), unregister other handlers or kill their own
	// context, so every match owns a reference to its function and p_panel is never read again.
	PanoramaScriptHostScope scope(this);
	LocalVector<uint64_t> chain;
	for (PanoramaPanelData *a = p_panel; a; a = a->parent) {
		chain.push_back(a->uid);
	}
	const uint64_t src_uid = chain.is_empty() ? 0 : chain[0];
	bool any = false;
	for (uint64_t uid : chain) {
		PanoramaPanelData *a = view->get_panel_data(uid);
		if (!a) {
			break;
		}
		LocalVector<PanoramaScriptHostData::Registered> matches;
		for (const PanoramaScriptHostData::Registered &r : registered) {
			if (r.panel == uid && r.event == p_event && r.ctx && !r.ctx->dead) {
				PanoramaScriptHostData::Registered m = r;
				m.fn = JS_DupValue(r.ctx->ctx, r.fn);
				matches.push_back(m);
			}
		}
		bool stop = false;
		for (PanoramaScriptHostData::Registered &r : matches) {
			PanoramaScriptContext *c = r.ctx;
			if (!stop && !c->dead && _has_handle(registered, r.handle)) {
				// Array copies share storage: never add the default argument to the caller's array.
				Array args = p_args.duplicate();
				if (args.is_empty()) {
					// The source panel's id, then its uid (for the DOM layer, whose elements may have no id).
					PanoramaPanelData *src = view->get_panel_data(src_uid);
					args.push_back(src ? src->id : String());
					args.push_back(int64_t(src_uid));
				}
				Variant result = call_function(c, r.fn, args, p_event + " handler");
				any = true;
				stop = result.get_type() == Variant::BOOL && bool(result);
			}
			if (c->ctx) {
				JS_FreeValue(c->ctx, r.fn);
			}
		}
		if (stop) {
			if (r_stopped) {
				*r_stopped = true;
			}
			return true;
		}
	}
	return any;
}

bool PanoramaScriptHostData::_has_handle(const LocalVector<Registered> &p_list, int p_handle) {
	for (const PanoramaScriptHostData::Registered &r : p_list) {
		if (r.handle == p_handle) {
			return true;
		}
	}
	return false;
}

bool PanoramaScriptHostData::dispatch_unhandled(const String &p_event, const Array &p_args) {
	PanoramaScriptHostScope scope(this);
	LocalVector<PanoramaScriptHostData::Registered> matches;
	for (const PanoramaScriptHostData::Registered &r : unhandled) {
		if (r.event == p_event && r.ctx && !r.ctx->dead) {
			PanoramaScriptHostData::Registered m = r;
			m.fn = JS_DupValue(r.ctx->ctx, r.fn);
			matches.push_back(m);
		}
	}
	for (PanoramaScriptHostData::Registered &r : matches) {
		PanoramaScriptContext *c = r.ctx;
		if (!c->dead && _has_handle(unhandled, r.handle)) {
			call_function(c, r.fn, p_args, p_event + " handler");
		}
		if (c->ctx) {
			JS_FreeValue(c->ctx, r.fn);
		}
	}
	return !matches.is_empty();
}

void PanoramaScriptHostData::deliver_game_event(const String &p_name, const Variant &p_data) {
	PanoramaScriptHostScope scope(this);
	LocalVector<PanoramaScriptContext *> list(contexts);
	for (PanoramaScriptContext *c : list) {
		if (c->dead || !c->ctx || !JS_IsFunction(c->ctx, c->game_dispatch)) {
			continue;
		}
		Array args;
		args.push_back(p_name);
		args.push_back(p_data);
		JSValue fn = JS_DupValue(c->ctx, c->game_dispatch);
		call_function(c, fn, args, "GameEvents '" + p_name + "' listener");
		if (c->ctx) {
			JS_FreeValue(c->ctx, fn);
		}
	}
}

void PanoramaScriptHostData::process(double p_time) {
	PanoramaScriptHostScope scope(this);
	now = p_time;
	// Due callbacks; callbacks may schedule more, which run on a later frame.
	LocalVector<PanoramaScriptHostData::Scheduled> due;
	for (int i = int(scheduled.size()) - 1; i >= 0; i--) {
		if (scheduled[i].time <= p_time) {
			due.push_back(scheduled[i]);
			scheduled.remove_at(i);
		}
	}
	for (int i = int(due.size()) - 1; i >= 0; i--) {
		PanoramaScriptHostData::Scheduled &s = due[i];
		// Contexts are only destroyed when this scope ends, so s.ctx stays valid; free the function
		// even when its context died earlier in this loop or during its own call.
		if (s.ctx && s.ctx->ctx) {
			if (!s.ctx->dead) {
				call_function(s.ctx, s.fn, Array(), "$.Schedule callback");
			}
			if (s.ctx->ctx) {
				JS_FreeValue(s.ctx->ctx, s.fn);
			}
		}
	}
	for (int i = int(pending_deletes.size()) - 1; i >= 0; i--) {
		if (i < int(pending_deletes.size()) && pending_deletes[i].first <= p_time) {
			uint64_t uid = pending_deletes[i].second;
			pending_deletes.remove_at(i);
			view->delete_panel_data(view->get_panel_data(uid));
		}
	}
}

void PanoramaScriptHostData::_destroy_context(PanoramaScriptContext *c) {
	JSContext *ctx = c->ctx;
	c->dead = true;
	// Release the signal callbacks' functions while ctx is valid: a function keeps its realm alive, so
	// leaving them to the Callable's destructor would leak the whole context.
	for (const PanoramaScriptContext::Connection &conn : c->connections) {
		PanoramaJSCallable *cc = static_cast<PanoramaJSCallable *>(conn.callable.get_custom());
		if (cc) {
			JS_FreeValue(ctx, cc->fn);
			cc->fn = JS_UNDEFINED;
			cc->context = nullptr;
		}
	}
	for (const PanoramaScriptContext::Connection &conn : c->connections) {
		Object *obj = ObjectDB::get_instance(conn.object);
		if (obj && obj->is_connected(conn.signal, conn.callable)) {
			obj->disconnect(conn.signal, conn.callable);
		}
	}
	c->connections.clear();
	// Free every JS value that belongs to this context.
	for (int i = int(scheduled.size()) - 1; i >= 0; i--) {
		if (scheduled[i].ctx == c) {
			JS_FreeValue(ctx, scheduled[i].fn);
			scheduled.remove_at(i);
		}
	}
	for (LocalVector<PanoramaScriptHostData::Registered> *list : { &registered, &unhandled }) {
		for (int i = int(list->size()) - 1; i >= 0; i--) {
			if ((*list)[i].ctx == c) {
				JS_FreeValue(ctx, (*list)[i].fn);
				list->remove_at(i);
			}
		}
	}
	for (KeyValue<uint64_t, HashMap<String, PanoramaFnRef>> &E : panel_fns) {
		LocalVector<String> remove;
		for (KeyValue<String, PanoramaFnRef> &F : E.value) {
			if (F.value.ctx == c) {
				JS_FreeValue(ctx, F.value.fn);
				remove.push_back(F.key);
			}
		}
		for (const String &k : remove) {
			E.value.erase(k);
		}
	}
	for (KeyValue<uint64_t, JSValue> &E : c->wrappers) {
		JS_FreeValue(ctx, E.value);
	}
	c->wrappers.clear();
	JS_FreeValue(ctx, c->game_dispatch);
	JS_FreeValue(ctx, c->iron_wrap);
	JS_FreeValue(ctx, c->panel_proto);
	c->game_dispatch = JS_UNDEFINED;
	c->iron_wrap = JS_UNDEFINED;
	c->panel_proto = JS_UNDEFINED;
	c->iron_refs.clear();
	c->iron_keys.clear();
	// Panels may still reference this context; clear those pointers.
	for (KeyValue<uint64_t, PanoramaPanelData *> &E : view->panels) {
		if (E.value->script_context == c) {
			E.value->script_context = nullptr;
		}
	}
	// Jobs still queued for this realm (promise reactions, finalizers) must not reach a freed context.
	JS_SetContextOpaque(ctx, nullptr);
	JS_FreeContext(ctx);
	c->ctx = nullptr;
}

void PanoramaScriptHostData::_collect_dead_contexts() {
	if (call_depth > 0 || scope_depth > 0) {
		return;
	}
	for (int i = int(contexts.size()) - 1; i >= 0; i--) {
		PanoramaScriptContext *c = contexts[i];
		if (c->dead && c->ctx) {
			_destroy_context(c);
		}
		if (c->dead && !c->ctx) {
			contexts.remove_at(i);
			memdelete(c);
		}
	}
}

void PanoramaScriptHostData::panel_deleted(uint64_t p_uid) {
	if (!rt) {
		return;
	}
	HashMap<String, PanoramaFnRef> *fns = panel_fns.getptr(p_uid);
	if (fns) {
		for (KeyValue<String, PanoramaFnRef> &F : *fns) {
			if (F.value.ctx && F.value.ctx->ctx) {
				JS_FreeValue(F.value.ctx->ctx, F.value.fn);
			}
		}
		panel_fns.erase(p_uid);
	}
	for (int i = int(registered.size()) - 1; i >= 0; i--) {
		PanoramaScriptHostData::Registered &r = registered[i];
		if (r.panel == p_uid) {
			if (r.ctx && r.ctx->ctx) {
				JS_FreeValue(r.ctx->ctx, r.fn);
			}
			registered.remove_at(i);
		}
	}
	for (PanoramaScriptContext *c : contexts) {
		if (!c->ctx) {
			continue;
		}
		JSValue *w = c->wrappers.getptr(p_uid);
		if (w) {
			// The JS object stays alive while scripts hold it, but IsValid() now returns false.
			JS_FreeValue(c->ctx, *w);
			c->wrappers.erase(p_uid);
		}
		if (c->context_panel == p_uid) {
			c->dead = true; // Destroyed once no script is running.
		}
	}
	_collect_dead_contexts();
}

bool PanoramaScriptHostData::owns_context(const PanoramaScriptContext *p_context, uint64_t p_uid) const {
	if (!p_context || p_uid == 0) {
		return false;
	}
	for (const PanoramaScriptContext *c : contexts) {
		if (c == p_context) {
			return c->context_panel == p_uid;
		}
	}
	return false;
}

void PanoramaScriptHostData::release_panel_context(uint64_t p_uid) {
	for (PanoramaScriptContext *c : contexts) {
		if (c->context_panel == p_uid) {
			c->dead = true;
		}
	}
	_collect_dead_contexts();
}

void PanoramaScriptHostData::clear(bool p_force) {
	for (PanoramaScriptContext *c : contexts) {
		c->dead = true;
	}
	pending_deletes.clear();
	if (!p_force && (call_depth > 0 || scope_depth > 0)) {
		// A script (or a host call) is still on the stack: its context must outlive it. Dead contexts
		// never run again and are destroyed when the outermost call returns.
		return;
	}
	int depth = call_depth;
	call_depth = 0;
	for (PanoramaScriptContext *c : contexts) {
		if (c->ctx) {
			_destroy_context(c);
		}
	}
	call_depth = depth;
	for (PanoramaScriptContext *c : contexts) {
		memdelete(c);
	}
	contexts.clear();
	if (rt && depth == 0) {
		JS_RunGC(rt);
	}
}

PanoramaScriptHost::PanoramaScriptHost(PanoramaView *p_view) {
	view = p_view;
	data = memnew(PanoramaScriptHostData);
	data->view = p_view;
}

PanoramaScriptHost::~PanoramaScriptHost() {
	ERR_FAIL_COND_MSG(data->call_depth > 0, "PanoramaView freed while one of its scripts was running; the JS runtime is leaked.");
	data->clear(true);
	if (data->rt) {
		JS_FreeRuntime(data->rt);
		data->rt = nullptr;
	}
	memdelete(data);
}

PanoramaScriptContext *PanoramaScriptHost::create_context(PanoramaPanelData *p_context_panel, const String &p_file) {
	return data->create_context(p_context_panel, p_file);
}
bool PanoramaScriptHost::run_source(PanoramaScriptContext *p_context, const String &p_source, const String &p_file, int p_first_line) {
	return data->run_source(p_context, p_source, p_file, p_first_line);
}
Variant PanoramaScriptHost::eval(PanoramaScriptContext *p_context, const String &p_source, const String &p_file, bool *r_ok) {
	return data->eval(p_context, p_source, p_file, r_ok);
}
bool PanoramaScriptHost::has_panel_event(const PanoramaPanelData *p_panel, const String &p_event) const {
	return data->has_panel_event(p_panel, p_event);
}
bool PanoramaScriptHost::run_panel_event(PanoramaPanelData *p_panel, const String &p_event, const Array &p_args) {
	return data->run_panel_event(p_panel, p_event, p_args);
}
bool PanoramaScriptHost::dispatch_registered(const String &p_event, PanoramaPanelData *p_panel, const Array &p_args, bool *r_stopped) {
	return data->dispatch_registered(p_event, p_panel, p_args, r_stopped);
}
bool PanoramaScriptHost::has_registered_event(const String &p_event) const {
	return data->has_registered_event(p_event);
}
bool PanoramaScriptHost::has_registered_handler(const String &p_event, const PanoramaPanelData *p_panel) const {
	return data->has_registered_handler(p_event, p_panel);
}
bool PanoramaScriptHost::dispatch_unhandled(const String &p_event, const Array &p_args) {
	return data->dispatch_unhandled(p_event, p_args);
}
void PanoramaScriptHost::deliver_game_event(const String &p_name, const Variant &p_data) {
	data->deliver_game_event(p_name, p_data);
}
void PanoramaScriptHost::process(double p_time) {
	data->process(p_time);
}
void PanoramaScriptHost::panel_deleted(uint64_t p_uid) {
	data->panel_deleted(p_uid);
}
PanoramaScriptContext *PanoramaScriptHost::get_default_context() {
	return data->get_default_context();
}
void PanoramaScriptHost::clear() {
	data->clear();
}
bool PanoramaScriptHost::owns_context(const PanoramaScriptContext *p_context, uint64_t p_uid) const {
	return data->owns_context(p_context, p_uid);
}
void PanoramaScriptHost::release_panel_context(uint64_t p_uid) {
	data->release_panel_context(p_uid);
}
void PanoramaScriptHost::begin_scope() {
	data->scope_depth++;
}
void PanoramaScriptHost::end_scope() {
	if (--data->scope_depth == 0) {
		data->_collect_dead_contexts();
	}
}
int PanoramaScriptHost::get_context_count() const {
	int n = 0;
	for (const PanoramaScriptContext *c : data->contexts) {
		n += c->dead ? 0 : 1;
	}
	return n;
}
int PanoramaScriptHost::get_iron_reference_count() const {
	int n = 0;
	for (const PanoramaScriptContext *c : data->contexts) {
		n += c->iron_refs.size();
	}
	return n;
}

bool PanoramaScriptHost::compile_check(const String &p_source, const String &p_file, int p_first_line, PanoramaDiagnostics &r_diagnostics) {
	JSRuntime *rt = JS_NewRuntime();
	if (rt) {
		JS_SetMemoryLimit(rt, 64 * 1024 * 1024);
	}
	JSContext *ctx = rt ? JS_NewContext(rt) : nullptr;
	if (!ctx) {
		if (rt) {
			JS_FreeRuntime(rt);
		}
		r_diagnostics.push_back({ p_file, p_first_line, "Could not initialize QuickJS for script validation." });
		return false;
	}
	String source = p_first_line > 1 ? String("\n").repeat(p_first_line - 1) + p_source : p_source;
	CharString utf8 = source.utf8();
	CharString file = p_file.utf8();
	JSValue r = JS_Eval(ctx, utf8.get_data(), utf8.length(), file.get_data(), JS_EVAL_TYPE_GLOBAL | JS_EVAL_FLAG_COMPILE_ONLY);
	bool ok = true;
	if (JS_IsException(r)) {
		ok = false;
		PanoramaDiagnostic d;
		d.file = p_file;
		String f;
		_exception_info(ctx, d.message, f, d.line);
		if (!f.is_empty() && f != "<input>") {
			d.file = f;
		}
		r_diagnostics.push_back(d);
	}
	JS_FreeValue(ctx, r);
	JS_FreeContext(ctx);
	JS_FreeRuntime(rt);
	return ok;
}

Dictionary PanoramaScriptHost::get_api_description() {
	Dictionary api;
	Dictionary globals;
	auto fn = [](const char *sig, const char *desc) {
		Dictionary d;
		d["signature"] = sig;
		d["description"] = desc;
		return d;
	};
	Dictionary dollar;
	dollar["$"] = fn("$(selector) -> Panel|null", "Finds a panel: '#id' searches the context layout first, any other CSS selector returns the first match.");
	dollar["Msg"] = fn("$.Msg(...args)", "Prints to the engine output.");
	dollar["Warning"] = fn("$.Warning(...args)", "Reports a warning (get_errors, script_error is not emitted).");
	dollar["GetContextPanel"] = fn("$.GetContextPanel() -> Panel", "The panel that loaded the layout file whose script is running.");
	dollar["CreatePanel"] = fn("$.CreatePanel(type, parent, id, props?) -> Panel", "Creates a panel; props are XML attributes (class, text, style, src, on*...).");
	dollar["Schedule"] = fn("$.Schedule(seconds, fn) -> handle", "Runs fn after a delay (on the main thread).");
	dollar["CancelScheduled"] = fn("$.CancelScheduled(handle)", "Cancels a scheduled callback.");
	dollar["RegisterEventHandler"] = fn("$.RegisterEventHandler(event, panelOrId, fn) -> handle", "Listens for an event dispatched to a panel or its descendants (events bubble; return true to stop).");
	dollar["RegisterForUnhandledEvent"] = fn("$.RegisterForUnhandledEvent(event, fn) -> handle", "Listens for events that no panel handler consumed.");
	dollar["UnregisterForUnhandledEvent"] = fn("$.UnregisterForUnhandledEvent(event, handle)", "Removes an unhandled-event listener.");
	dollar["DispatchEvent"] = fn("$.DispatchEvent(event, panelOrId, ...args) -> bool", "Dispatches an event. Built-ins: AddStyle, RemoveStyle, ToggleStyle, SetPanelSelected, SetPanelEnabled, Activated, SetInputFocus, DropInputFocus, ScrollToTop, ScrollToBottom, PlaySoundEffect; names starting with 'on' run that panel event.");
	dollar["DispatchEventAsync"] = fn("$.DispatchEventAsync(delay, event, panelOrId, ...args)", "Dispatches after a delay.");
	dollar["Each"] = fn("$.Each(collection, fn(value, key))", "Iterates arrays and objects.");
	dollar["Localize"] = fn("$.Localize(token, panel?) -> string", "Translates '#token' via TranslationServer and substitutes {s:var}/{d:var} from panel dialog variables.");
	dollar["Language"] = fn("$.Language() -> string", "Current locale.");
	globals["$"] = dollar;
	Dictionary ge;
	ge["Subscribe"] = fn("GameEvents.Subscribe(name, fn(data)) -> handle", "Receives PanoramaServer.broadcast_event / PanoramaView.send_event.");
	ge["Unsubscribe"] = fn("GameEvents.Unsubscribe(handle)", "Stops a subscription.");
	ge["SendCustomGameEventToServer"] = fn("GameEvents.SendCustomGameEventToServer(name, data)", "Emits the js_event signal on the view and on PanoramaServer.");
	ge["SendEventClientSide"] = fn("GameEvents.SendEventClientSide(name, data)", "Delivers to this context's subscribers.");
	globals["GameEvents"] = ge;
	Dictionary iron;
	iron["singleton"] = fn("Iron.singleton(name) -> proxy", "Engine singleton proxy: proxy.get(prop), proxy.set(prop, value), proxy.call(method, ...args). Only PanoramaServer and the singletons listed in the panorama/scripting/allowed_singletons project setting; OS, Engine, ClassDB, ProjectSettings, ResourceLoader/Saver and similar are always refused.");
	iron["node"] = fn("Iron.node(path) -> proxy|null", "Node proxy; the path is relative to the PanoramaView (absolute /root/... paths work).");
	iron["connect"] = fn("Iron.connect(nodePathOrProxy, signal, fn(...args))", "Connects an engine signal to a JS function; disconnected when the layout unloads.");
	globals["Iron"] = iron;
	api["globals"] = globals;
	Dictionary methods;
	for (int i = 0; i < PM_COUNT; i++) {
		if (panel_methods[i].name[0] == '_') {
			continue;
		}
		methods[panel_methods[i].name] = fn(panel_methods[i].signature, panel_methods[i].description);
	}
	methods["SetDialogVariableFloat"] = fn("SetDialogVariableFloat(name, value)", "Sets a numeric text variable.");
	methods["SetDialogVariableLocString"] = fn("SetDialogVariableLocString(name, token)", "Sets a localized text variable.");
	methods["SetPanelSelected"] = fn("SetPanelSelected(bool)", "Sets the :selected state.");
	api["panel_methods"] = methods;
	Dictionary props;
	for (int i = 0; i < PP_COUNT; i++) {
		Dictionary d;
		d["writable"] = panel_properties[i].writable;
		d["description"] = panel_properties[i].description;
		props[panel_properties[i].name] = d;
	}
	Dictionary style;
	style["writable"] = true;
	style["description"] = "Inline style object: panel.style.width = '100px' or panel.style.backgroundColor = '#f00'; assigning '' removes the property.";
	props["style"] = style;
	api["panel_properties"] = props;
	// The DOM layer that HTML layouts add on top.
	Dictionary dom;
	dom["document"] = fn("document", "getElementById, querySelector, querySelectorAll, getElementsByClassName, getElementsByTagName, createElement, createTextNode, createDocumentFragment, body, documentElement, activeElement, readyState, addEventListener (DOMContentLoaded, keydown, keyup, click, custom events).");
	dom["element"] = fn("element.*", "Elements are panel objects: textContent, innerText, innerHTML, id, className, classList, dataset, style (camelCase and setProperty), value, checked, disabled, hidden, getAttribute, setAttribute, removeAttribute, querySelector(All), matches, closest, contains, parentElement, children, appendChild, append, prepend, insertBefore, removeChild, replaceChildren, remove, cloneNode, focus, blur, click, getBoundingClientRect, addEventListener, removeEventListener, dispatchEvent.");
	dom["events"] = fn("addEventListener(type, fn, options)", "click, dblclick, contextmenu, input, change, mouseover, mouseout, mouseenter, mouseleave, focus, blur, keydown, keyup (event.key, event.code, event.target, preventDefault(), stopPropagation()), and custom events (Event, CustomEvent).");
	dom["timers"] = fn("setTimeout, clearTimeout, setInterval, clearInterval, requestAnimationFrame, cancelAnimationFrame, queueMicrotask", "Driven by the view's process.");
	dom["globals"] = fn("window, console, performance, navigator, getComputedStyle", "console.log prints to the engine output; console.warn reports a warning.");
	api["dom"] = dom;
	PackedStringArray events;
	for (const char *e : { "onactivate", "onmouseactivate", "onmouseover", "onmouseout", "onfocus", "onblur", "oncancel", "oncontextmenu", "ondblclick", "ontextentrychange", "oninputsubmit", "onvaluechanged", "onselect", "ondeselect" }) {
		events.push_back(e);
	}
	api["panel_events"] = events;
	api["runtime"] = vformat("QuickJS-ng %s (ES2023); one context per layout file with scripts; main thread; 5 s time limit per call", JS_GetVersion());
	return api;
}
