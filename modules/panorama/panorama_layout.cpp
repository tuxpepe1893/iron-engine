/**************************************************************************/
/*  panorama_layout.cpp                                                   */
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

// Panorama UI: layout (sizing units, flow-children, alignment, scrolling) and text measurement.
#include "panorama_view.h"

#include "core/io/resource_loader.h"
#include "core/math/math_defs.h"
#include "scene/resources/font.h"
#include "scene/resources/text_paragraph.h"
#include "scene/resources/texture.h"
#include "scene/resources/theme.h"
#include "scene/theme/theme_db.h"
#include "servers/text/text_server.h"

static float _resolve_length(const PanoramaLength &p_length, float p_reference, float p_scale) {
	switch (p_length.type) {
		case PanoramaLength::PX:
			return p_length.value * p_scale;
		case PanoramaLength::PERCENT:
			return p_reference * p_length.value / 100.0;
		default:
			return 0.0;
	}
}

static void _edges(const PanoramaPanelData *p, const Size2 &p_reference, float &r_left, float &r_top, float &r_right, float &r_bottom) {
	const PanoramaComputedStyle &s = p->style;
	float k = p->scale;
	r_top = _resolve_length(s.padding[PANORAMA_TOP], p_reference.y, k) + (s.border_solid[PANORAMA_TOP] ? s.border_width[PANORAMA_TOP] * k : 0.0f);
	r_right = _resolve_length(s.padding[PANORAMA_RIGHT], p_reference.x, k) + (s.border_solid[PANORAMA_RIGHT] ? s.border_width[PANORAMA_RIGHT] * k : 0.0f);
	r_bottom = _resolve_length(s.padding[PANORAMA_BOTTOM], p_reference.y, k) + (s.border_solid[PANORAMA_BOTTOM] ? s.border_width[PANORAMA_BOTTOM] * k : 0.0f);
	r_left = _resolve_length(s.padding[PANORAMA_LEFT], p_reference.x, k) + (s.border_solid[PANORAMA_LEFT] ? s.border_width[PANORAMA_LEFT] * k : 0.0f);
}

static void _margins(const PanoramaPanelData *p, const Size2 &p_reference, float &r_left, float &r_top, float &r_right, float &r_bottom) {
	const PanoramaComputedStyle &s = p->style;
	float k = p->scale;
	r_top = _resolve_length(s.margin[PANORAMA_TOP], p_reference.y, k);
	r_right = _resolve_length(s.margin[PANORAMA_RIGHT], p_reference.x, k);
	r_bottom = _resolve_length(s.margin[PANORAMA_BOTTOM], p_reference.y, k);
	r_left = _resolve_length(s.margin[PANORAMA_LEFT], p_reference.x, k);
}

Vector2 PanoramaView::_padding_origin(const PanoramaPanelData *p) const {
	float l, t, r, b;
	_edges(p, p->rect.size, l, t, r, b);
	return Vector2(l, t);
}

Size2 PanoramaView::_padding_size(const PanoramaPanelData *p) const {
	float l, t, r, b;
	_edges(p, p->rect.size, l, t, r, b);
	return Size2(MAX(0.0f, p->rect.size.x - l - r), MAX(0.0f, p->rect.size.y - t - b));
}

bool PanoramaView::_in_flow(const PanoramaPanelData *c) const {
	if (!c->visible || !c->style.visible || c->style.position_absolute) {
		return false;
	}
	return !(c->internal && c->has_class("DropDownMenu"));
}

// position: absolute | fixed panels are laid out outside the flow of their parent.
static bool _is_absolute(const PanoramaPanelData *c) {
	return c->visible && c->style.visible && c->style.position_absolute && !c->internal;
}

static bool _is_vertical_flow(PanoramaFlow p_flow) {
	return p_flow == PANORAMA_FLOW_DOWN || p_flow == PANORAMA_FLOW_UP || p_flow == PANORAMA_FLOW_DOWN_WRAP;
}

// The default font follows the theme's default font, as a Control's does: the project theme
// (gui/theme/custom) when it sets one, then the engine's default theme (David Mono, or
// gui/theme/custom_font).
Ref<Font> panorama_theme_default_font() {
	ThemeDB *db = ThemeDB::get_singleton();
	if (!db) {
		return Ref<Font>();
	}
	const Ref<Theme> project = db->get_project_theme();
	if (project.is_valid() && project->has_default_font()) {
		return project->get_default_font();
	}
	const Ref<Theme> engine = db->get_default_theme();
	if (engine.is_valid() && engine->has_default_font()) {
		return engine->get_default_font();
	}
	return db->get_fallback_font();
}

int panorama_theme_default_font_size() {
	ThemeDB *db = ThemeDB::get_singleton();
	if (!db) {
		return 16;
	}
	const Ref<Theme> project = db->get_project_theme();
	if (project.is_valid() && project->has_default_font_size()) {
		return project->get_default_font_size();
	}
	const Ref<Theme> engine = db->get_default_theme();
	if (engine.is_valid() && engine->has_default_font_size()) {
		return engine->get_default_font_size();
	}
	return db->get_fallback_font_size();
}

Ref<Font> PanoramaView::_get_font(const PanoramaComputedStyle &p_style) {
	String key = p_style.font_family + "|" + itos(p_style.font_weight) + "|" + itos(p_style.font_italic) + "|" + String::num(p_style.letter_spacing);
	Ref<Font> *cached = font_cache.getptr(key);
	if (cached) {
		return *cached;
	}
	Ref<Font> fallback = panorama_theme_default_font();
	Ref<Font> base;
	bool needs_synthetic_style = true;
	const String &family = p_style.font_family;
	if (family.is_empty()) {
		base = fallback;
	} else if (family.begins_with("res://") || family.begins_with("user://") || family.ends_with(".ttf") || family.ends_with(".otf") || family.ends_with(".woff") || family.ends_with(".woff2") || family.ends_with(".tres") || family.ends_with(".fnt")) {
		String path = panorama_resolve_path(family, layout_path);
		if (ResourceLoader::exists(path)) {
			base = ResourceLoader::load(path);
		}
		if (base.is_null()) {
			report_error("Cannot load font '" + family + "', using the default font", String(), 0, true);
			base = fallback;
		}
	} else {
		Ref<SystemFont> sys;
		sys.instantiate();
		PackedStringArray names;
		for (const String &n : family.split(",", false)) {
			names.push_back(n.strip_edges().trim_prefix("\"").trim_suffix("\"").trim_prefix("'").trim_suffix("'"));
		}
		sys->set_font_names(names);
		sys->set_font_weight(p_style.font_weight);
		sys->set_font_italic(p_style.font_italic);
		if (fallback.is_valid()) {
			TypedArray<Font> fallbacks;
			fallbacks.push_back(fallback);
			sys->set_fallbacks(fallbacks);
		}
		base = sys;
		needs_synthetic_style = false;
	}
	Ref<Font> result = base;
	bool bold = p_style.font_weight >= 600;
	bool italic = p_style.font_italic;
	if (base.is_valid() && ((needs_synthetic_style && (bold || italic || p_style.font_weight <= 300)) || p_style.letter_spacing != 0.0)) {
		Ref<FontVariation> var;
		var.instantiate();
		var->set_base_font(base);
		if (needs_synthetic_style) {
			if (p_style.font_weight != 400) {
				var->set_variation_embolden(CLAMP((p_style.font_weight - 400) / 300.0f * 0.6f, -0.6f, 1.2f));
			}
			if (italic) {
				var->set_variation_transform(Transform2D(Vector2(1, 0), Vector2(0.2, 1), Vector2()));
			}
		}
		if (p_style.letter_spacing != 0.0) {
			var->set_spacing(TextServer::SPACING_GLYPH, int(Math::round(p_style.letter_spacing)));
		}
		result = var;
	}
	font_cache[key] = result;
	return result;
}

Ref<TextParagraph> PanoramaView::_get_paragraph(PanoramaPanelData *p, float p_width) {
	const PanoramaComputedStyle &s = p->style;
	String text = panel_get_display_text(p);
	if (p->type == StringName("TextEntry")) {
		text = p->password ? String("*").repeat(p->text_source.length()) : p->text_source;
	}
	int font_size = MAX(1, int(Math::round(s.font_size * p->scale)));
	bool wrap = !s.white_space_nowrap && p_width > 0.0;
	String key = text + "|" + itos(font_size) + "|" + String::num(p_width) + "|" + itos(s.text_align) + "|" + itos(wrap) + "|" + itos(s.text_overflow) + "|" + String::num(s.line_height) + "|" + s.font_family + "|" + itos(s.font_weight) + "|" + itos(s.font_italic) + "|" + String::num(s.letter_spacing);
	if (p->paragraph.is_valid() && p->paragraph_key == key) {
		return p->paragraph;
	}
	Ref<TextParagraph> para;
	para.instantiate();
	Ref<Font> font = _get_font(s);
	if (font.is_valid()) {
		para->add_string(text, font, font_size);
	}
	if (wrap) {
		para->set_break_flags(TextServer::BREAK_MANDATORY | TextServer::BREAK_WORD_BOUND | TextServer::BREAK_ADAPTIVE);
	} else {
		para->set_break_flags(TextServer::BREAK_MANDATORY);
	}
	if (p_width > 0.0) {
		para->set_width(p_width);
	}
	static const HorizontalAlignment aligns[] = { HORIZONTAL_ALIGNMENT_LEFT, HORIZONTAL_ALIGNMENT_CENTER, HORIZONTAL_ALIGNMENT_RIGHT, HORIZONTAL_ALIGNMENT_FILL };
	para->set_alignment(aligns[CLAMP(s.text_align, 0, 3)]);
	if (s.text_overflow == 1 && p_width > 0.0) {
		para->set_text_overrun_behavior(TextServer::OVERRUN_TRIM_ELLIPSIS);
		if (!wrap) {
			para->set_max_lines_visible(1);
		}
	}
	if (s.line_height != 0.0 && font.is_valid()) {
		// A unitless line-height (stored negative) is a multiple of the font size.
		float line_px = s.line_height > 0.0 ? s.line_height * p->scale : -s.line_height * font_size;
		para->set_line_spacing(line_px - font->get_height(font_size));
	}
	p->paragraph = para;
	p->paragraph_key = key;
	return para;
}

Size2 PanoramaView::_measure_content(PanoramaPanelData *p, const Size2 &p_inner, bool p_width_known) {
	Size2 c;
	const PanoramaComputedStyle &s = p->style;
	static const StringName label = "Label", image = "Image", entry = "TextEntry";
	if (p->type == label) {
		Ref<TextParagraph> natural = _get_paragraph(p, -1);
		Size2 ns = natural->get_size();
		if (s.white_space_nowrap || ns.x <= p_inner.x + 0.01 || p_inner.x <= 0.0) {
			c = ns;
		} else {
			Ref<TextParagraph> wrapped = _get_paragraph(p, p_inner.x);
			c = Size2(p_width_known ? p_inner.x : MIN(ns.x, p_inner.x), wrapped->get_size().y);
		}
		c.x = Math::ceil(c.x);
		c.y = Math::ceil(c.y);
	} else if (p->type == image && p->image.is_valid()) {
		Size2 ts = p->image->get_size() * p->scale;
		if (p_width_known && ts.x > 0) {
			c = Size2(p_inner.x, p_inner.x * ts.y / ts.x);
		} else {
			c = ts;
		}
	} else if (p->type == entry) {
		Ref<Font> font = _get_font(s);
		int font_size = MAX(1, int(Math::round(s.font_size * p->scale)));
		if (font.is_valid()) {
			c = Size2(font->get_string_size(p->text_source, HORIZONTAL_ALIGNMENT_LEFT, -1, font_size).x, font->get_height(font_size));
		}
	}
	PanoramaFlow flow = s.flow;
	bool vertical = _is_vertical_flow(flow);
	Size2 acc;
	float line_main = 0.0, line_cross = 0.0;
	int counted = 0;
	float row_gap = s.row_gap * p->scale, column_gap = s.column_gap * p->scale;
	for (PanoramaPanelData *child : p->children) {
		if (!_in_flow(child)) {
			continue;
		}
		const PanoramaComputedStyle &cs = child->style;
		Size2 size = _compute_size(child, p_inner);
		float ml, mt, mr, mb;
		_margins(child, p_inner, ml, mt, mr, mb);
		// fill-parent-flow and percentages do not size a fit-children parent along the flow.
		if (flow != PANORAMA_FLOW_NONE) {
			if (vertical && cs.height.type == PanoramaLength::FILL_PARENT_FLOW) {
				size.y = 0;
			}
			if (!vertical && cs.width.type == PanoramaLength::FILL_PARENT_FLOW) {
				size.x = 0;
			}
		}
		if (cs.width.type == PanoramaLength::FILL_PARENT_FLOW && (flow == PANORAMA_FLOW_NONE || vertical)) {
			size.x = 0;
		}
		if (cs.height.type == PanoramaLength::FILL_PARENT_FLOW && (flow == PANORAMA_FLOW_NONE || !vertical)) {
			size.y = 0;
		}
		Size2 outer(size.x + ml + mr, size.y + mt + mb);
		switch (flow) {
			case PANORAMA_FLOW_NONE: {
				float ox = cs.x.type == PanoramaLength::PX ? cs.x.value * child->scale : 0.0f;
				float oy = cs.y.type == PanoramaLength::PX ? cs.y.value * child->scale : 0.0f;
				acc.x = MAX(acc.x, outer.x + MAX(0.0f, ox));
				acc.y = MAX(acc.y, outer.y + MAX(0.0f, oy));
			} break;
			case PANORAMA_FLOW_DOWN:
			case PANORAMA_FLOW_UP:
				acc.x = MAX(acc.x, outer.x);
				acc.y += outer.y + (counted > 0 ? row_gap : 0.0f);
				break;
			case PANORAMA_FLOW_RIGHT:
			case PANORAMA_FLOW_LEFT:
				acc.x += outer.x + (counted > 0 ? column_gap : 0.0f);
				acc.y = MAX(acc.y, outer.y);
				break;
			case PANORAMA_FLOW_RIGHT_WRAP: {
				if (line_main > 0.0 && line_main + column_gap + outer.x > p_inner.x + 0.01) {
					acc.x = MAX(acc.x, line_main);
					acc.y += line_cross + row_gap;
					line_main = 0.0;
					line_cross = 0.0;
				}
				line_main += outer.x + (line_main > 0.0 ? column_gap : 0.0f);
				line_cross = MAX(line_cross, outer.y);
			} break;
			case PANORAMA_FLOW_DOWN_WRAP: {
				if (line_main > 0.0 && line_main + row_gap + outer.y > p_inner.y + 0.01) {
					acc.y = MAX(acc.y, line_main);
					acc.x += line_cross + column_gap;
					line_main = 0.0;
					line_cross = 0.0;
				}
				line_main += outer.y + (line_main > 0.0 ? row_gap : 0.0f);
				line_cross = MAX(line_cross, outer.x);
			} break;
		}
		counted++;
	}
	if (flow == PANORAMA_FLOW_RIGHT_WRAP) {
		acc.x = MAX(acc.x, line_main);
		acc.y += line_cross;
	} else if (flow == PANORAMA_FLOW_DOWN_WRAP) {
		acc.y = MAX(acc.y, line_main);
		acc.x += line_cross;
	}
	return Size2(MAX(c.x, acc.x), MAX(c.y, acc.y));
}

Size2 PanoramaView::_compute_size(PanoramaPanelData *p, const Size2 &p_available, float p_fixed_w, float p_fixed_h) {
	const PanoramaComputedStyle &s = p->style;
	float k = p->scale;
	PanoramaLength wl = s.width, hl = s.height;
	if (wl.type == PanoramaLength::AUTO) {
		wl = PanoramaLength(p == root ? PanoramaLength::PERCENT : PanoramaLength::FIT_CHILDREN, 100);
	}
	if (hl.type == PanoramaLength::AUTO) {
		hl = PanoramaLength(p == root ? PanoramaLength::PERCENT : PanoramaLength::FIT_CHILDREN, 100);
	}
	float ml, mt, mr, mb;
	_margins(p, p_available, ml, mt, mr, mb);
	float el, et, er, eb;
	_edges(p, p_available, el, et, er, eb);
	float w = -1.0, h = -1.0;
	if (p_fixed_w >= 0.0) {
		w = p_fixed_w;
	} else if (wl.type == PanoramaLength::PX) {
		w = wl.value * k;
	} else if (wl.type == PanoramaLength::PERCENT) {
		w = p_available.x * wl.value / 100.0;
	} else if (wl.type == PanoramaLength::FILL_PARENT_FLOW) {
		w = MAX(0.0f, p_available.x - ml - mr);
	}
	if (p_fixed_h >= 0.0) {
		h = p_fixed_h;
	} else if (hl.type == PanoramaLength::PX) {
		h = hl.value * k;
	} else if (hl.type == PanoramaLength::PERCENT) {
		h = p_available.y * hl.value / 100.0;
	} else if (hl.type == PanoramaLength::FILL_PARENT_FLOW) {
		h = MAX(0.0f, p_available.y - mt - mb);
	}
	bool need_w = w < 0.0 && wl.type == PanoramaLength::FIT_CHILDREN;
	bool need_h = h < 0.0 && hl.type == PanoramaLength::FIT_CHILDREN;
	if (wl.type == PanoramaLength::HEIGHT_PERCENTAGE && h >= 0.0) {
		w = h * wl.value / 100.0;
	}
	if (hl.type == PanoramaLength::WIDTH_PERCENTAGE && w >= 0.0) {
		h = w * hl.value / 100.0;
	}
	if (need_w || need_h) {
		Size2 inner(w >= 0.0 ? w - el - er : p_available.x - el - er - ml - mr, h >= 0.0 ? h - et - eb : p_available.y - et - eb - mt - mb);
		inner.x = MAX(inner.x, 0.0f);
		inner.y = MAX(inner.y, 0.0f);
		Size2 content = _measure_content(p, inner, w >= 0.0);
		if (need_w) {
			w = content.x + el + er;
		}
		if (need_h) {
			h = content.y + et + eb;
		}
	}
	if (wl.type == PanoramaLength::HEIGHT_PERCENTAGE && h >= 0.0) {
		w = h * wl.value / 100.0;
	}
	if (hl.type == PanoramaLength::WIDTH_PERCENTAGE && w >= 0.0) {
		h = w * hl.value / 100.0;
	}
	w = MAX(w, 0.0f);
	h = MAX(h, 0.0f);
	if (s.min_width.type == PanoramaLength::PX || s.min_width.type == PanoramaLength::PERCENT) {
		w = MAX(w, _resolve_length(s.min_width, p_available.x, k));
	}
	if (s.max_width.type == PanoramaLength::PX || s.max_width.type == PanoramaLength::PERCENT) {
		w = MIN(w, _resolve_length(s.max_width, p_available.x, k));
	}
	if (s.min_height.type == PanoramaLength::PX || s.min_height.type == PanoramaLength::PERCENT) {
		h = MAX(h, _resolve_length(s.min_height, p_available.y, k));
	}
	if (s.max_height.type == PanoramaLength::PX || s.max_height.type == PanoramaLength::PERCENT) {
		h = MIN(h, _resolve_length(s.max_height, p_available.y, k));
	}
	return Size2(w, h);
}

static float _align(int p_align, float p_space, float p_size, float p_margin_start, float p_margin_end) {
	switch (p_align) {
		case 1:
			return (p_space - p_size - p_margin_start - p_margin_end) * 0.5 + p_margin_start;
		case 2:
			return p_space - p_size - p_margin_end;
		default:
			return p_margin_start;
	}
}

static bool _margin_is_auto(const PanoramaPanelData *p, int p_side) {
	return p->style.margin[p_side].type == PanoramaLength::AUTO;
}

void PanoramaView::_arrange(PanoramaPanelData *p, const Rect2 &p_rect) {
	p->rect = p_rect;
	p->laid_out = true;
	const PanoramaComputedStyle &s = p->style;
	float el, et, er, eb;
	_edges(p, p_rect.size, el, et, er, eb);
	Vector2 origin(el, et);
	Size2 inner(MAX(0.0f, p_rect.size.x - el - er), MAX(0.0f, p_rect.size.y - et - eb));
	PanoramaFlow flow = s.flow;
	bool vertical = _is_vertical_flow(flow);
	bool wrapping = flow == PANORAMA_FLOW_RIGHT_WRAP || flow == PANORAMA_FLOW_DOWN_WRAP;
	// CSS containers (HTML layouts): block and flex boxes stretch, grow, align and distribute their items.
	bool flex_box = s.display == PANORAMA_DISPLAY_FLEX || s.display == PANORAMA_DISPLAY_INLINE_FLEX;
	bool block_box = s.display == PANORAMA_DISPLAY_BLOCK || s.display == PANORAMA_DISPLAY_INLINE_BLOCK;
	bool css_box = (flex_box || block_box) && flow != PANORAMA_FLOW_NONE;
	float main_gap = (vertical ? s.row_gap : s.column_gap) * p->scale;
	float cross_gap = (vertical ? s.column_gap : s.row_gap) * p->scale;

	struct Item {
		PanoramaPanelData *panel;
		Size2 size;
		float ml, mt, mr, mb;
		Vector2 pos;
		float grow = 0.0;
	};
	LocalVector<Item> items;
	float used_main = 0.0;
	float total_weight = 0.0;
	for (PanoramaPanelData *child : p->children) {
		if (!_in_flow(child)) {
			continue;
		}
		Item it;
		it.panel = child;
		_margins(child, inner, it.ml, it.mt, it.mr, it.mb);
		const PanoramaComputedStyle &cs = child->style;
		bool fill_main = flow != PANORAMA_FLOW_NONE && !wrapping && (vertical ? cs.height.type : cs.width.type) == PanoramaLength::FILL_PARENT_FLOW;
		if (fill_main) {
			total_weight += MAX(0.0f, vertical ? cs.height.value : cs.width.value);
			it.size = Size2(-1, -1);
		} else {
			it.size = _compute_size(child, inner);
			if (css_box && flex_box && !wrapping && cs.flex_grow > 0.0f) {
				it.grow = cs.flex_grow;
				if (cs.flex_basis_zero) {
					(vertical ? it.size.y : it.size.x) = 0.0f;
				}
			}
			used_main += vertical ? it.size.y : it.size.x;
		}
		used_main += vertical ? it.mt + it.mb : it.ml + it.mr;
		items.push_back(it);
	}
	if (flow != PANORAMA_FLOW_NONE && !wrapping && items.size() > 1) {
		used_main += main_gap * (items.size() - 1);
	}
	if (total_weight > 0.0) {
		float remaining = MAX(0.0f, (vertical ? inner.y : inner.x) - used_main);
		for (Item &it : items) {
			if (it.size.x >= 0.0) {
				continue;
			}
			const PanoramaComputedStyle &cs = it.panel->style;
			float share = remaining * MAX(0.0f, vertical ? cs.height.value : cs.width.value) / total_weight;
			it.size = vertical ? _compute_size(it.panel, inner, -1, share) : _compute_size(it.panel, inner, share, -1);
		}
	}

	float start_offset = 0.0;
	float between_extra = 0.0;
	if (css_box && !wrapping) {
		const float main_inner = vertical ? inner.y : inner.x;
		const float cross_inner = vertical ? inner.x : inner.y;
		// Flex growth and cross-axis stretch change item sizes: compute those once.
		float total_grow = 0.0;
		for (const Item &it : items) {
			total_grow += it.grow;
		}
		float grow_free = total_grow > 0.0f ? MAX(0.0f, main_inner - used_main) : 0.0f;
		for (Item &it : items) {
			const PanoramaComputedStyle &cs = it.panel->style;
			PanoramaAlign align = cs.align_self != PANORAMA_ALIGN_AUTO ? cs.align_self : (flex_box ? s.align_items : ((cs.display == PANORAMA_DISPLAY_BLOCK || cs.display == PANORAMA_DISPLAY_FLEX) ? PANORAMA_ALIGN_STRETCH : PANORAMA_ALIGN_START));
			bool cross_auto = (vertical ? cs.width.type : cs.height.type) == PanoramaLength::AUTO && cs.display != PANORAMA_DISPLAY_DEFAULT;
			bool cross_margin_auto = vertical ? (_margin_is_auto(it.panel, PANORAMA_LEFT) || _margin_is_auto(it.panel, PANORAMA_RIGHT)) : (_margin_is_auto(it.panel, PANORAMA_TOP) || _margin_is_auto(it.panel, PANORAMA_BOTTOM));
			bool explicit_align = vertical ? cs.horizontal_align >= 0 : cs.vertical_align >= 0;
			bool stretch = align == PANORAMA_ALIGN_STRETCH && cross_auto && !cross_margin_auto && !explicit_align;
			bool grows = it.grow > 0.0f && grow_free > 0.0f;
			if (!stretch && !grows) {
				continue;
			}
			float main_size = vertical ? it.size.y : it.size.x;
			if (grows) {
				main_size += grow_free * it.grow / total_grow;
			}
			float cross_size = MAX(0.0f, cross_inner - (vertical ? it.ml + it.mr : it.mt + it.mb));
			float fixed_w = vertical ? (stretch ? cross_size : -1.0f) : (grows ? main_size : -1.0f);
			float fixed_h = vertical ? (grows ? main_size : -1.0f) : (stretch ? cross_size : -1.0f);
			it.size = _compute_size(it.panel, inner, fixed_w, fixed_h);
		}
		// Free space left on the main axis goes to auto margins, or is distributed by justify-content.
		float outer_main = 0.0;
		float auto_slots = 0.0;
		for (const Item &it : items) {
			outer_main += vertical ? it.size.y + it.mt + it.mb : it.size.x + it.ml + it.mr;
			auto_slots += (_margin_is_auto(it.panel, vertical ? PANORAMA_TOP : PANORAMA_LEFT) ? 1 : 0) + (_margin_is_auto(it.panel, vertical ? PANORAMA_BOTTOM : PANORAMA_RIGHT) ? 1 : 0);
		}
		if (items.size() > 1) {
			outer_main += main_gap * (items.size() - 1);
		}
		float free_space = MAX(0.0f, main_inner - outer_main);
		if (auto_slots > 0.0f && free_space > 0.0f) {
			float share = free_space / auto_slots;
			for (Item &it : items) {
				if (_margin_is_auto(it.panel, vertical ? PANORAMA_TOP : PANORAMA_LEFT)) {
					(vertical ? it.mt : it.ml) += share;
				}
				if (_margin_is_auto(it.panel, vertical ? PANORAMA_BOTTOM : PANORAMA_RIGHT)) {
					(vertical ? it.mb : it.mr) += share;
				}
			}
		} else if (flex_box && free_space > 0.0f) {
			int n = items.size();
			switch (s.justify_content) {
				case PANORAMA_JUSTIFY_CENTER:
					start_offset = free_space * 0.5f;
					break;
				case PANORAMA_JUSTIFY_END:
					start_offset = free_space;
					break;
				case PANORAMA_JUSTIFY_SPACE_BETWEEN:
					between_extra = n > 1 ? free_space / (n - 1) : 0.0f;
					break;
				case PANORAMA_JUSTIFY_SPACE_AROUND:
					between_extra = n > 0 ? free_space / n : 0.0f;
					start_offset = between_extra * 0.5f;
					break;
				case PANORAMA_JUSTIFY_SPACE_EVENLY:
					between_extra = free_space / (n + 1);
					start_offset = between_extra;
					break;
				default:
					break;
			}
		}
	}

	float cursor = start_offset;
	float line_main = 0.0, line_cross = 0.0, line_offset = 0.0;
	bool first_in_line = true;
	for (Item &it : items) {
		const PanoramaComputedStyle &cs = it.panel->style;
		Vector2 pos;
		Size2 outer(it.size.x + it.ml + it.mr, it.size.y + it.mt + it.mb);
		// Cross-axis alignment: an explicit horizontal-align/vertical-align wins, then auto margins, then align-items.
		int h_align = cs.horizontal_align;
		int v_align = cs.vertical_align;
		if (css_box && !wrapping) {
			PanoramaAlign align = cs.align_self != PANORAMA_ALIGN_AUTO ? cs.align_self : (flex_box ? s.align_items : PANORAMA_ALIGN_START);
			int code = align == PANORAMA_ALIGN_CENTER ? 1 : (align == PANORAMA_ALIGN_END ? 2 : 0);
			if (vertical) {
				bool l = _margin_is_auto(it.panel, PANORAMA_LEFT), r = _margin_is_auto(it.panel, PANORAMA_RIGHT);
				if (l || r) {
					code = l && r ? 1 : (l ? 2 : 0);
					h_align = -1;
				}
				if (h_align < 0) {
					h_align = code;
				}
			} else {
				bool t = _margin_is_auto(it.panel, PANORAMA_TOP), b = _margin_is_auto(it.panel, PANORAMA_BOTTOM);
				if (t || b) {
					code = t && b ? 1 : (t ? 2 : 0);
					v_align = -1;
				}
				if (v_align < 0) {
					v_align = code;
				}
			}
		}
		float step = (vertical ? outer.y : outer.x) + main_gap + between_extra;
		switch (flow) {
			case PANORAMA_FLOW_NONE:
				pos.x = _align(h_align, inner.x, it.size.x, it.ml, it.mr);
				pos.y = _align(v_align, inner.y, it.size.y, it.mt, it.mb);
				break;
			case PANORAMA_FLOW_DOWN:
				pos.x = _align(h_align, inner.x, it.size.x, it.ml, it.mr);
				pos.y = cursor + it.mt;
				cursor += step;
				break;
			case PANORAMA_FLOW_UP:
				pos.x = _align(h_align, inner.x, it.size.x, it.ml, it.mr);
				pos.y = inner.y - cursor - it.mb - it.size.y;
				cursor += step;
				break;
			case PANORAMA_FLOW_RIGHT:
				pos.y = _align(v_align, inner.y, it.size.y, it.mt, it.mb);
				pos.x = cursor + it.ml;
				cursor += step;
				break;
			case PANORAMA_FLOW_LEFT:
				pos.y = _align(v_align, inner.y, it.size.y, it.mt, it.mb);
				pos.x = inner.x - cursor - it.mr - it.size.x;
				cursor += step;
				break;
			case PANORAMA_FLOW_RIGHT_WRAP:
				if (!first_in_line && line_main + main_gap + outer.x > inner.x + 0.01) {
					line_offset += line_cross + cross_gap;
					line_main = 0.0;
					line_cross = 0.0;
					first_in_line = true;
				}
				if (!first_in_line) {
					line_main += main_gap;
				}
				pos.x = line_main + it.ml;
				pos.y = line_offset + it.mt;
				line_main += outer.x;
				line_cross = MAX(line_cross, outer.y);
				first_in_line = false;
				break;
			case PANORAMA_FLOW_DOWN_WRAP:
				if (!first_in_line && line_main + main_gap + outer.y > inner.y + 0.01) {
					line_offset += line_cross + cross_gap;
					line_main = 0.0;
					line_cross = 0.0;
					first_in_line = true;
				}
				if (!first_in_line) {
					line_main += main_gap;
				}
				pos.y = line_main + it.mt;
				pos.x = line_offset + it.ml;
				line_main += outer.y;
				line_cross = MAX(line_cross, outer.x);
				first_in_line = false;
				break;
		}
		pos.x += _resolve_length(cs.x, inner.x, it.panel->scale);
		pos.y += _resolve_length(cs.y, inner.y, it.panel->scale);
		it.pos = origin + pos;
	}
	// Content extent (for scrolling).
	Size2 extent;
	for (const Item &it : items) {
		extent.x = MAX(extent.x, it.pos.x - origin.x + it.size.x + it.mr);
		extent.y = MAX(extent.y, it.pos.y - origin.y + it.size.y + it.mb);
	}
	p->content_size = extent;
	Vector2 max_scroll(MAX(0.0f, extent.x - inner.x), MAX(0.0f, extent.y - inner.y));
	p->scroll_offset.x = s.overflow_x == PANORAMA_OVERFLOW_SCROLL ? CLAMP(p->scroll_offset.x, 0.0f, max_scroll.x) : 0.0f;
	p->scroll_offset.y = s.overflow_y == PANORAMA_OVERFLOW_SCROLL ? CLAMP(p->scroll_offset.y, 0.0f, max_scroll.y) : 0.0f;
	for (const Item &it : items) {
		it.panel->rect = Rect2(it.pos, it.size);
	}
	// position: absolute | fixed panels sit outside the flow, placed by top/right/bottom/left in this panel's padding box
	// (inside the border, over the padding).
	float border_l = s.border_solid[PANORAMA_LEFT] ? s.border_width[PANORAMA_LEFT] * p->scale : 0.0f;
	float border_t = s.border_solid[PANORAMA_TOP] ? s.border_width[PANORAMA_TOP] * p->scale : 0.0f;
	float border_r = s.border_solid[PANORAMA_RIGHT] ? s.border_width[PANORAMA_RIGHT] * p->scale : 0.0f;
	float border_b = s.border_solid[PANORAMA_BOTTOM] ? s.border_width[PANORAMA_BOTTOM] * p->scale : 0.0f;
	const Vector2 abs_origin(border_l, border_t);
	const Size2 abs_inner(MAX(0.0f, p_rect.size.x - border_l - border_r), MAX(0.0f, p_rect.size.y - border_t - border_b));
	for (PanoramaPanelData *child : p->children) {
		if (!_is_absolute(child)) {
			continue;
		}
		const PanoramaComputedStyle &cs = child->style;
		float ml, mt, mr, mb;
		_margins(child, abs_inner, ml, mt, mr, mb);
		float k = child->scale;
		bool has_top = cs.inset[PANORAMA_TOP].type != PanoramaLength::AUTO, has_right = cs.inset[PANORAMA_RIGHT].type != PanoramaLength::AUTO;
		bool has_bottom = cs.inset[PANORAMA_BOTTOM].type != PanoramaLength::AUTO, has_left = cs.inset[PANORAMA_LEFT].type != PanoramaLength::AUTO;
		float top = _resolve_length(cs.inset[PANORAMA_TOP], abs_inner.y, k), right = _resolve_length(cs.inset[PANORAMA_RIGHT], abs_inner.x, k);
		float bottom = _resolve_length(cs.inset[PANORAMA_BOTTOM], abs_inner.y, k), left = _resolve_length(cs.inset[PANORAMA_LEFT], abs_inner.x, k);
		float fixed_w = -1.0f, fixed_h = -1.0f;
		if (cs.width.type == PanoramaLength::AUTO && has_left && has_right) {
			fixed_w = MAX(0.0f, abs_inner.x - left - right - ml - mr);
		}
		if (cs.height.type == PanoramaLength::AUTO && has_top && has_bottom) {
			fixed_h = MAX(0.0f, abs_inner.y - top - bottom - mt - mb);
		}
		Size2 size = _compute_size(child, abs_inner, fixed_w, fixed_h);
		Vector2 pos;
		pos.x = has_left ? left + ml : (has_right ? abs_inner.x - right - mr - size.x : _align(cs.horizontal_align, abs_inner.x, size.x, ml, mr));
		pos.y = has_top ? top + mt : (has_bottom ? abs_inner.y - bottom - mb - size.y : _align(cs.vertical_align, abs_inner.y, size.y, mt, mb));
		child->rect = Rect2(abs_origin + pos, size);
	}
	_arrange_widget_parts(p, inner, origin);
	for (PanoramaPanelData *child : p->children) {
		if (!_in_flow(child) && !_is_absolute(child) && !(child->internal && child->has_class("DropDownMenu") && p->open)) {
			child->laid_out = false;
			continue;
		}
		_arrange(child, child->rect);
	}
}

void PanoramaView::_arrange_widget_parts(PanoramaPanelData *p, const Size2 &p_inner, const Vector2 &p_origin) {
	static const StringName slider = "Slider", progress = "ProgressBar", dropdown = "DropDown";
	if (p->type != slider && p->type != progress && p->type != dropdown) {
		return;
	}
	double range = p->max_value - p->min_value;
	float fraction = range != 0.0 ? CLAMP(float((p->value - p->min_value) / range), 0.0f, 1.0f) : 0.0f;
	for (PanoramaPanelData *c : p->children) {
		if (!c->internal) {
			continue;
		}
		Rect2 r = c->rect;
		if (c->has_class("SliderTrackProgress")) {
			if (p->vertical) {
				r.size.y = p_inner.y * fraction;
				r.position.y = p_origin.y + p_inner.y - r.size.y;
			} else {
				r.size.x = p_inner.x * fraction;
				r.position.x = p_origin.x;
			}
		} else if (c->has_class("SliderKnob")) {
			if (p->vertical) {
				r.position.y = p_origin.y + (p_inner.y - r.size.y) * (1.0f - fraction);
			} else {
				r.position.x = p_origin.x + (p_inner.x - r.size.x) * fraction;
			}
		} else if (c->has_class("ProgressBarLeft")) {
			r.position = p_origin;
			r.size.x = p_inner.x * fraction;
		} else if (c->has_class("ProgressBarRight")) {
			r.position = Vector2(p_origin.x + p_inner.x * fraction, p_origin.y);
			r.size.x = p_inner.x * (1.0f - fraction);
		} else if (c->has_class("DropDownMenu")) {
			if (!p->open) {
				continue;
			}
			// The open menu hangs below the drop-down, outside its flow.
			Size2 size = _compute_size(c, Size2(p->rect.size.x, 100000.0f), p->rect.size.x, -1);
			r = Rect2(Vector2(0, p->rect.size.y), size);
		}
		c->rect = r;
	}
}
