/**************************************************************************/
/* iron_cli_commands_session.cpp                                          */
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

// Iron CLI: `shell` (persistent JSON-lines REPL) and `batch` (many commands in one warm engine process).

#include "iron_cli.h"

#include "core/io/file_access.h"
#include "core/io/json.h"
#include "core/os/os.h"
#include "main/main.h"

#include <cstdio>
#include <cstring>

using namespace IronCLIArgs;

namespace {

// Splits a command line like a POSIX shell: whitespace separates, '...' and "..." quote, backslash escapes.
Vector<String> _split_command_line(const String &p_line) {
	Vector<String> out;
	String current;
	bool in_token = false;
	char32_t quote = 0;
	for (int i = 0; i < p_line.length(); i++) {
		char32_t c = p_line[i];
		if (quote) {
			if (c == quote) {
				quote = 0;
			} else if (c == '\\' && quote == '"' && i + 1 < p_line.length()) {
				current += p_line[++i];
			} else {
				current += c;
			}
			continue;
		}
		if (c == '\'' || c == '"') {
			quote = c;
			in_token = true;
		} else if (c == '\\' && i + 1 < p_line.length()) {
			current += p_line[++i];
			in_token = true;
		} else if (c == ' ' || c == '\t') {
			if (in_token) {
				out.push_back(current);
				current = String();
				in_token = false;
			}
		} else {
			current += c;
			in_token = true;
		}
	}
	if (in_token) {
		out.push_back(current);
	}
	return out;
}

bool _read_line(FILE *p_in, String &r_line) {
	Vector<char> bytes;
	char buf[65536];
	bool got = false;
	while (fgets(buf, sizeof(buf), p_in)) {
		got = true;
		size_t len = strlen(buf);
		int old = bytes.size();
		bytes.resize(old + len);
		memcpy(bytes.ptrw() + old, buf, len);
		if (len > 0 && buf[len - 1] == '\n') {
			break;
		}
	}
	if (!got) {
		return false;
	}
	r_line = String::utf8(bytes.ptr(), bytes.size());
	return true;
}

// A request line: a JSON object/array, or a plain command line. Returns false (with an error envelope) when malformed.
bool _parse_line(const String &p_line, Variant &r_request, Dictionary &r_error_env) {
	String line = p_line.strip_edges();
	if (line.begins_with("{") || line.begins_with("[")) {
		JSON json;
		if (json.parse_keeping_integers(line) != OK) {
			IronCLI::Result r;
			Dictionary details;
			details["line"] = line.left(200);
			details["parse_error"] = json.get_error_message();
			r.fail("invalid_request", "The request is not valid JSON", details);
			r_error_env = IronCLI::make_envelope(String(), r, Array());
			return false;
		}
		r_request = json.get_data();
		return true;
	}
	Array argv;
	for (const String &a : _split_command_line(line)) {
		argv.push_back(a);
	}
	r_request = argv;
	return true;
}

bool _is_exit(const Variant &p_request) {
	if (p_request.get_type() == Variant::DICTIONARY) {
		String c = Dictionary(p_request).get("command", "");
		return c == "exit" || c == "quit";
	}
	if (p_request.get_type() == Variant::PACKED_STRING_ARRAY || p_request.get_type() == Variant::ARRAY) {
		Array a = p_request;
		return a.size() == 1 && (String(a[0]) == "exit" || String(a[0]) == "quit");
	}
	return false;
}

String _format(const Dictionary &p_env) {
	const IronCLI::GlobalOptions &g = IronCLI::get_session_globals();
	String format = g.format == "text" ? "text" : "json";
	return IronCLI::format_envelope(p_env, format, false);
}

void _settle() {
	// Flush deferred calls and queued frees between requests.
	if (IronCLI::is_main_loop_active()) {
		Main::iteration();
	}
}

void cmd_shell(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	r.suppress_output = true;
	IronCLI::set_session_depth(IronCLI::get_session_depth() + 1);
	int handled = 0;
	if (boolean(p_inv, "hello")) {
		Dictionary ready;
		ready["event"] = "ready";
		ready["protocol"] = 1;
		ready["project"] = IronCLI::is_project_loaded() ? Variant(IronCLI::get_project_dir()) : Variant();
		ready["pid"] = OS::get_singleton()->get_process_id();
		IronCLI::emit(JSON::stringify(ready, "", false) + "\n");
	}
	String line;
	while (_read_line(stdin, line)) {
		String stripped = line.strip_edges();
		if (stripped.is_empty() || stripped.begins_with("#")) {
			continue;
		}
		Variant request;
		Dictionary env;
		if (!_parse_line(stripped, request, env)) {
			IronCLI::emit(_format(env));
			continue;
		}
		if (_is_exit(request)) {
			IronCLI::Result bye;
			Dictionary d;
			d["handled"] = handled;
			bye.result = d;
			Variant id = request.get_type() == Variant::DICTIONARY ? Dictionary(request).get("id", Variant()) : Variant();
			if (id.get_type() == Variant::FLOAT && double(id) == double(int64_t(double(id)))) {
				id = int64_t(double(id));
			}
			IronCLI::emit(_format(IronCLI::make_envelope("exit", bye, Array(), id, id.get_type() != Variant::NIL)));
			break;
		}
		env = IronCLI::run_request(request);
		handled++;
		IronCLI::emit(_format(env));
		_settle();
	}
	IronCLI::set_session_depth(IronCLI::get_session_depth() - 1);
	Dictionary d;
	d["handled"] = handled;
	r.result = d;
}

void cmd_batch(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	String source = str(p_inv, "file");
	String text;
	if (source == "-") {
		String line;
		while (_read_line(stdin, line)) {
			text += line;
			if (!line.ends_with("\n")) {
				text += "\n";
			}
		}
	} else {
		String path = source.is_relative_path() ? OS::get_singleton()->get_cwd().path_join(source) : source;
		if (!FileAccess::exists(path)) {
			r.fail("not_found", "Batch file not found: " + path);
			return;
		}
		text = FileAccess::get_file_as_string(path);
	}
	const bool stream = boolean(p_inv, "stream");
	const bool stop = boolean(p_inv, "stop-on-error");
	IronCLI::set_session_depth(IronCLI::get_session_depth() + 1);
	Array responses;
	int ok = 0;
	int failed = 0;
	int index = 0;
	for (const String &raw : text.split("\n", false)) {
		String line = raw.strip_edges();
		if (line.is_empty() || line.begins_with("#")) {
			continue;
		}
		Variant request;
		Dictionary env;
		if (_parse_line(line, request, env)) {
			if (request.get_type() == Variant::DICTIONARY && !Dictionary(request).has("id")) {
				Dictionary d = request;
				d["id"] = index;
				request = d;
			}
			env = IronCLI::run_request(request);
		}
		index++;
		if (bool(env.get("ok", false))) {
			ok++;
		} else {
			failed++;
		}
		if (stream) {
			IronCLI::emit(_format(env));
		} else {
			responses.push_back(env);
		}
		_settle();
		if (stop && !bool(env.get("ok", false))) {
			break;
		}
	}
	IronCLI::set_session_depth(IronCLI::get_session_depth() - 1);
	Dictionary out;
	out["count"] = ok + failed;
	out["succeeded"] = ok;
	out["failed"] = failed;
	if (!stream) {
		out["responses"] = responses;
	}
	r.result = out;
	if (failed > 0) {
		r.fail("failed", vformat("%d of %d batch command(s) failed", failed, ok + failed));
	}
}

} // namespace

void iron_cli_register_session_commands() {
	{
		IronCLI::CommandSpec c;
		c.name = "shell";
		c.group = "session";
		c.summary = "Persistent JSON-lines session: one request per stdin line, one envelope per stdout line.";
		c.description = "Keeps one engine (and the loaded project, C# assemblies and api handles) warm for many commands. A request is {\"id\": any, \"command\": \"scene tree\", \"args\": {\"scene\": \"res://main.tscn\"}}, {\"id\": any, \"argv\": [\"scene\", \"tree\", \"res://main.tscn\"]}, a bare argv array, or a plain command line. Every response echoes \"id\". Send {\"command\": \"exit\"} or close stdin to stop.";
		c.flags.push_back(flag("hello", IronCLI::ARG_BOOL, "Print a {\"event\": \"ready\"} line before reading requests."));
		c.examples.push_back("printf '%s\\n' '{\"id\":1,\"command\":\"version\"}' '{\"id\":2,\"argv\":[\"scene\",\"tree\",\"res://main.tscn\"]}' | iron shell");
		c.output = "One envelope per request line (with id). No final envelope.";
		c.session = true;
		c.handler = cmd_shell;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "batch";
		c.group = "session";
		c.summary = "Run a JSON-lines file of requests (or - for stdin) in one warm engine process.";
		c.description = "Same request format as `iron shell`; lines starting with # are comments. Requests without an id get their index. With --stream, each envelope is printed as it completes, followed by the summary envelope.";
		c.positionals.push_back(pos("file", IronCLI::ARG_PATH, "Requests file (.jsonl), or - for stdin."));
		c.flags.push_back(flag("stop-on-error", IronCLI::ARG_BOOL, "Stop at the first failed request."));
		c.flags.push_back(flag("stream", IronCLI::ARG_BOOL, "Print each response as a line as soon as it completes."));
		c.examples.push_back("iron batch requests.jsonl");
		c.examples.push_back("printf '%s\\n' '[\"version\"]' '[\"project\", \"info\"]' | iron batch -");
		c.output = "{count, succeeded, failed, responses?: [envelopes]}; fails (exit 1) when any request failed.";
		c.session = true;
		c.handler = cmd_batch;
		IronCLI::add_command(c);
	}
}
