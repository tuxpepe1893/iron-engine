#!/usr/bin/env python3
"""Generate and verify the engine API used to compile the built-in physics adapters."""

import argparse
import copy
import json
import subprocess
import tempfile
from pathlib import Path

from engine_defaults import default_engine

ROOT = Path(__file__).resolve().parents[2]
SNAPSHOT = ROOT / "thirdparty/iron/engine_api.json"


def normalize(api):
    api = copy.deepcopy(api)
    if api["header"].get("precision") != "single":
        raise ValueError("The physics contract requires single precision")
    # Extension classes are registered by the adapters being built. Generating
    # wrappers for them would redefine the adapters and introduce a dependency
    # on their previously compiled implementation.
    extensions = {entry["name"] for entry in api["classes"] if entry["api_type"] == "extension"}
    api["classes"] = [entry for entry in api["classes"] if entry["name"] not in extensions]
    api["singletons"] = [entry for entry in api["singletons"] if entry["type"] not in extensions]
    # Build labels do not change the ABI. Keep version numbers, status and
    # precision, which the binding generator uses to establish compatibility.
    api["header"]["version_build"] = "custom_build"
    api["header"]["version_full_name"] = "Iron Engine"
    return api


def dump(engine):
    engine = engine.resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix="physics-api-", dir=ROOT / "bin") as directory:
        result = subprocess.run(
            [str(engine), "--headless", "--dump-extension-api"],
            cwd=directory,
            text=True,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            timeout=120,
        )
        if result.returncode or any(marker in result.stdout for marker in ("ERROR:", "WARNING:", "leaked")):
            raise RuntimeError(f"Engine API dump failed:\n{result.stdout}")
        return normalize(json.loads((Path(directory) / "extension_api.json").read_text()))


def differences(expected, actual):
    errors = []
    for key in sorted(expected.keys() | actual.keys()):
        if expected.get(key) == actual.get(key):
            continue
        if key == "classes":
            old = {entry["name"]: entry for entry in expected[key]}
            new = {entry["name"]: entry for entry in actual[key]}
            errors.extend(
                f"Class contract changed: {name}"
                for name in sorted(old.keys() | new.keys())
                if old.get(name) != new.get(name)
            )
        else:
            errors.append(f"API section changed: {key}")
    return errors


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, default=default_engine())
    parser.add_argument("--refresh", action="store_true", help="Explicitly replace the generated binding snapshot")
    args = parser.parse_args()
    if args.refresh and not args.engine.resolve(strict=True).is_relative_to((ROOT / "bin").resolve()):
        parser.error("Snapshot refresh requires a binary built inside this worktree's bin directory")
    actual = dump(args.engine)
    if args.refresh:
        SNAPSHOT.write_text(json.dumps(actual, indent="\t", ensure_ascii=False) + "\n")
        print(f"Generated engine API: {SNAPSHOT}")
        return 0
    errors = differences(json.loads(SNAPSHOT.read_text()), actual)
    for error in errors:
        print(error)
    print(f"Engine API: {len(actual['classes'])} classes; {len(errors)} mismatches")
    return bool(errors)


if __name__ == "__main__":
    raise SystemExit(main())
