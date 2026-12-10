/**************************************************************************/
/*  mcp_tools.h                                                           */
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

#pragma once

/**
 * @file mcp_tools.h
 *
 * [Add any documentation that applies to the entire file here!]
 */

#include "mcp_types.h"

#include "core/object/class_db.h"
#include "core/object/object.h"
#include "core/os/os.h"
#include "core/variant/dictionary.h"
#include "core/variant/variant.h"

#include "modules/modules_enabled.gen.h" // For MODULE_PANORAMA_ENABLED.

class Node;
class Script;

class MCPTools : public Object {
	GDCLASS(MCPTools, Object)

public:
	/// Result structure for tool execution
	struct ToolResult {
		bool success = true;
		String error_message;
		String error_code; ///< Machine-readable code (not_found, invalid_value, call_failed, denied, limit, unavailable, unknown_action, timeout), empty when unspecified.
		Array content; ///< Array of content items (text, image, resource)

		void add_text(const String &p_text) {
			Dictionary d;
			d["type"] = "text";
			d["text"] = p_text;
			content.push_back(d);
		}

		void set_error(const String &p_message, const String &p_code = String()) {
			success = false;
			error_message = p_message;
			error_code = p_code;
			content.clear();
			add_text(p_code.is_empty() ? "Error: " + p_message : "Error: [" + p_code + "] " + p_message);
		}
	};

private:
	HashMap<String, Variant> api_handles;
	HashSet<ObjectID> api_owned_objects;
	uint64_t api_next_handle = 1;
	bool api_inline = false; ///< engine_api inline:true for the call in progress.
	Variant _api_encode(const Variant &p_value, int p_depth = 0);
	Dictionary _api_describe(const String &p_class, Object *p_object, const String &p_method, bool p_inherited);
	Dictionary _api_tree(Node *p_node, int p_depth, const Array &p_properties, int &r_budget);
	Variant _api_decode(const Variant &p_value, String &r_error, int p_depth = 0);
	void _api_clear();
	/// @name Path Utilities
	/// @{
	static String normalize_path(const String &p_path);
	static bool validate_path(const String &p_path);
	static String get_absolute_path(const String &p_path);
	/// @}
protected:
	static void _bind_methods();

public:
	MCPTools();
	~MCPTools();

	/// Checks that p_script can be attached to p_object; false and a message in r_error when it cannot. A C# script
	/// whose class is not loaded (the project assembly is not built) has no base type and gets a "run `iron build`" message.
	/// Shared by the MCP setter and the CLI's property setter.
	static bool check_script_attachable(const Object *p_object, const Ref<Script> &p_script, String &r_error);

	/// Get all tool definitions (built-in tools, then tools added with MCPServer.register_tool)
	static Array get_tool_definitions();
	static Array get_builtin_tool_definitions();
	static bool is_builtin_tool(const String &p_name);

	/// Execute a tool by name
	ToolResult execute_tool(const String &p_name, const Dictionary &p_arguments);

	/// Whether engine_api `step` may pump Main::iteration() from a tool call. Enabled while the MCP server loop runs
	/// (and by hosts, like a CLI shell, that drive the main loop between requests).
	static void set_frame_pump_enabled(bool p_enabled);
	static bool is_frame_pump_enabled();

	/// @name
	/// @{=== Master Controllers ===
	ToolResult tool_scene_action(const Dictionary &p_args);
	ToolResult tool_resource_action(const Dictionary &p_args);
	ToolResult tool_code_intel(const Dictionary &p_args);
	ToolResult tool_project_config(const Dictionary &p_args);
	ToolResult tool_game_control(const Dictionary &p_args);
	ToolResult tool_engine_api(const Dictionary &p_args);
#if defined(TOOLS_ENABLED) && defined(MODULE_IRON_CLI_ENABLED)
	ToolResult tool_iron_cli(const Dictionary &p_args); // mcp_cli.cpp
	static void add_iron_cli_tool_definition(Array &r_tools);
	/// Runs an Iron CLI request ({command, args} or {argv}) inside this engine and returns its envelope.
	static Dictionary run_cli_request(const Dictionary &p_request);
#endif
#ifdef TOOLS_ENABLED
	ToolResult tool_mapping_action(const Dictionary &p_args); // mcp_mapping.cpp
	static void add_mapping_action_tool_definition(Array &r_tools);
#endif
#ifdef MODULE_PANORAMA_ENABLED
	ToolResult tool_ui_action(const Dictionary &p_args); // mcp_panorama.cpp
	static void add_ui_action_tool_definition(Array &r_tools);
#endif
	/// @}

private:
	/// @name Helpers
	/// @{
	static Variant _json_to_variant(const Variant &p_json, Variant::Type p_type = Variant::NIL);
	static bool _set_property(Object *p_object, const String &p_property, const Variant &p_json, String &r_error);
	static double _bridge_timeout(const Dictionary &p_args);
	static ToolResult _bridge_result(const Dictionary &p_response);
	/// @}
};
