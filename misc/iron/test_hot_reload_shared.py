#!/usr/bin/env python3
"""One C# compiler per project: the editor builds, the games it launches only apply (issue #197).

Starts a headless editor on a small C# project (IRON_CSHARP_HOT_RELOAD=1, the in-process compiler) and has it run the project, so the game is a
debug session of that editor. Then saves edits and checks, from the output of both processes:

  first   the first save: the editor's compiler has not yet delivered anything, so its build replaces the one the game started from (a swap).
  body    a method body changes: the game runs the new code (a delta).
  field   a field is added: the game gets a new assembly (a swap).
  error   a compile error: the editor compiles once and reports it, the game keeps running the last good code.
  fix     the next save recovers.

Every save must be compiled exactly once, by the editor (`C# hot reload: compiled ... [pid N]`); the games print no such line. With --instances 2
the editor runs two games and both must pick up every save. A last phase starts the game without an editor: it keeps its own compiler, leaves the unedited game alone for a while (it must not be reloaded)
and then does the same first swap and a delta.
Prints HRS_TEST_PASS.
"""

import argparse
import hashlib
import os
import queue
import re
import shutil
import subprocess
import sys
import tempfile
import threading
import time
from pathlib import Path
from xml.sax.saxutils import escape

from engine_defaults import default_engine

HERE = Path(__file__).resolve().parent
GAME = HERE / "hot_reload_shared_tests"
ROOT = HERE.parents[1]
STATE = re.compile(r"HRS_STATE pid=(\d+) version=(\d+) fields=(\d+) mvid=(\w+)(?: ctx=(\S+))?")
COMPILED = re.compile(r"C# hot reload: compiled (\w+) .*\[pid (\d+)\]")
FOLLOWING = re.compile(r"C# hot reload: following the editor's compiler .*\[pid (\d+)\]")
IDLE_SECONDS = 8  # how long a game nobody edits runs with its compiler ready
FILES = ("HotShared.cs", "EditorProbe.cs")


class Run:
    """One engine process (or an editor and its games, which share its output) and what it printed."""

    def __init__(self, cmd, env, log):
        self.process = subprocess.Popen(cmd, cwd=ROOT, env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
        self.lines = []
        self.lock = threading.Lock()
        self.log = log.open("w")
        threading.Thread(target=self._read, daemon=True).start()

    def _read(self):
        for line in self.process.stdout:
            with self.lock:
                self.lines.append(line.rstrip("\n"))
            self.log.write(line)
            self.log.flush()

    def snapshot(self):
        with self.lock:
            return list(self.lines)

    def compiles(self):
        """pid -> list of compile kinds."""
        result = {}
        for line in self.snapshot():
            match = COMPILED.search(line)
            if match:
                result.setdefault(int(match.group(2)), []).append(match.group(1))
        return result

    def latest(self):
        """pid -> (version, fields, mvid) of the newest HRS_STATE of each game."""
        result = {}
        for line in self.snapshot():
            match = STATE.search(line)
            if match:
                result[int(match.group(1))] = (int(match.group(2)), int(match.group(3)), match.group(4))
        return result

    def wait(self, predicate, what, timeout):
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            if predicate():
                return
            if self.process.poll() is not None and not predicate():
                raise SystemExit(f"HRS_TEST_FAIL: the engine exited ({self.process.returncode}) while waiting for {what}")
            time.sleep(0.2)
        raise SystemExit(f"HRS_TEST_FAIL: timed out waiting for {what}")

    def stop(self):
        if self.process.poll() is None:
            self.process.terminate()
            try:
                self.process.wait(timeout=20)
            except subprocess.TimeoutExpired:
                self.process.kill()


def kill_children(pids):
    for pid in pids:
        try:
            os.kill(pid, 9)
        except OSError:
            pass


def render(sources, version, fields, error=False):
    text = sources["HotShared.cs"].replace("private static int Version() => 1;", f"private static int Version() => {version}{' +' if error else ''};")
    if fields:
        added = "".join(f"    private int _added{n} = {n};\n" for n in range(1, fields + 1))
        text = text.replace("    private double _elapsed;\n", "    private double _elapsed;\n" + added)
    return {"HotShared.cs": text}


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--engine", type=Path, default=default_engine())
    parser.add_argument("--instances", type=int, default=2, help="games the editor runs at once")
    parser.add_argument("--separate-roots", action="store_true", help="negative control: restore before the first Play into another NuGet root; the run must then show the extra swap")
    parser.add_argument("--keep", action="store_true")
    args = parser.parse_args()
    engine = args.engine.resolve()
    work = Path(tempfile.mkdtemp(prefix="iron-hrs-")).resolve()
    try:
        return run(args, engine, work)
    finally:
        if args.keep:
            print(f"staged project kept at {work}")
        else:
            shutil.rmtree(work, ignore_errors=True)


def stage(engine, work):
    project = work / "game"
    project.mkdir()
    sources = {name: (GAME / name).read_text() for name in FILES}
    for name in FILES + ("project.iron", "Main.tscn", "EditorProbe.tscn"):
        shutil.copy2(GAME / name, project / name)
    feed = escape(str(engine.parent / "GodotSharp/Tools/nupkgs"), {'"': "&quot;"})
    (project / "NuGet.Config").write_text(
        f'<configuration><packageSources><clear/><add key="Iron" value="{feed}"/><add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>\n'
    )
    (project / "IronHotShared.csproj").write_text(
        '<Project Sdk="Godot.NET.Sdk/4.8.0-iron.0.2.0"><PropertyGroup><TargetFramework>net11.0</TargetFramework><EnableDynamicLoading>true</EnableDynamicLoading>'
        '<Nullable>enable</Nullable></PropertyGroup></Project>\n'
    )
    return project, sources


def sdk_cache(engine, project):
    """The package root the editor's builds and the compiler share (DevelopmentReload.SdkPackageCache): SHA-256 over the SHA-256 of every engine nupkg."""
    total = hashlib.sha256()
    for package in sorted((engine.parent / "GodotSharp/Tools/nupkgs").glob("*.nupkg"), key=lambda p: str(p)):
        total.update(hashlib.sha256(package.read_bytes()).digest())
    return project / ".iron/mono/sdk-cache" / total.hexdigest().upper()


def run(args, engine, work):
    project, sources = stage(engine, work)
    env = dict(
        os.environ,
        IRON_CSHARP_HOT_RELOAD="1",
        IRON_CSHARP_HOT_RELOAD_COMPILER="service",
        IRON_CSHARP_PROJECT=str(project / "IronHotShared.csproj"),
        XDG_DATA_HOME=str(work / "xdg"),
        NUGET_PACKAGES=str(work / "packages"),
    )
    if not args.separate_roots:
        # A build before the first Play (the editor's own, or one from a terminal) restores into the root the compiler uses. With
        # --separate-roots it restores into another one (the old behaviour: the first Play then costs every game an extra structural swap).
        env["NUGET_PACKAGES"] = str(sdk_cache(engine, project))
    build = subprocess.run(["dotnet", "build", str(project / "IronHotShared.csproj"), "--nologo", "-v:q"], cwd=ROOT, env=env, capture_output=True, text=True)
    if build.returncode:
        print(build.stdout + build.stderr)
        raise SystemExit("HRS_TEST_FAIL: building the project failed")
    base = [str(engine), "--headless", "--audio-driver", "Dummy"]
    subprocess.run(base + ["--editor", "--import", "--path", str(project)], cwd=ROOT, env=env, capture_output=True, text=True, timeout=300)
    failures = []
    games = set()
    editor = None
    try:
        # The Run dialog's settings of the project: how many games Play starts.
        for directory in (".iron/editor", ".godot/editor"):
            metadata = project / directory
            metadata.mkdir(parents=True, exist_ok=True)
            (metadata / "project_metadata.cfg").write_text(
                f"[debug_options]\n\nmultiple_instances_enabled={'true' if args.instances > 1 else 'false'}\nrun_instance_count={args.instances}\n")
        editor = Run(base + ["--editor", "--quit-after", "100000", "--path", str(project), "res://EditorProbe.tscn"], env, work / "editor.log")
        failures += editor_phase(args, editor, project, sources, games)
    finally:
        if editor:
            editor.stop()
        kill_children(games)
    if not failures:
        failures += standalone_phase(base, env, work, project, sources)
    if failures:
        for failure in failures:
            print("HRS_TEST_FAIL: " + failure)
        return 1
    print("HRS_TEST_PASS")
    return 0


def editor_phase(args, editor, project, sources, games):
    failures = []
    pid = editor.process.pid
    editor.wait(lambda: any("in-process compiler ready" in line for line in editor.snapshot()), "the editor's compiler", 240)
    editor.wait(lambda: len(editor.latest()) >= args.instances, f"{args.instances} running game(s)", 240)
    games.update(editor.latest())
    if pid in games:
        failures.append("the editor itself printed game state")
    editor.wait(lambda: {int(m.group(1)) for line in editor.snapshot() if (m := FOLLOWING.search(line))} >= games, "every game to follow the editor", 60)
    # The editor's own compiles (its baseline assembly, the build the editor runs when it starts the game) end with every game on the same assembly.
    # Wait until nothing changes any more.
    def state():
        return (sum(len(k) for k in editor.compiles().values()), tuple(sorted((g, v[2]) for g, v in editor.latest().items())))

    last, since = state(), time.monotonic()
    deadline = time.monotonic() + 240
    while time.monotonic() - since < 8:
        if time.monotonic() > deadline:
            raise SystemExit("HRS_TEST_FAIL: the editor and the games never settled")
        time.sleep(0.5)
        now = state()
        if now != last:
            last, since = now, time.monotonic()

    def snapshot():
        return {p: list(k) for p, k in editor.compiles().items()}

    # The editor's compiler builds the baseline once; nothing else (a restore into another NuGet root, moved analyzers) may add a structural swap
    # before the first save (issue #261).
    settled = snapshot().get(pid, [])
    swaps = [k for k in settled if k == "Structural"]
    if args.separate_roots:
        if len(swaps) < 2:
            failures.append(f"separate roots: expected the extra structural compile of the old behaviour, got {settled}")
    elif len(swaps) != 1:
        failures.append(f"before the first save the editor compiled {settled}: expected one structural baseline compile and no extra swap")
    print(f"HRS_STEP first-play: editor compiled {settled} before the first save")

    steps = [("first", 2, 0, False), ("body", 3, 0, False), ("field", 4, 1, False), ("error", 5, 1, True), ("fix", 6, 1, False)]
    version, fields = 1, 0
    for name, new_version, new_fields, error in steps:
        before = snapshot()
        mvids = {g: editor.latest()[g][2] for g in games}
        fields_before = {g: editor.latest()[g][1] for g in games}
        for file, text in render(sources, new_version, new_fields, error).items():
            (project / file).write_text(text)
        if error:
            editor.wait(lambda: len(editor.compiles().get(pid, [])) > len(before.get(pid, [])), "the compile error", 120)
            time.sleep(2.5)
            for g in games:
                if editor.latest()[g][0] != version:
                    failures.append(f"{name}: game {g} left the last good code (version {editor.latest()[g][0]})")
        else:
            editor.wait(lambda: all(editor.latest()[g][0] == new_version for g in games), f"every game to run version {new_version} ({name})", 150)
            time.sleep(2.0)
            for g in games:
                _, field_count, mvid = editor.latest()[g]
                if name == "field" and (field_count != fields_before[g] + 1 or mvid == mvids[g]):
                    failures.append(f"{name}: game {g} has {field_count} fields (was {fields_before[g]}) and mvid changed: {mvid != mvids[g]}")
                if name == "first" and (mvid != mvids[g]) != (not args.separate_roots):
                    failures.append(f"{name}: game {g} {'did not swap' if not args.separate_roots else 'swapped'} its assembly for the first save")
                if name == "body" and mvid != mvids[g]:
                    failures.append(f"{name}: game {g} swapped its assembly for a method body edit")
            version, fields = new_version, new_fields
        after = snapshot()
        editor_new = after.get(pid, [])[len(before.get(pid, [])):]
        others = {p: k for p, k in after.items() if p != pid}
        if len(editor_new) != 1:
            failures.append(f"{name}: the editor compiled {len(editor_new)} times for one save: {editor_new}")
        if others:
            failures.append(f"{name}: another process compiled: {others}")
        expected = {"first": "Delta" if args.separate_roots else "Structural", "body": "Delta", "field": "Structural", "error": "Failed", "fix": None}[name]
        if expected and editor_new and editor_new[0] != expected:
            failures.append(f"{name}: compile kind {editor_new[0]}, expected {expected}")
        print(f"HRS_STEP {name}: editor compiled {editor_new}, games compiled {others or 'nothing'}")
    lines = editor.snapshot()
    if any("this process compiles by itself" in line for line in lines):
        failures.append("a game fell back to its own compiler")
    return failures


def standalone_phase(base, env, work, project, sources):
    """A game started without an editor has its own compiler."""
    for file, text in render(sources, 1, 0).items():
        (project / file).write_text(text)
    game = Run(base + ["--path", str(project)], env, work / "game.log")
    failures = []
    try:
        game.wait(lambda: any("in-process compiler ready" in line for line in game.snapshot()) and game.latest(), "the standalone game's compiler", 240)
        (pid,) = game.latest()
        initial = game.latest()[pid][2]
        # Nobody edits the game: it must not be swapped (issue #298), whatever its compiler built.
        time.sleep(IDLE_SECONDS)
        if game.latest()[pid][2] != initial or any("C# hot reload Applied" in line for line in game.snapshot()):
            failures.append("standalone: a game nobody edited was reloaded")
        before = len(game.compiles().get(pid, []))
        for file, text in render(sources, 6, 0).items():
            (project / file).write_text(text)
        game.wait(lambda: game.latest()[pid][0] == 6, "the standalone game to run version 6", 120)
        time.sleep(1.5)
        compiled = game.compiles().get(pid, [])[before:]
        if compiled != ["Structural"] or game.latest()[pid][2] == initial:
            failures.append(f"standalone: the first save compiled {compiled} and the game's assembly changed: {game.latest()[pid][2] != initial}; expected one structural swap")
        adopted = game.latest()[pid][2]
        for file, text in render(sources, 7, 0).items():
            (project / file).write_text(text)
        game.wait(lambda: game.latest()[pid][0] == 7, "the standalone game to run version 7", 120)
        time.sleep(1.5)
        compiled = len(game.compiles().get(pid, [])) - before - 1
        if compiled != 1 or game.latest()[pid][2] != adopted:
            failures.append(f"standalone: the second save compiled {compiled} times or swapped the assembly; expected one delta")
        if any("following the editor" in line for line in game.snapshot()):
            failures.append("standalone: a game without an editor followed one")
        print(f"HRS_STEP standalone: the game compiled {compiled} time(s) for one save")
    finally:
        game.stop()
    return failures


if __name__ == "__main__":
    sys.exit(main())
