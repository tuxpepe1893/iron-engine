#!/usr/bin/env python3
"""Verify a managed project exits cleanly when editor API assemblies are missing."""

import argparse
import shutil
import subprocess
import tempfile
from pathlib import Path

from engine_defaults import default_engine


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, default=default_engine())
    args = parser.parse_args()

    with tempfile.TemporaryDirectory(prefix="iron-missing-assemblies-") as directory:
        root = Path(directory)
        app = root / "app"
        project = root / "project"
        app.mkdir()
        project.mkdir()

        engine = app / "iron-engine"
        shutil.copy2(args.engine.resolve(), engine)
        (app / "_sc_").touch()
        (project / "project.iron").write_text(
            'config_version=5\n[application]\nconfig/name="Missing assemblies"\n'
            '[dotnet]\nproject/assembly_name="MissingAssemblies"\n'
        )
        (project / "Test.cs").write_text("using Godot;\npublic partial class Test : Node {}\n")

        result = subprocess.run(
            [str(engine), "--headless", "--editor", "--import", "--path", str(project)],
            text=True,
            capture_output=True,
            timeout=60,
        )
        output = result.stdout + result.stderr
        print(output)
        crashed = "Program crashed" in output or "handle_crash" in output
        if result.returncode != 0 or crashed or ".NET: Assemblies not found" not in output:
            raise RuntimeError("Missing .NET assemblies did not produce a clean editor failure")
        # The notice is a diagnostic: it belongs on stderr, never on stdout (which can carry JSON).
        if "Unable to find the .NET assemblies" not in result.stderr:
            raise RuntimeError("The missing assemblies notice was not written to stderr")
        if "Unable to find the .NET assemblies" in result.stdout:
            raise RuntimeError("The missing assemblies notice leaked to stdout")
        print("MISSING_MONO_ASSEMBLIES_PASS: reported missing assemblies without a native crash")


if __name__ == "__main__":
    main()
