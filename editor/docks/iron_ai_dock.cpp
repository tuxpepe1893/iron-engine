/**************************************************************************/
/* iron_ai_dock.cpp                                                       */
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

#include "iron_ai_dock.h"

#include "core/object/callable_mp.h"
#include "editor/editor_node.h"
#include "editor/iron_ai_dialog.h"
#include "editor/settings/editor_command_palette.h"
#include "editor/themes/editor_scale.h"
#include "scene/gui/box_container.h"
#include "scene/gui/label.h"
#include "scene/gui/tree.h"

IronAITaskDock *IronAITaskDock::singleton = nullptr;

static IronAIDialog *iron_ai_task_from_item(Object *p_item) {
	TreeItem *item = Object::cast_to<TreeItem>(p_item);
	if (!item) {
		return nullptr;
	}
	uint64_t id = item->get_metadata(0);
	for (IronAIDialog *task : IronAIDialog::get_tasks()) {
		if (task->get_task_id() == id) {
			return task;
		}
	}
	return nullptr;
}

void IronAITaskDock::_refresh() {
	observed_revision = IronAIDialog::get_tasks_revision();
	ObjectID selected_id;
	if (TreeItem *selected = tasks->get_selected()) {
		selected_id = ObjectID(uint64_t(selected->get_metadata(0)));
	}
	tasks->clear();
	TreeItem *root = tasks->create_item();
	Vector<IronAIDialog *> current = IronAIDialog::get_tasks();
	for (IronAIDialog *task : current) {
		TreeItem *item = tasks->create_item(root);
		item->set_text(0, task->get_task_name());
		item->set_tooltip_text(0, task->get_task_name() + "\n" + task->get_task_status());
		item->set_text(1, TTR(task->get_task_state()));
		item->set_text_overrun_behavior(1, TextServer::OVERRUN_NO_TRIMMING);
		item->set_tooltip_text(1, task->get_task_status());
		item->set_metadata(0, task->get_task_id());
		item->add_button(1, get_editor_theme_icon(SNAME("Edit")), TASK_BUTTON_OPEN, false, TTR("Show this task's window."));
		if (task->is_task_running()) {
			item->add_button(1, get_editor_theme_icon(SNAME("Stop")), TASK_BUTTON_CANCEL, false, TTR("Cancel this running task."));
		}
		if (task->get_task_id() == uint64_t(selected_id)) {
			item->select(0);
		}
	}
	empty->set_visible(current.is_empty());
	tasks->set_visible(!current.is_empty());
}

void IronAITaskDock::_item_activated() {
	if (IronAIDialog *task = iron_ai_task_from_item(tasks->get_selected())) {
		task->show_task();
	}
}

void IronAITaskDock::_button_clicked(Object *p_item, int p_column, int p_id, MouseButton p_button) {
	if (p_button != MouseButton::LEFT) {
		return;
	}
	IronAIDialog *task = iron_ai_task_from_item(p_item);
	if (!task) {
		return;
	}
	if (p_id == TASK_BUTTON_OPEN) {
		task->show_task();
	} else if (p_id == TASK_BUTTON_CANCEL) {
		task->cancel_task();
	}
}

void IronAITaskDock::_notification(int p_what) {
	if (p_what == NOTIFICATION_PROCESS && observed_revision != IronAIDialog::get_tasks_revision()) {
		_refresh();
	}
}

IronAITaskDock::IronAITaskDock() {
	singleton = this;
	set_name(TTRC("AI"));
	set_icon_name("Edit");
	// Keep the key that saved layouts already use for this dock.
	set_layout_key("AI");
	set_dock_shortcut(ED_SHORTCUT_AND_COMMAND("docks/open_ai", TTRC("Open AI Dock")));
	set_default_slot(EditorDock::DOCK_SLOT_LEFT_UR);

	VBoxContainer *layout = memnew(VBoxContainer);
	add_child(layout);

	empty = memnew(Label);
	empty->set_focus_mode(FOCUS_ACCESSIBILITY);
	empty->set_text(TTRC("No AI tasks yet. Use Edit with AI... on a node or Generate Assets with AI... on a folder to start one."));
	empty->set_custom_minimum_size(Size2(100 * EDSCALE, 0));
	empty->set_horizontal_alignment(HORIZONTAL_ALIGNMENT_CENTER);
	empty->set_vertical_alignment(VERTICAL_ALIGNMENT_CENTER);
	empty->set_autowrap_mode(TextServer::AUTOWRAP_WORD_SMART);
	empty->set_v_size_flags(SIZE_EXPAND_FILL);
	layout->add_child(empty);

	tasks = memnew(Tree);
	tasks->set_name("AITasks");
	tasks->set_accessibility_name(TTRC("AI Tasks"));
	tasks->set_columns(2);
	tasks->set_column_expand(0, true);
	tasks->set_column_clip_content(0, true);
	tasks->set_column_expand(1, false);
	// Reserve the full translated state and its action buttons; task names use the remaining width.
	tasks->set_column_clip_content(1, false);
	tasks->set_h_scroll_enabled(false);
	tasks->set_hide_root(true);
	tasks->set_v_size_flags(SIZE_EXPAND_FILL);
	tasks->connect("item_activated", callable_mp(this, &IronAITaskDock::_item_activated));
	tasks->connect("button_clicked", callable_mp(this, &IronAITaskDock::_button_clicked));
	layout->add_child(tasks);

	set_process(true);
	_refresh();
}

IronAITaskDock::~IronAITaskDock() {
	singleton = nullptr;
}
