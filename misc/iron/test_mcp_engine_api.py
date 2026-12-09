#!/usr/bin/env python3
"""Exercise the real editor/engine MCP API, physics registry, and live game bridge."""

import argparse
import json
import selectors
import subprocess
import tempfile
import time
from pathlib import Path

from engine_defaults import default_engine
from process_cleanup import kill_processes_for

ROOT = Path(__file__).resolve().parents[2]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, default=default_engine())
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="iron-full-mcp-") as directory, tempfile.TemporaryFile(mode="w+") as errors:
        project = Path(directory)
        (project / "project.iron").write_text(
            'config_version=5\n[application]\nconfig/name="Iron API Test"\n[rendering]\nrenderer/rendering_method="gl_compatibility"\n'
        )
        process = subprocess.Popen(
            [
                str(args.engine.resolve()),
                "--headless",
                "--audio-driver",
                "Dummy",
                "--mcp-server",
                "--path",
                str(project),
            ],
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
            process.stdin.write(
                json.dumps({"jsonrpc": "2.0", "id": sequence, "method": method, "params": params}) + "\n"
            )
            process.stdin.flush()
            if not selector.select(45):
                raise AssertionError(f"MCP timeout: {method} {params}")
            response = json.loads(process.stdout.readline())
            assert response["id"] == sequence, response
            assert "error" not in response, response
            return response["result"]

        def tool(name, arguments, fail=False):
            result = rpc("tools/call", {"name": name, "arguments": arguments})
            assert bool(result.get("isError")) == fail, result
            return result

        def api(action, **arguments):
            result = tool("engine_api", {"action": action, **arguments})
            return json.loads(result["content"][0]["text"])

        def call(target, method, *arguments, **extra):
            return api("call", target=target, method=method, arguments=list(arguments), **extra)

        try:
            rpc(
                "initialize",
                {
                    "protocolVersion": "2024-11-05",
                    "capabilities": {},
                    "clientInfo": {"name": "Iron API acceptance", "version": "1"},
                },
            )
            process.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + "\n")
            process.stdin.flush()
            tools = rpc("tools/list", {})["tools"]
            assert "engine_api" in {item["name"] for item in tools}
            info = api("capabilities")
            assert info["editor"] and info["main_thread"] and info["scene_tree"], info
            assert api("classes", filter="Node3D")["classes"]
            for dimension, name in [(2, "Box2D"), (3, "Box3D Physics")]:
                manager = f"PhysicsServer{dimension}DManager"
                assert call(manager, "get_servers_count") == 1
                assert call(manager, "get_server_name", 0) == name
            description = api("describe", **{"class": "EditorInterface"}, method="open_scene_from_path")
            assert any(method["name"] == "open_scene_from_path" for method in description["methods"]), description
            node = api("create", **{"class": "Node3D"})
            api("set", target=node["$handle"], property="position", value={"$type": "Vector3", "arguments": [1, 2, 3]})
            position = api("get", target=node["$handle"], property="position")
            assert position["type"] == "Vector3", position
            assert call(node["$handle"], "get_position")["native"] == position["native"]
            # inline:true returns math types as plain values; the default encoding stays handle + native.
            inline = api("get", target=node["$handle"], property="position", inline=True)
            assert inline == {"$type": "Vector3", "arguments": [1, 2, 3]}, inline
            assert api("get", target=node["$handle"], property="transform", inline=True)["$type"] == "Transform3D"
            assert api("call", target=node["$handle"], method="get_name", arguments=[], inline=True) == ""
            api("set", target=node["$handle"], property="position", value=inline)
            assert api("get", target=node["$handle"], property="position", inline=True)["arguments"] == [1, 2, 3]
            api(
                "set",
                target=node["$handle"],
                property="basis",
                value=api("get", target=node["$handle"], property="basis", inline=True),
            )
            # A method call takes a Color argument and returns it as a plain value with inline:true (Color is not a
            # ClassDB class, so it is reached through a Light3D).
            light = api("create", **{"class": "OmniLight3D"})
            api(
                "call",
                target=light["$handle"],
                method="set_color",
                arguments=[{"$type": "Color", "arguments": [1, 0, 0.5, 1]}],
            )
            color = api("call", target=light["$handle"], method="get_color", arguments=[], inline=True)
            assert color == {"$type": "Color", "arguments": [1, 0, 0.5, 1]}, color
            api("release", target=light["$handle"])
            api("release", target=node["$handle"])
            tool("engine_api", {"action": "call", "target": node["$handle"], "method": "get_name"}, fail=True)
            tool("engine_api", {"action": "call", "target": "EditorInterface", "method": "missing_method"}, fail=True)
            tool("engine_api", {"action": "call", "target": "SceneTree", "method": "free"}, fail=True)
            # Machine-readable error codes (also in structuredContent).
            failed = tool(
                "engine_api", {"action": "call", "target": "EditorInterface", "method": "missing_method"}, fail=True
            )
            assert failed["structuredContent"]["error"]["code"] == "not_found", failed
            assert failed["content"][0]["text"].startswith("Error: [not_found]"), failed
            denied = tool("engine_api", {"action": "call", "target": "SceneTree", "method": "free"}, fail=True)
            assert denied["structuredContent"]["error"]["code"] == "denied", denied
            # describe: enums, flags, inherited control, class targets.
            node3d = api("describe", target="class:Node3D")
            assert "RotationEditMode" in node3d["enums"] and node3d["enums"]["RotationEditMode"]["values"], node3d[
                "enums"
            ]
            assert any(m["name"] == "get_position" and m["const"] and not m["static"] for m in node3d["methods"]), (
                "method flags"
            )
            assert len(api("describe", target="class:Node3D", inherited=False)["methods"]) < len(node3d["methods"])
            # A res:// target describes the loaded resource (Main.tscn is only created further down).
            (project / "probe.tres").write_text('[gd_resource type="Resource" format=3]\n\n[resource]\n')
            probe = api("describe", target="res://probe.tres")
            assert probe["class"] == "Resource", probe
            for missing in (
                "node:/root/NoSuchNode",
                "autoload:NoSuchAutoload",
                "res://missing/file.tres",
                "class:NoSuchClass",
            ):
                error = tool("engine_api", {"action": "describe", "target": missing}, fail=True)
                assert error["structuredContent"]["error"]["code"] == "not_found", (missing, error)
            truncated = api("classes", limit=500, max_chars=1000)
            assert truncated["truncated"] and len(truncated["text"]) == 1000 and truncated["total_chars"] > 1000, (
                truncated
            )
            # Handles can be listed and released in bulk.
            api("create", **{"class": "Node3D"})
            assert api("list_handles")["count"] >= 1
            assert api("release_all")["released"] >= 1 and api("list_handles")["count"] == 0
            # step pumps frames in the editor process.
            stepped = api("step", frames=3)
            assert stepped["iterations"] == 3 and not stepped["quit_requested"], stepped
            assert api("capabilities")["frame_stepping"] is True
            mesh = api("create", **{"class": "BoxMesh"})
            assert mesh["class"] == "BoxMesh"
            rid = call("PhysicsServer3D", "sphere_shape_create")
            assert rid["type"] == "RID", rid
            call("PhysicsServer3D", "free_rid", rid)
            tool(
                "scene_action",
                {"action": "create", "scene_path": "res://Main.tscn", "node_type": "Node3D", "node_name": "Main"},
            )
            filesystem = call("EditorInterface", "get_resource_filesystem")
            deadline = time.monotonic() + 30
            while call(filesystem["$handle"], "is_scanning"):
                assert time.monotonic() < deadline, "Editor import did not finish"
                time.sleep(0.1)
            call("EditorInterface", "open_scene_from_path", "res://Main.tscn")
            scene = call("EditorInterface", "get_edited_scene_root")
            assert scene and scene["class"] == "Node3D", scene
            # Targets by node path and by resource path.
            assert api("get", target="node:/root", property="name") == "root"
            assert api("get", target="res://Main.tscn", property="resource_path") == "res://Main.tscn"
            assert api("describe", target="res://Main.tscn")["class"] == "PackedScene"
            editor_tree = api("tree", target="node:/root", depth=1)
            assert editor_tree["name"] == "root" and editor_tree["children"], editor_tree
            assert any(n["class"] == "Node3D" for n in api("find_nodes", **{"class": "Node3D"})["nodes"]), "find_nodes"
            assert api("find_nodes", name="root")["count"] == 1
            api("set", target=scene["$handle"], property="position", value={"$type": "Vector3", "arguments": [4, 5, 6]})
            assert call("EditorInterface", "save_scene") == 0
            assert "4, 5, 6)" in (project / "Main.tscn").read_text(), (project / "Main.tscn").read_text()
            tool(
                "project_config",
                {"action": "set_setting", "setting": "application/run/main_scene", "value": "res://Main.tscn"},
            )
            run = json.loads(tool("project_config", {"action": "run"})["content"][0]["text"])
            assert (
                run["pid"] > 0
                and run["port"] > 0
                and run["render"] in ("headless", "background")
                and run["log"].endswith("mcp_game.log")
            ), run
            deadline = time.monotonic() + 30
            while True:
                response = rpc(
                    "tools/call", {"name": "engine_api", "arguments": {"action": "capabilities", "context": "game"}}
                )
                if not response.get("isError"):
                    game = json.loads(response["content"][0]["text"])
                    assert game["main_thread"] and not game["editor"] and game["scene_tree"], game
                    break
                assert time.monotonic() < deadline, response
                time.sleep(0.1)
            assert call("PhysicsServer3DManager", "get_servers_count", context="game") == 1
            # The same API against the running game: node targets, tree, find_nodes, step, per-call timeout.
            assert api("get", context="game", target="node:/root/Main", property="name") == "Main"
            game_tree = api("tree", context="game", depth=2)
            assert any(child["name"] == "Main" for child in game_tree["children"]), game_tree
            assert api("find_nodes", context="game", **{"class": "Node3D"})["count"] == 1
            assert api("step", context="game", frames=3)["status"] == "waited"
            assert api("get", context="game", target="node:/root/Main", property="position", inline=True) == {
                "$type": "Vector3",
                "arguments": [4, 5, 6],
            }
            slow = tool(
                "engine_api", {"action": "step", "context": "game", "frames": 100000, "timeout": 0.5}, fail=True
            )
            assert slow["structuredContent"]["error"]["code"] == "timeout", slow
            assert api("capabilities", context="game")["main_thread"]
            tool("project_config", {"action": "stop"})
            process.stdin.close()
            assert process.wait(timeout=30) == 0
            errors.seek(0)
            log = errors.read()
            assert not any(text in log for text in ["ERROR:", "leaked", "not have been freed"]), log
            print(
                "IRON_FULL_MCP_PASS: live editor API, typed values, handles, scene save, resources, physics, game bridge, clean shutdown"
            )
        finally:
            selector.close()
            if process.poll() is None:
                process.terminate()
                try:
                    process.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait()
            process.stdout.close()
            kill_processes_for(project)  # the game the session ran, if the test failed before `stop`
            errors.seek(0)
            if process.returncode:
                print(errors.read())


if __name__ == "__main__":
    main()
