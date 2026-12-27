#!/usr/bin/env python3
"""Exercise every Iron CLI command group against a built engine through the `iron` launcher.

Creates a temporary C# project and checks the JSON envelope, exit codes, project/scene/resource editing, class
reference, engine API, C# build + exec round trip, shell and batch sessions, run/test/import/export and the Panorama
UI commands against the real Panorama module (or, with --allow-missing-panorama, their clean "unavailable" answer
when the module is not compiled in). Every engine launch is silent
(--headless or --background, --audio-driver Dummy).

    misc/iron/test_iron_cli.py --engine bin/iron.macos.editor.dev.arm64.mono [--tests-binary bin/iron.macos.editor.dev.arm64]
"""

import argparse
import json
import os
import re
import selectors
import shutil
import struct
import subprocess
import sys
import tempfile
import time
import traceback
import zipfile
import zlib
from pathlib import Path
from xml.sax.saxutils import escape

from engine_defaults import default_engine

ROOT = Path(__file__).resolve().parents[2]
LAUNCHER = ROOT / "misc/iron/cli/iron"

EXIT = {
    "ok": 0,
    "error": 1,
    "usage": 2,
    "not_found": 3,
    "no_project": 4,
    "unavailable": 5,
    "child_failed": 6,
    "timeout": 7,
}


class Runner:
    def __init__(self, engine, env, verbose):
        self.engine = engine
        self.env = env
        self.verbose = verbose
        self.xvfb = linux_virtual_display(env)
        self.passed = []
        self.failed = []
        self.skipped = []
        self.last_pipe_inodes = set()

    # ------------------------------------------------------------------ invocation

    def iron(self, *args, cwd=None, stdin=None, expect="ok", timeout=600, display=False):
        """Runs `iron <args>` through the launcher and returns the envelope. `expect` is an error code, or "ok".

        `display=True` is for commands that render: on Linux without a display they run under xvfb-run when it exists.
        """
        started = time.monotonic()
        # Like subprocess.run, but remembers which pipes the child's stdout and stderr are (see assert_pipes_not_inherited).
        with subprocess.Popen(
            [*(self.xvfb if display else []), str(LAUNCHER), *[str(a) for a in args]],
            cwd=cwd,
            env=self.env,
            stdin=subprocess.PIPE if stdin is not None else None,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
        ) as process:
            self.last_pipe_inodes = {os.fstat(process.stdout.fileno()).st_ino, os.fstat(process.stderr.fileno()).st_ino}
            try:
                out, err = process.communicate(stdin, timeout=timeout)
            except subprocess.TimeoutExpired:
                process.kill()
                raise
        proc = subprocess.CompletedProcess(process.args, process.returncode, out, err)
        lines = [line for line in proc.stdout.splitlines() if line.strip()]
        if self.verbose:
            print(f"  $ iron {' '.join(map(str, args))}  ({time.monotonic() - started:.1f}s, exit {proc.returncode})")
        assert lines, f"iron {args}: no stdout (exit {proc.returncode})\nstderr:\n{proc.stderr[-2000:]}"
        # No command may leak engine objects at exit (#218: `api` and `scene` leaked their MCPTools instance).
        for marker in ("leaked at exit", "not have been freed"):
            assert marker not in proc.stderr, f"iron {args}: stderr reports a leak:\n{proc.stderr[-2000:]}"
        # stdout carries envelopes only: every line must be JSON.
        envelopes = [json.loads(line) for line in lines]
        env = envelopes[-1]
        for key in ("ok", "command", "result", "error"):
            assert key in env, f"envelope lacks {key}: {env}"
        if expect == "ok":
            assert env["ok"] is True and env["error"] is None, f"iron {args} failed: {json.dumps(env)[:1500]}"
            assert proc.returncode == 0, f"iron {args}: ok envelope but exit {proc.returncode}"
        else:
            assert env["ok"] is False, f"iron {args} should fail with {expect}: {json.dumps(env)[:800]}"
            assert env["error"]["code"] == expect, f"iron {args}: expected {expect}, got {env['error']}"
            assert proc.returncode == env["error"]["exit_code"], (
                f"exit {proc.returncode} != envelope {env['error']['exit_code']}"
            )
        env["_envelopes"] = envelopes
        return env

    def step(self, name, fn):
        started = time.monotonic()
        try:
            fn()
        except SkipStep as skip:
            self.skipped.append((name, str(skip)))
            print(f"SKIP {name}: {skip}")
            return
        except Exception as error:  # noqa: BLE001 - report every failure and keep going
            self.failed.append((name, error))
            print(f"FAIL {name}: {error!r}")
            if self.verbose:
                traceback.print_exc()
            return
        self.passed.append(name)
        print(f"PASS {name} ({time.monotonic() - started:.1f}s)")


class SkipStep(Exception):
    pass


def assert_ints(data, *keys):
    """Every key holds a JSON integer: `3`, which Python reads as int, not `3.0`, which it reads as float."""
    for key in keys:
        assert type(data[key]) is int, f"{key} should be an integer, got {data[key]!r} in {data}"


def assert_pipes_not_inherited(pid, inodes, what, exec_marker="--mcp-bridge"):
    """Linux: no descriptor of process `pid` may be one of the pipes with these inodes.

    A child that keeps the stdout pipe of the iron CLI or the MCP server open makes a client that reads that pipe to
    EOF wait until the child exits (#220). Between fork and exec the child still holds every descriptor of its parent,
    so this first waits until the command line of `pid` contains `exec_marker`, i.e. until the engine has been exec'ed.
    """
    fd_dir = Path(f"/proc/{pid}/fd")
    deadline = time.monotonic() + 20
    while time.monotonic() < deadline:
        try:
            if exec_marker in Path(f"/proc/{pid}/cmdline").read_text(errors="replace"):
                break
        except OSError:
            pass
        time.sleep(0.05)
    else:
        raise AssertionError(f"{what} (pid {pid}) never exec'ed a command line containing {exec_marker}")
    checked = 0
    for entry in fd_dir.iterdir():
        try:
            inode = os.stat(entry).st_ino
        except OSError:
            continue  # closed while listing, or a socket/anon inode that cannot be stat'ed
        checked += 1
        assert inode not in inodes, f"{what} (pid {pid}) inherited the caller's stdout pipe as fd {entry.name}"
    assert checked > 0, f"{what} (pid {pid}) has no readable descriptors"


def linux_virtual_display(env):
    """The xvfb-run command prefix for commands that render, or [] when the machine has a display or xvfb-run is absent."""
    if not sys.platform.startswith("linux") or env.get("DISPLAY") or env.get("WAYLAND_DISPLAY"):
        return []
    xvfb_run = shutil.which("xvfb-run")
    return [xvfb_run, "-a", "-s", "-screen 0 1280x720x24"] if xvfb_run else []


def has_display(env):
    """True when rendering can work: a display exists (or this is not Linux), or xvfb-run can provide one."""
    return not sys.platform.startswith("linux") or bool(
        env.get("DISPLAY") or env.get("WAYLAND_DISPLAY") or linux_virtual_display(env)
    )


def engine_has_doctests(engine):
    """True when `engine` is a tests=yes build: a non-tests build answers `--test` with 'compiled without support'."""
    probe = subprocess.run(
        [str(engine), "--headless", "--audio-driver", "Dummy", "--test", "--test-case=*NoSuchTestCase*"],
        cwd=ROOT,
        capture_output=True,
        text=True,
        timeout=300,
    )
    return "compiled without support for unit tests" not in probe.stdout + probe.stderr


TOOLS_CS = """using Godot;

public partial class Tools : Node
{
    [Export] public int Count { get; set; } = 3;

    public static int Add(int a, int b) => a + b;

    public static string Greet(string name) => $"VERSION_A {name}";

    public string Describe() => $"{Name} inside_tree={IsInsideTree()} count={Count}";

    public Godot.Collections.Dictionary Info(int x) =>
        new Godot.Collections.Dictionary { { "x", x }, { "v", new Vector3(1, 2, 3) } };
}
"""

TEST_RUNNER_CS = """using Godot;

public partial class TestRunner : Node
{
    public override void _Ready()
    {
        GD.Print("PASS adds_numbers");
        GD.Print("FAIL broken_thing: expected 2, got 3");
        GD.Print("1/2 tests passed");
        GetTree().Quit(1);
    }
}
"""

BROKEN_CS = """public class Broken
{
    void F()
    {
        int unused;
        string s = 5;
    }
}
"""

FLOW_MAIN_CS = """using Godot;

public partial class Main : Node3D
{
    public override void _Ready()
    {
        GD.Print("FLOW_MARKER_%s");
        GetTree().Quit();
    }
}
"""

FLOW_MAIN_TSCN = """[gd_scene load_steps=2 format=3]

[ext_resource type="Script" path="res://Main.cs" id="1"]

[node name="Main" type="Node3D"]
script = ExtResource("1")
"""

CO_AUTHOR = "Co-authored-by: Test Model 1 <noreply@example.invalid>"

EXPORT_PRESETS = """[preset.0]

name="macOS"
platform="macOS"
runnable=true
export_filter="all_resources"
include_filter=""
exclude_filter=""
export_path=""

[preset.0.options]

binary_format/architecture="universal"
"""


def read_png(path):
    """Decodes an 8-bit, non-interlaced RGB(A) PNG; returns (width, height, pixel(x, y) -> tuple)."""
    data = Path(path).read_bytes()
    assert data[:8] == b"\x89PNG\r\n\x1a\n", f"{path} is not a PNG"
    pos, idat, header = 8, b"", None
    while pos < len(data):
        length = struct.unpack(">I", data[pos : pos + 4])[0]
        kind, body = data[pos + 4 : pos + 8], data[pos + 8 : pos + 8 + length]
        if kind == b"IHDR":
            header = struct.unpack(">IIBBBBB", body)
        elif kind == b"IDAT":
            idat += body
        pos += 12 + length
    width, height, depth, color, _, _, interlace = header
    assert depth == 8 and color in (2, 6) and interlace == 0, f"unsupported PNG layout {header}"
    channels = 4 if color == 6 else 3
    stride = width * channels
    raw = zlib.decompress(idat)
    rows, previous = [], bytearray(stride)
    for y in range(height):
        kind = raw[y * (stride + 1)]
        row = bytearray(raw[y * (stride + 1) + 1 : (y + 1) * (stride + 1)])
        for i in range(stride):
            left = row[i - channels] if i >= channels else 0
            up = previous[i]
            corner = previous[i - channels] if i >= channels else 0
            if kind == 1:
                row[i] = (row[i] + left) & 0xFF
            elif kind == 2:
                row[i] = (row[i] + up) & 0xFF
            elif kind == 3:
                row[i] = (row[i] + (left + up) // 2) & 0xFF
            elif kind == 4:
                p = left + up - corner
                pa, pb, pc = abs(p - left), abs(p - up), abs(p - corner)
                row[i] = (row[i] + (left if pa <= pb and pa <= pc else up if pb <= pc else corner)) & 0xFF
        rows.append(row)
        previous = row
    return width, height, lambda x, y: tuple(rows[y][x * channels : (x + 1) * channels])


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument(
        "--engine",
        type=Path,
        default=default_engine(),
        help="Engine binary with the iron_cli module (C# build for exec; default: $IRON_ENGINE, else the newest bin/ build, else the installed app).",
    )
    parser.add_argument("--tests-binary", type=Path, help="A tests=yes build for `iron test engine` (optional).")
    parser.add_argument(
        "--nuget-packages",
        type=Path,
        help="Private NUGET_PACKAGES directory (default: $NUGET_PACKAGES, else a temporary one).",
    )
    parser.add_argument("--keep", action="store_true", help="Keep the temporary project.")
    parser.add_argument(
        "--allow-missing-panorama",
        action="store_true",
        help="Accept a build without the Panorama module (the ui step then only checks the 'unavailable' answers).",
    )
    parser.add_argument("--verbose", action="store_true")
    args = parser.parse_args()

    engine = args.engine.resolve()
    if not engine.is_file():
        parser.error(f"engine not found: {engine}")
    workdir = Path(tempfile.mkdtemp(prefix="iron-cli-test-"))
    env = dict(os.environ)
    env["IRON_ENGINE"] = str(engine)
    env["NUGET_PACKAGES"] = str(
        args.nuget_packages.resolve() if args.nuget_packages else Path(env.get("NUGET_PACKAGES") or workdir / "nuget")
    )
    env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
    env["DOTNET_NOLOGO"] = "1"
    # A throwaway git identity without commit signing, so `project create` can make its initial commit and the user's
    # (or CI's) global git configuration cannot interfere.
    gitconfig = workdir / "gitconfig"
    gitconfig.write_text(
        "[user]\n\tname = Iron CLI Test\n\temail = iron-cli-test@example.invalid\n[commit]\n\tgpgsign = false\n"
    )
    env["GIT_CONFIG_GLOBAL"] = str(gitconfig)
    env["GIT_CONFIG_NOSYSTEM"] = "1"
    env.pop("IRON_CO_AUTHOR", None)
    r = Runner(engine, env, args.verbose)
    project = workdir / "game"
    state = {}

    print(f"engine: {engine}\nproject: {project}")

    # ------------------------------------------------------------------ contract

    def contract():
        version = r.iron("version", cwd=workdir)["result"]
        assert version["name"] and version["version"], version
        state["csharp"] = version["csharp"]
        schema = r.iron("help", "--json", cwd=workdir)["result"]
        names = {c["name"] for c in schema["commands"]}
        for required in ("project create", "scene tree", "build", "exec", "ui render", "shell", "batch", "mcp"):
            assert required in names, required
        assert set(schema["exit_codes"]) >= {str(i) for i in range(9)}, schema["exit_codes"]
        for command in schema["commands"]:
            assert command["summary"] and command["examples"], command["name"]
        text = subprocess.run(
            [str(LAUNCHER), "help", "scene", "tree"], env=env, capture_output=True, text=True, cwd=workdir
        )
        assert text.returncode == 0 and text.stdout.startswith("iron scene tree"), text.stdout[:200]
        overview = subprocess.run(
            [str(LAUNCHER), "--text", "help"], env=env, capture_output=True, text=True, cwd=workdir
        )
        assert "project create" in overview.stdout, overview.stdout[:300]
        r.iron("frobnicate", cwd=workdir, expect="unknown_command")
        r.iron("scene", cwd=workdir, expect="usage")
        r.iron("scene", "tree", "--bogus", cwd=workdir, expect="usage")
        r.iron("project", "info", cwd=workdir, expect="no_project")
        r.iron("class", "info", "NoSuchClass", cwd=workdir, expect="not_found")
        doctor = r.iron("doctor", cwd=workdir)["result"]
        assert {c["name"] for c in doctor["checks"]} >= {"display", "dotnet", "panorama", "export_templates"}, doctor

    r.step("contract: version, help --json, text help, usage/not_found/no_project errors, doctor", contract)

    # ------------------------------------------------------------------ project

    def git(directory, *git_args):
        proc = subprocess.run(["git", "-C", str(directory), *git_args], env=env, capture_output=True, text=True)
        assert proc.returncode == 0, f"git {git_args}: {proc.stderr}"
        return proc.stdout.strip()

    def check_new_project(created, directory, dirname):
        """AGENTS.md, LLMS.md, CLAUDE.md, .gitignore, .gitattributes and a git repository with one commit."""
        agents = (directory / "AGENTS.md").read_text()
        llms = (directory / "LLMS.md").read_text()
        assert len(created["agent_files"]) == 3, created
        assert {Path(f).name for f in created["agent_files"]} == {"AGENTS.md", "LLMS.md", "CLAUDE.md"}, created
        assert (directory / "CLAUDE.md").read_text().strip() == "@AGENTS.md"
        for rule in (
            "LLMS.md",
            "iron help --json",
            "iron class info",
            "iron doctor",
            "Co-authored-by: <Model Name> <noreply@vendor>",
            f'git worktree add "../{dirname}-worktrees/<topic>" -b <topic>',
            'git merge --no-ff <topic> -m "Merge <topic>" -m "Co-authored-by: <Model Name> <noreply@vendor>"',
            "git worktree remove",
            "git rev-parse HEAD",
            "iron mcp",
        ):
            assert rule in agents, (rule, agents)
        for link in (
            "docs.godotengine.org",
            "learn.microsoft.com/en-us/dotnet",
            "Facepunch/sbox-public",
            "redotengine.org",
            "quickjs-ng",
            "git-scm.com/docs/git-worktree",
        ):
            assert link in llms, (link, llms)
        # Every `iron <command>` the agent files name is a real command of this engine (not, say, a bare `iron test`).
        commands = {c["name"] for c in r.iron("help", "--json", cwd=workdir)["result"]["commands"]}
        named = 0
        for text in (agents, llms):
            for span in re.findall(r"`(iron [^`]*)`", text):
                tokens, words, i = span.split()[1:], [], 0
                while i < len(tokens):
                    if tokens[i] == "--project":
                        i += 2
                        continue
                    if tokens[i].startswith(("-", "<", ".")):
                        break
                    words.append(tokens[i])
                    i += 1
                if words:
                    named += 1
                    assert any(" ".join(words[:n]) in commands for n in range(len(words), 0, -1)), (
                        f"unknown command in {span!r}"
                    )
        assert named >= 8, named
        assert "`iron test`" not in agents and "rebase -i`" in agents and "--exec" in agents
        assert ".iron/" in (directory / ".gitignore").read_text()
        assert "eol=lf" in (directory / ".gitattributes").read_text()
        if not shutil.which("git"):
            assert created["git"]["available"] is False and created["warnings"], created
            return
        assert created["git"]["initialized"] and created["git"]["committed"] and created["git"]["branch"] == "main", (
            created["git"]
        )
        assert (directory / ".git").exists()
        assert git(directory, "rev-list", "--count", "HEAD") == "1"
        assert git(directory, "symbolic-ref", "HEAD") == "refs/heads/main"
        assert "AGENTS.md" in git(directory, "ls-files")

    def scaffold_group():
        # --no-git (CI): files are written, no repository.
        plain = workdir / "plain"
        created = r.iron("project", "create", plain, "--no-git", "--no-main-scene", cwd=workdir)["result"]
        assert (plain / "AGENTS.md").is_file() and (plain / "LLMS.md").is_file() and not (plain / ".git").exists(), (
            created
        )
        assert created["git"]["initialized"] is False and not created["git"]["committed"], created["git"]
        # Never overwrites: --force over an existing project keeps the user's files.
        (plain / "AGENTS.md").write_text("mine\n")
        again = r.iron("project", "create", plain, "--force", "--no-git", "--no-main-scene", cwd=workdir)["result"]
        assert (plain / "AGENTS.md").read_text() == "mine\n", again
        assert not any(f.endswith("AGENTS.md") for f in again["files"]), again
        # `project scaffold` retrofits what is missing and runs git init.
        for name in ("AGENTS.md", "LLMS.md", "CLAUDE.md", ".gitignore", ".gitattributes"):
            (plain / name).unlink()
        (plain / "AGENTS.md").write_text("kept\n")
        scaffolded = r.iron("project", "scaffold", plain, "--git-commit", cwd=workdir)["result"]
        assert (plain / "AGENTS.md").read_text() == "kept\n", scaffolded
        assert {Path(f).name for f in scaffolded["created"]} == {
            "LLMS.md",
            "CLAUDE.md",
            ".gitignore",
            ".gitattributes",
        }, scaffolded
        assert [Path(f).name for f in scaffolded["skipped_existing"]] == ["AGENTS.md"], scaffolded
        if shutil.which("git"):
            assert scaffolded["git"]["initialized"] and scaffolded["git"]["committed"], scaffolded["git"]
            assert git(plain, "rev-list", "--count", "HEAD") == "1"
            repeat = r.iron("project", "scaffold", plain, cwd=workdir)["result"]
            assert repeat["created"] == [] and repeat["git"]["existing_repo"] and not repeat["git"]["initialized"], (
                repeat
            )
        # Without --git-commit the retrofit initializes the repository but commits nothing.
        retro = workdir / "retro"
        r.iron("project", "create", retro, "--no-git", "--no-main-scene", cwd=workdir)
        (retro / "AGENTS.md").unlink()
        uncommitted = r.iron("project", "scaffold", retro, cwd=workdir)["result"]
        assert uncommitted["git"]["initialized"] and not uncommitted["git"]["committed"], uncommitted["git"]
        r.iron("project", "scaffold", workdir / "no_such_project", cwd=workdir, expect="no_project")
        # Without an argument it scaffolds the current project.
        current = r.iron("project", "scaffold", cwd=plain)["result"]
        assert Path(current["path"]).resolve() == plain.resolve(), current
        if not shutil.which("git"):
            return
        # Initial commit trailer from --co-author and from $IRON_CO_AUTHOR; --no-git-commit leaves the files untracked.
        flagged = workdir / "flagged"
        r.iron(
            "project",
            "create",
            flagged,
            "--no-main-scene",
            "--co-author",
            "Test Model 1 <noreply@example.invalid>",
            cwd=workdir,
        )
        assert "Co-authored-by: Test Model 1 <noreply@example.invalid>" in git(flagged, "log", "-1", "--format=%B")
        r.env["IRON_CO_AUTHOR"] = "Env Model 2 <noreply@example.invalid>"
        try:
            from_env = workdir / "from_env"
            r.iron("project", "create", from_env, "--no-main-scene", cwd=workdir)
        finally:
            del r.env["IRON_CO_AUTHOR"]
        assert "Co-authored-by: Env Model 2 <noreply@example.invalid>" in git(from_env, "log", "-1", "--format=%B")
        staged = workdir / "staged"
        info = r.iron("project", "create", staged, "--no-main-scene", "--no-git-commit", cwd=workdir)["result"]
        assert info["git"]["initialized"] and not info["git"]["committed"], info["git"]
        assert git(staged, "ls-files") == "" and (staged / "AGENTS.md").is_file()  # nothing staged, nothing committed
        # The documented worktree workflow works on a fresh project: worktree, commit with trailer, merge, remove.
        worktree = workdir / "flagged-worktrees" / "feature"
        git(flagged, "worktree", "add", str(worktree), "-b", "feature")
        assert (worktree / "AGENTS.md").is_file()
        (worktree / "notes.md").write_text("feature\n")
        git(worktree, "add", "notes.md")
        git(worktree, "commit", "-q", "-m", "Add notes", "-m", "Co-authored-by: Test Model 1 <noreply@example.invalid>")
        git(
            flagged,
            "merge",
            "--no-ff",
            "feature",
            "-m",
            "Merge feature",
            "-m",
            "Co-authored-by: Test Model 1 <noreply@example.invalid>",
        )
        assert "Co-authored-by: Test Model 1" in git(flagged, "log", "-1", "--format=%B")
        assert (flagged / "notes.md").is_file()
        git(flagged, "worktree", "remove", str(worktree))
        git(flagged, "branch", "-d", "feature")

    r.step(
        "project: AGENTS.md, LLMS.md, git init, --no-git, never overwrite, scaffold retrofit, worktree flow",
        scaffold_group,
    )

    def scaffold_nonempty():
        """A folder that already holds files: the initial commit has only what `project create` wrote (issue #228)."""
        if not shutil.which("git"):
            raise SkipStep("git not found")
        folder = workdir / "New Game Project"  # the Project Manager default name: a space in the path
        folder.mkdir()
        (folder / ".env").write_text("TOKEN=secret\n")
        (folder / "server.pem").write_text("key\n")
        (folder / "notes.txt").write_text("mine\n")
        created = r.iron("project", "create", folder, "--no-main-scene", "--force", cwd=workdir)["result"]
        assert created["git"]["committed"], created["git"]
        tracked = git(folder, "ls-files").split("\n")
        assert "project.iron" in tracked and "AGENTS.md" in tracked and ".gitignore" in tracked, tracked
        assert ".env" not in tracked and "server.pem" not in tracked and "notes.txt" not in tracked, tracked
        assert git(folder, "status", "--porcelain") == "?? notes.txt"  # .env and *.pem are ignored
        assert created["git"]["untracked"] == ["notes.txt"] and created["git"]["untracked_count"] == 1, created["git"]
        assert "left untracked" in created["git"]["message"] and created["warnings"], created
        quoted = f'iron --project "{folder}" import'  # quoted: the path has a space
        assert quoted in created["next_steps"], created["next_steps"]
        agents = (folder / "AGENTS.md").read_text()
        assert 'git worktree add "../New Game Project-worktrees/<topic>" -b <topic>' in agents
        # The documented first step works with the quoted path.
        worktree = workdir / "New Game Project-worktrees" / "topic"
        git(folder, "worktree", "add", str(worktree), "-b", "topic")
        assert (worktree / "AGENTS.md").is_file()
        # An existing repository is left alone: the new files stay untracked and nothing is committed.
        repo = workdir / "own_repo"
        repo.mkdir()
        git(repo, "init", "-q", "-b", "main")
        r.iron("project", "create", repo, "--no-main-scene", cwd=workdir)
        assert git(repo, "rev-list", "--all", "--count") == "0"
        assert "AGENTS.md" in git(repo, "status", "--porcelain")

    r.step("project: create in a non-empty folder commits only its own files, path with a space", scaffold_nonempty)

    def project_group():
        created = r.iron("project", "create", project, "--name", "CLI Test", "--csharp", cwd=workdir)["result"]
        assert created["csharp"] and (project / "project.iron").is_file() and (project / "CLITest.csproj").is_file(), (
            created
        )
        check_new_project(created, project, "game")
        # Resolve Godot.NET.Sdk and GodotSharp from the engine under test, not from the user-level NuGet sources (which
        # may point at an installed engine with different packages or be broken, NU1301): the generated NuGet.Config
        # must clear the inherited sources and keep the local engine feed and nuget.org (GitHub issue #210).
        feed = engine.parent / "GodotSharp/Tools/nupkgs"
        if feed.is_dir():
            nuget_config = (project / "NuGet.Config").read_text()
            mapping = nuget_config.split('<packageSource key="IronEngine">')[1].split("</packageSource>")[0]
            for package in ("Godot.NET.Sdk", "GodotSharp", "GodotSharpEditor", "Godot.SourceGenerators"):
                assert f'pattern="{package}"' in mapping, nuget_config
            sources = nuget_config.split("<packageSources>")[1]
            assert sources.lstrip().startswith("<clear />"), nuget_config
            assert (
                escape(str(feed), {'"': "&quot;"}) in nuget_config
                and "https://api.nuget.org/v3/index.json" in nuget_config
            ), nuget_config
        r.iron("project", "create", project, cwd=workdir, expect="already_exists")
        info = r.iron("project", "info", cwd=project)["result"]
        assert info["name"] == "CLI Test" and info["main_scene"] == "res://main.tscn", info
        info = r.iron("--project", project, "project", "info", cwd=workdir)["result"]
        assert info["csharp"]["enabled"], info
        r.iron("project", "settings", "set", "application/config/version", '"1.2.3"', cwd=project)
        got = r.iron("project", "settings", "get", "application/config/version", cwd=project)["result"]
        assert got["value"] == "1.2.3", got
        r.iron("project", "settings", "set", "custom/spawn", "Vector3(1, 2, 3)", cwd=project)
        got = r.iron("project", "settings", "get", "custom/spawn", cwd=project)["result"]
        assert got["value"] == {"$type": "Vector3", "arguments": [1.0, 2.0, 3.0]}, got
        listed = r.iron("project", "settings", "list", "--prefix", "custom/", cwd=project)["result"]
        assert [s["name"] for s in listed["settings"]] == ["custom/spawn"], listed
        r.iron("project", "settings", "unset", "custom/spawn", cwd=project)
        r.iron("project", "settings", "get", "custom/spawn", cwd=project, expect="not_found")
        assert "1.2.3" in (project / "project.iron").read_text()
        # Input actions need real InputEvent objects, which `project settings set` cannot build.
        added = r.iron(
            "project",
            "input",
            "add",
            "jump",
            "--key",
            "Space",
            "--mouse-button",
            "left",
            "--deadzone",
            "0.4",
            cwd=project,
        )["result"]
        assert added["events"] == ["key:Space", "mouse:left"] and not added["replaced"], added
        saved = (project / "project.iron").read_text()
        assert "Object(InputEventKey" in saved and "Object(InputEventMouseButton" in saved, saved
        replaced = r.iron("project", "input", "add", "jump", "--key", "W", cwd=project)["result"]
        assert replaced["replaced"], replaced
        r.iron("project", "input", "add", "jump", "--key", "NoSuchKey", cwd=project, expect="invalid_value")
        r.iron("project", "input", "add", "jump", cwd=project, expect="usage")
        r.iron("project", "settings", "unset", "input/jump", cwd=project)

    r.step("project: create, info, settings get/set/list/unset, input add", project_group)

    # ------------------------------------------------------------------ scenes and resources

    def scenes():
        if not project.exists():
            raise SkipStep("no project")
        r.iron("scene", "new", "res://levels/level.tscn", "--root-type", "Node3D", cwd=project)
        r.iron("scene", "add-node", "res://levels/level.tscn", "CharacterBody3D", "--name", "Player", cwd=project)
        r.iron(
            "scene",
            "add-node",
            "res://levels/level.tscn",
            "MeshInstance3D",
            "--name",
            "Mesh",
            "--parent",
            "Player",
            "--props",
            '{"mesh": {"$type": "BoxMesh", "properties": {"size": "Vector3(2, 1, 1)"}}}',
            cwd=project,
        )
        r.iron("scene", "set", "res://levels/level.tscn", "Player", '{"position": "Vector3(1, 2, 3)"}', cwd=project)
        r.iron("node", "set", "res://levels/level.tscn", "Player/Mesh", "visible", "false", cwd=project)
        position = r.iron("node", "get", "res://levels/level.tscn", "Player", "position", cwd=project)["result"]
        assert position["value"] == {"$type": "Vector3", "arguments": [1.0, 2.0, 3.0]}, position
        tree = r.iron("scene", "tree", "res://levels/level.tscn", cwd=project)["result"]
        player = tree["root"]["children"][0]
        assert player["name"] == "Player" and player["children"][0]["type"] == "MeshInstance3D", tree
        node = r.iron("scene", "get", "res://levels/level.tscn", "Player", cwd=project)["result"]
        assert node["type"] == "CharacterBody3D", node
        r.iron("scene", "instance", "res://main.tscn", "res://levels/level.tscn", "--name", "Level", cwd=project)
        main = r.iron("scene", "tree", "res://main.tscn", cwd=project)["result"]
        assert main["root"]["children"][0]["instance"] == "res://levels/level.tscn", main
        r.iron("scene", "save", "res://levels/level.tscn", "--as", "res://levels/copy.tscn", cwd=project)
        r.iron("scene", "remove-node", "res://levels/copy.tscn", "Player/Mesh", cwd=project)
        scenes_found = {s["path"] for s in r.iron("scene", "list", cwd=project)["result"]["scenes"]}
        assert {"res://main.tscn", "res://levels/level.tscn", "res://levels/copy.tscn"} <= scenes_found, scenes_found
        r.iron("scene", "get", "res://levels/level.tscn", "Nope", cwd=project, expect="not_found")
        r.iron("scene", "add-node", "res://levels/level.tscn", "NotAClass", cwd=project, expect="not_found")
        text = (project / "levels/level.tscn").read_text()
        assert 'type="BoxMesh"' in text and "size = Vector3(2, 1, 1)" in text and "visible = false" in text, text

        r.iron(
            "resource",
            "create",
            "res://materials/red.tres",
            "StandardMaterial3D",
            "--props",
            '{"albedo_color": "Color(1, 0, 0, 1)"}',
            cwd=project,
        )
        r.iron("resource", "set", "res://materials/red.tres", "metallic", "0.5", cwd=project)
        info = r.iron("resource", "info", "res://materials/red.tres", cwd=project)["result"]
        values = {p["name"]: p["value"] for p in info["properties"]}
        assert values["metallic"] == 0.5 and values["albedo_color"]["arguments"] == [1.0, 0.0, 0.0, 1.0], info
        listed = {
            x["path"] for x in r.iron("resource", "list", "--type", "Material", cwd=project)["result"]["resources"]
        }
        assert "res://materials/red.tres" in listed, listed

    r.step(
        "scene/node/resource: new, add-node, set, get, tree, instance, save, remove-node, list, inline resources",
        scenes,
    )

    def groups():
        if not project.exists():
            raise SkipStep("no project")
        scene = "res://levels/groups.tscn"
        r.iron("scene", "new", scene, "--root-type", "Node3D", cwd=project)
        # `groups` is an array of persistent group names (#230), written with add-node ...
        added = r.iron(
            "scene",
            "add-node",
            scene,
            "Node3D",
            "--name",
            "Enemy",
            "--props",
            '{"groups": ["enemies", "damageable"]}',
            cwd=project,
        )["result"]
        assert sorted(added["node"]["groups"]) == ["damageable", "enemies"], added
        text = (project / "levels/groups.tscn").read_text()
        assert 'groups=["' in text and '"enemies"' in text and '"damageable"' in text, text

        # ... and `scene tree`, `scene get` and `node get` report them.
        def enemy_node():
            return r.iron("scene", "tree", scene, cwd=project)["result"]["root"]["children"][0]

        assert sorted(enemy_node()["groups"]) == ["damageable", "enemies"], enemy_node()
        assert sorted(r.iron("scene", "get", scene, "Enemy", cwd=project)["result"]["groups"]) == [
            "damageable",
            "enemies",
        ]
        assert sorted(r.iron("node", "get", scene, "Enemy", "groups", cwd=project)["result"]["value"]) == [
            "damageable",
            "enemies",
        ]
        # Setting replaces: the node ends up in exactly the listed groups.
        changed = r.iron("scene", "set", scene, "Enemy", '{"groups": ["bosses"]}', cwd=project)["result"]
        assert changed["properties"]["groups"] == ["bosses"], changed
        assert enemy_node()["groups"] == ["bosses"], enemy_node()
        done = r.iron("node", "set", scene, "Enemy", "groups", '["a", "b"]', cwd=project)["result"]
        assert done["previous"] == ["bosses"] and sorted(done["value"]) == ["a", "b"], done
        assert sorted(enemy_node()["groups"]) == ["a", "b"], enemy_node()
        r.iron("node", "set", scene, "Enemy", "groups", "[]", cwd=project)
        assert "groups" not in enemy_node(), enemy_node()
        assert "groups=" not in (project / "levels/groups.tscn").read_text()
        # `metadata/groups` is not a group: refused with a pointer to `groups`, and nothing is written.
        for refused in (
            r.iron("node", "set", scene, "Enemy", "metadata/groups", '["x"]', cwd=project, expect="invalid_value"),
            r.iron("scene", "set", scene, "Enemy", '{"metadata/groups": ["x"]}', cwd=project, expect="invalid_value"),
            r.iron(
                "scene",
                "add-node",
                scene,
                "Node3D",
                "--props",
                '{"metadata/groups": ["x"]}',
                cwd=project,
                expect="invalid_value",
            ),
        ):
            assert "'groups'" in refused["error"]["message"], refused
        r.iron("node", "set", scene, "Enemy", "groups", '"enemies"', cwd=project, expect="invalid_value")
        r.iron("node", "set", scene, "Enemy", "groups", "[1, 2]", cwd=project, expect="invalid_value")
        assert "metadata" not in (project / "levels/groups.tscn").read_text()
        assert len(r.iron("scene", "tree", scene, cwd=project)["result"]["root"]["children"]) == 1

    r.step("scene groups: add-node/scene set/node set groups, replace, scene tree, metadata/groups refused", groups)

    def reparent():
        # #235: a node cannot be moved under itself or its own child; the refusal leaves the file as it was.
        if not project.exists():
            raise SkipStep("no project")
        scene = "res://levels/reparent.tscn"
        path = project / "levels/reparent.tscn"
        r.iron("scene", "new", scene, "--root-type", "Node3D", cwd=project)
        r.iron("scene", "add-node", scene, "Node3D", "--name", "A", cwd=project)
        r.iron("scene", "add-node", scene, "Node3D", "--name", "B", "--parent", "A", cwd=project)
        r.iron("scene", "add-node", scene, "Node3D", "--name", "C", "--parent", "A/B", cwd=project)
        r.iron("scene", "add-node", scene, "Node3D", "--name", "Other", cwd=project)
        before = path.read_text()
        assert 'parent="A/B"' in before, before
        for node, new_parent in (("A", "A/B"), ("A", "A/B/C"), ("A", "A"), ("A/B", "A/B/C")):
            refused = r.iron("scene", "reparent", scene, node, new_parent, cwd=project, expect="invalid_value")
            assert "subtree" in refused["error"]["message"], refused
            assert path.read_text() == before, (node, new_parent, path.read_text())
        # A move outside the subtree keeps the moved node's children.
        r.iron("scene", "reparent", scene, "A", "Other", cwd=project)
        text = path.read_text()
        for line in (
            'name="A" type="Node3D" parent="Other"',
            'name="B" type="Node3D" parent="Other/A"',
            'name="C" type="Node3D" parent="Other/A/B"',
        ):
            assert line in text, (line, text)

    r.step("scene reparent: refuses a new parent inside the moved node's subtree, keeps the file", reparent)

    # ------------------------------------------------------------------ class reference and engine API

    def reflection():
        bodies = r.iron("class", "list", "--inherits", "PhysicsBody3D", cwd=workdir)["result"]["classes"]
        assert "CharacterBody3D" in bodies, bodies
        info = r.iron("class", "info", "CharacterBody3D", cwd=workdir)["result"]
        assert any(m["name"] == "move_and_slide" for m in info["methods"]), info["methods"][:3]
        doc = r.iron("doc", "Node3D.position", cwd=workdir)
        assert doc["result"]["matches"][0]["kind"] == "property", doc
        assert "logs" not in doc, doc.get("logs")
        has_action = r.iron("doc", "InputMap.has_action", cwd=workdir)["result"]
        if has_action.get("descriptions_available"):
            description = has_action["matches"][0]["description"]
            assert description and description == description.strip(), repr(description)
        # `class list` pages like `resource list` and the MCP classes action.
        page = r.iron("class", "list", "--limit", "3", "--offset", "1", cwd=workdir)["result"]
        everything = r.iron("class", "list", cwd=workdir)["result"]["classes"]
        assert page["classes"] == everything[1:4] and page["truncated"] and page["next_offset"] == 4, page
        assert page["count"] == len(everything) and page["offset"] == 1, page
        last = r.iron("class", "list", "--offset", str(len(everything) - 1), cwd=workdir)["result"]
        assert last["classes"] == everything[-1:] and not last["truncated"] and "next_offset" not in last, last
        # Class reference text has the XML indentation removed, as in the editor help (#221).
        ready = r.iron("doc", "Node._ready", cwd=workdir)["result"]
        if ready.get("descriptions_available"):
            description = ready["matches"][0]["description"]
            assert "\n" in description and "\n\t" not in description, repr(description)
        assert r.iron("api", "call", "OS", "get_name", cwd=workdir)["result"] in (
            "macOS",
            "Linux",
            "Windows",
            "FreeBSD",
        )
        assert r.iron("api", "get", "Engine", "physics_ticks_per_second", cwd=workdir)["result"] == 60
        r.iron("api", "call", "OS", "no_such_method", cwd=workdir, expect="not_found")
        singletons = r.iron("api", "singletons", cwd=workdir)["result"]
        assert "Engine" in singletons, singletons
        # Errors carry the engine_api error code, not a guess from the message.
        r.iron("api", "call", "NoSuchTarget", "x", cwd=workdir, expect="not_found")
        r.iron("api", "get", "node:/root/Nope", "name", cwd=workdir, expect="not_found")
        # The engine's refusals keep their code (`denied`, not `failed`): engine-owned objects cannot be freed.
        denied = r.iron("api", "call", "OS", "free", cwd=workdir, expect="denied")
        assert "engine-owned" in denied["error"]["message"], denied
        assert {"denied", "limit"} <= set(r.iron("help", "--json", cwd=workdir)["result"]["error_codes"])
        # One-shot stepping, scene tree introspection and the (absent) game context.
        # Every `iron api` call is a new engine process, so the frame counters start from zero each time.
        stepped = r.iron("api", "step", "--frames", "3", cwd=workdir)["result"]
        assert stepped["iterations"] == 3 and stepped["process_frames"] >= 3 and not stepped["quit_requested"], stepped
        tree = r.iron("api", "tree", "--depth", "1", cwd=workdir)["result"]
        assert tree["name"] == "root" and tree["class"] == "Window", tree
        # Whole numbers stay integers (#224): 3, not 3.0.
        assert_ints(stepped, "iterations", "process_frames", "physics_frames")
        assert_ints(tree, "child_count")
        assert type(r.iron("api", "get", "Engine", "physics_ticks_per_second", cwd=workdir)["result"]) is int
        found = r.iron("api", "find", "--class", "Window", cwd=workdir)["result"]
        assert found["count"] >= 1 and found["nodes"][0]["path"] == "/root", found
        r.iron(
            "api",
            "call",
            "--context",
            "game",
            "OS",
            "get_name",
            cwd=project if project.exists() else workdir,
            expect="not_found",
        )
        r.iron("api", "call", "OS", "get_name", "--context", "nowhere", cwd=workdir, expect="usage")

    r.step("class/doc/api: class list/info, doc, api call/get/singletons/step/tree/find, error codes", reflection)

    # ------------------------------------------------------------------ C# build and exec

    def csharp():
        if not state.get("csharp"):
            raise SkipStep("engine built without C# (module_mono_enabled=no)")
        if not project.exists():
            raise SkipStep("no project")
        if shutil.which("dotnet") is None and not os.environ.get("DOTNET_ROOT"):
            raise SkipStep("dotnet SDK not found")
        (project / "scripts").mkdir(exist_ok=True)
        (project / "scripts/Tools.cs").write_text(TOOLS_CS)
        # A script class that is not built yet has no base type: say that `iron build` must run first (#231).
        r.iron("scene", "new", "res://script_before_build.tscn", "--root-type", "Node3D", cwd=project)
        early = r.iron(
            "scene",
            "add-node",
            "res://script_before_build.tscn",
            "Node3D",
            "--script",
            "res://scripts/Tools.cs",
            cwd=project,
            expect="invalid_value",
        )
        assert "iron build" in early["error"]["message"] and "extends  " not in early["error"]["message"], early
        built = r.iron("build", cwd=project, timeout=900)["result"]
        assert built["assembly_exists"] and built["error_count"] == 0, built
        r.iron(
            "scene",
            "add-node",
            "res://script_before_build.tscn",
            "Node3D",
            "--script",
            "res://scripts/Tools.cs",
            cwd=project,
        )
        static = r.iron(
            "exec", "--script", "res://scripts/Tools.cs", "--method", "Add", "--args", "[2, 40]", cwd=project
        )["result"]
        assert static["return"] == 42 and static["kind"] == "static", static
        instance = r.iron("exec", "--script", "res://scripts/Tools.cs", "--method", "Describe", cwd=project)["result"]
        assert instance["kind"] == "instance" and "inside_tree=True count=3" in instance["return"], instance
        info = r.iron("exec", "--script", "res://scripts/Tools.cs", "--method", "Info", "--args", "[7]", cwd=project)[
            "result"
        ]
        assert info["return"] == {"x": 7, "v": {"$type": "Vector3", "arguments": [1.0, 2.0, 3.0]}}, info
        r.iron("exec", "--script", "res://scripts/Tools.cs", "--method", "Missing", cwd=project, expect="not_found")
        (project / "scripts/Broken.cs").write_text(BROKEN_CS)
        failed = r.iron("build", cwd=project, expect="build_failed", timeout=900)["result"]
        errors = [d for d in failed["diagnostics"] if d["severity"] == "error"]
        warnings = [d for d in failed["diagnostics"] if d["severity"] == "warning"]
        assert (
            errors
            and errors[0]["code"] == "CS0029"
            and errors[0]["file"].endswith("Broken.cs")
            and errors[0]["line"] == 6
        ), failed["diagnostics"]
        assert any(w["code"] == "CS0168" for w in warnings), warnings
        (project / "scripts/Broken.cs").unlink()

    r.step("C#: build (diagnostics as JSON), exec static/instance/return conversion", csharp)

    # ------------------------------------------------------------------ render

    def render():
        if not project.exists():
            raise SkipStep("no project")
        (project / "render_2d.tscn").write_text(
            '[gd_scene format=3]\n\n[node name="Main" type="Node2D"]\n\n[node name="Backdrop" type="ColorRect" parent="."]\n'
            'offset_right = 640.0\noffset_bottom = 360.0\ncolor = Color(0.9, 0.1, 0.1, 1)\n\n[node name="Marker" type="ColorRect" parent="."]\n'
            "offset_left = 100.0\noffset_top = 60.0\noffset_right = 300.0\noffset_bottom = 200.0\ncolor = Color(0.1, 0.9, 0.2, 1)\n"
        )
        r.iron("render", "res://nope.tscn", workdir / "x.png", cwd=project, expect="not_found")
        r.iron("render", "res://render_2d.tscn", workdir / "x.png", "--size", "0x0", cwd=project, expect="usage")
        png = workdir / "render_2d.png"
        if not has_display(env):
            failed = r.iron("render", "res://render_2d.tscn", png, cwd=project, expect="unavailable")
            assert "display" in failed["error"]["message"].lower(), failed
            raise SkipStep("no DISPLAY or WAYLAND_DISPLAY and no xvfb-run: checked the clean 'unavailable' answer only")
        done = r.iron(
            "render", "res://render_2d.tscn", png, "--size", "320x180", cwd=project, timeout=300, display=True
        )["result"]
        assert done["size"]["arguments"] == [320, 180] and not done["uniform"], done
        assert_ints(done, "frames")  # #224: not 2.0
        assert all(type(v) is int for v in done["size"]["arguments"]), done["size"]
        # The result says which renderer drew the picture (not only the requested driver).
        assert done["driver"] and done["backend"] and done["adapter"] and done["fell_back"] is False, done
        assert done["requested_driver"] == done["driver"], done
        forced = r.iron(
            "render",
            "res://render_2d.tscn",
            workdir / "forced.png",
            "--size",
            "64x36",
            "--rendering-driver",
            "opengl3",
            cwd=project,
            timeout=300,
            display=True,
        )["result"]
        assert forced["driver"] == "opengl3" and forced["requested_driver"] == "opengl3", forced
        width, height, pixel = read_png(png)
        assert (width, height) == (320, 180), (width, height)
        colors = {pixel(x, y)[:3] for x in range(0, width, 20) for y in range(0, height, 20)}
        assert len(colors) >= 2, f"the render is a single colour: {colors}"
        # 3D too: a lone mesh gets a camera and a light.
        r.iron("scene", "new", "res://render_3d.tscn", "--root-type", "Node3D", cwd=project)
        r.iron(
            "scene",
            "add-node",
            "res://render_3d.tscn",
            "MeshInstance3D",
            "--name",
            "Box",
            "--props",
            '{"mesh": {"$type": "BoxMesh", "properties": {"size": "Vector3(2, 2, 2)"}}}',
            cwd=project,
        )
        png3d = workdir / "render_3d.png"
        done3d = r.iron(
            "render",
            "res://render_3d.tscn",
            png3d,
            "--size",
            "320x180",
            "--frames",
            "8",
            cwd=project,
            timeout=300,
            display=True,
        )["result"]
        assert any("Camera3D" in w for w in done3d["warnings"]), done3d
        width, height, pixel = read_png(png3d)
        colors = {pixel(x, y)[:3] for x in range(0, width, 10) for y in range(0, height, 10)}
        assert not done3d["uniform"] and len(colors) >= 2, f"the 3D render is a single colour: {colors} {done3d}"

    r.step("render: 2D and 3D scene to PNG (non-uniform), unavailable without a display", render)

    # ------------------------------------------------------------------ script

    def script():
        if not state.get("csharp"):
            raise SkipStep("engine built without C# (module_mono_enabled=no)")
        if not project.exists():
            raise SkipStep("no project")
        if shutil.which("dotnet") is None and not os.environ.get("DOTNET_ROOT"):
            raise SkipStep("dotnet SDK not found")
        created = r.iron(
            "script",
            "new",
            "res://scripts/Hero.cs",
            "--base",
            "CharacterBody3D",
            "--template",
            "basic-movement",
            cwd=project,
        )["result"]
        assert created["class"] == "Hero" and created["template"] == "basic-movement", created
        hero = (project / "scripts/Hero.cs").read_text()
        assert "public partial class Hero : CharacterBody3D" in hero and "MoveAndSlide" in hero, hero
        original = hero
        r.iron("script", "new", "scripts/Hero", "--base", "CharacterBody3D", cwd=project, expect="already_exists")
        assert (project / "scripts/Hero.cs").read_text() == original, "an existing script must never be overwritten"
        r.iron("script", "new", "res://scripts/Ghost.cs", "--base", "NoSuchClass", cwd=project, expect="not_found")
        missing = r.iron(
            "script", "new", "res://scripts/Ghost.cs", "--template", "nope", cwd=project, expect="not_found"
        )
        assert missing["error"]["details"]["available"], missing
        r.iron("script", "new", "res://scripts/Bad Name.cs", cwd=project, expect="invalid_value")
        r.iron("script", "new", "res://scripts/Ghost.gd", cwd=project, expect="usage")
        # A res:// path must not climb out of the project (nor must scene new).
        r.iron("script", "new", "res://../Escape.cs", cwd=project, expect="usage")
        r.iron("scene", "new", "res://../Escape.tscn", cwd=project, expect="invalid_value")
        assert not (project.parent / "Escape.cs").exists() and not (project.parent / "Escape.tscn").exists(), (
            "path escaped the project"
        )
        r.iron("script", "new", "res://scripts/Probe", "--base", "Node3D", cwd=project)
        probe = project / "scripts/Probe.cs"
        text = probe.read_text()
        assert "public partial class Probe : Node3D" in text, text
        probe.write_text(text.rstrip().rstrip("}") + "\n    public int Answer() => 42;\n}\n")
        listed = r.iron("script", "list", cwd=project)["result"]
        paths = {x["path"]: x["class"] for x in listed["scripts"]}
        assert paths.get("res://scripts/Hero.cs") == "Hero" and paths.get("res://scripts/Probe.cs") == "Probe", listed
        assert "classes" in listed and listed["count"] == len(listed["classes"]), listed
        built = r.iron("build", cwd=project, timeout=900)["result"]
        assert built["assembly_exists"] and built["error_count"] == 0, built
        answer = r.iron("exec", "--script", "res://scripts/Probe.cs", "--method", "Answer", cwd=project)["result"]
        assert answer["return"] == 42, answer
        # A one-shot process starts fresh every time: there is nothing to reload.
        r.iron("script", "reload", cwd=project, expect="unavailable")

    r.step("script: new from templates (never overwrites), list, build + exec, reload is unavailable one-shot", script)

    # ------------------------------------------------------------------ C# worktree flow and NuGet cache

    def flow_environment():
        """A simulated fresh machine: empty NUGET_PACKAGES, a throwaway HOME (no user NuGet or git config), a throwaway git identity."""
        flow_env = dict(env)
        home = workdir / "flow-home"
        home.mkdir(exist_ok=True)
        flow_env.update(HOME=str(home), DOTNET_CLI_HOME=str(home), NUGET_PACKAGES=str(workdir / "flow-nuget"))
        flow_env.update(
            GIT_AUTHOR_NAME="Flow Test",
            GIT_AUTHOR_EMAIL="flow@example.invalid",
            GIT_COMMITTER_NAME="Flow Test",
            GIT_COMMITTER_EMAIL="flow@example.invalid",
        )
        return flow_env

    def csharp_flow():
        """The generated AGENTS.md worktree flow for a C# project, step by step as an agent would run it."""
        if not state.get("csharp"):
            raise SkipStep("engine built without C# (module_mono_enabled=no)")
        if shutil.which("dotnet") is None and not os.environ.get("DOTNET_ROOT"):
            raise SkipStep("dotnet SDK not found")
        if not shutil.which("git"):
            raise SkipStep("git not found")
        flow_env = flow_environment()
        root = workdir / "flow"
        root.mkdir()
        main = root / "flowgame"
        worktrees = root / "flowgame-worktrees"
        previous_env, r.env = r.env, flow_env

        def flow_git(directory, *git_args):
            proc = subprocess.run(
                ["git", "-C", str(directory), *git_args], env=flow_env, capture_output=True, text=True, timeout=120
            )
            assert proc.returncode == 0, f"git {git_args}: {proc.stderr}"
            return proc.stdout.strip()

        def run_marker(project_dir, marker):
            ran = r.iron("--project", project_dir, "run", "--headless", "--timeout", "120", cwd=root, timeout=300)[
                "result"
            ]
            assert ran["exit_code"] == 0 and f"FLOW_MARKER_{marker}" in ran["stdout"], ran

        def dotnet_build(project_dir):
            proc = subprocess.run(
                ["dotnet", "build", str(next(Path(project_dir).glob("*.sln"))), "-nologo", "-v", "q"],
                env=flow_env,
                capture_output=True,
                text=True,
                timeout=600,
            )
            return proc.returncode, proc.stdout + proc.stderr

        try:
            created = r.iron("project", "create", main, "--csharp", cwd=root)["result"]
            assert created["git"]["committed"], created["git"]
            assert (main / "NuGet.Config").is_file() and "NuGet.Config" in (main / ".gitignore").read_text()
            (main / "Main.cs").write_text(FLOW_MAIN_CS % "A")
            (main / "main.tscn").write_text(FLOW_MAIN_TSCN)
            flow_git(main, "add", "-A")
            flow_git(main, "commit", "-q", "-m", "Add Main", "-m", CO_AUTHOR)
            built = r.iron("--project", main, "build", cwd=root, timeout=900)["result"]
            assert built["assembly_exists"] and built["error_count"] == 0, built
            run_marker(main, "A")

            # 1. git worktree add ../<dir>-worktrees/<topic> -b <topic>. NuGet.Config is gitignored, so the worktree has none.
            flow_git(main, "worktree", "add", str(worktrees / "feature"), "-b", "feature")
            feature = worktrees / "feature"
            assert (feature / "AGENTS.md").is_file() and not (feature / "NuGet.Config").exists()
            (feature / "Main.cs").write_text(FLOW_MAIN_CS % "B")
            # A machine whose package cache has never seen the project: the SDK must resolve from the engine feed alone.
            shutil.rmtree(workdir / "flow-nuget", ignore_errors=True)
            # 2. Build and run the worktree through the CLI (this writes the missing NuGet.Config), then with plain dotnet.
            built = r.iron("--project", feature, "build", cwd=root, timeout=900)["result"]
            assert built["assembly_exists"] and built["error_count"] == 0, built
            assert (feature / "NuGet.Config").is_file() and any("NuGet.Config" in n for n in built.get("notes", [])), (
                built
            )
            assert flow_git(feature, "status", "--porcelain") == "M Main.cs", flow_git(feature, "status", "--porcelain")
            run_marker(feature, "B")
            code, output = dotnet_build(feature)
            assert code == 0, output

            # A second worktree: plain `dotnet build` needs the documented `cp NuGet.Config`, and an empty cache is no problem.
            flow_git(main, "worktree", "add", str(worktrees / "second"), "-b", "second")
            second = worktrees / "second"
            shutil.rmtree(workdir / "flow-nuget", ignore_errors=True)
            code, output = dotnet_build(second)
            assert code != 0 and "Godot.NET.Sdk" in output, output
            shutil.copy(main / "NuGet.Config", second / "NuGet.Config")
            code, output = dotnet_build(second)
            assert code == 0, output
            flow_git(main, "worktree", "remove", "--force", str(second))
            flow_git(main, "branch", "-D", "second")

            # 3. Commit with the trailer. A commit made without it is fixed with the documented, editor-free commands.
            flow_git(feature, "add", "Main.cs")
            flow_git(feature, "commit", "-q", "-m", "Say B", "-m", CO_AUTHOR)
            (feature / "notes.md").write_text("notes\n")
            flow_git(feature, "add", "notes.md")
            flow_git(feature, "commit", "-q", "-m", "Add notes")
            assert CO_AUTHOR not in flow_git(feature, "log", "-1", "--format=%B")
            flow_git(feature, "rebase", "main", "--exec", f"git commit --amend --no-edit --trailer '{CO_AUTHOR}'")
            for body in flow_git(feature, "log", "--format=%B%x00", "main..HEAD").split("\0"):
                assert not body.strip() or body.count(CO_AUTHOR) == 1, body
            assert flow_git(feature, "rev-list", "--count", "main..HEAD") == "2"

            # 4. Merge into the parent from its checkout, remove the worktree and branch, build the parent again.
            flow_git(main, "merge", "--no-ff", "feature", "-m", "Merge feature", "-m", CO_AUTHOR)
            assert len(flow_git(main, "log", "-1", "--format=%P").split()) == 2
            assert CO_AUTHOR in flow_git(main, "log", "-1", "--format=%B")  # the merge commit carries the trailer too
            flow_git(main, "worktree", "remove", str(feature))
            flow_git(main, "branch", "-d", "feature")
            assert (
                not feature.exists() and "feature" not in flow_git(main, "branch", "--format=%(refname:short)").split()
            )
            built = r.iron("--project", main, "build", cwd=root, timeout=900)["result"]
            assert built["assembly_exists"] and built["error_count"] == 0, built
            run_marker(main, "B")
        finally:
            r.env = previous_env

    r.step(
        "C# worktree flow: create, build, run, worktree, CLI + dotnet build, trailer, merge, remove, rebuild (fresh HOME and NuGet cache)",
        csharp_flow,
    )

    def nuget_cache():
        """Engine builds share one package version and NuGet keeps the first copy: a stale cached package must be replaced (#122)."""
        if not state.get("csharp"):
            raise SkipStep("engine built without C# (module_mono_enabled=no)")
        if shutil.which("dotnet") is None and not os.environ.get("DOTNET_ROOT"):
            raise SkipStep("dotnet SDK not found")
        feed = engine.parent / "GodotSharp" / "Tools" / "nupkgs"
        packages = sorted(feed.glob("GodotSharp.*.nupkg")) if feed.is_dir() else []
        if not packages:
            raise SkipStep(f"no GodotSharp package in {feed}")
        package = packages[0]
        stem = package.stem.lower()  # godotsharp.<version>
        cache = Path(env["NUGET_PACKAGES"])
        cached_dir = cache / "godotsharp" / stem.split(".", 1)[1]
        r.iron("build", cwd=project, timeout=900)
        cached = cached_dir / f"{stem}.nupkg"
        assert cached.is_file() and cached.read_bytes() == package.read_bytes(), cached
        # Another engine build left a different package of the same id and version in the cache.
        stale_marker = cached_dir / "STALE_MARKER"
        stale_marker.write_text("stale")
        with open(cached, "ab") as stale:
            stale.write(b"\0")
        built = r.iron("build", cwd=project, timeout=900)["result"]
        assert built["assembly_exists"] and built["error_count"] == 0, built
        assert not stale_marker.exists(), "the stale GodotSharp package stayed in the NuGet cache"
        assert cached.is_file() and cached.read_bytes() == package.read_bytes(), cached
        assert any(entry.startswith("godotsharp ") for entry in built.get("nuget_evicted", [])), built
        # Nothing else is touched, and an up-to-date cache is left alone.
        other = cache / "godot.net.sdk"
        assert other.is_dir(), list(cache.iterdir())
        again = r.iron("build", cwd=project, timeout=900)["result"]
        assert "nuget_evicted" not in again, again

    r.step("C#: a stale package of the same version in the NuGet cache is replaced by the engine's (#122)", nuget_cache)

    def nuget_foreign_feed():
        """Restore reads the project's NuGet.Config: a config naming another feed must not make every build evict and re-extract."""
        if not state.get("csharp"):
            raise SkipStep("engine built without C# (module_mono_enabled=no)")
        if shutil.which("dotnet") is None and not os.environ.get("DOTNET_ROOT"):
            raise SkipStep("dotnet SDK not found")
        feed = engine.parent / "GodotSharp" / "Tools" / "nupkgs"
        if not feed.is_dir() or not list(feed.glob("GodotSharp.*.nupkg")):
            raise SkipStep(f"no GodotSharp package in {feed}")
        # Another engine build's feed: the same packages, one of them different (an extra file inside the GodotSharp package).
        other_feed = workdir / "other-feed"
        other_feed.mkdir()
        for package in feed.glob("*.nupkg"):
            if package.name.startswith("GodotSharp.") and not package.name.startswith("GodotSharpEditor."):
                with (
                    zipfile.ZipFile(package) as source,
                    zipfile.ZipFile(other_feed / package.name, "w", zipfile.ZIP_DEFLATED) as target,
                ):
                    for item in source.infolist():
                        target.writestr(item, source.read(item.filename))
                    target.writestr("other-engine-build.txt", "another engine build\n")
            else:
                shutil.copy(package, other_feed / package.name)
        own_env = dict(env, NUGET_PACKAGES=str(workdir / "foreign-nuget"))
        previous_env, r.env = r.env, own_env
        try:
            foreign = workdir / "foreign"
            r.iron("project", "create", foreign, "--csharp", cwd=workdir)
            (foreign / "NuGet.Config").write_text(
                '<?xml version="1.0" encoding="utf-8"?>\n<configuration>\n  <packageSources>\n    <clear />\n'
                f'    <add key="OtherEngine" value="{escape(str(other_feed), {chr(34): "&quot;"})}" />\n  </packageSources>\n</configuration>\n'
            )
            first = r.iron("--project", foreign, "build", cwd=workdir, timeout=900)["result"]
            assert first["assembly_exists"] and first["error_count"] == 0, first
            assert any("does not list the engine feed" in n for n in first.get("notes", [])), first
            cached = workdir / "foreign-nuget" / "godotsharp"
            assert any(p.name == "other-engine-build.txt" for p in cached.rglob("*")), (
                "the package of the config's feed was not used"
            )
            for attempt in ("second", "third"):
                again = r.iron("--project", foreign, "build", cwd=workdir, timeout=900)["result"]
                assert again["error_count"] == 0 and "nuget_evicted" not in again, (attempt, again)

            # A project that does not ignore NuGet.Config (not made by Iron) is not given one: the engine feed is only added for restore.
            plain = workdir / "nuget-not-ignored"
            r.iron("project", "create", plain, "--csharp", "--no-nuget-config", cwd=workdir)
            ignore = plain / ".gitignore"
            ignore.write_text(
                "\n".join(line for line in ignore.read_text().splitlines() if "nuget.config" not in line.lower()) + "\n"
            )
            assert not (plain / "NuGet.Config").exists()
            # Whether Godot.NET.Sdk then resolves depends on the NuGet cache, so do not assert the build result.
            proc = subprocess.run(
                [str(LAUNCHER), "--project", str(plain), "build"],
                cwd=workdir,
                env=r.env,
                capture_output=True,
                text=True,
                timeout=900,
            )
            result = json.loads(proc.stdout.strip().splitlines()[-1])["result"]
            assert not (plain / "NuGet.Config").exists(), (
                "iron build wrote a NuGet.Config into a project that does not ignore it"
            )
            assert any("has no NuGet.Config" in n for n in result.get("notes", [])), result

            # GitHub issue #242: the project is a subdirectory of a repository whose ROOT .gitignore ignores NuGet.Config
            # and the project's own .gitignore does not list it. iron build must still write the missing file.
            monorepo = workdir / "nuget-monorepo"
            nested = monorepo / "games" / "nested"
            monorepo.mkdir()
            subprocess.run(["git", "-C", str(monorepo), "init", "-q"], env=r.env, check=True, timeout=60)
            (monorepo / ".gitignore").write_text("NuGet.Config\n")
            r.iron("project", "create", nested, "--csharp", "--no-nuget-config", "--no-git", cwd=workdir)
            own_ignore = nested / ".gitignore"
            own_ignore.write_text(
                "\n".join(line for line in own_ignore.read_text().splitlines() if "nuget.config" not in line.lower())
                + "\n"
            )
            assert not (nested / "NuGet.Config").exists()
            proc = subprocess.run(
                [str(LAUNCHER), "--project", str(nested), "build"],
                cwd=workdir,
                env=r.env,
                capture_output=True,
                text=True,
                timeout=900,
            )
            result = json.loads(proc.stdout.strip().splitlines()[-1])["result"]
            assert (nested / "NuGet.Config").is_file(), (
                "iron build did not write NuGet.Config for a project whose repository root ignores it",
                result,
            )
            assert any("The project had no NuGet.Config" in n for n in result.get("notes", [])), result
        finally:
            r.env = previous_env

    r.step(
        "C#: a NuGet.Config naming another feed than the engine's does not evict the cache on every build",
        nuget_foreign_feed,
    )

    def nuget_missing_user_source():
        """GitHub issue #210: a user-level NuGet.Config with a missing local source must not break a new C# project."""
        if not state.get("csharp"):
            raise SkipStep("engine built without C# (module_mono_enabled=no)")
        if shutil.which("dotnet") is None and not os.environ.get("DOTNET_ROOT"):
            raise SkipStep("dotnet SDK not found")
        feed = engine.parent / "GodotSharp" / "Tools" / "nupkgs"
        if not list(feed.glob("Godot.NET.Sdk.*.nupkg")):
            raise SkipStep(f"no Godot.NET.Sdk package in {feed}")
        # A fresh machine whose user-level NuGet.Config lists a local source that does not exist (an uninstalled engine).
        home = workdir / "missing-source-home"
        user_config = home / ".nuget" / "NuGet" / "NuGet.Config"
        user_config.parent.mkdir(parents=True)
        missing = workdir / "uninstalled-engine" / "nupkgs"
        user_config.write_text(
            '<?xml version="1.0" encoding="utf-8"?>\n<configuration>\n  <packageSources>\n'
            f'    <add key="UninstalledEngine" value="{escape(str(missing), {chr(34): "&quot;"})}" />\n'
            "  </packageSources>\n</configuration>\n"
        )
        own_env = dict(
            env, HOME=str(home), DOTNET_CLI_HOME=str(home), NUGET_PACKAGES=str(workdir / "missing-source-nuget")
        )
        previous_env, r.env = r.env, own_env
        try:
            fresh = workdir / "missing-source"
            r.iron("project", "create", fresh, "--csharp", cwd=workdir)
            assert (fresh / "NuGet.Config").is_file()
            built = r.iron("build", cwd=fresh, timeout=900)["result"]
            assert built["assembly_exists"] and built["error_count"] == 0, built
            # The same build without the generated config fails with NU1301, so the build above proves that the config is
            # what keeps it working. Godot.NET.Sdk stays in the package cache (the SDK is resolved from it without
            # asking any source); the other packages are restored again, which asks every listed source.
            (fresh / "NuGet.Config").unlink()
            for stale in ("obj", "bin", ".godot", ".iron"):
                shutil.rmtree(fresh / stale, ignore_errors=True)
            packages = Path(r.env["NUGET_PACKAGES"])
            assert (packages / "godot.net.sdk").is_dir(), list(packages.iterdir())
            for cached in packages.iterdir():
                if cached.name != "godot.net.sdk":
                    shutil.rmtree(cached)
            proc = subprocess.run(
                ["dotnet", "build", str(next(fresh.glob("*.csproj"))), "-nologo", "-v", "q", "-nodeReuse:false"],
                cwd=fresh,
                env=r.env,
                capture_output=True,
                text=True,
                timeout=900,
            )
            assert proc.returncode != 0 and "NU1301" in proc.stdout + proc.stderr, (
                f"expected NU1301 without NuGet.Config, got exit {proc.returncode}:\n{(proc.stdout + proc.stderr)[-1500:]}"
            )
        finally:
            r.env = previous_env

    r.step(
        "C#: a new project builds with a missing local source in the user-level NuGet.Config, and does not without the project's config (#210)",
        nuget_missing_user_source,
    )

    def nuget_config_without_feed():
        """An engine without GodotSharp/Tools/nupkgs next to it still writes a NuGet.Config that clears inherited sources (#210)."""
        if not state.get("csharp"):
            raise SkipStep("engine built without C# (module_mono_enabled=no)")
        bare = workdir / "engine-without-feed"
        bare.mkdir()
        copy = bare / engine.name
        shutil.copy2(engine, copy)
        proc = subprocess.run(
            [
                str(copy),
                "--headless",
                "--audio-driver",
                "Dummy",
                "--cli",
                "project",
                "create",
                str(workdir / "no-feed"),
                "--csharp",
                "--no-git",
            ],
            cwd=workdir,
            env=env,
            capture_output=True,
            text=True,
            timeout=300,
        )
        try:
            created = json.loads(proc.stdout.strip().splitlines()[-1])
        except (IndexError, ValueError):
            raise SkipStep(f"the engine binary does not run away from its install folder: {proc.stderr[-300:]}")
        assert created["ok"], created
        config = (workdir / "no-feed" / "NuGet.Config").read_text()
        sources = config.split("<packageSources>")[1]
        assert sources.lstrip().startswith("<clear />") and "https://api.nuget.org/v3/index.json" in sources, config
        assert 'key="IronEngine"' not in config, config
        none = workdir / "no-feed-flag"
        proc = subprocess.run(
            [
                str(copy),
                "--headless",
                "--audio-driver",
                "Dummy",
                "--cli",
                "project",
                "create",
                str(none),
                "--csharp",
                "--no-git",
                "--no-nuget-config",
            ],
            cwd=workdir,
            env=env,
            capture_output=True,
            text=True,
            timeout=300,
        )
        assert json.loads(proc.stdout.strip().splitlines()[-1])["ok"], proc.stdout
        assert not (none / "NuGet.Config").exists(), "--no-nuget-config still wrote a NuGet.Config"

    r.step(
        "C#: project create writes a NuGet.Config that clears inherited sources even without a local feed (#210)",
        nuget_config_without_feed,
    )

    # ------------------------------------------------------------------ shell and batch

    def shell():
        if not project.exists():
            raise SkipStep("no project")
        proc = subprocess.Popen(
            [str(LAUNCHER), "shell", "--hello"],
            cwd=project,
            env=env,
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL,
            text=True,
            bufsize=1,
        )
        selector = selectors.DefaultSelector()
        selector.register(proc.stdout, selectors.EVENT_READ)

        def read(timeout=300):
            assert selector.select(timeout), "shell response timed out"
            line = proc.stdout.readline()
            assert line, "shell closed stdout"
            return json.loads(line)

        def ask(request, timeout=300):
            proc.stdin.write((request if isinstance(request, str) else json.dumps(request)) + "\n")
            proc.stdin.flush()
            return read(timeout)

        try:
            hello = read()
            assert hello["event"] == "ready" and hello["project"], hello
            reply = ask({"id": 1, "command": "version"})
            assert reply["id"] == 1 and reply["ok"], reply
            reply = ask({"id": "tree", "command": "scene tree", "args": {"scene": "res://levels/level.tscn"}})
            assert reply["id"] == "tree" and reply["result"]["root"]["name"] == "Level", reply
            reply = ask({"id": 3, "argv": ["class", "info", "Nope"]})
            assert reply["id"] == 3 and reply["error"]["code"] == "not_found", reply
            reply = ask("project settings get application/config/name")
            assert reply["result"]["value"] == "CLI Test", reply
            reply = ask("{not json")
            assert reply["error"]["code"] == "invalid_request", reply
            reply = ask({"id": 6, "command": "shell"})
            assert reply["error"]["code"] == "usage", reply
            handle = ask({"id": 7, "command": "api create", "args": {"class": "Node3D"}})["result"]["$handle"]
            ask({
                "id": 8,
                "command": "api set",
                "args": {"target": handle, "property": "position", "value": "Vector3(4, 5, 6)"},
            })
            got = ask({"id": 9, "command": "api get", "args": {"target": handle, "property": "position"}})
            assert got["result"]["arguments"] == [4.0, 5.0, 6.0], got
            ask({"id": 10, "command": "api release", "args": {"handle": handle}})
            if state.get("csharp") and (project / "scripts/Tools.cs").exists():
                first = ask({
                    "id": 11,
                    "command": "exec",
                    "args": {"script": "res://scripts/Tools.cs", "method": "Greet", "args": '["a"]'},
                })
                assert first["result"]["return"] == "VERSION_A a", first
                (project / "scripts/Tools.cs").write_text(TOOLS_CS.replace("VERSION_A", "VERSION_B"))
                built = ask({"id": 12, "command": "build"}, timeout=900)
                assert built["ok"], built
                second = ask({
                    "id": 13,
                    "command": "exec",
                    "args": {"script": "res://scripts/Tools.cs", "method": "Greet", "args": '["a"]'},
                })
                assert second["result"]["return"] == "VERSION_B a", second
                assert second["result"]["mode"] == "child", (
                    second
                )  # The warm process cannot reload C#: a fresh child ran it.
            bye = ask({"id": 99, "command": "exit"})
            assert bye["id"] == 99 and bye["command"] == "exit", bye
            assert proc.wait(60) == 0
        finally:
            if proc.poll() is None:
                proc.kill()

    r.step("shell: JSON-lines REPL with ids, plain lines, errors, api handles, C# rebuild + exec", shell)

    def batch():
        if not project.exists():
            raise SkipStep("no project")
        requests = workdir / "requests.jsonl"
        requests.write_text(
            "\n".join([
                "# comments and blank lines are ignored",
                "",
                '["version"]',
                '{"id": "s", "command": "scene list"}',
                "class info NoSuchClass",
                '{"command": "project info"}',
            ])
            + "\n"
        )
        result = r.iron("batch", requests, cwd=project, expect="failed")["result"]
        assert (result["count"], result["succeeded"], result["failed"]) == (4, 3, 1), result
        assert result["responses"][1]["id"] == "s", result["responses"][1]
        stopped = r.iron("batch", requests, "--stop-on-error", cwd=project, expect="failed")["result"]
        assert stopped["count"] == 3, stopped
        piped = r.iron("batch", "-", cwd=project, stdin='["version"]\n{"command": "scene list"}\n')
        assert piped["result"]["succeeded"] == 2, piped
        streamed = r.iron("batch", "-", "--stream", cwd=project, stdin='["version"]\n["version"]\n')
        assert len(streamed["_envelopes"]) == 3 and streamed["command"] == "batch", streamed["_envelopes"]

    r.step("batch: file, stdin, --stop-on-error, --stream", batch)

    # ------------------------------------------------------------------ child processes

    def processes():
        if not project.exists():
            raise SkipStep("no project")
        imported = r.iron("import", cwd=project, timeout=900)["result"]
        assert imported["exit_code"] == 0 and imported["imported_files"] > 0, imported
        ran = r.iron("run", "--headless", "--quit-after", "10", cwd=project, timeout=300)["result"]
        assert ran["exit_code"] == 0 and not ran["timed_out"], ran
        ran = r.iron(
            "run",
            "--headless",
            "--scene",
            "res://levels/level.tscn",
            "--quit-after",
            "5",
            "--",
            "--custom-arg",
            cwd=project,
            timeout=300,
        )["result"]
        assert ran["command_line"][-2:] == ["--", "--custom-arg"], ran
        editor = r.iron(
            "editor", "--wait", "--headless", "--quit-after", "30", "--timeout", "300", cwd=project, timeout=400
        )["result"]
        assert editor["exit_code"] == 0, editor

    r.step("run/import/editor: headless child processes", processes)

    def project_tests():
        if not state.get("csharp"):
            raise SkipStep("the TestRunner fixture is C#; engine built without C#")
        if not project.exists():
            raise SkipStep("no project")
        (project / "tests").mkdir(exist_ok=True)
        (project / "tests/TestRunner.cs").write_text(TEST_RUNNER_CS)
        r.iron("build", cwd=project, timeout=900)
        r.iron(
            "scene",
            "new",
            "res://tests/TestRunner.tscn",
            "--root-type",
            "Node",
            "--script",
            "res://tests/TestRunner.cs",
            cwd=project,
        )
        result = r.iron("test", "project", "--timeout", "300", cwd=project, expect="tests_failed", timeout=400)[
            "result"
        ]
        assert result["convention"] == "TestRunner", result
        tests = result["tests"]
        assert (tests["passed"], tests["failed"]) == (1, 1), tests
        assert tests["failures"][0]["name"] == "broken_thing", tests

    r.step("test project: TestRunner convention, PASS/FAIL parsing", project_tests)

    def engine_tests():
        if args.tests_binary:
            result = r.iron(
                "test",
                "engine",
                "--binary",
                args.tests_binary.resolve(),
                "--case",
                "*IronCLI*",
                cwd=workdir,
                timeout=900,
            )["result"]
            cases = result["counts"]["test_cases"]
            assert cases["failed"] == 0 and cases["passed"] > 0, result
        elif engine_has_doctests(engine):
            # The engine binary is itself a tests=yes build: `iron test engine` runs it.
            result = r.iron("test", "engine", "--case", "*IronCLI*", cwd=workdir, timeout=900)["result"]
            cases = result["counts"]["test_cases"]
            assert cases["failed"] == 0 and cases["passed"] > 0, result
        else:
            r.iron("test", "engine", "--case", "*IronCLI*", cwd=workdir, expect="unavailable")
            raise SkipStep(
                "no doctests in the engine and no --tests-binary: checked the clean 'unavailable' answer only"
            )

    r.step("test engine: doctest runner", engine_tests)

    def exports():
        if not project.exists():
            raise SkipStep("no project")
        (project / "export_presets.cfg").write_text(EXPORT_PRESETS)
        presets = r.iron("export", "presets", cwd=project)["result"]
        assert presets["presets"][0]["name"] == "macOS", presets
        pck = workdir / "out/game.pck"
        packed = r.iron("export", "macOS", pck, "--pack", cwd=project, timeout=900)["result"]
        assert packed["output_exists"] and pck.stat().st_size > 0, packed
        r.iron("export", "NoSuchPreset", pck, cwd=project, expect="not_found")
        if not presets["templates_installed"]:
            r.iron("export", "macOS", workdir / "out/game.zip", cwd=project, expect="unavailable")
            raise SkipStep(
                f"--pack export passed; full export skipped: no export templates in {presets['templates_dir']}"
            )
        full = r.iron("export", "macOS", workdir / "out/game.zip", "--debug", cwd=project, timeout=1800)["result"]
        assert full["output_exists"], full

    r.step("export: presets, --pack, template export", exports)

    def export_setup():
        # A project without presets and an engine without templates: set both up through the CLI alone. The editor's
        # data and config folders are private to this step, so the user's installed templates are not touched.
        home = workdir / "export-home"
        home.mkdir()
        env2 = dict(env, HOME=str(home), XDG_DATA_HOME=str(home / "data"), XDG_CONFIG_HOME=str(home / "config"))
        r2 = Runner(engine, env2, args.verbose)
        proj = workdir / "export-project"
        proj.mkdir()
        (proj / "project.iron").write_text(
            'config_version=5\n\n[application]\nconfig/name="Export Setup"\nrun/main_scene="res://main.tscn"\n'
        )
        (proj / "main.tscn").write_text('[gd_scene format=3]\n\n[node name="Main" type="Node"]\n')
        listed = r2.iron("export", "presets", cwd=proj)["result"]
        assert listed["presets"] == [] and not listed["templates_installed"], listed

        # -- presets: add (default options), list, --pack, errors, remove
        added = r2.iron(
            "export", "preset", "add", "Linux Test", "linux", "--export-path", "build/game.x86_64", cwd=proj
        )
        entry = added["result"]["preset"]
        assert entry["name"] == "Linux Test" and entry["platform"] == "Linux", entry
        assert entry["export_path"] == "build/game.x86_64" and entry["runnable"] is True, entry
        config = (proj / "export_presets.cfg").read_text()
        assert "[preset.0]" in config and 'platform="Linux"' in config and "[preset.0.options]" in config, config
        assert "custom_template/release" in config and "binary_format/embed_pck" in config, "default options missing"
        windows = r2.iron("export", "preset", "add", "Win", "windows", cwd=proj)["result"]["preset"]
        assert windows["platform"] == "Windows Desktop", windows
        r2.iron("export", "preset", "add", "Linux Test", "linux", cwd=proj, expect="already_exists")
        bad = r2.iron("export", "preset", "add", "Odd", "plan9", cwd=proj, expect="invalid_value")
        assert "Linux" in bad["error"]["details"]["platforms"], bad
        names = [p["name"] for p in r2.iron("export", "presets", cwd=proj)["result"]["presets"]]
        assert names == ["Linux Test", "Win"], names
        pck = workdir / "export-out/game.pck"
        packed = r2.iron("export", "Linux Test", pck, "--pack", cwd=proj, timeout=900)["result"]
        assert packed["output_exists"] and pck.stat().st_size > 0, packed
        removed = r2.iron("export", "preset", "remove", "Win", cwd=proj)["result"]
        assert removed["removed"] == "Win" and removed["remaining"] == 1, removed
        r2.iron("export", "preset", "remove", "Win", cwd=proj, expect="not_found")
        assert [p["name"] for p in r2.iron("export", "presets", cwd=proj)["result"]["presets"]] == ["Linux Test"]
        # Options a loaded engine does not know (editor plugins) survive a save.
        config = (proj / "export_presets.cfg").read_text()
        (proj / "export_presets.cfg").write_text(config + 'plugin_option/kept="yes"\n')
        r2.iron("export", "preset", "add", "Another", "linux", cwd=proj)
        assert 'plugin_option/kept="yes"' in (proj / "export_presets.cfg").read_text(), "unknown option was dropped"
        r2.iron("export", "preset", "remove", "Another", cwd=proj)
        r2.iron("export", "preset", "remove", "Linux Test", cwd=proj)
        assert r2.iron("export", "presets", cwd=proj)["result"]["presets"] == []

        # -- templates: a bad archive is refused, a good one is installed and found by doctor
        def templates_check():
            checks = r2.iron("doctor", cwd=proj)["result"]["checks"]
            return next(c for c in checks if c["name"] == "export_templates")

        assert not templates_check()["ok"], templates_check()
        version = Path(listed["templates_dir"]).name
        template_names = ["linux_release.x86_64", "linux_debug.x86_64"]
        bad_tpz = workdir / "bad.tpz"
        with zipfile.ZipFile(bad_tpz, "w") as z:
            z.writestr("templates/linux_release.x86_64", "x")
        r2.iron("export", "templates", "install", bad_tpz, cwd=proj, expect="invalid_value")
        r2.iron("export", "templates", "install", workdir / "missing.tpz", cwd=proj, expect="not_found")
        assert not templates_check()["ok"]
        # On Linux the editor binary itself is a working template: this makes a real export testable.
        real = sys.platform.startswith("linux")
        good_tpz = workdir / "templates.tpz"
        with zipfile.ZipFile(good_tpz, "w", zipfile.ZIP_DEFLATED) as z:
            z.writestr("templates/version.txt", version + "\n")
            for name in template_names:
                info = zipfile.ZipInfo("templates/" + name)
                info.external_attr = 0o755 << 16
                info.compress_type = zipfile.ZIP_DEFLATED
                z.writestr(info, engine.read_bytes() if real else b"template")
        installed = r2.iron("export", "templates", "install", good_tpz, cwd=proj, timeout=900)["result"]
        assert installed["version"] == version and installed["matches_engine_version"], installed
        assert installed["installed_files"] == 3, installed
        found = templates_check()
        assert found["ok"] and set(template_names) <= set(found["data"]["files"]), found
        assert Path(found["data"]["dir"]) == Path(listed["templates_dir"]), found
        assert r2.iron("export", "presets", cwd=proj)["result"]["templates_installed"] is True
        if not real:
            raise SkipStep("presets and templates passed; the real export is only run on Linux")

        # -- a real release and debug export with the installed templates, then run the exported game headless
        r2.iron("export", "preset", "add", "Linux", "linux", cwd=proj)
        for mode in ("--release", "--debug"):
            out = workdir / ("export-game" + mode) / "game.x86_64"
            exported = r2.iron("export", "Linux", out, mode, cwd=proj, timeout=1800)["result"]
            assert exported["output_exists"] and exported["size"] > 1_000_000, exported
            assert (out.parent / "game.pck").is_file(), list(out.parent.iterdir())
            sharp = engine.parent / "GodotSharp"
            if sharp.is_dir():  # The template is a C# build: it looks for GodotSharp next to the executable.
                (out.parent / "GodotSharp").symlink_to(sharp)
            run = subprocess.run(
                [str(out), "--headless", "--audio-driver", "Dummy", "--quit-after", "3", "--verbose"],
                cwd=out.parent,
                env=env2,
                capture_output=True,
                text=True,
                timeout=120,
            )
            assert run.returncode == 0, run.stdout[-1500:] + run.stderr[-1500:]
            assert "res://main.tscn" in run.stdout, run.stdout[-1500:]

    r.step("export: preset add/remove, templates install, real export", export_setup)

    # ------------------------------------------------------------------ Panorama UI

    def ui():
        # Exercises the real Panorama module (modules/panorama), not stand-in classes: the layout, CSS and script
        # below only work when PanoramaServer/PanoramaView are the module's own.
        (workdir / "menu.css").write_text(
            "#root { width: 100%; height: 100%; background-color: #000000; }\n"
            "#play { x: 0px; y: 0px; width: 160px; height: 90px; background-color: #ff0000; }\n"
        )
        (workdir / "menu.js").write_text("$('#play').AddClass('scripted');\n")
        layout = workdir / "menu.xml"
        layout.write_text(
            '<root>\n  <styles><include src="menu.css" /></styles>\n  <scripts><include src="menu.js" /></scripts>\n'
            '  <Panel id="root">\n    <Panel id="play" class="button">\n      <Label id="caption" text="Play" />\n'
            "    </Panel>\n  </Panel>\n</root>\n"
        )
        probe = subprocess.run([str(LAUNCHER), "ui", "types"], env=env, capture_output=True, text=True, cwd=workdir)
        envelope = json.loads(probe.stdout.strip().splitlines()[-1])
        if not envelope["ok"]:
            # Without the module every ui command answers the same way, exit 5.
            assert envelope["error"]["code"] == "unavailable" and probe.returncode == 5, envelope
            assert envelope["error"]["message"] == "panorama module not available", envelope
            for command in (
                ["ui", "css"],
                ["ui", "jsapi"],
                ["ui", "validate", layout],
                ["ui", "dump", layout],
                ["ui", "eval", layout, "1"],
                ["ui", "render", layout, workdir / "menu.png"],
                ["ui", "install-menus"],
            ):
                r.iron(*command, cwd=workdir, expect="unavailable")
            if not args.allow_missing_panorama:
                raise AssertionError("panorama module not compiled in (pass --allow-missing-panorama for such builds)")
            raise SkipStep("panorama module not compiled in: checked the clean 'unavailable' answers")
        types = envelope["result"]["panel_types"]
        for panel_type in ("Panel", "Label", "Image", "TextButton", "TextEntry", "DropDown", "Slider", "Frame"):
            assert panel_type in types, types
        css = r.iron("ui", "css", cwd=workdir)["result"]["properties"]
        assert "flow-children" in css and "font-family" in css, sorted(css)[:20]
        api = r.iron("ui", "jsapi", cwd=workdir)["result"]["api"]
        assert "AddClass" in api["panel_methods"] and "$" in api["globals"], list(api)
        validated = r.iron("ui", "validate", layout, cwd=workdir)["result"]
        assert validated["ok"] is True and not validated["errors"], validated
        # A broken layout fails validation (exit 1) and the result carries the diagnostics.
        broken = workdir / "broken.xml"
        broken.write_text('<root><Panel id="a"></root>\n')
        report = r.iron("ui", "validate", broken, cwd=workdir, expect="failed")
        assert report["result"]["errors"], report
        dumped = r.iron("ui", "dump", layout, "--size", "640x360", cwd=workdir)["result"]
        tree = json.dumps(dumped["tree"])
        for needle in ('"play"', '"caption"', '"Label"', '"scripted"'):
            assert needle in tree, f"{needle} not in dump: {tree[:1500]}"
        assert not dumped["errors"], dumped["errors"]
        assert r.iron("ui", "eval", layout, "1 + 1", cwd=workdir)["result"]["value"] == 2
        clicked = r.iron(
            "ui",
            "eval",
            layout,
            "$('#play').AddClass('picked'); $('#play').BHasClass('scripted')",
            "--query",
            ".picked",
            cwd=workdir,
        )["result"]
        assert clicked["value"] is True and [p.get("id") for p in clicked["query"]] == ["play"], clicked
        png = workdir / "menu.png"
        if has_display(env):
            rendered = r.iron("ui", "render", layout, png, "--size", "320x180", cwd=workdir, timeout=300, display=True)[
                "result"
            ]
            assert png.is_file() and rendered["size"]["arguments"] == [320, 180], rendered
            width, height, pixel = read_png(png)
            assert (width, height) == (320, 180), (width, height)
            red, black = pixel(40, 40), pixel(300, 160)
            assert red[0] > 200 and red[1] < 60 and red[2] < 60, f"#play should be red at (40, 40): {red}"
            assert max(black[:3]) < 60, f"the root should be black at (300, 160): {black}"
        else:
            reason = "no DISPLAY or WAYLAND_DISPLAY and no xvfb-run"
            r.skipped.append(("ui render", reason))
            print(f"SKIP ui render: {reason}")

        # The menu kit installs into the project; PanoramaGameMenu only reads overrides from res://ui/menus.
        if not project.exists():
            return
        kit_files = {
            "main_menu.html",
            "pause_menu.html",
            "settings.html",
            "loading.html",
            "credits.html",
            "theme.css",
            "menu.js",
        }
        menus = project / "ui" / "menus"
        installed = r.iron("ui", "install-menus", cwd=project)["result"]
        assert installed["dir"] == "res://ui/menus" and installed["overwrite"] is False, installed
        assert kit_files <= set(installed["files"]), installed
        for name in kit_files:
            assert (menus / name).is_file(), name
        original = (menus / "theme.css").read_text()
        (menus / "theme.css").write_text("/* mine */")
        r.iron("ui", "install-menus", cwd=project)
        assert (menus / "theme.css").read_text() == "/* mine */", "a second run must keep edited files"
        r.iron("ui", "install-menus", "--overwrite", cwd=project)
        assert (menus / "theme.css").read_text() == original, "--overwrite must restore the kit file"
        # Another directory still works but warns that no menu reads it.
        elsewhere = r.iron("ui", "install-menus", "res://other_menus", cwd=project)["result"]
        assert (project / "other_menus" / "main_menu.html").is_file() and "res://ui/menus" in elsewhere.get(
            "warning", ""
        ), elsewhere

    r.step("ui: Panorama validate/dump/eval/render/types/css/jsapi/install-menus", ui)

    # ------------------------------------------------------------------ MCP

    def mcp():
        proc = subprocess.Popen(
            [str(LAUNCHER), "mcp"],
            cwd=project if project.exists() else workdir,
            env=env,
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL,
            text=True,
            bufsize=1,
        )
        try:
            init = {
                "jsonrpc": "2.0",
                "id": 1,
                "method": "initialize",
                "params": {
                    "protocolVersion": "2024-11-05",
                    "capabilities": {},
                    "clientInfo": {"name": "iron-cli-test", "version": "1"},
                },
            }
            proc.stdin.write(json.dumps(init) + "\n")
            proc.stdin.flush()
            selector = selectors.DefaultSelector()
            selector.register(proc.stdout, selectors.EVENT_READ)
            assert selector.select(120), "MCP server did not answer"
            reply = json.loads(proc.stdout.readline())
            assert reply["id"] == 1 and "capabilities" in reply["result"], reply
        finally:
            proc.kill()
            proc.wait(30)

    r.step("mcp: the launcher hands stdin/stdout to the MCP server", mcp)

    # ------------------------------------------------------------------ report

    print(f"\n{len(r.passed)} passed, {len(r.failed)} failed, {len(r.skipped)} skipped")
    for name, reason in r.skipped:
        print(f"  skipped {name}: {reason}")
    for name, error in r.failed:
        print(f"  failed {name}: {error}")
    if args.keep or r.failed:
        print(f"project kept at {workdir}")
    else:
        shutil.rmtree(workdir, ignore_errors=True)
    return 1 if r.failed else 0


if __name__ == "__main__":
    sys.exit(main())
