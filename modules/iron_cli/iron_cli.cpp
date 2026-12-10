/**************************************************************************/
/* iron_cli.cpp                                                           */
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

// Iron CLI core: command table, argument parsing, the JSON envelope, value conversion, log capture and child processes.

#include "iron_cli.h"

#include "core/config/engine.h"
#include "core/config/project_settings.h"
#include "core/extension/gdextension_manager.h"
#include "core/io/dir_access.h"
#include "core/io/file_access.h"
#include "core/io/json.h"
#include "core/io/logger.h"
#include "core/io/resource.h"
#include "core/io/resource_loader.h"
#include "core/io/resource_saver.h"
#include "core/math/math_funcs.h"
#include "core/object/class_db.h"
#include "core/object/object.h"
#include "core/os/mutex.h"
#include "core/os/os.h"
#include "core/os/time.h"
#include "core/string/print_string.h"
#include "core/variant/variant_parser.h"
#include "core/variant/variant_utility.h"
#include "core/version.h"
#include "scene/main/node.h"
#include "scene/main/scene_tree.h"
#include "scene/main/window.h"

#include "modules/modules_enabled.gen.h" // For mcp.

#ifdef MODULE_MCP_ENABLED
#include "modules/mcp/mcp_tools.h"
#endif

#include <cmath>
#include <cstdlib>
#include <cstring>

#ifdef WINDOWS_ENABLED
#include <io.h>
#else
#include <fcntl.h>
#include <unistd.h>
#endif

Vector<IronCLI::CommandSpec> IronCLI::commands;
bool IronCLI::commands_registered = false;
List<String> IronCLI::command_line;
IronCLI::GlobalOptions IronCLI::session_globals;
bool IronCLI::stdout_redirected = false;
FILE *IronCLI::json_out = nullptr;
bool IronCLI::json_out_is_tty = false;
String IronCLI::project_dir;
bool IronCLI::project_loaded = false;
int IronCLI::session_depth = 0;
bool IronCLI::main_loop_active = false;
bool IronCLI::embedded = false;
#ifdef MODULE_MCP_ENABLED
static MCPTools *mcp_tools = nullptr;
#endif

// ============================================================================
// Log capture
// ============================================================================

namespace {

Mutex log_mutex;
bool log_capturing = false;
bool log_capture_all = false;
int log_muted = 0;
Array log_entries;
const int LOG_ENTRY_LIMIT = 500;

void _push_log(const Dictionary &p_entry) {
	MutexLock lock(log_mutex);
	if (!log_capturing || log_muted > 0 || log_entries.size() >= LOG_ENTRY_LIMIT) {
		return;
	}
	log_entries.push_back(p_entry);
}

class IronCLILogger : public Logger {
public:
	virtual void logv(const char *p_format, va_list p_list, bool p_err) override {
		{
			MutexLock lock(log_mutex);
			if (!log_capturing || (!log_capture_all && !p_err)) {
				return;
			}
		}
		const int static_buf_size = 1024;
		char static_buf[static_buf_size];
		va_list list_copy;
		va_copy(list_copy, p_list);
		int len = vsnprintf(static_buf, static_buf_size, p_format, p_list);
		String text;
		if (len >= static_buf_size) {
			char *buf = (char *)Memory::alloc_static(len + 1);
			vsnprintf(buf, len + 1, p_format, list_copy);
			text = String::utf8(buf);
			Memory::free_static(buf);
		} else {
			text = String::utf8(static_buf);
		}
		va_end(list_copy);
		text = text.strip_edges(false, true);
		if (text.is_empty()) {
			return;
		}
		Dictionary entry;
		entry["level"] = p_err ? "stderr" : "info";
		entry["message"] = text;
		_push_log(entry);
	}

	virtual void log_error(const char *p_function, const char *p_file, int p_line, const char *p_code, const char *p_rationale, bool p_editor_notify, ErrorType p_type, const Vector<Ref<ScriptBacktrace>> &p_script_backtraces) override {
		// Structured entry; the StdLogger still prints the human form on stderr.
		Dictionary entry;
		switch (p_type) {
			case ERR_WARNING:
				entry["level"] = "warning";
				break;
			case ERR_SCRIPT:
				entry["level"] = "script_error";
				break;
			case ERR_SHADER:
				entry["level"] = "shader_error";
				break;
			default:
				entry["level"] = "error";
				break;
		}
		String message = String::utf8(p_rationale && p_rationale[0] ? p_rationale : p_code);
		entry["message"] = message;
		if (p_rationale && p_rationale[0] && p_code && p_code[0]) {
			entry["code"] = String::utf8(p_code);
		}
		entry["function"] = String::utf8(p_function);
		entry["file"] = String::utf8(p_file);
		entry["line"] = p_line;
		_push_log(entry);
	}
};

bool logger_installed = false;

} // namespace

void IronCLI::begin_log_capture(bool p_all) {
	MutexLock lock(log_mutex);
	log_entries.clear();
	log_capturing = true;
	log_capture_all = p_all;
}

void IronCLI::set_log_muted(bool p_muted) {
	MutexLock lock(log_mutex);
	log_muted += p_muted ? 1 : -1;
}

Array IronCLI::end_log_capture() {
	MutexLock lock(log_mutex);
	log_capturing = false;
	Array out = log_entries;
	log_entries = Array();
	return out;
}

// ============================================================================
// Result helpers
// ============================================================================

void IronCLI::Result::fail(const String &p_code, const String &p_message, const Variant &p_details) {
	fail_exit(p_code, p_message, exit_code_for(p_code), p_details);
}

void IronCLI::Result::fail_exit(const String &p_code, const String &p_message, int p_exit_code, const Variant &p_details) {
	ok = false;
	error_code = p_code;
	error_message = p_message;
	error_details = p_details;
	exit_code = p_exit_code;
}

// ============================================================================
// Argument helpers
// ============================================================================

IronCLI::ArgSpec IronCLIArgs::pos(const String &p_name, IronCLI::ArgType p_type, const String &p_description, bool p_required, const Variant &p_default) {
	IronCLI::ArgSpec spec;
	spec.name = p_name;
	spec.type = p_type;
	spec.description = p_description;
	spec.required = p_required;
	spec.default_value = p_default;
	return spec;
}

IronCLI::ArgSpec IronCLIArgs::flag(const String &p_name, IronCLI::ArgType p_type, const String &p_description, const Variant &p_default) {
	IronCLI::ArgSpec spec;
	spec.name = p_name;
	spec.type = p_type;
	spec.description = p_description;
	spec.default_value = p_default;
	if (p_type == IronCLI::ARG_BOOL && p_default.get_type() == Variant::NIL) {
		spec.default_value = false;
	}
	return spec;
}

IronCLI::ArgSpec IronCLIArgs::choice(const String &p_name, const Vector<String> &p_choices, const String &p_description, const Variant &p_default) {
	IronCLI::ArgSpec spec = flag(p_name, IronCLI::ARG_ENUM, p_description, p_default);
	spec.choices = p_choices;
	return spec;
}

String IronCLIArgs::str(const IronCLI::Invocation &p_inv, const String &p_name, const String &p_default) {
	const Variant *v = p_inv.args.getptr(p_name);
	if (!v || v->get_type() == Variant::NIL) {
		return p_default;
	}
	return *v;
}

int64_t IronCLIArgs::integer(const IronCLI::Invocation &p_inv, const String &p_name, int64_t p_default) {
	const Variant *v = p_inv.args.getptr(p_name);
	if (!v || v->get_type() == Variant::NIL) {
		return p_default;
	}
	return *v;
}

double IronCLIArgs::number(const IronCLI::Invocation &p_inv, const String &p_name, double p_default) {
	const Variant *v = p_inv.args.getptr(p_name);
	if (!v || v->get_type() == Variant::NIL) {
		return p_default;
	}
	return *v;
}

bool IronCLIArgs::boolean(const IronCLI::Invocation &p_inv, const String &p_name, bool p_default) {
	const Variant *v = p_inv.args.getptr(p_name);
	if (!v || v->get_type() == Variant::NIL) {
		return p_default;
	}
	return *v;
}

bool IronCLIArgs::has(const IronCLI::Invocation &p_inv, const String &p_name) {
	const Variant *v = p_inv.args.getptr(p_name);
	return v && v->get_type() != Variant::NIL;
}

// ============================================================================
// Command table
// ============================================================================

void IronCLI::add_command(const CommandSpec &p_spec) {
	commands.push_back(p_spec);
}

void IronCLI::_register_commands() {
	if (commands_registered) {
		return;
	}
	commands_registered = true;
	iron_cli_register_core_commands();
	iron_cli_register_project_commands();
	iron_cli_register_process_commands();
	iron_cli_register_scene_commands();
	iron_cli_register_api_commands();
	iron_cli_register_ui_commands();
	iron_cli_register_session_commands();
	iron_cli_register_game_commands();
	iron_cli_register_render_commands();
	iron_cli_register_script_commands();
	iron_cli_register_mounts_commands();
}

const Vector<IronCLI::CommandSpec> &IronCLI::get_commands() {
	_register_commands();
	return commands;
}

const IronCLI::CommandSpec *IronCLI::find_command(const String &p_name) {
	_register_commands();
	for (const CommandSpec &spec : commands) {
		if (spec.name == p_name) {
			return &spec;
		}
	}
	return nullptr;
}

Vector<String> IronCLI::get_groups() {
	Vector<String> groups;
	for (const CommandSpec &spec : get_commands()) {
		if (!spec.internal && !groups.has(spec.group)) {
			groups.push_back(spec.group);
		}
	}
	return groups;
}

// ============================================================================
// Contract: exit and error codes
// ============================================================================

namespace {

struct ErrorCodeInfo {
	const char *code;
	int exit_code;
	const char *description;
};

const ErrorCodeInfo error_code_table[] = {
	{ "usage", IronCLI::EXIT_USAGE, "Bad arguments: missing or unknown flag, wrong type, invalid choice." },
	{ "unknown_command", IronCLI::EXIT_USAGE, "No such command. See `iron help`." },
	{ "invalid_request", IronCLI::EXIT_USAGE, "A shell/batch request line is not a valid request object." },
	{ "not_found", IronCLI::EXIT_NOT_FOUND, "A file, class, member, node, preset, script or method does not exist." },
	{ "no_project", IronCLI::EXIT_NO_PROJECT, "The command needs a project: pass --project <dir> or run inside one." },
	{ "unavailable", IronCLI::EXIT_UNAVAILABLE, "A required tool, module, SDK, template or renderer is not available." },
	{ "invalid_value", IronCLI::EXIT_ERROR, "A value could not be converted to the expected type or was rejected." },
	{ "io_error", IronCLI::EXIT_ERROR, "Reading or writing a file failed." },
	{ "already_exists", IronCLI::EXIT_ERROR, "The target already exists (use --force where offered)." },
	{ "call_failed", IronCLI::EXIT_ERROR, "A reflected call or script method failed." },
	{ "denied", IronCLI::EXIT_ERROR, "The engine refused the call on purpose, e.g. freeing an engine-owned object through `api call`." },
	{ "limit", IronCLI::EXIT_ERROR, "A size or count limit was exceeded." },
	{ "failed", IronCLI::EXIT_ERROR, "The command failed; see the message." },
	{ "process_failed", IronCLI::EXIT_CHILD_FAILED, "A child engine/tool process exited with a non-zero code." },
	{ "build_failed", IronCLI::EXIT_CHILD_FAILED, "The C# build reported errors (see result.diagnostics)." },
	{ "tests_failed", IronCLI::EXIT_CHILD_FAILED, "Tests ran and at least one failed." },
	{ "timeout", IronCLI::EXIT_TIMEOUT, "A child process exceeded --timeout and was killed." },
	{ "internal", IronCLI::EXIT_INTERNAL, "Unexpected internal error (please report it)." },
};

} // namespace

int IronCLI::exit_code_for(const String &p_error_code) {
	for (const ErrorCodeInfo &info : error_code_table) {
		if (p_error_code == info.code) {
			return info.exit_code;
		}
	}
	return EXIT_ERROR;
}

Dictionary IronCLI::get_exit_codes() {
	Dictionary codes;
	codes["0"] = "ok: the command succeeded";
	codes["1"] = "error: the command ran and failed";
	codes["2"] = "usage: unknown command or bad arguments";
	codes["3"] = "not_found: a file, class, member, node, preset or method does not exist";
	codes["4"] = "no_project: the command needs a project and none was found";
	codes["5"] = "unavailable: a required tool, module, SDK, template or renderer is missing";
	codes["6"] = "child_failed: a child process, build or test run reported failure";
	codes["7"] = "timeout: a child process exceeded --timeout";
	codes["8"] = "internal: unexpected internal error";
	return codes;
}

Dictionary IronCLI::get_error_codes() {
	Dictionary codes;
	for (const ErrorCodeInfo &info : error_code_table) {
		Dictionary d;
		d["exit_code"] = info.exit_code;
		d["description"] = info.description;
		codes[info.code] = d;
	}
	return codes;
}

String IronCLI::arg_type_name(ArgType p_type) {
	switch (p_type) {
		case ARG_STRING:
			return "string";
		case ARG_INT:
			return "integer";
		case ARG_FLOAT:
			return "number";
		case ARG_BOOL:
			return "boolean";
		case ARG_ENUM:
			return "enum";
		case ARG_JSON:
			return "json";
		case ARG_PATH:
			return "path";
		case ARG_LIST:
			return "list";
	}
	return "string";
}

// ============================================================================
// Parsing
// ============================================================================

namespace {

bool _is_flag_token(const String &p_token) {
	if (p_token.length() < 2 || p_token[0] != '-') {
		return false;
	}
	// Negative numbers are values, not flags.
	if (is_digit(p_token[1]) || (p_token[1] == '.' && p_token.length() > 2)) {
		return false;
	}
	return true;
}

const IronCLI::ArgSpec *_find_flag(const IronCLI::CommandSpec &p_spec, const String &p_name) {
	for (const IronCLI::ArgSpec &f : p_spec.flags) {
		if (f.name == p_name || (!f.alias.is_empty() && f.alias == p_name)) {
			return &f;
		}
	}
	return nullptr;
}

bool _parse_global(const Vector<String> &p_argv, int &r_index, IronCLI::GlobalOptions &r_globals, IronCLI::Result &r_error) {
	const String &t = p_argv[r_index];
	String name = t;
	String value;
	bool has_inline = false;
	if (t.begins_with("--") && t.contains_char('=')) {
		name = t.get_slicec('=', 0);
		value = t.substr(name.length() + 1);
		has_inline = true;
	}
	auto take_value = [&]() -> bool {
		if (has_inline) {
			return true;
		}
		if (r_index + 1 >= p_argv.size()) {
			r_error.fail("usage", "Missing value for " + name);
			return false;
		}
		r_index++;
		value = p_argv[r_index];
		return true;
	};
	if (name == "--format") {
		if (!take_value()) {
			return true;
		}
		if (value != "json" && value != "text") {
			r_error.fail("usage", "--format must be json or text, got '" + value + "'");
			return true;
		}
		r_globals.format = value;
		return true;
	}
	if (name == "--json") {
		r_globals.format = "json";
		return true;
	}
	if (name == "--text") {
		r_globals.format = "text";
		return true;
	}
	if (name == "--project" || name == "-C" || name == "--path") {
		if (take_value()) {
			r_globals.project = value;
		}
		return true;
	}
	if (name == "--pretty") {
		r_globals.pretty = true;
		return true;
	}
	if (name == "--logs") {
		r_globals.logs = true;
		return true;
	}
	return false;
}

} // namespace

Variant IronCLI::coerce_arg(const ArgSpec &p_spec, const Variant &p_value, String &r_error) {
	const bool is_text = p_value.get_type() == Variant::STRING || p_value.get_type() == Variant::STRING_NAME;
	String text = is_text ? String(p_value) : String();
	switch (p_spec.type) {
		case ARG_STRING:
		case ARG_PATH: {
			if (p_value.get_type() == Variant::NIL) {
				return Variant();
			}
			if (is_text) {
				return text;
			}
			if (p_value.get_type() == Variant::INT || p_value.get_type() == Variant::FLOAT || p_value.get_type() == Variant::BOOL) {
				return String(p_value);
			}
			r_error = vformat("'%s' expects a string", p_spec.name);
			return Variant();
		}
		case ARG_INT: {
			if (p_value.get_type() == Variant::INT) {
				return p_value;
			}
			if (p_value.get_type() == Variant::FLOAT && Math::is_equal_approx(double(p_value), Math::round(double(p_value)))) {
				return int64_t(double(p_value));
			}
			if (is_text && text.strip_edges().is_valid_int()) {
				return text.strip_edges().to_int();
			}
			// Integral text such as "3.0", which is how a client that sends JSON numbers as doubles ends up writing 3.
			if (is_text && text.strip_edges().is_valid_float()) {
				const double number = text.strip_edges().to_float();
				if (Math::abs(number) < 9.0e15 && Math::floor(number) == number) {
					return int64_t(number);
				}
			}
			r_error = vformat("'%s' expects an integer, got '%s'", p_spec.name, String(p_value));
			return Variant();
		}
		case ARG_FLOAT: {
			if (p_value.get_type() == Variant::INT || p_value.get_type() == Variant::FLOAT) {
				return double(p_value);
			}
			if (is_text && (text.strip_edges().is_valid_float() || text.strip_edges().is_valid_int())) {
				return text.strip_edges().to_float();
			}
			r_error = vformat("'%s' expects a number, got '%s'", p_spec.name, String(p_value));
			return Variant();
		}
		case ARG_BOOL: {
			if (p_value.get_type() == Variant::BOOL) {
				return p_value;
			}
			if (p_value.get_type() == Variant::INT) {
				return int64_t(p_value) != 0;
			}
			String l = text.strip_edges().to_lower();
			if (l == "true" || l == "1" || l == "yes" || l == "on") {
				return true;
			}
			if (l == "false" || l == "0" || l == "no" || l == "off") {
				return false;
			}
			r_error = vformat("'%s' expects a boolean, got '%s'", p_spec.name, String(p_value));
			return Variant();
		}
		case ARG_ENUM: {
			String v = String(p_value);
			if (!p_spec.choices.has(v)) {
				r_error = vformat("'%s' must be one of %s, got '%s'", p_spec.name, String(", ").join(p_spec.choices), v);
				return Variant();
			}
			return v;
		}
		case ARG_JSON: {
			if (is_text) {
				return parse_value_text(text);
			}
			return p_value;
		}
		case ARG_LIST: {
			Array out;
			if (p_value.get_type() == Variant::ARRAY) {
				Array in = p_value;
				for (int i = 0; i < in.size(); i++) {
					out.push_back(String(in[i]));
				}
			} else if (p_value.get_type() != Variant::NIL) {
				out.push_back(String(p_value));
			}
			return out;
		}
	}
	return p_value;
}

bool IronCLI::parse(const Vector<String> &p_argv, GlobalOptions &r_globals, Invocation &r_inv, Result &r_error) {
	_register_commands();
	Vector<String> rest;
	int dashdash = -1;
	for (int i = 0; i < p_argv.size(); i++) {
		if (p_argv[i] == "--") {
			dashdash = rest.size();
			for (int j = i; j < p_argv.size(); j++) {
				rest.push_back(p_argv[j]);
			}
			break;
		}
		if (_parse_global(p_argv, i, r_globals, r_error)) {
			if (!r_error.ok) {
				return false;
			}
			continue;
		}
		rest.push_back(p_argv[i]);
	}

	// Longest command-path match over the leading words.
	int words = 0;
	while (words < rest.size() && (dashdash < 0 || words < dashdash) && !_is_flag_token(rest[words]) && words < 3) {
		words++;
	}
	const CommandSpec *spec = nullptr;
	int used = 0;
	for (int n = words; n >= 1; n--) {
		String name;
		for (int i = 0; i < n; i++) {
			name += (i ? " " : "") + rest[i];
		}
		spec = find_command(name);
		if (spec) {
			used = n;
			break;
		}
	}
	if (!spec) {
		if (rest.is_empty() || rest[0] == "--help" || rest[0] == "-h") {
			spec = find_command("help");
			used = rest.is_empty() ? 0 : 1;
		} else {
			// A group name alone ("iron scene") lists its subcommands as a usage error.
			Vector<String> sub;
			for (const CommandSpec &c : commands) {
				if (!c.internal && c.name.begins_with(rest[0] + " ")) {
					sub.push_back(c.name);
				}
			}
			Dictionary details;
			details["argv"] = Variant(p_argv);
			if (!sub.is_empty()) {
				details["subcommands"] = Variant(sub);
				r_error.fail("usage", vformat("'%s' needs a subcommand: %s", rest[0], String(", ").join(sub)), details);
			} else {
				r_error.fail("unknown_command", vformat("Unknown command '%s'. Run `iron help` for the command list.", rest[0]), details);
			}
			return false;
		}
	}
	r_inv.spec = spec;

	int positional_index = 0;
	for (int i = used; i < rest.size(); i++) {
		const String &t = rest[i];
		if (t == "--") {
			if (!spec->passthrough) {
				r_error.fail("usage", vformat("'%s' does not take arguments after --", spec->name));
				return false;
			}
			for (int j = i + 1; j < rest.size(); j++) {
				r_inv.passthrough.push_back(rest[j]);
			}
			break;
		}
		if (t == "--help" || t == "-h") {
			r_inv.help_requested = true;
			continue;
		}
		if (_is_flag_token(t)) {
			String name = t;
			String value;
			bool has_inline = false;
			if (t.contains_char('=')) {
				name = t.get_slicec('=', 0);
				value = t.substr(name.length() + 1);
				has_inline = true;
			}
			String bare = name.begins_with("--") ? name.substr(2) : name;
			const ArgSpec *f = _find_flag(*spec, bare);
			if (!f) {
				f = _find_flag(*spec, name);
			}
			bool negated = false;
			if (!f && bare.begins_with("no-")) {
				f = _find_flag(*spec, bare.substr(3));
				if (f && f->type != ARG_BOOL) {
					f = nullptr;
				}
				negated = f != nullptr;
			}
			if (!f) {
				Vector<String> known;
				for (const ArgSpec &k : spec->flags) {
					known.push_back("--" + k.name);
				}
				Dictionary details;
				details["flag"] = name;
				details["known_flags"] = Variant(known);
				r_error.fail("usage", vformat("Unknown flag '%s' for '%s'", name, spec->name), details);
				return false;
			}
			Variant raw;
			if (f->type == ARG_BOOL) {
				raw = has_inline ? Variant(value) : Variant(!negated);
				if (negated && has_inline) {
					r_error.fail("usage", "Do not give a value to --no-" + f->name);
					return false;
				}
			} else {
				if (!has_inline) {
					if (i + 1 >= rest.size() || rest[i + 1] == "--") {
						r_error.fail("usage", vformat("Missing value for --%s", f->name));
						return false;
					}
					i++;
					value = rest[i];
				}
				raw = value;
			}
			String err;
			Variant coerced = coerce_arg(*f, raw, err);
			if (!err.is_empty()) {
				r_error.fail("usage", err);
				return false;
			}
			if (f->type == ARG_LIST && r_inv.args.has(f->name)) {
				Array acc = r_inv.args[f->name];
				acc.append_array(coerced);
				r_inv.args[f->name] = acc;
			} else {
				r_inv.args[f->name] = coerced;
			}
			continue;
		}
		if (positional_index >= spec->positionals.size()) {
			Dictionary details;
			details["argument"] = t;
			r_error.fail("usage", vformat("Unexpected argument '%s' for '%s'", t, spec->name), details);
			return false;
		}
		const ArgSpec &p = spec->positionals[positional_index];
		String err;
		Variant coerced = coerce_arg(p, t, err);
		if (!err.is_empty()) {
			r_error.fail("usage", err);
			return false;
		}
		if (p.type == ARG_LIST) {
			Array acc = r_inv.args.get(p.name, Array());
			acc.append_array(coerced);
			r_inv.args[p.name] = acc;
		} else {
			r_inv.args[p.name] = coerced;
			positional_index++;
		}
	}

	if (r_inv.help_requested) {
		return true;
	}
	for (const ArgSpec &p : spec->positionals) {
		if (!r_inv.args.has(p.name)) {
			if (p.required) {
				r_error.fail("usage", vformat("Missing required argument <%s> for '%s'", p.name, spec->name));
				return false;
			}
			if (p.default_value.get_type() != Variant::NIL) {
				r_inv.args[p.name] = p.default_value;
			}
		}
	}
	for (const ArgSpec &f : spec->flags) {
		if (!r_inv.args.has(f.name)) {
			if (f.required) {
				r_error.fail("usage", vformat("Missing required flag --%s for '%s'", f.name, spec->name));
				return false;
			}
			if (f.default_value.get_type() != Variant::NIL) {
				r_inv.args[f.name] = f.default_value;
			}
		}
	}
	return true;
}

bool IronCLI::parse_request(const Variant &p_request, GlobalOptions &r_globals, Invocation &r_inv, String &r_command, Result &r_error) {
	_register_commands();
	if (p_request.get_type() == Variant::ARRAY) {
		Array a = p_request;
		Vector<String> argv;
		for (int i = 0; i < a.size(); i++) {
			argv.push_back(String(a[i]));
		}
		bool ok = parse(argv, r_globals, r_inv, r_error);
		r_command = r_inv.spec ? r_inv.spec->name : (argv.is_empty() ? String() : argv[0]);
		return ok;
	}
	if (p_request.get_type() != Variant::DICTIONARY) {
		r_error.fail("invalid_request", "A request is an object {\"command\", \"args\"} or {\"argv\": [...]}, or an argv array");
		return false;
	}
	Dictionary req = p_request;
	if (req.has("format")) {
		r_globals.format = req["format"];
	}
	if (req.has("logs")) {
		r_globals.logs = req["logs"];
	}
	if (req.has("argv")) {
		Variant argv = req["argv"];
		if (argv.get_type() != Variant::ARRAY) {
			r_error.fail("invalid_request", "\"argv\" must be an array of strings");
			return false;
		}
		return parse_request(argv, r_globals, r_inv, r_command, r_error);
	}
	String name = String(req.get("command", "")).strip_edges();
	r_command = name;
	const CommandSpec *spec = find_command(name);
	if (!spec) {
		r_error.fail("unknown_command", vformat("Unknown command '%s'", name));
		return false;
	}
	r_inv.spec = spec;
	Dictionary args = req.get("args", Dictionary());
	for (const KeyValue<Variant, Variant> &kv : args) {
		String key = String(kv.key).replace("_", "-");
		const ArgSpec *found = nullptr;
		for (const ArgSpec &p : spec->positionals) {
			if (p.name == key || p.name == String(kv.key)) {
				found = &p;
			}
		}
		if (!found) {
			found = _find_flag(*spec, key);
			if (!found) {
				found = _find_flag(*spec, String(kv.key));
			}
		}
		if (!found) {
			r_error.fail("usage", vformat("Unknown argument '%s' for '%s'", String(kv.key), spec->name));
			return false;
		}
		String err;
		Variant coerced = coerce_arg(*found, kv.value, err);
		if (!err.is_empty()) {
			r_error.fail("usage", err);
			return false;
		}
		r_inv.args[found->name] = coerced;
	}
	if (req.has("passthrough")) {
		Array pt = req["passthrough"];
		for (int i = 0; i < pt.size(); i++) {
			r_inv.passthrough.push_back(String(pt[i]));
		}
	}
	for (const ArgSpec &p : spec->positionals) {
		if (!r_inv.args.has(p.name)) {
			if (p.required) {
				r_error.fail("usage", vformat("Missing required argument '%s' for '%s'", p.name, spec->name));
				return false;
			}
			if (p.default_value.get_type() != Variant::NIL) {
				r_inv.args[p.name] = p.default_value;
			}
		}
	}
	for (const ArgSpec &f : spec->flags) {
		if (!r_inv.args.has(f.name)) {
			if (f.required) {
				r_error.fail("usage", vformat("Missing required argument '%s' for '%s'", f.name, spec->name));
				return false;
			}
			if (f.default_value.get_type() != Variant::NIL) {
				r_inv.args[f.name] = f.default_value;
			}
		}
	}
	return true;
}

// ============================================================================
// Execution
// ============================================================================

MCPTools *IronCLI::get_mcp_tools() {
#ifdef MODULE_MCP_ENABLED
	if (!mcp_tools) {
		mcp_tools = memnew(MCPTools);
	}
	return mcp_tools;
#else
	return nullptr;
#endif
}

void IronCLI::release_mcp_tools() {
#ifdef MODULE_MCP_ENABLED
	if (mcp_tools) {
		memdelete(mcp_tools);
		mcp_tools = nullptr;
	}
#endif
}

bool IronCLI::check_mcp_allowed(const CommandSpec *p_spec, Result &r_result, bool p_other_project) {
	if (!p_spec) {
		return true;
	}
	if (p_spec->mcp_hidden) {
		r_result.fail("usage", vformat("'%s' is not available through iron_cli; use the engine_api tool instead", p_spec->name));
		return false;
	}
	if (p_spec->mcp_other_project_only && !p_other_project) {
		// The server's own project: project_config and game_control own its game (one bridge, one game process).
		const String &name = p_spec->name;
		String tool = "game_control";
		if (name == "game start" || name == "game status" || name == "game stop" || name == "game log") {
			tool = "project_config (run, stop, output)";
		}
		r_result.fail("usage", vformat("'%s' is only available through iron_cli for another project (pass `project`); for this server's own project use the %s tool", name, tool));
		return false;
	}
	if (p_spec->session) {
		r_result.fail("usage", vformat("'%s' cannot run inside a shell or batch session", p_spec->name));
		return false;
	}
	return true;
}

void IronCLI::execute(const Invocation &p_inv, Result &r_result) {
	if (!p_inv.spec) {
		r_result.fail("internal", "No command");
		return;
	}
	if (p_inv.help_requested) {
		// Like `iron help <command>`: plain text unless JSON was asked for explicitly.
		if (session_globals.format != "json") {
			r_result.result = get_help_text(p_inv.spec);
			r_result.raw_text = true;
		} else {
			Dictionary d = get_command_schema(*p_inv.spec);
			d["text"] = get_help_text(p_inv.spec);
			r_result.result = d;
		}
		return;
	}
	if (embedded && !check_mcp_allowed(p_inv.spec, r_result)) {
		return;
	}
	if (p_inv.spec->session && session_depth > 0) {
		r_result.fail("usage", vformat("'%s' cannot run inside a shell or batch session", p_inv.spec->name));
		return;
	}
	if (p_inv.spec->needs_project && !project_loaded) {
		Dictionary details;
		details["cwd"] = OS::get_singleton()->get_cwd();
		r_result.fail("no_project", "No project found: pass --project <dir> or run inside a project folder (project.iron or project.godot)", details);
		return;
	}
	if (!p_inv.spec->handler) {
		r_result.fail("internal", "Command has no handler: " + p_inv.spec->name);
		return;
	}
	p_inv.spec->handler(p_inv, r_result);
}

Dictionary IronCLI::make_envelope(const String &p_command, const Result &p_result, const Array &p_logs, const Variant &p_id, bool p_has_id) {
	Dictionary env;
	if (p_has_id) {
		env["id"] = p_id;
	}
	env["ok"] = p_result.ok;
	env["command"] = p_command;
	env["result"] = p_result.ok ? to_json(p_result.result) : Variant();
	if (p_result.ok) {
		env["error"] = Variant();
	} else {
		Dictionary err;
		err["code"] = p_result.error_code;
		err["message"] = p_result.error_message;
		err["exit_code"] = p_result.exit_code;
		if (p_result.error_details.get_type() != Variant::NIL) {
			err["details"] = to_json(p_result.error_details);
		}
		// Partial results (e.g. build diagnostics, test output) travel with the error.
		if (p_result.result.get_type() != Variant::NIL) {
			env["result"] = to_json(p_result.result);
		}
		env["error"] = err;
	}
	if (!p_logs.is_empty()) {
		env["logs"] = p_logs;
	}
	return env;
}

Dictionary IronCLI::run_argv(const Vector<String> &p_argv, const Variant &p_id) {
	GlobalOptions globals = session_globals;
	Invocation inv;
	Result result;
	String command_name;
	begin_log_capture(globals.logs);
	if (parse(p_argv, globals, inv, result)) {
		command_name = inv.spec->name;
		GlobalOptions saved = session_globals;
		session_globals.format = globals.format;
		session_globals.logs = globals.logs;
		session_globals.pretty = globals.pretty;
		execute(inv, result);
		session_globals = saved;
	} else {
		command_name = inv.spec ? inv.spec->name : (p_argv.is_empty() ? String() : p_argv[0]);
	}
	Array logs = end_log_capture();
	Dictionary env = make_envelope(command_name, result, logs, p_id, p_id.get_type() != Variant::NIL);
	if (result.raw_text) {
		env["$raw_text"] = true;
	}
	if (result.suppress_output) {
		env["$suppress"] = true;
	}
	return env;
}

Dictionary IronCLI::run_request(const Variant &p_request) {
	GlobalOptions globals = session_globals;
	Invocation inv;
	Result result;
	String command_name;
	Variant id;
	bool has_id = false;
	if (p_request.get_type() == Variant::DICTIONARY && Dictionary(p_request).has("id")) {
		id = Dictionary(p_request)["id"];
		has_id = true;
		// JSON numbers parse as floats: echo integral ids back as integers.
		if (id.get_type() == Variant::FLOAT && Math::is_equal_approx(double(id), Math::round(double(id))) && Math::abs(double(id)) < 9e15) {
			id = int64_t(double(id));
		}
	}
	begin_log_capture(globals.logs || (p_request.get_type() == Variant::DICTIONARY && bool(Dictionary(p_request).get("logs", false))));
	if (parse_request(p_request, globals, inv, command_name, result)) {
		command_name = inv.spec->name;
		GlobalOptions saved = session_globals;
		session_globals.format = "json";
		session_globals.logs = globals.logs;
		execute(inv, result);
		session_globals = saved;
		if (embedded) {
			// A long-lived host has no exit hook: free the tools of this request now (api handles are CLI-process state).
			release_mcp_tools();
		}
	}
	Array logs = end_log_capture();
	return make_envelope(command_name, result, logs, id, has_id);
}

// ============================================================================
// Schema and help
// ============================================================================

namespace {

Dictionary _arg_schema(const IronCLI::ArgSpec &p_arg, bool p_flag) {
	Dictionary d;
	d["name"] = p_arg.name;
	if (p_flag) {
		d["flag"] = "--" + p_arg.name;
		if (!p_arg.alias.is_empty()) {
			d["alias"] = p_arg.alias;
		}
	}
	d["type"] = IronCLI::arg_type_name(p_arg.type);
	d["required"] = p_arg.required;
	d["description"] = p_arg.description;
	d["default"] = IronCLI::to_json(p_arg.default_value);
	if (!p_arg.choices.is_empty()) {
		d["choices"] = Variant(p_arg.choices);
	}
	if (p_arg.type == IronCLI::ARG_LIST) {
		d["repeatable"] = true;
	}
	return d;
}

String _arg_usage(const IronCLI::ArgSpec &p_arg) {
	String n = "<" + p_arg.name + ">";
	if (p_arg.type == IronCLI::ARG_LIST) {
		n = "<" + p_arg.name + ">...";
	}
	return p_arg.required ? n : "[" + n + "]";
}

String _flag_usage(const IronCLI::ArgSpec &p_arg) {
	String s = "--" + p_arg.name;
	if (!p_arg.alias.is_empty()) {
		s = p_arg.alias + ", " + s;
	}
	if (p_arg.type == IronCLI::ARG_ENUM) {
		s += " " + String("|").join(p_arg.choices);
	} else if (p_arg.type != IronCLI::ARG_BOOL) {
		s += " <" + IronCLI::arg_type_name(p_arg.type) + ">";
	}
	return s;
}

} // namespace

Dictionary IronCLI::get_command_schema(const CommandSpec &p_spec) {
	Dictionary d;
	d["name"] = p_spec.name;
	d["group"] = p_spec.group;
	d["summary"] = p_spec.summary;
	d["description"] = p_spec.description;
	String usage = "iron " + p_spec.name;
	Array positionals;
	for (const ArgSpec &p : p_spec.positionals) {
		positionals.push_back(_arg_schema(p, false));
		usage += " " + _arg_usage(p);
	}
	if (!p_spec.flags.is_empty()) {
		usage += " [flags]";
	}
	if (p_spec.passthrough) {
		usage += " [-- <args>...]";
	}
	Array flags;
	for (const ArgSpec &f : p_spec.flags) {
		flags.push_back(_arg_schema(f, true));
	}
	d["usage"] = usage;
	d["positionals"] = positionals;
	d["flags"] = flags;
	d["passthrough"] = p_spec.passthrough;
	d["needs_project"] = p_spec.needs_project;
	d["output"] = p_spec.output;
	d["examples"] = Variant(p_spec.examples);
	d["shell_request"] = vformat("{\"id\": 1, \"command\": \"%s\", \"args\": {...}}", p_spec.name);
	if (p_spec.mcp_hidden) {
		d["mcp_hidden"] = true;
	}
	if (p_spec.mcp_other_project_only) {
		d["mcp_other_project_only"] = true;
	}
	return d;
}

Dictionary IronCLI::get_schema() {
	Dictionary schema;
	schema["name"] = "iron";
	schema["schema_version"] = 1;
	schema["engine"] = String(GODOT_VERSION_FULL_NAME);
	schema["invocation"] = "iron [global flags] <command> [subcommand] [args] [flags] [-- passthrough]   (the launcher runs: iron-engine --headless --audio-driver Dummy --cli ...)";
	Dictionary envelope;
	envelope["ok"] = "boolean: true when the command succeeded";
	envelope["command"] = "string: the resolved command name, e.g. \"scene tree\"";
	envelope["result"] = "any: command output (null on failure unless partial results exist)";
	envelope["error"] = "null, or {code, message, exit_code, details?}";
	envelope["logs"] = "optional array of engine log entries {level, message, file?, line?} captured during the command (errors and warnings; everything with --logs)";
	envelope["id"] = "shell/batch only: echoes the request id";
	schema["envelope"] = envelope;
	Array globals;
	{
		ArgSpec a = IronCLIArgs::choice("format", { "json", "text" }, "Output format. Default: json when stdout is not a terminal, text otherwise. --json and --text are shorthands.");
		globals.push_back(_arg_schema(a, true));
		ArgSpec p = IronCLIArgs::flag("project", ARG_PATH, "Project directory (also -C, --path). Default: the nearest folder upwards from the working directory that holds project.iron or project.godot.");
		p.alias = "-C";
		globals.push_back(_arg_schema(p, true));
		globals.push_back(_arg_schema(IronCLIArgs::flag("pretty", ARG_BOOL, "Indent JSON output."), true));
		globals.push_back(_arg_schema(IronCLIArgs::flag("logs", ARG_BOOL, "Include every engine log line in the envelope's logs (default: errors and warnings only)."), true));
		globals.push_back(_arg_schema(IronCLIArgs::flag("help", ARG_BOOL, "Show help for the command instead of running it."), true));
	}
	schema["global_flags"] = globals;
	schema["exit_codes"] = get_exit_codes();
	schema["error_codes"] = get_error_codes();
	Dictionary value_syntax;
	value_syntax["json"] = "Values are JSON: 1, 2.5, true, \"text\", [1, 2], {\"key\": 1}. A token that is not JSON is taken as a plain string.";
	value_syntax["godot_literals"] = "Engine literals work too: Vector3(1, 2, 3), Color(1, 0, 0, 1), &\"string_name\", ^\"node/path\".";
	value_syntax["typed_objects"] = "{\"$type\": \"Vector3\", \"arguments\": [1, 2, 3]}; arrays convert to vectors/colors when the target type is known; resource properties take a res:// path.";
	value_syntax["output"] = "Non-JSON values are returned as {\"$type\": \"Vector3\", \"arguments\": [...]} (round-trips as input); objects as {\"$type\": \"Object\", \"class\", \"path\"?}.";
	schema["values"] = value_syntax;
	Dictionary shell;
	shell["request"] = "One JSON value per line: {\"id\": any, \"command\": \"scene tree\", \"args\": {\"scene\": \"res://main.tscn\"}} or {\"id\": any, \"argv\": [\"scene\", \"tree\", \"res://main.tscn\"]} or a bare argv array. Plain text lines are split like a shell command line.";
	shell["response"] = "One envelope per line, with \"id\" echoed. Send {\"command\": \"exit\"} (or close stdin) to stop.";
	shell["args_keys"] = "\"args\" keys are positional and flag names (dashes or underscores).";
	schema["shell_protocol"] = shell;
	Array cmds;
	for (const CommandSpec &spec : get_commands()) {
		if (!spec.internal) {
			cmds.push_back(get_command_schema(spec));
		}
	}
	schema["commands"] = cmds;
	return schema;
}

String IronCLI::get_help_text(const CommandSpec *p_spec) {
	if (!p_spec) {
		String t;
		t += String(GODOT_VERSION_FULL_NAME) + " command line\n\n";
		t += "Usage: iron [global flags] <command> [args] [flags]\n";
		t += "Every command prints one JSON envelope on stdout ({ok, command, result, error, logs?}); engine logs go to stderr.\n";
		t += "Agents: `iron help --json` returns the full schema; `iron shell` keeps one warm engine for many commands.\n\n";
		for (const String &group : get_groups()) {
			t += group + ":\n";
			for (const CommandSpec &spec : get_commands()) {
				if (spec.internal || spec.group != group) {
					continue;
				}
				t += "  " + spec.name.rpad(26) + " " + spec.summary + "\n";
			}
			t += "\n";
		}
		t += "Global flags: --format json|text (--json, --text), --project/-C <dir>, --pretty, --logs, --help\n";
		t += "Exit codes: 0 ok, 1 error, 2 usage, 3 not found, 4 no project, 5 unavailable, 6 child/build/test failed, 7 timeout, 8 internal\n";
		t += "Run `iron help <command>` for details.\n";
		return t;
	}
	const CommandSpec &s = *p_spec;
	String t;
	Dictionary schema = get_command_schema(s);
	t += String(schema["usage"]) + "\n\n";
	t += s.summary + "\n";
	if (!s.description.is_empty()) {
		t += "\n" + s.description + "\n";
	}
	if (!s.positionals.is_empty()) {
		t += "\nArguments:\n";
		for (const ArgSpec &p : s.positionals) {
			String line = "  " + _arg_usage(p).rpad(24) + " " + p.description;
			if (p.default_value.get_type() != Variant::NIL) {
				line += " (default: " + String(p.default_value) + ")";
			}
			t += line + "\n";
		}
	}
	if (!s.flags.is_empty()) {
		t += "\nFlags:\n";
		for (const ArgSpec &f : s.flags) {
			String line = "  " + _flag_usage(f).rpad(32) + " " + f.description;
			if (f.default_value.get_type() != Variant::NIL && !(f.type == ARG_BOOL && !bool(f.default_value))) {
				line += " (default: " + String(f.default_value) + ")";
			}
			t += line + "\n";
		}
	}
	if (!s.output.is_empty()) {
		t += "\nResult: " + s.output + "\n";
	}
	if (s.needs_project) {
		t += "\nNeeds a project (--project <dir> or run inside one).\n";
	}
	if (!s.examples.is_empty()) {
		t += "\nExamples:\n";
		for (const String &e : s.examples) {
			t += "  " + e + "\n";
		}
	}
	return t;
}

// ============================================================================
// Output
// ============================================================================

String IronCLI::resolve_format(const GlobalOptions &p_globals) {
	if (!p_globals.format.is_empty()) {
		return p_globals.format;
	}
	return json_out_is_tty ? "text" : "json";
}

String IronCLI::render_text(const Variant &p_value, int p_indent) {
	String pad = String(" ").repeat(p_indent);
	switch (p_value.get_type()) {
		case Variant::DICTIONARY: {
			Dictionary d = p_value;
			if (d.is_empty()) {
				return "{}";
			}
			String out;
			for (const KeyValue<Variant, Variant> &kv : d) {
				const Variant &v = kv.value;
				bool nested = (v.get_type() == Variant::DICTIONARY && !Dictionary(v).is_empty()) || (v.get_type() == Variant::ARRAY && !Array(v).is_empty());
				if (nested) {
					out += pad + String(kv.key) + ":\n" + render_text(v, p_indent + 2);
				} else {
					out += pad + String(kv.key) + ": " + render_text(v, 0) + "\n";
				}
			}
			return out;
		}
		case Variant::ARRAY: {
			Array a = p_value;
			if (a.is_empty()) {
				return "[]";
			}
			String out;
			for (int i = 0; i < a.size(); i++) {
				const Variant &v = a[i];
				if (v.get_type() == Variant::DICTIONARY && !Dictionary(v).is_empty()) {
					String inner = render_text(v, p_indent + 2);
					out += pad + "- " + inner.substr(p_indent + 2);
				} else if (v.get_type() == Variant::ARRAY && !Array(v).is_empty()) {
					out += pad + "-\n" + render_text(v, p_indent + 2);
				} else {
					out += pad + "- " + render_text(v, 0) + "\n";
				}
			}
			return out;
		}
		case Variant::NIL:
			return "null";
		case Variant::STRING: {
			String s = p_value;
			if (s.contains_char('\n') && p_indent == 0) {
				return s;
			}
			return s;
		}
		default:
			return String(p_value);
	}
}

String IronCLI::format_envelope(const Dictionary &p_envelope, const String &p_format, bool p_pretty) {
	Dictionary env = p_envelope;
	bool raw = env.has("$raw_text");
	env.erase("$raw_text");
	if (p_format == "text") {
		if (!bool(env["ok"])) {
			Dictionary err = env["error"];
			String t = "error[" + String(err["code"]) + "]: " + String(err["message"]) + "\n";
			if (err.has("details")) {
				t += render_text(err["details"], 2);
			}
			if (env.get("result", Variant()).get_type() != Variant::NIL) {
				t += render_text(env["result"], 0);
			}
			return t.strip_edges(false, true) + "\n";
		}
		Variant result = env["result"];
		if (raw || result.get_type() == Variant::STRING) {
			return String(result).strip_edges(false, true) + "\n";
		}
		String t = render_text(result, 0);
		if (env.has("logs")) {
			int warnings = Array(env["logs"]).size();
			t += vformat("(%d log entr%s; use --format json to see them)\n", warnings, warnings == 1 ? "y" : "ies");
		}
		return t.strip_edges(false, true) + "\n";
	}
	return JSON::stringify(env, p_pretty ? "  " : "", false, true) + "\n";
}

void IronCLI::restore_stdout() {
	if (!stdout_redirected || !json_out) {
		return;
	}
	fflush(json_out);
	fflush(stdout);
#ifdef WINDOWS_ENABLED
	_dup2(_fileno(json_out), _fileno(stdout));
#else
	dup2(fileno(json_out), STDOUT_FILENO);
#endif
}

void IronCLI::emit(const String &p_text) {
	CharString utf8 = p_text.utf8();
	FILE *out = json_out ? json_out : stdout;
	fwrite(utf8.get_data(), 1, utf8.length(), out);
	fflush(out);
}

// ============================================================================
// Value conversion
// ============================================================================

Variant IronCLI::to_json(const Variant &p_value, int p_depth) {
	if (p_depth > 64) {
		return "<max depth>";
	}
	switch (p_value.get_type()) {
		case Variant::NIL:
		case Variant::BOOL:
		case Variant::INT:
		case Variant::STRING:
			return p_value;
		case Variant::FLOAT: {
			double d = p_value;
			if (std::isnan(d) || std::isinf(d)) {
				return String(p_value);
			}
			return p_value;
		}
		case Variant::STRING_NAME:
		case Variant::NODE_PATH:
			return String(p_value);
		case Variant::DICTIONARY: {
			Dictionary in = p_value;
			Dictionary out;
			for (const KeyValue<Variant, Variant> &kv : in) {
				out[String(kv.key)] = to_json(kv.value, p_depth + 1);
			}
			return out;
		}
		case Variant::ARRAY:
		case Variant::PACKED_BYTE_ARRAY:
		case Variant::PACKED_INT32_ARRAY:
		case Variant::PACKED_INT64_ARRAY:
		case Variant::PACKED_FLOAT32_ARRAY:
		case Variant::PACKED_FLOAT64_ARRAY:
		case Variant::PACKED_STRING_ARRAY: {
			Array in = p_value;
			Array out;
			for (int i = 0; i < in.size(); i++) {
				out.push_back(to_json(in[i], p_depth + 1));
			}
			return out;
		}
		case Variant::OBJECT: {
			Object *obj = p_value.get_validated_object();
			if (!obj) {
				return Variant();
			}
			Dictionary out;
			out["$type"] = "Object";
			out["class"] = obj->get_class();
			if (Resource *res = Object::cast_to<Resource>(obj)) {
				if (!res->get_path().is_empty()) {
					out["path"] = res->get_path();
				}
				if (!res->get_name().is_empty()) {
					out["name"] = res->get_name();
				}
			} else if (Node *node = Object::cast_to<Node>(obj)) {
				out["name"] = String(node->get_name());
				if (node->is_inside_tree()) {
					out["path"] = String(node->get_path());
				}
			}
			return out;
		}
		default:
			break;
	}
	// Math and other builtin types: {"$type": "Vector3", "arguments": [1, 2, 3]} (accepted back as input).
	Dictionary native = JSON::from_native(p_value);
	Dictionary out;
	out["$type"] = Variant::get_type_name(p_value.get_type());
	if (native.has("args")) {
		out["arguments"] = native["args"];
	} else {
		out["value"] = String(p_value);
	}
	return out;
}

Variant IronCLI::parse_value_text(const String &p_text) {
	String t = p_text.strip_edges();
	if (t.is_empty()) {
		return p_text;
	}
	const char32_t c = t[0];
	bool json_like = c == '{' || c == '[' || c == '"' || c == '-' || is_digit(c) || t == "true" || t == "false" || t == "null";
	if (json_like) {
		JSON json;
		if (json.parse(t) == OK) {
			Variant v = json.get_data();
			// JSON numbers are floats; keep integral literals as integers.
			if (v.get_type() == Variant::FLOAT && t.is_valid_int()) {
				return t.to_int();
			}
			return v;
		}
	}
	// StringName and NodePath shorthands from GDScript: &"name", ^"path".
	if ((t.begins_with("&\"") || t.begins_with("^\"")) && t.ends_with("\"") && t.length() >= 3) {
		JSON json;
		if (json.parse(t.substr(1)) == OK && json.get_data().get_type() == Variant::STRING) {
			const String inner = json.get_data();
			return c == '&' ? Variant(StringName(inner)) : Variant(NodePath(inner));
		}
	}
	// Godot literal syntax: Vector3(1, 2, 3), Color(...), PackedStringArray(...).
	bool literal_like = (is_ascii_upper_case(c) && t.contains_char('(') && t.ends_with(")")) || t.begins_with("&\"") || t.begins_with("^\"");
	if (literal_like) {
		VariantParser::StreamString ss;
		ss.s = t;
		String err_str;
		int err_line = 0;
		Variant ret;
		if (VariantParser::parse(&ss, ret, err_str, err_line) == OK) {
			return ret;
		}
	}
	return p_text;
}

Variant IronCLI::from_json(const Variant &p_json, Variant::Type p_type, String &r_error, const String &p_hint_class) {
	Variant value = p_json;
	// Explicit typed objects.
	if (value.get_type() == Variant::DICTIONARY) {
		Dictionary d = value;
		if (d.has("$native")) {
			value = JSON::to_native(d["$native"], false);
		} else if (d.has("$type") && String(d["$type"]) != "Object") {
			const String type_name = d["$type"];
			Variant::Type type = Variant::get_type_by_name(type_name);
			if (type == Variant::NIL || type == Variant::OBJECT || type == Variant::VARIANT_MAX) {
				// An inline (built-in) resource: {"$type": "BoxMesh", "properties": {"size": "Vector3(2, 1, 1)"}}.
				if (ClassDB::class_exists(type_name) && ClassDB::is_parent_class(type_name, "Resource") && ClassDB::can_instantiate(type_name)) {
					Ref<Resource> res = Object::cast_to<Resource>(ClassDB::instantiate(type_name));
					ERR_FAIL_COND_V(res.is_null(), Variant());
					Dictionary props = d.get("properties", Dictionary());
					for (const KeyValue<Variant, Variant> &kv : props) {
						bool valid = false;
						Variant current = res->get(kv.key, &valid);
						if (!valid) {
							r_error = vformat("%s has no property '%s'", type_name, String(kv.key));
							return Variant();
						}
						List<PropertyInfo> plist;
						res->get_property_list(&plist);
						Variant::Type prop_type = current.get_type();
						String prop_class;
						for (const PropertyInfo &pi : plist) {
							if (pi.name == String(kv.key)) {
								prop_type = pi.type;
								prop_class = pi.hint == PROPERTY_HINT_RESOURCE_TYPE ? pi.hint_string : String();
								break;
							}
						}
						String err;
						Variant v = from_json(kv.value, prop_type, err, prop_class);
						if (!err.is_empty()) {
							r_error = vformat("%s.%s: %s", type_name, String(kv.key), err);
							return Variant();
						}
						res->set(kv.key, v);
					}
					return res;
				}
				r_error = "Unknown $type: " + type_name + " (expected a Variant type such as Vector3 or an instantiable Resource class)";
				return Variant();
			}
			Array args = d.get("arguments", d.get("args", Array()));
			Vector<Variant> decoded;
			for (int i = 0; i < args.size(); i++) {
				String err;
				decoded.push_back(from_json(args[i], Variant::NIL, err));
				if (!err.is_empty()) {
					r_error = err;
					return Variant();
				}
			}
			Vector<const Variant *> ptrs;
			for (int i = 0; i < decoded.size(); i++) {
				ptrs.push_back(&decoded[i]);
			}
			Callable::CallError ce;
			Variant built;
			Variant::construct(type, built, ptrs.ptrw(), ptrs.size(), ce);
			if (ce.error != Callable::CallError::CALL_OK) {
				// The flat component form `to_json` emits (Transform3D's 12 numbers, packed arrays' elements).
				bool numeric = true;
				for (int i = 0; i < args.size() && numeric; i++) {
					numeric = args[i].get_type() == Variant::INT || args[i].get_type() == Variant::FLOAT;
				}
				Dictionary native;
				native["type"] = type_name;
				native["args"] = args;
				built = numeric ? JSON::to_native(native, false) : Variant();
				if (built.get_type() != type) {
					r_error = vformat("Invalid arguments for %s", type_name);
					return Variant();
				}
			}
			value = built;
		} else if (d.has("$type") && d.has("path")) {
			value = String(d["path"]);
		}
	}
	if (p_type == Variant::NIL || value.get_type() == p_type) {
		if (p_type == Variant::NIL && value.get_type() == Variant::FLOAT) {
			double f = value;
			if (Math::is_equal_approx(f, Math::round(f)) && Math::abs(f) < 9e15 && String(p_json).find_char('.') < 0) {
				return int64_t(f);
			}
		}
		return value;
	}
	if (p_type == Variant::OBJECT) {
		if (value.get_type() == Variant::NIL) {
			return Variant();
		}
		if (value.get_type() == Variant::STRING) {
			String path = value;
			if (!path.begins_with("res://") && !path.begins_with("uid://") && !path.begins_with("user://")) {
				path = to_res_path(path);
			}
			Ref<Resource> res = ResourceLoader::load(path, p_hint_class.contains_char(',') ? String() : p_hint_class);
			if (res.is_null()) {
				r_error = "Failed to load resource: " + path;
				return Variant();
			}
			return res;
		}
		if (value.get_type() == Variant::OBJECT) {
			return value;
		}
		r_error = "Expected a resource path (res://...) or null";
		return Variant();
	}
	// Arrays and {x, y, z} dictionaries to math types.
	if (value.get_type() == Variant::ARRAY && p_type != Variant::ARRAY && !(p_type >= Variant::PACKED_BYTE_ARRAY && p_type <= Variant::PACKED_VECTOR4_ARRAY)) {
		Array a = value;
		Vector<const Variant *> ptrs;
		for (int i = 0; i < a.size(); i++) {
			ptrs.push_back(&a[i]);
		}
		Callable::CallError ce;
		Variant built;
		Variant::construct(p_type, built, ptrs.ptrw(), ptrs.size(), ce);
		if (ce.error == Callable::CallError::CALL_OK) {
			return built;
		}
		r_error = vformat("Cannot build %s from %s", Variant::get_type_name(p_type), String(p_json));
		return Variant();
	}
	if (value.get_type() == Variant::DICTIONARY) {
		Dictionary d = value;
		static const char *const keys_sets[][4] = { { "x", "y", "z", "w" }, { "r", "g", "b", "a" } };
		for (const auto &keys : keys_sets) {
			if (d.has(keys[0]) && d.has(keys[1])) {
				Array a;
				for (const char *k : keys) {
					if (d.has(k)) {
						a.push_back(d[k]);
					}
				}
				return from_json(a, p_type, r_error, p_hint_class);
			}
		}
	}
	if (value.get_type() == Variant::STRING && p_type != Variant::STRING) {
		Variant literal = parse_value_text(value);
		if (literal.get_type() == p_type) {
			return literal;
		}
		if (p_type == Variant::STRING_NAME || p_type == Variant::NODE_PATH) {
			return VariantUtilityFunctions::type_convert(value, p_type);
		}
		if (literal.get_type() != Variant::STRING) {
			value = literal;
		}
	}
	if (!Variant::can_convert(value.get_type(), p_type)) {
		r_error = vformat("Cannot convert %s to %s", Variant::get_type_name(value.get_type()), Variant::get_type_name(p_type));
		return Variant();
	}
	return VariantUtilityFunctions::type_convert(value, p_type);
}

// ============================================================================
// Paths
// ============================================================================

String IronCLI::find_project_upwards(const String &p_from) {
	String dir = p_from.simplify_path();
	for (int guard = 0; guard < 128 && !dir.is_empty(); guard++) {
		if (!ProjectSettings::find_project_file(dir).is_empty()) {
			return dir;
		}
		String parent = dir.get_base_dir();
		if (parent == dir || parent.is_empty()) {
			break;
		}
		dir = parent;
	}
	return String();
}

String IronCLI::to_res_path(const String &p_path) {
	if (p_path.begins_with("uid://") || p_path.begins_with("user://")) {
		return p_path;
	}
	String root = project_dir;
	String abs = p_path;
	if (p_path.begins_with("res://")) {
		// res:// paths without ".." segments are returned as they are. With them, resolve against the project
		// directory so that `res://../x` is seen as the outside path it really is (and rejected by callers).
		if (!p_path.contains("..") || root.is_empty()) {
			return p_path;
		}
		abs = root.path_join(p_path.substr(6));
	} else if (abs.is_relative_path()) {
		String cwd = OS::get_singleton()->get_cwd();
		if (!root.is_empty() && !(cwd + "/").begins_with(root.trim_suffix("/") + "/")) {
			abs = root.path_join(p_path);
		} else {
			abs = cwd.path_join(p_path);
		}
	}
	abs = abs.simplify_path();
	if (!root.is_empty()) {
		String r = root.trim_suffix("/");
		if (abs == r) {
			return "res://";
		}
		if (abs.begins_with(r + "/")) {
			return "res://" + abs.substr(r.length() + 1);
		}
	}
	return abs;
}

String IronCLI::to_global_path(const String &p_path) {
	String res = to_res_path(p_path);
	if (res.begins_with("res://") || res.begins_with("user://")) {
		return ProjectSettings::get_singleton()->globalize_path(res);
	}
	return res;
}

bool IronCLI::is_same_directory(const String &p_a, const String &p_b) {
	auto canonical = [](const String &p_path) {
		return OS::get_singleton()->get_real_path(p_path.simplify_path()).simplify_path().trim_suffix("/");
	};
	return canonical(p_a) == canonical(p_b);
}

bool IronCLI::is_inside_project(const String &p_path) {
	const String res = to_res_path(p_path);
	if (!res.begins_with("res://")) {
		return false;
	}
	// A ".." segment that survived to_res_path (no project directory known) can still leave the project.
	for (const String &seg : res.substr(6).split("/")) {
		if (seg == "..") {
			return false;
		}
	}
	return true;
}

// ============================================================================
// Child processes
// ============================================================================

String IronCLI::get_engine_path() {
	return OS::get_singleton()->get_executable_path();
}

List<String> IronCLI::silent_engine_args(bool p_render) {
	List<String> args;
	args.push_back(p_render ? "--background" : "--headless");
	args.push_back("--audio-driver");
	args.push_back("Dummy");
	return args;
}

namespace {

void _append_capped(Vector<uint8_t> &r_buffer, const uint8_t *p_data, int p_size, int p_limit, bool &r_truncated) {
	int old = r_buffer.size();
	r_buffer.resize(old + p_size);
	memcpy(r_buffer.ptrw() + old, p_data, p_size);
	if (p_limit > 0 && r_buffer.size() > p_limit * 2) {
		int drop = r_buffer.size() - p_limit;
		Vector<uint8_t> tail;
		tail.resize(p_limit);
		memcpy(tail.ptrw(), r_buffer.ptr() + drop, p_limit);
		r_buffer = tail;
		r_truncated = true;
	}
}

String _buffer_text(const Vector<uint8_t> &p_buffer, int p_limit, bool &r_truncated) {
	int start = 0;
	if (p_limit > 0 && p_buffer.size() > p_limit) {
		start = p_buffer.size() - p_limit;
		r_truncated = true;
	}
	return String::utf8((const char *)p_buffer.ptr() + start, p_buffer.size() - start);
}

} // namespace

IronCLI::ProcessResult IronCLI::run_process(const String &p_path, const List<String> &p_args, const ProcessOptions &p_options) {
	ProcessResult r;
	uint64_t start = OS::get_singleton()->get_ticks_usec();
	Dictionary pipes = OS::get_singleton()->execute_with_pipe(p_path, p_args, false);
	if (pipes.is_empty() || !pipes.has("pid")) {
		r.error = ERR_CANT_FORK;
		return r;
	}
	Ref<FileAccess> io = pipes["stdio"];
	Ref<FileAccess> er = pipes["stderr"];
	ProcessID pid = int64_t(pipes["pid"]);
	Vector<uint8_t> out_buf;
	Vector<uint8_t> err_buf;
	uint8_t chunk[8192];
	bool running = true;
	while (true) {
		bool got = false;
		for (int s = 0; s < 2; s++) {
			Ref<FileAccess> f = s == 0 ? io : er;
			if (f.is_null()) {
				continue;
			}
			while (true) {
				uint64_t n = f->get_buffer(chunk, sizeof(chunk));
				if (n == 0 || n == uint64_t(-1)) {
					break;
				}
				got = true;
				if (p_options.stream) {
					fwrite(chunk, 1, n, stderr);
				}
				_append_capped(s == 0 ? out_buf : err_buf, chunk, (int)n, p_options.capture_limit, s == 0 ? r.out_truncated : r.err_truncated);
				if (n < sizeof(chunk)) {
					break;
				}
			}
		}
		if (p_options.stream && got) {
			fflush(stderr);
		}
		if (!running) {
			if (!got) {
				break;
			}
			continue;
		}
		running = OS::get_singleton()->is_process_running(pid);
		if (running && p_options.timeout_sec > 0.0 && (OS::get_singleton()->get_ticks_usec() - start) > uint64_t(p_options.timeout_sec * 1000000.0)) {
			// OS::kill sends SIGKILL and reaps the child, so it must not be queried afterwards.
			OS::get_singleton()->kill(pid);
			r.timed_out = true;
			running = false;
		}
		if (running && !got) {
			OS::get_singleton()->delay_usec(3000);
		}
	}
	r.exit_code = r.timed_out ? -1 : OS::get_singleton()->get_process_exit_code(pid);
	if (io.is_valid()) {
		io->close();
	}
	if (er.is_valid()) {
		er->close();
	}
	r.duration_ms = double(OS::get_singleton()->get_ticks_usec() - start) / 1000.0;
	r.out = _buffer_text(out_buf, p_options.capture_limit, r.out_truncated);
	r.err = _buffer_text(err_buf, p_options.capture_limit, r.err_truncated);
	return r;
}

namespace {

// Removes ANSI escape sequences (colors, cursor moves) so captured output is plain text.
String _strip_ansi(const String &p_text) {
	if (!p_text.contains_char(0x1b)) {
		return p_text;
	}
	String out;
	const int len = p_text.length();
	for (int i = 0; i < len; i++) {
		const char32_t c = p_text[i];
		if (c == 0x1b && i + 1 < len && p_text[i + 1] == '[') {
			i += 2;
			while (i < len && !(p_text[i] >= 0x40 && p_text[i] <= 0x7e)) {
				i++;
			}
			continue;
		}
		out += c;
	}
	return out;
}

} // namespace

Dictionary IronCLI::process_result_to_dict(const ProcessResult &p_result, bool p_include_output) {
	Dictionary d;
	d["exit_code"] = p_result.exit_code;
	d["timed_out"] = p_result.timed_out;
	d["duration_ms"] = Math::round(p_result.duration_ms * 10.0) / 10.0;
	if (p_include_output) {
		d["stdout"] = _strip_ansi(p_result.out);
		d["stderr"] = _strip_ansi(p_result.err);
		if (p_result.out_truncated || p_result.err_truncated) {
			d["output_truncated"] = true;
		}
	}
	return d;
}

Array IronCLI::extract_engine_errors(const String &p_output, int p_limit) {
	Array errors;
	Vector<String> lines = _strip_ansi(p_output).split("\n");
	for (int i = 0; i < lines.size() && errors.size() < p_limit; i++) {
		String line = lines[i].strip_edges(false, true);
		String level;
		String message;
		static const char *const prefixes[][2] = {
			{ "SCRIPT ERROR: ", "script_error" },
			{ "USER SCRIPT ERROR: ", "script_error" },
			{ "SHADER ERROR: ", "shader_error" },
			{ "USER ERROR: ", "error" },
			{ "ERROR: ", "error" },
			{ "WARNING: ", "warning" },
			{ "USER WARNING: ", "warning" },
		};
		String stripped = line.strip_edges();
		for (const auto &p : prefixes) {
			if (stripped.begins_with(p[0])) {
				level = p[1];
				message = stripped.substr(strlen(p[0]));
				break;
			}
		}
		if (level.is_empty()) {
			continue;
		}
		Dictionary e;
		e["level"] = level;
		e["message"] = message;
		if (i + 1 < lines.size() && lines[i + 1].strip_edges().begins_with("at: ")) {
			e["at"] = lines[i + 1].strip_edges().substr(4);
		}
		errors.push_back(e);
	}
	return errors;
}

String IronCLI::find_dotnet() {
	OS *os = OS::get_singleton();
#ifdef WINDOWS_ENABLED
	const String exe = "dotnet.exe";
	const String sep = ";";
#else
	const String exe = "dotnet";
	const String sep = ":";
#endif
	if (os->has_environment("DOTNET_ROOT")) {
		String candidate = os->get_environment("DOTNET_ROOT").path_join(exe);
		if (FileAccess::exists(candidate)) {
			return candidate;
		}
	}
	Vector<String> dirs = os->get_environment("PATH").split(sep, false);
#ifndef WINDOWS_ENABLED
	dirs.push_back("/usr/local/share/dotnet");
	dirs.push_back("/opt/homebrew/bin");
	dirs.push_back("/usr/local/bin");
	dirs.push_back("/usr/share/dotnet");
	if (os->has_environment("HOME")) {
		dirs.push_back(os->get_environment("HOME").path_join(".dotnet"));
	}
#endif
	for (const String &d : dirs) {
		String candidate = d.path_join(exe);
		if (FileAccess::exists(candidate)) {
			return candidate;
		}
	}
	return String();
}

// ============================================================================
// Engine integration
// ============================================================================

void IronCLI::set_command_line(const List<String> &p_args) {
	command_line = p_args;
	if (stdout_redirected) {
		return;
	}
	// Only envelopes may reach stdout: duplicate the real stdout for them, then point fd 1 at stderr so engine prints,
	// C# Console output and child echoes all land on stderr.
	fflush(stdout);
#ifdef WINDOWS_ENABLED
	int saved = _dup(_fileno(stdout));
	if (saved >= 0) {
		json_out_is_tty = _isatty(saved);
		_dup2(_fileno(stderr), _fileno(stdout));
		json_out = _fdopen(saved, "w");
	}
#else
	// Close-on-exec: a detached child (`iron game start`) must not keep the caller's stdout pipe open.
	int saved = fcntl(STDOUT_FILENO, F_DUPFD_CLOEXEC, 3);
	if (saved >= 0) {
		// Child processes must not inherit the caller's stdout: `dotnet build` leaves MSBuild nodes running for minutes, and a
		// caller that reads our stdout to EOF (a pipe, `$(iron build)`) would wait for them.
		fcntl(saved, F_SETFD, FD_CLOEXEC);
		json_out_is_tty = isatty(saved);
		dup2(STDERR_FILENO, STDOUT_FILENO);
		json_out = fdopen(saved, "w");
	}
#endif
	stdout_redirected = true;
}

String IronCLI::get_setup_project_path() {
	Vector<String> argv;
	for (const String &a : command_line) {
		argv.push_back(a);
	}
	GlobalOptions globals;
	Vector<String> words;
	for (int i = 0; i < argv.size(); i++) {
		if (argv[i] == "--") {
			break;
		}
		Result ignored;
		if (_parse_global(argv, i, globals, ignored)) {
			continue;
		}
		if (!argv[i].begins_with("-") && words.size() < 2) {
			words.push_back(argv[i]);
		}
	}
	String cwd = OS::get_singleton()->get_cwd();
	if (!globals.project.is_empty()) {
		String p = globals.project;
		if (p.is_relative_path()) {
			p = cwd.path_join(p);
		}
		p = p.simplify_path();
		// Accept a path to the project file itself.
		if (ProjectSettings::is_project_file_name(p.get_file()) && FileAccess::exists(p)) {
			p = p.get_base_dir();
		}
		return p;
	}
	// `project create` must not load the project it may be nested in.
	if (words.size() >= 2 && words[0] == "project" && words[1] == "create") {
		return String();
	}
	return find_project_upwards(cwd);
}

void IronCLI::attach_running_engine() {
	if (embedded) {
		return;
	}
	_register_commands();
	if (!logger_installed) {
		OS::get_singleton()->add_logger(memnew(IronCLILogger));
		logger_installed = true;
	}
	ProjectSettings *ps = ProjectSettings::get_singleton();
	project_loaded = ps && ps->is_project_loaded();
	project_dir = project_loaded ? ps->get_resource_path() : String();
	// The host owns the main loop and pumps it between requests; commands that wait on frames may pump it too.
	main_loop_active = true;
	// Like a shell: `shell`, `batch` and `mcp` cannot start inside this process.
	session_depth = 1;
	embedded = true;
}

void IronCLI::detach_running_engine() {
	embedded = false;
	main_loop_active = false;
	session_depth = 0;
}

int IronCLI::main_start() {
	_register_commands();
	if (!logger_installed) {
		OS::get_singleton()->add_logger(memnew(IronCLILogger));
		logger_installed = true;
	}

	ProjectSettings *ps = ProjectSettings::get_singleton();
	project_loaded = ps && ps->is_project_loaded();
	project_dir = project_loaded ? ps->get_resource_path() : String();

	// Main::start installs the SceneTree before calling us and deletes it afterwards.
	SceneTree *tree = Object::cast_to<SceneTree>(OS::get_singleton()->get_main_loop());
	ERR_FAIL_NULL_V(tree, EXIT_FAILURE);
	ResourceLoader::add_custom_loaders();
	ResourceSaver::add_custom_savers();
	tree->get_root()->set_embedding_subwindows(true);
	GDExtensionManager::get_singleton()->startup();
	tree->initialize();
	main_loop_active = true;

	Vector<String> argv;
	for (const String &a : command_line) {
		argv.push_back(a);
	}
	// Global options apply to the whole process (shell/batch requests inherit them).
	GlobalOptions globals;
	{
		Invocation probe;
		Result ignored;
		parse(argv, globals, probe, ignored);
	}
	session_globals = globals;

	Dictionary env = run_argv(argv);
	int exit_code = EXIT_OK;
	if (!bool(env["ok"])) {
		exit_code = int(Dictionary(env["error"]).get("exit_code", EXIT_ERROR));
	}
	if (!env.has("$suppress")) {
		String format = resolve_format(globals);
		if (env.has("$raw_text") && globals.format.is_empty()) {
			// Human-oriented output (`iron help <command>`) stays plain text unless JSON was asked for.
			format = "text";
		}
		emit(format_envelope(env, format, globals.pretty));
	}
	if (json_out) {
		fflush(json_out);
	}

	main_loop_active = false;
	release_mcp_tools();
	tree->finalize();
	OS::get_singleton()->set_exit_code(exit_code);
	return EXIT_SUCCESS;
}
