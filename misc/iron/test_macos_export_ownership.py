#!/usr/bin/env python3
"""Check signing failures, caller-owned entitlements and concurrent export isolation."""

import argparse
import hashlib
import json
import os
import plistlib
import re
import struct
import subprocess
import zipfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


def reference(path):
    return {"path": str(path), "sha256": hashlib.sha256(path.read_bytes()).hexdigest()}


def packed_project_settings(path):
    # Unencrypted standalone version-4 pack produced by this fixture. Validate
    # the stored checksum so a mixed or truncated configuration cannot pass.
    data = path.read_bytes()
    magic, version = struct.unpack_from("<II", data)
    if magic != 0x43504447 or version != 4:
        raise ValueError("Unexpected physics export pack format")
    file_base, directory = struct.unpack_from("<QQ", data, 24)
    count = struct.unpack_from("<I", data, directory)[0]
    cursor = directory + 4
    for _ in range(count):
        size = struct.unpack_from("<I", data, cursor)[0]
        cursor += 4
        name = data[cursor : cursor + size].rstrip(b"\0")
        cursor += size
        offset, size = struct.unpack_from("<QQ", data, cursor)
        checksum = data[cursor + 16 : cursor + 32]
        flags = struct.unpack_from("<I", data, cursor + 32)[0]
        cursor += 36
        if name in (b"project.binary", b"res://project.binary"):
            settings = data[file_base + offset : file_base + offset + size]
            if flags or not settings.startswith(b"ECFG") or hashlib.md5(settings).digest() != checksum:
                raise ValueError("Exported project settings are corrupt")
            return settings
    raise ValueError("Exported project settings are missing")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--engine",
        type=Path,
        default=Path(os.environ.get("IRON_ENGINE", "/Applications/Iron Engine.app/Contents/MacOS/iron-engine")),
    )
    parser.add_argument("--report-dir", type=Path, required=True)
    args = parser.parse_args()
    engine = args.engine.resolve(strict=True)
    work = args.report_dir.resolve()
    work.mkdir(parents=True, exist_ok=False)
    temporary = work / "temp"
    temporary.mkdir()
    environment = dict(os.environ, TMPDIR=str(temporary) + "/")
    native_temp = Path(subprocess.check_output(["/usr/bin/getconf", "DARWIN_USER_TEMP_DIR"], text=True).strip())
    temp_roots = {temporary, native_temp}

    def owned_temp_paths():
        return {
            str(p)
            for base in temp_roots
            for pattern in ("iron-macos-export-*", "iron-export-config*", "iron-export-zip*")
            for p in base.glob(pattern)
        }

    existing_temp = owned_temp_paths()
    fixture = work / "fixture.py"
    fixture.write_bytes(Path(__file__).read_bytes())
    template = ROOT / "bin/iron.macos.template_debug.arm64.mono"
    archive = work / "macos.zip"
    base = ROOT / "misc/dist/macos_template.app"
    with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as bundle:
        for path in base.rglob("*"):
            if path.is_file():
                bundle.write(path, "macos_template.app/" + path.relative_to(base).as_posix())
        bundle.write(template, "macos_template.app/Contents/MacOS/godot_macos_debug.arm64")

    def run_case(label, tool=1, custom=None, extension="app", sandbox=False):
        directory = work / label
        project = directory / "project"
        project.mkdir(parents=True)
        (project / "project.iron").write_text(
            'config_version=5\n[application]\nconfig/name="IronExportOwnership"\nrun/main_scene="res://Main.tscn"\n[rendering]\nrenderer/rendering_method="gl_compatibility"\ntextures/vram_compression/import_etc2_astc=true\n'
        )
        with (project / "project.iron").open("a") as config:
            config.write(f'\n[export_probe]\nid="{label}"\n')
        (project / "Main.tscn").write_text('[gd_scene format=3]\n[node name="Main" type="Node"]\n')
        entitlement = directory / "caller.entitlements"
        original = None
        options = ""
        if custom is not None:
            original = (
                b"not a plist"
                if custom == "invalid"
                else plistlib.dumps(["wrong root"])
                if custom == "array"
                else plistlib.dumps({"com.apple.security.cs.allow-jit": True})
            )
            entitlement.write_bytes(original)
            options += f'codesign/entitlements/custom_file="{entitlement}"\n'
        if sandbox:
            options += "codesign/entitlements/app_sandbox/enabled=true\n"
            # Disposable copy of a real Mach-O helper tests custom + sandbox inheritance.
            helper = directory / "helper"
            helper.write_bytes(Path("/usr/bin/true").read_bytes())
            helper.chmod(0o755)
            options += f'codesign/entitlements/app_sandbox/helper_executables=PackedStringArray("{helper}")\n'
        (project / "export_presets.cfg").write_text(f'''[preset.0]
name="Probe"
platform="macOS"
runnable=true
export_filter="all_resources"
include_filter=""
exclude_filter=""
[preset.0.options]
binary_format/architecture="arm64"
custom_template/debug="{archive}"
application/bundle_identifier="org.ironengine.exportownership"
application/export_angle=2
codesign/codesign={tool}
codesign/identity="-"
{options}''')
        command_base = [str(engine), "--headless", "--audio-driver", "Dummy", "--path", str(project)]
        result = {"name": label, "custom": custom, "signing_tool": tool, "extension": extension, "steps": []}

        def run(name, command):
            log = directory / (name + ".log")
            with log.open("w") as output:
                process = subprocess.run(command, env=environment, stdout=output, stderr=subprocess.STDOUT, timeout=240)
            result["steps"].append({
                "name": name,
                "command": command,
                "exit_code": process.returncode,
                "log": reference(log),
            })
            return process.returncode, log.read_text()

        code, output = run("import", [*command_base, "--editor", "--import"])
        errors = []
        if code != 0 or re.search(r"^(ERROR:|SCRIPT ERROR:)", output, re.M):
            errors.append("fixture import failed")
        artifact = directory / ("IronExportOwnership." + extension)
        code, output = run("export", [*command_base, "--export-debug", "Probe", str(artifact)])
        if original is not None:
            preserved = entitlement.is_file() and entitlement.read_bytes() == original
            result["custom_file_preserved"] = preserved
            if not preserved:
                errors.append("caller entitlements deleted or modified")
        if custom in ("invalid", "array") and tool != 0:
            if extension == "zip" and artifact.exists():
                errors.append("failed signing still produced an archive")
            if code == 0 or "Code Signing" not in output:
                errors.append("invalid entitlements did not fail export with a signing diagnostic")
        else:
            if code != 0 or re.search(r"^(ERROR:|SCRIPT ERROR:)", output, re.M):
                errors.append("valid export failed or logged an error")
            if artifact.is_file() and extension == "zip":
                extracted = directory / "extracted"
                with zipfile.ZipFile(artifact) as bundle:
                    bundle.extractall(extracted)
                apps = list(extracted.rglob("*.app"))
                artifact = apps[0] if len(apps) == 1 else artifact
            if artifact.is_dir() and tool != 0:
                code, _ = run("signature", ["/usr/bin/codesign", "--verify", "--deep", "--strict", str(artifact)])
                if code:
                    errors.append("signature verification failed")
            elif not artifact.is_dir():
                errors.append("application artifact missing")
            if artifact.is_dir():
                executable = artifact / "Contents/MacOS/IronExportOwnership"
                # zipfile does not restore Unix mode bits during extraction.
                executable.chmod(0o755)
                code, output = run(
                    "startup", [str(executable), "--headless", "--audio-driver", "Dummy", "--quit-after", "2"]
                )
                if code != 0 or "ERROR:" in output:
                    errors.append("valid exported application did not start cleanly")
                try:
                    settings = packed_project_settings(artifact / "Contents/Resources/IronExportOwnership.pck")
                    if label.encode() not in settings:
                        errors.append("exported application contains another export's project settings")
                except (OSError, ValueError, struct.error) as error:
                    errors.append(str(error))
                code, output = run(
                    "blocked-scene-override",
                    [str(executable), "--headless", "--audio-driver", "Dummy", "res://Main.tscn"],
                )
                if code <= 0 or "compiled without support for path overrides" not in output:
                    errors.append("disabled scene override did not return a startup failure")
        result["errors"] = errors
        result["status"] = "fail" if errors else "pass"
        print(label, result["status"], errors, flush=True)
        return result

    report = {
        "schema": 1,
        "kind": "macos-export-ownership",
        "engine": reference(engine),
        "fixture": reference(fixture),
        "template": reference(template),
        "cases": [],
    }
    for tool in (1, 3):
        for custom in ("valid", "invalid"):
            report["cases"].append(run_case(f"custom-{tool}-{custom}", tool, custom))
    report["cases"].append(run_case("array-entitlements", 1, "array"))
    report["cases"].append(run_case("unsigned-custom", 0, "valid"))
    report["cases"].append(run_case("invalid-zip-builtin", 1, "invalid", "zip"))
    report["cases"].append(run_case("invalid-zip-system", 3, "invalid", "zip"))
    report["cases"].append(run_case("custom-sandbox-helper", 1, "valid", sandbox=True))
    with ThreadPoolExecutor(max_workers=4) as executor:
        futures = [
            executor.submit(run_case, f"concurrent-{i}-{ext}", extension=ext)
            for i, ext in enumerate(("app", "app", "zip", "zip"))
        ]
        report["cases"].extend(future.result() for future in futures)

    # Exercise generic ZIP packing independently of macOS bundle archives.
    def generic_zip(index):
        label = f"concurrent-{index}-" + ("app" if index < 2 else "zip")
        project = work / label / "project"
        destination = work / f"generic-{index}.zip"
        command = [
            str(engine),
            "--headless",
            "--audio-driver",
            "Dummy",
            "--path",
            str(project),
            "--export-pack",
            "Probe",
            str(destination),
        ]
        log = work / f"generic-{index}.log"
        with log.open("w") as output:
            result = subprocess.run(command, env=environment, stdout=output, stderr=subprocess.STDOUT, timeout=240)
        errors = []
        if result.returncode or re.search(r"^(ERROR:|SCRIPT ERROR:)", log.read_text(), re.M):
            errors.append("generic ZIP export failed")
        try:
            with zipfile.ZipFile(destination) as bundle:
                settings = bundle.read("project.binary")
                if not settings.startswith(b"ECFG") or label.encode() not in settings:
                    errors.append("generic ZIP contains another export's project settings")
                if bundle.testzip() is not None:
                    errors.append("generic ZIP is corrupt")
        except (OSError, KeyError, zipfile.BadZipFile) as error:
            errors.append(str(error))
        record = {
            "name": f"generic-{index}",
            "command": command,
            "exit_code": result.returncode,
            "log": reference(log),
            "errors": errors,
            "status": "fail" if errors else "pass",
        }
        print(record["name"], record["status"], errors, flush=True)
        return record

    with ThreadPoolExecutor(max_workers=4) as executor:
        report["cases"].extend(executor.map(generic_zip, range(4)))
    report["remaining_owned_temporary_paths"] = sorted(owned_temp_paths() - existing_temp)
    report["status"] = (
        "pass"
        if all(c["status"] == "pass" for c in report["cases"]) and not report["remaining_owned_temporary_paths"]
        else "fail"
    )
    (work / "report.json").write_text(json.dumps(report, indent=2) + "\n")
    return int(report["status"] != "pass")


if __name__ == "__main__":
    raise SystemExit(main())
