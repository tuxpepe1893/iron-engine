/**************************************************************************/
/* project_scaffold.cpp                                                   */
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

#include "project_scaffold.h"

#include "core/io/dir_access.h"
#include "core/io/file_access.h"
#include "core/object/class_db.h"
#include "core/os/os.h"
#include "core/templates/hash_map.h"
#include "core/templates/hash_set.h"
#include "core/version.h"

namespace IronProjectScaffold {

static String git_override_value;
static const int MAX_LISTED_UNTRACKED = 20;

// ---------------------------------------------------------------------------------------------------------------------
// Text. {{placeholders}} are replaced in agents_md() and llms_md().
// ---------------------------------------------------------------------------------------------------------------------

static const char *AGENTS_MD_TEXT = R"(# Agent instructions for {{name}}

This is an Iron Engine {{iron_version}} project (a Godot and Redot fork). Read LLMS.md first.

`iron` is the command line launcher that ships with the engine (`misc/iron/cli/iron` in the engine source tree, `iron.cmd` on Windows, or on PATH in packaged builds). It finds the editor binary itself; set `IRON_ENGINE` to an editor binary to choose one. Without the launcher, run `<engine binary> --headless --audio-driver Dummy --cli <command>`.

## Rely on upstream documentation

- Do not guess engine, C# or git APIs. Read the upstream documentation listed in LLMS.md before you write code.
- Ask the engine itself about this exact build: `iron help --json`, `iron class info <ClassName>` and `iron doctor`.
- When the documentation and the engine disagree, trust the engine and say so in the commit message or in an issue.

## Commits

- This project is a git repository. Commit your work in small steps.
- Always add the AI model that wrote or changed the code as a co-author with a git trailer on every commit. Put it after a blank line at the end of the message: `Co-authored-by: <Model Name> <noreply@vendor>`. Use your own model name and your vendor's noreply address, for example `Co-authored-by: Claude Sonnet 5.5 <noreply@anthropic.com>`. Add one trailer per model.
- Before you push or merge, check that every commit you made carries the trailer: `git log --format='%h %s%n%b' <base>..HEAD`. `<base>` is the commit before your first one: the parent branch (`main`) or, once the branch has an upstream, `@{u}`. The list includes merge commits, and they need the trailer too: after a merge, check `git log -1 --format=%B`.
- Fix a missing trailer without an editor, on unpushed commits only. The newest commit (a merge commit as well): `git commit --amend --no-edit --trailer 'Co-authored-by: <Model Name> <noreply@vendor>'`. Several commits: `git rebase <base> --exec "git commit --amend --no-edit --trailer 'Co-authored-by: <Model Name> <noreply@vendor>'"`. Never use `git rebase -i` (it opens an editor) and never rewrite pushed history.
- Never commit `.iron/`, build output or secrets.

## Work in git worktrees

- Do every task (a feature, a fix, an experiment) in its own git worktree on its own branch. Do not work directly in the main checkout.
- If `git rev-parse HEAD` fails, the repository has no commit yet. Create the initial commit first: a worktree needs a base commit.

1. Create the worktree next to {{worktree_anchor}}: `git worktree add {{worktree}} -b <topic>`
2. Work and commit in that worktree (with the co-author trailer). Run the engine on it: `iron --project {{worktree_project}} <command>`, for example `build`, `run --headless --quit-after 120` or `test project`.
3. When the task is done and verified, merge it into the parent project. From the main checkout run `git merge --no-ff <topic> -m "Merge <topic>" -m "Co-authored-by: <Model Name> <noreply@vendor>"`: the merge commit needs the trailer like every other commit. If the merge stops on conflicts, resolve them, `git add` the files and finish with `git commit --no-edit --trailer 'Co-authored-by: <Model Name> <noreply@vendor>'`. Then remove the worktree with `git worktree remove {{worktree}}` and the branch with `git branch -d <topic>`.

Each worktree has its own `.iron/` cache: import and run in the worktree you are editing.

C# projects: `NuGet.Config` holds the engine's package feed on this machine, so it is not committed and a new worktree has none. `iron --project <worktree> build` writes it. Before a plain `dotnet build` in a new worktree, copy it from the main checkout: `cd <main checkout> && cp NuGet.Config {{worktree_project_dir}}`.

## Iron project facts

- The project file is `project.iron`. Rendering is GL Compatibility only (drivers: opengl3, opengl3_es, opengl3_angle, vulkan, metal; vulkan and metal are GL ES contexts over Zink or ANGLE; no RenderingDevice, Forward+ or Mobile renderer). 3D is drawn by Borealis (the C# renderer of s&box, run by the .NET module). C# on .NET 11 (`net11.0`) is the only scripting language.
- The CLI covers the whole engine and prints JSON: `iron help --json` lists every command (`iron project info`, `iron build`, `iron run`, `iron test project`, `iron scene tree`, ...). `iron mcp` starts an MCP server for this project.
- Report engine bugs at {{website}}/issues.
)";

static const char *LLMS_MD_TEXT = R"(# {{name}}: documentation for AI agents

{{name}} is an Iron Engine {{iron_version}} project. Iron is a fork of Godot Engine and Redot Engine: GL Compatibility renderer, Borealis for 3D, C# on .NET 11 as the only scripting language. Read the upstream documentation below instead of guessing. For exact signatures in this build, ask the engine: `iron help --json`, `iron class info <ClassName>`, `iron doctor`, or Help (F1) in the editor.

## Iron Engine

- [Iron Engine repository]({{website}}): README.md, AGENTS.md, drivers/borealis/README.md (3D renderer and the list of unsupported 3D features), modules/mono/README.md (.NET 11), modules/panorama/README.md (UI)
- [Panorama UI system]({{website}}/blob/HEAD/modules/panorama/README.md): the UI and game menu kit (modules/panorama in the engine repository)

## Godot (API basis)

- [Godot documentation]({{docs}}/)
- [Class reference]({{docs}}/classes/index.html)
- [C# scripting]({{docs}}/tutorials/scripting/c_sharp/index.html)
- [C# differences from GDScript]({{docs}}/tutorials/scripting/c_sharp/c_sharp_differences.html)

## Redot

- [Redot Engine](https://redotengine.org)
- [Redot documentation](https://docs.redotengine.org/)

## .NET 11 and C#

- [.NET documentation](https://learn.microsoft.com/en-us/dotnet/)
- [What's new in .NET 11](https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-11/overview)
- [C# documentation](https://learn.microsoft.com/en-us/dotnet/csharp/)
- [What's new in C# 15](https://learn.microsoft.com/en-us/dotnet/csharp/whats-new/csharp-15)

## Borealis (3D renderer)

- [Borealis in the Iron Engine repository]({{website}}/blob/HEAD/drivers/borealis/README.md): how 3D is drawn and which 3D features are not supported
- [s&box source](https://github.com/Facepunch/sbox-public): upstream of Borealis (`engine/Borealis*`)

## Other

- [QuickJS-ng](https://quickjs-ng.github.io/quickjs/): the JavaScript engine that runs the UI scripts of Panorama
- [Git worktree](https://git-scm.com/docs/git-worktree) and [gitignore](https://git-scm.com/docs/gitignore)
- [Box2D](https://box2d.org/documentation/): 2D physics
- [Box3D](https://github.com/erincatto/box3d): 3D physics (the headers in include/box3d are the API reference)

## Differences from upstream

- Rendering is GL Compatibility only. Upstream pages about Vulkan RenderingDevice, Forward+ and Mobile do not apply to Iron.
- C# is the only scripting language. Upstream pages about GDScript do not apply to Iron.
- 3D is drawn by Borealis, not by the Godot 3D renderer. The project file is `project.iron`.
)";

String gitignore_text(bool p_csharp) {
	// Secrets (environment files, private keys and certificates) never belong in the repository.
	String t = "# Iron Engine specific ignores\n.iron/\n/android/\n\n# Secrets\n.env\n*.pem\n*.key\n";
	if (p_csharp) {
		t += "NuGet.Config\nbin/\nobj/\n";
	}
	return t;
}

String gitattributes_text() {
	return "# Normalize EOL for all files that Git considers text files.\n* text=auto eol=lf\n";
}

String claude_md() {
	return "@AGENTS.md\n";
}

// Replaces every {{key}} in one pass, so a value (a project named "{{dir}}") is never expanded a second time.
static String _expand(const char *p_template, const HashMap<String, String> &p_values) {
	const String t = String::utf8(p_template);
	String out;
	int from = 0;
	while (true) {
		const int open = t.find("{{", from);
		const int close = open < 0 ? -1 : t.find("}}", open + 2);
		if (close < 0) {
			out += t.substr(from);
			break;
		}
		out += t.substr(from, open - from);
		const String key = t.substr(open + 2, close - open - 2);
		if (const String *value = p_values.getptr(key)) {
			out += *value;
		} else {
			out += t.substr(open, close + 2 - open);
		}
		from = close + 2;
	}
	return out;
}

static HashMap<String, String> _common_values(const Options &p_options) {
	const String name = p_options.project_name.strip_edges();
	HashMap<String, String> values;
	values["name"] = name.is_empty() ? String("this project") : name;
	values["iron_version"] = IRON_VERSION_DISPLAY;
	values["website"] = GODOT_VERSION_WEBSITE;
	values["docs"] = GODOT_VERSION_DOCS_URL;
	return values;
}

// The text of a double-quoted shell word. $, `, \ and " are escaped so the directory name stays one literal word; "!" is
// single-quoted because an interactive bash would expand it as history even inside double quotes.
String escape_double_quoted(const String &p_text) {
	String out;
	for (int i = 0; i < p_text.length(); i++) {
		const char32_t c = p_text[i];
		if (c == '$' || c == '`' || c == '\\' || c == '"') {
			out += String::chr('\\');
			out += String::chr(c);
		} else if (c == '!') {
			out += "\"'!'\"";
		} else {
			out += String::chr(c);
		}
	}
	return out;
}

String agents_md(const Options &p_options) {
	String dir = p_options.directory_name;
	if (dir.is_empty()) {
		dir = p_options.project_name.strip_edges().replace(" ", "-");
	}
	if (dir.is_empty()) {
		dir = "project";
	}
	// Every path that contains the directory name is quoted: "New Game Project" is a valid (and the default) name.
	// The paths are relative to the project folder, where the agent works.
	HashMap<String, String> values = _common_values(p_options);
	String worktree;
	String project_in_worktree;
	if (p_options.repository_subpath.is_empty()) {
		worktree = "../" + escape_double_quoted(dir) + "-worktrees/<topic>";
		project_in_worktree = worktree;
		values["worktree_anchor"] = "the project";
	} else {
		// The project is inside a repository: the worktree is a checkout of the whole repository, placed next to the
		// repository root, and the project is at its relative path inside it.
		const Vector<String> parts = p_options.repository_subpath.split("/", false);
		String up;
		String sub;
		for (const String &part : parts) {
			up += "../";
			sub += "/" + escape_double_quoted(part);
		}
		worktree = up + "../" + escape_double_quoted(p_options.repository_name) + "-worktrees/<topic>";
		project_in_worktree = worktree + sub;
		values["worktree_anchor"] = "the repository (the project is `" + escape_double_quoted(p_options.repository_subpath) + "` inside it, so the worktree is a checkout of the whole repository and the project is in its `" + escape_double_quoted(p_options.repository_subpath) + "` folder). Run these commands in the project folder";
	}
	values["worktree"] = "\"" + worktree + "\"";
	values["worktree_project"] = "\"" + project_in_worktree + "\"";
	values["worktree_project_dir"] = "\"" + project_in_worktree + "/\"";
	return _expand(AGENTS_MD_TEXT, values);
}

String llms_md(const Options &p_options) {
	return _expand(LLMS_MD_TEXT, _common_values(p_options));
}

// ---------------------------------------------------------------------------------------------------------------------
// Git
// ---------------------------------------------------------------------------------------------------------------------

static bool _run(const String &p_exe, const List<String> &p_args, String *r_output = nullptr) {
	String out;
	int exit_code = -1;
	// stderr is read as well so that nothing reaches the console of the CLI or the MCP server.
	Error err = OS::get_singleton()->execute(p_exe, p_args, &out, &exit_code, true);
	if (r_output) {
		*r_output = out.strip_edges();
	}
	return err == OK && exit_code == 0;
}

static bool _git(const String &p_git, const String &p_dir, const Vector<String> &p_args, String *r_output = nullptr) {
	List<String> args;
	args.push_back("--literal-pathspecs"); // File names are names, never patterns.
	args.push_back("-C");
	args.push_back(p_dir);
	for (const String &a : p_args) {
		args.push_back(a);
	}
	return _run(p_git, args, r_output);
}

void set_git_override(const String &p_override) {
	git_override_value = p_override;
}

String find_git() {
	if (git_override_value == "-") {
		return String();
	}
	Vector<String> candidates;
	if (!git_override_value.is_empty()) {
		candidates.push_back(git_override_value);
	} else {
#ifdef WINDOWS_ENABLED
		const String exe = "git.exe";
		const String sep = ";";
#else
		const String exe = "git";
		const String sep = ":";
#endif
		for (const String &d : OS::get_singleton()->get_environment("PATH").split(sep, false)) {
			candidates.push_back(d.path_join(exe));
		}
#ifdef WINDOWS_ENABLED
		candidates.push_back("C:/Program Files/Git/cmd/git.exe");
#endif
	}
	for (const String &c : candidates) {
		if (!FileAccess::exists(c)) {
			continue;
		}
		// Not a shim (macOS without the developer tools): it has to run.
		List<String> args;
		args.push_back("--version");
		if (_run(c, args)) {
			return c;
		}
	}
	return String();
}

static bool _write_if_missing(const String &p_path, const String &p_text, Result &r_result) {
	if (FileAccess::exists(p_path)) {
		r_result.skipped_existing.push_back(p_path);
		return true;
	}
	Error err = OK;
	Ref<FileAccess> f = FileAccess::open(p_path, FileAccess::WRITE, &err);
	if (f.is_null()) {
		r_result.warnings.push_back(vformat("Could not write %s (error %d).", p_path, (int)err));
		return false;
	}
	f->store_string(p_text);
	r_result.created.push_back(p_path);
	return true;
}

static bool _valid_co_author(const String &p_value) {
	// "Name <email>" on one line.
	return !p_value.contains_char('\n') && !p_value.contains_char('\r') && p_value.contains_char('<') && p_value.ends_with(">") && p_value.find_char('<') > 0;
}

// Path relative to the project directory, or an empty string when it is outside of it.
static String _relative_to(const String &p_dir, const String &p_path) {
	const String path = p_path.simplify_path();
	if (path.is_relative_path()) {
		return path.begins_with("..") ? String() : path;
	}
	return path.begins_with(p_dir + "/") ? path.substr(p_dir.length() + 1) : String();
}

// git prints a name with a double quote, a backslash or a control character as a C-style quoted string.
static String _unquote_git_path(const String &p_line) {
	if (p_line.length() < 2 || !p_line.begins_with("\"") || !p_line.ends_with("\"")) {
		return p_line;
	}
	const CharString raw = p_line.substr(1, p_line.length() - 2).utf8();
	const char *c = raw.get_data();
	const int length = raw.length();
	Vector<uint8_t> out;
	for (int i = 0; i < length; i++) {
		if (c[i] != '\\' || i + 1 >= length) {
			out.push_back(c[i]);
			continue;
		}
		const char e = c[++i];
		if (e >= '0' && e <= '7' && i + 2 < length) {
			out.push_back(((e - '0') << 6) | ((c[i + 1] - '0') << 3) | (c[i + 2] - '0'));
			i += 2;
			continue;
		}
		switch (e) {
			case 'a':
				out.push_back('\a');
				break;
			case 'b':
				out.push_back('\b');
				break;
			case 'f':
				out.push_back('\f');
				break;
			case 'n':
				out.push_back('\n');
				break;
			case 'r':
				out.push_back('\r');
				break;
			case 't':
				out.push_back('\t');
				break;
			case 'v':
				out.push_back('\v');
				break;
			default: // \\ and \"
				out.push_back(e);
				break;
		}
	}
	return String::utf8((const char *)out.ptr(), out.size());
}

// Names that look like secrets (.env, *.pem, *.key). A project's own .gitignore may not list them, and the generated one
// is never written over it, so Options::commit_existing_files still leaves them out of the initial commit.
static bool _looks_like_secret(const String &p_path) {
	const String file = p_path.get_file();
	return file == ".env" || file.ends_with(".pem") || file.ends_with(".key");
}

// Stages what the initial commit contains: the files this call and the caller wrote, or with
// Options::commit_existing_files everything not ignored except secrets. Returns false when nothing could be staged.
static bool _stage_for_initial_commit(const String &p_git, const String &p_dir, const Options &p_options, Result &r) {
	HashSet<String> wanted;
	for (const String &path : r.created) {
		wanted.insert(_relative_to(p_dir, path));
	}
	for (const String &path : p_options.written_files) {
		wanted.insert(_relative_to(p_dir, path));
	}
	wanted.erase(String());

	// Untracked files that git does not ignore (an ignored file, such as NuGet.Config, is not committed either).
	String listing;
	if (!_git(p_git, p_dir, { "-c", "core.quotePath=false", "ls-files", "--others", "--exclude-standard" }, &listing)) {
		r.warnings.push_back("`git ls-files` failed; no initial commit was made.");
		r.git_message += " No initial commit: git ls-files failed.";
		return false;
	}
	Vector<String> to_add;
	for (String line : listing.split("\n", false)) {
		line = _unquote_git_path(line.trim_suffix("\r"));
		if (p_options.commit_existing_files ? !_looks_like_secret(line) : wanted.has(line)) {
			to_add.push_back(line);
		} else {
			r.untracked_count++;
			if (r.untracked.size() < MAX_LISTED_UNTRACKED) {
				r.untracked.push_back(line);
			}
		}
	}

	// In batches: the command line of git add is limited (about 32 KB on Windows).
	int index = 0;
	while (index < to_add.size()) {
		Vector<String> args = { "add", "--" };
		int length = 0;
		while (index < to_add.size() && length < 16000) {
			args.push_back(to_add[index]);
			length += to_add[index].length() + 1;
			index++;
		}
		if (!_git(p_git, p_dir, args)) {
			r.warnings.push_back("`git add` failed; no initial commit was made.");
			r.git_message += " No initial commit: git add failed.";
			return false;
		}
	}
	if (to_add.is_empty()) {
		r.warnings.push_back("There was nothing to commit.");
		r.git_message += " No initial commit: there was nothing to commit.";
		return false;
	}
	return true;
}

static void _git_setup(const String &p_dir, const Options &p_options, Result &r) {
	r.git_branch = p_options.git_branch.is_empty() ? String("main") : p_options.git_branch;
	// A repository exists when .git is a directory or a file (git worktrees and submodules use a file).
	const String dot_git = p_dir.path_join(".git");
	if (DirAccess::exists(dot_git) || FileAccess::exists(dot_git)) {
		r.git_existing_repo = true;
		// Never commit into a repository the user made: the files written by this call stay untracked.
		r.git_message = r.created.is_empty() ? "The directory already is a git repository; left unchanged." : "The directory already is a git repository; left unchanged and nothing was committed. The files written by this call are untracked: review them, then `git add` and commit.";
		return;
	}
	if (!p_options.git_init) {
		r.git_message = "git was not initialized (disabled).";
		return;
	}
	const String git = find_git();
	if (git.is_empty()) {
		r.warnings.push_back("git was not found on PATH: no repository was created. Install git and run `git init` in the project.");
		r.git_message = "git is not installed; no repository was created.";
		return;
	}
	r.git_available = true;
	r.git_executable = git;

	if (r.git_branch != "main") {
		List<String> args;
		args.push_back("check-ref-format");
		args.push_back("--branch");
		args.push_back(r.git_branch);
		if (!_run(git, args)) {
			r.warnings.push_back(vformat("'%s' is not a valid branch name; using 'main'.", r.git_branch));
			r.git_branch = "main";
		}
	}

	// A repository above the project does not matter: every project is its own repository.
	String toplevel;
	if (_git(git, p_dir, { "rev-parse", "--show-toplevel" }, &toplevel) && !toplevel.is_empty()) {
		const String a = toplevel.simplify_path().trim_suffix("/");
		const String b = p_dir.simplify_path().trim_suffix("/");
		if (a != b && OS::get_singleton()->get_real_path(a) != OS::get_singleton()->get_real_path(b)) {
			r.warnings.push_back(vformat("%s is inside the git repository %s; a separate repository was created for the project.", p_dir, toplevel));
		}
	}

	if (!_git(git, p_dir, { "init", "-b", r.git_branch })) {
		// git older than 2.28 has no `init -b`.
		if (!_git(git, p_dir, { "init" })) {
			r.warnings.push_back("`git init` failed in " + p_dir + ".");
			r.git_message = "git init failed.";
			return;
		}
		if (!_git(git, p_dir, { "symbolic-ref", "HEAD", "refs/heads/" + r.git_branch })) {
			r.warnings.push_back("Could not set the initial branch to " + r.git_branch + ".");
		}
	}
	r.git_initialized = true;
	r.git_message = "Initialized a git repository on branch " + r.git_branch + ".";

	if (!p_options.git_initial_commit) {
		return;
	}
	// The user's git configuration decides about identity and signing; it is never overridden.
	if (!_git(git, p_dir, { "var", "GIT_AUTHOR_IDENT" }) || !_git(git, p_dir, { "var", "GIT_COMMITTER_IDENT" })) {
		r.warnings.push_back("No git identity is configured, so no initial commit was made. Run `git config --global user.name` and `user.email`, then `git add -A` and `git commit`.");
		r.git_message += " No initial commit: git identity is not configured.";
		return;
	}
	if (!_stage_for_initial_commit(git, p_dir, p_options, r)) {
		return;
	}
	String commit_msg = vformat("Initial commit (Iron Engine %s project scaffold)\n", IRON_VERSION_DISPLAY);
	const String co_author = p_options.co_author.strip_edges();
	if (!co_author.is_empty()) {
		if (_valid_co_author(co_author)) {
			commit_msg += "\nCo-authored-by: " + co_author + "\n";
		} else {
			r.warnings.push_back("The co-author must look like \"Name <email>\"; it was not added to the initial commit.");
		}
	}
	// Pass the message through a file inside .git so quotes in IRON_VERSION_DISPLAY or co_author survive Windows CreateProcessW.
	const String msg_path = p_dir.path_join(".git").path_join("IRON_SCAFFOLD_COMMIT_MSG");
	bool wrote_msg = false;
	{
		Ref<FileAccess> f = FileAccess::open(msg_path, FileAccess::WRITE);
		if (f.is_valid()) {
			f->store_string(commit_msg);
			wrote_msg = true;
		}
	}
	const bool committed = wrote_msg && _git(git, p_dir, { "commit", "--quiet", "-F", msg_path });
	if (wrote_msg) {
		DirAccess::remove_absolute(msg_path);
	}
	if (committed) {
		r.git_committed = true;
		r.git_message += " Made the initial commit.";
		if (r.untracked_count > 0) {
			r.git_message += r.untracked_count == 1 ? String(" The 1 other file that was already in the folder was left untracked (not committed).") : vformat(" The %d other files that were already in the folder were left untracked (not committed).", r.untracked_count);
			r.warnings.push_back(vformat("%d file(s) were not committed (for example %s). Review them and `git add` what belongs in the repository. Secrets such as .env stay out of it.", r.untracked_count, String(", ").join(r.untracked.slice(0, 3))));
		}
	} else {
		r.warnings.push_back("The initial commit failed (git identity or commit signing); the files are staged. Commit them yourself.");
		r.git_message += " No initial commit: git commit failed (files are staged).";
	}
}

// ---------------------------------------------------------------------------------------------------------------------
// apply
// ---------------------------------------------------------------------------------------------------------------------

// A project folder that gets no repository of its own (git is not initialized for it) belongs to the repository above
// it, if there is one. Records that repository's name and the project's path inside it for AGENTS.md.
static void _find_enclosing_repository(const String &p_dir, Options &r_options) {
	r_options.repository_name = String();
	r_options.repository_subpath = String();
	const String dot_git = p_dir.path_join(".git");
	if (DirAccess::exists(dot_git) || FileAccess::exists(dot_git)) {
		return;
	}
	const String git = find_git();
	if (git.is_empty() || r_options.git_init) {
		// With git_init the project becomes its own repository (see _git_setup).
		return;
	}
	String toplevel;
	if (!_git(git, p_dir, { "rev-parse", "--show-toplevel" }, &toplevel) || toplevel.is_empty()) {
		return;
	}
	const String root = OS::get_singleton()->get_real_path(toplevel.simplify_path()).trim_suffix("/");
	const String project = OS::get_singleton()->get_real_path(p_dir).trim_suffix("/");
	if (root.is_empty() || project == root || !project.begins_with(root + "/")) {
		return;
	}
	r_options.repository_name = root.get_file();
	r_options.repository_subpath = project.substr(root.length() + 1);
}

Options project_manager_options(const String &p_project_name, const Vector<String> &p_written_files) {
	Options options;
	options.project_name = p_project_name.strip_edges();
	options.written_files = p_written_files;
	return options;
}

Result apply(const String &p_dir, const Options &p_options) {
	Result r;
	String dir = p_dir.simplify_path();
	if (dir.is_relative_path()) {
		dir = OS::get_singleton()->get_cwd().path_join(dir).simplify_path();
	}
	dir = dir.trim_suffix("/");
	if (!DirAccess::exists(dir) && DirAccess::make_dir_recursive_absolute(dir) != OK) {
		r.warnings.push_back("Could not create the directory " + dir + ".");
		return r;
	}

	Options options = p_options;
	if (options.project_name.strip_edges().is_empty()) {
		options.project_name = dir.get_file();
	}
	options.directory_name = dir.get_file();

	_find_enclosing_repository(dir, options);
	if (options.agent_files) {
		_write_if_missing(dir.path_join("AGENTS.md"), agents_md(options), r);
		_write_if_missing(dir.path_join("LLMS.md"), llms_md(options), r);
		_write_if_missing(dir.path_join("CLAUDE.md"), claude_md(), r);
		for (const String f : { "AGENTS.md", "LLMS.md", "CLAUDE.md" }) {
			if (FileAccess::exists(dir.path_join(f))) {
				r.agent_files.push_back(dir.path_join(f));
			}
		}
	}
	if (options.vcs_metadata) {
		_write_if_missing(dir.path_join(".gitignore"), gitignore_text(options.csharp), r);
		_write_if_missing(dir.path_join(".gitattributes"), gitattributes_text(), r);
	}
	// The repository comes last so the initial commit contains every file.
	_git_setup(dir, options, r);
	return r;
}

static Array _to_array(const Vector<String> &p_values) {
	Array a;
	for (const String &s : p_values) {
		a.push_back(s);
	}
	return a;
}

Dictionary Result::to_dictionary() const {
	Dictionary d;
	d["created"] = _to_array(created);
	d["skipped_existing"] = _to_array(skipped_existing);
	d["agent_files"] = _to_array(agent_files);
	d["warnings"] = _to_array(warnings);
	Dictionary g;
	g["available"] = git_available;
	g["initialized"] = git_initialized;
	g["existing_repo"] = git_existing_repo;
	g["committed"] = git_committed;
	g["untracked_count"] = untracked_count;
	g["untracked"] = _to_array(untracked);
	g["executable"] = git_executable;
	g["branch"] = git_branch;
	g["message"] = git_message;
	d["git"] = g;
	return d;
}

Options Options::from_dictionary(const Dictionary &p_options) {
	Options o;
	o.project_name = p_options.get("project_name", o.project_name);
	o.csharp = p_options.get("csharp", o.csharp);
	o.agent_files = p_options.get("agent_files", o.agent_files);
	o.vcs_metadata = p_options.get("vcs_metadata", o.vcs_metadata);
	o.git_init = p_options.get("git_init", o.git_init);
	o.git_initial_commit = p_options.get("git_initial_commit", o.git_initial_commit);
	o.git_branch = p_options.get("git_branch", o.git_branch);
	o.co_author = p_options.get("co_author", o.co_author);
	o.commit_existing_files = p_options.get("commit_existing_files", o.commit_existing_files);
	Array written = p_options.get("written_files", Array());
	for (int i = 0; i < written.size(); i++) {
		o.written_files.push_back(written[i]);
	}
	return o;
}

// ---------------------------------------------------------------------------------------------------------------------
// ClassDB
// ---------------------------------------------------------------------------------------------------------------------

Dictionary IronProjectScaffold::apply_to_directory(const String &p_dir, const Dictionary &p_options) {
	return apply(p_dir, Options::from_dictionary(p_options)).to_dictionary();
}

void IronProjectScaffold::_bind_methods() {
	ClassDB::bind_static_method("IronProjectScaffold", D_METHOD("apply", "dir", "options"), &IronProjectScaffold::apply_to_directory, DEFVAL(Dictionary()));
}

} // namespace IronProjectScaffold
