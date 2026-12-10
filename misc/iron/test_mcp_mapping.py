#!/usr/bin/env python3
"""Drives the mapping_action MCP tool against a headless editor.

Starts `--headless --mcp-server` on a temporary project, opens a 3D scene and calls every action of mapping_action:
building primitives and meshes from polygons, selecting nodes and elements, running operations (extrude, bevel, texture
alignment, boolean, ...), painting materials, clipping, the cost and hidden-face analysis, and undo and redo. Every check
reads the result back through the tool (mesh_info, list_meshes), so it sees what the editor holds.

Prints MCP_MAPPING_TEST_PASS on success.
"""

import argparse
import json
import selectors
import subprocess
import tempfile
from pathlib import Path

from engine_defaults import default_engine
from process_cleanup import kill_processes_for

CHECKS = []


def check(name, condition, detail=""):
    assert condition, f"{name}: {detail}"
    CHECKS.append(name)
    print(f"MCP_MAPPING_OK {name}")


def close(a, b, tolerance=1e-3):
    return all(abs(x - y) <= tolerance for x, y in zip(a, b))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, default=default_engine())
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="iron-mcp-mapping-") as directory, tempfile.TemporaryFile(mode="w+") as errors:
        project = Path(directory)
        (project / "project.iron").write_text(
            'config_version=5\n[application]\nconfig/name="MCP Mapping Test"\n[rendering]\nrenderer/rendering_method="gl_compatibility"\n'
        )
        process = subprocess.Popen(
            [str(args.engine.resolve()), "--headless", "--audio-driver", "Dummy", "--mcp-server", "--path", str(project)],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=errors,
            text=True,
            bufsize=1,
        )
        sequence = 0
        selector = selectors.DefaultSelector()
        selector.register(process.stdout, selectors.EVENT_READ)

        def rpc(method, params):
            nonlocal sequence
            sequence += 1
            process.stdin.write(json.dumps({"jsonrpc": "2.0", "id": sequence, "method": method, "params": params}) + "\n")
            process.stdin.flush()
            if not selector.select(60):
                raise AssertionError(f"MCP timeout: {method} {params}")
            response = json.loads(process.stdout.readline())
            assert response["id"] == sequence, response
            assert "error" not in response, response
            return response["result"]

        def tool(name, arguments, fail=False):
            result = rpc("tools/call", {"name": name, "arguments": arguments})
            assert bool(result.get("isError")) == fail, (name, arguments, result)
            return result

        def mapping(action, **arguments):
            result = tool("mapping_action", {"action": action, **arguments})
            return json.loads(result["content"][0]["text"])

        def mapping_error(action, code, **arguments):
            result = tool("mapping_action", {"action": action, **arguments}, fail=True)
            error = result["structuredContent"]["error"]
            assert error["code"] == code, (action, arguments, error)
            return error["message"]

        def info(node, **extra):
            return mapping("mesh_info", node=node, **extra)

        def face_by_normal(node, normal):
            return next(f["index"] for f in info(node)["face_list"] if close(f["normal"], normal))

        def edit(**arguments):
            return mapping("run", **arguments)

        try:
            rpc("initialize", {"protocolVersion": "2024-11-05", "capabilities": {}, "clientInfo": {"name": "mapping test", "version": "1"}})
            process.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + "\n")
            process.stdin.flush()
            tools = {item["name"]: item for item in rpc("tools/list", {})["tools"]}
            actions = tools["mapping_action"]["inputSchema"]["properties"]["action"]["enum"]
            operations = tools["mapping_action"]["inputSchema"]["properties"]["operation"]["enum"]
            check("tool-listed", {"create_primitive", "create_mesh", "select", "run", "clip", "analyze"} <= set(actions), actions)
            check("operations-listed", {"face_extrude", "edge_bevel", "texture_fit", "object_union"} <= set(operations), operations)

            # Without a scene the building actions are unavailable, status and list_primitives still answer.
            check("status-no-scene", mapping("status")["scene_open"] is False)
            mapping_error("create_primitive", "unavailable", mins=[0, 0, 0], maxs=[1, 1, 1])
            names = [p["name"] for p in mapping("list_primitives")["primitives"]]
            check("list-primitives", {"Box", "Room", "Stairs", "Cylinder", "Sphere"} <= set(names), names)

            tool("scene_action", {"action": "create", "scene_path": "res://Map.tscn", "node_type": "Node3D", "node_name": "Map"})
            tool("resource_action", {"action": "create", "path": "res://red.tres", "type": "StandardMaterial3D"})
            tool("resource_action", {"action": "create", "path": "res://blue.tres", "type": "StandardMaterial3D"})
            tool("engine_api", {"action": "call", "target": "EditorInterface", "method": "open_scene_from_path", "arguments": ["res://Map.tscn"]})
            status = mapping("status")
            check("status-scene", status["scene_open"] and status["scene"] == "res://Map.tscn" and status["mesh_count"] == 0, status)

            # Creating.
            room = mapping("create_primitive", type="Box", mins=[0, 0, 0], maxs=[2, 3, 4], name="Crate")
            check("primitive-box", (room["vertices"], room["faces"], room["edges"]) == (8, 6, 12), room)
            check("primitive-bounds", close(room["bounds_position"], [0, 0, 0]) and close(room["bounds_size"], [2, 3, 4]), room)
            check("primitive-name", room["node"] == "Crate", room)
            stairs = mapping("create_primitive", type="stairs", mins=[10, 0, 0], maxs=[12, 2, 4], sides=4, name="Steps")
            check("primitive-stairs", stairs["faces"] > 6, stairs)
            check("primitive-listed", [m["node"] for m in mapping("list_meshes")["meshes"]] == ["Crate", "Steps"])
            mapping("create_primitive", type="Room", mins=[20, 0, 0], maxs=[24, 3, 4], wall=0.2, name="Hall")
            check("primitive-room-hollow", info("Hall")["faces"] > 6)
            mapping_error("create_primitive", "not_found", type="Teapot", mins=[0, 0, 0], maxs=[1, 1, 1])
            mapping_error("create_primitive", "invalid_value", mins=[0, 0, 0], maxs=[1, 0, 1])
            mapping_error("create_primitive", "not_found", mins=[0, 0, 0], maxs=[1, 1, 1], material="res://missing.tres")
            check("primitive-material", info(mapping("create_primitive", mins=[40, 0, 0], maxs=[41, 1, 1], material="res://red.tres", name="Red")["node"])["materials"] == ["res://red.tres"])

            tetra = mapping(
                "create_mesh",
                name="Tetra",
                vertices=[[30, 0, 0], [32, 0, 0], [31, 0, 2], [31, 2, 1]],
                faces=[[0, 2, 1], [0, 1, 3], [1, 2, 3], [2, 0, 3]],
            )
            check("mesh-created", (tetra["vertices"], tetra["faces"], tetra["edges"]) == (4, 4, 6), tetra)
            check("mesh-bounds", close(tetra["bounds_position"], [30, 0, 0]) and close(tetra["bounds_size"], [2, 2, 2]), tetra)
            outward = all(
                sum((a - b) * n for a, b, n in zip(f["center"], [31, 0.67, 0.75], f["normal"])) > 0
                for f in info("Tetra")["face_list"]
            )
            check("mesh-winding-outward", outward, info("Tetra"))
            mapping_error("create_mesh", "invalid_value", vertices=[[0, 0, 0], [1, 0, 0]], faces=[[0, 1, 5]])
            mapping_error("create_mesh", "invalid_value", vertices=[[0, 0, 0], [1, 0, 0]], faces=[[0, 1]])
            check("mesh-per-face-material", info(mapping("create_mesh", name="Quad", vertices=[[50, 0, 0], [51, 0, 0], [51, 0, 1], [50, 0, 1]], faces=[{"vertices": [0, 1, 2, 3], "material": "res://blue.tres"}])["node"])["face_list"][0]["material"] == "res://blue.tres")

            # Reading.
            crate = info("Crate", include_vertices=True)
            areas = sorted(round(f["area"], 3) for f in crate["face_list"])
            check("mesh-info-faces", areas == [6.0, 6.0, 8.0, 8.0, 12.0, 12.0], areas)
            check("mesh-info-triangles", crate["triangles"] == 12 and all(f["triangles"] == 2 for f in crate["face_list"]), crate)
            check("mesh-info-vertices", len(crate["vertex_list"]) == 8, crate)
            check("mesh-info-limit", len(info("Crate", limit=2)["face_list"]) == 2)
            mapping_error("mesh_info", "not_found", node="Nope")

            # Selecting and editing.
            top = face_by_normal("Crate", [0, 1, 0])
            selected = mapping("select", node="Crate", mode="face", faces=[top])
            check("select-face", selected["mode"] == "face" and selected["faces"] == [top] and selected["nodes"] == ["Crate"], selected)
            mapping_error("select", "not_found", node="Crate", mode="face", faces=[99])
            mapping_error("select", "invalid_value", node="Crate", mode="vertex", faces=[0])
            mapping_error("select", "invalid_value", mode="sphere")
            mapping("select", node="Crate", mode="face", faces=[top])
            extruded = edit(operation="face_extrude", params={"distance": 1.5})
            check("extrude-changed", extruded["changed"] and extruded["operation"] == "face_extrude", extruded)
            after = info("Crate")
            check("extrude-faces", after["faces"] == 10 and close(after["bounds_size"], [2, 4.5, 4]), after)
            check("extrude-selects-new-face", len(extruded["faces"]) == 1, extruded)
            check("undo", mapping("undo")["done"] and info("Crate")["faces"] == 6)
            # The editor's own undo bookkeeping follows (Edit > Undo and Redo read it).
            check("undo-moves-editor-stacks", mapping("status")["can_redo"] is True)
            check("redo", mapping("redo")["done"] and info("Crate")["faces"] == 10)
            check("redo-moves-editor-stacks", mapping("status")["can_redo"] is False and mapping("status")["can_undo"] is True)
            check("redo-empty", mapping("redo")["done"] is False)
            mapping("undo")

            mapping("select", node="Crate", mode="face", faces=[top])
            edit(operation="face_inset", params={"distance": 0.25})
            check("inset", info("Crate")["faces"] == 10)
            mapping("undo")
            mapping("select", node="Crate", mode="face", faces=[top])
            sliced = edit(operation="face_quad_slice", params={"slice_x": 2, "slice_y": 2})
            check("quad-slice", sliced["changed"] and info("Crate")["faces"] > 6, sliced)
            mapping("undo")

            # Edges: a bevel adjusts a preview that the call applies with its params.
            corners = info("Crate")["face_list"][top]["vertices"]
            mapping("select", node="Crate", mode="edge", edges=[[min(corners[0], corners[1]), max(corners[0], corners[1])]])
            bevel = edit(operation="edge_bevel", params={"width": 0.3, "segments": 2})
            check("bevel", bevel["changed"] and info("Crate")["faces"] == 8, bevel)
            mapping("undo")
            check("bevel-undo", info("Crate")["faces"] == 6)
            mapping_error("select", "not_found", node="Crate", mode="edge", edges=[[0, 7]])

            # Vertices.
            mapping("select", node="Crate", mode="vertex", vertices=[0, 1])
            check("select-vertices-add", mapping("select", mode="vertex", vertices=[2], add=True)["vertices"] == [0, 1, 2])
            mapping("select", mode="vertex", vertices=[0, 1])
            merged = edit(operation="vertex_merge")
            check("vertex-merge", merged["changed"] and info("Crate")["vertices"] == 7, merged)
            mapping("undo")

            # Connect Vertex Path joins the vertices in the order they were given (issue 301): the ids are the selection order.
            connect_box = mapping("create_primitive", type="Box", mins=[100, 0, 0], maxs=[102, 2, 2], name="ConnectBox")["node"]
            points = info(connect_box, include_vertices=True)["vertex_list"]
            top_vertices = [i for i, point in enumerate(points) if point[1] > 1]
            check("connect-top-vertices", len(top_vertices) == 4, points)
            diagonal = [i for i in top_vertices[1:] if abs(points[i][0] - points[top_vertices[0]][0]) > 1 and abs(points[i][2] - points[top_vertices[0]][2]) > 1][0]
            before = info(connect_box)
            for order in ([top_vertices[0], diagonal], [diagonal, top_vertices[0]]):
                mapping("select", node=connect_box, mode="vertex", vertices=order)
                connected = edit(operation="vertex_connect")
                after = info(connect_box)
                check("vertex-connect-two", connected["changed"] and (after["vertices"], after["faces"], after["edges"]) == (8, before["faces"] + 1, before["edges"] + 1), (order, connected, after))
                mapping("undo")
                check("vertex-connect-two-undo", info(connect_box)["data_hash"] == before["data_hash"])
            # Three vertices: the path runs through them in the order given, so the cut is the diagonal between the first and
            # the last vertex that are not neighbours on the face, and another order cuts the other diagonal.
            corner = [i for i in top_vertices if i not in (top_vertices[0], diagonal)]
            hashes = []
            for first, second, third, add_last in ((top_vertices[0], diagonal, corner[0], False), (corner[0], corner[1], top_vertices[0], True)):
                mapping("select", node=connect_box, mode="vertex", vertices=[first, second] if add_last else [first, second, third])
                if add_last:
                    mapping("select", mode="vertex", vertices=[third], add=True)
                connected = edit(operation="vertex_connect")
                after = info(connect_box)
                check("vertex-connect-three", connected["changed"] and (after["vertices"], after["faces"], after["edges"]) == (8, before["faces"] + 1, before["edges"] + 1), (connected, after))
                hashes.append(after["data_hash"])
                mapping("undo")
            check("vertex-connect-three-order", hashes[0] != hashes[1], hashes)

            # Failures carry the editor's message.
            mapping("select", node="Crate", mode="face", faces=[])
            message = mapping_error("run", "call_failed", operation="face_extrude")
            check("run-nothing-selected", "select" in message.lower(), message)
            mapping_error("run", "unknown_action", operation="frobnicate")
            mapping_error("run", "invalid_value", operation="face_extrude", params={"colour": 3})
            check("run-failure-changes-nothing", info("Crate")["faces"] == 6)

            # Rejected calls change nothing: not the selection, the panel fields nor the undo history.
            for bad in (2, 129, 1.5, "abc", 10000000):
                mapping_error("create_primitive", "invalid_value", type="Cylinder", mins=[0, 0, 0], maxs=[1, 1, 1], sides=bad)
            for bad in (-1, 0, "thick"):
                mapping_error("create_primitive", "invalid_value", type="Room", mins=[0, 0, 0], maxs=[4, 3, 4], wall=bad)
            check("primitive-rejected-adds-nothing", len(mapping("list_meshes")["meshes"]) == 7)
            mapping("select", node="Crate", mode="face", faces=[top])
            mapping_error("select", "invalid_value", node="Steps", mode="sphere")
            mapping_error("select", "not_found", node="Steps", mode="face", faces=[999])
            kept = mapping("status")
            check("select-rejected-keeps-selection", kept["nodes"] == ["Crate"] and kept["faces"] == [top], kept)
            mapping_error("run", "invalid_value", operation="face_extrude", params={"distance": 3, "bogus": 1})
            mapping_error("run", "invalid_value", operation="face_extrude", params={"distance": "far"})
            mapping_error("run", "invalid_value", operation="face_extrude", params={"round": 1})
            mapping_error("run", "invalid_value", operation="face_extrude", mode="sphere")
            edit(operation="face_extrude", params={"distance": 3})
            check("run-params", close(info("Crate")["bounds_size"], [2, 6, 4]), info("Crate"))
            mapping("undo")
            edit(operation="face_extrude")
            check("run-params-restored", abs(info("Crate")["bounds_size"][1] - 6) > 0.1, info("Crate"))
            mapping("undo")
            mapping_error("set_material", "invalid_value", material="res://red.tres", node="Crate", mode="sphere")

            # A failed run leaves no undo step behind: the next undo reverts the creation before it.
            mapping("create_primitive", mins=[60, 0, 0], maxs=[61, 1, 1], name="Idle")
            mapping("select", node="Idle", mode="face", faces=[])
            mapping_error("run", "call_failed", operation="face_extrude")
            check("failed-run-no-step", mapping("undo")["done"] and len(mapping("list_meshes")["meshes"]) == 7, mapping("list_meshes"))
            mapping("redo")

            # Materials and texture alignment.
            mapping("select", node="Crate", mode="face", faces=[top])
            mapping("set_material", material="res://red.tres")
            faces = info("Crate")["face_list"]
            check("material-face", faces[top]["material"] == "res://red.tres" and sum(f["material"] == "res://red.tres" for f in faces) == 1, faces)
            check("material-undo", mapping("undo")["done"] and sum(f["material"] == "res://red.tres" for f in info("Crate")["face_list"]) == 0)
            mapping("set_material", node="Crate", material="res://blue.tres")
            check("material-all", all(f["material"] == "res://blue.tres" for f in info("Crate")["face_list"]))
            mapping("set_material", node="Crate", faces=[top], material="res://red.tres")
            check("material-faces-arg", info("Crate")["face_list"][top]["material"] == "res://red.tres")
            mapping_error("set_material", "not_found", node="Crate", material="res://missing.tres")

            mapping("select", node="Crate", mode="texture", faces=[top])
            before = info("Crate")["face_list"][top]
            aligned = edit(operation="texture_set_parameters", params={"scale_u": 0.5, "scale_v": 0.25, "offset_u": 3, "offset_v": 4})
            texture = info("Crate")["face_list"][top]
            check("texture-set-parameters", aligned["changed"] and close(texture["texture_scale"], [0.5, 0.25]) and close(texture["texture_offset"], [3, 4]), (before, texture))
            fit = edit(operation="texture_fit", params={"repeat_u": 1, "repeat_v": 1})
            check("texture-fit", fit["changed"] and info("Crate")["face_list"][top]["texture_scale"] != texture["texture_scale"], info("Crate")["face_list"][top])
            shifted = info("Crate")["face_list"][top]["texture_offset"]
            edit(operation="texture_shift_right", params={"shift_step": 8})
            check("texture-shift", info("Crate")["face_list"][top]["texture_offset"] != shifted)
            edit(operation="texture_align_world")
            axis = info("Crate")["face_list"][top]["texture_u_axis"]
            check("texture-align-world", close(axis, [1, 0, 0]) or close(axis, [0, 0, 1]), axis)
            mapping("select", node="Crate", mode="texture", faces=[top])
            check("texture-rotate", edit(operation="texture_rotate_cw", params={"rotate_step": 90})["changed"])

            # Objects.
            before_count = len(mapping("list_meshes")["meshes"])
            mirrored = edit(operation="object_mirror_x", node="Steps", mode="object")
            check("object-mirror", mirrored["changed"] and mirrored["nodes"] == ["Steps"], mirrored)
            mapping("undo")
            mapping("create_primitive", mins=[60, 0, 0], maxs=[62, 2, 2], name="A")
            mapping("create_primitive", mins=[61, 0, 0], maxs=[63, 2, 2], name="B")
            united = edit(operation="object_union", nodes=["A", "B"], mode="object")
            check("object-union", united["changed"] and len(mapping("list_meshes")["meshes"]) == before_count + 1, united)
            check("object-union-bounds", any(close(m["bounds_position"], [60, 0, 0]) and close(m["bounds_size"], [3, 2, 2]) for m in mapping("list_meshes")["meshes"]), mapping("list_meshes"))
            mapping_error("run", "not_found", operation="object_flip", node="Nope")

            # Clipping.
            mapping("create_primitive", mins=[100, 0, 0], maxs=[102, 2, 2], name="Slab")
            clipped = mapping("clip", node="Slab", point=[101, 0, 0], normal=[1, 0, 0], keep="front")
            slab = next(m for m in clipped["meshes"] if m["node"] == "Slab")
            check("clip-front", close(slab["bounds_size"], [1, 2, 2]) and close(slab["bounds_position"], [101, 0, 0]), slab)
            check("clip-capped", slab["faces"] == 6, slab)
            mapping("undo")
            check("clip-undo", close(info("Slab")["bounds_size"], [2, 2, 2]))
            count = len(mapping("list_meshes")["meshes"])
            both = mapping("clip", node="Slab", point=[101, 0, 0], normal=[1, 0, 0], keep="both")
            check("clip-both", len(both["meshes"]) == count + 1, both)
            mapping("undo")
            mapping_error("clip", "invalid_value", node="Slab", point=[0, 0, 0], normal=[0, 0, 0])
            mapping_error("clip", "invalid_value", node="Slab", point=[0, 0, 0], normal=[1, 0, 0], keep="left")

            # Analysis: a crate standing on a floor hides the crate's bottom face and part of the floor stays visible.
            mapping("create_primitive", mins=[200, -1, 0], maxs=[210, 0, 10], name="Floor")
            mapping("create_primitive", mins=[203, 0, 3], maxs=[205, 2, 5], name="Stand")
            cost = mapping("analyze", kind="cost")
            check("analyze-cost", cost["faces"] > 0 and cost["triangles"] >= cost["faces"] and any(m["name"] == "Floor" for m in cost["meshes"]), cost)
            hidden = mapping("analyze", kind="hidden_faces")
            check("analyze-hidden", hidden["hidden_faces"] >= 1, hidden)
            materials = len(info("Stand")["materials"])
            painted = mapping("analyze", kind="nodraw_hidden")
            check("analyze-nodraw-material", len(info("Stand")["materials"]) == materials + 1, info("Stand"))
            check("analyze-nodraw-applied", painted["hidden_faces"] == hidden["hidden_faces"], painted)
            check("analyze-nodraw-resolved", mapping("analyze", kind="hidden_faces")["hidden_faces"] == 0)
            check("analyze-nodraw-undo", mapping("undo")["done"] and mapping("analyze", kind="hidden_faces")["hidden_faces"] == hidden["hidden_faces"])
            mapping_error("analyze", "invalid_value", kind="weight")

            # Undo and redo audit. Most operations change the mesh in place and record the result as an undo step without running
            # it again (commit_action(false)), so each must leave the same state after undo, redo, undo and redo as it had at the
            # start and the end of the call. The state is everything mesh_info reports for every mesh made since, with its
            # data_hash (the whole mesh data), and the bounds of the others.
            known = {m["node"] for m in mapping("list_meshes")["meshes"]}
            audited = []

            def scene_state():
                state = {}
                for m in mapping("list_meshes")["meshes"]:
                    state[m["node"]] = m if m["node"] in known else info(m["node"], include_vertices=True, limit=5000)
                return state

            tops = {}  # The vertices of each audited mesh's top face, read before a setup step deletes it.

            def top(node):
                return tops[node]

            def top_edges(node):
                c = top(node)
                return [[min(c[i], c[(i + 1) % 4]), max(c[i], c[(i + 1) % 4])] for i in range(4)]

            def audit(label, make, run, setup=(), changes=True, other=None):
                node = f"Audit{len(audited)}"
                audited.append(label)
                kind, arguments = make
                mapping(kind, name=node, **arguments)
                if any(f["normal"] == [0, 1, 0] or close(f["normal"], [0, 1, 0]) for f in info(node)["face_list"]):
                    tops[node] = info(node)["face_list"][face_by_normal(node, [0, 1, 0])]["vertices"]
                steps = 2  # The mesh and the operation, then the setup steps and the second mesh.
                if other:
                    mapping(other[0], name=node + "B", **other[1])
                    steps += 1
                for operation, selection, params in setup:
                    edit(operation=operation, node=node, params=params, **selection(node))
                    steps += 1
                before = scene_state()
                result = run(node)
                after = scene_state()
                check(f"audit-{label}-changes", after != before and (not changes or result.get("changed", True)), result)
                for expected, step in ((before, "undo"), (after, "redo"), (before, "undo-again"), (after, "redo-again")):
                    done = mapping("redo" if step.startswith("redo") else "undo")["done"]
                    state = scene_state()
                    differs = sorted(k for k in set(state) | set(expected) if state.get(k) != expected.get(k))
                    check(f"audit-{label}-{step}", done and state == expected, differs)
                for _ in range(steps):
                    mapping("undo")
                check(f"audit-{label}-cleaned", {m["node"] for m in mapping("list_meshes")["meshes"]} == known)

            def op(operation, selection=lambda node: {}, **params):
                return lambda node: edit(operation=operation, node=node, params=params, **selection(node))

            def vertices(*which):
                return lambda node: {"mode": "vertex", "vertices": [top(node)[i] for i in which]}

            def edges(*which):
                return lambda node: {"mode": "edge", "edges": [top_edges(node)[i] for i in which]}

            def faces(mode="face", normals=([0, 1, 0],)):
                return lambda node: {"mode": mode, "faces": [face_by_normal(node, n) for n in normals]}

            box = ("create_primitive", {"type": "Box", "mins": [300, 0, 0], "maxs": [302, 3, 4]})
            off_grid = ("create_primitive", {"type": "Box", "mins": [300, 0, 0], "maxs": [302.3, 3.3, 4.3]})
            cylinder = ("create_primitive", {"type": "Cylinder", "mins": [300, 0, 0], "maxs": [302, 3, 4], "sides": 8})
            quads = ("create_mesh", {"vertices": [[300, 0, 0], [301, 0, 0], [301, 0, 1], [300, 0, 1], [300, 2, 0], [301, 2, 0], [301, 2, 1], [300, 2, 1]], "faces": [[0, 1, 2, 3], [4, 7, 6, 5]]})
            delete_top = [("face_delete", faces(), {})]
            for operation, selection, params in (
                ("vertex_merge", vertices(0, 1), {}),
                ("vertex_weld", vertices(0, 1), {"weld_distance": 5}),
                ("vertex_dissolve", vertices(0), {}),
                ("vertex_bevel", vertices(0), {"distance": 0.3}),
                ("edge_split", edges(0), {}),
                ("edge_connect", edges(0, 2), {}),
                ("edge_collapse", edges(0), {}),
                ("edge_dissolve", edges(0), {}),
                ("edge_bevel", edges(0), {"width": 0.3, "segments": 2}),
                ("edge_hard", edges(0, 1), {}),
                ("edge_soft", edges(0, 1), {}),
                ("edge_delete", edges(0), {}),
                ("edge_quick_bevel", edges(0), {}),
                ("face_extrude", faces(), {"distance": 1}),
                ("face_inset", faces(), {"distance": 0.25}),
                ("face_delete", faces(), {}),
                ("face_detach", faces(), {}),
                ("face_extract", faces(), {}),
                ("face_collapse", faces(), {}),
                ("face_flip", faces(), {}),
                ("face_triangulate", faces(), {}),
                ("face_quad_slice", faces(), {"slice_x": 2, "slice_y": 2}),
                ("face_subdivide", faces(), {}),
                ("face_smooth", faces(), {}),
                ("face_duplicate", faces(), {}),
                ("object_flip", lambda node: {"mode": "object"}, {}),
                ("object_mirror_x", lambda node: {"mode": "object"}, {}),
                ("object_mirror_y", lambda node: {"mode": "object"}, {}),
                ("object_mirror_z", lambda node: {"mode": "object"}, {}),
            ):
                audit(operation, box, op(operation, selection, **params))
            audit("vertex_snap_to_grid", off_grid, op("snap_to_grid", vertices(0, 1, 2, 3)))
            audit("edge_fill_hole", box, op("edge_fill_hole", edges(0, 1, 2, 3)), setup=delete_top)
            audit("edge_arch", box, op("edge_arch", edges(0), distance=0.5, segments=3), setup=delete_top)
            audit("edge_extend", box, op("edge_extend", edges(0, 1, 2, 3), distance=0.5), setup=delete_top)
            audit("edge_bridge", quads, lambda node: edit(operation="edge_bridge", node=node, mode="edge", edges=[[0, 1], [1, 2], [2, 3], [0, 3], [4, 5], [5, 6], [6, 7], [4, 7]], params={"segments": 2}))
            audit("edge_merge", quads, lambda node: edit(operation="edge_merge", node=node, mode="edge", edges=[[0, 1], [4, 5]]))
            strip = ("create_mesh", {"vertices": [[300, 0, 0], [301, 0, 0], [302, 0, 0], [302, 0, 1], [301, 0, 1], [300, 0, 1]], "faces": [[0, 5, 4, 1], [1, 4, 3, 2]]})
            audit("face_combine", strip, op("face_combine", lambda node: {"mode": "face", "faces": [0, 1]}))
            audit("face_thicken", strip, op("face_thicken", lambda node: {"mode": "face", "faces": [0, 1]}, distance=0.5))
            audit("face_bridge", box, op("face_bridge", faces(normals=([0, 1, 0], [0, -1, 0]))))
            audit("object_center_origin", box, op("object_center_origin", lambda node: {"mode": "object"}), setup=[("face_extrude", faces(), {"distance": 2})])
            audit("nodraw_hidden", box, lambda node: mapping("analyze", kind="nodraw_hidden"), other=("create_primitive", {"type": "Box", "mins": [300, 3, 0], "maxs": [302, 5, 4]}))
            audit("object_separate", quads, op("object_separate", lambda node: {"mode": "object"}))
            for operation in ("texture_fit", "texture_align_world", "texture_align_face", "texture_justify_left", "texture_justify_right", "texture_justify_top", "texture_justify_bottom", "texture_justify_center", "texture_shift_left", "texture_shift_right", "texture_shift_up", "texture_shift_down", "texture_rotate_cw", "texture_rotate_ccw", "texture_wrap", "texture_scale_u_up", "texture_scale_u_down", "texture_scale_v_up", "texture_scale_v_down"):
                audit(operation, box, op(operation, faces("texture")), setup=[("texture_set_parameters", faces("texture"), {"rotation": 33, "scale_u": 0.7, "offset_u": 5})])
            audit("texture_set_parameters", box, op("texture_set_parameters", faces("texture"), scale_u=0.5, scale_v=0.25, offset_u=3, offset_v=4))
            audit("set_material", box, lambda node: mapping("set_material", node=node, faces=[face_by_normal(node, [0, 1, 0])], material="res://red.tres"))
            for operation in ("object_union", "object_subtract", "object_intersect", "object_merge", "object_merge_by_edge"):
                x = 302 if operation == "object_merge_by_edge" else 301  # Touching, or overlapping for the booleans.
                other = ("create_primitive", {"type": "Box", "mins": [x, 0, 0], "maxs": [x + 2, 3, 4]})
                audit(operation, box, lambda node, operation=operation: edit(operation=operation, nodes=[node, node + "B"], mode="object"), other=other)
            check("audit-covered", len(audited) >= 60, audited)

            mapping_error("frobnicate", "unknown_action")
            mapping_error("select", "not_found", node="Missing/Node")
            status = mapping("status")
            check("status-mapping-enabled", status["mapping_enabled"] and status["mesh_count"] >= 8, status)

            # The scene saves with the meshes.
            tool("engine_api", {"action": "call", "target": "EditorInterface", "method": "save_scene", "arguments": []})
            saved = (project / "Map.tscn").read_text()
            check("scene-saved", saved.count("PolygonMeshInstance3D") >= 8 and 'name="Crate"' in saved, saved[:400])
        finally:
            process.stdin.close()
            try:
                process.wait(timeout=20)
            except subprocess.TimeoutExpired:
                process.kill()
            kill_processes_for(project)
        errors.seek(0)
        log = errors.read()
        bad = [line for line in log.splitlines() if line.startswith(("ERROR:", "SCRIPT ERROR:", "USER ERROR:")) or "leaked" in line]
        assert not bad, "\n".join(bad[:20])
    print(f"MCP_MAPPING_TEST_PASS {len(CHECKS)} checks")


if __name__ == "__main__":
    main()
