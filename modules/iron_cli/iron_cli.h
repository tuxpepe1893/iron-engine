/**************************************************************************/
/* iron_cli.h                                                             */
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

// Iron CLI: the agent-first command line of Iron Engine (`iron-engine --cli <command> ...`, or the `iron` launcher).
//
// Every command prints exactly one JSON envelope on stdout ({"ok", "command", "result", "error", "logs"?}); engine output
// goes to stderr. `iron help --json` describes every command so agents can generate tools from it, and `iron shell` /
// `iron batch` run many commands in one warm engine process. The CLI documents itself: there is no separate manual.

#include "core/string/ustring.h"
#include "core/templates/list.h"
#include "core/templates/vector.h"
#include "core/variant/array.h"
#include "core/variant/dictionary.h"
#include "core/variant/variant.h"

#include <cstdio>

class MCPTools;

class IronCLI {
public:
	// Stable process exit codes. They are part of the contract: `iron help --json` lists them under "exit_codes".
	enum ExitCode {
		EXIT_OK = 0,
		EXIT_ERROR = 1, // The command ran and failed (invalid value, failed save, ...).
		EXIT_USAGE = 2, // Unknown command or bad arguments.
		EXIT_NOT_FOUND = 3, // A file, class, node, member, preset or method does not exist.
		EXIT_NO_PROJECT = 4, // The command needs a project and none was found or it is invalid.
		EXIT_UNAVAILABLE = 5, // A required tool, module, SDK, template or renderer is not available.
		EXIT_CHILD_FAILED = 6, // A child process, build or test run reported failure.
		EXIT_TIMEOUT = 7, // A child process exceeded --timeout.
		EXIT_INTERNAL = 8, // Unexpected internal error (a bug).
	};

	enum ArgType {
		ARG_STRING,
		ARG_INT,
		ARG_FLOAT,
		ARG_BOOL,
		ARG_ENUM,
		ARG_JSON, // Any JSON value (Godot literals such as Vector3(1, 2, 3) are accepted too).
		ARG_PATH, // A filesystem or res:// path.
		ARG_LIST, // Repeatable flag (or variadic positional) collected into an array of strings.
	};

	struct ArgSpec {
		String name;
		ArgType type = ARG_STRING;
		String description;
		Variant default_value;
		bool required = false;
		Vector<String> choices;
		String alias; // Optional short alias for flags, e.g. "-C".
	};

	struct Result {
		bool ok = true;
		Variant result;
		String error_code;
		String error_message;
		Variant error_details;
		int exit_code = EXIT_OK;
		bool raw_text = false; // Text mode prints `result` verbatim (help pages).
		bool suppress_output = false; // The command already wrote its own output (shell, streamed batch).

		void fail(const String &p_code, const String &p_message, const Variant &p_details = Variant());
		void fail_exit(const String &p_code, const String &p_message, int p_exit_code, const Variant &p_details = Variant());
	};

	struct CommandSpec;

	struct Invocation {
		const CommandSpec *spec = nullptr;
		Dictionary args; // Positionals and flags by name, typed.
		Vector<String> passthrough; // Arguments after `--`.
		bool help_requested = false;
	};

	typedef void (*Handler)(const Invocation &p_inv, Result &r_result);

	struct CommandSpec {
		String name; // Space separated path: "scene add-node".
		String group;
		String summary;
		String description;
		Vector<ArgSpec> positionals;
		Vector<ArgSpec> flags;
		Vector<String> examples;
		String output; // Short description of `result`.
		bool needs_project = false;
		bool passthrough = false; // Accepts `-- args`.
		bool session = false; // batch/shell: not allowed inside another session.
		bool internal = false; // Hidden from help (child-process entry points).
		bool mcp_hidden = false; // Not available through the MCP iron_cli tool (the engine_api tool covers it).
		bool mcp_other_project_only = false; // Through the MCP iron_cli tool only for another project (the `project` argument); the server's own project uses project_config and game_control.
		Handler handler = nullptr;
	};

	struct GlobalOptions {
		String format; // "json", "text", or empty (auto).
		String project;
		bool pretty = false;
		bool logs = false;
	};

	struct ProcessOptions {
		double timeout_sec = 0.0; // 0 = no timeout.
		bool stream = false; // Echo child output live on stderr.
		int capture_limit = 256 * 1024; // Bytes kept per stream (tail).
	};

	struct ProcessResult {
		Error error = OK; // Spawn error.
		int exit_code = -1;
		bool timed_out = false;
		double duration_ms = 0.0;
		String out;
		String err;
		bool out_truncated = false;
		bool err_truncated = false;
	};

private:
	static Vector<CommandSpec> commands;
	static bool commands_registered;
	static List<String> command_line;
	static GlobalOptions session_globals;
	static bool stdout_redirected;
	static FILE *json_out;
	static bool json_out_is_tty;
	static String project_dir;
	static bool project_loaded;
	static int session_depth;
	static bool main_loop_active;
	static bool embedded;

	static void _register_commands();

public:
	static void add_command(const CommandSpec &p_spec);
	// --- Engine integration (called from main/main.cpp) ---
	// Stores the arguments that follow `--cli` and redirects stdout to stderr so that only envelopes reach stdout.
	static void set_command_line(const List<String> &p_args);
	// Project directory Main::setup must load, or empty for none (resolved from --project or an upward search).
	static String get_setup_project_path();
	// Runs the command line once the engine is set up. Sets the OS exit code and returns EXIT_SUCCESS (no main loop).
	static int main_start();
	// Prepares a running engine that is not a `--cli` process (the MCP server) to run commands in-process through
	// run_request(): registers the commands, installs the log capture and reads the loaded project. Idempotent.
	// In this mode shell, batch and mcp answer `usage` and commands marked mcp_hidden are refused.
	static void attach_running_engine();
	static bool is_embedded() { return embedded; }
	// The refusals that apply to commands arriving through the MCP iron_cli tool: commands marked mcp_hidden, the
	// commands marked mcp_other_project_only unless p_other_project is set, and the session commands (shell, batch,
	// mcp). Returns false and fills r_result when the command must not run. execute() applies it in the embedded
	// engine (p_other_project false); the tool applies it before it starts a child engine for another project
	// (p_other_project true), so the child cannot be used to get around it.
	static bool check_mcp_allowed(const CommandSpec *p_spec, Result &r_result, bool p_other_project = false);
	// The MCPTools instance the api and scene commands delegate to (null when the mcp module is off). It keeps the api
	// handles of a shell session, so it lives until release_mcp_tools(): called at the end of a one-shot or shell
	// process (before the engine shuts down, so ObjectDB reports no leak) and after every request of an embedded engine.
	static MCPTools *get_mcp_tools();
	static void release_mcp_tools();
	// Undoes attach_running_engine() (used by unit tests that share a process with other tests).
	static void detach_running_engine();

	// --- Command table ---
	static const Vector<CommandSpec> &get_commands();
	static const CommandSpec *find_command(const String &p_name);
	static Vector<String> get_groups();

	// --- Parsing ---
	// Parses argv (without the binary and `--cli`). On failure returns false and fills r_error.
	static bool parse(const Vector<String> &p_argv, GlobalOptions &r_globals, Invocation &r_inv, Result &r_error);
	// Builds an invocation from a shell/batch request object ({"argv": [...]} or {"command": "...", "args": {...}}).
	static bool parse_request(const Variant &p_request, GlobalOptions &r_globals, Invocation &r_inv, String &r_command, Result &r_error);
	static Variant coerce_arg(const ArgSpec &p_spec, const Variant &p_value, String &r_error);

	// --- Execution ---
	static Dictionary run_argv(const Vector<String> &p_argv, const Variant &p_id = Variant());
	static Dictionary run_request(const Variant &p_request);
	static void execute(const Invocation &p_inv, Result &r_result);
	static Dictionary make_envelope(const String &p_command, const Result &p_result, const Array &p_logs, const Variant &p_id = Variant(), bool p_has_id = false);

	// --- Contract ---
	static int exit_code_for(const String &p_error_code);
	static Dictionary get_exit_codes();
	static Dictionary get_error_codes();
	static Dictionary get_schema();
	static Dictionary get_command_schema(const CommandSpec &p_spec);
	static String get_help_text(const CommandSpec *p_spec); // nullptr: overview.
	static String arg_type_name(ArgType p_type);

	// --- Output ---
	static String format_envelope(const Dictionary &p_envelope, const String &p_format, bool p_pretty);
	static String render_text(const Variant &p_value, int p_indent = 0);
	static void emit(const String &p_text);
	static String resolve_format(const GlobalOptions &p_globals);
	static void restore_stdout(); // Points fd 1 back at the real stdout (before exec'ing another program on it).

	// --- Value conversion ---
	static Variant to_json(const Variant &p_value, int p_depth = 0);
	// Parses a command-line value: JSON, then Godot literals (Vector3(1, 2, 3), &"name", ^"path"), else a plain string.
	static Variant parse_value_text(const String &p_text);
	// Converts a decoded JSON value to the given Variant type ($type objects, arrays for vectors, resource paths for objects).
	static Variant from_json(const Variant &p_json, Variant::Type p_type, String &r_error, const String &p_hint_class = String());

	// --- Session state ---
	static bool is_project_loaded() { return project_loaded; }
	static String get_project_dir() { return project_dir; }
	static int get_session_depth() { return session_depth; }
	static bool is_main_loop_active() { return main_loop_active; } // Main::iteration() may be pumped.
	static void set_session_depth(int p_depth) { session_depth = p_depth; }
	static const GlobalOptions &get_session_globals() { return session_globals; }
	static void set_session_globals(const GlobalOptions &p_globals) { session_globals = p_globals; }

	// --- Logs ---
	static void begin_log_capture(bool p_all);
	static Array end_log_capture();
	// Drop captured log entries while muted (for engine noise such as class reference generation). Nests.
	static void set_log_muted(bool p_muted);

	// --- Processes ---
	static String get_engine_path();
	static List<String> silent_engine_args(bool p_render = false);
	static ProcessResult run_process(const String &p_path, const List<String> &p_args, const ProcessOptions &p_options);
	static Dictionary process_result_to_dict(const ProcessResult &p_result, bool p_include_output = true);
	static Array extract_engine_errors(const String &p_output, int p_limit = 100);
	static String find_dotnet();

	// --- Paths ---
	static String find_project_upwards(const String &p_from);
	static String to_res_path(const String &p_path); // Accepts res://, absolute and project-relative paths.
	static String to_global_path(const String &p_path);
	static bool is_inside_project(const String &p_path);
	// True when both paths name the same directory: symlinks and differently spelled paths are resolved first.
	static bool is_same_directory(const String &p_a, const String &p_b);
};

// Registration entry points for the command groups (one per source file).
void iron_cli_register_core_commands();
void iron_cli_register_project_commands();
void iron_cli_register_process_commands();
void iron_cli_register_scene_commands();
void iron_cli_register_api_commands();
void iron_cli_register_ui_commands();
void iron_cli_register_session_commands();
void iron_cli_register_game_commands();
void iron_cli_register_render_commands();
void iron_cli_register_script_commands();

// Small helpers shared by the command files.
namespace IronCLIArgs {
IronCLI::ArgSpec pos(const String &p_name, IronCLI::ArgType p_type, const String &p_description, bool p_required = true, const Variant &p_default = Variant());
IronCLI::ArgSpec flag(const String &p_name, IronCLI::ArgType p_type, const String &p_description, const Variant &p_default = Variant());
IronCLI::ArgSpec choice(const String &p_name, const Vector<String> &p_choices, const String &p_description, const Variant &p_default = Variant());
String str(const IronCLI::Invocation &p_inv, const String &p_name, const String &p_default = String());
int64_t integer(const IronCLI::Invocation &p_inv, const String &p_name, int64_t p_default = 0);
double number(const IronCLI::Invocation &p_inv, const String &p_name, double p_default = 0.0);
bool boolean(const IronCLI::Invocation &p_inv, const String &p_name, bool p_default = false);
bool has(const IronCLI::Invocation &p_inv, const String &p_name);
} // namespace IronCLIArgs

namespace IronCLIGame {
// Sends one command to the running game of the loaded project over the game bridge (see `iron game start`): connects to
// the listener recorded in <project>/.iron/game.json, authenticates with its token, sends p_action and waits for the
// reply (r_response, the bridge's JSON object). Returns false and fills r (not_found when no game runs, unavailable when
// the bridge is not compiled in or does not answer, timeout, ...) when the command could not be delivered.
bool send(const String &p_action, const Dictionary &p_args, double p_timeout_sec, Dictionary &r_response, IronCLI::Result &r);
// Attaches this process's bridge to the running game until disconnect(); the MCP engine_api tool with context=game then
// reaches it. Fails like send().
bool connect(IronCLI::Result &r);
void disconnect();
} // namespace IronCLIGame

namespace IronCLIServer {
// `iron server`: the child engine's arguments for a dedicated server of the loaded project, and how a client on this
// machine reaches it (r_info: {target, port, transport, name, max_players}). p_console keeps the server's stdin console.
Error command_line(const IronCLI::Invocation &p_inv, bool p_console, List<String> &r_args, Dictionary &r_info, String &r_error);
} // namespace IronCLIServer
