/**************************************************************************/
/*  mcp_tools.cpp                                                         */
/**************************************************************************/
/*                         This file is part of:                          */
/*                             REDOT ENGINE                               */
/*                        https://redotengine.org                         */
/**************************************************************************/
/* Copyright (c) 2024-present Redot Engine contributors                   */
/*                                          (see REDOT_AUTHORS.md)        */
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

/**
 * @file mcp_tools.cpp
 *
 * [Add any documentation that applies to the entire file here!]
 */

#include "mcp_tools.h"

#include "mcp_bridge.h"
#include "mcp_server.h"

#include "core/config/project_settings.h"
#include "core/crypto/crypto_core.h"
#include "core/doc_data.h"
#include "core/input/input_event.h"
#include "core/input/input_map.h"
#include "core/io/dir_access.h"
#include "core/io/file_access.h"
#include "core/io/json.h"
#include "core/io/resource_loader.h"
#include "core/io/resource_saver.h"
#include "core/object/class_db.h"
#include "core/object/script_language.h"
#include "core/os/keyboard.h"
#include "core/version.h"
#include "scene/resources/packed_scene.h"
#include "servers/display/display_server.h"

#include "modules/modules_enabled.gen.h"
#if defined(TOOLS_ENABLED) && defined(MODULE_IRON_CLI_ENABLED)
#include "modules/iron_cli/iron_cli.h"
#endif

#ifdef TOOLS_ENABLED
#include "editor/doc/doc_tools.h"
#include "editor/editor_interface.h"
#include "editor/editor_node.h"
#endif

#include <functional>

// ============================================================================
// Helpers
// ============================================================================

Variant MCPTools::_json_to_variant(const Variant &p_json, Variant::Type p_type) {
	if (p_json.get_type() == Variant::DICTIONARY) {
		Dictionary d = p_json;
		if (d.has("x") && d.has("y")) {
			if (d.has("z")) {
				return Vector3(d["x"], d["y"], d["z"]);
			}
			return Vector2(d["x"], d["y"]);
		}
		if (d.has("r") && d.has("g") && d.has("b")) {
			return Color(d["r"], d["g"], d["b"], d.get("a", 1.0));
		}
	}
	return p_json;
}

// Checks a resource against a comma-separated type list, including script classes.
// Types prefixed with "-" are excluded.
static bool _resource_matches_type(const Ref<Resource> &p_res, const String &p_types) {
	Vector<String> types = p_types.split(",");
	for (const String &type_name : types) {
		String type = type_name.strip_edges();
		if (type.begins_with("-") && p_res->is_class(type.substr(1))) {
			return false;
		}
	}
	Ref<Script> res_script = p_res->get_script();
	for (const String &type_name : types) {
		String type = type_name.strip_edges();
		if (type.begins_with("-")) {
			continue;
		}
		if (p_res->is_class(type)) {
			return true;
		}
		for (Ref<Script> scr = res_script; scr.is_valid(); scr = scr->get_base_script()) {
			if (scr->get_global_name() == StringName(type)) {
				return true;
			}
		}
	}
	return false;
}

// Puts the node in exactly these groups, as persistent groups (the ones a scene file keeps).
static bool _set_node_groups(Node *p_node, const Variant &p_value, String &r_error) {
	if (p_value.get_type() != Variant::ARRAY) {
		r_error = "'groups' expects an array of group names";
		return false;
	}
	Vector<StringName> wanted;
	for (const Variant &name : Array(p_value)) {
		if ((name.get_type() != Variant::STRING && name.get_type() != Variant::STRING_NAME) || String(name).is_empty()) {
			r_error = "'groups' expects an array of non-empty group names";
			return false;
		}
		wanted.push_back(StringName(String(name)));
	}
	List<Node::GroupInfo> current;
	p_node->get_groups(&current);
	for (const Node::GroupInfo &info : current) {
		const bool listed = wanted.has(info.name);
		if (info.persistent != listed) {
			// Not listed any more, or listed but only a runtime group: added again below as a persistent group.
			p_node->remove_from_group(info.name);
		}
	}
	for (const StringName &name : wanted) {
		p_node->add_to_group(name, true);
	}
	return true;
}

static Array _persistent_groups(Node *p_node) {
	Array out;
	List<Node::GroupInfo> groups;
	p_node->get_groups(&groups);
	for (const Node::GroupInfo &info : groups) {
		if (info.persistent) {
			out.push_back(String(info.name));
		}
	}
	return out;
}

bool MCPTools::_set_property(Object *p_object, const String &p_property, const Variant &p_json, String &r_error) {
	if (Node *node = Object::cast_to<Node>(p_object)) {
		if (p_property == "groups") {
			return _set_node_groups(node, p_json, r_error);
		}
		if (p_property == "metadata/groups") {
			// It is accepted as plain metadata, which puts the node in no group at all.
			r_error = "'metadata/groups' is only metadata and does not put the node in a group: set 'groups' to an array of group names";
			return false;
		}
	}
	Variant value = _json_to_variant(p_json);

	bool is_object_property = false;
	List<PropertyInfo> plist;
	p_object->get_property_list(&plist);
	for (const PropertyInfo &p : plist) {
		if (p.name != p_property || p.type != Variant::OBJECT) {
			continue;
		}
		is_object_property = true;

		// Object properties (script, shape, texture, ...) take a resource path.
		if (value.get_type() == Variant::STRING) {
			String path = value;
			if (!validate_path(path)) {
				r_error = "Invalid resource path: " + path;
				return false;
			}
			Ref<Resource> res = ResourceLoader::load(normalize_path(path));
			if (res.is_null()) {
				r_error = "Failed to load resource: " + path;
				return false;
			}
			if (p.hint == PROPERTY_HINT_RESOURCE_TYPE && !p.hint_string.is_empty() && !_resource_matches_type(res, p.hint_string)) {
				r_error = "Resource " + path + " is a " + res->get_class() + ", expected " + p.hint_string;
				return false;
			}
			Ref<Script> scr = res;
			if (p_property == "script" && !MCPTools::check_script_attachable(p_object, scr, r_error)) {
				return false;
			}
			value = res;
		} else if (value.get_type() != Variant::OBJECT && value.get_type() != Variant::NIL) {
			r_error = "Property '" + p_property + "' expects a resource path or null";
			return false;
		}
		break;
	}

	Variant previous = is_object_property ? p_object->get(p_property) : Variant();
	bool changes = is_object_property && previous != value && !(previous.is_null() && value.is_null());
	bool valid = false;
	p_object->set(p_property, value, &valid);
	// Object setters often reject a value with an error but still report success, leaving the old
	// value or none (like a script whose instance can't be created). Any other result counts, since
	// some setters store a copy.
	Variant result = changes ? p_object->get(p_property) : Variant();
	if (!valid || (changes && (result == previous || (result.is_null() && !value.is_null())))) {
		r_error = "Failed to set property '" + p_property + "'";
		return false;
	}
	return true;
}

bool MCPTools::check_script_attachable(const Object *p_object, const Ref<Script> &p_script, String &r_error) {
	if (p_script.is_null()) {
		return true;
	}
	const StringName base = p_script->get_instance_base_type();
	if (base == StringName()) {
		r_error = vformat("The script %s cannot be attached yet: its class is not loaded, so its base type is unknown. Run `iron build` first so that the project assembly is built, then retry", p_script->get_path());
		return false;
	}
	if (!ClassDB::is_parent_class(p_object->get_class_name(), base)) {
		r_error = vformat("Script extends %s and cannot be attached to a %s", base, p_object->get_class());
		return false;
	}
	return true;
}

MCPTools::MCPTools() {
}

MCPTools::~MCPTools() {
	_api_clear();
}

void MCPTools::_bind_methods() {
}

// ============================================================================
// Path Utilities
// ============================================================================

String MCPTools::normalize_path(const String &p_path) {
	if (p_path.begins_with("res://")) {
		return p_path;
	}
	String project_path = ProjectSettings::get_singleton()->get_resource_path();
	if (p_path.begins_with(project_path)) {
		return "res://" + p_path.substr(project_path.length()).lstrip("/");
	}
	return "res://" + p_path.lstrip("/");
}

bool MCPTools::validate_path(const String &p_path) {
	String normalized = normalize_path(p_path);
	if (!normalized.begins_with("res://")) {
		return false;
	}
	// Reject any path segment that is exactly ".." (traversal).
	// Filenames containing ".." as a substring (e.g. "my..file.cs") are allowed.
	Vector<String> parts = normalized.split("/");
	for (const String &p : parts) {
		if (p == "..") {
			return false;
		}
	}
	return true;
}

String MCPTools::get_absolute_path(const String &p_path) {
	return ProjectSettings::get_singleton()->globalize_path(normalize_path(p_path));
}

// ============================================================================
// Tool Definitions
// ============================================================================

static Vector<String> _strings(std::initializer_list<const char *> p_values) {
	Vector<String> out;
	for (const char *value : p_values) {
		out.push_back(value);
	}
	return out;
}

static const char *SCENE_ACTIONS[] = { "create", "get_node", "add", "remove", "instance", "set_prop", "connect", "reparent", nullptr };
static const char *RESOURCE_ACTIONS[] = { "create", "modify", "inspect", "duplicate", "inspect_asset", nullptr };
static const char *CODE_INTEL_ACTIONS[] = { "get_docs", "search", nullptr };
static const char *PROJECT_ACTIONS[] = { "get_info", "set_setting", "add_input", "add_autoload", "run", "stop", "output", "list_files", "read_file_res", "create_file_res", "open_editor", nullptr };
static const char *GAME_ACTIONS[] = { "capture", "click", "type", "trigger_action", "inspect_live", "wait", "input", "wait_frames", "pause", "time_scale", nullptr };
static const char *ENGINE_API_ACTIONS[] = { "capabilities", "classes", "describe", "singletons", "create", "get", "set", "call", "static_call", "release", "tree", "find_nodes", "step", "list_handles", "release_all", nullptr };

static Vector<String> _action_list(const char *const *p_actions) {
	Vector<String> out;
	for (; *p_actions; p_actions++) {
		out.push_back(*p_actions);
	}
	return out;
}

static bool _action_known(const char *const *p_actions, const String &p_action) {
	for (; *p_actions; p_actions++) {
		if (p_action == *p_actions) {
			return true;
		}
	}
	return false;
}

static String _unknown_action_message(const char *const *p_actions, const String &p_action) {
	return "Unknown action '" + p_action + "'. Valid actions: " + String(", ").join(_action_list(p_actions));
}

Array MCPTools::get_tool_definitions() {
	Array tools = get_builtin_tool_definitions();
	if (MCPServer::get_singleton()) {
		Array custom = MCPServer::get_singleton()->get_custom_tool_definitions();
		for (int i = 0; i < custom.size(); i++) {
			tools.push_back(custom[i]);
		}
	}
	return tools;
}

bool MCPTools::is_builtin_tool(const String &p_name) {
	Array tools = get_builtin_tool_definitions();
	for (int i = 0; i < tools.size(); i++) {
		if (String(Dictionary(tools[i])["name"]) == p_name) {
			return true;
		}
	}
	return false;
}

Array MCPTools::get_builtin_tool_definitions() {
	Array tools;

	// scene_action
	{
		Dictionary props;
		props["action"] = MCPSchemaBuilder::make_enum_property("What to do with the scene file", _action_list(SCENE_ACTIONS));
		props["scene_path"] = MCPSchemaBuilder::make_string_property("Path to scene file");
		props["node_path"] = MCPSchemaBuilder::make_string_property("Target node path ('.' for root)");
		props["node_type"] = MCPSchemaBuilder::make_string_property("Type for 'add' or 'create'");
		props["node_name"] = MCPSchemaBuilder::make_string_property("Name for node");
		props["property"] = MCPSchemaBuilder::make_string_property("Property name");
		props["value"] = MCPSchemaBuilder::make_any_property("Value (supports numbers, strings, and objects like {x:0, y:0})");
		props["signal"] = MCPSchemaBuilder::make_string_property("Signal name");
		props["target_node"] = MCPSchemaBuilder::make_string_property("Target node path for connect/reparent");
		props["method"] = MCPSchemaBuilder::make_string_property("Valid compiled method identifier for connect");
		props["instance_path"] = MCPSchemaBuilder::make_string_property("Path to scene to instance");
		props["groups"] = MCPSchemaBuilder::make_array_property("Groups for 'add' and 'instance' (names). To change the groups of an existing node, use set_prop with property \"groups\" and an array value: the node ends up in exactly those groups.", MCPSchemaBuilder::make_string_property(""));

		Array required;
		required.push_back("action");
		required.push_back("scene_path");

		Dictionary tool;
		tool["name"] = "scene_action";
		tool["description"] = "Perform actions within a scene file (add nodes, set properties and groups, wire signals). IMPORTANT: Always use this tool for .tscn files instead of direct text editing to maintain project integrity. An unknown action is an error. The scene is read from disk and saved back to disk; a scene that is open in the editor is reloaded from the saved file.";
		tool["inputSchema"] = MCPSchemaBuilder::make_object_schema(props, required);
		tool["annotations"] = MCPSchemaBuilder::make_tool_annotations(false, true, false, true);
		tools.push_back(tool);
	}

	// resource_action
	{
		Dictionary props;
		props["action"] = MCPSchemaBuilder::make_enum_property("What to do with the resource", _action_list(RESOURCE_ACTIONS));
		props["path"] = MCPSchemaBuilder::make_string_property("Path to resource (.tres) or asset");
		props["type"] = MCPSchemaBuilder::make_string_property("Type for 'create'");
		props["property"] = MCPSchemaBuilder::make_string_property("Property name");
		props["value"] = MCPSchemaBuilder::make_any_property("Value");
		props["new_path"] = MCPSchemaBuilder::make_string_property("Path for 'duplicate'");

		Array required;
		required.push_back("action");
		required.push_back("path");

		Dictionary tool;
		tool["name"] = "resource_action";
		tool["description"] = "Create, inspect, modify and duplicate Iron resource files (.tres), and read the import settings of an asset (inspect_asset). It does not change asset imports; use the iron_cli tool (import) to reimport.";
		tool["inputSchema"] = MCPSchemaBuilder::make_object_schema(props, required);
		tool["annotations"] = MCPSchemaBuilder::make_tool_annotations(false, true, false, true);
		tools.push_back(tool);
	}

	// code_intel
	{
		Dictionary props;
		props["action"] = MCPSchemaBuilder::make_enum_property("get_docs: ClassDB signature dump for the class in query. search: text search in the project's C# files.", _action_list(CODE_INTEL_ACTIONS));
		props["path"] = MCPSchemaBuilder::make_string_property("Directory to search (default res://)");
		props["query"] = MCPSchemaBuilder::make_string_property("Class name or search query");

		Array required;
		required.push_back("action");

		Dictionary tool;
		tool["name"] = "code_intel";
		tool["description"] = "C# source search and engine class lookup. To check that C# compiles, run the CLI build through the iron_cli tool ({command: \"build\"}).";
		tool["inputSchema"] = MCPSchemaBuilder::make_object_schema(props, required);
		tool["annotations"] = MCPSchemaBuilder::make_tool_annotations(true, false, true, false);
		tools.push_back(tool);
	}

	// project_config
	{
		Dictionary props;
		props["action"] = MCPSchemaBuilder::make_enum_property("What to do. run starts the game with the MCP bridge; stop, output and game_control then act on it.", _action_list(PROJECT_ACTIONS));
		props["setting"] = MCPSchemaBuilder::make_string_property("Used by 'set_setting' (key), 'add_input' (action name), 'add_autoload' (autoload name)");
		props["value"] = MCPSchemaBuilder::make_any_property("Used by 'set_setting' (converted to the setting's type, like `iron project settings set`), 'add_input' ({keycode: int|str, deadzone: float}). NOT used by add_autoload.");
		props["path"] = MCPSchemaBuilder::make_string_property("Used by 'add_autoload' (script path res://), 'list_files', 'read_file_res', 'create_file_res'");
		props["content"] = MCPSchemaBuilder::make_string_property("Content for 'create_file_res'");
		props["scene"] = MCPSchemaBuilder::make_string_property("run: scene to play instead of the main scene (res://...)");
		props["render"] = MCPSchemaBuilder::make_enum_property("run: auto (default) is background when a display is available, else headless. background renders with a hidden/unfocused window and no audio (needed for game_control capture); window is a normal window; headless draws nothing.", _strings({ "auto", "headless", "background", "window" }));
		props["fixed_fps"] = MCPSchemaBuilder::make_integer_property("run: --fixed-fps (deterministic frame time; frames are not paced to real time, so the game runs as fast as it can)", 1);
		props["quit_after"] = MCPSchemaBuilder::make_integer_property("run: quit after this many frames (with fixed_fps a game reaches it within seconds)", 1);
		props["args"] = MCPSchemaBuilder::make_array_property("run: extra engine arguments appended to the command line", MCPSchemaBuilder::make_string_property(""));
		props["tail"] = MCPSchemaBuilder::make_integer_property("output: number of trailing log lines to return (default 200)", 1, 100000);
		props["since"] = MCPSchemaBuilder::make_integer_property("output: byte offset from a previous next_offset; returns only newer log text", 0);

		Array required;
		required.push_back("action");

		Dictionary tool;
		tool["name"] = "project_config";
		tool["description"] = "Global project settings, running the game, and Iron project I/O. add_autoload takes setting=name + path=script. add_input takes setting=name + value={keycode,deadzone}. run returns {pid, port, log, command_line, render}; output returns {text, next_offset, size}. For editing existing C# files, use native text editing tools for precision.";
		tool["inputSchema"] = MCPSchemaBuilder::make_object_schema(props, required);
		tool["annotations"] = MCPSchemaBuilder::make_tool_annotations(false, true, false, true);
		tools.push_back(tool);
	}

	// game_control
	{
		Dictionary props;
		props["action"] = MCPSchemaBuilder::make_enum_property("capture: PNG of the game window (needs render=background or window). click/type/trigger_action/input: send input. inspect_live: live node tree. wait: sleep on the server. wait_frames: reply after N frames. pause, time_scale: control time.", _action_list(GAME_ACTIONS));
		props["scale"] = MCPSchemaBuilder::make_number_property("Scale for screenshot (0.1 to 1.0)");
		props["path"] = MCPSchemaBuilder::make_string_property("capture: also write the PNG to this file (absolute, or relative to the project). Not restricted to the project: like engine_api, the tool has the access of the engine process");
		props["viewport"] = MCPSchemaBuilder::make_string_property("capture: node path of a SubViewport to capture instead of the window");
		props["node_path"] = MCPSchemaBuilder::make_string_property("Node path for click/inspect");
		props["text"] = MCPSchemaBuilder::make_string_property("Text for 'type'");
		props["action_name"] = MCPSchemaBuilder::make_string_property("Action name for 'trigger_action' (e.g. ui_cancel)");
		props["x"] = MCPSchemaBuilder::make_number_property("X coord for click");
		props["y"] = MCPSchemaBuilder::make_number_property("Y coord for click");
		props["seconds"] = MCPSchemaBuilder::make_number_property("Duration for 'wait', or how long 'trigger_action' holds the action (default 0.1)");
		props["recursive"] = MCPSchemaBuilder::make_boolean_property("Recursive tree dump (for inspect_live)");
		props["depth"] = MCPSchemaBuilder::make_integer_property("Max depth for recursive dump", 0);
		Dictionary event_schema;
		event_schema["type"] = "object";
		event_schema["description"] = "{type: key|mouse_motion|mouse_button|scroll|joy_button|joy_motion|action, ...}. key: keycode (\"W\", \"Escape\", int), pressed (default true), echo, tap (press+release), shift/ctrl/alt/meta. mouse_motion: x, y, relative. mouse_button: button (left, right, middle, wheel_up, ...), x, y, pressed (omit for a full click), double_click. scroll: x, y, dy (positive up), dx. joy_button: device, index, pressed. joy_motion: device, axis, value. action: action, pressed, strength.";
		props["events"] = MCPSchemaBuilder::make_array_property("input: events injected through Input.parse_input_event, in order", event_schema);
		props["frames"] = MCPSchemaBuilder::make_integer_property("wait_frames: number of frames to wait (1 to 100000)", 1, 100000);
		props["physics"] = MCPSchemaBuilder::make_boolean_property("wait_frames: count physics frames instead of rendered frames");
		props["paused"] = MCPSchemaBuilder::make_boolean_property("pause: set the tree paused state (omit to just read it)");
		props["value"] = MCPSchemaBuilder::make_number_property("time_scale: Engine.time_scale (0 to 100; omit to just read it)");
		props["timeout"] = MCPSchemaBuilder::make_number_property("Seconds to wait for the game's reply (default 5, at most 120). Raise it for wait_frames.");

		Array required;
		required.push_back("action");

		Dictionary tool;
		tool["name"] = "game_control";
		tool["description"] = "Interact with the game started by project_config run (screenshots, input, live tree, frame stepping). capture returns an image; with path it also saves the PNG.";
		tool["inputSchema"] = MCPSchemaBuilder::make_object_schema(props, required);
		tool["annotations"] = MCPSchemaBuilder::make_tool_annotations(false, true, false, true);
		tools.push_back(tool);
	}

	{
		Dictionary props;
		props["action"] = MCPSchemaBuilder::make_enum_property("capabilities, classes, describe, singletons, create, get, set, call, static_call, release; tree, find_nodes (scene tree); step (pump frames); list_handles, release_all", _action_list(ENGINE_API_ACTIONS));
		props["class"] = MCPSchemaBuilder::make_string_property("ClassDB class name for discovery, create, or static_call");
		props["context"] = MCPSchemaBuilder::make_enum_property("editor (default) or game (the running game connected through the bridge)", _strings({ "editor", "game" }));
		props["target"] = MCPSchemaBuilder::make_string_property("Engine singleton name, EditorInterface, SceneTree, a returned $handle, node:/root/Main/Player (a node by path), res://path (a loaded resource), class:Name (a ClassDB class, for static_call and describe) or autoload:Name");
		props["method"] = MCPSchemaBuilder::make_string_property("Public bound method name; optional method filter for describe");
		props["property"] = MCPSchemaBuilder::make_string_property("Property name for get/set");
		props["filter"] = MCPSchemaBuilder::make_string_property("Case-insensitive class-name filter");
		Dictionary arguments_schema;
		arguments_schema["type"] = "array";
		arguments_schema["items"] = Dictionary();
		props["arguments"] = arguments_schema;
		props["value"] = Dictionary();
		props["offset"] = MCPSchemaBuilder::make_integer_property("classes: first index", 0);
		props["limit"] = MCPSchemaBuilder::make_integer_property("classes/find_nodes: page size", 0);
		props["inline"] = MCPSchemaBuilder::make_boolean_property("Return math types (Vector2/3/4, Color, Rect2, AABB, Plane, Quaternion, Basis, Transform2D/3D, Projection) and packed arrays as {\"$type\":\"Vector3\",\"arguments\":[1,2,3]} instead of an opaque $handle plus native blob. Packed arrays are cut at 4096 elements (truncated:true). Objects, RIDs, Callables and Signals stay handles.");
		props["inherited"] = MCPSchemaBuilder::make_boolean_property("describe: include inherited members (default true)");
		props["depth"] = MCPSchemaBuilder::make_integer_property("tree: maximum depth (default 3, -1 for unlimited)", -1);
		props["properties"] = MCPSchemaBuilder::make_array_property("tree: property names to include for every node", MCPSchemaBuilder::make_string_property(""));
		props["group"] = MCPSchemaBuilder::make_string_property("find_nodes: only nodes in this group");
		props["name"] = MCPSchemaBuilder::make_string_property("find_nodes: node name pattern (* and ? wildcards, case-insensitive)");
		props["frames"] = MCPSchemaBuilder::make_integer_property("step: frames to pump (default 1, at most 100000)", 1, 100000);
		props["physics"] = MCPSchemaBuilder::make_boolean_property("step: count physics frames");
		props["max_chars"] = MCPSchemaBuilder::make_integer_property("Longest result text in characters (default 200000); longer results are cut with a notice", 1000, 5000000);
		props["timeout"] = MCPSchemaBuilder::make_number_property("context=game: seconds to wait for the game's reply (default 5, at most 120)");
		Array required;
		required.push_back("action");
		Dictionary tool;
		tool["name"] = "engine_api";
		tool["description"] = "Discover and invoke the complete public ClassDB API in this live editor/engine session: singletons, scene tree, EditorInterface, nodes, resources, rendering, physics, audio, animation, import/export, undo/redo, and plugins. Use describe to discover exact method signatures, enums and signals. Object and opaque values return session-scoped $handle references (pass the handle as target or argument); pass inline:true to get math types as plain values. Construct typed values with {\"$type\":\"Vector3\",\"arguments\":[1,2,3]}. Errors start with [code] (not_found, invalid_value, call_failed, denied, limit, unavailable). APIs execute on the editor main thread. This is full local API access, including filesystem and process APIs; only connect trusted clients. Unbound C++ implementation details are not exposed.";
		tool["inputSchema"] = MCPSchemaBuilder::make_object_schema(props, required);
		tool["annotations"] = MCPSchemaBuilder::make_tool_annotations(false, true, false, true);
		tools.push_back(tool);
	}
#if defined(TOOLS_ENABLED) && defined(MODULE_IRON_CLI_ENABLED)
	add_iron_cli_tool_definition(tools);
#endif
#ifdef TOOLS_ENABLED
	add_mapping_action_tool_definition(tools);
#endif
#ifdef MODULE_PANORAMA_ENABLED
	add_ui_action_tool_definition(tools);
#endif

	return tools;
}

// ============================================================================
// Tool Execution
// ============================================================================

static bool frame_pump_enabled = false;

void MCPTools::set_frame_pump_enabled(bool p_enabled) {
	frame_pump_enabled = p_enabled;
}

bool MCPTools::is_frame_pump_enabled() {
	return frame_pump_enabled;
}

double MCPTools::_bridge_timeout(const Dictionary &p_args) {
	return CLAMP(double(p_args.get("timeout", 5.0)), 0.1, 120.0);
}

MCPTools::ToolResult MCPTools::_bridge_result(const Dictionary &p_response) {
	ToolResult result;
	if (p_response.has("error")) {
		String message = p_response["error"];
		String code = p_response.get("code", "");
		if (code.is_empty()) {
			code = message.begins_with("Bridge timeout") ? "timeout" : (message.begins_with("Bridge not connected") ? "unavailable" : String());
		}
		result.set_error(message, code);
		return result;
	}
	result.content = p_response.get("content", Array());
	result.success = !bool(p_response.get("isError", true));
	if (!result.success) {
		result.error_code = p_response.get("code", "");
		result.error_message = p_response.get("message", "");
		if (result.content.is_empty()) {
			result.set_error(result.error_message.is_empty() ? String("The game reported an error") : result.error_message, result.error_code);
		}
	}
	return result;
}

MCPTools::ToolResult MCPTools::execute_tool(const String &p_name, const Dictionary &p_arguments) {
	if (p_name == "scene_action") {
		return tool_scene_action(p_arguments);
	}
	if (p_name == "resource_action") {
		return tool_resource_action(p_arguments);
	}
	if (p_name == "code_intel") {
		return tool_code_intel(p_arguments);
	}
	if (p_name == "project_config") {
		return tool_project_config(p_arguments);
	}
	if (p_name == "game_control") {
		return tool_game_control(p_arguments);
	}
	if (p_name == "engine_api") {
		return tool_engine_api(p_arguments);
	}
#if defined(TOOLS_ENABLED) && defined(MODULE_IRON_CLI_ENABLED)
	if (p_name == "iron_cli") {
		return tool_iron_cli(p_arguments);
	}
#endif
#ifdef TOOLS_ENABLED
	if (p_name == "mapping_action") {
		return tool_mapping_action(p_arguments);
	}
#endif
#ifdef MODULE_PANORAMA_ENABLED
	if (p_name == "ui_action") {
		return tool_ui_action(p_arguments);
	}
#endif

	ToolResult result;
	if (MCPServer::get_singleton() && MCPServer::get_singleton()->has_custom_tool(p_name)) {
		bool ok = false;
		Variant value = MCPServer::get_singleton()->call_custom_tool(p_name, p_arguments, ok);
		if (!ok) {
			result.set_error("Tool handler for '" + p_name + "' failed or is no longer valid", "call_failed");
		} else {
			result.add_text(JSON::stringify(value));
		}
		return result;
	}
	result.set_error("Unknown tool: " + p_name, "not_found");
	return result;
}

// ============================================================================
// Implementation
// ============================================================================

// Makes the editor and the resource cache follow a scene file that was just written, so what they hold is not older than
// the file (the next tool call, the editor's save and the running game all see the edit).
static void _scene_file_changed(const String &p_path) {
#ifdef TOOLS_ENABLED
	// `iron --cli` has an EditorInterface but no EditorNode (EditorNode::get_editor_data() would dereference null).
	if (EditorInterface::get_singleton() && EditorNode::get_singleton()) {
		for (const String &open : EditorInterface::get_singleton()->get_open_scenes()) {
			if (open == p_path) {
				// Reloads the tab from the file (unsaved edits to that scene in the editor are replaced); the editor
				// refreshes the cached PackedScene on the way. It does nothing while the editor is changing scenes, so
				// then fall through and refresh the cache alone.
				if (!EditorNode::get_singleton()->is_changing_scene()) {
					EditorInterface::get_singleton()->reload_scene_from_path(p_path);
					return;
				}
				break;
			}
		}
	}
#endif
	if (ResourceCache::has(p_path)) {
		ResourceLoader::load(p_path, "PackedScene", ResourceFormatLoader::CACHE_MODE_REPLACE);
	}
}

MCPTools::ToolResult MCPTools::tool_scene_action(const Dictionary &p_args) {
	ToolResult result;
	String action = p_args.get("action", "");
	String scene_path = p_args.get("scene_path", "");

	if (action.is_empty() || scene_path.is_empty()) {
		result.set_error("Missing action or scene_path", "invalid_value");
		return result;
	}
	if (!_action_known(SCENE_ACTIONS, action)) {
		result.set_error(_unknown_action_message(SCENE_ACTIONS, action), "unknown_action");
		return result;
	}

	if (!validate_path(scene_path)) {
		result.set_error("Invalid scene_path", "invalid_value");
		return result;
	}

	String normalized_scene = normalize_path(scene_path);

	if (action == "create") {
		String root_type = p_args.get("node_type", "Node2D");
		String root_name = p_args.get("node_name", "");
		if (!ClassDB::class_exists(root_type)) {
			result.set_error("Unknown node type: " + root_type, "not_found");
			return result;
		}
		Object *obj = ClassDB::instantiate(root_type);
		Node *root_node = Object::cast_to<Node>(obj);
		if (!root_node) {
			if (obj) {
				memdelete(obj);
			}
			result.set_error("Failed to create root node: " + root_type + " is not an instantiable Node class", "invalid_value");
			return result;
		}
		root_node->set_name(root_name.is_empty() ? scene_path.get_file().get_basename() : root_name);
		Ref<PackedScene> new_scene;
		new_scene.instantiate();
		new_scene->pack(root_node);
		Error err = ResourceSaver::save(new_scene, normalized_scene);
		memdelete(root_node);
		if (err != OK) {
			result.set_error("Failed to save scene: " + itos(err), "io_error");
		} else {
			_scene_file_changed(normalized_scene);
			result.add_text("Scene created: " + normalized_scene);
		}
		return result;
	}

	if (!ResourceLoader::exists(normalized_scene)) {
		result.set_error("Scene not found: " + normalized_scene, "not_found");
		return result;
	}
	// Always read the file: the editor keeps the PackedScene of a scene it has open in the cache, and that copy is
	// stale once an earlier call saved the file (edits would be lost).
	Ref<PackedScene> scene = ResourceLoader::load(normalized_scene, "PackedScene", ResourceFormatLoader::CACHE_MODE_IGNORE);
	if (scene.is_null()) {
		result.set_error("Failed to load scene: " + normalized_scene, "io_error");
		return result;
	}

	// Same edit state as `iron scene ...`: instantiate() without one drops the base scene of an inherited scene when the
	// scene is packed again, so the saved file no longer inherits.
	const bool inherited = scene->get_state().is_valid() && scene->get_state()->get_base_scene_state().is_valid();
	Node *root = scene->instantiate(inherited ? PackedScene::GEN_EDIT_STATE_MAIN_INHERITED : PackedScene::GEN_EDIT_STATE_MAIN);
	if (!root) {
		result.set_error("Failed to instantiate scene: " + normalized_scene, "call_failed");
		return result;
	}

	bool should_save = false;

	if (action == "get_node") {
		String node_path = p_args.get("node_path", ".");
		Node *target = (node_path == "." || node_path.is_empty()) ? root : root->get_node_or_null(node_path);
		if (!target) {
			result.set_error("Node not found: " + node_path, "not_found");
		} else {
			Dictionary info;
			info["name"] = target->get_name();
			info["type"] = target->get_class();
			info["path"] = node_path;
			Ref<Resource> script_res = target->get_script();
			if (script_res.is_valid()) {
				info["script"] = script_res->get_path();
			}
			Array children;
			for (int i = 0; i < target->get_child_count(); i++) {
				children.push_back(target->get_child(i)->get_name());
			}
			info["children"] = children;
			info["groups"] = _persistent_groups(target);
			Dictionary props;
			List<PropertyInfo> plist;
			target->get_property_list(&plist);
			for (const PropertyInfo &p : plist) {
				if (p.usage & PROPERTY_USAGE_EDITOR) {
					props[p.name] = target->get(p.name);
				}
			}
			info["properties"] = props;
			result.add_text(JSON::stringify(info, "  "));
		}
	} else if (action == "add") {
		String parent_path = p_args.get("node_path", ".");
		String node_type = p_args.get("node_type", "");
		String node_name = p_args.get("node_name", "");
		Node *parent = (parent_path == "." || parent_path.is_empty()) ? root : root->get_node_or_null(parent_path);
		if (!parent) {
			result.set_error("Parent not found: " + parent_path, "not_found");
		} else {
			Object *obj = ClassDB::class_exists(node_type) && ClassDB::can_instantiate(node_type) ? ClassDB::instantiate(node_type) : nullptr;
			Node *new_node = Object::cast_to<Node>(obj);
			if (!new_node) {
				if (obj) {
					memdelete(obj);
				}
				result.set_error("Invalid node type '" + node_type + "': it must be an instantiable Node class", ClassDB::class_exists(node_type) ? "invalid_value" : "not_found");
			} else {
				String groups_error;
				if (p_args.has("groups") && !_set_node_groups(new_node, p_args["groups"], groups_error)) {
					memdelete(new_node);
					result.set_error(groups_error, "invalid_value");
				} else {
					if (!node_name.is_empty()) {
						new_node->set_name(node_name);
					}
					parent->add_child(new_node);
					new_node->set_owner(root);
					should_save = true;
					result.add_text("Added node '" + new_node->get_name() + "' to '" + parent_path + "'");
				}
			}
		}
	} else if (action == "remove") {
		String node_path = p_args.get("node_path", "");
		Node *target = root->get_node_or_null(node_path);
		if (!target) {
			result.set_error("Node not found: " + node_path, "not_found");
		} else if (target == root) {
			result.set_error("Cannot remove the scene root", "invalid_value");
		} else {
			target->get_parent()->remove_child(target);
			memdelete(target);
			should_save = true;
			result.add_text("Removed node: " + node_path);
		}
	} else if (action == "instance") {
		String parent_path = p_args.get("node_path", ".");
		String instance_path = p_args.get("instance_path", "");
		if (!validate_path(instance_path)) {
			result.set_error("Invalid instance_path: " + instance_path, "invalid_value");
		} else {
			Node *parent = (parent_path == "." || parent_path.is_empty()) ? root : root->get_node_or_null(parent_path);
			Ref<PackedScene> sub = ResourceLoader::load(normalize_path(instance_path), "PackedScene");
			if (!parent || sub.is_null()) {
				result.set_error(!parent ? "Parent not found: " + parent_path : "Instance scene not found: " + instance_path, "not_found");
			} else {
				Node *instance = sub->instantiate(PackedScene::GEN_EDIT_STATE_INSTANCE);
				if (!instance) {
					result.set_error("Failed to instantiate scene: " + instance_path, "call_failed");
				} else {
					String groups_error;
					if (p_args.has("groups") && !_set_node_groups(instance, p_args["groups"], groups_error)) {
						memdelete(instance);
						result.set_error(groups_error, "invalid_value");
					} else {
						if (p_args.has("node_name")) {
							instance->set_name(p_args["node_name"]);
						}
						parent->add_child(instance);
						instance->set_owner(root);
						should_save = true;
						result.add_text("Instanced '" + instance_path + "'");
					}
				}
			}
		}
	} else if (action == "set_prop") {
		String node_path = p_args.get("node_path", ".");
		String property = p_args.get("property", "");
		Node *target = (node_path == "." || node_path.is_empty()) ? root : root->get_node_or_null(node_path);
		String set_error;
		if (!target) {
			result.set_error("Node not found: " + node_path, "not_found");
		} else if (!_set_property(target, property, p_args.get("value", Variant()), set_error)) {
			result.set_error(set_error, "invalid_value");
		} else {
			should_save = true;
			result.add_text("Set property '" + property + "'");
		}
	} else if (action == "connect") {
		String node_path = p_args.get("node_path", ".");
		String sig = p_args.get("signal", "");
		String target_path = p_args.get("target_node", ".");
		String method = p_args.get("method", "");
		bool valid_method = method.is_valid_unicode_identifier();
		if (sig.is_empty() || method.is_empty()) {
			result.set_error("Missing signal or method", "invalid_value");
		} else if (!valid_method) {
			result.set_error("Invalid method identifier: " + method, "invalid_value");
		} else {
			Node *source = (node_path == "." || node_path.is_empty()) ? root : root->get_node_or_null(node_path);
			Node *target = (target_path == "." || target_path.is_empty()) ? root : root->get_node_or_null(target_path);
			if (!source || !target) {
				result.set_error("Node not found: " + (!source ? node_path : target_path), "not_found");
			} else if (!source->has_signal(sig)) {
				result.set_error("Signal '" + sig + "' does not exist on " + source->get_class(), "not_found");
			} else {
				Ref<Resource> script_res = target->get_script();
				if (script_res.is_valid() && !target->has_method(method)) {
					result.set_error("C# callback '" + method + "' must exist in a compiled script before it can be connected.", "invalid_value");
				} else {
					Error err = source->connect(sig, Callable(target, method), CONNECT_PERSIST);
					if (err != OK) {
						result.set_error("Failed to connect signal '" + sig + "': " + itos(err), "call_failed");
					} else {
						should_save = true;
						result.add_text("Connected signal '" + sig + "' to '" + method + "'");
					}
				}
			}
		}
	} else if (action == "reparent") {
		String node_path = p_args.get("node_path", "");
		String target_path = p_args.get("target_node", ".");
		Node *node = root->get_node_or_null(node_path);
		Node *new_parent = (target_path == "." || target_path.is_empty()) ? root : root->get_node_or_null(target_path);
		if (!node || !new_parent) {
			result.set_error("Node not found: " + (!node ? node_path : target_path), "not_found");
		} else if (node == root) {
			result.set_error("Cannot reparent the scene root", "invalid_value");
		} else if (node == new_parent || node->is_ancestor_of(new_parent)) {
			// Moving a node under itself or its own child would detach the whole subtree from the scene, and the save would lose it.
			result.set_error("Cannot reparent '" + node_path + "' under '" + target_path + "': the new parent is inside the moved node's subtree", "invalid_value");
		} else {
			node->get_parent()->remove_child(node);
			new_parent->add_child(node);
			node->set_owner(root);
			should_save = true;
			result.add_text("Reparented");
		}
	}

	if (should_save) {
		Ref<PackedScene> new_scene;
		new_scene.instantiate();
		if (new_scene.is_valid()) {
			Error err = new_scene->pack(root);
			if (err == OK) {
				err = ResourceSaver::save(new_scene, normalized_scene);
			}
			if (err != OK) {
				result.set_error("Failed to save scene: " + itos(err), "io_error");
			} else {
				_scene_file_changed(normalized_scene);
			}
		} else {
			result.set_error("Failed to instantiate PackedScene for saving", "call_failed");
		}
	}
	memdelete(root);
	return result;
}

MCPTools::ToolResult MCPTools::tool_resource_action(const Dictionary &p_args) {
	ToolResult result;
	String action = p_args.get("action", "");
	String path = p_args.get("path", "");
	if (action.is_empty() || path.is_empty()) {
		result.set_error("Missing action or path", "invalid_value");
		return result;
	}
	if (!_action_known(RESOURCE_ACTIONS, action)) {
		result.set_error(_unknown_action_message(RESOURCE_ACTIONS, action), "unknown_action");
		return result;
	}
	if (!validate_path(path)) {
		result.set_error("Invalid path: " + path, "invalid_value");
		return result;
	}
	String normalized = normalize_path(path);

	if (action == "inspect_asset") {
		String import_path = normalized + ".import";
		if (!FileAccess::exists(import_path)) {
			result.set_error("Asset is not imported or not found: " + path, "not_found");
			return result;
		}
		Error err;
		Ref<FileAccess> f = FileAccess::open(import_path, FileAccess::READ, &err);
		if (err != OK) {
			result.set_error("Failed to open .import file", "io_error");
			return result;
		}
		result.add_text(f->get_as_text());
		return result;
	}

	if (action == "create") {
		String type = p_args.get("type", "Resource");
		Object *obj = ClassDB::class_exists(type) && ClassDB::can_instantiate(type) ? ClassDB::instantiate(type) : nullptr;
		Ref<Resource> res = Object::cast_to<Resource>(obj);
		if (res.is_null()) {
			if (obj) {
				memdelete(obj);
			}
			result.set_error("Invalid resource type '" + type + "': it must be an instantiable Resource class", ClassDB::class_exists(type) ? "invalid_value" : "not_found");
		} else {
			Error err = ResourceSaver::save(res, normalized);
			if (err != OK) {
				result.set_error("Failed to save resource: " + itos(err), "io_error");
			} else {
				result.add_text("Created resource at " + normalized);
			}
		}
		return result;
	}

	if (!ResourceLoader::exists(normalized)) {
		result.set_error("Resource not found: " + normalized, "not_found");
		return result;
	}
	Ref<Resource> res = ResourceLoader::load(normalized);
	if (res.is_null()) {
		result.set_error("Failed to load resource: " + normalized, "io_error");
		return result;
	}

	if (action == "inspect") {
		Dictionary props;
		List<PropertyInfo> plist;
		res->get_property_list(&plist);
		for (const PropertyInfo &p : plist) {
			if (p.usage & PROPERTY_USAGE_EDITOR) {
				props[p.name] = res->get(p.name);
			}
		}
		result.add_text(JSON::stringify(props, "  "));
	} else if (action == "modify") {
		String prop = p_args.get("property", "");
		String set_error;
		if (!_set_property(res.ptr(), prop, p_args.get("value", Variant()), set_error)) {
			result.set_error(set_error, "invalid_value");
			return result;
		}
		Error err = ResourceSaver::save(res, normalized);
		if (err != OK) {
			result.set_error("Failed to save modified resource: " + itos(err), "io_error");
		} else {
			result.add_text("Modified resource");
		}
	} else if (action == "duplicate") {
		String np = p_args.get("new_path", "");
		if (np.is_empty()) {
			result.set_error("Missing new_path", "invalid_value");
		} else if (!validate_path(np)) {
			result.set_error("Invalid new_path: " + np, "invalid_value");
		} else {
			Ref<Resource> copy = res->duplicate();
			Error err = ResourceSaver::save(copy, normalize_path(np));
			if (err != OK) {
				result.set_error("Failed to save duplicated resource: " + itos(err), "io_error");
			} else {
				result.add_text("Duplicated resource");
			}
		}
	}
	return result;
}

MCPTools::ToolResult MCPTools::tool_code_intel(const Dictionary &p_args) {
	ToolResult result;
	String action = p_args.get("action", "");
	if (!_action_known(CODE_INTEL_ACTIONS, action)) {
		result.set_error(_unknown_action_message(CODE_INTEL_ACTIONS, action) + ". To validate C#, run the iron_cli tool with {command: \"build\"}.", "unknown_action");
		return result;
	}
	if (action == "get_docs") {
		String query = p_args.get("query", "");
		if (ClassDB::class_exists(query)) {
			Dictionary info;
			info["class"] = query;
			info["inherits"] = ClassDB::get_parent_class(query);
			Array props;
			List<PropertyInfo> plist;
			ClassDB::get_property_list(query, &plist);
			for (const PropertyInfo &p : plist) {
				props.push_back(p.name + " (" + Variant::get_type_name(p.type) + ")");
			}
			info["properties"] = props;
			Array signals;
			List<MethodInfo> slist;
			ClassDB::get_signal_list(query, &slist);
			for (const MethodInfo &s : slist) {
				signals.push_back(s.name);
			}
			info["signals"] = signals;
			Array methods;
			List<MethodInfo> mlist;
			ClassDB::get_method_list(query, &mlist);
			for (const MethodInfo &m : mlist) {
				if (m.name.begins_with("_")) {
					continue;
				}
				String sig = m.name + "(";
				for (int i = 0; i < m.arguments.size(); i++) {
					if (i > 0) {
						sig += ", ";
					}
					sig += m.arguments[i].name;
				}
				sig += ")";
				methods.push_back(sig);
			}
			info["methods"] = methods;
#ifdef TOOLS_ENABLED
			// Descriptions come from the class reference embedded in the binary. Like the editor help, remove the XML
			// indentation (code blocks keep their relative indentation) and the edges.
			static DocTools embedded_docs;
			static bool embedded_docs_loaded = false;
			if (!embedded_docs_loaded) {
				embedded_docs_loaded = true;
				embedded_docs.load_embedded();
			}
			if (const DocData::ClassDoc *cd = embedded_docs.class_list.getptr(query)) {
				info["brief_description"] = cd->brief_description.dedent().remove_chars("\r").strip_edges();
				info["description"] = cd->description.dedent().remove_chars("\r").strip_edges();
				Dictionary member_docs;
				for (const DocData::PropertyDoc &d : cd->properties) {
					if (!d.description.is_empty()) {
						member_docs[d.name] = d.description.dedent().remove_chars("\r").strip_edges();
					}
				}
				for (const DocData::MethodDoc &d : cd->methods) {
					if (!d.description.is_empty()) {
						member_docs[d.name] = d.description.dedent().remove_chars("\r").strip_edges();
					}
				}
				for (const DocData::MethodDoc &d : cd->signals) {
					if (!d.description.is_empty()) {
						member_docs[d.name] = d.description.dedent().remove_chars("\r").strip_edges();
					}
				}
				info["member_descriptions"] = member_docs;
			}
#endif
			result.add_text(JSON::stringify(info, "  "));
		} else {
			result.set_error("Class not found: " + query, "not_found");
		}
		return result;
	}
	if (action == "search") {
		String query = p_args.get("query", "");
		if (query.is_empty()) {
			result.set_error("Missing query", "invalid_value");
			return result;
		}
		String search_dir = p_args.get("path", "res://");
		if (!validate_path(search_dir)) {
			result.set_error("Invalid path: " + search_dir, "invalid_value");
			return result;
		}
		search_dir = normalize_path(search_dir);

		// Recursively scan C# files for the query string.
		Array matches;
		int match_count = 0;
		const int max_matches = 100;
		std::function<void(const String &)> scan_dir = [&](const String &p_dir) {
			if (match_count >= max_matches) {
				return;
			}
			Ref<DirAccess> d = DirAccess::open(p_dir);
			if (d.is_null()) {
				return;
			}
			d->list_dir_begin();
			String n = d->get_next();
			while (!n.is_empty()) {
				if (n == "." || n == ".." || n.begins_with(".")) {
					n = d->get_next();
					continue;
				}
				String full = p_dir + (p_dir.ends_with("/") ? "" : "/") + n;
				if (d->current_is_dir()) {
					scan_dir(full);
				} else if (n.ends_with(".cs")) {
					Error ferr;
					Ref<FileAccess> f = FileAccess::open(full, FileAccess::READ, &ferr);
					if (f.is_valid()) {
						int line_num = 0;
						while (!f->eof_reached() && match_count < max_matches) {
							String line = f->get_line();
							line_num++;
							if (line.find(query) != -1) {
								Dictionary m;
								m["file"] = full;
								m["line"] = line_num;
								m["text"] = line.strip_edges();
								matches.push_back(m);
								match_count++;
							}
						}
					}
				}
				if (match_count >= max_matches) {
					break;
				}
				n = d->get_next();
			}
		};
		scan_dir(search_dir);
		result.add_text(JSON::stringify(matches, "  "));
		if (match_count >= max_matches) {
			result.add_text("\n(Results truncated at " + itos(max_matches) + " matches)");
		}
		return result;
	}
	return result;
}

// Whether a game started from here can open a window: a display on Linux, always on Windows and macOS.
static bool _display_available() {
#if defined(LINUXBSD_ENABLED)
	return !OS::get_singleton()->get_environment("DISPLAY").is_empty() || !OS::get_singleton()->get_environment("WAYLAND_DISPLAY").is_empty();
#else
	return true;
#endif
}

MCPTools::ToolResult MCPTools::tool_project_config(const Dictionary &p_args) {
	ToolResult result;
	String action = p_args.get("action", "");
	if (!_action_known(PROJECT_ACTIONS, action)) {
		result.set_error(_unknown_action_message(PROJECT_ACTIONS, action), "unknown_action");
		return result;
	}
	if (action == "get_info") {
		Dictionary info;
#if defined(TOOLS_ENABLED) && defined(MODULE_IRON_CLI_ENABLED)
		// The same data as `iron project info`.
		Dictionary request;
		request["command"] = "project info";
		Dictionary envelope = run_cli_request(request);
		if (!bool(envelope.get("ok", false))) {
			Dictionary error = envelope.get("error", Dictionary());
			result.set_error(String(error.get("message", "project info failed")), String(error.get("code", "")));
			return result;
		}
		info = envelope.get("result", Dictionary());
#else
		info["name"] = ProjectSettings::get_singleton()->get_setting("application/config/name", "Unnamed");
		info["main_scene"] = ProjectSettings::get_singleton()->get_setting("application/run/main_scene", "");
#endif
		Dictionary v;
		v["major"] = IRON_VERSION_MAJOR;
		v["minor"] = IRON_VERSION_MINOR;
		info["engine"] = v;
		result.add_text(JSON::stringify(info, "  "));
	} else if (action == "run") {
		MCPServer *server = MCPServer::get_singleton();
		MCPBridge *bridge = MCPBridge::get_singleton();
		if (!server || !bridge) {
			result.set_error("The MCP server is not running", "unavailable");
			return result;
		}
		String render = p_args.get("render", "auto");
		if (render != "auto" && render != "headless" && render != "background" && render != "window") {
			result.set_error("render must be auto, headless, background or window", "invalid_value");
			return result;
		}
		String scene = p_args.get("scene", "");
		if (!scene.is_empty()) {
			if (!validate_path(scene)) {
				result.set_error("Invalid scene path: " + scene, "invalid_value");
				return result;
			}
			scene = normalize_path(scene);
			if (!ResourceLoader::exists(scene)) {
				result.set_error("Scene not found: " + scene, "not_found");
				return result;
			}
		}
		if (server->is_game_running()) {
			server->stop_game_process();
		}
		if (bridge->get_port() == 0) {
			Error err = bridge->start_server();
			if (err != OK) {
				result.set_error("Failed to start bridge server: " + itos(err), "call_failed");
				return result;
			}
		}
		int b_port = bridge->get_port();
		if (b_port == 0) {
			result.set_error("Bridge port is 0 after start", "call_failed");
			return result;
		}
		String lf = normalize_path("res://.iron/mcp_game.log");
		if (!validate_path(lf)) {
			result.set_error("Invalid log path: " + lf, "invalid_value");
			return result;
		}
		String log_path = ProjectSettings::get_singleton()->globalize_path(lf);
		DirAccess::make_dir_recursive_absolute(log_path.get_base_dir());
		if (render == "auto") {
			render = _display_available() ? "background" : "headless";
		}
		List<String> args;
		args.push_back("--path");
		args.push_back(ProjectSettings::get_singleton()->get_resource_path());
		args.push_back("--log-file");
		args.push_back(log_path);
		args.push_back("--no-header");
		if (render == "headless") {
			args.push_back("--headless");
		} else if (render == "background") {
			// Same as IronCLI::silent_engine_args(true): render without input focus and without audio.
			args.push_back("--background");
			args.push_back("--audio-driver");
			args.push_back("Dummy");
		}
		args.push_back("--mcp-bridge-port");
		args.push_back(itos(b_port));
		if (!scene.is_empty()) {
			args.push_back("--scene");
			args.push_back(scene);
		}
		if (p_args.has("fixed_fps")) {
			args.push_back("--fixed-fps");
			args.push_back(itos(MAX(1, int(p_args["fixed_fps"]))));
		}
		if (p_args.has("quit_after")) {
			args.push_back("--quit-after");
			args.push_back(itos(MAX(1, int(p_args["quit_after"]))));
		}
		Array extra = p_args.get("args", Array());
		if (!extra.is_empty()) {
			args.push_back("--");
			for (int i = 0; i < extra.size(); i++) {
				args.push_back(String(extra[i]));
			}
		}
		Error err = server->start_game_process(args, log_path);
		if (err != OK) {
			result.set_error("Failed to run project: " + itos(err), "call_failed");
		} else {
			Dictionary out;
			out["pid"] = server->get_game_pid();
			out["port"] = b_port;
			out["log"] = log_path;
			out["render"] = render;
			if (!scene.is_empty()) {
				out["scene"] = scene;
			}
			Array command_line;
			command_line.push_back(OS::get_singleton()->get_executable_path());
			for (const String &a : args) {
				command_line.push_back(a);
			}
			out["command_line"] = command_line;
			result.add_text(JSON::stringify(out, "  "));
		}
	} else if (action == "stop") {
		if (MCPServer::get_singleton()->is_game_running()) {
			Error err = MCPServer::get_singleton()->stop_game_process();
			if (err == OK) {
				result.add_text("Stopped");
			} else {
				result.set_error("Failed to stop process: " + itos(err), "call_failed");
			}
		} else {
			result.set_error("Not running", "not_found");
		}
	} else if (action == "output") {
		String glp = MCPServer::get_singleton()->get_game_log_path();
		if (glp.is_empty()) {
			result.set_error("No log path available: no game was started with action=run", "not_found");
		} else {
			Ref<FileAccess> f = FileAccess::open(glp, FileAccess::READ);
			if (f.is_valid()) {
				const uint64_t size = f->get_length();
				const uint64_t max_bytes = 1024 * 1024;
				uint64_t start = 0;
				bool incremental = p_args.has("since");
				if (incremental) {
					int64_t since = p_args["since"];
					// A log shorter than the offset was restarted by a new run: read it from the top.
					start = (since >= 0 && (uint64_t)since <= size) ? (uint64_t)since : 0;
				}
				bool truncated = false;
				if (size - start > max_bytes) {
					start = size - max_bytes;
					truncated = true;
				}
				f->seek(start);
				Vector<uint8_t> bytes;
				bytes.resize(size - start);
				f->get_buffer(bytes.ptrw(), bytes.size());
				String text = String::utf8((const char *)bytes.ptr(), bytes.size());
				// tail applies unless the caller reads incrementally without asking for it.
				if (p_args.has("tail") || !incremental) {
					int tail = CLAMP(int(p_args.get("tail", 200)), 1, 100000);
					Vector<String> lines = text.split("\n");
					if (lines.size() > 0 && lines[lines.size() - 1].is_empty()) {
						lines.resize(lines.size() - 1);
					}
					if (lines.size() > tail) {
						truncated = true;
						Vector<String> last;
						for (int i = lines.size() - tail; i < lines.size(); i++) {
							last.push_back(lines[i]);
						}
						text = String("\n").join(last) + "\n";
					}
				}
				Dictionary out;
				out["text"] = text;
				out["next_offset"] = size;
				out["size"] = size;
				out["truncated"] = truncated;
				out["running"] = MCPServer::get_singleton()->is_game_running();
				result.add_text(JSON::stringify(out, "  "));
			} else {
				result.set_error("Log file not found: " + glp, "not_found");
			}
		}
	} else if (action == "read_file_res") {
		String p = p_args.get("path", "");
		if (!validate_path(p)) {
			result.set_error("Invalid path: " + p, "invalid_value");
			return result;
		}
		Ref<FileAccess> f = FileAccess::open(normalize_path(p), FileAccess::READ);
		if (f.is_valid()) {
			result.add_text(f->get_as_text());
		} else {
			result.set_error("Failed to read: " + p, FileAccess::exists(normalize_path(p)) ? "io_error" : "not_found");
		}
	} else if (action == "create_file_res") {
		String p = p_args.get("path", "");
		if (!validate_path(p)) {
			result.set_error("Invalid path: " + p, "invalid_value");
			return result;
		}
		String norm_p = normalize_path(p);
		if (norm_p.ends_with(".cs") && FileAccess::exists(norm_p)) {
			result.set_error("File '" + norm_p + "' already exists. To modify scripts, you must use your native 'edit' tool instead of this MCP tool.", "denied");
			return result;
		}
		String dir_path = norm_p.get_base_dir();
		Ref<DirAccess> d = DirAccess::create(DirAccess::ACCESS_RESOURCES);
		if (!d->dir_exists(dir_path)) {
			d->make_dir_recursive(dir_path);
		}
		Ref<FileAccess> f = FileAccess::open(norm_p, FileAccess::WRITE);
		if (f.is_valid()) {
			f->store_string(p_args.get("content", ""));
			result.add_text("Wrote to " + norm_p);
		} else {
			result.set_error("Failed to write: " + norm_p, "io_error");
		}
	} else if (action == "list_files") {
		String p = p_args.get("path", "res://");
		if (!validate_path(p)) {
			result.set_error("Invalid path: " + p, "invalid_value");
			return result;
		}
		Ref<DirAccess> d = DirAccess::open(normalize_path(p));
		if (d.is_valid()) {
			Array e;
			d->list_dir_begin();
			String n = d->get_next();
			while (!n.is_empty()) {
				if (n != "." && n != "..") {
					Dictionary di;
					di["name"] = n;
					di["is_dir"] = d->current_is_dir();
					e.push_back(di);
				}
				n = d->get_next();
			}
			result.add_text(JSON::stringify(e));
		} else {
			result.set_error("Failed to list: " + p, DirAccess::dir_exists_absolute(get_absolute_path(p)) ? "io_error" : "not_found");
		}
	} else if (action == "add_input") {
		String action_name = p_args.get("setting", "");
		if (action_name.is_empty()) {
			result.set_error("Missing setting (input action name)", "invalid_value");
			return result;
		}
		Dictionary value = p_args.get("value", Dictionary());
		float deadzone = (float)(double)value.get("deadzone", 0.5);

		Dictionary action_dict;
		action_dict["deadzone"] = deadzone;
		Array events;

		Variant key_val = value.get("keycode", Variant());
		if (key_val.get_type() != Variant::NIL) {
			uint32_t code = 0;
			if (key_val.get_type() == Variant::STRING) {
				code = (uint32_t)find_keycode(key_val);
			} else if (key_val.get_type() == Variant::INT || key_val.get_type() == Variant::FLOAT) {
				code = (uint32_t)(int64_t)key_val;
			}
			if (code != 0) {
				Ref<InputEventKey> key;
				key.instantiate();
				key->set_keycode((Key)code);
				events.push_back(key);
			}
		}
		action_dict["events"] = events;

		ProjectSettings::get_singleton()->set_setting("input/" + action_name, action_dict);
		ProjectSettings::get_singleton()->save();

		// Also register at runtime for immediate availability.
		InputMap *input_map = InputMap::get_singleton();
		if (!input_map->has_action(action_name)) {
			input_map->add_action(action_name, deadzone);
		} else {
			input_map->action_set_deadzone(action_name, deadzone);
			input_map->action_erase_events(action_name);
		}
		for (int i = 0; i < events.size(); i++) {
			Ref<InputEvent> ev = events[i];
			if (ev.is_valid()) {
				input_map->action_add_event(action_name, ev);
			}
		}
		result.add_text("Added input action '" + action_name + "' (deadzone " + String::num(deadzone) + ", " + itos(events.size()) + " event(s))");
	} else if (action == "add_autoload") {
		String name = p_args.get("setting", "");
		String p = p_args.get("path", "");
		if (name.is_empty() || p.is_empty()) {
			result.set_error("Missing setting (autoload name) or path", "invalid_value");
			return result;
		}
		if (!validate_path(p)) {
			result.set_error("Invalid path: " + p, "invalid_value");
			return result;
		}
		String normalized_path = normalize_path(p);
		if (!FileAccess::exists(normalized_path)) {
			result.set_error("Autoload file not found: " + normalized_path, "not_found");
			return result;
		}
		String autoload_path = "*" + normalized_path;
		ProjectSettings::get_singleton()->set_setting("autoload/" + name, autoload_path);
		ProjectSettings::get_singleton()->set_as_internal("autoload/" + name, true);
		ProjectSettings::get_singleton()->save();
		result.add_text("Added autoload '" + name + "' -> " + autoload_path);
	} else if (action == "set_setting") {
		ProjectSettings *ps = ProjectSettings::get_singleton();
		String key = p_args.get("setting", "");
		if (key.is_empty() || !key.contains_char('/')) {
			result.set_error("Setting names look like section/key, e.g. application/config/name", "invalid_value");
			return result;
		}
		Variant value = p_args.get("value", Variant());
#if defined(TOOLS_ENABLED) && defined(MODULE_IRON_CLI_ENABLED)
		// Like `iron project settings set`: convert the JSON value to the setting's current type.
		if (ps->has_setting(key)) {
			const Variant::Type setting_type = ps->get_setting(key).get_type();
			if (value.get_type() == Variant::STRING && (setting_type == Variant::INT || setting_type == Variant::FLOAT) && !String(value).is_valid_float()) {
				result.set_error("Cannot convert the string \"" + String(value) + "\" to " + Variant::get_type_name(setting_type), "invalid_value");
				return result;
			}
			// JSON numbers arrive as floats: write 5 to a String setting as "5" like the CLI does, not as "5.0".
			if (setting_type == Variant::STRING && value.get_type() == Variant::FLOAT) {
				const double number = value;
				if (Math::floor(number) == number && Math::abs(number) < 9.0e15) {
					value = (int64_t)number;
				}
			}
			String conversion_error;
			value = IronCLI::from_json(value, setting_type, conversion_error);
			if (!conversion_error.is_empty()) {
				result.set_error(conversion_error, "invalid_value");
				return result;
			}
		}
#endif
		Variant previous = ps->has_setting(key) ? ps->get_setting(key) : Variant();
		ps->set_setting(key, value);
		Error save_error = ps->save();
		if (save_error != OK) {
			result.set_error("Cannot save the project file: " + itos(save_error), "call_failed");
			return result;
		}
		Dictionary out;
		out["name"] = key;
		out["value"] = ps->get_setting(key);
		out["type"] = Variant::get_type_name(ps->get_setting(key).get_type());
		out["previous"] = previous;
		out["saved"] = true;
		result.add_text(JSON::stringify(out, "  "));
	} else if (action == "open_editor") {
		List<String> args;
		args.push_back("--editor");
		args.push_back("--path");
		args.push_back(ProjectSettings::get_singleton()->get_resource_path());
		OS::get_singleton()->create_process(OS::get_singleton()->get_executable_path(), args);
		result.add_text("Opening editor");
	}
	return result;
}

MCPTools::ToolResult MCPTools::tool_game_control(const Dictionary &p_args) {
	String action = p_args.get("action", "");
	ToolResult result;
	if (!_action_known(GAME_ACTIONS, action)) {
		result.set_error(_unknown_action_message(GAME_ACTIONS, action), "unknown_action");
		return result;
	}
	if (action == "wait") {
		double secs = CLAMP(double(p_args.get("seconds", 1.0)), 0.0, 120.0);
		OS::get_singleton()->delay_usec(secs * 1000000);
		result.add_text("Waited " + String::num(secs) + " seconds on server.");
		return result;
	}
	if (!MCPBridge::get_singleton()->is_client_connected()) {
		result.set_error("Game process not connected to bridge yet. Start it with project_config run and retry, or use action='wait' first.", "unavailable");
		return result;
	}
	double timeout = _bridge_timeout(p_args);
	if (action == "wait_frames" && !p_args.has("timeout")) {
		// A frame wait takes as long as the game's frame rate makes it.
		timeout = CLAMP(5.0 + double(p_args.get("frames", 1)) * 0.05, 5.0, 120.0);
	}
	Dictionary resp = MCPBridge::get_singleton()->send_command(action, p_args, true, timeout);
	if (resp.has("error")) {
		String message = resp["error"];
		String code = resp.get("code", "");
		if (code.is_empty()) {
			code = message.begins_with("Bridge timeout") ? "timeout" : (message == "unknown_action" ? "unknown_action" : String());
		}
		result.set_error(message, code);
	} else if (resp.has("image_base64")) {
		Dictionary content;
		content["type"] = "image";
		content["data"] = resp["image_base64"];
		content["mimeType"] = "image/png";
		result.content.push_back(content);
		Dictionary info;
		info["width"] = resp.get("width", 0);
		info["height"] = resp.get("height", 0);
		info["bytes"] = resp.get("bytes", 0);
		String path = p_args.get("path", "");
		if (!path.is_empty()) {
			String file_path;
			if (path.begins_with("res://") || path.begins_with("user://")) {
				if (path.begins_with("res://") && !validate_path(path)) {
					result.set_error("Invalid path: " + path, "invalid_value");
					return result;
				}
				file_path = ProjectSettings::get_singleton()->globalize_path(path);
			} else if (path.is_absolute_path()) {
				file_path = path;
			} else {
				file_path = ProjectSettings::get_singleton()->get_resource_path().path_join(path);
			}
			CharString encoded = String(resp["image_base64"]).utf8();
			Vector<uint8_t> png;
			png.resize(encoded.length());
			size_t png_size = 0;
			if (CryptoCore::b64_decode(png.ptrw(), png.size(), &png_size, (const uint8_t *)encoded.get_data(), encoded.length()) != OK) {
				result.set_error("Could not decode the captured image", "call_failed");
				return result;
			}
			DirAccess::make_dir_recursive_absolute(file_path.get_base_dir());
			Ref<FileAccess> f = FileAccess::open(file_path, FileAccess::WRITE);
			if (f.is_null()) {
				result.set_error("Cannot write the capture to " + file_path, "call_failed");
				return result;
			}
			f->store_buffer(png.ptr(), png_size);
			info["path"] = file_path;
		}
		result.add_text(JSON::stringify(info));
	} else {
		result.add_text(JSON::stringify(resp, "  "));
	}
	return result;
}
