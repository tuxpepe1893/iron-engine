/**************************************************************************/
/*  panorama_document.cpp                                                 */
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

// Panorama UI: layout XML parsing.
#include "panorama_view.h"

#include "core/io/file_access.h"
#include "core/io/xml_parser.h"

bool PanoramaXMLNode::has_attribute(const String &p_name) const {
	for (const Pair<String, String> &a : attributes) {
		if (a.first == p_name) {
			return true;
		}
	}
	return false;
}

String PanoramaXMLNode::get_attribute(const String &p_name, const String &p_default) const {
	for (const Pair<String, String> &a : attributes) {
		if (a.first == p_name) {
			return a.second;
		}
	}
	return p_default;
}

static void _doc_diag(PanoramaLayoutDocument *p_doc, int p_line, const String &p_message, bool p_warning) {
	PanoramaDiagnostic d;
	d.file = p_doc->path;
	d.line = p_line;
	d.message = p_message;
	d.warning = p_warning;
	p_doc->diagnostics.push_back(d);
}

// Checks that every start tag has a matching end tag, which XMLParser does not report.
static void _check_tag_balance(PanoramaLayoutDocument *p_doc, const String &p_source) {
	Vector<Pair<String, int>> stack;
	int line = 1;
	int n = p_source.length();
	for (int i = 0; i < n; i++) {
		char32_t c = p_source[i];
		if (c == '\n') {
			line++;
			continue;
		}
		if (c != '<') {
			continue;
		}
		if (p_source.substr(i, 4) == "<!--") {
			int end = p_source.find("-->", i + 4);
			if (end < 0) {
				_doc_diag(p_doc, line, "Unterminated XML comment", false);
				return;
			}
			line += p_source.substr(i, end - i).count("\n");
			i = end + 2;
			continue;
		}
		if (p_source.substr(i, 9) == "<![CDATA[") {
			int end = p_source.find("]]>", i + 9);
			if (end < 0) {
				_doc_diag(p_doc, line, "Unterminated CDATA section", false);
				return;
			}
			line += p_source.substr(i, end - i).count("\n");
			i = end + 2;
			continue;
		}
		if (i + 1 < n && (p_source[i + 1] == '?' || p_source[i + 1] == '!')) {
			int end = p_source.find(">", i);
			if (end < 0) {
				return;
			}
			line += p_source.substr(i, end - i).count("\n");
			i = end;
			continue;
		}
		// Find the end of the tag, honouring quotes.
		int j = i + 1;
		char32_t quote = 0;
		int tag_line = line;
		while (j < n) {
			char32_t d = p_source[j];
			if (d == '\n') {
				line++;
			}
			if (quote) {
				if (d == quote) {
					quote = 0;
				}
			} else if (d == '"' || d == '\'') {
				quote = d;
			} else if (d == '>') {
				break;
			}
			j++;
		}
		if (j >= n) {
			_doc_diag(p_doc, tag_line, "Unterminated tag", false);
			return;
		}
		String tag = p_source.substr(i + 1, j - i - 1).strip_edges();
		i = j;
		if (tag.is_empty()) {
			_doc_diag(p_doc, tag_line, "Empty tag", false);
			continue;
		}
		if (tag.begins_with("/")) {
			String name = tag.substr(1).strip_edges();
			if (stack.is_empty()) {
				_doc_diag(p_doc, tag_line, "Unexpected closing tag </" + name + ">", false);
			} else if (stack[stack.size() - 1].first != name) {
				_doc_diag(p_doc, tag_line, "Mismatched closing tag </" + name + ">, expected </" + stack[stack.size() - 1].first + "> (opened at line " + itos(stack[stack.size() - 1].second) + ")", false);
				// Recover: pop until a match if there is one.
				for (int k = stack.size() - 1; k >= 0; k--) {
					if (stack[k].first == name) {
						stack.resize(k);
						break;
					}
				}
			} else {
				stack.resize(stack.size() - 1);
			}
			continue;
		}
		if (tag.ends_with("/")) {
			continue;
		}
		int sp = 0;
		while (sp < tag.length() && !(tag[sp] == ' ' || tag[sp] == '\t' || tag[sp] == '\n' || tag[sp] == '\r')) {
			sp++;
		}
		stack.push_back(Pair<String, int>(tag.substr(0, sp), tag_line));
	}
	for (const Pair<String, int> &open : stack) {
		_doc_diag(p_doc, open.second, "Element <" + open.first + "> is never closed", false);
	}
}

static bool _read_element(XMLParser &p_parser, PanoramaXMLNode &r_node, PanoramaLayoutDocument *p_doc) {
	r_node.tag = p_parser.get_node_name();
	r_node.line = p_parser.get_current_line() + 1;
	for (int i = 0; i < p_parser.get_attribute_count(); i++) {
		r_node.attributes.push_back(Pair<String, String>(p_parser.get_attribute_name(i), p_parser.get_attribute_value(i)));
	}
	if (p_parser.is_empty()) {
		return true;
	}
	while (p_parser.read() == OK) {
		switch (p_parser.get_node_type()) {
			case XMLParser::NODE_ELEMENT: {
				PanoramaXMLNode child;
				if (!_read_element(p_parser, child, p_doc)) {
					return false;
				}
				r_node.children.push_back(child);
			} break;
			case XMLParser::NODE_ELEMENT_END:
				return true;
			case XMLParser::NODE_TEXT:
			case XMLParser::NODE_CDATA:
				r_node.text += p_parser.get_node_data();
				break;
			default:
				break;
		}
	}
	return true;
}

static const char *known_panel_types[] = {
	"Panel",
	"Label",
	"Image",
	"Button",
	"TextButton",
	"ToggleButton",
	"RadioButton",
	"TextEntry",
	"DropDown",
	"Slider",
	"ProgressBar",
	"Frame",
};

PackedStringArray panorama_get_panel_types() {
	PackedStringArray r;
	for (const char *t : known_panel_types) {
		r.push_back(t);
	}
	return r;
}

static bool _is_known_panel_type(const String &p_tag) {
	for (const char *t : known_panel_types) {
		if (p_tag == t) {
			return true;
		}
	}
	return false;
}

static void _check_panel_tree(PanoramaLayoutDocument *p_doc, const PanoramaXMLNode &p_node) {
	if (!_is_known_panel_type(p_node.tag)) {
		_doc_diag(p_doc, p_node.line, "Unknown panel type <" + p_node.tag + ">, it is created as a Panel", true);
	}
	for (const PanoramaXMLNode &c : p_node.children) {
		_check_panel_tree(p_doc, c);
	}
}

Ref<PanoramaLayoutDocument> PanoramaLayoutDocument::parse(const String &p_source, const String &p_path) {
	if (is_html_path(p_path)) {
		return parse_html(p_source, p_path);
	}
	Ref<PanoramaLayoutDocument> doc;
	doc.instantiate();
	doc->path = p_path;
	_check_tag_balance(doc.ptr(), p_source);

	XMLParser parser;
	CharString utf8 = p_source.utf8();
	Vector<uint8_t> buffer;
	buffer.resize(utf8.length());
	if (utf8.length()) {
		memcpy(buffer.ptrw(), utf8.get_data(), utf8.length());
	}
	if (buffer.is_empty() || parser.open_buffer(buffer) != OK) {
		_doc_diag(doc.ptr(), 1, "Empty layout file", false);
		return doc;
	}
	PanoramaXMLNode top;
	bool found_root = false;
	while (parser.read() == OK) {
		if (parser.get_node_type() == XMLParser::NODE_ELEMENT) {
			if (found_root) {
				_doc_diag(doc.ptr(), parser.get_current_line() + 1, "Content after the <root> element is ignored", true);
				PanoramaXMLNode skip;
				_read_element(parser, skip, doc.ptr());
				continue;
			}
			_read_element(parser, top, doc.ptr());
			found_root = true;
		}
	}
	if (!found_root) {
		_doc_diag(doc.ptr(), 1, "No <root> element found", false);
		return doc;
	}
	if (top.tag != "root") {
		_doc_diag(doc.ptr(), top.line, "The top-level element must be <root>, found <" + top.tag + ">", false);
		return doc;
	}
	for (const PanoramaXMLNode &section : top.children) {
		if (section.tag == "styles") {
			for (const PanoramaXMLNode &inc : section.children) {
				if (inc.tag == "include") {
					if (!inc.has_attribute("src")) {
						_doc_diag(doc.ptr(), inc.line, "<include> needs a src attribute", false);
						continue;
					}
					doc->style_paths.push_back(panorama_resolve_path(inc.get_attribute("src"), p_path));
				} else if (inc.tag == "style") {
					InlineSource s;
					s.source = inc.text;
					s.line = inc.line;
					doc->inline_styles.push_back(s);
				} else {
					_doc_diag(doc.ptr(), inc.line, "Unexpected <" + inc.tag + "> in <styles>", true);
				}
			}
		} else if (section.tag == "scripts") {
			for (const PanoramaXMLNode &inc : section.children) {
				if (inc.tag == "include") {
					if (!inc.has_attribute("src")) {
						_doc_diag(doc.ptr(), inc.line, "<include> needs a src attribute", false);
						continue;
					}
					doc->script_paths.push_back(panorama_resolve_path(inc.get_attribute("src"), p_path));
					ScriptEntry entry;
					entry.path = doc->script_paths[doc->script_paths.size() - 1];
					entry.line = inc.line;
					doc->scripts.push_back(entry);
				} else if (inc.tag == "script") {
					InlineSource s;
					s.source = inc.text;
					s.line = inc.line;
					doc->inline_scripts.push_back(s);
					ScriptEntry entry;
					entry.is_inline = true;
					entry.source = inc.text;
					entry.line = inc.line;
					doc->scripts.push_back(entry);
				} else {
					_doc_diag(doc.ptr(), inc.line, "Unexpected <" + inc.tag + "> in <scripts>", true);
				}
			}
		} else if (section.tag == "script") {
			InlineSource s;
			s.source = section.text;
			s.line = section.line;
			doc->inline_scripts.push_back(s);
			ScriptEntry entry;
			entry.is_inline = true;
			entry.source = section.text;
			entry.line = section.line;
			doc->scripts.push_back(entry);
		} else if (section.tag == "snippets") {
			for (const PanoramaXMLNode &snippet : section.children) {
				if (snippet.tag != "snippet" || !snippet.has_attribute("name")) {
					_doc_diag(doc.ptr(), snippet.line, "<snippets> may only contain <snippet name=\"...\">", false);
					continue;
				}
				PanoramaXMLNode content;
				int panels = 0;
				for (const PanoramaXMLNode &c : snippet.children) {
					if (panels == 0) {
						content = c;
					}
					panels++;
				}
				if (panels != 1) {
					_doc_diag(doc.ptr(), snippet.line, "Snippet '" + snippet.get_attribute("name") + "' must contain exactly one panel", false);
					if (panels == 0) {
						continue;
					}
				}
				_check_panel_tree(doc.ptr(), content);
				doc->snippets[snippet.get_attribute("name")] = content;
			}
		} else {
			if (doc->has_root_panel) {
				_doc_diag(doc.ptr(), section.line, "Only one root panel is allowed; <" + section.tag + "> is ignored", false);
				continue;
			}
			doc->root_panel = section;
			doc->has_root_panel = true;
			_check_panel_tree(doc.ptr(), section);
		}
	}
	if (!doc->has_root_panel) {
		_doc_diag(doc.ptr(), top.line, "The layout has no root panel", false);
	}
	return doc;
}

Ref<PanoramaLayoutDocument> PanoramaLayoutDocument::load(const String &p_path) {
	Error err;
	String text = panorama_read_text(p_path, &err);
	if (err != OK) {
		Ref<PanoramaLayoutDocument> doc;
		doc.instantiate();
		doc->path = p_path;
		_doc_diag(doc.ptr(), 0, "Cannot open layout file '" + p_path + "'", false);
		return doc;
	}
	return parse(text, p_path);
}
