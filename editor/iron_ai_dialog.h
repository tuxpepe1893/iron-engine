/**************************************************************************/
/* iron_ai_dialog.h                                                       */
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

#ifndef IRON_AI_DIALOG_H
#define IRON_AI_DIALOG_H

#include "core/io/file_access.h"
#include "scene/gui/dialogs.h"
#include "scene/gui/text_edit.h"

class IronAIDialog : public AcceptDialog {
	GDCLASS(IronAIDialog, AcceptDialog);

	static Vector<ObjectID> task_instances;
	static uint64_t next_task_id;
	static uint64_t tasks_revision;

	struct Target {
		ObjectID id;
		Ref<Resource> resource;
		Ref<Script> script;
		String script_path;
		String script_source;
		String script_file_source;
		Dictionary properties;
		Dictionary references;
		bool script_editable = false;
		bool script_file_exists = false;
		bool script_source_captured = false;
	};
	struct Change {
		int target;
		StringName property;
		Variant value;
	};
	struct ScriptChange {
		int target;
		String path;
		String source;
		String previous_source;
		Ref<Script> script;
		bool create = false;
	};
	Vector<Target> targets;
	Vector<Change> changes;
	Vector<ScriptChange> script_changes;
	Array assets;
	String context;
	String folder;
	String response_path;
	Vector<uint8_t> process_output;
	Vector<uint8_t> process_error_output;
	String provider;
	String result_text;
	String task_name;
	String task_state = "Ready";
	Ref<FileAccess> process_io;
	Ref<FileAccess> process_error;
	uint64_t task_id = 0;
	int64_t pid = 0;
	uint64_t started = 0;
	uint64_t canceled_at = 0;
	ObjectID scene_id;
	bool generating_assets = false;
	bool timed_out = false;
	TextEdit *prompt = nullptr;
	TextEdit *details = nullptr;
	Label *status = nullptr;
	Button *edit = nullptr;
	Button *cancel = nullptr;
	void _capture(Object *p_object, int p_depth, Array &r_context);
	void _generate();
	void _apply();
	void _cancel();
	void _finish();
	bool _validate(const Dictionary &p_response, String &r_error);
	bool _set_script_source(const Ref<Script> &p_script, const String &p_path, const String &p_source);
	bool _set_created_script(Object *p_object, const Ref<Script> &p_script, const Ref<Script> &p_previous_script, const String &p_path, const String &p_source, bool p_present);
	void _busy(bool p_busy);
	void _set_status(const String &p_text, const String &p_state = String());
	static IronAIDialog *_create_dialog();

protected:
	static void _bind_methods();
	void _notification(int p_what);

public:
	static void edit_objects(const Array &p_objects);
	static void generate_assets(const String &p_path);
	static void object_menu(Object *p_object, const Vector2 &p_position);
	static Vector<IronAIDialog *> get_tasks();
	static uint64_t get_tasks_revision() { return tasks_revision; }

	uint64_t get_task_id() const { return task_id; }
	String get_task_name() const { return task_name; }
	String get_task_state() const { return task_state; }
	String get_task_status() const;
	bool is_task_running() const { return pid != 0; }
	void show_task();
	void cancel_task();

	IronAIDialog();
	~IronAIDialog();
};
#endif
