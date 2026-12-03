/**************************************************************************/
/* iron_cli_commands_process.cpp                                          */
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

// Iron CLI: commands that run a child engine or tool (editor, run, server, import, build, export, test, mcp).

#include "iron_cli.h"
#include "iron_cli_util.h"

#include "core/config/engine.h"
#include "core/config/project_settings.h"
#include "core/io/config_file.h"
#include "core/io/dir_access.h"
#include "core/io/file_access.h"
#include "core/io/resource_loader.h"
#include "core/io/resource_uid.h"
#include "core/math/math_funcs.h"
#include "core/os/os.h"
#include "core/templates/hash_set.h"
#include "core/version.h"
#include "editor/export/editor_export.h"
#include "editor/export/editor_export_platform.h"
#include "editor/export/editor_export_preset.h"
#include "editor/export/export_template_manager.h"
#include "editor/export/register_exporters.h"
#include "editor/file_system/editor_paths.h"
#include "editor/settings/editor_settings.h"
#include "scene/main/scene_tree.h"
#include "scene/main/window.h"

#include "modules/modules_enabled.gen.h" // For mcp.

#include <cstdio>
#include <cstdlib>

#ifdef WINDOWS_ENABLED
#include <io.h>
#include <process.h>
#else
#include <unistd.h>
#endif

using namespace IronCLIArgs;

namespace {

void _add_engine_args(const IronCLI::Invocation &p_inv, List<String> &r_args) {
	Array extra = p_inv.args.get("engine-arg", Array());
	for (int i = 0; i < extra.size(); i++) {
		r_args.push_back(extra[i]);
	}
}

IronCLI::ProcessOptions _process_options(const IronCLI::Invocation &p_inv, double p_default_timeout) {
	IronCLI::ProcessOptions o;
	o.timeout_sec = number(p_inv, "timeout", p_default_timeout);
	o.stream = boolean(p_inv, "stream");
	return o;
}

// Fills r with the child outcome; returns true when it exited with 0 in time.
bool _finish_child(const IronCLI::ProcessResult &p_pr, Dictionary &r_out, IronCLI::Result &r, const String &p_what) {
	if (p_pr.error != OK) {
		r.fail("unavailable", "Could not start " + p_what);
		return false;
	}
	Dictionary pd = IronCLI::process_result_to_dict(p_pr);
	for (const KeyValue<Variant, Variant> &kv : pd) {
		r_out[kv.key] = kv.value;
	}
	Array errors = IronCLI::extract_engine_errors(p_pr.err + "\n" + p_pr.out);
	Array only_errors;
	Array warnings;
	for (int i = 0; i < errors.size(); i++) {
		Dictionary e = errors[i];
		(String(e["level"]) == "warning" ? warnings : only_errors).push_back(e);
	}
	r_out["errors"] = only_errors;
	r_out["warnings"] = warnings;
	r.result = r_out;
	if (p_pr.timed_out) {
		r.fail("timeout", vformat("%s timed out after %.0f s and was killed", p_what, p_pr.duration_ms / 1000.0));
		return false;
	}
	if (p_pr.exit_code != 0) {
		r.fail("process_failed", vformat("%s exited with code %d", p_what, p_pr.exit_code));
		return false;
	}
	return true;
}

// ---------------------------------------------------------------------------- editor

void cmd_editor(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	List<String> args;
	if (boolean(p_inv, "headless")) {
		args = IronCLI::silent_engine_args(false);
	} else if (boolean(p_inv, "background")) {
		args = IronCLI::silent_engine_args(true);
	}
	args.push_back("--editor");
	args.push_back("--path");
	args.push_back(IronCLI::get_project_dir());
	if (has(p_inv, "quit-after")) {
		args.push_back("--quit-after");
		args.push_back(itos(integer(p_inv, "quit-after")));
	}
	_add_engine_args(p_inv, args);
	for (const String &a : p_inv.passthrough) {
		args.push_back(a);
	}
	Dictionary out;
	out["command_line"] = Variant(IronCLIUtil::list_to_array(args));
	if (boolean(p_inv, "wait")) {
		IronCLI::ProcessResult pr = IronCLI::run_process(IronCLI::get_engine_path(), args, _process_options(p_inv, 0));
		_finish_child(pr, out, r, "The editor");
		return;
	}
	ProcessID pid = 0;
	Error err = OS::get_singleton()->create_process(IronCLI::get_engine_path(), args, &pid);
	if (err != OK) {
		r.fail("unavailable", "Could not start the editor: " + itos(err));
		return;
	}
	out["pid"] = (int64_t)pid;
	out["detached"] = true;
	r.result = out;
}

// ---------------------------------------------------------------------------- run

void cmd_run(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	List<String> args;
	if (boolean(p_inv, "headless")) {
		args = IronCLI::silent_engine_args(false);
	} else if (boolean(p_inv, "background")) {
		args = IronCLI::silent_engine_args(true);
	} else if (boolean(p_inv, "mute")) {
		args.push_back("--audio-driver");
		args.push_back("Dummy");
	}
	args.push_back("--path");
	args.push_back(IronCLI::get_project_dir());
	String scene = str(p_inv, "scene");
	if (!scene.is_empty()) {
		scene = IronCLI::to_res_path(scene);
		if (!ResourceLoader::exists(scene)) {
			r.fail("not_found", "Scene not found: " + scene);
			return;
		}
		args.push_back("--scene");
		args.push_back(scene);
	} else {
		String main_scene = ResourceUID::ensure_path(GLOBAL_GET("application/run/main_scene"));
		if (main_scene.is_empty()) {
			r.fail("usage", "The project has no main scene: pass --scene res://...");
			return;
		}
		scene = main_scene;
	}
	if (has(p_inv, "quit-after")) {
		args.push_back("--quit-after");
		args.push_back(itos(integer(p_inv, "quit-after")));
	}
	if (has(p_inv, "fixed-fps")) {
		args.push_back("--fixed-fps");
		args.push_back(itos(integer(p_inv, "fixed-fps")));
	}
	if (boolean(p_inv, "verbose")) {
		args.push_back("--verbose");
	}
	for (const String &a : IronCLIUtil::rendering_driver_args(str(p_inv, "rendering-driver"))) {
		args.push_back(a);
	}
	_add_engine_args(p_inv, args);
	if (!p_inv.passthrough.is_empty()) {
		args.push_back("--");
		for (const String &a : p_inv.passthrough) {
			args.push_back(a);
		}
	}
	Dictionary out;
	out["scene"] = scene;
	if (has(p_inv, "rendering-driver")) {
		out["requested_rendering_driver"] = str(p_inv, "rendering-driver");
	}
	out["command_line"] = Variant(IronCLIUtil::list_to_array(args));
	IronCLI::ProcessResult pr = IronCLI::run_process(IronCLI::get_engine_path(), args, _process_options(p_inv, 0));
	_finish_child(pr, out, r, "The game");
}

// ---------------------------------------------------------------------------- import

void cmd_import(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	List<String> args = IronCLI::silent_engine_args(false);
	args.push_back("--path");
	args.push_back(IronCLI::get_project_dir());
	args.push_back("--import");
	_add_engine_args(p_inv, args);
	String imported_dir = ProjectSettings::get_singleton()->globalize_path(ProjectSettings::get_singleton()->get_imported_files_path());
	int before = DirAccess::exists(imported_dir) ? DirAccess::get_files_at(imported_dir).size() : 0;
	Dictionary out;
	IronCLI::ProcessResult pr = IronCLI::run_process(IronCLI::get_engine_path(), args, _process_options(p_inv, 1800));
	if (!_finish_child(pr, out, r, "The import")) {
		return;
	}
	int after = DirAccess::exists(imported_dir) ? DirAccess::get_files_at(imported_dir).size() : 0;
	out["imported_files"] = after;
	out["new_imported_files"] = MAX(0, after - before);
	out.erase("stdout");
	r.result = out;
	if (boolean(p_inv, "strict") && !Array(out["errors"]).is_empty()) {
		r.fail("failed", vformat("The import reported %d error(s)", Array(out["errors"]).size()));
	}
}

// ---------------------------------------------------------------------------- build

// Parses MSBuild canonical diagnostics: "file(line,col): error CS1002: message [project]".
Array _parse_msbuild(const String &p_output) {
	Array diags;
	HashSet<String> seen;
	for (const String &raw : p_output.split("\n", false)) {
		String line = raw.strip_edges();
		String severity;
		int at = line.find(": error ");
		if (at >= 0) {
			severity = "error";
		} else {
			at = line.find(": warning ");
			if (at >= 0) {
				severity = "warning";
			}
		}
		if (severity.is_empty() || seen.has(line)) {
			continue;
		}
		seen.insert(line);
		Dictionary d;
		d["severity"] = severity;
		String origin = line.substr(0, at).strip_edges();
		String rest = line.substr(at + 2 + severity.length() + 1);
		String code = rest.get_slicec(':', 0).strip_edges();
		String message = rest.substr(rest.find_char(':') + 1).strip_edges();
		if (code.contains_char(' ')) {
			code = String();
			message = rest.strip_edges();
		}
		if (message.ends_with("]")) {
			int open = message.rfind(" [");
			if (open >= 0) {
				d["project"] = message.substr(open + 2, message.length() - open - 3);
				message = message.substr(0, open);
			}
		}
		if (origin.ends_with(")") && origin.contains_char('(')) {
			int paren = origin.rfind_char('(');
			Vector<String> pos = origin.substr(paren + 1, origin.length() - paren - 2).split(",");
			d["file"] = origin.substr(0, paren);
			if (pos.size() >= 1) {
				d["line"] = pos[0].to_int();
			}
			if (pos.size() >= 2) {
				d["column"] = pos[1].to_int();
			}
		} else {
			d["file"] = origin;
		}
		d["code"] = code;
		d["message"] = message;
		diags.push_back(d);
	}
	return diags;
}

String _target_platform() {
	String os = OS::get_singleton()->get_name();
	if (os == "macOS") {
		return "macos";
	}
	if (os == "Windows") {
		return "windows";
	}
	return "linuxbsd";
}

void cmd_build(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	Dictionary cs = IronCLIUtil::csharp_info();
	if (!bool(cs["enabled"])) {
		r.fail("not_found", "The project has no .csproj: nothing to build (create one with `iron project create --csharp` or the editor)");
		return;
	}
	String dotnet = IronCLI::find_dotnet();
	if (dotnet.is_empty()) {
		r.fail("unavailable", "dotnet was not found (install the .NET 11 SDK, set DOTNET_ROOT or add it to PATH)");
		return;
	}
	String configuration = str(p_inv, "configuration", "Debug");
	String target = String(cs["solution"]).is_empty() ? String(cs["csproj"]) : String(cs["solution"]);
	List<String> args;
	args.push_back("build");
	args.push_back(target);
	args.push_back("-c");
	args.push_back(configuration);
	args.push_back("-v");
	args.push_back(str(p_inv, "verbosity", "quiet"));
	args.push_back("-nologo");
	args.push_back("-clp:NoSummary;ForceNoAlign");
	args.push_back("-p:GodotTargetPlatform=" + _target_platform());
	if (boolean(p_inv, "rebuild")) {
		args.push_back("--no-incremental");
	}
	Array warnings;
	Array evicted;
	String feed = IronCLIUtil::nuget_feed_dir();
	if (!feed.is_empty()) {
		// Restore reads the package sources of the project's NuGet.Config, so that is what the cache must match. Every
		// engine build ships its packages under the same version; drop cached copies that differ from those sources.
		Vector<String> feeds;
		const String project_dir = IronCLI::get_project_dir();
		String config_path = project_dir.path_join("NuGet.Config");
		if (!FileAccess::exists(config_path)) {
			config_path = project_dir.path_join("nuget.config");
		}
		if (bool(cs["nuget_config"])) {
			feeds = IronCLIUtil::nuget_config_local_sources(config_path);
			if (!feeds.has(feed.simplify_path())) {
				warnings.push_back("The project's NuGet.Config does not list the engine feed " + feed + ": the project builds against the packages of its own sources, not this engine's.");
			}
		} else if (IronCLIUtil::gitignore_ignores_nuget_config(project_dir)) {
			// A project made by Iron ignores NuGet.Config (it holds this machine's feed path), so a fresh clone or git
			// worktree has none. The Godot.NET.Sdk MSBuild SDK is resolved from NuGet.Config sources only, so write the file
			// `project create` writes.
			config_path = project_dir.path_join("NuGet.Config");
			if (IronCLIUtil::write_text_file(config_path, IronCLIUtil::nuget_config_text(feed)) == OK) {
				feeds.push_back(feed.simplify_path());
				warnings.push_back("The project had no NuGet.Config: wrote " + config_path + " with the engine feed " + feed + " (it is gitignored).");
			}
		}
		if (!bool(cs["nuget_config"]) && feeds.is_empty()) {
			// No config of the project to respect: add the engine feed for restore without touching the project.
			args.push_back("-p:RestoreAdditionalProjectSources=" + feed);
			feeds.push_back(feed.simplify_path());
			warnings.push_back("The project has no NuGet.Config: restoring with the engine feed " + feed + " added (Godot.NET.Sdk itself must resolve from your user NuGet sources).");
		}
		evicted = IronCLIUtil::evict_stale_nuget_packages(feeds);
	}
	Array props = p_inv.args.get("property", Array());
	for (int i = 0; i < props.size(); i++) {
		args.push_back("-p:" + String(props[i]));
	}
	String dll = cs["assembly_path"];
	uint64_t before = FileAccess::exists(dll) ? FileAccess::get_modified_time(dll) : 0;
	IronCLI::ProcessResult pr = IronCLI::run_process(dotnet, args, _process_options(p_inv, 900));
	if (pr.error != OK) {
		r.fail("unavailable", "Could not start dotnet");
		return;
	}
	Array diags = _parse_msbuild(pr.out + "\n" + pr.err);
	int errors = 0;
	int warn_count = 0;
	for (int i = 0; i < diags.size(); i++) {
		(String(Dictionary(diags[i])["severity"]) == "error" ? errors : warn_count)++;
	}
	Dictionary out;
	out["project"] = target;
	out["configuration"] = configuration;
	out["dotnet"] = dotnet;
	out["exit_code"] = pr.exit_code;
	out["duration_ms"] = Math::round(pr.duration_ms);
	out["error_count"] = errors;
	out["warning_count"] = warn_count;
	out["diagnostics"] = diags;
	out["assembly_path"] = dll;
	out["assembly_exists"] = FileAccess::exists(dll);
	uint64_t after = FileAccess::exists(dll) ? FileAccess::get_modified_time(dll) : 0;
	out["assembly_updated"] = after != before;
	if (!warnings.is_empty()) {
		out["notes"] = warnings;
	}
	if (!evicted.is_empty()) {
		out["nuget_evicted"] = evicted;
	}
	if (pr.exit_code != 0 || pr.timed_out) {
		out["output"] = (pr.out + pr.err).right(16384);
	}
	r.result = out;
	if (pr.timed_out) {
		r.fail("timeout", "dotnet build timed out");
	} else if (pr.exit_code != 0) {
		r.fail("build_failed", vformat("Build failed with %d error(s)", errors));
	}
}

// ---------------------------------------------------------------------------- export

Array _read_presets(String &r_error) {
	Array presets;
	String path = IronCLI::get_project_dir().path_join("export_presets.cfg");
	if (!FileAccess::exists(path)) {
		return presets;
	}
	Ref<ConfigFile> cfg;
	cfg.instantiate();
	if (cfg->load(path) != OK) {
		r_error = "Cannot parse " + path;
		return presets;
	}
	for (const String &section : cfg->get_sections()) {
		if (!section.begins_with("preset.") || section.get_slice_count(".") != 2) {
			continue;
		}
		Dictionary p;
		p["index"] = section.get_slicec('.', 1).to_int();
		p["name"] = cfg->get_value(section, "name", "");
		p["platform"] = cfg->get_value(section, "platform", "");
		// The runnable preset of each platform is stored in the [runnable_presets] section, by platform name.
		p["runnable"] = cfg->has_section_key("runnable_presets", String(cfg->get_value(section, "platform", ""))) && String(cfg->get_value("runnable_presets", String(cfg->get_value(section, "platform", "")))) == String(cfg->get_value(section, "name", ""));
		p["export_path"] = cfg->get_value(section, "export_path", "");
		p["export_filter"] = cfg->get_value(section, "export_filter", "");
		p["custom_features"] = cfg->get_value(section, "custom_features", "");
		String opts = section + ".options";
		p["custom_template_debug"] = cfg->get_value(opts, "custom_template/debug", "");
		p["custom_template_release"] = cfg->get_value(opts, "custom_template/release", "");
		presets.push_back(p);
	}
	return presets;
}

String _templates_dir() {
	if (!EditorPaths::get_singleton()) {
		return String();
	}
	return EditorPaths::get_singleton()->get_export_templates_dir().path_join(GODOT_VERSION_FULL_CONFIG);
}

void cmd_export_presets(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	String err;
	Array presets = _read_presets(err);
	if (!err.is_empty()) {
		r.fail("io_error", err);
		return;
	}
	Dictionary out;
	out["presets"] = presets;
	out["presets_file"] = IronCLI::get_project_dir().path_join("export_presets.cfg");
	String dir = _templates_dir();
	out["templates_dir"] = dir;
	out["templates_installed"] = !dir.is_empty() && DirAccess::exists(dir);
	r.result = out;
}

// The engine's own export classes, as the editor's Export dialog uses them: an EditorExport with every platform
// registered, holding export_presets.cfg. The one-shot CLI has no editor, so it makes its own (and removes it
// again); inside a running editor (the MCP server) the editor's is used.
class ExportSession {
	EditorExport *export_node = nullptr;
	bool owns = false;
	bool owns_settings = false;
	bool restore_editor_hint = false;

public:
	ExportSession() {
		if (EditorExport::get_singleton()) {
			export_node = EditorExport::get_singleton();
			return;
		}
		SceneTree *tree = SceneTree::get_singleton();
		if (!tree || !tree->get_root()) {
			return;
		}
		if (!Engine::get_singleton()->is_editor_hint()) {
			// EditorSettings (and the editor-only classes in a saved settings file) need the editor hint, like in the editor.
			Engine::get_singleton()->set_editor_hint(true);
			restore_editor_hint = true;
		}
		if (!EditorSettings::get_singleton()) {
			// The platforms read their options from the editor settings (created on first use, like the editor does).
			EditorSettings::create();
			owns_settings = true;
		}
		export_node = memnew(EditorExport);
		// Options of editor plugins that are not loaded here (Panorama, OpenXR, ...) stay in the file.
		export_node->set_keep_unknown_options(true);
		register_exporters();
		tree->get_root()->add_child(export_node); // Loads export_presets.cfg.
		owns = true;
	}

	~ExportSession() {
		if (owns && export_node) {
			export_node->get_parent()->remove_child(export_node); // Cleans the platforms up.
			memdelete(export_node);
		}
		if (owns_settings) {
			EditorSettings::destroy();
		}
		if (restore_editor_hint) {
			Engine::get_singleton()->set_editor_hint(false);
		}
	}

	EditorExport *get() const { return export_node; }
};

Dictionary _preset_entry(const String &p_name) {
	String err;
	Array presets = _read_presets(err);
	for (int i = 0; i < presets.size(); i++) {
		if (String(Dictionary(presets[i])["name"]) == p_name) {
			return presets[i];
		}
	}
	return Dictionary();
}

void cmd_export_preset_add(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	ExportSession session;
	EditorExport *exp = session.get();
	if (!exp) {
		r.fail("unavailable", "The export system is not available in this process");
		return;
	}
	const String name = str(p_inv, "name").strip_edges();
	const String platform_name = str(p_inv, "platform").strip_edges();
	if (name.is_empty()) {
		r.fail("usage", "The preset name must not be empty");
		return;
	}
	// The platform by name (case-insensitive), or by a unique prefix such as "windows".
	int platform_index = exp->get_export_platform_index_by_name(platform_name);
	Array names;
	int prefix_index = -1;
	int prefix_matches = 0;
	for (int i = 0; i < exp->get_export_platform_count(); i++) {
		const String n = exp->get_export_platform(i)->get_name();
		names.push_back(n);
		if (!platform_name.is_empty() && n.to_lower().begins_with(platform_name.to_lower())) {
			prefix_index = i;
			prefix_matches++;
		}
	}
	if (platform_index < 0 && prefix_matches == 1) {
		platform_index = prefix_index;
	}
	if (platform_index < 0) {
		Dictionary d;
		d["platforms"] = names;
		r.fail("invalid_value", prefix_matches > 1 ? "Ambiguous export platform '" + platform_name + "': it is a prefix of more than one platform" : "Unknown export platform '" + platform_name + "'", d);
		return;
	}
	if (exp->has_preset_with_name(name)) {
		r.fail("already_exists", "An export preset named '" + name + "' already exists");
		return;
	}
	Ref<EditorExportPlatform> platform = exp->get_export_platform(platform_index);
	Ref<EditorExportPreset> preset = platform->create_preset(); // The platform's default options.
	if (preset.is_null()) {
		r.fail("failed", "The platform " + platform->get_name() + " could not create a preset");
		return;
	}
	preset->set_name(name);
	if (has(p_inv, "export-path")) {
		preset->set_export_path(str(p_inv, "export-path"));
	}
	// Like the Export dialog: the first preset of a platform becomes its runnable one.
	const bool make_runnable = boolean(p_inv, "runnable") || exp->get_runnable_preset_for_platform(platform).is_null();
	exp->add_export_preset(preset);
	if (make_runnable) {
		exp->set_runnable_preset(preset);
	}
	exp->save_presets_now();
	Dictionary entry = _preset_entry(name);
	if (entry.is_empty()) {
		r.fail("io_error", "The preset was not written to " + IronCLI::get_project_dir().path_join("export_presets.cfg"));
		return;
	}
	Dictionary out;
	out["preset"] = entry;
	out["presets_file"] = IronCLI::get_project_dir().path_join("export_presets.cfg");
	r.result = out;
}

void cmd_export_preset_remove(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	ExportSession session;
	EditorExport *exp = session.get();
	if (!exp) {
		r.fail("unavailable", "The export system is not available in this process");
		return;
	}
	const String name = str(p_inv, "name");
	int index = -1;
	Array names;
	for (int i = 0; i < exp->get_export_preset_count(); i++) {
		const String n = exp->get_export_preset(i)->get_name();
		names.push_back(n);
		if (n == name) {
			index = i;
		}
	}
	if (index < 0) {
		Dictionary d;
		d["presets"] = names;
		r.fail("not_found", "No export preset named '" + name + "' in export_presets.cfg", d);
		return;
	}
	Ref<EditorExportPreset> preset = exp->get_export_preset(index);
	const String platform = preset->get_platform()->get_name();
	exp->unset_runnable_preset(preset);
	exp->remove_export_preset(index);
	exp->save_presets_now();
	Dictionary out;
	out["removed"] = name;
	out["platform"] = platform;
	out["presets_file"] = IronCLI::get_project_dir().path_join("export_presets.cfg");
	out["remaining"] = exp->get_export_preset_count();
	r.result = out;
}

void cmd_export_templates_install(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	String file = str(p_inv, "file");
	if (file.is_relative_path()) {
		file = OS::get_singleton()->get_cwd().path_join(file);
	}
	file = file.simplify_path();
	if (!FileAccess::exists(file)) {
		r.fail("not_found", "Templates archive not found: " + file);
		return;
	}
	if (!EditorPaths::get_singleton()) {
		r.fail("unavailable", "The editor paths are not available in this process");
		return;
	}
	String version;
	String error;
	int count = 0;
	Error err = ExportTemplateManager::install_templates_from_file(file, version, count, error);
	if (err != OK) {
		r.fail(err == ERR_CANT_OPEN || err == ERR_FILE_NOT_FOUND ? "invalid_value" : "io_error", error.is_empty() ? "Installing the templates failed" : error);
		return;
	}
	Dictionary out;
	out["file"] = file;
	out["version"] = version;
	out["installed_files"] = count;
	out["templates_dir"] = EditorPaths::get_singleton()->get_export_templates_dir().path_join(version);
	out["matches_engine_version"] = version == String(GODOT_VERSION_FULL_CONFIG);
	if (version != String(GODOT_VERSION_FULL_CONFIG)) {
		out["note"] = "The archive is for " + version + " but this engine is " + String(GODOT_VERSION_FULL_CONFIG) + ": export will not use these templates.";
	}
	r.result = out;
}

void cmd_export(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	String err;
	Array presets = _read_presets(err);
	if (!err.is_empty()) {
		r.fail("io_error", err);
		return;
	}
	String name = str(p_inv, "preset");
	Dictionary preset;
	for (int i = 0; i < presets.size(); i++) {
		if (String(Dictionary(presets[i])["name"]) == name) {
			preset = presets[i];
		}
	}
	if (preset.is_empty()) {
		Array names;
		for (int i = 0; i < presets.size(); i++) {
			names.push_back(Dictionary(presets[i])["name"]);
		}
		Dictionary d;
		d["presets"] = names;
		r.fail("not_found", "No export preset named '" + name + "' in export_presets.cfg", d);
		return;
	}
	String mode = boolean(p_inv, "pack") ? "pack" : (boolean(p_inv, "patch") ? "patch" : (boolean(p_inv, "debug") ? "debug" : "release"));
	if (mode == "debug" || mode == "release") {
		String custom = preset[mode == "debug" ? "custom_template_debug" : "custom_template_release"];
		String dir = _templates_dir();
		if (custom.is_empty() && (dir.is_empty() || !DirAccess::exists(dir))) {
			Dictionary d;
			d["templates_dir"] = dir;
			d["hint"] = "Install export templates for " + String(GODOT_VERSION_FULL_CONFIG) + ", set a custom template in the preset, or use --pack (no template needed).";
			r.fail("unavailable", "Export templates are not installed", d);
			return;
		}
	}
	String output = str(p_inv, "output");
	if (output.is_relative_path()) {
		output = OS::get_singleton()->get_cwd().path_join(output);
	}
	output = output.simplify_path();
	if (!DirAccess::exists(output.get_base_dir())) {
		DirAccess::make_dir_recursive_absolute(output.get_base_dir());
	}
	List<String> args = IronCLI::silent_engine_args(false);
	args.push_back("--path");
	args.push_back(IronCLI::get_project_dir());
	args.push_back(mode == "pack" ? "--export-pack" : (mode == "patch" ? "--export-patch" : (mode == "debug" ? "--export-debug" : "--export-release")));
	args.push_back(name);
	args.push_back(output);
	Array patches = p_inv.args.get("patches", Array());
	if (!patches.is_empty()) {
		PackedStringArray ps;
		for (int i = 0; i < patches.size(); i++) {
			ps.push_back(patches[i]);
		}
		args.push_back("--patches");
		args.push_back(String(",").join(ps));
	}
	_add_engine_args(p_inv, args);
	Dictionary out;
	out["preset"] = name;
	out["platform"] = preset["platform"];
	out["mode"] = mode;
	out["output"] = output;
	IronCLI::ProcessResult pr = IronCLI::run_process(IronCLI::get_engine_path(), args, _process_options(p_inv, 3600));
	bool ok = _finish_child(pr, out, r, "The export");
	out = r.result;
	out.erase("stdout");
	out["output_exists"] = FileAccess::exists(output) || DirAccess::exists(output);
	if (FileAccess::exists(output)) {
		out["size"] = (int64_t)FileAccess::get_file_as_bytes(output).size();
	}
	r.result = out;
	if (ok && !bool(out["output_exists"])) {
		r.fail("failed", "The export reported success but wrote no file at " + output);
	}
}

// ---------------------------------------------------------------------------- test

void cmd_test_engine(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	String binary = str(p_inv, "binary");
	if (binary.is_empty()) {
		binary = IronCLI::get_engine_path();
	} else if (binary.is_relative_path()) {
		binary = OS::get_singleton()->get_cwd().path_join(binary).simplify_path();
	}
	if (!FileAccess::exists(binary)) {
		r.fail("not_found", "Test binary not found: " + binary);
		return;
	}
	List<String> args = IronCLI::silent_engine_args(false);
	args.push_back("--test");
	if (has(p_inv, "case")) {
		args.push_back("--test-case=" + str(p_inv, "case"));
	}
	if (has(p_inv, "exclude")) {
		args.push_back("--test-case-exclude=" + str(p_inv, "exclude"));
	}
	if (has(p_inv, "source")) {
		args.push_back("--source-file=" + str(p_inv, "source"));
	}
	for (const String &a : p_inv.passthrough) {
		args.push_back(a);
	}
	// The engine's doctests need the source tree (tests/data) as the working directory.
	String source_root = str(p_inv, "source-root");
	if (source_root.is_empty() && binary.get_base_dir().get_file() == "bin") {
		source_root = binary.get_base_dir().get_base_dir();
	} else if (source_root.is_relative_path()) {
		source_root = OS::get_singleton()->get_cwd().path_join(source_root).simplify_path();
	}
	const bool has_source_root = !source_root.is_empty() && DirAccess::dir_exists_absolute(source_root.path_join("tests/data"));
	const String previous_cwd = OS::get_singleton()->get_cwd();
	if (has_source_root) {
		OS::get_singleton()->set_cwd(source_root);
	}
	IronCLI::ProcessResult pr = IronCLI::run_process(binary, args, _process_options(p_inv, 3600));
	OS::get_singleton()->set_cwd(previous_cwd);
	if (pr.error != OK) {
		r.fail("unavailable", "Could not start " + binary);
		return;
	}
	String all = pr.out + "\n" + pr.err;
	Dictionary out;
	out["binary"] = binary;
	out["source_root"] = has_source_root ? Variant(source_root) : Variant();
	out["exit_code"] = pr.exit_code;
	out["duration_ms"] = Math::round(pr.duration_ms);
	if (all.contains("compiled without support for unit tests")) {
		out["output"] = all.right(4096);
		r.result = out;
		r.fail("unavailable", "This binary was built without tests: build with tests=yes and pass --binary <path>");
		return;
	}
	if (all.contains("Test data not found")) {
		out["output"] = all.right(4096);
		r.result = out;
		r.fail("not_found", "The engine tests need the source tree (tests/data): pass --source-root <engine checkout>");
		return;
	}
	// "[doctest] test cases: 10 | 9 passed | 1 failed | 0 skipped"
	Dictionary counts;
	Array failed_cases;
	Vector<String> lines = all.split("\n");
	for (int i = 0; i < lines.size(); i++) {
		String l = lines[i].strip_edges();
		for (const char *kind : { "test cases:", "assertions:" }) {
			int at = l.find(kind);
			if (l.begins_with("[doctest]") && at >= 0) {
				Dictionary c;
				for (const String &part : l.substr(at + strlen(kind)).split("|")) {
					String p = part.strip_edges();
					if (p.is_empty()) {
						continue;
					}
					if (p.get_slice_count(" ") == 1) {
						c["total"] = p.to_int();
					} else {
						c[p.get_slicec(' ', p.get_slice_count(" ") - 1)] = p.get_slicec(' ', 0).to_int();
					}
				}
				counts[String(kind).trim_suffix(":").replace(" ", "_")] = c;
			}
		}
		if (l.begins_with("TEST CASE:")) {
			String name = l.substr(10).strip_edges();
			if (!failed_cases.has(name)) {
				failed_cases.push_back(name);
			}
		}
	}
	out["counts"] = counts;
	out["failed_cases"] = failed_cases;
	if (pr.exit_code != 0) {
		out["output"] = all.right(32768);
	}
	r.result = out;
	if (pr.timed_out) {
		r.fail("timeout", "The doctest run timed out");
	} else if (counts.is_empty()) {
		r.fail("process_failed", "No doctest summary in the output (exit code " + itos(pr.exit_code) + ")");
	} else if (pr.exit_code != 0) {
		r.fail("tests_failed", vformat("%d test case(s) failed", int(Dictionary(counts.get("test_cases", Dictionary())).get("failed", 0))));
	}
}

void cmd_test_project(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	String scene = str(p_inv, "scene");
	String convention;
	if (!scene.is_empty()) {
		scene = IronCLI::to_res_path(scene);
		convention = "scene";
	} else if (ResourceLoader::exists("res://tests/TestRunner.tscn")) {
		// Convention: a TestRunner scene that prints "PASS name" / "FAIL name: why" and "N/M tests passed", then quits
		// with 0 when everything passed.
		scene = "res://tests/TestRunner.tscn";
		convention = "TestRunner";
	} else {
		scene = ResourceUID::ensure_path(GLOBAL_GET("application/run/main_scene"));
		convention = "main_scene";
	}
	if (scene.is_empty()) {
		r.fail("usage", "Nothing to run: no --scene, no res://tests/TestRunner.tscn and no main scene");
		return;
	}
	if (!ResourceLoader::exists(scene)) {
		r.fail("not_found", "Scene not found: " + scene);
		return;
	}
	List<String> args = IronCLI::silent_engine_args(false);
	args.push_back("--path");
	args.push_back(IronCLI::get_project_dir());
	args.push_back("--scene");
	args.push_back(scene);
	int64_t quit_after = integer(p_inv, "quit-after", convention == "TestRunner" ? 0 : 600);
	if (quit_after > 0) {
		args.push_back("--quit-after");
		args.push_back(itos(quit_after));
	}
	if (has(p_inv, "fixed-fps")) {
		args.push_back("--fixed-fps");
		args.push_back(itos(integer(p_inv, "fixed-fps")));
	}
	_add_engine_args(p_inv, args);
	if (!p_inv.passthrough.is_empty() || has(p_inv, "filter")) {
		args.push_back("--");
		if (has(p_inv, "filter")) {
			args.push_back("--filter=" + str(p_inv, "filter"));
		}
		for (const String &a : p_inv.passthrough) {
			args.push_back(a);
		}
	}
	Dictionary out;
	out["scene"] = scene;
	out["convention"] = convention;
	IronCLI::ProcessResult pr = IronCLI::run_process(IronCLI::get_engine_path(), args, _process_options(p_inv, 1800));
	bool ran = _finish_child(pr, out, r, "The test run");
	out = r.result;
	int passed = 0;
	Array failures;
	Variant summary;
	for (const String &raw : (pr.out + "\n" + pr.err).split("\n", false)) {
		String l = raw.strip_edges();
		if (l.begins_with("PASS ")) {
			passed++;
		} else if (l.begins_with("FAIL ")) {
			Dictionary f;
			String rest = l.substr(5);
			int colon = rest.find(": ");
			f["name"] = colon >= 0 ? rest.substr(0, colon) : rest;
			f["message"] = colon >= 0 ? rest.substr(colon + 2) : String();
			failures.push_back(f);
		} else if (l.ends_with(" tests passed") && l.get_slicec(' ', 0).contains_char('/')) {
			summary = l;
		}
	}
	Dictionary tests;
	tests["passed"] = passed;
	tests["failed"] = failures.size();
	tests["total"] = passed + failures.size();
	tests["failures"] = failures;
	if (summary.get_type() != Variant::NIL) {
		tests["summary"] = summary;
	}
	out["tests"] = tests;
	if (ran) {
		out.erase("stdout");
	}
	r.result = out;
	if (ran && !failures.is_empty()) {
		r.fail("tests_failed", vformat("%d test(s) failed", failures.size()));
	} else if (!ran && r.error_code == "process_failed" && !failures.is_empty()) {
		r.fail("tests_failed", vformat("%d test(s) failed", failures.size()));
	}
}

// ---------------------------------------------------------------------------- mcp

void cmd_mcp(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
#ifdef MODULE_MCP_ENABLED
	List<String> args = IronCLI::silent_engine_args(false);
	args.push_back("--mcp-server");
	if (IronCLI::is_project_loaded()) {
		args.push_back("--path");
		args.push_back(IronCLI::get_project_dir());
	}
	String engine = IronCLI::get_engine_path();
	// The MCP server owns stdin/stdout: replace this process with it.
	IronCLI::restore_stdout();
	Vector<CharString> storage;
	storage.push_back(engine.utf8());
	for (const String &a : args) {
		storage.push_back(a.utf8());
	}
	Vector<char *> argv;
	for (int i = 0; i < storage.size(); i++) {
		argv.push_back((char *)storage[i].get_data());
	}
	argv.push_back(nullptr);
#ifdef WINDOWS_ENABLED
	_execv(storage[0].get_data(), argv.ptr());
#else
	execv(storage[0].get_data(), argv.ptr());
#endif
	r.fail("unavailable", "Could not start the MCP server");
#else
	r.fail("unavailable", "The MCP module is not compiled into this engine");
#endif
}

// ---------------------------------------------------------------------------- server

void cmd_server(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	const bool detach = boolean(p_inv, "detach");
	const bool wait = boolean(p_inv, "wait");
	if (detach && wait) {
		r.fail("usage", "--detach and --wait cannot be combined");
		return;
	}
	List<String> args;
	Dictionary out;
	String error;
	// Only the attached (exec) server owns the terminal, so only it reads console commands.
	if (IronCLIServer::command_line(p_inv, !detach && !wait, args, out, error) != OK) {
		r.fail(error.begins_with("Scene not found") ? "not_found" : "usage", error);
		return;
	}
	out["command_line"] = Variant(IronCLIUtil::list_to_array(args));
	String engine = IronCLI::get_engine_path();
	if (wait) {
		IronCLI::ProcessResult pr = IronCLI::run_process(engine, args, _process_options(p_inv, 0));
		_finish_child(pr, out, r, "The server");
		return;
	}
	if (detach) {
		ProcessID pid = 0;
		Error err = OS::get_singleton()->create_process(engine, args, &pid);
		if (err != OK) {
			r.fail("unavailable", "Could not start the server: " + itos(err));
			return;
		}
		out["pid"] = (int64_t)pid;
		out["detached"] = true;
		r.result = out;
		return;
	}
	// Attached: this process becomes the server, so its console reads this terminal.
	if (IronCLI::get_session_depth() > 0) {
		r.fail("usage", "Inside batch or shell, start the server with --detach or --wait");
		return;
	}
	IronCLI::restore_stdout();
	Vector<CharString> storage;
	storage.push_back(engine.utf8());
	for (const String &a : args) {
		storage.push_back(a.utf8());
	}
	Vector<char *> argv;
	for (int i = 0; i < storage.size(); i++) {
		argv.push_back((char *)storage[i].get_data());
	}
	argv.push_back(nullptr);
#ifdef WINDOWS_ENABLED
	_execv(storage[0].get_data(), argv.ptr());
#else
	execv(storage[0].get_data(), argv.ptr());
#endif
	r.fail("unavailable", "Could not start the server");
}

} // namespace

Error IronCLIServer::command_line(const IronCLI::Invocation &p_inv, bool p_console, List<String> &r_args, Dictionary &r_info, String &r_error) {
	const int64_t port = integer(p_inv, "port", 27015);
	if (port < 1 || port > 65535) {
		r_error = vformat("--port must be from 1 to 65535, got %d", port);
		return ERR_INVALID_PARAMETER;
	}
	const String transport = str(p_inv, "transport", "enet");
	if (transport != "enet" && transport != "websocket" && transport != "webrtc") {
		r_error = "--transport must be enet, websocket or webrtc";
		return ERR_INVALID_PARAMETER;
	}
	r_args = IronCLI::silent_engine_args(false);
	r_args.push_back("--dedicated-server");
	if (IronCLI::is_project_loaded()) {
		r_args.push_back("--path");
		r_args.push_back(IronCLI::get_project_dir());
	}
	String scene = str(p_inv, "scene");
	if (!scene.is_empty()) {
		scene = IronCLI::to_res_path(scene);
		if (IronCLI::is_project_loaded() && !ResourceLoader::exists(scene)) {
			r_error = "Scene not found: " + scene;
			return ERR_FILE_NOT_FOUND;
		}
		r_args.push_back("--scene");
		r_args.push_back(scene);
	}
	r_args.push_back(vformat("--server-port=%d", port));
	r_args.push_back("--server-transport=" + transport);
	if (has(p_inv, "name")) {
		const String name = str(p_inv, "name");
		if (name.is_empty()) {
			r_error = "--name cannot be empty";
			return ERR_INVALID_PARAMETER;
		}
		r_args.push_back("--server-name=" + name);
		r_info["name"] = name;
	}
	if (has(p_inv, "max-players")) {
		const int64_t max_players = integer(p_inv, "max-players");
		if (max_players < 1) {
			r_error = "--max-players must be at least 1";
			return ERR_INVALID_PARAMETER;
		}
		r_args.push_back(vformat("--server-max-players=%d", max_players));
		r_info["max_players"] = max_players;
	}
	if (has(p_inv, "password")) {
		r_args.push_back("--server-password=" + str(p_inv, "password"));
	}
	if (boolean(p_inv, "private")) {
		r_args.push_back("--server-private");
	}
	Array data = p_inv.args.get("data", Array());
	for (int i = 0; i < data.size(); i++) {
		const String pair = data[i];
		if (pair.find_char('=') <= 0) {
			r_error = "--data needs key=value, got '" + pair + "'";
			return ERR_INVALID_PARAMETER;
		}
		r_args.push_back("--server-data=" + pair);
	}
	if (has(p_inv, "tickrate")) {
		const int64_t tickrate = integer(p_inv, "tickrate");
		if (tickrate < 1 || tickrate > 1000) {
			r_error = "--tickrate must be from 1 to 1000";
			return ERR_INVALID_PARAMETER;
		}
		r_args.push_back(vformat("--server-tickrate=%d", tickrate));
	}
	if (!p_console) {
		r_args.push_back("--server-no-console");
	}
	if (has(p_inv, "quit-after")) {
		r_args.push_back("--quit-after");
		r_args.push_back(itos(integer(p_inv, "quit-after")));
	}
	_add_engine_args(p_inv, r_args);
	if (!p_inv.passthrough.is_empty()) {
		r_args.push_back("--");
		for (const String &a : p_inv.passthrough) {
			r_args.push_back(a);
		}
	}
	r_info["port"] = port;
	r_info["transport"] = transport;
	if (transport == "websocket") {
		r_info["target"] = vformat("ws://127.0.0.1:%d", port);
	} else if (transport == "webrtc") {
		r_info["target"] = vformat("webrtc://127.0.0.1:%d", port);
	} else {
		r_info["target"] = vformat("127.0.0.1:%d", port);
	}
	return OK;
}

void iron_cli_register_process_commands() {
	auto timeout_flag = [](double p_default) {
		return flag("timeout", IronCLI::ARG_FLOAT, "Kill the child after this many seconds (0 = never).", p_default);
	};
	auto engine_arg_flag = []() {
		return flag("engine-arg", IronCLI::ARG_LIST, "Extra engine command-line argument for the child (repeatable), e.g. --engine-arg=--verbose.");
	};
	{
		IronCLI::CommandSpec c;
		c.name = "editor";
		c.group = "run";
		c.summary = "Open the GUI editor on the project (detached unless --wait).";
		c.needs_project = true;
		c.passthrough = true;
		c.flags.push_back(flag("wait", IronCLI::ARG_BOOL, "Wait for the editor to exit and report its exit code and errors."));
		c.flags.push_back(flag("headless", IronCLI::ARG_BOOL, "Run the editor without a display (automation)."));
		c.flags.push_back(flag("background", IronCLI::ARG_BOOL, "Hidden, never-focused window with real rendering."));
		c.flags.push_back(flag("quit-after", IronCLI::ARG_INT, "Quit after this many main-loop iterations."));
		c.flags.push_back(timeout_flag(0));
		c.flags.push_back(flag("stream", IronCLI::ARG_BOOL, "With --wait: echo the child's output live on stderr."));
		c.flags.push_back(engine_arg_flag());
		c.examples.push_back("iron editor");
		c.examples.push_back("iron editor --headless --quit-after 60 --wait");
		c.output = "{pid, detached} or, with --wait, {exit_code, duration_ms, errors, warnings, stdout, stderr}";
		c.handler = cmd_editor;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "run";
		c.group = "run";
		c.summary = "Run the project (main scene or --scene) in a child engine and report exit code, duration and errors.";
		c.description = "Default is a normal game window. Agents should pass --headless (no display, dummy audio) or --background (hidden window, real rendering) plus --quit-after or --timeout. Arguments after -- reach the game (OS.GetCmdlineUserArgs).";
		c.needs_project = true;
		c.passthrough = true;
		c.flags.push_back(flag("scene", IronCLI::ARG_PATH, "Scene to run instead of the main scene."));
		c.flags.push_back(flag("quit-after", IronCLI::ARG_INT, "Quit after this many main-loop iterations."));
		c.flags.push_back(flag("fixed-fps", IronCLI::ARG_INT, "Simulate a fixed frame rate (deterministic timing)."));
		c.flags.push_back(flag("headless", IronCLI::ARG_BOOL, "No display and dummy audio."));
		c.flags.push_back(flag("background", IronCLI::ARG_BOOL, "Hidden, never-focused window with real rendering, dummy audio."));
		c.flags.push_back(flag("mute", IronCLI::ARG_BOOL, "Dummy audio driver in windowed mode."));
		c.flags.push_back(flag("verbose", IronCLI::ARG_BOOL, "Pass --verbose to the game."));
		c.flags.push_back(flag("rendering-driver", IronCLI::ARG_STRING, "Rendering driver of the game (opengl3, opengl3_es, opengl3_angle, vulkan, metal), instead of the project's. No effect with --headless. A fallback shows up in result.warnings."));
		c.flags.push_back(flag("stream", IronCLI::ARG_BOOL, "Echo the game's output live on stderr while capturing it."));
		c.flags.push_back(timeout_flag(0));
		c.flags.push_back(engine_arg_flag());
		c.examples.push_back("iron run --headless --quit-after 300");
		c.examples.push_back("iron run --scene res://levels/test.tscn --background --fixed-fps 60 --quit-after 120 -- --seed=4");
		c.output = "{scene, requested_rendering_driver?, exit_code, timed_out, duration_ms, errors: [{level, message, at?}], warnings, stdout, stderr, command_line}";
		c.handler = cmd_run;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "server";
		c.group = "run";
		c.summary = "Run the project as a headless dedicated server (Iron networking lobby with no local player).";
		c.description = "Starts the engine with --dedicated-server: once the main scene (or --scene) is ready a lobby is hosted with these options. By default this process becomes the server and its terminal is the server console (status, kick, ban, grant, quit, ...; type help). --detach starts it in the background and returns its pid; --wait runs it as a child and reports its output when it exits (use --quit-after or --timeout). Arguments after -- reach the game.";
		c.needs_project = true;
		c.passthrough = true;
		c.flags.push_back(flag("scene", IronCLI::ARG_PATH, "Scene to host instead of the main scene."));
		c.flags.push_back(flag("port", IronCLI::ARG_INT, "Listen port.", 27015));
		c.flags.push_back(flag("name", IronCLI::ARG_STRING, "Lobby name."));
		c.flags.push_back(flag("max-players", IronCLI::ARG_INT, "Player slots (the server takes none)."));
		c.flags.push_back(flag("password", IronCLI::ARG_STRING, "Password joiners must send."));
		c.flags.push_back(choice("transport", { "enet", "websocket", "webrtc" }, "Transport clients connect with.", "enet"));
		c.flags.push_back(flag("private", IronCLI::ARG_BOOL, "Do not answer LAN lobby queries."));
		c.flags.push_back(flag("data", IronCLI::ARG_LIST, "Lobby data key=value (repeatable)."));
		c.flags.push_back(flag("tickrate", IronCLI::ARG_INT, "Server frames per second (default 60)."));
		c.flags.push_back(flag("detach", IronCLI::ARG_BOOL, "Start the server in the background and return its pid (no console)."));
		c.flags.push_back(flag("wait", IronCLI::ARG_BOOL, "Run the server as a child and report its exit code and output (no console)."));
		c.flags.push_back(flag("quit-after", IronCLI::ARG_INT, "Stop after this many frames."));
		c.flags.push_back(flag("stream", IronCLI::ARG_BOOL, "With --wait: echo the server's output live on stderr."));
		c.flags.push_back(timeout_flag(0));
		c.flags.push_back(engine_arg_flag());
		c.examples.push_back("iron server --port 27015 --name \"EU 1\" --max-players 16");
		c.examples.push_back("iron server --detach --transport websocket --password secret");
		c.examples.push_back("iron server --wait --quit-after 600 --stream");
		c.output = "None when attached (the process becomes the server); with --detach {pid, target, port, transport, command_line}; with --wait {target, exit_code, duration_ms, errors, warnings, stdout, stderr, command_line}";
		c.handler = cmd_server;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "import";
		c.group = "run";
		c.summary = "Import (or reimport) the project's assets headless and report import errors.";
		c.needs_project = true;
		c.flags.push_back(flag("strict", IronCLI::ARG_BOOL, "Fail when the import printed any error."));
		c.flags.push_back(flag("stream", IronCLI::ARG_BOOL, "Echo the importer output live on stderr."));
		c.flags.push_back(timeout_flag(1800));
		c.flags.push_back(engine_arg_flag());
		c.examples.push_back("iron import");
		c.output = "{exit_code, duration_ms, errors, warnings, imported_files, new_imported_files, stderr}";
		c.handler = cmd_import;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "build";
		c.group = "run";
		c.summary = "Build the project's C# solution with dotnet and return the diagnostics as JSON.";
		c.description = "Runs `dotnet build` on the solution (or csproj) with GodotTargetPlatform set like the editor. The assembly lands in .iron/mono/temp/bin/<configuration>/. Honors NUGET_PACKAGES and the project's NuGet.Config.";
		c.needs_project = true;
		c.flags.push_back(choice("configuration", { "Debug", "ExportDebug", "ExportRelease" }, "Build configuration.", "Debug"));
		c.flags.push_back(flag("rebuild", IronCLI::ARG_BOOL, "Disable incremental build."));
		c.flags.push_back(choice("verbosity", { "quiet", "minimal", "normal", "detailed", "diagnostic" }, "MSBuild verbosity.", "quiet"));
		c.flags.push_back(flag("property", IronCLI::ARG_LIST, "Extra MSBuild property Name=Value (repeatable)."));
		c.flags.push_back(flag("stream", IronCLI::ARG_BOOL, "Echo dotnet output live on stderr."));
		c.flags.push_back(timeout_flag(900));
		c.examples.push_back("iron build");
		c.examples.push_back("iron build --configuration ExportRelease --rebuild");
		c.output = "{project, configuration, exit_code, error_count, warning_count, diagnostics: [{severity, code, message, file, line, column, project}], assembly_path, assembly_exists, assembly_updated}";
		c.handler = cmd_build;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "export presets";
		c.group = "export";
		c.summary = "List the export presets in export_presets.cfg and whether export templates are installed.";
		c.needs_project = true;
		c.examples.push_back("iron export presets");
		c.output = "{presets: [{index, name, platform, runnable, export_path, ...}], templates_dir, templates_installed}";
		c.handler = cmd_export_presets;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "export preset add";
		c.group = "export";
		c.summary = "Create an export preset in export_presets.cfg with the platform's default options.";
		c.description = "Uses the engine's own export classes, as the editor's Export dialog does. <platform> is a platform name as `export preset add` lists it when it is unknown: Linux, Windows Desktop, macOS, Web, Android or iOS (case-insensitive, a unique prefix such as `windows` works). The first preset of a platform becomes its runnable one; --runnable makes this one it.";
		c.needs_project = true;
		c.positionals.push_back(pos("name", IronCLI::ARG_STRING, "Name of the new preset."));
		c.positionals.push_back(pos("platform", IronCLI::ARG_STRING, "Export platform."));
		c.flags.push_back(flag("export-path", IronCLI::ARG_STRING, "Default export path of the preset (relative to the project). Not --path: that selects the project."));
		c.flags.push_back(flag("runnable", IronCLI::ARG_BOOL, "Make this the runnable preset of its platform."));
		c.examples.push_back("iron export preset add Linux Linux --export-path build/game.x86_64");
		c.output = "{preset: {index, name, platform, runnable, export_path, ...}, presets_file}";
		c.handler = cmd_export_preset_add;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "export preset remove";
		c.group = "export";
		c.summary = "Delete an export preset from export_presets.cfg.";
		c.needs_project = true;
		c.positionals.push_back(pos("name", IronCLI::ARG_STRING, "Name of the preset to delete."));
		c.examples.push_back("iron export preset remove Linux");
		c.output = "{removed, platform, presets_file, remaining}";
		c.handler = cmd_export_preset_remove;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "export templates install";
		c.group = "export";
		c.summary = "Install a local export templates archive (.tpz) into the editor's templates folder.";
		c.description = "Does what the editor's Export Template Manager does for \"Install from File\": reads templates/version.txt, extracts the archive under <data dir>/export_templates/<version>. Downloading templates is not supported.";
		c.positionals.push_back(pos("file", IronCLI::ARG_PATH, "The .tpz archive (relative to the working directory)."));
		c.examples.push_back("iron export templates install Downloads/export_templates.tpz");
		c.output = "{file, version, installed_files, templates_dir, matches_engine_version, note?}";
		c.handler = cmd_export_templates_install;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "export";
		c.group = "export";
		c.summary = "Export the project with a preset (release by default; --debug, --pack or --patch).";
		c.description = "Runs the editor exporter headless in a child process. --pack writes a .pck/.zip and needs no export template.";
		c.needs_project = true;
		c.positionals.push_back(pos("preset", IronCLI::ARG_STRING, "Preset name from export_presets.cfg."));
		c.positionals.push_back(pos("output", IronCLI::ARG_PATH, "Output file (relative to the working directory)."));
		c.flags.push_back(flag("release", IronCLI::ARG_BOOL, "Release export (default)."));
		c.flags.push_back(flag("debug", IronCLI::ARG_BOOL, "Debug export."));
		c.flags.push_back(flag("pack", IronCLI::ARG_BOOL, "Only export the game pack (.pck or .zip)."));
		c.flags.push_back(flag("patch", IronCLI::ARG_BOOL, "Export a patch pack with only the changed files."));
		c.flags.push_back(flag("patches", IronCLI::ARG_LIST, "Base packs for --patch (repeatable)."));
		c.flags.push_back(flag("stream", IronCLI::ARG_BOOL, "Echo exporter output live on stderr."));
		c.flags.push_back(timeout_flag(3600));
		c.flags.push_back(engine_arg_flag());
		c.examples.push_back("iron export \"macOS\" build/game.zip");
		c.examples.push_back("iron export Linux build/game.pck --pack");
		c.output = "{preset, platform, mode, output, output_exists, size, exit_code, duration_ms, errors, warnings}";
		c.handler = cmd_export;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "test engine";
		c.group = "test";
		c.summary = "Run the engine's doctest suite (needs a tests=yes binary) and report counts and failing cases.";
		c.passthrough = true;
		c.flags.push_back(flag("case", IronCLI::ARG_STRING, "Doctest --test-case filter, e.g. '*[IronCLI]*'."));
		c.flags.push_back(flag("exclude", IronCLI::ARG_STRING, "Doctest --test-case-exclude filter."));
		c.flags.push_back(flag("source-root", IronCLI::ARG_PATH, "Engine checkout the tests run in (needs tests/data). Default: the parent of the binary's bin/ folder."));
		c.flags.push_back(flag("source", IronCLI::ARG_STRING, "Doctest --source-file filter."));
		c.flags.push_back(flag("binary", IronCLI::ARG_PATH, "Engine binary built with tests=yes (default: this engine)."));
		c.flags.push_back(flag("stream", IronCLI::ARG_BOOL, "Echo doctest output live on stderr."));
		c.flags.push_back(timeout_flag(3600));
		c.examples.push_back("iron test engine --binary bin/iron.macos.editor.dev.arm64 --case '*[IronCLI]*'");
		c.output = "{binary, exit_code, duration_ms, counts: {test_cases: {total, passed, failed, skipped}, assertions: {...}}, failed_cases}";
		c.handler = cmd_test_engine;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "test project";
		c.group = "test";
		c.summary = "Run the project's tests headless: --scene, else res://tests/TestRunner.tscn, else the main scene.";
		c.description = "Runs the scene in a headless child and reports exit code and engine errors. When the scene follows the TestRunner convention (prints `PASS name`, `FAIL name: reason` and `N/M tests passed`, then quits with 0 only if all passed) the counts and failures are parsed. Arguments after -- (and --filter) reach the scene.";
		c.needs_project = true;
		c.passthrough = true;
		c.flags.push_back(flag("scene", IronCLI::ARG_PATH, "Scene to run."));
		c.flags.push_back(flag("filter", IronCLI::ARG_STRING, "Passed to the scene as --filter=<value> (TestRunner convention)."));
		c.flags.push_back(flag("quit-after", IronCLI::ARG_INT, "Quit after this many iterations (default: 600, or none for a TestRunner)."));
		c.flags.push_back(flag("fixed-fps", IronCLI::ARG_INT, "Simulate a fixed frame rate."));
		c.flags.push_back(flag("stream", IronCLI::ARG_BOOL, "Echo the run's output live on stderr."));
		c.flags.push_back(timeout_flag(600));
		c.flags.push_back(engine_arg_flag());
		c.examples.push_back("iron test project");
		c.examples.push_back("iron test project --filter Movement --timeout 600");
		c.output = "{scene, convention, exit_code, duration_ms, tests: {passed, failed, total, failures, summary?}, errors, warnings}";
		c.handler = cmd_test_project;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "mcp";
		c.group = "general";
		c.summary = "Replace this process with the MCP (Model Context Protocol) server on stdin/stdout.";
		c.description = "Equivalent to `iron-engine --headless --mcp-server --path <project>`. Prints no envelope: stdout carries JSON-RPC.";
		c.examples.push_back("iron mcp --project path/to/game");
		c.output = "None (the process becomes the MCP server).";
		c.session = true;
		c.handler = cmd_mcp;
		IronCLI::add_command(c);
	}
}
