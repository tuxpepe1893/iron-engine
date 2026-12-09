#!/usr/bin/env python3
"""Headless editor runs must not log errors at shutdown or on the first start with a new editor data folder.

Case 1: `--export-release` of a runnable Android preset. The Android exporter's device polling thread is stopped
when the export platforms are freed, which happens after EditorSettings was destroyed; it used to read
"export/android/shutdown_adb_on_exit" then and logged "EditorSettings not instantiated yet".
Case 2: the first `--import` in a self-contained copy of the editor (an empty `_sc_` file beside the binary), so
the editor data folder is new, must log no ERROR line. This is only a guard for kristal-plus-plus#9 (a "Unable to
start the timer" error seen on a macOS first import): that error could not be reproduced on Linux, so this case passes
with or without any fix and does not prove that issue is resolved.
"""

import argparse
import os
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

from engine_defaults import default_engine

PROJECT = 'config_version=5\n[application]\nconfig/name="ShutdownProbe"\n[rendering]\nrenderer/rendering_method="gl_compatibility"\n'
ANDROID_PRESET = (
    '[preset.0]\nname="Android"\nplatform="Android"\nrunnable=true\nexport_filter="all_resources"\n'
    'include_filter=""\nexclude_filter=""\nexport_path=""\n[preset.0.options]\n'
)
ERROR_LINE = re.compile(r"^(SCRIPT )?ERROR:", re.MULTILINE)


def self_contained_copy(engine, directory):
    """Copy the editor binary into an empty folder with a `_sc_` marker, so its editor data folder is new."""
    copy = directory / engine.name
    shutil.copy2(engine, copy)
    sharp = engine.parent / "GodotSharp"
    if sharp.exists():
        (directory / "GodotSharp").symlink_to(sharp)
    (directory / "_sc_").touch()
    return copy


def run(command, cwd, log):
    environment = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT="1")
    with log.open("w") as output:
        result = subprocess.run(command, cwd=cwd, env=environment, stdout=output, stderr=subprocess.STDOUT, timeout=300)
    return result.returncode, log.read_text(errors="replace")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, default=default_engine())
    args = parser.parse_args()
    engine = args.engine.resolve(strict=True)
    failures = []
    with tempfile.TemporaryDirectory(prefix="iron-shutdown-") as temporary:
        root = Path(temporary)

        android = root / "android"
        project = android / "project"
        project.mkdir(parents=True)
        (project / "project.iron").write_text(PROJECT)
        (project / "export_presets.cfg").write_text(ANDROID_PRESET)
        binary = self_contained_copy(engine, android)
        _, text = run([str(binary), "--headless", "--path", str(project), "--export-release", "Android", str(root / "out.apk")], android, root / "android.log")
        # The export itself fails (no Android SDK here); only the shutdown error is under test.
        if "EditorSettings not instantiated" in text:
            failures.append("android export shutdown logged 'EditorSettings not instantiated'")
            print(text)

        first = root / "first"
        project = first / "project"
        project.mkdir(parents=True)
        (project / "project.iron").write_text(PROJECT)
        binary = self_contained_copy(engine, first)
        code, text = run([str(binary), "--headless", "--path", str(project), "--import"], first, root / "first.log")
        if code != 0 or ERROR_LINE.search(text):
            failures.append(f"first import with a new editor data folder exited {code} or logged errors")
            print(text)
    for failure in failures:
        print("FAIL:", failure)
    print("PASS" if not failures else "FAILED")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
