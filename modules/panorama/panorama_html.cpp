/**************************************************************************/
/*  panorama_html.cpp                                                     */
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

// Panorama UI: the HTML dialect. A forgiving HTML parser whose output is mapped onto the panel types of
// XML layouts, so everything downstream (styles, layout, scripts) is shared.
#include "panorama_view.h"

#include "core/templates/hash_set.h"

namespace {

struct HtmlNode {
	String tag; // Lowercase; empty for text.
	bool is_text = false;
	String text;
	Vector<Pair<String, String>> attrs;
	LocalVector<int> children;
	int parent = -1;
	int line = 1;

	bool has_attr(const String &p_name) const {
		for (const Pair<String, String> &a : attrs) {
			if (a.first == p_name) {
				return true;
			}
		}
		return false;
	}
	String attr(const String &p_name, const String &p_default = String()) const {
		for (const Pair<String, String> &a : attrs) {
			if (a.first == p_name) {
				return a.second;
			}
		}
		return p_default;
	}
};

struct HtmlTree {
	LocalVector<HtmlNode> nodes;
	int add(const HtmlNode &p_node, int p_parent) {
		int index = nodes.size();
		nodes.push_back(p_node);
		nodes[index].parent = p_parent;
		if (p_parent >= 0) {
			nodes[p_parent].children.push_back(index);
		}
		return index;
	}
};

bool _is_void_element(const String &p_tag) {
	static const char *voids[] = { "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr", nullptr };
	for (int i = 0; voids[i]; i++) {
		if (p_tag == voids[i]) {
			return true;
		}
	}
	return false;
}

bool _is_raw_text_element(const String &p_tag) {
	return p_tag == "script" || p_tag == "style" || p_tag == "textarea" || p_tag == "title";
}

// Elements that close an open <p>.
bool _closes_paragraph(const String &p_tag) {
	static const char *blocks[] = { "address", "article", "aside", "blockquote", "div", "dl", "fieldset", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hr", "main", "nav", "ol", "p", "pre", "section", "table", "ul", nullptr };
	for (int i = 0; blocks[i]; i++) {
		if (p_tag == blocks[i]) {
			return true;
		}
	}
	return false;
}

bool _is_space(char32_t c) {
	return c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == '\f';
}

String _decode_entities(const String &p_text) {
	if (p_text.find_char('&') < 0) {
		return p_text;
	}
	struct Entity {
		const char *name;
		char32_t value;
	};
	static const Entity entities[] = {
		{ "amp", '&' }, { "lt", '<' }, { "gt", '>' }, { "quot", '"' }, { "apos", '\'' }, { "nbsp", 0xA0 }, { "copy", 0xA9 },
		{ "reg", 0xAE }, { "trade", 0x2122 }, { "hellip", 0x2026 }, { "mdash", 0x2014 }, { "ndash", 0x2013 }, { "lsquo", 0x2018 },
		{ "rsquo", 0x2019 }, { "ldquo", 0x201C }, { "rdquo", 0x201D }, { "bull", 0x2022 }, { "middot", 0xB7 }, { "larr", 0x2190 },
		{ "rarr", 0x2192 }, { "uarr", 0x2191 }, { "darr", 0x2193 }, { "times", 0xD7 }, { "divide", 0xF7 }, { "deg", 0xB0 },
		{ "plusmn", 0xB1 }, { "laquo", 0xAB }, { "raquo", 0xBB }, { "euro", 0x20AC }, { "pound", 0xA3 }, { "yen", 0xA5 },
		{ "cent", 0xA2 }, { "check", 0x2713 }, { "para", 0xB6 }, { "sect", 0xA7 }, { "infin", 0x221E }, { "ne", 0x2260 },
		{ "le", 0x2264 }, { "ge", 0x2265 }, { "star", 0x2606 }, { "hearts", 0x2665 }, { nullptr, 0 }
	};
	String out;
	int n = p_text.length();
	for (int i = 0; i < n; i++) {
		char32_t c = p_text[i];
		if (c != '&') {
			out += c;
			continue;
		}
		int semi = p_text.find_char(';', i);
		if (semi < 0 || semi - i > 12) {
			out += c;
			continue;
		}
		String name = p_text.substr(i + 1, semi - i - 1);
		char32_t value = 0;
		if (name.begins_with("#x") || name.begins_with("#X")) {
			value = name.substr(2).hex_to_int();
		} else if (name.begins_with("#")) {
			value = name.substr(1).to_int();
		} else {
			for (int k = 0; entities[k].name; k++) {
				if (name == entities[k].name) {
					value = entities[k].value;
					break;
				}
			}
		}
		if (value == 0) {
			out += c;
			continue;
		}
		out += value;
		i = semi;
	}
	return out;
}

// Tokenizes and builds the element tree, applying the implied end tags that matter for real-world markup.
void _parse_tree(const String &p_source, HtmlTree &r_tree) {
	HtmlNode root;
	root.tag = "#document";
	int doc = r_tree.add(root, -1);
	LocalVector<int> stack;
	stack.push_back(doc);
	int n = p_source.length();
	int i = 0;
	int line = 1;

	auto current = [&]() { return stack[stack.size() - 1]; };
	auto add_text = [&](const String &p_text, int p_line) {
		if (p_text.is_empty()) {
			return;
		}
		HtmlNode t;
		t.is_text = true;
		t.text = p_text;
		t.line = p_line;
		r_tree.add(t, current());
	};
	auto pop_to = [&](int p_stack_index) {
		stack.resize(p_stack_index);
	};
	auto find_open = [&](const String &p_tag, const char *p_stop_a, const char *p_stop_b) -> int {
		for (int k = int(stack.size()) - 1; k > 0; k--) {
			const String &t = r_tree.nodes[stack[k]].tag;
			if (t == p_tag) {
				return k;
			}
			if ((p_stop_a && t == p_stop_a) || (p_stop_b && t == p_stop_b)) {
				return -1;
			}
		}
		return -1;
	};

	while (i < n) {
		char32_t c = p_source[i];
		if (c != '<') {
			int start = i;
			int start_line = line;
			while (i < n && p_source[i] != '<') {
				if (p_source[i] == '\n') {
					line++;
				}
				i++;
			}
			add_text(_decode_entities(p_source.substr(start, i - start)), start_line);
			continue;
		}
		if (p_source.substr(i, 4) == "<!--") {
			int end = p_source.find("-->", i + 4);
			int stop = end < 0 ? n : end + 3;
			line += p_source.substr(i, stop - i).count("\n");
			i = stop;
			continue;
		}
		if (i + 1 < n && (p_source[i + 1] == '!' || p_source[i + 1] == '?')) {
			int end = p_source.find_char('>', i);
			int stop = end < 0 ? n : end + 1;
			line += p_source.substr(i, stop - i).count("\n");
			i = stop;
			continue;
		}
		if (i + 1 < n && p_source[i + 1] == '/') {
			// End tag.
			int end = p_source.find_char('>', i);
			int stop = end < 0 ? n : end + 1;
			String name = p_source.substr(i + 2, (end < 0 ? n : end) - i - 2).strip_edges().to_lower();
			line += p_source.substr(i, stop - i).count("\n");
			i = stop;
			for (int k = int(stack.size()) - 1; k > 0; k--) {
				if (r_tree.nodes[stack[k]].tag == name) {
					pop_to(k);
					break;
				}
			}
			continue;
		}
		if (i + 1 >= n || !(is_ascii_alphabet_char(p_source[i + 1]))) {
			// A stray '<' is text.
			add_text("<", line);
			i++;
			continue;
		}
		// Start tag.
		int tag_line = line;
		i++;
		int name_start = i;
		while (i < n && !_is_space(p_source[i]) && p_source[i] != '>' && p_source[i] != '/') {
			i++;
		}
		HtmlNode node;
		node.tag = p_source.substr(name_start, i - name_start).to_lower();
		node.line = tag_line;
		bool self_closing = false;
		while (i < n) {
			while (i < n && _is_space(p_source[i])) {
				if (p_source[i] == '\n') {
					line++;
				}
				i++;
			}
			if (i >= n) {
				break;
			}
			if (p_source[i] == '>') {
				i++;
				break;
			}
			if (p_source[i] == '/') {
				self_closing = true;
				i++;
				continue;
			}
			int attr_start = i;
			while (i < n && !_is_space(p_source[i]) && p_source[i] != '=' && p_source[i] != '>' && !(p_source[i] == '/' && i + 1 < n && p_source[i + 1] == '>')) {
				i++;
			}
			String attr_name = p_source.substr(attr_start, i - attr_start).to_lower();
			while (i < n && _is_space(p_source[i])) {
				if (p_source[i] == '\n') {
					line++;
				}
				i++;
			}
			String attr_value;
			if (i < n && p_source[i] == '=') {
				i++;
				while (i < n && _is_space(p_source[i])) {
					if (p_source[i] == '\n') {
						line++;
					}
					i++;
				}
				if (i < n && (p_source[i] == '"' || p_source[i] == '\'')) {
					char32_t quote = p_source[i++];
					int value_start = i;
					while (i < n && p_source[i] != quote) {
						if (p_source[i] == '\n') {
							line++;
						}
						i++;
					}
					attr_value = p_source.substr(value_start, i - value_start);
					if (i < n) {
						i++;
					}
				} else {
					int value_start = i;
					while (i < n && !_is_space(p_source[i]) && p_source[i] != '>') {
						i++;
					}
					attr_value = p_source.substr(value_start, i - value_start);
					// "<a href=x/>" leaves the slash in the value; only a trailing "/>" is dropped.
					if (attr_value.ends_with("/") && i < n && p_source[i] == '>') {
						attr_value = attr_value.substr(0, attr_value.length() - 1);
						self_closing = true;
					}
				}
				attr_value = _decode_entities(attr_value);
			}
			if (!attr_name.is_empty() && !node.has_attr(attr_name)) {
				node.attrs.push_back(Pair<String, String>(attr_name, attr_value));
			}
		}

		// Implied end tags.
		const String &tag = node.tag;
		if (tag == "li") {
			int k = find_open("li", "ul", "ol");
			if (k > 0) {
				pop_to(k);
			}
		} else if (tag == "option" || tag == "optgroup") {
			int k = find_open("option", "select", "datalist");
			if (k > 0) {
				pop_to(k);
			}
		} else if (tag == "td" || tag == "th") {
			int k = find_open("td", "tr", "table");
			if (k < 0) {
				k = find_open("th", "tr", "table");
			}
			if (k > 0) {
				pop_to(k);
			}
		} else if (tag == "tr") {
			int k = find_open("tr", "table", "tbody");
			if (k > 0) {
				pop_to(k);
			}
		} else if (tag == "dt" || tag == "dd") {
			int k = find_open("dt", "dl", nullptr);
			if (k < 0) {
				k = find_open("dd", "dl", nullptr);
			}
			if (k > 0) {
				pop_to(k);
			}
		}
		if (_closes_paragraph(tag) && r_tree.nodes[current()].tag == "p") {
			pop_to(stack.size() - 1);
		}

		int index = r_tree.add(node, current());
		bool is_void = _is_void_element(tag);
		if (is_void || self_closing) {
			continue;
		}
		if (_is_raw_text_element(tag)) {
			// The content runs to the matching end tag and is not parsed.
			int content_start = i;
			int end = i;
			String closing = "</" + tag;
			while (true) {
				end = p_source.findn(closing, end);
				if (end < 0) {
					end = n;
					break;
				}
				int after = end + closing.length();
				if (after >= n || p_source[after] == '>' || _is_space(p_source[after])) {
					break;
				}
				end = after;
			}
			String content = p_source.substr(content_start, end - content_start);
			HtmlNode t;
			t.is_text = true;
			t.text = (tag == "textarea" || tag == "title") ? _decode_entities(content) : content;
			t.line = line;
			r_tree.add(t, index);
			line += content.count("\n");
			int close_end = end < n ? p_source.find_char('>', end) : -1;
			int stop = close_end < 0 ? n : close_end + 1;
			line += p_source.substr(end, stop - end).count("\n");
			i = stop;
			continue;
		}
		stack.push_back(index);
	}
}

// ---------------------------------------------------------------------------
// Mapping onto panel types
// ---------------------------------------------------------------------------

bool _is_inline_text_tag(const String &p_tag) {
	static const char *tags[] = { "span", "a", "b", "i", "u", "s", "em", "strong", "small", "mark", "code", "kbd", "samp", "sub", "sup", "abbr", "cite", "q", "time", "br", "font", "label", "var", "del", "ins", "wbr", nullptr };
	for (int k = 0; tags[k]; k++) {
		if (p_tag == tags[k]) {
			return true;
		}
	}
	return false;
}

// Tags whose content is text by nature (they become a Label even when empty).
bool _is_text_tag(const String &p_tag) {
	static const char *tags[] = { "h1", "h2", "h3", "h4", "h5", "h6", "p", "span", "a", "label", "small", "strong", "em", "b", "i", "u", "s", "mark", "code", "kbd", "samp", "sub", "sup", "abbr", "cite", "q", "time", "legend", "figcaption", "summary", "dt", "dd", "pre", "blockquote", "address", "option", "optgroup", nullptr };
	for (int k = 0; tags[k]; k++) {
		if (p_tag == tags[k]) {
			return true;
		}
	}
	return false;
}

bool _is_dropped_tag(const String &p_tag) {
	return p_tag == "script" || p_tag == "style" || p_tag == "link" || p_tag == "meta" || p_tag == "title" || p_tag == "base" || p_tag == "noscript" || p_tag == "head" || p_tag == "template" || p_tag == "datalist" || p_tag == "param" || p_tag == "source" || p_tag == "track" || p_tag == "wbr";
}

// Whether an inline element carries anything scripts or styles could address (then it needs its own panel).
bool _is_interesting_inline(const HtmlNode &p_node) {
	for (const Pair<String, String> &a : p_node.attrs) {
		if (a.first == "id" || a.first == "class" || a.first == "style" || a.first == "hidden" || a.first.begins_with("on") || a.first.begins_with("data-")) {
			return true;
		}
	}
	return false;
}

struct HtmlConverter {
	const HtmlTree &tree;
	const String &path;
	PanoramaDiagnostics *diagnostics;
	HashSet<String> warned;

	HtmlConverter(const HtmlTree &p_tree, const String &p_path, PanoramaDiagnostics *p_diagnostics) :
			tree(p_tree), path(p_path), diagnostics(p_diagnostics) {}

	void warn(int p_line, const String &p_message) {
		if (!diagnostics || warned.has(p_message)) {
			return;
		}
		warned.insert(p_message);
		PanoramaDiagnostic d;
		d.file = path;
		d.line = p_line;
		d.message = p_message;
		d.warning = true;
		diagnostics->push_back(d);
	}

	// True when every descendant is text or inline text markup.
	bool is_phrasing(int p_index) const {
		for (int c : tree.nodes[p_index].children) {
			const HtmlNode &n = tree.nodes[c];
			if (n.is_text) {
				continue;
			}
			if (!_is_inline_text_tag(n.tag) || !is_phrasing(c)) {
				return false;
			}
		}
		return true;
	}

	// True when the phrasing content has no inline element that needs its own panel.
	bool is_plain_phrasing(int p_index) const {
		for (int c : tree.nodes[p_index].children) {
			const HtmlNode &n = tree.nodes[c];
			if (n.is_text) {
				continue;
			}
			if (n.tag == "br") {
				continue;
			}
			if (_is_interesting_inline(n) || !is_plain_phrasing(c)) {
				return false;
			}
		}
		return true;
	}

	// <br> is a private-use marker outside <pre> so that it survives the whitespace collapse.
	static constexpr char32_t NEWLINE_MARK = 0xE000;

	void collect_text(int p_index, String &r_text, bool p_pre) const {
		for (int c : tree.nodes[p_index].children) {
			const HtmlNode &n = tree.nodes[c];
			if (n.is_text) {
				r_text += n.text;
			} else if (n.tag == "br") {
				r_text += p_pre ? String("\n") : String::chr(NEWLINE_MARK);
			} else if (!_is_dropped_tag(n.tag)) {
				collect_text(c, r_text, p_pre);
			}
		}
	}

	static String collapse(const String &p_text, bool p_pre) {
		if (p_pre) {
			String t = p_text;
			if (t.begins_with("\n")) {
				t = t.substr(1);
			}
			return t.trim_suffix("\n");
		}
		String out;
		bool space = false;
		for (int k = 0; k < p_text.length(); k++) {
			char32_t c = p_text[k];
			if (_is_space(c)) {
				space = true;
				continue;
			}
			if (space && !out.is_empty() && !out.ends_with("\n")) {
				out += ' ';
			}
			space = false;
			out += c;
		}
		return out;
	}

	// The text content of an element: whitespace collapsed, <br> as a line break.
	String text_of(int p_index) const {
		String raw;
		bool pre = tree.nodes[p_index].tag == "pre";
		collect_text(p_index, raw, pre);
		String text = collapse(raw, pre);
		if (!pre) {
			// Spaces around line breaks go away.
			String mark = String::chr(NEWLINE_MARK);
			text = text.replace(" " + mark, mark).replace(mark + " ", mark).replace(mark, "\n");
		}
		return text.strip_edges(true, true);
	}

	static void set_attr(PanoramaXMLNode &r_node, const String &p_name, const String &p_value) {
		for (Pair<String, String> &a : r_node.attributes) {
			if (a.first == p_name) {
				a.second = p_value;
				return;
			}
		}
		r_node.attributes.push_back(Pair<String, String>(p_name, p_value));
	}

	static void append_style(PanoramaXMLNode &r_node, const String &p_declaration) {
		for (Pair<String, String> &a : r_node.attributes) {
			if (a.first == "style") {
				a.second = p_declaration + ";" + a.second;
				return;
			}
		}
		r_node.attributes.push_back(Pair<String, String>("style", p_declaration));
	}

	// Copies the element's attributes onto the panel node, renaming the ones with Panorama meaning.
	void map_attributes(const HtmlNode &p_node, PanoramaXMLNode &r_node, const String &p_type, const String &p_input_type) {
		bool is_slider = p_type == "Slider" || p_type == "ProgressBar";
		bool is_check = p_type == "ToggleButton" || p_type == "RadioButton";
		for (const Pair<String, String> &a : p_node.attrs) {
			const String &name = a.first;
			const String &value = a.second;
			if (name == "hidden") {
				set_attr(r_node, "visible", "false");
			} else if (name == "disabled") {
				set_attr(r_node, "enabled", "false");
			} else if (name == "checked") {
				set_attr(r_node, "checked", "true");
			} else if (name == "name" && p_type == "RadioButton") {
				set_attr(r_node, "group", value);
				set_attr(r_node, "name", value);
			} else if (name == "step" && is_slider) {
				if (value != "any") {
					set_attr(r_node, "increment", value);
				}
			} else if (name == "maxlength") {
				set_attr(r_node, "maxchars", value);
			} else if (name == "onclick") {
				set_attr(r_node, "onactivate", value);
			} else if (name == "oninput" || name == "onchange") {
				if (is_slider) {
					set_attr(r_node, "onvaluechanged", value);
				} else if (p_type == "TextEntry") {
					set_attr(r_node, name == "oninput" ? "ontextentrychange" : "oninputsubmit", value);
				} else if (is_check) {
					set_attr(r_node, "onselect", value);
					set_attr(r_node, "ondeselect", value);
				} else if (p_type == "DropDown") {
					set_attr(r_node, "oninputsubmit", value);
				}
			} else if (name == "value") {
				if (p_type == "TextEntry") {
					set_attr(r_node, "text", value);
				} else if (p_type == "TextButton" && p_node.tag == "input") {
					set_attr(r_node, "text", value);
				}
				set_attr(r_node, "value", value);
			} else if (name == "type" && p_node.tag == "input") {
				set_attr(r_node, "type", p_input_type);
			} else if (name == "width" || name == "height") {
				if (p_node.tag == "img" || p_node.tag == "iframe") {
					String v = value.strip_edges();
					append_style(r_node, name + ":" + (v.is_valid_float() ? v + "px" : v));
				}
				set_attr(r_node, name, value);
			} else if (name == "selected" && p_node.tag == "option") {
				set_attr(r_node, "selected", "true");
			} else {
				set_attr(r_node, name, value);
			}
		}
		if (p_type == "TextEntry" && p_input_type == "password") {
			set_attr(r_node, "textmode", "password");
		}
	}

	PanoramaXMLNode make(const HtmlNode &p_node, const String &p_type) {
		PanoramaXMLNode node;
		node.tag = p_type;
		node.html_tag = p_node.tag;
		node.line = p_node.line;
		return node;
	}

	bool convert(int p_index, PanoramaXMLNode &r_node) {
		const HtmlNode &n = tree.nodes[p_index];
		const String &tag = n.tag;
		if (_is_dropped_tag(tag)) {
			return false;
		}
		if (tag == "br") {
			return false;
		}
		if (tag == "button") {
			if (is_phrasing(p_index)) {
				r_node = make(n, "TextButton");
				map_attributes(n, r_node, "TextButton", String());
				set_attr(r_node, "text", text_of(p_index));
				return true;
			}
			// A button with element children keeps them: a generic clickable Button.
			r_node = make(n, "Button");
			map_attributes(n, r_node, "Button", String());
			convert_children(p_index, r_node);
			return true;
		}
		if (tag == "input") {
			String type = n.attr("type", "text").strip_edges().to_lower();
			String panel_type;
			if (type == "range") {
				panel_type = "Slider";
			} else if (type == "checkbox") {
				panel_type = "ToggleButton";
			} else if (type == "radio") {
				panel_type = "RadioButton";
			} else if (type == "button" || type == "submit" || type == "reset") {
				panel_type = "TextButton";
			} else if (type == "hidden") {
				return false;
			} else {
				if (type != "text" && type != "password" && type != "number" && type != "search" && type != "email" && type != "url" && type != "tel") {
					warn(n.line, "<input type=\"" + type + "\"> is not supported, it is created as a text entry");
				}
				panel_type = "TextEntry";
			}
			r_node = make(n, panel_type);
			map_attributes(n, r_node, panel_type, type);
			if (panel_type == "Slider") {
				if (!n.has_attr("min")) {
					set_attr(r_node, "min", "0");
				}
				if (!n.has_attr("max")) {
					set_attr(r_node, "max", "100");
				}
				if (!n.has_attr("value")) {
					set_attr(r_node, "value", n.has_attr("min") ? n.attr("min") : "0");
				}
				if (!n.has_attr("step")) {
					set_attr(r_node, "increment", "1");
				}
			} else if (panel_type == "TextButton" && !n.has_attr("value")) {
				set_attr(r_node, "text", type == "reset" ? "Reset" : (type == "submit" ? "Submit" : ""));
			}
			return true;
		}
		if (tag == "textarea") {
			r_node = make(n, "TextEntry");
			map_attributes(n, r_node, "TextEntry", "text");
			String content;
			for (int c : n.children) {
				if (tree.nodes[c].is_text) {
					content += tree.nodes[c].text;
				}
			}
			if (content.begins_with("\n")) {
				content = content.substr(1);
			}
			set_attr(r_node, "text", content);
			return true;
		}
		if (tag == "select") {
			r_node = make(n, "DropDown");
			map_attributes(n, r_node, "DropDown", String());
			String selected;
			add_options(p_index, r_node, selected);
			if (!selected.is_empty()) {
				set_attr(r_node, "selected", selected);
			}
			return true;
		}
		if (tag == "img") {
			r_node = make(n, "Image");
			map_attributes(n, r_node, "Image", String());
			return true;
		}
		if (tag == "progress" || tag == "meter") {
			r_node = make(n, "ProgressBar");
			map_attributes(n, r_node, "ProgressBar", String());
			if (!n.has_attr("max")) {
				set_attr(r_node, "max", tag == "progress" ? "1" : "100");
			}
			if (!n.has_attr("min")) {
				set_attr(r_node, "min", "0");
			}
			if (!n.has_attr("value")) {
				set_attr(r_node, "value", "0");
			}
			return true;
		}
		if (tag == "iframe") {
			r_node = make(n, "Frame");
			map_attributes(n, r_node, "Frame", String());
			return true;
		}
		if (tag == "svg" || tag == "canvas" || tag == "video" || tag == "audio" || tag == "object" || tag == "embed") {
			warn(n.line, "<" + tag + "> is not supported, it is created as an empty panel");
			r_node = make(n, "Panel");
			map_attributes(n, r_node, "Panel", String());
			return true;
		}

		bool text_tag = _is_text_tag(tag);
		bool phrasing = is_phrasing(p_index);
		bool has_content = false;
		for (int c : n.children) {
			if (!tree.nodes[c].is_text || !tree.nodes[c].text.strip_edges().is_empty()) {
				has_content = true;
			}
		}
		if (phrasing && (has_content || text_tag) && is_plain_phrasing(p_index)) {
			// Only text: a Label.
			r_node = make(n, "Label");
			map_attributes(n, r_node, "Label", String());
			set_attr(r_node, "text", text_of(p_index));
			if (tag == "a") {
				set_attr(r_node, "hittest", "true");
				set_attr(r_node, "acceptsfocus", "true");
			}
			return true;
		}
		if (tag == "a") {
			r_node = make(n, "Panel");
			map_attributes(n, r_node, "Panel", String());
			set_attr(r_node, "hittest", "true");
			set_attr(r_node, "acceptsfocus", "true");
			convert_children(p_index, r_node);
			add_run_class(r_node, phrasing);
			return true;
		}
		r_node = make(n, "Panel");
		map_attributes(n, r_node, "Panel", String());
		convert_children(p_index, r_node);
		add_run_class(r_node, phrasing && has_content);
		return true;
	}

	// Text with inline elements that scripts address lays out as a row of labels.
	static void add_run_class(PanoramaXMLNode &r_node, bool p_run) {
		if (!p_run) {
			return;
		}
		String classes;
		for (const Pair<String, String> &a : r_node.attributes) {
			if (a.first == "class") {
				classes = a.second;
			}
		}
		set_attr(r_node, "class", classes.is_empty() ? String("html-inline-run") : classes + " html-inline-run");
	}

	void convert_children(int p_index, PanoramaXMLNode &r_node) {
		for (int c : tree.nodes[p_index].children) {
			const HtmlNode &child = tree.nodes[c];
			if (child.is_text) {
				String text = collapse(child.text, tree.nodes[p_index].tag == "pre").strip_edges();
				if (!text.is_empty()) {
					PanoramaXMLNode label;
					label.tag = "Label";
					label.html_tag = "#text";
					label.line = child.line;
					set_attr(label, "text", text);
					r_node.children.push_back(label);
				}
				continue;
			}
			PanoramaXMLNode converted;
			if (convert(c, converted)) {
				r_node.children.push_back(converted);
			}
		}
	}

	void add_options(int p_index, PanoramaXMLNode &r_select, String &r_selected) {
		for (int c : tree.nodes[p_index].children) {
			const HtmlNode &child = tree.nodes[c];
			if (child.is_text) {
				continue;
			}
			if (child.tag == "optgroup") {
				add_options(c, r_select, r_selected);
				continue;
			}
			if (child.tag != "option") {
				continue;
			}
			PanoramaXMLNode option = make(child, "Label");
			String label = text_of(c);
			String value = child.has_attr("value") ? child.attr("value") : label;
			String id = child.attr("id", value);
			set_attr(option, "id", id);
			set_attr(option, "text", label);
			set_attr(option, "value", value);
			for (const Pair<String, String> &a : child.attrs) {
				if (a.first != "id" && a.first != "value" && a.first != "selected") {
					set_attr(option, a.first, a.second);
				}
			}
			if (child.has_attr("disabled")) {
				set_attr(option, "enabled", "false");
			}
			if (child.has_attr("selected")) {
				r_selected = id;
			}
			r_select.children.push_back(option);
		}
	}
};

int _find_child(const HtmlTree &p_tree, int p_parent, const String &p_tag) {
	for (int c : p_tree.nodes[p_parent].children) {
		if (!p_tree.nodes[c].is_text && p_tree.nodes[c].tag == p_tag) {
			return c;
		}
	}
	return -1;
}

String _inner_text(const HtmlTree &p_tree, int p_index) {
	String out;
	for (int c : p_tree.nodes[p_index].children) {
		if (p_tree.nodes[c].is_text) {
			out += p_tree.nodes[c].text;
		}
	}
	return out;
}

bool _is_script_type(const String &p_type) {
	String t = p_type.strip_edges().to_lower();
	return t.is_empty() || t == "text/javascript" || t == "application/javascript" || t == "module" || t == "text/ecmascript" || t == "application/ecmascript";
}

// Style, script and link elements anywhere in the document, in document order.
void _collect_resources(const HtmlTree &p_tree, int p_index, const String &p_path, PanoramaLayoutDocument *r_doc) {
	for (int c : p_tree.nodes[p_index].children) {
		const HtmlNode &n = p_tree.nodes[c];
		if (n.is_text) {
			continue;
		}
		if (n.tag == "link") {
			String rel = n.attr("rel").to_lower();
			if (rel.contains("stylesheet") && n.has_attr("href")) {
				r_doc->style_paths.push_back(panorama_resolve_path(n.attr("href"), p_path));
			}
		} else if (n.tag == "style") {
			PanoramaLayoutDocument::InlineSource s;
			s.source = _inner_text(p_tree, c);
			s.line = n.line;
			r_doc->inline_styles.push_back(s);
		} else if (n.tag == "script") {
			if (!_is_script_type(n.attr("type"))) {
				continue;
			}
			PanoramaLayoutDocument::ScriptEntry entry;
			entry.line = n.line;
			if (n.has_attr("src")) {
				entry.path = panorama_resolve_path(n.attr("src"), p_path);
				r_doc->script_paths.push_back(entry.path);
			} else {
				entry.is_inline = true;
				entry.source = _inner_text(p_tree, c);
				PanoramaLayoutDocument::InlineSource s;
				s.source = entry.source;
				s.line = n.line;
				r_doc->inline_scripts.push_back(s);
			}
			r_doc->scripts.push_back(entry);
		} else {
			_collect_resources(p_tree, c, p_path, r_doc);
		}
	}
}

void _diag(PanoramaDiagnostics &r_diagnostics, const String &p_path, int p_line, const String &p_message, bool p_warning) {
	PanoramaDiagnostic d;
	d.file = p_path;
	d.line = p_line;
	d.message = p_message;
	d.warning = p_warning;
	r_diagnostics.push_back(d);
}

} // namespace

bool PanoramaLayoutDocument::is_html_path(const String &p_path) {
	String ext = p_path.get_extension().to_lower();
	return ext == "html" || ext == "htm";
}

Ref<PanoramaLayoutDocument> PanoramaLayoutDocument::parse_html(const String &p_source, const String &p_path) {
	Ref<PanoramaLayoutDocument> doc;
	doc.instantiate();
	doc->path = p_path;
	doc->is_html = true;
	if (p_source.strip_edges().is_empty()) {
		_diag(doc->diagnostics, p_path, 1, "Empty layout file", false);
		return doc;
	}
	HtmlTree tree;
	_parse_tree(p_source, tree);
	int html = _find_child(tree, 0, "html");
	int container = html >= 0 ? html : 0;
	int body = _find_child(tree, container, "body");
	_collect_resources(tree, 0, p_path, doc.ptr());

	HtmlConverter converter(tree, p_path, &doc->diagnostics);
	PanoramaXMLNode root;
	if (body >= 0) {
		root.tag = "Panel";
		root.html_tag = "body";
		root.line = tree.nodes[body].line;
		converter.map_attributes(tree.nodes[body], root, "Panel", String());
		converter.convert_children(body, root);
	} else {
		// No <body>: everything outside <head> is the page.
		root.tag = "Panel";
		root.html_tag = "body";
		root.line = 1;
		for (int c : tree.nodes[container].children) {
			const HtmlNode &n = tree.nodes[c];
			if (!n.is_text && (n.tag == "head" || n.tag == "html")) {
				continue;
			}
			if (n.is_text) {
				String text = HtmlConverter::collapse(n.text, false).strip_edges();
				if (!text.is_empty()) {
					PanoramaXMLNode label;
					label.tag = "Label";
					label.html_tag = "#text";
					label.line = n.line;
					HtmlConverter::set_attr(label, "text", text);
					root.children.push_back(label);
				}
				continue;
			}
			PanoramaXMLNode converted;
			if (converter.convert(c, converted)) {
				root.children.push_back(converted);
			}
		}
	}
	// <template id="name"> holds a snippet.
	for (uint32_t i = 0; i < tree.nodes.size(); i++) {
		const HtmlNode &n = tree.nodes[i];
		if (!n.is_text && n.tag == "template" && n.has_attr("id")) {
			for (int c : n.children) {
				PanoramaXMLNode converted;
				if (!tree.nodes[c].is_text && converter.convert(c, converted)) {
					doc->snippets[n.attr("id")] = converted;
					break;
				}
			}
		}
	}
	doc->root_panel = root;
	doc->has_root_panel = true;
	return doc;
}

Vector<PanoramaXMLNode> PanoramaLayoutDocument::parse_html_fragment(const String &p_html, const String &p_path, PanoramaDiagnostics *r_diagnostics) {
	HtmlTree tree;
	_parse_tree(p_html, tree);
	HtmlConverter converter(tree, p_path, r_diagnostics);
	PanoramaXMLNode holder;
	converter.convert_children(0, holder);
	return holder.children;
}

PanoramaXMLNode PanoramaLayoutDocument::make_html_element(const String &p_tag, const Vector<Pair<String, String>> &p_attributes) {
	HtmlTree tree;
	HtmlNode root;
	root.tag = "#document";
	tree.add(root, -1);
	HtmlNode element;
	element.tag = p_tag.to_lower();
	element.attrs = p_attributes;
	int index = tree.add(element, 0);
	HtmlConverter converter(tree, String(), nullptr);
	PanoramaXMLNode node;
	if (!converter.convert(index, node)) {
		node.tag = "Panel";
		node.html_tag = element.tag;
	}
	return node;
}
