#!/usr/bin/env python3
"""Exports a 3D C# project for Linux and checks that the exported game renders 3D with Borealis.

Writes a throwaway C# project with the scene of run_borealis_render_test.py (sky, floor, three objects, shadow), exports it
with the headless editor (`--export-debug "Linux"`) using a template_debug build (or template_release with --release), runs the
exported game under Xvfb with a relative `--write-movie` path (it must resolve against the working directory, not res://) and
asserts the same pixels as run_borealis_render_test.py. A second run with a movie path in a missing directory must fail without
material errors (issue #266). It also checks the
layout of the export (`<data folder>/Borealis` with Iron.Borealis.dll, the shaders and the Slang libraries), that the game
registered the renderer and printed no errors, and (variant `--embed`) that a game whose .NET assemblies are embedded in the
pack extracts the renderer next to them.

Needs: the editor build (bin/GodotSharp laid out by build_assemblies.py, Godot.NET.Sdk in bin/GodotSharp/Tools/nupkgs), a Linux
export template built with `scons platform=linuxbsd target=template_debug` (module mono on, same options as the editor;
--template, $IRON_TEMPLATE or bin/iron.linuxbsd.template_debug.*.mono), the .NET SDK, Xvfb (or an X display in $DISPLAY) and a
Vulkan ICD (lavapipe: VK_ICD_FILENAMES is defaulted below).
Zink: `--rendering-driver vulkan --env LIBGL_ALWAYS_SOFTWARE=1`. When no template is available the test prints SKIP and exits 0.

`--check-missing` also runs the exported game with its Borealis folder removed: it must keep running and print one clear
error that 3D is not drawn.
"""

import argparse
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

from engine_defaults import default_engine
from run_borealis_render_test import HEIGHT, SCENE, WIDTH, check

ROOT = Path(__file__).resolve().parents[2]
DEFAULT_ENGINE = ROOT / "bin" / "iron.linuxbsd.editor.x86_64.mono"
PROJECT_NAME = "BorealisExportTest"

PROJECT = f"""config_version=5

[application]
config/name="{PROJECT_NAME}"
run/main_scene="res://main.tscn"
config/features=PackedStringArray("4.8", "C#", "GL Compatibility")

[dotnet]
project/assembly_name="{PROJECT_NAME}"

[display]
window/size/viewport_width={WIDTH}
window/size/viewport_height={HEIGHT}

[rendering]
renderer/rendering_method="gl_compatibility"
"""

CSPROJ = """<Project Sdk="Godot.NET.Sdk/4.8.0-iron.0.2.0">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <EnableDynamicLoading>true</EnableDynamicLoading>
    <IronGameplay>true</IronGameplay>
  </PropertyGroup>
</Project>
"""

MAIN_CS = """using Godot;
using Iron.Gameplay;

public partial class Main : Node3D
{
    private interface IStartup : ISceneEvent<IStartup> { void Start(); }

    private partial class Listener : Component, IStartup
    {
        public bool Received { get; private set; }
        public void Start() => Received = true;
    }

    private partial class Probe : Component
    {
        [RequireComponent] public Listener Target { get; private set; }

        protected override void OnFixedUpdate()
        {
            GameObject.RunEvent<IStartup>(component => component.Start());
            if (Target?.Received == true && GameObject.Tags.Has("export") && Components.Get<Probe>() == this
                && PhysicsServer2D.Singleton.GetClass() == "Box2DPhysicsServer2D"
                && PhysicsServer3D.Singleton.GetClass() == "Box3DPhysicsServer3D")
                GD.Print("BOREALIS_EXPORT_GAMEPLAY_READY");
            Enabled = false;
        }
    }

    private WheelJoint3D _joint;
    private int _steps;

    public override void _PhysicsProcess(double delta)
    {
        if (++_steps == 1)
        {
            var chassis = new StaticBody3D { Name = "Chassis", Position = Vector3.Up * 100 };
            var wheel = new RigidBody3D { Name = "Wheel", GravityScale = 0 };
            wheel.AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = 0.4f } });
            AddChild(chassis);
            AddChild(wheel);
            wheel.SetParent(chassis, keepWorldPosition: false);
            if (wheel.GetParent() != chassis || !wheel.GlobalPosition.IsEqualApprox(chassis.GlobalPosition))
                throw new System.Exception("Local reparent failed");
            _joint = new WheelJoint3D {
                NodeA = "..", NodeB = "../Wheel", SpinMotorEnabled = true, SpinMotorSpeed = 6
            };
            chassis.AddChild(_joint);
        }
        if (_steps == 10 && Box3D.WheelJointTryGetState(_joint.GetRid(), out var state)
            && state.Live && Mathf.Abs(state.ActualSpinSpeed - 6) < 0.25f)
            GD.Print("BOREALIS_EXPORT_WHEEL_READY");
    }

    public override void _Ready()
    {
        Tags.Add("export");
        this.AddComponent<Probe>();
        GD.Print("BOREALIS_EXPORT_CSHARP_READY");
    }
}
"""

PRESETS = """[preset.0]

name="Linux"
platform="Linux"
runnable=true
export_filter="all_resources"
include_filter=""
exclude_filter=""
export_path=""

[preset.0.options]

custom_template/{kind}="{template}"
binary_format/embed_pck=false
binary_format/architecture="x86_64"
dotnet/embed_build_outputs={embed}
"""


def find_template(argument, kind="debug"):
    if argument:
        return argument
    if os.environ.get("IRON_TEMPLATE"):
        return Path(os.environ["IRON_TEMPLATE"])
    found = sorted((ROOT / "bin").glob(f"iron.linuxbsd.template_{kind}.*.mono"), key=lambda p: p.stat().st_mtime)
    return found[-1] if found else None


def run(command, env, timeout, cwd=None):
    result = subprocess.run(
        [str(c) for c in command],
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
        timeout=timeout,
        env=env,
        cwd=cwd,
    )
    return result.returncode, result.stdout


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--engine", type=Path, default=default_engine(DEFAULT_ENGINE), help="Iron Engine editor binary")
    parser.add_argument("--template", type=Path, help="Linux export template (default: $IRON_TEMPLATE, else bin/)")
    parser.add_argument("--release", action="store_true", help="Use template_release and the ExportRelease configuration")
    parser.add_argument("--rendering-driver", default="opengl3", help="rendering driver of the exported game")
    parser.add_argument("--env", action="append", default=[], metavar="KEY=VALUE", help="environment variable for the exported game (repeatable)")
    parser.add_argument("--embed", action="store_true", help="embed the .NET build outputs (and Borealis) in the pack")
    parser.add_argument("--check-missing", action="store_true", help="also run the game without its Borealis folder")
    parser.add_argument("--keep", type=Path, help="keep the export here (uses a fresh subdirectory if nonempty)")
    parser.add_argument("--out", type=Path, help="copy the checked frame to this PNG file")
    args = parser.parse_args()

    kind = "release" if args.release else "debug"
    template = find_template(args.template, kind)
    if template is None or not Path(template).is_file():
        print(
            f"SKIP: no Linux export template. Build one with `scons platform=linuxbsd target=template_{kind} tests=no` "
            "(same options as the editor), then pass --template or set IRON_TEMPLATE "
            f"(looked for {template or ROOT / 'bin' / ('iron.linuxbsd.template_' + kind + '.*.mono')})."
        )
        return 0
    template = Path(template).resolve()
    engine = args.engine.resolve()
    if not engine.is_file():
        print(f"engine binary not found: {engine}", file=sys.stderr)
        return 2
    nupkgs = engine.parent / "GodotSharp" / "Tools" / "nupkgs"
    if not nupkgs.is_dir():
        print(f"SKIP: {nupkgs} is missing (build the C# assemblies: modules/mono/build_scripts/build_assemblies.py).")
        return 0
    if shutil.which("dotnet") is None:
        print("SKIP: the .NET SDK (dotnet) is not on PATH.")
        return 0

    env = dict(os.environ)
    env.setdefault("VK_ICD_FILENAMES", "/usr/share/vulkan/icd.d/lvp_icd.json")
    env.setdefault("DOTNET_CLI_TELEMETRY_OPTOUT", "1")
    env.setdefault("DOTNET_NOLOGO", "1")

    xvfb = None
    if not env.get("DISPLAY"):
        if shutil.which("Xvfb") is None:
            print("SKIP: no X display and no Xvfb.")
            return 0
        # Ask Xvfb for a free display and wait until it is ready before starting the export.
        from test_borealis_editor import start_xvfb
        xvfb, display = start_xvfb((1280, 720))
        env["DISPLAY"] = display

    failures = []

    def expect(condition, message):
        print(("ok   " if condition else "FAIL ") + message)
        if not condition:
            failures.append(message)

    tmp_context = tempfile.TemporaryDirectory(prefix="iron_borealis_export_") if not args.keep else None
    work = Path(tmp_context.name) if tmp_context else args.keep.resolve()
    try:
        work.mkdir(parents=True, exist_ok=True)
        if args.keep and any(work.iterdir()):
            # Avoid stale same-version packages and preserve earlier exports and frames.
            work = Path(tempfile.mkdtemp(prefix=f"{kind}_", dir=work))
            print(f"Keeping export in {work}")
        # A private package cache: the global one may hold a GodotSharp of the same version from another build, whose
        # native callback table differs from this engine's (the exported game would call a null function).
        env["NUGET_PACKAGES"] = str(work / "packages")
        project = work / "project"
        project.mkdir(exist_ok=True)
        export = work / "export"
        export.mkdir(exist_ok=True)
        (project / "project.iron").write_text(PROJECT)
        (project / "main.tscn").write_text(
            SCENE.replace('[node name="Main" type="Node3D"]', '[node name="Main" type="Node3D"]\nscript = ExtResource("1")')
            .replace("[gd_scene load_steps=14 format=3]", '[gd_scene load_steps=15 format=3]\n\n[ext_resource type="Script" path="res://Main.cs" id="1"]')
        )
        (project / "Main.cs").write_text(MAIN_CS)
        (project / f"{PROJECT_NAME}.csproj").write_text(CSPROJ)
        # The export requires a solution file; reuse the smoke project's.
        (project / f"{PROJECT_NAME}.sln").write_text(
            (ROOT / "misc/iron/smoke/IronSmoke.sln").read_text().replace("IronSmoke", PROJECT_NAME)
        )
        (project / "NuGet.Config").write_text(
            '<configuration><packageSources><clear/>'
            f'<add key="Iron" value="{nupkgs}"/>'
            # The self-contained publish needs the .NET runtime packs, which only nuget.org has.
            '<add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources>'
            '<packageSourceMapping><clear/><packageSource key="Iron"><package pattern="Godot*"/></packageSource>'
            '<packageSource key="NuGet"><package pattern="*"/></packageSource></packageSourceMapping></configuration>\n'
        )
        (project / "export_presets.cfg").write_text(
            PRESETS.format(kind=kind, template=template.as_posix(), embed=str(args.embed).lower())
        )
        # Portable editor state keeps imports, settings and build logs local to this run.
        editor_dir = work / "editor"
        editor_dir.mkdir(exist_ok=True)
        staged = editor_dir / engine.name
        shutil.copy2(engine, staged)
        for name in ("GodotSharp",):
            link = editor_dir / name
            if not link.exists():
                link.symlink_to(engine.parent / name, target_is_directory=True)
        (editor_dir / "_sc_").touch()

        code, output = run(["dotnet", "build", project / f"{PROJECT_NAME}.csproj"], env, 600)
        if code != 0:
            print(output)
            print("dotnet build of the test project failed", file=sys.stderr)
            return 1
        code, output = run([staged, "--headless", "--editor", "--path", project, "--import", "--quit"], env, 600)
        game = export / "game.x86_64"
        code, output = run([staged, "--headless", "--path", project, f"--export-{kind}", "Linux", game], env, 900)
        print(output[-3000:])
        expect(code == 0 and game.is_file(), f"headless export succeeded (exit {code})")
        if failures:
            return 1
        expect("ERROR:" not in output and "Failed to build" not in output, "export output has no errors")
        data = export / f"data_{PROJECT_NAME}_linuxbsd_x86_64"
        if args.embed:
            expect(not data.exists(), "embedded export has no data folder next to the game")
            expect(any(export.glob("*.pck")), "the pack exists")
        else:
            runtime = data / "licenses" / "dotnet" / "runtime"
            for name in ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"):
                expect((runtime / name).is_file(), f".NET runtime {name} included")
            borealis = data / "Borealis"
            expect((borealis / "Iron.Borealis.dll").is_file(), f"{borealis.relative_to(work)}/Iron.Borealis.dll was exported")
            expect((borealis / "Borealis.dll").is_file(), "Borealis.dll was exported")
            expect(any((borealis / "game").rglob("*.shader")), "the shaders (game/) were exported")
            expect(
                (borealis / "game" / "bin" / "linuxsteamrt64" / "libslang-compiler.so").is_file(),
                "the Slang libraries (game/bin/linuxsteamrt64) were exported",
            )
            expect((data / f"{PROJECT_NAME}.dll").is_file(), "the project assembly was exported")

        def run_game(extra_env=None, movie=True):
            frames = work / "frames"
            shutil.rmtree(frames, ignore_errors=True)
            frames.mkdir()
            # A relative --write-movie path is relative to the working directory (not to res://, issue #266).
            command = [game, "--rendering-driver", args.rendering_driver, "--audio-driver", "Dummy", "--write-movie", "frames/frame.png", "--quit-after", "30", "--fixed-fps", "30"]
            run_env = dict(env)
            run_env.update(dict(item.split("=", 1) for item in args.env))
            run_env.update(extra_env or {})
            # A fresh user data dir so the shader cache is not shared with other runs.
            run_env["XDG_DATA_HOME"] = str(work / "xdg-data")
            shutil.rmtree(work / "xdg-data", ignore_errors=True)
            code, text = run(command, run_env, 900, cwd=work)
            return code, text, sorted(frames.glob("frame*.png"))

        code, output, pngs = run_game()
        expect(code == 0 and len(pngs) == 30, f"exported game ran and wrote {len(pngs)} frames (exit {code})")
        if code != 0 or not pngs:
            print(output)
            return 1
        expect("BOREALIS_EXPORT_CSHARP_READY" in output, "the C# script of the exported game ran")
        expect("BOREALIS_EXPORT_WHEEL_READY" in output, "a reparented Box3D wheel reached its target speed")
        expect("BOREALIS_EXPORT_GAMEPLAY_READY" in output, "the exported game resolved a component, dispatched an event and found tags and both Box servers")
        expect(f"Done recording movie at path: {work / 'frames' / 'frame.png'}" in output, "a relative --write-movie path was resolved against the working directory")
        if args.out:
            shutil.copyfile(pngs[-1], args.out)
        for failure in check(pngs[-1]):
            failures.append(failure)
        errors = [l for l in output.splitlines() if l.startswith("ERROR:") or "Borealis: no 3D renderer" in l]
        expect(not errors, "game output has no errors and Borealis was registered" + (": " + "; ".join(errors[:3]) if errors else ""))
        if failures:
            print(output)

        # A recording that cannot start (missing directory) must fail cleanly: no material errors from tearing the scene down
        # (issue #266). Only the two movie errors are expected.
        missing = work / "no_such_dir" / "frame.png"
        run_env = dict(env)
        run_env.update(dict(item.split("=", 1) for item in args.env))
        run_env["XDG_DATA_HOME"] = str(work / "xdg-data")
        code, output = run([game, "--rendering-driver", args.rendering_driver, "--audio-driver", "Dummy", "--write-movie", missing, "--quit-after", "30", "--fixed-fps", "30"], run_env, 900, cwd=work)
        errors = [l for l in output.splitlines() if l.startswith("ERROR:")]
        expect(code != 0 and any(str(missing) in l for l in errors), f"a movie that cannot start fails with an error naming the path (exit {code})")
        expect(not any("material" in l for l in errors), "a failed movie start leaves no material errors")
        if any("material" in l for l in errors):
            print(output)

        if args.check_missing and not args.embed:
            shutil.rmtree(data / "Borealis")
            code, output, pngs = run_game()
            expect(code == 0, f"game without the Borealis folder exits cleanly (exit {code})")
            lines = [l for l in output.splitlines() if "no 3D renderer" in l]
            expect(len(lines) == 1, f"one clear message that 3D is not drawn ({len(lines)} found)")
            expect(not any(w in output for w in ("Program crashed", "handle_crash")), "no crash")
            if len(lines) != 1:
                print(output)
    finally:
        if xvfb:
            xvfb.terminate()
            xvfb.wait(timeout=10)
            os.close(xvfb.display_pipe)
        if tmp_context:
            tmp_context.cleanup()
    if failures:
        print(f"{len(failures)} check(s) failed", file=sys.stderr)
        return 1
    print("Borealis export test passed")
    return 0


if __name__ == "__main__":
    sys.exit(main())
