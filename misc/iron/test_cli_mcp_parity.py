#!/usr/bin/env python3
"""Fail when the Iron CLI and the MCP server drift apart.

Loads `iron help --json` and the MCP `tools/list` of a real engine and checks them against
misc/iron/cli_mcp_parity.json: every MCP tool action maps to a CLI command (or is mcp_only with a reason) and every
public CLI command maps to the MCP iron_cli tool or to a dedicated MCP action (or is not_applicable with a reason).
It also checks the live iron_cli tool: its help lists exactly the commands the map sends through it.

    python3 misc/iron/test_cli_mcp_parity.py --engine bin/iron.linuxbsd.editor.x86_64.mono
"""

import argparse
import json
import os
import subprocess
import sys
import tempfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from engine_defaults import default_engine  # noqa: E402
from test_mcp_game import Session  # noqa: E402

ROOT = Path(__file__).resolve().parents[2]
LAUNCHER = ROOT / "misc/iron/cli/iron"
PARITY = ROOT / "misc/iron/cli_mcp_parity.json"


def cli_schema(engine):
    env = dict(os.environ, IRON_ENGINE=str(engine))
    out = subprocess.run([str(LAUNCHER), "help", "--json"], env=env, capture_output=True, text=True, timeout=300)
    envelope = json.loads(out.stdout.strip().splitlines()[-1])
    assert envelope["ok"], envelope
    return {c["name"]: c for c in envelope["result"]["commands"]}


def mcp_tools(engine):
    with tempfile.TemporaryDirectory(prefix="iron-parity-") as directory, tempfile.TemporaryFile(mode="w+") as errors:
        project = Path(directory) / "project"
        project.mkdir()
        (project / "project.iron").write_text('config_version=5\n\n[application]\nconfig/name="Parity"\n')
        session = Session(engine, project, errors)
        try:
            session.rpc(
                "initialize",
                {"protocolVersion": "2024-11-05", "capabilities": {}, "clientInfo": {"name": "parity", "version": "1"}},
            )
            session.process.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + "\n")
            session.process.stdin.flush()
            tools = {t["name"]: t for t in session.rpc("tools/list", {})["tools"]}
            via_iron_cli = None
            if "iron_cli" in tools:
                help_result = json.loads(session.text("iron_cli", {"command": "help"}))
                via_iron_cli = {c["name"] for c in help_result["result"]["commands"]}
            return tools, via_iron_cli
        finally:
            session.selector.close()
            session.process.terminate()
            try:
                session.process.wait(timeout=10)
            except subprocess.TimeoutExpired:
                session.process.kill()
            session.process.stdout.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument(
        "--engine",
        type=Path,
        default=default_engine(),
        help="Iron editor binary (default: $IRON_ENGINE, else the newest bin/ build, else the installed app)",
    )
    args = parser.parse_args()
    engine = args.engine.resolve()
    parity = json.loads(PARITY.read_text())
    commands = cli_schema(engine)
    tools, via_iron_cli = mcp_tools(engine)
    problems = []

    # -- every MCP tool action is mapped, and every mapping points at something that exists
    mapped = parity["mcp_tools"]
    for name, tool in tools.items():
        if name not in mapped:
            problems.append(f"MCP tool '{name}' is not in cli_mcp_parity.json (mcp_tools)")
            continue
        action = tool["inputSchema"].get("properties", {}).get("action")
        if action is None:
            if "_dispatcher" not in mapped[name]:
                problems.append(f"MCP tool '{name}' has no action enum and is not marked _dispatcher")
            continue
        actions = action.get("enum")
        if not actions:
            problems.append(f"MCP tool '{name}': action has no enum, so its actions cannot be checked")
            continue
        for item in actions:
            entry = mapped[name].get(item)
            if entry is None:
                problems.append(f"MCP action {name}.{item} is not mapped to a CLI command or marked mcp_only")
            elif isinstance(entry, str) and entry not in commands:
                problems.append(f"MCP action {name}.{item} maps to '{entry}', which is not a CLI command")
            elif isinstance(entry, dict) and not entry.get("mcp_only"):
                problems.append(f"MCP action {name}.{item}: mcp_only needs a reason")
        for item in mapped[name]:
            if item != "_dispatcher" and item not in actions:
                problems.append(f"cli_mcp_parity.json lists {name}.{item}, which the MCP tool no longer has")
    for name in mapped:
        if name not in tools and name not in parity.get("optional_tools", []):
            problems.append(f"cli_mcp_parity.json lists the MCP tool '{name}', which this engine does not offer")

    # -- every public CLI command is mapped
    by_cli = parity["cli_commands"]
    for name, command in commands.items():
        entry = by_cli.get(name)
        if entry is None:
            problems.append(f"CLI command '{name}' is not in cli_mcp_parity.json (cli_commands)")
        elif entry == "iron_cli":
            if command.get("mcp_hidden"):
                problems.append(f"CLI command '{name}' is mcp_hidden but mapped to iron_cli")
        elif isinstance(entry, str):
            tool, _, action = entry.partition(".")
            actions = tools.get(tool, {}).get("inputSchema", {}).get("properties", {}).get("action", {}).get("enum", [])
            if tool not in tools and tool not in parity.get("optional_tools", []):
                problems.append(f"CLI command '{name}' maps to the MCP tool '{tool}', which does not exist")
            elif tool in tools and action not in actions:
                problems.append(f"CLI command '{name}' maps to {entry}, which is not an action of that tool")
            if not command.get("mcp_hidden") and not command.get("mcp_other_project_only"):
                problems.append(
                    f"CLI command '{name}' has a dedicated MCP action but is not mcp_hidden or mcp_other_project_only "
                    "(it would be reachable twice)"
                )
        elif not entry.get("not_applicable"):
            problems.append(f"CLI command '{name}': not_applicable needs a reason")
    for name in by_cli:
        if name not in commands:
            problems.append(f"cli_mcp_parity.json lists the CLI command '{name}', which no longer exists")

    # -- the live iron_cli tool offers exactly the commands the map sends through it
    if via_iron_cli is None:
        problems.append("the MCP server has no iron_cli tool")
    else:
        expected = {name for name, entry in by_cli.items() if entry == "iron_cli"}
        expected |= {
            name for name, entry in by_cli.items() if isinstance(entry, dict)
        }  # shell/batch/mcp are listed (and answer usage)
        # The stateless game commands are listed: iron_cli runs them for another project (`project` argument).
        expected |= {name for name in by_cli if commands.get(name, {}).get("mcp_other_project_only")}
        if via_iron_cli != expected:
            problems.append(f"iron_cli help lists {sorted(via_iron_cli ^ expected)} differently from the parity map")

    if problems:
        print("\n".join(f"FAIL {p}" for p in problems))
        print(f"{len(problems)} parity problem(s)")
        return 1
    count = sum(1 for v in by_cli.values() if v == "iron_cli")
    print(
        f"IRON_CLI_MCP_PARITY_PASS: {len(commands)} CLI commands ({count} through iron_cli), "
        f"{sum(len(v) - ('_dispatcher' in v) for v in mapped.values())} MCP actions in {len(tools)} tools"
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
