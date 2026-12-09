/**************************************************************************/
/* test_iron_cli.h                                                        */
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

#pragma once

// Iron CLI unit tests: argument parsing, the JSON envelope, the help schema, exit codes, value conversion,
// batch sessions and the Panorama reflection contract (against mock classes; the real module is never required).

#include "../iron_cli.h"
#include "../iron_cli_util.h"

#include "core/config/engine.h"
#include "core/io/dir_access.h"
#include "core/io/file_access.h"
#include "core/io/image.h"
#include "core/io/json.h"
#include "core/object/class_db.h"
#include "core/object/object.h"
#include "core/object/ref_counted.h"
#include "core/os/os.h"
#include "core/string/ustring.h"
#include "core/templates/hash_set.h"
#include "editor/project_manager/project_scaffold.h"
#include "scene/main/canvas_layer.h"
#include "scene/main/scene_tree.h"
#include "scene/main/window.h"
#include "tests/test_macros.h"
#include "tests/test_utils.h"

namespace TestIronCLI {

inline Vector<String> argv(std::initializer_list<const char *> p_args) {
	Vector<String> out;
	for (const char *a : p_args) {
		out.push_back(String::utf8(a));
	}
	return out;
}

inline Dictionary run(std::initializer_list<const char *> p_args) {
	return IronCLI::run_argv(argv(p_args));
}

inline String error_code(const Dictionary &p_env) {
	if (Variant(p_env["error"]).get_type() != Variant::DICTIONARY) {
		return String();
	}
	return Dictionary(p_env["error"])["code"];
}

inline int exit_code(const Dictionary &p_env) {
	if (Variant(p_env["error"]).get_type() != Variant::DICTIONARY) {
		return 0;
	}
	return Dictionary(p_env["error"])["exit_code"];
}

// ---------------------------------------------------------------------------- parsing

TEST_CASE("[IronCLI] Parsing resolves commands, positionals, flags and global options") {
	IronCLI::GlobalOptions g;
	IronCLI::Invocation inv;
	IronCLI::Result err;

	SUBCASE("Longest command path wins and positionals are typed") {
		REQUIRE(IronCLI::parse(argv({ "scene", "add-node", "res://a.tscn", "Node3D", "--name", "Player" }), g, inv, err));
		CHECK(inv.spec->name == "scene add-node");
		CHECK(String(inv.args["scene"]) == "res://a.tscn");
		CHECK(String(inv.args["type"]) == "Node3D");
		CHECK(String(inv.args["name"]) == "Player");
	}
	SUBCASE("Global flags are accepted anywhere and in --flag=value form") {
		REQUIRE(IronCLI::parse(argv({ "--format=text", "project", "info", "-C", "/tmp/x", "--pretty" }), g, inv, err));
		CHECK(inv.spec->name == "project info");
		CHECK(g.format == "text");
		CHECK(g.project == "/tmp/x");
		CHECK(g.pretty);
		IronCLI::GlobalOptions g2;
		IronCLI::Invocation inv2;
		REQUIRE(IronCLI::parse(argv({ "version", "--json", "--logs" }), g2, inv2, err));
		CHECK(g2.format == "json");
		CHECK(g2.logs);
	}
	SUBCASE("Integer flags are coerced; bad integers are usage errors") {
		REQUIRE(IronCLI::parse(argv({ "scene", "tree", "res://a.tscn", "--depth", "3" }), g, inv, err));
		CHECK(inv.args["depth"].get_type() == Variant::INT);
		CHECK(int(inv.args["depth"]) == 3);
		IronCLI::Invocation bad;
		CHECK_FALSE(IronCLI::parse(argv({ "scene", "tree", "res://a.tscn", "--depth", "three" }), g, bad, err));
		CHECK(err.error_code == "usage");
	}
	SUBCASE("Negative numbers are values, not flags") {
		REQUIRE(IronCLI::parse(argv({ "scene", "tree", "res://a.tscn", "--depth", "-1" }), g, inv, err));
		CHECK(int(inv.args["depth"]) == -1);
	}
	SUBCASE("Boolean flags take --x, --no-x and --x=false") {
		REQUIRE(IronCLI::parse(argv({ "project", "settings", "set", "a/b", "1", "--no-save" }), g, inv, err));
		CHECK_FALSE(bool(inv.args["save"]));
		IronCLI::Invocation inv2;
		REQUIRE(IronCLI::parse(argv({ "project", "settings", "set", "a/b", "1", "--save=false" }), g, inv2, err));
		CHECK_FALSE(bool(inv2.args["save"]));
		IronCLI::Invocation inv3;
		REQUIRE(IronCLI::parse(argv({ "project", "settings", "set", "a/b", "1" }), g, inv3, err));
		CHECK(bool(inv3.args["save"]));
	}
	SUBCASE("List flags accumulate") {
		REQUIRE(IronCLI::parse(argv({ "run", "--engine-arg", "--verbose", "--engine-arg=--debug-collisions" }), g, inv, err));
		Array list = inv.args["engine-arg"];
		REQUIRE(list.size() == 2);
		CHECK(String(list[0]) == "--verbose");
		CHECK(String(list[1]) == "--debug-collisions");
	}
	SUBCASE("Arguments after -- pass through untouched") {
		REQUIRE(IronCLI::parse(argv({ "run", "--quit-after", "5", "--", "--filter=Foo", "--format", "x" }), g, inv, err));
		CHECK(inv.spec->name == "run");
		REQUIRE(inv.passthrough.size() == 3);
		CHECK(inv.passthrough[0] == "--filter=Foo");
		CHECK(inv.passthrough[1] == "--format");
		CHECK(g.format.is_empty());
	}
	SUBCASE("-- is refused by commands without passthrough") {
		CHECK_FALSE(IronCLI::parse(argv({ "version", "--", "x" }), g, inv, err));
		CHECK(err.error_code == "usage");
	}
	SUBCASE("Unknown flags list the known ones") {
		CHECK_FALSE(IronCLI::parse(argv({ "scene", "tree", "res://a.tscn", "--bogus" }), g, inv, err));
		CHECK(err.error_code == "usage");
		CHECK(Dictionary(err.error_details).has("known_flags"));
	}
	SUBCASE("Missing required positionals and unexpected extras are usage errors") {
		CHECK_FALSE(IronCLI::parse(argv({ "scene", "tree" }), g, inv, err));
		CHECK(err.error_code == "usage");
		IronCLI::Result err2;
		IronCLI::Invocation inv2;
		CHECK_FALSE(IronCLI::parse(argv({ "version", "extra" }), g, inv2, err2));
		CHECK(err2.error_code == "usage");
	}
	SUBCASE("A group alone is a usage error that lists its subcommands") {
		CHECK_FALSE(IronCLI::parse(argv({ "scene" }), g, inv, err));
		CHECK(err.error_code == "usage");
		Array sub = Dictionary(err.error_details)["subcommands"];
		CHECK(sub.has("scene tree"));
	}
	SUBCASE("Unknown commands") {
		CHECK_FALSE(IronCLI::parse(argv({ "frobnicate" }), g, inv, err));
		CHECK(err.error_code == "unknown_command");
		CHECK(IronCLI::exit_code_for(err.error_code) == IronCLI::EXIT_USAGE);
	}
	SUBCASE("No command means help; --help asks for help on a command") {
		REQUIRE(IronCLI::parse(Vector<String>(), g, inv, err));
		CHECK(inv.spec->name == "help");
		IronCLI::Invocation inv2;
		REQUIRE(IronCLI::parse(argv({ "scene", "tree", "--help" }), g, inv2, err));
		CHECK(inv2.spec->name == "scene tree");
		CHECK(inv2.help_requested);
	}
	SUBCASE("Enum flags reject values outside their choices") {
		CHECK_FALSE(IronCLI::parse(argv({ "project", "create", "/tmp/p", "--renderer", "raytracer" }), g, inv, err));
		CHECK(err.error_code == "usage");
	}
}

TEST_CASE("[IronCLI] Shell requests accept argv arrays, argv objects and command objects") {
	IronCLI::GlobalOptions g;
	String name;

	SUBCASE("Bare argv array") {
		IronCLI::Invocation inv;
		IronCLI::Result err;
		Array req = { "scene", "tree", "res://a.tscn" };
		REQUIRE(IronCLI::parse_request(req, g, inv, name, err));
		CHECK(inv.spec->name == "scene tree");
	}
	SUBCASE("{argv: [...]}") {
		IronCLI::Invocation inv;
		IronCLI::Result err;
		Dictionary req;
		req["argv"] = Array({ "class", "info", "Node" });
		REQUIRE(IronCLI::parse_request(req, g, inv, name, err));
		CHECK(inv.spec->name == "class info");
		CHECK(String(inv.args["class"]) == "Node");
	}
	SUBCASE("{command, args} with underscore or dash keys and typed values") {
		IronCLI::Invocation inv;
		IronCLI::Result err;
		Dictionary args;
		args["scene"] = "res://a.tscn";
		args["depth"] = 2;
		args["properties"] = true;
		Dictionary req;
		req["command"] = "scene tree";
		req["args"] = args;
		REQUIRE(IronCLI::parse_request(req, g, inv, name, err));
		CHECK(inv.spec->name == "scene tree");
		CHECK(int(inv.args["depth"]) == 2);
		CHECK(bool(inv.args["properties"]));

		IronCLI::Invocation inv2;
		Dictionary args2;
		args2["dir"] = "/tmp/p";
		args2["no_main_scene"] = true;
		Dictionary req2;
		req2["command"] = "project create";
		req2["args"] = args2;
		REQUIRE(IronCLI::parse_request(req2, g, inv2, name, err));
		CHECK(bool(inv2.args["no-main-scene"]));
	}
	SUBCASE("Unknown argument names and malformed requests are rejected") {
		IronCLI::Invocation inv;
		IronCLI::Result err;
		Dictionary args;
		args["nope"] = 1;
		Dictionary req;
		req["command"] = "version";
		req["args"] = args;
		CHECK_FALSE(IronCLI::parse_request(req, g, inv, name, err));
		CHECK(err.error_code == "usage");

		IronCLI::Invocation inv2;
		IronCLI::Result err2;
		CHECK_FALSE(IronCLI::parse_request(42, g, inv2, name, err2));
		CHECK(err2.error_code == "invalid_request");
	}
}

// ---------------------------------------------------------------------------- envelope and exit codes

TEST_CASE("[IronCLI] Envelope shape") {
	SUBCASE("Success") {
		Dictionary env = run({ "version" });
		CHECK(bool(env["ok"]));
		CHECK(String(env["command"]) == "version");
		CHECK(Variant(env["error"]).get_type() == Variant::NIL);
		CHECK(Dictionary(env["result"]).has("version"));
		CHECK_FALSE(env.has("id"));
		// The envelope must serialize to JSON as-is.
		String text = IronCLI::format_envelope(env, "json", false);
		CHECK(text.ends_with("\n"));
		CHECK(text.count("\n") == 1);
		JSON json;
		CHECK(json.parse(text) == OK);
	}
	SUBCASE("Failure carries code, message and exit_code") {
		Dictionary env = run({ "class", "info", "NoSuchClassAnywhere" });
		CHECK_FALSE(bool(env["ok"]));
		Dictionary e = env["error"];
		CHECK(String(e["code"]) == "not_found");
		CHECK(int(e["exit_code"]) == IronCLI::EXIT_NOT_FOUND);
		CHECK_FALSE(String(e["message"]).is_empty());
	}
	SUBCASE("Request ids are echoed (integral JSON numbers stay integers)") {
		Dictionary req;
		req["id"] = 7.0;
		req["argv"] = Array({ "version" });
		Dictionary env = IronCLI::run_request(req);
		REQUIRE(env.has("id"));
		CHECK(Variant(env["id"]).get_type() == Variant::INT);
		CHECK(int(env["id"]) == 7);
		Dictionary req2;
		req2["id"] = "abc";
		req2["command"] = "nope";
		Dictionary env2 = IronCLI::run_request(req2);
		CHECK(String(env2["id"]) == "abc");
		CHECK(error_code(env2) == "unknown_command");
	}
	SUBCASE("Commands needing a project fail with no_project outside one") {
		if (!IronCLI::is_project_loaded()) {
			Dictionary env = run({ "project", "info" });
			CHECK(error_code(env) == "no_project");
			CHECK(exit_code(env) == IronCLI::EXIT_NO_PROJECT);
		}
	}
	SUBCASE("Text format") {
		Dictionary env = run({ "class", "info", "NoSuchClassAnywhere" });
		String text = IronCLI::format_envelope(env, "text", false);
		CHECK(text.begins_with("error[not_found]: "));
		Dictionary ok_env = run({ "version" });
		String ok_text = IronCLI::format_envelope(ok_env, "text", false);
		CHECK(ok_text.contains("version: "));
	}
}

TEST_CASE("[IronCLI] Exit codes are stable and documented") {
	CHECK(IronCLI::EXIT_OK == 0);
	CHECK(IronCLI::EXIT_ERROR == 1);
	CHECK(IronCLI::EXIT_USAGE == 2);
	CHECK(IronCLI::EXIT_NOT_FOUND == 3);
	CHECK(IronCLI::EXIT_NO_PROJECT == 4);
	CHECK(IronCLI::EXIT_UNAVAILABLE == 5);
	CHECK(IronCLI::EXIT_CHILD_FAILED == 6);
	CHECK(IronCLI::EXIT_TIMEOUT == 7);
	CHECK(IronCLI::EXIT_INTERNAL == 8);

	Dictionary exits = IronCLI::get_exit_codes();
	for (int i = 0; i <= 8; i++) {
		CHECK_MESSAGE(exits.has(itos(i)), "exit code ", i, " is not documented");
	}
	Dictionary codes = IronCLI::get_error_codes();
	CHECK(codes.size() > 0);
	for (const KeyValue<Variant, Variant> &kv : codes) {
		Dictionary info = kv.value;
		const int code = info["exit_code"];
		CHECK(IronCLI::exit_code_for(kv.key) == code);
		CHECK_MESSAGE(exits.has(itos(code)), "error code ", String(kv.key), " maps to an undocumented exit code");
	}
	CHECK(IronCLI::exit_code_for("usage") == IronCLI::EXIT_USAGE);
	CHECK(IronCLI::exit_code_for("not_found") == IronCLI::EXIT_NOT_FOUND);
	CHECK(IronCLI::exit_code_for("no_project") == IronCLI::EXIT_NO_PROJECT);
	CHECK(IronCLI::exit_code_for("unavailable") == IronCLI::EXIT_UNAVAILABLE);
	CHECK(IronCLI::exit_code_for("build_failed") == IronCLI::EXIT_CHILD_FAILED);
	CHECK(IronCLI::exit_code_for("timeout") == IronCLI::EXIT_TIMEOUT);
	CHECK(IronCLI::exit_code_for("internal") == IronCLI::EXIT_INTERNAL);
	CHECK(IronCLI::exit_code_for("something-new") == IronCLI::EXIT_ERROR);
}

// ---------------------------------------------------------------------------- server

TEST_CASE("[IronCLI] server builds a dedicated server command line") {
	IronCLI::GlobalOptions g;
	IronCLI::Invocation inv;
	IronCLI::Result err;
	REQUIRE(IronCLI::parse(argv({ "server", "--port", "27100", "--name", "EU 1", "--max-players", "8", "--password", "pw", "--transport", "webrtc", "--private", "--data", "mode=ctf", "--data", "region=eu", "--tickrate", "30", "--quit-after", "5", "--", "--game-flag" }), g, inv, err));
	CHECK(inv.spec->name == "server");
	CHECK(inv.spec->needs_project);

	List<String> args;
	Dictionary info;
	String error;
	REQUIRE(IronCLIServer::command_line(inv, true, args, info, error) == OK);
	Array a = IronCLIUtil::list_to_array(args);
	CHECK(a.has("--headless"));
	CHECK(a.has("--dedicated-server"));
	CHECK(a.has("--server-port=27100"));
	CHECK(a.has("--server-name=EU 1"));
	CHECK(a.has("--server-max-players=8"));
	CHECK(a.has("--server-password=pw"));
	CHECK(a.has("--server-transport=webrtc"));
	CHECK(a.has("--server-private"));
	CHECK(a.has("--server-data=mode=ctf"));
	CHECK(a.has("--server-data=region=eu"));
	CHECK(a.has("--server-tickrate=30"));
	CHECK_FALSE(a.has("--server-no-console"));
	CHECK(a.find("--quit-after") >= 0);
	CHECK(String(a[a.size() - 2]) == "--");
	CHECK(String(a[a.size() - 1]) == "--game-flag");
	CHECK(String(info["target"]) == "webrtc://127.0.0.1:27100");
	CHECK(int(info["port"]) == 27100);

	// Defaults, and no console for a detached or waited-on server.
	IronCLI::Invocation plain;
	REQUIRE(IronCLI::parse(argv({ "server" }), g, plain, err));
	List<String> plain_args;
	Dictionary plain_info;
	REQUIRE(IronCLIServer::command_line(plain, false, plain_args, plain_info, error) == OK);
	Array p = IronCLIUtil::list_to_array(plain_args);
	CHECK(p.has("--server-port=27015"));
	CHECK(p.has("--server-transport=enet"));
	CHECK(p.has("--server-no-console"));
	CHECK(String(plain_info["target"]) == "127.0.0.1:27015");

	// Bad values are usage errors.
	for (const char *bad : { "--port=70000", "--max-players=0", "--data=novalue", "--tickrate=0" }) {
		IronCLI::Invocation b;
		REQUIRE(IronCLI::parse(argv({ "server", bad }), g, b, err));
		List<String> b_args;
		Dictionary b_info;
		CHECK_MESSAGE(IronCLIServer::command_line(b, true, b_args, b_info, error) != OK, bad);
	}
	IronCLI::Invocation bad_transport;
	CHECK_FALSE(IronCLI::parse(argv({ "server", "--transport", "carrier-pigeon" }), g, bad_transport, err));
	CHECK(err.error_code == "usage");

	// --detach and --wait are exclusive, and an attached server cannot replace a batch session.
	Dictionary both = run({ "server", "--detach", "--wait" });
	CHECK(error_code(both) != String());
}

// ---------------------------------------------------------------------------- schema

TEST_CASE("[IronCLI] help --json describes every public command completely") {
	Dictionary schema = IronCLI::get_schema();
	CHECK(int(schema["schema_version"]) == 1);
	for (const char *key : { "envelope", "global_flags", "exit_codes", "error_codes", "values", "shell_protocol", "commands" }) {
		CHECK_MESSAGE(schema.has(key), "schema lacks ", key);
	}
	Array listed = schema["commands"];
	HashSet<String> names;
	for (int i = 0; i < listed.size(); i++) {
		Dictionary c = listed[i];
		const String name = c["name"];
		names.insert(name);
		CHECK_MESSAGE(!String(c["summary"]).is_empty(), name, " has no summary");
		CHECK_MESSAGE(!String(c["group"]).is_empty(), name, " has no group");
		CHECK_MESSAGE(Array(c["examples"]).size() > 0, name, " has no example");
		CHECK_MESSAGE(!String(c["output"]).is_empty(), name, " does not document its result");
		Array all_args = Array(c["positionals"]);
		all_args.append_array(Array(c["flags"]));
		for (int j = 0; j < all_args.size(); j++) {
			Dictionary a = all_args[j];
			CHECK_MESSAGE(!String(a["description"]).is_empty(), name, " argument ", String(a["name"]), " has no description");
			CHECK_MESSAGE(!String(a["type"]).is_empty(), name, " argument ", String(a["name"]), " has no type");
		}
	}
	for (const IronCLI::CommandSpec &spec : IronCLI::get_commands()) {
		CHECK_MESSAGE(spec.handler != nullptr, spec.name, " has no handler");
		if (spec.internal) {
			CHECK_MESSAGE(!names.has(spec.name), "internal command ", spec.name, " leaks into the schema");
		} else {
			CHECK_MESSAGE(names.has(spec.name), spec.name, " is missing from help --json");
			CHECK_MESSAGE(!IronCLI::get_help_text(&spec).is_empty(), spec.name, " has no help text");
		}
	}
	// The command set promised to agents.
	for (const char *required : { "help", "version", "doctor", "project create", "project info", "project settings get",
				 "project settings set", "project settings list", "project settings unset", "project input add", "editor", "run", "import", "build",
				 "export presets", "export preset add", "export preset remove", "export templates install", "export", "test engine", "test project", "scene new", "scene tree", "scene add-node",
				 "scene remove-node", "scene set", "scene get", "scene instance", "scene list", "scene save", "node get",
				 "node set", "resource create", "resource info", "resource set", "resource list", "class list", "class info",
				 "doc", "api call", "api get", "api set", "exec", "ui validate", "ui dump", "ui eval", "ui render", "ui types",
				 "ui css", "ui jsapi", "ui install-menus", "mcp", "batch", "shell", "render", "script new", "script list",
				 "script reload", "api step", "api tree", "api find", "game start", "game status", "game stop", "game log",
				 "game capture", "game input", "game tree", "game wait" }) {
		CHECK_MESSAGE(names.has(String(required)), "missing command: ", required);
	}
}

TEST_CASE("[IronCLI] Commands that cannot run through the MCP iron_cli tool are exactly the api and exec commands, and the game commands only for another project") {
	for (const IronCLI::CommandSpec &spec : IronCLI::get_commands()) {
		if (spec.internal) {
			continue;
		}
		const bool hidden = spec.name.begins_with("api ") || spec.name == "exec";
		const bool other_project_only = spec.name.begins_with("game ");
		CHECK_MESSAGE(spec.mcp_hidden == hidden, spec.name, " has an unexpected mcp_hidden value");
		CHECK_MESSAGE(spec.mcp_other_project_only == other_project_only, spec.name, " has an unexpected mcp_other_project_only value");
	}
}

TEST_CASE("[IronCLI] The MCP refusal lets the game commands through only for another project") {
	const IronCLI::CommandSpec *game_start = IronCLI::find_command("game start");
	const IronCLI::CommandSpec *api_call = IronCLI::find_command("api call");
	const IronCLI::CommandSpec *build = IronCLI::find_command("build");
	REQUIRE(game_start);
	REQUIRE(api_call);
	REQUIRE(build);
	IronCLI::Result r;
	CHECK_FALSE(IronCLI::check_mcp_allowed(game_start, r));
	CHECK(r.error_message.contains("another project"));
	IronCLI::Result other;
	CHECK(IronCLI::check_mcp_allowed(game_start, other, true));
	IronCLI::Result hidden;
	CHECK_FALSE(IronCLI::check_mcp_allowed(api_call, hidden, true));
	IronCLI::Result plain;
	CHECK(IronCLI::check_mcp_allowed(build, plain));
}

TEST_CASE("[IronCLI] game, render and script commands parse their flags") {
	IronCLI::GlobalOptions g;
	IronCLI::Invocation inv;
	IronCLI::Result err;

	REQUIRE(IronCLI::parse(argv({ "game", "start", "--render", "background", "--fixed-fps", "30", "--", "--seed=4" }), g, inv, err));
	CHECK(inv.spec->name == "game start");
	CHECK(String(inv.args["render"]) == "background");
	CHECK(int(inv.args["fixed-fps"]) == 30);
	CHECK(inv.passthrough.size() == 1);

	IronCLI::Invocation bad;
	CHECK_FALSE(IronCLI::parse(argv({ "game", "start", "--render", "carrier-pigeon" }), g, bad, err));
	CHECK(err.error_code == "usage");

	IronCLI::Invocation input;
	REQUIRE(IronCLI::parse(argv({ "game", "input", "--key", "Space", "--wait-frames", "2" }), g, input, err));
	CHECK(String(input.args["key"]) == "Space");
	CHECK(int(input.args["wait-frames"]) == 2);

	IronCLI::Invocation api;
	REQUIRE(IronCLI::parse(argv({ "api", "step", "--frames", "5", "--physics", "--context", "game" }), g, api, err));
	CHECK(int(api.args["frames"]) == 5);
	CHECK(bool(api.args["physics"]));
	CHECK(String(api.args["context"]) == "game");

	IronCLI::Invocation render;
	REQUIRE(IronCLI::parse(argv({ "render", "res://main.tscn", "out.png", "--size", "640x360" }), g, render, err));
	CHECK(String(render.args["scene"]) == "res://main.tscn");
	CHECK(String(render.args["output"]) == "out.png");

	IronCLI::Invocation script;
	REQUIRE(IronCLI::parse(argv({ "script", "new", "res://Hero.cs", "--base", "CharacterBody3D" }), g, script, err));
	CHECK(String(script.args["base"]) == "CharacterBody3D");
}

TEST_CASE("[IronCLI] game and script commands need a project") {
	if (IronCLI::is_project_loaded()) {
		return; // The suite normally runs without a project.
	}
	for (const char *command : { "status", "stop", "log", "tree" }) {
		Dictionary env = run({ "game", command });
		CHECK_MESSAGE(error_code(env) == "no_project", "game ", command);
	}
	CHECK(error_code(run({ "script", "list" })) == "no_project");
	CHECK(error_code(run({ "render", "res://a.tscn", "a.png" })) == "no_project");
}

TEST_CASE("[IronCLI] help output") {
	Dictionary env = run({ "--format", "json", "help", "scene", "tree" });
	REQUIRE(bool(env["ok"]));
	Dictionary d = env["result"];
	CHECK(String(d["name"]) == "scene tree");
	CHECK(String(d["text"]).contains("iron scene tree"));

	Dictionary group = run({ "--format", "json", "help", "scene" });
	REQUIRE(bool(group["ok"]));
	CHECK(Array(Dictionary(group["result"])["commands"]).size() > 3);

	Dictionary missing = run({ "help", "no-such-command" });
	CHECK(error_code(missing) == "not_found");
}

// ---------------------------------------------------------------------------- values

TEST_CASE("[IronCLI] Value conversion") {
	SUBCASE("Command-line literals") {
		CHECK(IronCLI::parse_value_text("42").get_type() == Variant::INT);
		CHECK(IronCLI::parse_value_text("1.5").get_type() == Variant::FLOAT);
		CHECK(IronCLI::parse_value_text("true").get_type() == Variant::BOOL);
		CHECK(IronCLI::parse_value_text("\"quoted\"") == Variant("quoted"));
		CHECK(IronCLI::parse_value_text("plain words") == Variant("plain words"));
		CHECK(IronCLI::parse_value_text("Vector3(1, 2, 3)") == Variant(Vector3(1, 2, 3)));
		CHECK(IronCLI::parse_value_text("Color(1, 0, 0, 1)") == Variant(Color(1, 0, 0, 1)));
		CHECK(IronCLI::parse_value_text("&\"name\"").get_type() == Variant::STRING_NAME);
		CHECK(IronCLI::parse_value_text("^\"A/B\"").get_type() == Variant::NODE_PATH);
		CHECK(IronCLI::parse_value_text("[1, 2]").get_type() == Variant::ARRAY);
	}
	SUBCASE("to_json and from_json round-trip builtin types") {
		const Variant values[] = { Vector3(1, 2, 3), Color(0.5, 0.25, 1, 1), Transform3D(), Vector2i(4, 5), Rect2(1, 2, 3, 4), PackedVector3Array({ Vector3(1, 1, 1) }) };
		for (const Variant &v : values) {
			Variant j = IronCLI::to_json(v);
			CHECK(j.get_type() == Variant::DICTIONARY);
			// What agents receive must survive a trip through JSON text.
			JSON json;
			REQUIRE(json.parse(JSON::stringify(j)) == OK);
			String err;
			Variant back = IronCLI::from_json(json.get_data(), v.get_type(), err);
			CHECK_MESSAGE(err.is_empty(), err);
			CHECK_MESSAGE(back == v, Variant::get_type_name(v.get_type()));
		}
		CHECK(IronCLI::to_json(StringName("x")).get_type() == Variant::STRING);
		CHECK(IronCLI::to_json(NodePath("A/B")) == Variant("A/B"));
	}
	SUBCASE("from_json converts plain JSON to the target type") {
		String err;
		CHECK(IronCLI::from_json(Array({ 1, 2, 3 }), Variant::VECTOR3, err) == Variant(Vector3(1, 2, 3)));
		Dictionary xyz;
		xyz["x"] = 1;
		xyz["y"] = 2;
		xyz["z"] = 3;
		CHECK(IronCLI::from_json(xyz, Variant::VECTOR3, err) == Variant(Vector3(1, 2, 3)));
		CHECK(IronCLI::from_json("Vector2(3, 4)", Variant::VECTOR2, err) == Variant(Vector2(3, 4)));
		CHECK(IronCLI::from_json(2.0, Variant::INT, err).get_type() == Variant::INT);
		CHECK(err.is_empty());
	}
	SUBCASE("Integer arguments accept integral numbers and integral text") {
		IronCLI::ArgSpec spec;
		spec.name = "depth";
		spec.type = IronCLI::ARG_INT;
		String err;
		for (const Variant &value : { Variant(3), Variant(3.0), Variant("3"), Variant("3.0"), Variant(" 3.0 ") }) {
			Variant out = IronCLI::coerce_arg(spec, value, err);
			CHECK_MESSAGE(err.is_empty(), err);
			CHECK(out.get_type() == Variant::INT);
			CHECK(int(out) == 3);
		}
		for (const Variant &value : { Variant(3.5), Variant("3.5"), Variant("three"), Variant("") }) {
			String bad;
			IronCLI::coerce_arg(spec, value, bad);
			CHECK_MESSAGE(bad.contains("expects an integer"), String(value));
		}
	}
	SUBCASE("Inline resources") {
		Dictionary props;
		props["interpolation_mode"] = 1;
		Dictionary d;
		d["$type"] = "Gradient";
		d["properties"] = props;
		String err;
		Variant v = IronCLI::from_json(d, Variant::OBJECT, err);
		CHECK(err.is_empty());
		Object *res = v;
		REQUIRE(Object::cast_to<Resource>(res) != nullptr);
		CHECK(int(res->get("interpolation_mode")) == 1);
		Dictionary bad;
		bad["$type"] = "DefinitelyNotAType";
		String err2;
		IronCLI::from_json(bad, Variant::OBJECT, err2);
		CHECK(err2.contains("Unknown $type"));
	}
}

// ---------------------------------------------------------------------------- sessions

TEST_CASE("[IronCLI] batch runs many requests and reports each") {
	const String path = TestUtils::get_temp_path("iron_cli_batch.jsonl");
	DirAccess::make_dir_recursive_absolute(path.get_base_dir());
	{
		Ref<FileAccess> f = FileAccess::open(path, FileAccess::WRITE);
		REQUIRE(f.is_valid());
		f->store_line("# comment lines and blank lines are skipped");
		f->store_line("");
		f->store_line("[\"version\"]");
		f->store_line("{\"id\": \"x\", \"command\": \"class info\", \"args\": {\"class\": \"Node\"}}");
		f->store_line("class info NoSuchClassAnywhere");
		f->store_line("{\"command\": \"shell\"}");
		f->store_line("not json {");
	}
	Dictionary env = IronCLI::run_argv(argv({ "batch", path.utf8().get_data() }));
	CHECK_FALSE(bool(env["ok"]));
	CHECK(error_code(env) == "failed");
	Dictionary result = env["result"];
	CHECK(int(result["count"]) == 5);
	CHECK(int(result["succeeded"]) == 2);
	CHECK(int(result["failed"]) == 3);
	Array responses = result["responses"];
	REQUIRE(responses.size() == 5);
	CHECK(String(Dictionary(responses[1])["id"]) == "x");
	CHECK(error_code(responses[2]) == "not_found");
	CHECK(error_code(responses[3]) == "usage"); // No nested sessions.
	CHECK(IronCLI::get_session_depth() == 0);

	Dictionary stop = IronCLI::run_argv(argv({ "batch", path.utf8().get_data(), "--stop-on-error" }));
	CHECK(int(Dictionary(stop["result"])["count"]) == 3);

	Dictionary missing = run({ "batch", "/definitely/not/here.jsonl" });
	CHECK(error_code(missing) == "not_found");
	DirAccess::remove_absolute(path);
}

// ---------------------------------------------------------------------------- Panorama (reflection only)

class IronCLITestPanoramaServer : public Object {
	GDCLASS(IronCLITestPanoramaServer, Object);

protected:
	static void _bind_methods() {
		ClassDB::bind_method(D_METHOD("validate_layout", "path"), &IronCLITestPanoramaServer::validate_layout);
		ClassDB::bind_method(D_METHOD("get_panel_types"), &IronCLITestPanoramaServer::get_panel_types);
		ClassDB::bind_method(D_METHOD("get_supported_css_properties"), &IronCLITestPanoramaServer::get_supported_css_properties);
		ClassDB::bind_method(D_METHOD("get_js_api"), &IronCLITestPanoramaServer::get_js_api);
	}

public:
	Dictionary validate_layout(const String &p_path) {
		Dictionary d;
		const bool bad = p_path.get_file().begins_with("bad");
		d["ok"] = !bad;
		Array errors;
		if (bad) {
			Dictionary e;
			e["line"] = 3;
			e["message"] = "unknown panel type";
			errors.push_back(e);
		}
		d["errors"] = errors;
		d["warnings"] = Array();
		return d;
	}
	PackedStringArray get_panel_types() { return PackedStringArray({ "Panel", "Label", "Button" }); }
	Dictionary get_supported_css_properties() {
		Dictionary d;
		d["width"] = "length";
		d["color"] = "color";
		return d;
	}
	Dictionary get_js_api() {
		Dictionary d;
		d["$"] = "function";
		return d;
	}
};

class IronCLITestPanoramaPanel : public RefCounted {
	GDCLASS(IronCLITestPanoramaPanel, RefCounted);

protected:
	static void _bind_methods() {
		ClassDB::bind_method(D_METHOD("get_id"), &IronCLITestPanoramaPanel::get_id);
	}

public:
	String id;
	String get_id() const { return id; }
};

class IronCLITestPanoramaView : public CanvasLayer {
	GDCLASS(IronCLITestPanoramaView, CanvasLayer);

	String layout;
	Vector2i size;
	int clicks = 0;
	Array errors;

protected:
	static void _bind_methods() {
		ClassDB::bind_method(D_METHOD("load_layout", "path"), &IronCLITestPanoramaView::load_layout);
		ClassDB::bind_method(D_METHOD("update_layout", "size"), &IronCLITestPanoramaView::update_layout);
		ClassDB::bind_method(D_METHOD("dump_tree", "computed_styles"), &IronCLITestPanoramaView::dump_tree);
		ClassDB::bind_method(D_METHOD("run_script", "js"), &IronCLITestPanoramaView::run_script);
		ClassDB::bind_method(D_METHOD("render_to_image", "size"), &IronCLITestPanoramaView::render_to_image);
		ClassDB::bind_method(D_METHOD("get_errors"), &IronCLITestPanoramaView::get_errors);
		ClassDB::bind_method(D_METHOD("simulate_click", "panel_id"), &IronCLITestPanoramaView::simulate_click);
		ClassDB::bind_method(D_METHOD("query", "selector"), &IronCLITestPanoramaView::query);
	}

public:
	int load_layout(const String &p_path) {
		layout = p_path;
		if (p_path.get_file().begins_with("broken")) {
			errors.push_back("parse error");
			return ERR_PARSE_ERROR;
		}
		return OK;
	}
	void update_layout(const Vector2i &p_size) { size = p_size; }
	Dictionary dump_tree(bool p_computed_styles) {
		Dictionary root;
		root["type"] = "Panel";
		root["id"] = "root";
		root["inside_tree"] = is_inside_tree();
		root["size"] = size;
		root["clicks"] = clicks;
		if (p_computed_styles) {
			Dictionary style;
			style["width"] = "100%";
			root["style"] = style;
		}
		return root;
	}
	Variant run_script(const String &p_js) { return p_js == "1 + 1" ? Variant(2) : Variant(p_js.length()); }
	Ref<Image> render_to_image(const Vector2i &p_size) {
		return Image::create_empty(p_size.x, p_size.y, false, Image::FORMAT_RGBA8);
	}
	Array get_errors() { return errors; }
	bool simulate_click(const String &p_id) {
		if (p_id == "play") {
			clicks++;
			return true;
		}
		return false;
	}
	Array query(const String &p_selector) {
		Array out;
		Ref<IronCLITestPanoramaPanel> p;
		p.instantiate();
		p->id = p_selector.trim_prefix("#");
		out.push_back(p);
		return out;
	}
};

// Points the CLI at the mock classes for the lifetime of the scope.
struct MockPanorama {
	String old_server;
	String old_view;
	IronCLITestPanoramaServer *server = nullptr;
	MockPanorama() {
		GDREGISTER_CLASS(IronCLITestPanoramaServer);
		GDREGISTER_CLASS(IronCLITestPanoramaPanel);
		GDREGISTER_CLASS(IronCLITestPanoramaView);
		server = memnew(IronCLITestPanoramaServer);
		Engine::get_singleton()->add_singleton(Engine::Singleton("IronCLITestPanoramaServer", server));
		old_server = IronCLIUtil::panorama_server_name;
		old_view = IronCLIUtil::panorama_view_class;
		IronCLIUtil::panorama_server_name = "IronCLITestPanoramaServer";
		IronCLIUtil::panorama_view_class = "IronCLITestPanoramaView";
	}
	~MockPanorama() {
		IronCLIUtil::panorama_server_name = old_server;
		IronCLIUtil::panorama_view_class = old_view;
		Engine::get_singleton()->remove_singleton("IronCLITestPanoramaServer");
		memdelete(server);
	}
};

inline String write_layout(const String &p_name) {
	const String path = TestUtils::get_temp_path(p_name);
	DirAccess::make_dir_recursive_absolute(path.get_base_dir());
	Ref<FileAccess> f = FileAccess::open(path, FileAccess::WRITE);
	if (f.is_valid()) {
		f->store_string("<root><Panel id=\"play\"/></root>\n");
	}
	return path;
}

TEST_CASE("[SceneTree][IronCLI] ui commands report a missing Panorama module cleanly") {
	const String old_server = IronCLIUtil::panorama_server_name;
	const String old_view = IronCLIUtil::panorama_view_class;
	IronCLIUtil::panorama_server_name = "IronCLINoSuchServer";
	IronCLIUtil::panorama_view_class = "IronCLINoSuchView";
	const String layout = write_layout("iron_cli_layout.xml");
	for (const char *cmd : { "types", "css", "jsapi" }) {
		Dictionary env = run({ "ui", cmd });
		CHECK(error_code(env) == "unavailable");
		CHECK(exit_code(env) == IronCLI::EXIT_UNAVAILABLE);
		CHECK(String(Dictionary(env["error"])["message"]) == "panorama module not available");
	}
	Dictionary env = IronCLI::run_argv(argv({ "ui", "dump", layout.utf8().get_data() }));
	CHECK(error_code(env) == "unavailable");
	CHECK(String(Dictionary(env["error"])["message"]) == "panorama module not available");
	CHECK_FALSE(IronCLIUtil::panorama_available());
	IronCLIUtil::panorama_server_name = old_server;
	IronCLIUtil::panorama_view_class = old_view;
	DirAccess::remove_absolute(layout);
}

TEST_CASE("[SceneTree][IronCLI] ui commands drive Panorama through the reflection contract") {
	MockPanorama mock;
	REQUIRE(IronCLIUtil::panorama_available());
	const String layout = write_layout("iron_cli_layout.xml");
	const String bad = write_layout("bad_layout.xml");
	const String broken = write_layout("broken_layout.xml");
	const CharString layout_c = layout.utf8();

	SUBCASE("Server queries") {
		Dictionary types = run({ "ui", "types" });
		REQUIRE(bool(types["ok"]));
		CHECK(int(Dictionary(types["result"])["count"]) == 3);
		Dictionary css = run({ "ui", "css" });
		REQUIRE(bool(css["ok"]));
		CHECK(Dictionary(Dictionary(css["result"])["properties"]).has("width"));
		Dictionary js = run({ "ui", "jsapi" });
		REQUIRE(bool(js["ok"]));
	}
	SUBCASE("validate passes good layouts and fails bad ones with the errors attached") {
		Dictionary good = IronCLI::run_argv(argv({ "ui", "validate", layout_c.get_data() }));
		CHECK(bool(good["ok"]));
		Dictionary failed = IronCLI::run_argv(argv({ "ui", "validate", bad.utf8().get_data() }));
		CHECK(error_code(failed) == "failed");
		CHECK(Array(Dictionary(failed["result"])["errors"]).size() == 1);
		Dictionary missing = run({ "ui", "validate", "/no/such/layout.xml" });
		CHECK(error_code(missing) == "not_found");
	}
	SUBCASE("dump loads the view into the tree, sizes it and clicks") {
		Dictionary env = IronCLI::run_argv(argv({ "ui", "dump", layout_c.get_data(), "--size", "640x360", "--computed-styles", "--click", "play" }));
		REQUIRE(bool(env["ok"]));
		Dictionary tree = Dictionary(env["result"])["tree"];
		CHECK(bool(tree["inside_tree"]));
		String conv_err;
		CHECK(IronCLI::from_json(tree["size"], Variant::VECTOR2I, conv_err) == Variant(Vector2i(640, 360)));
		CHECK(int(tree["clicks"]) == 1);
		CHECK(tree.has("style"));
		Dictionary bad_click = IronCLI::run_argv(argv({ "ui", "dump", layout_c.get_data(), "--click", "nope" }));
		CHECK(error_code(bad_click) == "not_found");
		Dictionary bad_size = IronCLI::run_argv(argv({ "ui", "dump", layout_c.get_data(), "--size", "big" }));
		CHECK(error_code(bad_size) == "usage");
		Dictionary load_failed = IronCLI::run_argv(argv({ "ui", "dump", broken.utf8().get_data() }));
		CHECK(error_code(load_failed) == "failed");
	}
	SUBCASE("eval returns the script value and queried panels") {
		Dictionary env = IronCLI::run_argv(argv({ "ui", "eval", layout_c.get_data(), "1 + 1", "--query", "#play" }));
		REQUIRE(bool(env["ok"]));
		Dictionary r = env["result"];
		CHECK(int(r["value"]) == 2);
		Array q = r["query"];
		REQUIRE(q.size() == 1);
		CHECK(String(Dictionary(q[0])["id"]) == "play");
	}
	SUBCASE("The render child writes a PNG") {
		const String png = TestUtils::get_temp_path("iron_cli_render.png");
		Dictionary env = IronCLI::run_argv(argv({ "__ui-render", layout_c.get_data(), png.utf8().get_data(), "--size", "32x16" }));
		REQUIRE_MESSAGE(bool(env["ok"]), IronCLI::format_envelope(env, "json", false));
		Ref<Image> img = Image::load_from_file(png);
		REQUIRE(img.is_valid());
		CHECK(img->get_size() == Vector2i(32, 16));
		DirAccess::remove_absolute(png);
	}
	// The mock view is freed with the command; nothing is left in the tree.
	CHECK(SceneTree::get_singleton()->get_root()->get_child_count() == 0);
	DirAccess::remove_absolute(layout);
	DirAccess::remove_absolute(bad);
	DirAccess::remove_absolute(broken);
}

TEST_CASE("[IronCLI] NuGet.Config ignored by a .gitignore above the project folder counts as ignored") {
	if (IronProjectScaffold::find_git().is_empty()) {
		MESSAGE("git is not installed: skipped.");
		return;
	}
	const String repo = TestUtils::get_temp_path("iron-cli-nuget-ignore-" + itos(OS::get_singleton()->get_ticks_usec()));
	const String project = repo.path_join("games/nested");
	DirAccess::make_dir_recursive_absolute(project);
	List<String> args;
	args.push_back("-C");
	args.push_back(repo);
	args.push_back("init");
	args.push_back("-q");
	String out;
	int exit_code = -1;
	OS::get_singleton()->execute(IronProjectScaffold::find_git(), args, &out, &exit_code, true);
	REQUIRE(exit_code == 0);

	// Nothing ignores it yet.
	CHECK_FALSE(IronCLIUtil::gitignore_ignores_nuget_config(project));
	// The repository root's .gitignore, not the project's own (#242).
	{
		Ref<FileAccess> f = FileAccess::open(repo.path_join(".gitignore"), FileAccess::WRITE);
		f->store_string("NuGet.Config\n");
	}
	CHECK(IronCLIUtil::gitignore_ignores_nuget_config(project));
	// Without git, the project folder's own .gitignore is the fallback.
	IronProjectScaffold::set_git_override("-");
	CHECK_FALSE(IronCLIUtil::gitignore_ignores_nuget_config(project));
	{
		Ref<FileAccess> f = FileAccess::open(project.path_join(".gitignore"), FileAccess::WRITE);
		f->store_string("/NuGet.Config\n");
	}
	CHECK(IronCLIUtil::gitignore_ignores_nuget_config(project));
	IronProjectScaffold::set_git_override(String());
}

} // namespace TestIronCLI
