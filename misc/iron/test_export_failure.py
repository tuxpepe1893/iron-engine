#!/usr/bin/env python3
"""Exercise real export callback severity and command-line failure propagation."""

import argparse
import hashlib
import json
import os
import re
import subprocess
import time
from pathlib import Path

from engine_defaults import default_engine

ROOT = Path(__file__).resolve().parents[2]
PLUGIN = r"""#if TOOLS
using Godot;

[Tool]
public partial class ExportFailureProbe : EditorPlugin
{
    [Tool]
    public partial class Probe : EditorExportPlugin
    {
        private bool emitted;
        public override string _GetName() => "FailurePropagationProbe";
        public override bool _SupportsPlatform(EditorExportPlatform platform) => true;
        private void EmitProbe(string phase)
        {
            if (emitted || OS.GetEnvironment("IRON_EXPORT_PHASE") != phase) return;
            emitted = true;
            int severity = int.Parse(OS.GetEnvironment("IRON_EXPORT_SEVERITY"));
            GD.Print($"IRON_EXPORT_CALLBACK {phase} {severity}");
            GetExportPlatform().AddMessage((EditorExportPlatform.ExportMessageType)severity,
                                          "Export test", "Intentional callback message");
        }
        public override void _ExportBegin(string[] features, bool isDebug, string path, uint flags)
        {
            emitted = false;
            EmitProbe("begin");
        }
        public override void _ExportFile(string path, string type, string[] features)
        {
            if (path == "res://Main.tscn") EmitProbe("file");
        }
        public override void _ExportEnd() => EmitProbe("end");
    }
    private Probe probe;
    public override void _EnterTree() { probe = new Probe(); AddExportPlugin(probe); }
    public override void _ExitTree() { RemoveExportPlugin(probe); probe.Dispose(); }
}
#endif
"""


def reference(path):
    return {"path": str(path.resolve()), "sha256": hashlib.sha256(path.read_bytes()).hexdigest()}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, default=default_engine())
    parser.add_argument("--report-dir", type=Path, required=True)
    args = parser.parse_args()
    engine = args.engine.resolve(strict=True)
    work = args.report_dir.resolve()
    work.mkdir(parents=True, exist_ok=False)
    project = work / "project"
    addon = project / "addons/probe"
    addon.mkdir(parents=True)
    (addon / "ExportFailureProbe.cs").write_text(PLUGIN)
    (addon / "plugin.cfg").write_text(
        '[plugin]\nname="Export failure probe"\ndescription=""\nauthor=""\nversion="1.0"\nscript="ExportFailureProbe.cs"\n'
    )
    (project / "project.iron").write_text(
        'config_version=5\n[application]\nconfig/name="ExportFailureProbe"\nrun/main_scene="res://Main.tscn"\n[editor_plugins]\nenabled=PackedStringArray("res://addons/probe/plugin.cfg")\n[rendering]\nrenderer/rendering_method="gl_compatibility"\n'
    )
    (project / "Main.tscn").write_text('[gd_scene format=3]\n\n[node name="Main" type="Node"]\n')
    (project / "export_presets.cfg").write_text(
        '[preset.0]\nname="Probe"\nplatform="macOS"\nrunnable=true\nexport_filter="all_resources"\ninclude_filter=""\nexclude_filter=""\n[preset.0.options]\nbinary_format/architecture="arm64"\n'
    )
    (project / "ExportFailureProbe.csproj").write_text(
        '<Project Sdk="Godot.NET.Sdk/4.8.0-iron.0.2.0"><PropertyGroup><TargetFramework>net11.0</TargetFramework><EnableDynamicLoading>true</EnableDynamicLoading></PropertyGroup></Project>'
    )
    (project / "ExportFailureProbe.sln").write_text(
        (ROOT / "misc/iron/smoke/IronSmoke.sln").read_text().replace("IronSmoke", "ExportFailureProbe")
    )
    packages = engine.parent / "GodotSharp/Tools/nupkgs"
    (project / "NuGet.Config").write_text(
        f'<configuration><packageSources><clear/><add key="Iron" value="{packages}"/><add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>'
    )
    package_hash = hashlib.sha256(b"".join(p.read_bytes() for p in sorted(packages.glob("*.nupkg")))).hexdigest()
    temporary = work / "temp"
    temporary.mkdir()
    environment_base = dict(
        os.environ,
        TMPDIR=str(temporary) + "/",
        NUGET_PACKAGES=str(ROOT / "bin/physics-goal/export-error-packages" / package_hash),
    )
    build_log = work / "build.log"
    with build_log.open("w") as output:
        subprocess.run(
            ["dotnet", "build", "--nologo", "-v:q"],
            cwd=project,
            env=environment_base,
            stdout=output,
            stderr=subprocess.STDOUT,
            timeout=180,
            check=True,
        )
    report = {
        "schema": 1,
        "kind": "export-failure-propagation",
        "engine": reference(engine),
        "fixture": reference(Path(__file__)),
        "cases": [],
    }
    engine_args = [str(engine), "--headless", "--audio-driver", "Dummy", "--path", str(project)]
    import_log = work / "import.log"
    with import_log.open("w") as output:
        imported = subprocess.run(
            [*engine_args, "--editor", "--import"],
            stdout=output,
            stderr=subprocess.STDOUT,
            env=environment_base,
            timeout=120,
        )
    report["import"] = {"exit_code": imported.returncode, "log": reference(import_log)}
    import_ok = imported.returncode == 0 and not re.search(r"SCRIPT ERROR:|ERROR:", import_log.read_text())
    if import_ok:
        for extension in ("pck", "zip"):
            for phase in ("begin", "file", "end"):
                for name, severity in (("info", 1), ("warning", 2), ("error", 3)):
                    label = f"{extension}-{phase}-{name}"
                    artifact = work / f"{label}.{extension}"
                    log = work / f"{label}.log"
                    command = [*engine_args, "--export-pack", "Probe", str(artifact)]
                    environment = dict(environment_base, IRON_EXPORT_PHASE=phase, IRON_EXPORT_SEVERITY=str(severity))
                    started = time.monotonic()
                    with log.open("w") as output:
                        result = subprocess.run(
                            command, env=environment, stdout=output, stderr=subprocess.STDOUT, timeout=120
                        )
                    text = log.read_text()
                    marker = f"IRON_EXPORT_CALLBACK {phase} {severity}"
                    passed = (
                        text.count(marker) == 1
                        and (result.returncode != 0 if name == "error" else result.returncode == 0)
                        and "SCRIPT ERROR:" not in text
                        and "Parse Error:" not in text
                        and "ERROR: Export .NET Project:" not in text
                        and "System.InvalidOperationException:" not in text
                    )
                    if name != "error":
                        passed = (
                            passed
                            and "ERROR:" not in text
                            and artifact.is_file()
                            and artifact.stat().st_size > 0
                            and 'Project export for preset "Probe" failed.' not in text
                        )
                    else:
                        passed = passed and 'Project export for preset "Probe" failed.' in text
                    report["cases"].append({
                        "name": label,
                        "passed": passed,
                        "command": command,
                        "exit_code": result.returncode,
                        "elapsed_seconds": time.monotonic() - started,
                        "log": reference(log),
                        "artifact": reference(artifact) if artifact.is_file() else None,
                    })
                    print(label, "PASS" if passed else "FAIL", "exit", result.returncode, flush=True)
    report["passed"] = import_ok and len(report["cases"]) == 18 and all(case["passed"] for case in report["cases"])
    report["unchanged_engine"] = report["engine"] == reference(engine)
    report["passed"] = report["passed"] and report["unchanged_engine"]
    (work / "report.json").write_text(json.dumps(report, indent=2) + "\n")
    return 0 if report["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
