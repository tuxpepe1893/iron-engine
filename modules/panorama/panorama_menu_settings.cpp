/**************************************************************************/
/*  panorama_menu_settings.cpp                                            */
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

// Panorama UI: game settings (video, audio, controls, gameplay).
#include "panorama_menu_settings.h"

#include "core/config/engine.h"
#include "core/config/project_settings.h"
#include "core/input/input_event.h"
#include "core/input/input_map.h"
#include "core/io/config_file.h"
#include "core/io/file_access.h"
#include "core/math/math_funcs.h"
#include "core/object/object.h"
#include "core/os/keyboard.h"
#include "core/string/translation_server.h"
#include "scene/main/canvas_layer.h"
#include "scene/main/scene_tree.h"
#include "scene/main/window.h"
#include "scene/resources/canvas_item_material.h"
#include "servers/audio/audio_server.h"
#include "servers/display/display_server.h"
#include "servers/rendering/rendering_server.h"

namespace PanoramaMenuSettings {

const char *DEFAULT_PATH = "user://settings.cfg";

namespace {

struct BusSetting {
	const char *key;
	const char *candidates[4];
};

const BusSetting bus_settings[] = {
	{ "master", { "Master", nullptr, nullptr, nullptr } },
	{ "music", { "Music", "BGM", nullptr, nullptr } },
	{ "sfx", { "SFX", "Sfx", "SoundFX", "Effects" } },
	{ "voice", { "Voice", "Voices", "Dialogue", "Dialog" } },
};

// Applies and remembers the screen brightness with a multiplying (below 1) or adding (above 1) overlay.
struct BrightnessOverlay {
	ObjectID layer_id;
	RID item;
	Ref<CanvasItemMaterial> multiply;
	Ref<CanvasItemMaterial> add;
	float value = 1.0;
};
BrightnessOverlay brightness_overlay;

int _find_bus(const BusSetting &p_setting) {
	AudioServer *audio = AudioServer::get_singleton();
	if (!audio) {
		return -1;
	}
	for (int c = 0; c < 4 && p_setting.candidates[c]; c++) {
		for (int i = 0; i < audio->get_bus_count(); i++) {
			if (audio->get_bus_name(i).nocasecmp_to(p_setting.candidates[c]) == 0) {
				return i;
			}
		}
	}
	return -1;
}

const char *window_modes[] = { "windowed", "fullscreen", "exclusive" };
const char *vsync_modes[] = { "disabled", "enabled" };
const char *msaa_modes[] = { "disabled", "2x", "4x", "8x" };

int _index_of(const char *const *p_list, int p_count, const String &p_value, int p_default) {
	for (int i = 0; i < p_count; i++) {
		if (p_value == p_list[i]) {
			return i;
		}
	}
	return p_default;
}

Window *_root() {
	SceneTree *tree = SceneTree::get_singleton();
	return tree ? tree->get_root() : nullptr;
}

void _apply_brightness(float p_value) {
	brightness_overlay.value = CLAMP(p_value, 0.25f, 2.0f);
	SceneTree *tree = SceneTree::get_singleton();
	RenderingServer *rs = RenderingServer::get_singleton();
	if (!tree || !tree->get_root() || !rs) {
		return;
	}
	CanvasLayer *layer = ObjectDB::get_instance<CanvasLayer>(brightness_overlay.layer_id);
	if (!layer) {
		if (Math::is_equal_approx(brightness_overlay.value, 1.0f)) {
			return;
		}
		layer = memnew(CanvasLayer);
		layer->set_name("PanoramaBrightness");
		layer->set_layer(64);
		layer->set_process_mode(Node::PROCESS_MODE_ALWAYS);
		tree->get_root()->add_child(layer, false, Node::INTERNAL_MODE_BACK);
		brightness_overlay.layer_id = layer->get_instance_id();
		brightness_overlay.item = RID();
		brightness_overlay.multiply.instantiate();
		brightness_overlay.multiply->set_blend_mode(CanvasItemMaterial::BLEND_MODE_MUL);
		brightness_overlay.add.instantiate();
		brightness_overlay.add->set_blend_mode(CanvasItemMaterial::BLEND_MODE_ADD);
	}
	if (!brightness_overlay.item.is_valid()) {
		brightness_overlay.item = rs->canvas_item_create();
		rs->canvas_item_set_parent(brightness_overlay.item, layer->get_canvas());
	}
	rs->canvas_item_clear(brightness_overlay.item);
	float v = brightness_overlay.value;
	bool brighten = v > 1.0f;
	rs->canvas_item_set_material(brightness_overlay.item, (brighten ? brightness_overlay.add : brightness_overlay.multiply)->get_rid());
	float level = brighten ? (v - 1.0f) * 0.5f : v;
	rs->canvas_item_add_rect(brightness_overlay.item, Rect2(-32768, -32768, 65536, 65536), Color(level, level, level, 1.0));
	rs->canvas_item_set_visible(brightness_overlay.item, !Math::is_equal_approx(v, 1.0f));
}

String _action_label(const StringName &p_action) {
	String token = "action_" + String(p_action);
	String translated = TranslationServer::get_singleton()->translate(token);
	if (translated != token) {
		return translated;
	}
	return String(p_action).replace("_", " ").capitalize();
}

String _event_text(const Ref<InputEvent> &p_event) {
	Ref<InputEventKey> key = p_event;
	if (key.is_valid()) {
		Key code = key->get_physical_keycode() != Key::NONE ? key->get_physical_keycode() : key->get_keycode();
		return keycode_get_string(code);
	}
	return p_event->as_text();
}

// Physical keycode of the first key event of an action, or 0.
int64_t _primary_key(const StringName &p_action) {
	const List<Ref<InputEvent>> *events = InputMap::get_singleton()->action_get_events(p_action);
	if (!events) {
		return 0;
	}
	for (const Ref<InputEvent> &e : *events) {
		Ref<InputEventKey> key = e;
		if (key.is_valid()) {
			return int64_t(key->get_physical_keycode() != Key::NONE ? key->get_physical_keycode() : key->get_keycode());
		}
	}
	return 0;
}

void _rebind(const StringName &p_action, int64_t p_keycode) {
	InputMap *map = InputMap::get_singleton();
	if (!map || !map->has_action(p_action) || String(p_action).begins_with("ui_") || p_keycode <= 0) {
		return;
	}
	// Replace the key events; other kinds (mouse, joypad) stay.
	Vector<Ref<InputEvent>> keep;
	const List<Ref<InputEvent>> *events = map->action_get_events(p_action);
	if (events) {
		for (const Ref<InputEvent> &e : *events) {
			if (Ref<InputEventKey>(e).is_null()) {
				keep.push_back(e);
			}
		}
	}
	map->action_erase_events(p_action);
	Ref<InputEventKey> key;
	key.instantiate();
	key->set_physical_keycode(Key(p_keycode));
	map->action_add_event(p_action, key);
	for (const Ref<InputEvent> &e : keep) {
		map->action_add_event(p_action, e);
	}
}

void _apply_video(const Dictionary &p_video) {
	DisplayServer *display = DisplayServer::get_singleton();
	Window *root = _root();
	if (p_video.has("window_mode") && display) {
		int mode = _index_of(window_modes, 3, p_video["window_mode"], 0);
		display->window_set_mode(mode == 0 ? DisplayServerEnums::WINDOW_MODE_WINDOWED : (mode == 1 ? DisplayServerEnums::WINDOW_MODE_FULLSCREEN : DisplayServerEnums::WINDOW_MODE_EXCLUSIVE_FULLSCREEN));
	}
	if (p_video.has("vsync") && display) {
		int mode = _index_of(vsync_modes, 2, p_video["vsync"], 1);
		display->window_set_vsync_mode(DisplayServerEnums::VSyncMode(mode));
	}
	if (p_video.has("resolution_scale") && root) {
		root->set_scaling_3d_scale(CLAMP(float(p_video["resolution_scale"]), 0.25f, 2.0f));
	}
	if (p_video.has("max_fps")) {
		Engine::get_singleton()->set_max_fps(MAX(0, int(p_video["max_fps"])));
	}
	if (p_video.has("msaa") && root) {
		int mode = _index_of(msaa_modes, 4, p_video["msaa"], 0);
		root->set_msaa_3d(Viewport::MSAA(mode));
	}
	if (p_video.has("brightness")) {
		_apply_brightness(float(p_video["brightness"]));
	}
}

void _apply_audio(const Dictionary &p_audio) {
	AudioServer *audio = AudioServer::get_singleton();
	if (!audio) {
		return;
	}
	for (const BusSetting &setting : bus_settings) {
		if (!p_audio.has(setting.key)) {
			continue;
		}
		int bus = _find_bus(setting);
		if (bus < 0) {
			continue;
		}
		float volume = CLAMP(float(p_audio[setting.key]), 0.0f, 1.0f);
		audio->set_bus_mute(bus, volume <= 0.0f);
		audio->set_bus_volume_db(bus, volume <= 0.0f ? -80.0f : Math::linear_to_db(volume));
	}
}

void _apply_gameplay(const Dictionary &p_gameplay) {
	if (p_gameplay.has("language")) {
		String locale = p_gameplay["language"];
		if (!locale.is_empty()) {
			TranslationServer::get_singleton()->set_locale(locale);
		}
	}
}

void _apply_controls(const Dictionary &p_controls) {
	for (const KeyValue<Variant, Variant> &kv : p_controls) {
		_rebind(StringName(String(kv.key)), int64_t(kv.value));
	}
}

void _apply_all(const Dictionary &p_settings) {
	if (p_settings.has("video")) {
		_apply_video(p_settings["video"]);
	}
	if (p_settings.has("audio")) {
		_apply_audio(p_settings["audio"]);
	}
	if (p_settings.has("controls")) {
		_apply_controls(p_settings["controls"]);
	}
	if (p_settings.has("gameplay")) {
		_apply_gameplay(p_settings["gameplay"]);
	}
}

// A dictionary of section/key values read from a config file.
Dictionary _read_config(const String &p_path) {
	Dictionary out;
	Ref<ConfigFile> cfg;
	cfg.instantiate();
	if (p_path.is_empty() || !FileAccess::exists(p_path) || cfg->load(p_path) != OK) {
		return out;
	}
	for (const String &section : cfg->get_sections()) {
		Dictionary values;
		for (const String &key : cfg->get_section_keys(section)) {
			values[key] = cfg->get_value(section, key);
		}
		out[section] = values;
	}
	return out;
}

} // namespace

Dictionary get_settings(const String &p_path) {
	Dictionary saved = _read_config(p_path);
	Dictionary video_saved = saved.get("video", Dictionary());
	Dictionary gameplay_saved = saved.get("gameplay", Dictionary());

	Dictionary video;
	DisplayServer *display = DisplayServer::get_singleton();
	if (display) {
		DisplayServerEnums::WindowMode mode = display->window_get_mode();
		video["window_mode"] = mode == DisplayServerEnums::WINDOW_MODE_FULLSCREEN ? "fullscreen" : (mode == DisplayServerEnums::WINDOW_MODE_EXCLUSIVE_FULLSCREEN ? "exclusive" : "windowed");
		video["vsync"] = vsync_modes[CLAMP(int(display->window_get_vsync_mode(DisplayServerEnums::MAIN_WINDOW_ID)), 0, 1)];
	} else {
		video["window_mode"] = "windowed";
		video["vsync"] = "enabled";
	}
	Window *root = _root();
	video["resolution_scale"] = root ? root->get_scaling_3d_scale() : 1.0;
	video["max_fps"] = Engine::get_singleton()->get_max_fps();
	video["msaa"] = root ? msaa_modes[CLAMP(int(root->get_msaa_3d()), 0, 3)] : "disabled";
	video["brightness"] = video_saved.has("brightness") ? float(video_saved["brightness"]) : brightness_overlay.value;

	Dictionary audio;
	Dictionary buses;
	AudioServer *audio_server = AudioServer::get_singleton();
	for (const BusSetting &setting : bus_settings) {
		int bus = _find_bus(setting);
		buses[setting.key] = bus >= 0;
		float volume = 1.0;
		if (bus >= 0 && audio_server) {
			volume = audio_server->is_bus_mute(bus) ? 0.0f : CLAMP(Math::db_to_linear(audio_server->get_bus_volume_db(bus)), 0.0f, 1.0f);
		}
		audio[setting.key] = volume;
	}

	Array controls;
	InputMap *map = InputMap::get_singleton();
	if (map) {
		TypedArray<StringName> actions = map->get_actions();
		for (int i = 0; i < actions.size(); i++) {
			StringName action = actions[i];
			if (String(action).begins_with("ui_") || String(action).begins_with("spatial_editor") || String(action).begins_with("debugger/")) {
				continue;
			}
			Dictionary entry;
			entry["action"] = String(action);
			entry["label"] = _action_label(action);
			PackedStringArray keys;
			const List<Ref<InputEvent>> *events = map->action_get_events(action);
			if (events) {
				for (const Ref<InputEvent> &e : *events) {
					keys.push_back(_event_text(e));
				}
			}
			entry["keys"] = keys;
			entry["keycode"] = _primary_key(action);
			controls.push_back(entry);
		}
	}

	Dictionary gameplay;
	TranslationServer *ts = TranslationServer::get_singleton();
	gameplay["language"] = ts->get_locale();
	gameplay["subtitles"] = gameplay_saved.has("subtitles") ? bool(gameplay_saved["subtitles"]) : true;
	Array locales;
	PackedStringArray loaded = ts->get_loaded_locales();
	if (loaded.is_empty()) {
		loaded.push_back(ts->get_locale());
	}
	for (const String &locale : loaded) {
		Dictionary l;
		l["code"] = locale;
		String name = ts->get_locale_name(locale);
		l["name"] = name.is_empty() ? locale : name;
		locales.push_back(l);
	}

	Dictionary meta;
	meta["buses"] = buses;
	meta["locales"] = locales;

	Dictionary result;
	result["video"] = video;
	result["audio"] = audio;
	result["controls"] = controls;
	result["gameplay"] = gameplay;
	result["meta"] = meta;
	return result;
}

Error apply_settings(const Dictionary &p_settings, const String &p_path) {
	_apply_all(p_settings);
	if (p_path.is_empty()) {
		return OK;
	}
	Ref<ConfigFile> cfg;
	cfg.instantiate();
	if (FileAccess::exists(p_path)) {
		cfg->load(p_path);
	}
	for (const char *section : { "video", "audio", "gameplay" }) {
		if (!p_settings.has(section)) {
			continue;
		}
		Dictionary values = p_settings[section];
		for (const KeyValue<Variant, Variant> &kv : values) {
			cfg->set_value(section, String(kv.key), kv.value);
		}
	}
	if (p_settings.has("controls")) {
		Dictionary values = p_settings["controls"];
		for (const KeyValue<Variant, Variant> &kv : values) {
			StringName action = String(kv.key);
			if (InputMap::get_singleton() && InputMap::get_singleton()->has_action(action) && !String(action).begins_with("ui_")) {
				cfg->set_value("controls", String(kv.key), int64_t(kv.value));
			}
		}
	}
	return cfg->save(p_path);
}

Error apply_saved(const String &p_path) {
	if (p_path.is_empty() || !FileAccess::exists(p_path)) {
		return ERR_FILE_NOT_FOUND;
	}
	Dictionary saved = _read_config(p_path);
	_apply_all(saved);
	return OK;
}

Error reset_controls(const String &p_path) {
	if (InputMap::get_singleton()) {
		InputMap::get_singleton()->load_from_project_settings();
	}
	if (p_path.is_empty() || !FileAccess::exists(p_path)) {
		return OK;
	}
	Ref<ConfigFile> cfg;
	cfg.instantiate();
	if (cfg->load(p_path) != OK) {
		return OK;
	}
	if (cfg->has_section("controls")) {
		cfg->erase_section("controls");
	}
	return cfg->save(p_path);
}

void shutdown() {
	RenderingServer *rs = RenderingServer::get_singleton();
	if (rs && brightness_overlay.item.is_valid()) {
		rs->free_rid(brightness_overlay.item);
	}
	brightness_overlay.item = RID();
	brightness_overlay.multiply.unref();
	brightness_overlay.add.unref();
}

} // namespace PanoramaMenuSettings
