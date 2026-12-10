/**************************************************************************/
/* test_script_text_editor.cpp                                            */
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

#include "tests/test_macros.h"

TEST_FORCE_LINK(test_script_text_editor)

#ifdef TOOLS_ENABLED
#include "editor/script/script_text_editor.h"

namespace TestScriptTextEditor {

TEST_CASE("[Editor][ScriptTextEditor] Dropped nodes and resources become C#") {
	CHECK(ScriptTextEditor::csharp_get_node("Label", "Menu/Title") == "GetNode<Label>(\"Menu/Title\")");
	CHECK(ScriptTextEditor::csharp_get_node("Label", "%Title") == "GetNode<Label>(\"%Title\")");
	CHECK(ScriptTextEditor::csharp_node_property("Label", "TitleLabel", "Menu/Title") == "private Label TitleLabel => GetNode<Label>(\"Menu/Title\");");
	CHECK(ScriptTextEditor::csharp_exported_property("PackedScene", "EnemyScene") == "[Export] public PackedScene EnemyScene { get; set; }");
	CHECK(ScriptTextEditor::csharp_load_resource("Texture2D", "res://a.png") == "GD.Load<Texture2D>(\"res://a.png\")");
	CHECK(ScriptTextEditor::csharp_resource_field("Texture2D", "Hero", "res://hero.png") == "private static readonly Texture2D Hero = GD.Load<Texture2D>(\"res://hero.png\");");
}

TEST_CASE("[Editor][ScriptTextEditor] Dropped names follow C# naming and strings are escaped") {
	CHECK(ScriptTextEditor::csharp_member_name("enemy_scene") == "EnemyScene");
	CHECK(ScriptTextEditor::csharp_member_name("Main Camera") == "MainCamera");
	CHECK(ScriptTextEditor::csharp_member_name("2d_sprite").is_valid_unicode_identifier());
	CHECK(ScriptTextEditor::csharp_member_name("name", "Node") == "NameMember");
	CHECK(ScriptTextEditor::csharp_member_name("position", "Node2D") == "PositionMember");
	CHECK(ScriptTextEditor::csharp_member_name("Title", "Node") == "Title");
	CHECK(ScriptTextEditor::csharp_string_literal("res://a\"b\\c") == "\"res://a\\\"b\\\\c\"");
}

} // namespace TestScriptTextEditor
#endif
