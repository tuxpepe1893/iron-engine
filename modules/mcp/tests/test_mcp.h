/**************************************************************************/
/*  test_mcp.h                                                            */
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

// MCP unit tests: the JSON-RPC protocol round trip, tool schemas (action enums), unknown-action errors, the iron_cli tool,
// engine_api targets and value encoding, resources and prompts, and MCPServer.register_tool.

#include "../mcp_protocol.h"
#include "../mcp_resources.h"
#include "../mcp_server.h"
#include "../mcp_tools.h"

#include "core/io/json.h"
#include "core/object/callable_mp.h"
#include "core/object/object.h"
#include "tests/test_macros.h"

#include "modules/modules_enabled.gen.h"

#if defined(TOOLS_ENABLED) && defined(MODULE_IRON_CLI_ENABLED)
#include "modules/iron_cli/iron_cli.h"
#endif

namespace TestMCP {

// Sends one request through the protocol and returns the parsed response.
inline Dictionary rpc(MCPProtocol &p_protocol, const String &p_method, const Dictionary &p_params = Dictionary(), int p_id = 1) {
	Dictionary request;
	request["jsonrpc"] = "2.0";
	request["id"] = p_id;
	request["method"] = p_method;
	request["params"] = p_params;
	String response = p_protocol.process_string(JSON::stringify(request));
	Variant parsed = JSON::parse_string(response);
	REQUIRE_MESSAGE(parsed.get_type() == Variant::DICTIONARY, "No JSON-RPC response for ", p_method, ": ", response);
	return parsed;
}

inline void handshake(MCPProtocol &p_protocol) {
	Dictionary params;
	params["protocolVersion"] = "2025-06-18";
	params["capabilities"] = Dictionary();
	Dictionary client;
	client["name"] = "doctest";
	client["version"] = "1";
	params["clientInfo"] = client;
	Dictionary response = rpc(p_protocol, "initialize", params);
	REQUIRE(response.has("result"));
	Dictionary notification;
	notification["jsonrpc"] = "2.0";
	notification["method"] = "notifications/initialized";
	CHECK(p_protocol.process_string(JSON::stringify(notification)).is_empty());
}

inline Dictionary call_tool(MCPProtocol &p_protocol, const String &p_name, const Dictionary &p_arguments) {
	Dictionary params;
	params["name"] = p_name;
	params["arguments"] = p_arguments;
	Dictionary response = rpc(p_protocol, "tools/call", params);
	REQUIRE(response.has("result"));
	return response["result"];
}

inline String text_of(const Dictionary &p_tool_result) {
	Array content = p_tool_result.get("content", Array());
	REQUIRE(content.size() >= 1);
	return Dictionary(content[0]).get("text", "");
}

// A handler object for register_tool.
class TestToolHandler : public Object {
	GDCLASS(TestToolHandler, Object);

public:
	int calls = 0;
	Variant handle(const Dictionary &p_arguments) {
		calls++;
		Dictionary out;
		out["echo"] = p_arguments.get("text", "");
		out["twice"] = int(p_arguments.get("n", 0)) * 2;
		return out;
	}
	// The type name of every argument, to see whether a number arrived as an int or a float.
	Variant echo_arguments(const Dictionary &p_arguments) {
		Dictionary out;
		for (const KeyValue<Variant, Variant> &kv : p_arguments) {
			out[kv.key] = Variant::get_type_name(kv.value.get_type()).to_lower();
		}
		return out;
	}
};

TEST_CASE("[MCP] Protocol handshake, capabilities and the tool list") {
	MCPProtocol protocol;

	SUBCASE("tools/list is refused before initialization") {
		Dictionary response = rpc(protocol, "tools/list");
		CHECK(response.has("error"));
	}
	SUBCASE("resources and prompts are refused before initialization too") {
		CHECK(rpc(protocol, "resources/list").has("error"));
		CHECK(rpc(protocol, "prompts/list").has("error"));
	}
	SUBCASE("initialize advertises only implemented capabilities") {
		Dictionary params;
		params["protocolVersion"] = "2025-06-18";
		Dictionary result = Dictionary(rpc(protocol, "initialize", params))["result"];
		CHECK(String(result["protocolVersion"]) == "2025-06-18");
		CHECK(String(Dictionary(result["serverInfo"])["name"]) == "iron-mcp");
		Dictionary caps = result["capabilities"];
		CHECK(caps.has("tools"));
		CHECK(caps.has("resources"));
		CHECK(caps.has("prompts"));
		CHECK_FALSE(caps.has("logging"));
		CHECK_FALSE(caps.has("completions"));
		CHECK_FALSE(bool(Dictionary(caps["resources"])["subscribe"]));
	}
	SUBCASE("ping and the tool list after the handshake") {
		handshake(protocol);
		CHECK(rpc(protocol, "ping").has("result"));
		Array tools = Dictionary(Dictionary(rpc(protocol, "tools/list"))["result"])["tools"];
		HashSet<String> names;
		for (int i = 0; i < tools.size(); i++) {
			names.insert(Dictionary(tools[i])["name"]);
		}
		for (const char *expected : { "scene_action", "resource_action", "code_intel", "project_config", "game_control", "engine_api" }) {
			CHECK_MESSAGE(names.has(expected), expected);
		}
#if defined(TOOLS_ENABLED) && defined(MODULE_IRON_CLI_ENABLED)
		CHECK(names.has("iron_cli"));
#endif
	}
	SUBCASE("unknown methods and unknown tools") {
		handshake(protocol);
		CHECK(rpc(protocol, "no/such/method").has("error"));
		Dictionary result = call_tool(protocol, "no_such_tool", Dictionary());
		CHECK(bool(result.get("isError", false)));
	}
}

TEST_CASE("[MCP] Every tool action is a JSON schema enum") {
	Array tools = MCPTools::get_tool_definitions();
	int with_actions = 0;
	for (int i = 0; i < tools.size(); i++) {
		Dictionary tool = tools[i];
		Dictionary props = Dictionary(tool["inputSchema"])["properties"];
		if (!props.has("action")) {
			// Only the iron_cli dispatcher (a command name instead of an action) has none.
			CHECK(String(tool["name"]) == "iron_cli");
			continue;
		}
		Dictionary action = props["action"];
		CHECK_MESSAGE(action.has("enum"), String(tool["name"]), " has no enum for action");
		if (action.has("enum")) {
			with_actions++;
			CHECK(Array(action["enum"]).size() > 0);
		}
	}
	CHECK(with_actions >= 6);

	auto actions_of = [&](const String &p_tool) {
		for (int i = 0; i < tools.size(); i++) {
			Dictionary tool = tools[i];
			if (tool["name"] == p_tool) {
				return Array(Dictionary(Dictionary(Dictionary(tool["inputSchema"])["properties"])["action"])["enum"]);
			}
		}
		return Array();
	};
	CHECK(actions_of("scene_action").has("get_node"));
	CHECK_FALSE(actions_of("scene_action").has("inspect"));
	// code_intel no longer advertises actions it does not implement.
	CHECK(actions_of("code_intel").has("search"));
	CHECK_FALSE(actions_of("code_intel").has("get_symbols"));
	CHECK_FALSE(actions_of("code_intel").has("validate"));
	CHECK(actions_of("game_control").has("input"));
	CHECK(actions_of("game_control").has("wait_frames"));
	CHECK(actions_of("project_config").has("run"));
	CHECK(actions_of("engine_api").has("step"));
	CHECK(actions_of("engine_api").has("find_nodes"));
}

TEST_CASE("[MCP] Unknown actions are errors") {
	MCPProtocol protocol;
	handshake(protocol);
	struct Case {
		const char *tool;
		const char *extra_key;
		const char *extra_value;
	};
	for (const Case &c : { Case{ "scene_action", "scene_path", "res://x.tscn" }, Case{ "resource_action", "path", "res://x.tres" }, Case{ "project_config", "x", "y" }, Case{ "code_intel", "x", "y" }, Case{ "game_control", "x", "y" }, Case{ "engine_api", "x", "y" } }) {
		Dictionary args;
		args["action"] = "definitely_not_an_action";
		args[c.extra_key] = c.extra_value;
		Dictionary result = call_tool(protocol, c.tool, args);
		CHECK_MESSAGE(bool(result.get("isError", false)), String(c.tool));
		CHECK_MESSAGE(text_of(result).contains("definitely_not_an_action"), String(c.tool));
		Dictionary structured = result.get("structuredContent", Dictionary());
		CHECK_MESSAGE(String(Dictionary(structured.get("error", Dictionary())).get("code", "")) == "unknown_action", String(c.tool));
	}

	SUBCASE("The unimplemented code_intel actions that used to be advertised") {
		for (const char *action : { "get_symbols", "validate" }) {
			Dictionary args;
			args["action"] = action;
			args["path"] = "res://Existing.cs";
			Dictionary result = call_tool(protocol, "code_intel", args);
			CHECK_MESSAGE(bool(result.get("isError", false)), action);
		}
	}
}

TEST_CASE("[MCP] engine_api targets, describe and value encoding") {
	MCPTools tools;
	auto run = [&](const Dictionary &p_args) { return tools.execute_tool("engine_api", p_args); };
	auto json_of = [](const MCPTools::ToolResult &p_result) -> Variant {
		REQUIRE(p_result.content.size() >= 1);
		return JSON::parse_string(Dictionary(p_result.content[0]).get("text", ""));
	};

	SUBCASE("describe adds enums, method flags and the inherited switch") {
		Dictionary args;
		args["action"] = "describe";
		args["target"] = "class:Node3D";
		MCPTools::ToolResult r = run(args);
		REQUIRE(r.success);
		Dictionary info = json_of(r);
		CHECK(String(info["class"]) == "Node3D");
		CHECK(Dictionary(info["enums"]).has("RotationEditMode"));
		CHECK(Dictionary(Dictionary(info["enums"])["RotationEditMode"]).has("values"));
		Array methods = info["methods"];
		bool has_flags = false;
		for (int i = 0; i < methods.size(); i++) {
			has_flags = has_flags || Dictionary(methods[i]).has("static");
		}
		CHECK(has_flags);

		args["inherited"] = false;
		Dictionary own = json_of(run(args));
		CHECK(Array(own["methods"]).size() < methods.size());
		CHECK_FALSE(Array(own["methods"]).is_empty());
	}
	SUBCASE("class: and static_call") {
		Dictionary args;
		args["action"] = "static_call";
		args["target"] = "class:Vector3";
		args["method"] = "__no_such__";
		MCPTools::ToolResult r = run(args);
		CHECK_FALSE(r.success);
		CHECK(r.error_code == "not_found");

		Dictionary missing;
		missing["action"] = "describe";
		missing["target"] = "class:NoSuchClass";
		CHECK(run(missing).error_code == "not_found");
	}
	SUBCASE("node, res and autoload targets that do not resolve are not_found") {
		for (const char *target : { "node:/root/Nope", "autoload:Nope", "res://definitely/missing.tres" }) {
			Dictionary args;
			args["action"] = "get";
			args["target"] = target;
			args["property"] = "name";
			MCPTools::ToolResult r = run(args);
			CHECK_MESSAGE(!r.success, target);
			CHECK_MESSAGE(r.error_code == "not_found", target);
			CHECK_MESSAGE(String(Dictionary(r.content[0])["text"]).begins_with("Error: [not_found]"), target);
		}
	}
	SUBCASE("inline:true returns math types as plain values; the default keeps handles") {
		Dictionary create;
		create["action"] = "create";
		create["class"] = "Node3D";
		Dictionary node = json_of(run(create));
		String handle = node["$handle"];

		Dictionary position;
		position["$type"] = "Vector3";
		position["arguments"] = Array({ 1, 2, 3 });
		Dictionary set;
		set["action"] = "set";
		set["target"] = handle;
		set["property"] = "position";
		set["value"] = position;
		REQUIRE(run(set).success);

		Dictionary get;
		get["action"] = "get";
		get["target"] = handle;
		get["property"] = "position";
		Dictionary legacy = json_of(run(get));
		CHECK(legacy.has("$handle"));
		CHECK(legacy.has("native"));

		get["inline"] = true;
		Dictionary plain = json_of(run(get));
		CHECK_FALSE(plain.has("$handle"));
		CHECK(String(plain["$type"]) == "Vector3");
		Array components = plain["arguments"];
		REQUIRE(components.size() == 3);
		CHECK(double(components[2]) == doctest::Approx(3.0));

		// A Basis (nine numbers) round-trips through the inline form.
		get["property"] = "basis";
		Dictionary basis = json_of(run(get));
		CHECK(String(basis["$type"]) == "Basis");
		CHECK(Array(basis["arguments"]).size() == 9);
		set["property"] = "basis";
		set["value"] = basis;
		CHECK(run(set).success);

		Dictionary release;
		release["action"] = "release";
		release["target"] = handle;
		CHECK(run(release).success);
	}
	SUBCASE("packed arrays are cut at 4096 elements when inline") {
		Dictionary call;
		call["action"] = "static_call";
		call["class"] = "Image";
		call["method"] = "create";
		call["arguments"] = Array({ 100, 100, false, 4 });
		call["inline"] = true;
		MCPTools::ToolResult image = run(call);
		REQUIRE(image.success);
		Dictionary image_handle = json_of(image);
		Dictionary data;
		data["action"] = "call";
		data["target"] = image_handle["$handle"];
		data["method"] = "get_data";
		data["inline"] = true;
		Dictionary packed = json_of(run(data));
		CHECK(String(packed["$type"]) == "PackedByteArray");
		CHECK(bool(packed["truncated"]));
		CHECK(int(packed["size"]) == 100 * 100 * 3);
		CHECK(Array(packed["arguments"]).size() == 4096);
	}
	SUBCASE("handles can be listed and released in bulk") {
		Dictionary create;
		create["action"] = "create";
		create["class"] = "Node3D";
		run(create);
		run(create);
		Dictionary list;
		list["action"] = "list_handles";
		Dictionary handles = json_of(run(list));
		CHECK(int(handles["count"]) >= 2);
		Dictionary release;
		release["action"] = "release_all";
		CHECK(int(Dictionary(json_of(run(release)))["released"]) >= 2);
		CHECK(int(Dictionary(json_of(run(list)))["count"]) == 0);
	}
	SUBCASE("step needs a host that owns the main loop") {
		Dictionary args;
		args["action"] = "step";
		args["frames"] = 2;
		MCPTools::ToolResult r = run(args);
		CHECK_FALSE(r.success);
		CHECK(r.error_code == "unavailable");
	}
	SUBCASE("max_chars cuts long results with a notice") {
		Dictionary args;
		args["action"] = "classes";
		args["limit"] = 500;
		args["max_chars"] = 1000;
		Dictionary cut = json_of(run(args));
		CHECK(bool(cut["truncated"]));
		CHECK(int(cut["total_chars"]) > 1000);
		CHECK(String(cut["text"]).length() == 1000);
	}
	SUBCASE("unknown actions carry a machine-readable code") {
		Dictionary args;
		args["action"] = "nope";
		CHECK(run(args).error_code == "unknown_action");
	}
}

TEST_CASE("[MCP] iron_cli runs CLI commands inside the engine") {
#if defined(TOOLS_ENABLED) && defined(MODULE_IRON_CLI_ENABLED)
	MCPProtocol protocol;
	handshake(protocol);

	SUBCASE("help returns the CLI schema without the api commands") {
		Dictionary args;
		args["command"] = "help";
		Dictionary result = call_tool(protocol, "iron_cli", args);
		CHECK_FALSE(bool(result.get("isError", false)));
		Dictionary envelope = JSON::parse_string(text_of(result));
		CHECK(bool(envelope["ok"]));
		Array commands = Dictionary(envelope["result"])["commands"];
		HashSet<String> names;
		for (int i = 0; i < commands.size(); i++) {
			names.insert(Dictionary(commands[i])["name"]);
		}
		CHECK(names.has("build"));
		CHECK(names.has("project create"));
		CHECK_FALSE(names.has("api call"));
	}
	SUBCASE("a command returns its envelope") {
		Dictionary args;
		args["command"] = "version";
		Dictionary result = call_tool(protocol, "iron_cli", args);
		CHECK_FALSE(bool(result.get("isError", false)));
		Dictionary envelope = JSON::parse_string(text_of(result));
		CHECK(bool(envelope["ok"]));
		CHECK(String(envelope["command"]) == "version");
	}
	SUBCASE("a failing command is an error result carrying the envelope") {
		Dictionary args;
		args["command"] = "class info";
		Dictionary cli_args;
		cli_args["class"] = "NoSuchClassAnywhere";
		args["args"] = cli_args;
		Dictionary result = call_tool(protocol, "iron_cli", args);
		CHECK(bool(result.get("isError", false)));
		Dictionary envelope = JSON::parse_string(text_of(result));
		CHECK_FALSE(bool(envelope["ok"]));
		CHECK(String(Dictionary(envelope["error"])["code"]) == "not_found");
	}
	SUBCASE("argv works and shell, batch and the api commands are refused") {
		Dictionary args;
		args["argv"] = Array({ "version" });
		CHECK_FALSE(bool(call_tool(protocol, "iron_cli", args).get("isError", false)));

		for (const char *command : { "shell", "batch", "mcp", "api singletons" }) {
			Dictionary refused;
			refused["command"] = command;
			Dictionary result = call_tool(protocol, "iron_cli", refused);
			CHECK_MESSAGE(bool(result.get("isError", false)), command);
			Dictionary envelope = JSON::parse_string(text_of(result));
			CHECK_MESSAGE(String(Dictionary(envelope["error"])["code"]) == "usage", command);
		}
	}
	SUBCASE("get_info returns what `project info` returns") {
		Dictionary args;
		args["action"] = "get_info";
		Dictionary result = call_tool(protocol, "project_config", args);
		// No project is loaded in the unit test process: the CLI reports it.
		CHECK(bool(result.get("isError", false)));
		Dictionary structured = result.get("structuredContent", Dictionary());
		CHECK(String(Dictionary(structured.get("error", Dictionary())).get("code", "")) == "no_project");
	}
	IronCLI::detach_running_engine();
#else
	WARN_MESSAGE(true, "The iron_cli module is not compiled in.");
#endif
}

TEST_CASE("[MCP] Resources and prompts") {
	MCPProtocol protocol;
	handshake(protocol);

	SUBCASE("resources/list and resources/templates/list") {
		Array resources = Dictionary(Dictionary(rpc(protocol, "resources/list"))["result"])["resources"];
		HashSet<String> uris;
		for (int i = 0; i < resources.size(); i++) {
			uris.insert(Dictionary(resources[i])["uri"]);
		}
		CHECK(uris.has("iron://api/singletons"));
		CHECK(uris.has("iron://game/log"));
		Array templates = Dictionary(Dictionary(rpc(protocol, "resources/templates/list"))["result"])["resourceTemplates"];
		bool has_class = false;
		for (int i = 0; i < templates.size(); i++) {
			has_class = has_class || String(Dictionary(templates[i])["uriTemplate"]) == "iron://api/class/{name}";
		}
		CHECK(has_class);
	}
	SUBCASE("resources/read of a class and of the singletons") {
		Dictionary params;
		params["uri"] = "iron://api/class/Node3D";
		Dictionary response = rpc(protocol, "resources/read", params);
		REQUIRE(response.has("result"));
		Dictionary content = Array(Dictionary(response["result"])["contents"])[0];
		CHECK(String(content["uri"]) == "iron://api/class/Node3D");
		CHECK(String(content["mimeType"]) == "application/json");
		Dictionary described = JSON::parse_string(content["text"]);
		CHECK(String(described["class"]) == "Node3D");

		params["uri"] = "iron://api/singletons";
		Dictionary singletons = rpc(protocol, "resources/read", params);
		CHECK(String(Dictionary(Array(Dictionary(singletons["result"])["contents"])[0])["text"]).contains("SceneTree"));
	}
	SUBCASE("an unknown resource is a JSON-RPC error -32002") {
		Dictionary params;
		params["uri"] = "iron://no/such/thing";
		Dictionary response = rpc(protocol, "resources/read", params, 7);
		REQUIRE(response.has("error"));
		CHECK(int(Dictionary(response["error"])["code"]) == -32002);
		CHECK(int(response["id"]) == 7);

		params["uri"] = "iron://api/class/NoSuchClass";
		CHECK(int(Dictionary(Dictionary(rpc(protocol, "resources/read", params))["error"])["code"]) == -32002);
	}
	SUBCASE("prompts/list and prompts/get") {
		Array prompts = Dictionary(Dictionary(rpc(protocol, "prompts/list"))["result"])["prompts"];
		HashSet<String> names;
		for (int i = 0; i < prompts.size(); i++) {
			names.insert(Dictionary(prompts[i])["name"]);
		}
		for (const char *expected : { "iron_new_feature", "iron_debug_game", "iron_add_physics_body", "iron_new_project" }) {
			CHECK_MESSAGE(names.has(expected), expected);
		}

		Dictionary params;
		params["name"] = "iron_new_feature";
		Dictionary arguments;
		arguments["name"] = "double jump";
		params["arguments"] = arguments;
		Dictionary response = rpc(protocol, "prompts/get", params);
		REQUIRE(response.has("result"));
		Dictionary message = Array(Dictionary(response["result"])["messages"])[0];
		CHECK(String(message["role"]) == "user");
		String text = Dictionary(message["content"])["text"];
		CHECK(text.contains("git worktree add"));
		CHECK(text.contains("Co-authored-by"));
		CHECK(text.contains("merge"));
		CHECK(text.contains("double jump"));

		params["arguments"] = Dictionary();
		Dictionary missing = rpc(protocol, "prompts/get", params);
		CHECK(int(Dictionary(missing["error"])["code"]) == -32602);

		// iron_new_project passes the co-author to `project create`, with or without an explicit model.
		params["name"] = "iron_new_project";
		arguments = Dictionary();
		arguments["directory"] = "/tmp/game";
		params["arguments"] = arguments;
		text = Dictionary(Dictionary(Array(Dictionary(Dictionary(rpc(protocol, "prompts/get", params))["result"])["messages"])[0])["content"])["text"];
		CHECK(text.contains("co_author: \"<model name> <noreply@vendor>\""));
		CHECK(text.contains("Co-authored-by trailer of the initial commit"));
		arguments["co_author"] = "Test Model 1 <noreply@example.invalid>";
		params["arguments"] = arguments;
		text = Dictionary(Dictionary(Array(Dictionary(Dictionary(rpc(protocol, "prompts/get", params))["result"])["messages"])[0])["content"])["text"];
		CHECK(text.contains("co_author: \"Test Model 1 <noreply@example.invalid>\""));
		params["name"] = "iron_new_feature";

		params["name"] = "no_such_prompt";
		CHECK(rpc(protocol, "prompts/get", params).has("error"));
	}
}

TEST_CASE("[MCP] Prompt feature names become safe slugs") {
	CHECK(MCPResources::make_slug("My Feature") == "my-feature");
	CHECK(MCPResources::make_slug("double jump") == "double-jump");
	CHECK(MCPResources::make_slug("a/b; rm -rf $HOME") == "a-b-rm-rf-home");
	CHECK(MCPResources::make_slug("\"quoted\"") == "quoted");
	CHECK(MCPResources::make_slug("  --lead and trail--  ") == "lead-and-trail");
	CHECK(MCPResources::make_slug("../../etc") == "etc");
	CHECK(MCPResources::make_slug("---") == "feature");
	CHECK(MCPResources::make_slug("") == "feature");
	CHECK(MCPResources::make_slug("$(`;|&)") == "feature");
	const String long_slug = MCPResources::make_slug(String("word ").repeat(30));
	CHECK(long_slug.length() <= 48);
	CHECK(!long_slug.ends_with("-"));
	CHECK(long_slug.begins_with("word-word"));
	CHECK(MCPResources::make_slug(String("a").repeat(47) + " b") == String("a").repeat(47));

	// The slug reaches the worktree path and the branch name of the prompt text.
	MCPProtocol protocol;
	handshake(protocol);
	Dictionary params;
	params["name"] = "iron_new_feature";
	Dictionary arguments;
	arguments["name"] = "a/b; rm -rf $HOME";
	params["arguments"] = arguments;
	Dictionary response = rpc(protocol, "prompts/get", params);
	REQUIRE(response.has("result"));
	String text = Dictionary(Dictionary(Array(Dictionary(response["result"])["messages"])[0])["content"])["text"];
	CHECK(text.contains("git worktree add ../<project>-a-b-rm-rf-home -b feature/a-b-rm-rf-home"));
	CHECK(!text.contains("feature/a/b"));
}

TEST_CASE("[MCP] MCPServer.register_tool adds tools") {
	MCPServer *server = MCPServer::get_singleton();
	REQUIRE(server != nullptr);
	TestToolHandler *handler = memnew(TestToolHandler);
	MCPProtocol protocol;
	handshake(protocol);

	Dictionary schema;
	schema["type"] = "object";
	Dictionary props;
	Dictionary text_prop;
	text_prop["type"] = "string";
	props["text"] = text_prop;
	schema["properties"] = props;

	REQUIRE(server->register_tool("doctest_echo", "Echoes its arguments", schema, callable_mp(handler, &TestToolHandler::handle)) == OK);
	CHECK(server->has_custom_tool("doctest_echo"));

	Array tools = Dictionary(Dictionary(rpc(protocol, "tools/list"))["result"])["tools"];
	bool listed = false;
	for (int i = 0; i < tools.size(); i++) {
		Dictionary tool = tools[i];
		if (tool["name"] == "doctest_echo") {
			listed = true;
			CHECK(String(tool["description"]) == "Echoes its arguments");
			CHECK(Dictionary(tool["inputSchema"]).has("properties"));
		}
	}
	CHECK(listed);

	Dictionary args;
	args["text"] = "hello";
	args["n"] = 21;
	Dictionary result = call_tool(protocol, "doctest_echo", args);
	CHECK_FALSE(bool(result.get("isError", false)));
	Dictionary returned = JSON::parse_string(text_of(result));
	CHECK(String(returned["echo"]) == "hello");
	CHECK(int(returned["twice"]) == 42);
	CHECK(handler->calls == 1);

	SUBCASE("built-in names and invalid handlers are refused") {
		ERR_PRINT_OFF;
		CHECK(server->register_tool("engine_api", "x", schema, callable_mp(handler, &TestToolHandler::handle)) == ERR_ALREADY_EXISTS);
		CHECK(server->register_tool("bad name!", "x", schema, callable_mp(handler, &TestToolHandler::handle)) == ERR_INVALID_PARAMETER);
		CHECK(server->register_tool("no_handler", "x", schema, Callable()) == ERR_INVALID_PARAMETER);
		ERR_PRINT_ON;
		CHECK_FALSE(server->has_custom_tool("no_handler"));
	}
	SUBCASE("a tool can be replaced and unregistered") {
		CHECK(server->register_tool("doctest_echo", "Second version", schema, callable_mp(handler, &TestToolHandler::handle)) == OK);
		Array again = MCPTools::get_tool_definitions();
		int count = 0;
		for (int i = 0; i < again.size(); i++) {
			if (Dictionary(again[i])["name"] == "doctest_echo") {
				count++;
				CHECK(String(Dictionary(again[i])["description"]) == "Second version");
			}
		}
		CHECK(count == 1);
	}

	CHECK(server->unregister_tool("doctest_echo") == OK);
	CHECK(server->unregister_tool("doctest_echo") == ERR_DOES_NOT_EXIST);
	CHECK(bool(call_tool(protocol, "doctest_echo", args).get("isError", false)));
	memdelete(handler);
}

TEST_CASE("[MCP] JSON-RPC integers reach the tools as integers") {
	MCPServer *server = MCPServer::get_singleton();
	REQUIRE(server != nullptr);
	TestToolHandler *handler = memnew(TestToolHandler);
	MCPProtocol protocol;
	handshake(protocol);
	Dictionary schema;
	schema["type"] = "object";
	REQUIRE(server->register_tool("doctest_types", "Returns its arguments", schema, callable_mp(handler, &TestToolHandler::echo_arguments)) == OK);

	// Written as text, so the numbers are exactly what a client sends.
	String request = R"({"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"doctest_types","arguments":{"depth":1,"ratio":1.0,"half":0.5,"big":1e3}}})";
	Variant response = JSON::parse_string(protocol.process_string(request));
	REQUIRE(response.get_type() == Variant::DICTIONARY);
	Dictionary result = Dictionary(response)["result"];
	REQUIRE_FALSE(bool(result.get("isError", false)));
	Dictionary types = JSON::parse_string(text_of(result));
	CHECK(String(types["depth"]) == "int");
	CHECK(String(types["ratio"]) == "float");
	CHECK(String(types["half"]) == "float");
	CHECK(String(types["big"]) == "float");

	CHECK(server->unregister_tool("doctest_types") == OK);
	memdelete(handler);
}

TEST_CASE("[MCP] Every failing tool call carries a structured error code") {
	MCPProtocol protocol;
	handshake(protocol);
	struct Case {
		const char *tool;
		const char *json;
		const char *code; // Empty: any code.
	};
	const Case cases[] = {
		{ "scene_action", R"({"action":"get_node","scene_path":"res://doctest_missing.tscn"})", "not_found" },
		{ "scene_action", R"({"action":"create","scene_path":"res://doctest_x.tscn","node_type":"NotAClass"})", "not_found" },
		{ "scene_action", R"({"action":"get_node","scene_path":"res://../x.tscn"})", "invalid_value" },
		{ "resource_action", R"({"action":"inspect","path":"res://doctest_missing.tres"})", "not_found" },
		{ "resource_action", R"({"action":"inspect_asset","path":"res://doctest_missing.png"})", "not_found" },
		{ "resource_action", R"({"action":"create","path":"res://doctest_x.tres","type":"NotAClass"})", "not_found" },
		{ "code_intel", R"({"action":"get_docs","query":"NotAClass"})", "not_found" },
		{ "code_intel", R"({"action":"search"})", "invalid_value" },
		{ "project_config", R"({"action":"read_file_res","path":"res://doctest_missing.txt"})", "not_found" },
		{ "project_config", R"({"action":"list_files","path":"res://doctest_missing_dir"})", "not_found" },
		{ "project_config", R"({"action":"add_input"})", "invalid_value" },
		{ "project_config", R"({"action":"add_autoload","setting":"A","path":"res://doctest_missing.cs"})", "not_found" },
		{ "game_control", R"({"action":"capture"})", "unavailable" },
		{ "engine_api", R"({"action":"describe","class":"NotAClass"})", "not_found" },
		{ "engine_api", R"({"action":"get","target":"node:/root/DoctestNothing","property":"name"})", "not_found" },
		{ "iron_cli", R"({"command":"frobnicate"})", "unknown_command" },
		{ "ui_action", R"({"action":"validate"})", "" },
		{ "mapping_action", R"({"action":"frobnicate"})", "" }, // The mapping editor is not running in doctest.
	};
	Array tools = MCPTools::get_builtin_tool_definitions();
	HashSet<String> covered;
	for (const Case &c : cases) {
		covered.insert(c.tool);
		Dictionary args = JSON::parse_string(c.json);
		Dictionary result = call_tool(protocol, c.tool, args);
		const String label = String(c.tool) + " " + c.json;
		if (String(c.tool) == "ui_action" && !bool(result.get("isError", false))) {
			continue; // Panorama is not compiled in or its server is not running here.
		}
		CHECK_MESSAGE(bool(result.get("isError", false)), label);
		Dictionary error = Dictionary(result.get("structuredContent", Dictionary())).get("error", Dictionary());
		CHECK_MESSAGE(!String(error.get("code", "")).is_empty(), label);
		CHECK_MESSAGE(!String(error.get("message", "")).is_empty(), label);
		if (!String(c.code).is_empty()) {
			CHECK_MESSAGE(String(error.get("code", "")) == c.code, label);
		}
	}
	for (int i = 0; i < tools.size(); i++) {
		const String name = Dictionary(tools[i])["name"];
		CHECK_MESSAGE(covered.has(name), "No failing call for the tool ", name);
	}
}

} // namespace TestMCP
