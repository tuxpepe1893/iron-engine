#!/usr/bin/env python3
"""Exercise the native MCP protocol and project boundaries in a temporary project."""

import argparse
import json
import subprocess
import tempfile
from pathlib import Path

from engine_defaults import default_engine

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
        first_call_id = 4
        for request_id, (name, arguments, _) in enumerate(calls, first_call_id):
            arguments = json.loads(
                json.dumps(arguments).replace("CREATED_DIR", str(created_dir)).replace("OWN_DIR", str(project))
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
        assert responses[extra + 8]["error"]["code"] == -32602, responses[extra + 8]
        assert "Mode7Sprite2D" in (project / "Test.tscn").read_text()
        assert (project / "Existing.cs").read_text() == "// Preserve existing C# source.\n"
        assert (project / "New.cs").read_text() == "// New C# source.\n"
        assert outside.read_text() == "outside project\n"
        assert not any(marker in result.stderr for marker in ("ERROR:", "leaked", "not have been freed")), result.stderr
        print(
            "IRON_MCP_PASS: initialization, tool inventory, scene/resource edits, C# preservation, root boundary, clean EOF shutdown"
        )


if __name__ == "__main__":
    main()
