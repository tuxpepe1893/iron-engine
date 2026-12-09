#!/usr/bin/env python3
"""Checks the `vulkan` and `metal` rendering drivers of the GLES3 renderer on Linux.

Iron has one renderer (GLES3 Compatibility). `--rendering-driver vulkan` creates the GL ES 3 context through Mesa
Zink on top of a Vulkan driver. This script runs the engine under Xvfb with the software Vulkan driver (lavapipe;
LIBGL_ALWAYS_SOFTWARE=1 is set by the script, the engine never sets it) and verifies:

  a. `--rendering-driver vulkan` renders the known scene and the log names the Zink backend.
  b. The pixel checks of run_borealis_render_test.py pass on vulkan and on opengl3.
  c. vulkan falls back to opengl3 with a warning (and no EGL error) when Vulkan is unusable (VK_DRIVER_FILES=/nonexistent,
     or no LIBGL_ALWAYS_SOFTWARE so that Mesa silently picks swrast) and the scene still renders.
  d. `--rendering-driver metal` is rejected on Linux.
  e. `--headless --rendering-driver vulkan` runs and reports the dummy driver.
  f. A project with rendering/gl_compatibility/driver.linuxbsd="vulkan" uses Zink.
  g. RenderingServer.get_video_adapter_backend() (through `iron doctor --render`, which runs the internal `__render-probe` command) reports the backend.
  h. Without rendering/gl_compatibility/fallback_to_native a failed vulkan start prints the real EGL error (it is only
     hidden when the engine falls back to OpenGL) and fails.
  j. `iron render --rendering-driver vulkan` reports the requested driver, the backend and the adapter, and with a
     forced fallback (VK_DRIVER_FILES=/nonexistent) fell_back is true with the engine's warning.
  i. After a successful vulkan start child processes do not inherit MESA_LOADER_DRIVER_OVERRIDE, and VK_DRIVER_FILES is
     back to what the user set (or unset when it came from rendering/gl_compatibility/vulkan_icd). A C# project
     prints the environment of an OS.Execute("/usr/bin/env") child. Skipped without dotnet or the engine's NuGet
     packages (bin/GodotSharp/Tools/nupkgs).

    misc/iron/test_rendering_drivers.py --engine bin/iron.linuxbsd.editor.x86_64.mono

Needs xvfb-run and Mesa with Zink and lavapipe (Ubuntu: mesa-vulkan-drivers, libegl-mesa0, libgl1-mesa-dri).
"""

import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path
from xml.sax.saxutils import quoteattr

sys.path.insert(0, str(Path(__file__).resolve().parent))
import run_borealis_render_test as render3d  # noqa: E402

SOFTWARE = {"LIBGL_ALWAYS_SOFTWARE": "1"}
ZINK_TEXT = "Vulkan (Zink)"
FALLBACK_TEXT = "Switching to OpenGL 3"

ICD_MANIFEST = Path("/usr/share/vulkan/icd.d/lvp_icd.json")

PROBE_CS = """using Godot;

public partial class EnvProbe : Node
{
    public override void _Ready()
    {
        GD.Print("PROBE_BACKEND=" + RenderingServer.GetVideoAdapterBackend());
        var output = new Godot.Collections.Array();
        OS.Execute("/usr/bin/env", System.Array.Empty<string>(), output);
        foreach (string line in ((string)output[0]).Split('\\n'))
        {
            GD.Print("CHILD_ENV " + line);
        }
        GetTree().Quit();
    }
}
"""

PROBE_SCENE = """[gd_scene load_steps=2 format=3]

[ext_resource type="Script" path="res://EnvProbe.cs" id="1"]

[node name="Main" type="Node"]
script = ExtResource("1")
"""

results: list[tuple[str, bool]] = []


def record(name, ok, detail=""):
    results.append((name, ok))
    print(("PASS " if ok else "FAIL ") + name + ((" - " + detail) if detail and not ok else ""))
    return ok


def render(engine, tmp, name, driver, env, extra_settings=""):
    """Runs the test scene; returns (exit code, output, last frame or None)."""
    project = Path(tmp) / name
    project.mkdir()
    render3d.write_project(project, extra_settings)
    frames = Path(tmp) / (name + "_frames")
    frames.mkdir()
    code, output = render3d.run_engine(engine, project, frames / "frame.png", driver, env)
    pngs = sorted(frames.glob("frame*.png"))
    return code, output, (pngs[-1] if pngs else None)


def engine_json(engine, args, env, timeout=120):
    """Runs the engine with `--cli __render-probe` style arguments and returns (exit code, output, last JSON envelope)."""
    command = [str(engine)] + args
    if "--background" in args and not os.environ.get("DISPLAY") and shutil.which("xvfb-run"):
        command = ["xvfb-run", "-a", "-s", "-screen 0 1280x720x24"] + command
    full_env = dict(os.environ)
    for key, value in env.items():
        if value is None:
            full_env.pop(key, None)
        else:
            full_env[key] = value
    result = subprocess.run(
        command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=timeout, env=full_env
    )
    envelope = None
    for line in result.stdout.splitlines():
        line = line.strip()
        if line.startswith("{") and line.endswith("}"):
            try:
                envelope = json.loads(line)
            except ValueError:
                pass
    return result.returncode, result.stdout, envelope


def write_csharp_probe(project, nupkgs, nuget_packages):
    """Writes a C# project whose main scene prints the backend and the environment of a child process."""
    version = next(nupkgs.glob("Godot.NET.Sdk.*.nupkg")).name[len("Godot.NET.Sdk.") : -len(".nupkg")]
    (project / "project.iron").write_text(
        'config_version=5\n\n[application]\nconfig/name="EnvProbe"\nrun/main_scene="res://main.tscn"\n\n'
        '[dotnet]\nproject/assembly_name="EnvProbe"\n\n[rendering]\nrenderer/rendering_method="gl_compatibility"\n'
    )
    (project / "EnvProbe.csproj").write_text(
        f'<Project Sdk="Godot.NET.Sdk/{version}">\n  <PropertyGroup>\n    <TargetFramework>net11.0</TargetFramework>\n'
        "    <EnableDynamicLoading>true</EnableDynamicLoading>\n  </PropertyGroup>\n</Project>\n"
    )
    (project / "NuGet.Config").write_text(
        '<?xml version="1.0" encoding="utf-8"?>\n<configuration>\n  <packageSources>\n    <clear />\n'
        f'    <add key="engine" value={quoteattr(str(nupkgs))} />\n    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />\n'
        "  </packageSources>\n</configuration>\n"
    )
    (project / "EnvProbe.cs").write_text(PROBE_CS)
    (project / "main.tscn").write_text(PROBE_SCENE)
    env = dict(os.environ, NUGET_PACKAGES=str(nuget_packages), DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1")
    dotnet = shutil.which("dotnet") or "/usr/share/dotnet/dotnet"
    result = subprocess.run(
        [dotnet, "build", "--nologo", "-v", "q"],
        cwd=project,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
        timeout=900,
        env=env,
    )
    return result.returncode, result.stdout


def run_probe(engine, project, env):
    """Runs the C# probe project on the vulkan driver; returns (exit code, output, {name: value} of the child environment)."""
    command = [
        str(engine),
        "--rendering-driver",
        "vulkan",
        "--audio-driver",
        "Dummy",
        "--path",
        str(project),
        "--quit-after",
        "60",
    ]
    if not os.environ.get("DISPLAY") and shutil.which("xvfb-run"):
        command = ["xvfb-run", "-a", "-s", "-screen 0 1280x720x24"] + command
    full_env = dict(os.environ)
    for key, value in env.items():
        if value is None:
            full_env.pop(key, None)
        else:
            full_env[key] = value
    result = subprocess.run(
        command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=300, env=full_env
    )
    child = {}
    for line in result.stdout.splitlines():
        if line.startswith("CHILD_ENV ") and "=" in line:
            name, _, value = line[len("CHILD_ENV ") :].partition("=")
            child[name] = value
    return result.returncode, result.stdout, child


def cli_render(engine, project, driver, env):
    """Runs `iron render` (a headless CLI process that starts a --background child) under Xvfb; returns (exit code, output, result dict)."""
    command = [str(engine), '--headless', '--audio-driver', 'Dummy', '--path', str(project), '--cli', '--format', 'json',
               'render', 'res://main.tscn', str(project / ('cli_' + driver + '.png')), '--size', '320x180', '--rendering-driver', driver]
    if not os.environ.get('DISPLAY') and shutil.which('xvfb-run'):
        command = ['xvfb-run', '-a', '-s', '-screen 0 1280x720x24'] + command
    full_env = dict(os.environ)
    for key, value in env.items():
        if value is None:
            full_env.pop(key, None)
        else:
            full_env[key] = value
    result = subprocess.run(command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=300, env=full_env)
    envelope = {}
    for line in result.stdout.splitlines():
        line = line.strip()
        if line.startswith('{') and line.endswith('}'):
            try:
                envelope = json.loads(line)
            except ValueError:
                pass
    return result.returncode, result.stdout, envelope.get('result') or {}


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument(
        "--engine",
        type=Path,
        default=Path(os.environ.get("IRON_ENGINE", render3d.DEFAULT_ENGINE)),
        help="Iron Engine editor binary (default: $IRON_ENGINE)",
    )
    args = parser.parse_args()
    engine = args.engine
    if not engine.exists():
        print(f"engine binary not found: {engine}", file=sys.stderr)
        return 2

    with tempfile.TemporaryDirectory(prefix="iron_rendering_drivers_") as tmp:
        # a + b: vulkan renders the known scene through Zink and passes the pixel checks.
        code, output, frame = render(engine, tmp, "vulkan", "vulkan", SOFTWARE)
        ok = code == 0 and frame is not None
        record("a. vulkan renders (exit 0 and a frame)", ok, f"exit {code}\n{output[-3000:]}")
        record("a. log names the Zink backend", ZINK_TEXT in output and "zink Vulkan" in output, output[-3000:])
        record("a. no fallback happened", FALLBACK_TEXT not in output, output[-3000:])
        if frame is not None:
            failures = render3d.check(frame)
            record("b. pixel checks pass on vulkan", not failures, "; ".join(failures))
        else:
            record("b. pixel checks pass on vulkan", False, "no frame")

        code, output, frame = render(engine, tmp, "opengl3", "opengl3", SOFTWARE)
        if frame is not None:
            failures = render3d.check(frame)
            record("b. pixel checks pass on opengl3", code == 0 and not failures, "; ".join(failures))
        else:
            record("b. pixel checks pass on opengl3", False, "no frame\n" + output[-3000:])
        record("b. opengl3 does not use Zink", ZINK_TEXT not in output)

        # c. fallbacks.
        for label, env in (
            ("VK_DRIVER_FILES=/nonexistent", dict(SOFTWARE, VK_DRIVER_FILES="/nonexistent")),
            (
                "no LIBGL_ALWAYS_SOFTWARE (Mesa picks swrast)",
                {
                    "LIBGL_ALWAYS_SOFTWARE": None,
                    "MESA_LOADER_DRIVER_OVERRIDE": None,
                    "VK_DRIVER_FILES": None,
                    "VK_ICD_FILENAMES": None,
                },
            ),
        ):
            code, output, frame = render(engine, tmp, "fallback", "vulkan", env)
            record(
                f"c. {label}: falls back with a warning",
                FALLBACK_TEXT in output and "Vulkan backend (Mesa Zink) is not available" in output,
                output[-3000:],
            )
            record(f"c. {label}: not on Zink after the fallback", ZINK_TEXT not in output.split(FALLBACK_TEXT)[-1])
            record(
                f"c. {label}: no EGL error besides the fallback warning",
                "egl_manager.cpp" not in output,
                output[-3000:],
            )
            if env.get("VK_DRIVER_FILES") == "/nonexistent":
                # Borealis draws 3D with its own Vulkan device, which this variable removes too: the engine keeps running
                # (2D and the clear color) and says why 3D is not drawn.
                ok = code == 0 and frame is not None and "Could not initialize the Borealis renderer" in output
                record(f"c. {label}: the engine runs on and reports that Borealis cannot draw 3D", ok, f"exit {code}\n{output[-3000:]}")
            else:
                ok = code == 0 and frame is not None and not render3d.check(frame)
                record(f"c. {label}: the scene still renders", ok, f"exit {code}\n{output[-3000:]}")
            shutil.rmtree(Path(tmp) / "fallback")
            shutil.rmtree(Path(tmp) / "fallback_frames")

        # d. metal is not offered on Linux.
        code, output, _ = engine_json(
            engine, ["--headless", "--audio-driver", "Dummy", "--rendering-driver", "metal", "--quit"], {}
        )
        record(
            "d. metal is rejected on Linux",
            code != 0 and "Unknown rendering driver 'metal'" in output,
            f"exit {code}\n{output[-2000:]}",
        )

        # e. headless runs and reports dummy.
        code, output, envelope = engine_json(
            engine,
            ["--headless", "--audio-driver", "Dummy", "--rendering-driver", "vulkan", "--cli", "__render-probe"],
            dict(SOFTWARE),
        )
        result = (envelope or {}).get("result") or {}
        record(
            "e. headless with vulkan reports the dummy driver",
            result.get("rendering_driver") == "dummy" and result.get("display_driver") == "headless",
            output[-2000:],
        )
        record("e. headless did not touch Zink", "zink" not in output.lower())

        # f. project setting.
        code, output, frame = render(
            engine, tmp, "setting", None, SOFTWARE, 'gl_compatibility/driver.linuxbsd="vulkan"\n'
        )
        record(
            'f. driver.linuxbsd="vulkan" in the project uses Zink',
            code == 0 and frame is not None and ZINK_TEXT in output and FALLBACK_TEXT not in output,
            f"exit {code}\n{output[-3000:]}",
        )

        # g. backend through the render probe (RenderingServer.get_video_adapter_backend).
        for driver, expected in (("vulkan", ZINK_TEXT), ("opengl3", "OpenGL")):
            code, output, envelope = engine_json(
                engine,
                ["--background", "--audio-driver", "Dummy", "--rendering-driver", driver, "--cli", "__render-probe"],
                dict(SOFTWARE),
            )
            result = (envelope or {}).get("result") or {}
            record(
                f"g. render probe on {driver} reports backend {expected!r}",
                result.get("backend") == expected
                and result.get("rendering_driver") == driver
                and bool(result.get("api_version"))
                and result.get("rendered") is True,
                json.dumps(result) + "\n" + output[-1500:],
            )

        # h. No fallback: the EGL error that explains the failure must not be hidden.
        code, output, frame = render(
            engine,
            tmp,
            "nofallback",
            "vulkan",
            dict(SOFTWARE, VK_DRIVER_FILES="/nonexistent"),
            "gl_compatibility/fallback_to_native=false\n",
        )
        record("h. no fallback: the start fails", code != 0 and frame is None, f"exit {code}\n{output[-3000:]}")
        record("h. no fallback: the EGL error is printed", "egl_manager.cpp" in output, output[-3000:])
        record("h. no fallback: no fallback warning", FALLBACK_TEXT not in output, output[-3000:])

        # i. The Zink environment is restored once the context exists.
        nupkgs = engine.resolve().parent / "GodotSharp" / "Tools" / "nupkgs"
        dotnet = shutil.which("dotnet") or "/usr/share/dotnet/dotnet"
        if not (
            nupkgs.is_dir()
            and any(nupkgs.glob("Godot.NET.Sdk.*.nupkg"))
            and Path(dotnet).exists()
            and ICD_MANIFEST.exists()
        ):
            print(f"SKIP i. child environment (needs dotnet, {nupkgs} and {ICD_MANIFEST})")
        else:
            project = Path(tmp) / "envprobe"
            project.mkdir()
            code, output = write_csharp_probe(project, nupkgs, Path(tmp) / "nuget-packages")
            built = record("i. the C# probe project builds", code == 0, output[-3000:])
            icd = str(ICD_MANIFEST)
            clean = {"MESA_LOADER_DRIVER_OVERRIDE": None, "VK_DRIVER_FILES": None, "VK_ICD_FILENAMES": None}
            cases = (
                ("rendering/gl_compatibility/vulkan_icd (VK_DRIVER_FILES unset)", dict(SOFTWARE, **clean), icd, None),
                ("VK_DRIVER_FILES set by the user", dict(SOFTWARE, **dict(clean, VK_DRIVER_FILES=icd)), "", icd),
            )
            for label, env, setting, expected_files in cases if built else ():
                path = project / "project.iron"
                base = path.read_text().split("[rendering]")[0]
                path.write_text(
                    base
                    + f'[rendering]\nrenderer/rendering_method="gl_compatibility"\ngl_compatibility/vulkan_icd="{setting}"\n'
                )
                code_run, output, child = run_probe(engine, project, env)
                record(
                    f"i. {label}: the parent runs on Zink",
                    code_run == 0 and "PROBE_BACKEND=" + ZINK_TEXT in output and FALLBACK_TEXT not in output,
                    output[-3000:],
                )
                record(
                    f"i. {label}: the child has no MESA_LOADER_DRIVER_OVERRIDE",
                    bool(child) and "MESA_LOADER_DRIVER_OVERRIDE" not in child,
                    "child has {!r}".format(child.get("MESA_LOADER_DRIVER_OVERRIDE")),
                )
                record(
                    f"i. {label}: the child VK_DRIVER_FILES is {expected_files!r}",
                    bool(child) and child.get("VK_DRIVER_FILES") == expected_files,
                    "child has {!r}".format(child.get("VK_DRIVER_FILES")),
                )

        # j. `iron render` reports the real backend and the fallback.
        project = Path(tmp) / 'clirender'
        project.mkdir()
        render3d.write_project(project)
        code, output, result = cli_render(engine, project, 'vulkan', SOFTWARE)
        record('j. iron render on vulkan reports requested driver, backend and adapter',
               code == 0 and result.get('requested_driver') == 'vulkan' and result.get('driver') == 'vulkan' and result.get('backend') == ZINK_TEXT
               and 'zink' in result.get('adapter', '').lower() and result.get('fell_back') is False, json.dumps(result) + '\n' + output[-1500:])
        code, output, result = cli_render(engine, project, 'vulkan', dict(SOFTWARE, VK_DRIVER_FILES='/nonexistent'))
        record('j. iron render with a forced fallback reports it',
               code == 0 and result.get('requested_driver') == 'vulkan' and result.get('driver') == 'opengl3' and result.get('fell_back') is True
               and result.get('backend') != ZINK_TEXT and 'Vulkan backend (Mesa Zink) is not available' in json.dumps(result.get('warnings')),
               json.dumps(result) + '\n' + output[-1500:])

    failed = [name for name, ok in results if not ok]
    print(f"{len(results) - len(failed)} of {len(results)} checks passed")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
