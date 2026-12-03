import json
import os
import sys
import tempfile
import unittest
from pathlib import Path

from benchmark_macos import MacSampler, advisory, assess_soak, compare, inventory, parse_events, validate_completion


class BenchmarkTests(unittest.TestCase):
    def test_targets_are_advisory_and_can_be_disabled(self):
        self.assertEqual(advisory(2_000_000_000, 1_000_000_000)["status"], "above_recommendation")
        self.assertEqual(advisory(2_000_000_000, 0)["status"], "disabled")
        self.assertEqual(advisory(None, 1_000_000_000)["status"], "unverified")

    def test_inventory_counts_runtime_and_assets_without_following_symlinks(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            (root / "game").write_bytes(b"native")
            (root / "runtime").mkdir()
            (root / "runtime/coreclr").write_bytes(b"managed")
            (root / "assets.pck").write_bytes(b"assets")
            (root / "alias").symlink_to("game")
            files = inventory(root)
            self.assertEqual(sum(item["bytes"] for item in files), 19)
            self.assertEqual(len(files), 4)
            (root / "external").symlink_to(root.parent)
            with self.assertRaises(ValueError):
                inventory(root)

    def test_completion_requires_ready_and_valid_json(self):
        with self.assertRaises(RuntimeError):
            parse_events('IRON_BENCHMARK:{"event":"ready"}')
        with self.assertRaises(RuntimeError):
            parse_events('IRON_BENCHMARK:{"event":"complete"}')
        with self.assertRaises(json.JSONDecodeError):
            parse_events("IRON_BENCHMARK:broken")
        self.assertEqual(
            len(parse_events('noise\nIRON_BENCHMARK:{"event":"ready"}\nIRON_BENCHMARK:{"event":"complete"}')), 2
        )

    def test_compare_rejects_changed_content_and_detects_p99_regression(self):
        before = {
            "status": "passed",
            "performance_baseline_eligible": True,
            "workload": {"fixture_sha256": "abc", "seconds": 120},
            "runs": [{"events": [{"frame_median_ms": 10, "frame_p99_ms": 20}]}] * 5,
        }
        after = {
            "workload": {"fixture_sha256": "abc", "seconds": 120},
            "runs": [{"events": [{"frame_median_ms": 10, "frame_p99_ms": 22}]}] * 5,
        }
        self.assertTrue(compare(before, after)["frame_p99_ms"]["regression"])
        after["workload"]["fixture_sha256"] = "changed"
        with self.assertRaises(ValueError):
            compare(before, after)
        after["workload"]["fixture_sha256"] = "abc"
        before["status"] = "failed"
        with self.assertRaises(ValueError):
            compare(before, after)

    def test_suspended_drawing_and_short_runs_cannot_pass(self):
        event = {"elapsed_seconds": 120, "frames": 1000, "drawn_frames": 999}
        validate_completion([event], 120)
        with self.assertRaises(RuntimeError):
            validate_completion([event], 1800)
        with self.assertRaises(RuntimeError):
            validate_completion([{**event, "drawn_frames": 200}], 120)

    @unittest.skipUnless(sys.platform == "darwin", "Darwin kernel sampler")
    def test_live_footprint_has_nonzero_bytes_and_high_water_mark(self):
        sample = MacSampler().sample(os.getpid())
        self.assertGreater(sample["physical_footprint_bytes"], 0)
        self.assertGreater(sample["rss_bytes"], 0)
        self.assertGreaterEqual(sample["lifetime_peak_physical_footprint_bytes"], sample["physical_footprint_bytes"])

    def test_soak_detects_growth_without_an_absolute_memory_cap(self):
        run = {
            "events": [
                {
                    "event": "sample",
                    "elapsed_seconds": t,
                    "nodes": 500,
                    "resources": 50,
                    "objects": 600,
                    "managed_live_bytes": 2_000_000_000,
                }
                for t in range(68, 1800, 10)
            ],
            "samples": [{"elapsed_seconds": t, "physical_footprint_bytes": 3_000_000_000} for t in range(60, 1800)],
        }
        self.assertEqual(assess_soak(run, 120)["status"], "unverified")
        self.assertEqual(assess_soak(run, 1800)["status"], "stable")
        for event in run["events"]:
            if event["elapsed_seconds"] > 1440:
                event["nodes"] += 1
        result = assess_soak(run, 1800)
        self.assertEqual(result["status"], "growth_detected")
        self.assertTrue(result["checks"]["nodes"]["growth_detected"])


if __name__ == "__main__":
    unittest.main()
