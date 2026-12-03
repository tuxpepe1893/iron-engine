/**************************************************************************/
/* iron_cli_commands_project.cpp                                          */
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

// Iron CLI: project create / info / settings.

#include "iron_cli.h"
#include "iron_cli_util.h"

#include "core/config/project_settings.h"
#include "core/input/input_event.h"
#include "core/input/input_map.h"
#include "core/io/config_file.h"
#include "core/io/dir_access.h"
#include "core/io/file_access.h"
#include "core/io/resource_saver.h"
#include "core/object/class_db.h"
#include "core/os/keyboard.h"
#include "core/os/os.h"
#include "core/version.h"
#include "editor/editor_node.h"
#include "editor/project_manager/project_scaffold.h"
#include "editor/themes/editor_icons.h"
#include "scene/main/node.h"
#include "scene/resources/packed_scene.h"

using namespace IronCLIArgs;

namespace {

String _sln_text(const String &p_name) {
	// Same layout the editor writes (GodotTools), with the export configurations.
	String guid = "{" + p_name.md5_text().substr(0, 8).to_upper() + "-0000-4000-8000-" + (p_name + "iron").md5_text().substr(0, 12).to_upper() + "}";
	String t;
	t += "Microsoft Visual Studio Solution File, Format Version 12.00\n";
	t += "# Visual Studio Version 17\n";
	t += "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"" + p_name + "\", \"" + p_name + ".csproj\", \"" + guid + "\"\n";
	t += "EndProject\n";
	t += "Global\n";
	t += "\tGlobalSection(SolutionConfigurationPlatforms) = preSolution\n";
	for (const char *cfg : { "Debug", "ExportDebug", "ExportRelease" }) {
		t += vformat("\t\t%s|Any CPU = %s|Any CPU\n", cfg, cfg);
	}
	t += "\tEndGlobalSection\n";
	t += "\tGlobalSection(ProjectConfigurationPlatforms) = postSolution\n";
	for (const char *cfg : { "Debug", "ExportDebug", "ExportRelease" }) {
		t += vformat("\t\t%s.%s|Any CPU.ActiveCfg = %s|Any CPU\n", guid, cfg, cfg);
		t += vformat("\t\t%s.%s|Any CPU.Build.0 = %s|Any CPU\n", guid, cfg, cfg);
	}
	t += "\tEndGlobalSection\n";
	t += "EndGlobal\n";
	return t;
}

String _csproj_text(const String &p_assembly, const String &p_project_name) {
	String t;
	t += "<Project Sdk=\"Godot.NET.Sdk/" + IronCLIUtil::godot_sharp_package_version() + "\">\n";
	t += "  <PropertyGroup>\n";
	t += "    <TargetFramework>" + IronCLIUtil::dotnet_target_framework() + "</TargetFramework>\n";
	t += "    <EnableDynamicLoading>true</EnableDynamicLoading>\n";
	if (p_assembly != p_project_name) {
		t += "    <RootNamespace>" + p_assembly + "</RootNamespace>\n";
	}
	t += "  </PropertyGroup>\n";
	t += "</Project>\n";
	return t;
}

// Options shared by `project create` and `project scaffold`: --no-git, the initial commit and its co-author.
// `project create` commits by default (--no-git-commit opts out), and only the files it wrote: whatever else was in the
// folder (--force) stays untracked. `project scaffold` retrofits an existing tree, so it commits only with
// --git-commit, which asks for everything git does not ignore.
IronProjectScaffold::Options _scaffold_options(const IronCLI::Invocation &p_inv, const String &p_name, bool p_csharp, bool p_retrofit = false, const Array &p_written_files = Array()) {
	IronProjectScaffold::Options so;
	so.project_name = p_name;
	so.csharp = p_csharp;
	so.git_init = !boolean(p_inv, "no-git");
	so.git_initial_commit = so.git_init && (p_retrofit ? boolean(p_inv, "git-commit") : !boolean(p_inv, "no-git-commit"));
	so.commit_existing_files = p_retrofit;
	for (int i = 0; i < p_written_files.size(); i++) {
		so.written_files.push_back(p_written_files[i]);
	}
	so.co_author = str(p_inv, "co-author");
	if (so.co_author.is_empty()) {
		so.co_author = OS::get_singleton()->get_environment("IRON_CO_AUTHOR");
	}
	return so;
}

// A path as one shell word for the next_steps: "New Game Project" is the Project Manager's default name.
String _shell_word(const String &p_path) {
	const String special = " \t$`\\\"'!&;|<>()*?[]{}#~";
	bool quote = p_path.is_empty();
	for (int i = 0; i < p_path.length() && !quote; i++) {
		quote = special.contains_char(p_path[i]);
	}
	if (!quote) {
		return p_path;
	}
	return "\"" + IronProjectScaffold::escape_double_quoted(p_path) + "\"";
}

void cmd_project_create(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	String dir = str(p_inv, "dir");
	if (dir.is_relative_path()) {
		dir = OS::get_singleton()->get_cwd().path_join(dir);
	}
	dir = dir.simplify_path();
	const bool force = boolean(p_inv, "force");
	if (DirAccess::exists(dir)) {
		if (!ProjectSettings::find_project_file(dir).is_empty() && !force) {
			Dictionary d;
			d["dir"] = dir;
			r.fail("already_exists", "A project already exists in " + dir + " (use --force to overwrite its files)", d);
			return;
		}
		PackedStringArray entries = DirAccess::get_files_at(dir);
		entries.append_array(DirAccess::get_directories_at(dir));
		int visible = 0;
		for (const String &e : entries) {
			if (!e.begins_with(".")) {
				visible++;
			}
		}
		if (visible > 0 && !force) {
			r.fail("already_exists", "Directory is not empty: " + dir + " (use --force to create the project anyway)");
			return;
		}
	} else if (DirAccess::make_dir_recursive_absolute(dir) != OK) {
		r.fail("io_error", "Cannot create directory " + dir);
		return;
	}

	String name = str(p_inv, "name");
	if (name.is_empty()) {
		name = dir.get_file();
	}
	// Compatibility (OpenGL) is the only renderer.
	const String renderer = "gl_compatibility";
	const bool csharp = boolean(p_inv, "csharp");
	const String assembly = IronCLIUtil::sanitize_identifier(name);

	Ref<ConfigFile> cfg;
	cfg.instantiate();
	cfg->set_value("", "config_version", 5);
	PackedStringArray features = ProjectSettings::get_required_features();
	features.push_back("GL Compatibility");
	if (csharp) {
		features.push_back("C#");
	}
	features.sort();
	cfg->set_value("application", "config/name", name);
	cfg->set_value("application", "config/features", features);
	cfg->set_value("application", "config/icon", "res://icon.svg");
	for (const KeyValue<String, Variant> &E : EditorNode::get_initial_settings()) {
		int slash = E.key.find_char('/');
		cfg->set_value(E.key.substr(0, slash), E.key.substr(slash + 1), E.value);
	}
	cfg->set_value("rendering", "renderer/rendering_method", renderer);
	if (csharp) {
		cfg->set_value("dotnet", "project/assembly_name", assembly);
	}

	Array files;
	String main_scene;
	const String root_type = str(p_inv, "main-scene-type", "Node3D");
	if (!boolean(p_inv, "no-main-scene")) {
		if (!ClassDB::is_parent_class(root_type, "Node") || !ClassDB::can_instantiate(root_type)) {
			r.fail("invalid_value", "--main-scene-type must be an instantiable Node class, got " + root_type);
			return;
		}
		Node *root = Object::cast_to<Node>(ClassDB::instantiate(root_type));
		root->set_name("Main");
		Ref<PackedScene> scene;
		scene.instantiate();
		Error err = scene->pack(root);
		memdelete(root);
		String scene_path = dir.path_join("main.tscn");
		if (err == OK) {
			err = ResourceSaver::save(scene, scene_path);
		}
		if (err != OK) {
			r.fail("io_error", "Cannot save main.tscn: " + itos(err));
			return;
		}
		main_scene = "res://main.tscn";
		cfg->set_value("application", "run/main_scene", main_scene);
		files.push_back(scene_path);
	}

	String project_file = dir.path_join(ProjectSettings::PROJECT_FILE_NAME);
	String header = "; Engine configuration file.\n; It's best edited using the editor UI and not directly,\n; since the parameters that go here are not all obvious.\n;\n; Format:\n;   [section] ; section goes between []\n;   param=value ; assign values to parameters\n\n";
	String body = cfg->encode_to_text();
	if (IronCLIUtil::write_text_file(project_file, header + body) != OK) {
		r.fail("io_error", "Cannot write " + project_file);
		return;
	}
	files.push_front(project_file);

	struct Extra {
		String file;
		String text;
	};
	Vector<Extra> extras;
	extras.push_back({ "icon.svg", get_default_project_icon() });
	extras.push_back({ ".editorconfig", "root = true\n\n[*]\ncharset = utf-8\n" });
	if (csharp) {
		extras.push_back({ assembly + ".csproj", _csproj_text(assembly, name) });
		extras.push_back({ assembly + ".sln", _sln_text(assembly) });
		// Without a local feed (no packaged GodotSharp/Tools/nupkgs) the config still clears the user-level sources, so a
		// broken one there (NU1301) cannot fail the restore.
		if (!boolean(p_inv, "no-nuget-config")) {
			extras.push_back({ "NuGet.Config", IronCLIUtil::nuget_config_text(IronCLIUtil::nuget_feed_dir()) });
		}
	}
	for (const Extra &e : extras) {
		String path = dir.path_join(e.file);
		if (IronCLIUtil::write_text_file(path, e.text) != OK) {
			r.fail("io_error", "Cannot write " + path);
			return;
		}
		files.push_back(path);
	}

	// AGENTS.md, LLMS.md, CLAUDE.md, .gitignore, .gitattributes and `git init` (with an initial commit when a git
	// identity is configured). Never overwrites; a missing git or identity is reported in `git`, not an error.
	IronProjectScaffold::Result scaffold = IronProjectScaffold::apply(dir, _scaffold_options(p_inv, name, csharp, false, files));
	for (const String &path : scaffold.created) {
		files.push_back(path);
	}
	Dictionary scaffold_info = scaffold.to_dictionary();

	Dictionary out;
	out["path"] = dir;
	out["name"] = name;
	out["project_file"] = project_file;
	out["renderer"] = renderer;
	out["csharp"] = csharp;
	if (csharp) {
		out["assembly_name"] = assembly;
	}
	out["main_scene"] = main_scene;
	out["files"] = files;
	out["agent_files"] = scaffold_info["agent_files"];
	out["git"] = scaffold_info["git"];
	out["warnings"] = scaffold_info["warnings"];
	Array next;
	if (csharp) {
		next.push_back("iron --project " + _shell_word(dir) + " build");
	}
	next.push_back("iron --project " + _shell_word(dir) + " import");
	if (int(Dictionary(scaffold_info["git"])["untracked_count"]) > 0) {
		next.push_back("git -C " + _shell_word(dir) + " status  (the files that were already in the folder are untracked: `git add` what belongs in the repository)");
	}
	out["next_steps"] = next;
	r.result = out;
}

void cmd_project_scaffold(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	String dir = str(p_inv, "dir");
	if (dir.is_empty()) {
		dir = IronCLI::get_project_dir();
		if (dir.is_empty()) {
			dir = OS::get_singleton()->get_cwd();
		}
	}
	if (dir.is_relative_path()) {
		dir = OS::get_singleton()->get_cwd().path_join(dir);
	}
	dir = dir.simplify_path();
	String project_file = ProjectSettings::find_project_file(dir);
	if (!DirAccess::exists(dir) || project_file.is_empty()) {
		Dictionary d;
		d["dir"] = dir;
		r.fail("no_project", "No project in " + dir + " (create one with `iron project create`)", d);
		return;
	}
	String name = dir.get_file();
	Ref<ConfigFile> cfg;
	cfg.instantiate();
	if (cfg->load(project_file) == OK) {
		name = cfg->get_value("application", "config/name", name);
	}
	bool csharp = false;
	for (const String &f : DirAccess::get_files_at(dir)) {
		if (f.get_extension().to_lower() == "csproj") {
			csharp = true;
			break;
		}
	}
	IronProjectScaffold::Result scaffold = IronProjectScaffold::apply(dir, _scaffold_options(p_inv, name, csharp, true));
	Dictionary out = scaffold.to_dictionary();
	out["path"] = dir;
	out["name"] = name;
	r.result = out;
}

void cmd_project_info(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	r.result = IronCLIUtil::project_info();
}

Dictionary _setting_entry(const String &p_name, bool p_with_value = true) {
	ProjectSettings *ps = ProjectSettings::get_singleton();
	Dictionary d;
	d["name"] = p_name;
	Variant v = ps->get_setting(p_name);
	if (p_with_value) {
		d["value"] = v;
	}
	d["type"] = Variant::get_type_name(v.get_type());
	d["builtin"] = ps->is_builtin_setting(p_name);
	// A setting is changed when it differs from its default (custom settings have none, so they always count).
	d["changed"] = !ps->property_can_revert(p_name) || v != ps->property_get_revert(p_name);
	return d;
}

void cmd_settings_get(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	ProjectSettings *ps = ProjectSettings::get_singleton();
	String key = str(p_inv, "key");
	if (!ps->has_setting(key)) {
		r.fail("not_found", "No such project setting: " + key);
		return;
	}
	Dictionary d = _setting_entry(key);
	if (ps->property_can_revert(key)) {
		d["default"] = ps->property_get_revert(key);
	}
	r.result = d;
}

void cmd_settings_set(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	ProjectSettings *ps = ProjectSettings::get_singleton();
	String key = str(p_inv, "key");
	if (key.is_empty() || !key.contains_char('/')) {
		r.fail("invalid_value", "Setting names look like section/key, e.g. application/config/name");
		return;
	}
	Variant raw = p_inv.args.get("value", Variant());
	Variant::Type type = Variant::NIL;
	String type_name = str(p_inv, "type");
	if (!type_name.is_empty()) {
		type = Variant::get_type_by_name(type_name);
		if (type == Variant::NIL && type_name != "Nil") {
			r.fail("invalid_value", "Unknown Variant type: " + type_name);
			return;
		}
	} else if (ps->has_setting(key)) {
		type = ps->get_setting(key).get_type();
	}
	String err;
	Variant value = IronCLI::from_json(raw, type, err);
	if (!err.is_empty()) {
		r.fail("invalid_value", err);
		return;
	}
	Variant previous = ps->has_setting(key) ? ps->get_setting(key) : Variant();
	ps->set_setting(key, value);
	bool save = boolean(p_inv, "save", true);
	if (save) {
		Error e = ps->save();
		if (e != OK) {
			r.fail("io_error", "Cannot save the project file: " + itos(e));
			return;
		}
	}
	Dictionary d = _setting_entry(key);
	d["previous"] = previous;
	d["saved"] = save;
	r.result = d;
}

void cmd_input_add(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	const String action = str(p_inv, "action");
	if (action.is_empty()) {
		r.fail("invalid_value", "Give the input action name, e.g. jump");
		return;
	}
	const float deadzone = (float)number(p_inv, "deadzone", 0.5);
	Array events;
	Array added;
	Array keys = p_inv.args.get("key", Array());
	for (int i = 0; i < keys.size(); i++) {
		const String name = String(keys[i]).strip_edges();
		const Key code = find_keycode(name);
		if (code == Key::NONE) {
			r.fail("invalid_value", "Unknown key name: " + name + " (examples: W, Space, Escape, Up, Shift)");
			return;
		}
		Ref<InputEventKey> ev;
		ev.instantiate();
		ev->set_keycode(code);
		events.push_back(ev);
		added.push_back("key:" + name);
	}
	Array mouse = p_inv.args.get("mouse-button", Array());
	for (int i = 0; i < mouse.size(); i++) {
		const String name = String(mouse[i]).strip_edges().to_lower();
		MouseButton button = MouseButton::NONE;
		if (name == "left") {
			button = MouseButton::LEFT;
		} else if (name == "right") {
			button = MouseButton::RIGHT;
		} else if (name == "middle") {
			button = MouseButton::MIDDLE;
		} else {
			r.fail("invalid_value", "Mouse button must be left, right or middle: " + name);
			return;
		}
		Ref<InputEventMouseButton> ev;
		ev.instantiate();
		ev->set_button_index(button);
		events.push_back(ev);
		added.push_back("mouse:" + name);
	}
	Array joy = p_inv.args.get("joy-button", Array());
	for (int i = 0; i < joy.size(); i++) {
		const String text = String(joy[i]).strip_edges();
		if (!text.is_valid_int()) {
			r.fail("invalid_value", "A joypad button is a number: " + text);
			return;
		}
		Ref<InputEventJoypadButton> ev;
		ev.instantiate();
		ev->set_button_index((JoyButton)text.to_int());
		events.push_back(ev);
		added.push_back("joy:" + text);
	}
	if (events.is_empty()) {
		r.fail("usage", "Give at least one event: --key W, --mouse-button left or --joy-button 0");
		return;
	}

	ProjectSettings *ps = ProjectSettings::get_singleton();
	const String key = "input/" + action;
	const bool existed = ps->has_setting(key);
	Dictionary entry;
	entry["deadzone"] = deadzone;
	entry["events"] = events;
	ps->set_setting(key, entry);
	const bool save = boolean(p_inv, "save", true);
	if (save) {
		Error e = ps->save();
		if (e != OK) {
			r.fail("io_error", "Cannot save the project file: " + itos(e));
			return;
		}
	}
	// Also make the action usable in this process (inside `iron shell`).
	InputMap *map = InputMap::get_singleton();
	if (map) {
		if (map->has_action(action)) {
			map->action_set_deadzone(action, deadzone);
			map->action_erase_events(action);
		} else {
			map->add_action(action, deadzone);
		}
		for (int i = 0; i < events.size(); i++) {
			map->action_add_event(action, events[i]);
		}
	}
	Dictionary d;
	d["action"] = action;
	d["deadzone"] = deadzone;
	d["events"] = added;
	d["replaced"] = existed;
	d["saved"] = save;
	r.result = d;
}

void cmd_settings_unset(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	ProjectSettings *ps = ProjectSettings::get_singleton();
	String key = str(p_inv, "key");
	if (!ps->has_setting(key)) {
		r.fail("not_found", "No such project setting: " + key);
		return;
	}
	Variant previous = ps->get_setting(key);
	bool builtin = ps->is_builtin_setting(key);
	if (builtin) {
		// Built-in settings go back to their default (and drop out of the project file).
		ps->set_setting(key, ps->property_get_revert(key));
	} else {
		ps->clear(key);
	}
	bool save = boolean(p_inv, "save", true);
	if (save) {
		Error e = ps->save();
		if (e != OK) {
			r.fail("io_error", "Cannot save the project file: " + itos(e));
			return;
		}
	}
	Dictionary d;
	d["name"] = key;
	d["previous"] = previous;
	d["builtin"] = builtin;
	d["value"] = builtin ? ps->get_setting(key) : Variant();
	d["saved"] = save;
	r.result = d;
}

void cmd_settings_list(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	ProjectSettings *ps = ProjectSettings::get_singleton();
	String prefix = str(p_inv, "prefix");
	bool all = boolean(p_inv, "all");
	bool values = !boolean(p_inv, "names-only");
	List<PropertyInfo> props;
	ps->get_property_list(&props);
	Array out;
	for (const PropertyInfo &pi : props) {
		if (pi.usage & (PROPERTY_USAGE_CATEGORY | PROPERTY_USAGE_GROUP | PROPERTY_USAGE_SUBGROUP)) {
			continue;
		}
		String name = pi.name;
		if (!name.contains_char('/') || (!prefix.is_empty() && !name.begins_with(prefix))) {
			continue;
		}
		Dictionary entry = _setting_entry(name, values);
		if (!all && !bool(entry["changed"])) {
			continue;
		}
		out.push_back(entry);
	}
	Dictionary d;
	d["count"] = out.size();
	d["settings"] = out;
	r.result = d;
}

} // namespace

void iron_cli_register_project_commands() {
	{
		IronCLI::CommandSpec c;
		c.name = "project create";
		c.group = "project";
		c.summary = "Create a new project (project.iron, icon, main scene, AGENTS.md, LLMS.md, git repository; C# csproj/sln with --csharp).";
		c.description = "Creates <dir> (or fills an empty one) with the same files the project manager writes. --csharp adds <Name>.csproj and <Name>.sln targeting Godot.NET.Sdk for this engine and, when the engine ships a local NuGet feed, a NuGet.Config pointing at it. Every project also gets AGENTS.md (agent rules: rely on upstream docs, co-author trailer on commits, work in git worktrees), LLMS.md (upstream documentation links), CLAUDE.md (@AGENTS.md), .gitignore and .gitattributes (never overwritten), and a git repository on branch main with an initial commit when a git identity is configured. The initial commit contains only the files this command wrote: other files that were already in the directory (--force) stay untracked and are listed in git.untracked, and .gitignore keeps .env, *.pem and *.key out. A missing git or identity is a warning in the result, never an error. Nothing is pushed.";
		c.positionals.push_back(pos("dir", IronCLI::ARG_PATH, "Directory to create the project in."));
		c.flags.push_back(flag("name", IronCLI::ARG_STRING, "Project name (default: the directory name)."));
		c.flags.push_back(flag("csharp", IronCLI::ARG_BOOL, "Create a C# project (csproj, sln, NuGet.Config)."));
		c.flags.push_back(choice("renderer", { "compatibility" }, "Rendering method (Compatibility is the only renderer).", "compatibility"));
		c.flags.push_back(flag("main-scene-type", IronCLI::ARG_STRING, "Root node class of the generated res://main.tscn.", "Node3D"));
		c.flags.push_back(flag("no-main-scene", IronCLI::ARG_BOOL, "Do not create res://main.tscn."));
		c.flags.push_back(flag("no-nuget-config", IronCLI::ARG_BOOL, "Do not write NuGet.Config (it clears the user-level package sources and lists the engine's local feed, when there is one, and nuget.org)."));
		c.flags.push_back(flag("force", IronCLI::ARG_BOOL, "Write into a non-empty directory or over an existing project."));
		c.flags.push_back(flag("no-git", IronCLI::ARG_BOOL, "Do not run git init (for CI); the agent files and .gitignore are still written."));
		c.flags.push_back(flag("no-git-commit", IronCLI::ARG_BOOL, "Run git init but do not make the initial commit."));
		c.flags.push_back(flag("co-author", IronCLI::ARG_STRING, "\"Name <email>\" added as a Co-authored-by trailer to the initial commit (default: $IRON_CO_AUTHOR)."));
		c.examples.push_back("iron project create my_game --csharp");
		c.examples.push_back("iron project create my_game --csharp --co-author \"Claude Sonnet 5.5 <noreply@anthropic.com>\"");
		c.examples.push_back("iron project create /tmp/proto --name Proto --no-main-scene");
		c.output = "{path, name, project_file, renderer, csharp, assembly_name?, main_scene, files, agent_files, git: {available, initialized, existing_repo, committed, untracked_count, untracked, executable, branch, message}, warnings, next_steps}";
		c.handler = cmd_project_create;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "project scaffold";
		c.group = "project";
		c.summary = "Add the missing AGENTS.md, LLMS.md, CLAUDE.md, .gitignore, .gitattributes and a git repository to an existing project.";
		c.description = "Retrofits the files `project create` writes into an existing project (default: the current project). Existing files are never overwritten and an existing repository is left alone. Without a repository, runs git init on branch main. The initial commit (every file in the directory that .gitignore does not ignore, so check it first) is made only with --git-commit, and only when a git identity is configured. A directory that already is a git repository is left alone: nothing is committed, the new files stay untracked. A missing git or identity is a warning, never an error. Nothing is pushed.";
		c.positionals.push_back(pos("dir", IronCLI::ARG_PATH, "Project directory (default: the current project).", false));
		c.flags.push_back(flag("no-git", IronCLI::ARG_BOOL, "Do not run git init."));
		c.flags.push_back(flag("git-commit", IronCLI::ARG_BOOL, "Also make an initial commit of everything in the directory (not done by default)."));
		c.flags.push_back(flag("co-author", IronCLI::ARG_STRING, "\"Name <email>\" added as a Co-authored-by trailer to the initial commit (default: $IRON_CO_AUTHOR)."));
		c.examples.push_back("iron project scaffold");
		c.examples.push_back("iron project scaffold ../old_game --git-commit");
		c.output = "{path, name, created, skipped_existing, agent_files, git: {available, initialized, existing_repo, committed, untracked_count, untracked, executable, branch, message}, warnings}";
		c.handler = cmd_project_scaffold;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "project info";
		c.group = "project";
		c.summary = "Project name, main scene, renderer, features, autoloads, C# assembly state and export presets.";
		c.needs_project = true;
		c.examples.push_back("iron project info --project path/to/game");
		c.output = "{path, project_file, name, main_scene, features, renderer, physics_3d, autoloads, csharp: {enabled, csproj, assembly_name, assembly_exists}, export_presets}";
		c.handler = cmd_project_info;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "project settings get";
		c.group = "project";
		c.summary = "Read one project setting.";
		c.needs_project = true;
		c.positionals.push_back(pos("key", IronCLI::ARG_STRING, "Setting name, e.g. application/config/name."));
		c.examples.push_back("iron project settings get physics/3d/physics_engine");
		c.output = "{name, value, type, builtin, changed, default?}";
		c.handler = cmd_settings_get;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "project settings set";
		c.group = "project";
		c.summary = "Set a project setting (typed from JSON or engine literals) and save project.iron.";
		c.description = "The value is converted to the setting's current type when it exists (or --type). Saved to the project file unless --no-save (then it only lives in this process, useful inside `iron shell`).";
		c.needs_project = true;
		c.positionals.push_back(pos("key", IronCLI::ARG_STRING, "Setting name."));
		c.positionals.push_back(pos("value", IronCLI::ARG_JSON, "New value (JSON or engine literal)."));
		c.flags.push_back(flag("type", IronCLI::ARG_STRING, "Variant type for new settings, e.g. int, float, Vector2i, String."));
		c.flags.push_back(flag("save", IronCLI::ARG_BOOL, "Save project.iron (--no-save keeps the change in memory).", true));
		c.examples.push_back("iron project settings set application/config/name '\"My Game\"'");
		c.examples.push_back("iron project settings set display/window/size/viewport_width 1280");
		c.examples.push_back("iron project settings set my_game/spawn 'Vector3(0, 1, 0)'");
		c.output = "{name, value, type, builtin, changed, previous, saved}";
		c.handler = cmd_settings_set;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "project input add";
		c.group = "project";
		c.summary = "Create or replace an input action with keyboard, mouse or joypad bindings and save project.iron.";
		c.description = "`project settings set input/<action>` cannot build InputEvent objects; this command does. It replaces the events of an existing action.";
		c.needs_project = true;
		c.positionals.push_back(pos("action", IronCLI::ARG_STRING, "Input action name, e.g. jump or move_left."));
		c.flags.push_back(flag("key", IronCLI::ARG_LIST, "Keyboard key name (repeatable), e.g. W, Space, Up, Shift."));
		c.flags.push_back(flag("mouse-button", IronCLI::ARG_LIST, "Mouse button: left, right or middle (repeatable)."));
		c.flags.push_back(flag("joy-button", IronCLI::ARG_LIST, "Joypad button index (repeatable)."));
		c.flags.push_back(flag("deadzone", IronCLI::ARG_FLOAT, "Analog deadzone.", 0.5));
		c.flags.push_back(flag("save", IronCLI::ARG_BOOL, "Save project.iron (--no-save keeps the change in memory).", true));
		c.examples.push_back("iron project input add jump --key Space --joy-button 0");
		c.examples.push_back("iron project input add shoot --mouse-button left --key Ctrl");
		c.output = "{action, deadzone, events: [\"key:W\", ...], replaced, saved}";
		c.handler = cmd_input_add;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "project settings unset";
		c.group = "project";
		c.summary = "Reset a built-in setting to its default or remove a custom one, and save.";
		c.needs_project = true;
		c.positionals.push_back(pos("key", IronCLI::ARG_STRING, "Setting name."));
		c.flags.push_back(flag("save", IronCLI::ARG_BOOL, "Save project.iron (--no-save keeps the change in memory).", true));
		c.examples.push_back("iron project settings unset my_game/spawn");
		c.output = "{name, previous, builtin, value, saved}";
		c.handler = cmd_settings_unset;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "project settings list";
		c.group = "project";
		c.summary = "List project settings (only changed ones unless --all).";
		c.needs_project = true;
		c.flags.push_back(flag("prefix", IronCLI::ARG_STRING, "Only settings whose name starts with this, e.g. physics/."));
		c.flags.push_back(flag("all", IronCLI::ARG_BOOL, "Include settings still at their default value."));
		c.flags.push_back(flag("names-only", IronCLI::ARG_BOOL, "Omit values."));
		c.examples.push_back("iron project settings list");
		c.examples.push_back("iron project settings list --all --prefix rendering/renderer/");
		c.output = "{count, settings: [{name, value, type, builtin, changed}]}";
		c.handler = cmd_settings_list;
		IronCLI::add_command(c);
	}
}
