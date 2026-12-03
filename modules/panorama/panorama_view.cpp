/**************************************************************************/
/*  panorama_view.cpp                                                     */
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

// Panorama UI: PanoramaView core (loading, panel tree, styles, events and the bound API).
#include "panorama_view.h"

#include "panorama_panel.h"
#include "panorama_script.h"
#include "panorama_server.h"

#include "core/config/engine.h"
#include "core/input/input_event.h"
#include "core/io/file_access.h"
#include "core/io/image.h"
#include "core/io/resource_loader.h"
#include "core/object/callable_mp.h"
#include "core/object/class_db.h"
#include "core/os/keyboard.h"
#include "core/os/os.h"
#include "core/string/print_string.h"
#include "core/string/translation_server.h"
#include "core/templates/hash_set.h"
#include "core/variant/variant.h"
#include "scene/main/viewport.h"
#include "scene/main/window.h"
#include "scene/resources/audio/audio_stream.h"
#include "scene/resources/font.h"
#include "scene/resources/text_paragraph.h"
#include "scene/resources/texture.h"
#include "scene/resources/world_2d.h"
#include "scene/theme/theme_db.h"
#include "servers/audio/audio_server.h"
#include "servers/display/display_server.h"
#include "servers/rendering/rendering_server.h"

static uint64_t panorama_next_uid = 1;

// ---------------------------------------------------------------------------
// PanoramaPanelData
// ---------------------------------------------------------------------------

bool PanoramaPanelData::has_class(const StringName &p_class) const {
	for (const StringName &c : classes) {
		if (c == p_class) {
			return true;
		}
	}
	return false;
}

bool PanoramaPanelData::is_effectively_visible() const {
	for (const PanoramaPanelData *p = this; p; p = p->parent) {
		if (!p->visible || (p->has_style && !p->style.visible)) {
			return false;
		}
	}
	return true;
}

bool PanoramaPanelData::is_effectively_enabled() const {
	for (const PanoramaPanelData *p = this; p; p = p->parent) {
		if (!p->enabled) {
			return false;
		}
	}
	return true;
}

static bool _is_button_type(const StringName &p_type) {
	static const StringName button = "Button", text_button = "TextButton", toggle = "ToggleButton", radio = "RadioButton";
	return p_type == button || p_type == text_button || p_type == toggle || p_type == radio;
}

static bool _parse_bool(const String &p_value, bool p_default) {
	String v = p_value.strip_edges().to_lower();
	if (v == "true" || v == "1" || v == "yes") {
		return true;
	}
	if (v == "false" || v == "0" || v == "no") {
		return false;
	}
	return p_default;
}

// ---------------------------------------------------------------------------
// Construction and lifecycle
// ---------------------------------------------------------------------------

PanoramaView::PanoramaView() {
	script_host = memnew(PanoramaScriptHost(this));
	set_process_mode(PROCESS_MODE_ALWAYS);
}

PanoramaView::~PanoramaView() {
	_clear();
	memdelete(script_host);
	script_host = nullptr;
	if (root_item.is_valid() && RenderingServer::get_singleton()) {
		RenderingServer::get_singleton()->free_rid(root_item);
	}
}

void PanoramaView::_notification(int p_what) {
	switch (p_what) {
		case NOTIFICATION_ENTER_TREE: {
			if (!root_item.is_valid()) {
				root_item = RenderingServer::get_singleton()->canvas_item_create();
			}
			RenderingServer::get_singleton()->canvas_item_set_parent(root_item, get_canvas());
			if (PanoramaServer::get_singleton()) {
				PanoramaServer::get_singleton()->register_view(this);
			}
			set_process_internal(true);
			set_process_input(true);
			if (!root && !layout_path.is_empty()) {
				_load_root(layout_path);
			}
			layout_dirty = true;
			render_dirty = true;
		} break;
		case NOTIFICATION_EXIT_TREE: {
			if (PanoramaServer::get_singleton()) {
				PanoramaServer::get_singleton()->unregister_view(this);
			}
			if (DisplayServer::get_singleton() && _get_focus() && _get_focus()->type == StringName("TextEntry")) {
				if (DisplayServer::get_singleton()->has_feature(DisplayServerEnums::FEATURE_IME)) {
					DisplayServer::get_singleton()->window_set_ime_active(false);
				}
			}
		} break;
		case NOTIFICATION_INTERNAL_PROCESS: {
			time += get_process_delta_time();
			script_host->process(time);
			hot_reload_timer += get_process_delta_time();
			if (hot_reload_timer >= 0.5) {
				hot_reload_timer = 0.0;
				_check_hot_reload();
			}
			ensure_updated();
		} break;
		case NOTIFICATION_TRANSLATION_CHANGED: {
			for (KeyValue<uint64_t, PanoramaPanelData *> &E : panels) {
				E.value->paragraph_key = String();
			}
			layout_dirty = true;
			render_dirty = true;
		} break;
		case NOTIFICATION_OS_IME_UPDATE: {
			// Composition text (not yet committed) is drawn at the caret of the focused TextEntry.
			PanoramaPanelData *focus = _get_focus();
			DisplayServer *ds = DisplayServer::get_singleton();
			String composing = focus && focus->type == StringName("TextEntry") && ds && ds->has_feature(DisplayServerEnums::FEATURE_IME) ? ds->ime_get_text() : String();
			if (composing != ime_text) {
				ime_text = composing;
				render_dirty = true;
			}
		} break;
	}
}

void PanoramaView::_clear() {
	if (script_host) {
		script_host->clear();
	}
	if (root) {
		PanoramaPanelData *r = root;
		delete_panel_data(r);
	}
	root = nullptr;
	hover_uid = pressed_uid = focus_uid = drag_slider_uid = 0;
	watched_files.clear();
	texture_cache.clear();
	font_cache.clear();
	layout_dirty = true;
	render_dirty = true;
}

bool PanoramaView::should_run_scripts() const {
	return !Engine::get_singleton()->is_editor_hint() || run_scripts_in_editor;
}

void PanoramaView::_watch_file(const String &p_path) {
	if (p_path.is_empty() || p_path.begins_with("<")) {
		return;
	}
	watched_files[p_path] = panorama_file_modified_time(p_path);
}

void PanoramaView::_check_hot_reload() {
	if (!hot_reload || watched_files.is_empty() || loading) {
		return;
	}
#ifndef DEBUG_ENABLED
	// Exported release builds never watch files.
	if (!Engine::get_singleton()->is_editor_hint()) {
		return;
	}
#endif
	for (const KeyValue<String, uint64_t> &E : watched_files) {
		if (panorama_file_exists(E.key) && panorama_file_modified_time(E.key) != E.value) {
			print_verbose("Panorama: " + E.key + " changed, reloading " + layout_path);
			reload();
			return;
		}
	}
}

Vector<String> PanoramaView::get_loaded_files() const {
	Vector<String> files;
	for (const KeyValue<String, uint64_t> &E : watched_files) {
		files.push_back(E.key);
	}
	return files;
}

// ---------------------------------------------------------------------------
// Errors and events
// ---------------------------------------------------------------------------

void PanoramaView::report_error(const String &p_message, const String &p_file, int p_line, bool p_warning) {
	PanoramaDiagnostic d;
	d.file = p_file;
	d.line = p_line;
	d.message = p_message;
	d.warning = p_warning;
	if (errors.size() < 1000) {
		errors.push_back(d);
	}
	String where = p_file.is_empty() ? String() : vformat("%s:%d: ", p_file, p_line);
	if (p_warning) {
		WARN_PRINT("Panorama: " + where + p_message);
	} else {
		ERR_PRINT("Panorama: " + where + p_message);
		emit_signal(SNAME("script_error"), p_message, p_file, p_line);
	}
}

void PanoramaView::report_diagnostics(const PanoramaDiagnostics &p_diagnostics) {
	for (const PanoramaDiagnostic &d : p_diagnostics) {
		report_error(d.message, d.file, d.line, d.warning);
	}
}

void PanoramaView::emit_js_event(const String &p_name, const Variant &p_data) {
	emit_signal(SNAME("js_event"), p_name, p_data);
	if (PanoramaServer::get_singleton()) {
		PanoramaServer::get_singleton()->notify_js_event(this, p_name, p_data);
	}
}

void PanoramaView::deliver_game_event(const String &p_name, const Variant &p_data) {
	script_host->deliver_game_event(p_name, p_data);
}

bool PanoramaView::fire_panel_event(PanoramaPanelData *p_panel, const String &p_event, const Array &p_args) {
	if (!p_panel || !should_run_scripts()) {
		return false;
	}
	return script_host->run_panel_event(p_panel, p_event, p_args);
}

bool PanoramaView::dispatch_event_internal(const String &p_event, PanoramaPanelData *p_panel, const Array &p_args) {
	uint64_t uid = p_panel ? p_panel->uid : 0;
	String arg0 = p_args.size() > 0 ? String(p_args[0]) : String();
	if (p_panel) {
		if (p_event == "AddStyle") {
			panel_set_class(p_panel, arg0, true);
			return true;
		}
		if (p_event == "RemoveStyle") {
			panel_set_class(p_panel, arg0, false);
			return true;
		}
		if (p_event == "ToggleStyle") {
			panel_set_class(p_panel, arg0, !p_panel->has_class(arg0));
			return true;
		}
		if (p_event == "SetPanelSelected") {
			panel_set_selected(p_panel, p_args.size() > 0 ? bool(p_args[0]) : true, true);
			return true;
		}
		if (p_event == "SetPanelEnabled") {
			panel_set_enabled(p_panel, p_args.size() > 0 ? bool(p_args[0]) : true);
			return true;
		}
		if (p_event == "Activated" || p_event == "Activate") {
			return activate_panel(p_panel);
		}
		if (p_event == "SetInputFocus") {
			panel_set_focus(p_panel);
			return true;
		}
		if (p_event == "ScrollToTop") {
			panel_set_scroll(p_panel, Vector2());
			return true;
		}
		if (p_event == "ScrollToBottom") {
			panel_set_scroll(p_panel, Vector2(0, 1e9));
			return true;
		}
		if (p_event.begins_with("on") && script_host->has_panel_event(p_panel, p_event)) {
			return fire_panel_event(p_panel, p_event, p_args);
		}
	}
	if (p_event == "DropInputFocus") {
		panel_set_focus(nullptr);
		return true;
	}
	if (p_event == "PlaySoundEffect") {
		_play_sound(arg0);
		return true;
	}
	if (!should_run_scripts()) {
		return false;
	}
	bool handled = p_panel && script_host->dispatch_registered(p_event, p_panel, p_args);
	if (!handled && (!p_panel || get_panel_data(uid))) {
		handled = script_host->dispatch_unhandled(p_event, p_args);
	}
	return handled;
}

bool PanoramaView::activate_panel(PanoramaPanelData *p_panel) {
	if (!p_panel || !p_panel->is_effectively_enabled()) {
		return false;
	}
	uint64_t uid = p_panel->uid;
	static const StringName toggle = "ToggleButton", radio = "RadioButton", dropdown = "DropDown", entry = "TextEntry";
	if (p_panel->type == toggle) {
		panel_set_selected(p_panel, !p_panel->selected, true);
	} else if (p_panel->type == radio) {
		panel_set_selected(p_panel, true, true);
	} else if (p_panel->type == dropdown) {
		p_panel->open = !p_panel->open;
		_mark_style_dirty(p_panel);
		structure_dirty = true;
		panel_set_focus(p_panel);
	} else if (p_panel->type == entry) {
		panel_set_focus(p_panel);
	} else if (p_panel->parent && p_panel->parent->has_class("DropDownMenu") && p_panel->parent->parent) {
		PanoramaPanelData *dd = p_panel->parent->parent;
		dd->open = false;
		_mark_style_dirty(dd);
		panel_select_option(dd, p_panel->id, true);
	}
	if (!get_panel_data(uid)) {
		return true;
	}
	fire_panel_event(p_panel, "onactivate");
	if (get_panel_data(uid) && should_run_scripts()) {
		script_host->dispatch_registered("Activated", p_panel, Array());
	}
	return true;
}

void PanoramaView::_play_sound(const String &p_sound) {
	if (p_sound.is_empty()) {
		return;
	}
	if (!(p_sound.begins_with("res://") || p_sound.begins_with("user://"))) {
		if (!warned_sounds.has(p_sound)) {
			warned_sounds.insert(p_sound);
			report_error("Sound '" + p_sound + "' is not a res:// audio resource path; ignored", String(), 0, true);
		}
		return;
	}
	if (!AudioServer::get_singleton() || !ResourceLoader::exists(p_sound)) {
		if (!warned_sounds.has(p_sound)) {
			warned_sounds.insert(p_sound);
			report_error("Sound '" + p_sound + "' not found", String(), 0, true);
		}
		return;
	}
	Ref<AudioStream> stream = ResourceLoader::load(p_sound);
	if (stream.is_null()) {
		return;
	}
	Ref<AudioStreamPlayback> playback = stream->instantiate_playback();
	if (playback.is_null()) {
		return;
	}
	Vector<AudioFrame> volume;
	volume.resize(4);
	for (int i = 0; i < 4; i++) {
		volume.write[i] = AudioFrame(1.0, 1.0);
	}
	AudioServer::get_singleton()->start_playback_stream(playback, SNAME("Master"), volume);
}

// ---------------------------------------------------------------------------
// Panel tree
// ---------------------------------------------------------------------------

PanoramaPanelData *PanoramaView::get_panel_data(uint64_t p_uid) const {
	PanoramaPanelData *const *p = panels.getptr(p_uid);
	return p ? *p : nullptr;
}

Ref<PanoramaPanel> PanoramaView::make_handle(PanoramaPanelData *p_panel) const {
	if (!p_panel) {
		return Ref<PanoramaPanel>();
	}
	Ref<PanoramaPanel> h;
	h.instantiate();
	h->setup(this, p_panel->uid);
	return h;
}

PanoramaPanelData *PanoramaView::create_panel_data(const StringName &p_type, PanoramaPanelData *p_parent, const String &p_id) {
	PanoramaPanelData *p = memnew(PanoramaPanelData);
	p->uid = panorama_next_uid++;
	p->view = this;
	p->type = p_type;
	p->id = p_id;
	if (p_parent) {
		// Options of a DropDown live in its menu.
		if (p_parent->type == StringName("DropDown")) {
			for (PanoramaPanelData *c : p_parent->children) {
				if (c->internal && c->has_class("DropDownMenu")) {
					p_parent = c;
					break;
				}
			}
		}
		p->parent = p_parent;
		p->script_context = p_parent->script_context;
		p_parent->children.push_back(p);
		_mark_style_dirty(p_parent);
	}
	panels[p->uid] = p;
	_setup_widget(p);
	structure_dirty = true;
	layout_dirty = true;
	render_dirty = true;
	return p;
}

static PanoramaPanelData *_make_internal(PanoramaView *p_view, PanoramaPanelData *p_parent, const char *p_type, const char *p_class) {
	PanoramaPanelData *c = p_view->create_panel_data(p_type, p_parent, String());
	c->internal = true;
	if (p_class) {
		c->classes.push_back(p_class);
	}
	return c;
}

void PanoramaView::_setup_widget(PanoramaPanelData *p) {
	static const StringName text_button = "TextButton", toggle = "ToggleButton", radio = "RadioButton", slider = "Slider", progress = "ProgressBar", dropdown = "DropDown", entry = "TextEntry";
	if (p->type == text_button) {
		_make_internal(this, p, "Label", nullptr);
	} else if (p->type == toggle || p->type == radio) {
		_make_internal(this, p, "Panel", "TickBox");
		_make_internal(this, p, "Label", nullptr);
	} else if (p->type == slider) {
		_make_internal(this, p, "Panel", "SliderTrack");
		_make_internal(this, p, "Panel", "SliderTrackProgress");
		_make_internal(this, p, "Panel", "SliderKnob");
		p->accepts_focus = true;
	} else if (p->type == progress) {
		_make_internal(this, p, "Panel", "ProgressBarLeft");
		_make_internal(this, p, "Panel", "ProgressBarRight");
	} else if (p->type == dropdown) {
		_make_internal(this, p, "Label", "DropDownSelected");
		_make_internal(this, p, "Panel", "DropDownMenu");
		p->accepts_focus = true;
	} else if (p->type == entry) {
		p->accepts_focus = true;
	}
	if (_is_button_type(p->type)) {
		p->accepts_focus = true;
	}
}

void PanoramaView::delete_panel_data(PanoramaPanelData *p_panel) {
	if (!p_panel || p_panel->deleted) {
		return;
	}
	p_panel->deleted = true;
	while (!p_panel->children.is_empty()) {
		PanoramaPanelData *c = p_panel->children[p_panel->children.size() - 1];
		delete_panel_data(c);
	}
	if (focus_uid == p_panel->uid) {
		focus_uid = 0;
	}
	if (hover_uid == p_panel->uid) {
		hover_uid = 0;
	}
	if (pressed_uid == p_panel->uid) {
		pressed_uid = 0;
	}
	if (drag_slider_uid == p_panel->uid) {
		drag_slider_uid = 0;
	}
	if (script_host) {
		script_host->panel_deleted(p_panel->uid);
	}
	_free_render(p_panel);
	if (p_panel->parent) {
		p_panel->parent->children.erase(p_panel);
		_mark_style_dirty(p_panel->parent);
	}
	panels.erase(p_panel->uid);
	if (root == p_panel) {
		root = nullptr;
	}
	memdelete(p_panel);
	structure_dirty = true;
	layout_dirty = true;
	render_dirty = true;
}

void PanoramaView::delete_panel_deferred(uint64_t p_uid) {
	callable_mp(this, &PanoramaView::_delete_uid).call_deferred(p_uid);
}

void PanoramaView::_delete_uid(uint64_t p_uid) {
	delete_panel_data(get_panel_data(p_uid));
}

PanoramaPanelData *PanoramaView::find_panel_data(const String &p_id, PanoramaPanelData *p_from) const {
	PanoramaPanelData *from = p_from ? p_from : root;
	if (!from || p_id.is_empty()) {
		return nullptr;
	}
	if (from->id == p_id) {
		return from;
	}
	for (PanoramaPanelData *c : from->children) {
		PanoramaPanelData *r = find_panel_data(p_id, c);
		if (r) {
			return r;
		}
	}
	return nullptr;
}

PanoramaPanelData *PanoramaView::get_context_panel(PanoramaPanelData *p_panel) const {
	for (PanoramaPanelData *p = p_panel; p; p = p->parent) {
		if (p->document.is_valid()) {
			return p;
		}
	}
	return root;
}

static void _query_recursive(const PanoramaView *p_view, const LocalVector<PanoramaSelector> &p_selectors, PanoramaPanelData *p_panel, LocalVector<PanoramaPanelData *> &r_out, bool (PanoramaView::*p_match)(const PanoramaSelector &, const PanoramaPanelData *) const) {
	for (const PanoramaSelector &s : p_selectors) {
		if ((p_view->*p_match)(s, p_panel)) {
			r_out.push_back(p_panel);
			break;
		}
	}
	for (PanoramaPanelData *c : p_panel->children) {
		_query_recursive(p_view, p_selectors, c, r_out, p_match);
	}
}

void PanoramaView::query_data(const String &p_selector, PanoramaPanelData *p_from, LocalVector<PanoramaPanelData *> &r_out, String *r_error) const {
	PanoramaPanelData *from = p_from ? p_from : root;
	if (!from) {
		return;
	}
	LocalVector<PanoramaSelector> selectors;
	for (const String &s : panorama_split_values(p_selector, ',')) {
		PanoramaSelector sel;
		String err;
		if (!PanoramaStyleSheet::parse_selector(s, sel, err)) {
			if (r_error) {
				*r_error = err;
			}
			return;
		}
		selectors.push_back(sel);
	}
	_query_recursive(this, selectors, from, r_out, &PanoramaView::_selector_matches);
}

// ---------------------------------------------------------------------------
// Loading layouts
// ---------------------------------------------------------------------------

void PanoramaView::_apply_xml_attributes(PanoramaPanelData *p, const PanoramaXMLNode &p_node, const String &p_file) {
	if (!p_node.html_tag.is_empty()) {
		p->html_tag = p_node.html_tag;
	}
	for (const Pair<String, String> &a : p_node.attributes) {
		const String &name = a.first;
		const String &value = a.second;
		if (name == "id") {
			p->id = value;
		} else if (name == "class") {
			for (const String &c : value.split(" ", false)) {
				if (!p->has_class(c.strip_edges())) {
					p->classes.push_back(c.strip_edges());
				}
			}
		} else if (name == "style") {
			PanoramaDiagnostics diags;
			Vector<PanoramaDeclaration> decls = PanoramaStyleSheet::parse_declarations(value, p_file, p_node.line, &diags);
			report_diagnostics(diags);
			p->inline_style.append_array(decls);
		} else if (name == "text") {
			panel_set_text(p, value);
		} else if (name == "src") {
			if (p->type == StringName("Image")) {
				panel_set_image(p, panorama_resolve_path(value, p_file));
			}
		} else if (name == "hittest") {
			p->hittest = _parse_bool(value, true) ? 1 : 0;
		} else if (name == "hittestchildren") {
			p->hittest_children = _parse_bool(value, true);
		} else if (name == "enabled") {
			p->enabled = _parse_bool(value, true);
		} else if (name == "selected" || name == "checked") {
			p->selected = _parse_bool(value, false);
		} else if (name == "visible") {
			p->visible = _parse_bool(value, true);
		} else if (name == "tabindex") {
			p->tabindex = value.to_int();
			p->accepts_focus = true;
		} else if (name == "acceptsfocus") {
			p->accepts_focus = _parse_bool(value, false);
		} else if (name == "value") {
			p->value = value.to_float();
		} else if (name == "min") {
			p->min_value = value.to_float();
		} else if (name == "max") {
			p->max_value = value.to_float();
		} else if (name == "direction") {
			p->vertical = value.strip_edges().to_lower() == "vertical";
		} else if (name == "maxchars") {
			p->max_chars = value.to_int();
		} else if (name == "textmode") {
			p->password = value.strip_edges().to_lower() == "password";
		} else if (name.begins_with("on")) {
			p->event_sources[name] = value;
		}
		p->attributes[name] = value;
	}
	if (p->type == StringName("Slider") || p->type == StringName("ProgressBar")) {
		p->value = CLAMP(p->value, MIN(p->min_value, p->max_value), MAX(p->min_value, p->max_value));
	}
}

PanoramaPanelData *PanoramaView::_build_panel(const PanoramaXMLNode &p_node, PanoramaPanelData *p_parent, const Ref<PanoramaLayoutDocument> &p_document, PanoramaScriptContext *p_context) {
	PanoramaPanelData *p = create_panel_data(p_node.tag, p_parent, p_node.get_attribute("id"));
	p->script_context = p_context;
	_apply_xml_attributes(p, p_node, p_document.is_valid() ? p_document->path : String());
	for (const PanoramaXMLNode &c : p_node.children) {
		_build_panel(c, p, p_document, p_context);
	}
	if (p->type == StringName("DropDown") && p->selected_option.is_empty()) {
		String initial = p_node.get_attribute("selected");
		PanoramaPanelData *menu = nullptr;
		for (PanoramaPanelData *c : p->children) {
			if (c->internal && c->has_class("DropDownMenu")) {
				menu = c;
			}
		}
		if (menu && !menu->children.is_empty()) {
			panel_select_option(p, initial.is_empty() ? menu->children[0]->id : initial, false);
		}
	}
	if (p->type == StringName("Frame") && p_node.has_attribute("src")) {
		String src = panorama_resolve_path(p_node.get_attribute("src"), p_document.is_valid() ? p_document->path : String());
		_load_layout_into(p, src, should_run_scripts());
	}
	return p;
}

void PanoramaView::_load_layout_resources(PanoramaPanelData *p_root, const Ref<PanoramaLayoutDocument> &p_document) {
	p_root->stylesheets.clear();
	for (const String &path : p_document->style_paths) {
		Ref<PanoramaStyleSheet> sheet = PanoramaStyleSheet::load(path);
		report_diagnostics(sheet->diagnostics);
		for (const String &f : sheet->files) {
			_watch_file(f);
		}
		p_root->stylesheets.push_back(sheet);
	}
	for (const PanoramaLayoutDocument::InlineSource &src : p_document->inline_styles) {
		// Pad with newlines so that diagnostics report the line in the layout file.
		String padded = String("\n").repeat(MAX(src.line - 1, 0)) + src.source;
		Ref<PanoramaStyleSheet> sheet = PanoramaStyleSheet::parse(padded, p_document->path);
		report_diagnostics(sheet->diagnostics);
		p_root->stylesheets.push_back(sheet);
	}
}

bool PanoramaView::_load_layout_into(PanoramaPanelData *p_panel, const String &p_path, bool p_run_scripts) {
	// Guard against a layout that includes itself through frames.
	int depth = 0;
	// Loading the same layout into the same panel again (a refresh) is not recursion.
	for (PanoramaPanelData *p = p_panel; p; p = p->parent) {
		if (p != p_panel && p->document.is_valid() && p->document->path == p_path) {
			report_error("Layout '" + p_path + "' recursively includes itself", p_path, 0);
			return false;
		}
		depth++;
	}
	if (depth > 64) {
		report_error("Layout nesting is too deep", p_path, 0);
		return false;
	}
	Ref<PanoramaLayoutDocument> doc = PanoramaLayoutDocument::load(p_path);
	report_diagnostics(doc->diagnostics);
	_watch_file(p_path);
	if (!doc->has_root_panel) {
		return false;
	}
	uint64_t uid = p_panel->uid;
	// Replace existing (non-internal) children.
	for (int i = int(p_panel->children.size()) - 1; i >= 0; i--) {
		if (!p_panel->children[i]->internal) {
			delete_panel_data(p_panel->children[i]);
		}
	}
	p_panel->document = doc;
	p_panel->layout_file = p_path;
	_load_layout_resources(p_panel, doc);
	// Keep contexts that die while this layout's scripts run allocated until we return, so ctx stays valid.
	PanoramaScriptHost::Scope script_scope(script_host);
	PanoramaScriptContext *ctx = p_panel->script_context;
	if (ctx && script_host->owns_context(ctx, p_panel->uid)) {
		// The previous layout loaded into this panel had its own context: retire it, with its
		// subscriptions, scheduled callbacks and signal connections. A context inherited from an
		// ancestor layout is left alone.
		script_host->release_panel_context(p_panel->uid);
		ctx = nullptr;
	}
	bool has_scripts = !doc->script_paths.is_empty() || !doc->inline_scripts.is_empty();
	if (p_run_scripts && (has_scripts || !ctx)) {
		ctx = script_host->create_context(p_panel, p_path);
	}
	p_panel->script_context = ctx;
	// The layout's root panel attributes apply to the panel that loads it.
	PanoramaXMLNode root_attrs = doc->root_panel;
	for (int i = root_attrs.attributes.size() - 1; i >= 0; i--) {
		if (root_attrs.attributes[i].first == "id" && !p_panel->id.is_empty()) {
			root_attrs.attributes.remove_at(i);
		}
	}
	_apply_xml_attributes(p_panel, root_attrs, p_path);
	for (const PanoramaXMLNode &c : doc->root_panel.children) {
		_build_panel(c, p_panel, doc, ctx);
		if (!get_panel_data(uid)) {
			return false;
		}
	}
	_mark_style_dirty(p_panel);
	if (p_run_scripts && ctx) {
		// External and inline scripts run in document order.
		for (const PanoramaLayoutDocument::ScriptEntry &entry : doc->scripts) {
			if (entry.is_inline) {
				script_host->run_source(ctx, entry.source, p_path, entry.line);
			} else {
				Error err;
				String source = panorama_read_text(entry.path, &err);
				_watch_file(entry.path);
				if (err != OK) {
					report_error("Cannot open script '" + entry.path + "'", p_path, 0);
					continue;
				}
				script_host->run_source(ctx, source, entry.path);
			}
			if (!get_panel_data(uid)) {
				return false;
			}
		}
		if (doc->is_html) {
			// DOMContentLoaded and load listeners.
			script_host->run_source(ctx, "if (globalThis.__panorama_dom_ready) { globalThis.__panorama_dom_ready(); }", "<panorama dom>", 1);
			if (!get_panel_data(uid)) {
				return false;
			}
		}
	}
	return true;
}

Error PanoramaView::_load_root(const String &p_path) {
	loading = true;
	_clear();
	Ref<PanoramaLayoutDocument> doc = PanoramaLayoutDocument::load(p_path);
	if (!doc->has_root_panel) {
		report_diagnostics(doc->diagnostics);
		_watch_file(p_path);
		loading = false;
		return doc->diagnostics.is_empty() ? ERR_PARSE_ERROR : (doc->diagnostics[0].message.begins_with("Cannot open") ? ERR_FILE_NOT_FOUND : ERR_PARSE_ERROR);
	}
	root = create_panel_data(doc->root_panel.tag, nullptr, doc->root_panel.get_attribute("id"));
	bool ok = _load_layout_into(root, p_path, should_run_scripts());
	loading = false;
	layout_dirty = true;
	render_dirty = true;
	if (!ok && !root) {
		return ERR_PARSE_ERROR;
	}
	ensure_updated();
	emit_signal(SNAME("layout_loaded"), p_path);
	return OK;
}

bool PanoramaView::panel_load_layout(PanoramaPanelData *p_panel, const String &p_path) {
	if (!p_panel) {
		return false;
	}
	String base = p_panel->document.is_valid() ? p_panel->document->path : (get_context_panel(p_panel) && get_context_panel(p_panel)->document.is_valid() ? get_context_panel(p_panel)->document->path : layout_path);
	return _load_layout_into(p_panel, panorama_resolve_path(p_path, base), should_run_scripts());
}

bool PanoramaView::panel_matches(PanoramaPanelData *p_panel, const String &p_selector) {
	if (!p_panel) {
		return false;
	}
	for (const String &s : panorama_split_values(p_selector, ',')) {
		PanoramaSelector sel;
		String err;
		if (PanoramaStyleSheet::parse_selector(s, sel, err) && _selector_matches(sel, p_panel)) {
			return true;
		}
	}
	return false;
}

void PanoramaView::panel_set_inner_html(PanoramaPanelData *p_panel, const String &p_html) {
	if (!p_panel) {
		return;
	}
	uint64_t uid = p_panel->uid;
	for (int i = int(p_panel->children.size()) - 1; i >= 0; i--) {
		if (!p_panel->children[i]->internal) {
			delete_panel_data(p_panel->children[i]);
		}
	}
	if (!p_html.strip_edges().is_empty()) {
		PanoramaPanelData *context = get_context_panel(p_panel);
		Ref<PanoramaLayoutDocument> doc = context ? context->document : Ref<PanoramaLayoutDocument>();
		String path = doc.is_valid() ? doc->path : layout_path;
		PanoramaDiagnostics diags;
		Vector<PanoramaXMLNode> nodes = PanoramaLayoutDocument::parse_html_fragment(p_html, path, &diags);
		report_diagnostics(diags);
		for (const PanoramaXMLNode &n : nodes) {
			_build_panel(n, p_panel, doc, p_panel->script_context);
			if (!get_panel_data(uid)) {
				return;
			}
		}
	}
	_mark_style_dirty(p_panel);
	structure_dirty = true;
}

PanoramaPanelData *PanoramaView::panel_create_element(const String &p_tag, const Vector<Pair<String, String>> &p_attributes, PanoramaPanelData *p_parent) {
	if (!p_parent) {
		return nullptr;
	}
	PanoramaXMLNode node = PanoramaLayoutDocument::make_html_element(p_tag, p_attributes);
	PanoramaPanelData *context = get_context_panel(p_parent);
	Ref<PanoramaLayoutDocument> doc = context ? context->document : Ref<PanoramaLayoutDocument>();
	PanoramaPanelData *created = _build_panel(node, p_parent, doc, p_parent->script_context);
	_mark_style_dirty(p_parent);
	return created;
}

bool PanoramaView::panel_load_snippet(PanoramaPanelData *p_panel, const String &p_name) {
	if (!p_panel) {
		return false;
	}
	for (PanoramaPanelData *p = p_panel; p; p = p->parent) {
		if (p->document.is_null()) {
			continue;
		}
		const PanoramaXMLNode *snippet = p->document->snippets.getptr(p_name);
		if (!snippet) {
			continue;
		}
		uint64_t uid = p_panel->uid;
		_apply_xml_attributes(p_panel, *snippet, p->document->path);
		for (const PanoramaXMLNode &c : snippet->children) {
			_build_panel(c, p_panel, p->document, p_panel->script_context);
			if (!get_panel_data(uid)) {
				return false;
			}
		}
		_mark_style_dirty(p_panel);
		return true;
	}
	report_error("Snippet '" + p_name + "' not found", String(), 0);
	return false;
}

// ---------------------------------------------------------------------------
// Panel state changes
// ---------------------------------------------------------------------------

void PanoramaView::_mark_style_dirty(PanoramaPanelData *p_panel) {
	if (p_panel) {
		p_panel->style_dirty = true;
	}
	layout_dirty = true;
	render_dirty = true;
}

void PanoramaView::panel_set_text(PanoramaPanelData *p, const String &p_text) {
	if (!p) {
		return;
	}
	// Buttons forward their text to their label.
	if (_is_button_type(p->type)) {
		for (PanoramaPanelData *c : p->children) {
			if (c->internal && c->type == StringName("Label")) {
				panel_set_text(c, p_text);
				break;
			}
		}
	}
	if (p->text_source == p_text) {
		return;
	}
	p->text_source = p_text;
	if (p->type == StringName("TextEntry")) {
		p->caret = MIN(p->caret, p_text.length());
		if (p->caret == 0 || !p->focus) {
			p->caret = p_text.length();
		}
	}
	p->paragraph_key = String();
	layout_dirty = true;
	render_dirty = true;
}

static String _format_dialog_value(const Variant &p_value, char32_t p_kind) {
	if (p_kind == 'd' || p_kind == 'g') {
		int64_t v = int64_t(double(p_value));
		if (p_kind == 'd') {
			return itos(v);
		}
		String digits = itos(Math::abs(v));
		String out;
		for (int i = 0; i < digits.length(); i++) {
			if (i > 0 && (digits.length() - i) % 3 == 0) {
				out += ",";
			}
			out += digits[i];
		}
		return (v < 0 ? "-" : "") + out;
	}
	return String(p_value);
}

String PanoramaView::panel_get_display_text(const PanoramaPanelData *p) const {
	if (!p) {
		return String();
	}
	String text = p->text_source;
	if (text.begins_with("#") && !text.contains(" ")) {
		String translated = TranslationServer::get_singleton()->get_main_domain()->translate(text.substr(1), StringName());
		if (translated == text.substr(1)) {
			translated = TranslationServer::get_singleton()->get_main_domain()->translate(text, StringName());
		}
		text = translated;
	}
	// Dialog variables: {s:name}, {d:name}, {g:name}; looked up on the panel and its ancestors.
	if (text.contains("{")) {
		String out;
		int i = 0;
		int n = text.length();
		while (i < n) {
			if (text[i] == '{' && i + 3 < n && text[i + 2] == ':') {
				int end = text.find_char('}', i);
				if (end > 0) {
					char32_t kind = text[i + 1];
					String name = text.substr(i + 3, end - i - 3);
					const Variant *value = nullptr;
					for (const PanoramaPanelData *a = p; a && !value; a = a->parent) {
						value = a->dialog_variables.getptr(name);
					}
					if (value) {
						out += _format_dialog_value(*value, kind);
						i = end + 1;
						continue;
					}
				}
			}
			out += text[i];
			i++;
		}
		text = out;
	}
	if (_parse_bool(p->attributes.has("html") ? p->attributes["html"] : String(), false)) {
		text = text.replace("<br>", "\n").replace("<br/>", "\n").replace("<br />", "\n");
		String stripped;
		bool in_tag = false;
		for (int i = 0; i < text.length(); i++) {
			if (text[i] == '<') {
				in_tag = true;
			} else if (text[i] == '>') {
				in_tag = false;
			} else if (!in_tag) {
				stripped += text[i];
			}
		}
		text = stripped.xml_unescape();
	}
	switch (p->style.text_transform) {
		case 1:
			text = text.to_upper();
			break;
		case 2:
			text = text.to_lower();
			break;
		case 3:
			text = text.capitalize();
			break;
		default:
			break;
	}
	return text;
}

void PanoramaView::panel_set_class(PanoramaPanelData *p, const StringName &p_class, bool p_enabled) {
	if (!p || String(p_class).is_empty()) {
		return;
	}
	bool has = p->has_class(p_class);
	if (has == p_enabled) {
		return;
	}
	if (p_enabled) {
		p->classes.push_back(p_class);
	} else {
		p->classes.erase(p_class);
	}
	_mark_style_dirty(p);
}

void PanoramaView::panel_set_inline_style(PanoramaPanelData *p, const String &p_property, const String &p_value) {
	if (!p) {
		return;
	}
	String prop = p_property.strip_edges();
	if (prop.begins_with("--")) {
		// A custom property: kept as written.
		for (int i = p->inline_style.size() - 1; i >= 0; i--) {
			if (p->inline_style[i].property == StringName(prop)) {
				p->inline_style.remove_at(i);
			}
		}
		if (!p_value.strip_edges().is_empty()) {
			PanoramaDeclaration d;
			d.property = prop;
			d.value = p_value.strip_edges();
			d.is_custom = true;
			d.has_var = d.value.contains("var(");
			p->inline_style.push_back(d);
		}
		_mark_style_dirty(p);
		return;
	}
	// camelCase from JS (backgroundColor) -> kebab-case.
	String kebab;
	for (int i = 0; i < prop.length(); i++) {
		char32_t c = prop[i];
		if (is_ascii_upper_case(c)) {
			kebab += "-";
			kebab += String::chr(c).to_lower();
		} else {
			kebab += c;
		}
	}
	prop = kebab.to_lower();
	Vector<PanoramaDeclaration> expanded;
	if (!p_value.strip_edges().is_empty()) {
		PanoramaDiagnostics diags;
		if (!panorama_is_known_property(prop)) {
			if (!prop.is_empty() && !panorama_is_ignored_property(prop)) {
				report_error("Unknown CSS property '" + prop + "', it is ignored", String(), 0, true);
			}
			return;
		}
		if (p_value.contains("var(")) {
			// Substituted when the style is computed.
			PanoramaDeclaration d;
			d.property = prop;
			d.value = p_value.strip_edges();
			d.has_var = true;
			expanded.push_back(d);
		} else {
			PanoramaStyleSheet::expand_declaration(prop, p_value, 0, expanded, String(), &diags);
		}
		report_diagnostics(diags);
		if (expanded.is_empty()) {
			return;
		}
	} else {
		// Empty value: remove the inline property (and its longhands).
		PanoramaStyleSheet::expand_declaration(prop, "initial", 0, expanded, String(), nullptr);
		if (expanded.is_empty()) {
			PanoramaDeclaration d;
			d.property = prop;
			expanded.push_back(d);
		}
		for (const PanoramaDeclaration &e : expanded) {
			for (int i = p->inline_style.size() - 1; i >= 0; i--) {
				if (p->inline_style[i].property == e.property) {
					p->inline_style.remove_at(i);
				}
			}
		}
		_mark_style_dirty(p);
		return;
	}
	for (const PanoramaDeclaration &e : expanded) {
		bool replaced = false;
		for (int i = 0; i < p->inline_style.size(); i++) {
			if (p->inline_style[i].property == e.property) {
				p->inline_style.write[i] = e;
				replaced = true;
				break;
			}
		}
		if (!replaced) {
			p->inline_style.push_back(e);
		}
	}
	_mark_style_dirty(p);
}

String PanoramaView::panel_get_inline_style(const PanoramaPanelData *p, const String &p_property) const {
	if (!p) {
		return String();
	}
	for (const PanoramaDeclaration &d : p->inline_style) {
		if (String(d.property) == p_property) {
			return d.value;
		}
	}
	return String();
}

void PanoramaView::panel_set_attribute(PanoramaPanelData *p, const String &p_name, const String &p_value) {
	if (!p) {
		return;
	}
	PanoramaXMLNode node;
	node.tag = p->type;
	node.attributes.push_back(Pair<String, String>(p_name, p_value));
	String base = get_context_panel(p) && get_context_panel(p)->document.is_valid() ? get_context_panel(p)->document->path : layout_path;
	if (p_name == "class") {
		p->classes.clear();
	}
	if (p_name == "style") {
		p->inline_style.clear();
	}
	_apply_xml_attributes(p, node, base);
	_mark_style_dirty(p);
}

void PanoramaView::panel_set_visible(PanoramaPanelData *p, bool p_visible) {
	if (!p || p->visible == p_visible) {
		return;
	}
	p->visible = p_visible;
	_mark_style_dirty(p);
}

void PanoramaView::panel_set_enabled(PanoramaPanelData *p, bool p_enabled) {
	if (!p || p->enabled == p_enabled) {
		return;
	}
	p->enabled = p_enabled;
	_mark_style_dirty(p);
}

void PanoramaView::panel_set_selected(PanoramaPanelData *p, bool p_selected, bool p_fire_events) {
	if (!p || p->selected == p_selected) {
		return;
	}
	uint64_t uid = p->uid;
	p->selected = p_selected;
	_mark_style_dirty(p);
	if (p_selected && p->type == StringName("RadioButton")) {
		String group = p->attributes.has("group") ? p->attributes["group"] : String();
		for (KeyValue<uint64_t, PanoramaPanelData *> &E : panels) {
			PanoramaPanelData *o = E.value;
			if (o == p || o->type != p->type || !o->selected) {
				continue;
			}
			String og = o->attributes.has("group") ? o->attributes["group"] : String();
			if (og == group && (!group.is_empty() || o->parent == p->parent)) {
				o->selected = false;
				_mark_style_dirty(o);
				if (p_fire_events) {
					fire_panel_event(o, "ondeselect");
				}
			}
		}
	}
	if (p_fire_events && get_panel_data(uid)) {
		fire_panel_event(p, p_selected ? "onselect" : "ondeselect");
	}
}

void PanoramaView::panel_set_value(PanoramaPanelData *p, double p_value, bool p_fire_events) {
	if (!p) {
		return;
	}
	double v = CLAMP(p_value, MIN(p->min_value, p->max_value), MAX(p->min_value, p->max_value));
	if (p->attributes.has("increment")) {
		double inc = p->attributes["increment"].to_float();
		if (inc > 0) {
			v = p->min_value + Math::round((v - p->min_value) / inc) * inc;
		}
	}
	if (v == p->value) {
		return;
	}
	p->value = v;
	layout_dirty = true;
	render_dirty = true;
	if (p_fire_events) {
		fire_panel_event(p, "onvaluechanged");
	}
}

void PanoramaView::panel_set_dialog_variable(PanoramaPanelData *p, const String &p_name, const Variant &p_value) {
	if (!p) {
		return;
	}
	p->dialog_variables[p_name] = p_value;
	// Descendant labels may display it.
	for (KeyValue<uint64_t, PanoramaPanelData *> &E : panels) {
		E.value->paragraph_key = String();
	}
	layout_dirty = true;
	render_dirty = true;
}

void PanoramaView::panel_set_image(PanoramaPanelData *p, const String &p_path) {
	if (!p) {
		return;
	}
	p->image_path = p_path;
	p->image = p_path.is_empty() ? Ref<Texture2D>() : _load_texture(p_path);
	if (!p_path.is_empty() && p->image.is_null()) {
		report_error("Cannot load image '" + p_path + "'", String(), 0, true);
	}
	layout_dirty = true;
	render_dirty = true;
}

PanoramaPanelData *PanoramaView::_get_focus() const {
	return focus_uid ? get_panel_data(focus_uid) : nullptr;
}

void PanoramaView::panel_set_focus(PanoramaPanelData *p) {
	PanoramaPanelData *old = _get_focus();
	if (old == p) {
		return;
	}
	if (old) {
		old->focus = false;
		_mark_style_dirty(old);
		for (PanoramaPanelData *a = old->parent; a; a = a->parent) {
			a->descendant_focus = false;
			_mark_style_dirty(a);
		}
		if (old->type == StringName("DropDown") && old->open) {
			old->open = false;
		}
		focus_uid = 0;
		_update_ime(nullptr);
		const uint64_t new_uid = p ? p->uid : 0;
		fire_panel_event(old, "onblur");
		// onblur may have deleted the new target, or moved focus itself.
		p = new_uid ? get_panel_data(new_uid) : nullptr;
		if (!p || p->deleted || _get_focus()) {
			return;
		}
	} else if (p && p->deleted) {
		return;
	}
	if (p) {
		focus_uid = p->uid;
		p->focus = true;
		_mark_style_dirty(p);
		for (PanoramaPanelData *a = p->parent; a; a = a->parent) {
			a->descendant_focus = true;
			_mark_style_dirty(a);
		}
		_update_ime(p);
		fire_panel_event(p, "onfocus");
	}
}

void PanoramaView::panel_set_scroll(PanoramaPanelData *p, const Vector2 &p_offset) {
	if (!p) {
		return;
	}
	p->scroll_offset = p_offset;
	layout_dirty = true;
	render_dirty = true;
}

void PanoramaView::panel_select_option(PanoramaPanelData *p_dropdown, const String &p_option_id, bool p_fire_events) {
	if (!p_dropdown) {
		return;
	}
	PanoramaPanelData *menu = nullptr;
	PanoramaPanelData *label = nullptr;
	for (PanoramaPanelData *c : p_dropdown->children) {
		if (c->internal && c->has_class("DropDownMenu")) {
			menu = c;
		} else if (c->internal && c->has_class("DropDownSelected")) {
			label = c;
		}
	}
	if (!menu) {
		return;
	}
	PanoramaPanelData *option = nullptr;
	for (PanoramaPanelData *o : menu->children) {
		bool sel = o->id == p_option_id;
		if (sel) {
			option = o;
		}
		if (o->selected != sel) {
			o->selected = sel;
			_mark_style_dirty(o);
		}
	}
	if (!option) {
		return;
	}
	bool changed = p_dropdown->selected_option != p_option_id;
	p_dropdown->selected_option = p_option_id;
	if (label) {
		panel_set_text(label, option->text_source);
	}
	if (changed && p_fire_events) {
		fire_panel_event(p_dropdown, "oninputsubmit");
	}
}

void PanoramaView::panel_set_parent(PanoramaPanelData *p, PanoramaPanelData *p_parent) {
	if (!p || !p_parent || p == root || p->parent == p_parent) {
		return;
	}
	for (PanoramaPanelData *a = p_parent; a; a = a->parent) {
		if (a == p) {
			return; // Would create a cycle.
		}
	}
	if (p->parent) {
		p->parent->children.erase(p);
	}
	p->parent = p_parent;
	p_parent->children.push_back(p);
	if (p->canvas_item.is_valid()) {
		RenderingServer::get_singleton()->canvas_item_set_parent(p->canvas_item, p_parent->canvas_item);
	}
	_mark_style_dirty(p);
	structure_dirty = true;
}

void PanoramaView::panel_move_child(PanoramaPanelData *p_parent, PanoramaPanelData *p_child, int p_index) {
	if (!p_parent || !p_child || p_child->parent != p_parent) {
		return;
	}
	p_parent->children.erase(p_child);
	p_index = CLAMP(p_index, 0, int(p_parent->children.size()));
	p_parent->children.insert(p_index, p_child);
	_mark_style_dirty(p_parent);
}

Rect2 PanoramaView::panel_get_view_rect(const PanoramaPanelData *p) const {
	if (!p) {
		return Rect2();
	}
	// Layout position (before CSS transforms), mapped to the viewport's pixels so that the rect can be
	// used for input events and screenshots (design_size scaling and the layer's offset included).
	Vector2 pos = p->rect.position;
	for (const PanoramaPanelData *a = p->parent; a; a = a->parent) {
		pos += a->rect.position - a->scroll_offset;
	}
	return _get_screen_transform().xform(Rect2(pos, p->rect.size));
}

Dictionary PanoramaView::panel_to_dict(const PanoramaPanelData *p, bool p_styles, int p_depth) const {
	Dictionary d;
	if (!p) {
		return d;
	}
	d["id"] = p->id;
	d["type"] = String(p->type);
	if (p->html_tag != StringName()) {
		d["tag"] = String(p->html_tag);
	}
	PackedStringArray classes;
	for (const StringName &c : p->classes) {
		classes.push_back(c);
	}
	d["classes"] = classes;
	d["text"] = panel_get_display_text(p);
	Rect2 r = panel_get_view_rect(p);
	Dictionary rect;
	rect["x"] = r.position.x;
	rect["y"] = r.position.y;
	rect["w"] = r.size.x;
	rect["h"] = r.size.y;
	d["rect"] = rect;
	d["visible"] = is_visible() && p->is_effectively_visible();
	d["enabled"] = p->is_effectively_enabled();
	if (p->internal) {
		d["internal"] = true;
	}
	if (p->selected) {
		d["selected"] = true;
	}
	if (p->focus) {
		d["focus"] = true;
	}
	static const StringName slider = "Slider", progress = "ProgressBar", entry = "TextEntry", dropdown = "DropDown";
	if (p->type == slider || p->type == progress) {
		d["value"] = p->value;
	} else if (p->type == entry) {
		d["value"] = p->text_source;
	} else if (p->type == dropdown) {
		d["value"] = p->selected_option;
	}
	if (p_styles) {
		d["style"] = panorama_style_to_dict(p->style);
	}
	Array children;
	if (p_depth < 256) {
		for (const PanoramaPanelData *c : p->children) {
			children.push_back(panel_to_dict(c, p_styles, p_depth + 1));
		}
	}
	d["children"] = children;
	return d;
}

// ---------------------------------------------------------------------------
// Styles
// ---------------------------------------------------------------------------

bool PanoramaView::_simple_matches(const PanoramaSimpleSelector &s, const PanoramaPanelData *p) const {
	if (s.never_matches) {
		return false;
	}
	if (s.type != StringName() && s.type != p->type && s.type != p->html_tag) {
		return false;
	}
	if (s.id != StringName() && String(s.id) != p->id) {
		return false;
	}
	for (const StringName &c : s.classes) {
		if (!p->has_class(c)) {
			return false;
		}
	}
	for (const PanoramaAttributeSelector &a : s.attributes) {
		const String *value = p->attributes.getptr(a.name);
		if (!value) {
			return false;
		}
		bool ok = true;
		switch (a.op) {
			case PanoramaAttributeSelector::EXISTS:
				break;
			case PanoramaAttributeSelector::EQUALS:
				ok = *value == a.value;
				break;
			case PanoramaAttributeSelector::PREFIX:
				ok = !a.value.is_empty() && value->begins_with(a.value);
				break;
			case PanoramaAttributeSelector::SUFFIX:
				ok = !a.value.is_empty() && value->ends_with(a.value);
				break;
			case PanoramaAttributeSelector::CONTAINS:
				ok = !a.value.is_empty() && value->contains(a.value);
				break;
			case PanoramaAttributeSelector::WORD:
				ok = false;
				for (const String &word : value->split(" ", false)) {
					ok = ok || word == a.value;
				}
				break;
		}
		if (!ok) {
			return false;
		}
	}
	if (s.pseudo) {
		if ((s.pseudo & PANORAMA_PSEUDO_ROOT) && p->parent) {
			return false;
		}
		if (s.pseudo & (PANORAMA_PSEUDO_FIRST_CHILD | PANORAMA_PSEUDO_LAST_CHILD)) {
			if (p->parent) {
				const PanoramaPanelData *first = nullptr, *last = nullptr;
				for (const PanoramaPanelData *c : p->parent->children) {
					if (!c->internal) {
						first = first ? first : c;
						last = c;
					}
				}
				if (((s.pseudo & PANORAMA_PSEUDO_FIRST_CHILD) && first != p) || ((s.pseudo & PANORAMA_PSEUDO_LAST_CHILD) && last != p)) {
					return false;
				}
			}
		}
		if (s.pseudo & PANORAMA_PSEUDO_EMPTY) {
			for (const PanoramaPanelData *c : p->children) {
				if (!c->internal) {
					return false;
				}
			}
		}
		if ((s.pseudo & PANORAMA_PSEUDO_HOVER) && !p->hover) {
			return false;
		}
		if ((s.pseudo & PANORAMA_PSEUDO_ACTIVE) && !p->active) {
			return false;
		}
		if ((s.pseudo & PANORAMA_PSEUDO_FOCUS) && !p->focus) {
			return false;
		}
		if ((s.pseudo & PANORAMA_PSEUDO_SELECTED) && !p->selected) {
			return false;
		}
		bool enabled = p->is_effectively_enabled();
		if ((s.pseudo & PANORAMA_PSEUDO_DISABLED) && enabled) {
			return false;
		}
		if ((s.pseudo & PANORAMA_PSEUDO_ENABLED) && !enabled) {
			return false;
		}
		if ((s.pseudo & PANORAMA_PSEUDO_DESCENDANTFOCUS) && !(p->descendant_focus || p->focus)) {
			return false;
		}
	}
	return true;
}

static bool _match_from(const PanoramaView *p_view, bool (PanoramaView::*p_simple)(const PanoramaSimpleSelector &, const PanoramaPanelData *) const, const PanoramaSelector &p_sel, int p_index, const PanoramaPanelData *p_panel) {
	// p_sel.parts[p_index] already matched p_panel; match parts [0, p_index) against ancestors.
	if (p_index == 0) {
		return true;
	}
	uint8_t comb = p_sel.combinators[p_index - 1];
	const PanoramaSimpleSelector &prev = p_sel.parts[p_index - 1];
	if (comb >= 2) {
		// Sibling combinators: + needs the previous sibling, ~ any earlier sibling.
		if (!p_panel->parent) {
			return false;
		}
		const PanoramaPanelData *previous = nullptr;
		for (const PanoramaPanelData *c : p_panel->parent->children) {
			if (c == p_panel) {
				break;
			}
			if (c->internal) {
				continue;
			}
			if (comb == 3 && (p_view->*p_simple)(prev, c) && _match_from(p_view, p_simple, p_sel, p_index - 1, c)) {
				return true;
			}
			previous = c;
		}
		return comb == 2 && previous && (p_view->*p_simple)(prev, previous) && _match_from(p_view, p_simple, p_sel, p_index - 1, previous);
	}
	if (comb == 1) {
		const PanoramaPanelData *parent = p_panel->parent;
		return parent && (p_view->*p_simple)(prev, parent) && _match_from(p_view, p_simple, p_sel, p_index - 1, parent);
	}
	for (const PanoramaPanelData *a = p_panel->parent; a; a = a->parent) {
		if ((p_view->*p_simple)(prev, a) && _match_from(p_view, p_simple, p_sel, p_index - 1, a)) {
			return true;
		}
	}
	return false;
}

bool PanoramaView::_selector_matches(const PanoramaSelector &p_selector, const PanoramaPanelData *p_panel) const {
	if (p_selector.parts.is_empty()) {
		return false;
	}
	int last = p_selector.parts.size() - 1;
	if (!_simple_matches(p_selector.parts[last], p_panel)) {
		return false;
	}
	return _match_from(this, &PanoramaView::_simple_matches, p_selector, last, p_panel);
}

namespace {
struct MatchedRule {
	int origin = 0;
	uint32_t specificity = 0;
	int order = 0;
	const Vector<PanoramaDeclaration> *declarations = nullptr;
};
struct MatchedRuleCompare {
	bool operator()(const MatchedRule &a, const MatchedRule &b) const {
		if (a.origin != b.origin) {
			return a.origin < b.origin;
		}
		if (a.specificity != b.specificity) {
			return a.specificity < b.specificity;
		}
		return a.order < b.order;
	}
};
} // namespace

void PanoramaView::_compute_base_style(PanoramaPanelData *p, const PanoramaComputedStyle *p_parent_style, PanoramaComputedStyle &r_style) {
	r_style = PanoramaComputedStyle();
	if (p_parent_style) {
		r_style.inherit_from(*p_parent_style);
	} else {
		r_style.font_size = panorama_theme_default_font_size();
	}
	LocalVector<MatchedRule> matched;
	int order = 0;
	auto collect = [&](const Ref<PanoramaStyleSheet> &p_sheet, int p_origin) {
		for (const PanoramaRule &rule : p_sheet->rules) {
			uint32_t best = 0;
			bool any = false;
			for (const PanoramaSelector &sel : rule.selectors) {
				if (_selector_matches(sel, p)) {
					best = MAX(best, sel.specificity);
					any = true;
				}
			}
			if (any) {
				MatchedRule m;
				m.origin = p_origin;
				m.specificity = best;
				m.order = order;
				m.declarations = &rule.declarations;
				matched.push_back(m);
			}
			order++;
		}
	};
	collect(PanoramaStyleSheet::get_default_stylesheet(), 0);
	if (p->html_tag != StringName()) {
		collect(PanoramaStyleSheet::get_html_default_stylesheet(), 0);
	}
	// Style sheets of every enclosing layout, outermost first.
	LocalVector<const PanoramaPanelData *> chain;
	for (const PanoramaPanelData *a = p; a; a = a->parent) {
		if (!a->stylesheets.is_empty()) {
			chain.push_back(a);
		}
	}
	for (int i = int(chain.size()) - 1; i >= 0; i--) {
		for (const Ref<PanoramaStyleSheet> &sheet : chain[i]->stylesheets) {
			collect(sheet, 1);
		}
	}
	matched.sort_custom<MatchedRuleCompare>();
	// Custom properties (--name) cascade like any other declaration and are inherited.
	Ref<PanoramaCustomProperties> own_custom;
	auto collect_custom = [&](const PanoramaDeclaration &d) {
		if (!d.is_custom) {
			return;
		}
		if (own_custom.is_null()) {
			own_custom.instantiate();
			if (r_style.custom_properties.is_valid()) {
				own_custom->values = r_style.custom_properties->values;
			}
		}
		String name = d.property;
		String value = d.value;
		if (d.has_var && !panorama_substitute_vars(value, own_custom.ptr(), value)) {
			own_custom->values.erase(name);
			return;
		}
		own_custom->values[name] = value;
	};
	for (const MatchedRule &m : matched) {
		for (const PanoramaDeclaration &d : *m.declarations) {
			collect_custom(d);
		}
	}
	for (const PanoramaDeclaration &d : p->inline_style) {
		collect_custom(d);
	}
	if (own_custom.is_valid()) {
		r_style.custom_properties = own_custom;
	}
	const PanoramaCustomProperties *vars = r_style.custom_properties.ptr();
	for (const MatchedRule &m : matched) {
		for (const PanoramaDeclaration &d : *m.declarations) {
			panorama_apply_declaration(r_style, d, vars);
		}
	}
	for (const PanoramaDeclaration &d : p->inline_style) {
		panorama_apply_declaration(r_style, d, vars);
	}
	// Widget state that is expressed as style.
	if (p->internal && p->has_class("DropDownMenu") && p->parent && !p->parent->open) {
		r_style.visible = false;
	}
}

void PanoramaView::_start_transitions(PanoramaPanelData *p, const PanoramaComputedStyle &p_old, const PanoramaComputedStyle &p_new) {
	if (p_new.transition_property.is_empty()) {
		return;
	}
	int count;
	const PanoramaPropertyInfo *table = panorama_get_property_table(count);
	for (int i = 0; i < count; i++) {
		StringName prop = table[i].name;
		if (!panorama_is_animatable(prop)) {
			continue;
		}
		int index = -1;
		for (int j = 0; j < p_new.transition_property.size(); j++) {
			if (p_new.transition_property[j] == prop || p_new.transition_property[j] == StringName("all")) {
				index = j;
			}
		}
		if (index < 0) {
			continue;
		}
		Variant from = panorama_get_anim_value(p->has_style ? p->style : p_old, prop);
		Variant to = panorama_get_anim_value(p_new, prop);
		Variant old_target = panorama_get_anim_value(p_old, prop);
		if (from.get_type() == Variant::NIL || to.get_type() == Variant::NIL || old_target == to) {
			continue;
		}
		float duration = p_new.transition_duration.is_empty() ? 0.0f : p_new.transition_duration[index % p_new.transition_duration.size()];
		float delay = p_new.transition_delay.is_empty() ? 0.0f : p_new.transition_delay[index % p_new.transition_delay.size()];
		if (duration <= 0.0) {
			continue;
		}
		PanoramaTransitionState t;
		t.property = prop;
		t.from = from;
		t.to = to;
		t.start = time + delay;
		t.duration = duration;
		if (!p_new.transition_timing.is_empty()) {
			t.timing = p_new.transition_timing[index % p_new.transition_timing.size()];
		}
		for (int j = p->transitions.size() - 1; j >= 0; j--) {
			if (p->transitions[j].property == prop) {
				p->transitions.remove_at(j);
			}
		}
		p->transitions.push_back(t);
	}
}

void PanoramaView::_update_animation_states(PanoramaPanelData *p, const PanoramaComputedStyle &p_old) {
	const PanoramaComputedStyle &s = p->base_style;
	if (p->has_style && s.animation_name == p_old.animation_name) {
		return;
	}
	p->animations.clear();
	for (int i = 0; i < s.animation_name.size(); i++) {
		PanoramaAnimationState a;
		a.name = s.animation_name[i];
		float delay = s.animation_delay.is_empty() ? 0.0f : s.animation_delay[i % s.animation_delay.size()];
		a.start = time + delay;
		if (!_find_keyframes(p, a.name)) {
			report_error("Unknown @keyframes '" + a.name + "'", String(), 0, true);
		}
		p->animations.push_back(a);
	}
}

const PanoramaKeyframes *PanoramaView::_find_keyframes(const PanoramaPanelData *p, const String &p_name) const {
	for (const PanoramaPanelData *a = p; a; a = a->parent) {
		for (int i = a->stylesheets.size() - 1; i >= 0; i--) {
			const PanoramaKeyframes *k = a->stylesheets[i]->keyframes.getptr(p_name);
			if (k) {
				return k;
			}
		}
	}
	return nullptr;
}

bool PanoramaView::_apply_dynamic_style(PanoramaPanelData *p) {
	if (p->transitions.is_empty() && p->animations.is_empty()) {
		p->style = p->base_style;
		return false;
	}
	PanoramaComputedStyle s = p->base_style;
	bool active = false;
	for (int i = 0; i < p->animations.size(); i++) {
		PanoramaAnimationState &a = p->animations.write[i];
		if (a.finished) {
			continue;
		}
		const PanoramaKeyframes *kf = _find_keyframes(p, a.name);
		const PanoramaComputedStyle &b = p->base_style;
		float duration = b.animation_duration.is_empty() ? 0.0f : b.animation_duration[i % b.animation_duration.size()];
		if (!kf || kf->frames.is_empty() || duration <= 0.0) {
			continue;
		}
		double elapsed = time - a.start;
		active = true;
		if (elapsed < 0.0) {
			continue;
		}
		float count = b.animation_iteration_count.is_empty() ? 1.0f : b.animation_iteration_count[i % b.animation_iteration_count.size()];
		int direction = b.animation_direction.is_empty() ? 0 : b.animation_direction[i % b.animation_direction.size()];
		PanoramaTiming timing;
		if (!b.animation_timing.is_empty()) {
			timing = b.animation_timing[i % b.animation_timing.size()];
		}
		double progress = elapsed / duration;
		if (count >= 0.0 && progress >= count) {
			a.finished = true;
			continue;
		}
		int iteration = int(Math::floor(progress));
		double local = progress - iteration;
		bool reverse = direction == 1 || (direction == 2 && (iteration % 2) == 1) || (direction == 3 && (iteration % 2) == 0);
		if (reverse) {
			local = 1.0 - local;
		}
		// Frames with implicit from/to.
		Vector<PanoramaKeyframe> frames = kf->frames;
		if (frames[0].offset > 0.0) {
			PanoramaKeyframe f;
			f.offset = 0.0;
			frames.insert(0, f);
		}
		if (frames[frames.size() - 1].offset < 1.0) {
			PanoramaKeyframe f;
			f.offset = 1.0;
			frames.push_back(f);
		}
		int k = 0;
		while (k < frames.size() - 2 && local >= frames[k + 1].offset) {
			k++;
		}
		const PanoramaKeyframe &fa = frames[k];
		const PanoramaKeyframe &fb = frames[k + 1];
		float span = fb.offset - fa.offset;
		float seg = span > 0.0 ? CLAMP(float((local - fa.offset) / span), 0.0f, 1.0f) : 1.0f;
		float eased = timing.apply(seg);
		PanoramaComputedStyle sa = s, sb = s;
		for (const PanoramaDeclaration &d : fa.declarations) {
			panorama_apply_property(sa, d.property, d.value);
		}
		for (const PanoramaDeclaration &d : fb.declarations) {
			panorama_apply_property(sb, d.property, d.value);
		}
		HashSet<StringName> props;
		for (const PanoramaDeclaration &d : fa.declarations) {
			props.insert(d.property);
		}
		for (const PanoramaDeclaration &d : fb.declarations) {
			props.insert(d.property);
		}
		for (const StringName &prop : props) {
			if (panorama_is_animatable(prop)) {
				Variant va = panorama_get_anim_value(sa, prop);
				Variant vb = panorama_get_anim_value(sb, prop);
				if (va.get_type() != Variant::NIL && vb.get_type() != Variant::NIL) {
					panorama_set_anim_value(s, prop, panorama_interpolate(va, vb, eased));
					continue;
				}
			}
		}
		for (const PanoramaDeclaration &d : fa.declarations) {
			if (!panorama_is_animatable(d.property)) {
				panorama_apply_property(s, d.property, d.value);
			}
		}
	}
	for (int i = p->transitions.size() - 1; i >= 0; i--) {
		const PanoramaTransitionState &t = p->transitions[i];
		double elapsed = time - t.start;
		if (elapsed >= t.duration) {
			p->transitions.remove_at(i);
			continue;
		}
		active = true;
		float f = elapsed <= 0.0 ? 0.0f : t.timing.apply(float(elapsed / t.duration));
		panorama_set_anim_value(s, t.property, panorama_interpolate(t.from, t.to, f));
	}
	p->style = s;
	return active;
}

void PanoramaView::_update_styles(PanoramaPanelData *p, const PanoramaComputedStyle *p_parent_style, float p_parent_scale, bool p_force) {
	bool recompute = p_force || p->style_dirty || !p->has_style;
	if (recompute) {
		PanoramaComputedStyle old = p->base_style;
		PanoramaComputedStyle computed;
		_compute_base_style(p, p_parent_style, computed);
		bool had_style = p->has_style;
		if (had_style) {
			_start_transitions(p, old, computed);
			if (computed.sound != old.sound && !computed.sound.is_empty()) {
				_play_sound(computed.sound);
			}
			if (old.sound_out != computed.sound_out && !old.sound_out.is_empty()) {
				_play_sound(old.sound_out);
			}
		}
		p->base_style = computed;
		_update_animation_states(p, old);
		p->has_style = true;
		p->style_dirty = false;
		p->paragraph_key = String();
		_apply_dynamic_style(p);
	}
	p->scale = p_parent_scale * p->style.ui_scale;
	for (uint32_t i = 0; i < p->children.size(); i++) {
		_update_styles(p->children[i], &p->style, p->scale, recompute);
	}
}

void PanoramaView::ensure_updated() {
	if (!root) {
		return;
	}
	Size2 base;
	if (forced_viewport_size.x > 0 && forced_viewport_size.y > 0) {
		base = forced_viewport_size;
	} else if (is_inside_tree()) {
		base = get_viewport_size();
	} else {
		base = Size2(1152, 648);
	}
	float scale = 1.0;
	if (design_size.y > 0) {
		scale = base.y / float(design_size.y);
	} else if (design_size.x > 0) {
		scale = base.x / float(design_size.x);
	}
	scale = MAX(scale, 0.01f);
	Size2 size = base / scale;
	if (size != layout_size || scale != view_scale) {
		layout_size = size;
		view_scale = scale;
		layout_dirty = true;
		render_dirty = true;
	}
	bool styles_dirty = false;
	for (const KeyValue<uint64_t, PanoramaPanelData *> &E : panels) {
		if (E.value->style_dirty || !E.value->has_style) {
			styles_dirty = true;
			break;
		}
	}
	if (styles_dirty) {
		_update_styles(root, nullptr, 1.0, false);
	}
	// Running transitions and animations.
	bool animating = false;
	for (KeyValue<uint64_t, PanoramaPanelData *> &E : panels) {
		PanoramaPanelData *p = E.value;
		if (p->transitions.is_empty() && p->animations.is_empty()) {
			continue;
		}
		bool running = !p->transitions.is_empty();
		for (const PanoramaAnimationState &a : p->animations) {
			running = running || !a.finished;
		}
		if (running) {
			// Render one more frame after the last step so that the final value shows.
			_apply_dynamic_style(p);
			animating = true;
		}
	}
	if (animating) {
		layout_dirty = true;
		render_dirty = true;
	}
	if (layout_dirty) {
		Size2 root_size = _compute_size(root, layout_size);
		Vector2 pos;
		const PanoramaComputedStyle &s = root->style;
		float ml = s.margin[PANORAMA_LEFT].type == PanoramaLength::PERCENT ? layout_size.x * s.margin[PANORAMA_LEFT].value / 100.0 : s.margin[PANORAMA_LEFT].value;
		float mt = s.margin[PANORAMA_TOP].type == PanoramaLength::PERCENT ? layout_size.y * s.margin[PANORAMA_TOP].value / 100.0 : s.margin[PANORAMA_TOP].value;
		pos = Vector2(ml, mt);
		if (s.horizontal_align == 1) {
			pos.x = (layout_size.x - root_size.x) * 0.5;
		} else if (s.horizontal_align == 2) {
			pos.x = layout_size.x - root_size.x;
		}
		if (s.vertical_align == 1) {
			pos.y = (layout_size.y - root_size.y) * 0.5;
		} else if (s.vertical_align == 2) {
			pos.y = layout_size.y - root_size.y;
		}
		_arrange(root, Rect2(pos, root_size));
		layout_dirty = false;
		render_dirty = true;
	}
	if (render_dirty && root_item.is_valid()) {
		RenderingServer::get_singleton()->canvas_item_set_transform(root_item, Transform2D().scaled(Vector2(view_scale, view_scale)));
		_render_panel(root, Transform2D(), 0);
		render_dirty = false;
	} else if (render_dirty && !root_item.is_valid()) {
		// Not in a tree: still compute global transforms for hit testing.
		_render_panel(root, Transform2D(), 0);
		render_dirty = false;
	}
	structure_dirty = false;
}

// ---------------------------------------------------------------------------
// Bound API
// ---------------------------------------------------------------------------

void PanoramaView::set_layout(const String &p_path) {
	if (layout_path == p_path) {
		return;
	}
	layout_path = p_path;
	if (is_inside_tree()) {
		if (p_path.is_empty()) {
			_clear();
		} else {
			_load_root(p_path);
		}
	}
}

String PanoramaView::get_layout() const {
	return layout_path;
}

void PanoramaView::set_hot_reload(bool p_enabled) {
	hot_reload = p_enabled;
}

bool PanoramaView::is_hot_reload_enabled() const {
	return hot_reload;
}

void PanoramaView::set_design_size(const Vector2i &p_size) {
	design_size = p_size;
	layout_dirty = true;
	render_dirty = true;
}

Vector2i PanoramaView::get_design_size() const {
	return design_size;
}

Error PanoramaView::load_layout(const String &p_path) {
	layout_path = p_path;
	return _load_root(p_path);
}

void PanoramaView::reload() {
	if (layout_path.is_empty()) {
		return;
	}
	errors.clear();
	_load_root(layout_path);
}

void PanoramaView::unload() {
	_clear();
}

Variant PanoramaView::run_script(const String &p_source) {
	if (!root) {
		root = create_panel_data("Panel", nullptr, String());
	}
	PanoramaScriptContext *ctx = root->script_context;
	if (!ctx) {
		ctx = script_host->create_context(root, layout_path);
		root->script_context = ctx;
	}
	Variant result = script_host->eval(ctx, p_source, "<run_script>");
	ensure_updated();
	return result;
}

Array PanoramaView::query(const String &p_selector) {
	ensure_updated();
	Array out;
	LocalVector<PanoramaPanelData *> found;
	String err;
	query_data(p_selector, nullptr, found, &err);
	if (!err.is_empty()) {
		report_error("Invalid selector: " + err, String(), 0);
	}
	for (PanoramaPanelData *p : found) {
		out.push_back(make_handle(p));
	}
	return out;
}

Ref<PanoramaPanel> PanoramaView::find_panel(const String &p_id) {
	return make_handle(find_panel_data(p_id));
}

Ref<PanoramaPanel> PanoramaView::get_root_panel() {
	return make_handle(root);
}

Dictionary PanoramaView::dump_tree(bool p_include_computed_styles) {
	ensure_updated();
	if (!root) {
		return Dictionary();
	}
	Dictionary d = panel_to_dict(root, p_include_computed_styles);
	d["layout_file"] = layout_path;
	Dictionary vp;
	vp["w"] = layout_size.x;
	vp["h"] = layout_size.y;
	vp["scale"] = view_scale;
	d["viewport"] = vp;
	return d;
}

void PanoramaView::dispatch_event(const String &p_event, const String &p_panel_id, const Array &p_args) {
	PanoramaPanelData *p = p_panel_id.is_empty() ? root : find_panel_data(p_panel_id);
	if (!p && !p_panel_id.is_empty()) {
		report_error("dispatch_event: no panel with id '" + p_panel_id + "'", String(), 0);
		return;
	}
	dispatch_event_internal(p_event, p, p_args);
	ensure_updated();
}

void PanoramaView::send_event(const String &p_name, const Variant &p_data) {
	deliver_game_event(p_name, p_data);
	ensure_updated();
}

bool PanoramaView::simulate_click(const String &p_panel_id) {
	ensure_updated();
	PanoramaPanelData *p = find_panel_data(p_panel_id);
	if (!p || !is_visible() || !p->is_effectively_visible() || !p->is_effectively_enabled()) {
		return false;
	}
	PanoramaPanelData *target = _find_activatable(p);
	if (!target) {
		target = p;
	}
	if (target->accepts_focus) {
		panel_set_focus(target);
	}
	uint64_t uid = target->uid;
	pointer_target_uid = p->uid;
	_set_pressed(target, true);
	if (!get_panel_data(uid)) {
		return true;
	}
	_set_pressed(nullptr, false);
	bool r = activate_panel(get_panel_data(uid));
	if (PanoramaPanelData *still = get_panel_data(uid)) {
		fire_panel_event(still, "onmouseactivate");
	}
	ensure_updated();
	return r || get_panel_data(uid) == nullptr;
}

void PanoramaView::simulate_key(int p_keycode, bool p_pressed) {
	Ref<InputEventKey> k;
	k.instantiate();
	k->set_keycode(Key(p_keycode));
	k->set_physical_keycode(Key(p_keycode));
	k->set_pressed(p_pressed);
	if (p_pressed && p_keycode >= 32 && p_keycode < 127) {
		char32_t c = p_keycode;
		if (c >= 'A' && c <= 'Z') {
			c = c - 'A' + 'a';
		}
		k->set_unicode(c);
	}
	ensure_updated();
	_handle_input(k);
	ensure_updated();
}

void PanoramaView::simulate_text(const String &p_text) {
	ensure_updated();
	PanoramaPanelData *f = _get_focus();
	if (!f || f->type != StringName("TextEntry")) {
		report_error("simulate_text: no TextEntry has focus", String(), 0, true);
		return;
	}
	_text_entry_insert(f, p_text);
	ensure_updated();
}

void PanoramaView::update_layout(const Vector2i &p_viewport_size) {
	if (p_viewport_size.x > 0 && p_viewport_size.y > 0) {
		forced_viewport_size = p_viewport_size;
	}
	layout_dirty = true;
	ensure_updated();
}

Ref<Image> PanoramaView::render_to_image(const Vector2i &p_size) {
	Vector2i size = p_size;
	if (size.x <= 0 || size.y <= 0) {
		// Default to the size the view is laid out at.
		ensure_updated();
		size = Vector2i(Math::round(layout_size.x * view_scale), Math::round(layout_size.y * view_scale));
	}
	ERR_FAIL_COND_V_MSG(size.x <= 0 || size.y <= 0 || size.x > 16384 || size.y > 16384, Ref<Image>(), "render_to_image: invalid size.");
	String method = OS::get_singleton()->get_current_rendering_method();
	bool headless = DisplayServer::get_singleton() == nullptr || DisplayServer::get_singleton()->get_name() == "headless" || method == "dummy" || method.is_empty();
	if (headless) {
		ERR_FAIL_V_MSG(Ref<Image>(), "render_to_image needs a rendering driver; it is not available with --headless (use --background instead).");
	}
	ERR_FAIL_COND_V_MSG(!is_inside_tree(), Ref<Image>(), "render_to_image: the PanoramaView must be inside the scene tree.");
	SubViewport *svp = memnew(SubViewport);
	svp->set_size(size);
	svp->set_transparent_background(true);
	svp->set_disable_3d(true);
	svp->set_update_mode(SubViewport::UPDATE_ALWAYS);
	add_child(svp, false, INTERNAL_MODE_BACK);
	Vector2i old_forced = forced_viewport_size;
	forced_viewport_size = size;
	layout_dirty = true;
	ensure_updated();
	RenderingServer *rs = RenderingServer::get_singleton();
	rs->canvas_item_set_parent(root_item, svp->get_world_2d()->get_canvas());
	rs->draw(false);
	Ref<Image> img;
	Ref<Texture2D> tex = svp->get_texture();
	if (tex.is_valid()) {
		img = tex->get_image();
	}
	rs->canvas_item_set_parent(root_item, get_canvas());
	remove_child(svp);
	memdelete(svp);
	forced_viewport_size = old_forced;
	layout_dirty = true;
	ensure_updated();
	if (img.is_null()) {
		ERR_PRINT("render_to_image: the renderer returned no image.");
	}
	return img;
}

Array PanoramaView::get_errors() const {
	Array out;
	for (const PanoramaDiagnostic &d : errors) {
		Dictionary e = d.to_dict();
		e["severity"] = d.warning ? "warning" : "error";
		out.push_back(e);
	}
	return out;
}

void PanoramaView::clear_errors() {
	errors.clear();
}

bool PanoramaView::handle_input_event(const Ref<InputEvent> &p_event) {
	if (!root || !is_visible() || p_event.is_null()) {
		return false;
	}
	ensure_updated();
	return _handle_input(p_event);
}

void PanoramaView::input(const Ref<InputEvent> &p_event) {
	if (handle_input_event(p_event)) {
		Viewport *vp = Node::get_viewport();
		if (vp) {
			vp->set_input_as_handled();
		}
	}
}

void PanoramaView::_bind_methods() {
	ClassDB::bind_method(D_METHOD("set_layout", "path"), &PanoramaView::set_layout);
	ClassDB::bind_method(D_METHOD("get_layout"), &PanoramaView::get_layout);
	ClassDB::bind_method(D_METHOD("set_hot_reload", "enabled"), &PanoramaView::set_hot_reload);
	ClassDB::bind_method(D_METHOD("is_hot_reload_enabled"), &PanoramaView::is_hot_reload_enabled);
	ClassDB::bind_method(D_METHOD("set_design_size", "size"), &PanoramaView::set_design_size);
	ClassDB::bind_method(D_METHOD("get_design_size"), &PanoramaView::get_design_size);

	ClassDB::bind_method(D_METHOD("load_layout", "path"), &PanoramaView::load_layout);
	ClassDB::bind_method(D_METHOD("reload"), &PanoramaView::reload);
	ClassDB::bind_method(D_METHOD("unload"), &PanoramaView::unload);
	ClassDB::bind_method(D_METHOD("run_script", "source"), &PanoramaView::run_script);
	ClassDB::bind_method(D_METHOD("query", "selector"), &PanoramaView::query);
	ClassDB::bind_method(D_METHOD("find_panel", "id"), &PanoramaView::find_panel);
	ClassDB::bind_method(D_METHOD("get_root_panel"), &PanoramaView::get_root_panel);
	ClassDB::bind_method(D_METHOD("dump_tree", "include_computed_styles"), &PanoramaView::dump_tree, DEFVAL(false));
	ClassDB::bind_method(D_METHOD("dispatch_event", "event_name", "panel_id", "args"), &PanoramaView::dispatch_event, DEFVAL(Array()));
	ClassDB::bind_method(D_METHOD("send_event", "name", "data"), &PanoramaView::send_event);
	ClassDB::bind_method(D_METHOD("simulate_click", "panel_id"), &PanoramaView::simulate_click);
	ClassDB::bind_method(D_METHOD("simulate_key", "keycode", "pressed"), &PanoramaView::simulate_key);
	ClassDB::bind_method(D_METHOD("simulate_text", "text"), &PanoramaView::simulate_text);
	ClassDB::bind_method(D_METHOD("handle_input_event", "event"), &PanoramaView::handle_input_event);
	ClassDB::bind_method(D_METHOD("update_layout", "viewport_size"), &PanoramaView::update_layout, DEFVAL(Vector2i()));
	ClassDB::bind_method(D_METHOD("render_to_image", "size"), &PanoramaView::render_to_image);
	ClassDB::bind_method(D_METHOD("get_errors"), &PanoramaView::get_errors);
	ClassDB::bind_method(D_METHOD("clear_errors"), &PanoramaView::clear_errors);

	ADD_PROPERTY(PropertyInfo(Variant::STRING, "layout", PROPERTY_HINT_FILE, "*.xml,*.html"), "set_layout", "get_layout");
	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "hot_reload"), "set_hot_reload", "is_hot_reload_enabled");
	ADD_PROPERTY(PropertyInfo(Variant::VECTOR2I, "design_size", PROPERTY_HINT_NONE, "suffix:px"), "set_design_size", "get_design_size");

	ADD_SIGNAL(MethodInfo("layout_loaded", PropertyInfo(Variant::STRING, "path")));
	ADD_SIGNAL(MethodInfo("js_event", PropertyInfo(Variant::STRING, "name"), PropertyInfo(Variant::NIL, "data", PROPERTY_HINT_NONE, "", PROPERTY_USAGE_NIL_IS_VARIANT)));
	ADD_SIGNAL(MethodInfo("script_error", PropertyInfo(Variant::STRING, "message"), PropertyInfo(Variant::STRING, "file"), PropertyInfo(Variant::INT, "line")));
}
