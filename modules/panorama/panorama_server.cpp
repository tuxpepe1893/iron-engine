/**************************************************************************/
/*  panorama_server.cpp                                                   */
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

// Panorama UI: PanoramaServer engine singleton (validation, introspection, view registry).
#include "panorama_server.h"

#include "panorama_menu_settings.h"
#include "panorama_script.h"
#include "panorama_style.h"
#include "panorama_view.h"

#include "core/config/engine.h"
#include "core/config/project_settings.h"
#include "core/io/dir_access.h"
#include "core/io/file_access.h"
#include "core/object/callable_mp.h"
#include "core/object/message_queue.h"
#include "core/object/object.h"
#include "core/variant/variant.h"
#include "scene/main/scene_tree.h"
#include "scene/main/window.h"

PanoramaServer *PanoramaServer::singleton = nullptr;

PanoramaServer::PanoramaServer() {
	singleton = this;
}

PanoramaServer::~PanoramaServer() {
	if (singleton == this) {
		singleton = nullptr;
	}
}

void PanoramaServer::register_view(PanoramaView *p_view) {
	ObjectID id = p_view->get_instance_id();
	for (const ObjectID &v : views) {
		if (v == id) {
			return;
		}
	}
	views.push_back(id);
}

void PanoramaServer::unregister_view(PanoramaView *p_view) {
	views.erase(p_view->get_instance_id());
}

LocalVector<PanoramaView *> PanoramaServer::get_view_list() const {
	LocalVector<PanoramaView *> r;
	for (const ObjectID &id : views) {
		PanoramaView *v = ObjectDB::get_instance<PanoramaView>(id);
		if (v) {
			r.push_back(v);
		}
	}
	return r;
}

static void _add_diagnostics(const PanoramaDiagnostics &p_diagnostics, Array &r_errors, Array &r_warnings) {
	for (const PanoramaDiagnostic &d : p_diagnostics) {
		(d.warning ? r_warnings : r_errors).push_back(d.to_dict());
	}
}

static void _add_file(Array &r_files, const String &p_path) {
	if (!r_files.has(p_path)) {
		r_files.push_back(p_path);
	}
}

static void _collect_node_dependencies(const PanoramaXMLNode &p_node, const String &p_layout, Vector<String> &r_frames, Vector<String> &r_images) {
	if (p_node.has_attribute("src")) {
		String src = panorama_resolve_path(p_node.get_attribute("src"), p_layout);
		if (p_node.tag == "Frame") {
			r_frames.push_back(src);
		} else {
			r_images.push_back(src);
		}
	}
	for (const PanoramaXMLNode &c : p_node.children) {
		_collect_node_dependencies(c, p_layout, r_frames, r_images);
	}
}

static void _validate_script(const String &p_source, const String &p_file, int p_first_line, Array &r_errors, Array &r_warnings) {
	PanoramaDiagnostics diagnostics;
	PanoramaScriptHost::compile_check(p_source, p_file, p_first_line, diagnostics);
	_add_diagnostics(diagnostics, r_errors, r_warnings);
}

static void _validate_event_attributes(const PanoramaXMLNode &p_node, const String &p_layout, Array &r_errors, Array &r_warnings) {
	for (const Pair<String, String> &a : p_node.attributes) {
		if (a.first.begins_with("on") && !a.second.strip_edges().is_empty()) {
			PanoramaDiagnostics diagnostics;
			PanoramaScriptHost::compile_check(a.second, p_layout, 1, diagnostics);
			for (PanoramaDiagnostic &d : diagnostics) {
				d.file = p_layout;
				d.line = p_node.line;
				d.message = vformat("in %s attribute of <%s>: %s", a.first, p_node.tag, d.message);
			}
			_add_diagnostics(diagnostics, r_errors, r_warnings);
		}
	}
	for (const PanoramaXMLNode &c : p_node.children) {
		_validate_event_attributes(c, p_layout, r_errors, r_warnings);
	}
}

void PanoramaServer::_validate_layout_recursive(const String &p_path, Array &r_errors, Array &r_warnings, HashSet<String> &r_visited, Array &r_files, int p_depth) {
	if (r_visited.has(p_path)) {
		return;
	}
	if (p_depth > 32) {
		PanoramaDiagnostic d;
		d.file = p_path;
		d.message = "Frame nesting is too deep (recursive layout?)";
		r_errors.push_back(d.to_dict());
		return;
	}
	r_visited.insert(p_path);
	_add_file(r_files, p_path);
	Ref<PanoramaLayoutDocument> doc = PanoramaLayoutDocument::load(p_path);
	_add_diagnostics(doc->diagnostics, r_errors, r_warnings);
	if (!doc->has_root_panel) {
		return;
	}
	for (const String &style : doc->style_paths) {
		Ref<PanoramaStyleSheet> sheet = PanoramaStyleSheet::load(style);
		_add_diagnostics(sheet->diagnostics, r_errors, r_warnings);
		for (const String &f : sheet->files) {
			_add_file(r_files, f);
		}
		if (sheet->files.is_empty()) {
			_add_file(r_files, style);
		}
	}
	for (const PanoramaLayoutDocument::InlineSource &src : doc->inline_styles) {
		String padded = String("\n").repeat(MAX(src.line - 1, 0)) + src.source;
		Ref<PanoramaStyleSheet> sheet = PanoramaStyleSheet::parse(padded, p_path);
		_add_diagnostics(sheet->diagnostics, r_errors, r_warnings);
	}
	for (const String &script : doc->script_paths) {
		_add_file(r_files, script);
		Error err = OK;
		String source = panorama_read_text(script, &err);
		if (err != OK) {
			PanoramaDiagnostic d;
			d.file = p_path;
			d.message = "Cannot open script '" + script + "'";
			r_errors.push_back(d.to_dict());
			continue;
		}
		_validate_script(source, script, 1, r_errors, r_warnings);
	}
	for (const PanoramaLayoutDocument::InlineSource &src : doc->inline_scripts) {
		_validate_script(src.source, p_path, src.line, r_errors, r_warnings);
	}
	_validate_event_attributes(doc->root_panel, p_path, r_errors, r_warnings);
	for (const KeyValue<String, PanoramaXMLNode> &E : doc->snippets) {
		_validate_event_attributes(E.value, p_path, r_errors, r_warnings);
	}

	Vector<String> frames, images;
	_collect_node_dependencies(doc->root_panel, p_path, frames, images);
	for (const KeyValue<String, PanoramaXMLNode> &E : doc->snippets) {
		_collect_node_dependencies(E.value, p_path, frames, images);
	}
	for (const String &image : images) {
		if (!panorama_file_exists(image)) {
			PanoramaDiagnostic d;
			d.file = p_path;
			d.message = "Image not found: '" + image + "'";
			d.warning = true;
			r_warnings.push_back(d.to_dict());
		} else {
			_add_file(r_files, image);
		}
	}
	for (const String &frame : frames) {
		if (!panorama_file_exists(frame)) {
			PanoramaDiagnostic d;
			d.file = p_path;
			d.message = "Frame layout not found: '" + frame + "'";
			r_errors.push_back(d.to_dict());
			continue;
		}
		_validate_layout_recursive(frame, r_errors, r_warnings, r_visited, r_files, p_depth + 1);
	}
}

Dictionary PanoramaServer::validate_layout(const String &p_path) {
	Array errors, warnings, files;
	HashSet<String> visited;
	_validate_layout_recursive(panorama_resolve_path(p_path, String()), errors, warnings, visited, files, 0);
	Dictionary r;
	r["ok"] = errors.is_empty();
	r["errors"] = errors;
	r["warnings"] = warnings;
	r["files"] = files;
	return r;
}

PackedStringArray PanoramaServer::get_layout_dependencies(const String &p_path) {
	Dictionary r = validate_layout(p_path);
	Array files = r["files"];
	PackedStringArray out;
	for (int i = 0; i < files.size(); i++) {
		out.push_back(files[i]);
	}
	return out;
}

PackedStringArray PanoramaServer::get_menu_kit_files() const {
	PackedStringArray out;
	int count = 0;
	const PanoramaKitFile *files = panorama_get_kit_files(count);
	for (int i = 0; i < count; i++) {
		if (files[i].name[0] != '@') {
			out.push_back(files[i].name);
		}
	}
	return out;
}

Error PanoramaServer::install_menu_kit(const String &p_target_dir, bool p_overwrite) {
	String dir = p_target_dir.is_empty() ? String("res://ui/menus") : p_target_dir;
	Error err = DirAccess::make_dir_recursive_absolute(dir);
	ERR_FAIL_COND_V_MSG(err != OK && err != ERR_ALREADY_EXISTS, err, "Cannot create the menu kit directory '" + dir + "'.");
	int count = 0;
	const PanoramaKitFile *files = panorama_get_kit_files(count);
	for (int i = 0; i < count; i++) {
		if (files[i].name[0] == '@') {
			continue;
		}
		String path = dir.path_join(files[i].name);
		if (!p_overwrite && FileAccess::exists(path)) {
			continue;
		}
		Ref<FileAccess> f = FileAccess::open(path, FileAccess::WRITE);
		ERR_FAIL_COND_V_MSG(f.is_null(), FileAccess::get_open_error(), "Cannot write '" + path + "'.");
		f->store_buffer(files[i].data, files[i].size);
	}
	return OK;
}

Error PanoramaServer::apply_saved_settings(const String &p_path) {
	String path = p_path;
	if (path.is_empty()) {
		path = GLOBAL_GET("panorama/menus/settings_path");
	}
	return PanoramaMenuSettings::apply_saved(path);
}

static String _menu_settings_path(const String &p_path) {
	return p_path.is_empty() ? String(GLOBAL_GET("panorama/menus/settings_path")) : p_path;
}

Dictionary PanoramaServer::get_menu_settings(const String &p_path) {
	return PanoramaMenuSettings::get_settings(_menu_settings_path(p_path));
}

Error PanoramaServer::apply_menu_settings(const Dictionary &p_settings, const String &p_path) {
	return PanoramaMenuSettings::apply_settings(p_settings, _menu_settings_path(p_path));
}

Error PanoramaServer::reset_menu_controls(const String &p_path) {
	return PanoramaMenuSettings::reset_controls(_menu_settings_path(p_path));
}

// Runs from the message queue, so that it happens once the scene tree and every server exist.
static void _apply_saved_settings_when_ready(int p_attempt) {
	if (!PanoramaServer::get_singleton()) {
		return;
	}
	if (!SceneTree::get_singleton() || !SceneTree::get_singleton()->get_root()) {
		if (p_attempt < 200) {
			MessageQueue::get_singleton()->push_callable(callable_mp_static(&_apply_saved_settings_when_ready), p_attempt + 1);
		}
		return;
	}
	PanoramaServer::get_singleton()->apply_saved_settings();
}

void PanoramaServer::apply_saved_settings_at_startup() {
	if (Engine::get_singleton()->is_editor_hint() || !bool(GLOBAL_GET("panorama/menus/apply_saved_settings"))) {
		return;
	}
	MessageQueue::get_singleton()->push_callable(callable_mp_static(&_apply_saved_settings_when_ready), 0);
}

PackedStringArray PanoramaServer::get_panel_types() const {
	return panorama_get_panel_types();
}

Dictionary PanoramaServer::get_supported_css_properties() const {
	int count = 0;
	const PanoramaPropertyInfo *table = panorama_get_property_table(count);
	Dictionary r;
	for (int i = 0; i < count; i++) {
		Dictionary d;
		d["syntax"] = table[i].syntax;
		d["description"] = table[i].description;
		r[table[i].name] = d;
	}
	return r;
}

Dictionary PanoramaServer::get_js_api() const {
	return PanoramaScriptHost::get_api_description();
}

Array PanoramaServer::get_views() const {
	Array r;
	for (PanoramaView *v : get_view_list()) {
		r.push_back(v);
	}
	return r;
}

void PanoramaServer::broadcast_event(const String &p_name, const Variant &p_data) {
	for (PanoramaView *v : get_view_list()) {
		v->send_event(p_name, p_data);
	}
}

void PanoramaServer::notify_js_event(PanoramaView *p_view, const String &p_name, const Variant &p_data) {
	emit_signal(SNAME("js_event"), p_view, p_name, p_data);
}

void PanoramaServer::_bind_methods() {
	ClassDB::bind_method(D_METHOD("validate_layout", "path"), &PanoramaServer::validate_layout);
	ClassDB::bind_method(D_METHOD("get_panel_types"), &PanoramaServer::get_panel_types);
	ClassDB::bind_method(D_METHOD("get_supported_css_properties"), &PanoramaServer::get_supported_css_properties);
	ClassDB::bind_method(D_METHOD("get_js_api"), &PanoramaServer::get_js_api);
	ClassDB::bind_method(D_METHOD("get_views"), &PanoramaServer::get_views);
	ClassDB::bind_method(D_METHOD("broadcast_event", "name", "data"), &PanoramaServer::broadcast_event, DEFVAL(Variant()));
	ClassDB::bind_method(D_METHOD("get_layout_dependencies", "path"), &PanoramaServer::get_layout_dependencies);
	ClassDB::bind_method(D_METHOD("install_menu_kit", "target_dir", "overwrite"), &PanoramaServer::install_menu_kit, DEFVAL("res://ui/menus"), DEFVAL(false));
	ClassDB::bind_method(D_METHOD("get_menu_kit_files"), &PanoramaServer::get_menu_kit_files);
	ClassDB::bind_method(D_METHOD("apply_saved_settings", "path"), &PanoramaServer::apply_saved_settings, DEFVAL(String()));
	ClassDB::bind_method(D_METHOD("get_menu_settings", "path"), &PanoramaServer::get_menu_settings, DEFVAL(String()));
	ClassDB::bind_method(D_METHOD("apply_menu_settings", "settings", "path"), &PanoramaServer::apply_menu_settings, DEFVAL(String()));
	ClassDB::bind_method(D_METHOD("reset_menu_controls", "path"), &PanoramaServer::reset_menu_controls, DEFVAL(String()));

	ADD_SIGNAL(MethodInfo("js_event", PropertyInfo(Variant::OBJECT, "view", PROPERTY_HINT_NONE, "", PROPERTY_USAGE_DEFAULT, "PanoramaView"), PropertyInfo(Variant::STRING, "name"), PropertyInfo(Variant::NIL, "data", PROPERTY_HINT_NONE, "", PROPERTY_USAGE_NIL_IS_VARIANT)));
}
