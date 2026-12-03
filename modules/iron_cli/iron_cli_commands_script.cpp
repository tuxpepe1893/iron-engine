/**************************************************************************/
/* iron_cli_commands_script.cpp                                           */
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


// Iron CLI: `script` commands for C# scripts: create one from the engine's script templates, list the project's script
// classes and reload them where the process can.

#include "iron_cli.h"
#include "iron_cli_util.h"

#include "core/config/project_settings.h"
#include "core/io/dir_access.h"
#include "core/io/file_access.h"
#include "core/object/class_db.h"
#include "core/object/script_language.h"
#include "core/templates/local_vector.h"

using namespace IronCLIArgs;

namespace {

ScriptLanguage *_csharp() {
	return ScriptServer::get_language_for_extension("cs");
}

String _slug(const String &p_text) {
	return p_text.to_lower().replace_char(' ', '-').replace_char('_', '-');
}

// Templates for p_base, or for the nearest ancestor class that has some (Node3D uses the Node templates).
Vector<ScriptLanguage::ScriptTemplate> _templates_for(ScriptLanguage *p_language, const String &p_base, String &r_template_base) {
	String base = p_base;
	while (!base.is_empty()) {
		Vector<ScriptLanguage::ScriptTemplate> templates = p_language->get_built_in_templates(base);
		if (!templates.is_empty()) {
			r_template_base = base;
			return templates;
		}
		base = ClassDB::get_parent_class(base);
	}
	return Vector<ScriptLanguage::ScriptTemplate>();
}

void cmd_script_new(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	ScriptLanguage *language = _csharp();
	if (!language) {
		r.fail("unavailable", "C# scripting is not available in this engine build");
		return;
	}
	String path = str(p_inv, "path");
	if (path.get_extension().is_empty()) {
		path += ".cs";
	}
	if (path.get_extension() != "cs") {
		r.fail("usage", "A C# script file must end in .cs: " + path);
		return;
	}
	path = IronCLI::to_res_path(path);
	if (!IronCLI::is_inside_project(path)) {
		r.fail("usage", "The script must be inside the project: " + path);
		return;
	}
	// The class name must equal the file name: that is how the engine finds the class of a .cs file.
	const String class_name = path.get_file().get_basename();
	const String invalid = language->validate_path(path);
	if (!invalid.is_empty()) {
		r.fail("invalid_value", invalid + ": " + class_name);
		return;
	}
	const String base = str(p_inv, "base", "Node");
	if (!ClassDB::class_exists(base)) {
		r.fail("not_found", "Unknown base class: " + base);
		return;
	}
	const String file = IronCLI::to_global_path(path);
	if (FileAccess::exists(file)) {
		r.fail("already_exists", "Refusing to overwrite " + path);
		return;
	}
	String template_base;
	Vector<ScriptLanguage::ScriptTemplate> templates = _templates_for(language, base, template_base);
	if (templates.is_empty()) {
		r.fail("unavailable", "No script template for " + base + " (templates are part of editor builds)");
		return;
	}
	const String wanted = _slug(str(p_inv, "template"));
	const ScriptLanguage::ScriptTemplate *chosen = nullptr;
	Array available;
	for (const ScriptLanguage::ScriptTemplate &t : templates) {
		available.push_back(_slug(t.name));
		if (wanted.is_empty() ? chosen == nullptr : _slug(t.name) == wanted) {
			chosen = chosen ? chosen : &t;
		}
	}
	if (!chosen) {
		Dictionary d;
		d["available"] = available;
		r.fail("not_found", vformat("No template '%s' for %s", str(p_inv, "template"), base), d);
		return;
	}
	Ref<Script> made = language->make_template(chosen->content, class_name, base);
	if (made.is_null()) {
		r.fail("failed", "The template could not be expanded");
		return;
	}
	Error err = IronCLIUtil::write_text_file(file, made->get_source_code());
	if (err != OK) {
		r.fail("io_error", vformat("Cannot write %s (error %d)", path, (int)err));
		return;
	}
	Dictionary out;
	out["path"] = path;
	out["file"] = file;
	out["class"] = class_name;
	out["base"] = base;
	out["template"] = _slug(chosen->name);
	out["templates"] = available;
	out["language"] = language->get_name();
	out["note"] = "Run `iron build` so the engine can load the new class";
	r.result = out;
}

void _scan_scripts(const String &p_dir, const String &p_res, Array &r_out, int &r_budget) {
	Ref<DirAccess> da = DirAccess::open(p_dir);
	if (da.is_null()) {
		return;
	}
	da->list_dir_begin();
	Vector<String> dirs, files;
	for (String n = da->get_next(); !n.is_empty(); n = da->get_next()) {
		if (n.begins_with(".")) {
			continue;
		}
		if (da->current_is_dir()) {
			if (n != "bin" && n != "obj" && n != "node_modules") {
				dirs.push_back(n);
			}
		} else if (n.get_extension() == "cs" && !n.ends_with(".g.cs") && !n.ends_with(".generated.cs")) {
			files.push_back(n);
		}
	}
	da->list_dir_end();
	files.sort();
	dirs.sort();
	for (const String &f : files) {
		if (r_budget-- <= 0) {
			return;
		}
		Dictionary d;
		d["path"] = p_res + f;
		d["class"] = f.get_basename();
		r_out.push_back(d);
	}
	for (const String &d : dirs) {
		_scan_scripts(p_dir.path_join(d), p_res + d + "/", r_out, r_budget);
	}
}

void cmd_script_list(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	LocalVector<StringName> names;
	ScriptServer::get_global_class_list(names);
	Array classes;
	HashSet<String> registered_paths;
	for (const StringName &n : names) {
		Dictionary d;
		d["name"] = String(n);
		d["base"] = String(ScriptServer::get_global_class_base(n));
		d["native_base"] = String(ScriptServer::get_global_class_native_base(n));
		d["path"] = ScriptServer::get_global_class_path(n);
		d["language"] = String(ScriptServer::get_global_class_language(n));
		d["tool"] = ScriptServer::is_global_class_tool(n);
		d["abstract"] = ScriptServer::is_global_class_abstract(n);
		registered_paths.insert(ScriptServer::get_global_class_path(n));
		classes.push_back(d);
	}
	Array scripts;
	if (boolean(p_inv, "files", true)) {
		int budget = 5000;
		_scan_scripts(IronCLI::get_project_dir(), "res://", scripts, budget);
		for (int i = 0; i < scripts.size(); i++) {
			Dictionary d = scripts[i];
			d["global"] = registered_paths.has(d["path"]);
		}
	}
	Dictionary out;
	out["classes"] = classes;
	out["scripts"] = scripts;
	out["count"] = classes.size();
	out["note"] = "classes are the [GlobalClass] types the engine registered (refreshed by `iron import` or the editor); scripts are the .cs files in the project (class name = file name)";
	r.result = out;
}

void cmd_script_reload(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	if (!IronCLI::is_embedded()) {
		Dictionary d;
		d["hint"] = "Every one-shot `iron` process loads the project's scripts fresh, so there is nothing to reload: run `iron build`, then the next command sees the new assembly. A long-lived engine (the MCP iron_cli tool, an editor) can reload.";
		r.fail("unavailable", "A one-shot CLI process cannot reload scripts", d);
		return;
	}
	Array reloaded;
	for (int i = 0; i < ScriptServer::get_language_count(); i++) {
		ScriptLanguage *language = ScriptServer::get_language(i);
		language->reload_all_scripts();
		reloaded.push_back(language->get_name());
	}
	Dictionary out;
	out["reloaded"] = reloaded;
	r.result = out;
}

} // namespace

void iron_cli_register_script_commands() {
	{
		IronCLI::CommandSpec c;
		c.name = "script new";
		c.group = "script";
		c.summary = "Create a C# script from the engine's script templates (class name = file name, never overwrites).";
		c.description = "Uses the same templates as the editor's Create Script dialog: the templates of --base, or of its nearest ancestor class (a Node3D script uses the Node template with `: Node3D`). The class name is the file name, which is how the engine finds the class of a .cs file; the file must not exist. Build with `iron build` before `exec` or running the project.";
		c.needs_project = true;
		c.positionals.push_back(pos("path", IronCLI::ARG_PATH, "Script file, e.g. res://scripts/Hero.cs or scripts/Hero (the .cs extension is added)."));
		c.flags.push_back(flag("base", IronCLI::ARG_STRING, "Engine class the script extends.", "Node"));
		c.flags.push_back(flag("template", IronCLI::ARG_STRING, "Template name (default, empty, basic-movement, ...); the first one of the base when omitted."));
		c.examples.push_back("iron script new res://Hero.cs --base CharacterBody3D --template basic-movement");
		c.examples.push_back("iron script new scripts/Spawner --base Node3D");
		c.output = "{path, file, class, base, template, templates, language, note}";
		c.handler = cmd_script_new;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "script list";
		c.group = "script";
		c.summary = "List the project's C# scripts and the registered global script classes.";
		c.needs_project = true;
		c.flags.push_back(flag("files", IronCLI::ARG_BOOL, "Also scan the project for .cs files (--no-files to skip).", true));
		c.examples.push_back("iron script list");
		c.output = "{classes: [{name, base, native_base, path, language, tool, abstract}], scripts: [{path, class, global}], count, note}";
		c.handler = cmd_script_list;
		IronCLI::add_command(c);
	}
	{
		IronCLI::CommandSpec c;
		c.name = "script reload";
		c.group = "script";
		c.summary = "Reload scripts in a long-lived engine; unavailable in a one-shot CLI process.";
		c.description = "A one-shot `iron` process starts fresh every time, so it always sees the latest build and answers `unavailable`. Inside a long-lived engine (the MCP iron_cli tool) every script language reloads its scripts.";
		c.needs_project = true;
		c.examples.push_back("iron script reload");
		c.output = "{reloaded: [language names]}";
		c.handler = cmd_script_reload;
		IronCLI::add_command(c);
	}
}
