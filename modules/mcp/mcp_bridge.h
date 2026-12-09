/**************************************************************************/
/*  mcp_bridge.h                                                          */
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
 * @file mcp_bridge.h
 *
 * [Add any documentation that applies to the entire file here!]
 */

#include "core/io/stream_peer_tcp.h"
#include "core/io/tcp_server.h"
#include "core/object/class_db.h"
#include "core/os/mutex.h"
#include "core/templates/hash_map.h"
#include "core/variant/dictionary.h"

class InputEvent;
class MCPTools;

class MCPBridge : public Object {
	GDCLASS(MCPBridge, Object)

private:
	static MCPBridge *singleton;
	mutable Mutex mutex;

	Ref<TCPServer> server;
	Ref<StreamPeerTCP> connection;

	bool is_host = false;
	bool is_listener = false; ///< Game side, opt-in (--mcp-bridge-listen): the game is the TCP server and controllers connect to it.
	bool is_controller = false; ///< Controller side of a listening game (iron game ...): connect_as_controller() succeeded.
	Ref<StreamPeerTCP> pending_connection; ///< Listener: an accepted connection that has not sent its token yet.
	int port = 0;
	String partial_data;
	Vector<uint8_t> command_bytes;
	String session_token;
	bool authenticated = false;
	bool authentication_sent = false;
	uint64_t connection_started = 0;
	bool client_was_connected = false; ///< Game side (--mcp-bridge-port): the bridge socket reached CONNECTED at least once.
	bool client_quit_requested = false;
	int64_t client_parent_pid = 0; ///< Game side: pid of the process that launched us (0 = not watched).
	void _client_request_quit(const char *p_reason); ///< Game side: the controlling MCP server is gone, quit the game.
	void _client_check_parent(); ///< Game side: quit when the launching process died (reparented).
	MCPTools *runtime_tools = nullptr;
	HashMap<String, int> held_inputs; ///< Active trigger_action holds per input

	/// A wait_frames command whose reply is sent once enough frames have been processed (game side).
	bool wait_active = false;
	bool wait_physics = false;
	int wait_frames_left = 0;
	int64_t wait_seq = -1;
	int64_t command_seq = 0; ///< Host side: sequence number of the last command sent
	uint64_t wait_physics_target = 0;
	void _finish_wait_if_due();
	void _send_response(const Dictionary &p_response);
	void _process_game_connection(const Ref<StreamPeerTCP> &p_connection); ///< Game side: reads and answers commands (mutex held).
	void _update_listener(); ///< Game side listener: accepts and authenticates controllers (mutex held).

	/// Internal command handling
	Dictionary _process_command(const Dictionary &p_cmd);
	Dictionary _process_input(const Dictionary &p_args);
	void _trigger_action_event(const StringName &p_action, double p_hold_sec = 0.1);
	void _release_held_input(const String &p_key, const Ref<InputEvent> &p_release);

protected:
	static void _bind_methods();

public:
	static MCPBridge *get_singleton() { return singleton; }

	MCPBridge();
	~MCPBridge();

	/// Host (MCP Server) side
	Error start_server(int p_port = 0); // 0 = find available
	int get_port() const { return port; }
	bool is_client_connected() const;

	/// Client (Game) side
	Error connect_to_server(const String &p_host, int p_port);

	/// Listener (Game) side: the game accepts one authenticated controller at a time on 127.0.0.1:p_port (0 = pick one).
	/// The shared secret is taken from IRON_ENGINE_MCP_BRIDGE_TOKEN (at least 16 characters, else ERR_UNAUTHORIZED).
	Error start_listening(int p_port);
	bool is_listening() const { return is_listener; }
	/// Controller side: connects to a listening game on 127.0.0.1 and authenticates with p_token. Blocks up to p_timeout_sec.
	/// Afterwards send_command() talks to the game. Returns OK, ERR_CANT_CONNECT, ERR_TIMEOUT or ERR_UNAUTHORIZED.
	Error connect_as_controller(int p_port, const String &p_token, double p_timeout_sec = 5.0);

	/// Communication
	/// Sends a command and optionally waits for its response.
	Dictionary send_command(const String &p_action, const Dictionary &p_args = Dictionary(), bool p_wait_for_response = true, double p_timeout_sec = 5.0);
	void disconnect_peer(); ///< Closes and clears the current bridge connection.
	void update(); ///< Called by MainLoop or Server loop
};
