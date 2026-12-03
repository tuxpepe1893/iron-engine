/**************************************************************************/
/*  panorama_input.cpp                                                    */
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

// Panorama UI: hit testing, mouse/keyboard/gamepad input, focus and text entry.
#include "panorama_script.h"
#include "panorama_view.h"

#include "core/input/input_event.h"
#include "core/input/input_map.h"
#include "core/os/keyboard.h"
#include "core/templates/hash_set.h"
#include "scene/main/viewport.h"
#include "servers/display/display_server.h"

// KeyboardEvent.key for the DOM layer.
static String _dom_key_name(Key p_keycode, char32_t p_unicode) {
	switch (p_keycode) {
		case Key::ENTER:
		case Key::KP_ENTER:
			return "Enter";
		case Key::ESCAPE:
			return "Escape";
		case Key::TAB:
			return "Tab";
		case Key::BACKSPACE:
			return "Backspace";
		case Key::KEY_DELETE:
			return "Delete";
		case Key::INSERT:
			return "Insert";
		case Key::UP:
			return "ArrowUp";
		case Key::DOWN:
			return "ArrowDown";
		case Key::LEFT:
			return "ArrowLeft";
		case Key::RIGHT:
			return "ArrowRight";
		case Key::HOME:
			return "Home";
		case Key::END:
			return "End";
		case Key::PAGEUP:
			return "PageUp";
		case Key::PAGEDOWN:
			return "PageDown";
		case Key::SPACE:
			return " ";
		case Key::SHIFT:
			return "Shift";
		case Key::CTRL:
			return "Control";
		case Key::ALT:
			return "Alt";
		case Key::META:
			return "Meta";
		case Key::CAPSLOCK:
			return "CapsLock";
		default:
			break;
	}
	if (p_keycode >= Key::F1 && p_keycode <= Key::F12) {
		return "F" + itos(int(p_keycode) - int(Key::F1) + 1);
	}
	if (p_unicode >= 32 && p_unicode != 127) {
		return String::chr(p_unicode);
	}
	if (p_keycode >= Key::A && p_keycode <= Key::Z) {
		return String::chr(char32_t(p_keycode)).to_lower();
	}
	if (p_keycode > Key::SPACE && int(p_keycode) < 127) {
		return String::chr(char32_t(p_keycode));
	}
	return "Unidentified";
}

static bool _clips(const PanoramaPanelData *p) {
	const PanoramaComputedStyle &s = p->style;
	return s.overflow_x == PANORAMA_OVERFLOW_CLIP || s.overflow_x == PANORAMA_OVERFLOW_SCROLL || s.overflow_y == PANORAMA_OVERFLOW_CLIP || s.overflow_y == PANORAMA_OVERFLOW_SCROLL;
}

PanoramaPanelData *PanoramaView::_hit_test(PanoramaPanelData *p, const Vector2 &p_point, bool p_clipped) const {
	if (!p || !p->laid_out || !p->visible || !p->style.visible) {
		return nullptr;
	}
	Vector2 local = p->global_transform.affine_inverse().xform(p_point);
	bool inside = Rect2(Point2(), p->rect.size).has_point(local);
	if (_clips(p) && !inside) {
		return nullptr;
	}
	if (p->hittest_children) {
		// Topmost first: reverse of the draw order (z-index, then document order).
		LocalVector<PanoramaPanelData *> ordered;
		for (PanoramaPanelData *c : p->children) {
			ordered.push_back(c);
		}
		for (uint32_t i = 1; i < ordered.size(); i++) {
			PanoramaPanelData *v = ordered[i];
			int j = int(i) - 1;
			while (j >= 0 && ordered[j]->style.z_index > v->style.z_index) {
				ordered[j + 1] = ordered[j];
				j--;
			}
			ordered[j + 1] = v;
		}
		for (int i = int(ordered.size()) - 1; i >= 0; i--) {
			PanoramaPanelData *hit = _hit_test(ordered[i], p_point, p_clipped);
			if (hit) {
				return hit;
			}
		}
	}
	if (inside && p->hittest != 0 && !p->style.pointer_events_none) {
		return p;
	}
	return nullptr;
}

static const char *mouse_events[] = { "onactivate", "onmouseover", "onmouseout", "oncontextmenu", "ondblclick", "onmouseactivate" };

bool PanoramaView::_is_interactive(const PanoramaPanelData *p) const {
	if (p->hittest == 1 || p->accepts_focus) {
		return true;
	}
	if (p->style.overflow_x == PANORAMA_OVERFLOW_SCROLL || p->style.overflow_y == PANORAMA_OVERFLOW_SCROLL) {
		return true;
	}
	if (p->internal && p->parent && p->parent->has_class("DropDownMenu")) {
		return true;
	}
	if (p->parent && p->parent->has_class("DropDownMenu")) {
		return true;
	}
	for (const char *e : mouse_events) {
		if (script_host->has_panel_event(p, e)) {
			return true;
		}
	}
	return script_host->has_registered_handler("Activated", p);
}

PanoramaPanelData *PanoramaView::_find_activatable(PanoramaPanelData *p) const {
	static const StringName dropdown = "DropDown", entry = "TextEntry", slider = "Slider";
	for (PanoramaPanelData *a = p; a; a = a->parent) {
		if (a->type == dropdown || a->type == entry || a->type == slider || a->type == StringName("Button") || a->type == StringName("TextButton") || a->type == StringName("ToggleButton") || a->type == StringName("RadioButton")) {
			return a;
		}
		if (a->parent && a->parent->has_class("DropDownMenu")) {
			return a;
		}
		if (script_host->has_panel_event(a, "onactivate") || script_host->has_registered_handler("Activated", a)) {
			return a;
		}
	}
	return nullptr;
}

void PanoramaView::_set_hover(PanoramaPanelData *p) {
	uint64_t new_uid = p ? p->uid : 0;
	if (new_uid == hover_uid) {
		return;
	}
	HashSet<uint64_t> new_chain;
	for (PanoramaPanelData *a = p; a; a = a->parent) {
		new_chain.insert(a->uid);
	}
	LocalVector<uint64_t> left, entered;
	for (PanoramaPanelData *a = get_panel_data(hover_uid); a; a = a->parent) {
		if (!new_chain.has(a->uid)) {
			left.push_back(a->uid);
		}
	}
	for (PanoramaPanelData *a = p; a; a = a->parent) {
		if (!a->hover) {
			entered.push_back(a->uid);
		}
	}
	hover_uid = new_uid;
	for (uint64_t uid : left) {
		PanoramaPanelData *a = get_panel_data(uid);
		if (a) {
			a->hover = false;
			_mark_style_dirty(a);
			fire_panel_event(a, "onmouseout");
		}
	}
	for (int i = int(entered.size()) - 1; i >= 0; i--) {
		PanoramaPanelData *a = get_panel_data(entered[i]);
		if (a) {
			a->hover = true;
			_mark_style_dirty(a);
			fire_panel_event(a, "onmouseover");
		}
	}
}

void PanoramaView::_set_pressed(PanoramaPanelData *p, bool p_pressed) {
	PanoramaPanelData *old = get_panel_data(pressed_uid);
	if (old) {
		old->active = false;
		_mark_style_dirty(old);
	}
	pressed_uid = 0;
	if (p && p_pressed) {
		p->active = true;
		pressed_uid = p->uid;
		_mark_style_dirty(p);
	}
}

void PanoramaView::_collect_focusable(PanoramaPanelData *p, LocalVector<PanoramaPanelData *> &r_list) const {
	if (!p || !p->visible || !p->style.visible || !p->enabled) {
		return;
	}
	if (p->accepts_focus && p->laid_out && !p->internal) {
		r_list.push_back(p);
	}
	for (PanoramaPanelData *c : p->children) {
		if (c->internal && c->has_class("DropDownMenu")) {
			continue;
		}
		_collect_focusable(c, r_list);
	}
}

void PanoramaView::_move_focus(int p_direction) {
	LocalVector<PanoramaPanelData *> list;
	_collect_focusable(root, list);
	if (list.is_empty()) {
		return;
	}
	// Positive tabindex values first (ascending), then document order.
	LocalVector<PanoramaPanelData *> sorted;
	for (int pass = 0; pass < 2; pass++) {
		LocalVector<PanoramaPanelData *> bucket;
		for (PanoramaPanelData *p : list) {
			if ((pass == 0) == (p->tabindex > 0)) {
				bucket.push_back(p);
			}
		}
		if (pass == 0) {
			for (uint32_t i = 1; i < bucket.size(); i++) {
				PanoramaPanelData *v = bucket[i];
				int j = int(i) - 1;
				while (j >= 0 && bucket[j]->tabindex > v->tabindex) {
					bucket[j + 1] = bucket[j];
					j--;
				}
				bucket[j + 1] = v;
			}
		}
		for (PanoramaPanelData *p : bucket) {
			sorted.push_back(p);
		}
	}
	PanoramaPanelData *current = _get_focus();
	int index = -1;
	for (uint32_t i = 0; i < sorted.size(); i++) {
		if (sorted[i] == current) {
			index = i;
		}
	}
	int next = index < 0 ? (p_direction > 0 ? 0 : int(sorted.size()) - 1) : (index + p_direction + int(sorted.size())) % int(sorted.size());
	panel_set_focus(sorted[next]);
}

void PanoramaView::_move_focus_spatial(const Vector2 &p_direction) {
	PanoramaPanelData *current = _get_focus();
	if (!current) {
		_move_focus(1);
		return;
	}
	LocalVector<PanoramaPanelData *> list;
	_collect_focusable(root, list);
	Vector2 from = panel_get_view_rect(current).get_center();
	PanoramaPanelData *best = nullptr;
	float best_score = 1e30;
	for (PanoramaPanelData *p : list) {
		if (p == current) {
			continue;
		}
		Vector2 delta = panel_get_view_rect(p).get_center() - from;
		float along = delta.dot(p_direction);
		if (along <= 0.5) {
			continue;
		}
		float across = Math::abs(delta.cross(p_direction));
		float score = along + across * 2.0;
		if (score < best_score) {
			best_score = score;
			best = p;
		}
	}
	if (best) {
		panel_set_focus(best);
	}
}

void PanoramaView::_update_slider_from_point(PanoramaPanelData *p, const Vector2 &p_view_point) {
	Vector2 local = p->global_transform.affine_inverse().xform(p_view_point);
	Vector2 origin = _padding_origin(p);
	Size2 inner = _padding_size(p);
	float f;
	if (p->vertical) {
		f = inner.y > 0 ? 1.0f - (local.y - origin.y) / inner.y : 0.0f;
	} else {
		f = inner.x > 0 ? (local.x - origin.x) / inner.x : 0.0f;
	}
	f = CLAMP(f, 0.0f, 1.0f);
	panel_set_value(p, p->min_value + (p->max_value - p->min_value) * f, true);
}

void PanoramaView::_text_entry_insert(PanoramaPanelData *p, const String &p_text) {
	String text = p->text_source;
	String insert = p_text;
	if (p->max_chars > 0) {
		int room = p->max_chars - text.length();
		if (room <= 0) {
			return;
		}
		insert = insert.substr(0, room);
	}
	if (insert.is_empty()) {
		return;
	}
	int caret = CLAMP(p->caret, 0, text.length());
	text = text.substr(0, caret) + insert + text.substr(caret);
	p->text_source = text;
	p->caret = caret + insert.length();
	p->paragraph_key = String();
	layout_dirty = true;
	render_dirty = true;
	fire_panel_event(p, "ontextentrychange");
}

void PanoramaView::_update_ime(PanoramaPanelData *p) {
	ime_text = String();
	DisplayServer *ds = DisplayServer::get_singleton();
	if (!ds || !ds->has_feature(DisplayServerEnums::FEATURE_IME) || !is_inside_tree()) {
		return;
	}
	bool active = p && p->type == StringName("TextEntry");
	ds->window_set_ime_active(active);
	if (active) {
		Vector2 pos = (_get_screen_transform() * p->global_transform).xform(Vector2(0, p->rect.size.y));
		ds->window_set_ime_position(Point2i(pos));
	}
}

bool PanoramaView::_handle_text_entry_key(PanoramaPanelData *p, const Ref<InputEvent> &p_event) {
	Ref<InputEventKey> k = p_event;
	if (k.is_null()) {
		return false;
	}
	if (!k->is_pressed()) {
		// Releases of keys the entry handles are consumed too, except navigation keys.
		Key code = k->get_keycode();
		return !(code == Key::TAB || code == Key::UP || code == Key::DOWN || code == Key::ESCAPE);
	}
	uint64_t uid = p->uid;
	Key code = k->get_keycode();
	bool cmd = k->is_command_or_control_pressed();
	String text = p->text_source;
	int caret = CLAMP(p->caret, 0, text.length());
	bool changed = false;
	switch (code) {
		case Key::BACKSPACE:
			if (caret > 0) {
				p->text_source = text.substr(0, caret - 1) + text.substr(caret);
				p->caret = caret - 1;
				changed = true;
			}
			break;
		case Key::KEY_DELETE:
			if (caret < text.length()) {
				p->text_source = text.substr(0, caret) + text.substr(caret + 1);
				changed = true;
			}
			break;
		case Key::LEFT:
			p->caret = MAX(0, caret - 1);
			break;
		case Key::RIGHT:
			p->caret = MIN(text.length(), caret + 1);
			break;
		case Key::HOME:
			p->caret = 0;
			break;
		case Key::END:
			p->caret = text.length();
			break;
		case Key::ENTER:
		case Key::KP_ENTER:
			fire_panel_event(p, "oninputsubmit");
			return true;
		case Key::ESCAPE: {
			bool handled = fire_panel_event(p, "oncancel");
			if (PanoramaPanelData *still = get_panel_data(uid)) {
				(void)still;
				panel_set_focus(nullptr);
			}
			return handled || true;
		}
		case Key::TAB:
		case Key::UP:
		case Key::DOWN:
			return false;
		default: {
			if (cmd && code == Key::V) {
				if (DisplayServer::get_singleton()) {
					_text_entry_insert(p, DisplayServer::get_singleton()->clipboard_get().replace("\n", " "));
				}
				return true;
			}
			if (cmd && code == Key::C) {
				if (DisplayServer::get_singleton() && !p->password) {
					DisplayServer::get_singleton()->clipboard_set(text);
				}
				return true;
			}
			if (cmd && code == Key::X) {
				if (DisplayServer::get_singleton() && !p->password) {
					DisplayServer::get_singleton()->clipboard_set(text);
				}
				p->text_source = String();
				p->caret = 0;
				changed = true;
				break;
			}
			char32_t c = k->get_unicode();
			if (c >= 32 && c != 127 && !cmd) {
				_text_entry_insert(p, String::chr(c));
				return true;
			}
			return false;
		}
	}
	p->paragraph_key = String();
	layout_dirty = true;
	render_dirty = true;
	if (changed) {
		fire_panel_event(p, "ontextentrychange");
	}
	return true;
}

static bool _action(const Ref<InputEvent> &p_event, const char *p_action) {
	StringName action(p_action);
	return InputMap::get_singleton() && InputMap::get_singleton()->has_action(action) && p_event->is_action_pressed(action, true);
}

static bool _action_released(const Ref<InputEvent> &p_event, const char *p_action) {
	StringName action(p_action);
	return InputMap::get_singleton() && InputMap::get_singleton()->has_action(action) && p_event->is_action_released(action);
}

static PanoramaPanelData *_open_dropdown(PanoramaPanelData *p) {
	if (!p) {
		return nullptr;
	}
	if (p->type == StringName("DropDown") && p->open) {
		return p;
	}
	for (PanoramaPanelData *c : p->children) {
		PanoramaPanelData *r = _open_dropdown(c);
		if (r) {
			return r;
		}
	}
	return nullptr;
}

// An open drop-down menu floats above everything else, so it is hit first.
PanoramaPanelData *PanoramaView::_hit_test_top(const Vector2 &p_point) const {
	if (PanoramaPanelData *open = _open_dropdown(root)) {
		for (PanoramaPanelData *c : open->children) {
			if (c->internal && c->has_class("DropDownMenu")) {
				if (PanoramaPanelData *hit = _hit_test(c, p_point, false)) {
					return hit;
				}
			}
		}
	}
	return _hit_test(root, p_point, false);
}

bool PanoramaView::_handle_input(const Ref<InputEvent> &p_event) {
	if (!root || p_event.is_null()) {
		return false;
	}
	Transform2D inv = _get_screen_transform().affine_inverse();

	Ref<InputEventMouseMotion> mm = p_event;
	if (mm.is_valid()) {
		Vector2 pos = inv.xform(mm->get_position());
		if (PanoramaPanelData *slider = get_panel_data(drag_slider_uid)) {
			_update_slider_from_point(slider, pos);
			return true;
		}
		_set_hover(_hit_test_top(pos));
		return false;
	}

	Ref<InputEventScreenTouch> touch = p_event;
	Ref<InputEventMouseButton> mb = p_event;
	if (touch.is_valid() && touch->get_index() == 0) {
		Ref<InputEventMouseButton> fake;
		fake.instantiate();
		fake->set_position(touch->get_position());
		fake->set_button_index(MouseButton::LEFT);
		fake->set_pressed(touch->is_pressed());
		fake->set_double_click(touch->is_double_tap());
		mb = fake;
	}
	if (mb.is_valid()) {
		Vector2 pos = inv.xform(mb->get_position());
		PanoramaPanelData *hit = _hit_test_top(pos);
		MouseButton button = mb->get_button_index();
		if (button == MouseButton::WHEEL_UP || button == MouseButton::WHEEL_DOWN || button == MouseButton::WHEEL_LEFT || button == MouseButton::WHEEL_RIGHT) {
			if (!mb->is_pressed()) {
				return false;
			}
			float factor = mb->get_factor() > 0.0f ? mb->get_factor() : 1.0f;
			for (PanoramaPanelData *a = hit; a; a = a->parent) {
				bool sx = a->style.overflow_x == PANORAMA_OVERFLOW_SCROLL;
				bool sy = a->style.overflow_y == PANORAMA_OVERFLOW_SCROLL;
				Size2 inner = _padding_size(a);
				Vector2 delta;
				float step = 40.0f * a->scale * factor;
				if (button == MouseButton::WHEEL_UP && sy) {
					delta.y = -step;
				} else if (button == MouseButton::WHEEL_DOWN && sy) {
					delta.y = step;
				} else if (button == MouseButton::WHEEL_LEFT && sx) {
					delta.x = -step;
				} else if (button == MouseButton::WHEEL_RIGHT && sx) {
					delta.x = step;
				}
				if (delta == Vector2()) {
					continue;
				}
				Vector2 max_scroll(MAX(0.0f, a->content_size.x - inner.x), MAX(0.0f, a->content_size.y - inner.y));
				Vector2 next = (a->scroll_offset + delta).clamp(Vector2(), max_scroll);
				if (next != a->scroll_offset) {
					panel_set_scroll(a, next);
					return true;
				}
			}
			return false;
		}
		if (button == MouseButton::LEFT) {
			if (mb->is_pressed()) {
				// A click outside an open drop-down closes it.
				PanoramaPanelData *open = _open_dropdown(root);
				if (open) {
					bool inside = false;
					for (PanoramaPanelData *a = hit; a; a = a->parent) {
						inside = inside || a == open;
					}
					if (!inside) {
						open->open = false;
						_mark_style_dirty(open);
						return true;
					}
				}
				bool interactive = false;
				for (PanoramaPanelData *a = hit; a && !interactive; a = a->parent) {
					interactive = _is_interactive(a);
				}
				if (!interactive) {
					if (_get_focus()) {
						panel_set_focus(nullptr);
					}
					return false;
				}
				uint64_t hit_uid = hit->uid;
				PanoramaPanelData *focusable = nullptr;
				for (PanoramaPanelData *a = hit; a; a = a->parent) {
					if (a->accepts_focus && a->is_effectively_enabled()) {
						focusable = a;
						break;
					}
				}
				panel_set_focus(focusable);
				pointer_target_uid = hit_uid;
				hit = get_panel_data(hit_uid);
				PanoramaPanelData *target = hit ? _find_activatable(hit) : nullptr;
				if (target && target->is_effectively_enabled()) {
					if (target->type == StringName("Slider")) {
						drag_slider_uid = target->uid;
						_update_slider_from_point(target, pos);
					}
					_set_pressed(target, true);
					if (mb->is_double_click()) {
						fire_panel_event(target, "ondblclick");
					}
				}
				return true;
			}
			if (drag_slider_uid) {
				drag_slider_uid = 0;
				_set_pressed(nullptr, false);
				return true;
			}
			PanoramaPanelData *pressed = get_panel_data(pressed_uid);
			_set_pressed(nullptr, false);
			if (!pressed) {
				return false;
			}
			bool over = false;
			for (PanoramaPanelData *a = hit; a; a = a->parent) {
				over = over || a == pressed;
			}
			if (over) {
				uint64_t uid = pressed->uid;
				activate_panel(pressed);
				if (PanoramaPanelData *still = get_panel_data(uid)) {
					fire_panel_event(still, "onmouseactivate");
				}
			}
			return true;
		}
		if (button == MouseButton::RIGHT && mb->is_pressed()) {
			for (PanoramaPanelData *a = hit; a; a = a->parent) {
				if (script_host->has_panel_event(a, "oncontextmenu")) {
					fire_panel_event(a, "oncontextmenu");
					return true;
				}
			}
		}
		return false;
	}

	// Key listeners of the DOM layer (keydown, keyup) see keys first; one that calls preventDefault consumes the key.
	Ref<InputEventKey> dom_key = p_event;
	if (dom_key.is_valid() && script_host && should_run_scripts()) {
		const char *event_name = dom_key->is_pressed() ? "KeyDown" : "KeyUp";
		if (script_host->has_registered_event(event_name)) {
			PanoramaPanelData *target = _get_focus() ? _get_focus() : root;
			Key keycode = dom_key->get_keycode();
			Key physical = dom_key->get_physical_keycode();
			String key = _dom_key_name(keycode, dom_key->get_unicode());
			String code;
			if (physical >= Key::A && physical <= Key::Z) {
				code = "Key" + String::chr(char32_t(physical));
			} else if (physical >= Key::KEY_0 && physical <= Key::KEY_9) {
				code = "Digit" + String::chr(char32_t(physical));
			} else if (physical == Key::SPACE) {
				code = "Space";
			} else {
				code = _dom_key_name(physical, 0);
			}
			Array args;
			args.push_back(key);
			args.push_back(code);
			args.push_back(int64_t(keycode));
			args.push_back(dom_key->is_shift_pressed());
			args.push_back(dom_key->is_ctrl_pressed());
			args.push_back(dom_key->is_alt_pressed());
			args.push_back(dom_key->is_meta_pressed());
			args.push_back(dom_key->is_echo());
			args.push_back(int64_t(physical));
			bool stopped = false;
			uint64_t target_uid = target->uid;
			script_host->dispatch_registered(event_name, target, args, &stopped);
			if (stopped) {
				return true;
			}
			if (!get_panel_data(target_uid) && !root) {
				return false;
			}
		}
	}
	PanoramaPanelData *focus = _get_focus();
	if (focus && focus->type == StringName("TextEntry") && _handle_text_entry_key(focus, p_event)) {
		return true;
	}
	if (!focus) {
		// Keyboard navigation can enter the UI through Tab when some panel declares a tabindex.
		Ref<InputEventKey> k = p_event;
		if (k.is_valid() && k->is_pressed() && k->get_keycode() == Key::TAB) {
			LocalVector<PanoramaPanelData *> list;
			_collect_focusable(root, list);
			for (PanoramaPanelData *p : list) {
				if (p->tabindex >= 0) {
					_move_focus(k->is_shift_pressed() ? -1 : 1);
					return true;
				}
			}
		}
		return false;
	}
	uint64_t focus_id = focus->uid;
	static const StringName dropdown = "DropDown", slider = "Slider";
	if (focus->type == dropdown && focus->open) {
		PanoramaPanelData *menu = nullptr;
		for (PanoramaPanelData *c : focus->children) {
			if (c->internal && c->has_class("DropDownMenu")) {
				menu = c;
			}
		}
		if (menu && (_action(p_event, "ui_down") || _action(p_event, "ui_up"))) {
			int index = 0;
			for (uint32_t i = 0; i < menu->children.size(); i++) {
				if (menu->children[i]->id == focus->selected_option) {
					index = i;
				}
			}
			index = CLAMP(index + (_action(p_event, "ui_down") ? 1 : -1), 0, int(menu->children.size()) - 1);
			if (!menu->children.is_empty()) {
				panel_select_option(focus, menu->children[index]->id, true);
			}
			return true;
		}
		if (_action(p_event, "ui_accept") || _action(p_event, "ui_cancel")) {
			if (PanoramaPanelData *f = get_panel_data(focus_id)) {
				f->open = false;
				_mark_style_dirty(f);
			}
			return true;
		}
	}
	if (focus->type == slider) {
		double step = focus->attributes.has("increment") ? focus->attributes["increment"].to_float() : (focus->max_value - focus->min_value) / 20.0;
		bool inc = focus->vertical ? _action(p_event, "ui_up") : _action(p_event, "ui_right");
		bool dec = focus->vertical ? _action(p_event, "ui_down") : _action(p_event, "ui_left");
		if (inc || dec) {
			panel_set_value(focus, focus->value + (inc ? step : -step), true);
			return true;
		}
	}
	if (_action(p_event, "ui_focus_next")) {
		_move_focus(1);
		return true;
	}
	if (_action(p_event, "ui_focus_prev")) {
		_move_focus(-1);
		return true;
	}
	if (_action(p_event, "ui_accept")) {
		if (p_event->is_echo()) {
			return true;
		}
		pointer_target_uid = 0;
		_set_pressed(focus, true);
		return true;
	}
	if (_action_released(p_event, "ui_accept")) {
		PanoramaPanelData *pressed = get_panel_data(pressed_uid);
		_set_pressed(nullptr, false);
		if (pressed && pressed->uid == focus_id) {
			if (pressed->type == StringName("TextEntry")) {
				fire_panel_event(pressed, "oninputsubmit");
			} else {
				activate_panel(pressed);
			}
			return true;
		}
		return false;
	}
	if (_action(p_event, "ui_cancel")) {
		for (PanoramaPanelData *a = focus; a; a = a->parent) {
			if (script_host->has_panel_event(a, "oncancel")) {
				fire_panel_event(a, "oncancel");
				return true;
			}
		}
		return false;
	}
	if (_action(p_event, "ui_up")) {
		_move_focus_spatial(Vector2(0, -1));
		return true;
	}
	if (_action(p_event, "ui_down")) {
		_move_focus_spatial(Vector2(0, 1));
		return true;
	}
	if (_action(p_event, "ui_left")) {
		_move_focus_spatial(Vector2(-1, 0));
		return true;
	}
	if (_action(p_event, "ui_right")) {
		_move_focus_spatial(Vector2(1, 0));
		return true;
	}
	return false;
}
