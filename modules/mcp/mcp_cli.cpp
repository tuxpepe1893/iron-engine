/**************************************************************************/
/*  mcp_cli.cpp                                                           */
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

#include "modules/modules_enabled.gen.h"

#if defined(TOOLS_ENABLED) && defined(MODULE_IRON_CLI_ENABLED)

#include "mcp_tools.h"

#include "core/io/json.h"
#include "core/math/math_funcs.h"

#include "modules/iron_cli/iron_cli.h"
#include "modules/iron_cli/iron_cli_util.h"

Dictionary MCPTools::run_cli_request(const Dictionary &p_request) {
	IronCLI::attach_running_engine();
	return IronCLI::run_request(p_request);
}

// The argument vector a {command, args} request stands for, so it can run in a child engine.
static bool _request_to_argv(const String &p_command, const Dictionary &p_args, Vector<String> &r_argv, String &r_error) {
	const IronCLI::CommandSpec *spec = IronCLI::find_command(p_command);
	if (!spec) {
		r_error = "Unknown command '" + p_command + "'";
		return false;
	}
	// JSON-RPC numbers arrive as doubles, so 1 is 1.0 here: write an integral number as an integer, which is what
	// `--depth 1` means, and not as "1.0", which an integer flag would refuse.
	auto text = [](const Variant &p_value) -> String {
		if (p_value.get_type() == Variant::STRING) {
			return p_value;
		}
		if (p_value.get_type() == Variant::FLOAT) {
			const double number = p_value;
			if (Math::abs(number) < 9.0e15 && Math::floor(number) == number) {
				return itos((int64_t)number);
			}
		}
		return JSON::stringify(p_value);
	};
	for (const String &word : spec->name.split(" ")) {
		r_argv.push_back(word);
	}
	HashSet<String> used;
	for (const IronCLI::ArgSpec &pos : spec->positionals) {
		for (const String &key : { pos.name, pos.name.replace("-", "_") }) {
			if (!p_args.has(key)) {
				continue;
			}
			used.insert(key);
			Variant value = p_args[key];
			if (pos.type == IronCLI::ARG_LIST && value.get_type() == Variant::ARRAY) {
				for (const Variant &item : Array(value)) {
					r_argv.push_back(text(item));
				}
			} else {
				r_argv.push_back(text(value));
			}
			break;
		}
	}
	for (const KeyValue<Variant, Variant> &kv : p_args) {
		String key = kv.key;
		if (used.has(key) || key == "passthrough") {
			continue;
		}
		String name = key.replace("_", "-");
		const IronCLI::ArgSpec *flag = nullptr;
		for (const IronCLI::ArgSpec &f : spec->flags) {
			if (f.name == name || f.name == key) {
				flag = &f;
			}
		}
		if (!flag) {
			r_error = "Unknown argument '" + key + "' for '" + spec->name + "'";
			return false;
		}
		if (flag->type == IronCLI::ARG_BOOL) {
			bool on = kv.value.get_type() == Variant::BOOL ? bool(kv.value) : String(kv.value).to_lower() != "false";
			r_argv.push_back(String(on ? "--" : "--no-") + flag->name);
		} else if (flag->type == IronCLI::ARG_LIST) {
			Array items = kv.value.get_type() == Variant::ARRAY ? Array(kv.value) : Array({ kv.value });
			for (const Variant &item : items) {
				r_argv.push_back("--" + flag->name);
				r_argv.push_back(text(item));
			}
		} else {
			r_argv.push_back("--" + flag->name);
			r_argv.push_back(text(kv.value));
		}
	}
	Array passthrough = p_args.get("passthrough", Array());
	if (!passthrough.is_empty()) {
		r_argv.push_back("--");
		for (const Variant &item : passthrough) {
			r_argv.push_back(text(item));
		}
	}
	return true;
}

// Runs the command in a child CLI process for another project and returns its envelope.
static Dictionary _run_in_project(const String &p_project, const Vector<String> &p_argv, double p_timeout) {
	List<String> args = IronCLI::silent_engine_args(false);
	args.push_back("--cli");
	args.push_back("--format");
	args.push_back("json");
	const bool creates = p_argv.size() >= 2 && p_argv[0] == "project" && p_argv[1] == "create";
	if (!creates) {
		args.push_back("--project");
		args.push_back(p_project);
	}
	for (const String &a : p_argv) {
		args.push_back(a);
	}
	IronCLI::ProcessOptions options;
	options.timeout_sec = p_timeout;
	IronCLI::ProcessResult pr = IronCLI::run_process(IronCLI::get_engine_path(), args, options);
	Dictionary envelope;
	if (pr.error != OK) {
		envelope["ok"] = false;
		Dictionary error;
		error["code"] = "unavailable";
		error["message"] = "Could not start a child engine for the project";
		envelope["error"] = error;
		return envelope;
	}
	Variant parsed = IronCLIUtil::last_envelope(pr.out);
	if (parsed.get_type() == Variant::DICTIONARY) {
		return parsed;
	}
	envelope["ok"] = false;
	Dictionary error;
	error["code"] = pr.timed_out ? "timeout" : "process_failed";
	error["message"] = pr.timed_out ? "The command timed out" : "The child engine printed no envelope (exit code " + itos(pr.exit_code) + ")";
	error["details"] = pr.err.right(2000);
	envelope["error"] = error;
	return envelope;
}

void MCPTools::add_iron_cli_tool_definition(Array &r_tools) {
	Dictionary props;
	props["command"] = MCPSchemaBuilder::make_string_property("CLI command path, e.g. \"project create\", \"scene tree\", \"build\", \"import\", \"export\", \"test project\", \"doctor\". \"help\" (or no command) returns the schema of every command.");
	props["args"] = MCPSchemaBuilder::make_object_property("Positional and flag names (dashes or underscores) mapped to typed values, like the CLI shell protocol, e.g. {\"scene\": \"res://main.tscn\", \"depth\": 2}.");
	props["argv"] = MCPSchemaBuilder::make_array_property("Alternative to command and args: the raw argument vector without the binary and --cli.", MCPSchemaBuilder::make_string_property(""));
	props["project"] = MCPSchemaBuilder::make_string_property("Run the command against this other project directory in a child engine (this server stays bound to the project it started with). Use it for everything after project create.");
	props["timeout"] = MCPSchemaBuilder::make_number_property("Seconds for commands that run a child process (build, import, export, test, run), when the command has a --timeout flag.");
	Dictionary tool;
	tool["name"] = "iron_cli";
	tool["description"] = "Run any Iron CLI command inside this engine process: create projects, build C#, import, export, run tests, edit scenes and settings, inspect classes. Returns the CLI envelope {ok, command, result, error, logs} as JSON text; the call fails when ok is false. Commands that edit .tscn files rewrite them on disk, so prefer engine_api for scenes open in the editor. The api commands are not available here (use engine_api), nor are exec, shell, batch and mcp. The stateless game commands (game start|status|stop|log|capture|input|tree|wait) run here only when `project` names another project, for example a git worktree: they attach to that project's game through <project>/.iron/game.json, so one server can run and drive the game of several projects. For this server's own project the game is owned by project_config (run, stop, output) and game_control.";
	tool["inputSchema"] = MCPSchemaBuilder::make_object_schema(props);
	tool["annotations"] = MCPSchemaBuilder::make_tool_annotations(false, true, false, true);
	r_tools.push_back(tool);
}

MCPTools::ToolResult MCPTools::tool_iron_cli(const Dictionary &p_args) {
	ToolResult result;
	IronCLI::attach_running_engine();
	String command = String(p_args.get("command", "")).strip_edges();
	Variant argv = p_args.get("argv", Variant());
	Dictionary args = p_args.get("args", Dictionary());
	const bool has_argv = argv.get_type() == Variant::ARRAY && !Array(argv).is_empty();

	Dictionary envelope;
	if (!has_argv && (command.is_empty() || (command == "help" && args.is_empty()))) {
		// The whole surface in one call. Commands the MCP surface does not offer are left out.
		Dictionary schema = IronCLI::get_schema();
		Array commands = schema.get("commands", Array());
		Array visible;
		for (int i = 0; i < commands.size(); i++) {
			if (!bool(Dictionary(commands[i]).get("mcp_hidden", false))) {
				visible.push_back(commands[i]);
			}
		}
		schema["commands"] = visible;
		envelope["ok"] = true;
		envelope["command"] = "help";
		envelope["result"] = schema;
		envelope["error"] = Variant();
	} else {
		String project = String(p_args.get("project", "")).strip_edges();
		Vector<String> child_argv;
		String child_error;
		if (has_argv) {
			// --project / -C / --path inside argv select another project, like the `project` argument.
			Array in = argv;
			Array rest;
			for (int i = 0; i < in.size(); i++) {
				String token = in[i];
				if ((token == "--project" || token == "-C" || token == "--path") && i + 1 < in.size()) {
					project = String(in[++i]);
				} else {
					rest.push_back(token);
				}
			}
			argv = rest;
			for (int i = 0; i < rest.size(); i++) {
				child_argv.push_back(String(rest[i]));
			}
		} else if (!project.is_empty() && !_request_to_argv(command, args, child_argv, child_error)) {
			result.set_error(child_error, "invalid_value");
			return result;
		}
		if (!project.is_empty() && IronCLI::to_global_path(project).simplify_path().trim_suffix("/") != IronCLI::get_project_dir().simplify_path().trim_suffix("/")) {
			// The child engine is not embedded, so it would not refuse what the in-process path refuses: do it here.
			IronCLI::GlobalOptions globals;
			IronCLI::Invocation inv;
			IronCLI::Result parse_result;
			IronCLI::parse(child_argv, globals, inv, parse_result);
			IronCLI::Result refusal;
			if (inv.spec && !inv.help_requested && !IronCLI::check_mcp_allowed(inv.spec, refusal, true)) {
				envelope = IronCLI::make_envelope(inv.spec->name, refusal, Array());
				result.add_text(JSON::stringify(envelope));
				result.success = false;
				result.error_message = refusal.error_message;
				result.error_code = refusal.error_code;
				return result;
			}
			double timeout = p_args.has("timeout") ? double(p_args["timeout"]) + 30.0 : 1800.0;
			envelope = _run_in_project(IronCLI::to_global_path(project), child_argv, timeout);
			result.add_text(JSON::stringify(envelope));
			if (!bool(envelope.get("ok", false))) {
				Dictionary error = envelope.get("error", Dictionary());
				result.success = false;
				result.error_message = String(error.get("message", "The command failed"));
				result.error_code = String(error.get("code", ""));
			}
			return result;
		}
		Dictionary request;
		if (has_argv) {
			request["argv"] = argv;
		} else {
			request["command"] = command;
			if (p_args.has("timeout")) {
				const IronCLI::CommandSpec *spec = IronCLI::find_command(command);
				if (spec) {
					for (const IronCLI::ArgSpec &flag : spec->flags) {
						if (flag.name == "timeout" && !args.has("timeout")) {
							args = args.duplicate();
							args["timeout"] = p_args["timeout"];
						}
					}
				}
			}
			request["args"] = args;
		}
		envelope = IronCLI::run_request(request);
	}

	result.add_text(JSON::stringify(envelope));
	if (!bool(envelope.get("ok", false))) {
		Dictionary error = envelope.get("error", Dictionary());
		result.success = false;
		result.error_message = String(error.get("message", "The command failed"));
		result.error_code = String(error.get("code", ""));
	}
	return result;
}

#endif // TOOLS_ENABLED && MODULE_IRON_CLI_ENABLED
