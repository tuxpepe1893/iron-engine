"""Shared default for the `--engine` option of the scripts under misc/iron and the module test runners."""

import os
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
MACOS_APP = Path("/Applications/Iron Engine.app/Contents/MacOS/iron-engine")


def newest_built_engine():
    """The most recently built C# editor binary in <repo>/bin (iron.<platform>.editor[.dev].<arch>[.llvm].mono), or None."""
    candidates = [p for p in (ROOT / "bin").glob("iron.*.editor*.mono") if p.is_file()]
    return max(candidates, key=lambda p: p.stat().st_mtime) if candidates else None


def default_engine(fallback=MACOS_APP):
    """$IRON_ENGINE, else the newest editor build in bin/, else `fallback` (the installed macOS app unless given)."""
    configured = os.environ.get("IRON_ENGINE")
    if configured:
        return Path(configured)
    return newest_built_engine() or fallback
