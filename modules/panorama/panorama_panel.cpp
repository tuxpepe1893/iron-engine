/**************************************************************************/
/*  panorama_panel.cpp                                                    */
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

// Panorama UI: PanoramaPanel, a safe script/C# handle to a panel of a PanoramaView.
#include "panorama_panel.h"

#include "panorama_view.h"

#include "core/object/class_db.h"
#include "core/object/object.h"

void PanoramaPanel::setup(const PanoramaView *p_view, uint64_t p_uid) {
	view_id = p_view ? p_view->get_instance_id() : ObjectID();
	uid = p_uid;
}

PanoramaView *PanoramaPanel::get_view() const {
	return ObjectDB::get_instance<PanoramaView>(view_id);
}

PanoramaPanelData *PanoramaPanel::get_data() const {
	PanoramaView *view = get_view();
	return view ? view->get_panel_data(uid) : nullptr;
}

#define PANEL_DATA_OR(m_ret) \
	PanoramaView *view = get_view(); \
	PanoramaPanelData *p = view ? view->get_panel_data(uid) : nullptr; \
	ERR_FAIL_NULL_V_MSG(p, m_ret, "PanoramaPanel: the panel no longer exists."); \
	(void)view

#define PANEL_DATA() \
	PanoramaView *view = get_view(); \
	PanoramaPanelData *p = view ? view->get_panel_data(uid) : nullptr; \
	ERR_FAIL_NULL_MSG(p, "PanoramaPanel: the panel no longer exists."); \
	(void)view

bool PanoramaPanel::is_valid() const {
	return get_data() != nullptr;
}

String PanoramaPanel::get_id() const {
	PANEL_DATA_OR(String());
	return p->id;
}

String PanoramaPanel::get_panel_type() const {
	PANEL_DATA_OR(String());
	return p->type;
}

PackedStringArray PanoramaPanel::get_classes() const {
	PANEL_DATA_OR(PackedStringArray());
	PackedStringArray r;
	for (const StringName &c : p->classes) {
		r.push_back(c);
	}
	return r;
}

void PanoramaPanel::add_class(const String &p_class) {
	PANEL_DATA();
	view->panel_set_class(p, p_class, true);
}

void PanoramaPanel::remove_class(const String &p_class) {
	PANEL_DATA();
	view->panel_set_class(p, p_class, false);
}

void PanoramaPanel::toggle_class(const String &p_class) {
	PANEL_DATA();
	view->panel_set_class(p, p_class, !p->has_class(p_class));
}

bool PanoramaPanel::has_class(const String &p_class) const {
	PANEL_DATA_OR(false);
	return p->has_class(p_class);
}

void PanoramaPanel::set_text(const String &p_text) {
	PANEL_DATA();
	view->panel_set_text(p, p_text);
}

String PanoramaPanel::get_text() const {
	PANEL_DATA_OR(String());
	if (p->type == StringName("TextEntry")) {
		return p->text_source;
	}
	return view->panel_get_display_text(p);
}

void PanoramaPanel::set_style(const String &p_property, const String &p_value) {
	PANEL_DATA();
	view->panel_set_inline_style(p, p_property, p_value);
}

Dictionary PanoramaPanel::get_computed_style() const {
	PANEL_DATA_OR(Dictionary());
	view->ensure_updated();
	p = view->get_panel_data(uid);
	ERR_FAIL_NULL_V(p, Dictionary());
	return panorama_style_to_dict(p->style);
}

Rect2 PanoramaPanel::get_rect() const {
	PANEL_DATA_OR(Rect2());
	view->ensure_updated();
	p = view->get_panel_data(uid);
	ERR_FAIL_NULL_V(p, Rect2());
	return view->panel_get_view_rect(p);
}

Array PanoramaPanel::get_children() const {
	PANEL_DATA_OR(Array());
	Array r;
	for (PanoramaPanelData *c : p->children) {
		r.push_back(view->make_handle(c));
	}
	return r;
}

Ref<PanoramaPanel> PanoramaPanel::get_parent() const {
	PANEL_DATA_OR(Ref<PanoramaPanel>());
	return view->make_handle(p->parent);
}

bool PanoramaPanel::is_visible() const {
	PANEL_DATA_OR(false);
	return p->visible;
}

void PanoramaPanel::set_visible(bool p_visible) {
	PANEL_DATA();
	view->panel_set_visible(p, p_visible);
}

void PanoramaPanel::set_enabled(bool p_enabled) {
	PANEL_DATA();
	view->panel_set_enabled(p, p_enabled);
}

bool PanoramaPanel::is_enabled() const {
	PANEL_DATA_OR(false);
	return p->enabled;
}

void PanoramaPanel::set_attribute(const String &p_name, const String &p_value) {
	PANEL_DATA();
	view->panel_set_attribute(p, p_name, p_value);
}

String PanoramaPanel::get_attribute(const String &p_name) const {
	PANEL_DATA_OR(String());
	const String *v = p->attributes.getptr(p_name);
	return v ? *v : String();
}

void PanoramaPanel::set_dialog_variable(const String &p_name, const Variant &p_value) {
	PANEL_DATA();
	view->panel_set_dialog_variable(p, p_name, p_value);
}

Ref<PanoramaPanel> PanoramaPanel::create_child(const String &p_type, const String &p_id) {
	PANEL_DATA_OR(Ref<PanoramaPanel>());
	return view->make_handle(view->create_panel_data(p_type, p, p_id));
}

bool PanoramaPanel::load_layout_snippet(const String &p_name) {
	PANEL_DATA_OR(false);
	return view->panel_load_snippet(p, p_name);
}

bool PanoramaPanel::load_layout(const String &p_path) {
	PANEL_DATA_OR(false);
	return view->panel_load_layout(p, p_path);
}

void PanoramaPanel::delete_panel() {
	PANEL_DATA();
	view->delete_panel_data(p);
}

bool PanoramaPanel::is_selected() const {
	PANEL_DATA_OR(false);
	return p->selected;
}

void PanoramaPanel::set_selected(bool p_selected) {
	PANEL_DATA();
	view->panel_set_selected(p, p_selected, true);
}

double PanoramaPanel::get_value() const {
	PANEL_DATA_OR(0.0);
	return p->value;
}

void PanoramaPanel::set_value(double p_value) {
	PANEL_DATA();
	view->panel_set_value(p, p_value, true);
}

bool PanoramaPanel::activate() {
	PANEL_DATA_OR(false);
	return view->activate_panel(p);
}

Dictionary PanoramaPanel::dump(bool p_include_computed_styles) const {
	PANEL_DATA_OR(Dictionary());
	view->ensure_updated();
	p = view->get_panel_data(uid);
	ERR_FAIL_NULL_V(p, Dictionary());
	return view->panel_to_dict(p, p_include_computed_styles);
}

void PanoramaPanel::_bind_methods() {
	ClassDB::bind_method(D_METHOD("is_valid"), &PanoramaPanel::is_valid);
	ClassDB::bind_method(D_METHOD("get_id"), &PanoramaPanel::get_id);
	ClassDB::bind_method(D_METHOD("get_panel_type"), &PanoramaPanel::get_panel_type);
	ClassDB::bind_method(D_METHOD("get_classes"), &PanoramaPanel::get_classes);
	ClassDB::bind_method(D_METHOD("add_class", "class_name"), &PanoramaPanel::add_class);
	ClassDB::bind_method(D_METHOD("remove_class", "class_name"), &PanoramaPanel::remove_class);
	ClassDB::bind_method(D_METHOD("toggle_class", "class_name"), &PanoramaPanel::toggle_class);
	ClassDB::bind_method(D_METHOD("has_class", "class_name"), &PanoramaPanel::has_class);
	ClassDB::bind_method(D_METHOD("set_text", "text"), &PanoramaPanel::set_text);
	ClassDB::bind_method(D_METHOD("get_text"), &PanoramaPanel::get_text);
	ClassDB::bind_method(D_METHOD("set_style", "property", "value"), &PanoramaPanel::set_style);
	ClassDB::bind_method(D_METHOD("get_computed_style"), &PanoramaPanel::get_computed_style);
	ClassDB::bind_method(D_METHOD("get_rect"), &PanoramaPanel::get_rect);
	ClassDB::bind_method(D_METHOD("get_children"), &PanoramaPanel::get_children);
	ClassDB::bind_method(D_METHOD("get_parent"), &PanoramaPanel::get_parent);
	ClassDB::bind_method(D_METHOD("is_visible"), &PanoramaPanel::is_visible);
	ClassDB::bind_method(D_METHOD("set_visible", "visible"), &PanoramaPanel::set_visible);
	ClassDB::bind_method(D_METHOD("set_enabled", "enabled"), &PanoramaPanel::set_enabled);
	ClassDB::bind_method(D_METHOD("is_enabled"), &PanoramaPanel::is_enabled);
	ClassDB::bind_method(D_METHOD("set_attribute", "name", "value"), &PanoramaPanel::set_attribute);
	ClassDB::bind_method(D_METHOD("get_attribute", "name"), &PanoramaPanel::get_attribute);
	ClassDB::bind_method(D_METHOD("set_dialog_variable", "name", "value"), &PanoramaPanel::set_dialog_variable);
	ClassDB::bind_method(D_METHOD("create_child", "type", "id"), &PanoramaPanel::create_child);
	ClassDB::bind_method(D_METHOD("load_layout_snippet", "name"), &PanoramaPanel::load_layout_snippet);
	ClassDB::bind_method(D_METHOD("delete"), &PanoramaPanel::delete_panel);

	ClassDB::bind_method(D_METHOD("is_selected"), &PanoramaPanel::is_selected);
	ClassDB::bind_method(D_METHOD("set_selected", "selected"), &PanoramaPanel::set_selected);
	ClassDB::bind_method(D_METHOD("get_value"), &PanoramaPanel::get_value);
	ClassDB::bind_method(D_METHOD("set_value", "value"), &PanoramaPanel::set_value);
	ClassDB::bind_method(D_METHOD("activate"), &PanoramaPanel::activate);
	ClassDB::bind_method(D_METHOD("load_layout", "path"), &PanoramaPanel::load_layout);
	ClassDB::bind_method(D_METHOD("dump", "include_computed_styles"), &PanoramaPanel::dump, DEFVAL(false));
}
