/**************************************************************************/
/*  panorama_server.h                                                     */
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

// Panorama UI: the PanoramaServer engine singleton.

#include "core/object/class_db.h"
#include "core/object/object.h"
#include "core/object/object_id.h"
#include "core/templates/hash_set.h"
#include "core/templates/local_vector.h"
#include "core/variant/array.h"
#include "core/variant/dictionary.h"

class PanoramaView;

class PanoramaServer : public Object {
	GDCLASS(PanoramaServer, Object);

	static PanoramaServer *singleton;
	LocalVector<ObjectID> views;

	static void _validate_layout_recursive(const String &p_path, Array &r_errors, Array &r_warnings, HashSet<String> &r_visited, Array &r_files, int p_depth);

protected:
	static void _bind_methods();

public:
	static PanoramaServer *get_singleton() { return singleton; }

	void register_view(PanoramaView *p_view);
	void unregister_view(PanoramaView *p_view);
	LocalVector<PanoramaView *> get_view_list() const;

	Dictionary validate_layout(const String &p_path);
	PackedStringArray get_panel_types() const;
	Dictionary get_supported_css_properties() const;
	Dictionary get_js_api() const;
	Array get_views() const;
	void broadcast_event(const String &p_name, const Variant &p_data);
	// Emitted by views when JS calls GameEvents.SendCustomGameEventToServer.
	void notify_js_event(PanoramaView *p_view, const String &p_name, const Variant &p_data);
	// Files a layout depends on (layout, includes, frames, images), for export and hot reload.
	PackedStringArray get_layout_dependencies(const String &p_path);
	// The menu kit (panorama_game_menu.h): copies its HTML, CSS and JavaScript files into the project so that they
	// can be edited. Existing files are kept unless p_overwrite is set.
	Error install_menu_kit(const String &p_target_dir = "res://ui/menus", bool p_overwrite = false);
	PackedStringArray get_menu_kit_files() const;
	// Applies the settings saved by the menus (project setting panorama/menus/settings_path).
	Error apply_saved_settings(const String &p_path = String());
	// The game settings as the menus show them, applied from and saved to p_path (project setting
	// panorama/menus/settings_path when empty).
	Dictionary get_menu_settings(const String &p_path = String());
	Error apply_menu_settings(const Dictionary &p_settings, const String &p_path = String());
	Error reset_menu_controls(const String &p_path = String());
	// Applies the saved settings once the game runs (when panorama/menus/apply_saved_settings is on).
	void apply_saved_settings_at_startup();

	PanoramaServer();
	~PanoramaServer();
};
