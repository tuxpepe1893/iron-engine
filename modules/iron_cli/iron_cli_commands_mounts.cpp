/**************************************************************************/
/* iron_cli_commands_mounts.cpp                                           */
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

// Iron CLI: `mounts` commands (game content mounts, modules/mono/glue/GodotSharp/Iron/Mounting). Mounts are C#, so each command
// starts a child engine on the project with the mount command-line flags (--mount, --unmount, --mounts-list, --mounts-thumbs: see
// Iron.Mounting.MountCommandLine) and an empty scene, and reads the IRON_MOUNTS line it prints.

#include "iron_cli.h"
#include "iron_cli_util.h"

#include "core/io/file_access.h"
#include "core/io/json.h"
#include "core/os/os.h"

using namespace IronCLIArgs;

namespace {

const char *MOUNTS_REPORT_PREFIX = "IRON_MOUNTS ";

String _empty_scene() {
	String path = OS::get_singleton()->get_temp_path().path_join("iron-mounts-empty.tscn");
	Ref<FileAccess> file = FileAccess::open(path, FileAccess::WRITE);
	if (file.is_valid()) {
		file->store_string("[gd_scene format=3]\n\n[node name=\"Mounts\" type=\"Node\"]\n");
	}
	return path;
}

void _run_mounts(const IronCLI::Invocation &p_inv, IronCLI::Result &r, const Vector<String> &p_flags, bool p_render, double p_timeout) {
	if (p_render && !IronCLIUtil::display_available()) {
		r.fail("unavailable", "No display: drawing thumbnails of models, scenes and prefabs needs a window system (DISPLAY or WAYLAND_DISPLAY). On a headless Linux machine run under a virtual display, e.g. `xvfb-run -a iron mounts thumbs ...`.");
		return;
	}
	List<String> args = IronCLI::silent_engine_args(p_render);
	args.push_back("--path");
	args.push_back(IronCLI::get_project_dir());
	for (const String &flag_text : p_flags) {
		args.push_back(flag_text);
	}
	args.push_back(_empty_scene());
	IronCLI::ProcessOptions po;
	po.timeout_sec = p_timeout;
	IronCLI::ProcessResult pr = IronCLI::run_process(IronCLI::get_engine_path(), args, po);

	Dictionary report;
	for (const String &line : pr.out.split("\n")) {
		if (line.begins_with(MOUNTS_REPORT_PREFIX)) {
			Variant parsed = JSON::parse_string(line.substr(String(MOUNTS_REPORT_PREFIX).length()));
			if (parsed.get_type() == Variant::DICTIONARY) {
				report = parsed;
			}
		}
	}
	if (report.is_empty()) {
		r.result = IronCLI::process_result_to_dict(pr);
		r.fail(pr.timed_out ? "timeout" : "unavailable", "The project printed no mounts report: mounts are C#, so build the project (`iron build`) first, and its assembly must reference Iron.Mounting or have a mounts/ folder");
		return;
	}
	Array problems = report.get("problems", Array());
	r.result = report;
	if (!problems.is_empty()) {
		String message;
		for (int i = 0; i < problems.size(); i++) {
			message += (i > 0 ? "; " : "") + String(problems[i]);
		}
		r.fail("error", message, report);
	}
}

Vector<String> _idents_flag(const IronCLI::Invocation &p_inv, const String &p_flag) {
	Array idents = p_inv.args.get("ident", Array());
	String joined;
	for (int i = 0; i < idents.size(); i++) {
		joined += (i > 0 ? "," : "") + String(idents[i]);
	}
	Vector<String> flags;
	flags.push_back(p_flag + "=" + joined);
	flags.push_back("--mounts-save");
	flags.push_back("--mounts-list");
	return flags;
}

void cmd_mounts_list(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	_run_mounts(p_inv, r, Vector<String>({ "--mounts-list" }), false, number(p_inv, "timeout", 120));
}

void cmd_mounts_mount(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	_run_mounts(p_inv, r, _idents_flag(p_inv, "--mount"), false, number(p_inv, "timeout", 120));
}

void cmd_mounts_unmount(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	_run_mounts(p_inv, r, _idents_flag(p_inv, "--unmount"), false, number(p_inv, "timeout", 120));
}

void cmd_mounts_thumbs(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	Vector<String> flags;
	flags.push_back("--mounts-thumbs=" + str(p_inv, "ident"));
	if (has(p_inv, "out")) {
		flags.push_back("--mounts-thumbs-out=" + IronCLI::to_global_path(str(p_inv, "out")));
	}
	for (const String &a : IronCLIUtil::rendering_driver_args(str(p_inv, "rendering-driver"))) {
		flags.push_back(a);
	}
	_run_mounts(p_inv, r, flags, true, number(p_inv, "timeout", 600));
}

} // namespace

void iron_cli_register_mounts_commands() {
	auto timeout_flag = [](double p_default) { return flag("timeout", IronCLI::ARG_FLOAT, "Timeout of the child engine, in seconds.", p_default); };
	{
		IronCLI::CommandSpec c;
		c.name = "mounts list";
		c.group = "mounts";
		c.summary = "List the game content mounts of the project: installed, mounted, enabled.";
		c.description = "Starts the project's game assembly in a child engine, which finds the mounts of the game, of its add-ons and of the drop-in mounts/ folders, and the installed games through mounts.json and the Steam, GOG and Epic install manifests. The project must be built (`iron build`).";
		c.needs_project = true;
		c.flags.push_back(timeout_flag(120));
		c.examples.push_back("iron mounts list");
		c.output = "{mounts: [{ident, title, installed, mounted, enabled, state, path}], problems}";
		c.handler = cmd_mounts_list;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "mounts mount";
		c.group = "mounts";
		c.summary = "Enable mounts and remember the choice in user://mounts.json.";
		c.description = "Like Mounts.SetEnabled(ident, true): the game must be installed. Fails with the list of mounts that could not be enabled. A game launched with --mount=ident mounts it for that run only.";
		c.needs_project = true;
		c.positionals.push_back(pos("ident", IronCLI::ARG_LIST, "Mount ident, e.g. rust (several allowed)."));
		c.flags.push_back(timeout_flag(120));
		c.examples.push_back("iron mounts mount rust");
		c.output = "{mounts: [...], problems}";
		c.handler = cmd_mounts_mount;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "mounts unmount";
		c.group = "mounts";
		c.summary = "Disable mounts and remember the choice in user://mounts.json.";
		c.needs_project = true;
		c.positionals.push_back(pos("ident", IronCLI::ARG_LIST, "Mount ident (several allowed)."));
		c.flags.push_back(timeout_flag(120));
		c.examples.push_back("iron mounts unmount rust");
		c.output = "{mounts: [...], problems}";
		c.handler = cmd_mounts_unmount;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "mounts thumbs";
		c.group = "mounts";
		c.summary = "Generate the thumbnails of a mount's scenes, prefabs and models as PNGs a mount can ship (s&box mount_generatethumbs).";
		c.description = "Mounts the game for the run and writes {path}.png per resource into --out (default: the mount's thumbs folder, res://mounts/<ident>/thumbs). Drawing models needs a window system and a GL context (use `xvfb-run -a` on a headless Linux machine); without one this fails with `unavailable`.";
		c.needs_project = true;
		c.positionals.push_back(pos("ident", IronCLI::ARG_STRING, "Mount ident."));
		c.flags.push_back(flag("out", IronCLI::ARG_PATH, "Folder to write the thumbnails to."));
		c.flags.push_back(flag("rendering-driver", IronCLI::ARG_STRING, "Rendering driver of the child (opengl3, opengl3_es, opengl3_angle, vulkan, metal), instead of the project's."));
		c.flags.push_back(timeout_flag(600));
		c.examples.push_back("iron mounts thumbs rust --out mounts/rust/thumbs");
		c.output = "{mounts: [...], problems, thumbs: {ident, written, directory}}";
		c.handler = cmd_mounts_thumbs;
		IronCLI::add_command(c);
	}
}
