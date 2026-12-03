#!/usr/bin/env python3
"""Check graphical editor startup and early shutdown with an isolated help cache."""

import argparse
import shutil
import subprocess
import tempfile
import xml.sax.saxutils
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, default=ROOT / "bin/iron.macos.editor.dev.arm64.mono")
    args = parser.parse_args()
    engine = args.engine.resolve()
    with tempfile.TemporaryDirectory(prefix="iron-editor-", dir=ROOT / "bin") as directory:
        work = Path(directory)
        binary = work / "iron-editor"
        shutil.copy2(engine, binary)
        (work / "_sc_").touch()
        (work / "GodotSharp").symlink_to(engine.parent / "GodotSharp", target_is_directory=True)
        project = work / "project"
        project.mkdir()
        for name in (
            "Smoke.cs",
            "Smoke.tscn",
            "Smoke.cs.uid",
            "IronSmoke.csproj",
            "IronSmoke.sln",
            "project.iron",
        ):
            shutil.copy2(ROOT / "misc/iron/smoke" / name, project / name)
        # misc/iron/smoke/NuGet.Config is gitignored and only exists after build_macos.py: write the project's own.
        feed = xml.sax.saxutils.escape(str(engine.parent / "GodotSharp/Tools/nupkgs"), {'"': "&quot;"})
        (project / "NuGet.Config").write_text(
            f'<configuration><packageSources><clear/><add key="Iron" value="{feed}"/>'
            '<add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>\n'
        )
        for frames in (1, 120):
            result = subprocess.run(
                [str(binary), "--editor", "--path", str(project), "--quit-after", str(frames), "--max-fps", "60"],
                cwd=ROOT,
                text=True,
                stdout=subprocess.PIPE,
                stderr=subprocess.STDOUT,
                timeout=120,
            )
            print(result.stdout, flush=True)
            if result.returncode or any(
                marker in result.stdout for marker in ("ERROR:", "leaked", "not have been freed")
            ):
                raise RuntimeError(f"Graphical editor acceptance failed after {frames} frames")
    print("IRON_EDITOR_PASS: isolated help cache, graphical startup and early shutdown")


if __name__ == "__main__":
    main()
