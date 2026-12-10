/**************************************************************************/
/*  panorama_render.cpp                                                   */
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

// Panorama UI: drawing panels with RenderingServer canvas items.
#include "panorama_view.h"

#include "core/io/file_access.h"
#include "core/io/image.h"
#include "core/io/resource_loader.h"
#include "core/math/math_defs.h"
#include "core/math/math_funcs.h"
#include "scene/resources/font.h"
#include "scene/resources/gradient.h"
#include "scene/resources/image_texture.h"
#include "scene/resources/style_box_flat.h"
#include "scene/resources/text_paragraph.h"
#include "scene/resources/texture.h"
#include "servers/display/display_server.h"
#include "servers/rendering/rendering_server.h"

Ref<Texture2D> PanoramaView::_load_texture(const String &p_path) {
	Ref<Texture2D> *cached = texture_cache.getptr(p_path);
	if (cached) {
		return *cached;
	}
	Ref<Texture2D> tex;
	if (ResourceLoader::exists(p_path)) {
		tex = ResourceLoader::load(p_path);
	}
	if (tex.is_null() && FileAccess::exists(p_path)) {
		Ref<Image> img = Image::load_from_file(p_path);
		if (img.is_valid() && !img->is_empty()) {
			tex = ImageTexture::create_from_image(img);
		}
	}
	if (tex.is_valid()) {
		texture_cache[p_path] = tex;
		_watch_file(p_path);
	}
	return tex;
}

Transform2D PanoramaView::_panel_local_transform(const PanoramaPanelData *p) const {
	const PanoramaComputedStyle &s = p->style;
	Vector2 pos = p->rect.position;
	if (p->parent && !(p->internal && p->has_class("DropDownMenu"))) {
		pos -= p->parent->scroll_offset;
	}
	Vector2 size = p->rect.size;
	Vector2 origin = size * s.transform_origin;
	Vector2 translate(s.transform.translate_percent_x ? size.x * s.transform.translate.x / 100.0f : s.transform.translate.x * p->scale,
			s.transform.translate_percent_y ? size.y * s.transform.translate.y / 100.0f : s.transform.translate.y * p->scale);
	Transform2D xf(Math::deg_to_rad(s.transform.rotation), pos + origin + translate);
	xf.scale_basis(s.transform.scale * s.pre_transform_scale);
	xf.translate_local(-origin);
	return xf;
}

Transform2D PanoramaView::_get_screen_transform() const {
	return get_final_transform() * Transform2D().scaled(Vector2(view_scale, view_scale));
}

void PanoramaView::_free_render(PanoramaPanelData *p) {
	RenderingServer *rs = RenderingServer::get_singleton();
	if (!rs) {
		return;
	}
	if (p->overlay_item.is_valid()) {
		rs->free_rid(p->overlay_item);
		p->overlay_item = RID();
	}
	if (p->canvas_item.is_valid()) {
		rs->free_rid(p->canvas_item);
		p->canvas_item = RID();
	}
}

void PanoramaView::_render_panel(PanoramaPanelData *p, const Transform2D &p_parent_global, int p_draw_index) {
	RenderingServer *rs = RenderingServer::get_singleton();
	if (root_item.is_valid() && !p->canvas_item.is_valid()) {
		p->canvas_item = rs->canvas_item_create();
	}
	if (p->canvas_item.is_valid()) {
		rs->canvas_item_set_parent(p->canvas_item, p->parent && p->parent->canvas_item.is_valid() ? p->parent->canvas_item : root_item);
	}
	Transform2D local = _panel_local_transform(p);
	p->global_transform = p_parent_global * local;
	const PanoramaComputedStyle &s = p->style;
	bool is_visible = p->visible && s.visible && p->laid_out;
	if (p->canvas_item.is_valid()) {
		RID ci = p->canvas_item;
		rs->canvas_item_set_visible(ci, is_visible);
		rs->canvas_item_set_transform(ci, local);
		rs->canvas_item_set_draw_index(ci, p_draw_index);
		// An open drop-down menu floats above the panels drawn after its drop-down.
		bool floating = p->internal && p->parent && p->parent->open && p->has_class("DropDownMenu");
		rs->canvas_item_set_z_index(ci, floating ? 1000 : 0);
		Color modulate(1, 1, 1, s.opacity);
		if (s.wash_color.a > 0.0) {
			modulate.r = Math::lerp(1.0f, s.wash_color.r, s.wash_color.a);
			modulate.g = Math::lerp(1.0f, s.wash_color.g, s.wash_color.a);
			modulate.b = Math::lerp(1.0f, s.wash_color.b, s.wash_color.a);
		}
		rs->canvas_item_set_modulate(ci, modulate);
		bool clip = s.overflow_x == PANORAMA_OVERFLOW_CLIP || s.overflow_x == PANORAMA_OVERFLOW_SCROLL || s.overflow_y == PANORAMA_OVERFLOW_CLIP || s.overflow_y == PANORAMA_OVERFLOW_SCROLL || p->type == StringName("TextEntry");
		rs->canvas_item_set_clip(ci, clip);
		rs->canvas_item_set_custom_rect(ci, clip, Rect2(Point2(), p->rect.size));
		rs->canvas_item_clear(ci);
		if (p->overlay_item.is_valid()) {
			rs->canvas_item_clear(p->overlay_item);
		}
		if (is_visible) {
			_draw_panel_content(p);
		}
	}
	// Children are drawn in z-index order (stable, so document order breaks ties).
	LocalVector<PanoramaPanelData *> ordered;
	for (PanoramaPanelData *c : p->children) {
		ordered.push_back(c);
	}
	for (uint32_t i = 1; i < ordered.size(); i++) {
		// Insertion sort keeps equal z-index children in document order.
		PanoramaPanelData *v = ordered[i];
		int j = int(i) - 1;
		while (j >= 0 && ordered[j]->style.z_index > v->style.z_index) {
			ordered[j + 1] = ordered[j];
			j--;
		}
		ordered[j + 1] = v;
	}
	for (uint32_t i = 0; i < ordered.size(); i++) {
		_render_panel(ordered[i], p->global_transform, int(i));
	}
}

static float _radius_px(const PanoramaLength &p_length, const Size2 &p_size, float p_scale) {
	float r = 0.0;
	if (p_length.type == PanoramaLength::PX) {
		r = p_length.value * p_scale;
	} else if (p_length.type == PanoramaLength::PERCENT) {
		r = MIN(p_size.x, p_size.y) * p_length.value / 100.0;
	}
	return CLAMP(r, 0.0f, MIN(p_size.x, p_size.y) * 0.5f);
}

// Gradients are generated on the CPU (GradientTexture2D updates later, on the next frame).
static Ref<Texture2D> _make_gradient_texture(const PanoramaGradient &p_gradient) {
	const int size = 128;
	Ref<Gradient> gradient;
	gradient.instantiate();
	gradient->set_offsets(p_gradient.offsets);
	gradient->set_colors(p_gradient.colors);
	Ref<Image> image = Image::create_empty(size, size, false, Image::FORMAT_RGBA8);
	Vector2 axis = p_gradient.to - p_gradient.from;
	float axis_len2 = axis.length_squared();
	float radius = p_gradient.to.length();
	for (int y = 0; y < size; y++) {
		for (int x = 0; x < size; x++) {
			Vector2 uv((x + 0.5f) / size, (y + 0.5f) / size);
			float t = 0.0f;
			if (p_gradient.radial) {
				t = radius > 0.0f ? (uv - p_gradient.from).length() / radius : 0.0f;
			} else if (axis_len2 > 0.0f) {
				t = (uv - p_gradient.from).dot(axis) / axis_len2;
			}
			image->set_pixel(x, y, gradient->get_color_at_offset(CLAMP(t, 0.0f, 1.0f)));
		}
	}
	return ImageTexture::create_from_image(image);
}

// Outline of a rectangle with per-corner radii (top-left, top-right, bottom-right, bottom-left).
static Vector<Vector2> _rounded_rect_points(const Rect2 &p_rect, const int p_radii[4]) {
	Vector<Vector2> points;
	const Vector2 centers[4] = {
		p_rect.position + Vector2(p_radii[0], p_radii[0]),
		Vector2(p_rect.get_end().x - p_radii[1], p_rect.position.y + p_radii[1]),
		p_rect.get_end() - Vector2(p_radii[2], p_radii[2]),
		Vector2(p_rect.position.x + p_radii[3], p_rect.get_end().y - p_radii[3]),
	};
	const float start_angles[4] = { Math::PI, Math::PI * 1.5f, 0.0f, Math::PI * 0.5f };
	for (int c = 0; c < 4; c++) {
		if (p_radii[c] <= 0) {
			points.push_back(centers[c]);
			continue;
		}
		const int segments = 8;
		for (int i = 0; i <= segments; i++) {
			float a = start_angles[c] + (Math::PI * 0.5f) * i / segments;
			points.push_back(centers[c] + Vector2(Math::cos(a), Math::sin(a)) * p_radii[c]);
		}
	}
	return points;
}

void PanoramaView::_draw_panel_content(PanoramaPanelData *p) {
	RenderingServer *rs = RenderingServer::get_singleton();
	RID ci = p->canvas_item;
	const PanoramaComputedStyle &s = p->style;
	Size2 size = p->rect.size;
	float k = p->scale;
	Rect2 box(Point2(), size);
	int radii[4];
	bool rounded = false;
	for (int i = 0; i < 4; i++) {
		radii[i] = int(Math::round(_radius_px(s.border_radius[i], size, k)));
		rounded = rounded || radii[i] > 0;
	}
	float widths[4];
	bool any_border = false;
	bool same_color = true;
	for (int i = 0; i < 4; i++) {
		widths[i] = s.border_solid[i] ? s.border_width[i] * k : 0.0f;
		any_border = any_border || (widths[i] > 0.0f && s.border_color[i].a > 0.0f);
		if (i > 0 && widths[i] > 0.0f && s.border_color[i] != s.border_color[0]) {
			same_color = false;
		}
	}

	// Drop shadow.
	if (s.box_shadow.active && !s.box_shadow.inset && s.box_shadow.color.a > 0.0) {
		Ref<StyleBoxFlat> sb;
		sb.instantiate();
		// The shadow is drawn under the whole box (a transparent center still draws the shadow behind it); a StyleBoxFlat
		// with draw_center off would leave a ring and no shadow where the offset box is not covered by the panel.
		sb->set_bg_color(s.box_shadow.fill ? s.box_shadow.color : Color(0, 0, 0, 0));
		sb->set_draw_center(true);
		sb->set_shadow_color(s.box_shadow.color);
		sb->set_shadow_size(int(Math::round(s.box_shadow.blur * k)));
		sb->set_shadow_offset(s.box_shadow.offset * k);
		sb->set_corner_radius_individual(radii[0], radii[1], radii[2], radii[3]);
		sb->set_anti_aliased(true);
		Rect2 shadow_rect = box.grow(s.box_shadow.spread * k);
		sb->draw(ci, shadow_rect);
	}

	// Background.
	if (s.background_gradient.valid && box.has_area()) {
		String key = "gradient:" + panorama_get_property_text(s, "background-color");
		Ref<Texture2D> tex;
		if (texture_cache.has(key)) {
			tex = texture_cache[key];
		} else {
			tex = _make_gradient_texture(s.background_gradient);
			texture_cache[key] = tex;
		}
		p->gradient_texture = tex;
		// A polygon (rounded when border-radius is set) with UVs over the panel box.
		Vector<Vector2> points = _rounded_rect_points(box, radii);
		Vector<Vector2> uvs;
		uvs.resize(points.size());
		for (int i = 0; i < points.size(); i++) {
			uvs.write[i] = (points[i] - box.position) / box.size;
		}
		Vector<Color> colors;
		colors.push_back(Color(1, 1, 1));
		rs->canvas_item_add_polygon(ci, points, colors, uvs, tex->get_rid());
	}
	if ((!s.background_gradient.valid && s.background_color.a > 0.0) || any_border) {
		Ref<StyleBoxFlat> sb;
		sb.instantiate();
		sb->set_bg_color(s.background_color);
		sb->set_draw_center(!s.background_gradient.valid && s.background_color.a > 0.0);
		if (same_color) {
			for (int i = 0; i < 4; i++) {
				static const Side sides[4] = { SIDE_TOP, SIDE_RIGHT, SIDE_BOTTOM, SIDE_LEFT };
				sb->set_border_width(sides[i], int(Math::round(widths[i])));
			}
			Color bc = s.border_color[0];
			for (int i = 0; i < 4; i++) {
				if (widths[i] > 0.0f) {
					bc = s.border_color[i];
					break;
				}
			}
			sb->set_border_color(bc);
		}
		sb->set_corner_radius_individual(radii[0], radii[1], radii[2], radii[3]);
		sb->set_anti_aliased(rounded);
		sb->draw(ci, box);
		if (!same_color) {
			// Per-side colors are drawn as plain edges (no rounding).
			rs->canvas_item_add_rect(ci, Rect2(0, 0, size.x, widths[PANORAMA_TOP]), s.border_color[PANORAMA_TOP]);
			rs->canvas_item_add_rect(ci, Rect2(size.x - widths[PANORAMA_RIGHT], 0, widths[PANORAMA_RIGHT], size.y), s.border_color[PANORAMA_RIGHT]);
			rs->canvas_item_add_rect(ci, Rect2(0, size.y - widths[PANORAMA_BOTTOM], size.x, widths[PANORAMA_BOTTOM]), s.border_color[PANORAMA_BOTTOM]);
			rs->canvas_item_add_rect(ci, Rect2(0, 0, widths[PANORAMA_LEFT], size.y), s.border_color[PANORAMA_LEFT]);
		}
	}

	// Background image.
	if (!s.background_image.is_empty()) {
		PanoramaPanelData *ctx = get_context_panel(p);
		String base = ctx && ctx->document.is_valid() ? ctx->document->path : layout_path;
		Ref<Texture2D> tex = _load_texture(panorama_resolve_path(s.background_image, base));
		if (tex.is_valid()) {
			Size2 ts = tex->get_size();
			Size2 draw_size = ts * k;
			String bs = s.background_size;
			if (bs == "cover" || bs == "contain") {
				float sx = size.x / MAX(ts.x, 1.0f), sy = size.y / MAX(ts.y, 1.0f);
				float sc = bs == "cover" ? MAX(sx, sy) : MIN(sx, sy);
				draw_size = ts * sc;
			} else if (bs != "auto") {
				Vector<String> parts = panorama_split_values(bs);
				PanoramaLength lw, lh;
				panorama_parse_length(parts[0], lw, false);
				if (parts.size() > 1) {
					panorama_parse_length(parts[1], lh, false);
				}
				float w = lw.type == PanoramaLength::PX ? lw.value * k : (lw.type == PanoramaLength::PERCENT ? size.x * lw.value / 100.0f : -1.0f);
				float h = lh.type == PanoramaLength::PX ? lh.value * k : (lh.type == PanoramaLength::PERCENT ? size.y * lh.value / 100.0f : -1.0f);
				if (w < 0 && h < 0) {
					w = ts.x * k;
					h = ts.y * k;
				} else if (w < 0) {
					w = h * ts.x / MAX(ts.y, 1.0f);
				} else if (h < 0) {
					h = w * ts.y / MAX(ts.x, 1.0f);
				}
				draw_size = Size2(w, h);
			}
			if (s.background_repeat) {
				rs->canvas_item_add_texture_rect(ci, box, tex->get_rid(), true);
			} else {
				Vector2 pos = (size - draw_size) * s.background_position;
				rs->canvas_item_add_texture_rect(ci, Rect2(pos, draw_size), tex->get_rid());
			}
		}
	}

	float el = 0, et = 0, er = 0, eb = 0;
	{
		Vector2 o = _padding_origin(p);
		Size2 inner = _padding_size(p);
		el = o.x;
		et = o.y;
		er = size.x - inner.x - el;
		eb = size.y - inner.y - et;
	}
	Rect2 content(el, et, MAX(0.0f, size.x - el - er), MAX(0.0f, size.y - et - eb));

	// Image panel.
	static const StringName image = "Image", label = "Label", entry = "TextEntry";
	if (p->type == image && p->image.is_valid()) {
		Size2 ts = p->image->get_size();
		String scaling = p->attributes.has("scaling") ? p->attributes["scaling"] : String("stretch");
		Rect2 r = content;
		if (scaling == "stretch-to-fit-preserve-aspect" || scaling == "stretch-to-fit-x-preserve-aspect" || scaling == "stretch-to-fit-y-preserve-aspect" || scaling == "stretch-to-cover-preserve-aspect") {
			float sx = content.size.x / MAX(ts.x, 1.0f), sy = content.size.y / MAX(ts.y, 1.0f);
			float sc = scaling == "stretch-to-cover-preserve-aspect" ? MAX(sx, sy) : (scaling == "stretch-to-fit-x-preserve-aspect" ? sx : (scaling == "stretch-to-fit-y-preserve-aspect" ? sy : MIN(sx, sy)));
			Size2 ds = ts * sc;
			r = Rect2(content.position + (content.size - ds) * 0.5, ds);
		} else if (scaling == "none") {
			r = Rect2(content.position, ts * k);
		}
		rs->canvas_item_add_texture_rect(ci, r, p->image->get_rid());
	}

	// Text.
	if (p->type == label) {
		Ref<TextParagraph> para = _get_paragraph(p, content.size.x);
		para->draw(ci, content.position, s.color);
		if (s.text_decoration != 0) {
			float y = content.position.y;
			for (int i = 0; i < para->get_line_count(); i++) {
				Size2 ls = para->get_line_size(i);
				float x = content.position.x;
				if (s.text_align == 1) {
					x += (content.size.x - ls.x) * 0.5;
				} else if (s.text_align == 2) {
					x += content.size.x - ls.x;
				}
				float ly = s.text_decoration == 1 ? y + ls.y - MAX(1.0f, ls.y * 0.08f) : y + ls.y * 0.55f;
				rs->canvas_item_add_line(ci, Vector2(x, ly), Vector2(x + ls.x, ly), s.color, MAX(1.0f, s.font_size * k / 14.0f));
				y += ls.y;
			}
		}
	} else if (p->type == entry) {
		Ref<Font> font = _get_font(s);
		int font_size = MAX(1, int(Math::round(s.font_size * k)));
		if (font.is_valid()) {
			String shown = p->password ? String("*").repeat(p->text_source.length()) : p->text_source;
			float ascent = font->get_ascent(font_size);
			float height = font->get_height(font_size);
			float baseline = content.position.y + (content.size.y - height) * 0.5 + ascent;
			float caret_x = font->get_string_size(shown.substr(0, p->caret), HORIZONTAL_ALIGNMENT_LEFT, -1, font_size).x;
			float shift = MAX(0.0f, caret_x - content.size.x + 2.0f);
			if (shown.is_empty() && !p->focus && p->attributes.has("placeholder")) {
				Color ph = s.color;
				ph.a *= 0.5;
				font->draw_string(ci, Vector2(content.position.x, baseline), p->attributes["placeholder"], HORIZONTAL_ALIGNMENT_LEFT, -1, font_size, ph);
			} else {
				font->draw_string(ci, Vector2(content.position.x - shift, baseline), shown, HORIZONTAL_ALIGNMENT_LEFT, -1, font_size, s.color);
			}
			if (p->focus) {
				float cx = content.position.x + caret_x - shift;
				if (!ime_text.is_empty()) {
					float iw = font->get_string_size(ime_text, HORIZONTAL_ALIGNMENT_LEFT, -1, font_size).x;
					font->draw_string(ci, Vector2(cx, baseline), ime_text, HORIZONTAL_ALIGNMENT_LEFT, -1, font_size, s.color);
					rs->canvas_item_add_line(ci, Vector2(cx, baseline + 2), Vector2(cx + iw, baseline + 2), s.color, 1.0);
					cx += iw;
				}
				rs->canvas_item_add_rect(ci, Rect2(cx, baseline - ascent, MAX(1.0f, k), height), s.color);
			}
		}
	}

	// Scroll bars.
	bool scroll_x = s.overflow_x == PANORAMA_OVERFLOW_SCROLL && p->content_size.x > content.size.x + 0.5;
	bool scroll_y = s.overflow_y == PANORAMA_OVERFLOW_SCROLL && p->content_size.y > content.size.y + 0.5;
	if (scroll_x || scroll_y) {
		if (!p->overlay_item.is_valid()) {
			p->overlay_item = rs->canvas_item_create();
			rs->canvas_item_set_parent(p->overlay_item, ci);
			rs->canvas_item_set_draw_index(p->overlay_item, 1 << 20);
		}
		Color bar(1, 1, 1, 0.35);
		float t = 4.0f * k;
		if (scroll_y) {
			float ratio = content.size.y / p->content_size.y;
			float len = MAX(content.size.y * ratio, 12.0f * k);
			float range = MAX(1.0f, p->content_size.y - content.size.y);
			float pos = (content.size.y - len) * (p->scroll_offset.y / range);
			rs->canvas_item_add_rect(p->overlay_item, Rect2(size.x - t - 2.0f, content.position.y + pos, t, len), bar);
		}
		if (scroll_x) {
			float ratio = content.size.x / p->content_size.x;
			float len = MAX(content.size.x * ratio, 12.0f * k);
			float range = MAX(1.0f, p->content_size.x - content.size.x);
			float pos = (content.size.x - len) * (p->scroll_offset.x / range);
			rs->canvas_item_add_rect(p->overlay_item, Rect2(content.position.x + pos, size.y - t - 2.0f, len, t), bar);
		}
	}
}
