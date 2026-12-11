/**************************************************************************/
/* test_project_scaffold.cpp                                              */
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

#include "tests/test_macros.h"

TEST_FORCE_LINK(test_project_scaffold)

#ifdef TOOLS_ENABLED
#include "core/io/dir_access.h"
#include "core/io/file_access.h"
#include "core/os/os.h"
#include "core/version.h"
#include "editor/project_manager/project_scaffold.h"
#include "tests/test_utils.h"

namespace TestProjectScaffold {

struct EnvironmentOverride {
	String name;
	String previous;
	bool existed;
	EnvironmentOverride(const String &p_name, const String &p_value) :
			name(p_name), previous(OS::get_singleton()->get_environment(p_name)), existed(OS::get_singleton()->has_environment(p_name)) {
		OS::get_singleton()->set_environment(name, p_value);
	}
	~EnvironmentOverride() {
		if (existed) {
			OS::get_singleton()->set_environment(name, previous);
		} else {
			OS::get_singleton()->unset_environment(name);
		}
	}
};

struct GitOverride {
	explicit GitOverride(const String &p_value) { IronProjectScaffold::set_git_override(p_value); }
	~GitOverride() { IronProjectScaffold::set_git_override(String()); }
};

// A git that ignores the user's and the system's configuration: no global signing settings, no inherited identity.
struct IsolatedGit {
	EnvironmentOverride global;
	EnvironmentOverride nosystem;
	EnvironmentOverride count;
	EnvironmentOverride key0;
	EnvironmentOverride value0;
	EnvironmentOverride author_name;
	EnvironmentOverride author_email;
	EnvironmentOverride committer_name;
	EnvironmentOverride committer_email;

	IsolatedGit(const String &p_root, bool p_identity) :
			global("GIT_CONFIG_GLOBAL", empty_config(p_root)),
			nosystem("GIT_CONFIG_NOSYSTEM", "1"),
			// Without an identity, git must not guess one from the user name and the host name (git 2.31 and newer).
			count("GIT_CONFIG_COUNT", p_identity ? "0" : "1"),
			key0("GIT_CONFIG_KEY_0", "user.useConfigOnly"),
			value0("GIT_CONFIG_VALUE_0", "true"),
			author_name("GIT_AUTHOR_NAME", p_identity ? "Scaffold Test" : ""),
			author_email("GIT_AUTHOR_EMAIL", p_identity ? "scaffold@example.invalid" : ""),
			committer_name("GIT_COMMITTER_NAME", p_identity ? "Scaffold Test" : ""),
			committer_email("GIT_COMMITTER_EMAIL", p_identity ? "scaffold@example.invalid" : "") {
		if (!p_identity) {
			OS::get_singleton()->unset_environment("GIT_AUTHOR_NAME");
			OS::get_singleton()->unset_environment("GIT_AUTHOR_EMAIL");
			OS::get_singleton()->unset_environment("GIT_COMMITTER_NAME");
			OS::get_singleton()->unset_environment("GIT_COMMITTER_EMAIL");
		}
	}

	static String empty_config(const String &p_root) {
		DirAccess::make_dir_recursive_absolute(p_root);
		const String path = p_root.path_join("empty.gitconfig");
		Ref<FileAccess> f = FileAccess::open(path, FileAccess::WRITE);
		return path;
	}
};

static String fresh_dir(const String &p_name) {
	return TestUtils::get_temp_path("scaffold-" + p_name + "-" + itos(OS::get_singleton()->get_ticks_usec()));
}

static String git_output(const String &p_dir, const Vector<String> &p_args, int *r_exit_code = nullptr) {
	List<String> args;
	args.push_back("-C");
	args.push_back(p_dir);
	for (const String &a : p_args) {
		args.push_back(a);
	}
	String out;
	int exit_code = -1;
	OS::get_singleton()->execute(IronProjectScaffold::find_git(), args, &out, &exit_code, true);
	if (r_exit_code) {
		*r_exit_code = exit_code;
	}
	return out.strip_edges();
}

// Runs a git command for its effect and checks that it succeeded.
static void git_run(const String &p_dir, const Vector<String> &p_args) {
	int exit_code = -1;
	const String out = git_output(p_dir, p_args, &exit_code);
	CHECK_MESSAGE(exit_code == 0, out);
}

TEST_CASE("[ProjectScaffold] Writes the agent files and the git metadata files into an empty directory") {
	const String dir = fresh_dir("files");
	IronProjectScaffold::Options options;
	options.project_name = "My Game";
	options.git_init = false;
	IronProjectScaffold::Result r = IronProjectScaffold::apply(dir, options);

	for (const String f : { "AGENTS.md", "LLMS.md", "CLAUDE.md", ".gitignore", ".gitattributes" }) {
		CHECK_MESSAGE(FileAccess::exists(dir.path_join(f)), f);
	}
	CHECK(r.created.size() == 5);
	CHECK(r.skipped_existing.is_empty());
	CHECK(r.agent_files.size() == 3);
	CHECK_FALSE(DirAccess::exists(dir.path_join(".git")));
	CHECK_FALSE(r.git_initialized);

	const String agents = FileAccess::get_file_as_string(dir.path_join("AGENTS.md"));
	CHECK(agents.contains("My Game"));
	CHECK(agents.contains("LLMS.md"));
	CHECK(agents.contains("iron help --json"));
	CHECK(agents.contains("iron class info"));
	CHECK(agents.contains("iron doctor"));
	CHECK(agents.contains("Co-authored-by: <Model Name> <noreply@vendor>"));
	CHECK(agents.contains("git worktree add \"../" + dir.get_file() + "-worktrees/<topic>\" -b <topic>"));
	CHECK(agents.contains("iron --project \"../" + dir.get_file() + "-worktrees/<topic>\" <command>"));
	CHECK(agents.contains("git worktree remove \"../" + dir.get_file() + "-worktrees/<topic>\""));
	// The merge commit carries the co-author trailer too, and the check step covers merge commits.
	CHECK(agents.contains("git merge --no-ff <topic> -m \"Merge <topic>\" -m \"Co-authored-by: <Model Name> <noreply@vendor>\""));
	CHECK(agents.contains("git commit --no-edit --trailer 'Co-authored-by: <Model Name> <noreply@vendor>'"));
	CHECK(agents.contains("The list includes merge commits, and they need the trailer too: after a merge, check `git log -1 --format=%B`."));
	// What `iron` is and how to run the engine without it.
	CHECK(agents.contains("`iron` is the command line launcher that ships with the engine (`misc/iron/cli/iron` in the engine source tree"));
	CHECK(agents.contains("set `IRON_ENGINE` to an editor binary"));
	CHECK(agents.contains("`<engine binary> --headless --audio-driver Dummy --cli <command>`"));
	CHECK(agents.contains("git worktree remove"));
	CHECK(agents.contains("git rev-parse HEAD"));
	CHECK(agents.contains("iron test project"));
	CHECK_FALSE(agents.contains("`iron test`"));
	CHECK(agents.contains("--trailer 'Co-authored-by: <Model Name> <noreply@vendor>'"));
	CHECK(agents.contains("git rebase <base> --exec"));
	CHECK(agents.contains("copy it from the main checkout: `cd <main checkout> && cp NuGet.Config \"../" + dir.get_file() + "-worktrees/<topic>/\"`"));
	CHECK(agents.contains("opengl3, opengl3_es, opengl3_angle, vulkan, metal"));
	CHECK(agents.contains("project.iron"));
	CHECK(agents.contains(".NET 11"));
	CHECK_FALSE(agents.contains("{{"));

	const String llms = FileAccess::get_file_as_string(dir.path_join("LLMS.md"));
	CHECK(llms.contains(GODOT_VERSION_DOCS_URL "/classes/index.html"));
	CHECK(llms.contains("learn.microsoft.com/en-us/dotnet/csharp/"));
	CHECK(llms.contains("github.com/Facepunch/sbox-public"));
	CHECK_FALSE(llms.contains("threejs"));
	CHECK(llms.contains("redotengine.org"));
	CHECK(llms.contains("quickjs-ng"));
	CHECK(llms.contains("git-scm.com/docs/git-worktree"));
	CHECK(llms.contains("box2d.org"));
	CHECK(llms.contains("(https://github.com/erincatto/box3d)"));
	CHECK(llms.contains("[Panorama UI system](" GODOT_VERSION_WEBSITE "/blob/HEAD/modules/panorama/README.md)"));
	CHECK(llms.contains(GODOT_VERSION_WEBSITE));
	CHECK(llms.contains("GDScript do not apply"));
	CHECK_FALSE(llms.contains("{{"));

	CHECK(FileAccess::get_file_as_string(dir.path_join("CLAUDE.md")) == "@AGENTS.md\n");
	CHECK(FileAccess::get_file_as_string(dir.path_join(".gitignore")) == IronProjectScaffold::gitignore_text(false));
	CHECK(FileAccess::get_file_as_string(dir.path_join(".gitignore")).contains(".iron/"));
	CHECK(FileAccess::get_file_as_string(dir.path_join(".gitattributes")) == IronProjectScaffold::gitattributes_text());
	for (const String secret : { ".env\n", "*.pem\n", "*.key\n" }) {
		CHECK_MESSAGE(IronProjectScaffold::gitignore_text(false).contains("\n" + secret), secret);
	}
	CHECK(IronProjectScaffold::gitignore_text(true).contains("NuGet.Config"));
	CHECK(IronProjectScaffold::gitignore_text(true).contains("obj/"));
	CHECK_FALSE(IronProjectScaffold::gitignore_text(false).contains("obj/"));
}

TEST_CASE("[ProjectScaffold] Never overwrites an existing file") {
	const String dir = fresh_dir("keep");
	DirAccess::make_dir_recursive_absolute(dir);
	for (const String f : { "AGENTS.md", ".gitignore" }) {
		Ref<FileAccess> file = FileAccess::open(dir.path_join(f), FileAccess::WRITE);
		REQUIRE(file.is_valid());
		file->store_string("mine");
	}
	IronProjectScaffold::Options options;
	options.git_init = false;
	IronProjectScaffold::Result r = IronProjectScaffold::apply(dir, options);
	CHECK(FileAccess::get_file_as_string(dir.path_join("AGENTS.md")) == "mine");
	CHECK(FileAccess::get_file_as_string(dir.path_join(".gitignore")) == "mine");
	CHECK(r.skipped_existing.has(dir.path_join("AGENTS.md")));
	CHECK(r.skipped_existing.has(dir.path_join(".gitignore")));
	CHECK(r.created.size() == 3);
	CHECK(r.agent_files.size() == 3);
	// Running it again changes nothing.
	IronProjectScaffold::Result again = IronProjectScaffold::apply(dir, options);
	CHECK(again.created.is_empty());
	CHECK(again.skipped_existing.size() == 5);
}

TEST_CASE("[ProjectScaffold] Initializes a git repository on main") {
	if (IronProjectScaffold::find_git().is_empty()) {
		MESSAGE("git is not installed: skipped.");
		return;
	}
	const String dir = fresh_dir("init");
	IsolatedGit isolated(dir + "-config", false);
	IronProjectScaffold::Options options;
	options.git_initial_commit = false;
	IronProjectScaffold::Result r = IronProjectScaffold::apply(dir, options);
	CHECK(r.git_available);
	CHECK(r.git_initialized);
	CHECK_FALSE(r.git_committed);
	CHECK_FALSE(r.git_existing_repo);
	CHECK(DirAccess::exists(dir.path_join(".git")));
	CHECK(git_output(dir, { "symbolic-ref", "HEAD" }) == "refs/heads/main");

	IronProjectScaffold::Result again = IronProjectScaffold::apply(dir, options);
	CHECK(again.git_existing_repo);
	CHECK_FALSE(again.git_initialized);

	// A custom branch, and an invalid one that falls back to main.
	const String other = fresh_dir("branch");
	options.git_branch = "trunk";
	IronProjectScaffold::apply(other, options);
	CHECK(git_output(other, { "symbolic-ref", "HEAD" }) == "refs/heads/trunk");
	const String invalid = fresh_dir("badbranch");
	options.git_branch = "bad branch..name";
	IronProjectScaffold::Result bad = IronProjectScaffold::apply(invalid, options);
	CHECK(git_output(invalid, { "symbolic-ref", "HEAD" }) == "refs/heads/main");
	CHECK_FALSE(bad.warnings.is_empty());
}

TEST_CASE("[ProjectScaffold] Succeeds with a warning when git is missing") {
	GitOverride no_git("-");
	CHECK(IronProjectScaffold::find_git().is_empty());
	const String dir = fresh_dir("nogit");
	IronProjectScaffold::Result r = IronProjectScaffold::apply(dir, IronProjectScaffold::Options());
	CHECK_FALSE(r.git_available);
	CHECK_FALSE(r.git_initialized);
	CHECK_FALSE(r.git_committed);
	CHECK_FALSE(r.warnings.is_empty());
	CHECK(FileAccess::exists(dir.path_join("AGENTS.md")));
	CHECK(FileAccess::exists(dir.path_join(".gitignore")));
	CHECK_FALSE(DirAccess::exists(dir.path_join(".git")));
}

TEST_CASE("[ProjectScaffold] Makes the initial commit with a co-author when an identity exists") {
	if (IronProjectScaffold::find_git().is_empty()) {
		MESSAGE("git is not installed: skipped.");
		return;
	}
	const String dir = fresh_dir("commit");
	IsolatedGit isolated(dir + "-config", true);
	IronProjectScaffold::Options options;
	options.co_author = "Test Model 1 <noreply@example.invalid>";
	IronProjectScaffold::Result r = IronProjectScaffold::apply(dir, options);
	CHECK(r.git_initialized);
	CHECK(r.git_committed);
	CHECK(git_output(dir, { "rev-list", "--count", "HEAD" }) == "1");
	const String message = git_output(dir, { "log", "-1", "--format=%B" });
	CHECK(message.contains("Initial commit"));
	CHECK(message.contains("Co-authored-by: Test Model 1 <noreply@example.invalid>"));
	CHECK(git_output(dir, { "status", "--porcelain" }).is_empty());
	CHECK(git_output(dir, { "ls-files" }).contains("AGENTS.md"));

	// A worktree on a repository with a commit branches from it, as AGENTS.md describes.
	const String worktree = dir + "-worktrees/topic";
	CHECK(git_output(dir, { "worktree", "add", worktree, "-b", "topic" }).contains("topic"));
	CHECK(FileAccess::exists(worktree.path_join("AGENTS.md")));

	// An existing repository is left alone: no second commit.
	IronProjectScaffold::Result again = IronProjectScaffold::apply(dir, options);
	CHECK(again.git_existing_repo);
	CHECK_FALSE(again.git_committed);
	CHECK(git_output(dir, { "rev-list", "--count", "HEAD" }) == "1");
}

TEST_CASE("[ProjectScaffold] AGENTS.md of a project inside a repository puts the worktree at the repository root") {
	if (IronProjectScaffold::find_git().is_empty()) {
		MESSAGE("git is not installed: skipped.");
		return;
	}
	const String repo = fresh_dir("nested").path_join("big repo");
	IsolatedGit isolated(repo + "-config", true);
	DirAccess::make_dir_recursive_absolute(repo.path_join("games/iron"));
	git_run(repo, { "init", "-q", "-b", "main" });
	const String dir = repo.path_join("games/iron");

	IronProjectScaffold::Options options;
	options.git_init = false; // No repository of its own: the project belongs to the one above it.
	options.co_author = "Test Model 1 <noreply@example.invalid>";
	IronProjectScaffold::Result r = IronProjectScaffold::apply(dir, options);
	CHECK_FALSE(r.git_initialized);
	CHECK_FALSE(DirAccess::exists(dir.path_join(".git")));

	const String agents = FileAccess::get_file_as_string(dir.path_join("AGENTS.md"));
	// The worktree is a checkout of the whole repository, next to the repository root; the project is inside it.
	CHECK(agents.contains("git worktree add \"../../../big repo-worktrees/<topic>\" -b <topic>"));
	CHECK(agents.contains("iron --project \"../../../big repo-worktrees/<topic>/games/iron\" <command>"));
	CHECK(agents.contains("git worktree remove \"../../../big repo-worktrees/<topic>\""));
	CHECK(agents.contains("cp NuGet.Config \"../../../big repo-worktrees/<topic>/games/iron/\""));
	CHECK_FALSE(agents.contains("../iron-worktrees"));
	CHECK_FALSE(agents.contains("{{"));

	// The commands work as written (from the project folder, quotes removed): the project is where AGENTS.md says.
	{
		Ref<FileAccess> f = FileAccess::open(repo.path_join("README.md"), FileAccess::WRITE);
		f->store_string("repo\n");
	}
	git_run(repo, { "add", "-A" });
	git_run(repo, { "commit", "-q", "-m", "init" });
	const String worktree = repo.path_join("../big repo-worktrees/topic").simplify_path();
	git_run(dir, { "worktree", "add", String("../../../big repo-worktrees/topic"), "-b", "topic" });
	CHECK(FileAccess::exists(worktree.path_join("games/iron/AGENTS.md")));
}

TEST_CASE("[ProjectScaffold] A project that gets its own repository keeps the sibling worktree paths") {
	if (IronProjectScaffold::find_git().is_empty()) {
		MESSAGE("git is not installed: skipped.");
		return;
	}
	const String repo = fresh_dir("own-in-repo").path_join("outer");
	IsolatedGit isolated(repo + "-config", true);
	DirAccess::make_dir_recursive_absolute(repo.path_join("inner"));
	git_run(repo, { "init", "-q", "-b", "main" });
	IronProjectScaffold::Options options; // git_init: the project is its own repository.
	IronProjectScaffold::Result r = IronProjectScaffold::apply(repo.path_join("inner"), options);
	CHECK(r.git_initialized);
	const String agents = FileAccess::get_file_as_string(repo.path_join("inner/AGENTS.md"));
	CHECK(agents.contains("git worktree add \"../inner-worktrees/<topic>\" -b <topic>"));
}

TEST_CASE("[ProjectScaffold] Warns and keeps the files staged when no git identity is configured") {
	if (IronProjectScaffold::find_git().is_empty()) {
		MESSAGE("git is not installed: skipped.");
		return;
	}
	const String dir = fresh_dir("noidentity");
	IsolatedGit isolated(dir + "-config", false);
	IronProjectScaffold::Result r = IronProjectScaffold::apply(dir, IronProjectScaffold::Options());
	CHECK(r.git_initialized);
	CHECK_FALSE(r.git_committed);
	CHECK_FALSE(r.warnings.is_empty());
	CHECK(FileAccess::exists(dir.path_join("AGENTS.md")));
}

// The text between "git worktree add " and " -b <topic>": one shell word, or several words glued together.
static String worktree_word(const String &p_agents) {
	const String start = "git worktree add ";
	const int from = p_agents.find(start) + start.length();
	return p_agents.substr(from, p_agents.find(" -b <topic>", from) - from);
}

TEST_CASE("[ProjectScaffold] Quotes every path that contains the directory name") {
	// "New Game Project" is the default name in the project manager.
	IronProjectScaffold::Options options;
	options.directory_name = "New Game Project";
	const String agents = IronProjectScaffold::agents_md(options);
	CHECK(agents.contains("git worktree add \"../New Game Project-worktrees/<topic>\" -b <topic>"));
	CHECK(agents.contains("iron --project \"../New Game Project-worktrees/<topic>\" <command>"));
	CHECK(agents.contains("git worktree remove \"../New Game Project-worktrees/<topic>\""));
	CHECK(agents.contains("cp NuGet.Config \"../New Game Project-worktrees/<topic>/\""));
	CHECK_FALSE(agents.contains("../New Game Project-worktrees/<topic> "));
	CHECK_FALSE(agents.contains("{{"));

	// Without a directory name the project name (spaces replaced) is used.
	IronProjectScaffold::Options named;
	named.project_name = "My Game";
	CHECK(IronProjectScaffold::agents_md(named).contains("git worktree add \"../My-Game-worktrees/<topic>\""));

	// A name that looks like a placeholder is not expanded a second time.
	IronProjectScaffold::Options tricky;
	tricky.project_name = "{{dir}} {{website}}";
	tricky.directory_name = "game";
	const String tricky_agents = IronProjectScaffold::agents_md(tricky);
	CHECK(tricky_agents.contains("# Agent instructions for {{dir}} {{website}}"));
	CHECK(tricky_agents.contains("git worktree add \"../game-worktrees/<topic>\""));
}

TEST_CASE("[ProjectScaffold] Escapes characters that would break a double-quoted shell word") {
	IronProjectScaffold::Options options;
	options.directory_name = "a b$c`d\\e\"f!g";
	const String agents = IronProjectScaffold::agents_md(options);
	const String word = worktree_word(agents);
	CHECK(word == "\"../a b\\$c\\`d\\\\e\\\"f\"'!'\"g-worktrees/<topic>\"");
	CHECK(agents.contains("iron --project " + word + " <command>"));
	CHECK(agents.contains("git worktree remove " + word));
	CHECK(agents.contains("cp NuGet.Config \"../a b\\$c\\`d\\\\e\\\"f\"'!'\"g-worktrees/<topic>/\""));

#ifndef WINDOWS_ENABLED
	// A real shell reads the word back as the literal path.
	const String script = fresh_dir("shellword") + ".sh";
	{
		Ref<FileAccess> f = FileAccess::open(script, FileAccess::WRITE);
		REQUIRE(f.is_valid());
		f->store_string("printf %s " + word + "\n");
	}
	List<String> args;
	args.push_back(script);
	String out;
	int exit_code = -1;
	if (OS::get_singleton()->execute("/bin/sh", args, &out, &exit_code, true) == OK) {
		CHECK(exit_code == 0);
		CHECK(out == "../a b$c`d\\e\"f!g-worktrees/<topic>");
	}
#endif
}

TEST_CASE("[ProjectScaffold] Directory and file names with shell characters are passed to git literally") {
	if (IronProjectScaffold::find_git().is_empty()) {
		MESSAGE("git is not installed: skipped.");
		return;
	}
	const String parent = fresh_dir("shell");
#ifdef WINDOWS_ENABLED
	const String dir = parent.path_join("it's [a] game");
#else
	// (No backslash: Godot paths treat it as a separator.)
	const String dir = parent.path_join("a \"q\" $HOME `x` game");
#endif
	IsolatedGit isolated(parent + "-config", true);
	DirAccess::make_dir_recursive_absolute(dir);
	// If the shell ever expanded a name, it would create this file in the working directory.
	const String marker = "scaffold_pwned_" + itos(OS::get_singleton()->get_ticks_usec());
#ifdef WINDOWS_ENABLED
	const String odd_name = "[x] file.txt";
#else
	const String odd_name = "$(touch " + marker + ") `touch " + marker + "` \"q\" file.txt";
#endif
	for (const String &name : { odd_name, String("other.txt") }) {
		Ref<FileAccess> f = FileAccess::open(dir.path_join(name), FileAccess::WRITE);
		REQUIRE(f.is_valid());
		f->store_string("x");
	}
	IronProjectScaffold::Options options = IronProjectScaffold::project_manager_options("Shell", { dir.path_join(odd_name) });
	options.co_author = "Test \"M\" $(touch " + marker + ") <noreply@example.invalid>";
	IronProjectScaffold::Result r = IronProjectScaffold::apply(dir, options);
	CHECK(r.git_committed);
	CHECK_FALSE(FileAccess::exists(marker));
	CHECK_FALSE(FileAccess::exists(OS::get_singleton()->get_cwd().path_join(marker)));
	// The five scaffold files and the one named file; git quotes the odd name in its listing, so count the lines.
	const Vector<String> tracked = git_output(dir, { "ls-files" }).split("\n");
	CHECK(tracked.size() == 6);
	CHECK_FALSE(tracked.has("other.txt"));
	CHECK(r.untracked_count == 1);
	CHECK(r.untracked.has("other.txt"));
	CHECK(git_output(dir, { "log", "-1", "--format=%B" }).contains("Co-authored-by: Test \"M\" $(touch " + marker + ") <noreply@example.invalid>"));
}

TEST_CASE("[ProjectScaffold] The generated AGENTS.md worktree commands work for a directory with a space") {
	if (IronProjectScaffold::find_git().is_empty()) {
		MESSAGE("git is not installed: skipped.");
		return;
	}
	const String parent = fresh_dir("space");
	const String dir = parent.path_join("New Game Project");
	IsolatedGit isolated(parent + "-config", true);
	IronProjectScaffold::Options options;
	options.co_author = "Test Model 1 <noreply@example.invalid>";
	IronProjectScaffold::Result r = IronProjectScaffold::apply(dir, options);
	REQUIRE(r.git_committed);

	// The commands as written in AGENTS.md, with the quotes removed the way a shell does.
	const String worktree = parent.path_join("New Game Project-worktrees/topic");
	const String agents = FileAccess::get_file_as_string(dir.path_join("AGENTS.md"));
	CHECK(agents.contains("git worktree add \"../New Game Project-worktrees/<topic>\" -b <topic>"));
	git_run(dir, { "worktree", "add", worktree, "-b", "topic" });
	REQUIRE(FileAccess::exists(worktree.path_join("AGENTS.md")));
	{
		Ref<FileAccess> f = FileAccess::open(worktree.path_join("notes.md"), FileAccess::WRITE);
		f->store_string("notes\n");
	}
	git_run(worktree, { "add", "notes.md" });
	git_run(worktree, { "commit", "-q", "-m", "Add notes", "-m", "Co-authored-by: Test Model 1 <noreply@example.invalid>" });
	// Step 3 of AGENTS.md.
	git_run(dir, { "merge", "--no-ff", "topic", "-m", "Merge topic", "-m", "Co-authored-by: Test Model 1 <noreply@example.invalid>" });
	CHECK(FileAccess::exists(dir.path_join("notes.md")));
	CHECK(git_output(dir, { "log", "-1", "--format=%B" }).contains("Co-authored-by: Test Model 1 <noreply@example.invalid>"));
	CHECK(git_output(dir, { "log", "-1", "--format=%p" }).contains(" "));
}

TEST_CASE("[ProjectScaffold] The initial commit of a non-empty folder holds only the files that were written") {
	if (IronProjectScaffold::find_git().is_empty()) {
		MESSAGE("git is not installed: skipped.");
		return;
	}
	const String dir = fresh_dir("nonempty");
	IsolatedGit isolated(dir + "-config", true);
	DirAccess::make_dir_recursive_absolute(dir.path_join("assets"));
	const String own[] = { ".env", "secret.pem", "assets/server.key", "notes.txt", "assets/model.bin" };
	for (const String &name : own) {
		Ref<FileAccess> f = FileAccess::open(dir.path_join(name), FileAccess::WRITE);
		REQUIRE(f.is_valid());
		f->store_string("user data");
	}
	// What the project manager writes before it calls the scaffold.
	Vector<String> written;
	for (const String name : { "project.iron", "icon.svg" }) {
		Ref<FileAccess> f = FileAccess::open(dir.path_join(name), FileAccess::WRITE);
		f->store_string("x");
		written.push_back(dir.path_join(name));
	}
	IronProjectScaffold::Result r = IronProjectScaffold::apply(dir, IronProjectScaffold::project_manager_options("Mine", written));
	CHECK(r.git_committed);
	const String tracked = git_output(dir, { "ls-files" });
	for (const String name : { "project.iron", "icon.svg", "AGENTS.md", "LLMS.md", "CLAUDE.md", ".gitignore", ".gitattributes" }) {
		CHECK_MESSAGE(tracked.split("\n").has(name), name);
	}
	for (const String &name : own) {
		CHECK_MESSAGE(!tracked.split("\n").has(name), name);
	}
	// .env, *.pem and *.key are ignored; the two other files stay untracked and are reported.
	const String status = git_output(dir, { "status", "--porcelain", "-uall" });
	CHECK(status.split("\n").has("?? notes.txt"));
	CHECK(status.split("\n").has("?? assets/model.bin"));
	CHECK_FALSE(status.contains(".env"));
	CHECK_FALSE(status.contains(".pem"));
	CHECK_FALSE(status.contains(".key"));
	CHECK(r.untracked_count == 2);
	CHECK(r.untracked.has("notes.txt"));
	CHECK(r.git_message.contains("2 other files that were already in the folder were left untracked"));
	CHECK_FALSE(r.warnings.is_empty());
	Dictionary git = r.to_dictionary()["git"];
	CHECK(int(git["untracked_count"]) == 2);
	CHECK(Array(git["untracked"]).size() == 2);
}

TEST_CASE("[ProjectScaffold] Files of an own .gitignore are respected and an unignored secret is never committed") {
	if (IronProjectScaffold::find_git().is_empty()) {
		MESSAGE("git is not installed: skipped.");
		return;
	}
	const String dir = fresh_dir("ownignore");
	IsolatedGit isolated(dir + "-config", true);
	DirAccess::make_dir_recursive_absolute(dir);
	for (const String name : { ".gitignore", ".env", "project.iron" }) {
		Ref<FileAccess> f = FileAccess::open(dir.path_join(name), FileAccess::WRITE);
		f->store_string(name == ".gitignore" ? "mine\n" : "x");
	}
	// The caller wrote project.iron; .gitignore and .env were there before.
	IronProjectScaffold::Result r = IronProjectScaffold::apply(dir, IronProjectScaffold::project_manager_options("Mine", { dir.path_join("project.iron") }));
	CHECK(r.git_committed);
	const Vector<String> tracked = git_output(dir, { "ls-files" }).split("\n");
	CHECK(tracked.has("project.iron"));
	CHECK(tracked.has("AGENTS.md"));
	CHECK_FALSE(tracked.has(".env"));
	CHECK_FALSE(tracked.has(".gitignore"));
	CHECK(r.skipped_existing.has(dir.path_join(".gitignore")));
	CHECK(r.untracked.has(".env"));
	CHECK(FileAccess::get_file_as_string(dir.path_join(".gitignore")) == "mine\n");
}

TEST_CASE("[ProjectScaffold] An installed template is committed so that git worktree has a base commit") {
	if (IronProjectScaffold::find_git().is_empty()) {
		MESSAGE("git is not installed: skipped.");
		return;
	}
	const String dir = fresh_dir("template");
	IsolatedGit isolated(dir + "-config", true);
	DirAccess::make_dir_recursive_absolute(dir.path_join("scenes"));
	Vector<String> extracted;
	for (const String name : { "project.iron", "scenes/main.tscn", ".gitignore" }) {
		Ref<FileAccess> f = FileAccess::open(dir.path_join(name), FileAccess::WRITE);
		f->store_string(name == ".gitignore" ? "# template\n" : "x");
		extracted.push_back(dir.path_join(name));
	}
	{
		Ref<FileAccess> f = FileAccess::open(dir.path_join("mine.txt"), FileAccess::WRITE);
		f->store_string("x");
	}
	IronProjectScaffold::Result r = IronProjectScaffold::apply(dir, IronProjectScaffold::project_manager_options("Template", extracted));
	CHECK(r.git_committed);
	const Vector<String> tracked = git_output(dir, { "ls-files" }).split("\n");
	CHECK(tracked.has("scenes/main.tscn"));
	CHECK(tracked.has(".gitignore"));
	CHECK(tracked.has("AGENTS.md"));
	CHECK_FALSE(tracked.has("mine.txt"));
	CHECK(FileAccess::get_file_as_string(dir.path_join(".gitignore")) == "# template\n");
	// HEAD exists, so the worktree branches from the commit instead of being an orphan.
	const String worktree = dir + "-worktrees/topic";
	git_run(dir, { "worktree", "add", worktree, "-b", "topic" });
	CHECK(FileAccess::exists(worktree.path_join("scenes/main.tscn")));
}

TEST_CASE("[ProjectScaffold] A folder that already is a repository is left alone and nothing is committed") {
	if (IronProjectScaffold::find_git().is_empty()) {
		MESSAGE("git is not installed: skipped.");
		return;
	}
	const String dir = fresh_dir("existing");
	IsolatedGit isolated(dir + "-config", true);
	DirAccess::make_dir_recursive_absolute(dir);
	git_run(dir, { "init", "-q", "-b", "main" });
	IronProjectScaffold::Options options = IronProjectScaffold::project_manager_options("Existing", Vector<String>());
	options.commit_existing_files = true; // Even when asked to commit everything: it is not this call's repository.
	IronProjectScaffold::Result r = IronProjectScaffold::apply(dir, options);
	CHECK(r.git_existing_repo);
	CHECK_FALSE(r.git_initialized);
	CHECK_FALSE(r.git_committed);
	CHECK(r.git_message.contains("nothing was committed"));
	CHECK(git_output(dir, { "rev-list", "--all", "--count" }) == "0");
	CHECK(git_output(dir, { "status", "--porcelain" }).contains("?? AGENTS.md"));
}

TEST_CASE("[ProjectScaffold] commit_existing_files commits everything that is not ignored") {
	if (IronProjectScaffold::find_git().is_empty()) {
		MESSAGE("git is not installed: skipped.");
		return;
	}
	const String dir = fresh_dir("commitall");
	IsolatedGit isolated(dir + "-config", true);
	DirAccess::make_dir_recursive_absolute(dir);
	for (const String name : { "notes.txt", ".env" }) {
		Ref<FileAccess> f = FileAccess::open(dir.path_join(name), FileAccess::WRITE);
		f->store_string("x");
	}
	IronProjectScaffold::Options options;
	options.commit_existing_files = true;
	IronProjectScaffold::Result r = IronProjectScaffold::apply(dir, options);
	CHECK(r.git_committed);
	const Vector<String> tracked = git_output(dir, { "ls-files" }).split("\n");
	CHECK(tracked.has("notes.txt"));
	CHECK(tracked.has("AGENTS.md"));
	CHECK_FALSE(tracked.has(".env")); // The generated .gitignore keeps it out.
	CHECK(r.untracked_count == 0);

	// Without it, the default commits only what this call wrote.
	const String other = fresh_dir("commitdefault");
	DirAccess::make_dir_recursive_absolute(other);
	{
		Ref<FileAccess> f = FileAccess::open(other.path_join("notes.txt"), FileAccess::WRITE);
		f->store_string("x");
	}
	IronProjectScaffold::Result d = IronProjectScaffold::apply(other, IronProjectScaffold::Options());
	CHECK(d.git_committed);
	CHECK_FALSE(git_output(other, { "ls-files" }).split("\n").has("notes.txt"));
	CHECK(d.untracked_count == 1);
}

TEST_CASE("[ProjectScaffold] commit_existing_files leaves out secrets that the own .gitignore does not ignore") {
	if (IronProjectScaffold::find_git().is_empty()) {
		MESSAGE("git is not installed: skipped.");
		return;
	}
	const String dir = fresh_dir("commitsecrets");
	IsolatedGit isolated(dir + "-config", true);
	DirAccess::make_dir_recursive_absolute(dir.path_join("keys"));
	for (const String name : { ".gitignore", ".env", "code.cs", "keys/server.pem", "keys/server.key" }) {
		Ref<FileAccess> f = FileAccess::open(dir.path_join(name), FileAccess::WRITE);
		f->store_string(name == ".gitignore" ? "mine\n" : "x");
	}
	IronProjectScaffold::Options options;
	options.commit_existing_files = true;
	IronProjectScaffold::Result r = IronProjectScaffold::apply(dir, options);
	CHECK(r.git_committed);
	const Vector<String> tracked = git_output(dir, { "ls-files" }).split("\n");
	CHECK(tracked.has("code.cs"));
	CHECK(tracked.has(".gitignore"));
	CHECK(tracked.has("AGENTS.md"));
	CHECK_FALSE(tracked.has(".env"));
	CHECK_FALSE(tracked.has("keys/server.pem"));
	CHECK_FALSE(tracked.has("keys/server.key"));
	CHECK(r.untracked_count == 3);
	CHECK(r.untracked.has(".env"));
	CHECK_FALSE(r.warnings.is_empty());
}

TEST_CASE("[ProjectScaffold] The message is singular for one left-out file and a ! in the name is quoted the same everywhere") {
	if (IronProjectScaffold::find_git().is_empty()) {
		MESSAGE("git is not installed: skipped.");
		return;
	}
	const String dir = fresh_dir("singular");
	IsolatedGit isolated(dir + "-config", true);
	DirAccess::make_dir_recursive_absolute(dir);
	{
		Ref<FileAccess> f = FileAccess::open(dir.path_join("notes.txt"), FileAccess::WRITE);
		f->store_string("x");
	}
	IronProjectScaffold::Result r = IronProjectScaffold::apply(dir, IronProjectScaffold::Options());
	CHECK(r.git_message.contains("The 1 other file that was already in the folder was left untracked"));
	CHECK_FALSE(r.git_message.contains("1 other files"));
	CHECK(IronProjectScaffold::escape_double_quoted("a !x $b") == "a \"'!'\"x \\$b");
}

TEST_CASE("[ProjectScaffold] The project manager options hold the written files and the name") {
	Vector<String> written = { "/p/project.iron", "/p/icon.svg" };
	IronProjectScaffold::Options options = IronProjectScaffold::project_manager_options("  New Game Project ", written);
	CHECK(options.project_name == "New Game Project");
	CHECK(options.written_files == written);
	CHECK(options.agent_files);
	CHECK(options.vcs_metadata);
	CHECK(options.git_init);
	CHECK(options.git_initial_commit);
	CHECK_FALSE(options.commit_existing_files);
}

TEST_CASE("[ProjectScaffold] Scripting entry point takes a dictionary and returns one") {
	const String dir = fresh_dir("script");
	Dictionary options;
	options["project_name"] = "Scripted";
	options["git_init"] = false;
	Dictionary result = IronProjectScaffold::IronProjectScaffold::apply_to_directory(dir, options);
	CHECK(Array(result["created"]).size() == 5);
	CHECK(Array(result["agent_files"]).size() == 3);
	CHECK_FALSE(bool(Dictionary(result["git"])["initialized"]));
	CHECK(FileAccess::get_file_as_string(dir.path_join("AGENTS.md")).contains("Scripted"));
}

} // namespace TestProjectScaffold
#endif
