#!/usr/bin/env python3
"""A game started by the MCP server must quit soon after the server is gone (#bridge-orphans).

Starts an MCP server, runs a headless game through it, kills the server with SIGKILL (no chance to stop the game) and
asserts that the game exits within a few seconds. Needs no display. Linux and macOS only (uses signals and /proc or ps).

    python3 misc/iron/test_mcp_game_orphan.py --engine bin/iron.linuxbsd.editor.x86_64.mono
"""

import argparse
import json
import os
import signal
import subprocess
import sys
import tempfile
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from engine_defaults import default_engine  # noqa: E402
from process_cleanup import kill_processes_for  # noqa: E402
from test_mcp_game import MAIN_SCENE, PROJECT, Session  # noqa: E402


def alive(pid):
    try:
        os.kill(pid, 0)
    except ProcessLookupError:
        return False
    try:  # a zombie is gone as far as this test is concerned
        state = subprocess.run(["ps", "-o", "stat=", "-p", str(pid)], capture_output=True, text=True).stdout.strip()
    except OSError:
        return True
    return bool(state) and not state.startswith("Z")


def wait_gone(pid, timeout):
    deadline = time.monotonic() + timeout
    while alive(pid):
        if time.monotonic() > deadline:
            return False
        time.sleep(0.1)
    return True


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--engine", type=Path, default=default_engine())
    parser.add_argument("--timeout", type=float, default=10.0, help="seconds the game gets to quit after its server dies")
    args = parser.parse_args()
    if sys.platform == "win32":
        print("SKIP: POSIX only")
        return
    game_pid = 0
    with tempfile.TemporaryDirectory(prefix="iron-mcp-orphan-") as directory, tempfile.TemporaryFile(mode="w+") as errors:
        project = Path(directory) / "project"
        project.mkdir()
        (project / "project.iron").write_text(PROJECT)
        (project / "main.tscn").write_text(MAIN_SCENE)
        session = Session(args.engine.resolve(), project, errors)
        try:
            session.rpc(
                "initialize",
                {"protocolVersion": "2024-11-05", "capabilities": {}, "clientInfo": {"name": "orphan test", "version": "1"}},
            )
            session.process.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + "\n")
            session.process.stdin.flush()
            started = session.json("project_config", {"action": "run", "render": "headless"})
            game_pid = int(started["pid"])
            assert game_pid > 0 and "--mcp-bridge-port" in started["command_line"], started
            session.wait_connected()
            assert alive(game_pid), "the game died before the server did"

            session.process.kill()  # SIGKILL: no shutdown path runs, so the game must notice on its own
            session.process.wait(timeout=10)
            began = time.monotonic()
            assert wait_gone(game_pid, args.timeout), f"game {game_pid} still running {args.timeout}s after its MCP server was killed"
            print(f"IRON_MCP_ORPHAN_PASS: game quit {time.monotonic() - began:.1f}s after the MCP server was killed")
        finally:
            session.selector.close()
            if session.process.poll() is None:
                session.process.kill()
                session.process.wait()
            session.process.stdout.close()
            # Whatever happened above, leave no process of ours behind.
            if game_pid and alive(game_pid):
                os.kill(game_pid, signal.SIGKILL)
            kill_processes_for(directory)
            if sys.exc_info()[0] is not None:
                errors.seek(0)
                print(errors.read())


if __name__ == "__main__":
    main()
