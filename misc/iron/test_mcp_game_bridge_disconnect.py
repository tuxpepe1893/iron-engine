#!/usr/bin/env python3
"""A game started with --mcp-bridge-port quits when its bridge socket goes away, whatever happens to its parent.

The test itself is the game's parent and stays alive, so PR_SET_PDEATHSIG and the parent-pid poll cannot fire: only the
bridge-socket check can end the game. Covers both a bridge that accepts and then closes, and a port nobody listens on.
(The parent-pid poll, used on macOS, has no test: on Linux PR_SET_PDEATHSIG kills the game first.)

    python3 misc/iron/test_mcp_game_bridge_disconnect.py --engine bin/iron.linuxbsd.editor.x86_64.mono
"""

import argparse
import os
import signal
import socket
import subprocess
import sys
import tempfile
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from engine_defaults import default_engine  # noqa: E402
from process_cleanup import kill_processes_for  # noqa: E402
from test_mcp_game import MAIN_SCENE, PROJECT  # noqa: E402


def run_case(engine, project, name, close_after_accept, timeout):
    listener = socket.socket()
    listener.bind(("127.0.0.1", 0))
    port = listener.getsockname()[1]
    if close_after_accept:
        listener.listen(1)
    else:
        listener.close()  # nothing listens: the connection is refused
    process = subprocess.Popen(
        [str(engine), "--headless", "--no-header", "--path", str(project), "--mcp-bridge-port", str(port)],
        stdin=subprocess.DEVNULL,
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
        env={**os.environ, "IRON_ENGINE_MCP_BRIDGE_TOKEN": "disconnect-test-token"},  # the game refuses to connect without one
    )
    try:
        if close_after_accept:
            listener.settimeout(30)
            connection, _ = listener.accept()
            time.sleep(1.0)  # the game is connected and running
            assert process.poll() is None, f"{name}: the game exited while the bridge was still open"
            connection.close()
            listener.close()
        began = time.monotonic()
        try:
            process.wait(timeout=timeout)
        except subprocess.TimeoutExpired:
            raise AssertionError(f"{name}: game still running {timeout}s after its bridge socket went away")
        print(f"{name}: game quit {time.monotonic() - began:.1f}s after the bridge went away")
    finally:
        if process.poll() is None:
            process.kill()
            process.wait()


def run_no_token_case(engine, project, timeout):
    """--mcp-bridge-port without IRON_ENGINE_MCP_BRIDGE_TOKEN: one clear error and a non-zero exit, no running game."""
    env = {k: v for k, v in os.environ.items() if k != "IRON_ENGINE_MCP_BRIDGE_TOKEN"}
    process = subprocess.Popen(
        [str(engine), "--headless", "--no-header", "--path", str(project), "--mcp-bridge-port", "65000"],
        stdin=subprocess.DEVNULL,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
        env=env,
    )
    try:
        try:
            output, _ = process.communicate(timeout=timeout)
        except subprocess.TimeoutExpired:
            raise AssertionError(f"no token: game still running {timeout}s after being asked to join a bridge without a token")
    finally:
        if process.poll() is None:
            process.kill()
            process.wait()
    assert process.returncode not in (0, None), f"no token: the game exited with {process.returncode}, expected non-zero"
    errors = [line for line in output.splitlines() if "IRON_ENGINE_MCP_BRIDGE_TOKEN" in line]
    assert len(errors) == 1, f"no token: expected exactly one error naming the token, got {errors!r}\n{output}"
    print(f"no token: game quit with exit code {process.returncode} and one error")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--engine", type=Path, default=default_engine())
    parser.add_argument("--timeout", type=float, default=10.0)
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="iron-mcp-disconnect-") as directory:
        project = Path(directory) / "project"
        project.mkdir()
        (project / "project.iron").write_text(PROJECT)
        (project / "main.tscn").write_text(MAIN_SCENE)
        try:
            run_case(args.engine.resolve(), project, "bridge closed after connect", True, args.timeout)
            run_case(args.engine.resolve(), project, "bridge never reachable", False, args.timeout)
            run_no_token_case(args.engine.resolve(), project, args.timeout)
            print("IRON_MCP_BRIDGE_DISCONNECT_PASS")
        finally:
            kill_processes_for(directory)


if __name__ == "__main__":
    main()
