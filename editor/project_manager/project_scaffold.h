/**************************************************************************/
/* project_scaffold.h                                                     */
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

#pragma once

#include "core/object/ref_counted.h"
#include "core/string/ustring.h"
#include "core/templates/vector.h"
#include "core/variant/dictionary.h"

// Files every new Iron project gets: AGENTS.md, LLMS.md, CLAUDE.md (a one-line "@AGENTS.md"), .gitignore and
// .gitattributes, plus a git repository. Shared by the project manager, `iron project create|scaffold`, ZIP installs
// and scripting (the IronProjectScaffold class). Existing files are never overwritten. Git is run with an argument
// vector (OS::execute() passes each argument to the process unchanged), never pushes, never adds a remote and never changes
// the user's git configuration.
namespace IronProjectScaffold {

struct Options {
	String project_name; // Used in the text. Default: the directory name.
	String directory_name; // Used for the worktree paths in AGENTS.md. apply() sets it from the directory.
	// Set by apply() when the project is a subdirectory of an enclosing git repository (and gets no repository of its
	// own): the repository root's directory name and the project's path relative to that root ("iron", "games/iron").
	// A git worktree is a checkout of the whole repository, so AGENTS.md puts the project at that path inside it.
	String repository_name;
	String repository_subpath;
	bool csharp = false; // The project has a .csproj: also ignore the machine specific NuGet.Config.
	bool agent_files = true; // AGENTS.md, LLMS.md, CLAUDE.md.
	bool vcs_metadata = true; // .gitignore, .gitattributes.
	bool git_init = true; // `git init` when the directory has no .git yet.
	bool git_initial_commit = true; // Commit after a `git init` done by this call (needs a git identity).
	// What the initial commit contains. By default only the files this call wrote plus written_files: the files the
	// caller itself wrote into the directory (absolute, or relative to it). Anything else that was in the folder stays
	// untracked, so secrets such as .env are never committed by accident. commit_existing_files adds everything git
	// does not ignore, for a caller that was explicitly asked to commit the whole folder.
	Vector<String> written_files;
	bool commit_existing_files = false;
	String git_branch = "main";
	String co_author; // Optional "Name <email>", added as a Co-authored-by trailer to the initial commit.

	static Options from_dictionary(const Dictionary &p_options);
};

struct Result {
	Vector<String> created; // Absolute paths written by this call.
	Vector<String> skipped_existing; // Absolute paths that already existed and were left alone.
	Vector<String> agent_files; // Absolute paths of the agent files present after the call.
	Vector<String> warnings; // Never fatal: missing git, no identity, signing failure, ...
	bool git_available = false;
	bool git_initialized = false; // `git init` ran in this call.
	bool git_existing_repo = false; // The directory already had a .git (directory or worktree file).
	bool git_committed = false;
	int untracked_count = 0; // Files of the folder that the initial commit left out on purpose (not ignored, not committed).
	Vector<String> untracked; // The first few of them, relative to the directory.
	String git_executable;
	String git_branch;
	String git_message; // Human readable one-line status.

	Dictionary to_dictionary() const;
};

// The options the project manager passes after it wrote the project files of a new project or the files of an installed
// template (p_written_files): the initial commit holds exactly those files and what the scaffold adds, never the other
// files that were already in the folder.
Options project_manager_options(const String &p_project_name, const Vector<String> &p_written_files);

// The single entry point. Creates the directory if needed; failures are reported in Result::warnings.
Result apply(const String &p_dir, const Options &p_options);

// The text of a double-quoted shell word: $, `, \ and " are escaped, "!" is single-quoted (history expansion). Used by
// AGENTS.md and by the next_steps of the CLI, so both quote a directory name the same way.
String escape_double_quoted(const String &p_text);

String agents_md(const Options &p_options);
String llms_md(const Options &p_options);
String claude_md();
String gitignore_text(bool p_csharp);
String gitattributes_text();

// Path of a working git, or an empty string. Tests can force "not installed" with set_git_override("-") or a
// specific executable with its path; an empty override restores the PATH search.
String find_git();
void set_git_override(const String &p_override);

// Scripting and MCP (engine_api) access: IronProjectScaffold.apply(dir, options) -> Dictionary.
class IronProjectScaffold : public RefCounted {
	GDCLASS(IronProjectScaffold, RefCounted);

protected:
	static void _bind_methods();

public:
	static Dictionary apply_to_directory(const String &p_dir, const Dictionary &p_options);
};

} // namespace IronProjectScaffold
