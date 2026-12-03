#!/usr/bin/env python3
import copy
import unittest

from physics_api import differences, normalize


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

    def test_wrong_precision_is_rejected(self):
        self.api["header"]["precision"] = "double"
        with self.assertRaises(ValueError):
            normalize(self.api)


if __name__ == "__main__":
    unittest.main()
