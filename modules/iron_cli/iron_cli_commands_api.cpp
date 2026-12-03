/**************************************************************************/
/* iron_cli_commands_api.cpp                                              */
/**************************************************************************/
/*                         This file is part of:                          */
/*                             GODOT ENGINE                               */
/*                        https://godotengine.org                         */
/**************************************************************************/
/* Copyright (c) 2014-present Godot Engine contributors (see AUTHORS.md). */
/* Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.                  */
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

// Iron CLI: class reflection, the class reference, generic API calls and `exec` (the analog of Unity's -executeMethod).

#include "iron_cli.h"
#include "iron_cli_util.h"

#include "core/config/engine.h"
#include "core/config/project_settings.h"
#include "core/doc_data.h"
#include "core/io/dir_access.h"
#include "core/io/file_access.h"
#include "core/io/json.h"
#include "core/io/resource_loader.h"
#include "core/object/class_db.h"
#include "core/object/method_bind.h"
#include "core/object/ref_counted.h"
#include "core/object/script_language.h"
#include "core/os/os.h"
#include "editor/doc/doc_tools.h"
#include "scene/main/node.h"
#include "scene/main/scene_tree.h"
#include "scene/main/window.h"

#include "modules/modules_enabled.gen.h" // For mcp, mono.

#ifdef MODULE_MCP_ENABLED
#include "modules/mcp/mcp_tools.h"
#endif

#ifdef MODULE_MONO_ENABLED
#include "modules/mono/mono_gd/gd_mono.h"
#endif

using namespace IronCLIArgs;

namespace {

// ---------------------------------------------------------------------------- class

String _type_string(const PropertyInfo &p_info) {
	if (p_info.type == Variant::NIL) {
		return (p_info.usage & PROPERTY_USAGE_NIL_IS_VARIANT) ? "Variant" : "void";
	}
	if (p_info.type == Variant::OBJECT && !p_info.class_name.is_empty()) {
		return p_info.class_name;
	}
	if (p_info.type == Variant::INT && (p_info.usage & (PROPERTY_USAGE_CLASS_IS_ENUM | PROPERTY_USAGE_CLASS_IS_BITFIELD)) && !p_info.class_name.is_empty()) {
		return p_info.class_name;
	}
	if (p_info.type == Variant::ARRAY && p_info.hint == PROPERTY_HINT_ARRAY_TYPE) {
		return "Array[" + p_info.hint_string + "]";
	}
	return Variant::get_type_name(p_info.type);
}

Dictionary _method_entry(const StringName &p_class, const MethodInfo &p_mi) {
	Dictionary m;
	m["name"] = String(p_mi.name);
	Array args;
	const MethodBind *bind = ClassDB::get_method(p_class, p_mi.name);
	int defaults_start = p_mi.arguments.size() - p_mi.default_arguments.size();
	for (int i = 0; i < p_mi.arguments.size(); i++) {
		Dictionary a;
		a["name"] = p_mi.arguments[i].name;
		a["type"] = _type_string(p_mi.arguments[i]);
		if (i >= defaults_start) {
			a["default"] = IronCLI::to_json(p_mi.default_arguments[i - defaults_start]);
		}
		args.push_back(a);
	}
	m["arguments"] = args;
	m["return"] = _type_string(p_mi.return_val);
	Array flags;
	if (p_mi.flags & METHOD_FLAG_STATIC) {
		flags.push_back("static");
	}
	if (p_mi.flags & METHOD_FLAG_CONST) {
		flags.push_back("const");
	}
	if (p_mi.flags & METHOD_FLAG_VIRTUAL) {
		flags.push_back("virtual");
	}
	if (p_mi.flags & METHOD_FLAG_VARARG) {
		flags.push_back("vararg");
	}
	m["flags"] = flags;
	(void)bind;
	return m;
}

void cmd_class_list(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	String inherits = str(p_inv, "inherits");
	if (!inherits.is_empty() && !ClassDB::class_exists(inherits)) {
		r.fail("not_found", "Unknown class: " + inherits);
		return;
	}
	String filter = str(p_inv, "filter").to_lower();
	bool instantiable = boolean(p_inv, "instantiable");
	String api = str(p_inv, "api", "all");
	LocalVector<StringName> classes;
	ClassDB::get_class_list(classes);
	Vector<String> names;
	for (const StringName &c : classes) {
		if (!ClassDB::is_class_exposed(c)) {
			continue;
		}
		if (!inherits.is_empty() && !(ClassDB::is_parent_class(c, inherits) && (c != StringName(inherits) || boolean(p_inv, "include-self")))) {
			continue;
		}
		if (!filter.is_empty() && !String(c).to_lower().contains(filter)) {
			continue;
		}
		if (instantiable && !ClassDB::can_instantiate(c)) {
			continue;
		}
		if (api != "all") {
			ClassDB::APIType t = ClassDB::get_api_type(c);
			bool editor = t == ClassDB::API_EDITOR || t == ClassDB::API_EDITOR_EXTENSION;
			if ((api == "editor") != editor) {
				continue;
			}
		}
		names.push_back(c);
	}
	names.sort();
	const int total = names.size();
	const int offset = CLAMP((int)integer(p_inv, "offset", 0), 0, total);
	const int limit = (int)integer(p_inv, "limit", 0);
	Vector<String> page;
	for (int i = offset; i < total && (limit <= 0 || page.size() < limit); i++) {
		page.push_back(names[i]);
	}
	Dictionary out;
	out["count"] = total;
	out["offset"] = offset;
	out["truncated"] = offset + page.size() < total;
	if (offset + page.size() < total) {
		out["next_offset"] = offset + page.size();
	}
	out["classes"] = Variant(page);
	r.result = out;
}

void cmd_class_info(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	String name = str(p_inv, "class");
	if (!ClassDB::class_exists(name)) {
		Dictionary d;
		Array similar;
		LocalVector<StringName> classes;
		ClassDB::get_class_list(classes);
		for (const StringName &c : classes) {
			if (String(c).to_lower().contains(name.to_lower()) && similar.size() < 20) {
				similar.push_back(String(c));
			}
		}
		d["similar"] = similar;
		r.fail("not_found", "Unknown class: " + name, d);
		return;
	}
	bool inherited = boolean(p_inv, "inherited");
	Dictionary info;
	info["name"] = name;
	info["parent"] = String(ClassDB::get_parent_class(name));
	Array chain;
	for (StringName c = ClassDB::get_parent_class(name); c != StringName(); c = ClassDB::get_parent_class(c)) {
		chain.push_back(String(c));
	}
	info["inheritance"] = chain;
	ClassDB::APIType api = ClassDB::get_api_type(name);
	info["api"] = api == ClassDB::API_EDITOR ? "editor" : (api == ClassDB::API_EXTENSION || api == ClassDB::API_EDITOR_EXTENSION ? "extension" : "core");
	info["instantiable"] = ClassDB::can_instantiate(name);
	info["singleton"] = Engine::get_singleton()->has_singleton(name);
	List<MethodInfo> methods;
	ClassDB::get_method_list(name, &methods, !inherited);
	Array marr;
	for (const MethodInfo &mi : methods) {
		if (String(mi.name).begins_with("_") && !(mi.flags & METHOD_FLAG_VIRTUAL)) {
			continue;
		}
		marr.push_back(_method_entry(name, mi));
	}
	info["methods"] = marr;
	List<PropertyInfo> props;
	ClassDB::get_property_list(name, &props, !inherited);
	Array parr;
	for (const PropertyInfo &pi : props) {
		if (pi.usage & (PROPERTY_USAGE_CATEGORY | PROPERTY_USAGE_GROUP | PROPERTY_USAGE_SUBGROUP | PROPERTY_USAGE_INTERNAL)) {
			continue;
		}
		Dictionary p;
		p["name"] = pi.name;
		p["type"] = _type_string(pi);
		p["setter"] = String(ClassDB::get_property_setter(name, pi.name));
		p["getter"] = String(ClassDB::get_property_getter(name, pi.name));
		bool valid = false;
		Variant def = ClassDB::class_get_default_property_value(name, pi.name, &valid);
		if (valid) {
			p["default"] = IronCLI::to_json(def);
		}
		if (!pi.hint_string.is_empty() && (pi.hint == PROPERTY_HINT_ENUM || pi.hint == PROPERTY_HINT_RANGE || pi.hint == PROPERTY_HINT_FLAGS || pi.hint == PROPERTY_HINT_RESOURCE_TYPE)) {
			p["hint"] = pi.hint_string;
		}
		parr.push_back(p);
	}
	info["properties"] = parr;
	List<MethodInfo> signals;
	ClassDB::get_signal_list(name, &signals, !inherited);
	Array sarr;
	for (const MethodInfo &mi : signals) {
		Dictionary s;
		s["name"] = String(mi.name);
		Array args;
		for (const PropertyInfo &a : mi.arguments) {
			Dictionary ad;
			ad["name"] = a.name;
			ad["type"] = _type_string(a);
			args.push_back(ad);
		}
		s["arguments"] = args;
		sarr.push_back(s);
	}
	info["signals"] = sarr;
	List<String> constants;
	ClassDB::get_integer_constant_list(name, &constants, !inherited);
	Dictionary cdict;
	for (const String &c : constants) {
		cdict[c] = ClassDB::get_integer_constant(name, c);
	}
	info["constants"] = cdict;
	List<StringName> enums;
	ClassDB::get_enum_list(name, &enums, !inherited);
	Dictionary edict;
	for (const StringName &e : enums) {
		List<StringName> values;
		ClassDB::get_enum_constants(name, e, &values, !inherited);
		Dictionary vals;
		for (const StringName &v : values) {
			vals[String(v)] = ClassDB::get_integer_constant(name, v);
		}
		edict[String(e)] = vals;
	}
	info["enums"] = edict;
	r.result = info;
}

// ---------------------------------------------------------------------------- doc

DocTools *doc_tools = nullptr;
String doc_source;

DocTools *_get_docs() {
	if (doc_tools) {
		return doc_tools;
	}
	doc_tools = memnew(DocTools);
	// Generating the reference instantiates every class; their start-up complaints are not the caller's problem.
	IronCLI::set_log_muted(true);
	doc_tools->generate();
	IronCLI::set_log_muted(false);
	doc_source = "generated from ClassDB (signatures and defaults)";
	// Descriptions come from the class reference embedded in the binary (doc/classes and the module and platform doc_classes).
	DocTools embedded;
	if (embedded.load_embedded() == OK) {
		doc_tools->merge_from(embedded);
		doc_source += " + descriptions from the embedded class reference";
	}
	// A folder of class reference XML overrides the embedded one, e.g. while editing it.
	String dir = OS::get_singleton()->get_environment("IRON_DOC_DIR");
	if (!dir.is_empty() && DirAccess::exists(dir)) {
		DocTools xml;
		if (xml.load_classes(dir) == OK) {
			doc_tools->merge_from(xml);
			doc_source += " + descriptions from " + dir;
		}
	}
	return doc_tools;
}

// The class reference XML indents its descriptions and wraps them in newlines. Like the editor help
// (editor_help.cpp) and the MCP get_docs tool (mcp_tools.cpp), `iron doc` removes the common indentation (code
// blocks keep their relative indentation) and the edges. Applies to every description in a ClassDoc or member dictionary.
Variant _strip_doc_text(const Variant &p_value) {
	if (p_value.get_type() == Variant::DICTIONARY) {
		Dictionary in = p_value;
		Dictionary out;
		for (const KeyValue<Variant, Variant> &kv : in) {
			const bool is_text = kv.value.get_type() == Variant::STRING && (kv.key == Variant("description") || kv.key == Variant("brief_description"));
			out[kv.key] = is_text ? Variant(String(kv.value).dedent().remove_chars("\r").strip_edges()) : _strip_doc_text(kv.value);
		}
		return out;
	}
	if (p_value.get_type() == Variant::ARRAY) {
		Array in = p_value;
		Array out;
		for (const Variant &item : in) {
			out.push_back(_strip_doc_text(item));
		}
		return out;
	}
	return p_value;
}

void cmd_doc(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	String topic = str(p_inv, "topic");
	String cls = topic.get_slicec('.', 0);
	String member = topic.contains_char('.') ? topic.substr(cls.length() + 1) : String();
	if (!ClassDB::class_exists(cls) && cls != "@GlobalScope" && Variant::get_type_by_name(cls) == Variant::NIL) {
		r.fail("not_found", "Unknown class: " + cls);
		return;
	}
	DocTools *docs = _get_docs();
	const DocData::ClassDoc *cd = docs->class_list.getptr(cls);
	if (!cd) {
		r.fail("not_found", "No documentation entry for " + cls);
		return;
	}
	Dictionary out;
	out["source"] = doc_source;
	out["descriptions_available"] = !cd->brief_description.is_empty() || !cd->description.is_empty();
	if (member.is_empty()) {
		Dictionary d = DocData::ClassDoc::to_dict(*cd);
		if (boolean(p_inv, "brief")) {
			d.erase("methods");
			d.erase("properties");
			d.erase("constants");
			d.erase("signals");
			d.erase("theme_properties");
			d.erase("operators");
			d.erase("constructors");
		}
		out["class"] = _strip_doc_text(d);
		r.result = out;
		return;
	}
	Array matches;
	auto add = [&](const String &p_kind, const Dictionary &p_dict) {
		Dictionary m = p_dict;
		m["kind"] = p_kind;
		matches.push_back(m);
	};
	for (const DocData::MethodDoc &m : cd->methods) {
		if (m.name == member) {
			add("method", DocData::MethodDoc::to_dict(m));
		}
	}
	for (const DocData::PropertyDoc &p : cd->properties) {
		if (p.name == member) {
			add("property", DocData::PropertyDoc::to_dict(p));
		}
	}
	for (const DocData::MethodDoc &s : cd->signals) {
		if (s.name == member) {
			add("signal", DocData::MethodDoc::to_dict(s));
		}
	}
	for (const DocData::ConstantDoc &c : cd->constants) {
		if (c.name == member || c.enumeration == member) {
			add("constant", DocData::ConstantDoc::to_dict(c));
		}
	}
	for (const DocData::ThemeItemDoc &t : cd->theme_properties) {
		if (t.name == member) {
			add("theme_item", DocData::ThemeItemDoc::to_dict(t));
		}
	}
	if (matches.is_empty()) {
		r.fail("not_found", vformat("%s has no member '%s'", cls, member));
		return;
	}
	out["class"] = cls;
	out["member"] = member;
	out["matches"] = _strip_doc_text(matches);
	r.result = out;
}

// ---------------------------------------------------------------------------- api (MCP engine_api)

// Godot literals in CLI arguments ("Vector3(1, 2, 3)") become MCP $native values.
Variant _api_value(const Variant &p_value) {
	if (p_value.get_type() == Variant::ARRAY) {
		Array in = p_value;
		Array out;
		for (int i = 0; i < in.size(); i++) {
			out.push_back(_api_value(in[i]));
		}
		return out;
	}
	if (p_value.get_type() == Variant::STRING) {
		Variant parsed = IronCLI::parse_value_text(p_value);
		if (parsed.get_type() > Variant::STRING && parsed.get_type() != Variant::DICTIONARY && parsed.get_type() != Variant::ARRAY) {
			Dictionary d;
			d["$native"] = JSON::from_native(parsed);
			return d;
		}
		return p_value;
	}
	if (p_value.get_type() > Variant::STRING && p_value.get_type() != Variant::DICTIONARY && p_value.get_type() != Variant::ARRAY) {
		Dictionary d;
		d["$native"] = JSON::from_native(p_value);
		return d;
	}
	return p_value;
}

// Maps the machine-readable error code of an engine_api failure to a CLI error code (see MCPTools::ToolResult).
String _api_error_code(const String &p_code) {
	if (p_code.is_empty()) {
		return "failed";
	}
	if (p_code == "unknown_action") {
		return "usage";
	}
	if (p_code == "denied" || p_code == "limit") {
		return "failed";
	}
	return IronCLI::get_error_codes().has(p_code) ? p_code : String("failed");
}

void _engine_api(const Dictionary &p_args, IronCLI::Result &r) {
#ifdef MODULE_MCP_ENABLED
	const bool game = String(p_args.get("context", "editor")) == "game";
	if (game && !IronCLIGame::connect(r)) {
		return;
	}
	// `step` pumps the main loop of this process, which the CLI owns between commands.
	MCPTools::set_frame_pump_enabled(IronCLI::is_main_loop_active());
	MCPTools::ToolResult tr = IronCLI::get_mcp_tools()->execute_tool("engine_api", p_args);
	if (game) {
		IronCLIGame::disconnect();
	}
	if (!tr.success) {
		r.fail(_api_error_code(tr.error_code), tr.error_message);
		return;
	}
	String text;
	for (int i = 0; i < tr.content.size(); i++) {
		text += String(Dictionary(tr.content[i]).get("text", ""));
	}
	JSON json;
	if (json.parse(text) == OK) {
		r.result = json.get_data();
		// JSON numbers parse as floats; a bare integer result (e.g. an int property) stays an integer.
		const String trimmed = text.strip_edges();
		if (r.result.get_type() == Variant::FLOAT && trimmed.is_valid_int()) {
			r.result = trimmed.to_int();
		}
		// Values the MCP tool keeps as handles carry their native form; present them like every other CLI value.
		if (r.result.get_type() == Variant::DICTIONARY) {
			Dictionary d = r.result;
			if (d.has("$handle") && d.get("native", Variant()).get_type() == Variant::DICTIONARY) {
				Dictionary native = d["native"];
				Dictionary out;
				out["$type"] = native.get("type", d.get("type", ""));
				if (native.has("args")) {
					out["arguments"] = native["args"];
				}
				out["$handle"] = d["$handle"];
				r.result = out;
			}
		}
	} else {
		r.result = text;
	}
#else
	r.fail("unavailable", "The api commands use the MCP module (engine_api), which is not compiled in");
#endif
}

// --context and --timeout, shared by every api command.
void _api_common(const IronCLI::Invocation &p_inv, Dictionary &r_args) {
	const String context = str(p_inv, "context", "editor");
	if (context == "game") {
		r_args["context"] = "game";
	}
	if (has(p_inv, "timeout")) {
		r_args["timeout"] = number(p_inv, "timeout");
	}
}

String _api_target(const String &p_target) {
	return p_target;
}

void cmd_api_call(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	String target = str(p_inv, "target");
	String method = str(p_inv, "method");
	Variant raw_args = p_inv.args.get("args", Array());
	Array args;
	if (raw_args.get_type() == Variant::ARRAY) {
		args = raw_args;
	} else if (raw_args.get_type() != Variant::NIL) {
		args.push_back(raw_args);
	}
	Dictionary a;
	bool is_handle = target.begins_with("value:") || target.begins_with("node:") || target.begins_with("autoload:") || target.begins_with("res://") || target.begins_with("user://");
	bool singleton = Engine::get_singleton()->has_singleton(target) || target == "SceneTree" || target == "EditorInterface";
	if (target.begins_with("class:")) {
		target = target.substr(6);
		singleton = false;
		is_handle = false;
	}
	if (!is_handle && !singleton && ClassDB::class_exists(target)) {
		const MethodBind *mb = ClassDB::get_method(target, method);
		if (!mb) {
			r.fail("not_found", vformat("%s has no method '%s'", target, method));
			return;
		}
		if (!mb->is_static()) {
			r.fail("invalid_value", vformat("%s.%s is not static; call it on a singleton or on a handle from `api create`", target, method));
			return;
		}
		a["action"] = "static_call";
		a["class"] = target;
	} else {
		if (!is_handle && !singleton) {
			r.fail("not_found", "Unknown target '" + target + "': use an engine singleton (see `api singletons`), SceneTree, a class for static methods, node:/root/Path, autoload:Name, a res:// resource or a value:N handle");
			return;
		}
		a["action"] = "call";
		a["target"] = _api_target(target);
	}
	a["method"] = method;
	a["arguments"] = _api_value(args);
	_api_common(p_inv, a);
	_engine_api(a, r);
}

void cmd_api_get(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	Dictionary a;
	a["action"] = "get";
	a["target"] = _api_target(str(p_inv, "target"));
	a["property"] = str(p_inv, "property");
	_api_common(p_inv, a);
	_engine_api(a, r);
}

void cmd_api_set(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	Dictionary a;
	a["action"] = "set";
	a["target"] = _api_target(str(p_inv, "target"));
	a["property"] = str(p_inv, "property");
	a["value"] = _api_value(p_inv.args.get("value", Variant()));
	_api_common(p_inv, a);
	_engine_api(a, r);
}

void cmd_api_singletons(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	Dictionary a;
	a["action"] = "singletons";
	_api_common(p_inv, a);
	_engine_api(a, r);
}

void cmd_api_describe(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	Dictionary a;
	a["action"] = "describe";
	String t = str(p_inv, "target");
	if (ClassDB::class_exists(t) && !Engine::get_singleton()->has_singleton(t)) {
		a["class"] = t;
	} else {
		a["target"] = t;
	}
	if (has(p_inv, "method")) {
		a["method"] = str(p_inv, "method");
	}
	_api_common(p_inv, a);
	_engine_api(a, r);
}

void cmd_api_create(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	Dictionary a;
	a["action"] = "create";
	a["class"] = str(p_inv, "class");
	_api_common(p_inv, a);
	_engine_api(a, r);
}

void cmd_api_release(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	Dictionary a;
	a["action"] = "release";
	a["target"] = str(p_inv, "handle");
	_api_common(p_inv, a);
	_engine_api(a, r);
}

void cmd_api_step(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	Dictionary a;
	a["action"] = "step";
	a["frames"] = (int)integer(p_inv, "frames", 1);
	a["physics"] = boolean(p_inv, "physics");
	_api_common(p_inv, a);
	_engine_api(a, r);
}

void cmd_api_tree(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	Dictionary a;
	a["action"] = "tree";
	if (has(p_inv, "target")) {
		a["target"] = str(p_inv, "target");
	}
	a["depth"] = (int)integer(p_inv, "depth", 3);
	Array properties = p_inv.args.get("property", Array());
	if (!properties.is_empty()) {
		a["properties"] = properties;
	}
	_api_common(p_inv, a);
	_engine_api(a, r);
}

void cmd_api_find(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	Dictionary a;
	a["action"] = "find_nodes";
	if (has(p_inv, "target")) {
		a["target"] = str(p_inv, "target");
	}
	for (const char *key : { "class", "group", "name" }) {
		if (has(p_inv, key)) {
			a[key] = str(p_inv, key);
		}
	}
	a["limit"] = (int)integer(p_inv, "limit", 100);
	_api_common(p_inv, a);
	_engine_api(a, r);
}

// ---------------------------------------------------------------------------- exec

bool _csharp_assembly_stale() {
#ifdef MODULE_MONO_ENABLED
	if (!GDMono::get_singleton() || !IronCLI::is_project_loaded()) {
		return false;
	}
	Dictionary cs = IronCLIUtil::csharp_info();
	if (!bool(cs["enabled"]) || !bool(cs["assembly_exists"])) {
		return false;
	}
	String loaded = GDMono::get_singleton()->get_project_assembly_path();
	if (loaded.is_empty()) {
		return true; // Built after this process started.
	}
	return FileAccess::get_modified_time(cs["assembly_path"]) > GDMono::get_singleton()->get_project_assembly_modified_time();
#else
	return false;
#endif
}

void _exec_in_child(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	List<String> args = IronCLI::silent_engine_args(false);
	args.push_back("--path");
	args.push_back(IronCLI::get_project_dir());
	args.push_back("--cli");
	args.push_back("--format");
	args.push_back("json");
	args.push_back("exec");
	args.push_back("--script");
	args.push_back(str(p_inv, "script"));
	args.push_back("--method");
	args.push_back(str(p_inv, "method"));
	if (p_inv.args.has("args")) {
		args.push_back("--args");
		args.push_back(JSON::stringify(IronCLI::to_json(p_inv.args["args"]), "", false, true));
	}
	if (boolean(p_inv, "instance")) {
		args.push_back("--instance");
	}
	if (!boolean(p_inv, "in-tree", true)) {
		args.push_back("--no-in-tree");
	}
	args.push_back("--no-child");
	IronCLI::ProcessOptions po;
	po.timeout_sec = number(p_inv, "timeout", 600);
	IronCLI::ProcessResult pr = IronCLI::run_process(IronCLI::get_engine_path(), args, po);
	Variant env = IronCLIUtil::last_envelope(pr.out);
	if (env.get_type() != Variant::DICTIONARY) {
		Dictionary d = IronCLI::process_result_to_dict(pr);
		r.result = d;
		r.fail(pr.timed_out ? "timeout" : "process_failed", "The exec child produced no envelope");
		return;
	}
	Dictionary e = env;
	if (bool(e["ok"])) {
		Dictionary res = e["result"];
		res["mode"] = "child";
		r.result = res;
	} else {
		Dictionary err = e["error"];
		r.result = e.get("result", Variant());
		r.fail_exit(err["code"], err["message"], err["exit_code"], err.get("details", Variant()));
	}
}

void cmd_exec(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	String path = IronCLI::to_res_path(str(p_inv, "script"));
	String method = str(p_inv, "method");
	if (!ResourceLoader::exists(path)) {
		r.fail("not_found", "Script not found: " + path);
		return;
	}
	// A non-editor process cannot reload C# assemblies: run in a fresh child when the build changed after start-up.
	if (path.ends_with(".cs") && !boolean(p_inv, "no-child") && _csharp_assembly_stale()) {
		_exec_in_child(p_inv, r);
		return;
	}
	Ref<Script> script = ResourceLoader::load(path, "Script");
	if (script.is_null()) {
		r.fail("invalid_value", "Not a script: " + path);
		return;
	}
	if (!script->can_instantiate()) {
		Dictionary d;
		if (path.ends_with(".cs")) {
			d["csharp"] = IronCLI::is_project_loaded() ? Variant(IronCLIUtil::csharp_info()) : Variant();
			r.fail("unavailable", "The C# class for " + path + " is not loaded: build the project (`iron build`), make sure the class name matches the file name and it derives from GodotObject", d);
		} else {
			r.fail("invalid_value", "The script is not valid or cannot be instantiated: " + path);
		}
		return;
	}
	Variant raw = p_inv.args.get("args", Array());
	Array in_args = raw.get_type() == Variant::ARRAY ? Array(raw) : Array();
	if (raw.get_type() != Variant::ARRAY && raw.get_type() != Variant::NIL) {
		in_args.push_back(raw);
	}
	Vector<Variant> call_args;
	for (int i = 0; i < in_args.size(); i++) {
		String err;
		call_args.push_back(IronCLI::from_json(in_args[i], Variant::NIL, err));
		if (!err.is_empty()) {
			r.fail("invalid_value", "Argument " + itos(i) + ": " + err);
			return;
		}
	}
	Vector<const Variant *> ptrs;
	for (int i = 0; i < call_args.size(); i++) {
		ptrs.push_back(&call_args[i]);
	}

	Dictionary out;
	out["script"] = path;
	out["method"] = method;
	out["mode"] = "in_process";
	uint64_t start = OS::get_singleton()->get_ticks_usec();
	Callable::CallError ce;
	Variant ret;
	String kind;

	// Static methods first (C# static methods are callable on the script), unless --instance.
	if (!boolean(p_inv, "instance") && !ClassDB::has_method(script->get_class_name(), method)) {
		ret = script->callp(method, ptrs.ptrw(), ptrs.size(), ce);
		if (ce.error == Callable::CallError::CALL_OK) {
			kind = "static";
		} else if (ce.error != Callable::CallError::CALL_ERROR_INVALID_METHOD) {
			r.fail("call_failed", vformat("Static call failed (error %d, argument %d)", ce.error, ce.argument));
			return;
		}
	}
	if (kind.is_empty()) {
		StringName base = script->get_instance_base_type();
		if (!ClassDB::can_instantiate(base)) {
			r.fail("invalid_value", vformat("The script extends %s, which cannot be instantiated", base));
			return;
		}
		Object *obj = ClassDB::instantiate(base);
		Ref<RefCounted> keep = Object::cast_to<RefCounted>(obj);
		obj->set_script(script);
		if (!obj->get_script_instance()) {
			if (keep.is_null()) {
				memdelete(obj);
			}
			r.fail("call_failed", "Could not create an instance of " + path + " (constructor failed or abstract class)");
			return;
		}
		Node *node = Object::cast_to<Node>(obj);
		SceneTree *tree = SceneTree::get_singleton();
		bool in_tree = node && tree && boolean(p_inv, "in-tree", true);
		if (node) {
			node->set_name(path.get_file().get_basename().validate_node_name());
		}
		if (in_tree) {
			tree->get_root()->add_child(node);
		}
		ce = Callable::CallError();
		ret = obj->callp(method, ptrs.ptrw(), ptrs.size(), ce);
		if (in_tree && node->is_inside_tree()) {
			node->get_parent()->remove_child(node);
		}
		if (keep.is_null()) {
			memdelete(obj);
		}
		if (ce.error == Callable::CallError::CALL_ERROR_INVALID_METHOD) {
			Array names;
			List<MethodInfo> methods;
			script->get_script_method_list(&methods);
			for (const MethodInfo &mi : methods) {
				if (!names.has(String(mi.name))) {
					names.push_back(String(mi.name));
				}
			}
			Dictionary d;
			d["script_methods"] = names;
			r.fail("not_found", vformat("%s has no method '%s' taking %d argument(s)", path, method, ptrs.size()), d);
			return;
		}
		if (ce.error != Callable::CallError::CALL_OK) {
			r.fail("call_failed", vformat("Call failed (error %d, argument %d, expected type %s)", ce.error, ce.argument, Variant::get_type_name(Variant::Type(ce.expected))));
			return;
		}
		kind = "instance";
	}
	out["kind"] = kind;
	out["duration_ms"] = double(OS::get_singleton()->get_ticks_usec() - start) / 1000.0;
	out["return"] = IronCLI::to_json(ret);
	r.result = out;
}

} // namespace

void iron_cli_register_api_commands() {
	{
		IronCLI::CommandSpec c;
		c.name = "class list";
		c.group = "reflection";
		c.summary = "List engine classes (ClassDB), optionally filtered by base class or name.";
		c.flags.push_back(flag("inherits", IronCLI::ARG_STRING, "Only subclasses of this class."));
		c.flags.push_back(flag("include-self", IronCLI::ARG_BOOL, "With --inherits: include the base class itself."));
		c.flags.push_back(flag("filter", IronCLI::ARG_STRING, "Case-insensitive substring of the class name."));
		c.flags.push_back(flag("instantiable", IronCLI::ARG_BOOL, "Only classes that can be instantiated."));
		c.flags.push_back(choice("api", { "all", "core", "editor" }, "Core (runtime) or editor-only classes.", "all"));
		c.flags.push_back(flag("limit", IronCLI::ARG_INT, "Maximum classes returned (default 0: all of them).", 0));
		c.flags.push_back(flag("offset", IronCLI::ARG_INT, "Index of the first class returned, for paging with --limit.", 0));
		c.examples.push_back("iron class list --inherits Node3D --instantiable");
		c.examples.push_back("iron class list --limit 50 --offset 100");
		c.examples.push_back("iron class list --filter physics");
		c.output = "{count (all matches), offset, truncated, next_offset?, classes: [names]}";
		c.handler = cmd_class_list;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "class info";
		c.group = "reflection";
		c.summary = "Methods, properties (with defaults), signals, constants and enums of a class.";
		c.positionals.push_back(pos("class", IronCLI::ARG_STRING, "Class name."));
		c.flags.push_back(flag("inherited", IronCLI::ARG_BOOL, "Include inherited members."));
		c.examples.push_back("iron class info CharacterBody3D");
		c.examples.push_back("iron class info Node --inherited");
		c.output = "{name, parent, inheritance, api, instantiable, singleton, methods: [{name, arguments, return, flags}], properties: [{name, type, setter, getter, default}], signals, constants, enums}";
		c.handler = cmd_class_info;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "doc";
		c.group = "reflection";
		c.summary = "Class reference entry for a class or Class.member.";
		c.description = "Built from the engine's own ClassDB (signatures, defaults, enums). Descriptions come from the class reference embedded in the binary; IRON_DOC_DIR can point at a folder of class reference XML to override it. The first call in a process takes a few seconds (the result is cached in `iron shell`).";
		c.positionals.push_back(pos("topic", IronCLI::ARG_STRING, "Class or Class.member (method, property, signal, constant, enum or theme item)."));
		c.flags.push_back(flag("brief", IronCLI::ARG_BOOL, "Class header only (no member lists)."));
		c.examples.push_back("iron doc Node3D.position");
		c.examples.push_back("iron doc CharacterBody3D --brief");
		c.output = "{source, descriptions_available, class: {...}} or {class, member, matches: [{kind, name, ...}]}";
		c.handler = cmd_doc;
		IronCLI::add_command(c);
	}
	const String api_doc = "Generic reflection through the MCP engine_api tool: singletons, SceneTree, static class methods, nodes (node:/root/Main), autoloads (autoload:Name), resources (res://...) and session handles (value:N) returned by earlier calls. Handles live as long as the process, so use them inside `iron shell` or `iron batch`. Arguments are JSON; engine literals such as \"Vector3(1, 2, 3)\" and {\"$type\": \"Vector3\", \"arguments\": [1, 2, 3]} build typed values. `--context game` runs the call inside the game started with `iron game start` instead of in this process; failures carry the engine_api error code (not_found, invalid_value, call_failed, ...) as the CLI error code.";
	auto context_flag = []() {
		return choice("context", { "editor", "game" }, "editor (default): this process. game: the running game of `iron game start`.", "editor");
	};
	auto api_timeout_flag = []() {
		return flag("timeout", IronCLI::ARG_FLOAT, "Seconds to wait for the game to answer with --context game (default 5, at most 120).");
	};
	{
		IronCLI::CommandSpec c;
		c.name = "api call";
		c.group = "api";
		c.mcp_hidden = true;
		c.summary = "Call a method on a singleton, SceneTree, a handle, or a static class method.";
		c.description = api_doc;
		c.flags.push_back(context_flag());
		c.flags.push_back(api_timeout_flag());
		c.positionals.push_back(pos("target", IronCLI::ARG_STRING, "Singleton (e.g. ProjectSettings, OS, Engine), SceneTree, class name (static methods) or value:N handle."));
		c.positionals.push_back(pos("method", IronCLI::ARG_STRING, "Method name."));
		c.positionals.push_back(pos("args", IronCLI::ARG_JSON, "JSON array of arguments.", false, Array()));
		c.examples.push_back("iron api call Engine get_version_info");
		c.examples.push_back("iron api call ProjectSettings get_setting '[\"application/config/name\"]'");
		c.examples.push_back("iron api call OS get_name");
		c.output = "The JSON-encoded return value (objects become {\"$handle\": \"value:N\", \"class\"}).";
		c.handler = cmd_api_call;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "api get";
		c.group = "api";
		c.mcp_hidden = true;
		c.summary = "Read a property of a singleton or handle.";
		c.description = api_doc;
		c.flags.push_back(context_flag());
		c.flags.push_back(api_timeout_flag());
		c.positionals.push_back(pos("target", IronCLI::ARG_STRING, "Singleton, SceneTree or value:N handle."));
		c.positionals.push_back(pos("property", IronCLI::ARG_STRING, "Property name."));
		c.examples.push_back("iron api get Engine physics_ticks_per_second");
		c.output = "The JSON-encoded value.";
		c.handler = cmd_api_get;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "api set";
		c.group = "api";
		c.mcp_hidden = true;
		c.summary = "Set a property of a singleton or handle (in this process only).";
		c.description = api_doc;
		c.flags.push_back(context_flag());
		c.flags.push_back(api_timeout_flag());
		c.positionals.push_back(pos("target", IronCLI::ARG_STRING, "Singleton, SceneTree or value:N handle."));
		c.positionals.push_back(pos("property", IronCLI::ARG_STRING, "Property name."));
		c.positionals.push_back(pos("value", IronCLI::ARG_JSON, "Value (JSON or engine literal)."));
		c.examples.push_back("iron api set Engine time_scale 0.5");
		c.output = "true when the property was set.";
		c.handler = cmd_api_set;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "api singletons";
		c.group = "api";
		c.mcp_hidden = true;
		c.summary = "List the engine singletons reachable by `api call/get/set`.";
		c.flags.push_back(context_flag());
		c.flags.push_back(api_timeout_flag());
		c.examples.push_back("iron api singletons");
		c.output = "[names]";
		c.handler = cmd_api_singletons;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "api describe";
		c.group = "api";
		c.mcp_hidden = true;
		c.summary = "Exact bound signatures of a class, singleton or handle (MCP engine_api describe).";
		c.description = api_doc;
		c.flags.push_back(context_flag());
		c.flags.push_back(api_timeout_flag());
		c.positionals.push_back(pos("target", IronCLI::ARG_STRING, "Class, singleton or value:N handle."));
		c.flags.push_back(flag("method", IronCLI::ARG_STRING, "Only this method."));
		c.examples.push_back("iron api describe OS --method get_name");
		c.output = "{class, parent, can_instantiate, methods, properties, signals, constants}";
		c.handler = cmd_api_describe;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "api create";
		c.group = "api";
		c.mcp_hidden = true;
		c.summary = "Instantiate a class and return a session handle (use inside shell/batch).";
		c.description = api_doc;
		c.flags.push_back(context_flag());
		c.flags.push_back(api_timeout_flag());
		c.positionals.push_back(pos("class", IronCLI::ARG_STRING, "Instantiable class."));
		c.examples.push_back("iron shell  # then: {\"id\":1,\"command\":\"api create\",\"args\":{\"class\":\"Node3D\"}}");
		c.output = "{$handle, type, class}";
		c.handler = cmd_api_create;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "api release";
		c.group = "api";
		c.mcp_hidden = true;
		c.summary = "Release a session handle (frees objects created with `api create`).";
		c.description = api_doc;
		c.flags.push_back(context_flag());
		c.flags.push_back(api_timeout_flag());
		c.positionals.push_back(pos("handle", IronCLI::ARG_STRING, "value:N handle."));
		c.examples.push_back("iron api release value:1");
		c.output = "true";
		c.handler = cmd_api_release;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "api step";
		c.group = "api";
		c.mcp_hidden = true;
		c.summary = "Advance this process (or the game with --context game) by N frames so physics and scene state move on.";
		c.description = api_doc;
		c.flags.push_back(flag("frames", IronCLI::ARG_INT, "Frames to process (rendered frames, or physics ticks with --physics).", 1));
		c.flags.push_back(flag("physics", IronCLI::ARG_BOOL, "Wait for physics ticks instead of rendered frames."));
		c.flags.push_back(context_flag());
		c.flags.push_back(api_timeout_flag());
		c.examples.push_back("iron api step --frames 3");
		c.examples.push_back("iron api step --frames 10 --physics --context game");
		c.output = "{iterations, process_frames, physics_frames, quit_requested}; for the game {status, process_frames, physics_frames}";
		c.handler = cmd_api_step;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "api tree";
		c.group = "api";
		c.mcp_hidden = true;
		c.summary = "The scene tree (or a subtree) as JSON: name, class, path, children and optional properties.";
		c.description = api_doc;
		c.positionals.push_back(pos("target", IronCLI::ARG_STRING, "Start node: node:/root/Main or a value:N handle (default: the root).", false));
		c.flags.push_back(flag("depth", IronCLI::ARG_INT, "Maximum depth.", 3));
		c.flags.push_back(flag("property", IronCLI::ARG_LIST, "Also report this property of every node (repeatable)."));
		c.flags.push_back(context_flag());
		c.flags.push_back(api_timeout_flag());
		c.examples.push_back("iron api tree --depth 2 --context game");
		c.examples.push_back("iron api tree node:/root/Main --property position");
		c.output = "{name, class, path, children: [...], properties?}";
		c.handler = cmd_api_tree;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "api find";
		c.group = "api";
		c.mcp_hidden = true;
		c.summary = "Find nodes by class, group or name in the scene tree.";
		c.description = api_doc;
		c.positionals.push_back(pos("target", IronCLI::ARG_STRING, "Search below this node (node:/root/Main or a value:N handle; default: the root).", false));
		c.flags.push_back(flag("class", IronCLI::ARG_STRING, "Node class (inherited classes match)."));
		c.flags.push_back(flag("group", IronCLI::ARG_STRING, "Node group."));
		c.flags.push_back(flag("name", IronCLI::ARG_STRING, "Node name (wildcards * and ? allowed)."));
		c.flags.push_back(flag("limit", IronCLI::ARG_INT, "Maximum results.", 100));
		c.flags.push_back(context_flag());
		c.flags.push_back(api_timeout_flag());
		c.examples.push_back("iron api find --class Camera3D");
		c.examples.push_back("iron api find --group enemies --context game");
		c.output = "{count, truncated, nodes: [{name, class, path}]}";
		c.handler = cmd_api_find;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "exec";
		c.group = "api";
		c.mcp_hidden = true;
		c.summary = "Load a script, call a method on it and return the result (like Unity -executeMethod).";
		c.description = "Static methods are called on the script; otherwise the script's base class is instantiated with the script attached (Node scripts are added to the SceneTree root so GetTree() works), the method is called and the object freed. C# needs a built assembly (`iron build`); the class must derive from GodotObject and match the file name. C# static methods are found through the source-generated bridge; if one is not, use an instance method or --instance. A process cannot reload C# assemblies, so after a rebuild exec runs in a fresh child engine automatically (result.mode = \"child\").";
		c.needs_project = true;
		c.flags.push_back(flag("script", IronCLI::ARG_PATH, "Script path, e.g. res://tools/Generate.cs."));
		c.flags.push_back(flag("method", IronCLI::ARG_STRING, "Method to call."));
		c.flags.push_back(flag("args", IronCLI::ARG_JSON, "JSON array of arguments.", Array()));
		c.flags.push_back(flag("instance", IronCLI::ARG_BOOL, "Always call on a new instance (skip the static lookup)."));
		c.flags.push_back(flag("in-tree", IronCLI::ARG_BOOL, "Add Node instances to the SceneTree before the call.", true));
		c.flags.push_back(flag("no-child", IronCLI::ARG_BOOL, "Never fall back to a child process."));
		c.flags.push_back(flag("timeout", IronCLI::ARG_FLOAT, "Timeout for the child-process fallback, in seconds.", 600));
		c.flags.write[0].required = true;
		c.flags.write[1].required = true;
		c.examples.push_back("iron exec --script res://tools/Build.cs --method Run --args '[\"fast\", 3]'");
		c.examples.push_back("iron exec --script res://tools/Stats.cs --method CountNodes --args '[\"res://main.tscn\"]'");
		c.output = "{script, method, kind: static|instance, mode: in_process|child, return, duration_ms}";
		c.handler = cmd_exec;
		IronCLI::add_command(c);
	}
}
