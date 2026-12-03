/**************************************************************************/
/*  panorama_syntax_highlighters.h                                        */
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

// Panorama UI: script editor syntax highlighting for layout XML, CSS and JavaScript files.

#include "core/object/ref_counted.h"
#include "core/string/ustring.h"
#include "core/variant/dictionary.h"
#include "editor/script/syntax_highlighters.h"
#include "scene/resources/syntax_highlighter.h"

class EditorPanoramaCSSSyntaxHighlighter : public EditorSyntaxHighlighter {
	GDCLASS(EditorPanoramaCSSSyntaxHighlighter, EditorSyntaxHighlighter)

	Ref<CodeHighlighter> highlighter;

public:
	virtual void _update_cache() override;
	virtual Dictionary _get_line_syntax_highlighting_impl(int p_line) override { return highlighter->get_line_syntax_highlighting(p_line); }
	virtual PackedStringArray _get_supported_languages() const override { return PackedStringArray{ "css" }; }
	virtual String _get_name() const override { return "CSS"; }
	virtual Ref<EditorSyntaxHighlighter> _create() const override;

	EditorPanoramaCSSSyntaxHighlighter() { highlighter.instantiate(); }
};

class EditorPanoramaJSSyntaxHighlighter : public EditorSyntaxHighlighter {
	GDCLASS(EditorPanoramaJSSyntaxHighlighter, EditorSyntaxHighlighter)

	Ref<CodeHighlighter> highlighter;

public:
	virtual void _update_cache() override;
	virtual Dictionary _get_line_syntax_highlighting_impl(int p_line) override { return highlighter->get_line_syntax_highlighting(p_line); }
	virtual PackedStringArray _get_supported_languages() const override { return PackedStringArray{ "js", "mjs" }; }
	virtual String _get_name() const override { return "JavaScript"; }
	virtual Ref<EditorSyntaxHighlighter> _create() const override;

	EditorPanoramaJSSyntaxHighlighter() { highlighter.instantiate(); }
};

class EditorPanoramaXMLSyntaxHighlighter : public EditorSyntaxHighlighter {
	GDCLASS(EditorPanoramaXMLSyntaxHighlighter, EditorSyntaxHighlighter)

	Ref<CodeHighlighter> highlighter;

public:
	virtual void _update_cache() override;
	virtual Dictionary _get_line_syntax_highlighting_impl(int p_line) override { return highlighter->get_line_syntax_highlighting(p_line); }
	virtual PackedStringArray _get_supported_languages() const override { return PackedStringArray{ "xml", "html", "htm" }; }
	virtual String _get_name() const override { return "XML/HTML (Panorama)"; }
	virtual Ref<EditorSyntaxHighlighter> _create() const override;

	EditorPanoramaXMLSyntaxHighlighter() { highlighter.instantiate(); }
};
