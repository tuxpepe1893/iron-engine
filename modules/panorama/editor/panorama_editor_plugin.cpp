/**************************************************************************/
/*  panorama_editor_plugin.cpp                                            */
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

// Panorama UI: editor integration (preview dock, syntax highlighting, export of layout files).
#include "panorama_editor_plugin.h"

#include "../panorama_panel.h"
#include "../panorama_server.h"
#include "../panorama_view.h"
#include "panorama_syntax_highlighters.h"

#include "core/io/file_access.h"
#include "core/object/callable_mp.h"
#include "core/object/class_db.h"
#include "core/string/ustring.h"
#include "core/templates/hash_set.h"
#include "core/variant/variant.h"
#include "editor/editor_interface.h"
#include "editor/editor_node.h"
#include "editor/file_system/editor_file_system.h"
#include "editor/gui/editor_file_dialog.h"
#include "editor/gui/editor_toaster.h"
#include "editor/script/script_editor_plugin.h"
#include "editor/settings/editor_settings.h"
#include "editor/themes/editor_scale.h"
#include "scene/gui/button.h"
#include "scene/gui/check_box.h"
#include "scene/gui/dialogs.h"
#include "scene/gui/item_list.h"
#include "scene/gui/label.h"
#include "scene/gui/line_edit.h"
#include "scene/gui/rich_text_label.h"
#include "scene/gui/split_container.h"
#include "scene/gui/subviewport_container.h"
#include "scene/gui/tree.h"
#include "scene/main/viewport.h"
#include "scene/scene_string_names.h"

// ---------------------------------------------------------------------------
// Export
// ---------------------------------------------------------------------------

static bool _is_panorama_layout(const String &p_path) {
	Ref<FileAccess> f = FileAccess::open(p_path, FileAccess::READ);
	if (f.is_null()) {
		return false;
	}
	// A Panorama XML layout has a <root> element near the top; an HTML layout is a document with <html> or <body>.
	Vector<uint8_t> head = f->get_buffer(MIN<uint64_t>(f->get_length(), uint64_t(4096)));
	String text = String::utf8((const char *)head.ptr(), head.size());
	if (PanoramaLayoutDocument::is_html_path(p_path)) {
		String lower = text.to_lower();
		return lower.contains("<html") || lower.contains("<body") || lower.contains("<!doctype html");
	}
	return text.contains("<root>") || text.contains("<root ");
}

void PanoramaExportPlugin::_collect(EditorFileSystemDirectory *p_dir, HashSet<String> &r_files) {
	if (!p_dir) {
		return;
	}
	for (int i = 0; i < p_dir->get_file_count(); i++) {
		String path = p_dir->get_file_path(i);
		String ext = path.get_extension().to_lower();
		if ((ext == "xml" || ext == "html" || ext == "htm") && _is_panorama_layout(path)) {
			r_files.insert(path);
			for (const String &dep : PanoramaServer::get_singleton()->get_layout_dependencies(path)) {
				r_files.insert(dep);
			}
		} else if (ext == "css" || ext == "js") {
			r_files.insert(path);
		} else if (path == "res://credits.txt" || path == "res://ui/menus/credits.txt") {
			// Read at runtime by PanoramaGameMenu for the credits screen. Text files are skipped by the normal export.
			r_files.insert(path);
		}
	}
	for (int i = 0; i < p_dir->get_subdir_count(); i++) {
		_collect(p_dir->get_subdir(i), r_files);
	}
}

void PanoramaExportPlugin::_export_begin(const HashSet<String> &p_features, bool p_debug, const String &p_path, int p_flags) {
	if (!PanoramaServer::get_singleton() || !EditorFileSystem::get_singleton()) {
		return;
	}
	HashSet<String> files;
	_collect(EditorFileSystem::get_singleton()->get_filesystem(), files);
	for (const String &path : files) {
		// Imported files (images) are exported as resources by the normal export path.
		if (FileAccess::exists(path + ".import")) {
			continue;
		}
		Vector<uint8_t> bytes = FileAccess::get_file_as_bytes(path);
		if (!bytes.is_empty() || FileAccess::exists(path)) {
			add_file(path, bytes, false);
		}
	}
}

// ---------------------------------------------------------------------------
// Dock
// ---------------------------------------------------------------------------

void PanoramaEditorDock::set_layout(const String &p_path) {
	if (p_path.is_empty()) {
		return;
	}
	path_edit->set_text(p_path);
	console_output->clear();
	preview->clear_errors();
	preview->load_layout(p_path);
	tree_dirty = true;
	_update_errors();
}

void PanoramaEditorDock::_open_pressed() {
	file_dialog->popup_file_dialog();
}

void PanoramaEditorDock::_file_selected(const String &p_path) {
	set_layout(p_path);
}

void PanoramaEditorDock::_reload_pressed() {
	if (!path_edit->get_text().is_empty()) {
		set_layout(path_edit->get_text());
	}
}

void PanoramaEditorDock::_scripts_toggled(bool p_enabled) {
	preview->set_run_scripts_in_editor(p_enabled);
	_reload_pressed();
}

void PanoramaEditorDock::_layout_loaded(const String &p_path) {
	tree_dirty = true;
	status_label->set_text(vformat(TTR("Loaded %s"), p_path.get_file()));
	_update_errors();
}

void PanoramaEditorDock::_script_error(const String &p_message, const String &p_file, int p_line) {
	console_output->push_color(get_theme_color(SNAME("error_color"), SNAME("Editor")));
	console_output->add_text(vformat("%s:%d: %s\n", p_file, p_line, p_message));
	console_output->pop();
	_update_errors();
}

void PanoramaEditorDock::_add_tree_item(PanoramaPanelData *p_panel, TreeItem *p_parent) {
	TreeItem *item = panel_tree->create_item(p_parent);
	String label = p_panel->type;
	if (!p_panel->id.is_empty()) {
		label += " #" + p_panel->id;
	}
	for (const StringName &c : p_panel->classes) {
		label += " ." + String(c);
	}
	item->set_text(0, label);
	item->set_metadata(0, int64_t(p_panel->uid));
	if (!p_panel->is_effectively_visible() || p_panel->internal) {
		item->set_custom_color(0, get_theme_color(SNAME("font_disabled_color"), SNAME("Editor")));
	}
	if (p_panel->uid == selected_uid) {
		item->select(0);
	}
	for (PanoramaPanelData *c : p_panel->children) {
		_add_tree_item(c, item);
	}
}

void PanoramaEditorDock::_rebuild_tree() {
	tree_dirty = false;
	preview->ensure_updated();
	panel_tree->clear();
	if (preview->get_root_data()) {
		_add_tree_item(preview->get_root_data(), nullptr);
	}
	_update_styles();
}

void PanoramaEditorDock::_panel_selected() {
	TreeItem *item = panel_tree->get_selected();
	selected_uid = item ? uint64_t(int64_t(item->get_metadata(0))) : 0;
	_update_styles();
}

void PanoramaEditorDock::_update_styles() {
	style_tree->clear();
	TreeItem *root = style_tree->create_item();
	PanoramaPanelData *p = preview->get_panel_data(selected_uid);
	if (!p) {
		return;
	}
	Ref<PanoramaPanel> handle = preview->make_handle(p);
	Rect2 rect = handle->get_rect();
	TreeItem *rect_item = style_tree->create_item(root);
	rect_item->set_text(0, "(rect)");
	rect_item->set_text(1, vformat("%d, %d  %d x %d", rect.position.x, rect.position.y, rect.size.x, rect.size.y));
	Dictionary style = handle->get_computed_style();
	Array keys = style.keys();
	keys.sort();
	for (int i = 0; i < keys.size(); i++) {
		TreeItem *item = style_tree->create_item(root);
		item->set_text(0, keys[i]);
		item->set_text(1, String(style[keys[i]]));
	}
}

void PanoramaEditorDock::_update_errors() {
	error_list->clear();
	Array errors = preview->get_errors();
	for (int i = 0; i < errors.size(); i++) {
		Dictionary e = errors[i];
		bool warning = e.get("warning", false);
		String text = vformat("%s %s:%d: %s", warning ? "W" : "E", String(e.get("file", "")), int(e.get("line", 0)), String(e.get("message", "")));
		int idx = error_list->add_item(text);
		error_list->set_item_metadata(idx, e);
		error_list->set_item_custom_fg_color(idx, get_theme_color(warning ? SNAME("warning_color") : SNAME("error_color"), SNAME("Editor")));
	}
}

void PanoramaEditorDock::_error_activated(int p_index) {
	Dictionary e = error_list->get_item_metadata(p_index);
	String file = e.get("file", String());
	if (file.is_empty() || !FileAccess::exists(file)) {
		return;
	}
	Ref<Resource> res = ScriptEditor::get_singleton()->open_file(file);
	if (res.is_valid()) {
		ScriptEditor::get_singleton()->edit(res, MAX(int(e.get("line", 1)) - 1, 0), 0);
		EditorInterface::get_singleton()->set_main_screen_editor("Script");
	}
}

void PanoramaEditorDock::_console_submitted(const String &p_text) {
	if (p_text.strip_edges().is_empty()) {
		return;
	}
	console_input->clear();
	console_output->add_text("> " + p_text + "\n");
	if (!preview->should_run_scripts()) {
		console_output->add_text(TTR("Enable \"Run Scripts\" to evaluate JavaScript in the preview.") + "\n");
		return;
	}
	int before = preview->get_errors().size();
	Variant r = preview->run_script(p_text);
	if (preview->get_errors().size() == before) {
		console_output->add_text(r.get_type() == Variant::NIL ? String("undefined\n") : String(r) + "\n");
	}
	tree_dirty = true;
}

void PanoramaEditorDock::_notification(int p_what) {
	switch (p_what) {
		case NOTIFICATION_READY: {
			set_process(true);
		} break;
		case NOTIFICATION_PROCESS: {
			if (!is_visible_in_tree()) {
				return;
			}
			if (tree_dirty) {
				_rebuild_tree();
			}
			// Hover, transitions and scripts change computed styles; refresh twice a second.
			style_refresh += get_process_delta_time();
			if (style_refresh > 0.5) {
				style_refresh = 0.0;
				if (!preview->get_panel_data(selected_uid)) {
					tree_dirty = true;
				} else {
					_update_styles();
				}
			}
		} break;
	}
}

PanoramaEditorDock::PanoramaEditorDock() {
	set_name("Panorama");
	set_custom_minimum_size(Size2(0, 260) * EDSCALE);

	HBoxContainer *toolbar = memnew(HBoxContainer);
	add_child(toolbar);
	Label *label = memnew(Label(TTR("Layout:")));
	toolbar->add_child(label);
	path_edit = memnew(LineEdit);
	path_edit->set_h_size_flags(SIZE_EXPAND_FILL);
	path_edit->set_placeholder("res://ui/layout.html");
	path_edit->connect(SceneStringName(text_submitted), callable_mp(this, &PanoramaEditorDock::set_layout));
	toolbar->add_child(path_edit);
	open_button = memnew(Button(TTR("Open...")));
	open_button->connect(SceneStringName(pressed), callable_mp(this, &PanoramaEditorDock::_open_pressed));
	toolbar->add_child(open_button);
	reload_button = memnew(Button(TTR("Reload")));
	reload_button->connect(SceneStringName(pressed), callable_mp(this, &PanoramaEditorDock::_reload_pressed));
	toolbar->add_child(reload_button);
	scripts_check = memnew(CheckBox(TTR("Run Scripts")));
	scripts_check->set_pressed(true);
	scripts_check->connect(SceneStringName(toggled), callable_mp(this, &PanoramaEditorDock::_scripts_toggled));
	toolbar->add_child(scripts_check);
	status_label = memnew(Label);
	toolbar->add_child(status_label);

	HSplitContainer *split = memnew(HSplitContainer);
	split->set_v_size_flags(SIZE_EXPAND_FILL);
	add_child(split);

	preview_container = memnew(SubViewportContainer);
	preview_container->set_stretch(true);
	preview_container->set_h_size_flags(SIZE_EXPAND_FILL);
	preview_container->set_stretch_ratio(2.0);
	preview_container->set_custom_minimum_size(Size2(320, 180) * EDSCALE);
	split->add_child(preview_container);
	preview_viewport = memnew(SubViewport);
	preview_viewport->set_transparent_background(false);
	preview_viewport->set_update_mode(SubViewport::UPDATE_WHEN_VISIBLE);
	preview_viewport->set_handle_input_locally(true);
	preview_container->add_child(preview_viewport);
	preview = memnew(PanoramaView);
	preview->set_run_scripts_in_editor(true);
	preview->set_hot_reload(true);
	preview->connect("layout_loaded", callable_mp(this, &PanoramaEditorDock::_layout_loaded));
	preview->connect("script_error", callable_mp(this, &PanoramaEditorDock::_script_error));
	preview_viewport->add_child(preview);

	HSplitContainer *inspect_split = memnew(HSplitContainer);
	inspect_split->set_h_size_flags(SIZE_EXPAND_FILL);
	split->add_child(inspect_split);

	panel_tree = memnew(Tree);
	panel_tree->set_h_size_flags(SIZE_EXPAND_FILL);
	panel_tree->connect("item_selected", callable_mp(this, &PanoramaEditorDock::_panel_selected));
	inspect_split->add_child(panel_tree);

	VBoxContainer *right = memnew(VBoxContainer);
	right->set_h_size_flags(SIZE_EXPAND_FILL);
	inspect_split->add_child(right);
	style_tree = memnew(Tree);
	style_tree->set_columns(2);
	style_tree->set_hide_root(true);
	style_tree->set_v_size_flags(SIZE_EXPAND_FILL);
	right->add_child(style_tree);
	error_list = memnew(ItemList);
	error_list->set_custom_minimum_size(Size2(0, 60) * EDSCALE);
	error_list->connect("item_activated", callable_mp(this, &PanoramaEditorDock::_error_activated));
	right->add_child(error_list);

	console_output = memnew(RichTextLabel);
	console_output->set_custom_minimum_size(Size2(0, 60) * EDSCALE);
	console_output->set_scroll_follow(true);
	console_output->set_selection_enabled(true);
	add_child(console_output);
	console_input = memnew(LineEdit);
	console_input->set_placeholder(TTR("JavaScript (runs in the preview's root context)"));
	console_input->connect(SceneStringName(text_submitted), callable_mp(this, &PanoramaEditorDock::_console_submitted));
	add_child(console_input);

	file_dialog = memnew(EditorFileDialog);
	file_dialog->set_file_mode(EditorFileDialog::FILE_MODE_OPEN_FILE);
	file_dialog->add_filter("*.html,*.htm,*.xml", TTR("Panorama Layout"));
	file_dialog->connect("file_selected", callable_mp(this, &PanoramaEditorDock::_file_selected));
	add_child(file_dialog);
}

// ---------------------------------------------------------------------------
// Plugin
// ---------------------------------------------------------------------------

bool PanoramaEditorPlugin::handles(Object *p_object) const {
	return Object::cast_to<PanoramaView>(p_object) != nullptr;
}

void PanoramaEditorPlugin::edit(Object *p_object) {
	PanoramaView *view = Object::cast_to<PanoramaView>(p_object);
	if (view && !view->get_layout().is_empty()) {
		dock->set_layout(view->get_layout());
	}
}

void PanoramaEditorPlugin::make_visible(bool p_visible) {
	if (p_visible) {
		make_bottom_panel_item_visible(dock);
	}
}

void PanoramaEditorPlugin::_ensure_text_extensions() {
	// Let the FileSystem dock and script editor open layout CSS and JavaScript files.
	String exts = EDITOR_GET("docks/filesystem/textfile_extensions");
	PackedStringArray list = exts.split(",", false);
	bool changed = false;
	for (const char *ext : { "xml", "html", "htm", "css", "js" }) {
		if (!list.has(ext)) {
			list.push_back(ext);
			changed = true;
		}
	}
	if (changed) {
		EditorSettings::get_singleton()->set_setting("docks/filesystem/textfile_extensions", String(",").join(list));
	}
}

void PanoramaEditorPlugin::_notification(int p_what) {
	switch (p_what) {
		case NOTIFICATION_ENTER_TREE: {
			_ensure_text_extensions();
			if (ScriptEditor::get_singleton()) {
				highlighters.push_back(memnew(EditorPanoramaCSSSyntaxHighlighter));
				highlighters.push_back(memnew(EditorPanoramaJSSyntaxHighlighter));
				highlighters.push_back(memnew(EditorPanoramaXMLSyntaxHighlighter));
				for (const Ref<EditorSyntaxHighlighter> &h : highlighters) {
					ScriptEditor::get_singleton()->register_syntax_highlighter(h);
				}
			}
			export_plugin.instantiate();
			add_export_plugin(export_plugin);
			add_tool_menu_item(TTR("Install Panorama Menu Kit..."), callable_mp(this, &PanoramaEditorPlugin::_install_menu_kit_pressed));
		} break;
		case NOTIFICATION_EXIT_TREE: {
			if (ScriptEditor::get_singleton()) {
				for (const Ref<EditorSyntaxHighlighter> &h : highlighters) {
					ScriptEditor::get_singleton()->unregister_syntax_highlighter(h);
				}
			}
			highlighters.clear();
			remove_tool_menu_item(TTR("Install Panorama Menu Kit..."));
			if (export_plugin.is_valid()) {
				remove_export_plugin(export_plugin);
				export_plugin.unref();
			}
		} break;
	}
}

void PanoramaEditorPlugin::_install_menu_kit_pressed() {
	if (!install_dialog) {
		install_dialog = memnew(ConfirmationDialog);
		install_dialog->set_title(TTR("Install Panorama Menu Kit"));
		install_dialog->set_ok_button_text(TTR("Install"));
		VBoxContainer *box = memnew(VBoxContainer);
		install_dialog->add_child(box);
		Label *info = memnew(Label(TTR("Copies the HTML, CSS and JavaScript of the game menus (main menu, pause menu, settings, loading, credits) into your project so you can edit them. PanoramaGameMenu uses the project's copy of a file when it exists.")));
		info->set_autowrap_mode(TextServer::AUTOWRAP_WORD_SMART);
		info->set_custom_minimum_size(Size2(480, 0) * EDSCALE);
		box->add_child(info);
		install_dir_edit = memnew(LineEdit);
		install_dir_edit->set_text("res://ui/menus");
		box->add_child(install_dir_edit);
		install_overwrite_check = memnew(CheckBox(TTR("Overwrite existing files")));
		box->add_child(install_overwrite_check);
		install_dialog->connect(SceneStringName(confirmed), callable_mp(this, &PanoramaEditorPlugin::_install_menu_kit_confirmed));
		EditorNode::get_singleton()->get_gui_base()->add_child(install_dialog);
	}
	install_dialog->popup_centered();
}

void PanoramaEditorPlugin::_install_menu_kit_confirmed() {
	if (!PanoramaServer::get_singleton()) {
		return;
	}
	String dir = install_dir_edit->get_text().strip_edges();
	Error err = PanoramaServer::get_singleton()->install_menu_kit(dir, install_overwrite_check->is_pressed());
	if (err == OK) {
		if (EditorFileSystem::get_singleton()) {
			EditorFileSystem::get_singleton()->scan();
		}
		EditorToaster::get_singleton()->popup_str(vformat(TTR("Panorama menu kit installed in %s."), dir));
	} else {
		EditorToaster::get_singleton()->popup_str(vformat(TTR("Could not install the Panorama menu kit in %s."), dir), EditorToaster::SEVERITY_ERROR);
	}
}

PanoramaEditorPlugin::PanoramaEditorPlugin() {
	dock = memnew(PanoramaEditorDock);
	dock_button = add_control_to_bottom_panel(dock, TTR("Panorama"));
}
