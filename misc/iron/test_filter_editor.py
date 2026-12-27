#!/usr/bin/env python3
"""Run real collision-filter inspector controls in an isolated headless editor."""

import argparse
import hashlib
import json
import os
import shutil
import subprocess
import tempfile
import time
from pathlib import Path
from xml.sax.saxutils import escape

from engine_defaults import default_engine

ROOT = Path(__file__).resolve().parents[2]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, default=default_engine())
    parser.add_argument("--report", type=Path, required=True)
    args = parser.parse_args()
    started = time.monotonic()
    engine = args.engine.resolve(strict=True)
    args.report.parent.mkdir(parents=True, exist_ok=True)
    if args.report.exists():
        args.report.rename(args.report.with_name(args.report.stem + f".previous-{time.time_ns()}" + args.report.suffix))
    with tempfile.TemporaryDirectory(prefix="iron-filter-editor-") as directory:
        project = Path(directory)
        plugin = project / "addons/filter_acceptance"
        plugin.mkdir(parents=True)
        shutil.copy2(ROOT / "misc/iron/filter_editor/FilterEditorProbe.cs", plugin / "FilterEditorProbe.cs")
        (plugin / "plugin.cfg").write_text(
            '[plugin]\nname="Filter acceptance"\ndescription=""\nauthor=""\nversion="1.0"\nscript="FilterEditorProbe.cs"\n'
        )
        (project / "project.iron").write_text(
            'config_version=5\n[application]\nconfig/name="FilterEditorAcceptance"\n[dotnet]\nproject/assembly_name="FilterEditorAcceptance"\n[editor_plugins]\nenabled=PackedStringArray("res://addons/filter_acceptance/plugin.cfg")\n[rendering]\nrenderer/rendering_method="gl_compatibility"\n'
        )
        (project / "FilterEditorAcceptance.csproj").write_text(
            '<Project Sdk="Godot.NET.Sdk/4.8.0-iron.0.2.0"><PropertyGroup><TargetFramework>net11.0</TargetFramework><EnableDynamicLoading>true</EnableDynamicLoading></PropertyGroup></Project>'
        )
        packages = engine.parent / "GodotSharp/Tools/nupkgs"
        feed = escape(str(packages), {'"': "&quot;"})
        (project / "NuGet.Config").write_text(
            f'<configuration><packageSources><clear/><add key="Iron" value="{feed}"/><add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>'
        )
        temporary_report = project / "result.json"
        digest = hashlib.sha256(b"".join(p.read_bytes() for p in sorted(packages.glob("*.nupkg")))).hexdigest()
        environment = dict(
            os.environ,
            IRON_FILTER_EDITOR_REPORT=str(temporary_report),
            NUGET_PACKAGES=str(ROOT / "bin/filter-editor-packages" / digest),
        )
        log = args.report.with_suffix(".log")
        with log.open("w") as output:
            subprocess.run(
                ["dotnet", "build", "--nologo", "-v:q"],
                cwd=project,
                env=environment,
                stdout=output,
                stderr=subprocess.STDOUT,
                timeout=180,
                check=True,
            )
            result = subprocess.run(
                [str(engine), "--headless", "--editor", "--audio-driver", "Dummy", "--path", str(project)],
                env=environment,
                stdout=output,
                stderr=subprocess.STDOUT,
                text=True,
                timeout=180,
            )
        errors = [
            line
            for line in log.read_text().splitlines()
            if any(marker in line for marker in ("ERROR:", "WARNING:", "leaked", "not have been freed"))
        ]
        report = json.loads(temporary_report.read_text()) if temporary_report.exists() else {"status": "fail"}
        fixture_digest = hashlib.sha256(
            Path(__file__).read_bytes() + (ROOT / "misc/iron/filter_editor/FilterEditorProbe.cs").read_bytes()
        ).hexdigest()
        report.update(
            schema=1,
            elapsed_seconds=time.monotonic() - started,
            fixture_source_sha256=fixture_digest,
            engine_revision=subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip(),
            engine_binary_sha256=hashlib.sha256(engine.read_bytes()).hexdigest(),
            exit_code=result.returncode,
            errors=errors,
            log=str(log.resolve()),
            log_sha256=hashlib.sha256(log.read_bytes()).hexdigest(),
        )
        if errors or result.returncode or not report.get("checks"):
            report["status"] = "fail"
        args.report.write_text(json.dumps(report, indent=2) + "\n")
        print(json.dumps(report, indent=2))
        return int(report["status"] != "pass")


if __name__ == "__main__":
    raise SystemExit(main())
