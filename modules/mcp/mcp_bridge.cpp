/**************************************************************************/
/*  mcp_bridge.cpp                                                        */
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
 * @file mcp_bridge.cpp
 *
 * [Add any documentation that applies to the entire file here!]
 */

#include "mcp_bridge.h"

#include "mcp_tools.h"

#include "core/config/engine.h"
#include "core/crypto/crypto_core.h"
#include "core/input/input.h"
#include "core/input/input_enums.h"
#include "core/input/input_event.h"
#include "core/input/input_map.h"
#include "core/io/file_access.h"
#include "core/io/json.h"
#include "core/object/callable_mp.h"
#include "core/object/class_db.h"
#include "core/os/keyboard.h"
#include "core/os/os.h"
#include "scene/2d/node_2d.h"
#include "scene/gui/control.h"
#include "scene/main/canvas_item.h"
#include "scene/main/node.h"
#include "scene/main/scene_tree.h"
#include "scene/main/viewport.h"
#include "scene/main/window.h"
#include "servers/display/display_server.h"
#include "servers/rendering/rendering_server.h"

#include "modules/modules_enabled.gen.h"

#include <functional>

#ifdef UNIX_ENABLED
#include <unistd.h>
#endif
#ifdef __linux__
#include <signal.h>
#include <sys/prctl.h>
#endif

// Parses one bridge line. Integers stay integers across the bridge, so a frame count that went in as 3 does not come
// back as 3.0.
static Variant _parse_message(const String &p_line) {
	JSON json;
	if (json.parse_keeping_integers(p_line) != OK) {
		return Variant();
	}
	return json.get_data();
}

MCPBridge *MCPBridge::singleton = nullptr;

MCPBridge::MCPBridge() {
	singleton = this;
	server.instantiate();
}

MCPBridge::~MCPBridge() {
	if (runtime_tools) {
		memdelete(runtime_tools);
	}
	singleton = nullptr;
}

void MCPBridge::_bind_methods() {
	ClassDB::bind_method(D_METHOD("start_server", "port"), &MCPBridge::start_server, DEFVAL(0));
	ClassDB::bind_method(D_METHOD("get_port"), &MCPBridge::get_port);
	ClassDB::bind_method(D_METHOD("is_client_connected"), &MCPBridge::is_client_connected);
	ClassDB::bind_method(D_METHOD("update"), &MCPBridge::update);
}

Error MCPBridge::start_server(int p_port) {
	MutexLock lock(mutex);
	uint8_t token_bytes[32];
	Error random_error = CryptoCore::generate_random(token_bytes, sizeof(token_bytes));
	if (random_error != OK) {
		return random_error;
	}
	session_token = String::hex_encode_buffer(token_bytes, sizeof(token_bytes));
	OS::get_singleton()->set_environment("IRON_ENGINE_MCP_BRIDGE_TOKEN", session_token);
	is_host = true;
	if (p_port == 0) {
		for (int i = 10000; i < 11000; i++) {
			if (server->listen(i, IPAddress("127.0.0.1")) == OK) {
				port = i;
				fprintf(stderr, "[MCP] Bridge server listening on port %d\n", port);
				return OK;
			}
		}
		return ERR_ALREADY_IN_USE;
	} else {
		Error err = server->listen(p_port, IPAddress("127.0.0.1"));
		if (err == OK) {
			port = p_port;
			fprintf(stderr, "[MCP] Bridge server listening on port %d\n", port);
		}
		return err;
	}
}

bool MCPBridge::is_client_connected() const {
	MutexLock lock(mutex);
	if (connection.is_valid()) {
		connection->poll();
		return authenticated && connection->get_status() == StreamPeerTCP::STATUS_CONNECTED;
	}
	return false;
}

Error MCPBridge::connect_to_server(const String &p_host, int p_port) {
	MutexLock lock(mutex);
	is_host = false;
	session_token = OS::get_singleton()->get_environment("IRON_ENGINE_MCP_BRIDGE_TOKEN");
	if (session_token.is_empty()) {
		return ERR_UNAUTHORIZED;
	}
	authenticated = false;
	authentication_sent = false;
	client_was_connected = false;
	client_quit_requested = false;
	client_parent_pid = 0;
#ifdef UNIX_ENABLED
	// A game started with --mcp-bridge-port belongs to the MCP server that launched it and must not outlive it. The
	// bridge socket closing is the main signal; this covers a server that dies without the socket being noticed (and a
	// game whose main loop is stuck) by watching the launching process.
	client_parent_pid = getppid();
	if (client_parent_pid <= 1) {
		client_parent_pid = 0; // Already orphaned (or launched by init): nothing to watch.
	}
#ifdef __linux__
	if (client_parent_pid != 0) {
		prctl(PR_SET_PDEATHSIG, SIGKILL);
		if (getppid() != client_parent_pid) { // The parent died between getppid() and prctl().
			raise(SIGKILL);
		}
	}
#endif
	// macOS has no PR_SET_PDEATHSIG: the parent-pid poll in update() applies there. On Windows only the bridge socket
	// is watched (a parent watch would need OpenProcess + WaitForSingleObject on the launching process).
#endif
	connection.instantiate();
	port = p_port;
	fprintf(stderr, "[MCP] Game process connecting to bridge at %s:%d\n", p_host.utf8().get_data(), port);
	return connection->connect_to_host(p_host, p_port);
}

Error MCPBridge::start_listening(int p_port) {
	MutexLock lock(mutex);
	ERR_FAIL_COND_V_MSG(p_port < 0 || p_port > 65535, ERR_INVALID_PARAMETER, "Invalid MCP bridge listen port.");
	session_token = OS::get_singleton()->get_environment("IRON_ENGINE_MCP_BRIDGE_TOKEN");
	if (session_token.length() < 16) {
		// The listener is reachable by every local process: it never runs without a secret.
		session_token = String();
		return ERR_UNAUTHORIZED;
	}
	// Do not hand the secret on to child processes of the game.
	OS::get_singleton()->unset_environment("IRON_ENGINE_MCP_BRIDGE_TOKEN");
	is_host = false;
	is_listener = true;
	authenticated = false;
	// Loopback only, never a public interface.
	Error err = server->listen(p_port, IPAddress("127.0.0.1"));
	if (err != OK) {
		is_listener = false;
		return err;
	}
	port = server->get_local_port();
	fprintf(stderr, "[MCP] Game bridge listening on 127.0.0.1:%d\n", port);
	// With port 0 the controller cannot know the port in advance: it reads the one we bound from this file, so the
	// token is never sent to a port that was merely free a moment ago.
	const String port_file = OS::get_singleton()->get_environment("IRON_ENGINE_MCP_BRIDGE_PORT_FILE");
	if (!port_file.is_empty()) {
		OS::get_singleton()->unset_environment("IRON_ENGINE_MCP_BRIDGE_PORT_FILE");
		Ref<FileAccess> f = FileAccess::open(port_file, FileAccess::WRITE);
		if (f.is_valid()) {
			f->store_string(itos(port));
		}
	}
	return OK;
}

Error MCPBridge::connect_as_controller(int p_port, const String &p_token, double p_timeout_sec) {
	MutexLock lock(mutex);
	ERR_FAIL_COND_V(p_token.is_empty(), ERR_UNAUTHORIZED);
	is_host = false;
	is_listener = false;
	is_controller = false;
	authenticated = false;
	if (connection.is_valid()) {
		connection->disconnect_from_host();
	}
	connection.instantiate();
	session_token = p_token;
	port = p_port;
	const uint64_t timeout_msec = (uint64_t)(CLAMP(p_timeout_sec, 0.1, 120.0) * 1000.0);
	const uint64_t start = OS::get_singleton()->get_ticks_msec();
	if (connection->connect_to_host(IPAddress("127.0.0.1"), p_port) != OK) {
		connection.unref();
		return ERR_CANT_CONNECT;
	}
	while (true) {
		connection->poll();
		StreamPeerTCP::Status status = connection->get_status();
		if (status == StreamPeerTCP::STATUS_CONNECTED) {
			break;
		}
		if (status == StreamPeerTCP::STATUS_ERROR || status == StreamPeerTCP::STATUS_NONE) {
			connection.unref();
			return ERR_CANT_CONNECT;
		}
		if (OS::get_singleton()->get_ticks_msec() - start > timeout_msec) {
			connection->disconnect_from_host();
			connection.unref();
			return ERR_TIMEOUT;
		}
		OS::get_singleton()->delay_usec(2000);
	}
	Dictionary hello;
	hello["token"] = p_token;
	CharString hello_bytes = (JSON::stringify(hello) + "\n").utf8();
	connection->put_data((const uint8_t *)hello_bytes.get_data(), hello_bytes.length());
	// The game answers {"authenticated": token} (and closes the connection when the token is wrong).
	Vector<uint8_t> line;
	while (OS::get_singleton()->get_ticks_msec() - start <= timeout_msec) {
		connection->poll();
		if (connection->get_status() != StreamPeerTCP::STATUS_CONNECTED) {
			connection.unref();
			return ERR_UNAUTHORIZED;
		}
		while (connection->get_available_bytes() > 0 && line.size() < 4096) {
			uint8_t c = connection->get_u8();
			if (c == '\n') {
				Variant ack = JSON::parse_string(String::utf8((const char *)line.ptr(), line.size()));
				if (ack.get_type() == Variant::DICTIONARY && Dictionary(ack).get("authenticated", "") == p_token) {
					authenticated = true;
					is_controller = true;
					return OK;
				}
				connection->disconnect_from_host();
				connection.unref();
				return ERR_UNAUTHORIZED;
			}
			line.push_back(c);
		}
		OS::get_singleton()->delay_usec(2000);
	}
	connection->disconnect_from_host();
	connection.unref();
	return ERR_TIMEOUT;
}

Dictionary MCPBridge::send_command(const String &p_action, const Dictionary &p_args, bool p_wait_for_response, double p_timeout_sec) {
	Ref<StreamPeerTCP> conn;
	{
		MutexLock lock(mutex);
		if (!authenticated || !connection.is_valid() || connection->get_status() != StreamPeerTCP::STATUS_CONNECTED) {
			Dictionary err;
			err["error"] = "Bridge not connected";
			return err;
		}
		conn = connection;
	}

	if (p_wait_for_response) {
		// A reply to an earlier command that timed out must not be mistaken for this command's reply.
		conn->poll();
		while (conn->get_available_bytes() > 0) {
			uint8_t discard[4096];
			int discarded = 0;
			int available = conn->get_available_bytes();
			conn->get_partial_data(discard, MIN(available, (int)sizeof(discard)), discarded);
			if (discarded <= 0) {
				break;
			}
		}
	}

	const int64_t seq = ++command_seq;
	Dictionary cmd;
	cmd["action"] = p_action;
	cmd["args"] = p_args;
	cmd["seq"] = seq;

	String json = JSON::stringify(cmd);
	CharString utf8 = json.utf8();
	conn->put_data((const uint8_t *)utf8.get_data(), utf8.length());
	conn->put_u8('\n');
	if (!p_wait_for_response) {
		return Dictionary();
	}

	// Wait for the reply with this command's sequence number (blocking with timeout). Replies to earlier commands
	// that timed out are skipped.
	const uint64_t timeout_msec = (uint64_t)(CLAMP(p_timeout_sec, 0.05, 600.0) * 1000.0);
	uint64_t start_time = OS::get_singleton()->get_ticks_msec();
	Vector<uint8_t> raw_buffer;
	while (OS::get_singleton()->get_ticks_msec() - start_time < timeout_msec) {
		conn->poll();
		if (conn->get_status() != StreamPeerTCP::STATUS_CONNECTED) {
			// The peer closed the socket (poll() noticed): the game exited or dropped the bridge. Waiting on the dead
			// socket until the timeout hides that, and each get_available_bytes() on it prints an error.
			MutexLock lock(mutex);
			if (connection == conn) {
				connection.unref();
				authenticated = false;
			}
			Dictionary err;
			err["error"] = "Game disconnected before it replied (the game process exited or closed the bridge)";
			err["code"] = "unavailable";
			return err;
		}
		int avail = conn->get_available_bytes();
		if (avail > 0) {
			uint8_t buf[4096];
			int to_read = avail < (int)sizeof(buf) ? avail : (int)sizeof(buf);
			int read_bytes = 0;
			conn->get_partial_data(buf, to_read, read_bytes);
			for (int i = 0; i < read_bytes; i++) {
				if (buf[i] != '\n') {
					raw_buffer.push_back(buf[i]);
					continue;
				}
				// Decode the whole line at once so multi-byte UTF-8 sequences spanning TCP chunks are handled correctly.
				String response_str = String::utf8((const char *)raw_buffer.ptr(), raw_buffer.size());
				raw_buffer.clear();
				if (response_str.is_empty()) {
					continue;
				}
				Variant res_var = _parse_message(response_str);
				if (res_var.get_type() != Variant::DICTIONARY) {
					Dictionary err;
					err["error"] = "Bridge invalid response: " + response_str;
					return err;
				}
				Dictionary response = res_var;
				if (response.has("seq") && (int64_t)response["seq"] != seq) {
					continue; // A late reply to an earlier command.
				}
				response.erase("seq");
				return response;
			}
		} else {
			OS::get_singleton()->delay_usec(1000);
		}
	}

	Dictionary err;
	err["error"] = vformat("Bridge timeout after %s s (raise the timeout argument, at most 120)", String::num(p_timeout_sec, 1));
	return err;
}

void MCPBridge::disconnect_peer() {
	MutexLock lock(mutex);
	if (connection.is_valid()) {
		connection->disconnect_from_host();
		connection.unref();
	}
	partial_data = "";
	command_bytes.clear();
	authenticated = false;
	is_controller = false;
	wait_active = false;
}

void MCPBridge::_send_response(const Dictionary &p_response) {
	// Called with the mutex held.
	if (connection.is_valid() && connection->get_status() == StreamPeerTCP::STATUS_CONNECTED) {
		CharString utf8 = JSON::stringify(p_response).utf8();
		connection->put_data((const uint8_t *)utf8.get_data(), utf8.length());
		connection->put_u8('\n');
	}
}

void MCPBridge::_finish_wait_if_due() {
	// Called with the mutex held, once per update() (that is, once per frame on the game side).
	if (!wait_active) {
		return;
	}
	bool due = false;
	if (wait_physics) {
		due = Engine::get_singleton()->get_physics_frames() >= wait_physics_target;
	} else {
		due = --wait_frames_left <= 0;
	}
	if (!due) {
		return;
	}
	wait_active = false;
	Dictionary resp;
	if (wait_seq >= 0) {
		resp["seq"] = wait_seq;
	}
	resp["status"] = "waited";
	resp["process_frames"] = Engine::get_singleton()->get_process_frames();
	resp["physics_frames"] = Engine::get_singleton()->get_physics_frames();
	_send_response(resp);
}

void MCPBridge::update() {
	MutexLock lock(mutex);
	if (is_controller) {
		return; // The controller talks synchronously through send_command().
	}
	if (is_host) {
		if (connection.is_valid() && !authenticated) {
			connection->poll();
			while (connection->get_available_bytes() > 0 && partial_data.length() < 4096) {
				uint8_t byte = connection->get_u8();
				if (byte == '\n') {
					Variant message = JSON::parse_string(partial_data);
					partial_data = "";
					if (message.get_type() == Variant::DICTIONARY && Dictionary(message).get("token", "") == session_token) {
						authenticated = true;
						Dictionary acknowledgment;
						acknowledgment["authenticated"] = session_token;
						CharString bytes = (JSON::stringify(acknowledgment) + "\n").utf8();
						connection->put_data((const uint8_t *)bytes.get_data(), bytes.length());
					} else {
						connection->disconnect_from_host();
					}
					break;
				}
				partial_data += char(byte);
			}
			if (!authenticated && (partial_data.length() >= 4096 || OS::get_singleton()->get_ticks_msec() - connection_started > 2000)) {
				connection->disconnect_from_host();
			}
		}
		if (server->is_connection_available()) {
			// Only replace the connection if the current one is stale/disconnected,
			// so we never drop a peer mid-command from the bridge thread.
			bool current_ok = false;
			if (connection.is_valid()) {
				connection->poll();
				current_ok = (connection->get_status() == StreamPeerTCP::STATUS_CONNECTED);
			}
			if (!current_ok) {
				connection = server->take_connection();
				authenticated = false;
				partial_data = "";
				connection_started = OS::get_singleton()->get_ticks_msec();
				fprintf(stderr, "[MCP] Game process connected to bridge on host side\n");
			} else if (authenticated) {
				// Drain and discard the extra pending connection.
				Ref<StreamPeerTCP> extra = server->take_connection();
				extra->disconnect_from_host();
				fprintf(stderr, "[MCP] Bridge: extra pending connection discarded (active connection in use)\n");
			}
		}
	} else if (is_listener) {
		_update_listener();
		if (connection.is_valid()) {
			connection->poll();
			if (connection->get_status() == StreamPeerTCP::STATUS_CONNECTED) {
				_process_game_connection(connection);
			}
		}
	} else {
		// Client (Game) side
		_client_check_parent();
		if (connection.is_valid()) {
			connection->poll();
			const StreamPeerTCP::Status client_status = connection->get_status();
			if (client_status == StreamPeerTCP::STATUS_CONNECTED) {
				client_was_connected = true;
			} else if (client_status == StreamPeerTCP::STATUS_ERROR || client_status == StreamPeerTCP::STATUS_NONE) {
				// The MCP server closed the socket (or never accepted it): nobody controls this game any more.
				_client_request_quit(client_was_connected ? "bridge disconnected" : "bridge connection failed");
			}
			if (connection->get_status() == StreamPeerTCP::STATUS_CONNECTED) {
				Ref<StreamPeerTCP> conn = connection;
				if (!authentication_sent) {
					Dictionary hello;
					hello["token"] = session_token;
					CharString bytes = (JSON::stringify(hello) + "\n").utf8();
					conn->put_data((const uint8_t *)bytes.get_data(), bytes.length());
					authentication_sent = true;
				}
				_process_game_connection(conn);
			}
		}
	}
}

void MCPBridge::_client_request_quit(const char *p_reason) {
	if (client_quit_requested) {
		return;
	}
	client_quit_requested = true;
	fprintf(stderr, "[MCP] Game quitting: %s.\n", p_reason);
	SceneTree *st = Object::cast_to<SceneTree>(OS::get_singleton()->get_main_loop());
	if (st) {
		st->quit();
	}
}

void MCPBridge::_client_check_parent() {
#ifdef UNIX_ENABLED
	if (client_parent_pid != 0 && (int64_t)getppid() != client_parent_pid) {
		_client_request_quit("the MCP server that launched it exited");
	}
#endif
}

// Whether two secrets are equal, without stopping at the first difference.
static bool _tokens_equal(const String &p_a, const String &p_b) {
	if (p_a.length() != p_b.length()) {
		return false;
	}
	int diff = 0;
	for (int i = 0; i < p_a.length(); i++) {
		diff |= int(p_a[i]) ^ int(p_b[i]);
	}
	return diff == 0;
}

void MCPBridge::_update_listener() {
	// Called with the mutex held, once per frame. One controller at a time: a new one that proves it knows the token
	// replaces the old one (the CLI starts a new short-lived process per command).
	if (server->is_connection_available()) {
		Ref<StreamPeerTCP> incoming = server->take_connection();
		if (pending_connection.is_valid()) {
			pending_connection->disconnect_from_host();
		}
		pending_connection = incoming;
		partial_data = "";
		connection_started = OS::get_singleton()->get_ticks_msec();
	}
	if (pending_connection.is_null()) {
		return;
	}
	pending_connection->poll();
	if (pending_connection->get_status() != StreamPeerTCP::STATUS_CONNECTED) {
		pending_connection.unref();
		return;
	}
	bool done = false;
	while (!done && pending_connection->get_available_bytes() > 0 && partial_data.length() < 4096) {
		uint8_t byte = pending_connection->get_u8();
		if (byte != '\n') {
			partial_data += char(byte);
			continue;
		}
		Variant message = JSON::parse_string(partial_data);
		partial_data = "";
		done = true;
		if (message.get_type() == Variant::DICTIONARY && _tokens_equal(String(Dictionary(message).get("token", "")), session_token)) {
			if (connection.is_valid()) {
				connection->disconnect_from_host();
			}
			connection = pending_connection;
			pending_connection.unref();
			authenticated = true;
			authentication_sent = true;
			command_bytes.clear();
			wait_active = false;
			Dictionary acknowledgment;
			acknowledgment["authenticated"] = session_token;
			CharString bytes = (JSON::stringify(acknowledgment) + "\n").utf8();
			connection->put_data((const uint8_t *)bytes.get_data(), bytes.length());
		} else {
			pending_connection->disconnect_from_host();
			pending_connection.unref();
		}
	}
	if (pending_connection.is_valid() && (partial_data.length() >= 4096 || OS::get_singleton()->get_ticks_msec() - connection_started > 2000)) {
		pending_connection->disconnect_from_host();
		pending_connection.unref();
		partial_data = "";
	}
}

void MCPBridge::_process_game_connection(const Ref<StreamPeerTCP> &p_connection) {
	// Called with the mutex held (it is released while a command runs).
	Ref<StreamPeerTCP> conn = p_connection;
	_finish_wait_if_due();
	if (wait_active && conn->get_available_bytes() > 0) {
		// The controller sends one command at a time, so a new command means it stopped waiting (for example after a
		// timeout). Cancel the wait instead of leaving the game deaf to commands until it finishes.
		wait_active = false;
		Dictionary cancelled;
		if (wait_seq >= 0) {
			cancelled["seq"] = wait_seq;
		}
		cancelled["status"] = "cancelled";
		_send_response(cancelled);
	}
	while (!wait_active && conn->get_available_bytes() > 0) {
		uint8_t c;
		int read_bytes;
		conn->get_partial_data(&c, 1, read_bytes);
		if (read_bytes <= 0) {
			continue;
		}
		if (c != '\n') {
			if (command_bytes.size() >= 1024 * 1024) {
				command_bytes.clear();
				conn->disconnect_from_host();
				break;
			}
			command_bytes.push_back(c);
			continue;
		}
		String cmd_str = String::utf8((const char *)command_bytes.ptr(), command_bytes.size());
		command_bytes.clear();
		if (!authenticated) {
			Variant hello = JSON::parse_string(cmd_str);
			authenticated = hello.get_type() == Variant::DICTIONARY && Dictionary(hello).get("authenticated", "") == session_token;
			if (!authenticated) {
				conn->disconnect_from_host();
			}
			continue;
		}

		mutex.unlock();
		Variant cmd_var = _parse_message(cmd_str);
		Dictionary resp;
		const bool is_command = cmd_var.get_type() == Variant::DICTIONARY;
		if (is_command) {
			resp = _process_command(cmd_var);
		}
		mutex.lock();
		if (is_command && !resp.has("$deferred")) {
			if (Dictionary(cmd_var).has("seq")) {
				resp["seq"] = Dictionary(cmd_var)["seq"];
			}
			_send_response(resp);
		}
	}
}

// Identifies the key or button an event stands for. Modifiers are separate keys, so they're left out.
static String _held_input_key(const Ref<InputEvent> &p_event) {
	Ref<InputEventKey> k = p_event;
	if (k.is_valid()) {
		return vformat("%d:key:%d:%d:%d:%d", p_event->get_device(), (int64_t)k->get_keycode(), (int64_t)k->get_physical_keycode(), (int64_t)k->get_key_label(), (int)k->get_location());
	}
	Ref<InputEventMouseButton> mb = p_event;
	return vformat("%d:mouse:%d", p_event->get_device(), (int)mb->get_button_index());
}

// Whether the key or button an event stands for is currently down.
static bool _is_input_down(const Ref<InputEvent> &p_event) {
	Input *input = Input::get_singleton();
	Ref<InputEventKey> k = p_event;
	if (k.is_null()) {
		Ref<InputEventMouseButton> mb = p_event;
		return input->is_mouse_button_pressed(mb->get_button_index());
	}
	return (k->get_keycode() == Key::NONE || input->is_key_pressed(k->get_keycode())) &&
			(k->get_physical_keycode() == Key::NONE || input->is_physical_key_pressed(k->get_physical_keycode())) &&
			(k->get_key_label() == Key::NONE || input->is_key_label_pressed(k->get_key_label()));
}

void MCPBridge::_trigger_action_event(const StringName &p_action, double p_hold_sec) {
	if (!InputMap::get_singleton()->has_action(p_action)) {
		return;
	}

	const List<Ref<InputEvent>> *events_ptr = InputMap::get_singleton()->action_get_events(p_action);
	if (!events_ptr) {
		return;
	}
	const List<Ref<InputEvent>> &events = *events_ptr;

	for (const Ref<InputEvent> &ev : events) {
		// Try to find a Key or Mouse Button to simulate
		Ref<InputEventKey> key_ev = ev;
		Ref<InputEventMouseButton> mouse_ev = ev;

		if (key_ev.is_valid() || mouse_ev.is_valid()) {
			Ref<InputEvent> press_ev = ev->duplicate();
			Ref<InputEvent> release_ev = ev->duplicate();

			if (key_ev.is_valid()) {
				Ref<InputEventKey> k = press_ev;
				k->set_pressed(true);
				Ref<InputEventKey> k_up = release_ev;
				k_up->set_pressed(false);
			} else if (mouse_ev.is_valid()) {
				Ref<InputEventMouseButton> m = press_ev;
				m->set_pressed(true);
				Ref<InputEventMouseButton> m_up = release_ev;
				m_up->set_pressed(false);
			}

			// Release on a timer instead of blocking, so the game sees the action held across frames.
			// Overlapping holds of the same input keep it pressed until the last one ends.
			SceneTree *st = Object::cast_to<SceneTree>(OS::get_singleton()->get_main_loop());
			if (st) {
				String key = _held_input_key(press_ev);
				int &holds = held_inputs[key];
				// A repeat while the input is still down is sent as an echo, like a held key, so handlers
				// don't see a second press. If something released it in the meantime, it's pressed again.
				if (holds == 0 || !_is_input_down(press_ev)) {
					Input::get_singleton()->parse_input_event(press_ev);
				} else if (key_ev.is_valid()) {
					Ref<InputEventKey>(press_ev)->set_echo(true);
					Input::get_singleton()->parse_input_event(press_ev);
				}
				holds++;
				st->create_timer(p_hold_sec, true, false, true)->connect(SNAME("timeout"), callable_mp(this, &MCPBridge::_release_held_input).bind(key, release_ev), CONNECT_ONE_SHOT);
			} else {
				Input::get_singleton()->parse_input_event(press_ev);
				Input::get_singleton()->parse_input_event(release_ev);
			}
			return; // Triggered one valid event for the action
		}
	}
}

void MCPBridge::_release_held_input(const String &p_key, const Ref<InputEvent> &p_release) {
	int *holds = held_inputs.getptr(p_key);
	if (holds && --(*holds) > 0) {
		return;
	}
	held_inputs.erase(p_key);
	Input::get_singleton()->parse_input_event(p_release);
}

// ----------------------------------------------------------------------------
// Input events (game_control input)
// ----------------------------------------------------------------------------

static Vector2 _event_position(const Dictionary &p_event) {
	if (p_event.has("position")) {
		Variant p = p_event["position"];
		if (p.get_type() == Variant::ARRAY && Array(p).size() >= 2) {
			return Vector2(Array(p)[0], Array(p)[1]);
		}
		if (p.get_type() == Variant::DICTIONARY) {
			return Vector2(Dictionary(p).get("x", 0), Dictionary(p).get("y", 0));
		}
	}
	Vector2 current = Input::get_singleton()->get_mouse_position();
	return Vector2(p_event.get("x", current.x), p_event.get("y", current.y));
}

static bool _parse_mouse_button(const Variant &p_value, MouseButton &r_button) {
	if (p_value.get_type() == Variant::INT || p_value.get_type() == Variant::FLOAT) {
		int index = p_value;
		if (index < 1 || index > 9) {
			return false;
		}
		r_button = (MouseButton)index;
		return true;
	}
	String name = String(p_value).to_lower();
	if (name.is_empty() || name == "left") {
		r_button = MouseButton::LEFT;
	} else if (name == "right") {
		r_button = MouseButton::RIGHT;
	} else if (name == "middle") {
		r_button = MouseButton::MIDDLE;
	} else if (name == "wheel_up") {
		r_button = MouseButton::WHEEL_UP;
	} else if (name == "wheel_down") {
		r_button = MouseButton::WHEEL_DOWN;
	} else if (name == "wheel_left") {
		r_button = MouseButton::WHEEL_LEFT;
	} else if (name == "wheel_right") {
		r_button = MouseButton::WHEEL_RIGHT;
	} else if (name == "xbutton1" || name == "back") {
		r_button = MouseButton::MB_XBUTTON1;
	} else if (name == "xbutton2" || name == "forward") {
		r_button = MouseButton::MB_XBUTTON2;
	} else {
		return false;
	}
	return true;
}

static Ref<InputEventMouseButton> _make_mouse_button(MouseButton p_button, bool p_pressed, const Vector2 &p_pos, bool p_double_click, double p_factor = 1.0) {
	BitField<MouseButtonMask> mask = Input::get_singleton()->get_mouse_button_mask();
	const MouseButtonMask bit = mouse_button_to_mask(p_button);
	if (p_pressed) {
		mask.set_flag(bit);
	} else {
		mask.clear_flag(bit);
	}
	Ref<InputEventMouseButton> ev;
	ev.instantiate();
	ev->set_position(p_pos);
	ev->set_global_position(p_pos);
	ev->set_button_index(p_button);
	ev->set_button_mask(mask);
	ev->set_pressed(p_pressed);
	ev->set_double_click(p_double_click);
	ev->set_factor(p_factor);
	return ev;
}

// Builds the events one description stands for. Returns an error message, or an empty string.
static String _build_input_events(const Dictionary &p_event, Vector<Ref<InputEvent>> &r_out) {
	const String type = String(p_event.get("type", "")).to_lower();
	const bool has_pressed = p_event.has("pressed");
	const bool pressed = bool(p_event.get("pressed", true));
	const bool tap = bool(p_event.get("tap", false));
	if (type == "key") {
		Variant keycode_value = p_event.get("keycode", p_event.get("key", Variant()));
		if (keycode_value.get_type() == Variant::NIL) {
			return "key events need keycode (a name like \"W\" or \"Escape\", or an integer Key value)";
		}
		uint32_t packed = 0;
		String key_name;
		if (keycode_value.get_type() == Variant::STRING) {
			key_name = keycode_value;
			packed = (uint32_t)find_keycode(key_name);
		} else {
			packed = (uint32_t)(int64_t)keycode_value;
		}
		Key code = (Key)(packed & (uint32_t)KeyModifierMask::CODE_MASK);
		if (code == Key::NONE) {
			return "Unknown keycode '" + String(keycode_value) + "'";
		}
		const uint32_t mods = packed & (uint32_t)KeyModifierMask::MODIFIER_MASK;
		const bool shift = bool(p_event.get("shift", (mods & (uint32_t)KeyModifierMask::SHIFT) != 0));
		char32_t unicode = 0;
		if (p_event.has("unicode")) {
			Variant u = p_event["unicode"];
			unicode = u.get_type() == Variant::STRING ? (String(u).is_empty() ? 0 : String(u)[0]) : (char32_t)(int64_t)u;
		} else if (key_name.length() == 1) {
			unicode = shift ? key_name.to_upper()[0] : key_name.to_lower()[0];
		}
		for (int phase = 0; phase < (tap ? 2 : 1); phase++) {
			Ref<InputEventKey> ev;
			ev.instantiate();
			ev->set_keycode(code);
			ev->set_physical_keycode(code);
			ev->set_key_label(code);
			ev->set_unicode(unicode);
			ev->set_pressed(tap ? phase == 0 : pressed);
			ev->set_echo(bool(p_event.get("echo", false)));
			ev->set_shift_pressed(shift);
			ev->set_ctrl_pressed(bool(p_event.get("ctrl", (mods & (uint32_t)KeyModifierMask::CTRL) != 0)));
			ev->set_alt_pressed(bool(p_event.get("alt", (mods & (uint32_t)KeyModifierMask::ALT) != 0)));
			ev->set_meta_pressed(bool(p_event.get("meta", (mods & (uint32_t)KeyModifierMask::META) != 0)));
			r_out.push_back(ev);
		}
		return String();
	}
	if (type == "mouse_motion") {
		Vector2 pos = _event_position(p_event);
		Vector2 relative = pos - Input::get_singleton()->get_mouse_position();
		if (p_event.has("relative")) {
			Variant r = p_event["relative"];
			if (r.get_type() == Variant::ARRAY && Array(r).size() >= 2) {
				relative = Vector2(Array(r)[0], Array(r)[1]);
			} else if (r.get_type() == Variant::DICTIONARY) {
				relative = Vector2(Dictionary(r).get("x", 0), Dictionary(r).get("y", 0));
			}
		} else if (p_event.has("dx") || p_event.has("dy")) {
			relative = Vector2(p_event.get("dx", 0), p_event.get("dy", 0));
		}
		Ref<InputEventMouseMotion> ev;
		ev.instantiate();
		ev->set_position(pos);
		ev->set_global_position(pos);
		ev->set_relative(relative);
		ev->set_relative_screen_position(relative);
		ev->set_button_mask(Input::get_singleton()->get_mouse_button_mask());
		r_out.push_back(ev);
		return String();
	}
	if (type == "mouse_button") {
		MouseButton button;
		if (!_parse_mouse_button(p_event.get("button", "left"), button)) {
			return "Unknown mouse button '" + String(p_event.get("button", "")) + "' (left, right, middle, wheel_up, wheel_down, wheel_left, wheel_right, xbutton1, xbutton2 or 1-9)";
		}
		Vector2 pos = _event_position(p_event);
		bool dbl = bool(p_event.get("double_click", false));
		if (tap || !has_pressed) {
			// Without `pressed` a mouse button event is a full click.
			r_out.push_back(_make_mouse_button(button, true, pos, dbl));
			r_out.push_back(_make_mouse_button(button, false, pos, false));
		} else {
			r_out.push_back(_make_mouse_button(button, pressed, pos, dbl));
		}
		return String();
	}
	if (type == "scroll") {
		Vector2 pos = _event_position(p_event);
		double dy = p_event.get("dy", 0.0);
		double dx = p_event.get("dx", 0.0);
		if (dy == 0.0 && dx == 0.0) {
			return "scroll events need a non-zero dy (vertical, positive scrolls up) or dx (horizontal, positive scrolls right)";
		}
		struct Wheel {
			double amount;
			MouseButton positive;
			MouseButton negative;
		};
		const Wheel wheels[2] = { { dy, MouseButton::WHEEL_UP, MouseButton::WHEEL_DOWN }, { dx, MouseButton::WHEEL_RIGHT, MouseButton::WHEEL_LEFT } };
		for (const Wheel &w : wheels) {
			if (w.amount == 0.0) {
				continue;
			}
			MouseButton button = w.amount > 0.0 ? w.positive : w.negative;
			r_out.push_back(_make_mouse_button(button, true, pos, false, Math::abs(w.amount)));
			r_out.push_back(_make_mouse_button(button, false, pos, false, Math::abs(w.amount)));
		}
		return String();
	}
	if (type == "joy_button") {
		if (!p_event.has("index")) {
			return "joy_button events need index (a JoyButton value, 0 is A)";
		}
		int button = p_event["index"];
		for (int phase = 0; phase < (tap ? 2 : 1); phase++) {
			Ref<InputEventJoypadButton> ev;
			ev.instantiate();
			ev->set_device(p_event.get("device", 0));
			const bool down = tap ? phase == 0 : pressed;
			ev->set_button_index((JoyButton)button);
			ev->set_pressed(down);
			ev->set_pressure(down ? 1.0 : 0.0);
			r_out.push_back(ev);
		}
		return String();
	}
	if (type == "joy_motion") {
		if (!p_event.has("axis") || !p_event.has("value")) {
			return "joy_motion events need axis (a JoyAxis value, 0 is the left stick X) and value (-1 to 1)";
		}
		Ref<InputEventJoypadMotion> ev;
		ev.instantiate();
		ev->set_device(p_event.get("device", 0));
		ev->set_axis((JoyAxis)(int)p_event["axis"]);
		ev->set_axis_value(CLAMP(double(p_event["value"]), -1.0, 1.0));
		r_out.push_back(ev);
		return String();
	}
	if (type == "action") {
		String name = p_event.get("action", p_event.get("name", ""));
		if (!InputMap::get_singleton()->has_action(name)) {
			return "Action not found: " + name;
		}
		for (int phase = 0; phase < (tap ? 2 : 1); phase++) {
			Ref<InputEventAction> ev;
			ev.instantiate();
			ev->set_action(name);
			ev->set_pressed(tap ? phase == 0 : pressed);
			ev->set_strength(p_event.get("strength", 1.0));
			r_out.push_back(ev);
		}
		return String();
	}
	return "Unknown event type '" + type + "' (key, mouse_motion, mouse_button, scroll, joy_button, joy_motion, action)";
}

Dictionary MCPBridge::_process_input(const Dictionary &p_args) {
	Dictionary resp;
	Array events;
	Variant list = p_args.get("events", Variant());
	if (list.get_type() == Variant::ARRAY) {
		events = list;
	} else if (p_args.has("event") && p_args["event"].get_type() == Variant::DICTIONARY) {
		events.push_back(p_args["event"]);
	}
	if (events.is_empty()) {
		resp["error"] = "input needs events: an array of {type, ...} objects";
		return resp;
	}
	// Validate everything first so a bad event does not leave a half-applied sequence behind.
	Vector<Ref<InputEvent>> built;
	for (int i = 0; i < events.size(); i++) {
		if (events[i].get_type() != Variant::DICTIONARY) {
			resp["error"] = vformat("events[%d] must be an object", i);
			return resp;
		}
		String error = _build_input_events(events[i], built);
		if (!error.is_empty()) {
			resp["error"] = vformat("events[%d]: %s", i, error);
			return resp;
		}
	}
	for (const Ref<InputEvent> &ev : built) {
		Input::get_singleton()->parse_input_event(ev);
	}
	resp["status"] = "sent";
	resp["sent"] = built.size();
	return resp;
}

Dictionary MCPBridge::_process_command(const Dictionary &p_cmd) {
	String action = p_cmd.get("action", "");
	Dictionary args = p_cmd.get("args", Dictionary());
	Dictionary resp;
	if (action == "engine_api") {
		if (!runtime_tools) {
			runtime_tools = memnew(MCPTools);
		}
		args.erase("context");
		MCPTools::ToolResult result = runtime_tools->tool_engine_api(args);
		resp["content"] = result.content;
		resp["isError"] = !result.success;
		if (!result.success) {
			resp["code"] = result.error_code;
			resp["message"] = result.error_message;
		}
		return resp;
	}
#ifdef MODULE_PANORAMA_ENABLED
	if (action == "ui_action") {
		if (!runtime_tools) {
			runtime_tools = memnew(MCPTools);
		}
		args.erase("context");
		MCPTools::ToolResult result = runtime_tools->tool_ui_action(args);
		resp["content"] = result.content;
		resp["isError"] = !result.success;
		return resp;
	}
#endif

	fprintf(stderr, "[MCP] Bridge processing command: %s\n", action.utf8().get_data());

	if (action == "capture") {
		SceneTree *st = Object::cast_to<SceneTree>(OS::get_singleton()->get_main_loop());
		if (!st) {
			resp["error"] = "No scene tree found";
			return resp;
		}
		if (DisplayServer::get_singleton() && DisplayServer::get_singleton()->get_name() == "headless") {
			resp["error"] = "Cannot capture a headless game: start it with project_config run render=background (or window); that needs a display (e.g. under xvfb-run)";
			resp["code"] = "unavailable";
			return resp;
		}
		Viewport *vp = st->get_root();
		if (args.has("viewport")) {
			vp = Object::cast_to<Viewport>(st->get_root()->get_node_or_null(NodePath(String(args["viewport"]))));
			if (!vp) {
				resp["error"] = "Viewport node not found: " + String(args["viewport"]);
				return resp;
			}
		}
		if (!vp) {
			resp["error"] = "No root window found";
			return resp;
		}
		Ref<Texture2D> tex = vp->get_texture();
		if (tex.is_null()) {
			resp["error"] = "Viewport texture is missing";
			return resp;
		}
		Ref<Image> img = tex->get_image();
		if (img.is_null() || img->is_empty()) {
			resp["error"] = "Viewport returned no image (not rendered yet: wait a few frames with game_control wait_frames)";
			return resp;
		}

		float scale = args.get("scale", 1.0);
		if (scale > 0.0 && scale != 1.0) {
			img->resize(MAX(1, int(img->get_width() * scale)), MAX(1, int(img->get_height() * scale)));
		}

		PackedByteArray png_buffer = img->save_png_to_buffer();
		if (png_buffer.is_empty()) {
			resp["error"] = "Failed to encode PNG";
			return resp;
		}
		resp["image_base64"] = CryptoCore::b64_encode_str(png_buffer.ptr(), png_buffer.size());
		resp["format"] = "png";
		resp["width"] = img->get_width();
		resp["height"] = img->get_height();
		resp["bytes"] = png_buffer.size();
	} else if (action == "click") {
		Vector2 pos;
		if (args.has("node_path")) {
			SceneTree *st = Object::cast_to<SceneTree>(OS::get_singleton()->get_main_loop());
			if (!st) {
				resp["error"] = "No scene tree found";
				return resp;
			}
			Window *root_window = st->get_root();
			if (!root_window) {
				resp["error"] = "No root window found";
				return resp;
			}
			Node *node = root_window->get_node_or_null(args["node_path"]);
			Control *ctrl = Object::cast_to<Control>(node);
			if (ctrl) {
				pos = ctrl->get_screen_transform().get_origin() + ctrl->get_size() / 2.0;
			} else if (Object::cast_to<Node2D>(node)) {
				pos = Object::cast_to<Node2D>(node)->get_global_position();
			} else {
				resp["error"] = "Node not found or not a 2D element";
				return resp;
			}
		} else {
			pos = Vector2(args.get("x", 0), args.get("y", 0));
		}

		// 1. Move mouse to position
		Ref<InputEventMouseMotion> mm;
		mm.instantiate();
		mm->set_position(pos);
		mm->set_global_position(pos);
		Input::get_singleton()->parse_input_event(mm);

		// 2. Press down
		Ref<InputEventMouseButton> ev_down;
		ev_down.instantiate();
		ev_down->set_position(pos);
		ev_down->set_global_position(pos);
		ev_down->set_button_index(MouseButton::LEFT);
		ev_down->set_button_mask(MouseButtonMask::LEFT);
		ev_down->set_pressed(true);
		Input::get_singleton()->parse_input_event(ev_down);

		// 3. Wait 50ms to ensure engine processes the down state
		OS::get_singleton()->delay_usec(50000);

		// 4. Release
		Ref<InputEventMouseButton> ev_up;
		ev_up.instantiate();
		ev_up->set_position(pos);
		ev_up->set_global_position(pos);
		ev_up->set_button_index(MouseButton::LEFT);
		ev_up->set_button_mask(MouseButtonMask::NONE);
		ev_up->set_pressed(false);
		Input::get_singleton()->parse_input_event(ev_up);

		resp["status"] = "clicked";
		resp["pos"] = pos;
	} else if (action == "inspect_live") {
		SceneTree *st = Object::cast_to<SceneTree>(OS::get_singleton()->get_main_loop());
		if (st) {
			Window *root_window = st->get_root();
			if (!root_window) {
				resp["error"] = "No root window found";
				return resp;
			}
			String path = args.get("node_path", args.get("path", "."));
			Node *node = (path == "." || path.is_empty()) ? (Node *)root_window : root_window->get_node_or_null(path);
			if (node) {
				bool recursive = args.get("recursive", false);
				int max_depth = args.get("depth", 5);

				std::function<Dictionary(Node *, int)> build_tree = [&](Node *p_node, int p_depth) -> Dictionary {
					Dictionary info;
					info["name"] = p_node->get_name();
					info["type"] = p_node->get_class();

					CanvasItem *ci = Object::cast_to<CanvasItem>(p_node);
					info["visible"] = ci ? ci->is_visible_in_tree() : true;

					if (Control *c = Object::cast_to<Control>(p_node)) {
						Vector2 sp = c->get_screen_transform().get_origin() + c->get_size() / 2.0;
						info["screen_pos"] = sp;
						info["size"] = c->get_size();
					} else if (Node2D *n2 = Object::cast_to<Node2D>(p_node)) {
						info["pos"] = n2->get_global_position();
					}

					if (recursive && p_depth < max_depth) {
						Array children;
						for (int i = 0; i < p_node->get_child_count(); i++) {
							Node *child = p_node->get_child(i);
							// Skip internal nodes to keep context clean
							String cname = child->get_name();
							if (cname.begins_with("@@")) {
								continue;
							}
							children.push_back(build_tree(child, p_depth + 1));
						}
						info["children"] = children;
					}
					return info;
				};

				resp["tree"] = build_tree(node, 0);
			} else {
				resp["error"] = "Node not found";
			}
		}
	} else if (action == "type") {
		String text = args.get("text", "");

		// Smart Fallback: Check if the text matches an Input Action (e.g. "ui_cancel")
		if (text.length() > 1 && !text.begins_with("[") && InputMap::get_singleton()->has_action(text)) {
			_trigger_action_event(text);
			resp["status"] = "triggered_action_fallback";
			return resp;
		}

		for (int i = 0; i < text.length(); i++) {
			String token;
			if (text[i] == '[' && text.find("]", i) != -1) {
				int end = text.find("]", i);
				token = text.substr(i + 1, end - i - 1);
				i = end;
			} else {
				token = String::chr(text[i]);
			}

			uint32_t k_val = (uint32_t)find_keycode(token);
			if (k_val == 0 && token.length() == 1) {
				k_val = (uint32_t)token.to_upper()[0];
			}

			Key code = (Key)(k_val & (uint32_t)KeyModifierMask::CODE_MASK);
			uint32_t mods = k_val & (uint32_t)KeyModifierMask::MODIFIER_MASK;
			char32_t unicode = 0;
			if (token.length() == 1) {
				unicode = token[0];
			}

			// Send Press
			Ref<InputEventKey> ev_down;
			ev_down.instantiate();
			ev_down->set_keycode(code);
			ev_down->set_physical_keycode(code);
			ev_down->set_unicode(unicode);
			ev_down->set_pressed(true);
			ev_down->set_shift_pressed(mods & (uint32_t)KeyModifierMask::SHIFT);
			ev_down->set_ctrl_pressed(mods & (uint32_t)KeyModifierMask::CTRL);
			ev_down->set_alt_pressed(mods & (uint32_t)KeyModifierMask::ALT);
			ev_down->set_meta_pressed(mods & (uint32_t)KeyModifierMask::META);
			Input::get_singleton()->parse_input_event(ev_down);

			// Send Release
			Ref<InputEventKey> ev_up = ev_down->duplicate();
			ev_up->set_pressed(false);
			Input::get_singleton()->parse_input_event(ev_up);
		}
		resp["status"] = "typed";
	} else if (action == "trigger_action") {
		String action_name = args.get("action_name", "");
		if (action_name.is_empty()) {
			resp["error"] = "Missing action_name";
		} else if (!InputMap::get_singleton()->has_action(action_name)) {
			resp["error"] = "Action not found: " + action_name;
		} else {
			double hold_sec = args.get("seconds", 0.1);
			_trigger_action_event(action_name, MAX(hold_sec, 0.0));
			resp["status"] = "triggered_action";
		}
	} else if (action == "quit") {
		SceneTree *st = Object::cast_to<SceneTree>(OS::get_singleton()->get_main_loop());
		if (st) {
			st->quit();
			resp["status"] = "quitting";
		} else {
			resp["error"] = "No scene tree found";
		}
	} else if (action == "wait") {
		resp["status"] = "wait_is_server_side";
	} else if (action == "input") {
		return _process_input(args);
	} else if (action == "wait_frames") {
		int frames = CLAMP(int(args.get("frames", 1)), 1, 100000);
		wait_physics = bool(args.get("physics", false));
		wait_frames_left = frames;
		wait_physics_target = Engine::get_singleton()->get_physics_frames() + frames;
		wait_active = true;
		wait_seq = p_cmd.has("seq") ? int64_t(p_cmd["seq"]) : int64_t(-1);
		resp["$deferred"] = true;
	} else if (action == "pause") {
		SceneTree *st = Object::cast_to<SceneTree>(OS::get_singleton()->get_main_loop());
		if (!st) {
			resp["error"] = "No scene tree found";
			return resp;
		}
		if (args.has("paused")) {
			st->set_pause(bool(args["paused"]));
		}
		resp["paused"] = st->is_paused();
	} else if (action == "time_scale") {
		if (args.has("value")) {
			double value = args["value"];
			if (!(value >= 0.0 && value <= 100.0)) {
				resp["error"] = "time_scale value must be between 0 and 100";
				return resp;
			}
			Engine::get_singleton()->set_time_scale(value);
		}
		resp["time_scale"] = Engine::get_singleton()->get_time_scale();
	} else {
		resp["status"] = "error";
		resp["error"] = "unknown_action";
		resp["action"] = action;
	}

	return resp;
}
