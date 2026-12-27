#!/usr/bin/env python3
import copy
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

from physics_api import SNAPSHOT, differences, normalize


class PhysicsAPITests(unittest.TestCase):
    def setUp(self):
        self.api = {
            "header": {"precision": "single", "version_major": 4, "version_minor": 8},
            "classes": [
                {"name": "PhysicsServer3DExtension", "api_type": "core", "methods": [{"name": "_step", "hash": 10}]},
                {"name": "Box3DPhysicsServer3D", "api_type": "extension"},
            ],
            "singletons": [
                {"name": "PhysicsServer3D", "type": "PhysicsServer3D"},
                {"name": "Box3DPhysicsServer3D", "type": "Box3DPhysicsServer3D"},
            ],
            "native_structures": [{"name": "PhysicsServer3DExtensionRayResult", "format": "Vector3 position"}],
        }

    def test_adapter_classes_and_singletons_cannot_enter_generated_bindings(self):
        result = normalize(self.api)
        self.assertEqual([entry["name"] for entry in result["classes"]], ["PhysicsServer3DExtension"])
        self.assertEqual([entry["name"] for entry in result["singletons"]], ["PhysicsServer3D"])
        self.assertEqual(len(self.api["classes"]), 2)

    def test_virtual_hash_change_is_rejected(self):
        changed = copy.deepcopy(self.api)
        changed["classes"][0]["methods"][0]["hash"] = 11
        self.assertEqual(differences(self.api, changed), ["Class contract changed: PhysicsServer3DExtension"])

    def test_removed_virtual_is_rejected(self):
        changed = copy.deepcopy(self.api)
        changed["classes"][0]["methods"] = []
        self.assertTrue(differences(self.api, changed))

    def test_native_layout_change_is_rejected(self):
        changed = copy.deepcopy(self.api)
        changed["native_structures"][0]["format"] += "; Vector3 normal"
        self.assertEqual(differences(self.api, changed), ["API section changed: native_structures"])

    def test_private_adapter_profile_preserves_physics_contract(self):
        root = SNAPSHOT.parent
        with tempfile.TemporaryDirectory() as directory:
            output = Path(directory) / "physics_api.json"
            subprocess.run(
                [sys.executable, root / "godot-cpp/build_profile.py", root / "physics_profile.json", SNAPSHOT, output],
                check=True,
            )
            profile = json.loads(output.read_text(encoding="utf-8"))
        full = json.loads(SNAPSHOT.read_text(encoding="utf-8"))
        selected = {entry["name"]: entry for entry in profile["classes"]}
        for entry in full["classes"]:
            if entry["name"].startswith("Physics"):
                self.assertEqual(entry, selected.get(entry["name"]), entry["name"])
        self.assertEqual(full["native_structures"], profile["native_structures"])
        self.assertNotIn("EditorPlugin", selected)

    def test_wrong_precision_is_rejected(self):
        self.api["header"]["precision"] = "double"
        with self.assertRaises(ValueError):
            normalize(self.api)


if __name__ == "__main__":
    unittest.main()
