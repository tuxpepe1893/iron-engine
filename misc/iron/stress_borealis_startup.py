#!/usr/bin/env python3
"""Cold start stress test of the Borealis renderer.

Runs the scene of run_borealis_render_test.py N times, each in a fresh user data folder (XDG_DATA_HOME), so every run
starts with an empty run-time shader cache like a first launch, optionally several engines at once and with busy CPU
loops running, and counts the runs that fail: a failed pixel check, an `ERROR:` line, or any line saying that Slang could
not be loaded ("isn't at", "Slang"). It exists for the flaky "The engine's Slang isn't at .../libslang.so" load
(afterwards no StandardMaterial3D surface drew for the whole run, one run in about 50 under load).

    python3 misc/iron/stress_borealis_startup.py --engine bin/iron.linuxbsd.editor.x86_64.mono --runs 30 --parallel 2 --load 3

Exit code 0 when every run passed. Needs the same things as run_borealis_render_test.py.
"""

import argparse
import contextlib
import io
import os
import shutil
import subprocess
import sys
import tempfile
import threading
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import run_borealis_render_test as render  # noqa: E402
from engine_defaults import default_engine  # noqa: E402

SLANG_MARKERS = ("isn't at", "Slang", "slang")


def one_run(index, engine, driver, keep, require_precompiled):
    """Returns (index, failure reason or None, seconds)."""
    import time

    started = time.time()
    with tempfile.TemporaryDirectory(prefix=f"iron_borealis_stress_{index}_") as tmp:
        tmp = Path(tmp)
        project = tmp / "project"
        project.mkdir()
        render.write_project(project)
        frames = tmp / "frames"
        frames.mkdir()
        data = tmp / "xdg"
        data.mkdir()
        try:
            code, output = render.run_engine(
                engine, project, frames / "frame.png", driver, {"XDG_DATA_HOME": str(data)}
            )
        except subprocess.TimeoutExpired:
            return index, "engine timed out", time.time() - started
        reason = None
        slang_lines = [line for line in output.splitlines() if any(m in line for m in SLANG_MARKERS)]
        errors = [line for line in output.splitlines() if line.startswith("ERROR:") or "Borealis: no 3D renderer" in line]
        pngs = sorted(frames.glob("frame*.png"))
        if code != 0 or not pngs:
            reason = f"engine exited with {code}, {len(pngs)} frames"
        else:
            with contextlib.redirect_stdout(io.StringIO()):
                failures = render.check(pngs[-1])
            if failures:
                reason = "pixel check: " + "; ".join(failures[:2])
        if reason is None and errors:
            reason = "engine error: " + errors[0]
        if reason is None and slang_lines:
            reason = "slang message: " + slang_lines[0]
        compiled = [line for line in output.splitlines() if "run-time shader compile" in line]
        if reason is None and require_precompiled and compiled:
            reason = f"{len(compiled)} shader(s) compiled at run time (not precompiled): " + compiled[0][:160]
        if reason is not None and keep:
            shutil.copy(pngs[-1], keep / f"fail-{index}.png") if pngs else None
            (keep / f"fail-{index}.log").write_text(output)
        elif reason is not None:
            print(f"--- run {index} output ---\n" + "\n".join(output.splitlines()[-40:]), flush=True)
        return index, reason, time.time() - started


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--engine", type=Path, default=default_engine(render.DEFAULT_ENGINE))
    parser.add_argument("--runs", type=int, default=30)
    parser.add_argument("--parallel", type=int, default=1, help="engines running at once")
    parser.add_argument("--load", type=int, default=0, help="busy CPU loops running meanwhile")
    parser.add_argument("--rendering-driver", default="opengl3")
    parser.add_argument(
        "--require-precompiled",
        action="store_true",
        help="also fail a run in which Borealis compiled any shader at run time (the build's precompile missed it)",
    )
    parser.add_argument("--keep", type=Path, help="folder for the output and frame of failed runs")
    args = parser.parse_args()
    if not args.engine.exists():
        print(f"engine binary not found: {args.engine}", file=sys.stderr)
        return 2
    if args.keep:
        args.keep.mkdir(parents=True, exist_ok=True)

    hogs = [subprocess.Popen([sys.executable, "-c", "while True: pass"]) for _ in range(args.load)]
    results = []
    lock = threading.Lock()
    pending = list(range(1, args.runs + 1))

    def worker():
        while True:
            with lock:
                if not pending:
                    return
                index = pending.pop(0)
            result = one_run(index, args.engine, args.rendering_driver, args.keep, args.require_precompiled)
            with lock:
                results.append(result)
                print(f"run {result[0]:3d}: {'ok' if result[1] is None else 'FAIL ' + result[1]} ({result[2]:.0f} s)", flush=True)

    try:
        threads = [threading.Thread(target=worker) for _ in range(max(1, args.parallel))]
        for t in threads:
            t.start()
        for t in threads:
            t.join()
    finally:
        for hog in hogs:
            hog.kill()
    failed = [r for r in results if r[1] is not None]
    print(f"{len(results)} cold starts, {len(failed)} failed")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
