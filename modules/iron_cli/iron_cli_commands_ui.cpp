/**************************************************************************/
/* iron_cli_commands_ui.cpp                                               */
/**************************************************************************/
/*                         This file is part of:                          */
/*                             GODOT ENGINE                               */
/*                        https://godotengine.org                         */
/**************************************************************************/
/* Copyright (c) 2014-present Godot Engine contributors (see AUTHORS.md). */
/* Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.                  */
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

// Iron CLI: Panorama UI commands. Panorama is reached only through ClassDB/Engine reflection (fixed contract):
//   PanoramaServer (Engine singleton): validate_layout(path) -> Dictionary{ok, errors, warnings}, get_panel_types() ->
//     PackedStringArray, get_supported_css_properties() -> Dictionary, get_js_api() -> Dictionary.
//   PanoramaView (CanvasLayer): load_layout(path) -> Error, update_layout(Vector2i), dump_tree(bool) -> Dictionary,
//     run_script(js) -> Variant, render_to_image(Vector2i) -> Image (null when headless), get_errors() -> Array,
//     simulate_click(panel_id) -> bool, query(selector) -> Array of PanoramaPanel.
//   PanoramaServer.install_menu_kit(dir, overwrite) -> Error, get_menu_kit_files() -> PackedStringArray.

#include "iron_cli.h"
#include "iron_cli_util.h"

#include "core/config/engine.h"
#include "core/config/project_settings.h"
#include "core/io/dir_access.h"
#include "core/io/file_access.h"
#include "core/io/image.h"
#include "core/math/math_funcs.h"
#include "core/object/class_db.h"
#include "core/os/os.h"
#include "main/main.h"
#include "scene/gui/color_rect.h"
#include "scene/main/node.h"
#include "scene/main/scene_tree.h"
#include "scene/main/viewport.h"
#include "scene/main/window.h"
#include "servers/display/display_server.h"
#include "servers/rendering/rendering_server.h"

using namespace IronCLIArgs;

namespace {

const char *PANORAMA_MISSING = "panorama module not available";

bool _require_panorama(IronCLI::Result &r) {
	if (IronCLIUtil::panorama_available()) {
		return true;
	}
	Dictionary d;
	d["server_singleton"] = IronCLIUtil::panorama_server_name;
	d["view_class"] = IronCLIUtil::panorama_view_class;
	d["server_found"] = Engine::get_singleton()->has_singleton(IronCLIUtil::panorama_server_name);
	d["view_class_found"] = ClassDB::class_exists(IronCLIUtil::panorama_view_class);
	r.fail("unavailable", PANORAMA_MISSING, d);
	return false;
}

Variant _call(Object *p_object, const StringName &p_method, const Vector<Variant> &p_args, IronCLI::Result &r, bool &r_ok) {
	r_ok = false;
	if (!p_object->has_method(p_method)) {
		r.fail("unavailable", vformat("%s: %s.%s is missing (incompatible Panorama module)", PANORAMA_MISSING, p_object->get_class(), p_method));
		return Variant();
	}
	Vector<const Variant *> ptrs;
	for (int i = 0; i < p_args.size(); i++) {
		ptrs.push_back(&p_args[i]);
	}
	Callable::CallError ce;
	Variant ret = p_object->callp(p_method, ptrs.ptrw(), ptrs.size(), ce);
	if (ce.error != Callable::CallError::CALL_OK) {
		r.fail("call_failed", vformat("%s.%s failed (call error %d)", p_object->get_class(), p_method, ce.error));
		return Variant();
	}
	r_ok = true;
	return ret;
}

String _layout_path(const String &p_path) {
	String p = IronCLI::to_res_path(p_path);
	return p;
}

bool _layout_exists(const String &p_path) {
	// The embedded menu kit (panorama://menu_kit/main_menu.html, ...) is not on disk.
	if (p_path.begins_with("panorama://menu_kit/")) {
		return true;
	}
	return FileAccess::exists(p_path) || (p_path.begins_with("res://") && FileAccess::exists(ProjectSettings::get_singleton()->globalize_path(p_path)));
}

Vector2i _parse_size(const String &p_text, bool &r_ok) {
	Vector<String> parts = p_text.to_lower().split("x");
	r_ok = parts.size() == 2 && parts[0].is_valid_int() && parts[1].is_valid_int() && parts[0].to_int() > 0 && parts[1].to_int() > 0;
	return r_ok ? Vector2i(parts[0].to_int(), parts[1].to_int()) : Vector2i();
}

void _pump(int p_frames) {
	SceneTree *tree = SceneTree::get_singleton();
	for (int i = 0; i < p_frames; i++) {
		if (IronCLI::is_main_loop_active()) {
			if (Main::iteration()) {
				break;
			}
		} else if (tree) {
			tree->physics_process(1.0 / 60.0);
			tree->process(1.0 / 60.0);
		}
	}
}

// A loaded PanoramaView attached to the SceneTree root; freed on scope exit.
struct OpenView {
	Node *view = nullptr;
	~OpenView() {
		if (view) {
			if (view->is_inside_tree()) {
				view->get_parent()->remove_child(view);
			}
			memdelete(view);
		}
	}
};

bool _open_view(const IronCLI::Invocation &p_inv, OpenView &r_view, Vector2i &r_size, String &r_layout, IronCLI::Result &r) {
	if (!_require_panorama(r)) {
		return false;
	}
	r_layout = _layout_path(str(p_inv, "layout"));
	if (!_layout_exists(r_layout)) {
		r.fail("not_found", "Layout not found: " + r_layout);
		return false;
	}
	bool size_ok = false;
	r_size = _parse_size(str(p_inv, "size", "1280x720"), size_ok);
	if (!size_ok) {
		r.fail("usage", "--size must look like 1280x720");
		return false;
	}
	Object *obj = ClassDB::instantiate(IronCLIUtil::panorama_view_class);
	Node *view = Object::cast_to<Node>(obj);
	if (!view) {
		if (obj && !obj->is_ref_counted()) {
			memdelete(obj);
		}
		r.fail("unavailable", String(PANORAMA_MISSING) + ": " + IronCLIUtil::panorama_view_class + " is not a Node");
		return false;
	}
	r_view.view = view;
	SceneTree *tree = SceneTree::get_singleton();
	if (!tree) {
		r.fail("internal", "No SceneTree");
		return false;
	}
	tree->get_root()->add_child(view);
	bool ok = false;
	Variant err = _call(view, "load_layout", { r_layout }, r, ok);
	if (!ok) {
		return false;
	}
	if (int(err) != OK) {
		Dictionary d;
		bool e_ok = false;
		d["errors"] = _call(view, "get_errors", {}, r, e_ok);
		r.result = d;
		r.fail("failed", vformat("load_layout(%s) failed with error %d", r_layout, int(err)), d);
		return false;
	}
	_call(view, "update_layout", { r_size }, r, ok);
	if (!ok) {
		return false;
	}
	_pump(int(integer(p_inv, "frames", 2)));
	Array clicks = p_inv.args.get("click", Array());
	for (int i = 0; i < clicks.size(); i++) {
		Variant clicked = _call(view, "simulate_click", { clicks[i] }, r, ok);
		if (!ok) {
			return false;
		}
		if (!bool(clicked)) {
			r.fail("not_found", "simulate_click: no clickable panel with id '" + String(clicks[i]) + "'");
			return false;
		}
		_pump(1);
	}
	return true;
}

Array _view_errors(Node *p_view, IronCLI::Result &r) {
	bool ok = false;
	Variant e = _call(p_view, "get_errors", {}, r, ok);
	return ok ? Array(e) : Array();
}

// ---------------------------------------------------------------------------- server-side commands

void cmd_ui_validate(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	if (!_require_panorama(r)) {
		return;
	}
	String layout = _layout_path(str(p_inv, "layout"));
	if (!_layout_exists(layout)) {
		r.fail("not_found", "Layout not found: " + layout);
		return;
	}
	bool ok = false;
	Variant v = _call(IronCLIUtil::panorama_server(), "validate_layout", { layout }, r, ok);
	if (!ok) {
		return;
	}
	Dictionary d = v;
	d["layout"] = layout;
	r.result = d;
	if (!bool(d.get("ok", false))) {
		r.fail("failed", vformat("%s has %d error(s)", layout, Array(d.get("errors", Array())).size()));
	}
}

void cmd_ui_install_menus(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	if (!_require_panorama(r)) {
		return;
	}
	String dir = str(p_inv, "dir", "res://ui/menus");
	dir = IronCLI::to_res_path(dir);
	bool overwrite = boolean(p_inv, "overwrite");
	bool ok = false;
	Variant err = _call(IronCLIUtil::panorama_server(), "install_menu_kit", { dir, overwrite }, r, ok);
	if (!ok) {
		return;
	}
	Variant files = _call(IronCLIUtil::panorama_server(), "get_menu_kit_files", {}, r, ok);
	if (!ok) {
		return;
	}
	Dictionary d;
	d["dir"] = dir;
	d["overwrite"] = overwrite;
	d["files"] = files;
	if (dir.simplify_path().trim_suffix("/") != "res://ui/menus") {
		d["warning"] = "PanoramaGameMenu only reads overrides from res://ui/menus; files installed in " + dir + " are not used by the game menus.";
	}
	r.result = d;
	if (int(err) != OK) {
		r.fail("failed", vformat("Could not install the menu kit in %s (error %d)", dir, int(err)));
	}
}

void _server_query(const StringName &p_method, const String &p_key, IronCLI::Result &r) {
	if (!_require_panorama(r)) {
		return;
	}
	bool ok = false;
	Variant v = _call(IronCLIUtil::panorama_server(), p_method, {}, r, ok);
	if (!ok) {
		return;
	}
	Dictionary d;
	d[p_key] = v;
	if (v.get_type() == Variant::PACKED_STRING_ARRAY || v.get_type() == Variant::ARRAY) {
		d["count"] = Array(v).size();
	} else if (v.get_type() == Variant::DICTIONARY) {
		d["count"] = Dictionary(v).size();
	}
	r.result = d;
}

void cmd_ui_types(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	_server_query("get_panel_types", "panel_types", r);
}

void cmd_ui_css(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	_server_query("get_supported_css_properties", "properties", r);
}

void cmd_ui_jsapi(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	_server_query("get_js_api", "api", r);
}

// ---------------------------------------------------------------------------- view commands

void cmd_ui_dump(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	OpenView view;
	Vector2i size;
	String layout;
	if (!_open_view(p_inv, view, size, layout, r)) {
		return;
	}
	bool ok = false;
	Variant tree = _call(view.view, "dump_tree", { boolean(p_inv, "computed-styles") }, r, ok);
	if (!ok) {
		return;
	}
	Dictionary out;
	out["layout"] = layout;
	out["size"] = size;
	out["tree"] = tree;
	out["errors"] = _view_errors(view.view, r);
	r.result = out;
}

void cmd_ui_eval(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	OpenView view;
	Vector2i size;
	String layout;
	if (!_open_view(p_inv, view, size, layout, r)) {
		return;
	}
	String js = str(p_inv, "script");
	if (js.begins_with("@")) {
		String file = js.substr(1);
		if (!FileAccess::exists(file) && !FileAccess::exists(IronCLI::to_global_path(file))) {
			r.fail("not_found", "Script file not found: " + file);
			return;
		}
		js = FileAccess::get_file_as_string(FileAccess::exists(file) ? file : IronCLI::to_global_path(file));
	}
	bool ok = false;
	Variant value = _call(view.view, "run_script", { js }, r, ok);
	if (!ok) {
		return;
	}
	_pump(1);
	Dictionary out;
	out["layout"] = layout;
	out["value"] = value;
	Array errors = _view_errors(view.view, r);
	out["errors"] = errors;
	if (has(p_inv, "query")) {
		Variant panels = _call(view.view, "query", { str(p_inv, "query") }, r, ok);
		if (!ok) {
			return;
		}
		Array described;
		Array list = panels;
		for (int i = 0; i < list.size(); i++) {
			Object *panel = list[i];
			Dictionary pd = IronCLI::to_json(list[i]);
			if (panel && panel->has_method("get_id")) {
				pd["id"] = panel->call("get_id");
			}
			described.push_back(pd);
		}
		out["query"] = described;
	}
	if (boolean(p_inv, "dump")) {
		out["tree"] = _call(view.view, "dump_tree", { false }, r, ok);
	}
	r.result = out;
}

void _render_here(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	OpenView view;
	Vector2i size;
	String layout;
	if (!_open_view(p_inv, view, size, layout, r)) {
		return;
	}
	_pump(int(integer(p_inv, "frames", 2)));
	bool ok = false;
	Variant img_v = _call(view.view, "render_to_image", { size }, r, ok);
	if (!ok) {
		return;
	}
	Ref<Image> img = img_v;
	if (img.is_null() || img->is_empty()) {
		r.fail("unavailable", "render_to_image returned no image (no renderer in this process)");
		return;
	}
	String out_path = str(p_inv, "output");
	if (out_path.is_relative_path() && !out_path.begins_with("res://") && !out_path.begins_with("user://")) {
		out_path = OS::get_singleton()->get_cwd().path_join(out_path);
	}
	if (out_path.begins_with("res://") || out_path.begins_with("user://")) {
		out_path = ProjectSettings::get_singleton()->globalize_path(out_path);
	}
	DirAccess::make_dir_recursive_absolute(out_path.get_base_dir());
	Error err = img->save_png(out_path);
	if (err != OK) {
		r.fail("io_error", "Failed to write " + out_path);
		return;
	}
	Dictionary out;
	out["layout"] = layout;
	out["output"] = out_path;
	out["size"] = Vector2i(img->get_width(), img->get_height());
	out["errors"] = _view_errors(view.view, r);
	out["renderer"] = OS::get_singleton()->get_current_rendering_method();
	out.merge(IronCLIUtil::rendering_info(str(p_inv, "requested-driver")), true);
	r.result = out;
}

void cmd_ui_render_child(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	_render_here(p_inv, r);
}

void cmd_ui_render(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	if (!_require_panorama(r)) {
		return;
	}
	String layout = _layout_path(str(p_inv, "layout"));
	if (!_layout_exists(layout)) {
		r.fail("not_found", "Layout not found: " + layout);
		return;
	}
	bool size_ok = false;
	(void)_parse_size(str(p_inv, "size", "1280x720"), size_ok);
	if (!size_ok) {
		r.fail("usage", "--size must look like 1280x720");
		return;
	}
	// The CLI host is headless; a hidden --background child owns a real renderer.
	String output = str(p_inv, "output");
	if (output.is_relative_path() && !output.begins_with("res://") && !output.begins_with("user://")) {
		output = OS::get_singleton()->get_cwd().path_join(output);
	}
	List<String> args = IronCLI::silent_engine_args(true);
	if (IronCLI::is_project_loaded()) {
		args.push_back("--path");
		args.push_back(IronCLI::get_project_dir());
	}
	for (const String &a : IronCLIUtil::rendering_driver_args(str(p_inv, "rendering-driver"))) {
		args.push_back(a);
	}
	args.push_back("--cli");
	args.push_back("--format");
	args.push_back("json");
	args.push_back("__ui-render");
	args.push_back(layout);
	args.push_back(output);
	args.push_back("--size");
	args.push_back(str(p_inv, "size", "1280x720"));
	if (has(p_inv, "rendering-driver")) {
		args.push_back("--requested-driver");
		args.push_back(str(p_inv, "rendering-driver"));
	}
	args.push_back("--frames");
	args.push_back(itos(integer(p_inv, "frames", 2)));
	Array clicks = p_inv.args.get("click", Array());
	for (int i = 0; i < clicks.size(); i++) {
		args.push_back("--click");
		args.push_back(clicks[i]);
	}
	IronCLI::ProcessOptions po;
	po.timeout_sec = number(p_inv, "timeout", 120);
	IronCLI::ProcessResult pr = IronCLI::run_process(IronCLI::get_engine_path(), args, po);
	Variant env = IronCLIUtil::last_envelope(pr.out);
	if (env.get_type() != Variant::DICTIONARY) {
		r.result = IronCLI::process_result_to_dict(pr);
		r.fail(pr.timed_out ? "timeout" : "process_failed", "The render child produced no result (no GPU session or display?)");
		return;
	}
	Dictionary e = env;
	if (!bool(e["ok"])) {
		Dictionary err = e["error"];
		r.result = e.get("result", Variant());
		r.fail_exit(err["code"], err["message"], err["exit_code"], err.get("details", Variant()));
		return;
	}
	Dictionary out = e["result"];
	out["child_duration_ms"] = Math::round(pr.duration_ms);
	IronCLIUtil::add_rendering_fallback_warnings(out, pr.err + "\n" + pr.out);
	r.result = out;
}

// ---------------------------------------------------------------------------- render probe (doctor --render)

void cmd_render_probe(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	Dictionary out;
	out["display_driver"] = DisplayServer::get_singleton() ? DisplayServer::get_singleton()->get_name() : String();
	out["rendering_driver"] = OS::get_singleton()->get_current_rendering_driver_name();
	out["rendering_method"] = OS::get_singleton()->get_current_rendering_method();
	RenderingServer *rs = RenderingServer::get_singleton();
	if (rs) {
		out["adapter"] = rs->get_video_adapter_name();
		out["vendor"] = rs->get_video_adapter_vendor();
		out["backend"] = rs->get_video_adapter_backend();
		out["api_version"] = rs->get_video_adapter_api_version();
	}
	if (String(out["display_driver"]) == "headless") {
		r.result = out;
		r.fail("unavailable", "Headless display: nothing to render (run with --background)");
		return;
	}
	SubViewport *vp = memnew(SubViewport);
	vp->set_size(Vector2i(32, 32));
	vp->set_update_mode(SubViewport::UPDATE_ALWAYS);
	ColorRect *rect = memnew(ColorRect);
	rect->set_color(Color(1, 0, 0, 1));
	rect->set_size(Vector2(32, 32));
	vp->add_child(rect);
	SceneTree::get_singleton()->get_root()->add_child(vp);
	_pump(4);
	Ref<Image> img = vp->get_texture().is_valid() ? vp->get_texture()->get_image() : Ref<Image>();
	bool rendered = img.is_valid() && !img->is_empty() && img->get_pixel(16, 16).r > 0.9f;
	out["rendered"] = rendered;
	vp->get_parent()->remove_child(vp);
	memdelete(vp);
	r.result = out;
	if (!rendered) {
		r.fail("unavailable", "The renderer produced no frame");
	}
}

} // namespace

void iron_cli_register_ui_commands() {
	const String doc = "Drives the Panorama UI module through reflection. When the module is not compiled in, every ui command fails with `unavailable: panorama module not available`. Layout paths may be res:// or filesystem paths.";
	auto size_flag = []() { return flag("size", IronCLI::ARG_STRING, "Viewport size WIDTHxHEIGHT.", "1280x720"); };
	auto frames_flag = []() { return flag("frames", IronCLI::ARG_INT, "Frames to process after loading (layout, scripts, transitions).", 2); };
	auto click_flag = []() { return flag("click", IronCLI::ARG_LIST, "Simulate a click on this panel id before the action (repeatable)."); };
	{
		IronCLI::CommandSpec c;
		c.name = "ui validate";
		c.group = "ui";
		c.summary = "Validate a Panorama layout (XML, CSS, scripts) without rendering.";
		c.description = doc;
		c.positionals.push_back(pos("layout", IronCLI::ARG_PATH, "Layout file."));
		c.examples.push_back("iron ui validate res://ui/hud.xml");
		c.output = "{ok, errors, warnings, layout}; fails (exit 1) when ok is false.";
		c.handler = cmd_ui_validate;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "ui dump";
		c.group = "ui";
		c.summary = "Load a layout headless and dump the panel tree (optionally with computed styles).";
		c.description = doc;
		c.positionals.push_back(pos("layout", IronCLI::ARG_PATH, "Layout file."));
		c.flags.push_back(flag("computed-styles", IronCLI::ARG_BOOL, "Include computed styles per panel."));
		c.flags.push_back(size_flag());
		c.flags.push_back(frames_flag());
		c.flags.push_back(click_flag());
		c.examples.push_back("iron ui dump res://ui/hud.xml --computed-styles --size 1920x1080");
		c.output = "{layout, size, tree, errors}";
		c.handler = cmd_ui_dump;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "ui eval";
		c.group = "ui";
		c.summary = "Load a layout headless and run JavaScript in its context; return the value.";
		c.description = doc + " Pass @file.js to read the script from a file.";
		c.positionals.push_back(pos("layout", IronCLI::ARG_PATH, "Layout file."));
		c.positionals.push_back(pos("script", IronCLI::ARG_STRING, "JavaScript source, or @path/to/file.js."));
		c.flags.push_back(flag("query", IronCLI::ARG_STRING, "After the script, return the panels matching this selector."));
		c.flags.push_back(flag("dump", IronCLI::ARG_BOOL, "Also return the panel tree after the script."));
		c.flags.push_back(size_flag());
		c.flags.push_back(frames_flag());
		c.flags.push_back(click_flag());
		c.examples.push_back("iron ui eval res://ui/menu.xml '$(\"#Title\").text'");
		c.examples.push_back("iron ui eval res://ui/menu.xml @tests/menu_check.js --click PlayButton");
		c.output = "{layout, value, errors, query?, tree?}";
		c.handler = cmd_ui_eval;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "ui render";
		c.group = "ui";
		c.summary = "Render a layout to a PNG in a hidden --background child (real renderer, no visible window).";
		c.description = doc;
		c.positionals.push_back(pos("layout", IronCLI::ARG_PATH, "Layout file."));
		c.positionals.push_back(pos("output", IronCLI::ARG_PATH, "PNG file to write."));
		c.flags.push_back(size_flag());
		c.flags.push_back(frames_flag());
		c.flags.push_back(click_flag());
		c.flags.push_back(flag("rendering-driver", IronCLI::ARG_STRING, "Rendering driver of the render child (opengl3, opengl3_es, opengl3_angle, vulkan, metal), instead of the project's. The result reports the driver and backend that were really used."));
		c.flags.push_back(flag("timeout", IronCLI::ARG_FLOAT, "Kill the render child after this many seconds.", 120));
		c.examples.push_back("iron ui render res://ui/hud.xml hud.png --size 1920x1080");
		c.output = "{layout, output, size, errors, renderer, requested_driver, driver, fell_back, backend, adapter, vendor, api_version, warnings?, fallback_reason?, child_duration_ms}";
		c.handler = cmd_ui_render;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "ui install-menus";
		c.group = "ui";
		c.summary = "Copy the Panorama menu kit (HTML, CSS, JS of the game menus) into the project.";
		c.description = doc + " PanoramaGameMenu uses the project's copy of a kit file when it exists, but only in res://ui/menus (other directories are copied with a warning). Existing files are kept unless --overwrite is given.";
		c.positionals.push_back(pos("dir", IronCLI::ARG_PATH, "Target directory.", false, "res://ui/menus"));
		c.flags.push_back(flag("overwrite", IronCLI::ARG_BOOL, "Replace files that already exist."));
		c.examples.push_back("iron ui install-menus");
		c.examples.push_back("iron ui install-menus res://ui/menus --overwrite");
		c.output = "{dir, overwrite, files, warning?}";
		c.handler = cmd_ui_install_menus;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "ui types";
		c.group = "ui";
		c.summary = "Panel types known to Panorama.";
		c.description = doc;
		c.examples.push_back("iron ui types");
		c.output = "{panel_types, count}";
		c.handler = cmd_ui_types;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "ui css";
		c.group = "ui";
		c.summary = "CSS properties Panorama supports.";
		c.description = doc;
		c.examples.push_back("iron ui css");
		c.output = "{properties, count}";
		c.handler = cmd_ui_css;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "ui jsapi";
		c.group = "ui";
		c.summary = "The JavaScript API exposed to Panorama layouts.";
		c.description = doc;
		c.examples.push_back("iron ui jsapi");
		c.output = "{api, count}";
		c.handler = cmd_ui_jsapi;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "__ui-render";
		c.group = "internal";
		c.summary = "Render child entry point (runs with --background).";
		c.internal = true;
		c.positionals.push_back(pos("layout", IronCLI::ARG_PATH, "Layout file."));
		c.positionals.push_back(pos("output", IronCLI::ARG_PATH, "PNG file."));
		c.flags.push_back(size_flag());
		c.flags.push_back(frames_flag());
		c.flags.push_back(click_flag());
		c.flags.push_back(flag("requested-driver", IronCLI::ARG_STRING, "The --rendering-driver the parent started this child with (reported as requested_driver)."));
		c.handler = cmd_ui_render_child;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "__render-probe";
		c.group = "internal";
		c.summary = "Renderer probe (runs with --background).";
		c.internal = true;
		c.handler = cmd_render_probe;
		IronCLI::add_command(c);
	}
}
