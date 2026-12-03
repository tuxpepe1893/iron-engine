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
        calls = [
            ("project_config", {"action": "get_info"}),
            (
                "scene_action",
                {"action": "create", "scene_path": "res://Test.tscn", "node_type": "Node3D", "node_name": "Test"},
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
            ),
            ("scene_action", {"action": "inspect", "scene_path": "res://Test.tscn"}),
            ("resource_action", {"action": "create", "path": "res://Region.tres", "type": "WorldScape3DRegion"}),
            ("project_config", {"action": "read_file_res", "path": "res://../outside.txt"}),
            ("project_config", {"action": "create_file_res", "path": "res://Existing.cs", "content": "overwritten"}),
            ("project_config", {"action": "create_file_res", "path": "res://New.cs", "content": "// New C# source.\n"}),
            ("code_intel", {"action": "validate", "path": "res://Existing.cs"}),
        ]
        for request_id, (name, arguments) in enumerate(calls, 4):
            requests.append({
                "id": request_id,
                "method": "tools/call",
                "params": {"name": name, "arguments": arguments},
            })
        payload = "".join(json.dumps({"jsonrpc": "2.0", **r}) + "\n" for r in requests)
        result = subprocess.run(
            [str(args.engine.resolve()), "--headless", "--mcp-server", "--path", str(project)],
            input=payload,
            text=True,
            capture_output=True,
            timeout=60,
        )
        assert result.returncode == 0, result.stderr
        # Every stdout line must be a protocol response, never engine logging.
        responses = {r["id"]: r for r in map(json.loads, result.stdout.splitlines())}
        assert set(responses) == set(range(1, 13)), responses
        assert "error" in responses[1], responses[1]
        assert "result" in responses[2], responses[2]
        tool_names = {tool["name"] for tool in responses[3]["result"]["tools"]}
        expected_tools = {
            "scene_action",
            "resource_action",
            "code_intel",
            "project_config",
            "game_control",
            "engine_api",
            "ui_action",
        }
        assert tool_names == expected_tools, tool_names
        for request_id in (4, 5, 6, 7, 8, 11):
            assert not responses[request_id]["result"].get("isError"), responses[request_id]
        for request_id in (9, 10, 12):
            assert responses[request_id]["result"].get("isError"), responses[request_id]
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
