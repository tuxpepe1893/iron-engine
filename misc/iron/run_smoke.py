#!/usr/bin/env python3
"""Build and run a C# physics project against only the SDK packages shipped with this editor."""

import argparse
import os
import shutil
import subprocess
import tempfile
from pathlib import Path
from xml.etree import ElementTree

from engine_defaults import default_engine


def run_smoke(engine: Path):
    engine = engine.resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix="iron-smoke-") as temp:
        root = Path(temp).resolve()
        project = root / "smoke"
        # Never let a previously cached upstream SDK mask a missing engine package.
        env = dict(os.environ, NUGET_PACKAGES=str(root / "packages"))
        subprocess.run(
            [str(engine), "--headless", "--cli", "project", "create", str(project),
             "--name", "IronSmoke", "--csharp", "--no-main-scene", "--no-git"],
            cwd=root, env=env, check=True, timeout=120,
        )
        fixture = Path(__file__).parent / "smoke"
        sdk = ElementTree.parse(project / "IronSmoke.csproj").getroot().get("Sdk")
        if not sdk or sdk != ElementTree.parse(fixture / "IronSmoke.csproj").getroot().get("Sdk"):
            raise RuntimeError(f"The CLI and sample project disagree on the engine SDK ({sdk})")
        for name in ("Smoke.cs", "Smoke.tscn", "project.iron"):
            shutil.copy2(fixture / name, project / name)
        subprocess.run(
            ["dotnet", "build", "IronSmoke.csproj", "--nologo"],
            cwd=project, env=env, check=True, timeout=300,
        )
        result = subprocess.run(
            [str(engine), "--headless", "--path", str(project), "--fixed-fps", "60", "--quit-after", "240"],
            cwd=project, env=env, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=120,
        )
        print(result.stdout)
        if result.returncode or "IRON_SMOKE_PASS:" not in result.stdout or "ERROR:" in result.stdout or "leaked" in result.stdout:
            raise RuntimeError("Iron integration smoke failed")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, default=default_engine())
    run_smoke(parser.parse_args().engine)
