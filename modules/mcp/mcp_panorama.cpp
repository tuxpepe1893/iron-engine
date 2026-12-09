/**************************************************************************/
/*  mcp_panorama.cpp                                                      */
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

// MCP tool "ui_action": inspect and drive Panorama UI views (modules/panorama) in the editor or
// in a running game connected through the MCP bridge.
#include "mcp_tools.h"

#include "core/variant/variant.h"

#include "modules/modules_enabled.gen.h"

#ifdef MODULE_PANORAMA_ENABLED

#include "mcp_bridge.h"
#include "mcp_types.h"

#include "core/config/engine.h"
#include "core/crypto/crypto_core.h"
#include "core/io/image.h"
#include "core/io/json.h"
#include "core/object/callable_mp.h"
#include "core/object/object.h"
#include "core/os/os.h"
#include "scene/main/scene_tree.h"
#include "scene/main/viewport.h"
#include "scene/main/window.h"

#include "modules/panorama/panorama_panel.h"
#include "modules/panorama/panorama_server.h"
#include "modules/panorama/panorama_view.h"

static ObjectID mcp_panorama_view_id;
static Array mcp_panorama_js_events;

static void _record_js_event(const String &p_name, const Variant &p_data) {
	Dictionary e;
	e["name"] = p_name;
	e["data"] = p_data;
	mcp_panorama_js_events.push_back(e);
}

void MCPTools::add_ui_action_tool_definition(Array &r_tools) {
	Dictionary props;
	props["action"] = MCPSchemaBuilder::make_enum_property("What to do. panel_types, css_properties and js_api describe what layouts can use.", Vector<String>({ "list_views", "load_layout", "validate", "dump_tree", "query", "set_class", "set_style", "set_text", "run_js", "dispatch_event", "send_event", "simulate_click", "capture", "panel_types", "css_properties", "js_api" }));
	props["context"] = MCPSchemaBuilder::make_enum_property("editor (default) or game (the running game connected through the bridge)", Vector<String>({ "editor", "game" }));
	props["timeout"] = MCPSchemaBuilder::make_number_property("context=game: seconds to wait for the game's reply (default 5, at most 120)");
	props["view"] = MCPSchemaBuilder::make_string_property("Which PanoramaView: index from list_views, node path, or instance id. Default: the first view (load_layout creates one when none exists)");
	props["path"] = MCPSchemaBuilder::make_string_property("Layout XML or HTML path (res://... or panorama://menu_kit/...) for load_layout and validate");
	props["panel_id"] = MCPSchemaBuilder::make_string_property("Panel id (without #)");
	props["selector"] = MCPSchemaBuilder::make_string_property("CSS selector for query, or instead of panel_id for set_class/set_style/set_text");
	props["class"] = MCPSchemaBuilder::make_string_property("CSS class for set_class");
	props["mode"] = MCPSchemaBuilder::make_string_property("set_class: add (default), remove or toggle");
	props["property"] = MCPSchemaBuilder::make_string_property("CSS property for set_style (empty value removes it)");
	props["value"] = MCPSchemaBuilder::make_string_property("CSS value for set_style");
	props["text"] = MCPSchemaBuilder::make_string_property("Text for set_text");
	props["source"] = MCPSchemaBuilder::make_string_property("JavaScript for run_js (runs in the view's root layout context)");
	props["event"] = MCPSchemaBuilder::make_string_property("Event name for dispatch_event (e.g. Activated, AddStyle, onactivate)");
	props["name"] = MCPSchemaBuilder::make_string_property("Game event name for send_event (GameEvents.Subscribe listeners)");
	props["data"] = MCPSchemaBuilder::make_object_property("Game event payload for send_event");
	props["args"] = MCPSchemaBuilder::make_array_property("Event arguments for dispatch_event");
	props["styles"] = MCPSchemaBuilder::make_boolean_property("dump_tree: include computed styles");
	props["width"] = MCPSchemaBuilder::make_number_property("capture: image width (default: the view size)");
	props["height"] = MCPSchemaBuilder::make_number_property("capture: image height");
	Array required;
	required.push_back("action");
	Dictionary tool;
	tool["name"] = "ui_action";
	tool["description"] = "Inspect and drive Panorama UI (XML layouts + CSS + JavaScript, rendered by PanoramaView nodes). Load and validate layouts, dump the panel tree with rects and computed styles, query panels by CSS selector, change classes/styles/text, run JavaScript, dispatch panel events, send GameEvents, simulate clicks, and capture a PNG. Use context=game to act on the running game through the bridge. panel_types, css_properties and js_api describe what layouts can use.";
	tool["inputSchema"] = MCPSchemaBuilder::make_object_schema(props, required);
	tool["annotations"] = MCPSchemaBuilder::make_tool_annotations(false, false, false, false);
	r_tools.push_back(tool);
}

static String _to_json(const Variant &p_value) {
	return JSON::stringify(p_value, "  ", false);
}

static PanoramaView *_create_view() {
	SceneTree *st = Object::cast_to<SceneTree>(OS::get_singleton()->get_main_loop());
	if (!st || !st->get_root()) {
		return nullptr;
	}
	PanoramaView *view = memnew(PanoramaView);
	view->set_name("MCPPanoramaView");
	if (Engine::get_singleton()->is_editor_hint()) {
		// In the editor the view lives in its own SubViewport so it never draws over the editor UI.
		SubViewport *vp = memnew(SubViewport);
		vp->set_name("MCPPanoramaViewport");
		vp->set_size(Size2i(1152, 648));
		vp->set_update_mode(SubViewport::UPDATE_DISABLED);
		vp->add_child(view);
		view->set_run_scripts_in_editor(true);
		st->get_root()->add_child(vp);
	} else {
		st->get_root()->add_child(view);
	}
	mcp_panorama_view_id = view->get_instance_id();
	return view;
}

static PanoramaView *_find_view(const Dictionary &p_args, bool p_create, String &r_error) {
	PanoramaServer *server = PanoramaServer::get_singleton();
	if (!server) {
		r_error = "PanoramaServer is not available";
		return nullptr;
	}
	LocalVector<PanoramaView *> views = server->get_view_list();
	String which = p_args.get("view", "");
	if (!which.is_empty()) {
		if (which.is_valid_int() && which.to_int() >= 0 && which.to_int() < int64_t(views.size())) {
			return views[which.to_int()];
		}
		for (PanoramaView *v : views) {
			if (String(v->get_path()) == which || v->get_name() == which || String::num_uint64(uint64_t(v->get_instance_id())) == which) {
				return v;
			}
		}
		r_error = "No PanoramaView matches '" + which + "' (see list_views)";
		return nullptr;
	}
	PanoramaView *own = ObjectDB::get_instance<PanoramaView>(mcp_panorama_view_id);
	if (Engine::get_singleton()->is_editor_hint()) {
		// In the editor, use the tool's own view rather than the Panorama dock preview.
		if (own) {
			return own;
		}
		if (p_create) {
			PanoramaView *v = _create_view();
			if (!v) {
				r_error = "Cannot create a PanoramaView (no SceneTree)";
			}
			return v;
		}
	}
	if (!views.is_empty()) {
		return views[0];
	}
	if (own) {
		return own;
	}
	if (p_create) {
		PanoramaView *v = _create_view();
		if (!v) {
			r_error = "Cannot create a PanoramaView (no SceneTree)";
		}
		return v;
	}
	r_error = "No PanoramaView exists; use load_layout first";
	return nullptr;
}

static Array _target_panels(PanoramaView *p_view, const Dictionary &p_args, String &r_error) {
	Array panels;
	String id = p_args.get("panel_id", "");
	String selector = p_args.get("selector", "");
	if (!id.is_empty()) {
		Ref<PanoramaPanel> p = p_view->find_panel(id);
		if (p.is_valid()) {
			panels.push_back(p);
		} else {
			r_error = "No panel with id '" + id + "'";
		}
	} else if (!selector.is_empty()) {
		panels = p_view->query(selector);
		if (panels.is_empty()) {
			r_error = "No panel matches '" + selector + "'";
		}
	} else {
		r_error = "Pass panel_id or selector";
	}
	return panels;
}

static Dictionary _panel_summary(const Ref<PanoramaPanel> &p_panel) {
	Dictionary d = p_panel->dump(false);
	d.erase("children");
	d["child_count"] = p_panel->get_children().size();
	return d;
}

static MCPTools::ToolResult _ui_action_on_view(PanoramaView *view, const String &action, const Dictionary &p_args, Dictionary &out);

MCPTools::ToolResult MCPTools::tool_ui_action(const Dictionary &p_args) {
	ToolResult result;
	if (String(p_args.get("context", "editor")) == "game") {
		MCPBridge *bridge = MCPBridge::get_singleton();
		if (!bridge) {
			result.set_error("MCP bridge is not available", "unavailable");
			return result;
		}
		return _bridge_result(bridge->send_command("ui_action", p_args, true, _bridge_timeout(p_args)));
	}

	String action = p_args.get("action", "");
	PanoramaServer *server = PanoramaServer::get_singleton();
	if (!server) {
		result.set_error("PanoramaServer is not available", "unavailable");
		return result;
	}

	// Actions that need no view.
	if (action == "validate") {
		String path = p_args.get("path", "");
		if (path.is_empty()) {
			result.set_error("validate needs path", "invalid_value");
			return result;
		}
		Dictionary r = server->validate_layout(path);
		result.add_text(_to_json(r));
		result.success = bool(r["ok"]);
		return result;
	}
	if (action == "panel_types") {
		result.add_text(_to_json(server->get_panel_types()));
		return result;
	}
	if (action == "css_properties") {
		result.add_text(_to_json(server->get_supported_css_properties()));
		return result;
	}
	if (action == "js_api") {
		result.add_text(_to_json(server->get_js_api()));
		return result;
	}
	if (action == "list_views") {
		Array list;
		LocalVector<PanoramaView *> views = server->get_view_list();
		for (uint32_t i = 0; i < views.size(); i++) {
			Dictionary d;
			d["index"] = i;
			d["name"] = views[i]->get_name();
			d["path"] = views[i]->is_inside_tree() ? String(views[i]->get_path()) : String();
			d["instance_id"] = String::num_uint64(uint64_t(views[i]->get_instance_id()));
			d["layout"] = views[i]->get_layout();
			d["error_count"] = views[i]->get_errors().size();
			list.push_back(d);
		}
		result.add_text(_to_json(list));
		return result;
	}

	String error;
	PanoramaView *view = _find_view(p_args, action == "load_layout", error);
	if (!view) {
		result.set_error(error, "not_found");
		return result;
	}
	ObjectID view_id = view->get_instance_id();
	int errors_before = view->get_errors().size();
	Dictionary out;
	// Report the GameEvents.SendCustomGameEventToServer calls that JavaScript makes during the action.
	mcp_panorama_js_events.clear();
	Callable recorder = callable_mp_static(&_record_js_event);
	view->connect("js_event", recorder);
	MCPTools::ToolResult r = _ui_action_on_view(view, action, p_args, out);
	view = ObjectDB::get_instance<PanoramaView>(view_id);
	if (view && view->is_connected("js_event", recorder)) {
		view->disconnect("js_event", recorder);
	}
	if (!r.success || !r.content.is_empty()) {
		return r;
	}
	if (!mcp_panorama_js_events.is_empty()) {
		out["js_events"] = mcp_panorama_js_events.duplicate(true);
		mcp_panorama_js_events.clear();
	}
	if (view) {
		Array errors = view->get_errors();
		Array new_errors;
		for (int i = errors_before; i < errors.size(); i++) {
			new_errors.push_back(errors[i]);
		}
		if (!new_errors.is_empty()) {
			out["errors"] = new_errors;
		}
	}
	result.add_text(_to_json(out));
	if (action == "load_layout" && !bool(out.get("ok", false))) {
		result.success = false;
		result.error_code = "invalid_value";
		result.error_message = "The layout failed to load; the reply lists the errors";
	}
	return result;
}

// Runs one view action. Returns a result with content only for errors and images; otherwise fills r_out.
static MCPTools::ToolResult _ui_action_on_view(PanoramaView *view, const String &action, const Dictionary &p_args, Dictionary &out) {
	MCPTools::ToolResult result;
	String error;

	if (action == "load_layout") {
		String path = p_args.get("path", "");
		if (path.is_empty()) {
			result.set_error("load_layout needs path", "invalid_value");
			return result;
		}
		Error err = view->load_layout(path);
		out["ok"] = err == OK;
		out["layout"] = path;
		out["view"] = view->is_inside_tree() ? String(view->get_path()) : String();
		Ref<PanoramaPanel> root = view->get_root_panel();
		if (root.is_valid()) {
			out["root"] = _panel_summary(root);
		}
	} else if (action == "dump_tree") {
		String id = p_args.get("panel_id", "");
		bool styles = p_args.get("styles", false);
		if (!id.is_empty()) {
			Ref<PanoramaPanel> p = view->find_panel(id);
			if (p.is_null()) {
				result.set_error("No panel with id '" + id + "'", "not_found");
				return result;
			}
			out = p->dump(styles);
		} else {
			out = view->dump_tree(styles);
		}
	} else if (action == "query") {
		String selector = p_args.get("selector", "");
		if (selector.is_empty()) {
			result.set_error("query needs selector", "invalid_value");
			return result;
		}
		view->update_layout();
		Array panels = view->query(selector);
		Array list;
		for (int i = 0; i < panels.size(); i++) {
			list.push_back(_panel_summary(panels[i]));
		}
		out["count"] = list.size();
		out["panels"] = list;
	} else if (action == "set_class" || action == "set_style" || action == "set_text") {
		Array panels = _target_panels(view, p_args, error);
		if (panels.is_empty()) {
			result.set_error(error, "not_found");
			return result;
		}
		for (int i = 0; i < panels.size(); i++) {
			Ref<PanoramaPanel> p = panels[i];
			if (action == "set_class") {
				String cls = p_args.get("class", "");
				String mode = p_args.get("mode", "add");
				if (cls.is_empty()) {
					result.set_error("set_class needs class", "invalid_value");
					return result;
				}
				if (mode == "remove") {
					p->remove_class(cls);
				} else if (mode == "toggle") {
					p->toggle_class(cls);
				} else {
					p->add_class(cls);
				}
			} else if (action == "set_style") {
				String property = p_args.get("property", "");
				if (property.is_empty()) {
					result.set_error("set_style needs property", "invalid_value");
					return result;
				}
				p->set_style(property, p_args.get("value", ""));
			} else {
				p->set_text(p_args.get("text", ""));
			}
		}
		view->update_layout();
		Array list;
		for (int i = 0; i < panels.size(); i++) {
			Ref<PanoramaPanel> p = panels[i];
			if (p->is_valid()) {
				list.push_back(_panel_summary(p));
			}
		}
		out["panels"] = list;
	} else if (action == "run_js") {
		String source = p_args.get("source", "");
		Variant r = view->run_script(source);
		out["result"] = r.get_type() == Variant::OBJECT ? Variant(String(r)) : r;
	} else if (action == "dispatch_event") {
		String event = p_args.get("event", "");
		if (event.is_empty()) {
			result.set_error("dispatch_event needs event", "invalid_value");
			return result;
		}
		view->dispatch_event(event, p_args.get("panel_id", ""), p_args.get("args", Array()));
		out["dispatched"] = event;
	} else if (action == "send_event") {
		String name = p_args.get("name", "");
		if (name.is_empty()) {
			result.set_error("send_event needs name", "invalid_value");
			return result;
		}
		view->send_event(name, p_args.get("data", Variant()));
		out["sent"] = name;
	} else if (action == "simulate_click") {
		String id = p_args.get("panel_id", "");
		if (id.is_empty()) {
			result.set_error("simulate_click needs panel_id", "invalid_value");
			return result;
		}
		out["clicked"] = view->simulate_click(id);
	} else if (action == "capture") {
		Vector2i size(int(p_args.get("width", 0)), int(p_args.get("height", 0)));
		Ref<Image> img = view->render_to_image(size);
		if (img.is_null()) {
			result.set_error("Capture failed: rendering is unavailable (headless or dummy renderer). For a game, start it with project_config run render=background (or window); there must be a display, e.g. xvfb-run", "unavailable");
			return result;
		}
		Vector<uint8_t> png = img->save_png_to_buffer();
		Dictionary image;
		image["type"] = "image";
		image["data"] = CryptoCore::b64_encode_str(png.ptr(), png.size());
		image["mimeType"] = "image/png";
		result.content.push_back(image);
		result.add_text(vformat("Captured %dx%d", img->get_width(), img->get_height()));
		return result;
	} else {
		result.set_error("Unknown ui_action: " + action, "unknown_action");
		return result;
	}

	return result;
}

#endif // MODULE_PANORAMA_ENABLED
