#!/usr/bin/env python3
"""Stage the licence and notice files that every Iron Engine binary release must carry.

One list of files for all packaging steps (macOS bundles, iOS/macOS/Web templates, Linux and Windows archives, the
release scripts of other platforms). It covers:

* the root notices: LICENSE.txt, COPYRIGHT.txt, AUTHORS.md, REDOT_AUTHORS.md, THIRD_PARTY_NOTICES.md,
* thirdparty/LICENSE.godot-redot.txt and every component-local LICENSE/LICENCE/COPYING/COPYRIGHT/NOTICE/AUTHORS/PATENTS file
  below thirdparty/ (plus README.ijg and the Linux/BSD header notices), under licenses/,
* the pinned dependency inventory (misc/iron/dependencies.json) and thirdparty/README.md, under licenses/,
* the licences of the redistributed managed assemblies (bin/GodotSharp/Tools/licenses, written by
  modules/mono/build_scripts/build_assemblies.py), under licenses/dotnet/.

Usage: release_notices.py DESTINATION [--managed-licenses DIR] [--require-managed]
"""

import argparse
import shutil
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]

ROOT_NOTICES = ("LICENSE.txt", "COPYRIGHT.txt", "AUTHORS.md", "REDOT_AUTHORS.md", "THIRD_PARTY_NOTICES.md")
NOTICE_PREFIXES = ("LICENSE", "LICENCE", "COPYING", "COPYRIGHT", "NOTICE", "AUTHORS", "PATENTS")
INVENTORY = (("misc/iron/dependencies.json", "dependencies.json"), ("thirdparty/README.md", "thirdparty-README.md"))
DEFAULT_MANAGED_LICENSES = ROOT / "bin/GodotSharp/Tools/licenses"


def _is_component_notice(source, thirdparty):
    return (
        source.name.upper().startswith(NOTICE_PREFIXES)
        or source.name == "README.ijg"
        or (source.is_relative_to(thirdparty / "linuxbsd_headers") and source.suffix == ".h")
    )


def notice_files(root=ROOT, managed_licenses=None, require_managed=False):
    """Returns [(source path, destination path relative to the package root)], sorted by destination.

    Root notices land at the package root, everything else below licenses/. `managed_licenses` is the directory written
    by managed_licenses.py: pass it for packages that ship bin/GodotSharp (`require_managed` makes its absence an error)."""
    root = Path(root)
    thirdparty = root / "thirdparty"
    files = [(root / name, name) for name in ROOT_NOTICES]
    for source in sorted(thirdparty.rglob("*")):
        if source.is_file() and _is_component_notice(source, thirdparty):
            files.append((source, "licenses/" + source.relative_to(thirdparty).as_posix()))
    for source, destination in INVENTORY:
        files.append((root / source, "licenses/" + destination))
    if managed_licenses is not None and Path(managed_licenses).is_dir():
        managed = Path(managed_licenses)
        for source in sorted(managed.rglob("*")):
            if source.is_file():
                files.append((source, "licenses/dotnet/" + source.relative_to(managed).as_posix()))
    elif require_managed:
        raise FileNotFoundError(
            f"The licences of the managed assemblies are missing ({managed_licenses}). Build the C# assemblies first: "
            "python3 modules/mono/build_scripts/build_assemblies.py --godot-output-dir bin"
        )
    for source, destination in files:
        if not source.is_file():
            raise FileNotFoundError(f"Release notice {source} does not exist")
    return files


def copy_release_notices(destination, root=ROOT, managed_licenses=None, require_managed=False):
    """Copy the notices into `destination` (root notices at its top, the rest in destination/licenses)."""
    destination = Path(destination)
    for source, relative in notice_files(root, managed_licenses, require_managed):
        target = destination / relative
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source, target)


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("destination", type=Path)
    parser.add_argument("--managed-licenses", type=Path, default=DEFAULT_MANAGED_LICENSES)
    parser.add_argument("--require-managed", action="store_true", help="fail when the managed licences are missing (packages with GodotSharp)")
    args = parser.parse_args()
    try:
        copy_release_notices(args.destination, managed_licenses=args.managed_licenses, require_managed=args.require_managed)
    except FileNotFoundError as error:
        print(f"error: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
