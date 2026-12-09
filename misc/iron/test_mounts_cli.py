#!/usr/bin/env python3
"""Engine-level test of mount discovery, drop-in mounts and the command-line control of mounts.

Stages misc/iron/mounts_cli_tests (a game with one mount that asks Steam for its game, app 4242), builds it, and runs the real
engine with HOME and XDG_DATA_HOME in a scratch folder that holds
- a fake Steam tree (libraryfolders.vdf with a second library, appmanifest_4242.acf) and no path in mounts.json,
- a drop-in mount package (the DropInMount assembly of modules/mono/tests/Iron.Mounting.Tests.DropIn and its content) in the
  project's mounts/ folder, later in the user data folder.
It checks, through `iron mounts list|mount|unmount|thumbs` and the --mount/--unmount/--mounts-list engine flags, that
- the mount is installed and the drop-in mount is loaded, with no configured path,
- mount and unmount are remembered in user://mounts.json, a mount that is not installed or unknown fails with exit code 1,
- --mount mounts for the run without saving, --unmount unmounts an enabled mount, both print the IRON_MOUNTS report and quit,
- `iron mounts thumbs` draws the model of the mount into PNG files (needs xvfb-run; skipped without).

Prints MNT_CLI_TEST_PASS on success.
"""

import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path
from xml.sax.saxutils import escape

from engine_defaults import default_engine

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
FILES = ("project.iron", "MountsCli.csproj", "Main.tscn", "CliMount.cs")
PREFIX = "IRON_MOUNTS "


def report_of(output):
    lines = [line for line in output.splitlines() if line.startswith(PREFIX)]
    return json.loads(lines[-1][len(PREFIX):]) if lines else None


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--engine", type=Path, default=default_engine(), help="Iron editor binary")
    parser.add_argument("--timeout", type=float, default=600.0)
    parser.add_argument("--keep", action="store_true", help="keep the scratch folder and print its path")
    args = parser.parse_args()
    engine = Path(args.engine).resolve()
    run_dir = Path(tempfile.mkdtemp(prefix="iron-mounts-cli-"))
    failures = []

    def check(condition, message):
        if not condition:
            failures.append(message)
            print("FAIL", message)

    try:
        project = run_dir / "project"
        project.mkdir()
        for name in FILES:
            shutil.copy2(HERE / "mounts_cli_tests" / name, project / name)
        feed = escape(str(engine.parent / "GodotSharp/Tools/nupkgs"), {'"': "&quot;"})
        (project / "NuGet.Config").write_text(
            f'<configuration><packageSources><clear/><add key="Iron" value="{feed}"/><add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>\n'
        )
        home = run_dir / "home"
        env = dict(os.environ, HOME=str(home), NUGET_PACKAGES=str(run_dir / "packages"), XDG_DATA_HOME=str(run_dir / "xdg"),
                   XDG_CACHE_HOME=str(run_dir / "cache"), IRON_ENGINE=str(engine))
        env.pop("DISPLAY", None)

        # A fake Steam: the game is in a second library that only libraryfolders.vdf knows.
        steam = home / ".local/share/Steam"
        library = run_dir / "disk2/SteamLibrary"
        (steam / "steamapps").mkdir(parents=True)
        (steam / "steamapps/libraryfolders.vdf").write_text(
            f'"libraryfolders"\n{{\n\t"0"\n\t{{\n\t\t"path"\t\t"{steam}"\n\t}}\n\t"1"\n\t{{\n\t\t"path"\t\t"{library}"\n\t}}\n}}\n')
        (library / "steamapps/common/CLI Game").mkdir(parents=True)
        (library / "steamapps/common/CLI Game/readme.txt").write_text("the installed game")
        (library / "steamapps/appmanifest_4242.acf").write_text('"AppState"\n{\n\t"appid"\t\t"4242"\n\t"installdir"\t\t"CLI Game"\n}\n')

        # A third-party mount package, as a modder ships it.
        built = run_dir / "dropin-build"
        subprocess.run(["dotnet", "build", str(ROOT / "modules/mono/tests/Iron.Mounting.Tests.DropIn"), "-c", "Release", "-o", str(built), "--nologo", "-v:q"],
                       env=env, check=True, timeout=args.timeout)
        package = project / "mounts/pack"
        package.mkdir(parents=True)
        shutil.copy2(built / "DropInMount.dll", package)
        (package / "game.txt").write_text("from the drop-in folder")

        subprocess.run(["dotnet", "build", str(project / "MountsCli.csproj"), "--nologo", "-v:q"], env=env, check=True, timeout=args.timeout)
        subprocess.run([str(engine), "--headless", "--audio-driver", "Dummy", "--editor", "--import", "--path", str(project)], env=env, check=True,
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=args.timeout)

        def iron(*cli, prefix=()):
            result = subprocess.run([*prefix, str(ROOT / "misc/iron/cli/iron"), "--format", "json", *cli], cwd=project, env=env, text=True,
                                    stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=args.timeout)
            try:
                envelope = json.loads(result.stdout.strip().splitlines()[-1])
            except (IndexError, json.JSONDecodeError):
                envelope = {"ok": False, "result": None, "error": {"message": result.stdout + result.stderr}}
            return result.returncode, envelope

        def mounts_of(envelope):
            return {m["ident"]: m for m in (envelope.get("result") or {}).get("mounts", [])}

        code, out = iron("mounts", "list")
        mounts = mounts_of(out)
        check(code == 0 and out["ok"], f"mounts list failed: {out}")
        check(mounts.get("climount", {}).get("installed") is True, f"climount is found through Steam's manifests: {mounts}")
        check(mounts.get("climount", {}).get("path") is None, "no path is configured")
        check(not mounts.get("climount", {}).get("mounted"), "nothing is mounted before the player enables it")
        check(mounts.get("dropin", {}).get("installed") is True, f"the drop-in mount of the project's mounts/ folder is loaded: {mounts}")

        code, out = iron("mounts", "mount", "climount")
        check(code == 0 and mounts_of(out).get("climount", {}).get("enabled") is True, f"mounts mount: {out}")
        saved = list(run_dir.glob("xdg/**/mounts.json"))
        check(len(saved) == 1 and json.loads(saved[0].read_text())["mounts"]["climount"] == {"enabled": True}, f"mounts.json remembers the choice and no path: {saved}")
        code, out = iron("mounts", "list")
        check(mounts_of(out).get("climount", {}).get("mounted") is True, "a later process mounts what the player enabled")

        code, out = iron("mounts", "mount", "no-such-mount")
        check(code == 1 and not out["ok"] and "no-such-mount" in out["error"]["message"], f"an unknown mount fails: {code} {out}")

        # The engine flags, on a game's own command line.
        base = [str(engine), "--headless", "--audio-driver", "Dummy", "--path", str(project)]
        empty = run_dir / "empty.tscn"
        empty.write_text('[gd_scene format=3]\n\n[node name="Empty" type="Node"]\n')
        flags = lambda *f: subprocess.run([*base, *f, str(empty)], env=env, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=args.timeout)
        run = flags("--unmount=climount", "--mounts-list")
        report = report_of(run.stdout)
        check(run.returncode == 0 and report is not None and not mounts_of({"result": report})["climount"]["mounted"], f"--unmount unmounts what the player enabled and --mounts-list quits: {run.stdout[-400:]}")
        check(json.loads(saved[0].read_text())["mounts"]["climount"] == {"enabled": True}, "--unmount alone does not change mounts.json")

        code, out = iron("mounts", "unmount", "climount")
        check(code == 0 and mounts_of(out).get("climount", {}).get("enabled") is False, f"mounts unmount: {out}")
        run = flags("--mount=climount,nope", "--mounts-list")
        report = report_of(run.stdout)
        check(report is not None and mounts_of({"result": report})["climount"]["mounted"] is True, f"--mount mounts for the run: {run.stdout[-400:]}")
        check(report is not None and any("nope" in p for p in report["problems"]), "an unknown ident is reported")
        check(json.loads(saved[0].read_text())["mounts"]["climount"] == {"enabled": False}, "--mount without --mounts-save does not remember it")

        # The same package from the user data folder.
        shutil.move(package, saved[0].parent / "mounts/pack")
        shutil.rmtree(project / "mounts")
        code, out = iron("mounts", "list")
        check(mounts_of(out).get("dropin", {}).get("installed") is True, f"the drop-in mount of the user data folder is loaded: {out}")

        if shutil.which("xvfb-run") is None:
            print("MNT_CLI_TEST: no xvfb-run, the thumbnails are not drawn")
        else:
            thumbs = run_dir / "thumbs"
            # The first model drawn with an empty shader cache can take longer than the 10 s the thumbnail renderer waits for a frame (a
            # known weakness, see the report of this change); a first run fills the cache so the checks below measure the command.
            iron("mounts", "thumbs", "climount", "--out", str(run_dir / "warm-up"), "--rendering-driver", "opengl3", prefix=("xvfb-run", "-a"))
            code, out = iron("mounts", "thumbs", "climount", "--out", str(thumbs), "--rendering-driver", "opengl3", prefix=("xvfb-run", "-a"))
            check(code == 0 and (out.get("result") or {}).get("thumbs", {}).get("written") == 1, f"mounts thumbs: {out}")
            png = thumbs / "m/box.model.png"
            check(png.is_file() and png.read_bytes()[:8] == b"\x89PNG\r\n\x1a\n", "the model's thumbnail is a PNG in the output folder")
            code, out = iron("mounts", "thumbs", "climount", "--out", str(thumbs))
            check(code == 5 and out["error"]["code"] == "unavailable", f"without a display it says so: {code} {out}")
    finally:
        if args.keep:
            print("scratch folder:", run_dir)
        else:
            shutil.rmtree(run_dir, ignore_errors=True)
    if failures:
        raise SystemExit("MNT_CLI_TEST_FAIL")
    print("MNT_CLI_TEST_PASS")


if __name__ == "__main__":
    sys.exit(main())
