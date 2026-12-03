#!/usr/bin/env python3
"""Verify machine readable output stays clean when the .NET runtime cannot start.

The Iron CLI (`--cli`) prints JSON envelopes and the MCP server (`--mcp-server`) speaks JSON-RPC on stdout, so
nothing else may ever be written there, and no run may block on a message box. This test copies the engine binary
alone (no GodotSharp directory next to it), then also next to a valid GodotSharp directory with .NET made unfindable,
and checks for each of --mcp-server, --headless --editor and --cli that

  * every non-empty stdout line parses as JSON (or stdout is empty; the plain editor prints a version header, so for
    --headless --editor only the notice is checked), and
  * the .NET notice shows up on stderr only.

    misc/iron/test_cli_stdout_clean.py --engine bin/iron.linuxbsd.editor.x86_64.llvm.mono [--godot-sharp bin/GodotSharp]
"""

import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

from engine_defaults import default_engine

ROOT = Path(__file__).resolve().parents[2]
LAUNCHER = ROOT / "misc/iron/cli/iron"

NO_ASSEMBLIES_NOTICE = "Unable to find the .NET assemblies"
NO_RUNTIME_NOTICE = "Failed to load .NET runtime"

INITIALIZE = {
    "jsonrpc": "2.0",
    "id": 1,
    "method": "initialize",
    "params": {
        "protocolVersion": "2024-11-05",
        "capabilities": {},
        "clientInfo": {"name": "stdout-clean", "version": "1"},
    },
}


def path_without_dotnet(path):
    """PATH with every directory removed that contains a dotnet executable."""
    kept = []
    for directory in path.split(os.pathsep):
        if directory and not (Path(directory) / "dotnet").exists() and not (Path(directory) / "dotnet.exe").exists():
            kept.append(directory)
    return os.pathsep.join(kept)


def check_json_lines(label, stdout):
    for number, line in enumerate(stdout.splitlines(), 1):
        if not line.strip():
            continue
        try:
            json.loads(line)
        except ValueError as exception:
            raise AssertionError(f"{label}: stdout line {number} is not JSON ({exception}): {line[:200]!r}") from None


def run(label, command, env, stdin_text="", timeout=120, json_only=True):
    process = subprocess.run(
        command,
        env=env,
        input=stdin_text or None,
        stdin=None if stdin_text else subprocess.DEVNULL,
        text=True,
        capture_output=True,
        timeout=timeout,
    )
    print(
        f"  {label}: exit {process.returncode}, stdout {len(process.stdout)} bytes, stderr {len(process.stderr)} bytes"
    )
    if json_only:
        check_json_lines(label, process.stdout)
    return process


def system_dotnet_hider():
    """Command prefix that hides the system wide .NET install from a process (Linux, root, unshare), or None."""
    unshare = shutil.which("unshare")
    if sys.platform != "linux" or os.geteuid() != 0 or not unshare:
        return None
    hidden = [
        d
        for d in ("/usr/share/dotnet", "/usr/local/share/dotnet", "/usr/lib/dotnet")
        if (Path(d) / "host/fxr").is_dir()
    ]
    if Path("/etc/dotnet").is_dir():
        hidden.append("/etc/dotnet")
    mounts = " && ".join(f"mount -t tmpfs none {d}" for d in hidden)
    probe = subprocess.run(
        [unshare, "-m", "sh", "-c", f"{mounts} && true"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL
    )
    return [unshare, "-m", "sh", "-c", f'{mounts} && exec "$@"', "sh"] if probe.returncode == 0 else None


def run_case(name, engine, project, env, expected_notice, prefix=()):
    print(f"[{name}]")
    prefix = list(prefix)
    # stdin is closed right after the request, which ends the MCP server.
    mcp = run(
        "--mcp-server",
        prefix + [str(engine), "--mcp-server", "--audio-driver", "Dummy", "--path", str(project)],
        env,
        json.dumps(INITIALIZE) + "\n",
    )
    responses = [json.loads(line) for line in mcp.stdout.splitlines() if line.strip()]
    assert any(r.get("id") == 1 and "result" in r for r in responses), (
        f"{name}: no initialize response on stdout: {mcp.stdout[:500]!r}"
    )
    assert expected_notice in mcp.stderr, (
        f"{name}: --mcp-server stderr lacks {expected_notice!r}:\n{mcp.stderr[-1500:]}"
    )
    assert expected_notice not in mcp.stdout, f"{name}: the notice leaked to --mcp-server stdout"

    editor = run(
        "--headless --editor",
        prefix
        + [
            str(engine),
            "--headless",
            "--audio-driver",
            "Dummy",
            "--editor",
            "--path",
            str(project),
            "--quit-after",
            "60",
        ],
        env,
        json_only=False,
    )
    # An editor that could not start .NET still opens the project: it must not crash on the missing managed plugin.
    assert editor.returncode == 0 and "handle_crash" not in editor.stderr, (
        f"{name}: --headless --editor exited with {editor.returncode}:\n{editor.stderr[-1500:]}"
    )
    assert expected_notice in editor.stderr, (
        f"{name}: --headless --editor stderr lacks {expected_notice!r}:\n{editor.stderr[-1500:]}"
    )
    assert expected_notice not in editor.stdout, f"{name}: the notice leaked to --headless --editor stdout"

    cli_env = dict(env, IRON_ENGINE=str(engine))
    for args in (["version"], ["help", "--json"]):
        cli = run("iron " + " ".join(args), prefix + [str(LAUNCHER), *args], cli_env)
        lines = [line for line in cli.stdout.splitlines() if line.strip()]
        assert lines, f"{name}: iron {args} printed nothing on stdout (stderr: {cli.stderr[-500:]!r})"
        assert json.loads(lines[-1]).get("ok") is True, f"{name}: iron {args} failed: {lines[-1][:300]}"
        assert NO_ASSEMBLIES_NOTICE not in cli.stdout and NO_RUNTIME_NOTICE not in cli.stdout


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument(
        "--engine",
        type=Path,
        default=default_engine(None),
        help="Editor binary with the mono module (default: $IRON_ENGINE, else newest in bin/).",
    )
    parser.add_argument(
        "--godot-sharp",
        type=Path,
        default=ROOT / "bin/GodotSharp",
        help="A built GodotSharp directory for the second case (default: bin/GodotSharp).",
    )
    args = parser.parse_args()
    if args.engine is None or not args.engine.is_file():
        sys.exit("Pass --engine <editor binary with the mono module>.")

    with tempfile.TemporaryDirectory(prefix="iron-stdout-clean-") as directory:
        root = Path(directory)
        project = root / "project"
        project.mkdir()
        (project / "project.iron").write_text(
            'config_version=5\n[application]\nconfig/name="Stdout clean"\nrun/main_scene="res://Test.tscn"\n[dotnet]\nproject/assembly_name="StdoutClean"\n'
        )
        (project / "Test.cs").write_text("using Godot;\npublic partial class Test : Node {}\n")
        # The editor opens the main scene, and with it a C# script, which is what crashed it without a .NET runtime.
        (project / "Test.tscn").write_text(
            '[gd_scene load_steps=2 format=3]\n[ext_resource type="Script" path="res://Test.cs" id="1"]\n[node name="Test" type="Node"]\nscript = ExtResource("1")\n'
        )

        base_env = dict(os.environ)
        base_env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
        base_env["DOTNET_NOLOGO"] = "1"

        # Case 1: the engine alone. The GodotSharp assemblies directory does not exist.
        alone = root / "alone"
        alone.mkdir()
        engine_alone = alone / "iron-engine"
        shutil.copy2(args.engine.resolve(), engine_alone)
        (alone / "_sc_").touch()
        run_case("engine without GodotSharp", engine_alone, project, base_env, NO_ASSEMBLIES_NOTICE)

        # Case 2: a valid GodotSharp directory, but no dotnet anywhere (no PATH entry, DOTNET_ROOT points nowhere and
        # HOME has no .dotnet), so hostfxr cannot be found and the runtime alert fires.
        godot_sharp = args.godot_sharp.resolve()
        if (godot_sharp / "Api").is_dir():
            with_assemblies = root / "with-assemblies"
            with_assemblies.mkdir()
            engine_with = with_assemblies / "iron-engine"
            shutil.copy2(args.engine.resolve(), engine_with)
            (with_assemblies / "_sc_").touch()
            (with_assemblies / "GodotSharp").symlink_to(godot_sharp, target_is_directory=True)
            home = root / "home"
            home.mkdir()
            no_dotnet_env = dict(base_env)
            no_dotnet_env["PATH"] = path_without_dotnet(base_env.get("PATH", ""))
            no_dotnet_env["DOTNET_ROOT"] = "/nonexistent"
            no_dotnet_env["HOME"] = str(home)
            no_dotnet_env.pop("DOTNET_ROOT_X64", None)
            prefix = ()
            notice = NO_RUNTIME_NOTICE
            if (
                Path("/usr/share/dotnet/host/fxr").is_dir()
                or Path("/usr/local/share/dotnet/host/fxr").is_dir()
                or Path("/etc/dotnet").is_dir()
            ):
                prefix = system_dotnet_hider()
                if prefix is None:
                    print("note: a system wide .NET install exists, so the runtime notice may not appear")
                    notice = None
            if notice:
                run_case("GodotSharp present, dotnet absent", engine_with, project, no_dotnet_env, notice, prefix)
            else:
                print("[GodotSharp present, dotnet absent] skipped: cannot hide the system .NET install")
        else:
            print(
                f"[GodotSharp present, dotnet absent] skipped: {godot_sharp} has no Api directory (build the assemblies first)"
            )

    print("CLI_STDOUT_CLEAN_PASS: stdout stayed JSON only and the .NET notices went to stderr")


if __name__ == "__main__":
    main()
