#!/usr/bin/env python3
"""Hot reload latency on a real game: Erik Fury (179 C# files) running headless.

Copies the game, adds a small probe autoload that holds live state (node fields, statics, delegates, signals,
collections), starts the engine with C# hot reload, then makes real edits and reports for each one the
save-to-applied time, whether it was a delta or a swap, and whether the live state survived.

  bench_erik_fury.py --engine bin/iron.macos.editor.dev.arm64.mono --game <erik-fury checkout> [--compiler dotnet|service|auto]

The game checkout is only read. Everything runs in a private copy under --work (default bin/hotreload-bench).
The engine is launched with --headless and the dummy audio driver, so nothing is shown.
"""
import argparse
import json
import os
from pathlib import Path
import queue
import re
import shutil
import subprocess
import threading
import time

ROOT = Path(__file__).resolve().parents[4]

REPORT = re.compile(r"C# hot reload (?P<status>\w+): (?P<generation>\S*) \[(?P<kind>\w+)\] \(save-to-applied (?P<ms>\d+) ms; (?P<stages>[^)]*)\)\s*(?P<reason>.*)")
STATE = re.compile(r"PROBE_STATE version=(?P<version>\d+) ok=(?P<ok>\w+) (?P<detail>.*)")

PROBE = r'''using Godot;
using System;
using System.Collections.Generic;

// Benchmark probe: lives in the running game and checks, after every reload, that live state survived.
public partial class HotReloadProbe : Node
{
    public sealed class Item { public int Value = 41; public Item Self; }

    public static Item Shared;
    public static int StaticCounter;
    private Item _item = new();
    private List<Item> _items = new();
    private Dictionary<string, Item> _map = new(StringComparer.OrdinalIgnoreCase);
    private Action _delegate;
    private int _delegateCalls;
    private int _signals;
    private int _ticks;
    private ulong _id;
    private ulong _sceneId;
    private int _lastVersion = 1;
    private int _lastTicks;
    private int _lastSignals;
    private int _lastStatic;
    private Godot.Timer _timer;
    private readonly int _privateReadonly = 31;

    private int Version() => 1;
    private int Compute(int a) => a + 1;
    private int ExpectedAdded() => 0;
    private int AddedValue() => 0;
    private int ExtraValue() => 0;

    public override void _Ready()
    {
        _id = GetInstanceId();
        _item.Self = _item;
        Shared = _item;
        _items.Add(_item);
        _map.Add("Item", _item);
        _delegate = () => _delegateCalls++;
        _timer = new Godot.Timer { WaitTime = 0.05, Autostart = true };
        _timer.Timeout += OnTimer;
        AddChild(_timer);
        Position2();
    }

    private void Position2() { }
    private void OnTimer() => _signals++;

    public override void _Process(double delta)
    {
        _ticks++;
        StaticCounter++;
        if (_ticks == 40)
        {
            _sceneId = GetTree().CurrentScene?.GetInstanceId() ?? 0;
            _lastTicks = _ticks;
            _lastSignals = _signals;
            _lastStatic = StaticCounter;
            GD.Print($"PROBE_READY scene={_sceneId}");
        }
        if (_ticks < 40 || Version() == _lastVersion) return;
        var calls = _delegateCalls;
        _delegate();
        var version = Version();
        bool node = GetInstanceId() == _id && IsInsideTree();
        bool scene = _sceneId == 0 || (GodotObject.IsInstanceIdValid(_sceneId) && GetTree().CurrentScene?.GetInstanceId() == _sceneId);
        bool fields = _ticks > _lastTicks && _privateReadonly == 31 && _item.Value == 41;
        bool statics = StaticCounter > _lastStatic && ReferenceEquals(Shared, _item) && ReferenceEquals(_item.Self, _item);
        bool collections = ReferenceEquals(_items[0], _item) && ReferenceEquals(_map["ITEM"], _item);
        bool delegates = _delegateCalls == calls + 1;
        bool signals = _signals > _lastSignals;
        bool added = AddedValue() == ExpectedAdded();
        bool ok = node && scene && fields && statics && collections && delegates && signals && added;
        GD.Print($"PROBE_STATE version={version} ok={ok} node={node} scene={scene} fields={fields} statics={statics} collections={collections} delegates={delegates} signals={signals} added={added} compute={Compute(1)} extra={ExtraValue()}");
        _lastVersion = version;
        _lastTicks = _ticks;
        _lastSignals = _signals;
        _lastStatic = StaticCounter;
    }
}
'''

VERSION = r"re:private int Version\(\) => \d+;"

# Each edit is a list of (file, old, new). Edits accumulate, like a developer working through a session.
EDITS = [
    ("main-body", "a method-body edit in Main._Ready", [
        ("src/Game/Main.cs", 'GD.Print($"Erik Fury on {Engine.GetVersionInfo()["string"]}");', 'GD.Print($"Erik Fury on {Engine.GetVersionInfo()["string"]} (hot reload bench)");')]),
    ("body", "a method-body edit on a live node", [
        ("src/HotReloadProbe.cs", "private int Version() => 1;", "private int Version() => 2;")]),
    ("async-body", "a method-body edit of an async method (Level.SayAsync)", [
        ("src/Game/Level.cs", "if (talking || runtime == null) return;", "if (runtime == null || talking) return;")]),
    ("field", "a field added to a live node", [
        ("src/HotReloadProbe.cs", VERSION, "private int Version() => 3;"),
        ("src/HotReloadProbe.cs", "private int AddedValue() => 0;", "private int _added = 77;\n    private int AddedValue() => _added;"),
        ("src/HotReloadProbe.cs", "private int ExpectedAdded() => 0;", "private int ExpectedAdded() => 77;")]),
    ("new-type", "a new type used by a live node", [
        ("src/HotReloadProbe.cs", VERSION, "private int Version() => 4;"),
        ("src/HotReloadProbe.cs", "private int ExtraValue() => 0;", "private int ExtraValue() => new ProbeExtra().X;"),
        ("src/HotReloadProbe.cs", "public sealed class Item {", "public sealed class ProbeExtra { public int X = 5; }\n    public sealed class Item {")]),
    ("signature", "a method signature change", [
        ("src/HotReloadProbe.cs", VERSION, "private int Version() => 5;"),
        ("src/HotReloadProbe.cs", "private int Compute(int a) => a + 1;", "private int Compute(int a, int b = 2) => a + b;")]),
]
# "version" of the probe each edit moves to; edits that leave the probe alone expect no PROBE_STATE.
PROBE_VERSIONS = {"body": 2, "field": 3, "new-type": 4, "signature": 5}


def prepare(game, engine, work, fresh):
    copy = work / "erik-fury"
    if fresh and copy.exists():
        shutil.rmtree(copy)
    copy.mkdir(parents=True, exist_ok=True)
    subprocess.run(["rsync", "-a", "--delete", "--exclude", ".git", "--exclude", ".iron", "--exclude", ".godot", "--exclude", "obj", "--exclude", "bin",
                    "--exclude", ".nuget-packages", "--exclude", "NuGet.Config", "--exclude", "tests/captures", f"{game}/", f"{copy}/"], check=True)
    feed = engine.parent / "GodotSharp/Tools/nupkgs"
    (copy / "NuGet.Config").write_text(f'<?xml version="1.0" encoding="utf-8"?>\n<configuration><packageSources><clear />'
                                       f'<add key="Iron Engine dev" value="{feed}" />'
                                       f'<add key="nuget.org" value="https://api.nuget.org/v3/index.json" protocolVersion="3" /></packageSources></configuration>\n')
    # The engine's C# packages need the .NET 11 target; a game checkout that targets an older framework is upgraded in the
    # private copy (what opening it once in the editor does).
    project_file = copy / "ErikFury.csproj"
    project_file.write_text(re.sub(r"<TargetFramework>net\d+\.0</TargetFramework>", "<TargetFramework>net11.0</TargetFramework>", project_file.read_text()))
    (copy / "src/HotReloadProbe.cs").write_text(PROBE)
    settings = (copy / "project.iron").read_text()
    if "HotReloadProbe" not in settings:
        settings = settings.replace("[autoload]\n", '[autoload]\n\nHotReloadProbe="*res://src/HotReloadProbe.cs"', 1)
        (copy / "project.iron").write_text(settings)
    return copy


def run(command, cwd, env, label, timeout=1800):
    start = time.monotonic()
    result = subprocess.run(command, cwd=cwd, env=env, capture_output=True, text=True, timeout=timeout)
    print(f"{label}: exit {result.returncode} in {time.monotonic() - start:.0f} s", flush=True)
    if result.returncode:
        print((result.stdout + result.stderr)[-4000:])
        raise SystemExit(f"{label} failed")
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--engine", type=Path, required=True)
    parser.add_argument("--game", type=Path, required=True, help="Erik Fury checkout (read only)")
    parser.add_argument("--work", type=Path, default=ROOT / "bin" / "hotreload-bench")
    parser.add_argument("--compiler", choices=["auto", "service", "dotnet"], help="IRON_CSHARP_HOT_RELOAD_COMPILER for the run")
    parser.add_argument("--only", help="comma-separated edit names to run (default: all)")
    parser.add_argument("--keep", action="store_true", help="reuse the previous copy instead of preparing a new one")
    parser.add_argument("--wait", type=int, default=240, help="seconds to wait for each edit to be reported")
    parser.add_argument("--json", type=Path)
    args = parser.parse_args()

    engine = args.engine.resolve()
    work = args.work.resolve()
    work.mkdir(parents=True, exist_ok=True)
    copy = prepare(args.game.resolve(), engine, work, not args.keep)
    env = dict(os.environ, NUGET_PACKAGES=str(work / "nuget-packages"), DOTNET_ROLL_FORWARD=os.environ.get("DOTNET_ROLL_FORWARD", "Major"),
               IRON_CSHARP_HOT_RELOAD="1")
    if args.compiler:
        env["IRON_CSHARP_HOT_RELOAD_COMPILER"] = args.compiler
    run(["dotnet", "build", "ErikFury.csproj", "-nologo", "-v", "q"], copy, env, "dotnet build")
    subprocess.run([str(engine), "--headless", "--audio-driver", "Dummy", "--path", str(copy), "--import"], cwd=copy, env=env, capture_output=True, timeout=900)

    process = subprocess.Popen([str(engine), "--headless", "--audio-driver", "Dummy", "--path", str(copy)], cwd=copy, env=env,
                               stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
    lines = queue.Queue()

    def read():
        for line in process.stdout:
            lines.put((time.time(), line))
        lines.put((time.time(), None))
    threading.Thread(target=read, daemon=True).start()
    log = (work / "runtime.log").open("w")

    def next_line(timeout):
        try:
            stamp, line = lines.get(timeout=timeout)
        except queue.Empty:
            return None, ""
        if line is None:
            return None, None
        log.write(line)
        log.flush()
        return stamp, line

    records = []
    try:
        ready = False
        deadline = time.monotonic() + 300
        while time.monotonic() < deadline and not ready:
            stamp, line = next_line(1)
            if line is None:
                raise SystemExit("the game exited before it was ready; see " + str(work / "runtime.log"))
            ready = "PROBE_READY" in line
        if not ready:
            raise SystemExit("the probe never reported ready; see " + str(work / "runtime.log"))
        if args.compiler != "dotnet":
            # The in-process compiler first replaces the build the game started from with its own (the baseline that
            # deltas are made against). Edits start once that has happened, or the compiler gave up.
            print("waiting for the in-process compiler's baseline...", flush=True)
            baseline = time.monotonic()
            while time.monotonic() - baseline < 300:
                stamp, line = next_line(1)
                if line is None:
                    raise SystemExit("the game exited before the compiler's baseline; see " + str(work / "runtime.log"))
                if "baseline: the in-process compiler" in line or "using dotnet build" in line:
                    print(f"baseline after {time.monotonic() - baseline:.0f} s: {line.strip()[:200]}", flush=True)
                    break
            time.sleep(1)
        else:
            time.sleep(3)  # let the source finish its first evaluation
        wanted = set(args.only.split(",")) if args.only else None
        for name, description, changes in EDITS:
            if wanted and name not in wanted:
                continue
            for relative, old, new in changes:
                path = copy / relative
                text = path.read_text()
                if old.startswith("re:"):
                    updated, count = re.subn(old[3:], lambda _: new, text, count=1)
                    if not count:
                        raise SystemExit(f"edit '{name}': /{old[3:]}/ not found in {relative}")
                    path.write_text(updated)
                    continue
                if old not in text:
                    raise SystemExit(f"edit '{name}': '{old}' not found in {relative}")
                path.write_text(text.replace(old, new, 1))
            saved = time.time()
            record = {"edit": name, "description": description, "status": None, "kind": None, "reason": None, "save_to_applied_ms": None,
                      "engine_save_to_applied_ms": None, "stages": None, "state": None, "state_ok": None, "state_detail": None, "save_to_effect_ms": None}
            expects_state = name in PROBE_VERSIONS
            reported = False
            end = time.monotonic() + args.wait
            while time.monotonic() < end and not (reported and (not expects_state or record["state"] is not None or record["status"] != "Applied")):
                stamp, line = next_line(1)
                if line is None:
                    raise SystemExit("the game exited during edit " + name)
                if line == "":
                    continue
                match = REPORT.search(line)
                if match and not reported:
                    reported = True
                    record.update(status=match.group("status"), kind=match.group("kind"), reason=match.group("reason").strip() or None,
                                  save_to_applied_ms=round((stamp - saved) * 1000), engine_save_to_applied_ms=int(match.group("ms")), stages=match.group("stages"))
                state = STATE.search(line)
                if state and int(state.group("version")) == PROBE_VERSIONS.get(name, -1):
                    record.update(state="survived" if state.group("ok") == "True" else "LOST", state_ok=state.group("ok") == "True",
                                  state_detail=state.group("detail"), save_to_effect_ms=round((stamp - saved) * 1000))
            if not reported:
                record["status"] = "no report"
            records.append(record)
            print(f"BENCH edit={name} status={record['status']} kind={record['kind']} save_to_applied_ms={record['save_to_applied_ms']} "
                  f"state={record['state']} stages=[{record['stages']}] reason={record['reason']}", flush=True)
            time.sleep(1.5)
    finally:
        if process.poll() is None:
            process.terminate()
            try:
                process.wait(timeout=15)
            except subprocess.TimeoutExpired:
                process.kill()
        log.close()

    print()
    print(f"{'edit':<12} {'status':<9} {'kind':<6} {'save->applied':>14} {'save->effect':>13}  live state")
    for r in records:
        applied = "-" if r["save_to_applied_ms"] is None else f"{r['save_to_applied_ms']} ms"
        effect = "-" if r["save_to_effect_ms"] is None else f"{r['save_to_effect_ms']} ms"
        print(f"{r['edit']:<12} {str(r['status']):<9} {str(r['kind']):<6} {applied:>14} {effect:>13}  {r['state'] or ('n/a' if r['edit'] not in PROBE_VERSIONS else 'not observed')}")
    out = args.json or (work / "bench.json")
    out.write_text(json.dumps(records, indent=2))
    print(f"results: {out}")


if __name__ == "__main__":
    main()
