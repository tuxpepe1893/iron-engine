/**************************************************************************/
/* iron_cli_util.cpp                                                      */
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

// Iron CLI: helpers shared by the command groups.

#include "iron_cli_util.h"

#include "iron_cli.h"

#include "core/config/engine.h"
#include "core/config/project_settings.h"
#include "core/io/config_file.h"
#include "core/io/dir_access.h"
#include "core/io/file_access.h"
#include "core/io/json.h"
#include "core/io/resource_uid.h"
#include "core/io/xml_parser.h"
#include "core/object/class_db.h"
#include "core/os/os.h"
#include "core/templates/hash_set.h"
#include "core/version.h"
#include "editor/project_manager/project_scaffold.h"
#include "servers/rendering/rendering_server.h"

String IronCLIUtil::panorama_server_name = "PanoramaServer";
String IronCLIUtil::panorama_view_class = "PanoramaView";

bool IronCLIUtil::panorama_available() {
	return Engine::get_singleton()->has_singleton(panorama_server_name) && ClassDB::class_exists(panorama_view_class);
}

Object *IronCLIUtil::panorama_server() {
	if (!Engine::get_singleton()->has_singleton(panorama_server_name)) {
		return nullptr;
	}
	return Engine::get_singleton()->get_singleton_object(panorama_server_name);
}

String IronCLIUtil::godot_sharp_dir() {
	String dir = IronCLI::get_engine_path().get_base_dir().path_join("GodotSharp");
	if (DirAccess::exists(dir)) {
		return dir;
	}
#ifdef MACOS_ENABLED
	// A bundle may keep it in Resources.
	String res = IronCLI::get_engine_path().get_base_dir().get_base_dir().path_join("Resources/GodotSharp");
	if (DirAccess::exists(res)) {
		return res;
	}
#endif
	return String();
}

String IronCLIUtil::nuget_feed_dir() {
	String dir = godot_sharp_dir();
	if (dir.is_empty()) {
		return String();
	}
	String feed = dir.path_join("Tools/nupkgs");
	return DirAccess::exists(feed) ? feed : String();
}

String IronCLIUtil::nuget_config_text(const String &p_feed) {
	String t;
	t += "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n";
	t += "<configuration>\n";
	t += "  <packageSources>\n";
	// Start from an empty list: a broken source in the user-level NuGet.Config (NU1301) must not break the project.
	t += "    <clear />\n";
	if (!p_feed.is_empty()) {
		t += "    <add key=\"IronEngine\" value=\"" + p_feed.xml_escape(true) + "\" />\n";
	}
	t += "    <add key=\"nuget.org\" value=\"https://api.nuget.org/v3/index.json\" />\n";
	t += "  </packageSources>\n";
	if (!p_feed.is_empty()) {
		t += "  <packageSourceMapping>\n";
		t += "    <clear />\n";
		t += "    <packageSource key=\"IronEngine\">\n";
		for (const char *id : { "Godot.NET.Sdk", "GodotSharp", "GodotSharpEditor", "Godot.SourceGenerators" }) {
			t += vformat("      <package pattern=\"%s\" />\n", id);
		}
		t += "    </packageSource>\n";
		t += "    <packageSource key=\"nuget.org\"><package pattern=\"*\" /></packageSource>\n";
		t += "  </packageSourceMapping>\n";
	}
	t += "</configuration>\n";
	return t;
}

String IronCLIUtil::nuget_packages_dir() {
	String dir = OS::get_singleton()->get_environment("NUGET_PACKAGES");
	if (dir.is_empty()) {
		String home = OS::get_singleton()->get_environment("HOME");
		if (home.is_empty()) {
			home = OS::get_singleton()->get_environment("USERPROFILE");
		}
		if (home.is_empty()) {
			return String();
		}
		dir = home.path_join(".nuget/packages");
	}
	return dir;
}

Vector<String> IronCLIUtil::nuget_config_local_sources(const String &p_config_path) {
	Vector<String> sources;
	Ref<XMLParser> parser;
	parser.instantiate();
	if (parser->open(p_config_path) != OK) {
		return sources;
	}
	bool in_package_sources = false;
	while (parser->read() == OK) {
		if (parser->get_node_type() == XMLParser::NODE_ELEMENT) {
			const String name = parser->get_node_name();
			if (name == "packageSources") {
				in_package_sources = !parser->is_empty();
			} else if (in_package_sources && name == "clear") {
				sources.clear(); // Applies to the sources listed before it; user-level sources are not read here.
			} else if (in_package_sources && name == "add" && parser->has_attribute("value")) {
				String value = parser->get_named_attribute_value("value");
				if (value.is_relative_path()) {
					value = p_config_path.get_base_dir().path_join(value);
				}
				if (DirAccess::exists(value)) {
					sources.push_back(value.simplify_path());
				}
			}
		} else if (parser->get_node_type() == XMLParser::NODE_ELEMENT_END && parser->get_node_name() == "packageSources") {
			in_package_sources = false;
		}
	}
	return sources;
}

Array IronCLIUtil::evict_stale_nuget_packages(const Vector<String> &p_feeds) {
	Array evicted;
	const String cache = nuget_packages_dir();
	if (p_feeds.is_empty() || cache.is_empty() || !DirAccess::exists(cache)) {
		return evicted;
	}
	HashSet<String> seen;
	for (const String &feed : p_feeds) {
		for (const String &file : DirAccess::get_files_at(feed)) {
			if (!file.ends_with(".nupkg") || seen.has(file)) {
				continue; // Not .snupkg symbols; an earlier feed wins, as the same package is only extracted once.
			}
			seen.insert(file);
			// The cache lays packages out as <id>/<version>/<id>.<version>.nupkg, all lowercase. Ids and versions both
			// contain dots, so try every split of the file name; only the real one exists in the cache.
			const String stem = file.get_basename().to_lower();
			String feed_hash;
			for (int dot = stem.find_char('.'); dot > 0; dot = stem.find_char('.', dot + 1)) {
				const String dir = cache.path_join(stem.substr(0, dot)).path_join(stem.substr(dot + 1));
				const String cached = dir.path_join(stem + ".nupkg");
				if (!FileAccess::exists(cached)) {
					continue;
				}
				if (feed_hash.is_empty()) {
					feed_hash = FileAccess::get_sha256(feed.path_join(file));
				}
				if (FileAccess::get_sha256(cached) != feed_hash) {
					Ref<DirAccess> da = DirAccess::open(dir);
					if (da.is_valid() && da->erase_contents_recursive() == OK && DirAccess::remove_absolute(dir) == OK) {
						evicted.push_back(stem.substr(0, dot) + " " + stem.substr(dot + 1));
					}
				}
				break;
			}
		}
	}
	return evicted;
}

// The fallback without git: the project folder's own .gitignore.
static bool _own_gitignore_ignores_nuget_config(const String &p_project_dir) {
	Ref<FileAccess> f = FileAccess::open(p_project_dir.path_join(".gitignore"), FileAccess::READ);
	if (f.is_null()) {
		return false;
	}
	while (!f->eof_reached()) {
		const String line = f->get_line().strip_edges().trim_prefix("/").to_lower();
		if (line == "nuget.config") {
			return true;
		}
	}
	return false;
}

bool IronCLIUtil::gitignore_ignores_nuget_config(const String &p_project_dir) {
	// Ask git: the project may be a subdirectory of a repository whose root .gitignore (or a parent directory's, or
	// .git/info/exclude) ignores the file. `check-ignore -q` exits 0 when the path is ignored, 1 when it is not and
	// 128 when git cannot tell (no repository, or git failed).
	const String git = IronProjectScaffold::find_git();
	if (!git.is_empty()) {
		List<String> args;
		args.push_back("-C");
		args.push_back(p_project_dir);
		args.push_back("check-ignore");
		args.push_back("-q");
		args.push_back("--");
		args.push_back("NuGet.Config");
		String out;
		int exit_code = -1;
		if (OS::get_singleton()->execute(git, args, &out, &exit_code, true) == OK) {
			if (exit_code == 0) {
				return true;
			}
			if (exit_code == 1) {
				return false;
			}
		}
	}
	return _own_gitignore_ignores_nuget_config(p_project_dir);
}

String IronCLIUtil::dotnet_target_framework() {
	return "net" + itos(dotnet_minimum_sdk_major()) + ".0";
}

int IronCLIUtil::dotnet_minimum_sdk_major() {
	return 11;
}

String IronCLIUtil::godot_sharp_package_version() {
	String v = vformat("%d.%d.%d", GODOT_VERSION_MAJOR, GODOT_VERSION_MINOR, GODOT_VERSION_PATCH);
	String status = GODOT_VERSION_STATUS;
	if (status != "stable") {
		return v + "-" + status + ".iron." IRON_VERSION_NUMBER;
	}
	return v + "-iron." IRON_VERSION_NUMBER;
}

Variant IronCLIUtil::last_envelope(const String &p_output) {
	Vector<String> lines = p_output.split("\n", false);
	for (int i = lines.size() - 1; i >= 0; i--) {
		String l = lines[i].strip_edges();
		if (!l.begins_with("{")) {
			continue;
		}
		JSON json;
		// Keep integers as integers (exit_code, frames, sizes), or a child's envelope would print them as 2.0.
		if (json.parse_keeping_integers(l) == OK && json.get_data().get_type() == Variant::DICTIONARY) {
			return json.get_data();
		}
	}
	return Variant();
}

bool IronCLIUtil::display_available() {
#if defined(WINDOWS_ENABLED) || defined(MACOS_ENABLED)
	return true;
#else
	return OS::get_singleton()->has_environment("DISPLAY") || OS::get_singleton()->has_environment("WAYLAND_DISPLAY");
#endif
}

Dictionary IronCLIUtil::rendering_info() {
	OS *os = OS::get_singleton();
	Dictionary out;
	const String requested = os->get_requested_rendering_driver_name();
	const String driver = os->get_current_rendering_driver_name();
	out["requested_driver"] = requested;
	out["driver"] = driver;
	out["fell_back"] = os->get_current_rendering_driver_name_source() == OS::RENDERING_SOURCE_FALLBACK && requested != driver;
	if (RenderingServer *rs = RenderingServer::get_singleton()) {
		out["backend"] = rs->get_video_adapter_backend();
		out["adapter"] = rs->get_video_adapter_name();
		out["vendor"] = rs->get_video_adapter_vendor();
		out["api_version"] = rs->get_video_adapter_api_version();
	}
	return out;
}

Array IronCLIUtil::rendering_driver_warnings(const String &p_output) {
	Array out;
	Array found = IronCLI::extract_engine_errors(p_output);
	for (int i = 0; i < found.size(); i++) {
		Dictionary e = found[i];
		const String message = e["message"];
		const String lower = message.to_lower();
		if (String(e["level"]) == "warning" && (lower.contains("rendering driver") || lower.contains("vulkan") || lower.contains("angle") || lower.contains("opengl") || lower.contains("gles"))) {
			out.push_back(message);
		}
	}
	return out;
}

void IronCLIUtil::add_rendering_fallback_warnings(Dictionary &r_result, const String &p_child_output) {
	if (!bool(r_result.get("fell_back", false))) {
		return;
	}
	const String summary = vformat("The rendering driver '%s' was requested but '%s' is in use", String(r_result.get("requested_driver", "")), String(r_result.get("driver", "")));
	Array engine_warnings = rendering_driver_warnings(p_child_output);
	Array all;
	all.push_back(summary);
	all.append_array(r_result.get("warnings", Array()));
	all.append_array(engine_warnings);
	r_result["warnings"] = all;
	r_result["fallback_reason"] = engine_warnings.is_empty() ? Variant(summary) : engine_warnings[0];
}

List<String> IronCLIUtil::rendering_driver_args(const String &p_driver) {
	List<String> args;
	if (!p_driver.is_empty()) {
		args.push_back("--rendering-driver");
		args.push_back(p_driver);
	}
	return args;
}

Array IronCLIUtil::list_to_array(const List<String> &p_list) {
	Array a;
	for (const String &s : p_list) {
		a.push_back(s);
	}
	return a;
}

String IronCLIUtil::sanitize_identifier(const String &p_name) {
	String out;
	for (int i = 0; i < p_name.length(); i++) {
		char32_t c = p_name[i];
		if (is_ascii_alphanumeric_char(c) || c == '_') {
			out += c;
		}
	}
	if (out.is_empty()) {
		out = "Game";
	}
	if (is_digit(out[0])) {
		out = "_" + out;
	}
	return out;
}

Error IronCLIUtil::write_text_file(const String &p_path, const String &p_text) {
	Error err = OK;
	String dir = p_path.get_base_dir();
	if (!dir.is_empty() && !DirAccess::exists(dir)) {
		err = DirAccess::make_dir_recursive_absolute(dir);
		if (err != OK) {
			return err;
		}
	}
	Ref<FileAccess> f = FileAccess::open(p_path, FileAccess::WRITE, &err);
	if (f.is_null()) {
		return err == OK ? ERR_CANT_OPEN : err;
	}
	f->store_string(p_text);
	return OK;
}

Dictionary IronCLIUtil::csharp_info() {
	Dictionary cs;
	ProjectSettings *ps = ProjectSettings::get_singleton();
	String root = IronCLI::get_project_dir();
	String assembly = ps->get_setting("dotnet/project/assembly_name", "");
	if (assembly.is_empty()) {
		assembly = sanitize_identifier(String(ps->get_setting("application/config/name", "")));
	}
	String csproj;
	for (const String &f : DirAccess::get_files_at(root)) {
		if (f.ends_with(".csproj")) {
			csproj = root.path_join(f);
			if (f.get_basename() == assembly) {
				break;
			}
		}
	}
	String sln;
	for (const String &f : DirAccess::get_files_at(root)) {
		if (f.ends_with(".sln") || f.ends_with(".slnx")) {
			sln = root.path_join(f);
		}
	}
	cs["enabled"] = !csproj.is_empty();
	cs["csproj"] = csproj;
	cs["solution"] = sln;
	cs["assembly_name"] = csproj.is_empty() ? assembly : csproj.get_file().get_basename();
	String dll = ps->globalize_path(ps->get_project_data_path().path_join("mono/temp/bin/Debug").path_join(String(cs["assembly_name"]) + ".dll"));
	cs["assembly_path"] = dll;
	cs["assembly_exists"] = FileAccess::exists(dll);
	if (FileAccess::exists(dll)) {
		cs["assembly_modified"] = (int64_t)FileAccess::get_modified_time(dll);
	}
	cs["nuget_config"] = FileAccess::exists(root.path_join("NuGet.Config")) || FileAccess::exists(root.path_join("nuget.config"));
	return cs;
}

Dictionary IronCLIUtil::project_info() {
	ProjectSettings *ps = ProjectSettings::get_singleton();
	Dictionary info;
	String root = IronCLI::get_project_dir();
	info["path"] = root;
	info["project_file"] = ProjectSettings::find_project_file(root);
	info["name"] = ps->get_setting("application/config/name", "");
	info["description"] = ps->get_setting("application/config/description", "");
	info["version"] = ps->get_setting("application/config/version", "");
	String main_scene = ps->get_setting("application/run/main_scene", "");
	info["main_scene"] = ResourceUID::ensure_path(main_scene);
	info["features"] = ps->get_setting("application/config/features", PackedStringArray());
	info["renderer"] = ps->get_setting("rendering/renderer/rendering_method", "");
	info["physics_3d"] = ps->get_setting("physics/3d/physics_engine", "");
	info["physics_2d"] = ps->get_setting("physics/2d/physics_engine", "");
	info["data_dir"] = ps->globalize_path(ps->get_project_data_path());
	Array autoloads;
	for (const KeyValue<StringName, ProjectSettings::AutoloadInfo> &E : ps->get_autoload_list()) {
		Dictionary a;
		a["name"] = String(E.key);
		a["path"] = E.value.path;
		a["singleton"] = E.value.is_singleton;
		autoloads.push_back(a);
	}
	info["autoloads"] = autoloads;
	info["csharp"] = csharp_info();
	Array presets;
	String presets_path = root.path_join("export_presets.cfg");
	if (FileAccess::exists(presets_path)) {
		Ref<ConfigFile> cfg;
		cfg.instantiate();
		if (cfg->load(presets_path) == OK) {
			for (const String &section : cfg->get_sections()) {
				if (section.begins_with("preset.") && section.get_slice_count(".") == 2) {
					presets.push_back(cfg->get_value(section, "name", ""));
				}
			}
		}
	}
	info["export_presets"] = presets;
	return info;
}
