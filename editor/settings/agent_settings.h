/**************************************************************************/
/*  agent_settings.h                                                      */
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

#pragma once

#include "core/io/file_access.h"
#include "scene/gui/box_container.h"

class Button;
class Label;
class LineEdit;
class OptionButton;
class RichTextLabel;
class Tree;

class AgentSettings : public VBoxContainer {
	GDCLASS(AgentSettings, VBoxContainer);

	Tree *providers = nullptr;
	Label *heading = nullptr;
	Label *status = nullptr;
	Label *notice = nullptr;
	LineEdit *cli_path = nullptr;
	LineEdit *model = nullptr;
	OptionButton *model_picker = nullptr;
	Button *refresh_models = nullptr;
	Array available_models;
	Array pending_models;
	Vector<uint8_t> model_response;
	bool models_received = false;
	OptionButton *effort = nullptr;
	OptionButton *default_provider = nullptr;
	Button *login = nullptr;
	Button *logout = nullptr;
	Button *refresh = nullptr;
	Button *cancel = nullptr;
	RichTextLabel *progress = nullptr;
	Dictionary settings;
	String provider = "codex";
	String executable;
	String operation;
	String output;
	Ref<FileAccess> process_input;
	Ref<FileAccess> process_error;
	int64_t process_id = 0;
	uint64_t started_at = 0;
	bool loading = false;
	bool cancel_requested = false;

	void _select_provider();
	void _default_provider_selected(int p_index);
	void _load_provider();
	void _save_provider();
	void _path_submitted(const String &p_path);
	void _path_focus_exited();
	void _model_submitted(const String &p_model);
	void _model_focus_exited();
	void _model_selected(int p_index);
	void _populate_models();
	void _populate_efforts(const String &p_selected);
	void _read_model_response();
	void _request_models(const Variant &p_cursor = Variant());
	void _effort_selected(int p_index);
	void _run(const String &p_operation);
	void _cancel();
	void _interrupt_process();
	void _set_busy(bool p_busy);
	void _close_process();

protected:
	void _notification(int p_what);

public:
	AgentSettings();
	~AgentSettings();
};
