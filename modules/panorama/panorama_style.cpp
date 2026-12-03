/**************************************************************************/
/*  panorama_style.cpp                                                    */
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

// Panorama UI: CSS parsing, selectors and computed styles.
#include "panorama_style.h"

#include "core/io/file_access.h"
#include "core/math/math_funcs.h"
#include "core/string/print_string.h"
#include "core/variant/variant.h"

// ---------------------------------------------------------------------------
// Basic types
// ---------------------------------------------------------------------------

// Formats a CSS number: "30" rather than "30.0", at most four decimals.
static String _css_num(double p_value) {
	double rounded = Math::round(p_value * 10000.0) / 10000.0;
	if (rounded == Math::floor(rounded) && Math::abs(rounded) < 1e15) {
		return itos(int64_t(rounded));
	}
	return String::num(rounded, 4);
}

Dictionary PanoramaDiagnostic::to_dict() const {
	Dictionary d;
	d["file"] = file;
	d["line"] = line;
	d["message"] = message;
	return d;
}

String PanoramaLength::to_string() const {
	switch (type) {
		case AUTO:
			return "auto";
		case PX:
			return _css_num(value) + "px";
		case PERCENT:
			return _css_num(value) + "%";
		case FIT_CHILDREN:
			return "fit-children";
		case FILL_PARENT_FLOW:
			return "fill-parent-flow(" + _css_num(value) + ")";
		case HEIGHT_PERCENTAGE:
			return "height-percentage(" + _css_num(value) + "%)";
		case WIDTH_PERCENTAGE:
			return "width-percentage(" + _css_num(value) + "%)";
		case NONE:
			return "none";
	}
	return "auto";
}

bool PanoramaGradient::operator==(const PanoramaGradient &p_other) const {
	return valid == p_other.valid && radial == p_other.radial && from == p_other.from && to == p_other.to && offsets == p_other.offsets && colors == p_other.colors;
}

static float _bezier_coord(float p_t, float p_a, float p_b) {
	// Cubic bezier with P0 = 0 and P3 = 1.
	float u = 1.0 - p_t;
	return 3.0 * u * u * p_t * p_a + 3.0 * u * p_t * p_t * p_b + p_t * p_t * p_t;
}

float PanoramaTiming::apply(float p_t) const {
	p_t = CLAMP(p_t, 0.0f, 1.0f);
	switch (type) {
		case LINEAR:
			return p_t;
		case STEPS: {
			int n = MAX(steps, 1);
			float v = step_start ? Math::ceil(p_t * n) : Math::floor(p_t * n);
			return CLAMP(v / n, 0.0f, 1.0f);
		}
		case BEZIER: {
			// Solve x(s) = t for s by bisection, then return y(s).
			float lo = 0.0, hi = 1.0, s = p_t;
			for (int i = 0; i < 24; i++) {
				float x = _bezier_coord(s, x1, x2);
				if (Math::abs(x - p_t) < 1e-5) {
					break;
				}
				if (x < p_t) {
					lo = s;
				} else {
					hi = s;
				}
				s = (lo + hi) * 0.5;
			}
			return _bezier_coord(s, y1, y2);
		}
	}
	return p_t;
}

void PanoramaComputedStyle::inherit_from(const PanoramaComputedStyle &p_parent) {
	color = p_parent.color;
	font_family = p_parent.font_family;
	font_size = p_parent.font_size;
	font_weight = p_parent.font_weight;
	font_italic = p_parent.font_italic;
	text_align = p_parent.text_align;
	text_transform = p_parent.text_transform;
	letter_spacing = p_parent.letter_spacing;
	line_height = p_parent.line_height;
	white_space_nowrap = p_parent.white_space_nowrap;
	custom_properties = p_parent.custom_properties;
}

// ---------------------------------------------------------------------------
// Value parsing helpers
// ---------------------------------------------------------------------------

Vector<String> panorama_split_values(const String &p_text, char32_t p_separator) {
	Vector<String> out;
	String current;
	int depth = 0;
	char32_t quote = 0;
	for (int i = 0; i < p_text.length(); i++) {
		char32_t c = p_text[i];
		if (quote) {
			current += c;
			if (c == quote) {
				quote = 0;
			}
			continue;
		}
		if (c == '"' || c == '\'') {
			quote = c;
			current += c;
			continue;
		}
		if (c == '(') {
			depth++;
		} else if (c == ')') {
			depth = MAX(depth - 1, 0);
		}
		bool is_sep = depth == 0 && (p_separator == ' ' ? (c == ' ' || c == '\t' || c == '\n' || c == '\r') : c == p_separator);
		if (is_sep) {
			String s = current.strip_edges();
			if (!s.is_empty() || p_separator != ' ') {
				out.push_back(s);
			}
			current = String();
			continue;
		}
		current += c;
	}
	String s = current.strip_edges();
	if (!s.is_empty() || (p_separator != ' ' && !out.is_empty())) {
		out.push_back(s);
	}
	return out;
}

// Returns the arguments of "name( a, b, c )" if p_text is a call of p_name.
static bool _parse_call(const String &p_text, const String &p_name, Vector<String> &r_args) {
	String t = p_text.strip_edges();
	if (!t.to_lower().begins_with(p_name.to_lower())) {
		return false;
	}
	String rest = t.substr(p_name.length()).strip_edges();
	if (!rest.begins_with("(") || !rest.ends_with(")")) {
		return false;
	}
	String inner = rest.substr(1, rest.length() - 2);
	r_args = panorama_split_values(inner, ',');
	return true;
}

static bool _parse_number(const String &p_text, float &r_value) {
	String t = p_text.strip_edges();
	if (t.is_empty() || !(t.is_valid_float() || t.is_valid_int())) {
		return false;
	}
	r_value = t.to_float();
	return true;
}

static bool _parse_percent_or_fraction(const String &p_text, float &r_value) {
	String t = p_text.strip_edges();
	if (t.ends_with("%")) {
		float v;
		if (!_parse_number(t.substr(0, t.length() - 1), v)) {
			return false;
		}
		r_value = v / 100.0;
		return true;
	}
	return _parse_number(t, r_value);
}

String panorama_css_url(const String &p_value) {
	String t = p_value.strip_edges();
	Vector<String> args;
	if (_parse_call(t, "url", args) && args.size() >= 1) {
		t = args[0].strip_edges();
	}
	if ((t.begins_with("\"") && t.ends_with("\"")) || (t.begins_with("'") && t.ends_with("'"))) {
		t = t.substr(1, t.length() - 2);
	}
	return t;
}

bool panorama_parse_color(const String &p_text, Color &r_color) {
	String t = p_text.strip_edges();
	String lower = t.to_lower();
	if (lower.is_empty()) {
		return false;
	}
	if (lower == "transparent" || lower == "none") {
		r_color = Color(0, 0, 0, 0);
		return true;
	}
	if (lower.begins_with("#")) {
		String hex = lower.substr(1);
		if (hex.length() != 3 && hex.length() != 4 && hex.length() != 6 && hex.length() != 8) {
			return false;
		}
		for (int i = 0; i < hex.length(); i++) {
			if (!is_hex_digit(hex[i])) {
				return false;
			}
		}
		r_color = Color::html(hex);
		return true;
	}
	Vector<String> args;
	if (_parse_call(lower, "hsla", args) || _parse_call(lower, "hsl", args)) {
		if (args.size() == 1) {
			args = panorama_split_values(args[0].replace("/", " ").replace(",", " "));
		}
		if (args.size() < 3 || args.size() > 4) {
			return false;
		}
		float h, sat, lig, alpha = 1.0;
		String hs = args[0].strip_edges();
		if (hs.ends_with("deg")) {
			hs = hs.substr(0, hs.length() - 3);
		}
		if (!_parse_number(hs, h) || !_parse_percent_or_fraction(args[1], sat) || !_parse_percent_or_fraction(args[2], lig)) {
			return false;
		}
		if (args.size() == 4 && !_parse_percent_or_fraction(args[3], alpha)) {
			return false;
		}
		h = Math::fposmod(h, 360.0f) / 60.0f;
		sat = CLAMP(sat, 0.0f, 1.0f);
		lig = CLAMP(lig, 0.0f, 1.0f);
		float chroma = (1.0f - Math::abs(2.0f * lig - 1.0f)) * sat;
		float x = chroma * (1.0f - Math::abs(Math::fmod(h, 2.0f) - 1.0f));
		float r1 = 0, g1 = 0, b1 = 0;
		int sector = int(h);
		if (sector == 0) {
			r1 = chroma, g1 = x;
		} else if (sector == 1) {
			r1 = x, g1 = chroma;
		} else if (sector == 2) {
			g1 = chroma, b1 = x;
		} else if (sector == 3) {
			g1 = x, b1 = chroma;
		} else if (sector == 4) {
			r1 = x, b1 = chroma;
		} else {
			r1 = chroma, b1 = x;
		}
		float m = lig - chroma / 2.0f;
		r_color = Color(r1 + m, g1 + m, b1 + m, alpha);
		return true;
	}
	if (_parse_call(lower, "rgba", args) || _parse_call(lower, "rgb", args)) {
		if (args.size() == 1) {
			// Modern syntax: rgb(255 128 0 / 50%).
			args = panorama_split_values(args[0].replace("/", " ").replace(",", " "));
		}
		if (args.size() < 3 || args.size() > 4) {
			return false;
		}
		float c[4] = { 0, 0, 0, 1 };
		for (int i = 0; i < args.size(); i++) {
			String a = args[i].strip_edges();
			float v;
			if (a.ends_with("%")) {
				if (!_parse_number(a.substr(0, a.length() - 1), v)) {
					return false;
				}
				c[i] = v / 100.0;
			} else {
				if (!_parse_number(a, v)) {
					return false;
				}
				c[i] = i < 3 ? v / 255.0 : v;
			}
		}
		r_color = Color(c[0], c[1], c[2], c[3]);
		return true;
	}
	int idx = Color::find_named_color(lower);
	if (idx >= 0) {
		r_color = Color::get_named_color(idx);
		return true;
	}
	return false;
}

bool panorama_parse_length(const String &p_text, PanoramaLength &r_length, bool p_allow_special) {
	String t = p_text.strip_edges().to_lower();
	if (t.is_empty()) {
		return false;
	}
	if (t == "auto") {
		r_length = PanoramaLength(PanoramaLength::AUTO);
		return true;
	}
	if (t == "none") {
		r_length = PanoramaLength(PanoramaLength::NONE);
		return true;
	}
	if (p_allow_special) {
		if (t == "fit-children") {
			r_length = PanoramaLength(PanoramaLength::FIT_CHILDREN);
			return true;
		}
		Vector<String> args;
		if (_parse_call(t, "fill-parent-flow", args)) {
			float w = 1.0;
			if (args.size() > 1 || (args.size() == 1 && !args[0].is_empty() && !_parse_number(args[0], w))) {
				return false;
			}
			r_length = PanoramaLength(PanoramaLength::FILL_PARENT_FLOW, w);
			return true;
		}
		bool hp = _parse_call(t, "height-percentage", args);
		if (hp || _parse_call(t, "width-percentage", args)) {
			if (args.size() != 1) {
				return false;
			}
			float v;
			if (!_parse_percent_or_fraction(args[0], v)) {
				return false;
			}
			r_length = PanoramaLength(hp ? PanoramaLength::HEIGHT_PERCENTAGE : PanoramaLength::WIDTH_PERCENTAGE, v * 100.0);
			return true;
		}
	}
	if (t.ends_with("%")) {
		float v;
		if (!_parse_number(t.substr(0, t.length() - 1), v)) {
			return false;
		}
		r_length = PanoramaLength(PanoramaLength::PERCENT, v);
		return true;
	}
	// Web units: rem and em are 16 pixels, pt is 4/3 pixel, vw/vh/vmin/vmax are percentages of the parent.
	float unit_scale = 1.0;
	bool viewport_unit = false;
	if (t.ends_with("px")) {
		t = t.substr(0, t.length() - 2);
	} else if (t.ends_with("rem")) {
		t = t.substr(0, t.length() - 3);
		unit_scale = 16.0;
	} else if (t.ends_with("em")) {
		t = t.substr(0, t.length() - 2);
		unit_scale = 16.0;
	} else if (t.ends_with("pt")) {
		t = t.substr(0, t.length() - 2);
		unit_scale = 4.0 / 3.0;
	} else if (t.ends_with("vmin") || t.ends_with("vmax")) {
		t = t.substr(0, t.length() - 4);
		viewport_unit = true;
	} else if (t.ends_with("vw") || t.ends_with("vh")) {
		t = t.substr(0, t.length() - 2);
		viewport_unit = true;
	}
	float v;
	if (!_parse_number(t, v)) {
		return false;
	}
	if (viewport_unit) {
		r_length = PanoramaLength(PanoramaLength::PERCENT, v);
		return true;
	}
	r_length = PanoramaLength(PanoramaLength::PX, v * unit_scale);
	return true;
}

static bool _parse_px(const String &p_text, float &r_value) {
	PanoramaLength l;
	if (!panorama_parse_length(p_text, l, false) || l.type != PanoramaLength::PX) {
		return false;
	}
	r_value = l.value;
	return true;
}

bool panorama_parse_time(const String &p_text, float &r_seconds) {
	String t = p_text.strip_edges().to_lower();
	float v;
	if (t.ends_with("ms")) {
		if (!_parse_number(t.substr(0, t.length() - 2), v)) {
			return false;
		}
		r_seconds = v / 1000.0;
		return true;
	}
	if (t.ends_with("s")) {
		t = t.substr(0, t.length() - 1);
	}
	if (!_parse_number(t, v)) {
		return false;
	}
	r_seconds = v;
	return true;
}

bool panorama_parse_timing(const String &p_text, PanoramaTiming &r_timing) {
	String t = p_text.strip_edges().to_lower();
	PanoramaTiming timing;
	if (t == "linear") {
		timing.type = PanoramaTiming::LINEAR;
	} else if (t == "ease") {
		timing.type = PanoramaTiming::BEZIER;
	} else if (t == "ease-in") {
		timing.x1 = 0.42;
		timing.y1 = 0.0;
		timing.x2 = 1.0;
		timing.y2 = 1.0;
	} else if (t == "ease-out") {
		timing.x1 = 0.0;
		timing.y1 = 0.0;
		timing.x2 = 0.58;
		timing.y2 = 1.0;
	} else if (t == "ease-in-out") {
		timing.x1 = 0.42;
		timing.y1 = 0.0;
		timing.x2 = 0.58;
		timing.y2 = 1.0;
	} else if (t == "step-start" || t == "step-end") {
		timing.type = PanoramaTiming::STEPS;
		timing.steps = 1;
		timing.step_start = t == "step-start";
	} else {
		Vector<String> args;
		if (_parse_call(t, "cubic-bezier", args)) {
			if (args.size() != 4) {
				return false;
			}
			float v[4];
			for (int i = 0; i < 4; i++) {
				if (!_parse_number(args[i], v[i])) {
					return false;
				}
			}
			timing.x1 = CLAMP(v[0], 0.0f, 1.0f);
			timing.y1 = v[1];
			timing.x2 = CLAMP(v[2], 0.0f, 1.0f);
			timing.y2 = v[3];
		} else if (_parse_call(t, "steps", args)) {
			if (args.is_empty() || args.size() > 2 || !args[0].is_valid_int()) {
				return false;
			}
			timing.type = PanoramaTiming::STEPS;
			timing.steps = MAX(1, args[0].to_int());
			timing.step_start = args.size() == 2 && args[1].strip_edges() == "start";
		} else {
			return false;
		}
	}
	r_timing = timing;
	return true;
}

static bool _parse_position_pair(const String &p_x, const String &p_y, Vector2 &r_pos) {
	auto axis = [](const String &s, float &v) -> bool {
		String t = s.strip_edges().to_lower();
		if (t == "left" || t == "top") {
			v = 0;
			return true;
		}
		if (t == "center") {
			v = 0.5;
			return true;
		}
		if (t == "right" || t == "bottom") {
			v = 1;
			return true;
		}
		return _parse_percent_or_fraction(t, v);
	};
	return axis(p_x, r_pos.x) && axis(p_y, r_pos.y);
}

bool panorama_parse_gradient(const String &p_text, PanoramaGradient &r_gradient) {
	Vector<String> args;
	PanoramaGradient g;
	String t = p_text.strip_edges();
	if (_parse_call(t, "gradient", args)) {
		// Panorama/WebKit syntax: gradient( linear, 0% 0%, 0% 100%, from( #fff ), color-stop( 0.5, #888 ), to( #000 ) )
		if (args.size() < 4) {
			return false;
		}
		String kind = args[0].strip_edges().to_lower();
		if (kind != "linear" && kind != "radial") {
			return false;
		}
		g.radial = kind == "radial";
		Vector<String> p0 = panorama_split_values(args[1]);
		Vector<String> p1 = panorama_split_values(args[2]);
		if (p0.size() != 2 || p1.size() != 2 || !_parse_position_pair(p0[0], p0[1], g.from) || !_parse_position_pair(p1[0], p1[1], g.to)) {
			return false;
		}
		int first_stop = 3;
		if (g.radial) {
			// radial: center, offset, radius x/y, stops. "to" holds the radius.
			Vector<String> p2 = panorama_split_values(args[3]);
			if (p2.size() == 2 && _parse_position_pair(p2[0], p2[1], g.to)) {
				first_stop = 4;
			}
		}
		for (int i = first_stop; i < args.size(); i++) {
			Vector<String> stop_args;
			String a = args[i].strip_edges();
			Color c;
			float offset = 0.0;
			if (_parse_call(a, "from", stop_args) && stop_args.size() == 1 && panorama_parse_color(stop_args[0], c)) {
				offset = 0.0;
			} else if (_parse_call(a, "to", stop_args) && stop_args.size() == 1 && panorama_parse_color(stop_args[0], c)) {
				offset = 1.0;
			} else if (_parse_call(a, "color-stop", stop_args) && stop_args.size() == 2 && _parse_percent_or_fraction(stop_args[0], offset) && panorama_parse_color(stop_args[1], c)) {
				// Parsed.
			} else {
				return false;
			}
			g.offsets.push_back(offset);
			g.colors.push_back(c);
		}
	} else if (_parse_call(t, "linear-gradient", args)) {
		// CSS syntax: linear-gradient( [to bottom | 90deg ,] color [pos], ... )
		if (args.is_empty()) {
			return false;
		}
		int start = 0;
		g.from = Vector2(0.5, 0);
		g.to = Vector2(0.5, 1);
		String dir = args[0].strip_edges().to_lower();
		if (dir.begins_with("to ")) {
			start = 1;
			Vector2 d;
			if (dir.contains("right")) {
				d.x = 1;
			}
			if (dir.contains("left")) {
				d.x = -1;
			}
			if (dir.contains("bottom")) {
				d.y = 1;
			}
			if (dir.contains("top")) {
				d.y = -1;
			}
			g.from = Vector2(0.5, 0.5) - d * 0.5;
			g.to = Vector2(0.5, 0.5) + d * 0.5;
		} else if (dir.ends_with("deg")) {
			float deg;
			if (!_parse_number(dir.substr(0, dir.length() - 3), deg)) {
				return false;
			}
			start = 1;
			float rad = Math::deg_to_rad(deg);
			Vector2 d(Math::sin(rad), -Math::cos(rad));
			g.from = Vector2(0.5, 0.5) - d * 0.5;
			g.to = Vector2(0.5, 0.5) + d * 0.5;
		}
		int count = args.size() - start;
		if (count < 1) {
			return false;
		}
		for (int i = start; i < args.size(); i++) {
			Vector<String> parts = panorama_split_values(args[i]);
			Color c;
			if (parts.is_empty() || !panorama_parse_color(parts[0], c)) {
				return false;
			}
			float offset = count > 1 ? float(i - start) / float(count - 1) : 0.0;
			if (parts.size() > 1 && !_parse_percent_or_fraction(parts[1], offset)) {
				return false;
			}
			g.offsets.push_back(offset);
			g.colors.push_back(c);
		}
	} else {
		return false;
	}
	if (g.colors.is_empty()) {
		return false;
	}
	g.valid = true;
	r_gradient = g;
	return true;
}

static bool _parse_angle(const String &p_text, float &r_degrees) {
	String t = p_text.strip_edges().to_lower();
	float v;
	if (t.ends_with("deg")) {
		if (!_parse_number(t.substr(0, t.length() - 3), v)) {
			return false;
		}
		r_degrees = v;
		return true;
	}
	if (t.ends_with("rad")) {
		if (!_parse_number(t.substr(0, t.length() - 3), v)) {
			return false;
		}
		r_degrees = Math::rad_to_deg(v);
		return true;
	}
	if (t.ends_with("turn")) {
		if (!_parse_number(t.substr(0, t.length() - 4), v)) {
			return false;
		}
		r_degrees = v * 360.0;
		return true;
	}
	if (!_parse_number(t, v)) {
		return false;
	}
	r_degrees = v;
	return true;
}

static bool _parse_translate_component(const String &p_text, float &r_value, bool &r_percent) {
	PanoramaLength l;
	if (!panorama_parse_length(p_text, l, false)) {
		return false;
	}
	if (l.type == PanoramaLength::PERCENT) {
		r_percent = true;
		r_value = l.value;
		return true;
	}
	if (l.type == PanoramaLength::PX) {
		r_percent = false;
		r_value = l.value;
		return true;
	}
	return false;
}

static bool _parse_transform(const String &p_text, PanoramaTransform &r_transform) {
	PanoramaTransform tr;
	String t = p_text.strip_edges();
	if (t.to_lower() == "none") {
		r_transform = tr;
		return true;
	}
	Vector<String> funcs = panorama_split_values(t);
	for (const String &f : funcs) {
		int paren = f.find_char('(');
		if (paren < 0) {
			return false;
		}
		String name = f.substr(0, paren).strip_edges().to_lower();
		Vector<String> args;
		if (!_parse_call(f, name, args) || args.is_empty()) {
			return false;
		}
		if (name == "translatex" || name == "translatey" || name == "translate" || name == "translate3d") {
			if (name == "translatey") {
				if (!_parse_translate_component(args[0], tr.translate.y, tr.translate_percent_y)) {
					return false;
				}
			} else {
				if (!_parse_translate_component(args[0], tr.translate.x, tr.translate_percent_x)) {
					return false;
				}
				if (name != "translatex" && args.size() > 1 && !_parse_translate_component(args[1], tr.translate.y, tr.translate_percent_y)) {
					return false;
				}
			}
		} else if (name == "scale" || name == "scale3d" || name == "scalex" || name == "scaley") {
			float a, b;
			if (!_parse_number(args[0], a)) {
				return false;
			}
			b = a;
			if (args.size() > 1 && !_parse_number(args[1], b)) {
				return false;
			}
			if (name == "scalex") {
				tr.scale.x *= a;
			} else if (name == "scaley") {
				tr.scale.y *= a;
			} else {
				tr.scale *= Vector2(a, b);
			}
		} else if (name == "rotate" || name == "rotatez") {
			float deg;
			if (!_parse_angle(args[0], deg)) {
				return false;
			}
			tr.rotation += deg;
		} else if (name == "rotate3d") {
			// rotate3d(x, y, z, angle): only the Z axis maps to 2D.
			if (args.size() != 4) {
				return false;
			}
			float z, deg;
			if (!_parse_number(args[2], z) || !_parse_angle(args[3], deg)) {
				return false;
			}
			tr.rotation += z >= 0 ? deg : -deg;
		} else if (name == "rotatex" || name == "rotatey") {
			float deg;
			if (!_parse_angle(args[0], deg)) {
				return false;
			}
			// 3D rotations are projected: scale the axis by cos(angle).
			float c = Math::cos(Math::deg_to_rad(deg));
			if (name == "rotatex") {
				tr.scale.y *= c;
			} else {
				tr.scale.x *= c;
			}
		} else {
			return false;
		}
	}
	r_transform = tr;
	return true;
}

static String _transform_to_string(const PanoramaTransform &p_transform) {
	if (p_transform == PanoramaTransform()) {
		return "none";
	}
	String s = vformat("translate(%s%s, %s%s)", _css_num(p_transform.translate.x), p_transform.translate_percent_x ? "%" : "px", _css_num(p_transform.translate.y), p_transform.translate_percent_y ? "%" : "px");
	s += vformat(" scale(%s, %s) rotateZ(%sdeg)", _css_num(p_transform.scale.x), _css_num(p_transform.scale.y), _css_num(p_transform.rotation));
	return s;
}

static String _color_to_string(const Color &p_color) {
	return "#" + p_color.to_html(true);
}

// ---------------------------------------------------------------------------
// Property table
// ---------------------------------------------------------------------------

enum PanoramaPropId {
	P_WIDTH,
	P_HEIGHT,
	P_MIN_WIDTH,
	P_MIN_HEIGHT,
	P_MAX_WIDTH,
	P_MAX_HEIGHT,
	P_MARGIN_TOP,
	P_MARGIN_RIGHT,
	P_MARGIN_BOTTOM,
	P_MARGIN_LEFT,
	P_PADDING_TOP,
	P_PADDING_RIGHT,
	P_PADDING_BOTTOM,
	P_PADDING_LEFT,
	P_X,
	P_Y,
	P_FLOW_CHILDREN,
	P_HORIZONTAL_ALIGN,
	P_VERTICAL_ALIGN,
	P_BACKGROUND_COLOR,
	P_BACKGROUND_IMAGE,
	P_BACKGROUND_SIZE,
	P_BACKGROUND_POSITION,
	P_BACKGROUND_REPEAT,
	P_BORDER_TOP_WIDTH,
	P_BORDER_RIGHT_WIDTH,
	P_BORDER_BOTTOM_WIDTH,
	P_BORDER_LEFT_WIDTH,
	P_BORDER_TOP_COLOR,
	P_BORDER_RIGHT_COLOR,
	P_BORDER_BOTTOM_COLOR,
	P_BORDER_LEFT_COLOR,
	P_BORDER_TOP_STYLE,
	P_BORDER_RIGHT_STYLE,
	P_BORDER_BOTTOM_STYLE,
	P_BORDER_LEFT_STYLE,
	P_BORDER_TOP_LEFT_RADIUS,
	P_BORDER_TOP_RIGHT_RADIUS,
	P_BORDER_BOTTOM_RIGHT_RADIUS,
	P_BORDER_BOTTOM_LEFT_RADIUS,
	P_COLOR,
	P_FONT_FAMILY,
	P_FONT_SIZE,
	P_FONT_WEIGHT,
	P_FONT_STYLE,
	P_TEXT_ALIGN,
	P_TEXT_TRANSFORM,
	P_TEXT_OVERFLOW,
	P_TEXT_DECORATION,
	P_LETTER_SPACING,
	P_LINE_HEIGHT,
	P_WHITE_SPACE,
	P_OPACITY,
	P_VISIBILITY,
	P_OVERFLOW_X,
	P_OVERFLOW_Y,
	P_Z_INDEX,
	P_TRANSFORM,
	P_TRANSFORM_ORIGIN,
	P_PRE_TRANSFORM_SCALE2D,
	P_WASH_COLOR,
	P_BOX_SHADOW,
	P_TRANSITION_PROPERTY,
	P_TRANSITION_DURATION,
	P_TRANSITION_TIMING_FUNCTION,
	P_TRANSITION_DELAY,
	P_ANIMATION_NAME,
	P_ANIMATION_DURATION,
	P_ANIMATION_TIMING_FUNCTION,
	P_ANIMATION_ITERATION_COUNT,
	P_ANIMATION_DIRECTION,
	P_ANIMATION_DELAY,
	P_UI_SCALE,
	P_SOUND,
	P_SOUND_OUT,
	// CSS layout longhands.
	P_DISPLAY,
	P_FLEX_DIRECTION,
	P_FLEX_WRAP,
	P_JUSTIFY_CONTENT,
	P_ALIGN_ITEMS,
	P_ALIGN_SELF,
	P_FLEX_GROW,
	P_FLEX_SHRINK,
	P_FLEX_BASIS,
	P_ROW_GAP,
	P_COLUMN_GAP,
	P_POSITION_MODE,
	P_TOP,
	P_RIGHT,
	P_BOTTOM,
	P_LEFT,
	P_POINTER_EVENTS,
	P_LONGHAND_COUNT,
	// Shorthands (expanded at parse time).
	P_MARGIN = P_LONGHAND_COUNT,
	P_PADDING,
	P_POSITION,
	P_BACKGROUND,
	P_BORDER,
	P_BORDER_WIDTH,
	P_BORDER_COLOR,
	P_BORDER_STYLE,
	P_BORDER_TOP,
	P_BORDER_RIGHT,
	P_BORDER_BOTTOM,
	P_BORDER_LEFT,
	P_BORDER_RADIUS,
	P_OVERFLOW,
	P_TRANSITION,
	P_ANIMATION,
	P_GAP,
	P_FLEX,
	P_FLEX_FLOW,
	P_INSET,
	P_PROPERTY_COUNT,
};

static const PanoramaPropertyInfo property_table[P_PROPERTY_COUNT] = {
	{ "width", "<length> | <percentage> | fit-children | fill-parent-flow(<weight>) | height-percentage(<percentage>)", "Panel width. Defaults to fit-children.", false, true },
	{ "height", "<length> | <percentage> | fit-children | fill-parent-flow(<weight>) | width-percentage(<percentage>)", "Panel height. Defaults to fit-children.", false, true },
	{ "min-width", "<length> | <percentage>", "Minimum width.", false, false },
	{ "min-height", "<length> | <percentage>", "Minimum height.", false, false },
	{ "max-width", "<length> | <percentage> | none", "Maximum width.", false, false },
	{ "max-height", "<length> | <percentage> | none", "Maximum height.", false, false },
	{ "margin-top", "<length> | <percentage>", "Outer spacing above the panel.", false, false },
	{ "margin-right", "<length> | <percentage>", "Outer spacing right of the panel.", false, false },
	{ "margin-bottom", "<length> | <percentage>", "Outer spacing below the panel.", false, false },
	{ "margin-left", "<length> | <percentage>", "Outer spacing left of the panel.", false, false },
	{ "padding-top", "<length> | <percentage>", "Inner spacing at the top.", false, false },
	{ "padding-right", "<length> | <percentage>", "Inner spacing at the right.", false, false },
	{ "padding-bottom", "<length> | <percentage>", "Inner spacing at the bottom.", false, false },
	{ "padding-left", "<length> | <percentage>", "Inner spacing at the left.", false, false },
	{ "x", "<length> | <percentage>", "Horizontal offset from the aligned position (the parent's flow is applied first).", false, true },
	{ "y", "<length> | <percentage>", "Vertical offset from the aligned position.", false, true },
	{ "flow-children", "none | down | right | up | left | down-wrap | right-wrap", "How children are laid out: stacked at their position (none), in a column, in a row, or wrapping.", false, false },
	{ "horizontal-align", "left | center | right", "Horizontal alignment inside the parent (cross axis of a down flow, or the whole parent with flow none).", false, false },
	{ "vertical-align", "top | center | middle | bottom", "Vertical alignment inside the parent.", false, false },
	{ "background-color", "<color> | gradient(linear|radial, ...) | linear-gradient(...)", "Background fill: a color or a gradient.", false, true },
	{ "background-image", "url(<path>) | none", "Background texture (res:// or relative path).", false, false },
	{ "background-size", "auto | cover | contain | <length> <length>", "How the background image is sized.", false, false },
	{ "background-position", "<x> <y> (percentages or left/center/right/top/bottom)", "Background image anchor.", false, false },
	{ "background-repeat", "repeat | no-repeat", "Tile the background image.", false, false },
	{ "border-top-width", "<length>", "Top border width.", false, false },
	{ "border-right-width", "<length>", "Right border width.", false, false },
	{ "border-bottom-width", "<length>", "Bottom border width.", false, false },
	{ "border-left-width", "<length>", "Left border width.", false, false },
	{ "border-top-color", "<color>", "Top border color.", false, true },
	{ "border-right-color", "<color>", "Right border color.", false, true },
	{ "border-bottom-color", "<color>", "Bottom border color.", false, true },
	{ "border-left-color", "<color>", "Left border color.", false, true },
	{ "border-top-style", "solid | none", "Top border style.", false, false },
	{ "border-right-style", "solid | none", "Right border style.", false, false },
	{ "border-bottom-style", "solid | none", "Bottom border style.", false, false },
	{ "border-left-style", "solid | none", "Left border style.", false, false },
	{ "border-top-left-radius", "<length> | <percentage>", "Top-left corner radius.", false, false },
	{ "border-top-right-radius", "<length> | <percentage>", "Top-right corner radius.", false, false },
	{ "border-bottom-right-radius", "<length> | <percentage>", "Bottom-right corner radius.", false, false },
	{ "border-bottom-left-radius", "<length> | <percentage>", "Bottom-left corner radius.", false, false },
	{ "color", "<color>", "Text color (inherited).", true, true },
	{ "font-family", "<name> | <res:// font path> | default", "Font (inherited). The default follows the engine theme's default font.", true, false },
	{ "font-size", "<length>", "Font size in pixels (inherited).", true, true },
	{ "font-weight", "normal | bold | thin | light | medium | semi-bold | black | <100-900>", "Font weight (inherited).", true, false },
	{ "font-style", "normal | italic", "Font style (inherited).", true, false },
	{ "text-align", "left | center | right | justify", "Horizontal text alignment (inherited).", true, false },
	{ "text-transform", "none | uppercase | lowercase | capitalize", "Text case transform (inherited).", true, false },
	{ "text-overflow", "clip | ellipsis | shrink", "What happens to text that does not fit.", false, false },
	{ "text-decoration", "none | underline | line-through", "Text decoration line.", false, false },
	{ "letter-spacing", "<length>", "Extra space between glyphs (inherited).", true, false },
	{ "line-height", "normal | <length>", "Line height (inherited).", true, false },
	{ "white-space", "normal | nowrap", "Whether text wraps (inherited).", true, false },
	{ "opacity", "<number 0..1>", "Panel and subtree opacity.", false, true },
	{ "visibility", "visible | collapse", "collapse removes the panel from layout and rendering.", false, false },
	{ "overflow-x", "squish | noclip | clip | scroll", "Horizontal overflow behaviour.", false, false },
	{ "overflow-y", "squish | noclip | clip | scroll", "Vertical overflow behaviour.", false, false },
	{ "z-index", "<integer>", "Draw and hit-test order among siblings.", false, false },
	{ "transform", "none | translate*/scale*/rotate* functions", "2D render transform (translateX/Y/3d, scale/scale3d, rotate/rotateZ; rotateX/Y are projected). Does not affect layout.", false, true },
	{ "transform-origin", "<x> <y>", "Pivot of transform, default 50% 50%.", false, false },
	{ "pre-transform-scale2d", "<number> [<number>]", "Scale applied around the transform origin before transform.", false, true },
	{ "wash-color", "<color>", "Tint multiplied over the panel and its subtree; the alpha is the tint strength.", false, true },
	{ "box-shadow", "[inset] [fill] <color> <x> <y> [<blur> [<spread>]] | none", "Drop shadow (inset shadows are not drawn).", false, false },
	{ "transition-property", "all | none | <property>[, ...]", "Properties that animate when their computed value changes.", false, false },
	{ "transition-duration", "<time>[, ...]", "Transition durations.", false, false },
	{ "transition-timing-function", "linear | ease | ease-in | ease-out | ease-in-out | cubic-bezier() | steps()", "Transition easing.", false, false },
	{ "transition-delay", "<time>[, ...]", "Transition delays.", false, false },
	{ "animation-name", "<keyframes name>[, ...] | none", "@keyframes animations to run.", false, false },
	{ "animation-duration", "<time>[, ...]", "Animation durations.", false, false },
	{ "animation-timing-function", "<timing function>[, ...]", "Animation easing.", false, false },
	{ "animation-iteration-count", "<number> | infinite", "How many times animations repeat.", false, false },
	{ "animation-direction", "normal | reverse | alternate | alternate-reverse", "Animation direction.", false, false },
	{ "animation-delay", "<time>[, ...]", "Animation start delays.", false, false },
	{ "ui-scale", "<percentage> | <number>", "Scales lengths of the panel and its subtree.", false, false },
	{ "sound", "<res:// audio path> | none", "Sound played when a rule containing it starts applying (for example on :hover).", false, false },
	{ "sound-out", "<res:// audio path> | none", "Sound played when a rule containing it stops applying.", false, false },
	// CSS layout longhands.
	{ "display", "block | inline | inline-block | flex | inline-flex | none", "Box type of HTML layouts: block and flex containers stack or flow their children, none removes the panel from layout. Panels of XML layouts keep Panorama's flow-children layout until display is set.", false, false },
	{ "flex-direction", "row | row-reverse | column | column-reverse", "Main axis of a display: flex container.", false, false },
	{ "flex-wrap", "nowrap | wrap", "Whether a flex container wraps its items onto several lines.", false, false },
	{ "justify-content", "flex-start | center | flex-end | space-between | space-around | space-evenly", "Distribution of items along the main axis of a flex container.", false, false },
	{ "align-items", "stretch | flex-start | center | flex-end", "Alignment of items on the cross axis of a flex container.", false, false },
	{ "align-self", "auto | stretch | flex-start | center | flex-end", "Cross-axis alignment of one item, overriding align-items.", false, false },
	{ "flex-grow", "<number>", "Share of the free main-axis space the item takes in a flex container.", false, false },
	{ "flex-shrink", "<number>", "Accepted for compatibility (items do not shrink).", false, false },
	{ "flex-basis", "auto | 0 | <length>", "Initial main size of a flex item; 0 makes flex-grow share the whole container.", false, false },
	{ "row-gap", "<length>", "Space between rows or between stacked children.", false, false },
	{ "column-gap", "<length>", "Space between columns or between children in a row.", false, false },
	{ "position-mode", "static | relative | absolute | fixed", "Set by the position property: absolute and fixed take the panel out of the flow and place it with top/right/bottom/left in its parent.", false, false },
	{ "top", "auto | <length> | <percentage>", "Offset from the parent's top edge (absolute panels).", false, false },
	{ "right", "auto | <length> | <percentage>", "Offset from the parent's right edge (absolute panels).", false, false },
	{ "bottom", "auto | <length> | <percentage>", "Offset from the parent's bottom edge (absolute panels).", false, false },
	{ "left", "auto | <length> | <percentage>", "Offset from the parent's left edge (absolute panels).", false, false },
	{ "pointer-events", "auto | none", "none makes the panel ignore the mouse.", false, false },
	// Shorthands.
	{ "margin", "<length>{1,4}", "Shorthand for margin-top/right/bottom/left.", false, false },
	{ "padding", "<length>{1,4}", "Shorthand for padding-top/right/bottom/left.", false, false },
	{ "position", "<x> <y> [<z>] | static | relative | absolute | fixed", "Shorthand for x and y (Panorama), or the CSS positioning scheme (absolute and fixed take the panel out of the flow, see top/right/bottom/left).", false, false },
	{ "background", "<color> | <gradient> | url(<path>)", "Shorthand for background-color or background-image.", false, false },
	{ "border", "<width> <style> <color>", "Shorthand for all four borders.", false, false },
	{ "border-width", "<length>{1,4}", "Shorthand for the four border widths.", false, false },
	{ "border-color", "<color>{1,4}", "Shorthand for the four border colors.", false, false },
	{ "border-style", "(solid|none){1,4}", "Shorthand for the four border styles.", false, false },
	{ "border-top", "<width> <style> <color>", "Shorthand for the top border.", false, false },
	{ "border-right", "<width> <style> <color>", "Shorthand for the right border.", false, false },
	{ "border-bottom", "<width> <style> <color>", "Shorthand for the bottom border.", false, false },
	{ "border-left", "<width> <style> <color>", "Shorthand for the left border.", false, false },
	{ "border-radius", "<length>{1,4}", "Shorthand for the four corner radii.", false, false },
	{ "overflow", "<x> [<y>]", "Shorthand for overflow-x and overflow-y.", false, false },
	{ "transition", "<property> <duration> [<timing>] [<delay>][, ...]", "Shorthand for the transition-* properties.", false, false },
	{ "animation", "<name> <duration> [<timing>] [<delay>] [<count>|infinite] [<direction>][, ...]", "Shorthand for the animation-* properties.", false, false },
	{ "gap", "<length> [<length>]", "Shorthand for row-gap and column-gap.", false, false },
	{ "flex", "none | auto | <grow> [<shrink>] [<basis>]", "Shorthand for flex-grow, flex-shrink and flex-basis.", false, false },
	{ "flex-flow", "<flex-direction> || <flex-wrap>", "Shorthand for flex-direction and flex-wrap.", false, false },
	{ "inset", "<length>{1,4}", "Shorthand for top, right, bottom and left.", false, false },
};

const PanoramaPropertyInfo *panorama_get_property_table(int &r_count) {
	r_count = P_PROPERTY_COUNT;
	return property_table;
}

static const HashMap<StringName, int> &_property_ids() {
	static HashMap<StringName, int> ids;
	if (ids.is_empty()) {
		for (int i = 0; i < P_PROPERTY_COUNT; i++) {
			ids[StringName(property_table[i].name)] = i;
		}
	}
	return ids;
}

static int _property_id(const StringName &p_property) {
	const int *id = _property_ids().getptr(p_property);
	return id ? *id : -1;
}

bool panorama_is_known_property(const StringName &p_property) {
	return _property_id(p_property) >= 0;
}

bool panorama_is_inherited_property(const StringName &p_property) {
	int id = _property_id(p_property);
	return id >= 0 && property_table[id].inherited;
}

bool panorama_is_animatable(const StringName &p_property) {
	int id = _property_id(p_property);
	return id >= 0 && id < P_LONGHAND_COUNT && property_table[id].animatable;
}

// ---------------------------------------------------------------------------
// Applying values
// ---------------------------------------------------------------------------

static bool _set_err(String *r_error, const String &p_msg) {
	if (r_error) {
		*r_error = p_msg;
	}
	return false;
}

template <typename T>
static bool _parse_list(const String &p_value, Vector<T> &r_out, bool (*p_parse)(const String &, T &)) {
	Vector<T> out;
	for (const String &part : panorama_split_values(p_value, ',')) {
		T v;
		if (!p_parse(part, v)) {
			return false;
		}
		out.push_back(v);
	}
	r_out = out;
	return true;
}

static bool _parse_iteration(const String &p_text, float &r_value) {
	String t = p_text.strip_edges().to_lower();
	if (t == "infinite") {
		r_value = -1.0;
		return true;
	}
	return _parse_number(t, r_value) && r_value >= 0.0;
}

static bool _parse_direction(const String &p_text, int &r_value) {
	String t = p_text.strip_edges().to_lower();
	if (t == "normal") {
		r_value = 0;
	} else if (t == "reverse") {
		r_value = 1;
	} else if (t == "alternate") {
		r_value = 2;
	} else if (t == "alternate-reverse") {
		r_value = 3;
	} else {
		return false;
	}
	return true;
}

static bool _parse_overflow(const String &p_text, PanoramaOverflow &r_value) {
	String t = p_text.strip_edges().to_lower();
	if (t == "squish") {
		r_value = PANORAMA_OVERFLOW_SQUISH;
	} else if (t == "noclip" || t == "visible") {
		r_value = PANORAMA_OVERFLOW_NOCLIP;
	} else if (t == "clip" || t == "hidden") {
		r_value = PANORAMA_OVERFLOW_CLIP;
	} else if (t == "scroll" || t == "auto") {
		r_value = PANORAMA_OVERFLOW_SCROLL;
	} else {
		return false;
	}
	return true;
}

static bool _parse_shadow(const String &p_text, PanoramaShadow &r_shadow) {
	PanoramaShadow s;
	String t = p_text.strip_edges();
	if (t.to_lower() == "none") {
		r_shadow = s;
		return true;
	}
	Vector<float> lengths;
	bool have_color = false;
	for (const String &part : panorama_split_values(t)) {
		String lower = part.to_lower();
		float v;
		if (lower == "inset") {
			s.inset = true;
		} else if (lower == "fill") {
			s.fill = true;
		} else if (_parse_px(part, v)) {
			lengths.push_back(v);
		} else if (!have_color && panorama_parse_color(part, s.color)) {
			have_color = true;
		} else {
			return false;
		}
	}
	if (lengths.size() < 2 || lengths.size() > 4) {
		return false;
	}
	s.offset = Vector2(lengths[0], lengths[1]);
	s.blur = lengths.size() > 2 ? lengths[2] : 0.0;
	s.spread = lengths.size() > 3 ? lengths[3] : 0.0;
	s.active = true;
	r_shadow = s;
	return true;
}

static bool _parse_spacing_length(const String &p_value, PanoramaLength &r_length, bool p_allow_auto = false) {
	PanoramaLength l;
	if (!panorama_parse_length(p_value, l, false)) {
		return false;
	}
	if (l.type == PanoramaLength::NONE || (l.type == PanoramaLength::AUTO && !p_allow_auto)) {
		l = PanoramaLength(PanoramaLength::PX, 0);
	}
	r_length = l;
	return true;
}

// display and flex-* decide the flow of an HTML layout's container.
static void _sync_flow(PanoramaComputedStyle &r_style) {
	switch (r_style.display) {
		case PANORAMA_DISPLAY_BLOCK:
		case PANORAMA_DISPLAY_INLINE_BLOCK:
			r_style.flow = PANORAMA_FLOW_DOWN;
			break;
		case PANORAMA_DISPLAY_INLINE:
			r_style.flow = PANORAMA_FLOW_RIGHT;
			break;
		case PANORAMA_DISPLAY_FLEX:
		case PANORAMA_DISPLAY_INLINE_FLEX:
			switch (r_style.flex_direction) {
				case 1:
					r_style.flow = PANORAMA_FLOW_LEFT;
					break;
				case 2:
					r_style.flow = r_style.flex_wrap ? PANORAMA_FLOW_DOWN_WRAP : PANORAMA_FLOW_DOWN;
					break;
				case 3:
					r_style.flow = PANORAMA_FLOW_UP;
					break;
				default:
					r_style.flow = r_style.flex_wrap ? PANORAMA_FLOW_RIGHT_WRAP : PANORAMA_FLOW_RIGHT;
					break;
			}
			break;
		default:
			break;
	}
}

bool panorama_apply_property(PanoramaComputedStyle &r_style, const StringName &p_property, const String &p_value, String *r_error) {
	int id = _property_id(p_property);
	if (id < 0) {
		return _set_err(r_error, "Unknown property '" + String(p_property) + "'");
	}
	if (id >= P_LONGHAND_COUNT) {
		return _set_err(r_error, "Shorthand '" + String(p_property) + "' must be expanded");
	}
	String v = p_value.strip_edges();
	String lower = v.to_lower();
	if (lower == "inherit" || lower == "initial" || lower == "unset") {
		// Inherited properties already carry the parent's value; others keep their initial value.
		return true;
	}
	PanoramaLength len;
	float f;
	Color c;
	switch (id) {
		case P_WIDTH:
		case P_HEIGHT:
			if (!panorama_parse_length(v, len, true) || len.type == PanoramaLength::NONE) {
				return _set_err(r_error, "Invalid size '" + v + "'");
			}
			if ((id == P_WIDTH && len.type == PanoramaLength::WIDTH_PERCENTAGE) || (id == P_HEIGHT && len.type == PanoramaLength::HEIGHT_PERCENTAGE)) {
				return _set_err(r_error, id == P_WIDTH ? "width takes height-percentage(), not width-percentage()" : "height takes width-percentage(), not height-percentage()");
			}
			(id == P_WIDTH ? r_style.width : r_style.height) = len;
			return true;
		case P_MIN_WIDTH:
		case P_MIN_HEIGHT:
		case P_MAX_WIDTH:
		case P_MAX_HEIGHT:
			if (!panorama_parse_length(v, len, false)) {
				return _set_err(r_error, "Invalid length '" + v + "'");
			}
			if (id == P_MIN_WIDTH) {
				r_style.min_width = len;
			} else if (id == P_MIN_HEIGHT) {
				r_style.min_height = len;
			} else if (id == P_MAX_WIDTH) {
				r_style.max_width = len;
			} else {
				r_style.max_height = len;
			}
			return true;
		case P_MARGIN_TOP:
		case P_MARGIN_RIGHT:
		case P_MARGIN_BOTTOM:
		case P_MARGIN_LEFT:
			if (!_parse_spacing_length(v, len, true)) {
				return _set_err(r_error, "Invalid margin '" + v + "'");
			}
			r_style.margin[id - P_MARGIN_TOP] = len;
			return true;
		case P_PADDING_TOP:
		case P_PADDING_RIGHT:
		case P_PADDING_BOTTOM:
		case P_PADDING_LEFT:
			if (!_parse_spacing_length(v, len)) {
				return _set_err(r_error, "Invalid padding '" + v + "'");
			}
			r_style.padding[id - P_PADDING_TOP] = len;
			return true;
		case P_X:
		case P_Y:
			if (!_parse_spacing_length(v, len)) {
				return _set_err(r_error, "Invalid position '" + v + "'");
			}
			(id == P_X ? r_style.x : r_style.y) = len;
			return true;
		case P_FLOW_CHILDREN:
			if (lower == "none") {
				r_style.flow = PANORAMA_FLOW_NONE;
			} else if (lower == "down") {
				r_style.flow = PANORAMA_FLOW_DOWN;
			} else if (lower == "right") {
				r_style.flow = PANORAMA_FLOW_RIGHT;
			} else if (lower == "up") {
				r_style.flow = PANORAMA_FLOW_UP;
			} else if (lower == "left") {
				r_style.flow = PANORAMA_FLOW_LEFT;
			} else if (lower == "down-wrap") {
				r_style.flow = PANORAMA_FLOW_DOWN_WRAP;
			} else if (lower == "right-wrap") {
				r_style.flow = PANORAMA_FLOW_RIGHT_WRAP;
			} else {
				return _set_err(r_error, "Invalid flow-children '" + v + "'");
			}
			return true;
		case P_HORIZONTAL_ALIGN:
			if (lower == "left") {
				r_style.horizontal_align = 0;
			} else if (lower == "center" || lower == "middle") {
				r_style.horizontal_align = 1;
			} else if (lower == "right") {
				r_style.horizontal_align = 2;
			} else {
				return _set_err(r_error, "Invalid horizontal-align '" + v + "'");
			}
			return true;
		case P_VERTICAL_ALIGN:
			if (lower == "top") {
				r_style.vertical_align = 0;
			} else if (lower == "center" || lower == "middle") {
				r_style.vertical_align = 1;
			} else if (lower == "bottom") {
				r_style.vertical_align = 2;
			} else {
				return _set_err(r_error, "Invalid vertical-align '" + v + "'");
			}
			return true;
		case P_BACKGROUND_COLOR: {
			PanoramaGradient g;
			if (panorama_parse_gradient(v, g)) {
				r_style.background_gradient = g;
				r_style.background_color = Color(0, 0, 0, 0);
				return true;
			}
			if (!panorama_parse_color(v, c)) {
				return _set_err(r_error, "Invalid color '" + v + "'");
			}
			r_style.background_color = c;
			r_style.background_gradient = PanoramaGradient();
			return true;
		}
		case P_BACKGROUND_IMAGE:
			if (lower == "none") {
				r_style.background_image = String();
				return true;
			}
			if (lower.begins_with("linear-gradient(") || lower.begins_with("radial-gradient(") || lower.begins_with("gradient(")) {
				// A gradient in background-image, as in CSS, is the panel's gradient fill.
				PanoramaGradient g;
				if (!panorama_parse_gradient(v, g)) {
					return _set_err(r_error, "Invalid gradient '" + v + "'");
				}
				r_style.background_gradient = g;
				return true;
			}
			if (!lower.begins_with("url(")) {
				return _set_err(r_error, "background-image expects url(...) or a gradient");
			}
			r_style.background_image = panorama_css_url(v);
			return true;
		case P_BACKGROUND_SIZE: {
			if (lower == "auto" || lower == "cover" || lower == "contain") {
				r_style.background_size = lower;
				return true;
			}
			Vector<String> parts = panorama_split_values(lower);
			if (parts.is_empty() || parts.size() > 2) {
				return _set_err(r_error, "Invalid background-size '" + v + "'");
			}
			for (const String &p : parts) {
				PanoramaLength l;
				if (!panorama_parse_length(p, l, false) || l.type == PanoramaLength::NONE) {
					return _set_err(r_error, "Invalid background-size '" + v + "'");
				}
			}
			r_style.background_size = lower;
			return true;
		}
		case P_BACKGROUND_POSITION: {
			Vector<String> parts = panorama_split_values(lower);
			Vector2 pos;
			if (parts.size() == 1) {
				parts.push_back("center");
			}
			if (parts.size() != 2 || !_parse_position_pair(parts[0], parts[1], pos)) {
				return _set_err(r_error, "Invalid background-position '" + v + "'");
			}
			r_style.background_position = pos;
			return true;
		}
		case P_BACKGROUND_REPEAT:
			if (lower == "repeat") {
				r_style.background_repeat = true;
			} else if (lower == "no-repeat") {
				r_style.background_repeat = false;
			} else {
				return _set_err(r_error, "Invalid background-repeat '" + v + "'");
			}
			return true;
		case P_BORDER_TOP_WIDTH:
		case P_BORDER_RIGHT_WIDTH:
		case P_BORDER_BOTTOM_WIDTH:
		case P_BORDER_LEFT_WIDTH:
			if (!_parse_px(v, f)) {
				return _set_err(r_error, "Invalid border width '" + v + "'");
			}
			r_style.border_width[id - P_BORDER_TOP_WIDTH] = MAX(f, 0.0f);
			return true;
		case P_BORDER_TOP_COLOR:
		case P_BORDER_RIGHT_COLOR:
		case P_BORDER_BOTTOM_COLOR:
		case P_BORDER_LEFT_COLOR:
			if (!panorama_parse_color(v, c)) {
				return _set_err(r_error, "Invalid color '" + v + "'");
			}
			r_style.border_color[id - P_BORDER_TOP_COLOR] = c;
			return true;
		case P_BORDER_TOP_STYLE:
		case P_BORDER_RIGHT_STYLE:
		case P_BORDER_BOTTOM_STYLE:
		case P_BORDER_LEFT_STYLE:
			if (lower == "solid" || lower == "dashed" || lower == "dotted") {
				r_style.border_solid[id - P_BORDER_TOP_STYLE] = true;
			} else if (lower == "none" || lower == "hidden") {
				r_style.border_solid[id - P_BORDER_TOP_STYLE] = false;
			} else {
				return _set_err(r_error, "Invalid border style '" + v + "'");
			}
			return true;
		case P_BORDER_TOP_LEFT_RADIUS:
		case P_BORDER_TOP_RIGHT_RADIUS:
		case P_BORDER_BOTTOM_RIGHT_RADIUS:
		case P_BORDER_BOTTOM_LEFT_RADIUS: {
			String first = panorama_split_values(lower).is_empty() ? lower : panorama_split_values(lower)[0];
			if (!panorama_parse_length(first, len, false) || (len.type != PanoramaLength::PX && len.type != PanoramaLength::PERCENT)) {
				return _set_err(r_error, "Invalid border radius '" + v + "'");
			}
			r_style.border_radius[id - P_BORDER_TOP_LEFT_RADIUS] = len;
			return true;
		}
		case P_COLOR:
			if (!panorama_parse_color(v, c)) {
				return _set_err(r_error, "Invalid color '" + v + "'");
			}
			r_style.color = c;
			return true;
		case P_FONT_FAMILY: {
			String fam = v;
			if ((fam.begins_with("\"") && fam.ends_with("\"")) || (fam.begins_with("'") && fam.ends_with("'"))) {
				fam = fam.substr(1, fam.length() - 2);
			}
			if (fam.to_lower() == "default") {
				fam = String();
			}
			r_style.font_family = fam;
			return true;
		}
		case P_FONT_SIZE:
			if (!_parse_px(v, f) || f <= 0.0) {
				return _set_err(r_error, "Invalid font-size '" + v + "'");
			}
			r_style.font_size = f;
			return true;
		case P_FONT_WEIGHT: {
			static const char *names[] = { "thin", "extralight", "light", "normal", "medium", "semi-bold", "bold", "extrabold", "black" };
			static const int weights[] = { 100, 200, 300, 400, 500, 600, 700, 800, 900 };
			for (int i = 0; i < 9; i++) {
				if (lower == names[i]) {
					r_style.font_weight = weights[i];
					return true;
				}
			}
			if (lower == "semibold" || lower == "demibold") {
				r_style.font_weight = 600;
				return true;
			}
			if (lower == "heavy") {
				r_style.font_weight = 900;
				return true;
			}
			if (lower.is_valid_int() && lower.to_int() >= 1 && lower.to_int() <= 1000) {
				r_style.font_weight = lower.to_int();
				return true;
			}
			return _set_err(r_error, "Invalid font-weight '" + v + "'");
		}
		case P_FONT_STYLE:
			if (lower == "normal") {
				r_style.font_italic = false;
			} else if (lower == "italic" || lower == "oblique") {
				r_style.font_italic = true;
			} else {
				return _set_err(r_error, "Invalid font-style '" + v + "'");
			}
			return true;
		case P_TEXT_ALIGN:
			if (lower == "left") {
				r_style.text_align = 0;
			} else if (lower == "center") {
				r_style.text_align = 1;
			} else if (lower == "right") {
				r_style.text_align = 2;
			} else if (lower == "justify") {
				r_style.text_align = 3;
			} else {
				return _set_err(r_error, "Invalid text-align '" + v + "'");
			}
			return true;
		case P_TEXT_TRANSFORM:
			if (lower == "none") {
				r_style.text_transform = 0;
			} else if (lower == "uppercase") {
				r_style.text_transform = 1;
			} else if (lower == "lowercase") {
				r_style.text_transform = 2;
			} else if (lower == "capitalize") {
				r_style.text_transform = 3;
			} else {
				return _set_err(r_error, "Invalid text-transform '" + v + "'");
			}
			return true;
		case P_TEXT_OVERFLOW:
			if (lower == "clip" || lower == "noclip") {
				r_style.text_overflow = 0;
			} else if (lower == "ellipsis") {
				r_style.text_overflow = 1;
			} else if (lower == "shrink") {
				r_style.text_overflow = 2;
			} else {
				return _set_err(r_error, "Invalid text-overflow '" + v + "'");
			}
			return true;
		case P_TEXT_DECORATION:
			if (lower == "none") {
				r_style.text_decoration = 0;
			} else if (lower == "underline") {
				r_style.text_decoration = 1;
			} else if (lower == "line-through") {
				r_style.text_decoration = 2;
			} else {
				return _set_err(r_error, "Invalid text-decoration '" + v + "'");
			}
			return true;
		case P_LETTER_SPACING:
			if (lower == "normal") {
				r_style.letter_spacing = 0;
				return true;
			}
			if (!_parse_px(v, f)) {
				return _set_err(r_error, "Invalid letter-spacing '" + v + "'");
			}
			r_style.letter_spacing = f;
			return true;
		case P_LINE_HEIGHT:
			if (lower == "normal") {
				r_style.line_height = 0;
				return true;
			}
			if (_parse_number(v, f) && f >= 0.0) {
				// A unitless line-height is a multiple of the font size (stored as a negative number).
				r_style.line_height = -f;
				return true;
			}
			if (!_parse_px(v, f) || f < 0.0) {
				return _set_err(r_error, "Invalid line-height '" + v + "'");
			}
			r_style.line_height = f;
			return true;
		case P_WHITE_SPACE:
			if (lower == "normal") {
				r_style.white_space_nowrap = false;
			} else if (lower == "nowrap" || lower == "pre") {
				r_style.white_space_nowrap = true;
			} else {
				return _set_err(r_error, "Invalid white-space '" + v + "'");
			}
			return true;
		case P_OPACITY:
			if (!_parse_percent_or_fraction(v, f)) {
				return _set_err(r_error, "Invalid opacity '" + v + "'");
			}
			r_style.opacity = CLAMP(f, 0.0f, 1.0f);
			return true;
		case P_VISIBILITY:
			if (lower == "visible") {
				r_style.visible = true;
			} else if (lower == "collapse" || lower == "hidden") {
				r_style.visible = false;
			} else {
				return _set_err(r_error, "Invalid visibility '" + v + "'");
			}
			return true;
		case P_OVERFLOW_X:
		case P_OVERFLOW_Y: {
			PanoramaOverflow o;
			if (!_parse_overflow(v, o)) {
				return _set_err(r_error, "Invalid overflow '" + v + "'");
			}
			(id == P_OVERFLOW_X ? r_style.overflow_x : r_style.overflow_y) = o;
			return true;
		}
		case P_Z_INDEX:
			if (!lower.is_valid_int()) {
				return _set_err(r_error, "Invalid z-index '" + v + "'");
			}
			r_style.z_index = lower.to_int();
			return true;
		case P_TRANSFORM:
			if (!_parse_transform(v, r_style.transform)) {
				return _set_err(r_error, "Invalid transform '" + v + "'");
			}
			return true;
		case P_TRANSFORM_ORIGIN: {
			Vector<String> parts = panorama_split_values(lower);
			if (parts.size() == 3) {
				parts.resize(2);
			}
			if (parts.size() != 2 || !_parse_position_pair(parts[0], parts[1], r_style.transform_origin)) {
				return _set_err(r_error, "Invalid transform-origin '" + v + "'");
			}
			return true;
		}
		case P_PRE_TRANSFORM_SCALE2D: {
			Vector<String> parts = panorama_split_values(v.replace(",", " "));
			float a, b;
			if (parts.is_empty() || parts.size() > 2 || !_parse_number(parts[0], a)) {
				return _set_err(r_error, "Invalid pre-transform-scale2d '" + v + "'");
			}
			b = a;
			if (parts.size() == 2 && !_parse_number(parts[1], b)) {
				return _set_err(r_error, "Invalid pre-transform-scale2d '" + v + "'");
			}
			r_style.pre_transform_scale = Vector2(a, b);
			return true;
		}
		case P_WASH_COLOR:
			if (lower == "none") {
				r_style.wash_color = Color(1, 1, 1, 0);
				return true;
			}
			if (!panorama_parse_color(v, c)) {
				return _set_err(r_error, "Invalid wash-color '" + v + "'");
			}
			r_style.wash_color = c;
			return true;
		case P_BOX_SHADOW: {
			// Only the first shadow of a list is drawn.
			Vector<String> shadows = panorama_split_values(v, ',');
			if (shadows.is_empty() || !_parse_shadow(shadows[0], r_style.box_shadow)) {
				return _set_err(r_error, "Invalid box-shadow '" + v + "'");
			}
			return true;
		}
		case P_TRANSITION_PROPERTY: {
			Vector<StringName> props;
			if (lower != "none") {
				for (const String &p : panorama_split_values(lower, ',')) {
					if (p.is_empty() || (p != "all" && !panorama_is_known_property(p))) {
						return _set_err(r_error, "Unknown transition property '" + p + "'");
					}
					props.push_back(p);
				}
			}
			r_style.transition_property = props;
			return true;
		}
		case P_TRANSITION_DURATION:
			if (!_parse_list<float>(v, r_style.transition_duration, panorama_parse_time)) {
				return _set_err(r_error, "Invalid time list '" + v + "'");
			}
			return true;
		case P_TRANSITION_DELAY:
			if (!_parse_list<float>(v, r_style.transition_delay, panorama_parse_time)) {
				return _set_err(r_error, "Invalid time list '" + v + "'");
			}
			return true;
		case P_TRANSITION_TIMING_FUNCTION:
			if (!_parse_list<PanoramaTiming>(v, r_style.transition_timing, panorama_parse_timing)) {
				return _set_err(r_error, "Invalid timing function '" + v + "'");
			}
			return true;
		case P_ANIMATION_NAME: {
			Vector<String> names;
			if (lower != "none") {
				for (const String &p : panorama_split_values(v, ',')) {
					if (p.is_empty()) {
						return _set_err(r_error, "Invalid animation-name '" + v + "'");
					}
					names.push_back(p);
				}
			}
			r_style.animation_name = names;
			return true;
		}
		case P_ANIMATION_DURATION:
			if (!_parse_list<float>(v, r_style.animation_duration, panorama_parse_time)) {
				return _set_err(r_error, "Invalid time list '" + v + "'");
			}
			return true;
		case P_ANIMATION_DELAY:
			if (!_parse_list<float>(v, r_style.animation_delay, panorama_parse_time)) {
				return _set_err(r_error, "Invalid time list '" + v + "'");
			}
			return true;
		case P_ANIMATION_TIMING_FUNCTION:
			if (!_parse_list<PanoramaTiming>(v, r_style.animation_timing, panorama_parse_timing)) {
				return _set_err(r_error, "Invalid timing function '" + v + "'");
			}
			return true;
		case P_ANIMATION_ITERATION_COUNT:
			if (!_parse_list<float>(v, r_style.animation_iteration_count, _parse_iteration)) {
				return _set_err(r_error, "Invalid iteration count '" + v + "'");
			}
			return true;
		case P_ANIMATION_DIRECTION:
			if (!_parse_list<int>(v, r_style.animation_direction, _parse_direction)) {
				return _set_err(r_error, "Invalid animation-direction '" + v + "'");
			}
			return true;
		case P_UI_SCALE:
			if (!_parse_percent_or_fraction(v, f) || f <= 0.0) {
				return _set_err(r_error, "Invalid ui-scale '" + v + "'");
			}
			r_style.ui_scale = f;
			return true;
		case P_SOUND:
		case P_SOUND_OUT: {
			String s = lower == "none" ? String() : panorama_css_url(v);
			(id == P_SOUND ? r_style.sound : r_style.sound_out) = s;
			return true;
		}
		case P_DISPLAY:
			if (lower == "block" || lower == "grid" || lower == "list-item" || lower == "table" || lower == "flow-root") {
				r_style.display = PANORAMA_DISPLAY_BLOCK;
			} else if (lower == "inline" || lower == "contents") {
				r_style.display = PANORAMA_DISPLAY_INLINE;
			} else if (lower == "inline-block" || lower == "inline-grid" || lower == "inline-table") {
				r_style.display = PANORAMA_DISPLAY_INLINE_BLOCK;
			} else if (lower == "flex") {
				r_style.display = PANORAMA_DISPLAY_FLEX;
			} else if (lower == "inline-flex") {
				r_style.display = PANORAMA_DISPLAY_INLINE_FLEX;
			} else if (lower == "none") {
				r_style.display = PANORAMA_DISPLAY_NONE;
			} else {
				return _set_err(r_error, "Invalid display '" + v + "'");
			}
			r_style.visible = r_style.display != PANORAMA_DISPLAY_NONE;
			_sync_flow(r_style);
			return true;
		case P_FLEX_DIRECTION:
			if (lower == "row") {
				r_style.flex_direction = 0;
			} else if (lower == "row-reverse") {
				r_style.flex_direction = 1;
			} else if (lower == "column") {
				r_style.flex_direction = 2;
			} else if (lower == "column-reverse") {
				r_style.flex_direction = 3;
			} else {
				return _set_err(r_error, "Invalid flex-direction '" + v + "'");
			}
			_sync_flow(r_style);
			return true;
		case P_FLEX_WRAP:
			if (lower == "nowrap") {
				r_style.flex_wrap = false;
			} else if (lower == "wrap" || lower == "wrap-reverse") {
				r_style.flex_wrap = true;
			} else {
				return _set_err(r_error, "Invalid flex-wrap '" + v + "'");
			}
			_sync_flow(r_style);
			return true;
		case P_JUSTIFY_CONTENT:
			if (lower == "flex-start" || lower == "start" || lower == "left" || lower == "normal" || lower == "stretch") {
				r_style.justify_content = PANORAMA_JUSTIFY_START;
			} else if (lower == "center") {
				r_style.justify_content = PANORAMA_JUSTIFY_CENTER;
			} else if (lower == "flex-end" || lower == "end" || lower == "right") {
				r_style.justify_content = PANORAMA_JUSTIFY_END;
			} else if (lower == "space-between") {
				r_style.justify_content = PANORAMA_JUSTIFY_SPACE_BETWEEN;
			} else if (lower == "space-around") {
				r_style.justify_content = PANORAMA_JUSTIFY_SPACE_AROUND;
			} else if (lower == "space-evenly") {
				r_style.justify_content = PANORAMA_JUSTIFY_SPACE_EVENLY;
			} else {
				return _set_err(r_error, "Invalid justify-content '" + v + "'");
			}
			return true;
		case P_ALIGN_ITEMS:
		case P_ALIGN_SELF: {
			PanoramaAlign a;
			if (lower == "auto" && id == P_ALIGN_SELF) {
				a = PANORAMA_ALIGN_AUTO;
			} else if (lower == "stretch" || lower == "normal") {
				a = PANORAMA_ALIGN_STRETCH;
			} else if (lower == "flex-start" || lower == "start" || lower == "self-start" || lower == "baseline") {
				a = PANORAMA_ALIGN_START;
			} else if (lower == "center") {
				a = PANORAMA_ALIGN_CENTER;
			} else if (lower == "flex-end" || lower == "end" || lower == "self-end") {
				a = PANORAMA_ALIGN_END;
			} else {
				return _set_err(r_error, "Invalid " + String(p_property) + " '" + v + "'");
			}
			(id == P_ALIGN_ITEMS ? r_style.align_items : r_style.align_self) = a;
			return true;
		}
		case P_FLEX_GROW:
		case P_FLEX_SHRINK:
			if (!_parse_number(v, f) || f < 0.0) {
				return _set_err(r_error, "Invalid " + String(p_property) + " '" + v + "'");
			}
			(id == P_FLEX_GROW ? r_style.flex_grow : r_style.flex_shrink) = f;
			return true;
		case P_FLEX_BASIS:
			if (lower == "auto" || lower == "content") {
				r_style.flex_basis_zero = false;
			} else if (panorama_parse_length(v, len, false) && (len.type == PanoramaLength::PX || len.type == PanoramaLength::PERCENT)) {
				r_style.flex_basis_zero = len.value == 0.0;
			} else {
				return _set_err(r_error, "Invalid flex-basis '" + v + "'");
			}
			return true;
		case P_ROW_GAP:
		case P_COLUMN_GAP:
			if (lower == "normal") {
				f = 0.0;
			} else if (!_parse_px(v, f) || f < 0.0) {
				return _set_err(r_error, "Invalid " + String(p_property) + " '" + v + "'");
			}
			(id == P_ROW_GAP ? r_style.row_gap : r_style.column_gap) = f;
			return true;
		case P_POSITION_MODE:
			if (lower == "static" || lower == "relative" || lower == "sticky") {
				r_style.position_absolute = false;
			} else if (lower == "absolute" || lower == "fixed") {
				r_style.position_absolute = true;
			} else {
				return _set_err(r_error, "Invalid position '" + v + "'");
			}
			return true;
		case P_TOP:
		case P_RIGHT:
		case P_BOTTOM:
		case P_LEFT:
			if (!panorama_parse_length(v, len, false) || (len.type != PanoramaLength::AUTO && len.type != PanoramaLength::PX && len.type != PanoramaLength::PERCENT)) {
				return _set_err(r_error, "Invalid " + String(p_property) + " '" + v + "'");
			}
			r_style.inset[id - P_TOP] = len;
			return true;
		case P_POINTER_EVENTS:
			if (lower == "none") {
				r_style.pointer_events_none = true;
			} else if (lower == "auto" || lower == "all" || lower == "visible" || lower == "painted" || lower == "fill" || lower == "stroke") {
				r_style.pointer_events_none = false;
			} else {
				return _set_err(r_error, "Invalid pointer-events '" + v + "'");
			}
			return true;
	}
	return _set_err(r_error, "Unhandled property '" + String(p_property) + "'");
}

static String _list_to_string(const Vector<float> &p_values, bool p_time) {
	String s;
	for (int i = 0; i < p_values.size(); i++) {
		if (i) {
			s += ", ";
		}
		s += p_time ? _css_num(p_values[i]) + "s" : (p_values[i] < 0 ? String("infinite") : _css_num(p_values[i]));
	}
	return s;
}

static String _timing_to_string(const Vector<PanoramaTiming> &p_values) {
	String s;
	for (int i = 0; i < p_values.size(); i++) {
		if (i) {
			s += ", ";
		}
		const PanoramaTiming &t = p_values[i];
		if (t.type == PanoramaTiming::LINEAR) {
			s += "linear";
		} else if (t.type == PanoramaTiming::STEPS) {
			s += vformat("steps(%d, %s)", t.steps, t.step_start ? "start" : "end");
		} else {
			s += vformat("cubic-bezier(%s, %s, %s, %s)", _css_num(t.x1), _css_num(t.y1), _css_num(t.x2), _css_num(t.y2));
		}
	}
	return s;
}

String panorama_get_property_text(const PanoramaComputedStyle &s, const StringName &p_property) {
	int id = _property_id(p_property);
	static const char *align_h[] = { "left", "center", "right" };
	static const char *align_v[] = { "top", "center", "bottom" };
	static const char *flows[] = { "none", "down", "right", "up", "left", "down-wrap", "right-wrap" };
	static const char *overflows[] = { "squish", "noclip", "clip", "scroll" };
	static const char *text_aligns[] = { "left", "center", "right", "justify" };
	static const char *transforms[] = { "none", "uppercase", "lowercase", "capitalize" };
	static const char *text_overflows[] = { "clip", "ellipsis", "shrink" };
	static const char *decorations[] = { "none", "underline", "line-through" };
	switch (id) {
		case P_WIDTH:
			return s.width.type == PanoramaLength::AUTO ? String("fit-children") : s.width.to_string();
		case P_HEIGHT:
			return s.height.type == PanoramaLength::AUTO ? String("fit-children") : s.height.to_string();
		case P_MIN_WIDTH:
			return s.min_width.to_string();
		case P_MIN_HEIGHT:
			return s.min_height.to_string();
		case P_MAX_WIDTH:
			return s.max_width.to_string();
		case P_MAX_HEIGHT:
			return s.max_height.to_string();
		case P_MARGIN_TOP:
		case P_MARGIN_RIGHT:
		case P_MARGIN_BOTTOM:
		case P_MARGIN_LEFT:
			return s.margin[id - P_MARGIN_TOP].to_string();
		case P_PADDING_TOP:
		case P_PADDING_RIGHT:
		case P_PADDING_BOTTOM:
		case P_PADDING_LEFT:
			return s.padding[id - P_PADDING_TOP].to_string();
		case P_X:
			return s.x.to_string();
		case P_Y:
			return s.y.to_string();
		case P_FLOW_CHILDREN:
			return flows[s.flow];
		case P_HORIZONTAL_ALIGN:
			return align_h[MAX(s.horizontal_align, 0)];
		case P_VERTICAL_ALIGN:
			return align_v[MAX(s.vertical_align, 0)];
		case P_BACKGROUND_COLOR:
			if (s.background_gradient.valid) {
				String g = s.background_gradient.radial ? "gradient(radial" : "gradient(linear";
				g += vformat(", %s%% %s%%, %s%% %s%%", _css_num(s.background_gradient.from.x * 100), _css_num(s.background_gradient.from.y * 100), _css_num(s.background_gradient.to.x * 100), _css_num(s.background_gradient.to.y * 100));
				for (int i = 0; i < s.background_gradient.colors.size(); i++) {
					g += vformat(", color-stop(%s, %s)", _css_num(s.background_gradient.offsets[i]), _color_to_string(s.background_gradient.colors[i]));
				}
				return g + ")";
			}
			return _color_to_string(s.background_color);
		case P_BACKGROUND_IMAGE:
			return s.background_image.is_empty() ? String("none") : "url(\"" + s.background_image + "\")";
		case P_BACKGROUND_SIZE:
			return s.background_size;
		case P_BACKGROUND_POSITION:
			return vformat("%s%% %s%%", _css_num(s.background_position.x * 100), _css_num(s.background_position.y * 100));
		case P_BACKGROUND_REPEAT:
			return s.background_repeat ? "repeat" : "no-repeat";
		case P_BORDER_TOP_WIDTH:
		case P_BORDER_RIGHT_WIDTH:
		case P_BORDER_BOTTOM_WIDTH:
		case P_BORDER_LEFT_WIDTH:
			return _css_num(s.border_width[id - P_BORDER_TOP_WIDTH]) + "px";
		case P_BORDER_TOP_COLOR:
		case P_BORDER_RIGHT_COLOR:
		case P_BORDER_BOTTOM_COLOR:
		case P_BORDER_LEFT_COLOR:
			return _color_to_string(s.border_color[id - P_BORDER_TOP_COLOR]);
		case P_BORDER_TOP_STYLE:
		case P_BORDER_RIGHT_STYLE:
		case P_BORDER_BOTTOM_STYLE:
		case P_BORDER_LEFT_STYLE:
			return s.border_solid[id - P_BORDER_TOP_STYLE] ? "solid" : "none";
		case P_BORDER_TOP_LEFT_RADIUS:
		case P_BORDER_TOP_RIGHT_RADIUS:
		case P_BORDER_BOTTOM_RIGHT_RADIUS:
		case P_BORDER_BOTTOM_LEFT_RADIUS: {
			const PanoramaLength &l = s.border_radius[id - P_BORDER_TOP_LEFT_RADIUS];
			return l.type == PanoramaLength::AUTO ? String("0px") : l.to_string();
		}
		case P_COLOR:
			return _color_to_string(s.color);
		case P_FONT_FAMILY:
			return s.font_family.is_empty() ? String("default") : s.font_family;
		case P_FONT_SIZE:
			return _css_num(s.font_size) + "px";
		case P_FONT_WEIGHT:
			return s.font_weight == 400 ? String("normal") : (s.font_weight == 700 ? String("bold") : itos(s.font_weight));
		case P_FONT_STYLE:
			return s.font_italic ? "italic" : "normal";
		case P_TEXT_ALIGN:
			return text_aligns[s.text_align];
		case P_TEXT_TRANSFORM:
			return transforms[s.text_transform];
		case P_TEXT_OVERFLOW:
			return text_overflows[s.text_overflow];
		case P_TEXT_DECORATION:
			return decorations[s.text_decoration];
		case P_LETTER_SPACING:
			return _css_num(s.letter_spacing) + "px";
		case P_LINE_HEIGHT:
			return s.line_height == 0 ? String("normal") : (s.line_height < 0 ? _css_num(-s.line_height) : _css_num(s.line_height) + "px");
		case P_WHITE_SPACE:
			return s.white_space_nowrap ? "nowrap" : "normal";
		case P_OPACITY:
			return _css_num(s.opacity);
		case P_VISIBILITY:
			return s.visible ? "visible" : "collapse";
		case P_OVERFLOW_X:
			return overflows[s.overflow_x];
		case P_OVERFLOW_Y:
			return overflows[s.overflow_y];
		case P_Z_INDEX:
			return itos(s.z_index);
		case P_TRANSFORM:
			return _transform_to_string(s.transform);
		case P_TRANSFORM_ORIGIN:
			return vformat("%s%% %s%%", _css_num(s.transform_origin.x * 100), _css_num(s.transform_origin.y * 100));
		case P_PRE_TRANSFORM_SCALE2D:
			return s.pre_transform_scale.x == s.pre_transform_scale.y ? _css_num(s.pre_transform_scale.x) : _css_num(s.pre_transform_scale.x) + " " + _css_num(s.pre_transform_scale.y);
		case P_WASH_COLOR:
			return s.wash_color.a <= 0 ? String("none") : _color_to_string(s.wash_color);
		case P_BOX_SHADOW:
			if (!s.box_shadow.active) {
				return "none";
			}
			return vformat("%s%s%s %spx %spx %spx %spx", s.box_shadow.inset ? "inset " : "", s.box_shadow.fill ? "fill " : "", _color_to_string(s.box_shadow.color), _css_num(s.box_shadow.offset.x), _css_num(s.box_shadow.offset.y), _css_num(s.box_shadow.blur), _css_num(s.box_shadow.spread));
		case P_TRANSITION_PROPERTY: {
			if (s.transition_property.is_empty()) {
				return "none";
			}
			String r;
			for (int i = 0; i < s.transition_property.size(); i++) {
				r += (i ? ", " : "") + String(s.transition_property[i]);
			}
			return r;
		}
		case P_TRANSITION_DURATION:
			return _list_to_string(s.transition_duration, true);
		case P_TRANSITION_DELAY:
			return _list_to_string(s.transition_delay, true);
		case P_TRANSITION_TIMING_FUNCTION:
			return _timing_to_string(s.transition_timing);
		case P_ANIMATION_NAME:
			return s.animation_name.is_empty() ? String("none") : String(", ").join(s.animation_name);
		case P_ANIMATION_DURATION:
			return _list_to_string(s.animation_duration, true);
		case P_ANIMATION_DELAY:
			return _list_to_string(s.animation_delay, true);
		case P_ANIMATION_TIMING_FUNCTION:
			return _timing_to_string(s.animation_timing);
		case P_ANIMATION_ITERATION_COUNT:
			return _list_to_string(s.animation_iteration_count, false);
		case P_ANIMATION_DIRECTION: {
			static const char *dirs[] = { "normal", "reverse", "alternate", "alternate-reverse" };
			String r;
			for (int i = 0; i < s.animation_direction.size(); i++) {
				r += String(i ? ", " : "") + dirs[CLAMP(s.animation_direction[i], 0, 3)];
			}
			return r;
		}
		case P_UI_SCALE:
			return _css_num(s.ui_scale * 100) + "%";
		case P_SOUND:
			return s.sound.is_empty() ? String("none") : s.sound;
		case P_SOUND_OUT:
			return s.sound_out.is_empty() ? String("none") : s.sound_out;
		case P_DISPLAY: {
			static const char *displays[] = { "default", "block", "inline", "inline-block", "flex", "inline-flex", "none" };
			return displays[s.display];
		}
		case P_FLEX_DIRECTION: {
			static const char *dirs[] = { "row", "row-reverse", "column", "column-reverse" };
			return dirs[CLAMP(int(s.flex_direction), 0, 3)];
		}
		case P_FLEX_WRAP:
			return s.flex_wrap ? "wrap" : "nowrap";
		case P_JUSTIFY_CONTENT: {
			static const char *justify[] = { "flex-start", "center", "flex-end", "space-between", "space-around", "space-evenly" };
			return justify[s.justify_content];
		}
		case P_ALIGN_ITEMS:
		case P_ALIGN_SELF: {
			static const char *aligns[] = { "stretch", "flex-start", "center", "flex-end" };
			PanoramaAlign a = id == P_ALIGN_ITEMS ? s.align_items : s.align_self;
			return a == PANORAMA_ALIGN_AUTO ? String("auto") : String(aligns[a]);
		}
		case P_FLEX_GROW:
			return _css_num(s.flex_grow);
		case P_FLEX_SHRINK:
			return _css_num(s.flex_shrink);
		case P_FLEX_BASIS:
			return s.flex_basis_zero ? "0px" : "auto";
		case P_ROW_GAP:
			return _css_num(s.row_gap) + "px";
		case P_COLUMN_GAP:
			return _css_num(s.column_gap) + "px";
		case P_POSITION_MODE:
			return s.position_absolute ? "absolute" : "static";
		case P_TOP:
		case P_RIGHT:
		case P_BOTTOM:
		case P_LEFT:
			return s.inset[id - P_TOP].to_string();
		case P_POINTER_EVENTS:
			return s.pointer_events_none ? "none" : "auto";
	}
	return String();
}

Dictionary panorama_style_to_dict(const PanoramaComputedStyle &p_style) {
	Dictionary d;
	for (int i = 0; i < P_LONGHAND_COUNT; i++) {
		d[property_table[i].name] = panorama_get_property_text(p_style, property_table[i].name);
	}
	return d;
}

Variant panorama_get_anim_value(const PanoramaComputedStyle &s, const StringName &p_property) {
	int id = _property_id(p_property);
	switch (id) {
		case P_WIDTH:
			return s.width.type == PanoramaLength::PX ? Variant(s.width.value) : Variant();
		case P_HEIGHT:
			return s.height.type == PanoramaLength::PX ? Variant(s.height.value) : Variant();
		case P_X:
			return s.x.type == PanoramaLength::PX ? Variant(s.x.value) : Variant();
		case P_Y:
			return s.y.type == PanoramaLength::PX ? Variant(s.y.value) : Variant();
		case P_BACKGROUND_COLOR:
			return s.background_gradient.valid ? Variant() : Variant(s.background_color);
		case P_BORDER_TOP_COLOR:
		case P_BORDER_RIGHT_COLOR:
		case P_BORDER_BOTTOM_COLOR:
		case P_BORDER_LEFT_COLOR:
			return s.border_color[id - P_BORDER_TOP_COLOR];
		case P_COLOR:
			return s.color;
		case P_FONT_SIZE:
			return s.font_size;
		case P_OPACITY:
			return s.opacity;
		case P_TRANSFORM: {
			// translate x/y, scale x/y, rotation. Percent translations are kept as flags.
			Array a;
			a.push_back(s.transform.translate.x);
			a.push_back(s.transform.translate.y);
			a.push_back(s.transform.scale.x);
			a.push_back(s.transform.scale.y);
			a.push_back(s.transform.rotation);
			a.push_back(s.transform.translate_percent_x);
			a.push_back(s.transform.translate_percent_y);
			return a;
		}
		case P_PRE_TRANSFORM_SCALE2D:
			return s.pre_transform_scale;
		case P_WASH_COLOR:
			return s.wash_color;
	}
	return Variant();
}

void panorama_set_anim_value(PanoramaComputedStyle &s, const StringName &p_property, const Variant &p_value) {
	if (p_value.get_type() == Variant::NIL) {
		return;
	}
	int id = _property_id(p_property);
	switch (id) {
		case P_WIDTH:
			s.width = PanoramaLength(PanoramaLength::PX, p_value);
			break;
		case P_HEIGHT:
			s.height = PanoramaLength(PanoramaLength::PX, p_value);
			break;
		case P_X:
			s.x = PanoramaLength(PanoramaLength::PX, p_value);
			break;
		case P_Y:
			s.y = PanoramaLength(PanoramaLength::PX, p_value);
			break;
		case P_BACKGROUND_COLOR:
			s.background_color = p_value;
			s.background_gradient = PanoramaGradient();
			break;
		case P_BORDER_TOP_COLOR:
		case P_BORDER_RIGHT_COLOR:
		case P_BORDER_BOTTOM_COLOR:
		case P_BORDER_LEFT_COLOR:
			s.border_color[id - P_BORDER_TOP_COLOR] = p_value;
			break;
		case P_COLOR:
			s.color = p_value;
			break;
		case P_FONT_SIZE:
			s.font_size = p_value;
			break;
		case P_OPACITY:
			s.opacity = p_value;
			break;
		case P_TRANSFORM: {
			Array a = p_value;
			if (a.size() == 7) {
				s.transform.translate = Vector2(a[0], a[1]);
				s.transform.scale = Vector2(a[2], a[3]);
				s.transform.rotation = a[4];
				s.transform.translate_percent_x = a[5];
				s.transform.translate_percent_y = a[6];
			}
		} break;
		case P_PRE_TRANSFORM_SCALE2D:
			s.pre_transform_scale = p_value;
			break;
		case P_WASH_COLOR:
			s.wash_color = p_value;
			break;
	}
}

Variant panorama_interpolate(const Variant &p_from, const Variant &p_to, float p_t) {
	if (p_from.get_type() != p_to.get_type()) {
		return p_t < 0.5 ? p_from : p_to;
	}
	switch (p_from.get_type()) {
		case Variant::FLOAT:
		case Variant::INT:
			return Math::lerp(double(p_from), double(p_to), double(p_t));
		case Variant::COLOR:
			return Color(p_from).lerp(Color(p_to), p_t);
		case Variant::VECTOR2:
			return Vector2(p_from).lerp(Vector2(p_to), p_t);
		case Variant::ARRAY: {
			Array a = p_from, b = p_to, r;
			if (a.size() != b.size()) {
				return p_t < 0.5 ? p_from : p_to;
			}
			for (int i = 0; i < a.size(); i++) {
				if (a[i].get_type() == Variant::BOOL) {
					r.push_back(p_t < 0.5 ? a[i] : b[i]);
				} else {
					r.push_back(Math::lerp(double(a[i]), double(b[i]), double(p_t)));
				}
			}
			return r;
		}
		default:
			return p_t < 0.5 ? p_from : p_to;
	}
}

// ---------------------------------------------------------------------------
// Shorthands and declarations
// ---------------------------------------------------------------------------

static void _push_decl(Vector<PanoramaDeclaration> &r_out, const char *p_property, const String &p_value, int p_line) {
	PanoramaDeclaration d;
	d.property = p_property;
	d.value = p_value;
	d.line = p_line;
	r_out.push_back(d);
}

static void _diag(PanoramaDiagnostics *r_diagnostics, const String &p_file, int p_line, const String &p_message, bool p_warning) {
	if (!r_diagnostics) {
		return;
	}
	PanoramaDiagnostic d;
	d.file = p_file;
	d.line = p_line;
	d.message = p_message;
	d.warning = p_warning;
	r_diagnostics->push_back(d);
}

static void _expand_box(const char *const p_names[4], const String &p_value, int p_line, Vector<PanoramaDeclaration> &r_out) {
	Vector<String> parts = panorama_split_values(p_value);
	if (parts.is_empty()) {
		parts.push_back(p_value);
	}
	String t = parts[0];
	String r = parts.size() > 1 ? parts[1] : t;
	String b = parts.size() > 2 ? parts[2] : t;
	String l = parts.size() > 3 ? parts[3] : r;
	_push_decl(r_out, p_names[0], t, p_line);
	_push_decl(r_out, p_names[1], r, p_line);
	_push_decl(r_out, p_names[2], b, p_line);
	_push_decl(r_out, p_names[3], l, p_line);
}

static bool _expand_border_side(const String &p_side, const String &p_value, int p_line, Vector<PanoramaDeclaration> &r_out) {
	String width = "0px", style = "solid", color = "#00000000";
	bool have_color = false;
	for (const String &part : panorama_split_values(p_value)) {
		String lower = part.to_lower();
		float f;
		Color c;
		if (_parse_px(part, f)) {
			width = part;
		} else if (lower == "solid" || lower == "none" || lower == "hidden" || lower == "dashed" || lower == "dotted") {
			style = lower;
		} else if (panorama_parse_color(part, c)) {
			color = part;
			have_color = true;
		} else {
			return false;
		}
	}
	if (p_value.strip_edges().to_lower() == "none") {
		style = "none";
	}
	if (!have_color) {
		color = "#ffffff";
	}
	PanoramaDeclaration d;
	d.line = p_line;
	d.property = StringName("border-" + p_side + "-width");
	d.value = width;
	r_out.push_back(d);
	d.property = StringName("border-" + p_side + "-style");
	d.value = style;
	r_out.push_back(d);
	d.property = StringName("border-" + p_side + "-color");
	d.value = color;
	r_out.push_back(d);
	return true;
}

static bool _is_time(const String &p_text) {
	String t = p_text.strip_edges().to_lower();
	if (!(t.ends_with("s"))) {
		return false;
	}
	float f;
	return panorama_parse_time(t, f);
}

void PanoramaStyleSheet::expand_declaration(const StringName &p_property, const String &p_value, int p_line, Vector<PanoramaDeclaration> &r_out, const String &p_file, PanoramaDiagnostics *r_diagnostics) {
	int id = _property_id(p_property);
	static const char *margins[4] = { "margin-top", "margin-right", "margin-bottom", "margin-left" };
	static const char *paddings[4] = { "padding-top", "padding-right", "padding-bottom", "padding-left" };
	static const char *bwidths[4] = { "border-top-width", "border-right-width", "border-bottom-width", "border-left-width" };
	static const char *bcolors[4] = { "border-top-color", "border-right-color", "border-bottom-color", "border-left-color" };
	static const char *bstyles[4] = { "border-top-style", "border-right-style", "border-bottom-style", "border-left-style" };
	static const char *radii[4] = { "border-top-left-radius", "border-top-right-radius", "border-bottom-right-radius", "border-bottom-left-radius" };
	Vector<PanoramaDeclaration> out;
	String v = p_value.strip_edges();
	bool ok = true;
	switch (id) {
		case P_MARGIN:
			_expand_box(margins, v, p_line, out);
			break;
		case P_PADDING:
			_expand_box(paddings, v, p_line, out);
			break;
		case P_BORDER_WIDTH:
			_expand_box(bwidths, v, p_line, out);
			break;
		case P_BORDER_COLOR:
			_expand_box(bcolors, v, p_line, out);
			break;
		case P_BORDER_STYLE:
			_expand_box(bstyles, v, p_line, out);
			break;
		case P_BORDER_RADIUS: {
			String main = v;
			int slash = main.find_char('/');
			if (slash >= 0) {
				main = main.substr(0, slash).strip_edges();
			}
			_expand_box(radii, main, p_line, out);
		} break;
		case P_BORDER:
			ok = _expand_border_side("top", v, p_line, out) && _expand_border_side("right", v, p_line, out) && _expand_border_side("bottom", v, p_line, out) && _expand_border_side("left", v, p_line, out);
			break;
		case P_BORDER_TOP:
			ok = _expand_border_side("top", v, p_line, out);
			break;
		case P_BORDER_RIGHT:
			ok = _expand_border_side("right", v, p_line, out);
			break;
		case P_BORDER_BOTTOM:
			ok = _expand_border_side("bottom", v, p_line, out);
			break;
		case P_BORDER_LEFT:
			ok = _expand_border_side("left", v, p_line, out);
			break;
		case P_POSITION: {
			String lower_v = v.to_lower();
			if (lower_v == "static" || lower_v == "relative" || lower_v == "absolute" || lower_v == "fixed" || lower_v == "sticky") {
				_push_decl(out, "position-mode", lower_v, p_line);
				break;
			}
			Vector<String> parts = panorama_split_values(v);
			if (parts.size() < 2 || parts.size() > 3) {
				ok = false;
				break;
			}
			_push_decl(out, "x", parts[0], p_line);
			_push_decl(out, "y", parts[1], p_line);
		} break;
		case P_GAP: {
			Vector<String> parts = panorama_split_values(v);
			if (parts.is_empty() || parts.size() > 2) {
				ok = false;
				break;
			}
			_push_decl(out, "row-gap", parts[0], p_line);
			_push_decl(out, "column-gap", parts.size() > 1 ? parts[1] : parts[0], p_line);
		} break;
		case P_INSET: {
			static const char *insets[4] = { "top", "right", "bottom", "left" };
			_expand_box(insets, v, p_line, out);
		} break;
		case P_FLEX_FLOW: {
			for (const String &part : panorama_split_values(v)) {
				String lower_p = part.to_lower();
				if (lower_p == "nowrap" || lower_p == "wrap" || lower_p == "wrap-reverse") {
					_push_decl(out, "flex-wrap", lower_p, p_line);
				} else {
					_push_decl(out, "flex-direction", lower_p, p_line);
				}
			}
		} break;
		case P_FLEX: {
			String lower_v = v.to_lower();
			String grow = "0", shrink = "1", basis = "auto";
			if (lower_v == "none") {
				shrink = "0";
			} else if (lower_v == "auto") {
				grow = "1";
			} else if (lower_v == "initial") {
				// 0 1 auto.
			} else {
				Vector<String> parts = panorama_split_values(v);
				float f;
				if (parts.is_empty() || parts.size() > 3 || !_parse_number(parts[0], f)) {
					// A lone length is the basis (flex: 200px).
					PanoramaLength l;
					if (parts.size() == 1 && panorama_parse_length(parts[0], l, false)) {
						grow = "1";
						basis = parts[0];
					} else {
						ok = false;
						break;
					}
				} else {
					grow = parts[0];
					basis = "0";
					for (int i = 1; i < parts.size(); i++) {
						float g;
						if (i == 1 && _parse_number(parts[i], g)) {
							shrink = parts[i];
						} else {
							basis = parts[i];
						}
					}
				}
			}
			_push_decl(out, "flex-grow", grow, p_line);
			_push_decl(out, "flex-shrink", shrink, p_line);
			_push_decl(out, "flex-basis", basis, p_line);
		} break;
		case P_OVERFLOW: {
			Vector<String> parts = panorama_split_values(v);
			if (parts.is_empty() || parts.size() > 2) {
				ok = false;
				break;
			}
			_push_decl(out, "overflow-x", parts[0], p_line);
			_push_decl(out, "overflow-y", parts.size() > 1 ? parts[1] : parts[0], p_line);
		} break;
		case P_BACKGROUND: {
			Vector<String> parts = panorama_split_values(v);
			for (const String &p : parts) {
				String lower = p.to_lower();
				if (lower.begins_with("url(")) {
					_push_decl(out, "background-image", p, p_line);
				} else if (lower == "repeat" || lower == "no-repeat") {
					_push_decl(out, "background-repeat", p, p_line);
				} else if (lower == "cover" || lower == "contain") {
					_push_decl(out, "background-size", p, p_line);
				} else {
					_push_decl(out, "background-color", p, p_line);
				}
			}
		} break;
		case P_TRANSITION: {
			String props, durations, timings, delays;
			for (const String &item : panorama_split_values(v, ',')) {
				String prop = "all", dur = "0s", timing = "ease", delay = "0s";
				int times = 0;
				for (const String &part : panorama_split_values(item)) {
					PanoramaTiming tm;
					if (_is_time(part) || (part == "0")) {
						(times++ == 0 ? dur : delay) = part;
					} else if (panorama_parse_timing(part, tm)) {
						timing = part;
					} else {
						prop = part;
					}
				}
				props += (props.is_empty() ? "" : ", ") + prop;
				durations += (durations.is_empty() ? "" : ", ") + dur;
				timings += (timings.is_empty() ? "" : ", ") + timing;
				delays += (delays.is_empty() ? "" : ", ") + delay;
			}
			_push_decl(out, "transition-property", props, p_line);
			_push_decl(out, "transition-duration", durations, p_line);
			_push_decl(out, "transition-timing-function", timings, p_line);
			_push_decl(out, "transition-delay", delays, p_line);
		} break;
		case P_ANIMATION: {
			String names, durations, timings, delays, counts, dirs;
			for (const String &item : panorama_split_values(v, ',')) {
				String name = "none", dur = "0s", timing = "ease", delay = "0s", count = "1", dir = "normal";
				int times = 0;
				for (const String &part : panorama_split_values(item)) {
					PanoramaTiming tm;
					float f;
					int d;
					String lower = part.to_lower();
					if (_is_time(part)) {
						(times++ == 0 ? dur : delay) = part;
					} else if (panorama_parse_timing(part, tm)) {
						timing = part;
					} else if (lower == "infinite" || _parse_number(part, f)) {
						count = part;
					} else if (_parse_direction(part, d)) {
						dir = part;
					} else if (lower == "forwards" || lower == "backwards" || lower == "both" || lower == "running" || lower == "paused") {
						// fill-mode/play-state: not supported, ignored.
					} else {
						name = part;
					}
				}
				names += (names.is_empty() ? "" : ", ") + name;
				durations += (durations.is_empty() ? "" : ", ") + dur;
				timings += (timings.is_empty() ? "" : ", ") + timing;
				delays += (delays.is_empty() ? "" : ", ") + delay;
				counts += (counts.is_empty() ? "" : ", ") + count;
				dirs += (dirs.is_empty() ? "" : ", ") + dir;
			}
			_push_decl(out, "animation-name", names, p_line);
			_push_decl(out, "animation-duration", durations, p_line);
			_push_decl(out, "animation-timing-function", timings, p_line);
			_push_decl(out, "animation-delay", delays, p_line);
			_push_decl(out, "animation-iteration-count", counts, p_line);
			_push_decl(out, "animation-direction", dirs, p_line);
		} break;
		default: {
			PanoramaDeclaration d;
			d.property = p_property;
			d.value = v;
			d.line = p_line;
			out.push_back(d);
		} break;
	}
	if (!ok) {
		_diag(r_diagnostics, p_file, p_line, "Invalid value '" + v + "' for '" + String(p_property) + "'", true);
		return;
	}
	// Validate each longhand.
	for (const PanoramaDeclaration &d : out) {
		if (d.property == StringName("animation-name") && d.value == "none" && id == P_ANIMATION) {
			r_out.push_back(d);
			continue;
		}
		PanoramaComputedStyle scratch;
		String err;
		if (!panorama_apply_property(scratch, d.property, d.value, &err)) {
			_diag(r_diagnostics, p_file, d.line, err + " in '" + String(d.property) + "'", true);
			continue;
		}
		r_out.push_back(d);
	}
}

// Properties that CSS authors commonly write and that have no meaning for Panorama panels: accepted silently.
bool panorama_is_ignored_property(const String &p_property) {
	static const char *ignored[] = {
		"cursor", "user-select", "box-sizing", "outline", "outline-color", "outline-style", "outline-width", "outline-offset",
		"will-change", "appearance", "backdrop-filter", "filter", "text-shadow", "scroll-behavior", "list-style", "list-style-type",
		"list-style-position", "text-rendering", "font-smooth", "tab-size", "word-break", "overflow-wrap", "word-wrap", "text-indent",
		"touch-action", "resize", "accent-color", "caret-color", "contain", "isolation", "mix-blend-mode", "object-fit",
		"object-position", "clip-path", "align-content", "order", "place-items", "place-content", "place-self", "font-variant",
		"font-variant-numeric", "font-feature-settings", "font-stretch", "font-kerning", "text-underline-offset", "text-decoration-color",
		"text-decoration-thickness", "text-decoration-style", "transform-style", "perspective", "perspective-origin", "backface-visibility",
		"scrollbar-width", "scrollbar-color", "scrollbar-gutter", "overscroll-behavior", "forced-color-adjust", "print-color-adjust",
		"color-scheme", "content-visibility", "hyphens", "quotes", "direction", "unicode-bidi", "writing-mode", "table-layout",
		"border-collapse", "border-spacing", "caption-side", "empty-cells", "orphans", "widows", "pointer", nullptr
	};
	if (p_property.begins_with("-webkit-") || p_property.begins_with("-moz-") || p_property.begins_with("-ms-") || p_property.begins_with("-o-")) {
		return true;
	}
	for (int i = 0; ignored[i]; i++) {
		if (p_property == ignored[i]) {
			return true;
		}
	}
	return false;
}

static bool _contains_var(const String &p_value) {
	return p_value.contains("var(");
}

// Finds the ')' that closes the '(' at p_open.
static int _find_closing_paren(const String &p_text, int p_open) {
	int depth = 0;
	for (int i = p_open; i < p_text.length(); i++) {
		if (p_text[i] == '(') {
			depth++;
		} else if (p_text[i] == ')') {
			depth--;
			if (depth == 0) {
				return i;
			}
		}
	}
	return -1;
}

static bool _substitute_vars_depth(const String &p_value, const PanoramaCustomProperties *p_custom, String &r_result, int p_depth) {
	if (p_depth > 8) {
		return false;
	}
	String out;
	int i = 0;
	while (i < p_value.length()) {
		int at = p_value.find("var(", i);
		if (at < 0) {
			out += p_value.substr(i);
			break;
		}
		// Not a function named var (for example "myvar(").
		if (at > 0 && (is_ascii_alphanumeric_char(p_value[at - 1]) || p_value[at - 1] == '-' || p_value[at - 1] == '_')) {
			out += p_value.substr(i, at + 4 - i);
			i = at + 4;
			continue;
		}
		out += p_value.substr(i, at - i);
		int close = _find_closing_paren(p_value, at + 3);
		if (close < 0) {
			return false;
		}
		String inner = p_value.substr(at + 4, close - at - 4);
		String name = inner.strip_edges();
		String fallback;
		bool has_fallback = false;
		int depth = 0;
		for (int k = 0; k < inner.length(); k++) {
			if (inner[k] == '(') {
				depth++;
			} else if (inner[k] == ')') {
				depth--;
			} else if (inner[k] == ',' && depth == 0) {
				name = inner.substr(0, k).strip_edges();
				fallback = inner.substr(k + 1).strip_edges();
				has_fallback = true;
				break;
			}
		}
		const String *found = p_custom ? p_custom->values.getptr(name) : nullptr;
		String replacement;
		if (found) {
			if (!_substitute_vars_depth(*found, p_custom, replacement, p_depth + 1)) {
				return false;
			}
		} else if (has_fallback) {
			if (!_substitute_vars_depth(fallback, p_custom, replacement, p_depth + 1)) {
				return false;
			}
		} else {
			return false;
		}
		out += replacement;
		i = close + 1;
	}
	r_result = out;
	return true;
}

bool panorama_substitute_vars(const String &p_value, const PanoramaCustomProperties *p_custom, String &r_result) {
	return _substitute_vars_depth(p_value, p_custom, r_result, 0);
}

void panorama_apply_declaration(PanoramaComputedStyle &r_style, const PanoramaDeclaration &p_declaration, const PanoramaCustomProperties *p_custom) {
	if (p_declaration.is_custom) {
		return;
	}
	if (!p_declaration.has_var) {
		panorama_apply_property(r_style, p_declaration.property, p_declaration.value);
		return;
	}
	String value;
	if (!panorama_substitute_vars(p_declaration.value, p_custom, value)) {
		return; // An undefined variable makes the declaration invalid at computed-value time.
	}
	Vector<PanoramaDeclaration> expanded;
	PanoramaStyleSheet::expand_declaration(p_declaration.property, value, p_declaration.line, expanded, String(), nullptr);
	for (const PanoramaDeclaration &d : expanded) {
		panorama_apply_property(r_style, d.property, d.value);
	}
}

static String _substitute_defines(const String &p_value, const HashMap<String, String> *p_defines) {
	if (!p_defines || p_defines->is_empty()) {
		return p_value;
	}
	String out;
	int i = 0;
	int n = p_value.length();
	while (i < n) {
		char32_t c = p_value[i];
		if (is_ascii_alphabet_char(c) || c == '_') {
			int start = i;
			while (i < n && (is_ascii_alphanumeric_char(p_value[i]) || p_value[i] == '_' || p_value[i] == '-')) {
				i++;
			}
			String word = p_value.substr(start, i - start);
			bool after_hash = start > 0 && p_value[start - 1] == '#';
			const String *rep = after_hash ? nullptr : p_defines->getptr(word);
			out += rep ? *rep : word;
			continue;
		}
		if (c == '"' || c == '\'') {
			int start = i++;
			while (i < n && p_value[i] != c) {
				i++;
			}
			i = MIN(i + 1, n);
			out += p_value.substr(start, i - start);
			continue;
		}
		out += c;
		i++;
	}
	return out;
}

Vector<PanoramaDeclaration> PanoramaStyleSheet::parse_declarations(const String &p_text, const String &p_file, int p_line, PanoramaDiagnostics *r_diagnostics, const HashMap<String, String> *p_defines) {
	Vector<PanoramaDeclaration> out;
	int line = p_line;
	for (const String &raw : panorama_split_values(p_text, ';')) {
		int decl_line = line;
		// Count leading newlines so that the declaration's line is precise.
		for (int i = 0; i < raw.length() && (raw[i] == ' ' || raw[i] == '\t' || raw[i] == '\n' || raw[i] == '\r'); i++) {
			if (raw[i] == '\n') {
				decl_line++;
			}
		}
		line += raw.count("\n");
		String item = raw.strip_edges();
		if (item.is_empty()) {
			continue;
		}
		int colon = item.find_char(':');
		if (colon <= 0) {
			_diag(r_diagnostics, p_file, decl_line, "Expected 'property: value' but found '" + item + "'", false);
			continue;
		}
		String prop = item.substr(0, colon).strip_edges();
		if (!prop.begins_with("--")) {
			prop = prop.to_lower();
		}
		String value = item.substr(colon + 1).strip_edges();
		if (value.ends_with("!important")) {
			value = value.substr(0, value.length() - 10).strip_edges();
		}
		if (prop.begins_with("--")) {
			// A custom property: stored as written, substituted into var() when styles are computed.
			PanoramaDeclaration d;
			d.property = prop;
			d.value = value;
			d.line = decl_line;
			d.has_var = _contains_var(value);
			d.is_custom = true;
			out.push_back(d);
			continue;
		}
		value = _substitute_defines(value, p_defines);
		if (!panorama_is_known_property(prop)) {
			if (!panorama_is_ignored_property(prop)) {
				// Each unknown property is reported once per file.
				String message = "Unknown CSS property '" + prop + "', it is ignored";
				bool seen = false;
				if (r_diagnostics) {
					for (const PanoramaDiagnostic &existing : *r_diagnostics) {
						if (existing.message == message && existing.file == p_file) {
							seen = true;
							break;
						}
					}
				}
				if (!seen) {
					_diag(r_diagnostics, p_file, decl_line, message, true);
				}
			}
			continue;
		}
		if (_contains_var(value)) {
			PanoramaDeclaration d;
			d.property = prop;
			d.value = value;
			d.line = decl_line;
			d.has_var = true;
			out.push_back(d);
			continue;
		}
		expand_declaration(prop, value, decl_line, out, p_file, r_diagnostics);
	}
	return out;
}

// ---------------------------------------------------------------------------
// Selectors
// ---------------------------------------------------------------------------

static bool _is_ident_char(char32_t c) {
	return is_ascii_alphanumeric_char(c) || c == '_' || c == '-';
}

bool PanoramaStyleSheet::parse_selector(const String &p_text, PanoramaSelector &r_selector, String &r_error) {
	PanoramaSelector sel;
	sel.text = p_text.strip_edges();
	String t = sel.text;
	int i = 0;
	int n = t.length();
	uint8_t pending_combinator = 0;
	bool expect_compound = true;
	int ids = 0, classes = 0, types = 0;
	while (i < n) {
		char32_t c = t[i];
		if (c == ' ' || c == '\t' || c == '\n' || c == '\r') {
			i++;
			continue;
		}
		if (c == '>') {
			if (sel.parts.is_empty() || pending_combinator == 1) {
				r_error = "Unexpected '>' in selector '" + t + "'";
				return false;
			}
			pending_combinator = 1;
			i++;
			continue;
		}
		if (c == '+' || c == '~') {
			if (sel.parts.is_empty() || pending_combinator != 0) {
				r_error = "Unexpected '" + String::chr(c) + "' in selector '" + t + "'";
				return false;
			}
			pending_combinator = c == '+' ? 2 : 3;
			i++;
			continue;
		}
		// Compound selector.
		PanoramaSimpleSelector simple;
		bool any = false;
		if (c == '*') {
			any = true;
			i++;
		} else if (is_ascii_alphabet_char(c) || c == '_') {
			int start = i;
			while (i < n && _is_ident_char(t[i])) {
				i++;
			}
			simple.type = t.substr(start, i - start);
			if (simple.type == StringName("html")) {
				// The html element is the layout's root panel.
				simple.type = StringName();
				simple.pseudo |= PANORAMA_PSEUDO_ROOT;
			}
			types++;
			any = true;
		}
		while (i < n && (t[i] == '.' || t[i] == '#' || t[i] == ':' || t[i] == '[')) {
			if (t[i] == '[') {
				int close = t.find_char(']', i);
				if (close < 0) {
					r_error = "Unterminated attribute selector in '" + t + "'";
					return false;
				}
				String body = t.substr(i + 1, close - i - 1).strip_edges();
				i = close + 1;
				PanoramaAttributeSelector attr;
				int eq = body.find_char('=');
				if (eq < 0) {
					attr.name = body;
				} else {
					char32_t before = eq > 0 ? body[eq - 1] : 0;
					int name_end = eq;
					if (before == '~' || before == '^' || before == '$' || before == '*' || before == '|') {
						name_end = eq - 1;
						attr.op = before == '~' ? PanoramaAttributeSelector::WORD : (before == '^' ? PanoramaAttributeSelector::PREFIX : (before == '$' ? PanoramaAttributeSelector::SUFFIX : (before == '*' ? PanoramaAttributeSelector::CONTAINS : PanoramaAttributeSelector::EQUALS)));
					} else {
						attr.op = PanoramaAttributeSelector::EQUALS;
					}
					attr.name = body.substr(0, name_end).strip_edges();
					String value = body.substr(eq + 1).strip_edges();
					// A trailing " i" flag (case-insensitive) is dropped.
					if (value.ends_with(" i") || value.ends_with(" s")) {
						value = value.substr(0, value.length() - 2).strip_edges();
					}
					if ((value.begins_with("\"") && value.ends_with("\"") && value.length() >= 2) || (value.begins_with("'") && value.ends_with("'") && value.length() >= 2)) {
						value = value.substr(1, value.length() - 2);
					}
					attr.value = value;
				}
				if (attr.name.is_empty()) {
					r_error = "Empty attribute name in selector '" + t + "'";
					return false;
				}
				simple.attributes.push_back(attr);
				classes++;
				any = true;
				continue;
			}
			char32_t kind = t[i++];
			if (kind == ':' && i < n && t[i] == ':') {
				i++;
			}
			int start = i;
			while (i < n && _is_ident_char(t[i])) {
				i++;
			}
			String name = t.substr(start, i - start);
			if (name.is_empty()) {
				r_error = "Empty name in selector '" + t + "'";
				return false;
			}
			any = true;
			if (kind == '.') {
				simple.classes.push_back(name);
				classes++;
			} else if (kind == '#') {
				simple.id = name;
				ids++;
			} else {
				String p = name.to_lower();
				classes++;
				if (p == "hover") {
					simple.pseudo |= PANORAMA_PSEUDO_HOVER;
				} else if (p == "active") {
					simple.pseudo |= PANORAMA_PSEUDO_ACTIVE;
				} else if (p == "focus" || p == "focus-visible") {
					simple.pseudo |= PANORAMA_PSEUDO_FOCUS;
				} else if (p == "focus-within") {
					simple.pseudo |= PANORAMA_PSEUDO_DESCENDANTFOCUS;
				} else if (p == "first-child") {
					simple.pseudo |= PANORAMA_PSEUDO_FIRST_CHILD;
				} else if (p == "last-child") {
					simple.pseudo |= PANORAMA_PSEUDO_LAST_CHILD;
				} else if (p == "only-child") {
					simple.pseudo |= PANORAMA_PSEUDO_FIRST_CHILD | PANORAMA_PSEUDO_LAST_CHILD;
				} else if (p == "root") {
					simple.pseudo |= PANORAMA_PSEUDO_ROOT;
				} else if (p == "empty") {
					simple.pseudo |= PANORAMA_PSEUDO_EMPTY;
				} else if (p == "link" || p == "visited" || p == "any-link") {
					simple.pseudo |= 0;
				} else if (p == "selected" || p == "checked") {
					simple.pseudo |= PANORAMA_PSEUDO_SELECTED;
				} else if (p == "disabled") {
					simple.pseudo |= PANORAMA_PSEUDO_DISABLED;
				} else if (p == "enabled") {
					simple.pseudo |= PANORAMA_PSEUDO_ENABLED;
				} else if (p == "descendantfocus") {
					simple.pseudo |= PANORAMA_PSEUDO_DESCENDANTFOCUS;
				} else {
					simple.never_matches = true;
					r_error = "Unsupported pseudo-class ':" + name + "' (the rule never matches)";
				}
			}
		}
		if (!any) {
			r_error = "Unexpected character '" + String::chr(c) + "' in selector '" + t + "'";
			return false;
		}
		if (!sel.parts.is_empty()) {
			sel.combinators.push_back(pending_combinator);
		}
		pending_combinator = 0;
		sel.parts.push_back(simple);
		expect_compound = false;
	}
	if (sel.parts.is_empty() || pending_combinator != 0) {
		r_error = "Incomplete selector '" + t + "'";
		return false;
	}
	(void)expect_compound;
	sel.specificity = ids * 10000 + classes * 100 + types;
	r_selector = sel;
	return true;
}

// ---------------------------------------------------------------------------
// Style sheets
// ---------------------------------------------------------------------------

String panorama_resolve_path(const String &p_path, const String &p_base_file) {
	String p = p_path.strip_edges();
	if (p.begins_with("file://{resources}/")) {
		return "res://" + p.substr(String("file://{resources}/").length());
	}
	if (p.begins_with("file://{images}/")) {
		return "res://images/" + p.substr(String("file://{images}/").length());
	}
	if (p.begins_with("res://") || p.begins_with("user://") || p.is_absolute_path()) {
		return p.simplify_path();
	}
	if (p.begins_with("s2r://")) {
		return "res://" + p.substr(6);
	}
	if (p_base_file.is_empty()) {
		return ("res://" + p).simplify_path();
	}
	return p_base_file.get_base_dir().path_join(p).simplify_path();
}

namespace {
struct CSSCursor {
	const String &src;
	int pos = 0;
	int line = 1;
	explicit CSSCursor(const String &p_src) :
			src(p_src) {}
	bool eof() const { return pos >= src.length(); }
	char32_t peek() const { return pos < src.length() ? src[pos] : 0; }
	char32_t next() {
		char32_t c = src[pos++];
		if (c == '\n') {
			line++;
		}
		return c;
	}
	void skip_ws() {
		while (!eof() && (peek() == ' ' || peek() == '\t' || peek() == '\n' || peek() == '\r')) {
			next();
		}
	}
	// Reads until one of the stop characters at nesting depth 0 (stop char is not consumed).
	String read_until(const String &p_stops) {
		String out;
		int depth = 0;
		char32_t quote = 0;
		while (!eof()) {
			char32_t c = peek();
			if (quote) {
				if (c == quote) {
					quote = 0;
				}
			} else if (c == '"' || c == '\'') {
				quote = c;
			} else if (c == '(') {
				depth++;
			} else if (c == ')') {
				depth = MAX(0, depth - 1);
			} else if (depth == 0 && p_stops.find_char(c) >= 0) {
				break;
			}
			out += next();
		}
		return out;
	}
	// Reads a balanced {...} block; the opening brace must be the next char. Returns the inner text.
	String read_block() {
		next(); // '{'
		String out;
		int depth = 1;
		char32_t quote = 0;
		while (!eof()) {
			char32_t c = next();
			if (quote) {
				if (c == quote) {
					quote = 0;
				}
			} else if (c == '"' || c == '\'') {
				quote = c;
			} else if (c == '{') {
				depth++;
			} else if (c == '}') {
				depth--;
				if (depth == 0) {
					return out;
				}
			}
			out += c;
		}
		return out;
	}
};
} // namespace

static String _strip_comments(const String &p_source, const String &p_path, PanoramaDiagnostics &r_diagnostics) {
	String out;
	int n = p_source.length();
	int line = 1;
	for (int i = 0; i < n; i++) {
		char32_t c = p_source[i];
		if (c == '/' && i + 1 < n && p_source[i + 1] == '*') {
			int start_line = line;
			i += 2;
			bool closed = false;
			while (i < n) {
				if (p_source[i] == '*' && i + 1 < n && p_source[i + 1] == '/') {
					i++;
					closed = true;
					break;
				}
				if (p_source[i] == '\n') {
					out += '\n';
					line++;
				}
				i++;
			}
			if (!closed) {
				_diag(&r_diagnostics, p_path, start_line, "Unterminated comment", false);
			}
			out += ' ';
			continue;
		}
		if (c == '\n') {
			line++;
		}
		out += c;
	}
	return out;
}

static void _parse_into(PanoramaStyleSheet *p_sheet, const String &p_source, const String &p_path, int p_depth) {
	String src = _strip_comments(p_source, p_path, p_sheet->diagnostics);
	CSSCursor cur(src);
	while (true) {
		cur.skip_ws();
		if (cur.eof()) {
			break;
		}
		int line = cur.line;
		if (cur.peek() == '@') {
			cur.next();
			String keyword;
			while (!cur.eof() && _is_ident_char(cur.peek())) {
				keyword += cur.next();
			}
			keyword = keyword.to_lower();
			if (keyword == "define") {
				String body = cur.read_until(";");
				if (!cur.eof()) {
					cur.next();
				}
				int colon = body.find_char(':');
				if (colon <= 0) {
					_diag(&p_sheet->diagnostics, p_path, line, "Malformed @define, expected '@define name: value;'", false);
					continue;
				}
				String name = body.substr(0, colon).strip_edges();
				String value = _substitute_defines(body.substr(colon + 1).strip_edges(), &p_sheet->defines);
				p_sheet->defines[name] = value;
			} else if (keyword == "import") {
				String body = cur.read_until(";");
				if (!cur.eof()) {
					cur.next();
				}
				String path = panorama_resolve_path(panorama_css_url(body), p_path);
				if (p_depth > 8) {
					_diag(&p_sheet->diagnostics, p_path, line, "@import nesting is too deep", false);
					continue;
				}
				Error err;
				String text = panorama_read_text(path, &err);
				if (err != OK) {
					_diag(&p_sheet->diagnostics, p_path, line, "Cannot open imported style sheet '" + path + "'", false);
					continue;
				}
				p_sheet->files.push_back(path);
				_parse_into(p_sheet, text, path, p_depth + 1);
			} else if (keyword == "keyframes" || keyword == "-webkit-keyframes") {
				String name = cur.read_until("{").strip_edges();
				if (name.begins_with("'") || name.begins_with("\"")) {
					name = name.substr(1, name.length() - 2);
				}
				if (cur.eof()) {
					_diag(&p_sheet->diagnostics, p_path, line, "Unterminated @keyframes", false);
					break;
				}
				int body_line = cur.line;
				String body = cur.read_block();
				PanoramaKeyframes kf;
				kf.name = name;
				CSSCursor kc(body);
				kc.line = body_line;
				while (true) {
					kc.skip_ws();
					if (kc.eof()) {
						break;
					}
					int fl = kc.line;
					String sel = kc.read_until("{");
					if (kc.eof()) {
						_diag(&p_sheet->diagnostics, p_path, fl, "Malformed keyframe in '" + name + "'", false);
						break;
					}
					int decl_line = kc.line;
					String decls = kc.read_block();
					Vector<PanoramaDeclaration> parsed = PanoramaStyleSheet::parse_declarations(decls, p_path, decl_line, &p_sheet->diagnostics, &p_sheet->defines);
					for (const String &s : panorama_split_values(sel, ',')) {
						String k = s.strip_edges().to_lower();
						float offset;
						if (k == "from") {
							offset = 0;
						} else if (k == "to") {
							offset = 1;
						} else if (!_parse_percent_or_fraction(k, offset)) {
							_diag(&p_sheet->diagnostics, p_path, fl, "Invalid keyframe selector '" + s + "'", false);
							continue;
						}
						PanoramaKeyframe frame;
						frame.offset = CLAMP(offset, 0.0f, 1.0f);
						frame.declarations = parsed;
						int pos = 0;
						while (pos < kf.frames.size() && kf.frames[pos].offset <= frame.offset) {
							pos++;
						}
						kf.frames.insert(pos, frame);
					}
				}
				p_sheet->keyframes[name] = kf;
			} else {
				// Other at-rules: skip a statement or a block. @media, @supports, @layer and friends are
				// ignored silently (a layout has no media queries); anything else is reported.
				(void)cur.read_until(";{");
				if (!cur.eof() && cur.peek() == '{') {
					(void)cur.read_block();
				} else if (!cur.eof()) {
					cur.next();
				}
				if (keyword != "media" && keyword != "supports" && keyword != "layer" && keyword != "container" && keyword != "charset" && keyword != "namespace" && keyword != "page" && keyword != "property") {
					_diag(&p_sheet->diagnostics, p_path, line, "Unsupported at-rule '@" + keyword + "' ignored", true);
				}
			}
			continue;
		}
		String selector_text = cur.read_until("{}");
		if (cur.eof()) {
			_diag(&p_sheet->diagnostics, p_path, line, "Expected '{' after selector '" + selector_text.strip_edges() + "'", false);
			break;
		}
		if (cur.peek() == '}') {
			cur.next();
			_diag(&p_sheet->diagnostics, p_path, line, "Unexpected '}'", false);
			continue;
		}
		int block_line = cur.line;
		int block_start = cur.pos;
		String block = cur.read_block();
		if (cur.pos >= src.length() && (src.is_empty() || src[src.length() - 1] != '}')) {
			_diag(&p_sheet->diagnostics, p_path, line, "Unterminated rule block", false);
		}
		(void)block_start;
		PanoramaRule rule;
		rule.line = line;
		bool ok = true;
		for (const String &s : panorama_split_values(selector_text, ',')) {
			PanoramaSelector sel;
			String err;
			if (!PanoramaStyleSheet::parse_selector(s, sel, err)) {
				_diag(&p_sheet->diagnostics, p_path, line, err, false);
				ok = false;
				continue;
			}
			if (!err.is_empty()) {
				_diag(&p_sheet->diagnostics, p_path, line, err, true);
			}
			rule.selectors.push_back(sel);
		}
		rule.declarations = PanoramaStyleSheet::parse_declarations(block, p_path, block_line, &p_sheet->diagnostics, &p_sheet->defines);
		if (!rule.selectors.is_empty()) {
			p_sheet->rules.push_back(rule);
		}
		(void)ok;
	}
}

Ref<PanoramaStyleSheet> PanoramaStyleSheet::parse(const String &p_source, const String &p_path, int p_depth) {
	Ref<PanoramaStyleSheet> sheet;
	sheet.instantiate();
	sheet->path = p_path;
	sheet->files.push_back(p_path);
	_parse_into(sheet.ptr(), p_source, p_path, p_depth);
	return sheet;
}

Ref<PanoramaStyleSheet> PanoramaStyleSheet::load(const String &p_path) {
	Error err;
	String text = panorama_read_text(p_path, &err);
	if (err != OK) {
		Ref<PanoramaStyleSheet> sheet;
		sheet.instantiate();
		sheet->path = p_path;
		sheet->files.push_back(p_path);
		_diag(&sheet->diagnostics, p_path, 0, "Cannot open style sheet '" + p_path + "'", false);
		return sheet;
	}
	return parse(text, p_path);
}

static Ref<PanoramaStyleSheet> default_sheet;

static const char *default_css = R"CSS(
Label { }
Button, TextButton, ToggleButton, RadioButton, DropDown { }
TextButton { padding: 6px 14px; background-color: #2b303b; border: 1px solid #4b5263; border-radius: 3px; transition: background-color 0.1s linear; }
TextButton:hover { background-color: #3a4150; }
TextButton:active { background-color: #20242c; }
TextButton:focus { border-color: #8ab4f8; }
TextButton:disabled { opacity: 0.5; }
TextButton > Label { horizontal-align: center; vertical-align: center; }
ToggleButton, RadioButton { flow-children: right; }
ToggleButton:disabled, RadioButton:disabled { opacity: 0.5; }
.TickBox { width: 16px; height: 16px; margin-right: 6px; vertical-align: center; border: 1px solid #9aa0aa; background-color: #1d2026; }
RadioButton > .TickBox { border-radius: 50%; }
ToggleButton:selected > .TickBox, RadioButton:selected > .TickBox { background-color: #8ab4f8; }
ToggleButton > Label, RadioButton > Label { vertical-align: center; }
TextEntry { width: 200px; height: 30px; padding: 4px 6px; background-color: #1d2026; border: 1px solid #4b5263; }
TextEntry:focus { border-color: #8ab4f8; }
Slider { width: 200px; height: 24px; }
Slider > .SliderTrack { width: 100%; height: 4px; vertical-align: center; background-color: #4b5263; }
Slider > .SliderTrackProgress { height: 4px; vertical-align: center; background-color: #8ab4f8; }
Slider > .SliderKnob { width: 12px; height: 20px; vertical-align: center; background-color: #dddddd; border-radius: 3px; }
ProgressBar { width: 200px; height: 12px; background-color: #2b303b; }
ProgressBar > .ProgressBarLeft { height: 100%; background-color: #8ab4f8; }
ProgressBar > .ProgressBarRight { height: 100%; }
DropDown { width: 200px; height: 30px; padding: 4px 8px; background-color: #2b303b; border: 1px solid #4b5263; }
DropDown:focus { border-color: #8ab4f8; }
DropDown > Label { vertical-align: center; }
DropDown > .DropDownMenu { flow-children: down; width: 100%; background-color: #20242c; border: 1px solid #4b5263; z-index: 1000; }
DropDown > .DropDownMenu > Label { width: 100%; padding: 4px 8px; }
DropDown > .DropDownMenu > Label:hover { background-color: #3a4150; }
)CSS";

Ref<PanoramaStyleSheet> PanoramaStyleSheet::get_default_stylesheet() {
	if (default_sheet.is_null()) {
		default_sheet = parse(String::utf8(default_css), "<panorama default styles>");
		for (const PanoramaDiagnostic &d : default_sheet->diagnostics) {
			ERR_PRINT("Panorama default stylesheet: " + d.message + " at line " + itos(d.line));
		}
	}
	return default_sheet;
}

static Ref<PanoramaStyleSheet> html_default_sheet;

// User agent styles of HTML layouts. Margins do not collapse, so only bottom margins are set on text blocks.
static const char *html_default_css = R"CSS(
body, div, section, header, footer, nav, main, article, aside, ul, ol, li, form, fieldset, dl, dt, dd, table, thead, tbody, tfoot, tr, td, th, h1, h2, h3, h4, h5, h6, p, blockquote, pre, figure, figcaption, details, summary, address, legend, hr { display: block; }
span, a, label, small, strong, b, em, i, u, s, mark, code, kbd, samp, sub, sup, abbr, cite, q, time, br { display: inline; }
button { display: inline-flex; align-items: center; justify-content: center; }
tr { display: flex; }
td, th { padding: 4px 8px; }
th { font-weight: bold; }
h1 { font-size: 32px; font-weight: bold; margin-bottom: 12px; }
h2 { font-size: 24px; font-weight: bold; margin-bottom: 10px; }
h3 { font-size: 19px; font-weight: bold; margin-bottom: 8px; }
h4 { font-size: 16px; font-weight: bold; margin-bottom: 8px; }
h5 { font-size: 13px; font-weight: bold; margin-bottom: 6px; }
h6 { font-size: 11px; font-weight: bold; margin-bottom: 6px; }
p { margin-bottom: 16px; }
strong, b { font-weight: bold; }
em, i, cite { font-style: italic; }
u { text-decoration: underline; }
s { text-decoration: line-through; }
small { font-size: 13px; }
a { color: #8ab4f8; text-decoration: underline; }
a:hover { color: #c3d9fc; }
hr { height: 1px; margin: 8px 0; background-color: #4b5263; }
progress, meter { width: 200px; height: 12px; }
input[type="range"] { width: 200px; height: 24px; }
input[type="text"], input[type="password"], input[type="number"], input[type="search"], input[type="email"], input[type="url"], input[type="tel"], textarea { width: 200px; height: 30px; }
[hidden] { display: none; }
)CSS";

Ref<PanoramaStyleSheet> PanoramaStyleSheet::get_html_default_stylesheet() {
	if (html_default_sheet.is_null()) {
		html_default_sheet = parse(String::utf8(html_default_css), "<panorama html default styles>");
		for (const PanoramaDiagnostic &d : html_default_sheet->diagnostics) {
			ERR_PRINT("Panorama HTML default stylesheet: " + d.message + " at line " + itos(d.line));
		}
	}
	return html_default_sheet;
}

void PanoramaStyleSheet::free_default_stylesheet() {
	default_sheet.unref();
	html_default_sheet.unref();
}
