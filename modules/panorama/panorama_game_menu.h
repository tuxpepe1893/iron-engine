/**************************************************************************/
/*  panorama_game_menu.h                                                  */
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

// Panorama UI: PanoramaGameMenu, a PanoramaView that shows the embedded game menu kit (main menu, pause menu,
// settings, loading screen, credits) and handles its standard actions natively.

#include "panorama_view.h"

class PanoramaGameMenu : public PanoramaView {
	GDCLASS(PanoramaGameMenu, PanoramaView);

public:
	enum Menu {
		MENU_MAIN,
		MENU_PAUSE,
		MENU_SETTINGS,
		MENU_LOADING,
		MENU_CREDITS,
		MENU_CUSTOM,
	};

private:
	Menu menu = MENU_MAIN;
	String custom_layout;
	String play_scene;
	String main_menu_scene;
	bool pause_on_open = true;
	String settings_path = "user://settings.cfg";

	Menu current = MENU_MAIN; // The menu shown now (menu, or one navigated to).
	Vector<Menu> back_stack;
	bool open_state = true;
	bool paused_by_menu = false;
	bool has_save_game = false;

	// Threaded loading of play_scene.
	bool loading_active = false;
	String loading_path;
	double loading_time = 0.0;
	float loading_progress = 0.0;

	void _show(Menu p_menu);
	String _layout_for(Menu p_menu) const;
	void _navigate(Menu p_menu);
	void _back();
	void _on_js_event(const String &p_name, const Variant &p_data);
	void _on_layout_loaded(const String &p_path);
	void _send_state();
	void _handle_action(const String &p_action, const Dictionary &p_data);
	void _start_play();
	void _poll_loading(double p_delta);
	void _change_scene_file(const String &p_path);
	void _send_error(const String &p_message);
	void _send_settings();
	void _send_credits();

	static Menu _menu_from_name(const String &p_name, bool *r_ok = nullptr);

protected:
	void _notification(int p_what);
	void _validate_property(PropertyInfo &p_property) const;
	static void _bind_methods();
	virtual void input(const Ref<InputEvent> &p_event) override;

public:
	void set_menu(Menu p_menu);
	Menu get_menu() const;
	void set_custom_layout(const String &p_path);
	String get_custom_layout() const;
	void set_play_scene(const String &p_path);
	String get_play_scene() const;
	void set_main_menu_scene(const String &p_path);
	String get_main_menu_scene() const;
	void set_pause_on_open(bool p_enabled);
	bool is_pause_on_open() const;
	void set_settings_path(const String &p_path);
	String get_settings_path() const;

	void open();
	void close();
	void toggle();
	bool is_open() const;
	void set_has_save_game(bool p_has_save);
	bool get_has_save_game() const;
	// Runs a menu action as if a menu script had requested it (for games, tests and the editor).
	void request_action(const String &p_action, const Dictionary &p_data = Dictionary());

	PanoramaGameMenu();
};

VARIANT_ENUM_CAST(PanoramaGameMenu::Menu);
