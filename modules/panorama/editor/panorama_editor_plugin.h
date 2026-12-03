/**************************************************************************/
/*  panorama_editor_plugin.h                                              */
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

// Panorama UI: editor integration (preview dock, syntax highlighting, export of layout files).

#include "editor/export/editor_export_plugin.h"
#include "editor/plugins/editor_plugin.h"
#include "scene/gui/box_container.h"

class Button;
class CheckBox;
class EditorFileDialog;
class EditorSyntaxHighlighter;
class ItemList;
class Label;
class LineEdit;
class PanoramaView;
class RichTextLabel;
class SubViewport;
class SubViewportContainer;
class Tree;

// Includes Panorama layouts, their CSS/JS and images in exports. These files are not imported
// resources, so the default "export all resources" mode would otherwise leave them out.
class PanoramaExportPlugin : public EditorExportPlugin {
	GDSOFTCLASS(PanoramaExportPlugin, EditorExportPlugin);

	void _collect(class EditorFileSystemDirectory *p_dir, HashSet<String> &r_files);

protected:
	virtual String get_name() const override { return "Panorama"; }
	virtual void _export_begin(const HashSet<String> &p_features, bool p_debug, const String &p_path, int p_flags) override;
};

// Bottom panel: live preview, panel tree, computed styles, JS console and error list.
class PanoramaEditorDock : public VBoxContainer {
	GDCLASS(PanoramaEditorDock, VBoxContainer);

	LineEdit *path_edit = nullptr;
	Button *open_button = nullptr;
	Button *reload_button = nullptr;
	CheckBox *scripts_check = nullptr;
	SubViewportContainer *preview_container = nullptr;
	SubViewport *preview_viewport = nullptr;
	PanoramaView *preview = nullptr;
	Tree *panel_tree = nullptr;
	Tree *style_tree = nullptr;
	ItemList *error_list = nullptr;
	RichTextLabel *console_output = nullptr;
	LineEdit *console_input = nullptr;
	EditorFileDialog *file_dialog = nullptr;
	Label *status_label = nullptr;
	double style_refresh = 0.0;
	uint64_t selected_uid = 0;
	bool tree_dirty = true;

	void _open_pressed();
	void _file_selected(const String &p_path);
	void _reload_pressed();
	void _scripts_toggled(bool p_enabled);
	void _layout_loaded(const String &p_path);
	void _script_error(const String &p_message, const String &p_file, int p_line);
	void _rebuild_tree();
	void _add_tree_item(struct PanoramaPanelData *p_panel, class TreeItem *p_parent);
	void _panel_selected();
	void _update_styles();
	void _update_errors();
	void _console_submitted(const String &p_text);
	void _error_activated(int p_index);

protected:
	void _notification(int p_what);

public:
	void set_layout(const String &p_path);
	PanoramaEditorDock();
};

class PanoramaEditorPlugin : public EditorPlugin {
	GDCLASS(PanoramaEditorPlugin, EditorPlugin);

	PanoramaEditorDock *dock = nullptr;
	Button *dock_button = nullptr;
	Ref<PanoramaExportPlugin> export_plugin;
	Vector<Ref<EditorSyntaxHighlighter>> highlighters;
	class ConfirmationDialog *install_dialog = nullptr;
	LineEdit *install_dir_edit = nullptr;
	CheckBox *install_overwrite_check = nullptr;

	void _ensure_text_extensions();
	void _install_menu_kit_pressed();
	void _install_menu_kit_confirmed();

protected:
	void _notification(int p_what);

public:
	virtual String get_plugin_name() const override { return "Panorama"; }
	virtual bool handles(Object *p_object) const override;
	virtual void edit(Object *p_object) override;
	virtual void make_visible(bool p_visible) override;

	PanoramaEditorPlugin();
};
