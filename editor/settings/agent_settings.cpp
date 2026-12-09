/**************************************************************************/
/*  agent_settings.cpp                                                    */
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

#include "agent_settings.h"

#include "core/io/json.h"
#include "core/object/callable_mp.h"
#include "core/os/os.h"
#include "editor/iron_ai_provider.h"
#include "editor/themes/editor_scale.h"
#include "scene/gui/label.h"
#include "scene/gui/line_edit.h"
#include "scene/gui/option_button.h"
#include "scene/gui/rich_text_label.h"
#include "scene/gui/scroll_container.h"
#include "scene/gui/separator.h"
#include "scene/gui/tree.h"

void AgentSettings::_select_provider() {
	if (loading || !providers->get_selected() || process_id) {
		return;
	}
	provider = providers->get_selected()->get_metadata(0);
	_load_provider();
}

void AgentSettings::_default_provider_selected(int p_index) {
	if (loading || process_id) {
		return;
	}
	static const char *ids[] = { "codex", "agy", "cursor" };
	provider = ids[p_index];
	settings["active_provider"] = provider;
	if (iron_ai_save_settings(settings) != OK) {
		status->set_text(TTR("Could not save AI provider settings."));
	}
	loading = true;
	for (TreeItem *item = providers->get_root()->get_first_child(); item; item = item->get_next()) {
		if (item->get_metadata(0) == provider) {
			item->select(0);
			break;
		}
	}
	loading = false;
	_load_provider();
}

void AgentSettings::_load_provider() {
	loading = true;
	Dictionary saved = settings.get(provider, Dictionary());
	executable = iron_ai_provider_executable(provider, settings);
	heading->set_text(iron_ai_provider_name(provider));
	cli_path->set_text(String(saved.get("path", executable)));
	model->set_text(String(saved.get("model", "")));
	available_models.clear();
	_populate_models();
	_populate_efforts(saved.get("effort", ""));
	notice->set_text(provider == "agy" ? TTR("Uses the host-installed Agy CLI and its existing account. Authenticate from Agy if required.") : TTR("Uses the host-installed CLI and its existing account and configuration."));
	loading = false;
	_set_busy(false);
	if (executable.is_empty()) {
		status->set_text(vformat(TTR("%s was not found. Install it on the host or enter its full path."), iron_ai_provider_name(provider)));
		return;
	}
	status->set_text(vformat(TTR("Found %s."), executable));
	_run("status");
}

void AgentSettings::_populate_efforts(const String &p_selected) {
	effort->clear();
	effort->add_item(TTR("CLI Default"));
	effort->set_item_metadata(0, "");
	if (provider != "cursor") {
		const char *levels[] = { "low", "medium", "high" };
		const char *level_names[] = { TTRC("Low"), TTRC("Medium"), TTRC("High") };
		for (int i = 0; i < 3; i++) {
			effort->add_item(TTR(level_names[i]));
			effort->set_item_metadata(i + 1, levels[i]);
		}
		if (provider == "codex") {
			const char *extra_levels[] = { "xhigh", "max", "ultra" };
			const char *extra_names[] = { TTRC("Extra High"), TTRC("Max"), TTRC("Ultra") };
			for (int i = 0; i < 3; i++) {
				effort->add_item(TTR(extra_names[i]));
				effort->set_item_metadata(effort->get_item_count() - 1, extra_levels[i]);
			}
		}
	}
	int selected = model_picker->get_selected();
	if (provider == "codex" && selected > 0 && selected <= available_models.size()) {
		Dictionary entry = available_models[selected - 1];
		Array supported = entry.get("supportedReasoningEfforts", Array());
		effort->clear();
		effort->add_item(TTR("CLI Default"));
		effort->set_item_metadata(0, "");
		for (int i = 0; i < supported.size(); i++) {
			Dictionary level = supported[i];
			String value = level.get("reasoningEffort", "");
			effort->add_item(value.capitalize());
			effort->set_item_metadata(i + 1, value);
		}
	}
	for (int i = 0; i < effort->get_item_count(); i++) {
		if (effort->get_item_metadata(i) == p_selected) {
			effort->select(i);
			break;
		}
	}
}

void AgentSettings::_save_provider() {
	if (loading) {
		return;
	}
	Dictionary saved = settings.get(provider, Dictionary());
	saved["path"] = cli_path->get_text().strip_edges();
	saved["model"] = model->get_text().strip_edges();
	saved["effort"] = effort->get_selected_metadata();
	settings[provider] = saved;
	if (iron_ai_save_settings(settings) != OK) {
		status->set_text(TTR("Could not save AI provider settings."));
	}
}

void AgentSettings::_path_submitted(const String &p_path) {
	_save_provider();
	executable = iron_ai_provider_executable(provider, settings);
	_load_provider();
}

void AgentSettings::_path_focus_exited() {
	_path_submitted(cli_path->get_text());
}

void AgentSettings::_model_submitted(const String &p_model) {
	_save_provider();
}

void AgentSettings::_model_focus_exited() {
	_model_submitted(model->get_text());
}

void AgentSettings::_populate_models() {
	model_picker->clear();
	model_picker->add_item(TTR("CLI Default"));
	model_picker->set_item_metadata(0, "");
	int selected = 0;
	for (int i = 0; i < available_models.size(); i++) {
		Dictionary entry = available_models[i];
		String id = entry.get("model", "");
		model_picker->add_item(entry.get("displayName", id));
		model_picker->set_item_metadata(i + 1, id);
		if (id == model->get_text()) {
			selected = i + 1;
		}
	}
	model_picker->add_item(TTR("Custom Model..."));
	model_picker->set_item_metadata(model_picker->get_item_count() - 1, Variant());
	if (!model->get_text().is_empty() && selected == 0) {
		selected = model_picker->get_item_count() - 1;
	}
	model_picker->select(selected);
	model->set_visible(selected == model_picker->get_item_count() - 1);
}

void AgentSettings::_model_selected(int p_index) {
	bool custom = p_index == model_picker->get_item_count() - 1;
	model->set_visible(custom);
	if (custom) {
		_populate_efforts(effort->get_selected_metadata());
		model->grab_focus();
		return;
	}
	model->set_text(model_picker->get_item_metadata(p_index));
	// An effort from a different model may not be supported by the new one.
	_populate_efforts("");
	_save_provider();
}

void AgentSettings::_request_models(const Variant &p_cursor) {
	Dictionary params;
	params["limit"] = 100;
	params["includeHidden"] = false;
	params["cursor"] = p_cursor;
	Dictionary request;
	request["id"] = 2;
	request["method"] = "model/list";
	request["params"] = params;
	process_input->store_string(JSON::stringify(request) + "\n");
}

void AgentSettings::_read_model_response() {
	int newline;
	while ((newline = model_response.find('\n')) != -1) {
		String line = String::utf8(reinterpret_cast<const char *>(model_response.ptr()), newline);
		model_response = model_response.slice(newline + 1);
		Variant parsed = JSON::parse_string(line);
		if (parsed.get_type() != Variant::DICTIONARY) {
			continue;
		}
		Dictionary response = parsed;
		if (response.has("error")) {
			_cancel();
			status->set_text(TTR("Could not load models. You can still enter a custom model."));
			return;
		}
		int id = response.get("id", 0);
		if (id == 1) {
			process_input->store_string("{\"method\":\"initialized\"}\n");
			_request_models();
		} else if (id == 2 && response.has("result")) {
			Dictionary result = response["result"];
			Array entries = result.get("data", Array());
			for (int i = 0; i < entries.size(); i++) {
				if (entries[i].get_type() == Variant::DICTIONARY) {
					pending_models.push_back(entries[i]);
				}
			}
			Variant cursor = result.get("nextCursor", Variant());
			if (cursor.get_type() == Variant::STRING && !String(cursor).is_empty()) {
				_request_models(cursor);
			} else {
				models_received = true;
				_interrupt_process();
			}
		}
	}
}

void AgentSettings::_effort_selected(int p_index) {
	_save_provider();
}

void AgentSettings::_set_busy(bool p_busy) {
	providers->set_mouse_filter(p_busy ? Control::MOUSE_FILTER_IGNORE : Control::MOUSE_FILTER_STOP);
	providers->set_focus_mode(p_busy ? Control::FOCUS_NONE : Control::FOCUS_ALL);
	default_provider->set_disabled(p_busy);
	cli_path->set_editable(!p_busy);
	model->set_editable(!p_busy);
	model_picker->set_disabled(p_busy);
	refresh_models->set_disabled(p_busy || executable.is_empty());
	effort->set_disabled(p_busy || provider == "cursor");
	bool available = !executable.is_empty();
	login->set_disabled(p_busy || !available || provider == "agy");
	logout->set_disabled(p_busy || !available || provider == "agy");
	refresh->set_disabled(p_busy || !available);
	cancel->set_visible(p_busy);

	// Say why an action is unavailable instead of leaving disabled controls unexplained.
	const String busy_reason = TTR("Wait for the running CLI operation to finish, or cancel it.");
	const String missing_reason = TTR("Install the CLI on the host or enter its full path first.");
	const String agy_reason = TTR("Agy manages its own account. Sign in from Agy.");
	default_provider->set_tooltip_text(p_busy ? busy_reason : TTR("Choose the host CLI that Edit with AI and Generate Assets with AI use."));
	model_picker->set_tooltip_text(p_busy ? busy_reason : TTR("Choose the model that the host CLI uses."));
	refresh_models->set_tooltip_text(p_busy ? busy_reason : (!available ? missing_reason : TTR("Ask the host CLI for its available models.")));
	effort->set_tooltip_text(p_busy ? busy_reason : (provider == "cursor" ? TTR("Cursor Agent does not support a reasoning effort setting.") : TTR("Choose how much reasoning the model uses.")));
	login->set_tooltip_text(p_busy ? busy_reason : (!available ? missing_reason : (provider == "agy" ? agy_reason : TTR("Sign in with the host CLI."))));
	logout->set_tooltip_text(p_busy ? busy_reason : (!available ? missing_reason : (provider == "agy" ? agy_reason : TTR("Sign out of the host CLI."))));
	refresh->set_tooltip_text(p_busy ? busy_reason : (!available ? missing_reason : TTR("Check whether the host CLI is available and signed in.")));
}

void AgentSettings::_run(const String &p_operation) {
	if (process_id || executable.is_empty()) {
		return;
	}
	operation = p_operation;
	cancel_requested = false;
	output = "";
	model_response.clear();
	models_received = false;
	progress->clear();
	progress->set_visible(operation == "login");
	List<String> args;
	if (operation == "models") {
		pending_models.clear();
		args.push_back(provider == "codex" ? "app-server" : (provider == "cursor" ? "--list-models" : "models"));
	} else {
		iron_ai_build_account_arguments(provider, operation, args);
	}
	// Unlike one-shot account/task commands, app-server needs an open stdin
	// for the initialize handshake and paginated model/list requests.
	Dictionary pipes = operation == "models" && provider == "codex" ? OS::get_singleton()->execute_with_pipe(executable, args, false) : iron_ai_execute_with_pipe(executable, args);
	if (pipes.is_empty()) {
		status->set_text(vformat(TTR("Could not start %s."), iron_ai_provider_name(provider)));
		return;
	}
	process_id = pipes["pid"];
	process_input = pipes["stdio"];
	process_error = pipes["stderr"];
	if (operation == "models" && provider == "codex") {
		process_input->store_string("{\"id\":1,\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"iron_engine\",\"version\":\"1\"},\"capabilities\":{}}}\n");
	}
	started_at = OS::get_singleton()->get_ticks_msec();
	status->set_text(operation == "login" ? TTR("Complete sign-in using the CLI instructions below.") : TTR("Checking the host CLI..."));
	if (operation == "models") {
		status->set_text(TTR("Loading available models..."));
	}
	_set_busy(true);
	set_process(true);
}

void AgentSettings::_close_process() {
	process_input.unref();
	process_error.unref();
	process_id = 0;
	set_process(false);
	_set_busy(false);
}

void AgentSettings::_cancel() {
	if (!process_id || cancel_requested) {
		return;
	}
	cancel_requested = true;
	_interrupt_process();
	cancel->set_disabled(true);
	status->set_text(TTR("Canceling..."));
}

void AgentSettings::_interrupt_process() {
#ifdef UNIX_ENABLED
	// Only signal a child this panel started and that is still alive: is_process_running()
	// reaps an exited child, so a pid that no longer names our provider is never signaled.
	if (process_id > 0 && OS::get_singleton()->is_process_running(process_id)) {
		List<String> args;
		args.push_back("-INT");
		args.push_back(itos(process_id));
		String ignored;
		OS::get_singleton()->execute("/bin/kill", args, &ignored, nullptr, true);
	}
#else
	OS::get_singleton()->kill(process_id);
#endif
}

void AgentSettings::_notification(int p_what) {
	if (p_what == NOTIFICATION_VISIBILITY_CHANGED) {
		if (is_visible_in_tree() && !process_id) {
			settings = iron_ai_load_settings();
			provider = settings.get("active_provider", "codex");
			default_provider->select(provider == "agy" ? 1 : (provider == "cursor" ? 2 : 0));
			loading = true;
			for (TreeItem *item = providers->get_root()->get_first_child(); item; item = item->get_next()) {
				if (item->get_metadata(0) == provider) {
					item->select(0);
					break;
				}
			}
			loading = false;
			_load_provider();
		} else if (!is_visible_in_tree() && process_id) {
			_cancel();
		}
	}
	if (p_what != NOTIFICATION_PROCESS || !process_id) {
		return;
	}
	bool read_budget_exhausted = false;
	for (const Ref<FileAccess> &pipe : { process_input, process_error }) {
		uint8_t buffer[4096];
		for (int read = 0; read < 16; read++) {
			uint64_t count = pipe->get_buffer(buffer, sizeof(buffer));
			if (count == 0) {
				break;
			}
			read_budget_exhausted |= read == 15;
			if (operation == "models" && provider == "codex" && pipe == process_input) {
				int previous_size = model_response.size();
				model_response.resize(previous_size + count);
				memcpy(model_response.ptrw() + previous_size, buffer, count);
			} else {
				output = (output + String::utf8(reinterpret_cast<const char *>(buffer), count)).right(32768);
			}
		}
	}
	if (operation == "models" && provider == "codex") {
		if (model_response.size() > 1048576) {
			_cancel();
			return;
		}
		_read_model_response();
	}
	if (operation == "login") {
		progress->set_text(output);
	}
	if (read_budget_exhausted || OS::get_singleton()->is_process_running(process_id)) {
		if (OS::get_singleton()->get_ticks_msec() - started_at > (operation == "login" ? 900000 : 30000)) {
			_cancel();
			status->set_text(TTR("The host CLI timed out."));
		}
		return;
	}
	int exit_code = OS::get_singleton()->get_process_exit_code(process_id);
	String completed = operation;
	_close_process();
	cancel->set_disabled(false);
	if (cancel_requested) {
		status->set_text(TTR("Operation canceled."));
		return;
	}
	if (completed == "models") {
		if (provider != "codex" && exit_code == 0) {
			for (const String &line : output.split("\n")) {
				String separator = provider == "cursor" ? " - " : "\t";
				int split = line.find(separator);
				if (split <= 0) {
					continue;
				}
				String id = line.substr(0, split).strip_edges();
				if (id.contains(" ")) {
					continue;
				}
				Dictionary entry;
				entry["model"] = id;
				entry["displayName"] = line.substr(split + separator.length()).strip_edges();
				pending_models.push_back(entry);
			}
			models_received = !pending_models.is_empty();
		}
		if (models_received) {
			available_models = pending_models.duplicate();
		}
		String selected_effort = effort->get_selected_metadata();
		_populate_models();
		_populate_efforts(selected_effort);
		status->set_text(models_received ? vformat(TTRN("Loaded %d model.", "Loaded %d models.", available_models.size()), available_models.size()) : TTR("Could not load models. You can still enter a custom model."));
	} else if (completed == "status") {
		if (provider == "agy") {
			status->set_text(exit_code == 0 ? TTR("Host CLI available. Agy manages its own account.") : TTR("Agy CLI is unavailable."));
		} else {
			status->set_text(exit_code == 0 ? TTR("Signed in.") : TTR("Not signed in. Use Log In or authenticate from the host CLI."));
			logout->set_disabled(exit_code != 0);
			logout->set_tooltip_text(exit_code != 0 ? TTR("The host CLI is not signed in.") : TTR("Sign out of the host CLI."));
		}
		if (exit_code == 0 && is_visible_in_tree()) {
			_run("models");
		}
	} else if (exit_code == 0) {
		progress->clear();
		progress->hide();
		_run("status");
	} else {
		status->set_text(TTR("The account operation failed. Check the CLI output and try again."));
	}
}

AgentSettings::AgentSettings() {
	set_name(TTRC("AI"));
	set_process(false);
	settings = iron_ai_load_settings();
	provider = settings.get("active_provider", "codex");

	HBoxContainer *default_row = memnew(HBoxContainer);
	add_child(default_row);
	Label *default_label = memnew(Label(TTR("Default Provider")));
	default_label->set_custom_minimum_size(Size2(170, 0) * EDSCALE);
	default_row->add_child(default_label);
	default_provider = memnew(OptionButton);
	default_provider->set_h_size_flags(SIZE_EXPAND_FILL);
	default_provider->set_accessibility_name(TTRC("Default Provider"));
	default_provider->add_item(TTR("Codex CLI"));
	default_provider->add_item(TTR("Agy CLI"));
	default_provider->add_item(TTR("Cursor Agent"));
	default_provider->select(provider == "agy" ? 1 : (provider == "cursor" ? 2 : 0));
	default_provider->connect("item_selected", callable_mp(this, &AgentSettings::_default_provider_selected));
	default_row->add_child(default_provider);
	add_child(memnew(HSeparator));

	HBoxContainer *content = memnew(HBoxContainer);
	content->set_v_size_flags(SIZE_EXPAND_FILL);
	add_child(content);
	providers = memnew(Tree);
	providers->set_custom_minimum_size(Size2(170, 0) * EDSCALE);
	providers->set_hide_root(true);
	providers->set_accessibility_name(TTR("Host AI providers"));
	content->add_child(providers);
	TreeItem *root = providers->create_item();
	const char *ids[] = { "codex", "agy", "cursor" };
	for (int i = 0; i < 3; i++) {
		TreeItem *item = providers->create_item(root);
		item->set_text(0, iron_ai_provider_name(ids[i]));
		item->set_metadata(0, ids[i]);
		if (provider == ids[i]) {
			item->select(0);
		}
	}
	providers->connect("item_selected", callable_mp(this, &AgentSettings::_select_provider));

	ScrollContainer *scroll = memnew(ScrollContainer);
	scroll->set_h_size_flags(SIZE_EXPAND_FILL);
	scroll->set_horizontal_scroll_mode(ScrollContainer::SCROLL_MODE_DISABLED);
	content->add_child(scroll);
	VBoxContainer *body = memnew(VBoxContainer);
	body->set_h_size_flags(SIZE_EXPAND_FILL);
	scroll->add_child(body);
	heading = memnew(Label(iron_ai_provider_name(provider)));
	heading->set_theme_type_variation("HeaderSmall");
	body->add_child(heading);
	notice = memnew(Label);
	notice->set_autowrap_mode(TextServer::AUTOWRAP_WORD_SMART);
	body->add_child(notice);

	HBoxContainer *path_row = memnew(HBoxContainer);
	body->add_child(path_row);
	Label *path_label = memnew(Label(TTR("CLI Path")));
	path_label->set_custom_minimum_size(Size2(140, 0) * EDSCALE);
	path_row->add_child(path_label);
	cli_path = memnew(LineEdit);
	cli_path->set_h_size_flags(SIZE_EXPAND_FILL);
	cli_path->set_placeholder(TTR("Auto-detect from the host."));
	cli_path->set_accessibility_name(TTRC("CLI Path"));
	cli_path->connect("text_submitted", callable_mp(this, &AgentSettings::_path_submitted));
	cli_path->connect("focus_exited", callable_mp(this, &AgentSettings::_path_focus_exited));
	path_row->add_child(cli_path);

	status = memnew(Label);
	status->set_autowrap_mode(TextServer::AUTOWRAP_WORD_SMART);
	body->add_child(status);
	HBoxContainer *buttons = memnew(HBoxContainer);
	body->add_child(buttons);
	login = memnew(Button(TTR("Log In")));
	login->connect("pressed", callable_mp(this, &AgentSettings::_run).bind("login"));
	buttons->add_child(login);
	logout = memnew(Button(TTR("Log Out")));
	logout->connect("pressed", callable_mp(this, &AgentSettings::_run).bind("logout"));
	buttons->add_child(logout);
	refresh = memnew(Button(TTR("Refresh")));
	refresh->connect("pressed", callable_mp(this, &AgentSettings::_run).bind("status"));
	buttons->add_child(refresh);
	cancel = memnew(Button(TTR("Cancel")));
	cancel->set_tooltip_text(TTR("Stop the running CLI operation."));
	cancel->connect("pressed", callable_mp(this, &AgentSettings::_cancel));
	buttons->add_child(cancel);
	body->add_child(memnew(HSeparator));

	HBoxContainer *model_row = memnew(HBoxContainer);
	body->add_child(model_row);
	Label *model_label = memnew(Label(TTR("Model")));
	model_label->set_custom_minimum_size(Size2(140, 0) * EDSCALE);
	model_row->add_child(model_label);
	model_picker = memnew(OptionButton);
	model_picker->set_h_size_flags(SIZE_EXPAND_FILL);
	model_picker->set_fit_to_longest_item(false);
	model_picker->set_accessibility_name(TTRC("Model"));
	model_picker->set_custom_minimum_size(Size2(150, 0) * EDSCALE);
	model_picker->set_text_overrun_behavior(TextServer::OVERRUN_TRIM_ELLIPSIS);
	model_picker->connect("item_selected", callable_mp(this, &AgentSettings::_model_selected));
	model_row->add_child(model_picker);
	refresh_models = memnew(Button(TTR("Refresh Models")));
	refresh_models->connect("pressed", callable_mp(this, &AgentSettings::_run).bind("models"));
	model_row->add_child(refresh_models);
	model = memnew(LineEdit);
	model->set_h_size_flags(SIZE_EXPAND_FILL);
	model->set_placeholder(TTR("Use the CLI default."));
	model->set_accessibility_name(TTRC("Custom Model"));
	model->connect("text_submitted", callable_mp(this, &AgentSettings::_model_submitted));
	model->connect("focus_exited", callable_mp(this, &AgentSettings::_model_focus_exited));
	body->add_child(model);

	HBoxContainer *effort_row = memnew(HBoxContainer);
	body->add_child(effort_row);
	Label *effort_label = memnew(Label(TTR("Reasoning Effort")));
	effort_label->set_custom_minimum_size(Size2(140, 0) * EDSCALE);
	effort_row->add_child(effort_label);
	effort = memnew(OptionButton);
	effort->set_h_size_flags(SIZE_EXPAND_FILL);
	effort->set_accessibility_name(TTRC("Reasoning Effort"));
	effort->connect("item_selected", callable_mp(this, &AgentSettings::_effort_selected));
	effort_row->add_child(effort);

	Label *hint = memnew(Label(TTR("Iron sends editor requests to the selected host CLI. Empty model and effort fields preserve that CLI's own defaults.")));
	hint->set_autowrap_mode(TextServer::AUTOWRAP_WORD_SMART);
	body->add_child(hint);
	progress = memnew(RichTextLabel);
	progress->set_fit_content(true);
	progress->set_selection_enabled(true);
	progress->set_accessibility_name(TTRC("CLI Output"));
	progress->set_custom_minimum_size(Size2(0, 100) * EDSCALE);
	body->add_child(progress);
	progress->hide();
	_load_provider();
}

AgentSettings::~AgentSettings() {
	if (process_id) {
		_interrupt_process();
	}
}
