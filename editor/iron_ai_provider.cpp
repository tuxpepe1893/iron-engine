/**************************************************************************/
/* iron_ai_provider.cpp                                                   */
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

#include "iron_ai_provider.h"

#include "core/io/dir_access.h"
#include "core/io/file_access.h"
#include "core/io/json.h"
#include "core/os/os.h"

static String provider_binary(const String &p_provider) {
	if (p_provider == "agy") {
		return "agy";
	}
	if (p_provider == "cursor") {
		return "cursor-agent";
	}
	return "codex";
}

// Compatibility: the earlier Zen builds read ZEN_ENGINE_* environment variables; they are honoured when the
// IRON_ENGINE_* variable of the same name is not set.
static String get_iron_environment(const String &p_name) {
	String value = OS::get_singleton()->get_environment(p_name);
	if (value.is_empty() && p_name.begins_with("IRON_")) {
		value = OS::get_singleton()->get_environment("ZEN_" + p_name.trim_prefix("IRON_"));
	}
	return value;
}

static String provider_override(const String &p_provider) {
	if (p_provider == "agy") {
		return "IRON_ENGINE_AGY_CLI";
	}
	if (p_provider == "cursor") {
		return "IRON_ENGINE_CURSOR_AGENT";
	}
	return "IRON_ENGINE_CODEX_CLI";
}

String iron_ai_settings_path() {
	String home = get_iron_environment("IRON_ENGINE_AI_HOME");
	if (home.is_empty()) {
		home = OS::get_singleton()->get_config_path().path_join("Iron Engine/ai");
	}
	return home.path_join("providers.json");
}

// Compatibility: location of the provider settings written by the earlier Zen builds (empty when the
// folder is chosen through the environment).
static String zen_ai_settings_path() {
	if (!get_iron_environment("IRON_ENGINE_AI_HOME").is_empty()) {
		return String();
	}
	return OS::get_singleton()->get_config_path().path_join("Zen Engine/ai").path_join("providers.json");
}

Dictionary iron_ai_load_settings() {
	String path = iron_ai_settings_path();
	Dictionary settings;
	settings["active_provider"] = "codex";
	if (!FileAccess::exists(path) && !zen_ai_settings_path().is_empty() && FileAccess::exists(zen_ai_settings_path())) {
		path = zen_ai_settings_path();
	}
	if (FileAccess::exists(path)) {
		Variant parsed = JSON::parse_string(FileAccess::get_file_as_string(path));
		if (parsed.get_type() == Variant::DICTIONARY) {
			return parsed;
		}
		// A malformed file is left untouched; the defaults are used until settings are saved again.
	}
	return settings;
}

Error iron_ai_save_settings(const Dictionary &p_settings) {
	String path = iron_ai_settings_path();
	String temporary = path + "." + itos(OS::get_singleton()->get_process_id()) + ".tmp";
	Error error = DirAccess::make_dir_recursive_absolute(path.get_base_dir());
	if (error != OK) {
		return error;
	}
	Ref<FileAccess> file = FileAccess::open(temporary, FileAccess::WRITE, &error);
	if (file.is_null()) {
		return error;
	}
	file->store_string(JSON::stringify(p_settings, "\t"));
	file->flush();
	error = file->get_error();
	file.unref();
	if (error == OK) {
		error = DirAccess::rename_absolute(temporary, path);
	}
	if (error != OK) {
		DirAccess::remove_absolute(temporary);
	}
	return error;
}

String iron_ai_provider_executable(const String &p_provider, const Dictionary &p_settings) {
	Dictionary saved = p_settings.get(p_provider, Dictionary());
	String configured = String(saved.get("path", "")).strip_edges();
	if (!configured.is_empty()) {
		return FileAccess::exists(configured) ? configured.simplify_path() : String();
	}
	String overridden = get_iron_environment(provider_override(p_provider));
	if (!overridden.is_empty()) {
		return FileAccess::exists(overridden) ? overridden.simplify_path() : String();
	}
	String binary = provider_binary(p_provider);
#ifdef WINDOWS_ENABLED
	binary += ".exe";
	PackedStringArray search = OS::get_singleton()->get_environment("PATH").split(";", false);
	String home = OS::get_singleton()->get_environment("USERPROFILE");
#else
	PackedStringArray search = OS::get_singleton()->get_environment("PATH").split(":", false);
	String home = OS::get_singleton()->get_environment("HOME");
#endif
	search.push_back(home.path_join(".local/bin"));
#ifdef MACOS_ENABLED
	search.push_back("/opt/homebrew/bin");
#endif
#ifdef UNIX_ENABLED
	search.push_back("/usr/local/bin");
	search.push_back("/usr/bin");
#endif
	for (const String &directory : search) {
		String candidate = directory.path_join(binary).simplify_path();
		if (FileAccess::exists(candidate)) {
			return candidate;
		}
	}
	return String();
}

String iron_ai_provider_name(const String &p_provider) {
	if (p_provider == "agy") {
		return "Agy CLI";
	}
	if (p_provider == "cursor") {
		return "Cursor Agent";
	}
	return "Codex CLI";
}

void iron_ai_build_account_arguments(const String &p_provider, const String &p_operation, List<String> &r_args) {
	if (p_provider == "codex") {
		if (p_operation == "login") {
			r_args.push_back("login");
			r_args.push_back("--device-auth");
		} else if (p_operation == "logout") {
			r_args.push_back("logout");
		} else {
			r_args.push_back("login");
			r_args.push_back("status");
		}
	} else if (p_provider == "cursor") {
		r_args.push_back(p_operation == "status" ? "status" : p_operation);
	} else {
		r_args.push_back("--version");
	}
}

void iron_ai_build_task_arguments(const String &p_provider, const String &p_project_path, const String &p_response_path, const String &p_instruction, const String &p_model, const String &p_effort, List<String> &r_args) {
	if (p_provider == "agy") {
		r_args.push_back("--mode");
		r_args.push_back("plan");
		r_args.push_back("--sandbox");
		r_args.push_back("--output-format");
		r_args.push_back("text");
		r_args.push_back("--add-dir");
		r_args.push_back(p_project_path);
		if (!p_model.is_empty()) {
			r_args.push_back("--model");
			r_args.push_back(p_model);
		}
		if (!p_effort.is_empty()) {
			r_args.push_back("--effort");
			r_args.push_back(p_effort);
		}
		// Agy's optional --print value consumes the next option when it is passed
		// separately. Attach the prompt so every preceding option is preserved.
		r_args.push_back("--print=" + p_instruction);
		return;
	}
	if (p_provider == "cursor") {
		r_args.push_back("--print");
		r_args.push_back("--output-format");
		r_args.push_back("text");
		r_args.push_back("--mode");
		r_args.push_back("ask");
		r_args.push_back("--sandbox");
		r_args.push_back("enabled");
		r_args.push_back("--trust");
		r_args.push_back("--workspace");
		r_args.push_back(p_project_path);
		if (!p_model.is_empty()) {
			r_args.push_back("--model");
			r_args.push_back(p_model);
		}
		r_args.push_back(p_instruction);
		return;
	}
	r_args.push_back("exec");
	r_args.push_back("--sandbox");
	r_args.push_back("read-only");
	r_args.push_back("--skip-git-repo-check");
	r_args.push_back("--ephemeral");
	r_args.push_back("--cd");
	r_args.push_back(p_project_path);
	if (!p_model.is_empty()) {
		r_args.push_back("--model");
		r_args.push_back(p_model);
	}
	if (!p_effort.is_empty()) {
		r_args.push_back("--config");
		r_args.push_back("model_reasoning_effort=\"" + p_effort + "\"");
	}
	r_args.push_back("--output-last-message");
	r_args.push_back(p_response_path);
	r_args.push_back(p_instruction);
}

Dictionary iron_ai_execute_with_pipe(const String &p_executable, const List<String> &p_args) {
#ifdef UNIX_ENABLED
	// execute_with_pipe() exposes a writable stdin pipe. These CLIs otherwise
	// wait for EOF even when the complete prompt is already an argument.
	List<String> shell_args;
	shell_args.push_back("-c");
	shell_args.push_back("exec \"$@\" </dev/null");
	shell_args.push_back("iron-ai-provider");
	shell_args.push_back(p_executable);
	for (const String &argument : p_args) {
		shell_args.push_back(argument);
	}
	return OS::get_singleton()->execute_with_pipe("/bin/sh", shell_args, false);
#else
	return OS::get_singleton()->execute_with_pipe(p_executable, p_args, false);
#endif
}
