#!/usr/bin/env python3
"""Measure a standalone Iron reference export; size targets are informational."""

import argparse
import contextlib
import ctypes
import fcntl
import hashlib
import json
import os
import platform
import plistlib
import shutil
import statistics
import subprocess
import time
from pathlib import Path

PREFIX = "IRON_BENCHMARK:"


class RUsageV4(ctypes.Structure):
    # Public Darwin rusage_info_v4, sys/resource.h. Values are bytes or Mach ticks.
    _fields_ = [("uuid", ctypes.c_uint8 * 16)] + [
        (name, ctypes.c_uint64)
        for name in (
            "user_time system_time pkg_idle_wkups interrupt_wkups pageins wired_size "
            "resident_size phys_footprint proc_start_abstime proc_exit_abstime "
            "child_user_time child_system_time child_pkg_idle_wkups child_interrupt_wkups "
            "child_pageins child_elapsed_abstime diskio_bytesread diskio_byteswritten "
            "cpu_time_qos_default cpu_time_qos_maintenance cpu_time_qos_background "
            "cpu_time_qos_utility cpu_time_qos_legacy cpu_time_qos_user_initiated "
            "cpu_time_qos_user_interactive billed_system_time serviced_system_time "
            "logical_writes lifetime_max_phys_footprint instructions cycles billed_energy "
            "serviced_energy interval_max_phys_footprint runnable_time"
        ).split()
    ]


class MacSampler:
    def __init__(self):
        if platform.system() != "Darwin":
            raise RuntimeError("Physical-footprint collection requires macOS")
        self.lib = ctypes.CDLL("/usr/lib/libproc.dylib", use_errno=True)
        self.lib.proc_pid_rusage.argtypes = [ctypes.c_int, ctypes.c_int, ctypes.c_void_p]
        self.lib.proc_pid_rusage.restype = ctypes.c_int

    def sample(self, pid):
        usage = RUsageV4()
        if self.lib.proc_pid_rusage(pid, 4, ctypes.byref(usage)):
            raise OSError(ctypes.get_errno(), "proc_pid_rusage failed")
        return {
            "physical_footprint_bytes": usage.phys_footprint,
            "lifetime_peak_physical_footprint_bytes": usage.lifetime_max_phys_footprint,
            "rss_bytes": usage.resident_size,
        }


def digest(path):
    hasher = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            hasher.update(block)
    return hasher.hexdigest()


def inventory(bundle):
    root = bundle.resolve()
    files = []
    for path in sorted(root.rglob("*")):
        if path.is_symlink():
            if not path.resolve().is_relative_to(root):
                raise ValueError(f"Export depends on a file outside its bundle: {path}")
            files.append({"path": path.relative_to(root).as_posix(), "symlink": os.readlink(path), "bytes": 0})
        elif path.is_file():
            files.append({
                "path": path.relative_to(root).as_posix(),
                "bytes": path.stat().st_size,
                "sha256": digest(path),
            })
    return files


def advisory(actual, target):
    return {
        "actual_bytes": actual,
        "target_bytes": target or None,
        "status": "unverified"
        if actual is None
        else "disabled"
        if not target
        else "above_recommendation"
        if actual > target
        else "within_recommendation",
    }


def parse_events(log):
    events = []
    for line in log.splitlines():
        if line.startswith(PREFIX):
            events.append(json.loads(line[len(PREFIX) :]))
    if not events or events[-1].get("event") != "complete":
        raise RuntimeError("Reference game did not emit its completion receipt")
    if not any(event.get("event") == "ready" for event in events):
        raise RuntimeError("Reference game did not emit a ready receipt")
    return events


def validate_completion(events, seconds):
    completion = events[-1]
    if completion.get("elapsed_seconds", 0) < seconds:
        raise RuntimeError("Reference export completed before the requested duration")
    frames = completion.get("frames", 0)
    if not frames or completion.get("drawn_frames", 0) < frames * 0.95:
        raise RuntimeError(
            "Rendering was suspended for part of the run. Keep the reference window visible and rerun; these frame times are not comparable."
        )


@contextlib.contextmanager
def isolated_shader_cache(output, state):
    # Only the dedicated fixture's cache is managed. Keep the caller's preexisting cache.
    user_dir = Path.home() / "Library/Application Support/IronExportBenchmark"
    user_dir.mkdir(parents=True, exist_ok=True)
    shader_cache = user_dir / "shader_cache"
    backup = user_dir / f"shader_cache-preserved-{time.time_ns()}"
    with (user_dir / ".benchmark.lock").open("w") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        if state == "cold" and shader_cache.exists():
            shader_cache.rename(backup)
        try:
            yield shader_cache
        finally:
            if state == "cold" and shader_cache.exists():
                shutil.move(str(shader_cache), str(output / "shader-cache-final"))
            if backup.exists():
                backup.rename(shader_cache)


def run_once(binary, args, directory, index):
    log_path = directory / f"run-{index}.log"
    samples = []
    sampler = MacSampler()
    started = time.monotonic()
    first_ready = None
    first_rendered_frame = None
    command = [
        str(binary),
        "--",
        "--seconds",
        str(args.seconds),
        "--scenario",
        args.scenario,
        "--keep-visible",
        *(["--expect-gc-mode", args.gc_mode] if args.gc_mode != "project" else []),
    ]
    with log_path.open("w") as log:
        process = subprocess.Popen(command, cwd=directory, stdout=log, stderr=subprocess.STDOUT)
        try:
            while process.poll() is None:
                elapsed = time.monotonic() - started
                if elapsed > args.seconds + 180:
                    raise TimeoutError("Reference export exceeded its run deadline")
                try:
                    samples.append({"elapsed_seconds": elapsed, **sampler.sample(process.pid)})
                except OSError:
                    if process.poll() is None:
                        raise
                if first_ready is None or first_rendered_frame is None:
                    startup_log = log_path.read_text()
                    if first_ready is None and '"event":"ready"' in startup_log:
                        first_ready = elapsed
                    if first_rendered_frame is None and '"event":"first_frame"' in startup_log:
                        first_rendered_frame = elapsed
                time.sleep(0.05)
        finally:
            if process.poll() is None:
                process.terminate()
                try:
                    process.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait()
    output = log_path.read_text()
    if process.returncode or "ERROR:" in output or "IRON_BENCHMARK_FAIL:" in output or "leaked" in output:
        raise RuntimeError(f"Reference export failed; inspect {log_path}")
    events = parse_events(output)
    validate_completion(events, args.seconds)
    if not samples:
        raise RuntimeError("No OS memory samples collected")
    if first_ready is None or first_rendered_frame is None:
        raise RuntimeError("Missing ready or first-rendered-frame startup receipt")
    return {
        "command": command,
        "exit_code": process.returncode,
        "log": log_path.name,
        "startup_seconds_upper_bound": first_ready,
        "first_rendered_frame_seconds_upper_bound": first_rendered_frame,
        "events": events,
        "samples": samples,
        "peak_physical_footprint_bytes": max(s["lifetime_peak_physical_footprint_bytes"] for s in samples),
        "peak_sampled_rss_bytes": max(s["rss_bytes"] for s in samples),
    }


def compare(reference, result):
    if reference.get("status") != "passed" or not reference.get("performance_baseline_eligible"):
        raise ValueError("The baseline must be a completed, qualified performance run")
    if len(result["runs"]) < 5 or result["workload"].get("seconds", 0) < 120:
        raise ValueError("Performance comparison requires at least five 120-second runs")
    keys = (
        "machine",
        "os",
        "architecture",
        "scenario",
        "seconds",
        "renderer",
        "resolution",
        "fixture_sha256",
        "cache_state",
    )
    if any(reference["workload"].get(key) != result["workload"].get(key) for key in keys):
        raise ValueError("Cannot compare different machines, content, or workload settings")
    comparisons = {}
    for metric in ("frame_median_ms", "frame_p99_ms"):
        before = statistics.median(run["events"][-1][metric] for run in reference["runs"])
        after = statistics.median(run["events"][-1][metric] for run in result["runs"])
        comparisons[metric] = {"baseline": before, "current": after, "regression": after > before * 1.05}
    return comparisons


def assess_soak(run, seconds):
    # Compare settled points at the same phase of a scene's lifetime, after
    # warmup. Minima over each window reduce noise from collection cadence.
    if seconds < 1800:
        return {"status": "unverified", "reason": "Requires at least 1800 seconds of transitions"}
    events = [
        e
        for e in run["events"]
        if e.get("event") == "sample" and e.get("elapsed_seconds", 0) >= 60 and 7 <= e["elapsed_seconds"] % 10 < 9
    ]
    first = [e for e in events if e["elapsed_seconds"] < seconds * 0.3]
    last = [e for e in events if e["elapsed_seconds"] >= seconds * 0.8]
    if min(len(first), len(last)) < 10:
        return {"status": "unverified", "reason": "Insufficient settled transition samples"}
    checks = {}
    for metric, floor, fraction in (
        ("nodes", 0, 0),
        ("resources", 8, 0.05),
        ("objects", 16, 0.05),
        ("managed_live_bytes", 16 * 1024**2, 0.05),
    ):
        before = min(e[metric] for e in first)
        after = min(e[metric] for e in last)
        allowance = max(floor, before * fraction)
        checks[metric] = {
            "first_window_minimum": before,
            "last_window_minimum": after,
            "growth_allowance": allowance,
            "growth_detected": after > before + allowance,
        }
    initial = [s["physical_footprint_bytes"] for s in run["samples"] if 60 <= s["elapsed_seconds"] < seconds * 0.3]
    final = [s["physical_footprint_bytes"] for s in run["samples"] if s["elapsed_seconds"] >= seconds * 0.8]
    if not initial or not final:
        return {"status": "unverified", "reason": "Missing OS samples in comparison windows"}
    before, after = min(initial), min(final)
    allowance = max(16 * 1024**2, before * 0.05)
    checks["physical_footprint_bytes"] = {
        "first_window_minimum": before,
        "last_window_minimum": after,
        "growth_allowance": allowance,
        "growth_detected": after > before + allowance,
    }
    return {
        "status": "growth_detected" if any(c["growth_detected"] for c in checks.values()) else "stable",
        "checks": checks,
        "interpretation": "Growth requires investigation; this is not a proof of leak absence",
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--app", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--provenance", required=True, type=Path)
    parser.add_argument("--baseline", type=Path)
    parser.add_argument("--runs", type=int, default=5)
    parser.add_argument("--seconds", type=int, default=120)
    parser.add_argument("--scenario", choices=("empty", "populated", "transitions"), default="populated")
    parser.add_argument("--cache-state", choices=("cold", "warm"), default="cold")
    parser.add_argument("--memory-target", type=int, default=1_000_000_000)
    parser.add_argument("--storage-target", type=int, default=1_000_000_000)
    args = parser.parse_args()
    if args.runs < 1 or args.seconds < 5 or min(args.memory_target, args.storage_target) < 0:
        parser.error("Runs must be positive, duration at least 5 seconds, targets nonnegative")
    app = args.app.resolve()
    with (app / "Contents/Info.plist").open("rb") as stream:
        executable = plistlib.load(stream)["CFBundleExecutable"]
    binary = app / "Contents/MacOS" / executable
    provenance = json.loads(args.provenance.read_text())
    args.gc_mode = provenance.get("gc_mode", "project")
    if provenance.get("build_provenance_status") != "verified" or not provenance.get("engine_source_sha256"):
        parser.error("Performance measurements require a verified editor/template build receipt")
    for key in ("engine_revision", "sdk_version", "template_sha256", "renderer", "fixture_sha256"):
        if not provenance.get(key):
            parser.error(f"Missing export provenance: {key}")
    if provenance.get("fixture") != "benchmark" or provenance.get("binary_sha256") != digest(binary):
        parser.error("A matching benchmark export provenance receipt is required")
    files = inventory(app)
    if files != provenance.get("files"):
        parser.error("The exported bundle changed after its provenance receipt was written")
    args.output.mkdir(parents=True, exist_ok=False)
    report = {
        "schema_version": 1,
        "provenance": provenance,
        "files": files,
        "workload": {
            "machine": platform.node(),
            "os": platform.platform(),
            "architecture": platform.machine(),
            "scenario": args.scenario,
            "seconds": args.seconds,
            "renderer": provenance["renderer"],
            "resolution": [1280, 720],
            "fixture_sha256": provenance["fixture_sha256"],
            "cache_state": args.cache_state,
            "os_file_cache": "not_purged",
        },
        "runs": [],
        "memory": advisory(None, args.memory_target),
        "storage": advisory(sum(f["bytes"] for f in files), args.storage_target),
        "gpu_accounting": "Reported separately; do not add to physical footprint",
        "native_allocator_accounting": "Null when release allocator tracking is disabled; OS physical footprint remains measured",
        "managed_allocator_accounting": "Live bytes are a GC estimate; committed bytes describe the last collection and are null before the first collection",
        "resource_count_scope": "Engine resource cache; generated resources are also reflected in total object count",
    }
    try:
        with isolated_shader_cache(args.output, args.cache_state) as shader_cache:
            for index in range(args.runs):
                run_dir = args.output / f"run-{index}"
                run_dir.mkdir()
                result = run_once(binary, args, run_dir, index)
                report["runs"].append(result)
                if args.cache_state == "cold" and shader_cache.exists():
                    shutil.move(str(shader_cache), str(run_dir / "shader-cache"))
                print(
                    f"Run {index + 1}/{args.runs}: {result['peak_physical_footprint_bytes']} bytes physical footprint",
                    flush=True,
                )
        report["memory"] = advisory(
            max(run["peak_physical_footprint_bytes"] for run in report["runs"]), args.memory_target
        )
        if args.baseline:
            report["comparison"] = compare(json.loads(args.baseline.read_text()), report)
            if any(item["regression"] for item in report["comparison"].values()):
                raise RuntimeError("Frame-time regression exceeds 5%; inspect comparison")
        report["status"] = "passed"
        report["performance_baseline_eligible"] = args.runs >= 5 and args.seconds >= 120
        report["soak_duration_met"] = args.scenario == "transitions" and args.seconds >= 1800
        if args.scenario == "transitions":
            report["soak"] = [assess_soak(run, args.seconds) for run in report["runs"]]
            if any(item["status"] == "growth_detected" for item in report["soak"]):
                raise RuntimeError("Transition soak detected growth; inspect the per-metric evidence")
    except Exception as error:
        report["status"] = "failed"
        report["failure"] = str(error)
        raise
    finally:
        (args.output / "report.json").write_text(json.dumps(report, indent=2) + "\n")


if __name__ == "__main__":
    main()
