/**************************************************************************/
/*  mcp_engine_api.cpp                                                    */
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

#include "mcp_tools.h"
#include "mcp_bridge.h"

#include "core/config/engine.h"
#include "core/config/project_settings.h"
#include "core/io/json.h"
#include "core/io/resource_loader.h"
#include "core/object/method_bind.h"
#include "core/object/script_language.h"
#include "core/os/os.h"
#include "core/os/thread.h"
#include "main/main.h"
#include "scene/main/node.h"
#include "scene/main/scene_tree.h"
#include "scene/main/window.h"
#ifdef TOOLS_ENABLED
#include "editor/editor_interface.h"
#endif

// Math types and packed arrays that `inline: true` returns as plain {"$type", "arguments"} values.
static bool _is_inline_type(Variant::Type p_type) {
	switch (p_type) {
		case Variant::VECTOR2:
		case Variant::VECTOR2I:
		case Variant::RECT2:
		case Variant::RECT2I:
		case Variant::VECTOR3:
		case Variant::VECTOR3I:
		case Variant::TRANSFORM2D:
		case Variant::VECTOR4:
		case Variant::VECTOR4I:
		case Variant::PLANE:
		case Variant::QUATERNION:
		case Variant::AABB:
		case Variant::BASIS:
		case Variant::TRANSFORM3D:
		case Variant::PROJECTION:
		case Variant::COLOR:
		case Variant::PACKED_BYTE_ARRAY:
		case Variant::PACKED_INT32_ARRAY:
		case Variant::PACKED_INT64_ARRAY:
		case Variant::PACKED_FLOAT32_ARRAY:
		case Variant::PACKED_FLOAT64_ARRAY:
		case Variant::PACKED_STRING_ARRAY:
		case Variant::PACKED_VECTOR2_ARRAY:
		case Variant::PACKED_VECTOR3_ARRAY:
		case Variant::PACKED_COLOR_ARRAY:
		case Variant::PACKED_VECTOR4_ARRAY:
			return true;
		default:
			return false;
	}
}

static bool _is_packed_type(Variant::Type p_type) {
	return p_type >= Variant::PACKED_BYTE_ARRAY && p_type <= Variant::PACKED_VECTOR4_ARRAY;
}

static const int API_INLINE_PACKED_LIMIT = 4096;

Variant MCPTools::_api_encode(const Variant &p_value, int p_depth) {
	if (p_depth > 32) {
		return "Maximum value nesting exceeded";
	}
	if (p_value.get_type() == Variant::ARRAY) {
		Array out;
		Array values = p_value;
		for (int i = 0; i < values.size(); i++) {
			out.push_back(_api_encode(values[i], p_depth + 1));
		}
		return out;
	}
	if (p_value.get_type() == Variant::DICTIONARY) {
		Dictionary out;
		Dictionary values = p_value;
		for (const Variant &key : values.get_key_list()) {
			out[String(key)] = _api_encode(values[key], p_depth + 1);
		}
		return out;
	}
	if (p_value.get_type() <= Variant::STRING) {
		return p_value;
	}
	if (p_value.get_type() == Variant::STRING_NAME || p_value.get_type() == Variant::NODE_PATH) {
		return String(p_value);
	}
	if (api_inline && _is_inline_type(p_value.get_type())) {
		Variant value = p_value;
		bool truncated = false;
		int64_t total = 0;
		if (_is_packed_type(p_value.get_type())) {
			total = value.call("size");
			if (total > API_INLINE_PACKED_LIMIT) {
				value = value.call("slice", 0, API_INLINE_PACKED_LIMIT);
				truncated = true;
			}
		}
		Dictionary native = JSON::from_native(value);
		Dictionary out;
		out["$type"] = Variant::get_type_name(p_value.get_type());
		out["arguments"] = native.get("args", Array());
		if (truncated) {
			out["truncated"] = true;
			out["size"] = total;
		}
		return out;
	}
	Dictionary out;
	if (p_value.get_type() == Variant::OBJECT && !p_value.get_validated_object()) {
		return Variant();
	}
	String handle = "value:" + uitos(api_next_handle++);
	api_handles.insert(handle, p_value);
	out["$handle"] = handle;
	out["type"] = Variant::get_type_name(p_value.get_type());
	if (Object *object = p_value.get_type() == Variant::OBJECT ? p_value.get_validated_object() : nullptr; object) {
		out["class"] = object->get_class();
	} else {
		out["native"] = JSON::from_native(p_value);
	}
	return out;
}

Variant MCPTools::_api_decode(const Variant &p_value, String &r_error, int p_depth) {
	if (p_depth > 32) {
		r_error = "Maximum value nesting exceeded";
		return Variant();
	}
	if (p_value.get_type() == Variant::ARRAY) {
		Array out;
		Array values = p_value;
		for (int i = 0; i < values.size(); i++) {
			out.push_back(_api_decode(values[i], r_error, p_depth + 1));
		}
		return out;
	}
	if (p_value.get_type() != Variant::DICTIONARY) {
		return p_value;
	}
	Dictionary value = p_value;
	if (value.has("$handle")) {
		const Variant *stored = api_handles.getptr(value["$handle"]);
		if (!stored || (stored->get_type() == Variant::OBJECT && !stored->get_validated_object())) {
			r_error = "Unknown or expired session handle";
			return Variant();
		}
		return *stored;
	}
	if (value.has("$native")) {
		return JSON::to_native(value["$native"], false);
	}
	if (value.has("$type")) {
		Variant::Type type = Variant::get_type_by_name(value["$type"]);
		if (type == Variant::NIL || type == Variant::OBJECT) {
			r_error = "Use create for objects; unknown Variant constructor";
			return Variant();
		}
		Array args = _api_decode(value.get("arguments", Array()), r_error, p_depth + 1);
		Vector<const Variant *> pointers;
		for (int i = 0; i < args.size(); i++) {
			pointers.push_back(&args[i]);
		}
		Variant result;
		Callable::CallError error;
		Variant::construct(type, result, pointers.ptrw(), pointers.size(), error);
		if (error.error != Callable::CallError::CALL_OK) {
			// Flat component lists (a Basis from 9 numbers, a PackedFloat32Array from its elements) use the JSON layout.
			Dictionary native;
			native["type"] = Variant::get_type_name(type);
			native["args"] = args;
			result = _is_inline_type(type) ? JSON::to_native(native, false) : Variant();
			if (result.get_type() == Variant::NIL) {
				r_error = "Invalid Variant constructor arguments";
			}
		}
		return result;
	}
	Dictionary out;
	for (const Variant &key : value.get_key_list()) {
		out[key] = _api_decode(value[key], r_error, p_depth + 1);
	}
	return out;
}

void MCPTools::_api_clear() {
	for (ObjectID id : api_owned_objects) {
		Object *object = ObjectDB::get_instance(id);
		if (!object || object->is_ref_counted()) {
			continue;
		}
		Node *node = Object::cast_to<Node>(object);
		if (!node || !node->get_parent()) {
			memdelete(object);
		}
	}
	api_owned_objects.clear();
	api_handles.clear();
}

static void _add_method_flags(Dictionary &r_method, const MethodInfo &p_info) {
	r_method["static"] = bool(p_info.flags & METHOD_FLAG_STATIC);
	r_method["const"] = bool(p_info.flags & METHOD_FLAG_CONST);
	r_method["virtual"] = bool(p_info.flags & METHOD_FLAG_VIRTUAL);
	r_method["vararg"] = bool(p_info.flags & METHOD_FLAG_VARARG);
}

Dictionary MCPTools::_api_describe(const String &p_class, Object *p_object, const String &p_method, bool p_inherited) {
	Dictionary info;
	info["class"] = p_class;
	info["parent"] = ClassDB::get_parent_class(p_class);
	info["can_instantiate"] = ClassDB::can_instantiate(p_class);
	info["inherited"] = p_inherited;

	Ref<Script> script;
	if (p_object) {
		script = p_object->get_script();
	}

	List<MethodInfo> methods;
	if (p_object && p_inherited) {
		p_object->get_method_list(&methods);
	} else {
		ClassDB::get_method_list(p_class, &methods, !p_inherited);
		if (script.is_valid() && !p_inherited) {
			script->get_script_method_list(&methods);
		}
	}
	Array method_list;
	for (const MethodInfo &item : methods) {
		if (p_method.is_empty() || item.name == p_method) {
			Dictionary entry = Dictionary(item);
			_add_method_flags(entry, item);
			method_list.push_back(entry);
		}
	}
	info["methods"] = method_list;

	List<PropertyInfo> properties;
	if (p_object && p_inherited) {
		p_object->get_property_list(&properties);
	} else {
		ClassDB::get_property_list(p_class, &properties, !p_inherited);
		if (script.is_valid() && !p_inherited) {
			script->get_script_property_list(&properties);
		}
	}
	Array property_list;
	for (const PropertyInfo &item : properties) {
		property_list.push_back(Dictionary(item));
	}
	info["properties"] = property_list;

	// Object targets report their own signals, which include the ones a (C#) script declares.
	List<MethodInfo> signals;
	if (p_object && p_inherited) {
		p_object->get_signal_list(&signals);
	} else {
		ClassDB::get_signal_list(p_class, &signals, !p_inherited);
		if (script.is_valid() && !p_inherited) {
			script->get_script_signal_list(&signals);
		}
	}
	Array signal_list;
	for (const MethodInfo &item : signals) {
		signal_list.push_back(Dictionary(item));
	}
	info["signals"] = signal_list;

	List<String> constants;
	ClassDB::get_integer_constant_list(p_class, &constants, !p_inherited);
	Dictionary constant_list;
	for (const String &name : constants) {
		constant_list[name] = ClassDB::get_integer_constant(p_class, name);
	}
	info["constants"] = constant_list;

	List<StringName> enum_names;
	ClassDB::get_enum_list(p_class, &enum_names, !p_inherited);
	Dictionary enums;
	for (const StringName &enum_name : enum_names) {
		List<StringName> enum_constants;
		ClassDB::get_enum_constants(p_class, enum_name, &enum_constants, !p_inherited);
		Dictionary values;
		for (const StringName &constant : enum_constants) {
			values[constant] = ClassDB::get_integer_constant(p_class, constant);
		}
		Dictionary entry;
		entry["bitfield"] = ClassDB::is_enum_bitfield(p_class, enum_name, !p_inherited);
		entry["values"] = values;
		enums[enum_name] = entry;
	}
	info["enums"] = enums;

	if (script.is_valid()) {
		Dictionary script_info;
		script_info["path"] = script->get_path();
		script_info["global_name"] = String(script->get_global_name());
		if (script->get_language()) {
			script_info["language"] = script->get_language()->get_name();
		}
		info["script"] = script_info;
	}
	return info;
}

Dictionary MCPTools::_api_tree(Node *p_node, int p_depth, const Array &p_properties, int &r_budget) {
	Dictionary info;
	info["name"] = String(p_node->get_name());
	info["class"] = p_node->get_class();
	info["path"] = p_node->is_inside_tree() ? String(p_node->get_path()) : String(p_node->get_name());
	Ref<Script> script = p_node->get_script();
	if (script.is_valid()) {
		info["script"] = script->get_path();
	}
	for (int i = 0; i < p_properties.size(); i++) {
		bool valid = false;
		Variant v = p_node->get(String(p_properties[i]), &valid);
		if (valid) {
			if (!info.has("properties")) {
				info["properties"] = Dictionary();
			}
			Dictionary props = info["properties"];
			props[String(p_properties[i])] = _api_encode(v);
		}
	}
	info["child_count"] = p_node->get_child_count();
	if (p_depth != 0 && p_node->get_child_count() > 0) {
		Array children;
		for (int i = 0; i < p_node->get_child_count(); i++) {
			if (r_budget <= 0) {
				info["truncated"] = true;
				break;
			}
			r_budget--;
			children.push_back(_api_tree(p_node->get_child(i), p_depth < 0 ? p_depth : p_depth - 1, p_properties, r_budget));
		}
		info["children"] = children;
	}
	return info;
}

static void _find_nodes(Node *p_node, const String &p_class, const String &p_group, const String &p_name, int p_limit, Array &r_out, bool &r_truncated) {
	if (r_out.size() >= p_limit) {
		r_truncated = true;
		return;
	}
	bool match = true;
	if (!p_class.is_empty()) {
		match = p_node->is_class(p_class);
		Ref<Script> script = p_node->get_script();
		for (Ref<Script> s = script; !match && s.is_valid(); s = s->get_base_script()) {
			match = s->get_global_name() == StringName(p_class);
		}
	}
	if (match && !p_group.is_empty()) {
		match = p_node->is_in_group(p_group);
	}
	if (match && !p_name.is_empty()) {
		match = String(p_node->get_name()).matchn(p_name);
	}
	if (match) {
		Dictionary entry;
		entry["path"] = p_node->is_inside_tree() ? String(p_node->get_path()) : String(p_node->get_name());
		entry["name"] = String(p_node->get_name());
		entry["class"] = p_node->get_class();
		r_out.push_back(entry);
	}
	for (int i = 0; i < p_node->get_child_count(); i++) {
		_find_nodes(p_node->get_child(i), p_class, p_group, p_name, p_limit, r_out, r_truncated);
		if (r_truncated) {
			return;
		}
	}
}

MCPTools::ToolResult MCPTools::tool_engine_api(const Dictionary &p_args) {
	ToolResult result;
	String action = p_args.get("action", "");
	if (String(p_args.get("context", "editor")) == "game") {
		MCPBridge *bridge = MCPBridge::get_singleton();
		if (action == "step") {
			// Frames only advance in the game's own main loop: ask it to reply after N frames.
			Dictionary wait_args;
			wait_args["frames"] = CLAMP(int(p_args.get("frames", 1)), 1, 100000);
			wait_args["physics"] = bool(p_args.get("physics", false));
			double timeout = p_args.has("timeout") ? _bridge_timeout(p_args) : CLAMP(5.0 + double(wait_args["frames"]) * 0.05, 5.0, 120.0);
			Dictionary response = bridge->send_command("wait_frames", wait_args, true, timeout);
			if (response.has("error")) {
				result = _bridge_result(response);
			} else {
				result.add_text(JSON::stringify(response));
			}
			return result;
		}
		return _bridge_result(bridge->send_command("engine_api", p_args, true, _bridge_timeout(p_args)));
	}
	static const char *const known_actions[] = { "capabilities", "classes", "describe", "singletons", "create", "get", "set", "call", "static_call", "release", "tree", "find_nodes", "step", "list_handles", "release_all", nullptr };
	bool action_known = false;
	for (const char *const *a = known_actions; *a; a++) {
		action_known = action_known || action == *a;
	}
	if (!action_known) {
		result.set_error("Unknown engine_api action '" + action + "'", "unknown_action");
		return result;
	}

	api_inline = bool(p_args.get("inline", false));
	const int max_chars = CLAMP(int(p_args.get("max_chars", 200000)), 1000, 5000000);
	String class_name = p_args.get("class", "");
	String target = p_args.get("target", "");
	String method = p_args.get("method", "");
	Variant output;
	if (api_handles.size() >= 8192 && action != "release" && action != "release_all" && action != "list_handles") {
		result.set_error("Session handle limit reached; release unused handles (release or release_all)", "limit");
		return result;
	}
	if (action == "capabilities") {
		Dictionary info;
		info["scope"] = "All public bound ClassDB methods, properties, signals and constants";
		info["editor"] = Engine::get_singleton()->is_editor_hint();
		info["main_thread"] = Thread::is_main_thread();
		info["scene_tree"] = SceneTree::get_singleton() != nullptr;
		info["transport"] = "stdio, local process permissions";
		info["unavailable"] = "Unbound C++ internals and features excluded at build time";
		info["frame_stepping"] = is_frame_pump_enabled();
		Array targets;
		targets.push_back("<singleton name>");
		targets.push_back("<handle>");
		targets.push_back("node:/root/...");
		targets.push_back("res://...");
		targets.push_back("class:Name");
		targets.push_back("autoload:Name");
		info["targets"] = targets;
		output = info;
	} else if (action == "classes") {
		LocalVector<StringName> classes;
		ClassDB::get_class_list(classes);
		Vector<String> names;
		String filter = String(p_args.get("filter", "")).to_lower();
		for (const StringName &name : classes) {
			if (filter.is_empty() || String(name).to_lower().contains(filter)) {
				names.push_back(name);
			}
		}
		names.sort();
		int offset = MAX(0, int(p_args.get("offset", 0)));
		int limit = CLAMP(int(p_args.get("limit", 100)), 1, 500);
		Array page;
		for (int i = offset; i < MIN(offset + limit, names.size()); i++) {
			page.push_back(names[i]);
		}
		Dictionary data;
		data["classes"] = page;
		data["total"] = names.size();
		data["next_offset"] = offset + page.size() < names.size() ? Variant(offset + page.size()) : Variant();
		output = data;
	} else if (action == "singletons") {
		List<Engine::Singleton> singletons;
		Engine::get_singleton()->get_singletons(&singletons);
		Array names;
		for (const Engine::Singleton &singleton : singletons) {
			names.push_back(singleton.name);
		}
		names.push_back("SceneTree");
#ifdef TOOLS_ENABLED
		if (EditorInterface::get_singleton()) {
			names.push_back("EditorInterface");
		}
#endif
		output = names;
	} else if (action == "list_handles") {
		Array handles;
		for (const KeyValue<String, Variant> &E : api_handles) {
			Dictionary entry;
			entry["$handle"] = E.key;
			entry["type"] = Variant::get_type_name(E.value.get_type());
			if (E.value.get_type() == Variant::OBJECT) {
				Object *object = E.value.get_validated_object();
				entry["class"] = object ? Variant(object->get_class()) : Variant("<freed>");
				entry["owned"] = object && api_owned_objects.has(object->get_instance_id());
			}
			handles.push_back(entry);
		}
		Dictionary data;
		data["count"] = handles.size();
		data["handles"] = handles;
		output = data;
	} else if (action == "release_all") {
		int released = api_handles.size();
		_api_clear();
		Dictionary data;
		data["released"] = released;
		output = data;
	} else if (action == "step") {
		if (!is_frame_pump_enabled()) {
			result.set_error("Frame stepping is only available while the MCP server (or a CLI shell) owns the main loop", "unavailable");
			return result;
		}
		const int frames = CLAMP(int(p_args.get("frames", 1)), 1, 100000);
		const bool physics = bool(p_args.get("physics", false));
		bool quit_requested = false;
		int iterations = 0;
		if (!physics) {
			for (; iterations < frames; iterations++) {
				if (Main::iteration()) {
					quit_requested = true;
					break;
				}
			}
		} else {
			// Physics ticks follow wall-clock time, so pump with short sleeps until enough of them ran.
			const uint64_t target_frames = Engine::get_singleton()->get_physics_frames() + frames;
			const uint64_t deadline = OS::get_singleton()->get_ticks_msec() + MAX(2000, frames * 250);
			while (Engine::get_singleton()->get_physics_frames() < target_frames && OS::get_singleton()->get_ticks_msec() < deadline) {
				if (Main::iteration()) {
					quit_requested = true;
					break;
				}
				iterations++;
				OS::get_singleton()->delay_usec(1000);
			}
		}
		Dictionary data;
		data["iterations"] = iterations;
		data["process_frames"] = Engine::get_singleton()->get_process_frames();
		data["physics_frames"] = Engine::get_singleton()->get_physics_frames();
		data["quit_requested"] = quit_requested;
		output = data;
	} else {
		Object *object = nullptr;
		Ref<Resource> loaded_resource; // Keeps a res:// target alive for the duration of this call.
		SceneTree *tree = SceneTree::get_singleton();
		Window *scene_root = tree ? tree->get_root() : nullptr;
		if (target.begins_with("node:")) {
			object = scene_root ? scene_root->get_node_or_null(NodePath(target.substr(5))) : nullptr;
			if (!object) {
				result.set_error("No node at '" + target.substr(5) + "' in the scene tree", "not_found");
				return result;
			}
		} else if (target.begins_with("autoload:")) {
			String autoload = target.substr(9);
			object = (scene_root && ProjectSettings::get_singleton()->has_autoload(autoload)) ? scene_root->get_node_or_null(NodePath(autoload)) : nullptr;
			if (!object) {
				result.set_error("No autoload named '" + autoload + "'", "not_found");
				return result;
			}
		} else if (target.begins_with("class:")) {
			class_name = target.substr(6);
			if (!ClassDB::class_exists(class_name)) {
				result.set_error("Unknown ClassDB class '" + class_name + "'", "not_found");
				return result;
			}
		} else if (target.begins_with("res://") || target.begins_with("user://")) {
			if (ResourceLoader::exists(target)) {
				loaded_resource = ResourceLoader::load(target);
			}
			if (loaded_resource.is_null()) {
				result.set_error("Cannot load resource '" + target + "'", "not_found");
				return result;
			}
			object = loaded_resource.ptr();
		} else if (target == "SceneTree") {
			object = SceneTree::get_singleton();
#ifdef TOOLS_ENABLED
		} else if (target == "EditorInterface") {
			object = EditorInterface::get_singleton();
#endif
		} else if (Engine::get_singleton()->has_singleton(target)) {
			object = Engine::get_singleton()->get_singleton_object(target);
		} else if (const Variant *value = api_handles.getptr(target)) {
			if (value->get_type() == Variant::OBJECT) {
				object = value->get_validated_object();
			}
		}
		if (object) {
			class_name = object->get_class();
		}
		if (action == "release") {
			if (!api_handles.has(target)) {
				result.set_error("Unknown session handle", "not_found");
				return result;
			}
			if (object && api_owned_objects.has(object->get_instance_id()) && !object->is_ref_counted()) {
				Node *node = Object::cast_to<Node>(object);
				if (!node || !node->get_parent()) {
					api_owned_objects.erase(object->get_instance_id());
					memdelete(object);
				}
			}
			api_handles.erase(target);
			output = true;
		} else if (action == "describe") {
			if (!ClassDB::class_exists(class_name)) {
				result.set_error("Unknown ClassDB class or target", "not_found");
				return result;
			}
			output = _api_describe(class_name, object, method, bool(p_args.get("inherited", true)));
		} else if (action == "tree" || action == "find_nodes") {
			Node *start = target.is_empty() ? Object::cast_to<Node>(scene_root) : Object::cast_to<Node>(object);
			if (!start) {
				result.set_error(target.is_empty() ? "There is no scene tree" : "The target is not a node", "not_found");
				return result;
			}
			if (action == "tree") {
				int budget = 5000;
				Array properties = p_args.get("properties", Array());
				output = _api_tree(start, int(p_args.get("depth", 3)), properties, budget);
			} else {
				int limit = CLAMP(int(p_args.get("limit", 100)), 1, 1000);
				Array nodes;
				bool truncated = false;
				_find_nodes(start, p_args.get("class", ""), p_args.get("group", ""), p_args.get("name", ""), limit, nodes, truncated);
				Dictionary data;
				data["count"] = nodes.size();
				data["truncated"] = truncated;
				data["nodes"] = nodes;
				output = data;
			}
		} else if (action == "create") {
			if (!ClassDB::class_exists(class_name) || !ClassDB::can_instantiate(class_name)) {
				result.set_error("Class cannot be instantiated: " + class_name, "invalid_value");
				return result;
			}
			object = ClassDB::instantiate(class_name);
			if (!object) {
				result.set_error("Instantiation failed", "call_failed");
				return result;
			}
			api_owned_objects.insert(object->get_instance_id());
			output = object;
		} else if (action == "get" || action == "set") {
			if (!object) {
				result.set_error("Unknown or expired target", "not_found");
				return result;
			}
			StringName property = p_args.get("property", "");
			bool valid = false;
			if (action == "get") {
				output = object->get(property, &valid);
			} else {
				String error;
				Variant value = _api_decode(p_args.get("value", Variant()), error);
				if (!error.is_empty()) {
					result.set_error(error, "invalid_value");
					return result;
				}
				object->set(property, value, &valid);
				output = valid;
			}
			if (!valid) {
				result.set_error("Unknown, read-only, or incompatible property", "invalid_value");
				return result;
			}
		} else if (action == "call" || action == "static_call") {
			const MethodBind *binding = ClassDB::get_method(class_name, method);
			if ((action == "call" && (!object || !object->has_method(method))) || (action == "static_call" && (!binding || !binding->is_static()))) {
				result.set_error("Unknown target or callable public method", "not_found");
				return result;
			}
			if ((method == "free" || method == "queue_free") && (!object || !api_owned_objects.has(object->get_instance_id()))) {
				result.set_error("Cannot destroy engine-owned objects", "denied");
				return result;
			}
			String error;
			Array args = _api_decode(p_args.get("arguments", Array()), error);
			if (!error.is_empty()) {
				result.set_error(error, "invalid_value");
				return result;
			}
			Vector<const Variant *> pointers;
			for (int i = 0; i < args.size(); i++) {
				pointers.push_back(&args[i]);
			}
			Callable::CallError call_error;
			output = action == "static_call" ? binding->call(nullptr, pointers.ptrw(), pointers.size(), call_error) : object->callp(method, pointers.ptrw(), pointers.size(), call_error);
			if (call_error.error != Callable::CallError::CALL_OK) {
				result.set_error(vformat("Invalid call arguments (error %d, argument %d, expected type %d)", call_error.error, call_error.argument, call_error.expected), "call_failed");
				return result;
			}
		}
	}
	String text = JSON::stringify(_api_encode(output));
	if (text.length() > max_chars) {
		Dictionary cut;
		cut["truncated"] = true;
		cut["total_chars"] = text.length();
		cut["max_chars"] = max_chars;
		cut["text"] = text.substr(0, max_chars);
		text = JSON::stringify(cut);
	}
	result.add_text(text);
	return result;
}
