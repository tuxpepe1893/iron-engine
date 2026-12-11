/**************************************************************************/
/*  panorama_game_menu.cpp                                                */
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

// Panorama UI: PanoramaGameMenu.
#include "panorama_game_menu.h"

#include "panorama_menu_settings.h"
#include "panorama_server.h"

#include "core/config/engine.h"
#include "core/config/project_settings.h"
#include "core/input/input_event.h"
#include "core/io/file_access.h"
#include "core/io/resource_loader.h"
#include "core/object/callable_mp.h"
#include "core/string/translation_server.h"
#include "scene/main/scene_tree.h"
#include "scene/main/viewport.h"
#include "scene/resources/packed_scene.h"

// The menus are drawn above the game's own UI layers.
static const int MENU_LAYER = 128;
static const double MIN_LOADING_SECONDS = 0.35;

PanoramaGameMenu::PanoramaGameMenu() {
	set_layer(MENU_LAYER);
	set_design_size(Vector2i(1920, 1080));
	set_layout(_layout_for(MENU_MAIN));
	connect(SNAME("js_event"), callable_mp(this, &PanoramaGameMenu::_on_js_event));
	connect(SNAME("layout_loaded"), callable_mp(this, &PanoramaGameMenu::_on_layout_loaded));
}

PanoramaGameMenu::Menu PanoramaGameMenu::_menu_from_name(const String &p_name, bool *r_ok) {
	static const char *names[] = { "main", "pause", "settings", "loading", "credits", "custom" };
	String n = p_name.strip_edges().to_lower();
	for (int i = 0; i < 6; i++) {
		if (n == names[i]) {
			if (r_ok) {
				*r_ok = true;
			}
			return Menu(i);
		}
	}
	if (r_ok) {
		*r_ok = false;
	}
	return MENU_MAIN;
}

String PanoramaGameMenu::_layout_for(Menu p_menu) const {
	static const char *files[] = { "main_menu.html", "pause_menu.html", "settings.html", "loading.html", "credits.html" };
	if (p_menu == MENU_CUSTOM) {
		return custom_layout;
	}
	return String(PANORAMA_KIT_PREFIX) + files[p_menu];
}

void PanoramaGameMenu::_show(Menu p_menu) {
	current = p_menu;
	String path = _layout_for(p_menu);
	if (path.is_empty()) {
		if (p_menu == MENU_CUSTOM) {
			WARN_PRINT("PanoramaGameMenu: the CUSTOM menu needs custom_layout.");
		}
		return;
	}
	if (is_inside_tree()) {
		load_layout(path);
	} else {
		set_layout(path);
	}
}

void PanoramaGameMenu::_navigate(Menu p_menu) {
	if (p_menu == current) {
		return;
	}
	back_stack.push_back(current);
	_show(p_menu);
}

void PanoramaGameMenu::_back() {
	if (back_stack.is_empty()) {
		return;
	}
	Menu previous = back_stack[back_stack.size() - 1];
	back_stack.resize(back_stack.size() - 1);
	_show(previous);
}

void PanoramaGameMenu::_notification(int p_what) {
	switch (p_what) {
		case NOTIFICATION_READY: {
			if (menu == MENU_PAUSE && !Engine::get_singleton()->is_editor_hint()) {
				// A pause menu starts closed; ui_cancel (or open()) shows it.
				open_state = false;
				set_visible(false);
			}
		} break;
		case NOTIFICATION_EXIT_TREE: {
			if (paused_by_menu && get_tree()) {
				get_tree()->set_pause(false);
				paused_by_menu = false;
			}
		} break;
		case NOTIFICATION_INTERNAL_PROCESS: {
			if (loading_active) {
				_poll_loading(get_process_delta_time());
			}
		} break;
	}
}

void PanoramaGameMenu::_validate_property(PropertyInfo &p_property) const {
	if (p_property.name == "layout") {
		// The menu property decides the layout.
		p_property.usage = PROPERTY_USAGE_NONE;
	}
}

void PanoramaGameMenu::input(const Ref<InputEvent> &p_event) {
	if (open_state) {
		PanoramaView::input(p_event);
	}
	if (Engine::get_singleton()->is_editor_hint() || p_event.is_null() || !is_inside_tree()) {
		return;
	}
	if (!p_event->is_action_pressed(SNAME("ui_cancel"), false) || loading_active) {
		return;
	}
	Viewport *input_vp = Node::get_viewport();
	if (input_vp && input_vp->is_input_handled()) {
		return;
	}
	if (open_state) {
		if (!back_stack.is_empty()) {
			_back();
		} else if (menu == MENU_PAUSE) {
			close();
		} else {
			return;
		}
	} else if (menu == MENU_PAUSE) {
		open();
	} else {
		return;
	}
	if (input_vp) {
		input_vp->set_input_as_handled();
	}
}

void PanoramaGameMenu::_on_layout_loaded(const String &p_path) {
	_send_state();
}

void PanoramaGameMenu::_send_state() {
	Dictionary state;
	static const char *names[] = { "main", "pause", "settings", "loading", "credits", "custom" };
	state["menu"] = names[current];
	state["base_menu"] = names[menu];
	state["title"] = String(GLOBAL_GET("application/config/name"));
	state["version"] = String(ProjectSettings::get_singleton()->get_setting("application/config/version", ""));
	state["has_save"] = has_save_game;
	state["can_play"] = !play_scene.is_empty();
	state["can_return_to_main"] = !main_menu_scene.is_empty();
	state["can_go_back"] = !back_stack.is_empty();
	state["locale"] = TranslationServer::get_singleton()->get_locale();
	send_event("menu_state", state);
}

void PanoramaGameMenu::_send_error(const String &p_message) {
	Dictionary d;
	d["message"] = p_message;
	send_event("menu_error", d);
}

void PanoramaGameMenu::_send_settings() {
	send_event("menu_settings", PanoramaMenuSettings::get_settings(settings_path));
}

void PanoramaGameMenu::_send_credits() {
	Dictionary d;
	String text;
	bool found = false;
	for (const String &path : { String("res://credits.txt"), String("res://ui/menus/credits.txt") }) {
		if (FileAccess::exists(path)) {
			text = FileAccess::get_file_as_string(path);
			found = true;
			break;
		}
	}
	d["text"] = text;
	d["found"] = found;
	send_event("menu_credits", d);
}

void PanoramaGameMenu::_on_js_event(const String &p_name, const Variant &p_data) {
	// The only door from menu scripts to the game: one event name, an action name and plain data.
	if (p_name != "menu_action" || p_data.get_type() != Variant::DICTIONARY) {
		return;
	}
	Dictionary d = p_data;
	String action = d.get("action", String());
	Dictionary payload = d.get("data", Dictionary());
	if (!action.is_empty()) {
		request_action(action, payload);
	}
}

void PanoramaGameMenu::request_action(const String &p_action, const Dictionary &p_data) {
	// Games see every action first (C# can handle custom ones, or take over play/quit by leaving play_scene empty).
	emit_signal(SNAME("action_requested"), p_action, p_data);
	_handle_action(p_action, p_data);
}

void PanoramaGameMenu::_handle_action(const String &p_action, const Dictionary &p_data) {
	if (p_action == "ready") {
		_send_state();
	} else if (p_action == "navigate") {
		bool ok = false;
		Menu target = _menu_from_name(p_data.get("menu", String()), &ok);
		if (ok && target != MENU_LOADING) {
			_navigate(target);
		}
	} else if (p_action == "back") {
		_back();
	} else if (p_action == "play") {
		_start_play();
	} else if (p_action == "quit") {
		if (get_tree()) {
			get_tree()->quit();
		}
	} else if (p_action == "resume") {
		close();
	} else if (p_action == "main_menu") {
		if (main_menu_scene.is_empty()) {
			_send_error("main_menu_scene is not set");
		} else {
			_change_scene_file(main_menu_scene);
		}
	} else if (p_action == "settings_get") {
		_send_settings();
	} else if (p_action == "settings_apply") {
		Dictionary settings = p_data.get("settings", Dictionary());
		Error err = PanoramaMenuSettings::apply_settings(settings, settings_path);
		Dictionary result;
		result["ok"] = err == OK;
		send_event("menu_settings_applied", result);
		_send_settings();
	} else if (p_action == "settings_reset") {
		PanoramaMenuSettings::reset_controls(settings_path);
		_send_settings();
	} else if (p_action == "credits_get") {
		_send_credits();
	}
}

void PanoramaGameMenu::_start_play() {
	if (play_scene.is_empty() || loading_active) {
		return;
	}
	if (!ResourceLoader::exists(play_scene)) {
		_send_error("The play scene '" + play_scene + "' does not exist");
		return;
	}
	Error err = ResourceLoader::load_threaded_request(play_scene, "PackedScene");
	if (err != OK) {
		_send_error("Cannot load '" + play_scene + "'");
		return;
	}
	loading_path = play_scene;
	loading_active = true;
	loading_time = 0.0;
	loading_progress = 0.0;
	back_stack.clear();
	_show(MENU_LOADING);
}

void PanoramaGameMenu::_poll_loading(double p_delta) {
	loading_time += p_delta;
	float progress = 0.0;
	ResourceLoader::ThreadLoadStatus status = ResourceLoader::load_threaded_get_status(loading_path, &progress);
	if (status == ResourceLoader::THREAD_LOAD_FAILED || status == ResourceLoader::THREAD_LOAD_INVALID_RESOURCE) {
		loading_active = false;
		_send_error("Loading '" + loading_path + "' failed");
		back_stack.clear();
		_show(menu);
		return;
	}
	bool loaded = status == ResourceLoader::THREAD_LOAD_LOADED;
	float target = loaded ? 1.0f : CLAMP(progress, 0.0f, 0.99f);
	// The bar eases towards the real progress and is never faster than the minimum display time allows.
	loading_progress = MIN(target, loading_progress + float(p_delta) * 2.5f);
	Dictionary d;
	d["progress"] = loading_progress;
	d["path"] = loading_path;
	send_event("menu_loading", d);
	if (loaded && loading_progress >= 1.0f && loading_time >= MIN_LOADING_SECONDS) {
		Ref<PackedScene> scene = ResourceLoader::load_threaded_get(loading_path);
		loading_active = false;
		if (scene.is_null() || !get_tree()) {
			_send_error("Loading '" + loading_path + "' failed");
			return;
		}
		if (paused_by_menu) {
			get_tree()->set_pause(false);
			paused_by_menu = false;
		}
		get_tree()->change_scene_to_packed(scene);
	}
}

void PanoramaGameMenu::_change_scene_file(const String &p_path) {
	if (!get_tree()) {
		return;
	}
	if (paused_by_menu || get_tree()->is_paused()) {
		get_tree()->set_pause(false);
		paused_by_menu = false;
	}
	Error err = get_tree()->change_scene_to_file(p_path);
	if (err != OK) {
		_send_error("Cannot change to '" + p_path + "'");
	}
}

void PanoramaGameMenu::open() {
	open_state = true;
	if (current != menu || !back_stack.is_empty()) {
		back_stack.clear();
		_show(menu);
	}
	set_visible(true);
	if (pause_on_open && get_tree() && !get_tree()->is_paused()) {
		get_tree()->set_pause(true);
		paused_by_menu = true;
	}
	send_event("menu_opened", Dictionary());
	emit_signal(SNAME("action_requested"), "open", Dictionary());
}

void PanoramaGameMenu::close() {
	open_state = false;
	set_visible(false);
	if (paused_by_menu && get_tree()) {
		get_tree()->set_pause(false);
		paused_by_menu = false;
	}
	emit_signal(SNAME("action_requested"), "close", Dictionary());
}

void PanoramaGameMenu::toggle() {
	if (open_state) {
		close();
	} else {
		open();
	}
}

bool PanoramaGameMenu::is_open() const {
	return open_state;
}

void PanoramaGameMenu::set_has_save_game(bool p_has_save) {
	has_save_game = p_has_save;
	if (is_inside_tree()) {
		_send_state();
	}
}

bool PanoramaGameMenu::get_has_save_game() const {
	return has_save_game;
}

void PanoramaGameMenu::set_menu(Menu p_menu) {
	menu = p_menu;
	current = p_menu;
	back_stack.clear();
	String path = _layout_for(p_menu);
	if (path.is_empty()) {
		return;
	}
	if (is_inside_tree()) {
		load_layout(path);
	} else {
		set_layout(path);
	}
}

PanoramaGameMenu::Menu PanoramaGameMenu::get_menu() const {
	return menu;
}

void PanoramaGameMenu::set_custom_layout(const String &p_path) {
	custom_layout = p_path;
	if (menu == MENU_CUSTOM) {
		set_menu(MENU_CUSTOM);
	}
}

String PanoramaGameMenu::get_custom_layout() const {
	return custom_layout;
}

void PanoramaGameMenu::set_play_scene(const String &p_path) {
	play_scene = p_path;
}

String PanoramaGameMenu::get_play_scene() const {
	return play_scene;
}

void PanoramaGameMenu::set_main_menu_scene(const String &p_path) {
	main_menu_scene = p_path;
}

String PanoramaGameMenu::get_main_menu_scene() const {
	return main_menu_scene;
}

void PanoramaGameMenu::set_pause_on_open(bool p_enabled) {
	pause_on_open = p_enabled;
}

bool PanoramaGameMenu::is_pause_on_open() const {
	return pause_on_open;
}

void PanoramaGameMenu::set_settings_path(const String &p_path) {
	settings_path = p_path;
}

String PanoramaGameMenu::get_settings_path() const {
	return settings_path;
}

void PanoramaGameMenu::_bind_methods() {
	ClassDB::bind_method(D_METHOD("set_menu", "menu"), &PanoramaGameMenu::set_menu);
	ClassDB::bind_method(D_METHOD("get_menu"), &PanoramaGameMenu::get_menu);
	ClassDB::bind_method(D_METHOD("set_custom_layout", "path"), &PanoramaGameMenu::set_custom_layout);
	ClassDB::bind_method(D_METHOD("get_custom_layout"), &PanoramaGameMenu::get_custom_layout);
	ClassDB::bind_method(D_METHOD("set_play_scene", "path"), &PanoramaGameMenu::set_play_scene);
	ClassDB::bind_method(D_METHOD("get_play_scene"), &PanoramaGameMenu::get_play_scene);
	ClassDB::bind_method(D_METHOD("set_main_menu_scene", "path"), &PanoramaGameMenu::set_main_menu_scene);
	ClassDB::bind_method(D_METHOD("get_main_menu_scene"), &PanoramaGameMenu::get_main_menu_scene);
	ClassDB::bind_method(D_METHOD("set_pause_on_open", "enabled"), &PanoramaGameMenu::set_pause_on_open);
	ClassDB::bind_method(D_METHOD("is_pause_on_open"), &PanoramaGameMenu::is_pause_on_open);
	ClassDB::bind_method(D_METHOD("set_settings_path", "path"), &PanoramaGameMenu::set_settings_path);
	ClassDB::bind_method(D_METHOD("get_settings_path"), &PanoramaGameMenu::get_settings_path);

	ClassDB::bind_method(D_METHOD("open"), &PanoramaGameMenu::open);
	ClassDB::bind_method(D_METHOD("close"), &PanoramaGameMenu::close);
	ClassDB::bind_method(D_METHOD("toggle"), &PanoramaGameMenu::toggle);
	ClassDB::bind_method(D_METHOD("is_open"), &PanoramaGameMenu::is_open);
	ClassDB::bind_method(D_METHOD("set_has_save_game", "has_save"), &PanoramaGameMenu::set_has_save_game);
	ClassDB::bind_method(D_METHOD("get_has_save_game"), &PanoramaGameMenu::get_has_save_game);
	ClassDB::bind_method(D_METHOD("request_action", "action", "data"), &PanoramaGameMenu::request_action, DEFVAL(Dictionary()));

	ADD_PROPERTY(PropertyInfo(Variant::INT, "menu", PROPERTY_HINT_ENUM, "Main,Pause,Settings,Loading,Credits,Custom"), "set_menu", "get_menu");
	ADD_PROPERTY(PropertyInfo(Variant::STRING, "custom_layout", PROPERTY_HINT_FILE, "*.html,*.xml"), "set_custom_layout", "get_custom_layout");
	ADD_PROPERTY(PropertyInfo(Variant::STRING, "play_scene", PROPERTY_HINT_FILE, "*.tscn,*.scn"), "set_play_scene", "get_play_scene");
	ADD_PROPERTY(PropertyInfo(Variant::STRING, "main_menu_scene", PROPERTY_HINT_FILE, "*.tscn,*.scn"), "set_main_menu_scene", "get_main_menu_scene");
	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "pause_on_open"), "set_pause_on_open", "is_pause_on_open");
	ADD_PROPERTY(PropertyInfo(Variant::STRING, "settings_path"), "set_settings_path", "get_settings_path");

	BIND_ENUM_CONSTANT(MENU_MAIN);
	BIND_ENUM_CONSTANT(MENU_PAUSE);
	BIND_ENUM_CONSTANT(MENU_SETTINGS);
	BIND_ENUM_CONSTANT(MENU_LOADING);
	BIND_ENUM_CONSTANT(MENU_CREDITS);
	BIND_ENUM_CONSTANT(MENU_CUSTOM);

	ADD_SIGNAL(MethodInfo("action_requested", PropertyInfo(Variant::STRING, "action"), PropertyInfo(Variant::DICTIONARY, "data")));
}
