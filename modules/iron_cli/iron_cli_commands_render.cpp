/**************************************************************************/
/* iron_cli_commands_render.cpp                                           */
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


// Iron CLI: `render` (one-shot scene screenshot). Like `ui render`, the parent is a headless CLI process and a hidden
// --background child owns the real renderer.

#include "iron_cli.h"
#include "iron_cli_util.h"

#include "core/config/project_settings.h"
#include "core/io/dir_access.h"
#include "core/io/image.h"
#include "core/io/resource_loader.h"
#include "core/math/aabb.h"
#include "core/os/os.h"
#include "main/main.h"
#include "scene/3d/camera_3d.h"
#include "scene/3d/light_3d.h"
#include "scene/3d/visual_instance_3d.h"
#include "scene/2d/camera_2d.h"
#include "scene/main/node.h"
#include "scene/main/scene_tree.h"
#include "scene/main/viewport.h"
#include "scene/main/window.h"
#include "scene/resources/packed_scene.h"
#include "servers/display/display_server.h"
#include "servers/rendering/rendering_server.h"

using namespace IronCLIArgs;

namespace {

bool _parse_size(const String &p_text, Vector2i &r_size) {
	Vector<String> parts = p_text.to_lower().split("x");
	if (parts.size() != 2 || !parts[0].is_valid_int() || !parts[1].is_valid_int()) {
		return false;
	}
	r_size = Vector2i(parts[0].to_int(), parts[1].to_int());
	return r_size.x > 0 && r_size.y > 0 && r_size.x <= 16384 && r_size.y <= 16384;
}

String _output_path(const String &p_path) {
	String out = p_path;
	if (out.begins_with("res://") || out.begins_with("user://")) {
		return ProjectSettings::get_singleton()->globalize_path(out);
	}
	if (out.is_relative_path()) {
		out = OS::get_singleton()->get_cwd().path_join(out);
	}
	return out;
}

void _collect_3d(Node *p_node, AABB &r_bounds, bool &r_has_bounds, bool &r_has_camera, bool &r_has_light) {
	if (Object::cast_to<Camera3D>(p_node)) {
		r_has_camera = true;
	}
	if (Object::cast_to<Light3D>(p_node)) {
		r_has_light = true;
	}
	if (VisualInstance3D *vi = Object::cast_to<VisualInstance3D>(p_node)) {
		if (vi->is_inside_tree() && vi->is_visible_in_tree()) {
			const AABB box = vi->get_global_transform().xform(vi->get_aabb());
			if (box.size.length_squared() > 0.0) {
				r_bounds = r_has_bounds ? r_bounds.merge(box) : box;
				r_has_bounds = true;
			}
		}
	}
	for (int i = 0; i < p_node->get_child_count(); i++) {
		_collect_3d(p_node->get_child(i), r_bounds, r_has_bounds, r_has_camera, r_has_light);
	}
}

// Whether (almost) every sampled pixel has the same colour: a blank or failed render.
bool _is_uniform(const Ref<Image> &p_image) {
	const int w = p_image->get_width();
	const int h = p_image->get_height();
	const Color first = p_image->get_pixel(0, 0);
	for (int y = 0; y < h; y += MAX(1, h / 48)) {
		for (int x = 0; x < w; x += MAX(1, w / 48)) {
			if (!p_image->get_pixel(x, y).is_equal_approx(first)) {
				return false;
			}
		}
	}
	return true;
}

void cmd_render_scene_child(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	DisplayServer *ds = DisplayServer::get_singleton();
	if (!ds || ds->get_name() == "headless" || !RenderingServer::get_singleton()) {
		r.fail("unavailable", "Headless display: nothing to render (run with --background)");
		return;
	}
	Vector2i size;
	if (!_parse_size(str(p_inv, "size", "1280x720"), size)) {
		r.fail("usage", "--size must look like 1280x720");
		return;
	}
	const String scene_path = IronCLI::to_res_path(str(p_inv, "scene"));
	Ref<PackedScene> packed = ResourceLoader::load(scene_path, "PackedScene");
	if (packed.is_null()) {
		r.fail("not_found", "Cannot load scene " + scene_path);
		return;
	}
	Node *instance = packed->instantiate();
	if (!instance) {
		r.fail("invalid_value", "Cannot instantiate scene " + scene_path);
		return;
	}
	SceneTree *tree = SceneTree::get_singleton();
	SubViewport *vp = memnew(SubViewport);
	vp->set_size(size);
	vp->set_update_mode(SubViewport::UPDATE_ALWAYS);
	vp->add_child(instance);
	tree->get_root()->add_child(vp);

	Array warnings;
	if (has(p_inv, "camera")) {
		const NodePath camera_path(str(p_inv, "camera"));
		Node *camera = instance->get_node_or_null(camera_path);
		if (!camera) {
			camera = tree->get_root()->get_node_or_null(camera_path);
		}
		if (Camera3D *c3 = Object::cast_to<Camera3D>(camera)) {
			c3->make_current();
		} else if (Camera2D *c2 = Object::cast_to<Camera2D>(camera)) {
			c2->make_current();
		} else {
			warnings.push_back("--camera " + str(p_inv, "camera") + " is not a Camera3D or Camera2D node in the scene");
		}
	} else if (!boolean(p_inv, "no-auto-setup")) {
		// A 3D scene without a camera or a light would render black: frame it and light it.
		AABB bounds;
		bool has_bounds = false, has_camera = false, has_light = false;
		_collect_3d(instance, bounds, has_bounds, has_camera, has_light);
		if (has_bounds && !has_camera) {
			Camera3D *camera = memnew(Camera3D);
			vp->add_child(camera);
			const Vector3 center = bounds.get_center();
			const real_t radius = MAX(bounds.size.length() * 0.5, 0.01);
			camera->set_far(MAX(100.0, radius * 20));
			camera->look_at_from_position(center + Vector3(0, radius * 0.6, radius * 2.4), center, Vector3(0, 1, 0));
			camera->make_current();
			warnings.push_back("The scene has no Camera3D: added one that frames the visible geometry");
		}
		if (has_bounds && !has_light) {
			DirectionalLight3D *light = memnew(DirectionalLight3D);
			vp->add_child(light);
			light->set_rotation_degrees(Vector3(-50, 30, 0));
			warnings.push_back("The scene has no light: added a DirectionalLight3D");
		}
	}

	const int frames = CLAMP((int)integer(p_inv, "frames", 5), 1, 600);
	for (int i = 0; i < frames; i++) {
		if (Main::iteration()) {
			break;
		}
	}
	Ref<Image> img;
	Ref<Texture2D> texture = vp->get_texture();
	if (texture.is_valid()) {
		img = texture->get_image();
	}
	Dictionary out;
	bool ok = img.is_valid() && !img->is_empty();
	if (ok) {
		if (img->get_format() != Image::FORMAT_RGBA8 && img->is_compressed()) {
			img->decompress();
		}
		const String path = _output_path(str(p_inv, "output"));
		DirAccess::make_dir_recursive_absolute(path.get_base_dir());
		if (img->save_png(path) != OK) {
			r.fail("io_error", "Failed to write " + path);
			ok = false;
		} else {
			out["scene"] = scene_path;
			out["output"] = path;
			out["size"] = Vector2i(img->get_width(), img->get_height());
			out["renderer"] = OS::get_singleton()->get_current_rendering_method();
			out.merge(IronCLIUtil::rendering_info(str(p_inv, "requested-driver")), true);
			out["frames"] = (int)frames;
			out["uniform"] = _is_uniform(img);
			out["warnings"] = warnings;
		}
	} else {
		r.fail("unavailable", "The renderer produced no image (no GL context in this process?)");
	}
	vp->get_parent()->remove_child(vp);
	memdelete(vp);
	if (ok) {
		r.result = out;
	}
}

void cmd_render(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	const String scene = IronCLI::to_res_path(str(p_inv, "scene"));
	if (!ResourceLoader::exists(scene)) {
		r.fail("not_found", "Scene not found: " + scene);
		return;
	}
	Vector2i size;
	if (!_parse_size(str(p_inv, "size", "1280x720"), size)) {
		r.fail("usage", "--size must look like 1280x720");
		return;
	}
	if (!IronCLIUtil::display_available()) {
		r.fail("unavailable", "No display: rendering needs a window system (DISPLAY or WAYLAND_DISPLAY). On a headless Linux machine run under a virtual display, e.g. `xvfb-run -a iron render ...`.");
		return;
	}
	List<String> args = IronCLI::silent_engine_args(true);
	args.push_back("--path");
	args.push_back(IronCLI::get_project_dir());
	for (const String &a : IronCLIUtil::rendering_driver_args(str(p_inv, "rendering-driver"))) {
		args.push_back(a);
	}
	args.push_back("--cli");
	args.push_back("--format");
	args.push_back("json");
	args.push_back("__render-scene");
	args.push_back(scene);
	args.push_back(_output_path(str(p_inv, "output")));
	args.push_back("--size");
	args.push_back(str(p_inv, "size", "1280x720"));
	if (has(p_inv, "rendering-driver")) {
		args.push_back("--requested-driver");
		args.push_back(str(p_inv, "rendering-driver"));
	}
	args.push_back("--frames");
	args.push_back(itos(integer(p_inv, "frames", 5)));
	if (has(p_inv, "camera")) {
		args.push_back("--camera");
		args.push_back(str(p_inv, "camera"));
	}
	if (boolean(p_inv, "no-auto-setup")) {
		args.push_back("--no-auto-setup");
	}
	IronCLI::ProcessOptions po;
	po.timeout_sec = number(p_inv, "timeout", 120);
	IronCLI::ProcessResult pr = IronCLI::run_process(IronCLI::get_engine_path(), args, po);
	Variant env = IronCLIUtil::last_envelope(pr.out);
	if (env.get_type() != Variant::DICTIONARY) {
		Dictionary d = IronCLI::process_result_to_dict(pr);
		r.result = d;
		if (pr.timed_out) {
			r.fail("timeout", "The render child did not finish in time");
		} else {
			// A child that stops at argument parsing (for example an unknown --rendering-driver) says why on stderr.
			String reason = "there is no usable display or GL context";
			for (const String &line : pr.err.split("\n")) {
				if (line.contains("Unknown rendering driver")) {
					reason = line.strip_edges();
					break;
				}
			}
			r.fail("unavailable", "The render child produced no result: " + reason, d);
		}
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

} // namespace

void iron_cli_register_render_commands() {
	auto size_flag = []() { return flag("size", IronCLI::ARG_STRING, "Image size WIDTHxHEIGHT.", "1280x720"); };
	auto frames_flag = []() { return flag("frames", IronCLI::ARG_INT, "Frames to render before the picture is taken (scripts, physics, materials settle).", 5); };
	auto camera_flag = []() { return flag("camera", IronCLI::ARG_STRING, "Camera3D or Camera2D node (path inside the scene) to render from."); };
	auto auto_flag = []() { return flag("no-auto-setup", IronCLI::ARG_BOOL, "Do not add a camera and a light to a 3D scene that has none."); };
	{
		IronCLI::CommandSpec c;
		c.name = "render";
		c.group = "run";
		c.summary = "Render a scene to a PNG (2D and 3D) in a hidden window and report whether the picture is blank.";
		c.description = "Loads the scene into a SubViewport of --size in a --background child engine, lets it run --frames frames and saves the viewport image. A 3D scene without a Camera3D (or a light) gets one that frames its geometry, unless --no-auto-setup. Needs a window system and a GL context: without a display (no DISPLAY/WAYLAND_DISPLAY) or when the renderer cannot start it fails with `unavailable`; on a headless Linux machine use `xvfb-run -a`. result.uniform is true when every sampled pixel has the same colour (nothing was drawn). result.requested_driver, driver, backend (for example `Vulkan (Zink)`), adapter and vendor tell which renderer really drew the picture; when the engine fell back to another driver, result.fell_back is true and result.warnings and result.fallback_reason say why.";
		c.needs_project = true;
		c.positionals.push_back(pos("scene", IronCLI::ARG_PATH, "Scene to render (res:// or a project-relative path)."));
		c.positionals.push_back(pos("output", IronCLI::ARG_PATH, "PNG file to write."));
		c.flags.push_back(size_flag());
		c.flags.push_back(frames_flag());
		c.flags.push_back(camera_flag());
		c.flags.push_back(auto_flag());
		c.flags.push_back(flag("rendering-driver", IronCLI::ARG_STRING, "Rendering driver of the render child (opengl3, opengl3_es, opengl3_angle, vulkan, metal), instead of the project's. The result reports the driver and backend that were really used."));
		c.flags.push_back(flag("timeout", IronCLI::ARG_FLOAT, "Kill the render child after this many seconds.", 120));
		c.examples.push_back("iron render res://main.tscn shot.png");
		c.examples.push_back("iron render res://levels/arena.tscn arena.png --size 1920x1080 --camera Camera3D --frames 10");
		c.output = "{scene, output, size, renderer, requested_driver, driver, fell_back, backend, adapter, vendor, api_version, frames, uniform, warnings, fallback_reason?, child_duration_ms}";
		c.handler = cmd_render;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "__render-scene";
		c.group = "internal";
		c.summary = "Scene render child entry point (runs with --background).";
		c.internal = true;
		c.positionals.push_back(pos("scene", IronCLI::ARG_PATH, "Scene file."));
		c.positionals.push_back(pos("output", IronCLI::ARG_PATH, "PNG file."));
		c.flags.push_back(size_flag());
		c.flags.push_back(frames_flag());
		c.flags.push_back(camera_flag());
		c.flags.push_back(auto_flag());
		c.flags.push_back(flag("requested-driver", IronCLI::ARG_STRING, "The --rendering-driver the parent started this child with (reported as requested_driver)."));
		c.handler = cmd_render_scene_child;
		IronCLI::add_command(c);
	}
}
