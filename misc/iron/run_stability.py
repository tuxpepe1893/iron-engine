#!/usr/bin/env python3
"""Run isolated C# physics regressions, treating engine errors and leaks as failures."""

import argparse
import hashlib
import json
import os
import platform
import re
import shutil
import subprocess
import sys
import tempfile
import time
import uuid
import xml.sax.saxutils
from pathlib import Path

from engine_defaults import default_engine

ROOT = Path(__file__).resolve().parents[2]
CASES = [
    "native-body-events",
    "box3d-query-margins",
    "box3d-shape-queries",
    "box3d-manifolds",
    "box3d-contact-events",
    "box3d-sensor-events",
    "box3d-body-queries",
    "box3d-joint-inspection",
    "box3d-world-diagnostics",
    "box3d-body-motion",
    "box3d-shape-mass",
    "box3d-material-pairs",
    "box3d-all-casts",
    "box2d-all-casts",
    "box2d-body-enabled",
    "box2d-shape-filter",
    "box3d-body-enabled",
    "box3d-shape-filter",
    "box2d-shape-events",
    "box3d-shape-events",
    "box2d-wheel-limits",
    "box3d-static-overlaps",
    "box2d-terrain-chain",
    "box2d-trajectory",
    "box3d-mesh-materials",
    "box3d-heightmap-faces",
    "box3d-mesh-faces",
    "box2d-shape-mass",
    "box3d-collision-tuning",
    "box3d-picking",
    "physics-active-counts",
    "box2d-shape-pairs",
    "box2d-contact-witnesses",
    "box2d-overlap-queries",
    "box2d-large-convex",
    "box2d-convex-simulation",
    "box2d-world-boundary",
    "box3d-world-boundary",
    "box2d-separation-pairs",
    "box2d-separation-motion",
    "box2d-separation-queries",
    "box2d-motion-filters",
    "box3d-motion-filters",
    "box2d-one-way-motion",
    "box2d-query-exclusions",
    "box2d-concave-segments",
    "native-explosions",
    "box2d-custom-integrator",
    "box2d-area-gravity",
    "6dof-target",
    "softbody-shrink",
    "softbody-node",
    "pin-clamp",
    "wide-cone",
    "softbody-drop",
    "softbody-pin",
    "separation-ray",
    "concave-area",
    "dense-mesh-contacts",
    "contact-depth",
    "penetration-recovery",
    "6dof-lock",
    "6dof-free",
    "6dof-motor",
    "6dof-spring",
    "affine-shapes",
    "heightmap-transform",
    "shape-index",
    "shape-update",
    "shape-free",
    "space-free",
    "motion",
    "box3d-character-slide",
    "ray-inside",
    "joint-lifecycle",
    "live-filter",
    "area-lifecycle",
    "box3d-contact-allowance",
    "box3d-surface",
    "box3d-contact-depth",
    "box3d-hinge-tuning",
    "box3d-wheel-node",
    "box3d-distance",
    "box3d-weld",
    "box3d-motor",
    "box3d-pogo",
    "box3d-tire",
    "box3d-lock",
    "box3d-wheel",
    "box3d-mover-queries",
    "box3d-slider-motion",
    "box3d-slider-tuning",
    "box3d-slider-twist",
    "box3d-spherical-drive",
    "box3d-hinge-drive",
    "box3d-slider-drive",
    "joint-simulation",
    "cone-swing",
    "cone-twist",
    "pin-rotation",
    "callback-free",
    "space-callback-free",
    "world-controls",
    "world-replay",
    "world-replay-guards",
    "world-replay-queries",
    "box2d-water",
    "box2d-world-joints",
    "box2d-joint-limits",
    "box2d-prismatic",
    "box2d-weld",
    "box2d-motor",
    "box2d-pogo",
    "box2d-lock",
    "box2d-mover-queries",
    "box2d-collision-tuning",
    "box2d-sensors",
    "box2d-contact-events",
    "box2d-sensor-events",
    "box2d-body-queries",
    "box2d-joint-inspection",
    "box2d-body-motion",
    "box2d-world-diagnostics",
    "box2d-material-pairs",
    "box2d-manifolds",
    "box2d-material",
    "box2d-shape-queries",
    "box2d-distance-tuning",
    "box2d-wheel",
    "box2d-lifecycle",
]


def file_digest(path):
    checksum = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            checksum.update(block)
    return checksum.hexdigest()


def source_project(root=ROOT):
    return root / "misc/iron/stability"


def stage_project(root, destination):
    """Copies the stability project sources (not build output or NuGet config) into `destination`."""
    shutil.copytree(
        source_project(root),
        destination,
        ignore=shutil.ignore_patterns(".iron", ".godot", "bin", "obj", "NuGet.Config"),
    )


def build_command(project):
    return ["dotnet", "build", str(project / "IronStability.csproj"), "--no-incremental", "--nologo"]


def case_command(engine, case, project):
    return [
        str(engine),
        "--headless",
        "--audio-driver",
        "Dummy",
        "--path",
        str(project),
        "--fixed-fps",
        "60",
        "--",
        case,
    ]


def input_identity(engine):
    from physics_build_evidence import tree_digest
    from physics_parity import source_digest

    return {
        "source_digest": source_digest(),
        "engine_binary_sha256": file_digest(engine),
        "sdk_sha256": tree_digest(engine.parent / "GodotSharp"),
    }


def clean_output(output):
    return re.sub(r"\x1b\[[0-9;]*m", "", output)


def case_passed(case, output, code):
    output = clean_output(output)
    return (
        type(code) is int
        and code == 0
        and re.findall(r"^IRON_STABILITY_PASS: ([^\r\n]+)$", output, re.M) == [case]
        and not re.search(
            r"ERROR:|WARNING:|IRON_STABILITY_FAIL|leaked|not have been freed|AddressSanitizer|runtime error:|test skipped:",
            output,
            re.I,
        )
    )


def run_logged(command, *, timeout, environment=None):
    started = time.monotonic()
    try:
        result = subprocess.run(
            command,
            cwd=ROOT,
            env=environment,
            text=True,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            timeout=timeout,
        )
        output, code, error = result.stdout, result.returncode, None
    except subprocess.TimeoutExpired as failure:
        partial = failure.stdout or ""
        output = (partial.decode(errors="replace") if isinstance(partial, bytes) else partial) + "\n" + str(failure)
        code, error = None, "process timed out"
    except OSError as failure:
        output, code, error = str(failure), None, str(failure)
    print(output, flush=True)
    return output, {
        "command": command,
        "cwd": str(ROOT),
        "exit_code": code,
        "error": error,
        "timeout_seconds": timeout,
        "elapsed_seconds": time.monotonic() - started,
    }


def main():
    from physics_build_evidence import tree_digest

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, default=default_engine(ROOT / "bin/iron.macos.editor.dev.arm64.mono"))
    parser.add_argument("--case", choices=CASES, action="append")
    parser.add_argument(
        "--skip-build",
        action="store_true",
        help="Run the in-checkout project with its existing build output instead of staging and building a copy; "
        "cannot qualify final acceptance",
    )
    parser.add_argument("--report", type=Path, help="Write hashed build, case and input evidence")
    args = parser.parse_args()
    cases = args.case or CASES
    if len(set(cases)) != len(cases):
        parser.error("Each case may be requested only once")
    engine = args.engine.resolve()
    # --skip-build runs the in-checkout project and never stages a copy, so it needs no temporary directory.
    stage = None if args.skip_build else Path(tempfile.mkdtemp(prefix="iron-stability-"))
    project = source_project(ROOT) if args.skip_build else stage / "stability"
    payload = project / ".iron/mono/temp/bin/Debug"
    architecture = {"AMD64": "x86_64", "aarch64": "arm64"}.get(platform.machine(), platform.machine())
    system = {"Darwin": "macos", "Windows": "windows", "Linux": "linux"}.get(platform.system(), platform.system())
    report = {
        "schema": 1,
        "evidence_kind": "stability",
        "provenance_schema": 2,
        "target": f"{system}-{architecture}",
        "engine": str(engine),
        "execution_location": "installed_app"
        if engine == Path("/Applications/Iron Engine.app/Contents/MacOS/iron-engine").resolve()
        else "worktree",
        "passed": False,
        "unchanged_during_run": False,
        "csharp_built": False,
        "complete_suite": cases == CASES,
        "catalog": list(CASES),
        "requested_cases": list(cases),
        "skipped_cases": [case for case in CASES if case not in cases],
        "tests": {},
        "errors": [],
    }
    logs = None
    if args.report:
        args.report = args.report.resolve()
        args.report.parent.mkdir(parents=True, exist_ok=True)
        if args.report.exists():
            args.report.rename(
                args.report.with_name(args.report.stem + ".previous-" + uuid.uuid4().hex + args.report.suffix)
            )
        logs = args.report.parent / (args.report.stem + "-cases-" + uuid.uuid4().hex)
        logs.mkdir()

    def save():
        if args.report:
            temporary = args.report.with_suffix(".json.tmp")
            temporary.write_text(json.dumps(report, indent=2) + "\n")
            os.replace(temporary, args.report)

    def logged(name, output, record):
        if logs:
            path = logs / (name + ".log")
            path.write_text(output)
            record.update(log=str(path), log_sha256=file_digest(path))
        return record

    save()
    failed = []
    try:
        if args.report:
            from physics_api import dump

            report["inputs_before"] = input_identity(engine)
            report.update(
                source_digest=report["inputs_before"]["source_digest"],
                engine_sha256=report["inputs_before"]["engine_binary_sha256"],
                sdk_sha256=report["inputs_before"]["sdk_sha256"],
            )
            report["precision"] = dump(engine)["header"]["precision"]
        if not args.skip_build:
            stage_project(ROOT, project)
            packages = engine.parent / "GodotSharp/Tools/nupkgs"
            feed = xml.sax.saxutils.escape(str(packages), {'"': "&quot;"})
            (project / "NuGet.Config").write_text(
                f'<configuration><packageSources><clear/><add key="Iron" value="{feed}"/>'
                '<add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>\n'
            )
            local_packages = sorted(packages.glob("*.nupkg"))
            if not local_packages:
                raise ValueError(f"No generated C# packages found in {packages}")
            fingerprint = hashlib.sha256()
            for package in local_packages:
                fingerprint.update(package.name.encode())
                fingerprint.update(package.read_bytes())
            cache = str(stage / "nuget-packages" / fingerprint.hexdigest()[:16])
            environment = dict(os.environ, NUGET_PACKAGES=cache)
            output, record = run_logged(build_command(project), timeout=180, environment=environment)
            record["nuget_packages"] = cache
            record["nuget_config"] = {
                "path": str(project / "NuGet.Config"),
                "sha256": file_digest(project / "NuGet.Config"),
            }
            report["build"] = logged("build", output, record)
            if (
                record["exit_code"] != 0
                or record["error"]
                or "Build succeeded." not in output
                or not re.search(r"IronStability -> .+IronStability\.dll", output)
            ):
                raise RuntimeError("C# regression build did not complete successfully")
            report["csharp_built"] = True
        if args.report:
            if not (payload / "IronStability.dll").is_file():
                raise ValueError("Compiled regression assembly is missing")
            report["managed_payload"] = {
                "directory": str(payload),
                "sha256": tree_digest(payload),
                "files": [
                    {"path": str(path), "sha256": file_digest(path)}
                    for path in sorted(payload.rglob("*"))
                    if path.is_file()
                ],
            }
        save()
        for case in cases:
            output, record = run_logged(case_command(engine, case, project), timeout=45)
            ok = not record["error"] and case_passed(case, output, record["exit_code"])
            record["status"] = "pass" if ok else "fail"
            report["tests"][case] = logged(case, output, record)
            if not ok:
                failed.append(case)
            save()
    except (OSError, ValueError, RuntimeError, subprocess.SubprocessError) as error:
        report["errors"].append(str(error))
        failed.append("setup-or-build")
    finally:
        if args.report:
            try:
                report["inputs_after"] = input_identity(engine)
                report["ending_managed_payload_sha256"] = tree_digest(payload)
                unchanged = (
                    report.get("inputs_before") == report["inputs_after"]
                    and report.get("managed_payload", {}).get("sha256") == report["ending_managed_payload_sha256"]
                )
                report["unchanged_during_run"] = unchanged
                if not unchanged:
                    failed.append("source-engine-sdk-or-managed-payload-changed")
            except (OSError, ValueError, subprocess.SubprocessError) as error:
                report["errors"].append(str(error))
                failed.append("ending-identity-unavailable")
        report["passed"] = not failed and len(report["tests"]) == len(cases)
        save()
        if stage:
            shutil.rmtree(stage, ignore_errors=True)
    print(f"Stability: {sum(case['status'] == 'pass' for case in report['tests'].values())} passed; failures: {failed}")
    return not report["passed"]


if __name__ == "__main__":
    sys.exit(main())
