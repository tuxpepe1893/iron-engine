#!/usr/bin/env python3
"""Exercise the native MCP protocol and project boundaries in a temporary project."""

import argparse
import json
import re
import subprocess
import tempfile
from pathlib import Path

from engine_defaults import default_engine
from process_cleanup import kill_processes_for

ROOT = Path(__file__).resolve().parents[2]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, default=default_engine(ROOT / "bin/iron.macos.editor.dev.arm64.mono"))
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="iron-mcp-test-") as temp:
        project = Path(temp) / "project"
        project.mkdir()
        (project / "project.iron").write_text('config_version=5\n[application]\nconfig/name="MCP Test"\n')
        (project / "Existing.cs").write_text("// Preserve existing C# source.\n")
        outside = Path(temp) / "outside.txt"
        outside.write_text("outside project\n")
        requests = [
            {"id": 1, "method": "tools/list"},
            {
                "id": 2,
                "method": "initialize",
                "params": {
                    "protocolVersion": "2024-11-05",
                    "capabilities": {},
                    "clientInfo": {"name": "Iron regression", "version": "1"},
                },
            },
            {"method": "notifications/initialized"},
            {"id": 3, "method": "tools/list"},
        ]
        # (tool, arguments, expect an error result)
        calls = [
            ("project_config", {"action": "get_info"}, False),
            (
                "scene_action",
                {"action": "create", "scene_path": "res://Test.tscn", "node_type": "Node3D", "node_name": "Test"},
                False,
            ),
            (
                "scene_action",
                {
                    "action": "add",
                    "scene_path": "res://Test.tscn",
                    "node_type": "Mode7Sprite2D",
                    "node_name": "Mode7",
                    "node_path": ".",
                },
                False,
            ),
            ("scene_action", {"action": "get_node", "scene_path": "res://Test.tscn"}, False),
            ("resource_action", {"action": "create", "path": "res://Region.tres", "type": "WorldScape3DRegion"}, False),
            ("project_config", {"action": "read_file_res", "path": "res://../outside.txt"}, True),
            (
                "project_config",
                {"action": "create_file_res", "path": "res://Existing.cs", "content": "overwritten"},
                True,
            ),
            (
                "project_config",
                {"action": "create_file_res", "path": "res://New.cs", "content": "// New C# source.\n"},
                False,
            ),
            # Actions the tools do not implement are errors, never empty successes.
            ("scene_action", {"action": "inspect", "scene_path": "res://Test.tscn"}, True),
            ("resource_action", {"action": "frobnicate", "path": "res://Region.tres"}, True),
            ("project_config", {"action": "frobnicate"}, True),
            ("code_intel", {"action": "validate", "path": "res://Existing.cs"}, True),
            ("code_intel", {"action": "get_symbols", "path": "res://Existing.cs"}, True),
            ("game_control", {"action": "frobnicate"}, True),
            ("engine_api", {"action": "frobnicate"}, True),
            # set_setting converts to the setting's type like `iron project settings set`; project info matches the CLI.
            (
                "project_config",
                {"action": "set_setting", "setting": "display/window/size/viewport_width", "value": 1280},
                False,
            ),
            (
                "project_config",
                {"action": "set_setting", "setting": "display/window/size/viewport_width", "value": "wide"},
                True,
            ),
            ("project_config", {"action": "set_setting", "setting": "NoSection", "value": 1}, True),
            ("project_config", {"action": "get_info"}, False),
            # iron_cli runs CLI commands in process.
            ("iron_cli", {"command": "version"}, False),
            ("iron_cli", {"command": "help"}, False),
            ("iron_cli", {"command": "scene tree", "args": {"scene": "res://Test.tscn", "depth": 1}}, False),
            ("iron_cli", {"command": "scene tree", "args": {"scene": "res://Missing.tscn"}}, True),
            ("iron_cli", {"command": "api singletons"}, True),
            ("iron_cli", {"command": "shell"}, True),
            ("iron_cli", {"command": "project create", "args": {"dir": "CREATED_DIR", "no_main_scene": True}}, False),
            ("iron_cli", {"command": "project info", "project": "CREATED_DIR"}, False),
            # An integral JSON number written to a String setting is "5", not "5.0" (as `iron project settings set` does).
            ("project_config", {"action": "set_setting", "setting": "application/config/name", "value": 5}, False),
            (
                "project_config",
                {"action": "set_setting", "setting": "application/config/name", "value": "MCP Test"},
                False,
            ),
            # The project argument runs a child engine; the refusals of the in-process path must still apply.
            ("iron_cli", {"command": "api singletons", "project": "CREATED_DIR"}, True),
            # The game commands are for another project only: the server's own game belongs to project_config.
            ("iron_cli", {"command": "game status", "project": "OWN_DIR"}, True),
            ("iron_cli", {"command": "shell", "project": "CREATED_DIR"}, True),
            ("iron_cli", {"command": "mcp", "project": "CREATED_DIR"}, True),
            ("iron_cli", {"argv": ["api", "singletons"], "project": "CREATED_DIR"}, True),
        ]
        # A symlink to the server's own project, and another spelling of its path, are still the own project (#240).
        link_call = len(calls)
        calls += [
            ("iron_cli", {"command": "game status", "project": "LINK_DIR"}, True),
            ("iron_cli", {"command": "game status", "project": "OWN_DIR/./"}, True),
        ]
        # A game command for another project runs in a child engine (nothing is running there, so no error).
        # Whole JSON numbers reach integer flags of a child engine as "2", not "2.0".
        calls += [("iron_cli", {"command": "class list", "args": {"limit": 2}, "project": "CREATED_DIR"}, False)]
        calls += [("iron_cli", {"command": "game status", "project": "CREATED_DIR"}, False)]
        # Class reference text has the XML indentation removed (like the editor help); class list pages.
        calls += [
            ("code_intel", {"action": "get_docs", "query": "Node"}, False),
            ("iron_cli", {"command": "doc", "args": {"topic": "Node._ready"}}, False),
            ("iron_cli", {"command": "doc", "args": {"topic": "MCPServer.register_tool"}}, False),
            ("iron_cli", {"command": "class list", "args": {"limit": 3, "offset": 1}}, False),
        ]
        created_dir = Path(temp) / "created"
        link_dir = Path(temp) / "link_to_own"
        link_dir.symlink_to(project, target_is_directory=True)
        first_call_id = 4
        for request_id, (name, arguments, _) in enumerate(calls, first_call_id):
            arguments = json.loads(
                json.dumps(arguments).replace("CREATED_DIR", str(created_dir))
                .replace("LINK_DIR", str(link_dir))
                .replace("OWN_DIR", str(project))
            )
            requests.append({
                "id": request_id,
                "method": "tools/call",
                "params": {"name": name, "arguments": arguments},
            })
        last_call_id = first_call_id + len(calls) - 1
        # Resources and prompts.
        extra = last_call_id + 1
        requests += [
            {"id": extra, "method": "resources/list"},
            {"id": extra + 1, "method": "resources/templates/list"},
            {"id": extra + 2, "method": "resources/read", "params": {"uri": "iron://cli/schema"}},
            {"id": extra + 3, "method": "resources/read", "params": {"uri": "iron://project/info"}},
            {"id": extra + 4, "method": "resources/read", "params": {"uri": "iron://api/class/Node3D"}},
            {"id": extra + 5, "method": "resources/read", "params": {"uri": "iron://nothing/here"}},
            {"id": extra + 6, "method": "prompts/list"},
            {
                "id": extra + 7,
                "method": "prompts/get",
                "params": {"name": "iron_new_feature", "arguments": {"name": "double jump"}},
            },
            {"id": extra + 8, "method": "prompts/get", "params": {"name": "iron_new_feature", "arguments": {}}},
        ]
        payload = "".join(json.dumps({"jsonrpc": "2.0", **r}) + "\n" for r in requests)
        result = subprocess.run(
            [str(args.engine.resolve()), "--headless", "--mcp-server", "--path", str(project)],
            input=payload,
            text=True,
            capture_output=True,
            timeout=120,
        )
        assert result.returncode == 0, result.stderr
        # Every stdout line must be a protocol response, never engine logging.
        responses = {r["id"]: r for r in map(json.loads, result.stdout.splitlines())}
        assert set(responses) == set(range(1, extra + 9)), sorted(responses)
        assert "error" in responses[1], responses[1]
        assert "result" in responses[2], responses[2]
        capabilities = responses[2]["result"]["capabilities"]
        assert set(capabilities) == {"tools", "resources", "prompts"}, capabilities
        tools = {tool["name"]: tool for tool in responses[3]["result"]["tools"]}
        expected_tools = {
            "scene_action",
            "resource_action",
            "code_intel",
            "project_config",
            "game_control",
            "engine_api",
            "iron_cli",
            "ui_action",
            "mapping_action",
        }
        assert set(tools) == expected_tools, set(tools)
        for name, tool in tools.items():
            if name != "iron_cli":
                action = tool["inputSchema"]["properties"]["action"]
                assert action.get("enum"), f"{name}.action is not an enum"
        assert "validate" not in tools["code_intel"]["inputSchema"]["properties"]["action"]["enum"]
        assert "input" in tools["game_control"]["inputSchema"]["properties"]["action"]["enum"]
        for offset, (name, arguments, expect_error) in enumerate(calls):
            response = responses[first_call_id + offset]
            assert bool(response["result"].get("isError")) == expect_error, (name, arguments, response)

        def call_text(index):
            return responses[first_call_id + index]["result"]["content"][0]["text"]

        def call_json(index):
            return json.loads(call_text(index))

        info = call_json(0)
        assert (
            info["name"] == "MCP Test"
            and "renderer" in info
            and "autoloads" in info
            and "csharp" in info
            and "engine" in info
        ), info
        assert "unknown_action" in json.dumps(responses[first_call_id + 8]["result"]), responses[first_call_id + 8]
        assert call_json(15)["type"] == "int" and call_json(15)["value"] == 1280, call_json(15)
        assert "viewport_width=1280" in (project / "project.iron").read_text()
        assert call_json(18)["name"] == "MCP Test" and call_json(18)["path"], call_json(18)
        assert call_json(19)["ok"] and call_json(19)["command"] == "version"
        schema = call_json(20)["result"]
        assert any(command["name"] == "build" for command in schema["commands"]), "help lacks build"
        assert not any(command["name"].startswith("api ") for command in schema["commands"]), (
            "api commands must be hidden"
        )
        assert call_json(21)["ok"] and call_json(21)["result"]["root"]["name"] == "Test", call_json(21)
        assert json.loads(call_text(22))["error"]["code"] == "not_found"
        assert json.loads(call_text(23))["error"]["code"] == "usage"
        assert json.loads(call_text(24))["error"]["code"] == "usage"
        assert (created_dir / "project.iron").is_file(), "project create through iron_cli wrote nothing"
        assert call_json(26)["result"]["name"] == created_dir.name, call_json(26)
        assert call_json(27)["value"] == "5", call_json(27)
        assert call_json(28)["value"] == "MCP Test", call_json(28)
        for index in (29, 30, 31, 32, 33):
            refused = json.loads(call_text(index))
            assert not refused["ok"] and refused["error"]["code"] == "usage", refused
        assert "not available through iron_cli" in call_json(29)["error"]["message"], call_json(29)
        assert "only available through iron_cli for another project" in call_json(30)["error"]["message"], call_json(30)
        for index in (link_call, link_call + 1):
            assert "only available through iron_cli for another project" in call_json(index)["error"]["message"], (
                index,
                call_json(index),
            )
        assert "cannot run inside a shell or batch session" in call_json(31)["error"]["message"], call_json(31)
        assert "cannot run inside a shell or batch session" in call_json(32)["error"]["message"], call_json(32)
        assert json.loads(call_text(23))["error"]["message"] == call_json(29)["error"]["message"], "same refusal text"
        docs_index = len(calls) - 4
        other_game = call_json(docs_index - 1)
        assert other_game["ok"] and other_game["result"]["running"] is False, other_game
        ready_doc = call_json(docs_index)["member_descriptions"]["_ready"]
        assert "afterwards.\nCorresponds to" in ready_doc and "\n\t" not in ready_doc, repr(ready_doc)
        for offset_in_calls in (1, 2):
            matches = call_json(docs_index + offset_in_calls)["result"]["matches"]
            assert matches and all("\n\t" not in m.get("description", "") for m in matches), matches
        class_page = call_json(docs_index + 3)["result"]
        assert len(class_page["classes"]) == 3 and class_page["offset"] == 1 and class_page["next_offset"] == 4, class_page
        assert class_page["truncated"] and class_page["count"] > 3, class_page
        resources = {r["uri"] for r in responses[extra]["result"]["resources"]}
        assert {
            "iron://cli/schema",
            "iron://project/info",
            "iron://project/settings",
            "iron://api/singletons",
            "iron://game/log",
        } <= resources, resources
        templates = {t["uriTemplate"] for t in responses[extra + 1]["result"]["resourceTemplates"]}
        assert {"iron://api/class/{name}", "iron://scene/{path}"} <= templates, templates
        schema_resource = json.loads(responses[extra + 2]["result"]["contents"][0]["text"])
        assert any(command["name"] == "project create" for command in schema_resource["commands"])
        assert json.loads(responses[extra + 3]["result"]["contents"][0]["text"])["name"] == "MCP Test"
        assert json.loads(responses[extra + 4]["result"]["contents"][0]["text"])["class"] == "Node3D"
        assert responses[extra + 5]["error"]["code"] == -32002, responses[extra + 5]
        assert {p["name"] for p in responses[extra + 6]["result"]["prompts"]} == {
            "iron_new_feature",
            "iron_debug_game",
            "iron_add_physics_body",
            "iron_new_project",
        }
        prompt = responses[extra + 7]["result"]["messages"][0]["content"]["text"]
        assert "git worktree" in prompt and "Co-authored-by" in prompt and "merge" in prompt, prompt
        # A project in a repository subdirectory: the worktree is a checkout of the whole repository (#243).
        assert "git rev-parse --show-toplevel" in prompt and "<worktree>/<that path>" in prompt, prompt
        assert responses[extra + 8]["error"]["code"] == -32602, responses[extra + 8]
        assert "Mode7Sprite2D" in (project / "Test.tscn").read_text()
        assert (project / "Existing.cs").read_text() == "// Preserve existing C# source.\n"
        assert (project / "New.cs").read_text() == "// New C# source.\n"
        assert outside.read_text() == "outside project\n"
        assert not any(marker in result.stderr for marker in ("ERROR:", "leaked", "not have been freed")), result.stderr
        print(
            "IRON_MCP_PASS: initialization, tool inventory, scene/resource edits, C# preservation, root boundary, clean EOF shutdown"
        )
    for check in (
        check_integer_arguments_and_results,
        check_open_scene_edits,
        check_error_codes,
        check_scene_groups,
        check_unbuilt_csharp_script,
        check_scene_reparent,
        check_scene_action_keeps_inheritance,
    ):
        check(args.engine.resolve())
        print(f"IRON_MCP_PASS: {check.__name__}")


MAIN_SCENE = """[gd_scene format=3]

[node name="Main" type="Node2D"]

[node name="Hero" type="Node2D" parent="."]

[node name="A" type="Node2D" parent="."]

[node name="B" type="Node2D" parent="A"]

[node name="C" type="Node2D" parent="A"]
"""


def make_project(directory, name):
    """A project whose main scene is `res://main.tscn`, which the headless editor opens when it starts."""
    directory.mkdir(parents=True)
    (directory / "project.iron").write_text(
        f'config_version=5\n[application]\nconfig/name="{name}"\nrun/main_scene="res://main.tscn"\n'
    )
    (directory / "main.tscn").write_text(MAIN_SCENE)
    return directory


def run_session(engine, project, calls, timeout=300):
    """One `--mcp-server` session: the handshake, then the tool calls in order. Returns (results, stderr, tool names).

    `results[i]` is the `result` of the i-th call, with `structured` (structuredContent) and `json` (the first text
    content parsed as JSON, or None) added.
    """
    requests = [
        {
            "id": 1,
            "method": "initialize",
            "params": {
                "protocolVersion": "2024-11-05",
                "capabilities": {},
                "clientInfo": {"name": "t", "version": "1"},
            },
        },
        {"method": "notifications/initialized"},
        {"id": 2, "method": "tools/list"},
    ]
    for index, (name, arguments) in enumerate(calls):
        requests.append({"id": 10 + index, "method": "tools/call", "params": {"name": name, "arguments": arguments}})
    try:
        process = subprocess.run(
            [str(engine), "--headless", "--mcp-server", "--path", str(project)],
            input="".join(json.dumps({"jsonrpc": "2.0", **r}) + "\n" for r in requests),
            text=True,
            capture_output=True,
            timeout=timeout,
        )
    finally:
        kill_processes_for(project)  # a game the session started must not outlive a failing test
    assert process.returncode == 0, process.stderr
    responses = {r["id"]: r for r in map(json.loads, process.stdout.splitlines())}
    tools = {tool["name"] for tool in responses[2]["result"]["tools"]}
    results = []
    for index in range(len(calls)):
        result = responses[10 + index]["result"]
        result["structured"] = result.get("structuredContent")
        try:
            result["json"] = json.loads(result["content"][0]["text"])
        except (ValueError, KeyError, IndexError):
            result["json"] = None
        results.append(result)
    return results, process.stderr, tools


def is_int(value):
    return type(value) is int


def check_integer_arguments_and_results(engine):
    """#222: JSON numbers are integers for integer flags. #224: integers come back as integers, not 3.0."""
    with tempfile.TemporaryDirectory(prefix="iron-mcp-int-") as temp:
        server = make_project(Path(temp) / "server", "Server")
        other = str(make_project(Path(temp) / "other", "Other"))
        calls = [
            # 0: an integer argument for a project in a child engine (#222).
            ("iron_cli", {"command": "scene tree", "args": {"scene": "res://main.tscn", "depth": 1}, "project": other}),
            # 1: the same number written as a double by a client.
            (
                "iron_cli",
                {"command": "scene tree", "args": {"scene": "res://main.tscn", "depth": 1.0}, "project": other},
            ),
            # 2: a flag of `run`.
            ("iron_cli", {"command": "run", "args": {"quit_after": 3, "headless": True}, "project": other}),
            # 3: integral text such as "1.0" is accepted for an integer flag.
            (
                "iron_cli",
                {"argv": ["scene", "tree", "res://main.tscn", "--depth", "1.0"], "project": other},
            ),
            # 4: a failing child command: the envelope's exit_code is an integer (#224).
            ("iron_cli", {"command": "scene tree", "args": {"scene": "res://nope.tscn"}, "project": other}),
            # 5-6: engine_api results are built from integers.
            ("engine_api", {"action": "step", "frames": 3}),
            ("engine_api", {"action": "tree", "depth": 1}),
            # 7: in process, a list item and a positional that are numbers.
            ("iron_cli", {"command": "scene tree", "args": {"scene": "res://main.tscn", "depth": 1}}),
            # 8: `run` in this project: the in-process envelope carries integers too.
            ("iron_cli", {"command": "run", "args": {"quit_after": 3.0, "headless": True}}),
        ]
        results, stderr, _ = run_session(engine, server, calls)
        for index in (0, 1, 3, 7):
            envelope = results[index]["json"]
            assert not results[index].get("isError") and envelope["ok"], (index, results[index])
            main = envelope["result"]["root"]
            assert main["name"] == "Main", envelope
            a = next(child for child in main["children"] if child["name"] == "A")
            # depth 1 shows Main and its children; A's own children are only counted.
            assert a["child_count"] == 2 and is_int(a["child_count"]), (index, a)
        run = results[2]["json"]
        assert results[2].get("isError") is None and run["ok"], results[2]
        assert run["result"]["exit_code"] == 0 and is_int(run["result"]["exit_code"]), run
        missing = results[4]["json"]
        assert results[4]["isError"] and missing["error"]["code"] == "not_found", missing
        assert missing["error"]["exit_code"] == 3 and is_int(missing["error"]["exit_code"]), missing
        assert results[4]["structured"]["error"]["code"] == "not_found", results[4]
        step = results[5]["json"]
        assert step["iterations"] == 3 and all(is_int(step[key]) for key in ("iterations", "process_frames")), step
        tree = results[6]["json"]
        assert is_int(tree["child_count"]), tree
        assert results[8]["json"]["ok"] and is_int(results[8]["json"]["result"]["exit_code"]), results[8]
        assert not any(marker in stderr for marker in ("ERROR:", "leaked", "not have been freed")), stderr


def check_open_scene_edits(engine):
    """#223: edits to a scene the editor has open must not be lost by the next call."""
    with tempfile.TemporaryDirectory(prefix="iron-mcp-open-") as temp:
        project = make_project(Path(temp) / "game", "Open")
        scene = "res://main.tscn"
        calls = [
            # 0: the premise: the main scene is open in the editor.
            (
                "engine_api",
                {"action": "call", "target": "EditorInterface", "method": "get_open_scenes", "inline": True},
            ),
            # 1-2: two successive edits of one node.
            (
                "scene_action",
                {
                    "action": "set_prop",
                    "scene_path": scene,
                    "node_path": "Hero",
                    "property": "position",
                    "value": {"x": 10, "y": 20},
                },
            ),
            (
                "scene_action",
                {"action": "set_prop", "scene_path": scene, "node_path": "Hero", "property": "visible", "value": False},
            ),
            # 3-4: a rename, then the node under its new name.
            (
                "scene_action",
                {
                    "action": "set_prop",
                    "scene_path": scene,
                    "node_path": "Hero",
                    "property": "name",
                    "value": "Champion",
                },
            ),
            ("scene_action", {"action": "get_node", "scene_path": scene, "node_path": "Champion"}),
            # 5: an added node, and the old name is gone.
            (
                "scene_action",
                {
                    "action": "add",
                    "scene_path": scene,
                    "node_path": "Champion",
                    "node_type": "Node2D",
                    "node_name": "Sword",
                },
            ),
            ("scene_action", {"action": "get_node", "scene_path": scene, "node_path": "Hero"}),
            ("scene_action", {"action": "get_node", "scene_path": scene, "node_path": "Champion/Sword"}),
            # 8: the editor's open scene follows the file.
            ("engine_api", {"action": "find_nodes", "name": "Champion", "class": "Node2D"}),
            ("engine_api", {"action": "find_nodes", "name": "Hero", "class": "Node2D"}),
            ("engine_api", {"action": "find_nodes", "name": "Sword", "class": "Node2D"}),
            (
                "engine_api",
                {"action": "call", "target": "EditorInterface", "method": "get_open_scenes", "inline": True},
            ),
        ]
        results, stderr, _ = run_session(engine, project, calls)
        for index, result in enumerate(results):
            expected_error = index == 6
            assert bool(result.get("isError")) == expected_error, (index, result)
        assert scene in results[0]["json"]["arguments"], results[0]
        node = results[4]["json"]
        assert node["name"] == "Champion", node
        assert node["properties"]["position"] == "(10.0, 20.0)", node["properties"]["position"]
        assert node["properties"]["visible"] is False, node["properties"]["visible"]
        assert results[6]["structured"]["error"]["code"] == "not_found", results[6]
        assert results[7]["json"]["name"] == "Sword"
        assert results[8]["json"]["count"] == 1, "the editor still shows the old scene"
        assert results[9]["json"]["count"] == 0, results[9]
        assert results[10]["json"]["count"] == 1, results[10]
        assert scene in results[11]["json"]["arguments"], results[11]
        text = (project / "main.tscn").read_text()
        assert 'name="Champion"' in text and 'name="Hero"' not in text, text
        assert "position = Vector2(10, 20)" in text and "visible = false" in text, text
        assert 'name="Sword" type="Node2D" parent="Champion"' in text, text
        assert not any(marker in stderr for marker in ("ERROR:", "leaked", "not have been freed")), stderr


def check_error_codes(engine):
    """#225: every failing tool call carries structuredContent.error {code, message}."""
    with tempfile.TemporaryDirectory(prefix="iron-mcp-errors-") as temp:
        project = make_project(Path(temp) / "game", "Errors")
        (project / "Existing.cs").write_text("// Existing.\n")
        # (tool, arguments, expected error code)
        failures = [
            ("scene_action", {"action": "get_node", "scene_path": "res://nope.tscn"}, "not_found"),
            ("scene_action", {"action": "get_node", "scene_path": "res://main.tscn", "node_path": "Nope"}, "not_found"),
            ("scene_action", {"action": "create", "scene_path": "res://x.tscn", "node_type": "NotAClass"}, "not_found"),
            ("scene_action", {"action": "add", "scene_path": "res://main.tscn", "node_type": "NotAClass"}, "not_found"),
            (
                "scene_action",
                {"action": "add", "scene_path": "res://main.tscn", "node_type": "CanvasItem"},
                "invalid_value",
            ),
            ("scene_action", {"action": "remove", "scene_path": "res://main.tscn", "node_path": "."}, "invalid_value"),
            (
                "scene_action",
                {"action": "set_prop", "scene_path": "res://main.tscn", "property": "nope", "value": 1},
                "invalid_value",
            ),
            (
                "scene_action",
                {"action": "connect", "scene_path": "res://main.tscn", "signal": "nope", "method": "x"},
                "not_found",
            ),
            ("scene_action", {"action": "reparent", "scene_path": "res://main.tscn", "node_path": "Nope"}, "not_found"),
            ("scene_action", {"action": "get_node", "scene_path": "res://../x.tscn"}, "invalid_value"),
            ("scene_action", {"action": "nope", "scene_path": "res://main.tscn"}, "unknown_action"),
            ("resource_action", {"action": "inspect", "path": "res://nope.tres"}, "not_found"),
            ("resource_action", {"action": "inspect_asset", "path": "res://nope.png"}, "not_found"),
            ("resource_action", {"action": "create", "path": "res://x.tres", "type": "NotAClass"}, "not_found"),
            ("resource_action", {"action": "duplicate", "path": "res://main.tscn"}, "invalid_value"),
            ("code_intel", {"action": "get_docs", "query": "NotAClass"}, "not_found"),
            ("code_intel", {"action": "search"}, "invalid_value"),
            ("project_config", {"action": "read_file_res", "path": "res://nope.txt"}, "not_found"),
            ("project_config", {"action": "list_files", "path": "res://nope"}, "not_found"),
            ("project_config", {"action": "create_file_res", "path": "res://Existing.cs", "content": "x"}, "denied"),
            ("project_config", {"action": "add_input"}, "invalid_value"),
            ("project_config", {"action": "add_autoload", "setting": "A", "path": "res://nope.cs"}, "not_found"),
            ("project_config", {"action": "set_setting", "setting": "nosection", "value": 1}, "invalid_value"),
            ("project_config", {"action": "stop"}, "not_found"),
            ("project_config", {"action": "run", "scene": "res://nope.tscn"}, "not_found"),
            ("game_control", {"action": "capture"}, "unavailable"),
            ("engine_api", {"action": "describe", "class": "NotAClass"}, "not_found"),
            ("engine_api", {"action": "call", "target": "EditorInterface", "method": "free"}, "denied"),
            ("ui_action", {"action": "validate"}, "invalid_value"),
            ("mapping_action", {"action": "mesh_info", "node": "Nope"}, "not_found"),
            ("iron_cli", {"command": "scene tree", "args": {"scene": "res://nope.tscn"}}, "not_found"),
            ("iron_cli", {"command": "frobnicate"}, "unknown_command"),
        ]
        results, stderr, tools = run_session(engine, project, [(name, arguments) for name, arguments, _ in failures])
        assert {name for name, _, _ in failures} == tools, (sorted(tools), "a tool has no failing call in this test")
        for (name, arguments, code), result in zip(failures, results):
            assert result.get("isError") is True, (name, arguments, result)
            error = (result["structured"] or {}).get("error")
            assert error and error["code"] == code and error["message"], (name, arguments, code, result)
        assert not any(marker in stderr for marker in ("leaked", "not have been freed")), stderr


def check_scene_groups(engine):
    """#230: node groups are written with `groups`; `metadata/groups` is refused."""
    with tempfile.TemporaryDirectory(prefix="iron-mcp-groups-") as temp:
        project = make_project(Path(temp) / "game", "Groups")
        scene = "res://main.tscn"
        calls = [
            (
                "scene_action",
                {
                    "action": "add",
                    "scene_path": scene,
                    "node_type": "Node2D",
                    "node_name": "Enemy",
                    "groups": ["enemies", "damageable"],
                },
            ),
            ("scene_action", {"action": "get_node", "scene_path": scene, "node_path": "Enemy"}),
            # set_prop leaves the node in exactly these groups.
            (
                "scene_action",
                {
                    "action": "set_prop",
                    "scene_path": scene,
                    "node_path": "Enemy",
                    "property": "groups",
                    "value": ["bosses"],
                },
            ),
            ("scene_action", {"action": "get_node", "scene_path": scene, "node_path": "Enemy"}),
            (
                "scene_action",
                {
                    "action": "set_prop",
                    "scene_path": scene,
                    "node_path": "Hero",
                    "property": "metadata/groups",
                    "value": ["x"],
                },
            ),
            (
                "scene_action",
                {
                    "action": "set_prop",
                    "scene_path": scene,
                    "node_path": "Enemy",
                    "property": "groups",
                    "value": "bosses",
                },
            ),
            (
                "scene_action",
                {"action": "set_prop", "scene_path": scene, "node_path": "Enemy", "property": "groups", "value": []},
            ),
            ("scene_action", {"action": "get_node", "scene_path": scene, "node_path": "Enemy"}),
            ("iron_cli", {"command": "scene tree", "args": {"scene": scene}}),
            (
                "scene_action",
                {
                    "action": "set_prop",
                    "scene_path": scene,
                    "node_path": "Hero",
                    "property": "groups",
                    "value": ["heroes"],
                },
            ),
            ("iron_cli", {"command": "scene tree", "args": {"scene": scene}}),
        ]
        results, stderr, _ = run_session(engine, project, calls)
        assert not results[0].get("isError"), results[0]
        assert sorted(results[1]["json"]["groups"]) == ["damageable", "enemies"], results[1]["json"]
        assert not results[2].get("isError") and results[3]["json"]["groups"] == ["bosses"], results[3]["json"]
        for index in (4, 5):
            assert results[index]["isError"] and results[index]["structured"]["error"]["code"] == "invalid_value", (
                results[index]
            )
        assert "'groups'" in results[4]["structured"]["error"]["message"], results[4]
        assert not results[6].get("isError") and results[7]["json"]["groups"] == [], results[7]["json"]
        # scene tree reports the groups of the saved file.
        tree = results[10]["json"]["result"]["root"]
        hero = next(child for child in tree["children"] if child["name"] == "Hero")
        assert hero["groups"] == ["heroes"], tree
        assert "groups" not in next(child for child in tree["children"] if child["name"] == "Enemy"), tree
        text = (project / "main.tscn").read_text()
        assert 'groups=["heroes"]' in text and "metadata" not in text, text
        assert not any(marker in stderr for marker in ("ERROR:", "leaked", "not have been freed")), stderr


def check_unbuilt_csharp_script(engine):
    """#236: a C# script whose class is not built has no base type; say so instead of "extends  and can't be attached"."""
    with tempfile.TemporaryDirectory(prefix="iron-mcp-unbuilt-") as temp:
        project = make_project(Path(temp) / "game", "Unbuilt")
        (project / "Hero.cs").write_text("using Godot;\n\npublic partial class Hero : Node2D\n{\n}\n")
        scene = "res://main.tscn"
        calls = [
            (
                "scene_action",
                {
                    "action": "set_prop",
                    "scene_path": scene,
                    "node_path": "Hero",
                    "property": "script",
                    "value": "res://Hero.cs",
                },
            ),
        ]
        results, stderr, _ = run_session(engine, project, calls)
        assert results[0]["isError"] and results[0]["structured"]["error"]["code"] == "invalid_value", results[0]
        message = results[0]["structured"]["error"]["message"]
        assert "iron build" in message and "extends  " not in message, message


def check_scene_reparent(engine):
    """#235: reparenting a node under itself or its own child is an error and the file stays as it was."""
    with tempfile.TemporaryDirectory(prefix="iron-mcp-reparent-") as temp:
        project = make_project(Path(temp) / "game", "Reparent")
        scene = "res://main.tscn"
        before = (project / "main.tscn").read_text()

        def reparent(node, target):
            return (
                "scene_action",
                {"action": "reparent", "scene_path": scene, "node_path": node, "target_node": target},
            )

        refused = [("A", "A/B"), ("A", "A/C"), ("A", "A")]
        calls = [reparent(node, target) for node, target in refused]
        # Moves outside the subtree work and keep the moved node's children: A (with B and C) under Hero.
        calls.append(reparent("A", "Hero"))
        calls.append(("iron_cli", {"command": "scene tree", "args": {"scene": scene}}))
        results, stderr, _ = run_session(engine, project, calls)
        for (node, target), result in zip(refused, results):
            assert result.get("isError") is True, (node, target, result)
            error = result["structured"]["error"]
            assert error["code"] == "invalid_value" and "subtree" in error["message"], result
        text = (project / "main.tscn").read_text()
        assert not results[3].get("isError"), results[3]
        for line in (
            'name="A" type="Node2D" parent="Hero"',
            'name="B" type="Node2D" parent="Hero/A"',
            'name="C" type="Node2D" parent="Hero/A"',
        ):
            assert line in text, (line, text)
        assert before != text
        # The same refusals, with the file compared byte for byte, in a session that saves nothing else.
        (project / "main.tscn").write_text(before)
        results, stderr2, _ = run_session(engine, project, [reparent(node, target) for node, target in refused])
        assert all(result.get("isError") for result in results), results
        assert (project / "main.tscn").read_text() == before
        assert not any(marker in stderr + stderr2 for marker in ("ERROR:", "leaked", "not have been freed")), stderr


BASE_SCENE = """[gd_scene format=3]

[node name="Base" type="Node2D"]
position = Vector2(1, 1)

[node name="Child" type="Node2D" parent="."]
position = Vector2(2, 2)
"""

# An inherited scene: one property of the base's root and one of the base's child are overridden.
INHERITED_SCENE = """[gd_scene format=3]

[ext_resource type="PackedScene" path="res://base.tscn" id="1"]

[node name="Inherited" instance=ExtResource("1")]
position = Vector2(5, 5)

[node name="Child" parent="." index="0"]
position = Vector2(9, 9)

[node name="Extra" type="Node2D" parent="."]
"""

# A scene that instances the base with editable children and overrides a property of the inner node.
# The baseline kept this data too; the scene guards against a future regression only.
COMPOSITE_SCENE = """[gd_scene format=3]

[ext_resource type="PackedScene" path="res://base.tscn" id="1"]

[node name="Composite" type="Node2D"]

[node name="Inst" parent="." instance=ExtResource("1")]
position = Vector2(3, 3)

[node name="Child" parent="Inst" index="0"]
position = Vector2(7, 7)

[node name="Label" type="Node2D" parent="."]

[editable path="Inst"]
"""


def check_scene_action_keeps_inheritance(engine):
    """An unrelated scene_action edit keeps the inheritance and the overrides of the scene it re-saves."""
    with tempfile.TemporaryDirectory(prefix="iron-mcp-inherit-") as temp:
        project = make_project(Path(temp) / "game", "Inherit")
        (project / "base.tscn").write_text(BASE_SCENE)
        (project / "inherited.tscn").write_text(INHERITED_SCENE)
        (project / "composite.tscn").write_text(COMPOSITE_SCENE)
        calls = [
            (
                "scene_action",
                {
                    "action": "set_prop",
                    "scene_path": "res://inherited.tscn",
                    "node_path": "Extra",
                    "property": "visible",
                    "value": False,
                },
            ),
            (
                "scene_action",
                {
                    "action": "set_prop",
                    "scene_path": "res://composite.tscn",
                    "node_path": "Label",
                    "property": "visible",
                    "value": False,
                },
            ),
        ]
        results, stderr, _ = run_session(engine, project, calls)
        assert not any(result.get("isError") for result in results), results
        inherited = (project / "inherited.tscn").read_text()
        # The node lines also carry a unique_id and an index, so the checks match the parts that matter.
        assert re.search(r'\[node name="Inherited"[^\]]* instance=ExtResource\(', inherited), inherited
        assert "type=" not in re.search(r'\[node name="Inherited"[^\]]*\]', inherited).group(0), inherited
        assert "position = Vector2(5, 5)" in inherited, inherited
        assert '[node name="Child" parent="." index="0"]\nposition = Vector2(9, 9)' in inherited, inherited
        assert re.search(r'\[node name="Extra" type="Node2D" parent="\."[^\]]*\]\nvisible = false', inherited), (
            inherited
        )
        composite = (project / "composite.tscn").read_text()
        assert re.search(r'\[node name="Inst" parent="\."[^\]]* instance=ExtResource\(', composite), composite
        assert "position = Vector2(3, 3)" in composite, composite
        assert '[node name="Child" parent="Inst" index="0"]\nposition = Vector2(7, 7)' in composite, composite
        assert '[editable path="Inst"]' in composite, composite
        assert re.search(r'\[node name="Label" type="Node2D" parent="\."[^\]]*\]\nvisible = false', composite), (
            composite
        )
        assert not any(marker in stderr for marker in ("ERROR:", "leaked", "not have been freed")), stderr


if __name__ == "__main__":
    main()
