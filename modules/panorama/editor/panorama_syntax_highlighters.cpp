/**************************************************************************/
/*  panorama_syntax_highlighters.cpp                                      */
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

// Panorama UI: script editor syntax highlighting for layout XML, CSS and JavaScript files.
#include "panorama_syntax_highlighters.h"

#include "../panorama_style.h"
#include "../panorama_view.h"

#include "core/math/color.h"
#include "editor/settings/editor_settings.h"

static Color _setting_color(const char *p_name) {
	return EDITOR_GET(String("text_editor/theme/highlighting/") + p_name);
}

void EditorPanoramaCSSSyntaxHighlighter::_update_cache() {
	highlighter->set_text_edit(text_edit);
	highlighter->clear_keyword_colors();
	highlighter->clear_member_keyword_colors();
	highlighter->clear_color_regions();

	highlighter->set_symbol_color(_setting_color("symbol_color"));
	highlighter->set_number_color(_setting_color("number_color"));
	highlighter->set_function_color(_setting_color("function_color"));
	highlighter->set_member_variable_color(_setting_color("text_color"));

	highlighter->add_color_region("/*", "*/", _setting_color("comment_color"));
	highlighter->add_color_region("\"", "\"", _setting_color("string_color"));
	highlighter->add_color_region("'", "'", _setting_color("string_color"));
	highlighter->add_color_region("@", "", _setting_color("keyword_color"), true);

	// Known property names.
	const Color property_color = _setting_color("member_variable_color");
	int count = 0;
	const PanoramaPropertyInfo *table = panorama_get_property_table(count);
	for (int i = 0; i < count; i++) {
		highlighter->add_keyword_color(table[i].name, property_color);
	}
	// Panel types used as selectors.
	const Color type_color = _setting_color("engine_type_color");
	for (const String &type : panorama_get_panel_types()) {
		highlighter->add_keyword_color(type, type_color);
	}
	const Color keyword_color = _setting_color("keyword_color");
	for (const char *kw : { "none", "auto", "inherit", "fit-children", "fill-parent-flow", "height-percentage", "width-percentage", "down", "right", "up", "left", "center", "middle", "top", "bottom", "solid", "scroll", "clip", "squish", "noclip", "linear", "ease", "ease-in", "ease-out", "ease-in-out", "infinite", "alternate", "bold", "italic", "normal", "from", "to" }) {
		highlighter->add_keyword_color(kw, keyword_color);
	}
}

Ref<EditorSyntaxHighlighter> EditorPanoramaCSSSyntaxHighlighter::_create() const {
	Ref<EditorPanoramaCSSSyntaxHighlighter> h;
	h.instantiate();
	return h;
}

void EditorPanoramaJSSyntaxHighlighter::_update_cache() {
	highlighter->set_text_edit(text_edit);
	highlighter->clear_keyword_colors();
	highlighter->clear_member_keyword_colors();
	highlighter->clear_color_regions();

	highlighter->set_symbol_color(_setting_color("symbol_color"));
	highlighter->set_number_color(_setting_color("number_color"));
	highlighter->set_function_color(_setting_color("function_color"));
	highlighter->set_member_variable_color(_setting_color("member_variable_color"));

	const Color comment_color = _setting_color("comment_color");
	highlighter->add_color_region("//", "", comment_color, true);
	highlighter->add_color_region("/*", "*/", comment_color);
	const Color string_color = _setting_color("string_color");
	highlighter->add_color_region("\"", "\"", string_color);
	highlighter->add_color_region("'", "'", string_color);
	highlighter->add_color_region("`", "`", string_color);

	const Color keyword_color = _setting_color("keyword_color");
	for (const char *kw : { "break", "case", "catch", "class", "const", "continue", "debugger", "default", "delete", "do", "else", "export", "extends", "finally", "for", "function", "if", "import", "in", "instanceof", "let", "new", "return", "super", "switch", "this", "throw", "try", "typeof", "var", "void", "while", "with", "yield", "async", "await", "of", "static", "get", "set" }) {
		highlighter->add_keyword_color(kw, keyword_color);
	}
	const Color control_color = _setting_color("control_flow_keyword_color");
	for (const char *kw : { "true", "false", "null", "undefined", "NaN", "Infinity" }) {
		highlighter->add_keyword_color(kw, control_color);
	}
	const Color type_color = _setting_color("engine_type_color");
	for (const char *kw : { "$", "GameEvents", "Iron", "Panel", "Math", "JSON", "Object", "Array", "String", "Number", "Boolean", "Promise", "Map", "Set", "Date", "Error" }) {
		highlighter->add_keyword_color(kw, type_color);
	}
}

Ref<EditorSyntaxHighlighter> EditorPanoramaJSSyntaxHighlighter::_create() const {
	Ref<EditorPanoramaJSSyntaxHighlighter> h;
	h.instantiate();
	return h;
}

void EditorPanoramaXMLSyntaxHighlighter::_update_cache() {
	highlighter->set_text_edit(text_edit);
	highlighter->clear_keyword_colors();
	highlighter->clear_member_keyword_colors();
	highlighter->clear_color_regions();

	highlighter->set_symbol_color(_setting_color("symbol_color"));
	highlighter->set_number_color(_setting_color("text_color"));
	highlighter->set_function_color(_setting_color("text_color"));
	highlighter->set_member_variable_color(_setting_color("member_variable_color"));

	highlighter->add_color_region("<!--", "-->", _setting_color("comment_color"));
	highlighter->add_color_region("<![CDATA[", "]]>", _setting_color("text_color"));
	highlighter->add_color_region("\"", "\"", _setting_color("string_color"));
	highlighter->add_color_region("'", "'", _setting_color("string_color"));

	const Color type_color = _setting_color("engine_type_color");
	for (const String &type : panorama_get_panel_types()) {
		highlighter->add_keyword_color(type, type_color);
	}
	const Color keyword_color = _setting_color("keyword_color");
	for (const char *kw : { "root", "styles", "scripts", "include", "snippets", "snippet", "style", "script" }) {
		highlighter->add_keyword_color(kw, keyword_color);
	}
	// HTML layouts: the elements Panorama maps to panels.
	for (const char *kw : { "html", "head", "body", "link", "meta", "title", "div", "section", "header", "footer", "nav", "main", "article", "aside", "ul", "ol", "li", "form", "h1", "h2", "h3", "h4", "h5", "h6", "p", "span", "label", "small", "strong", "em", "a", "button", "input", "select", "option", "img", "progress", "br", "template", "iframe", "textarea" }) {
		highlighter->add_keyword_color(kw, keyword_color);
	}
}

Ref<EditorSyntaxHighlighter> EditorPanoramaXMLSyntaxHighlighter::_create() const {
	Ref<EditorPanoramaXMLSyntaxHighlighter> h;
	h.instantiate();
	return h;
}
