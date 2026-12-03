#!/usr/bin/env python3
"""Exercise cold Compatibility project startup with the default and Dracula Light presets."""

import argparse
import re
import shutil
import subprocess
import tempfile
from pathlib import Path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, required=True)
    args = parser.parse_args()
    engine = args.engine.resolve()
    version = subprocess.check_output([str(engine), "--version"], text=True, timeout=30).strip()
    assert version == '0.2.0 "Jackboot"', version
    with tempfile.TemporaryDirectory(prefix="iron-new-project-") as directory:
        work = Path(directory)
        binary = work / "iron-editor"
        shutil.copy2(engine, binary)
        (work / "_sc_").touch()
        (work / "GodotSharp").symlink_to(engine.parent / "GodotSharp", target_is_directory=True)
        for preset in ("Default", "Dracula Light"):
            project = work / preset
            project.mkdir()
            (project / "project.iron").write_text(
                'config_version=5\n[application]\nconfig/name="Startup acceptance"\n'
                '[rendering]\nrenderer/rendering_method="gl_compatibility"\n'
            )
            if preset == "Dracula Light":
                settings = next((work / "editor_data").rglob("editor_settings-*.tres"))
                text = settings.read_text()
                text = re.sub(
                    r'interface/theme/color_preset = "[^"]*"', 'interface/theme/color_preset = "Dracula Light"', text
                )
                settings.write_text(text)
            result = subprocess.run(
                [str(binary), "--editor", "--path", str(project), "--quit-after", "120", "--max-fps", "60"],
                text=True,
                stdout=subprocess.PIPE,
                stderr=subprocess.STDOUT,
                timeout=120,
            )
            print(result.stdout, flush=True)
            if result.returncode or "ERROR:" in result.stdout:
                raise RuntimeError(f"{preset}: editor startup failed")
            settings = next((work / "editor_data").rglob("editor_settings-*.tres"))
            text = settings.read_text()
            assert f'interface/theme/color_preset = "{preset}"' in text, text
            metadata = (project / ".iron/editor/project_metadata.cfg").read_text()
            assert 'iron_version="0.2.0 \\"Jackboot\\""' in metadata, metadata
            print(f"IRON_NEW_PROJECT_PASS: {preset}, cold Compatibility startup", flush=True)


if __name__ == "__main__":
    main()
