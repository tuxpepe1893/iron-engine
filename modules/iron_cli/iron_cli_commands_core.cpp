/**************************************************************************/
/* iron_cli_commands_core.cpp                                             */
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

// Iron CLI: help, version, doctor.

#include "iron_cli.h"
#include "iron_cli_util.h"

#include "core/config/engine.h"
#include "core/config/project_settings.h"
#include "core/io/dir_access.h"
#include "core/io/file_access.h"
#include "core/io/resource_loader.h"
#include "core/object/class_db.h"
#include "core/os/os.h"
#include "core/version.h"
#include "editor/file_system/editor_paths.h"
#include "servers/display/display_server.h"

#include "modules/modules_enabled.gen.h" // For mono, mcp.

using namespace IronCLIArgs;

namespace {

void cmd_help(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	Array topic = p_inv.args.get("command", Array());
	String name;
	for (int i = 0; i < topic.size(); i++) {
		name += (i ? " " : "") + String(topic[i]);
	}
	const bool text = IronCLI::resolve_format(IronCLI::get_session_globals()) == "text";
	if (name.is_empty()) {
		if (text) {
			r.result = IronCLI::get_help_text(nullptr);
			r.raw_text = true;
		} else {
			r.result = IronCLI::get_schema();
		}
		return;
	}
	const IronCLI::CommandSpec *spec = IronCLI::find_command(name);
	if (!spec) {
		// A group: list its commands.
		Array members;
		String group_text;
		for (const IronCLI::CommandSpec &c : IronCLI::get_commands()) {
			if (!c.internal && (c.name.begins_with(name + " ") || c.group == name)) {
				members.push_back(IronCLI::get_command_schema(c));
				group_text += "  " + c.name.rpad(26) + " " + c.summary + "\n";
			}
		}
		if (members.is_empty()) {
			r.fail("not_found", "No such command: " + name);
			return;
		}
		if (text) {
			r.result = name + " commands:\n" + group_text + "\nRun `iron help <command>` for details.";
			r.raw_text = true;
		} else {
			Dictionary d;
			d["group"] = name;
			d["commands"] = members;
			r.result = d;
		}
		return;
	}
	// `iron help <command>` is for humans: plain text unless JSON was asked for explicitly.
	if (IronCLI::get_session_globals().format != "json") {
		r.result = IronCLI::get_help_text(spec);
		r.raw_text = true;
		return;
	}
	Dictionary d = IronCLI::get_command_schema(*spec);
	d["text"] = IronCLI::get_help_text(spec);
	r.result = d;
}

Dictionary _version_info() {
	Dictionary v;
	v["name"] = GODOT_VERSION_NAME;
	v["version"] = IRON_VERSION_NUMBER;
	v["codename"] = IRON_VERSION_CODENAME;
	v["display"] = GODOT_VERSION_FULL_NAME;
	v["godot_compat"] = GODOT_VERSION_FULL_CONFIG;
	v["build"] = GODOT_VERSION_FULL_BUILD;
	v["hash"] = String(GODOT_VERSION_HASH);
	v["timestamp"] = (int64_t)GODOT_VERSION_TIMESTAMP;
	v["dotnet_package_version"] = IronCLIUtil::godot_sharp_package_version();
	v["platform"] = OS::get_singleton()->get_name();
	v["arch"] = Engine::get_singleton()->get_architecture_name();
	v["executable"] = IronCLI::get_engine_path();
#ifdef DEBUG_ENABLED
	v["debug_build"] = true;
#else
	v["debug_build"] = false;
#endif
#ifdef DEV_ENABLED
	v["dev_build"] = true;
#else
	v["dev_build"] = false;
#endif
#ifdef MODULE_MONO_ENABLED
	v["csharp"] = true;
#else
	v["csharp"] = false;
#endif
	return v;
}

void cmd_version(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	r.result = _version_info();
}

void _check(Array &r_checks, const String &p_name, bool p_ok, const String &p_severity, const String &p_message, const Variant &p_data = Variant()) {
	Dictionary c;
	c["name"] = p_name;
	c["ok"] = p_ok;
	c["severity"] = p_ok ? String("ok") : p_severity;
	c["message"] = p_message;
	if (p_data.get_type() != Variant::NIL) {
		c["data"] = p_data;
	}
	r_checks.push_back(c);
}

void cmd_doctor(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	Array checks;
	Dictionary report;
	report["engine"] = _version_info();

	// Display and rendering.
	{
		Array drivers;
		for (int i = 0; i < DisplayServer::get_create_function_count(); i++) {
			Dictionary d;
			d["display_driver"] = String(DisplayServer::get_create_function_name(i));
			d["rendering_drivers"] = Variant(DisplayServer::get_create_function_rendering_drivers(i));
			drivers.push_back(d);
		}
		report["display"] = drivers;
		bool has_window_driver = false;
		for (int i = 0; i < drivers.size(); i++) {
			if (String(Dictionary(drivers[i])["display_driver"]) != "headless") {
				has_window_driver = true;
			}
		}
		_check(checks, "display", has_window_driver, "warning", has_window_driver ? "A windowing display driver is available (ui render and run use --background or a window)." : "Only the headless display driver is compiled in: ui render and windowed runs are unavailable.", drivers);
		if (boolean(p_inv, "render")) {
			IronCLI::ProcessOptions po;
			po.timeout_sec = 60;
			List<String> args = IronCLI::silent_engine_args(true);
			args.push_back("--cli");
			args.push_back("__render-probe");
			IronCLI::ProcessResult pr = IronCLI::run_process(IronCLI::get_engine_path(), args, po);
			Variant probe = IronCLIUtil::last_envelope(pr.out);
			bool ok = probe.get_type() == Variant::DICTIONARY && bool(Dictionary(probe).get("ok", false));
			Dictionary data;
			data["process"] = IronCLI::process_result_to_dict(pr, !ok);
			if (ok) {
				data["probe"] = Dictionary(probe)["result"];
			}
			_check(checks, "renderer", ok, "warning", ok ? "A --background child rendered a frame." : "A --background child could not render (no GPU session, locked screen or missing driver).", data);
		}
	}

	// .NET SDK.
	{
		String dotnet = IronCLI::find_dotnet();
		Dictionary data;
		data["path"] = dotnet;
		if (dotnet.is_empty()) {
			_check(checks, "dotnet", false, "error", "dotnet was not found (set DOTNET_ROOT or add it to PATH). C# build and exec need the .NET 11 SDK.", data);
		} else {
			IronCLI::ProcessOptions po;
			po.timeout_sec = 30;
			List<String> args;
			args.push_back("--list-sdks");
			IronCLI::ProcessResult pr = IronCLI::run_process(dotnet, args, po);
			Array sdks;
			bool has_11 = false;
			for (const String &line : pr.out.split("\n", false)) {
				String version = line.get_slicec(' ', 0).strip_edges();
				if (version.is_empty()) {
					continue;
				}
				sdks.push_back(version);
				if (version.get_slicec('.', 0).to_int() >= IronCLIUtil::dotnet_minimum_sdk_major()) {
					has_11 = true;
				}
			}
			data["sdks"] = sdks;
			const int min_sdk = IronCLIUtil::dotnet_minimum_sdk_major();
			_check(checks, "dotnet", has_11, "error", has_11 ? vformat("dotnet SDK %d or later found.", min_sdk) : vformat("No .NET SDK %d or later found; C# projects need %s.", min_sdk, IronCLIUtil::dotnet_target_framework()), data);
		}
	}

	// GodotSharp assemblies and the local NuGet feed.
	{
		String dir = IronCLIUtil::godot_sharp_dir();
		Dictionary data;
		data["dir"] = dir;
		String version = IronCLIUtil::godot_sharp_package_version();
		data["expected_package_version"] = version;
#ifdef MODULE_MONO_ENABLED
		bool api = !dir.is_empty() && DirAccess::exists(dir.path_join("Api"));
		_check(checks, "godot_sharp", api, "error", api ? "GodotSharp assemblies found next to the engine." : "GodotSharp is missing next to the engine binary: C# scripts cannot load (build the assemblies or use a packaged engine).", data);
#endif
		String feed = IronCLIUtil::nuget_feed_dir();
		Dictionary feed_data;
		feed_data["dir"] = feed;
		Array packages;
		bool has_sdk = false;
		if (!feed.is_empty()) {
			for (const String &f : DirAccess::get_files_at(feed)) {
				if (f.ends_with(".nupkg")) {
					packages.push_back(f);
					if (f == "Godot.NET.Sdk." + version + ".nupkg") {
						has_sdk = true;
					}
				}
			}
		}
		feed_data["packages"] = packages;
		_check(checks, "nuget_feed", has_sdk, "warning", has_sdk ? "Local NuGet feed holds Godot.NET.Sdk " + version + "." : "No local NuGet feed with Godot.NET.Sdk " + version + " next to the engine; C# restore needs it in a NuGet source.", feed_data);
	}

	// Export templates.
	if (EditorPaths::get_singleton()) {
		String dir = EditorPaths::get_singleton()->get_export_templates_dir().path_join(GODOT_VERSION_FULL_CONFIG);
		Dictionary data;
		data["dir"] = dir;
		bool ok = DirAccess::exists(dir);
		if (ok) {
			data["files"] = Variant(DirAccess::get_files_at(dir));
		}
		_check(checks, "export_templates", ok, "info", ok ? "Export templates are installed." : "No export templates installed for this version (export needs them).", data);
	}

	// Optional modules.
	{
		bool panorama = IronCLIUtil::panorama_available();
		_check(checks, "panorama", panorama, "info", panorama ? "The Panorama UI module is available (ui commands work)." : "panorama module not available: ui commands report unavailable.");
#ifdef MODULE_MCP_ENABLED
		_check(checks, "mcp", true, "info", "The MCP server module is available (iron mcp).");
#else
		_check(checks, "mcp", false, "info", "The MCP module is not compiled in.");
#endif
	}

	// Project.
	if (IronCLI::is_project_loaded()) {
		Dictionary info = IronCLIUtil::project_info();
		report["project"] = info;
		_check(checks, "project", true, "error", "Project loaded: " + IronCLI::get_project_dir(), info["project_file"]);
		String main_scene = info.get("main_scene", "");
		bool main_ok = main_scene.is_empty() || ResourceLoader::exists(main_scene);
		_check(checks, "main_scene", !main_scene.is_empty() && main_ok, main_scene.is_empty() ? "warning" : "error", main_scene.is_empty() ? "No main scene is set (run needs --scene)." : (main_ok ? "Main scene exists: " + main_scene : "Main scene is missing: " + main_scene));
		Dictionary cs = info.get("csharp", Dictionary());
		if (bool(cs.get("enabled", false))) {
			bool built = cs.get("assembly_exists", false);
			_check(checks, "csharp_build", built, "warning", built ? "The project assembly is built." : "The project assembly is not built yet: run `iron build`.", cs);
		}
		bool imported = DirAccess::exists(ProjectSettings::get_singleton()->globalize_path(ProjectSettings::get_singleton()->get_imported_files_path()));
		_check(checks, "imported", imported, "warning", imported ? "Imported asset cache exists." : "The project was never imported: run `iron import`.");
	} else {
		Dictionary data;
		data["cwd"] = OS::get_singleton()->get_cwd();
		_check(checks, "project", false, "info", "No project loaded (pass --project <dir> or run inside a project).", data);
	}

	bool healthy = true;
	for (int i = 0; i < checks.size(); i++) {
		Dictionary c = checks[i];
		if (!bool(c["ok"]) && String(c["severity"]) == "error") {
			healthy = false;
		}
	}
	report["healthy"] = healthy;
	report["checks"] = checks;
	r.result = report;
	if (!healthy && boolean(p_inv, "strict")) {
		r.fail("failed", "doctor found errors (see result.checks)");
	}
}

} // namespace

void iron_cli_register_core_commands() {
	{
		IronCLI::CommandSpec c;
		c.name = "help";
		c.group = "general";
		c.summary = "Show help; `help --json` returns the machine-readable schema of every command.";
		c.description = "Without arguments: the command overview (text) or the full schema (JSON: commands, args, flags, types, defaults, examples, exit and error codes, shell protocol). With a command: its help page.";
		c.positionals.push_back(pos("command", IronCLI::ARG_LIST, "Command to describe, e.g. `scene add-node`.", false));
		c.examples.push_back("iron help --json");
		c.examples.push_back("iron help scene add-node");
		c.output = "Schema object (JSON) or help text.";
		c.handler = cmd_help;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "version";
		c.group = "general";
		c.summary = "Engine version, build hash, platform and executable path.";
		c.examples.push_back("iron version");
		c.output = "{name, version, codename, godot_compat, build, hash, platform, arch, executable, csharp}";
		c.handler = cmd_version;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "doctor";
		c.group = "general";
		c.summary = "Check the engine, display/rendering, .NET SDK, GodotSharp feed, export templates and the project.";
		c.description = "Runs quick, local checks and reports each as {name, ok, severity, message, data}. `healthy` is false when an error-severity check fails. --render spawns a hidden (--background) child that renders one frame.";
		c.flags.push_back(flag("render", IronCLI::ARG_BOOL, "Also probe real rendering in a hidden --background child process."));
		c.flags.push_back(flag("strict", IronCLI::ARG_BOOL, "Exit with an error when the report is not healthy."));
		c.examples.push_back("iron doctor");
		c.examples.push_back("iron doctor --render --project path/to/game");
		c.output = "{healthy, checks: [{name, ok, severity, message, data?}], engine, display, project?}";
		c.handler = cmd_doctor;
		IronCLI::add_command(c);
	}
}
