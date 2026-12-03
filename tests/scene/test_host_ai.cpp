/**************************************************************************/
/*  test_host_ai.cpp                                                      */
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

#include "tests/test_macros.h"

TEST_FORCE_LINK(test_host_ai)

#ifdef TOOLS_ENABLED
#include "core/io/dir_access.h"
#include "core/io/file_access.h"
#include "core/io/json.h"
#include "core/os/os.h"
#include "editor/iron_ai_provider.h"
#include "tests/test_utils.h"

namespace TestHostAI {

struct EnvironmentOverride {
	String name;
	String previous;
	bool existed;
	EnvironmentOverride(const String &p_name, const String &p_value) :
			name(p_name), previous(OS::get_singleton()->get_environment(p_name)), existed(OS::get_singleton()->has_environment(p_name)) {
		OS::get_singleton()->set_environment(name, p_value);
	}
	~EnvironmentOverride() {
		if (existed) {
			OS::get_singleton()->set_environment(name, previous);
		} else {
			OS::get_singleton()->unset_environment(name);
		}
	}
};

static void write_file(const String &p_path, const String &p_contents) {
	CHECK(DirAccess::make_dir_recursive_absolute(p_path.get_base_dir()) == OK);
	Ref<FileAccess> file = FileAccess::open(p_path, FileAccess::WRITE);
	REQUIRE(file.is_valid());
	file->store_string(p_contents);
}

TEST_CASE("[HostAI] Save, reload and keep a malformed settings file") {
	String root = TestUtils::get_temp_path("host-ai-" + itos(OS::get_singleton()->get_ticks_usec()));
	EnvironmentOverride home("IRON_ENGINE_AI_HOME", root.path_join("settings"));
	CHECK(String(iron_ai_load_settings()["active_provider"]) == "codex");
	CHECK_FALSE(FileAccess::exists(iron_ai_settings_path()));
	Dictionary settings;
	settings["active_provider"] = "cursor";
	Dictionary codex;
	codex["model"] = "codex-model";
	codex["effort"] = "high";
	settings["codex"] = codex;
	CHECK(iron_ai_save_settings(settings) == OK);
	REQUIRE(FileAccess::exists(iron_ai_settings_path()));
	Dictionary reloaded = iron_ai_load_settings();
	CHECK(String(reloaded["active_provider"]) == "cursor");
	CHECK(String(Dictionary(reloaded["codex"])["model"]) == "codex-model");
	CHECK(String(Dictionary(reloaded["codex"])["effort"]) == "high");
	write_file(iron_ai_settings_path(), "[]");
	CHECK(String(iron_ai_load_settings()["active_provider"]) == "codex");
	CHECK(FileAccess::get_file_as_string(iron_ai_settings_path()) == "[]");
}

TEST_CASE("[HostAI] Explicit executable paths fail closed and preserve spaces") {
	String root = TestUtils::get_temp_path("host-ai-path-" + itos(OS::get_singleton()->get_ticks_usec()));
	String executable = root.path_join("agent directory/custom agent");
	write_file(executable, "fixture");
	EnvironmentOverride override_path("IRON_ENGINE_CODEX_CLI", executable);
	CHECK(iron_ai_provider_executable("codex") == executable);
	Dictionary saved;
	saved["path"] = root.path_join("missing executable");
	Dictionary settings;
	settings["codex"] = saved;
	CHECK(iron_ai_provider_executable("codex", settings).is_empty());
	saved["path"] = executable;
	CHECK(iron_ai_provider_executable("codex", settings) == executable);
	OS::get_singleton()->set_environment("IRON_ENGINE_CODEX_CLI", root.path_join("missing override"));
	CHECK(iron_ai_provider_executable("codex").is_empty());
}

TEST_CASE("[HostAI] Task argument boundaries preserve user text") {
	String prompt = "Quotes \" & ; $(not_a_command)\nsecond line";
	for (const String &provider : { String("codex"), String("agy"), String("cursor") }) {
		List<String> args;
		iron_ai_build_task_arguments(provider, "/project with spaces", "/response with spaces.json", prompt, "selected-model", "high", args);
		Vector<String> values;
		for (const String &arg : args) {
			values.push_back(arg);
		}
		CHECK(values.has("/project with spaces"));
		CHECK(values.has("selected-model"));
		CHECK(values[values.size() - 1] == (provider == "agy" ? "--print=" + prompt : prompt));
		if (provider == "codex") {
			CHECK(values.has("read-only"));
			CHECK(values.has("--ephemeral"));
			CHECK(values.has("/response with spaces.json"));
		} else {
			CHECK(values.has(provider == "agy" ? "plan" : "ask"));
		}
	}
}

} // namespace TestHostAI
#endif
