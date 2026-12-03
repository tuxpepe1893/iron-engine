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
import selectors
import shutil
import struct
import subprocess
import sys
import tempfile
import time
import zlib
from pathlib import Path
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parents[2]
LAUNCHER = ROOT / "misc/iron/cli/iron"

EXIT = {"ok": 0, "error": 1, "usage": 2, "not_found": 3, "no_project": 4, "unavailable": 5, "child_failed": 6, "timeout": 7}


class Runner:
    def __init__(self, engine, env, verbose):
        self.engine = engine
        self.env = env
        self.verbose = verbose
        self.passed = []
        self.failed = []
        self.skipped = []

    # ------------------------------------------------------------------ invocation

    def iron(self, *args, cwd=None, stdin=None, expect="ok", timeout=600):
        """Runs `iron <args>` through the launcher and returns the envelope. `expect` is an error code, or "ok"."""
        started = time.monotonic()
        proc = subprocess.run(
            [str(LAUNCHER), *[str(a) for a in args]],
            cwd=cwd,
            env=self.env,
            input=stdin,
            capture_output=True,
            text=True,
            timeout=timeout,
        )
        lines = [line for line in proc.stdout.splitlines() if line.strip()]
        if self.verbose:
            print(f"  $ iron {' '.join(map(str, args))}  ({time.monotonic() - started:.1f}s, exit {proc.returncode})")
        assert lines, f"iron {args}: no stdout (exit {proc.returncode})\nstderr:\n{proc.stderr[-2000:]}"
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
            assert proc.returncode == env["error"]["exit_code"], f"exit {proc.returncode} != envelope {env['error']['exit_code']}"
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
            print(f"FAIL {name}: {error}")
            return
        self.passed.append(name)
        print(f"PASS {name} ({time.monotonic() - started:.1f}s)")


class SkipStep(Exception):
    pass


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
        length = struct.unpack(">I", data[pos:pos + 4])[0]
        kind, body = data[pos + 4:pos + 8], data[pos + 8:pos + 8 + length]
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
        row = bytearray(raw[y * (stride + 1) + 1:(y + 1) * (stride + 1)])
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
    return width, height, lambda x, y: tuple(rows[y][x * channels:(x + 1) * channels])


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--engine", type=Path, default=Path(os.environ.get("IRON_ENGINE", "/Applications/Iron Engine.app/Contents/MacOS/iron-engine")), help="Engine binary with the iron_cli module (C# build for exec; default: $IRON_ENGINE, else the installed app).")
    parser.add_argument("--tests-binary", type=Path, help="A tests=yes build for `iron test engine` (optional).")
    parser.add_argument("--nuget-packages", type=Path, help="Private NUGET_PACKAGES directory (default: $NUGET_PACKAGES, else a temporary one).")
    parser.add_argument("--keep", action="store_true", help="Keep the temporary project.")
    parser.add_argument("--allow-missing-panorama", action="store_true",
                        help="Accept a build without the Panorama module (the ui step then only checks the 'unavailable' answers).")
    parser.add_argument("--verbose", action="store_true")
    args = parser.parse_args()

    engine = args.engine.resolve()
    if not engine.is_file():
        parser.error(f"engine not found: {engine}")
    workdir = Path(tempfile.mkdtemp(prefix="iron-cli-test-"))
    env = dict(os.environ)
    env["IRON_ENGINE"] = str(engine)
    env["NUGET_PACKAGES"] = str(args.nuget_packages.resolve() if args.nuget_packages else Path(env.get("NUGET_PACKAGES") or workdir / "nuget"))
    env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
    env["DOTNET_NOLOGO"] = "1"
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
        text = subprocess.run([str(LAUNCHER), "help", "scene", "tree"], env=env, capture_output=True, text=True, cwd=workdir)
        assert text.returncode == 0 and text.stdout.startswith("iron scene tree"), text.stdout[:200]
        overview = subprocess.run([str(LAUNCHER), "--text", "help"], env=env, capture_output=True, text=True, cwd=workdir)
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

    def project_group():
        created = r.iron("project", "create", project, "--name", "CLI Test", "--csharp", cwd=workdir)["result"]
        assert created["csharp"] and (project / "project.iron").is_file() and (project / "CLITest.csproj").is_file(), created
        # Resolve Godot.NET.Sdk and GodotSharp from the engine under test, not from the user-level NuGet sources (which
        # may point at an installed engine with different packages).
        feed = engine.parent / "GodotSharp/Tools/nupkgs"
        if feed.is_dir():
            (project / "NuGet.Config").write_text(
                f'<configuration><packageSources><clear/><add key="Iron" value="{escape(str(feed))}"/>'
                '<add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>\n')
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
        added = r.iron("project", "input", "add", "jump", "--key", "Space", "--mouse-button", "left", "--deadzone", "0.4", cwd=project)["result"]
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
        r.iron("scene", "add-node", "res://levels/level.tscn", "MeshInstance3D", "--name", "Mesh", "--parent", "Player",
              "--props", '{"mesh": {"$type": "BoxMesh", "properties": {"size": "Vector3(2, 1, 1)"}}}', cwd=project)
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

        r.iron("resource", "create", "res://materials/red.tres", "StandardMaterial3D", "--props", '{"albedo_color": "Color(1, 0, 0, 1)"}', cwd=project)
        r.iron("resource", "set", "res://materials/red.tres", "metallic", "0.5", cwd=project)
        info = r.iron("resource", "info", "res://materials/red.tres", cwd=project)["result"]
        values = {p["name"]: p["value"] for p in info["properties"]}
        assert values["metallic"] == 0.5 and values["albedo_color"]["arguments"] == [1.0, 0.0, 0.0, 1.0], info
        listed = {x["path"] for x in r.iron("resource", "list", "--type", "Material", cwd=project)["result"]["resources"]}
        assert "res://materials/red.tres" in listed, listed

    r.step("scene/node/resource: new, add-node, set, get, tree, instance, save, remove-node, list, inline resources", scenes)

    # ------------------------------------------------------------------ class reference and engine API

    def reflection():
        bodies = r.iron("class", "list", "--inherits", "PhysicsBody3D", cwd=workdir)["result"]["classes"]
        assert "CharacterBody3D" in bodies, bodies
        info = r.iron("class", "info", "CharacterBody3D", cwd=workdir)["result"]
        assert any(m["name"] == "move_and_slide" for m in info["methods"]), info["methods"][:3]
        doc = r.iron("doc", "Node3D.position", cwd=workdir)
        assert doc["result"]["matches"][0]["kind"] == "property", doc
        assert "logs" not in doc, doc.get("logs")
        assert r.iron("api", "call", "OS", "get_name", cwd=workdir)["result"] in ("macOS", "Linux", "Windows", "FreeBSD")
        assert r.iron("api", "get", "Engine", "physics_ticks_per_second", cwd=workdir)["result"] == 60
        r.iron("api", "call", "OS", "no_such_method", cwd=workdir, expect="not_found")
        singletons = r.iron("api", "singletons", cwd=workdir)["result"]
        assert "Engine" in singletons, singletons
        # Errors carry the engine_api error code, not a guess from the message.
        r.iron("api", "call", "NoSuchTarget", "x", cwd=workdir, expect="not_found")
        r.iron("api", "get", "node:/root/Nope", "name", cwd=workdir, expect="not_found")
        # One-shot stepping, scene tree introspection and the (absent) game context.
        # Every `iron api` call is a new engine process, so the frame counters start from zero each time.
        stepped = r.iron("api", "step", "--frames", "3", cwd=workdir)["result"]
        assert stepped["iterations"] == 3 and stepped["process_frames"] >= 3 and not stepped["quit_requested"], stepped
        tree = r.iron("api", "tree", "--depth", "1", cwd=workdir)["result"]
        assert tree["name"] == "root" and tree["class"] == "Window", tree
        found = r.iron("api", "find", "--class", "Window", cwd=workdir)["result"]
        assert found["count"] >= 1 and found["nodes"][0]["path"] == "/root", found
        r.iron("api", "call", "--context", "game", "OS", "get_name", cwd=project if project.exists() else workdir, expect="not_found")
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
        built = r.iron("build", cwd=project, timeout=900)["result"]
        assert built["assembly_exists"] and built["error_count"] == 0, built
        static = r.iron("exec", "--script", "res://scripts/Tools.cs", "--method", "Add", "--args", "[2, 40]", cwd=project)["result"]
        assert static["return"] == 42 and static["kind"] == "static", static
        instance = r.iron("exec", "--script", "res://scripts/Tools.cs", "--method", "Describe", cwd=project)["result"]
        assert instance["kind"] == "instance" and "inside_tree=True count=3" in instance["return"], instance
        info = r.iron("exec", "--script", "res://scripts/Tools.cs", "--method", "Info", "--args", "[7]", cwd=project)["result"]
        assert info["return"] == {"x": 7, "v": {"$type": "Vector3", "arguments": [1.0, 2.0, 3.0]}}, info
        r.iron("exec", "--script", "res://scripts/Tools.cs", "--method", "Missing", cwd=project, expect="not_found")
        (project / "scripts/Broken.cs").write_text(BROKEN_CS)
        failed = r.iron("build", cwd=project, expect="build_failed", timeout=900)["result"]
        errors = [d for d in failed["diagnostics"] if d["severity"] == "error"]
        warnings = [d for d in failed["diagnostics"] if d["severity"] == "warning"]
        assert errors and errors[0]["code"] == "CS0029" and errors[0]["file"].endswith("Broken.cs") and errors[0]["line"] == 6, failed["diagnostics"]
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
            'offset_left = 100.0\noffset_top = 60.0\noffset_right = 300.0\noffset_bottom = 200.0\ncolor = Color(0.1, 0.9, 0.2, 1)\n')
        r.iron("render", "res://nope.tscn", workdir / "x.png", cwd=project, expect="not_found")
        r.iron("render", "res://render_2d.tscn", workdir / "x.png", "--size", "0x0", cwd=project, expect="usage")
        png = workdir / "render_2d.png"
        if not env.get("DISPLAY") and sys.platform.startswith("linux"):
            failed = r.iron("render", "res://render_2d.tscn", png, cwd=project, expect="unavailable")
            assert "display" in failed["error"]["message"].lower(), failed
            raise SkipStep("no DISPLAY: checked the clean 'unavailable' answer only (run under xvfb-run to render)")
        done = r.iron("render", "res://render_2d.tscn", png, "--size", "320x180", cwd=project, timeout=300)["result"]
        assert done["size"]["arguments"] == [320, 180] and not done["uniform"], done
        width, height, pixel = read_png(png)
        assert (width, height) == (320, 180), (width, height)
        colors = {pixel(x, y)[:3] for x in range(0, width, 20) for y in range(0, height, 20)}
        assert len(colors) >= 2, f"the render is a single colour: {colors}"
        # 3D too: a lone mesh gets a camera and a light.
        r.iron("scene", "new", "res://render_3d.tscn", "--root-type", "Node3D", cwd=project)
        r.iron("scene", "add-node", "res://render_3d.tscn", "MeshInstance3D", "--name", "Box",
              "--props", '{"mesh": {"$type": "BoxMesh", "properties": {"size": "Vector3(2, 2, 2)"}}}', cwd=project)
        png3d = workdir / "render_3d.png"
        done3d = r.iron("render", "res://render_3d.tscn", png3d, "--size", "320x180", "--frames", "8", cwd=project, timeout=300)["result"]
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
        created = r.iron("script", "new", "res://scripts/Hero.cs", "--base", "CharacterBody3D", "--template", "basic-movement", cwd=project)["result"]
        assert created["class"] == "Hero" and created["template"] == "basic-movement", created
        hero = (project / "scripts/Hero.cs").read_text()
        assert "public partial class Hero : CharacterBody3D" in hero and "MoveAndSlide" in hero, hero
        original = hero
        r.iron("script", "new", "scripts/Hero", "--base", "CharacterBody3D", cwd=project, expect="already_exists")
        assert (project / "scripts/Hero.cs").read_text() == original, "an existing script must never be overwritten"
        r.iron("script", "new", "res://scripts/Ghost.cs", "--base", "NoSuchClass", cwd=project, expect="not_found")
        missing = r.iron("script", "new", "res://scripts/Ghost.cs", "--template", "nope", cwd=project, expect="not_found")
        assert missing["error"]["details"]["available"], missing
        r.iron("script", "new", "res://scripts/Bad Name.cs", cwd=project, expect="invalid_value")
        r.iron("script", "new", "res://scripts/Ghost.gd", cwd=project, expect="usage")
        # A res:// path must not climb out of the project (nor must scene new).
        r.iron("script", "new", "res://../Escape.cs", cwd=project, expect="usage")
        r.iron("scene", "new", "res://../Escape.tscn", cwd=project, expect="invalid_value")
        assert not (project.parent / "Escape.cs").exists() and not (project.parent / "Escape.tscn").exists(), "path escaped the project"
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

    # ------------------------------------------------------------------ shell and batch

    def shell():
        if not project.exists():
            raise SkipStep("no project")
        proc = subprocess.Popen([str(LAUNCHER), "shell", "--hello"], cwd=project, env=env, stdin=subprocess.PIPE,
                                stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True, bufsize=1)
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
            ask({"id": 8, "command": "api set", "args": {"target": handle, "property": "position", "value": "Vector3(4, 5, 6)"}})
            got = ask({"id": 9, "command": "api get", "args": {"target": handle, "property": "position"}})
            assert got["result"]["arguments"] == [4.0, 5.0, 6.0], got
            ask({"id": 10, "command": "api release", "args": {"handle": handle}})
            if state.get("csharp") and (project / "scripts/Tools.cs").exists():
                first = ask({"id": 11, "command": "exec", "args": {"script": "res://scripts/Tools.cs", "method": "Greet", "args": '["a"]'}})
                assert first["result"]["return"] == "VERSION_A a", first
                (project / "scripts/Tools.cs").write_text(TOOLS_CS.replace("VERSION_A", "VERSION_B"))
                built = ask({"id": 12, "command": "build"}, timeout=900)
                assert built["ok"], built
                second = ask({"id": 13, "command": "exec", "args": {"script": "res://scripts/Tools.cs", "method": "Greet", "args": '["a"]'}})
                assert second["result"]["return"] == "VERSION_B a", second
                assert second["result"]["mode"] == "child", second  # The warm process cannot reload C#: a fresh child ran it.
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
        requests.write_text("\n".join([
            "# comments and blank lines are ignored",
            "",
            '["version"]',
            '{"id": "s", "command": "scene list"}',
            "class info NoSuchClass",
            '{"command": "project info"}',
        ]) + "\n")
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
        ran = r.iron("run", "--headless", "--scene", "res://levels/level.tscn", "--quit-after", "5", "--", "--custom-arg", cwd=project, timeout=300)["result"]
        assert ran["command_line"][-2:] == ["--", "--custom-arg"], ran
        editor = r.iron("editor", "--wait", "--headless", "--quit-after", "30", "--timeout", "300", cwd=project, timeout=400)["result"]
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
        r.iron("scene", "new", "res://tests/TestRunner.tscn", "--root-type", "Node", "--script", "res://tests/TestRunner.cs", cwd=project)
        result = r.iron("test", "project", "--timeout", "300", cwd=project, expect="tests_failed", timeout=400)["result"]
        assert result["convention"] == "TestRunner", result
        tests = result["tests"]
        assert (tests["passed"], tests["failed"]) == (1, 1), tests
        assert tests["failures"][0]["name"] == "broken_thing", tests

    r.step("test project: TestRunner convention, PASS/FAIL parsing", project_tests)

    def engine_tests():
        if args.tests_binary:
            result = r.iron("test", "engine", "--binary", args.tests_binary.resolve(), "--case", "*IronCLI*", cwd=workdir, timeout=900)["result"]
            cases = result["counts"]["test_cases"]
            assert cases["failed"] == 0 and cases["passed"] > 0, result
        else:
            r.iron("test", "engine", "--case", "*IronCLI*", cwd=workdir, expect="unavailable")
            raise SkipStep("no --tests-binary: checked the clean 'unavailable' answer only")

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
            raise SkipStep(f"--pack export passed; full export skipped: no export templates in {presets['templates_dir']}")
        full = r.iron("export", "macOS", workdir / "out/game.zip", "--debug", cwd=project, timeout=1800)["result"]
        assert full["output_exists"], full

    r.step("export: presets, --pack, template export", exports)

    # ------------------------------------------------------------------ Panorama UI

    def ui():
        # Exercises the real Panorama module (modules/panorama), not stand-in classes: the layout, CSS and script
        # below only work when PanoramaServer/PanoramaView are the module's own.
        (workdir / "menu.css").write_text(
            "#root { width: 100%; height: 100%; background-color: #000000; }\n"
            "#play { x: 0px; y: 0px; width: 160px; height: 90px; background-color: #ff0000; }\n")
        (workdir / "menu.js").write_text("$('#play').AddClass('scripted');\n")
        layout = workdir / "menu.xml"
        layout.write_text('<root>\n  <styles><include src="menu.css" /></styles>\n  <scripts><include src="menu.js" /></scripts>\n'
                          '  <Panel id="root">\n    <Panel id="play" class="button">\n      <Label id="caption" text="Play" />\n'
                          '    </Panel>\n  </Panel>\n</root>\n')
        probe = subprocess.run([str(LAUNCHER), "ui", "types"], env=env, capture_output=True, text=True, cwd=workdir)
        envelope = json.loads(probe.stdout.strip().splitlines()[-1])
        if not envelope["ok"]:
            # Without the module every ui command answers the same way, exit 5.
            assert envelope["error"]["code"] == "unavailable" and probe.returncode == 5, envelope
            assert envelope["error"]["message"] == "panorama module not available", envelope
            for command in (["ui", "css"], ["ui", "jsapi"], ["ui", "validate", layout], ["ui", "dump", layout],
                            ["ui", "eval", layout, "1"], ["ui", "render", layout, workdir / "menu.png"],
                            ["ui", "install-menus"]):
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
        broken.write_text("<root><Panel id=\"a\"></root>\n")
        report = r.iron("ui", "validate", broken, cwd=workdir, expect="failed")
        assert report["result"]["errors"], report
        dumped = r.iron("ui", "dump", layout, "--size", "640x360", cwd=workdir)["result"]
        tree = json.dumps(dumped["tree"])
        for needle in ('"play"', '"caption"', '"Label"', '"scripted"'):
            assert needle in tree, f"{needle} not in dump: {tree[:1500]}"
        assert not dumped["errors"], dumped["errors"]
        assert r.iron("ui", "eval", layout, "1 + 1", cwd=workdir)["result"]["value"] == 2
        clicked = r.iron("ui", "eval", layout, "$('#play').AddClass('picked'); $('#play').BHasClass('scripted')",
                        "--query", ".picked", cwd=workdir)["result"]
        assert clicked["value"] is True and [p.get("id") for p in clicked["query"]] == ["play"], clicked
        png = workdir / "menu.png"
        rendered = r.iron("ui", "render", layout, png, "--size", "320x180", cwd=workdir, timeout=300)["result"]
        assert png.is_file() and rendered["size"]["arguments"] == [320, 180], rendered
        width, height, pixel = read_png(png)
        assert (width, height) == (320, 180), (width, height)
        red, black = pixel(40, 40), pixel(300, 160)
        assert red[0] > 200 and red[1] < 60 and red[2] < 60, f"#play should be red at (40, 40): {red}"
        assert max(black[:3]) < 60, f"the root should be black at (300, 160): {black}"

        # The menu kit installs into the project; PanoramaGameMenu only reads overrides from res://ui/menus.
        if not project.exists():
            return
        kit_files = {"main_menu.html", "pause_menu.html", "settings.html", "loading.html", "credits.html", "theme.css", "menu.js"}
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
        assert (project / "other_menus" / "main_menu.html").is_file() and "res://ui/menus" in elsewhere.get("warning", ""), elsewhere

    r.step("ui: Panorama validate/dump/eval/render/types/css/jsapi/install-menus", ui)

    # ------------------------------------------------------------------ MCP

    def mcp():
        proc = subprocess.Popen([str(LAUNCHER), "mcp"], cwd=project if project.exists() else workdir, env=env,
                                stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True, bufsize=1)
        try:
            init = {"jsonrpc": "2.0", "id": 1, "method": "initialize",
                    "params": {"protocolVersion": "2024-11-05", "capabilities": {}, "clientInfo": {"name": "iron-cli-test", "version": "1"}}}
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
