/**************************************************************************/
/*  test_panorama.h                                                       */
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

// Panorama UI module tests: XML, CSS, cascade, layout, JavaScript, events, handles and input.

#include "../panorama_game_menu.h"
#include "../panorama_menu_settings.h"
#include "../panorama_panel.h"
#include "../panorama_script.h"
#include "../panorama_server.h"
#include "../panorama_style.h"
#include "../panorama_view.h"

#include "core/config/engine.h"
#include "core/input/input_event.h"
#include "core/input/input_map.h"
#include "core/io/config_file.h"
#include "core/io/dir_access.h"
#include "core/io/file_access.h"
#include "core/os/os.h"
#include "core/os/keyboard.h"
#include "scene/main/scene_tree.h"
#include "scene/main/window.h"
#include "scene/resources/font.h"
#include "scene/resources/theme.h"
#include "scene/theme/theme_db.h"
#include "servers/audio/audio_server.h"
#include "tests/signal_watcher.h"
#include "tests/test_macros.h"
#include "tests/test_utils.h"

namespace TestPanorama {

static String _write_file(const String &p_name, const String &p_text) {
	String path = TestUtils::get_temp_path("panorama_tests").path_join(p_name);
	DirAccess::make_dir_recursive_absolute(path.get_base_dir());
	Ref<FileAccess> f = FileAccess::open(path, FileAccess::WRITE);
	if (f.is_valid()) {
		f->store_string(p_text);
	}
	return path;
}

static PanoramaView *_make_view(const String &p_layout, const Vector2i &p_size = Vector2i(800, 600)) {
	PanoramaView *view = memnew(PanoramaView);
	view->set_hot_reload(false);
	SceneTree::get_singleton()->get_root()->add_child(view);
	view->load_layout(p_layout);
	view->update_layout(p_size);
	return view;
}

static void _free_view(PanoramaView *p_view) {
	SceneTree::get_singleton()->get_root()->remove_child(p_view);
	memdelete(p_view);
}

static Rect2 _rect(PanoramaView *p_view, const String &p_id) {
	Ref<PanoramaPanel> p = p_view->find_panel(p_id);
	return p.is_valid() ? p->get_rect() : Rect2(-1, -1, -1, -1);
}

static String _style(PanoramaView *p_view, const String &p_id, const String &p_property) {
	Ref<PanoramaPanel> p = p_view->find_panel(p_id);
	return p.is_valid() ? String(p->get_computed_style()[p_property]) : String();
}

TEST_CASE("[Panorama] XML layout parsing") {
	Ref<PanoramaLayoutDocument> doc = PanoramaLayoutDocument::parse(R"P(<root>
	<styles>
		<include src="file://{resources}/styles/main.css" />
		<include src="local.css" />
	</styles>
	<scripts>
		<include src="hud.js" />
	</scripts>
	<snippets>
		<snippet name="Row"><Panel class="Row"><Label text="row" /></Panel></snippet>
	</snippets>
	<Panel id="Root" class="a b">
		<Label id="Title" text="#title_token" />
		<TextButton id="Ok" text="OK" onactivate="Ok()" />
	</Panel>
</root>)P",
			"res://ui/hud.xml");
	CHECK(doc->has_root_panel);
	CHECK(doc->diagnostics.is_empty());
	REQUIRE(doc->style_paths.size() == 2);
	CHECK(doc->style_paths[0] == "res://styles/main.css");
	CHECK(doc->style_paths[1] == "res://ui/local.css");
	REQUIRE(doc->script_paths.size() == 1);
	CHECK(doc->script_paths[0] == "res://ui/hud.js");
	CHECK(doc->snippets.has("Row"));
	CHECK(doc->root_panel.tag == "Panel");
	CHECK(doc->root_panel.get_attribute("id") == "Root");
	REQUIRE(doc->root_panel.children.size() == 2);
	CHECK(doc->root_panel.children[1].get_attribute("onactivate") == "Ok()");

	SUBCASE("Mismatched tags are reported with a line number") {
		Ref<PanoramaLayoutDocument> bad = PanoramaLayoutDocument::parse("<root>\n<Panel>\n<Label>\n</Panel>\n</root>\n", "res://bad.xml");
		bool found = false;
		for (const PanoramaDiagnostic &d : bad->diagnostics) {
			if (!d.warning && d.line > 0) {
				found = true;
			}
		}
		CHECK(found);
	}
	SUBCASE("Exactly one root panel") {
		Ref<PanoramaLayoutDocument> two = PanoramaLayoutDocument::parse("<root><Panel/><Panel/></root>", "res://two.xml");
		bool error = false;
		for (const PanoramaDiagnostic &d : two->diagnostics) {
			error = error || !d.warning;
		}
		CHECK(error);
	}
	SUBCASE("Unknown panel types are a warning") {
		Ref<PanoramaLayoutDocument> unk = PanoramaLayoutDocument::parse("<root><Panel><Gizmo/></Panel></root>", "res://unk.xml");
		REQUIRE(unk->diagnostics.size() == 1);
		CHECK(unk->diagnostics[0].warning);
	}
}

TEST_CASE("[Panorama] CSS parsing, specificity, @define and @keyframes") {
	Ref<PanoramaStyleSheet> sheet = PanoramaStyleSheet::parse(R"P(@define accent: #ff0000;
/* comment { not a rule } */
.a { color: accent; }
#b .a { width: 10px; }
Panel > Label.c:hover { opacity: 0.5; }
@keyframes 'pulse' {
	from { opacity: 0; }
	50% { opacity: 0.25; }
	to { opacity: 1; }
}
.d { bogus-property: 3; }
)P",
			"res://test.css");
	REQUIRE(sheet->rules.size() == 4);
	CHECK(sheet->rules[0].selectors[0].specificity == 100);
	CHECK(sheet->rules[0].declarations[0].value == "#ff0000");
	CHECK(sheet->rules[1].selectors[0].specificity == 10100);
	CHECK(sheet->rules[2].selectors[0].specificity == 202);
	CHECK(sheet->rules[2].selectors[0].combinators[0] == 1);
	REQUIRE(sheet->keyframes.has("pulse"));
	CHECK(sheet->keyframes["pulse"].frames.size() == 3);
	REQUIRE(sheet->diagnostics.size() == 1);
	CHECK(sheet->diagnostics[0].line == 11);

	SUBCASE("Shorthands expand to longhands") {
		Vector<PanoramaDeclaration> decls = PanoramaStyleSheet::parse_declarations("margin: 1px 2px; border: 2px solid #fff;", "res://x.css", 1, nullptr);
		HashMap<String, String> map;
		for (const PanoramaDeclaration &d : decls) {
			map[d.property] = d.value;
		}
		CHECK(map["margin-top"] == "1px");
		CHECK(map["margin-right"] == "2px");
		CHECK(map["margin-bottom"] == "1px");
		CHECK(map["margin-left"] == "2px");
		CHECK(map.has("border-top-width"));
		CHECK(map.has("border-left-color"));
	}
	SUBCASE("Invalid selectors are rejected") {
		PanoramaSelector sel;
		String err;
		CHECK_FALSE(PanoramaStyleSheet::parse_selector("Panel >", sel, err));
		CHECK_FALSE(err.is_empty());
		CHECK(PanoramaStyleSheet::parse_selector("#a .b > Label:focus", sel, err));
	}
	SUBCASE("Colors, lengths and gradients") {
		Color c;
		CHECK(panorama_parse_color("#11223380", c));
		CHECK(c.is_equal_approx(Color::from_rgba8(0x11, 0x22, 0x33, 0x80)));
		CHECK(panorama_parse_color("rgba(255, 0, 0, 0.5)", c));
		CHECK(c.is_equal_approx(Color(1, 0, 0, 0.5)));
		PanoramaLength l;
		CHECK(panorama_parse_length("fill-parent-flow(2)", l));
		CHECK(l.type == PanoramaLength::FILL_PARENT_FLOW);
		CHECK(l.value == doctest::Approx(2));
		PanoramaGradient g;
		CHECK(panorama_parse_gradient("gradient(linear, 0% 0%, 0% 100%, from(#000), to(#fff))", g));
		CHECK(g.valid);
	}
}

TEST_CASE("[SceneTree][Panorama] Cascade, inheritance and pseudo-classes") {
	(void)_write_file("cascade/cascade.css", R"P(
@define fg: #00ff00;
Label { color: #ffffff; font-size: 20px; }
.Big Label { font-size: 30px; }
#Special { color: fg; }
Label.Warn { color: #ff0000; }
#Root { color: #0000ff; }
TextButton:hover Label { color: #123456; }
)P");
	String xml = _write_file("cascade/cascade.xml", R"P(<root>
	<styles><include src="cascade.css" /></styles>
	<Panel id="Root">
		<Panel id="Box" class="Big">
			<Label id="A" text="a" />
			<Label id="Special" class="Warn" text="b" />
		</Panel>
		<Panel id="Inherit" style="font-size: 12px;"><Panel id="Child" /></Panel>
	</Panel>
</root>)P");
	PanoramaView *view = _make_view(xml);
	CHECK(view->get_errors().is_empty());
	CHECK(_style(view, "A", "color") == "#ffffffff");
	CHECK(_style(view, "A", "font-size") == "30px");
	// #id (10000) beats .class + type (101).
	CHECK(_style(view, "Special", "color") == "#00ff00ff");
	// Text properties inherit; the inline style wins over sheets.
	CHECK(_style(view, "Child", "color") == "#0000ffff");
	CHECK(_style(view, "Child", "font-size") == "12px");

	Ref<PanoramaPanel> a = view->find_panel("A");
	a->add_class("Warn");
	CHECK(_style(view, "A", "color") == "#ff0000ff");
	a->set_style("color", "#ababab");
	CHECK(_style(view, "A", "color") == "#abababff");
	a->set_style("color", "");
	CHECK(_style(view, "A", "color") == "#ff0000ff");
	_free_view(view);
}

TEST_CASE("[SceneTree][Panorama] Layout: flow-children and sizing units") {
	(void)_write_file("layout/layout.css", R"P(
#Root { flow-children: down; }
#A { width: 200px; height: 50px; }
#B { width: 50%; height: 10%; margin-top: 10px; }
#Row { width: 100%; height: 100px; flow-children: right; }
#R1 { width: fill-parent-flow(1); height: 100%; }
#R2 { width: fill-parent-flow(3); height: 100%; }
#Square { width: 40px; height: width-percentage(50%); }
#Fit { flow-children: right; padding: 5px; }
#Fit Panel { width: 30px; height: 20px; }
#Free { width: 300px; height: 200px; }
#Abs { x: 100px; y: 50px; width: 10px; height: 10px; }
#Centered { width: 100px; height: 100px; horizontal-align: center; vertical-align: center; }
#Up { width: 100px; height: 100px; flow-children: up; }
#Up Panel { width: 10px; height: 10px; }
#Wrap { width: 100px; flow-children: right-wrap; }
#Wrap Panel { width: 40px; height: 10px; }
)P");
	String xml = _write_file("layout/layout.xml", R"P(<root>
	<styles><include src="layout.css" /></styles>
	<Panel id="Root">
		<Panel id="A" />
		<Panel id="B" />
		<Panel id="Row"><Panel id="R1" /><Panel id="R2" /></Panel>
		<Panel id="Square" />
		<Panel id="Fit"><Panel /><Panel /><Panel /></Panel>
		<Panel id="Free"><Panel id="Abs" /><Panel id="Centered" /></Panel>
		<Panel id="Up"><Panel id="U1" /><Panel id="U2" /></Panel>
		<Panel id="Wrap"><Panel id="W1" /><Panel id="W2" /><Panel id="W3" /></Panel>
	</Panel>
</root>)P");
	PanoramaView *view = _make_view(xml, Vector2i(800, 600));
	CHECK(view->get_errors().is_empty());
	CHECK(_rect(view, "Root") == Rect2(0, 0, 800, 600));
	CHECK(_rect(view, "A") == Rect2(0, 0, 200, 50));
	CHECK(_rect(view, "B") == Rect2(0, 60, 400, 60));
	CHECK(_rect(view, "Row") == Rect2(0, 120, 800, 100));
	CHECK(_rect(view, "R1") == Rect2(0, 120, 200, 100));
	CHECK(_rect(view, "R2") == Rect2(200, 120, 600, 100));
	CHECK(_rect(view, "Square") == Rect2(0, 220, 40, 20));
	// fit-children: three 30px children plus 5px padding on each side.
	CHECK(_rect(view, "Fit") == Rect2(0, 240, 100, 30));
	Rect2 free = _rect(view, "Free");
	CHECK(free == Rect2(0, 270, 300, 200));
	CHECK(_rect(view, "Abs") == Rect2(100, 270 + 50, 10, 10));
	CHECK(_rect(view, "Centered") == Rect2(100, 270 + 50, 100, 100));
	Rect2 up = _rect(view, "Up");
	CHECK(_rect(view, "U1").position.y == doctest::Approx(up.position.y + 90));
	CHECK(_rect(view, "U2").position.y == doctest::Approx(up.position.y + 80));
	Rect2 wrap = _rect(view, "Wrap");
	CHECK(wrap.size.y == doctest::Approx(20));
	CHECK(_rect(view, "W3").position == Vector2(wrap.position.x, wrap.position.y + 10));

	SUBCASE("design_size scales the layout") {
		view->set_design_size(Vector2i(400, 300));
		view->update_layout(Vector2i(800, 600));
		CHECK(_rect(view, "A").size == Vector2(400, 100));
	}
	SUBCASE("dump_tree reports rects and styles") {
		Dictionary tree = view->dump_tree(true);
		CHECK(String(tree["id"]) == "Root");
		CHECK(String(tree["type"]) == "Panel");
		CHECK(Array(tree["children"]).size() == 8);
		CHECK(Dictionary(tree["style"]).has("flow-children"));
		Dictionary first = Array(tree["children"])[0];
		Dictionary rect = first["rect"];
		CHECK(float(rect["w"]) == doctest::Approx(200));
	}
	SUBCASE("dump_tree reports a hidden view as not visible") {
		// The view is a CanvasLayer: hiding it hides every panel, so dump_tree has to say so.
		CHECK(bool(view->dump_tree()["visible"]));
		view->hide();
		CHECK(!bool(view->dump_tree()["visible"]));
		CHECK(!bool(Dictionary(Array(view->dump_tree()["children"])[0])["visible"]));
		view->show();
		CHECK(bool(view->dump_tree()["visible"]));
	}
	_free_view(view);
}

TEST_CASE("[SceneTree][Panorama] JavaScript API, events and the Iron bridge") {
	(void)_write_file("js/test.js", R"P(var count = 0;
function OnGo() {
	count++;
	$('#Status').text = 'clicked ' + count;
	GameEvents.SendCustomGameEventToServer('clicked', { count: count });
}
GameEvents.Subscribe('set_status', function (data) { $('#Status').text = data.text; });
$.GetContextPanel().AddClass('Ready');
$.RegisterEventHandler('Custom', $('#Root'), function (arg) { $('#Status').text = 'custom ' + arg; return true; });
)P");
	String xml = _write_file("js/test.xml", R"P(<root>
	<scripts><include src="test.js" /></scripts>
	<Panel id="Root">
		<TextButton id="Go" text="Go" onactivate="OnGo()" />
		<Label id="Status" text="idle" />
		<Panel id="Holder" />
	</Panel>
</root>)P");
	PanoramaView *view = _make_view(xml);
	CHECK(view->get_errors().is_empty());
	CHECK(view->get_root_panel()->has_class("Ready"));

	SIGNAL_WATCH(view, "js_event");
	CHECK(view->simulate_click("Go"));
	CHECK(view->find_panel("Status")->get_text() == "clicked 1");
	Dictionary payload;
	payload["count"] = 1;
	Array emitted_args;
	emitted_args.push_back("clicked");
	emitted_args.push_back(payload);
	Array emissions;
	emissions.push_back(emitted_args);
	SIGNAL_CHECK("js_event", emissions);
	SIGNAL_UNWATCH(view, "js_event");
	CHECK(int(view->run_script("count")) == 1);

	Dictionary data;
	data["text"] = "from game";
	view->send_event("set_status", data);
	CHECK(view->find_panel("Status")->get_text() == "from game");

	Array custom_args;
	custom_args.push_back("x");
	view->dispatch_event("Custom", "Go", custom_args);
	CHECK(view->find_panel("Status")->get_text() == "custom x");

	Array style_args;
	style_args.push_back("Lit");
	view->dispatch_event("AddStyle", "Holder", style_args);
	CHECK(view->find_panel("Holder")->has_class("Lit"));

	CHECK(int(view->run_script("1 + 2")) == 3);
	CHECK(String(view->run_script("$('#Go').paneltype")) == "TextButton");
	CHECK(String(view->run_script("Iron.node('.').get('name')")) == String(view->get_name()));
	CHECK(int(view->run_script("Iron.singleton('PanoramaServer').call('get_views').length")) >= 1);

	view->run_script("var p = $.CreatePanel('Label', $('#Holder'), 'Dyn', { text: 'made', class: 'Made' }); p.style.width = '33px';");
	Ref<PanoramaPanel> dyn = view->find_panel("Dyn");
	REQUIRE(dyn.is_valid());
	CHECK(dyn->has_class("Made"));
	CHECK(dyn->get_text() == "made");
	CHECK(dyn->get_rect().size.x == doctest::Approx(33));

	SUBCASE("Script errors are reported with file and line, and never crash") {
		view->clear_errors();
		SIGNAL_WATCH(view, "script_error");
		ERR_PRINT_OFF;
		Variant r = view->run_script("\n\nundefinedFunction();");
		ERR_PRINT_ON;
		CHECK(r.get_type() == Variant::NIL);
		Array errors = view->get_errors();
		REQUIRE(errors.size() == 1);
		Dictionary e = errors[0];
		CHECK(String(e["message"]).contains("undefinedFunction"));
		CHECK(int(e["line"]) == 3);
		Array error_args;
		error_args.push_back("ReferenceError: undefinedFunction is not defined");
		error_args.push_back("<run_script>");
		error_args.push_back(3);
		Array error_emissions;
		error_emissions.push_back(error_args);
		SIGNAL_CHECK("script_error", error_emissions);
		SIGNAL_UNWATCH(view, "script_error");
		// Using a deleted panel throws a JS error instead of crashing.
		ERR_PRINT_OFF;
		view->run_script("var gone = $('#Dyn'); gone.DeleteAsync(0);");
		SceneTree::get_singleton()->process(0.1);
		CHECK_FALSE(bool(view->run_script("gone.IsValid()")));
		view->run_script("gone.AddClass('x')");
		ERR_PRINT_ON;
		CHECK(view->get_errors().size() == 2);
	}
	SUBCASE("$.Schedule runs on a later frame") {
		view->run_script("$.Schedule(0.0, function () { $('#Status').text = 'scheduled'; });");
		CHECK(view->find_panel("Status")->get_text() != "scheduled");
		SceneTree::get_singleton()->process(0.1);
		CHECK(view->find_panel("Status")->get_text() == "scheduled");
	}
	_free_view(view);
}

TEST_CASE("[SceneTree][Panorama] Syntax errors in included scripts carry file and line") {
	(void)_write_file("jserr/bad.js", "var ok = 1;\nvar broken = ;\nvar after = 2;\n");
	String xml = _write_file("jserr/bad.xml", "<root><scripts><include src=\"bad.js\" /></scripts><Panel id=\"Root\" /></root>");
	ERR_PRINT_OFF;
	PanoramaView *view = _make_view(xml);
	ERR_PRINT_ON;
	Array errors = view->get_errors();
	REQUIRE(errors.size() >= 1);
	Dictionary e = errors[0];
	CHECK(String(e["file"]).ends_with("bad.js"));
	CHECK(int(e["line"]) == 2);
	CHECK(view->get_root_panel().is_valid());
	_free_view(view);

	Dictionary result = PanoramaServer::get_singleton()->validate_layout(xml);
	CHECK_FALSE(bool(result["ok"]));
	Array verrors = result["errors"];
	REQUIRE(verrors.size() >= 1);
	CHECK(int(Dictionary(verrors[0])["line"]) == 2);
}

TEST_CASE("[SceneTree][Panorama] Panel handles stay safe after deletion") {
	String xml = _write_file("handles/handles.xml", "<root><Panel id=\"Root\"><Label id=\"L\" text=\"x\" /><Panel id=\"P\"><Label id=\"Inner\" /></Panel></Panel></root>");
	PanoramaView *view = _make_view(xml);
	Ref<PanoramaPanel> l = view->find_panel("L");
	Ref<PanoramaPanel> inner = view->find_panel("Inner");
	REQUIRE(l.is_valid());
	CHECK(l->is_valid());
	CHECK(l->get_parent()->get_id() == "Root");
	CHECK(view->get_root_panel()->get_children().size() == 2);
	l->delete_panel();
	CHECK_FALSE(l->is_valid());
	ERR_PRINT_OFF;
	CHECK(l->get_text() == String());
	l->add_class("nothing");
	ERR_PRINT_ON;
	CHECK(view->find_panel("L").is_null());
	Ref<PanoramaPanel> made = view->find_panel("P")->create_child("Label", "Made");
	CHECK(made->get_panel_type() == "Label");
	CHECK(view->query("#P Label").size() == 2);
	view->unload();
	CHECK_FALSE(inner->is_valid());
	CHECK_FALSE(made->is_valid());
	_free_view(view);
	// The view is gone: handles report invalid rather than crashing.
	CHECK_FALSE(inner->is_valid());
}

TEST_CASE("[SceneTree][Panorama] Widgets and input routing") {
	(void)_write_file("input/input.css", R"P(
#Root { flow-children: down; }
TextButton, ToggleButton, RadioButton, TextEntry, Slider { width: 200px; height: 30px; }
)P");
	String xml = _write_file("input/input.xml", R"P(<root>
	<styles><include src="input.css" /></styles>
	<Panel id="Root">
		<TextButton id="Btn" text="Press" tabindex="1" onactivate="$('#Out').text = 'pressed';" />
		<ToggleButton id="Toggle" text="Toggle" tabindex="2" />
		<RadioButton id="R1" group="g" text="One" selected="true" />
		<RadioButton id="R2" group="g" text="Two" />
		<TextEntry id="Entry" tabindex="3" ontextentrychange="$('#Out').text = 'changed';" />
		<Slider id="Slide" min="0" max="10" value="5" />
		<Label id="Out" text="none" />
	</Panel>
</root>)P");
	PanoramaView *view = _make_view(xml);
	CHECK(view->get_errors().is_empty());

	CHECK(view->simulate_click("Toggle"));
	CHECK(view->find_panel("Toggle")->is_selected());
	view->simulate_click("Toggle");
	CHECK_FALSE(view->find_panel("Toggle")->is_selected());

	CHECK(view->find_panel("R1")->is_selected());
	view->simulate_click("R2");
	CHECK(view->find_panel("R2")->is_selected());
	CHECK_FALSE(view->find_panel("R1")->is_selected());

	view->find_panel("Slide")->set_value(42);
	CHECK(view->find_panel("Slide")->get_value() == doctest::Approx(10));

	view->simulate_click("Entry");
	view->simulate_text("abc");
	CHECK(view->find_panel("Entry")->get_text() == "abc");
	CHECK(view->find_panel("Out")->get_text() == "changed");
	view->simulate_key(int(Key::BACKSPACE), true);
	CHECK(view->find_panel("Entry")->get_text() == "ab");

	SUBCASE("Disabled panels ignore clicks") {
		view->find_panel("Btn")->set_enabled(false);
		CHECK_FALSE(view->simulate_click("Btn"));
		CHECK(view->find_panel("Out")->get_text() != "pressed");
		CHECK(_style(view, "Btn", "opacity").length() > 0);
	}
	SUBCASE("Tab moves focus in tabindex order") {
		view->simulate_key(int(Key::ESCAPE), true); // Leave the text entry.
		view->simulate_key(int(Key::TAB), true);
		CHECK(bool(view->find_panel("Btn")->dump()["focus"]));
		view->simulate_key(int(Key::TAB), true);
		CHECK(bool(view->find_panel("Toggle")->dump()["focus"]));
	}
	SUBCASE("Mouse clicks are consumed only over interactive panels") {
		auto click = [&](const Vector2 &p_pos, bool p_pressed) {
			Ref<InputEventMouseButton> mb;
			mb.instantiate();
			mb->set_button_index(MouseButton::LEFT);
			mb->set_pressed(p_pressed);
			mb->set_position(p_pos);
			mb->set_global_position(p_pos);
			return view->handle_input_event(mb);
		};
		// Empty space passes through to the game.
		CHECK_FALSE(click(Vector2(700, 580), true));
		CHECK_FALSE(click(Vector2(700, 580), false));
		Vector2 center = view->find_panel("Btn")->get_rect().get_center();
		CHECK(click(center, true));
		CHECK(click(center, false));
		CHECK(view->find_panel("Out")->get_text() == "pressed");
		CHECK_FALSE(click(Vector2(700, 580), true));
		// Events reach the view through the scene tree's input pass, too.
		view->find_panel("Out")->set_text("none");
		Window *root = SceneTree::get_singleton()->get_root();
		for (bool pressed : { true, false }) {
			Ref<InputEventMouseButton> mb;
			mb.instantiate();
			mb->set_button_index(MouseButton::LEFT);
			mb->set_pressed(pressed);
			mb->set_position(center);
			mb->set_global_position(center);
			root->push_input(mb);
		}
		CHECK(view->find_panel("Out")->get_text() == "pressed");
	}
	_free_view(view);
}

TEST_CASE("[SceneTree][Panorama] Frames, snippets and dialog variables") {
	(void)_write_file("frames/child.xml", "<root><Panel id=\"ChildRoot\"><Label id=\"ChildLabel\" text=\"{s:name} has {d:count}\" /></Panel></root>");
	String xml = _write_file("frames/parent.xml", R"P(<root>
	<snippets><snippet name="Item"><Panel class="Item"><Label id="ItemLabel" text="item" /></Panel></snippet></snippets>
	<Panel id="Root">
		<Frame id="Embed" src="child.xml" />
		<Panel id="List" />
	</Panel>
</root>)P");
	PanoramaView *view = _make_view(xml);
	CHECK(view->get_errors().is_empty());
	Ref<PanoramaPanel> label = view->find_panel("ChildLabel");
	REQUIRE(label.is_valid());
	view->find_panel("Embed")->set_dialog_variable("name", "Erik");
	view->find_panel("Embed")->set_dialog_variable("count", 3);
	CHECK(label->get_text() == "Erik has 3");
	CHECK(view->find_panel("List")->load_layout_snippet("Item"));
	CHECK(view->find_panel("List")->get_children().size() == 1);
	CHECK(view->query(".Item").size() == 1);
	_free_view(view);
}

TEST_CASE("[SceneTree][Panorama] Transitions, animations, scrolling and drop-downs") {
	(void)_write_file("anim/anim.css", R"P(
#Root { flow-children: down; }
#Fade { width: 10px; height: 10px; opacity: 1; transition-property: opacity; transition-duration: 1s; transition-timing-function: linear; }
#Fade.Hidden { opacity: 0; }
@keyframes 'grow' { from { width: 0px; } to { width: 100px; } }
#Anim { height: 10px; animation-name: grow; animation-duration: 2s; animation-timing-function: linear; }
#Scroll { width: 100px; height: 50px; overflow: squish scroll; flow-children: down; }
#Scroll Panel { width: 10px; height: 40px; }
)P");
	String xml = _write_file("anim/anim.xml", R"P(<root>
	<styles><include src="anim.css" /></styles>
	<Panel id="Root">
		<Panel id="Fade" />
		<Panel id="Anim" />
		<Panel id="Scroll"><Panel id="S1" /><Panel id="S2" /><Panel id="S3" /></Panel>
		<DropDown id="Pick" oninputsubmit="$('#Out').text = $('#Pick').GetSelected().id;">
			<Label id="First" text="First" />
			<Label id="Second" text="Second" />
		</DropDown>
		<Label id="Out" text="none" />
	</Panel>
</root>)P");
	PanoramaView *view = _make_view(xml);
	CHECK(view->get_errors().is_empty());

	view->find_panel("Fade")->add_class("Hidden");
	view->update_layout(Vector2i(800, 600)); // Restyle now: the transition starts here.
	SceneTree::get_singleton()->process(0.5);
	view->update_layout(Vector2i(800, 600));
	float opacity = String(_style(view, "Fade", "opacity")).to_float();
	CHECK(opacity > 0.2);
	CHECK(opacity < 0.8);
	SceneTree::get_singleton()->process(1.0);
	view->update_layout(Vector2i(800, 600));
	CHECK(String(_style(view, "Fade", "opacity")).to_float() == doctest::Approx(0.0));

	float width = _rect(view, "Anim").size.x;
	CHECK(width > 0.0);
	CHECK(width <= 100.0);

	float s1 = _rect(view, "S1").position.y;
	view->dispatch_event("ScrollToBottom", "Scroll");
	view->update_layout(Vector2i(800, 600));
	CHECK(_rect(view, "S1").position.y == doctest::Approx(s1 - 70));

	CHECK(view->simulate_click("Pick"));
	CHECK(view->simulate_click("Second"));
	CHECK(view->find_panel("Out")->get_text() == "Second");
	CHECK(String(view->find_panel("Pick")->dump()["value"]) == "Second");
	_free_view(view);
}

TEST_CASE("[Panorama] PanoramaServer introspection") {
	PanoramaServer *server = PanoramaServer::get_singleton();
	REQUIRE(server);
	PackedStringArray types = server->get_panel_types();
	for (const char *t : { "Panel", "Label", "Image", "Button", "TextButton", "ToggleButton", "RadioButton", "TextEntry", "DropDown", "Slider", "ProgressBar", "Frame" }) {
		CHECK(types.has(t));
	}
	Dictionary props = server->get_supported_css_properties();
	CHECK(props.has("flow-children"));
	CHECK(props.has("transition"));
	CHECK(Dictionary(props["width"]).has("syntax"));
	Dictionary api = server->get_js_api();
	CHECK(api.has("globals"));
	CHECK(Dictionary(api["panel_methods"]).has("AddClass"));
	Dictionary missing = server->validate_layout("res://does/not/exist.xml");
	CHECK_FALSE(bool(missing["ok"]));
}

TEST_CASE("[SceneTree][Panorama] Default font follows the theme default font") {
	ThemeDB *db = ThemeDB::get_singleton();
	const Ref<Theme> engine_theme = db->get_default_theme();
	REQUIRE(engine_theme.is_valid());
	CHECK(panorama_theme_default_font() == engine_theme->get_default_font());
	CHECK(panorama_theme_default_font_size() == engine_theme->get_default_font_size());

	// A project theme (gui/theme/custom) with its own default font takes precedence.
	const Ref<Theme> old_project = db->get_project_theme();
	Ref<Theme> project;
	project.instantiate();
	Ref<FontVariation> font;
	font.instantiate();
	font->set_base_font(engine_theme->get_default_font());
	project->set_default_font(font);
	project->set_default_font_size(23);
	db->set_project_theme(project);
	CHECK(panorama_theme_default_font() == font);
	CHECK(panorama_theme_default_font_size() == 23);

	String xml = _write_file("font/font.xml", R"P(<root><Panel id="Root"><Label id="L" text="Hi" /></Panel></root>)P");
	PanoramaView *view = _make_view(xml);
	CHECK(_style(view, "L", "font-size") == "23px");
	CHECK(_style(view, "L", "font-family") == "default");
	_free_view(view);

	db->set_project_theme(old_project);
}

// Reloads the view that emitted js_event, the way a C# menu switches screens.
static PanoramaView *reload_target = nullptr;
static String reload_path;
static void _reload_on_js_event(const String &p_name, const Variant &p_data) {
	if (reload_target) {
		reload_target->load_layout(reload_path);
	}
}

TEST_CASE("[SceneTree][Panorama] Reloading or unloading a view from inside a script callback") {
	String next = _write_file("reentry/next.xml", R"P(<root><scripts><include src="next.js" /></scripts><Panel id="Root"><Label id="Next" text="next" /></Panel></root>)P");
	(void)_write_file("reentry/next.js", "$.GetContextPanel().AddClass('NextReady');\n");
	(void)_write_file("reentry/first.js", R"P(var after = 0;
function Switch() { GameEvents.SendCustomGameEventToServer('switch', null); after++; $.Msg('still running ' + after); }
function Reload() { Iron.node('.').call('reload'); after++; }
function Unload() { Iron.node('.').call('unload'); after++; }
function FreeView() { try { Iron.node('.').call('free'); } catch (e) { $.Msg('refused: ' + e); } }
$.Schedule(0.0, function () { after++; });
$.RegisterForUnhandledEvent('Ping', function () { after++; });
)P");
	String first = _write_file("reentry/first.xml", R"P(<root><scripts><include src="first.js" /></scripts><Panel id="Root">
		<TextButton id="Switch" text="Switch" onactivate="Switch()" />
		<TextButton id="Reload" text="Reload" onactivate="Reload()" />
		<TextButton id="Unload" text="Unload" onactivate="Unload()" />
		<TextButton id="Free" text="Free" onactivate="FreeView()" />
	</Panel></root>)P");
	PanoramaView *view = _make_view(first);
	REQUIRE(view->get_errors().is_empty());

	SUBCASE("A js_event handler loads another layout") {
		reload_target = view;
		reload_path = next;
		view->connect("js_event", callable_mp_static(&_reload_on_js_event));
		CHECK(view->simulate_click("Switch"));
		CHECK(view->find_panel("Next").is_valid());
		CHECK(view->get_root_panel()->has_class("NextReady"));
		view->disconnect("js_event", callable_mp_static(&_reload_on_js_event));
		reload_target = nullptr;
		SceneTree::get_singleton()->process(0.1);
		CHECK(view->get_script_host()->get_context_count() == 1);
	}
	SUBCASE("Iron.node('.').call('reload') and 'unload'") {
		CHECK(view->simulate_click("Reload"));
		CHECK(view->find_panel("Reload").is_valid());
		SceneTree::get_singleton()->process(0.1);
		CHECK(view->get_script_host()->get_context_count() == 1);
		CHECK(view->simulate_click("Unload"));
		CHECK(view->get_root_panel().is_null());
		SceneTree::get_singleton()->process(0.1);
		CHECK(view->get_script_host()->get_context_count() == 0);
	}
	SUBCASE("A script cannot free its own view") {
		CHECK(view->simulate_click("Free"));
		CHECK(view->find_panel("Free").is_valid());
	}
	_free_view(view);
}

TEST_CASE("[SceneTree][Panorama] Iron.connect callbacks are released when the layout goes away") {
	(void)_write_file("connect/connect.js", R"P(var loads = 0;
Iron.connect('.', 'layout_loaded', function (path) { loads++; });
Iron.connect(Iron.node('.'), 'script_error', () => { loads += 100; });
)P");
	String xml = _write_file("connect/connect.xml", R"P(<root><scripts><include src="connect.js" /></scripts><Panel id="Root" /></root>)P");
	PanoramaView *view = _make_view(xml);
	REQUIRE(view->get_errors().is_empty());
	view->reload();
	view->reload();
	CHECK(view->get_script_host()->get_context_count() == 1);
	CHECK(int(view->run_script("loads")) == 1);
	view->unload();
	CHECK(view->get_script_host()->get_context_count() == 0);
	view->load_layout(xml);
	// Freeing the view frees the JS runtime; a leaked realm would trip QuickJS's leak assert here.
	_free_view(view);
}

TEST_CASE("[SceneTree][Panorama] Event handlers that delete panels or unregister other handlers") {
	(void)_write_file("dispatch/dispatch.js", R"P(var log = [];
$.RegisterEventHandler('Activated', $('#Btn'), function () { log.push('first'); $('#Box').RemoveAndDeleteChildren(); });
$.RegisterEventHandler('Activated', $('#Btn'), (id) => { log.push('second ' + id); });
$.RegisterEventHandler('Activated', $('#Box'), (id) => { log.push('box ' + id); });
var h2 = 0;
$.RegisterForUnhandledEvent('Ping', () => { log.push('u1'); $.UnregisterForUnhandledEvent('Ping', h2); });
h2 = $.RegisterForUnhandledEvent('Ping', () => { log.push('u2'); });
)P");
	String xml = _write_file("dispatch/dispatch.xml", R"P(<root><scripts><include src="dispatch.js" /></scripts><Panel id="Root"><Panel id="Box"><TextButton id="Btn" text="b" /></Panel></Panel></root>)P");
	PanoramaView *view = _make_view(xml);
	REQUIRE(view->get_errors().is_empty());
	CHECK(view->simulate_click("Btn"));
	CHECK(view->find_panel("Btn").is_null());
	// The second handler was released with its panel; Box's handler still runs with an empty source id.
	CHECK(String(view->run_script("log.join(',')")) == "first,box ");
	view->run_script("log = []");
	view->dispatch_event("Ping", "", Array());
	view->dispatch_event("Ping", "", Array());
	CHECK(String(view->run_script("log.join(',')")) == "u1,u1");
	CHECK(view->get_errors().is_empty());
	_free_view(view);
}

TEST_CASE("[SceneTree][Panorama] A handler that deletes its own layout releases every callback") {
	(void)_write_file("selfdel/child.js", R"P(
$.RegisterEventHandler('Activated', $('#Close'), function () { $.GetContextPanel().GetParent().RemoveAndDeleteChildren(); });
$.RegisterForUnhandledEvent('Ping', function () { $.GetContextPanel().GetParent().RemoveAndDeleteChildren(); });
$.Schedule(5.0, function () { $.Msg('later'); });
)P");
	(void)_write_file("selfdel/sched.js", R"P(
$.Schedule(0.0, function () { $.GetContextPanel().GetParent().RemoveAndDeleteChildren(); });
$.Schedule(0.0, function () { $.Msg('never runs, but is released'); });
$.RegisterForUnhandledEvent('Ping', function () { $.Msg('never runs'); });
)P");
	String child = _write_file("selfdel/child.xml", R"P(<root><scripts><include src="child.js" /></scripts><Panel id="Popup"><TextButton id="Close" text="x" /></Panel></root>)P");
	String sched = _write_file("selfdel/sched.xml", R"P(<root><scripts><include src="sched.js" /></scripts><Panel id="Timed" /></root>)P");
	String xml = _write_file("selfdel/main.xml", R"P(<root><Panel id="Root"><Panel id="Holder"><Frame id="F" src="child.xml" /></Panel></Panel></root>)P");
	PanoramaView *view = _make_view(xml);
	REQUIRE(view->get_errors().is_empty());
	const int base = view->get_script_host()->get_context_count() - 1;

	// Registered handler.
	CHECK(view->simulate_click("Close"));
	CHECK(view->find_panel("F").is_null());
	CHECK(view->get_script_host()->get_context_count() == base);

	// Unhandled handler.
	Ref<PanoramaPanel> holder = view->find_panel("Holder");
	REQUIRE(holder.is_valid());
	Ref<PanoramaPanel> frame = holder->create_child("Panel", "F2");
	REQUIRE(frame->load_layout(child));
	CHECK(view->get_script_host()->get_context_count() == base + 1);
	view->dispatch_event("Ping", "", Array());
	CHECK(view->find_panel("F2").is_null());
	CHECK(view->get_script_host()->get_context_count() == base);

	// A scheduled callback that kills its context while another one of the same context is due.
	frame = holder->create_child("Panel", "F3");
	REQUIRE(frame->load_layout(sched));
	CHECK(view->get_script_host()->get_context_count() == base + 1);
	SceneTree::get_singleton()->process(0.1);
	CHECK(view->find_panel("F3").is_null());
	CHECK(view->get_script_host()->get_context_count() == base);
	CHECK(view->get_errors().is_empty());
	// Tearing down the runtime asserts (dev builds) if any function above leaked its realm.
	_free_view(view);
}

TEST_CASE("[SceneTree][Panorama] Loading a layout into a panel again retires the old context") {
	(void)_write_file("relayout/a.js", R"P(
GameEvents.Subscribe('tick', function () { var p = $.GetContextPanel(); p.SetAttributeString('a_ticks', String(Number(p.GetAttributeString('a_ticks', '0')) + 1)); });
)P");
	String a = _write_file("relayout/a.xml", R"P(<root><scripts><include src="a.js" /></scripts><Panel><Label id="A" /></Panel></root>)P");
	String b = _write_file("relayout/b.xml", R"P(<root><Panel><Label id="B" /></Panel></root>)P");
	String xml = _write_file("relayout/main.xml", R"P(<root><Panel id="Root"><Panel id="Tab" /></Panel></root>)P");
	PanoramaView *view = _make_view(xml);
	Ref<PanoramaPanel> tab = view->find_panel("Tab");
	REQUIRE(tab.is_valid());
	CHECK(tab->load_layout(a));
	int with_a = view->get_script_host()->get_context_count();
	view->send_event("tick", Variant());
	CHECK(String(view->run_script("$('#Tab').GetAttributeString('a_ticks', '')")) == "1");
	CHECK(tab->load_layout(a));
	CHECK(view->get_script_host()->get_context_count() == with_a);
	CHECK(tab->load_layout(b));
	CHECK(view->find_panel("B").is_valid());
	view->send_event("tick", Variant());
	CHECK(String(view->run_script("$('#Tab').GetAttributeString('a_ticks', '')")) == "1");
	CHECK(view->get_script_host()->get_context_count() <= with_a);
	_free_view(view);
}

TEST_CASE("[SceneTree][Panorama] An onblur handler that deletes the new focus target") {
	String xml = _write_file("blur/blur.xml", R"P(<root><Panel id="Root">
		<TextEntry id="Entry" onblur="$('#Popup').RemoveAndDeleteChildren()" />
		<Panel id="Popup"><TextButton id="Inside" text="in" /></Panel>
	</Panel></root>)P");
	PanoramaView *view = _make_view(xml);
	view->run_script("$('#Entry').SetFocus()");
	CHECK(view->get_focus_uid() != 0);
	view->run_script("var inside = $('#Inside'); inside.SetFocus()");
	CHECK(view->find_panel("Inside").is_null());
	CHECK(view->get_focus_uid() == 0);
	_free_view(view);
}

TEST_CASE("[SceneTree][Panorama] The Iron bridge only reaches objects it was given") {
	String xml = _write_file("bridge/bridge.xml", R"P(<root><Panel id="Root" /></root>)P");
	PanoramaView *view = _make_view(xml);
	ERR_PRINT_OFF;
	view->clear_errors();
	CHECK(view->run_script("Iron.singleton('OS')").get_type() == Variant::NIL);
	CHECK(view->run_script("Iron.singleton('Engine')").get_type() == Variant::NIL);
	CHECK(view->run_script("Iron.singleton('ProjectSettings')").get_type() == Variant::NIL);
	CHECK(view->get_errors().size() == 3);
	// A forged handle (a raw ObjectID or an unknown key) names nothing.
	view->clear_errors();
	String forged = vformat("({ __iron_handle: '%s' })", String::num_uint64(uint64_t(Engine::get_singleton()->get_singleton_object("OS")->get_instance_id())));
	CHECK(view->run_script("Iron.connect(" + forged + ", 'x', () => 0)").get_type() == Variant::NIL);
	CHECK(view->run_script("Iron.connect({ __iron_handle: '999999' }, 'x', () => 0)").get_type() == Variant::NIL);
	CHECK(view->get_errors().size() == 2);
	CHECK(view->run_script("Iron.node('.').call('call', 'get_name')").get_type() == Variant::NIL);
	CHECK(view->run_script("Iron.node('.').call('set_script', null)").get_type() == Variant::NIL);
	CHECK(view->run_script("Iron.node('.').call('free')").get_type() == Variant::NIL);
	CHECK(view->run_script("Iron.node('..').call('free')").get_type() == Variant::NIL);
	ERR_PRINT_ON;
	CHECK(view->is_inside_tree());
	_free_view(view);
}

TEST_CASE("[SceneTree][Panorama] Engine objects handed to scripts are released with their wrappers") {
	String xml = _write_file("refs/refs.xml", R"P(<root><Panel id="Root" /></root>)P");
	PanoramaView *view = _make_view(xml);
	Ref<RefCounted> thing;
	thing.instantiate();
	view->set_meta("thing", thing);
	int before = thing->get_reference_count();
	view->run_script("for (var i = 0; i < 200; i++) { Iron.node('.').call('get_meta', 'thing'); }");
	CHECK(view->get_script_host()->get_iron_reference_count() <= 2);
	CHECK(thing->get_reference_count() == before);
	view->run_script("var kept = Iron.node('.').call('get_meta', 'thing'); kept.className");
	CHECK(thing->get_reference_count() == before + 1);
	CHECK(String(view->run_script("kept.call('get_class')")) == "RefCounted");
	view->run_script("kept = null");
	CHECK(thing->get_reference_count() == before);
	view->remove_meta("thing");
	_free_view(view);
}


// ---------------------------------------------------------------------------
// HTML layouts, CSS additions, the DOM layer and the menu kit
// ---------------------------------------------------------------------------

static const PanoramaXMLNode *_find_node(const PanoramaXMLNode &p_node, const String &p_id) {
	if (p_node.get_attribute("id") == p_id) {
		return &p_node;
	}
	for (const PanoramaXMLNode &c : p_node.children) {
		const PanoramaXMLNode *r = _find_node(c, p_id);
		if (r) {
			return r;
		}
	}
	return nullptr;
}

TEST_CASE("[Panorama] HTML layout parsing and element mapping") {
	Ref<PanoramaLayoutDocument> doc = PanoramaLayoutDocument::parse(R"P(<!doctype html>
<html lang=en><head>
	<meta charset=utf-8><title>Test</title>
	<link rel="stylesheet" href="menu.css"><style>.a { color: red }</style>
	<script src="menu.js"></script><script>var inline = 1;</script>
</head><body class="MainMenu" id=Main>
	<!-- a comment -->
	<h1 id="title">Hello &amp; welcome</h1>
	<p id="para">Some <b>bold</b> text<br>second line</p>
	<button id=play onclick="Go()" disabled>Play</button>
	<input id="vol" type="range" min=0 max=10 step=2 value=4>
	<input id="fs" type="checkbox" checked>
	<input id="r1" type="radio" name="g"><input id="r2" type=radio name=g>
	<input id="name" type="text" placeholder="Name" value="Bob">
	<input id="pw" type="password">
	<select id="mode"><option value="a">A</option><option value="b" selected>B</option></select>
	<img id="logo" src="logo.png">
	<progress id="prog" value=3 max=10></progress>
	<ul id="list"><li>One<li>Two</ul>
	<div id="box" data-x="1" hidden><span id="inner">hi</span></div>
	<div id="plain">only text</div>
	<a id="link" href="#x">Link</a>
</body></html>)P",
			"res://ui/page.html");
	CHECK(doc->is_html);
	CHECK(doc->has_root_panel);
	CHECK(doc->diagnostics.is_empty());
	REQUIRE(doc->style_paths.size() == 1);
	CHECK(doc->style_paths[0] == "res://ui/menu.css");
	CHECK(doc->inline_styles.size() == 1);
	// Scripts run in document order: the external one first, then the inline one.
	REQUIRE(doc->scripts.size() == 2);
	CHECK(!doc->scripts[0].is_inline);
	CHECK(doc->scripts[0].path == "res://ui/menu.js");
	CHECK(doc->scripts[1].is_inline);
	CHECK(doc->scripts[1].source.contains("var inline"));

	const PanoramaXMLNode &root = doc->root_panel;
	CHECK(root.tag == "Panel");
	CHECK(root.html_tag == "body");
	CHECK(root.get_attribute("class") == "MainMenu");
	CHECK(root.get_attribute("id") == "Main");

	const PanoramaXMLNode *n = _find_node(root, "title");
	REQUIRE(n);
	CHECK(n->tag == "Label");
	CHECK(n->html_tag == "h1");
	CHECK(n->get_attribute("text") == "Hello & welcome");
	n = _find_node(root, "para");
	REQUIRE(n);
	CHECK(n->tag == "Label");
	CHECK(n->get_attribute("text") == "Some bold text\nsecond line");
	n = _find_node(root, "play");
	REQUIRE(n);
	CHECK(n->tag == "TextButton");
	CHECK(n->html_tag == "button");
	CHECK(n->get_attribute("text") == "Play");
	CHECK(n->get_attribute("onactivate") == "Go()");
	CHECK(n->get_attribute("enabled") == "false");
	n = _find_node(root, "vol");
	REQUIRE(n);
	CHECK(n->tag == "Slider");
	CHECK(n->get_attribute("min") == "0");
	CHECK(n->get_attribute("max") == "10");
	CHECK(n->get_attribute("increment") == "2");
	CHECK(n->get_attribute("value") == "4");
	n = _find_node(root, "fs");
	REQUIRE(n);
	CHECK(n->tag == "ToggleButton");
	CHECK(n->get_attribute("checked") == "true");
	n = _find_node(root, "r2");
	REQUIRE(n);
	CHECK(n->tag == "RadioButton");
	CHECK(n->get_attribute("group") == "g");
	n = _find_node(root, "name");
	REQUIRE(n);
	CHECK(n->tag == "TextEntry");
	CHECK(n->get_attribute("text") == "Bob");
	CHECK(n->get_attribute("placeholder") == "Name");
	n = _find_node(root, "pw");
	REQUIRE(n);
	CHECK(n->tag == "TextEntry");
	CHECK(n->get_attribute("textmode") == "password");
	n = _find_node(root, "mode");
	REQUIRE(n);
	CHECK(n->tag == "DropDown");
	CHECK(n->get_attribute("selected") == "b");
	REQUIRE(n->children.size() == 2);
	CHECK(n->children[0].get_attribute("id") == "a");
	CHECK(n->children[1].get_attribute("text") == "B");
	n = _find_node(root, "logo");
	REQUIRE(n);
	CHECK(n->tag == "Image");
	CHECK(n->get_attribute("src") == "logo.png");
	n = _find_node(root, "prog");
	REQUIRE(n);
	CHECK(n->tag == "ProgressBar");
	CHECK(n->get_attribute("max") == "10");
	n = _find_node(root, "list");
	REQUIRE(n);
	CHECK(n->tag == "Panel");
	REQUIRE(n->children.size() == 2); // The implied </li> closed the first item.
	CHECK(n->children[0].tag == "Label");
	CHECK(n->children[0].get_attribute("text") == "One");
	n = _find_node(root, "box");
	REQUIRE(n);
	CHECK(n->tag == "Panel"); // The span with an id needs its own panel.
	CHECK(n->get_attribute("visible") == "false");
	CHECK(n->get_attribute("data-x") == "1");
	REQUIRE(n->children.size() == 1);
	CHECK(n->children[0].get_attribute("id") == "inner");
	CHECK(n->children[0].tag == "Label");
	n = _find_node(root, "plain");
	REQUIRE(n);
	CHECK(n->tag == "Label"); // A Panel element with only text is a Label.
	n = _find_node(root, "link");
	REQUIRE(n);
	CHECK(n->tag == "Label");
	CHECK(n->get_attribute("hittest") == "true");
	CHECK(n->get_attribute("href") == "#x");

	SUBCASE("A document without html, head or body still has a root panel") {
		Ref<PanoramaLayoutDocument> fragment = PanoramaLayoutDocument::parse("<div id=a>x</div><button id=b>y</button>", "res://frag.html");
		CHECK(fragment->has_root_panel);
		CHECK(fragment->root_panel.children.size() == 2);
	}
	SUBCASE("PanoramaServer validates HTML layouts") {
		String path = _write_file("html/valid.html", "<!doctype html><html><head><script>function f() { return 1; }</script></head><body><div id=a>x</div></body></html>");
		Dictionary report = PanoramaServer::get_singleton()->validate_layout(path);
		CHECK(bool(report["ok"]));
		String broken = _write_file("html/broken.html", "<html><head><script>var x = ;</script></head><body></body></html>");
		report = PanoramaServer::get_singleton()->validate_layout(broken);
		CHECK(!bool(report["ok"]));
	}
}

TEST_CASE("[SceneTree][Panorama] HTML panels keep their tags and match CSS type selectors") {
	String html = _write_file("html/tags.html", R"P(<!doctype html>
<html><head><style>
h1 { color: #ff0000; }
button:hover { color: #00ff00; }
ul > li { color: #0000ff; }
input[type="range"] { width: 123px; }
li:first-child { color: #ffff00; }
.item + .item { color: #00ffff; }
:root { --accent: #123456; }
#x { color: var(--accent); }
@media (max-width: 500px) { h1 { color: #000000; } }
</style></head><body>
<h1 id="h">Title</h1>
<button id="btn">Go</button>
<ul><li id="l1" class="item">1</li><li id="l2" class="item">2</li></ul>
<input id="range" type="range">
<p id="x">text</p>
</body></html>)P");
	PanoramaView *view = _make_view(html);
	CHECK(view->get_errors().is_empty());
	CHECK(_style(view, "h", "color") == "#ff0000ff");
	CHECK(_style(view, "l2", "color") == "#00ffffff");
	CHECK(_style(view, "l1", "color") == "#ffff00ff");
	CHECK(_style(view, "range", "width") == "123px");
	CHECK(_style(view, "x", "color") == "#123456ff");
	Ref<PanoramaPanel> h = view->find_panel("h");
	CHECK(h->get_panel_type() == "Label");
	Dictionary tree = view->dump_tree();
	Dictionary first = Array(tree["children"])[0];
	CHECK(String(first["tag"]) == "h1");
	CHECK(String(tree["tag"]) == "body");
	view->update_layout(Vector2i(800, 600));
	_free_view(view);
}

TEST_CASE("[Panorama] CSS: unknown properties warn once, @media is ignored, var() and custom properties") {
	Ref<PanoramaStyleSheet> sheet = PanoramaStyleSheet::parse("a { foo: 1; foo: 2; cursor: pointer; user-select: none; -webkit-appearance: none; }\n@media (max-width: 800px) { b { color: red; } }\n@supports (display: grid) { c { color: red; } }\nd { --w: 10px; width: var(--w, 5px); }", "test.css");
	int warnings = 0;
	for (const PanoramaDiagnostic &d : sheet->diagnostics) {
		warnings += d.warning ? 1 : 0;
		CHECK(d.warning); // Never a parse failure.
	}
	CHECK(warnings == 1);
	CHECK(sheet->diagnostics[0].message.contains("foo"));
	CHECK(sheet->rules.size() == 2); // a and d; the @media and @supports blocks are skipped.

	Ref<PanoramaCustomProperties> custom;
	custom.instantiate();
	custom->values["--a"] = "10px";
	custom->values["--b"] = "var(--a)";
	String out;
	CHECK(panorama_substitute_vars("var(--b) var(--missing, 3px)", custom.ptr(), out));
	CHECK(out == "10px 3px");
	CHECK(!panorama_substitute_vars("var(--missing)", custom.ptr(), out));

	PanoramaLength l;
	CHECK(panorama_parse_length("2rem", l));
	CHECK(l.type == PanoramaLength::PX);
	CHECK(l.value == doctest::Approx(32));
	Color c;
	CHECK(panorama_parse_color("hsl(120, 100%, 50%)", c));
	CHECK(c.is_equal_approx(Color(0, 1, 0)));
	CHECK(panorama_parse_color("rgb(255 0 0 / 50%)", c));
	CHECK(c.a == doctest::Approx(0.5));
}

TEST_CASE("[SceneTree][Panorama] CSS: display flex, gap, justify-content, align-items, flex-grow, absolute positions") {
	String html = _write_file("html/flex.html", R"P(<!doctype html>
<html><head><style>
:root { --w: 120px; }
#row { display: flex; gap: 10px; width: 100%; height: 60px; }
#a, #b { width: 100px; }
#c { flex-grow: 1; }
#sb { display: flex; justify-content: space-between; width: 300px; height: 20px; }
#sb1, #sb2 { width: 50px; }
#ctr { display: flex; align-items: center; width: 200px; height: 40px; }
#ctr1 { width: 20px; height: 10px; }
#col { display: flex; flex-direction: column; row-gap: 5px; width: 100px; }
#c1, #c2 { height: 10px; }
#auto { width: 100px; height: 10px; margin: 0 auto; }
#v { width: var(--w); height: var(--h, 33px); }
#abs { position: absolute; top: 10px; right: 20px; width: 50px; height: 30px; }
#hid { display: none; }
#pct { width: 50%; min-width: 450px; height: 10px; }
</style></head><body>
<div id="row"><div id="a"></div><div id="b"></div><div id="c"></div></div>
<div id="sb"><div id="sb1"></div><div id="sb2"></div></div>
<div id="ctr"><div id="ctr1"></div></div>
<div id="col"><div id="c1"></div><div id="c2"></div></div>
<div id="auto"></div>
<div id="v"></div>
<div id="abs"></div>
<div id="hid"></div>
<div id="pct"></div>
</body></html>)P");
	PanoramaView *view = _make_view(html, Vector2i(800, 600));
	CHECK(view->get_errors().is_empty());
	CHECK(_rect(view, "row") == Rect2(0, 0, 800, 60));
	CHECK(_rect(view, "a") == Rect2(0, 0, 100, 60)); // align-items: stretch is the default.
	CHECK(_rect(view, "b") == Rect2(110, 0, 100, 60)); // gap: 10px
	CHECK(_rect(view, "c") == Rect2(220, 0, 580, 60)); // flex-grow takes the rest.
	CHECK(_rect(view, "sb2").position.x == doctest::Approx(250));
	CHECK(_rect(view, "sb1").position.x == doctest::Approx(0));
	CHECK(_rect(view, "ctr1").position.y == doctest::Approx(_rect(view, "ctr").position.y + 15));
	CHECK(_rect(view, "c2").position.y == doctest::Approx(_rect(view, "c1").position.y + 15)); // row-gap
	CHECK(_rect(view, "auto").position.x == doctest::Approx(350)); // margin: 0 auto
	CHECK(_rect(view, "v").size == Vector2(120, 33)); // var() with and without a value
	Rect2 abs = _rect(view, "abs");
	CHECK(abs.size == Vector2(50, 30));
	CHECK(abs.position.x == doctest::Approx(730)); // right: 20px
	CHECK(abs.position.y == doctest::Approx(10));
	CHECK(_rect(view, "pct").size.x == doctest::Approx(450)); // min-width wins over 50%
	CHECK(_rect(view, "hid").size == Vector2()); // display: none takes the panel out of the layout
	CHECK(_style(view, "row", "display") == "flex");
	CHECK(_style(view, "row", "flow-children") == "right");
	_free_view(view);
}

TEST_CASE("[SceneTree][Panorama] DOM layer: document, elements, events and timers") {
	(void)_write_file("dom/dom.css", ".big { width: 200px; height: 20px; } .small { width: 10px; }");
	String html = _write_file("dom/dom.html", R"P(<!doctype html>
<html><head><link rel="stylesheet" href="dom.css"></head>
<body>
<div id="app" class="a" data-count="3" data-long-name="x">
	<button id="b1" class="btn">Go</button>
	<span id="s">hi</span>
	<ul id="list"><li id="i1" class="item">1</li><li id="i2" class="item">2</li></ul>
	<input id="chk" type="checkbox">
	<input id="rng" type="range" min="0" max="10" value="2">
	<input id="txt" type="text" value="abc">
	<select id="sel"><option value="x">X</option><option value="y" selected>Y</option></select>
	<div id="target"></div>
</div>
<script>
var clicks = 0, log = [], delegated = [], changes = [], inputs = 0, fired = false, lastKey = '', loaded = [];
document.addEventListener('DOMContentLoaded', function () { loaded.push('dcl'); });
window.addEventListener('load', function () { loaded.push('load'); });
document.getElementById('b1').addEventListener('click', function (e) { clicks++; log.push(e.type + ':' + e.target.id + ':' + e.currentTarget.id); });
document.getElementById('list').addEventListener('click', function (e) { delegated.push(e.target.id); });
document.getElementById('chk').addEventListener('change', function (e) { changes.push('chk:' + e.target.checked); });
document.getElementById('rng').addEventListener('input', function (e) { inputs++; });
document.addEventListener('keydown', function (e) { lastKey = e.key; });
setTimeout(function () { fired = true; }, 0);
</script>
</body></html>)P");
	PanoramaView *view = _make_view(html);
	REQUIRE(view->get_errors().is_empty());
	auto js = [&](const String &p_source) { return view->run_script(p_source); };

	SUBCASE("Lookup and identity") {
		CHECK(String(js("document.getElementById('app').id")) == "app");
		CHECK(bool(js("document.getElementById('missing') === null")));
		CHECK(bool(js("document.getElementById('app') === $('#app')")));
		CHECK(int(js("document.querySelectorAll('.item').length")) == 2);
		CHECK(String(js("document.querySelector('ul > li').id")) == "i1");
		CHECK(String(js("document.body.tagName")) == "BODY");
		CHECK(String(js("document.getElementById('b1').tagName")) == "BUTTON");
		CHECK(String(js("document.getElementById('app').querySelector('.btn').id")) == "b1");
		CHECK(String(js("document.getElementById('i1').parentElement.id")) == "list");
		CHECK(int(js("document.getElementById('list').children.length")) == 2);
		CHECK(String(js("document.getElementById('i2').closest('#app').id")) == "app");
		CHECK(bool(js("document.getElementById('i2').matches('.item')")));
		CHECK(String(js("document.readyState")) == "complete");
		CHECK(String(js("loaded.join()")) == "dcl,load");
	}
	SUBCASE("Text, classes, attributes, dataset and style") {
		js("document.getElementById('s').textContent = 'changed'");
		CHECK(String(js("document.getElementById('s').textContent")) == "changed");
		CHECK(view->find_panel("s")->get_text() == "changed");
		js("var el = document.getElementById('app'); el.classList.add('big'); el.classList.toggle('a'); el.classList.add('x', 'y');");
		CHECK(bool(js("document.getElementById('app').classList.contains('big')")));
		CHECK(!bool(js("document.getElementById('app').classList.contains('a')")));
		CHECK(String(js("document.getElementById('app').className")) == "big x y");
		view->update_layout(Vector2i(800, 600));
		CHECK(_rect(view, "app").size.x == doctest::Approx(200));
		CHECK(String(js("document.getElementById('app').dataset.count")) == "3");
		CHECK(String(js("document.getElementById('app').dataset.longName")) == "x");
		js("document.getElementById('app').dataset.fresh = 'yes'");
		CHECK(String(js("document.getElementById('app').getAttribute('data-fresh')")) == "yes");
		js("document.getElementById('app').setAttribute('title', 'T')");
		CHECK(String(js("document.getElementById('app').getAttribute('title')")) == "T");
		CHECK(bool(js("document.getElementById('app').getAttribute('nothing') === null")));
		js("document.getElementById('app').style.height = '77px'");
		view->update_layout(Vector2i(800, 600));
		CHECK(_rect(view, "app").size.y == doctest::Approx(77));
		js("document.getElementById('app').style.setProperty('--accent', '#112233')");
		CHECK(String(js("getComputedStyle(document.getElementById('app')).getPropertyValue('--accent')")) == "#112233");
		js("document.getElementById('s').hidden = true");
		CHECK(!view->find_panel("s")->is_visible());
		js("document.getElementById('b1').disabled = true");
		CHECK(!view->find_panel("b1")->is_enabled());
		CHECK(bool(js("document.getElementById('b1').disabled")));
	}
	SUBCASE("Click listeners, bubbling target and delegation") {
		CHECK(view->simulate_click("b1"));
		CHECK(int(js("clicks")) == 1);
		CHECK(String(js("log.join()")) == "click:b1:b1");
		CHECK(view->simulate_click("i2"));
		CHECK(String(js("delegated.join()")) == "i2");
		js("document.getElementById('b1').click()");
		CHECK(int(js("clicks")) == 2);
		js("var h = function () { clicks += 100; }; var b = document.getElementById('b1'); b.addEventListener('click', h); b.removeEventListener('click', h);");
		view->simulate_click("b1");
		CHECK(int(js("clicks")) == 3);
	}
	SUBCASE("Form controls") {
		view->simulate_click("chk");
		CHECK(bool(js("document.getElementById('chk').checked")));
		CHECK(String(js("changes.join()")) == "chk:true");
		js("document.getElementById('chk').checked = false");
		CHECK(!bool(js("document.getElementById('chk').checked")));
		CHECK(String(js("changes.join()")) == "chk:true"); // Setting it from script raises no event.
		CHECK(double(js("document.getElementById('rng').value")) == doctest::Approx(2));
		js("document.getElementById('rng').value = 7");
		CHECK(double(js("document.getElementById('rng').value")) == doctest::Approx(7));
		CHECK(int(js("inputs")) == 0);
		CHECK(String(js("document.getElementById('txt').value")) == "abc");
		js("document.getElementById('txt').value = 'new'");
		CHECK(view->find_panel("txt")->get_text() == "new");
		CHECK(String(js("document.getElementById('sel').value")) == "y");
		js("document.getElementById('sel').value = 'x'");
		CHECK(String(js("document.getElementById('sel').value")) == "x");
	}
	SUBCASE("Creating, moving and removing elements") {
		js("var d = document.createElement('div'); d.id = 'made'; d.className = 'small'; d.textContent = 'new';"
		   "var s = document.createElement('span'); s.id = 'madespan'; s.textContent = 'inner';"
		   "document.getElementById('target').appendChild(d); d.appendChild(s);");
		CHECK(String(js("document.getElementById('made').parentElement.id")) == "target");
		CHECK(String(js("document.getElementById('madespan').textContent")) == "inner");
		CHECK(view->find_panel("madespan").is_valid());
		CHECK(int(js("document.getElementById('target').children.length")) == 1);
		js("var b = document.createElement('button'); b.id = 'mb'; b.textContent = 'Made'; b.addEventListener('click', function () { clicks += 10; });"
		   "document.getElementById('target').appendChild(b);");
		view->update_layout(Vector2i(800, 600));
		CHECK(view->simulate_click("mb"));
		CHECK(int(js("clicks")) == 10);
		js("document.getElementById('target').insertBefore(document.getElementById('mb'), document.getElementById('made'));");
		CHECK(String(js("document.getElementById('target').firstElementChild.id")) == "mb");
		js("document.getElementById('made').remove()");
		CHECK(bool(js("document.getElementById('made') === null")));
		CHECK(!view->find_panel("made").is_valid());
		js("document.getElementById('target').innerHTML = '<div id=\"fromhtml\" class=\"small\">hello</div>'");
		CHECK(view->find_panel("fromhtml").is_valid());
		CHECK(String(js("document.getElementById('fromhtml').textContent")) == "hello");
		js("document.getElementById('target').replaceChildren()");
		CHECK(int(js("document.getElementById('target').children.length")) == 0);
	}
	SUBCASE("Keys and timers") {
		view->simulate_key(int(Key::A), true);
		CHECK(String(js("lastKey")) == "a");
		view->simulate_key(int(Key::ESCAPE), true);
		CHECK(String(js("lastKey")) == "Escape");
		CHECK(!bool(js("fired")));
		view->notification(Node::NOTIFICATION_INTERNAL_PROCESS);
		CHECK(bool(js("fired")));
		js("var ticks = 0; var id = setInterval(function () { ticks++; }, 1); setTimeout(function () { clearInterval(id); }, 0);");
		view->notification(Node::NOTIFICATION_INTERNAL_PROCESS);
		CHECK(int(js("ticks")) <= 1);
	}
	SUBCASE("Custom events bubble to the document") {
		js("var got = []; document.addEventListener('ping', function (e) { got.push(e.detail + ':' + e.target.id); });"
		   "document.getElementById('i1').dispatchEvent(new CustomEvent('ping', { bubbles: true, detail: 'hi' }));");
		CHECK(String(js("got.join()")) == "hi:i1");
	}
	CHECK(view->get_errors().is_empty());
	_free_view(view);
}

TEST_CASE("[SceneTree][Panorama] Menu kit: every embedded layout loads without errors") {
	PanoramaServer *server = PanoramaServer::get_singleton();
	PackedStringArray files = server->get_menu_kit_files();
	CHECK(files.has("theme.css"));
	CHECK(files.has("menu.js"));
	int layouts = 0;
	for (const String &file : files) {
		if (file.get_extension() != "html") {
			continue;
		}
		layouts++;
		String path = String(PANORAMA_KIT_PREFIX) + file;
		Dictionary report = server->validate_layout(path);
		CHECK_MESSAGE(bool(report["ok"]), file);
		CHECK_MESSAGE(Array(report["warnings"]).is_empty(), file);
		PanoramaView *view = _make_view(path, Vector2i(1920, 1080));
		CHECK_MESSAGE(view->get_errors().is_empty(), file, " ", String(Variant(view->get_errors())));
		CHECK_MESSAGE(view->get_root_panel().is_valid(), file);
		_free_view(view);
	}
	CHECK(layouts >= 5);
}

TEST_CASE("[SceneTree][Panorama] Menu kit: PanoramaGameMenu screens, navigation and actions") {
	SceneTree *tree = SceneTree::get_singleton();
	PanoramaGameMenu *menu = memnew(PanoramaGameMenu);
	menu->set_hot_reload(false);
	menu->set_pause_on_open(false);
	tree->get_root()->add_child(menu);
	menu->update_layout(Vector2i(1920, 1080));
	CHECK(menu->get_errors().is_empty());
	for (const char *id : { "play", "settings", "credits", "quit", "continue" }) {
		CHECK_MESSAGE(menu->find_panel(id).is_valid(), id);
	}
	CHECK(!menu->find_panel("continue")->is_visible()); // No save game.
	CHECK(menu->find_panel("play")->get_text() == "Play");

	menu->set_has_save_game(true);
	menu->update_layout(Vector2i(1920, 1080));
	CHECK(menu->find_panel("continue")->is_visible());
	CHECK(menu->find_panel("play")->get_text() == "New Game");

	// The Settings button opens the settings layout; back returns to the main menu.
	CHECK(menu->simulate_click("settings"));
	menu->update_layout(Vector2i(1920, 1080));
	CHECK(menu->get_layout().ends_with("settings.html"));
	CHECK(menu->find_panel("apply").is_valid());
	CHECK(menu->find_panel("tab-video").is_valid());
	CHECK(menu->find_panel("master").is_valid());
	CHECK(menu->get_errors().is_empty());
	CHECK(menu->simulate_click("tab-audio"));
	CHECK(menu->find_panel("page-audio")->is_visible());
	CHECK(menu->simulate_click("back"));
	menu->update_layout(Vector2i(1920, 1080));
	CHECK(menu->get_layout().ends_with("main_menu.html"));
	CHECK(menu->find_panel("play").is_valid());
	CHECK(menu->simulate_click("credits"));
	CHECK(menu->get_layout().ends_with("credits.html"));
	menu->request_action("back");
	CHECK(menu->get_layout().ends_with("main_menu.html"));

	// Every action reaches the game through action_requested, native ones and custom ones.
	SIGNAL_WATCH(menu, "action_requested");
	menu->request_action("my_action");
	Array action_args;
	action_args.push_back("my_action");
	action_args.push_back(Dictionary());
	Array emissions;
	emissions.push_back(action_args);
	SIGNAL_CHECK("action_requested", emissions);
	SIGNAL_UNWATCH(menu, "action_requested");

	tree->get_root()->remove_child(menu);
	memdelete(menu);
}

TEST_CASE("[SceneTree][Panorama] Menu kit: the pause menu starts closed and the confirm dialog guards Quit") {
	SceneTree *tree = SceneTree::get_singleton();
	PanoramaGameMenu *menu = memnew(PanoramaGameMenu);
	menu->set_hot_reload(false);
	menu->set_pause_on_open(false);
	menu->set_menu(PanoramaGameMenu::MENU_PAUSE);
	menu->set_main_menu_scene("res://does_not_matter.tscn");
	tree->get_root()->add_child(menu);
	menu->update_layout(Vector2i(1920, 1080));
	CHECK(!menu->is_open());
	CHECK(!menu->is_visible());
	// A closed menu reports itself as hidden and ignores simulated clicks.
	CHECK(!bool(menu->dump_tree()["visible"]));
	CHECK(!menu->simulate_click("quit"));
	for (const char *id : { "resume", "settings", "main_menu", "quit" }) {
		CHECK_MESSAGE(menu->find_panel(id).is_valid(), id);
	}
	menu->toggle();
	CHECK(menu->is_open());
	CHECK(menu->is_visible());
	CHECK(bool(menu->dump_tree()["visible"]));
	// Quit asks for confirmation first: clicking it opens the dialog instead of quitting.
	CHECK(menu->simulate_click("quit"));
	menu->update_layout(Vector2i(1920, 1080));
	CHECK(menu->find_panel("dialog-confirm").is_valid());
	CHECK(menu->find_panel("dialog-cancel").is_valid());
	CHECK(menu->simulate_click("dialog-cancel"));
	menu->update_layout(Vector2i(1920, 1080));
	CHECK(!menu->find_panel("dialog-confirm").is_valid());
	menu->toggle();
	CHECK(!menu->is_open());
	CHECK(menu->get_errors().is_empty());
	tree->get_root()->remove_child(menu);
	memdelete(menu);
}

TEST_CASE("[SceneTree][Panorama] Menu kit: install_menu_kit copies the editable files") {
	String dir = TestUtils::get_temp_path("panorama_tests/kit_install");
	PanoramaServer *server = PanoramaServer::get_singleton();
	CHECK(server->install_menu_kit(dir) == OK);
	for (const char *file : { "theme.css", "menu.js", "main_menu.html", "pause_menu.html", "settings.html", "loading.html", "credits.html" }) {
		CHECK_MESSAGE(FileAccess::exists(dir.path_join(file)), file);
	}
	CHECK(!FileAccess::exists(dir.path_join("dom.js"))); // The DOM prelude is internal.
	// Existing files are kept unless overwrite is set.
	Ref<FileAccess> f = FileAccess::open(dir.path_join("theme.css"), FileAccess::WRITE);
	REQUIRE(f.is_valid());
	f->store_string("/* mine */");
	f.unref();
	CHECK(server->install_menu_kit(dir) == OK);
	CHECK(FileAccess::get_file_as_string(dir.path_join("theme.css")) == "/* mine */");
	CHECK(server->install_menu_kit(dir, true) == OK);
	CHECK(FileAccess::get_file_as_string(dir.path_join("theme.css")) != "/* mine */");
	// An installed copy loads as a normal layout.
	PanoramaView *view = nullptr;
	{
		view = memnew(PanoramaView);
		view->set_hot_reload(false);
		SceneTree::get_singleton()->get_root()->add_child(view);
		view->load_layout(dir.path_join("main_menu.html"));
		CHECK(view->get_errors().is_empty());
		CHECK(view->find_panel("play").is_valid());
		_free_view(view);
	}
}


TEST_CASE("[SceneTree][Panorama] Menu kit: settings are applied to the engine, saved and applied again") {
	String path = TestUtils::get_temp_path("panorama_tests/settings.cfg");
	DirAccess::remove_absolute(path);
	Engine *engine = Engine::get_singleton();
	Window *root = SceneTree::get_singleton()->get_root();
	// The test runner may have no audio server: the audio checks then only cover the "no bus" case.
	AudioServer *audio = AudioServer::get_singleton();
	const int old_fps = engine->get_max_fps();
	const float old_scale = root->get_scaling_3d_scale();
	const Viewport::MSAA old_msaa = root->get_msaa_3d();
	// A project with a Music bus (but no Voice bus) and one rebindable action.
	int music_bus = -1;
	if (audio) {
		music_bus = audio->get_bus_count();
		audio->add_bus();
		audio->set_bus_name(music_bus, "Music");
	}
	InputMap *map = InputMap::get_singleton();
	map->add_action("panorama_test_jump");
	Ref<InputEventKey> space;
	space.instantiate();
	space->set_physical_keycode(Key::SPACE);
	map->action_add_event("panorama_test_jump", space);

	Dictionary video;
	video["max_fps"] = 77;
	video["resolution_scale"] = 0.75;
	video["msaa"] = "4x";
	Dictionary audio_values;
	audio_values["music"] = 0.5;
	audio_values["voice"] = 0.2; // There is no Voice bus: ignored.
	Dictionary controls;
	controls["panorama_test_jump"] = int64_t(Key::K);
	controls["ui_accept"] = int64_t(Key::K); // The engine's own ui_ actions are never rebound.
	Dictionary gameplay;
	gameplay["subtitles"] = false;
	Dictionary all;
	all["video"] = video;
	all["audio"] = audio_values;
	all["controls"] = controls;
	all["gameplay"] = gameplay;

	CHECK(PanoramaMenuSettings::apply_settings(all, path) == OK);
	CHECK(engine->get_max_fps() == 77);
	CHECK(root->get_scaling_3d_scale() == doctest::Approx(0.75));
	CHECK(root->get_msaa_3d() == Viewport::MSAA_4X);
	if (audio) {
		CHECK(audio->get_bus_volume_db(music_bus) == doctest::Approx(Math::linear_to_db(0.5)));
	}
	const List<Ref<InputEvent>> *events = map->action_get_events("panorama_test_jump");
	REQUIRE(events != nullptr);
	REQUIRE(events->size() == 1);
	Ref<InputEventKey> rebound = events->front()->get();
	REQUIRE(rebound.is_valid());
	CHECK(rebound->get_physical_keycode() == Key::K);
	for (const Ref<InputEvent> &e : *map->action_get_events("ui_accept")) {
		Ref<InputEventKey> key = e;
		CHECK(!(key.is_valid() && key->get_physical_keycode() == Key::K));
	}

	// The menus read the settings back: engine state plus what the engine does not report.
	Dictionary settings = PanoramaMenuSettings::get_settings(path);
	CHECK(int(Dictionary(settings["video"])["max_fps"]) == 77);
	CHECK(Dictionary(settings["video"])["msaa"] == "4x");
	CHECK(!bool(Dictionary(settings["gameplay"])["subtitles"]));
	Dictionary buses = Dictionary(settings["meta"])["buses"];
	CHECK(bool(buses["music"]) == (audio != nullptr));
	CHECK(!bool(buses["voice"]));
	Array listed = settings["controls"];
	bool found_jump = false;
	for (int i = 0; i < listed.size(); i++) {
		Dictionary entry = listed[i];
		CHECK(!String(entry["action"]).begins_with("ui_"));
		if (String(entry["action"]) == "panorama_test_jump") {
			found_jump = true;
			CHECK(PackedStringArray(entry["keys"]).has("K"));
			CHECK(int64_t(entry["keycode"]) == int64_t(Key::K));
		}
	}
	CHECK(found_jump);
	CHECK(Array(Dictionary(settings["meta"])["locales"]).size() >= 1);

	// The file holds what was applied, and applying it again (as PanoramaServer does at startup) restores it.
	Ref<ConfigFile> cfg;
	cfg.instantiate();
	REQUIRE(cfg->load(path) == OK);
	CHECK(int(cfg->get_value("video", "max_fps")) == 77);
	CHECK(int64_t(cfg->get_value("controls", "panorama_test_jump")) == int64_t(Key::K));
	CHECK(!cfg->has_section_key("controls", "ui_accept"));
	engine->set_max_fps(0);
	root->set_scaling_3d_scale(1.0);
	CHECK(PanoramaMenuSettings::apply_saved(path) == OK);
	CHECK(engine->get_max_fps() == 77);
	CHECK(root->get_scaling_3d_scale() == doctest::Approx(0.75));
	CHECK(PanoramaMenuSettings::apply_saved(path + ".missing") == ERR_FILE_NOT_FOUND);

	// Resetting the controls removes the saved bindings.
	CHECK(PanoramaMenuSettings::reset_controls(path) == OK);
	Ref<ConfigFile> after_reset;
	after_reset.instantiate();
	CHECK(after_reset->load(path) == OK);
	CHECK(!after_reset->has_section("controls"));
	CHECK(after_reset->has_section_key("video", "max_fps"));
	CHECK(!map->has_action("panorama_test_jump")); // Back to the project's bindings.

	engine->set_max_fps(old_fps);
	root->set_scaling_3d_scale(old_scale);
	root->set_msaa_3d(old_msaa);
	root->set_msaa_2d(old_msaa);
	if (audio) {
		audio->remove_bus(music_bus);
	}
}

} // namespace TestPanorama
