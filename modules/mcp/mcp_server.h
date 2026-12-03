/**************************************************************************/
/*  mcp_server.h                                                          */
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
 * @file mcp_server.h
 *
 * [Add any documentation that applies to the entire file here!]
 */

#include "mcp_protocol.h"

#include "core/object/class_db.h"
#include "core/os/mutex.h"
#include "core/os/os.h"
#include "core/os/thread.h"
#include "core/os/thread_safe.h"

#include <atomic>
#include <cstdio>

class MCPServer : public Object {
	GDCLASS(MCPServer, Object)

private:
	static MCPServer *singleton;

	/// The real stdout, kept for JSON-RPC lines once fd 1 has been pointed at stderr.
	static FILE *json_out;

	MCPProtocol *protocol = nullptr;
	std::atomic<bool> running = false;
	std::atomic<bool> should_stop = false;

	Thread bridge_thread;
	static void _bridge_thread_func(void *p_userdata);

	/// Server loop - runs on main thread for now (headless mode)
	void _server_loop();

	/// Read a line from stdin
	String _read_line();

	/// Write a line to stdout
	void _write_line(const String &p_line);

protected:
	static void _bind_methods();

public:
	static MCPServer *get_singleton() { return singleton; }

	/// Reserve the real stdout for JSON-RPC and point fd 1 at stderr, so engine prints,
	/// C# Console output and child processes can never corrupt the protocol stream.
	/// Call once, as early as possible (while parsing --mcp-server). Idempotent.
	static void redirect_stdout();

	MCPServer();
	~MCPServer();

	/// Start the MCP server (blocking call for headless mode)
	void start();

	/// Stop the MCP server
	void stop();

	/// Run unit tests headlessly
	static void run_tests(const String &p_script_path);

	/// Check if server is running
	bool is_running() const { return running; }

	/// @name Game Process Management
	/// @{
	Error start_game_process(const List<String> &p_args, const String &p_log_path);
	Error start_game_process_args(const PackedStringArray &p_args, const String &p_log_path); ///< Scripting binding of start_game_process.
	Error stop_game_process();
	bool is_game_running() const;
	String get_game_log_path() const;
	int64_t get_game_pid() const;
	/// @}

	/// @name Custom Tools
	/// Tools added by a game or editor plugin. They are listed by tools/list and dispatched by tools/call.
	/// The handler is called on the main thread with the arguments Dictionary and returns a Variant,
	/// which is JSON-encoded into the text of the tool result.
	/// @{
	struct CustomTool {
		String description;
		Dictionary input_schema;
		Callable handler;
	};
	Error register_tool(const String &p_name, const String &p_description, const Dictionary &p_input_schema, const Callable &p_handler);
	Error unregister_tool(const String &p_name);
	bool has_custom_tool(const String &p_name) const;
	Array get_custom_tool_definitions() const;
	Variant call_custom_tool(const String &p_name, const Dictionary &p_arguments, bool &r_ok) const;
	/// @}

private:
	ProcessID game_pid = 0;
	String game_log_path;
	mutable Mutex process_mutex; ///< Protects game_pid and game_log_path
	mutable Mutex custom_tools_mutex;
	HashMap<String, CustomTool> custom_tools;
	void _check_game_process(); ///< Reaper logic

#ifdef WINDOWS_ENABLED
	void *wake_event = nullptr;
#else
	int wake_fds[2];
#endif
	String stdin_buffer;
};
