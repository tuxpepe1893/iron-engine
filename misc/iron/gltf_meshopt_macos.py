#!/usr/bin/env python3
"""Import the meshopt and quantization glTF fixtures with an Iron editor build and check the decoded meshes."""

import argparse
import os
import shutil
import subprocess
from pathlib import Path
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parents[2]
FIXTURE = ROOT / "misc/iron/gltf_meshopt_tests"
FIXTURE_FILES = ("GltfMeshopt.cs", "GltfMeshopt.tscn", "IronGltfMeshopt.csproj", "project.iron")
# Errors the fixture provokes on purpose by importing deliberately broken files.
EXPECTED_ERRORS = ("meshopt compression", "required extension 'KHR_draco_mesh_compression'", 'Condition "err != OK"')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, default=ROOT / "bin/iron.macos.editor.dev.arm64.mono")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    engine = args.engine.resolve()
    sdk = engine.parent / "GodotSharp/Tools/nupkgs"
    if not sdk.is_dir():
        parser.error("The engine must have its matching GodotSharp SDK beside it")
    output = args.output.resolve()
    if output.exists():
        parser.error("Choose a new output directory")
    project = output / "project"
    project.mkdir(parents=True)
    for name in FIXTURE_FILES:
        shutil.copy2(FIXTURE / name, project / name)
    shutil.copytree(FIXTURE / "assets", project / "assets")
    feed = escape(str(sdk), {'"': "&quot;"})
    (project / "NuGet.Config").write_text(
        f'<configuration><packageSources><clear/><add key="Iron" value="{feed}"/>'
        '<add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>'
    )
    environment = dict(os.environ, NUGET_PACKAGES=str(engine.parent / "nuget-packages"))

    def run(command, log_name, timeout=300):
        path = output / log_name
        with path.open("w") as log:
            result = subprocess.run(
                [str(c) for c in command],
                cwd=project,
                env=environment,
                stdout=log,
                stderr=subprocess.STDOUT,
                timeout=timeout,
            )
        return result.returncode, path.read_text(errors="replace")

    code, text = run(
        [
            "dotnet",
            "build",
            project / "IronGltfMeshopt.csproj",
            "--nologo",
            f"-p:RestorePackagesPath={engine.parent / 'nuget-packages'}",
        ],
        "build.log",
    )
    if code or "Build succeeded." not in text:
        raise SystemExit(f"Build failed; see {output / 'build.log'}")
    code, text = run([engine, "--headless", "--path", project, "--editor", "--import"], "import.log")
    if code:
        raise SystemExit(f"Import failed; see {output / 'import.log'}")
    code, text = run([engine, "--headless", "--path", project], "run.log")
    print(text)
    unexpected = [
        line
        for line in text.splitlines()
        if line.startswith(("ERROR:", "SCRIPT ERROR:")) and not any(e in line for e in EXPECTED_ERRORS)
    ]
    if (
        code
        or "IRON_GLTF_MESHOPT_PASS:" not in text
        or "IRON_GLTF_MESHOPT_FAIL:" in text
        or unexpected
        or "leaked" in text
    ):
        raise SystemExit(f"glTF meshopt checks failed; see {output / 'run.log'}\n" + "\n".join(unexpected))
    print("glTF meshopt checks passed")


if __name__ == "__main__":
    main()
