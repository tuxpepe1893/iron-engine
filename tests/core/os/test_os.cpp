/**************************************************************************/
/*  test_os.cpp                                                           */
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

#include "tests/test_macros.h"

TEST_FORCE_LINK(test_os)

#include "core/io/dir_access.h"
#include "core/io/file_access.h"
#include "core/os/os.h"
#include "tests/test_tools.h"
#include "tests/test_utils.h"

#ifndef WINDOWS_ENABLED
#include <pthread.h>
#include <csignal>
#include <cstring>
#include <unistd.h>
#endif

namespace TestOS {

TEST_CASE("[OS] Environment variables") {
#ifdef WINDOWS_ENABLED
	CHECK_MESSAGE(
			OS::get_singleton()->has_environment("USERPROFILE"),
			"The USERPROFILE environment variable should be present.");
#else
	CHECK_MESSAGE(
			OS::get_singleton()->has_environment("HOME"),
			"The HOME environment variable should be present.");
#endif
}

TEST_CASE("[OS] UTF-8 environment variables") {
	String value = String::utf8("hell\xc3\xb6"); // "hellö", UTF-8 encoded

	OS::get_singleton()->set_environment("HELLO", value);
	String val = OS::get_singleton()->get_environment("HELLO");
	CHECK_MESSAGE(
			val == value,
			"The previously-set HELLO environment variable should return the expected value.");
	CHECK_MESSAGE(
			val.length() == 5,
			"The previously-set HELLO environment variable was decoded as UTF-8 and should have a length of 5.");
	OS::get_singleton()->unset_environment("HELLO");
}

TEST_CASE("[OS] Non-UTF-8 environment variables") {
	String value = String("\xff t\xf6rkylempij\xe4vongahdus"); // hex FF and a Finnish pangram, latin-1
	OS::get_singleton()->set_environment("HELLO", value);
	String val = OS::get_singleton()->get_environment("HELLO");
	CHECK_MESSAGE(
			val == value,
			"The previously-set HELLO environment variable should return the expected value.");
	CHECK_MESSAGE(
			val.length() == 23,
			"The previously-set HELLO environment variable was not decoded from Latin-1.");
	OS::get_singleton()->unset_environment("HELLO");
}

TEST_CASE("[OS] Command line arguments") {
	List<String> arguments = OS::get_singleton()->get_cmdline_args();
	bool found = false;
	for (const String &arg : arguments) {
		if (arg == "--test") {
			found = true;
			break;
		}
	}
	CHECK_MESSAGE(
			found,
			"The `--test` option must be present in the list of command line arguments.");
}

TEST_CASE("[OS] Executable and data paths") {
	CHECK_MESSAGE(
			OS::get_singleton()->get_executable_path().is_absolute_path(),
			"The executable path returned should be an absolute path.");
	CHECK_MESSAGE(
			OS::get_singleton()->get_data_path().is_absolute_path(),
			"The user data path returned should be an absolute path.");
	CHECK_MESSAGE(
			OS::get_singleton()->get_config_path().is_absolute_path(),
			"The user configuration path returned should be an absolute path.");
	CHECK_MESSAGE(
			OS::get_singleton()->get_cache_path().is_absolute_path(),
			"The cache path returned should be an absolute path.");
}

TEST_CASE("[OS] Requested rendering driver survives a fallback") {
	OS *os = OS::get_singleton();
	const String original_requested = os->get_requested_rendering_driver_name();
	const String original_current = os->get_current_rendering_driver_name();
	const OS::RenderingSource original_source = os->get_current_rendering_driver_name_source();

	os->set_requested_rendering_driver_name("vulkan");
	os->set_current_rendering_driver_name("opengl3", OS::RENDERING_SOURCE_FALLBACK);
	CHECK(os->get_requested_rendering_driver_name() == "vulkan");
	CHECK(os->get_current_rendering_driver_name() == "opengl3");

	os->set_requested_rendering_driver_name(original_requested);
	os->set_current_rendering_driver_name(original_current, original_source);
}

TEST_CASE("[OS] Ticks") {
	CHECK_MESSAGE(
			OS::get_singleton()->get_ticks_usec() > 1000,
			"The returned ticks (in microseconds) must be greater than 1,000.");
	CHECK_MESSAGE(
			OS::get_singleton()->get_ticks_msec() > 1,
			"The returned ticks (in milliseconds) must be greater than 1.");
}

TEST_CASE("[OS] Feature tags") {
#ifdef TOOLS_ENABLED
	CHECK_MESSAGE(
			OS::get_singleton()->has_feature("editor"),
			"The binary has the \"editor\" feature tag.");
	CHECK_MESSAGE(
			!OS::get_singleton()->has_feature("template"),
			"The binary does not have the \"template\" feature tag.");
	CHECK_MESSAGE(
			!OS::get_singleton()->has_feature("template_debug"),
			"The binary does not have the \"template_debug\" feature tag.");
	CHECK_MESSAGE(
			!OS::get_singleton()->has_feature("template_release"),
			"The binary does not have the \"template_release\" feature tag.");
#else
	CHECK_MESSAGE(
			!OS::get_singleton()->has_feature("editor"),
			"The binary does not have the \"editor\" feature tag.");
	CHECK_MESSAGE(
			OS::get_singleton()->has_feature("template"),
			"The binary has the \"template\" feature tag.");
#ifdef DEBUG_ENABLED
	CHECK_MESSAGE(
			OS::get_singleton()->has_feature("template_debug"),
			"The binary has the \"template_debug\" feature tag.");
	CHECK_MESSAGE(
			!OS::get_singleton()->has_feature("template_release"),
			"The binary does not have the \"template_release\" feature tag.");
#else
	CHECK_MESSAGE(
			!OS::get_singleton()->has_feature("template_debug"),
			"The binary does not have the \"template_debug\" feature tag.");
	CHECK_MESSAGE(
			OS::get_singleton()->has_feature("template_release"),
			"The binary has the \"template_release\" feature tag.");
#endif // DEBUG_ENABLED
#endif // TOOLS_ENABLED
}

TEST_CASE("[OS] Process ID") {
	CHECK_MESSAGE(
			OS::get_singleton()->get_process_id() >= 1,
			"The returned process ID should be greater than zero.");
}

TEST_CASE("[OS] Processor count and memory information") {
	CHECK_MESSAGE(
			OS::get_singleton()->get_processor_count() >= 1,
			"The returned processor count should be greater than zero.");
#ifdef DEBUG_ENABLED
	CHECK_MESSAGE(
			OS::get_singleton()->get_static_memory_usage() >= 1,
			"The returned static memory usage should be greater than zero.");
	CHECK_MESSAGE(
			OS::get_singleton()->get_static_memory_peak_usage() >= 1,
			"The returned static memory peak usage should be greater than zero.");
#endif // DEBUG_ENABLED
}

TEST_CASE("[OS] Execute") {
#ifdef WINDOWS_ENABLED
	List<String> arguments;
	arguments.push_back("/C");
	arguments.push_back("dir > NUL");
	int exit_code;
	const Error err = OS::get_singleton()->execute("cmd", arguments, nullptr, &exit_code);
	CHECK_MESSAGE(
			err == OK,
			"(Running the command `cmd /C \"dir > NUL\"` returns the expected Godot error code (OK).");
	CHECK_MESSAGE(
			exit_code == 0,
			"Running the command `cmd /C \"dir > NUL\"` returns a zero (successful) exit code.");
#else
	List<String> arguments;
	arguments.push_back("-c");
	arguments.push_back("ls > /dev/null");
	int exit_code;
	const Error err = OS::get_singleton()->execute("sh", arguments, nullptr, &exit_code);
	CHECK_MESSAGE(
			err == OK,
			"(Running the command `sh -c \"ls > /dev/null\"` returns the expected Godot error code (OK).");
	CHECK_MESSAGE(
			exit_code == 0,
			"Running the command `sh -c \"ls > /dev/null\"` returns a zero (successful) exit code.");
#endif
}

#ifndef WINDOWS_ENABLED
TEST_CASE("[OS] Execute with a pipe passes every argument to the process unchanged") {
	// printf prints each argument followed by a unit separator, so the output is exactly the arguments.
	Vector<String> values;
	values.push_back("$HOME");
	values.push_back("${PATH}");
	values.push_back("$(echo subst)");
	values.push_back("`echo backtick`");
	values.push_back("say \"hi\"");
	values.push_back("it's");
	values.push_back("'quoted'");
	values.push_back("back\\slash \\n \\\"");
	values.push_back("two  spaces and\ttab");
	values.push_back("line one\nline two");
	values.push_back("* ? [a-z] ~ ! # ; & | < > ( ) { }");
	// If a shell parsed this argument, it would create the marker file.
	const String marker = TestUtils::get_temp_path("os-execute-must-not-exist");
	values.push_back("> " + marker);
	values.push_back(String::utf8("ünïcödé \xe6\x97\xa5\xe6\x9c\xac\xe8\xaa\x9e \xf0\x9f\x8e\xae"));
	values.push_back("");

	List<String> args;
	args.push_back("%s\\037");
	String expected;
	for (const String &v : values) {
		args.push_back(v);
		expected += v + String::chr(0x1f);
	}
	String out;
	int exit_code = -1;
	const Error err = OS::get_singleton()->execute("printf", args, &out, &exit_code, true);
	CHECK(err == OK);
	CHECK(exit_code == 0);
	CHECK(out == expected);
	CHECK_FALSE(FileAccess::exists(marker));
}

TEST_CASE("[OS] Execute with a pipe runs a program whose path has shell characters") {
	const String dir = TestUtils::get_temp_path("os-execute-path");
	REQUIRE(DirAccess::make_dir_recursive_absolute(dir) == OK);
	const String script = dir.path_join("a b'c$d`e\"f.sh");
	{
		Ref<FileAccess> f = FileAccess::open(script, FileAccess::WRITE);
		REQUIRE(f.is_valid());
		f->store_string("#!/bin/sh\nprintf '%s' \"$1\"\n");
	}
	FileAccess::set_unix_permissions(script, FileAccess::UNIX_READ_OWNER | FileAccess::UNIX_WRITE_OWNER | FileAccess::UNIX_EXECUTE_OWNER);

	List<String> args;
	args.push_back("$HOME");
	String out;
	int exit_code = -1;
	CHECK(OS::get_singleton()->execute(script, args, &out, &exit_code, true) == OK);
	CHECK(exit_code == 0);
	CHECK(out == "$HOME");

	DirAccess::remove_absolute(script);
	DirAccess::remove_absolute(dir);
}

TEST_CASE("[OS] Execute with a pipe keeps the exit code and the stderr switch") {
	List<String> args;
	args.push_back("-c");
	args.push_back("echo out; echo err >&2; exit 3");
	String out;
	int exit_code = -1;
	CHECK(OS::get_singleton()->execute("/bin/sh", args, &out, &exit_code, true) == OK);
	CHECK(exit_code == 3);
	CHECK(out.contains("out"));
	CHECK(out.contains("err"));

	out = String();
	exit_code = -1;
	CHECK(OS::get_singleton()->execute("/bin/sh", args, &out, &exit_code, false) == OK);
	CHECK(exit_code == 3);
	CHECK(out == "out\n");
}

TEST_CASE("[OS] Killing a process keeps its exit state for later queries") {
	List<String> args;
	args.push_back("30");
	ProcessID pid = 0;
	REQUIRE(OS::get_singleton()->create_process("/bin/sleep", args, &pid) == OK);
	CHECK(OS::get_singleton()->is_process_running(pid));

	CHECK(OS::get_singleton()->kill(pid) == OK);

	ErrorDetector ed;
	ERR_PRINT_OFF;
	CHECK_FALSE(OS::get_singleton()->is_process_running(pid));
	const int exit_code = OS::get_singleton()->get_process_exit_code(pid);
	CHECK_FALSE(OS::get_singleton()->is_process_running(pid));
	ERR_PRINT_ON;
	CHECK_MESSAGE(!ed.has_error, "Querying a killed child must not report an error.");
	CHECK_MESSAGE(exit_code != -1, "The exit state of the killed child is cached.");
	// Not signalled again: the pid is reaped and may be reused.
	CHECK(OS::get_singleton()->kill(pid) == ERR_INVALID_PARAMETER);
}

// A signal aimed at a freshly started child can arrive before the child has called exec(), while it
// still runs the engine's image. The managed runtime's SIGINT handler forwards the signal to the pid
// it recorded at startup (the parent), so the parent used to die from a SIGINT sent to its child.
static pid_t fork_signal_test_parent = 0;
static volatile sig_atomic_t fork_signal_forwarded = 0;

static void fork_signal_test_forwarding_handler(int) {
	// Like the runtime's handler: re-raise on the parent. Runs in the child if the handler leaks into it.
	::kill(fork_signal_test_parent, SIGUSR2);
}

static void fork_signal_test_count_handler(int) {
	fork_signal_forwarded = fork_signal_forwarded + 1;
}

TEST_CASE("[OS] A signal sent to a new child does not run the engine's signal handlers in it") {
	fork_signal_test_parent = getpid();
	fork_signal_forwarded = 0;
	struct sigaction forwarding = {};
	forwarding.sa_handler = fork_signal_test_forwarding_handler;
	struct sigaction counting = {};
	counting.sa_handler = fork_signal_test_count_handler;
	struct sigaction previous_int;
	struct sigaction previous_usr2;
	sigaction(SIGINT, &forwarding, &previous_int);
	sigaction(SIGUSR2, &counting, &previous_usr2);

	List<String> args;
	args.push_back("-c");
	args.push_back("exec sleep 30");
	for (int i = 0; i < 300; i++) {
		Dictionary pipes = OS::get_singleton()->execute_with_pipe("/bin/sh", args, false);
		REQUIRE(!pipes.is_empty());
		const int64_t pid = pipes["pid"];
		::kill(pid, SIGINT);
		for (int wait = 0; wait < 50 && OS::get_singleton()->is_process_running(pid); wait++) {
			OS::get_singleton()->delay_usec(2000);
		}
		if (OS::get_singleton()->is_process_running(pid)) {
			OS::get_singleton()->kill(pid);
		}
	}

	sigaction(SIGINT, &previous_int, nullptr);
	sigaction(SIGUSR2, &previous_usr2, nullptr);
	CHECK_MESSAGE(fork_signal_forwarded == 0, "The child must not run the parent's SIGINT handler.");
}

static void _test_noop_signal_handler(int) {}

TEST_CASE("[OS] Execute keeps ignored signals ignored and leaves the parent signal mask alone") {
	List<String> args;
	args.push_back("-c");
	args.push_back("kill -HUP $$; exit 7");
	int exit_code = -1;

	struct sigaction ignore_action;
	memset(&ignore_action, 0, sizeof(ignore_action));
	ignore_action.sa_handler = SIG_IGN;
	struct sigaction old_hup;
	sigaction(SIGHUP, &ignore_action, &old_hup);

	// SIGHUP was ignored by the engine (nohup), so the spawned shell must survive its own SIGHUP.
	CHECK(OS::get_singleton()->execute("/bin/sh", args, nullptr, &exit_code) == OK);
	CHECK(exit_code == 7);

	// A caught signal is reset to its default action in the child: the shell dies from SIGINT.
	struct sigaction catch_action;
	memset(&catch_action, 0, sizeof(catch_action));
	catch_action.sa_handler = _test_noop_signal_handler;
	struct sigaction old_int;
	sigaction(SIGINT, &catch_action, &old_int);
	List<String> int_args;
	int_args.push_back("-c");
	int_args.push_back("kill -INT $$; exit 7");
	exit_code = -1;
	CHECK(OS::get_singleton()->execute("/bin/sh", int_args, nullptr, &exit_code) == OK);
	CHECK(exit_code != 7);

	// The parent keeps its handlers and none of the guarded signals stays blocked.
	struct sigaction current;
	sigaction(SIGINT, nullptr, &current);
	CHECK(current.sa_handler == _test_noop_signal_handler);
	sigset_t mask;
	pthread_sigmask(SIG_BLOCK, nullptr, &mask);
	CHECK(sigismember(&mask, SIGINT) == 0);
	CHECK(sigismember(&mask, SIGTERM) == 0);
	CHECK(sigismember(&mask, SIGQUIT) == 0);
	CHECK(sigismember(&mask, SIGHUP) == 0);

	sigaction(SIGHUP, &old_hup, nullptr);
	sigaction(SIGINT, &old_int, nullptr);
}
#endif // !WINDOWS_ENABLED

} // namespace TestOS
