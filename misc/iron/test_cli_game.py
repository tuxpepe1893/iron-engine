#!/usr/bin/env python3
"""Drive a running game from a CLI-only session: `iron game start`, status, capture, input, tree, log, stop.

Every command is a separate short-lived `iron` process that attaches to the game through its loopback bridge
(.iron/game.json). Needs a display for the rendered half, so run it under a virtual one:

    xvfb-run -a -s "-screen 0 1280x720x24" python3 misc/iron/test_cli_game.py --engine bin/iron.linuxbsd.editor.x86_64.mono
"""

import argparse
import json
import os
import socket
import stat
import subprocess
import sys
import tempfile
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from engine_defaults import default_engine  # noqa: E402
from process_cleanup import kill_processes_for  # noqa: E402
from test_iron_cli import Runner, assert_pipes_not_inherited, read_png  # noqa: E402
from test_mcp_game import MAIN_SCENE, PROJECT  # noqa: E402


def alive(pid):
    try:
        os.kill(pid, 0)
    except ProcessLookupError:
        return False
    except PermissionError:
        return True
    try:
        # A killed game that nobody has reaped yet is a zombie.
        return Path(f"/proc/{pid}/stat").read_text().rsplit(")", 1)[1].split()[0] != "Z"
    except OSError:
        return True


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument(
        "--engine",
        type=Path,
        default=default_engine(),
        help="Iron editor binary (default: $IRON_ENGINE, else the newest bin/ build, else the installed app)",
    )
    parser.add_argument("--verbose", action="store_true")
    args = parser.parse_args()
    if not os.environ.get("DISPLAY"):
        print("SKIP: no DISPLAY; run under xvfb-run to exercise the rendered game")
        return 0
    engine = args.engine.resolve()
    env = dict(os.environ, IRON_ENGINE=str(engine))
    with tempfile.TemporaryDirectory(prefix="iron-cli-game-") as directory:
        directory = Path(directory)
        project = directory / "project"
        project.mkdir()
        (project / "project.iron").write_text(PROJECT)
        (project / "main.tscn").write_text(MAIN_SCENE)
        runner = Runner(engine, env, args.verbose)

        def iron(*cli, expect="ok", **kwargs):
            # A loaded CI machine can need more than the default bridge timeouts.
            if "--timeout" not in cli and (
                cli[:1] == ("api",)
                or cli[:2] in (("game", "capture"), ("game", "input"), ("game", "tree"), ("game", "wait"))
            ):
                cli = (*cli, "--timeout", "30")
            return runner.iron(*cli, cwd=project, expect=expect, **kwargs)

        state_file = project / ".iron/game.json"
        pids = []
        try:
            # -- nothing running yet
            status = iron("game", "status")["result"]
            assert status["running"] is False, status
            iron("game", "capture", directory / "none.png", expect="not_found")
            assert iron("game", "stop")["result"]["stopped"] is False

            # -- start: detached, listening on loopback, token in a 0600 file
            try:
                started = iron("game", "start", "--render", "background", "--timeout", "120", timeout=90)["result"]
            except subprocess.TimeoutExpired:
                # A reader of the CLI's stdout only sees EOF once the game exits when the game inherited the pipe (#220).
                raise AssertionError("`iron game start` did not return: the game holds the CLI's stdout pipe open")
            pids.append(started["pid"])
            assert started["pid"] > 0 and started["port"] > 0 and started["render"] == "background", started
            # The detached game must not hold the CLI's stdout/stderr pipes (#220): `$(iron game start)` would never return.
            if sys.platform.startswith("linux"):
                assert_pipes_not_inherited(started["pid"], runner.last_pipe_inodes, "the game")
            assert started["log"].endswith(".iron/game.log"), started
            assert "--mcp-bridge-listen" in started["command_line"] and "--background" in started["command_line"], (
                started
            )
            state = json.loads(state_file.read_text())
            assert state["pid"] == started["pid"] and state["port"] == started["port"] and len(state["token"]) >= 32, (
                state
            )
            assert stat.S_IMODE(state_file.stat().st_mode) == 0o600, oct(state_file.stat().st_mode)
            assert state["token"] not in json.dumps(started), "the token must not be printed"
            assert state["token"] not in " ".join(started["command_line"]), "the token must not be on the command line"
            iron("game", "start", expect="already_exists")

            # -- loopback only, and a wrong token is refused
            if Path("/proc/net/tcp").exists():
                hexport = f"{started['port']:04X}"
                listeners = [
                    line.split()[1]
                    for line in Path("/proc/net/tcp").read_text().splitlines()[1:]
                    if line.split()[3] == "0A"
                ]
                mine = [entry for entry in listeners if entry.endswith(":" + hexport)]
                assert mine and all(entry.startswith("0100007F") for entry in mine), (
                    f"the bridge must listen on 127.0.0.1 only: {mine}"
                )
            with socket.create_connection(("127.0.0.1", started["port"]), timeout=10) as sock:
                sock.sendall(b'{"token": "not the token"}\n')
                sock.settimeout(10)
                assert sock.recv(100) == b"", "a wrong token must be disconnected without an answer"

            # -- status, waiting, capture
            status = iron("game", "status")["result"]
            assert status["running"] and status["connected"] and status["pid"] == started["pid"], status
            waited = iron("game", "wait", "--frames", "5")["result"]
            assert waited["frames"] == 5 and waited["process_frames"] > 0, waited
            png = directory / "shots/shot.png"
            capture = iron("game", "capture", png)["result"]
            assert capture["path"] == str(png) and capture["width"] > 0 and capture["bytes"] == png.stat().st_size, (
                capture
            )
            width, height, pixel = read_png(png)
            assert (width, height) == (capture["width"], capture["height"]), (width, height)
            colors = {
                pixel(x, y)[:3]
                for y in range(0, height, max(1, height // 36))
                for x in range(0, width, max(1, width // 64))
            }
            assert len(colors) >= 2, f"the capture is a single colour: {colors}"
            half = directory / "half.png"
            iron("game", "capture", half, "--scale", "0.5")
            assert read_png(half)[0] < width

            # -- input reaches Input (checked through the game's engine API)
            def call(*words):
                return iron("api", "call", "--context", "game", *words)["result"]

            assert call("Input", "is_key_pressed", "[87]") is False
            iron("game", "input", "--key", "W", "--press")
            assert call("Input", "is_key_pressed", "[87]") is True
            iron("game", "input", "--key", "W", "--release")
            assert call("Input", "is_key_pressed", "[87]") is False
            iron("game", "input", "--click", "120,140", "--press")
            assert call("Input", "is_mouse_button_pressed", "[1]") is True
            iron("game", "input", "--click", "120,140", "--release")
            assert call("Input", "is_mouse_button_pressed", "[1]") is False
            iron(
                "game",
                "input",
                '[{"type": "joy_button", "device": 0, "index": 0, "pressed": true}]',
                "--wait-frames",
                "1",
            )
            assert call("Input", "is_joy_button_pressed", "[0, 0]") is True
            iron("game", "input", '[{"type": "joy_button", "device": 0, "index": 0, "pressed": false}]')
            iron("game", "input", "--action", "ui_accept")
            iron("game", "input", '[{"type": "nope"}]', expect="failed")
            iron("game", "input", expect="usage")

            # -- engine API in the game: error codes, tree, find, step, get
            iron("api", "call", "--context", "game", "OS", "no_such_method", expect="not_found")
            tree = iron("api", "tree", "--context", "game", "--depth", "2")["result"]
            assert tree["name"] == "root" and any(child["name"] == "Main" for child in tree["children"]), tree
            found = iron("api", "find", "--context", "game", "--class", "ColorRect")["result"]
            assert found["count"] == 2, found
            stepped = iron("api", "step", "--context", "game", "--frames", "3")["result"]
            assert stepped["status"] == "waited", stepped
            marker = iron("api", "get", "node:/root/Main/Marker", "color", "--context", "game")["result"]
            assert marker["$type"] == "Color" and abs(marker["arguments"][1] - 0.9) < 0.01, marker
            live = iron("game", "tree", "--depth", "2")["result"]["tree"]
            assert live["name"] == "root" and any(child["name"] == "Main" for child in live["children"]), live

            # -- the log
            iron("api", "call", "--context", "game", "node:/root/Main", "print_tree")
            log = iron("game", "log", "--tail", "5")["result"]
            assert log["running"] is True and log["size"] > 0 and len(log["text"].splitlines()) <= 5, log
            assert iron("game", "log", "--since", log["size"])["result"]["next_offset"] >= log["size"]

            # -- stop: the process ends and game.json goes
            stopped = iron("game", "stop")["result"]
            assert stopped["stopped"] is True and stopped["pid"] == started["pid"], stopped
            assert not state_file.exists(), "game.json must be removed"
            deadline = time.monotonic() + 10
            while alive(started["pid"]) and time.monotonic() < deadline:
                time.sleep(0.1)
            assert not alive(started["pid"]), "the game is still running"
            assert iron("game", "status")["result"]["running"] is False
            assert iron("game", "log", "--tail", "1")["result"]["running"] is False
            iron("game", "capture", directory / "gone.png", expect="not_found")

            # -- a headless game cannot be captured and says so, everything else works
            started = iron(
                "game",
                "start",
                "--render",
                "headless",
                "--scene",
                "res://main.tscn",
                "--fixed-fps",
                "30",
                "--",
                "--user-flag",
            )["result"]
            pids.append(started["pid"])
            line = started["command_line"]
            assert (
                "--headless" in line
                and line[line.index("--fixed-fps") + 1] == "30"
                and line[-2:] == ["--", "--user-flag"]
            ), line
            failed = iron("game", "capture", directory / "headless.png", expect="unavailable")
            assert "headless" in failed["error"]["message"], failed
            assert iron("game", "wait", "--frames", "2")["result"]["frames"] == 2
            iron("game", "stop")

            # -- a stale game.json that names a live, unrelated process must never get that process killed
            bystander = subprocess.Popen(["sleep", "300"])
            try:
                state_file.parent.mkdir(exist_ok=True)
                state_file.write_text(
                    json.dumps({
                        "pid": bystander.pid,
                        "port": 1,
                        "token": "0" * 64,
                        "log": str(project / ".iron/game.log"),
                        "scene": "",
                        "render": "headless",
                        "started": time.time(),
                        "command_line": [],
                    })
                )
                status = iron("game", "status", "--timeout", "2")["result"]
                assert status["running"] is False and status.get("stale") is True, status
                assert bystander.poll() is None, "game status touched an unrelated process"
                state_file.write_text(
                    json.dumps({
                        "pid": bystander.pid,
                        "port": 1,
                        "token": "0" * 64,
                        "log": "",
                        "scene": "",
                        "render": "headless",
                        "started": time.time(),
                        "command_line": [],
                    })
                )
                stopped = iron("game", "stop", "--timeout", "2")["result"]
                assert stopped["stopped"] is False and stopped.get("stale") is True, stopped
                assert bystander.poll() is None, "game stop killed an unrelated process"
                assert not state_file.exists(), "the stale game.json must be removed"
            finally:
                bystander.kill()
                bystander.wait()

            # -- a game that dies on its own is reported, and a stale game.json is cleaned up
            started = iron("game", "start", "--render", "headless", "--quit-after", "20")["result"]
            pids.append(started["pid"])
            deadline = time.monotonic() + 30
            while alive(started["pid"]) and time.monotonic() < deadline:
                time.sleep(0.1)
            status = iron("game", "status")["result"]
            assert status["running"] is False and not state_file.exists(), status
            iron("game", "start", "--render", "sideways", expect="usage")
            iron("game", "start", "--scene", "res://missing.tscn", expect="not_found")
            print(
                "IRON_CLI_GAME_PASS: start, 0600 state, loopback + token, status, capture (PNG), input, api --context game, tree, log, stop, headless capture error, stale state, no kill of unrelated pids"
            )
            return 0
        except AssertionError:
            raise
        finally:
            for pid in pids:
                if alive(pid):
                    try:
                        os.kill(pid, 9)
                    except OSError:
                        pass
            # Also games whose pid was never recorded (a `game start` that failed or timed out).
            kill_processes_for(directory)


if __name__ == "__main__":
    sys.exit(main())
