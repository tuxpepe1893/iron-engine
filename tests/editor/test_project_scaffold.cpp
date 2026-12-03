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

static String git_output(const String &p_dir, const Vector<String> &p_args) {
	List<String> args;
	args.push_back("-C");
	args.push_back(p_dir);
	for (const String &a : p_args) {
		args.push_back(a);
	}
	String out;
	int exit_code = -1;
	OS::get_singleton()->execute(IronProjectScaffold::find_git(), args, &out, &exit_code, true);
	return out.strip_edges();
}

TEST_CASE("[ProjectScaffold] Writes the agent files and the git metadata files into an empty directory") {
	const String dir = fresh_dir("files");
	IronProjectScaffold::Options options;
	options.project_name = "My Game";
	options.git_init = false;
	IronProjectScaffold::Result r = IronProjectScaffold::apply(dir, options);

	for (const String &f : { "AGENTS.md", "LLMS.md", "CLAUDE.md", ".gitignore", ".gitattributes" }) {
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
	CHECK(agents.contains("git worktree add ../" + dir.get_file() + "-worktrees/<topic> -b <topic>"));
	CHECK(agents.contains("git merge --no-ff <topic>"));
	CHECK(agents.contains("git worktree remove"));
	CHECK(agents.contains("git rev-parse HEAD"));
	CHECK(agents.contains("iron test project"));
	CHECK_FALSE(agents.contains("`iron test`"));
	CHECK(agents.contains("--trailer 'Co-authored-by: <Model Name> <noreply@vendor>'"));
	CHECK(agents.contains("git rebase <base> --exec"));
	CHECK(agents.contains("copy it from the main checkout: `cd <main checkout> && cp NuGet.Config ../" + dir.get_file() + "-worktrees/<topic>/`"));
	CHECK(agents.contains("opengl3, opengl3_es, opengl3_angle, vulkan, metal"));
	CHECK(agents.contains("project.iron"));
	CHECK(agents.contains(".NET 11"));
	CHECK_FALSE(agents.contains("{{"));

	const String llms = FileAccess::get_file_as_string(dir.path_join("LLMS.md"));
	CHECK(llms.contains(GODOT_VERSION_DOCS_URL "/classes/index.html"));
	CHECK(llms.contains("learn.microsoft.com/en-us/dotnet/csharp/"));
	CHECK(llms.contains("threejs.org/llms.txt"));
	CHECK(llms.contains("redotengine.org"));
	CHECK(llms.contains("quickjs-ng"));
	CHECK(llms.contains("git-scm.com/docs/git-worktree"));
	CHECK(llms.contains("box2d.org"));
	CHECK(llms.contains(GODOT_VERSION_WEBSITE));
	CHECK(llms.contains("GDScript do not apply"));
	CHECK_FALSE(llms.contains("{{"));

	CHECK(FileAccess::get_file_as_string(dir.path_join("CLAUDE.md")) == "@AGENTS.md\n");
	CHECK(FileAccess::get_file_as_string(dir.path_join(".gitignore")) == IronProjectScaffold::gitignore_text(false));
	CHECK(FileAccess::get_file_as_string(dir.path_join(".gitignore")).contains(".iron/"));
	CHECK(FileAccess::get_file_as_string(dir.path_join(".gitattributes")) == IronProjectScaffold::gitattributes_text());
	CHECK(IronProjectScaffold::gitignore_text(true).contains("NuGet.Config"));
	CHECK(IronProjectScaffold::gitignore_text(true).contains("obj/"));
	CHECK_FALSE(IronProjectScaffold::gitignore_text(false).contains("obj/"));
}

TEST_CASE("[ProjectScaffold] Never overwrites an existing file") {
	const String dir = fresh_dir("keep");
	DirAccess::make_dir_recursive_absolute(dir);
	for (const String &f : { "AGENTS.md", ".gitignore" }) {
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
