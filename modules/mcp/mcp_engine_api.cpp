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
#include "core/io/json.h"
#include "core/object/method_bind.h"
#include "core/os/os.h"
#include "core/os/thread.h"
#include "scene/main/node.h"
#include "scene/main/scene_tree.h"
#ifdef TOOLS_ENABLED
#include "editor/editor_interface.h"
#endif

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
			r_error = "Invalid Variant constructor arguments";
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

MCPTools::ToolResult MCPTools::tool_engine_api(const Dictionary &p_args) {
	ToolResult result;
	if (String(p_args.get("context", "editor")) == "game") {
		Dictionary response = MCPBridge::get_singleton()->send_command("engine_api", p_args);
		if (response.has("error")) {
			result.set_error(response["error"]);
		} else {
			result.content = response.get("content", Array());
			result.success = !bool(response.get("isError", true));
		}
		return result;
	}
	String action = p_args.get("action", "");
	String class_name = p_args.get("class", "");
	String target = p_args.get("target", "");
	String method = p_args.get("method", "");
	Variant output;
	if (api_handles.size() >= 8192 && action != "release") {
		result.set_error("Session handle limit reached; release unused handles");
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
		output = info;
	} else if (action == "classes") {
		LocalVector<StringName> classes;
		ClassDB::get_class_list(classes);
		Vector<String> names;
		String filter = String(p_args.get("filter", "")).to_lower();
		for (const StringName &name : classes) {
			if (String(name).to_lower().contains(filter)) {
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
	} else {
		Object *object = nullptr;
		if (target == "SceneTree") {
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
				result.set_error("Unknown session handle");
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
				result.set_error("Unknown ClassDB class or target");
				return result;
			}
			Dictionary info;
			info["class"] = class_name;
			info["parent"] = ClassDB::get_parent_class(class_name);
			info["can_instantiate"] = ClassDB::can_instantiate(class_name);
			List<MethodInfo> methods;
			if (object) {
				object->get_method_list(&methods);
			} else {
				ClassDB::get_method_list(class_name, &methods);
			}
			Array method_list;
			for (const MethodInfo &item : methods) {
				if (method.is_empty() || item.name == method) {
					method_list.push_back(Dictionary(item));
				}
			}
			info["methods"] = method_list;
			List<PropertyInfo> properties;
			if (object) {
				object->get_property_list(&properties);
			} else {
				ClassDB::get_property_list(class_name, &properties);
			}
			Array property_list;
			for (const PropertyInfo &item : properties) {
				property_list.push_back(Dictionary(item));
			}
			info["properties"] = property_list;
			List<MethodInfo> signals;
			ClassDB::get_signal_list(class_name, &signals);
			Array signal_list;
			for (const MethodInfo &item : signals) {
				signal_list.push_back(Dictionary(item));
			}
			info["signals"] = signal_list;
			List<String> constants;
			ClassDB::get_integer_constant_list(class_name, &constants);
			Dictionary constant_list;
			for (const String &name : constants) {
				constant_list[name] = ClassDB::get_integer_constant(class_name, name);
			}
			info["constants"] = constant_list;
			output = info;
		} else if (action == "create") {
			if (!ClassDB::can_instantiate(class_name)) {
				result.set_error("Class cannot be instantiated");
				return result;
			}
			object = ClassDB::instantiate(class_name);
			if (!object) {
				result.set_error("Instantiation failed");
				return result;
			}
			api_owned_objects.insert(object->get_instance_id());
			output = object;
		} else if (action == "get" || action == "set") {
			if (!object) {
				result.set_error("Unknown or expired target");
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
					result.set_error(error);
					return result;
				}
				object->set(property, value, &valid);
				output = valid;
			}
			if (!valid) {
				result.set_error("Unknown, read-only, or incompatible property");
				return result;
			}
		} else if (action == "call" || action == "static_call") {
			const MethodBind *binding = ClassDB::get_method(class_name, method);
			if ((action == "call" && (!object || !object->has_method(method))) || (action == "static_call" && (!binding || !binding->is_static()))) {
				result.set_error("Unknown target or callable public method");
				return result;
			}
			if ((method == "free" || method == "queue_free") && (!object || !api_owned_objects.has(object->get_instance_id()))) {
				result.set_error("Cannot destroy engine-owned objects");
				return result;
			}
			String error;
			Array args = _api_decode(p_args.get("arguments", Array()), error);
			if (!error.is_empty()) {
				result.set_error(error);
				return result;
			}
			Vector<const Variant *> pointers;
			for (int i = 0; i < args.size(); i++) {
				pointers.push_back(&args[i]);
			}
			Callable::CallError call_error;
			output = action == "static_call" ? binding->call(nullptr, pointers.ptrw(), pointers.size(), call_error) : object->callp(method, pointers.ptrw(), pointers.size(), call_error);
			if (call_error.error != Callable::CallError::CALL_OK) {
				result.set_error(vformat("Invalid call arguments (error %d, argument %d, expected type %d)", call_error.error, call_error.argument, call_error.expected));
				return result;
			}
		} else {
			result.set_error("Unknown engine_api action");
			return result;
		}
	}
	result.add_text(JSON::stringify(_api_encode(output)));
	return result;
}
