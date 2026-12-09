/**************************************************************************/
/* iron_cli_commands_game.cpp                                             */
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

// Iron CLI: `game` commands. A game started with `iron game start` listens on 127.0.0.1 (--mcp-bridge-listen) and the
// other `iron game ...` processes attach to it, send one command and exit.
//
// Security model: the listener is opt-in, binds to the loopback interface only and refuses every peer that does not
// send a random 256-bit token. The token reaches the game through the IRON_ENGINE_MCP_BRIDGE_TOKEN environment
// variable (which the game removes from its own environment) and is kept in <project>/.iron/game.json, created with
// mode 0600 (owner only) on Unix. Whoever can read that file, or the game's environment, can drive the game: treat it as
// a credential and do not commit .iron/.

#include "iron_cli.h"
#include "iron_cli_util.h"

#include "core/config/project_settings.h"
#include "core/crypto/crypto_core.h"
#include "core/io/dir_access.h"
#include "core/io/file_access.h"
#include "core/io/json.h"
#include "core/io/resource_loader.h"
#include "core/os/os.h"

#include "modules/modules_enabled.gen.h" // For mcp.

#ifdef MODULE_MCP_ENABLED
#include "modules/mcp/mcp_bridge.h"
#endif

#ifdef UNIX_ENABLED
#include <errno.h>
#include <signal.h>
#include <stdio.h>
#endif

#ifdef WINDOWS_ENABLED
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#endif

using namespace IronCLIArgs;

namespace {

const char *const TOKEN_ENV = "IRON_ENGINE_MCP_BRIDGE_TOKEN";
const char *const PORT_FILE_ENV = "IRON_ENGINE_MCP_BRIDGE_PORT_FILE";

struct GameState {
	int64_t pid = 0;
	int port = 0;
	String token;
	String log;
	String scene;
	String render;
	double started = 0.0; // Unix time, seconds.
	Array command_line;
};

String _iron_dir() {
	return IronCLI::get_project_dir().path_join(".iron");
}

String _state_path() {
	return _iron_dir().path_join("game.json");
}

String _port_file_path() {
	return _iron_dir().path_join("game.port");
}

String _default_log_path() {
	return _iron_dir().path_join("game.log");
}

bool _load_state(GameState &r_state) {
	const String path = _state_path();
	if (!FileAccess::exists(path)) {
		return false;
	}
	Variant parsed = JSON::parse_string(FileAccess::get_file_as_string(path));
	if (parsed.get_type() != Variant::DICTIONARY) {
		return false;
	}
	Dictionary d = parsed;
	r_state.pid = d.get("pid", 0);
	r_state.port = d.get("port", 0);
	r_state.token = d.get("token", "");
	r_state.log = d.get("log", _default_log_path());
	r_state.scene = d.get("scene", "");
	r_state.render = d.get("render", "");
	r_state.started = d.get("started", 0.0);
	r_state.command_line = d.get("command_line", Array());
	return r_state.pid > 0 && r_state.port > 0 && !r_state.token.is_empty();
}

void _remove_state() {
	const String path = _state_path();
	if (FileAccess::exists(path)) {
		DirAccess::remove_absolute(path);
	}
	const String port_file = _port_file_path();
	if (FileAccess::exists(port_file)) {
		DirAccess::remove_absolute(port_file);
	}
}

Error _save_state(const GameState &p_state) {
	const String path = _state_path();
	DirAccess::make_dir_recursive_absolute(path.get_base_dir());
	const BitField<FileAccess::UnixPermissionFlags> owner_only = BitField<FileAccess::UnixPermissionFlags>(FileAccess::UNIX_READ_OWNER | FileAccess::UNIX_WRITE_OWNER);
	{
		// Create the file and restrict it before the token is written into it.
		Ref<FileAccess> f = FileAccess::open(path, FileAccess::WRITE);
		if (f.is_null()) {
			return FileAccess::get_open_error();
		}
	}
	FileAccess::set_unix_permissions(path, owner_only); // Not supported (and not needed) on Windows.
	Dictionary d;
	d["pid"] = p_state.pid;
	d["port"] = p_state.port;
	d["token"] = p_state.token;
	d["log"] = p_state.log;
	d["scene"] = p_state.scene;
	d["render"] = p_state.render;
	d["started"] = p_state.started;
	d["command_line"] = p_state.command_line;
	{
		Ref<FileAccess> f = FileAccess::open(path, FileAccess::WRITE);
		if (f.is_null()) {
			return FileAccess::get_open_error();
		}
		f->store_string(JSON::stringify(d, "\t"));
	}
	FileAccess::set_unix_permissions(path, owner_only);
	return OK;
}

// Whether a process (not necessarily a child of this one) is alive. A killed process that its parent has not reaped yet
// still answers kill(pid, 0), so Linux also reads the state from /proc. On Windows OS::is_process_running only knows
// the processes that this very process started, so the process is opened by its id instead.
bool _pid_alive(int64_t p_pid) {
	if (p_pid <= 0) {
		return false;
	}
#if defined(UNIX_ENABLED)
	if (::kill((pid_t)p_pid, 0) != 0 && errno != EPERM) {
		return false;
	}
#ifdef __linux__
	// procfs files report a length of 0, so read the line instead of the whole file.
	Ref<FileAccess> proc = FileAccess::open(vformat("/proc/%d/stat", (int)p_pid), FileAccess::READ);
	const String stat = proc.is_valid() ? proc->get_line() : String();
	const int paren = stat.rfind(")");
	if (paren >= 0 && paren + 2 < stat.length() && stat[paren + 2] == 'Z') {
		return false;
	}
#endif
	return true;
#elif defined(WINDOWS_ENABLED)
	HANDLE process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, (DWORD)p_pid);
	if (!process) {
		return false;
	}
	DWORD exit_code = 0;
	const bool alive = GetExitCodeProcess(process, &exit_code) && exit_code == STILL_ACTIVE;
	CloseHandle(process);
	return alive;
#else
	return OS::get_singleton()->is_process_running((ProcessID)p_pid);
#endif
}

// Whether the live process p_pid is a game started by `iron game start`: 1 yes, 0 no, -1 cannot tell (only Linux can
// read another process's command line). A stale game.json can name a pid that the system has since given to an
// unrelated program, so nothing is killed unless the process is proven to be the game.
int _is_game_process(int64_t p_pid) {
#ifdef __linux__
	FILE *f = fopen(vformat("/proc/%d/cmdline", (int)p_pid).utf8().get_data(), "rb");
	if (!f) {
		return 0;
	}
	// Arguments are separated by NUL characters; the game's own flag is one argument of its own.
	Vector<String> arguments;
	String current;
	int c;
	size_t count = 0;
	while ((c = fgetc(f)) != EOF && count++ < 1048576) {
		if (c == 0) {
			arguments.push_back(current);
			current = String();
		} else {
			current += String::chr((char32_t)(uint8_t)c);
		}
	}
	fclose(f);
	return arguments.has("--mcp-bridge-listen") ? 1 : 0;
#else
	return -1;
#endif
}

// A live process that is not known to be something else than the game (see _is_game_process).
bool _game_alive(int64_t p_pid) {
	return _pid_alive(p_pid) && _is_game_process(p_pid) != 0;
}

// Starts the engine without inheriting this process's stdin/stdout/stderr: otherwise whoever reads our output until EOF
// (a pipe in a script or an agent harness) would wait for the game to exit.
Error _spawn_detached(const String &p_exe, const List<String> &p_args, ProcessID &r_pid) {
#ifdef UNIX_ENABLED
	List<String> sh_args;
	sh_args.push_back("-c");
	sh_args.push_back("exec \"$0\" \"$@\" </dev/null >/dev/null 2>&1");
	sh_args.push_back(p_exe);
	for (const String &a : p_args) {
		sh_args.push_back(a);
	}
	return OS::get_singleton()->create_process("/bin/sh", sh_args, &r_pid);
#else
	return OS::get_singleton()->create_process(p_exe, p_args, &r_pid);
#endif
}

void _kill_pid(int64_t p_pid) {
#if defined(UNIX_ENABLED)
	::kill((pid_t)p_pid, SIGKILL);
#elif defined(WINDOWS_ENABLED)
	HANDLE process = OpenProcess(PROCESS_TERMINATE, FALSE, (DWORD)p_pid);
	if (process) {
		TerminateProcess(process, 1);
		CloseHandle(process);
	}
#else
	OS::get_singleton()->kill((ProcessID)p_pid);
#endif
}

bool _wait_for_exit(int64_t p_pid, double p_seconds) {
	const uint64_t deadline = OS::get_singleton()->get_ticks_msec() + (uint64_t)(p_seconds * 1000.0);
	while (_pid_alive(p_pid)) {
		if (OS::get_singleton()->get_ticks_msec() >= deadline) {
			return false;
		}
		OS::get_singleton()->delay_usec(20000);
	}
	return true;
}

String _log_tail(const String &p_path, int p_lines) {
	if (!FileAccess::exists(p_path)) {
		return String();
	}
	Vector<String> lines = FileAccess::get_file_as_string(p_path).split("\n");
	if (!lines.is_empty() && lines[lines.size() - 1].is_empty()) {
		lines.resize(lines.size() - 1);
	}
	Vector<String> last;
	for (int i = MAX(0, lines.size() - p_lines); i < lines.size(); i++) {
		last.push_back(lines[i]);
	}
	return String("\n").join(last);
}

// Attaches the bridge singleton to the game in p_state as its controller.
bool _connect(const GameState &p_state, double p_timeout, IronCLI::Result &r) {
#ifdef MODULE_MCP_ENABLED
	MCPBridge *bridge = MCPBridge::get_singleton();
	if (!bridge) {
		r.fail("unavailable", "The MCP bridge is not available in this engine");
		return false;
	}
	Error err = bridge->connect_as_controller(p_state.port, p_state.token, p_timeout);
	if (err == OK) {
		return true;
	}
	if (!_pid_alive(p_state.pid)) {
		_remove_state();
		r.fail("not_found", vformat("The game (pid %d) has exited; see `iron game log`", (int)p_state.pid));
		return false;
	}
	switch (err) {
		case ERR_TIMEOUT:
			r.fail("timeout", vformat("The game (pid %d) did not answer on 127.0.0.1:%d within %s s", (int)p_state.pid, p_state.port, String::num(p_timeout, 1)));
			break;
		case ERR_UNAUTHORIZED:
			r.fail("unavailable", vformat("The game on port %d refused the token in game.json (is that another program's port?)", p_state.port));
			break;
		default:
			r.fail("unavailable", vformat("Cannot connect to the game on 127.0.0.1:%d (error %d)", p_state.port, (int)err));
			break;
	}
	return false;
#else
	r.fail("unavailable", "The game commands need the MCP module (the game bridge), which is not compiled in");
	return false;
#endif
}

void _disconnect() {
#ifdef MODULE_MCP_ENABLED
	if (MCPBridge::get_singleton()) {
		MCPBridge::get_singleton()->disconnect_peer();
	}
#endif
}

bool _require_state(GameState &r_state, IronCLI::Result &r) {
	if (!_load_state(r_state)) {
		r.fail("not_found", "No game is running for this project: start one with `iron game start`");
		return false;
	}
	if (!_game_alive(r_state.pid)) {
		_remove_state();
		r.fail("not_found", vformat("The game (pid %d) has exited; see `iron game log`", (int)r_state.pid));
		return false;
	}
	return true;
}

String _resolve_output_path(const String &p_path) {
	if (p_path.begins_with("res://") || p_path.begins_with("user://")) {
		return ProjectSettings::get_singleton()->globalize_path(p_path);
	}
	if (p_path.is_relative_path()) {
		return OS::get_singleton()->get_cwd().path_join(p_path);
	}
	return p_path;
}

// Sends one command to the running game of the loaded project over the game bridge (see `iron game start`): connects to
// the listener recorded in <project>/.iron/game.json, authenticates with its token, sends p_action and waits for the
// reply (r_response, the bridge's JSON object). Returns false and fills r when the command could not be delivered.
// r_state is the game that answered.
bool _send(const String &p_action, const Dictionary &p_args, double p_timeout, Dictionary &r_response, IronCLI::Result &r) {
#ifdef MODULE_MCP_ENABLED
	GameState state;
	if (!_require_state(state, r)) {
		return false;
	}
	if (!_connect(state, MIN(p_timeout, 10.0), r)) {
		return false;
	}
	r_response = MCPBridge::get_singleton()->send_command(p_action, p_args, true, p_timeout);
	_disconnect();
	if (r_response.has("error")) {
		const String message = r_response["error"];
		String code = r_response.get("code", "");
		if (code.is_empty()) {
			code = message.begins_with("Bridge timeout") ? "timeout" : (message == "unknown_action" ? "usage" : "failed");
		}
		r.fail(code == "unknown_action" ? String("usage") : code, message);
		return false;
	}
	return true;
#else
	r.fail("unavailable", "The game commands need the MCP module (the game bridge), which is not compiled in");
	return false;
#endif
}

// ---------------------------------------------------------------------------- start

void cmd_game_start(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
#ifdef MODULE_MCP_ENABLED
	GameState existing;
	if (_load_state(existing)) {
		if (_game_alive(existing.pid)) {
			r.fail("already_exists", vformat("A game is already running for this project (pid %d, port %d): `iron game stop` it first", (int)existing.pid, existing.port));
			return;
		}
		_remove_state();
	}
	String render = str(p_inv, "render", "auto");
	if (render == "auto") {
		render = IronCLIUtil::display_available() ? "background" : "headless";
	}
	String scene = str(p_inv, "scene");
	if (!scene.is_empty()) {
		scene = IronCLI::to_res_path(scene);
		if (!ResourceLoader::exists(scene)) {
			r.fail("not_found", "Scene not found: " + scene);
			return;
		}
	}
	// Port 0 lets the game bind any free port itself and report it through a port file, so the token is only ever
	// sent to the port the game really holds (there is no probe-then-release gap another process could use).
	int port = (int)integer(p_inv, "port", 0);
	if (port < 0 || port > 65535) {
		r.fail("invalid_value", "--port must be between 0 and 65535");
		return;
	}
	uint8_t token_bytes[32];
	if (CryptoCore::generate_random(token_bytes, sizeof(token_bytes)) != OK) {
		r.fail("failed", "Could not generate the bridge token");
		return;
	}
	const String token = String::hex_encode_buffer(token_bytes, sizeof(token_bytes));
	const String log_path = _default_log_path();
	DirAccess::make_dir_recursive_absolute(log_path.get_base_dir());

	List<String> args;
	if (render == "headless") {
		args = IronCLI::silent_engine_args(false);
	} else if (render == "background") {
		args = IronCLI::silent_engine_args(true);
	}
	args.push_back("--path");
	args.push_back(IronCLI::get_project_dir());
	args.push_back("--log-file");
	args.push_back(log_path);
	args.push_back("--no-header");
	args.push_back("--mcp-bridge-listen");
	args.push_back(itos(port));
	if (!scene.is_empty()) {
		args.push_back("--scene");
		args.push_back(scene);
	}
	if (has(p_inv, "fixed-fps")) {
		args.push_back("--fixed-fps");
		args.push_back(itos(MAX(1, integer(p_inv, "fixed-fps"))));
	}
	if (has(p_inv, "quit-after")) {
		args.push_back("--quit-after");
		args.push_back(itos(MAX(1, integer(p_inv, "quit-after"))));
	}
	for (const String &a : IronCLIUtil::rendering_driver_args(str(p_inv, "rendering-driver"))) {
		args.push_back(a);
	}
	Array extra = p_inv.args.get("engine-arg", Array());
	for (int i = 0; i < extra.size(); i++) {
		args.push_back(extra[i]);
	}
	if (!p_inv.passthrough.is_empty()) {
		args.push_back("--");
		for (const String &a : p_inv.passthrough) {
			args.push_back(a);
		}
	}

	// A new run starts a new log.
	if (FileAccess::exists(log_path)) {
		DirAccess::remove_absolute(log_path);
	}
	const String port_file = _port_file_path();
	if (FileAccess::exists(port_file)) {
		DirAccess::remove_absolute(port_file);
	}
	ProcessID pid = 0;
	OS::get_singleton()->set_environment(TOKEN_ENV, token);
	OS::get_singleton()->set_environment(PORT_FILE_ENV, port_file);
	Error err = _spawn_detached(IronCLI::get_engine_path(), args, pid);
	OS::get_singleton()->unset_environment(TOKEN_ENV);
	OS::get_singleton()->unset_environment(PORT_FILE_ENV);
	if (err != OK) {
		r.fail("failed", vformat("Could not start the game (error %d)", (int)err));
		return;
	}
	const double timeout = number(p_inv, "timeout", 60);
	const uint64_t deadline = OS::get_singleton()->get_ticks_msec() + (uint64_t)(timeout * 1000.0);
	// Learn the port the game bound.
	while (port == 0) {
		if (FileAccess::exists(port_file)) {
			const String text = FileAccess::get_file_as_string(port_file).strip_edges();
			if (text.is_valid_int() && text.to_int() > 0 && text.to_int() <= 65535) {
				port = (int)text.to_int();
				break;
			}
		}
		if (!_pid_alive((int64_t)pid) || OS::get_singleton()->get_ticks_msec() >= deadline) {
			break;
		}
		OS::get_singleton()->delay_usec(50000);
	}
	if (port == 0) {
		const bool exited = !_pid_alive((int64_t)pid);
		if (!exited) {
			_kill_pid((int64_t)pid);
		}
		Dictionary out;
		out["log_tail"] = _log_tail(log_path, 30);
		r.result = out;
		r.fail(exited ? "process_failed" : "timeout", exited ? "The game exited before its bridge was listening (see log_tail)" : "The game did not report its bridge port in time");
		return;
	}
	GameState state;
	state.pid = (int64_t)pid;
	state.port = port;
	state.token = token;
	state.log = log_path;
	state.scene = scene;
	state.render = render;
	state.started = OS::get_singleton()->get_unix_time();
	state.command_line.push_back(IronCLI::get_engine_path());
	for (const String &a : args) {
		state.command_line.push_back(a);
	}
	if (_save_state(state) != OK) {
		_kill_pid(state.pid);
		r.fail("io_error", "Cannot write " + _state_path());
		return;
	}

	// Wait until the game answers on its bridge (project loaded, main loop running).
	bool ready = false;
	MCPBridge *bridge = MCPBridge::get_singleton();
	while (true) {
		if (!_pid_alive(state.pid)) {
			break;
		}
		if (bridge && bridge->connect_as_controller(port, token, 3.0) == OK) {
			bridge->disconnect_peer();
			ready = true;
			break;
		}
		if (OS::get_singleton()->get_ticks_msec() >= deadline) {
			break;
		}
		OS::get_singleton()->delay_usec(100000);
	}
	Dictionary out;
	out["pid"] = state.pid;
	out["port"] = port;
	out["log"] = log_path;
	out["render"] = render;
	out["scene"] = scene;
	out["state_file"] = _state_path();
	out["command_line"] = state.command_line;
	if (has(p_inv, "rendering-driver")) {
		out["requested_rendering_driver"] = str(p_inv, "rendering-driver");
	}
	// The engine logs a warning when the driver fell back (for example vulkan without Zink).
	out["warnings"] = IronCLIUtil::rendering_driver_warnings(FileAccess::exists(log_path) ? FileAccess::get_file_as_string(log_path) : String());
	if (!ready) {
		const bool exited = !_pid_alive(state.pid);
		if (!exited) {
			_kill_pid(state.pid);
		}
		_remove_state();
		out["log_tail"] = _log_tail(log_path, 30);
		r.result = out;
		r.fail(exited ? "process_failed" : "timeout", exited ? "The game exited before its bridge came up (see log_tail)" : vformat("The game's bridge did not come up within %s s", String::num(timeout, 0)));
		return;
	}
	r.result = out;
#else
	r.fail("unavailable", "The game commands need the MCP module (the game bridge), which is not compiled in");
#endif
}

// ---------------------------------------------------------------------------- status / stop / log

void cmd_game_status(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	Dictionary out;
	out["state_file"] = _state_path();
	GameState state;
	if (!_load_state(state)) {
		out["running"] = false;
		r.result = out;
		return;
	}
	out["pid"] = state.pid;
	out["port"] = state.port;
	out["log"] = state.log;
	out["render"] = state.render;
	out["scene"] = state.scene;
	if (!_game_alive(state.pid)) {
		_remove_state();
		out["running"] = false;
		out["stale"] = true;
		r.result = out;
		return;
	}
	out["running"] = true;
	out["uptime_ms"] = (int64_t)Math::round(MAX(0.0, OS::get_singleton()->get_unix_time() - state.started) * 1000.0);
	IronCLI::Result probe;
	out["connected"] = _connect(state, number(p_inv, "timeout", 3), probe);
	_disconnect();
	if (!probe.ok) {
		out["connect_error"] = probe.error_message;
	}
	r.result = out;
}

void cmd_game_stop(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	Dictionary out;
	GameState state;
	if (!_load_state(state)) {
		out["stopped"] = false;
		out["running"] = false;
		r.result = out;
		return;
	}
	out["pid"] = state.pid;
	bool forced = false;
	if (_pid_alive(state.pid)) {
		// Only a process that is proven to be the game is stopped: either it accepts the token from game.json, or (Linux)
		// its command line carries --mcp-bridge-listen. Otherwise game.json is stale and the pid may belong to another program.
		bool proven = false;
#ifdef MODULE_MCP_ENABLED
		IronCLI::Result ignored;
		if (_connect(state, 3.0, ignored)) {
			proven = true;
			MCPBridge::get_singleton()->send_command("quit", Dictionary(), false);
			OS::get_singleton()->delay_usec(50000); // Let the request leave before the socket closes.
			_disconnect();
		}
#endif
		const int identity = proven ? 1 : _is_game_process(state.pid);
		if (identity == 0) {
			// The pid now belongs to another program: forget the stale state and leave that program alone.
			_remove_state();
			out["stopped"] = false;
			out["running"] = false;
			out["stale"] = true;
			r.result = out;
			return;
		}
		if (identity < 0) {
			r.fail("unavailable", vformat("Pid %d is alive but did not answer on the bridge, and this platform cannot show that it is the game, so it was not killed. Stop it yourself if it is the game, then remove %s", (int)state.pid, _state_path()));
			return;
		}
		if (!_wait_for_exit(state.pid, number(p_inv, "timeout", 10))) {
			forced = true;
			_kill_pid(state.pid);
			if (!_wait_for_exit(state.pid, 5)) {
				r.fail("failed", vformat("The game (pid %d) did not exit", (int)state.pid));
				return;
			}
		}
	}
	_remove_state();
	out["stopped"] = true;
	out["forced"] = forced;
	r.result = out;
}

void cmd_game_log(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	GameState state;
	const bool have_state = _load_state(state);
	const String path = have_state ? state.log : _default_log_path();
	if (!FileAccess::exists(path)) {
		r.fail("not_found", "No game log yet: " + path);
		return;
	}
	Ref<FileAccess> f = FileAccess::open(path, FileAccess::READ);
	if (f.is_null()) {
		r.fail("io_error", "Cannot read " + path);
		return;
	}
	const uint64_t size = f->get_length();
	const uint64_t max_bytes = 1024 * 1024;
	const bool incremental = has(p_inv, "since");
	uint64_t start = 0;
	if (incremental) {
		const int64_t since = integer(p_inv, "since");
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
	if (has(p_inv, "tail") || !incremental) {
		const int tail = CLAMP((int)integer(p_inv, "tail", 200), 1, 100000);
		Vector<String> lines = text.split("\n");
		if (!lines.is_empty() && lines[lines.size() - 1].is_empty()) {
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
	out["running"] = have_state && _game_alive(state.pid);
	out["path"] = path;
	r.result = out;
}

// ---------------------------------------------------------------------------- capture / input / tree / wait

bool _wait_frames(int p_frames, bool p_physics, IronCLI::Result &r, Dictionary &r_response, double p_timeout = 0.0) {
	Dictionary args;
	args["frames"] = p_frames;
	args["physics"] = p_physics;
	return _send("wait_frames", args, p_timeout > 0.0 ? CLAMP(p_timeout, 1.0, 600.0) : CLAMP(5.0 + p_frames * 0.05, 5.0, 120.0), r_response, r);
}

void cmd_game_capture(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	const int frames = (int)integer(p_inv, "frames", 2);
	if (frames > 0) {
		Dictionary waited;
		if (!_wait_frames(frames, false, r, waited)) {
			return;
		}
	}
	Dictionary args;
	if (has(p_inv, "scale")) {
		args["scale"] = number(p_inv, "scale", 1.0);
	}
	if (has(p_inv, "viewport")) {
		args["viewport"] = str(p_inv, "viewport");
	}
	Dictionary response;
	if (!_send("capture", args, number(p_inv, "timeout", 20), response, r)) {
		return;
	}
	if (!response.has("image_base64")) {
		r.fail("failed", "The game returned no image");
		return;
	}
	const CharString encoded = String(response["image_base64"]).utf8();
	Vector<uint8_t> png;
	png.resize(encoded.length());
	size_t png_size = 0;
	if (CryptoCore::b64_decode(png.ptrw(), png.size(), &png_size, (const uint8_t *)encoded.get_data(), encoded.length()) != OK) {
		r.fail("failed", "Could not decode the captured image");
		return;
	}
	const String path = _resolve_output_path(str(p_inv, "output"));
	DirAccess::make_dir_recursive_absolute(path.get_base_dir());
	Ref<FileAccess> f = FileAccess::open(path, FileAccess::WRITE);
	if (f.is_null()) {
		r.fail("io_error", "Cannot write " + path);
		return;
	}
	f->store_buffer(png.ptr(), png_size);
	f.unref();
	Dictionary out;
	out["path"] = path;
	out["width"] = (int)response.get("width", 0);
	out["height"] = (int)response.get("height", 0);
	out["bytes"] = (int64_t)png_size;
	r.result = out;
}

bool _parse_point(const String &p_text, Vector2 &r_point) {
	Vector<String> parts = p_text.split(",");
	if (parts.size() != 2 || !parts[0].strip_edges().is_valid_float() || !parts[1].strip_edges().is_valid_float()) {
		return false;
	}
	r_point = Vector2(parts[0].strip_edges().to_float(), parts[1].strip_edges().to_float());
	return true;
}

void cmd_game_input(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	Array events;
	Variant given = p_inv.args.get("events", Variant());
	if (given.get_type() == Variant::ARRAY) {
		events = given;
	} else if (given.get_type() == Variant::DICTIONARY) {
		events.push_back(given);
	} else if (given.get_type() != Variant::NIL) {
		r.fail("usage", "events must be a JSON array of event objects (or one object)");
		return;
	}
	const bool press = boolean(p_inv, "press");
	const bool release = boolean(p_inv, "release");
	if (press && release) {
		r.fail("usage", "--press and --release cannot be combined");
		return;
	}
	// Without --press/--release, keys, actions and clicks are taps (press and release).
	auto edge = [&](Dictionary &p_event) {
		if (press || release) {
			p_event["pressed"] = press;
		} else {
			p_event["tap"] = true;
		}
	};
	if (has(p_inv, "key")) {
		Dictionary e;
		e["type"] = "key";
		e["key"] = str(p_inv, "key");
		edge(e);
		events.push_back(e);
	}
	if (has(p_inv, "action")) {
		Dictionary e;
		e["type"] = "action";
		e["action"] = str(p_inv, "action");
		edge(e);
		events.push_back(e);
	}
	Vector2 point;
	if (has(p_inv, "move")) {
		if (!_parse_point(str(p_inv, "move"), point)) {
			r.fail("usage", "--move must look like X,Y");
			return;
		}
		Dictionary e;
		e["type"] = "mouse_motion";
		e["x"] = point.x;
		e["y"] = point.y;
		events.push_back(e);
	}
	if (has(p_inv, "click")) {
		if (!_parse_point(str(p_inv, "click"), point)) {
			r.fail("usage", "--click must look like X,Y");
			return;
		}
		Dictionary e;
		e["type"] = "mouse_button";
		e["button"] = str(p_inv, "button", "left");
		e["x"] = point.x;
		e["y"] = point.y;
		if (press || release) {
			e["pressed"] = press;
		}
		events.push_back(e);
	}
	if (has(p_inv, "scroll")) {
		Vector2 at;
		if (has(p_inv, "move") || has(p_inv, "click")) {
			at = point;
		}
		Dictionary e;
		e["type"] = "scroll";
		e["x"] = at.x;
		e["y"] = at.y;
		e["dy"] = number(p_inv, "scroll");
		events.push_back(e);
	}
	if (events.is_empty()) {
		r.fail("usage", "Nothing to send: pass events (JSON) or --key, --action, --click, --move or --scroll");
		return;
	}
	Dictionary args;
	args["events"] = events;
	Dictionary response;
	if (!_send("input", args, number(p_inv, "timeout", 10), response, r)) {
		return;
	}
	const int wait = (int)integer(p_inv, "wait-frames", 0);
	if (wait > 0) {
		Dictionary waited;
		if (!_wait_frames(wait, false, r, waited)) {
			return;
		}
	}
	Dictionary out;
	out["sent"] = (int)response.get("sent", events.size());
	out["events"] = events;
	r.result = out;
}

void cmd_game_tree(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	Dictionary args;
	args["node_path"] = str(p_inv, "node", ".");
	args["recursive"] = true;
	args["depth"] = (int)integer(p_inv, "depth", 3);
	Dictionary response;
	if (!_send("inspect_live", args, number(p_inv, "timeout", 10), response, r)) {
		return;
	}
	Dictionary out;
	out["tree"] = response.get("tree", Variant());
	r.result = out;
}

void cmd_game_wait(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	Dictionary out;
	if (has(p_inv, "seconds")) {
		const double seconds = CLAMP(number(p_inv, "seconds"), 0.0, 600.0);
		GameState state;
		if (!_require_state(state, r)) {
			return;
		}
		OS::get_singleton()->delay_usec((int64_t)(seconds * 1000000.0));
		out["waited_seconds"] = seconds;
		out["running"] = _pid_alive(state.pid);
		r.result = out;
		return;
	}
	const int frames = CLAMP((int)integer(p_inv, "frames", 1), 1, 100000);
	Dictionary response;
	if (!_wait_frames(frames, boolean(p_inv, "physics"), r, response, number(p_inv, "timeout", 0))) {
		return;
	}
	out["frames"] = frames;
	out["process_frames"] = (int64_t)response.get("process_frames", 0);
	out["physics_frames"] = (int64_t)response.get("physics_frames", 0);
	r.result = out;
}

} // namespace

bool IronCLIGame::connect(IronCLI::Result &r) {
	GameState state;
	if (!_require_state(state, r)) {
		return false;
	}
	return _connect(state, 5.0, r);
}

void IronCLIGame::disconnect() {
	_disconnect();
}

void iron_cli_register_game_commands() {
	const String doc = "Drives a running game of the loaded project. `game start` launches the game detached with its bridge listening on 127.0.0.1 and records pid, port and token in <project>/.iron/game.json; every other `game` command is a short-lived process that attaches to it, sends one command and exits, so a CLI-only agent can start, look at, poke and stop a game across separate invocations. Security: the bridge listener is opt-in (--mcp-bridge-listen), loopback only, and requires the random token from game.json (mode 0600) or the IRON_ENGINE_MCP_BRIDGE_TOKEN environment variable; anyone who can read that token can control the game, so keep .iron/ out of version control. `api call|get|set|describe|tree|find|step --context game` reaches the same game's engine API.";
	auto timeout_flag = [](double p_default, const char *p_what) {
		return flag("timeout", IronCLI::ARG_FLOAT, String("Give up after this many seconds ") + p_what + ".", p_default);
	};
	{
		IronCLI::CommandSpec c;
		c.name = "game start";
		c.group = "game";
		c.mcp_other_project_only = true;
		c.summary = "Start the project's game detached with a controllable bridge and wait until it answers.";
		c.description = doc;
		c.needs_project = true;
		c.passthrough = true;
		c.flags.push_back(flag("scene", IronCLI::ARG_PATH, "Scene to run instead of the main scene."));
		c.flags.push_back(choice("render", { "auto", "headless", "background", "window" }, "auto (default): background when a display is available, else headless. background renders in a hidden window with dummy audio (needed for `game capture`); window is a normal window; headless draws nothing.", "auto"));
		c.flags.push_back(flag("fixed-fps", IronCLI::ARG_INT, "Simulate a fixed frame rate (deterministic timing)."));
		c.flags.push_back(flag("quit-after", IronCLI::ARG_INT, "Quit after this many main-loop iterations."));
		c.flags.push_back(flag("port", IronCLI::ARG_INT, "Bridge port on 127.0.0.1 (default 0: the game binds any free port and reports it back).", 0));
		c.flags.push_back(flag("rendering-driver", IronCLI::ARG_STRING, "Rendering driver of the game (opengl3, opengl3_es, opengl3_angle, vulkan, metal), instead of the project's. No effect with --render headless. A fallback is reported in result.warnings."));
		c.flags.push_back(flag("engine-arg", IronCLI::ARG_LIST, "Extra engine command-line argument for the game (repeatable)."));
		c.flags.push_back(timeout_flag(60, "for the game's bridge to come up"));
		c.examples.push_back("iron game start --render background");
		c.examples.push_back("iron game start --scene res://levels/test.tscn --fixed-fps 60 -- --seed=4");
		c.output = "{pid, port, log, render, scene, state_file, command_line, requested_rendering_driver?, warnings}";
		c.handler = cmd_game_start;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "game status";
		c.group = "game";
		c.mcp_other_project_only = true;
		c.summary = "Whether the project's game is running and its bridge answers.";
		c.description = doc;
		c.needs_project = true;
		c.flags.push_back(timeout_flag(3, "for the bridge to answer"));
		c.examples.push_back("iron game status");
		c.output = "{running, pid?, port?, connected?, uptime_ms?, log?, render?, scene?, stale?, state_file}";
		c.handler = cmd_game_status;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "game stop";
		c.group = "game";
		c.mcp_other_project_only = true;
		c.summary = "Ask the game to quit, kill it if it does not, and remove game.json.";
		c.description = doc;
		c.needs_project = true;
		c.flags.push_back(timeout_flag(10, "for a clean exit before killing the game"));
		c.examples.push_back("iron game stop");
		c.output = "{stopped, forced?, pid?, running?}";
		c.handler = cmd_game_stop;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "game log";
		c.group = "game";
		c.mcp_other_project_only = true;
		c.summary = "Read the game's log (the last lines, or everything since a byte offset).";
		c.description = doc;
		c.needs_project = true;
		c.flags.push_back(flag("tail", IronCLI::ARG_INT, "Return the last N lines (default 200 unless --since is given)."));
		c.flags.push_back(flag("since", IronCLI::ARG_INT, "Byte offset from a previous result's next_offset: return only what was added since."));
		c.examples.push_back("iron game log --tail 20");
		c.examples.push_back("iron game log --since 4096");
		c.output = "{text, next_offset, size, truncated, running, path}";
		c.handler = cmd_game_log;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "game capture";
		c.group = "game";
		c.mcp_other_project_only = true;
		c.summary = "Save a PNG of the running game's window (needs --render background or window).";
		c.description = doc;
		c.needs_project = true;
		c.positionals.push_back(pos("output", IronCLI::ARG_PATH, "PNG file to write."));
		c.flags.push_back(flag("frames", IronCLI::ARG_INT, "Let the game render this many frames first.", 2));
		c.flags.push_back(flag("scale", IronCLI::ARG_FLOAT, "Resize the image by this factor."));
		c.flags.push_back(flag("viewport", IronCLI::ARG_STRING, "Capture this Viewport/SubViewport node (path from the root) instead of the window."));
		c.flags.push_back(timeout_flag(20, "for the capture"));
		c.examples.push_back("iron game capture shot.png");
		c.output = "{path, width, height, bytes}";
		c.handler = cmd_game_capture;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "game input";
		c.group = "game";
		c.mcp_other_project_only = true;
		c.summary = "Send input events to the running game (keys, actions, mouse, scroll, joypad).";
		c.description = doc + " Event objects: {type: key|action|mouse_button|mouse_motion|scroll|joy_button|joy_motion, ...} as in the MCP game_control input action. The shortcut flags build events; keys, actions and clicks are taps unless --press or --release is given.";
		c.needs_project = true;
		c.positionals.push_back(pos("events", IronCLI::ARG_JSON, "JSON array of event objects (or one object).", false));
		c.flags.push_back(flag("key", IronCLI::ARG_STRING, "Key name, e.g. W, Space, Escape."));
		c.flags.push_back(flag("action", IronCLI::ARG_STRING, "Input action name, e.g. ui_accept."));
		c.flags.push_back(flag("click", IronCLI::ARG_STRING, "Mouse click at X,Y (viewport pixels)."));
		c.flags.push_back(flag("button", IronCLI::ARG_STRING, "Mouse button for --click: left, right, middle.", "left"));
		c.flags.push_back(flag("move", IronCLI::ARG_STRING, "Move the mouse to X,Y."));
		c.flags.push_back(flag("scroll", IronCLI::ARG_FLOAT, "Scroll vertically by this amount (positive scrolls up)."));
		c.flags.push_back(flag("press", IronCLI::ARG_BOOL, "Only press (do not release) the key, action or button."));
		c.flags.push_back(flag("release", IronCLI::ARG_BOOL, "Only release the key, action or button."));
		c.flags.push_back(flag("wait-frames", IronCLI::ARG_INT, "Wait this many frames after sending so the game has handled the input."));
		c.flags.push_back(timeout_flag(10, "for the game to accept the input"));
		c.examples.push_back("iron game input --key Space");
		c.examples.push_back("iron game input --click 640,360 --wait-frames 2");
		c.examples.push_back("iron game input '[{\"type\":\"key\",\"key\":\"W\",\"pressed\":true}]'");
		c.output = "{sent, events}";
		c.handler = cmd_game_input;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "game tree";
		c.group = "game";
		c.mcp_other_project_only = true;
		c.summary = "The running game's live node tree (name, type, visibility, position).";
		c.description = doc;
		c.needs_project = true;
		c.flags.push_back(flag("node", IronCLI::ARG_STRING, "Start at this node (path from the root).", "."));
		c.flags.push_back(flag("depth", IronCLI::ARG_INT, "Maximum depth.", 3));
		c.flags.push_back(timeout_flag(10, "for the game to answer"));
		c.examples.push_back("iron game tree --depth 2");
		c.output = "{tree: {name, type, visible, children?}}";
		c.handler = cmd_game_tree;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "game wait";
		c.group = "game";
		c.mcp_other_project_only = true;
		c.summary = "Wait for N frames (or physics ticks, or seconds) of the running game.";
		c.description = doc;
		c.needs_project = true;
		c.flags.push_back(flag("frames", IronCLI::ARG_INT, "Wait for this many rendered frames.", 1));
		c.flags.push_back(flag("physics", IronCLI::ARG_BOOL, "Count physics ticks instead of rendered frames."));
		c.flags.push_back(flag("seconds", IronCLI::ARG_FLOAT, "Wait this many seconds instead of frames."));
		c.flags.push_back(flag("timeout", IronCLI::ARG_FLOAT, "Seconds to wait for the game's reply (default: 5 plus 0.05 per frame, at most 120)."));
		c.examples.push_back("iron game wait --frames 30");
		c.output = "{frames, process_frames, physics_frames} or {waited_seconds, running}";
		c.handler = cmd_game_wait;
		IronCLI::add_command(c);
	}
}
