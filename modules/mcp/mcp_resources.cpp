/**************************************************************************/
/*  mcp_resources.cpp                                                     */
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

#include "mcp_resources.h"

#include "mcp_server.h"
#include "mcp_tools.h"

#include "core/config/project_settings.h"
#include "core/io/file_access.h"
#include "core/io/json.h"

#include "modules/modules_enabled.gen.h"
#if defined(TOOLS_ENABLED) && defined(MODULE_IRON_CLI_ENABLED)
#include "modules/iron_cli/iron_cli.h"
#endif

static const char *DOC_AGENTS = "res://AGENTS.md";
static const char *DOC_LLMS = "res://LLMS.md";

static Dictionary _resource(const String &p_uri, const String &p_name, const String &p_description, const String &p_mime = "application/json") {
	Dictionary d;
	d["uri"] = p_uri;
	d["name"] = p_name;
	d["description"] = p_description;
	d["mimeType"] = p_mime;
	return d;
}

static Dictionary _template(const String &p_uri_template, const String &p_name, const String &p_description) {
	Dictionary d;
	d["uriTemplate"] = p_uri_template;
	d["name"] = p_name;
	d["description"] = p_description;
	d["mimeType"] = "application/json";
	return d;
}

Array MCPResources::list_resources() {
	Array out;
#if defined(TOOLS_ENABLED) && defined(MODULE_IRON_CLI_ENABLED)
	out.push_back(_resource("iron://cli/schema", "CLI schema", "Every Iron CLI command with arguments, flags, examples and output shapes (what the iron_cli tool accepts)."));
	out.push_back(_resource("iron://project/info", "Project info", "Name, main scene, renderer, features, autoloads, C# state and export presets of the loaded project."));
	out.push_back(_resource("iron://project/settings", "Project settings", "The project settings that differ from their defaults."));
#endif
	out.push_back(_resource("iron://api/singletons", "Engine singletons", "Names usable as the target of engine_api."));
	if (FileAccess::exists(DOC_AGENTS)) {
		out.push_back(_resource("iron://docs/agents", "Project AGENTS.md", "Instructions for AI agents working in this project.", "text/markdown"));
	}
	if (FileAccess::exists(DOC_LLMS)) {
		out.push_back(_resource("iron://docs/llms", "Project LLMS.md", "Project overview written for language models.", "text/markdown"));
	}
	out.push_back(_resource("iron://game/log", "Game log", "The last 200 lines of the log of the game started with project_config run.", "text/plain"));
	return out;
}

Array MCPResources::list_resource_templates() {
	Array out;
	out.push_back(_template("iron://api/class/{name}", "Engine class", "What engine_api describe returns for the ClassDB class {name}: methods, properties, signals, enums, constants."));
#if defined(TOOLS_ENABLED) && defined(MODULE_IRON_CLI_ENABLED)
	out.push_back(_template("iron://scene/{path}", "Scene tree", "The node tree of the scene file {path} (relative to res://), as `iron scene tree` returns it."));
#endif
	return out;
}

static String _tool_text(const MCPTools::ToolResult &p_result) {
	String text;
	for (int i = 0; i < p_result.content.size(); i++) {
		Dictionary item = p_result.content[i];
		if (String(item.get("type", "")) == "text") {
			text += String(item.get("text", ""));
		}
	}
	return text;
}

#if defined(TOOLS_ENABLED) && defined(MODULE_IRON_CLI_ENABLED)
// Runs a CLI command and returns its `result` as indented JSON.
static Error _cli_json(const String &p_command, const Dictionary &p_args, String &r_text, String &r_error) {
	Dictionary request;
	request["command"] = p_command;
	request["args"] = p_args;
	Dictionary envelope = MCPTools::run_cli_request(request);
	if (!bool(envelope.get("ok", false))) {
		Dictionary error = envelope.get("error", Dictionary());
		r_error = String(error.get("message", p_command + " failed"));
		return ERR_DOES_NOT_EXIST;
	}
	r_text = JSON::stringify(envelope.get("result", Variant()), "  ");
	return OK;
}
#endif

Error MCPResources::read_resource(MCPTools *p_tools, const String &p_uri, Dictionary &r_content, String &r_error) {
	String text;
	String mime = "application/json";
	if (p_uri == "iron://api/singletons") {
		Dictionary args;
		args["action"] = "singletons";
		MCPTools::ToolResult result = p_tools->execute_tool("engine_api", args);
		text = _tool_text(result);
	} else if (p_uri.begins_with("iron://api/class/")) {
		String name = p_uri.substr(String("iron://api/class/").length());
		Dictionary args;
		args["action"] = "describe";
		args["class"] = name;
		MCPTools::ToolResult result = p_tools->execute_tool("engine_api", args);
		if (!result.success) {
			r_error = "Unknown class: " + name;
			return ERR_DOES_NOT_EXIST;
		}
		text = _tool_text(result);
	} else if (p_uri == "iron://docs/agents" || p_uri == "iron://docs/llms") {
		const String path = p_uri == "iron://docs/agents" ? DOC_AGENTS : DOC_LLMS;
		Ref<FileAccess> f = FileAccess::open(path, FileAccess::READ);
		if (f.is_null()) {
			r_error = "The project has no " + path.get_file();
			return ERR_DOES_NOT_EXIST;
		}
		text = f->get_as_text();
		mime = "text/markdown";
	} else if (p_uri == "iron://game/log") {
		Dictionary args;
		args["action"] = "output";
		args["tail"] = 200;
		MCPTools::ToolResult result = p_tools->execute_tool("project_config", args);
		if (!result.success) {
			r_error = result.error_message;
			return ERR_DOES_NOT_EXIST;
		}
		Variant parsed = JSON::parse_string(_tool_text(result));
		text = parsed.get_type() == Variant::DICTIONARY ? String(Dictionary(parsed).get("text", "")) : String();
		mime = "text/plain";
#if defined(TOOLS_ENABLED) && defined(MODULE_IRON_CLI_ENABLED)
	} else if (p_uri == "iron://cli/schema") {
		Dictionary schema = IronCLI::get_schema();
		Array visible;
		Array commands = schema.get("commands", Array());
		for (int i = 0; i < commands.size(); i++) {
			if (!bool(Dictionary(commands[i]).get("mcp_hidden", false))) {
				visible.push_back(commands[i]);
			}
		}
		schema["commands"] = visible;
		text = JSON::stringify(schema, "  ");
	} else if (p_uri == "iron://project/info") {
		if (_cli_json("project info", Dictionary(), text, r_error) != OK) {
			return ERR_DOES_NOT_EXIST;
		}
	} else if (p_uri == "iron://project/settings") {
		if (_cli_json("project settings list", Dictionary(), text, r_error) != OK) {
			return ERR_DOES_NOT_EXIST;
		}
	} else if (p_uri.begins_with("iron://scene/")) {
		String path = p_uri.substr(String("iron://scene/").length());
		if (!path.begins_with("res://")) {
			path = "res://" + path.lstrip("/");
		}
		Dictionary args;
		args["scene"] = path;
		args["depth"] = -1;
		if (_cli_json("scene tree", args, text, r_error) != OK) {
			return ERR_DOES_NOT_EXIST;
		}
#endif
	} else {
		r_error = "Unknown resource: " + p_uri;
		return ERR_DOES_NOT_EXIST;
	}
	r_content["uri"] = p_uri;
	r_content["mimeType"] = mime;
	r_content["text"] = text;
	return OK;
}

// ----------------------------------------------------------------------------
// Prompts
// ----------------------------------------------------------------------------

static Dictionary _prompt_argument(const String &p_name, const String &p_description, bool p_required) {
	Dictionary d;
	d["name"] = p_name;
	d["description"] = p_description;
	d["required"] = p_required;
	return d;
}

static Dictionary _prompt(const String &p_name, const String &p_description, const Array &p_arguments) {
	Dictionary d;
	d["name"] = p_name;
	d["description"] = p_description;
	d["arguments"] = p_arguments;
	return d;
}

Array MCPResources::list_prompts() {
	Array out;
	{
		Array args;
		args.push_back(_prompt_argument("name", "Short name of the feature, e.g. double-jump", true));
		args.push_back(_prompt_argument("description", "What the feature should do", false));
		out.push_back(_prompt("iron_new_feature", "Build a feature in an isolated git worktree and merge it back into the parent project.", args));
	}
	{
		Array args;
		args.push_back(_prompt_argument("problem", "What goes wrong in the game", false));
		args.push_back(_prompt_argument("scene", "Scene to run (res://...), default: the main scene", false));
		out.push_back(_prompt("iron_debug_game", "Run the game, look at it, read its log and inspect the live scene tree to find a bug.", args));
	}
	{
		Array args;
		args.push_back(_prompt_argument("scene", "Scene file to add the body to (res://...)", true));
		args.push_back(_prompt_argument("kind", "static, rigid or character (default rigid)", false));
		args.push_back(_prompt_argument("dimension", "2d or 3d (default 3d)", false));
		out.push_back(_prompt("iron_add_physics_body", "Add a physics body with a collision shape and a visible mesh to a scene, and check it in the running game.", args));
	}
	{
		Array args;
		args.push_back(_prompt_argument("directory", "Where to create the project", true));
		args.push_back(_prompt_argument("name", "Project name", false));
		args.push_back(_prompt_argument("co_author", "The AI model as \"Name <email>\", added as the Co-authored-by trailer of the initial commit (default: the model that runs this prompt)", false));
		out.push_back(_prompt("iron_new_project", "Create a C# Iron project, then build, run, screenshot, test and export it.", args));
	}
	return out;
}

static String _argument(const Dictionary &p_arguments, const String &p_name, const String &p_default = String()) {
	String value = String(p_arguments.get(p_name, p_default));
	return value.strip_edges();
}

String MCPResources::make_slug(const String &p_name) {
	String slug;
	bool pending_dash = false;
	const String lower = p_name.to_lower();
	for (int i = 0; i < lower.length(); i++) {
		const char32_t c = lower[i];
		if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) {
			if (pending_dash && !slug.is_empty()) {
				slug += "-";
			}
			pending_dash = false;
			slug += String::chr(c);
		} else {
			pending_dash = true;
		}
	}
	if (slug.length() > 48) {
		slug = slug.substr(0, 48);
	}
	// A '-' in the input is a separator like any other character, so none is left at either end.
	slug = slug.trim_suffix("-");
	return slug.is_empty() ? String("feature") : slug;
}

Error MCPResources::get_prompt(const String &p_name, const Dictionary &p_arguments, Dictionary &r_result, String &r_error) {
	String text;
	String description;
	if (p_name == "iron_new_feature") {
		String name = _argument(p_arguments, "name");
		if (name.is_empty()) {
			r_error = "Missing required argument: name";
			return ERR_INVALID_PARAMETER;
		}
		String details = _argument(p_arguments, "description");
		String slug = make_slug(name);
		description = "Build the feature '" + name + "' in a git worktree";
		text = "Implement the feature \"" + name + "\" in this Iron Engine project" + (details.is_empty() ? "." : ": " + details) + "\n\n";
		text += "Work in an isolated git worktree so the parent project stays untouched until the feature works:\n";
		text += "1. Make sure the project is a git repository with a clean parent branch (`git status`; run `git init` and commit first if there is no repository). Note the parent branch name.\n";
		text += "2. Create the worktree next to the project: `git worktree add ../<project>-" + slug + " -b feature/" + slug + "`. Do ALL work and ALL commits in that worktree, never in the parent project. If the project folder is a subdirectory of a larger repository (`git rev-parse --show-prefix` prints its path, for example `iron/`), the worktree is a checkout of the whole repository: create it next to the repository root (`git worktree add \"$(git rev-parse --show-toplevel)/../<repository>-" + slug + "\" -b feature/" + slug + "`) and the project is at `<worktree>/<that path>`.\n";
		text += "3. This MCP server stays bound to the project it started with. Run build, import and test for the worktree with the iron_cli tool and its `project` argument, e.g. iron_cli {command: \"build\", project: \"<worktree project>\"} and {command: \"test project\", project: \"<worktree project>\"}, where <worktree project> is the worktree itself, or the project's folder inside it for a project in a repository subdirectory. To run it and look at it, use the same tool with the game commands: iron_cli {command: \"game start\", project: \"<worktree project>\", args: {render: \"background\"}}, then \"game status\", \"game capture\" (output: a PNG path), \"game input\", \"game tree\", \"game log\" and \"game stop\", always with the same project. Stop the game before you finish. project_config and game_control only drive the game of this server's own project.\n";
		text += "4. Commit in small steps. Add yourself as co-author in every commit message with a Git trailer, naming the AI model you are, for example `Co-authored-by: <model name> <noreply@anthropic.com>`.\n";
		text += "5. When the feature builds, runs and its tests pass, merge it back into the parent project: `git -C <parent project> merge --no-ff feature/" + slug + " -m \"Merge feature/" + slug + "\" -m \"Co-authored-by: <model name> <noreply@anthropic.com>\"` (the merge commit needs the trailer too), resolve conflicts if any, rebuild in the parent, then remove the worktree with `git worktree remove ../<project>-" + slug + "` (the path you gave `git worktree add`).\n\n";
		text += "Read the project's AGENTS.md (resource iron://docs/agents) first if it exists, and the CLI schema (iron://cli/schema) to see what iron_cli can do.";
	} else if (p_name == "iron_debug_game") {
		String problem = _argument(p_arguments, "problem");
		String scene = _argument(p_arguments, "scene");
		description = "Debug the running game";
		text = String("Find out why the game misbehaves") + (problem.is_empty() ? "." : ": " + problem) + "\n\n";
		text += "1. Start it: project_config {action: \"run\", render: \"background\"" + (scene.is_empty() ? "" : ", scene: \"" + scene + "\"") + "}. Wait until it is connected: game_control {action: \"wait_frames\", frames: 5}.\n";
		text += "2. Look at it: game_control {action: \"capture\"} returns a screenshot.\n";
		text += "3. Read the log: project_config {action: \"output\", tail: 100} (pass since=next_offset to follow it).\n";
		text += "4. Inspect the live scene: game_control {action: \"inspect_live\", node_path: \".\", recursive: true, depth: 4} or engine_api {context: \"game\", action: \"tree\"}; read properties with engine_api {context: \"game\", action: \"get\", target: \"node:/root/Main\", property: ...}.\n";
		text += "5. Reproduce with input: game_control {action: \"input\", events: [...]} or trigger_action, then capture again.\n";
		text += "6. Fix the cause in the source files, rebuild with iron_cli {command: \"build\"}, run again, and confirm with a new capture. Stop the game with project_config {action: \"stop\"}.";
	} else if (p_name == "iron_add_physics_body") {
		String scene = _argument(p_arguments, "scene");
		if (scene.is_empty()) {
			r_error = "Missing required argument: scene";
			return ERR_INVALID_PARAMETER;
		}
		String kind = _argument(p_arguments, "kind", "rigid").to_lower();
		String dim = _argument(p_arguments, "dimension", "3d").to_lower() == "2d" ? "2D" : "3D";
		String body = kind == "static" ? "StaticBody" : (kind == "character" ? "CharacterBody" : "RigidBody");
		body += dim;
		String shape = dim == "3D" ? "BoxShape3D" : "RectangleShape2D";
		description = "Add a " + body + " to " + scene;
		text = "Add a " + body + " with a collision shape" + (dim == "3D" ? " and a mesh" : " and a sprite") + " to " + scene + ".\n\n";
		text += "1. scene_action {action: \"add\", scene_path: \"" + scene + "\", node_type: \"" + body + "\", node_name: \"Body\", node_path: \".\"}.\n";
		text += "2. Create the shape resource: resource_action {action: \"create\", path: \"res://shapes/body_shape.tres\", type: \"" + shape + "\"}, then add a " + (dim == "3D" ? "CollisionShape3D" : "CollisionShape2D") + " under Body and set its `shape` property to that path with scene_action set_prop.\n";
		text += String("3. ") + (dim == "3D" ? "Add a MeshInstance3D under Body whose `mesh` is a BoxMesh resource, so the body is visible." : "Add a Sprite2D under Body so the body is visible.") + (kind == "rigid" ? " Set `mass` if the default of 1 is not right." : "") + "\n";
		text += String("4. Check the physics backend: iron_cli {command: \"project settings get\", args: {key: \"physics/") + (dim == "3D" ? "3d" : "2d") + "/physics_engine\"}}.\n";
		text += "5. Run it: project_config {action: \"run\", scene: \"" + scene + "\", render: \"background\"}, then game_control {action: \"wait_frames\", frames: 60, physics: true} and game_control capture. A rigid body should have moved; confirm with engine_api {context: \"game\", action: \"get\", target: \"node:/root/<root>/Body\", property: \"position\", inline: true}.";
	} else if (p_name == "iron_new_project") {
		String directory = _argument(p_arguments, "directory");
		if (directory.is_empty()) {
			r_error = "Missing required argument: directory";
			return ERR_INVALID_PARAMETER;
		}
		String name = _argument(p_arguments, "name");
		String co_author = _argument(p_arguments, "co_author");
		description = "Create, build, run and export a C# project";
		text = "Create a new Iron Engine C# project in " + directory + " and take it from nothing to a tested export.\n\n";
		text += "1. iron_cli {command: \"project create\", args: {dir: \"" + directory + "\", csharp: true" + (name.is_empty() ? "" : ", name: \"" + name + "\"") + ", co_author: \"" + (co_author.is_empty() ? String("<model name> <noreply@vendor>") : co_author) + "\"}}. ";
		if (co_author.is_empty()) {
			text += "Replace co_author with the AI model you are, for example `Claude Sonnet 5.5 <noreply@anthropic.com>`: it becomes the Co-authored-by trailer of the initial commit, and AGENTS.md requires that trailer on every later commit and merge commit.\n";
		} else {
			text += "co_author becomes the Co-authored-by trailer of the initial commit; AGENTS.md requires it on every later commit and merge commit.\n";
		}
		text += "2. This MCP server stays bound to the project it started with, so pass project: \"" + directory + "\" to every further iron_cli call (the command then runs in a child engine on the new project). Read its AGENTS.md and LLMS.md first if they exist.\n";
		text += "3. Build the C# code: iron_cli {command: \"build\", project: ...}; import assets: iron_cli {command: \"import\", project: ...}.\n";
		text += "4. Test: iron_cli {command: \"test project\", project: ...}. Run it headless to see errors: iron_cli {command: \"run\", args: {quit_after: 120}, project: ...}.\n";
		text += "5. To look at the running game with game_control capture and to use engine_api on it, start an MCP server on the new project (`iron mcp --project " + directory + "`): project_config {action: \"run\", render: \"background\"}, game_control {action: \"capture\"}, project_config {action: \"stop\"}.\n";
		text += "6. Export: iron_cli {command: \"export presets\", project: ...} lists presets; iron_cli {command: \"export\", args: {preset: \"<name>\", output: \"<file>\"}, project: ...} builds one.\n";
		text += "7. Anything else the engine can do is reachable with engine_api (describe a class first).";
	} else {
		r_error = "Unknown prompt: " + p_name;
		return ERR_INVALID_PARAMETER;
	}
	Dictionary content;
	content["type"] = "text";
	content["text"] = text;
	Dictionary message;
	message["role"] = "user";
	message["content"] = content;
	Array messages;
	messages.push_back(message);
	r_result["description"] = description;
	r_result["messages"] = messages;
	return OK;
}
