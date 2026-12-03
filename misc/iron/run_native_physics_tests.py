#!/usr/bin/env python3
"""Build and run both pinned native suites, preserving commands and output as evidence."""

import argparse
import hashlib
import json
import platform
import re
import subprocess
import tempfile
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
# The upstream Box2D test CMake otherwise fetches a moving master branch.
ENKITS_REVISION = "4cba61a045d8e759bd35e5d85691bf9f7271f822"
# Cross-width SIMD replays need a wider native SIMD width than the host has (NEON has 4 lanes),
# so the suites skip them there. Any other skip fails acceptance.
HARDWARE_LIMITED_SKIP = re.compile(r"\s*(?:sub)?test skipped: \w+, native SIMD width is \d+")


def classify_skips(output):
    """Split skip lines into hardware-limited SIMD skips and every other skip."""
    hardware_limited, other = [], []
    for line in output.splitlines():
        if re.search("test skipped:", line, re.I):
            (hardware_limited if HARDWARE_LIMITED_SKIP.fullmatch(line) else other).append(line.strip())
    return hardware_limited, other


def native_source_digest(library_root):
    checksum = hashlib.sha256()
    for path in sorted(library_root.rglob("*")):
        if path.is_file() and (path.suffix in (".c", ".cpp", ".h", ".inl", ".cmake") or path.name == "CMakeLists.txt"):
            checksum.update(str(path.relative_to(library_root)).encode() + b"\0" + path.read_bytes() + b"\0")
    return checksum.hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dimension", choices=("2", "3"), action="append")
    parser.add_argument("--build-dir", type=Path, default=ROOT / "bin/native-physics")
    parser.add_argument("--jobs", type=int, default=2)
    args = parser.parse_args()
    args.build_dir = args.build_dir.resolve()
    args.build_dir.mkdir(parents=True, exist_ok=True)
    failed = []
    for dimension in args.dimension or ("2", "3"):
        build = args.build_dir / f"box{dimension}d"
        build.mkdir(exist_ok=True)
        commands = []
        started = time.monotonic()
        receipt = {
            "library": f"Box{dimension}D",
            "platform": platform.system(),
            "architecture": platform.machine(),
            "configuration": "Debug",
            "validation": True,
            "passed": False,
            "commands": commands,
        }
        library_root = ROOT / f"thirdparty/iron/box{dimension}d"
        receipt["native_source_sha256"] = native_source_digest(library_root)
        receipt["engine_revision"] = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
        log_path = build / "acceptance.log"
        receipt["log"] = str(log_path.resolve())
        with log_path.open("w") as log:

            def run(*command, cwd=build, timeout=900):
                command = [str(arg) for arg in command]
                commands.append(command)
                log.write(json.dumps(command) + "\n")
                log.flush()
                return subprocess.run(
                    command, cwd=cwd, stdout=log, stderr=subprocess.STDOUT, timeout=timeout, check=True
                )

            try:
                options = []
                if dimension == "2":
                    checkout = (
                        Path(tempfile.gettempdir()) / "iron-native-test-dependencies" / ("enkiTS-" + ENKITS_REVISION)
                    )
                    checkout.parent.mkdir(parents=True, exist_ok=True)
                    if not (checkout / ".git").exists():
                        run("git", "init", checkout)
                    current = subprocess.run(["git", "rev-parse", "HEAD"], cwd=checkout, capture_output=True, text=True)
                    if current.returncode != 0 or current.stdout.strip() != ENKITS_REVISION:
                        run(
                            "git",
                            "fetch",
                            "--depth",
                            "1",
                            "https://github.com/dougbinks/enkiTS.git",
                            ENKITS_REVISION,
                            cwd=checkout,
                        )
                        run("git", "checkout", "--detach", ENKITS_REVISION, cwd=checkout)
                    dirty = subprocess.check_output(["git", "status", "--porcelain"], cwd=checkout, text=True)
                    if dirty.strip():
                        raise RuntimeError("Native test scheduler checkout has local changes")
                    options.append(f"-DFETCHCONTENT_SOURCE_DIR_ENKITS={checkout}")
                    receipt["enkiTS_revision"] = ENKITS_REVISION
                run(
                    "cmake",
                    "-S",
                    ROOT / f"thirdparty/iron/box{dimension}d",
                    "-B",
                    build,
                    f"-DBOX{dimension}D_UNIT_TESTS=ON",
                    f"-DBOX{dimension}D_VALIDATE=ON",
                    "-DBUILD_SHARED_LIBS=OFF",
                    "-DCMAKE_BUILD_TYPE=Debug",
                    *options,
                )
                run("cmake", "--build", build, "--config", "Debug", "--parallel", args.jobs)
                executables = [build / "bin/test", build / "bin/Debug/test.exe", build / "bin/test.exe"]
                executable = next((p for p in executables if p.is_file()), None)
                if executable is None:
                    raise RuntimeError("Native suite executable was not produced")
                receipt["executable"] = str(executable.resolve())
                receipt["executable_sha256"] = hashlib.sha256(executable.read_bytes()).hexdigest()
                test_result = run(executable)
                receipt["process_exit_code"] = test_result.returncode
                log.flush()
                output = log_path.read_text()
                marker = f"All Box{dimension}D tests passed!"
                receipt["hardware_limited_skips"], other_skips = classify_skips(output)
                if marker not in output or other_skips:
                    raise RuntimeError("Native suite did not complete every test group")
                receipt["unchanged_during_run"] = (
                    native_source_digest(library_root) == receipt["native_source_sha256"]
                    and hashlib.sha256(executable.read_bytes()).hexdigest() == receipt["executable_sha256"]
                )
                if not receipt["unchanged_during_run"]:
                    raise RuntimeError("Native source or executable changed during the run")
                receipt["passed"] = True
            except (subprocess.SubprocessError, RuntimeError) as error:
                receipt["error"] = str(error)
                failed.append(dimension)
        receipt["elapsed_seconds"] = round(time.monotonic() - started, 3)
        receipt["log_sha256"] = hashlib.sha256(log_path.read_bytes()).hexdigest()
        (build / "acceptance.json").write_text(json.dumps(receipt, indent=2) + "\n")
        print(f"Box{dimension}D: {'PASS' if receipt['passed'] else 'FAIL'}; evidence: {build}", flush=True)
        if not receipt["passed"]:
            print(log_path.read_text()[-6000:], flush=True)
    return bool(failed)


if __name__ == "__main__":
    raise SystemExit(main())
