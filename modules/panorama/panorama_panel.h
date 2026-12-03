/**************************************************************************/
/*  panorama_panel.h                                                      */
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

// Panorama UI: PanoramaPanel, a safe script/C# handle to a panel of a PanoramaView.

#include "core/math/rect2.h"
#include "core/object/object_id.h"
#include "core/object/ref_counted.h"
#include "core/variant/array.h"
#include "core/variant/dictionary.h"

class PanoramaView;
struct PanoramaPanelData;

class PanoramaPanel : public RefCounted {
	GDCLASS(PanoramaPanel, RefCounted);

	ObjectID view_id;
	uint64_t uid = 0;

protected:
	static void _bind_methods();

public:
	void setup(const PanoramaView *p_view, uint64_t p_uid);
	PanoramaPanelData *get_data() const;
	PanoramaView *get_view() const;
	uint64_t get_uid() const { return uid; }

	bool is_valid() const;
	String get_id() const;
	String get_panel_type() const;
	PackedStringArray get_classes() const;
	void add_class(const String &p_class);
	void remove_class(const String &p_class);
	void toggle_class(const String &p_class);
	bool has_class(const String &p_class) const;
	void set_text(const String &p_text);
	String get_text() const;
	void set_style(const String &p_property, const String &p_value);
	Dictionary get_computed_style() const;
	Rect2 get_rect() const;
	Array get_children() const;
	Ref<PanoramaPanel> get_parent() const;
	bool is_visible() const;
	void set_visible(bool p_visible);
	void set_enabled(bool p_enabled);
	bool is_enabled() const;
	void set_attribute(const String &p_name, const String &p_value);
	String get_attribute(const String &p_name) const;
	void set_dialog_variable(const String &p_name, const Variant &p_value);
	Ref<PanoramaPanel> create_child(const String &p_type, const String &p_id);
	bool load_layout_snippet(const String &p_name);
	void delete_panel();
	// Additions beyond the base contract.
	bool is_selected() const;
	void set_selected(bool p_selected);
	double get_value() const;
	void set_value(double p_value);
	bool activate();
	bool load_layout(const String &p_path);
	Dictionary dump(bool p_include_computed_styles = false) const;
};
