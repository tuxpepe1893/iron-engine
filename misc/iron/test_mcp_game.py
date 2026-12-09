#!/usr/bin/env python3
"""Drive a game from an MCP-only session: run it with the MCP server, capture it, inject input, read its log, stop it.

Needs a display for the rendered half, so run it under a virtual one:
    xvfb-run -a -s "-screen 0 1280x720x24" python3 misc/iron/test_mcp_game.py --engine bin/iron.linuxbsd.editor.x86_64.mono
"""

import argparse
import base64
import json
import os
import selectors
import signal
import subprocess
import sys
import tempfile
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from engine_defaults import default_engine  # noqa: E402
from process_cleanup import kill_processes_for  # noqa: E402
from test_iron_cli import assert_pipes_not_inherited, read_png  # noqa: E402

MAIN_SCENE = """[gd_scene format=3]

[node name="Main" type="Node2D"]

[node name="Backdrop" type="ColorRect" parent="."]
offset_right = 640.0
offset_bottom = 360.0
color = Color(0.9, 0.1, 0.1, 1)

[node name="Marker" type="ColorRect" parent="."]
offset_left = 100.0
offset_top = 100.0
offset_right = 200.0
offset_bottom = 180.0
color = Color(0.1, 0.9, 0.2, 1)
"""

PROJECT = """config_version=5

[application]
config/name="MCP Game Test"
run/main_scene="res://main.tscn"

[display]
window/size/viewport_width=640
window/size/viewport_height=360

[rendering]
renderer/rendering_method="gl_compatibility"
"""


class Session:
    def __init__(self, engine, project, errors, env=None):
        self.process = subprocess.Popen(
            [str(engine), "--headless", "--audio-driver", "Dummy", "--mcp-server", "--path", str(project)],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=errors,
            env=env,
            text=True,
            bufsize=1,
        )
        self.selector = selectors.DefaultSelector()
        self.selector.register(self.process.stdout, selectors.EVENT_READ)
        self.sequence = 0

    def rpc(self, method, params, timeout=60):
        self.sequence += 1
        self.process.stdin.write(
            json.dumps({"jsonrpc": "2.0", "id": self.sequence, "method": method, "params": params}) + "\n"
        )
        self.process.stdin.flush()
        if not self.selector.select(timeout):
            raise AssertionError(f"MCP timeout: {method} {params}")
        response = json.loads(self.process.stdout.readline())
        assert response["id"] == self.sequence, response
        assert "error" not in response, response
        return response["result"]

    def tool(self, name, arguments, fail=False):
        result = self.rpc("tools/call", {"name": name, "arguments": arguments})
        assert bool(result.get("isError")) == fail, result
        return result

    def text(self, name, arguments, fail=False):
        return self.tool(name, arguments, fail)["content"][0]["text"]

    def json(self, name, arguments):
        return json.loads(self.text(name, arguments))

    def api(self, action, **arguments):
        return json.loads(self.text("engine_api", {"action": action, **arguments}))

    def game(self, action, fail=False, **arguments):
        # A loaded CI machine can need more than the default 5 s bridge timeout.
        arguments.setdefault("timeout", 30)
        return self.tool("game_control", {"action": action, **arguments}, fail=fail)

    def game_api(self, action, **arguments):
        arguments.setdefault("timeout", 30)
        return self.api(action, context="game", **arguments)

    def call(self, target, method, *arguments, **extra):
        extra.setdefault("timeout", 30)
        return self.api("call", target=target, method=method, arguments=list(arguments), context="game", **extra)

    def wait_connected(self, timeout=60):
        deadline = time.monotonic() + timeout
        while True:
            response = self.rpc(
                "tools/call", {"name": "engine_api", "arguments": {"action": "capabilities", "context": "game"}}
            )
            if not response.get("isError"):
                return json.loads(response["content"][0]["text"])
            assert time.monotonic() < deadline, response
            time.sleep(0.2)


def png_info(data, directory, name):
    path = Path(directory) / name
    path.write_bytes(data)
    width, height, pixel = read_png(path)
    colors = {
        pixel(x, y)[:3] for y in range(0, height, max(1, height // 36)) for x in range(0, width, max(1, width // 64))
    }
    return width, height, colors


def check_without_display(engine):
    """#168 in a headless CI: no DISPLAY, so the game is headless and every capture fails with an actionable message."""
    env = {k: v for k, v in os.environ.items() if k not in ("DISPLAY", "WAYLAND_DISPLAY")}
    with tempfile.TemporaryDirectory(prefix="iron-mcp-nodisplay-") as directory, tempfile.TemporaryFile(mode="w+") as errors:
        project = Path(directory) / "project"
        project.mkdir()
        (project / "project.iron").write_text(PROJECT)
        (project / "main.tscn").write_text(MAIN_SCENE)
        session = Session(engine, project, errors, env)
        try:
            session.rpc(
                "initialize",
                {"protocolVersion": "2024-11-05", "capabilities": {}, "clientInfo": {"name": "t", "version": "1"}},
            )
            session.process.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + "\n")
            session.process.stdin.flush()
            started = session.json("project_config", {"action": "run"})
            assert started["render"] == "headless" and "--headless" in started["command_line"], started
            session.wait_connected()
            failed = session.game("capture", fail=True)
            assert failed["structuredContent"]["error"]["code"] == "unavailable", failed
            assert "render=background" in failed["content"][0]["text"] and "xvfb-run" in failed["content"][0]["text"], failed
            layout = {"context": "game", "timeout": 30}
            session.tool("ui_action", {"action": "load_layout", "path": "panorama://menu_kit/main_menu.html", **layout})
            ui = session.tool("ui_action", {"action": "capture", **layout}, fail=True)
            assert "[unavailable]" in ui["content"][0]["text"] and "render=background" in ui["content"][0]["text"], ui
            assert session.text("project_config", {"action": "stop"}) == "Stopped"
            session.process.stdin.close()
            assert session.process.wait(timeout=30) == 0
        finally:
            session.selector.close()
            if session.process.poll() is None:
                session.process.kill()
    print("IRON_MCP_GAME_PASS: no display: auto runs headless, capture fails with a hint")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument(
        "--engine",
        type=Path,
        default=default_engine(),
        help="Iron editor binary (default: $IRON_ENGINE, else the newest bin/ build, else the installed app)",
    )
    args = parser.parse_args()
    if not os.environ.get("DISPLAY"):
        # CI without a display: `auto` must fall back to headless and capture must say how to get a rendering game.
        check_without_display(args.engine.resolve())
        print("SKIP: no DISPLAY; run under xvfb-run to exercise the rendered game (PNG capture)")
        sys.exit(0)
    with tempfile.TemporaryDirectory(prefix="iron-mcp-game-") as directory, tempfile.TemporaryFile(mode="w+") as errors:
        project = Path(directory) / "project"
        project.mkdir()
        (project / "project.iron").write_text(PROJECT)
        (project / "main.tscn").write_text(MAIN_SCENE)
        out_dir = Path(directory) / "captures"
        session = Session(args.engine.resolve(), project, errors)
        try:
            session.rpc(
                "initialize",
                {
                    "protocolVersion": "2024-11-05",
                    "capabilities": {},
                    "clientInfo": {"name": "Iron game acceptance", "version": "1"},
                },
            )
            session.process.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + "\n")
            session.process.stdin.flush()

            # -- a game that renders: auto picks background because a display exists
            started = session.json("project_config", {"action": "run"})
            assert started["render"] == "background", started
            assert started["pid"] > 0 and started["port"] > 0, started
            assert started["log"].endswith("mcp_game.log"), started
            assert "--background" in started["command_line"] and "--headless" not in started["command_line"], started
            # -- the Panorama capture of the game renders too
            session.wait_connected()
            session.tool(
                "ui_action",
                {"action": "load_layout", "path": "panorama://menu_kit/main_menu.html", "context": "game", "timeout": 30},
            )
            session.game("wait_frames", frames=10, timeout=30)
            ui_shot = session.tool("ui_action", {"action": "capture", "context": "game", "timeout": 30})
            ui_image = next(c for c in ui_shot["content"] if c["type"] == "image")
            ui_png = base64.b64decode(ui_image["data"])
            assert ui_image["mimeType"] == "image/png" and ui_png[:8] == b"\x89PNG\r\n\x1a\n", ui_shot
            ui_w, ui_h, ui_colors = png_info(ui_png, directory, "ui_capture.png")
            assert ui_w > 0 and ui_h > 0 and len(ui_colors) >= 2, (ui_w, ui_h, ui_colors)
            # -- the game must not inherit the server's stdout pipe (#220): a client reading it to EOF would wait for the game
            if sys.platform.startswith("linux"):
                assert_pipes_not_inherited(
                    started["pid"], {os.fstat(session.process.stdout.fileno()).st_ino}, "the game"
                )
            session.wait_connected()
            frames = session.game("wait_frames", frames=10, timeout=30)
            assert json.loads(frames["content"][0]["text"])["status"] == "waited", frames

            # -- capture returns a real PNG (issue #168)
            target = out_dir / "shot.png"
            capture = session.game("capture", path=str(target))
            image = capture["content"][0]
            assert image["type"] == "image" and image["mimeType"] == "image/png", capture
            png = base64.b64decode(image["data"])
            assert len(png) > 100 and png[:8] == b"\x89PNG\r\n\x1a\n", "capture is not a PNG"
            width, height, colors = png_info(png, directory, "decoded.png")
            assert width > 0 and height > 0, (width, height)
            assert len(colors) >= 2, f"capture is a single colour: {colors}"
            info = json.loads(capture["content"][1]["text"])
            assert info["path"] == str(target) and info["width"] == width, info
            assert target.read_bytes() == png, "the file differs from the returned image"
            scaled = session.game("capture", scale=0.5)["content"][0]
            half_width, _, _ = png_info(base64.b64decode(scaled["data"]), directory, "half.png")
            assert half_width < width, (half_width, width)

            # -- input events reach Input
            assert session.call("Input", "is_key_pressed", 87) is False
            session.game("input", events=[{"type": "key", "keycode": "W", "pressed": True}])
            assert session.call("Input", "is_key_pressed", 87) is True
            session.game("input", events=[{"type": "key", "keycode": "W", "pressed": False}])
            assert session.call("Input", "is_key_pressed", 87) is False
            session.game(
                "input",
                events=[
                    {"type": "mouse_motion", "x": 120, "y": 140},
                    {"type": "mouse_button", "button": "left", "pressed": True, "x": 120, "y": 140},
                ],
            )
            assert session.call("Input", "is_mouse_button_pressed", 1) is True
            session.game("input", events=[{"type": "mouse_button", "button": "left", "pressed": False}])
            assert session.call("Input", "is_mouse_button_pressed", 1) is False
            session.game(
                "input",
                events=[{"type": "scroll", "x": 120, "y": 140, "dy": 1}, {"type": "mouse_button", "button": "right"}],
            )
            session.game(
                "input",
                events=[
                    {"type": "joy_button", "device": 0, "index": 0, "pressed": True},
                    {"type": "joy_motion", "device": 0, "axis": 0, "value": 0.75},
                ],
            )
            assert session.call("Input", "is_joy_button_pressed", 0, 0) is True
            assert abs(session.call("Input", "get_joy_axis", 0, 0) - 0.75) < 0.01
            session.game("input", events=[{"type": "action", "action": "ui_accept", "pressed": True}])
            assert session.call("Input", "is_action_pressed", "ui_accept") is True
            session.game("input", events=[{"type": "action", "action": "ui_accept", "pressed": False}])
            # Bad events are errors and apply nothing.
            session.game(
                "input", events=[{"type": "key", "keycode": "W", "pressed": True}, {"type": "nope"}], fail=True
            )
            assert session.call("Input", "is_key_pressed", 87) is False
            session.game("input", events=[{"type": "key", "keycode": "NotAKey"}], fail=True)
            session.game("input", fail=True)

            # -- pause and time scale
            assert json.loads(session.game("pause", paused=True)["content"][0]["text"])["paused"] is True
            assert session.call("SceneTree", "is_paused") is True
            session.game("pause", paused=False)
            assert json.loads(session.game("time_scale", value=0.5)["content"][0]["text"])["time_scale"] == 0.5
            session.game("time_scale", value=1.0)
            session.game("time_scale", value=-1, fail=True)

            # -- scene introspection in the game
            tree = session.game_api("tree", depth=2)
            assert tree["name"] == "root" and any(child["name"] == "Main" for child in tree["children"]), tree
            found = session.game_api("find_nodes", **{"class": "ColorRect"})
            assert found["count"] == 2, found
            stepped = session.game_api("step", frames=3)
            assert stepped["status"] == "waited", stepped
            color = session.api("get", context="game", target="node:/root/Main/Marker", property="color", inline=True)
            assert color["$type"] == "Color" and abs(color["arguments"][1] - 0.9) < 0.01, color

            # -- output: tail and incremental reads
            log = session.json("project_config", {"action": "output", "tail": 3})
            assert len(log["text"].splitlines()) <= 3 and log["next_offset"] == log["size"] > 0, log
            again = session.json("project_config", {"action": "output", "since": log["next_offset"]})
            assert again["next_offset"] >= log["next_offset"], again
            assert session.json("project_config", {"action": "output"})["size"] >= log["size"]

            # -- stop
            assert session.text("project_config", {"action": "stop"}) == "Stopped"
            session.tool("project_config", {"action": "stop"}, fail=True)
            assert session.tool("engine_api", {"action": "capabilities", "context": "game"}, fail=True)
            assert session.json("project_config", {"action": "output", "tail": 1})["size"] > 0

            # -- a headless game cannot be captured and says so
            headless = session.json(
                "project_config",
                {
                    "action": "run",
                    "render": "headless",
                    "scene": "res://main.tscn",
                    "fixed_fps": 30,
                    # Frames are not paced with fixed_fps, so this is only a backstop: keep it far from reachable.
                    "quit_after": 1000000000,
                    "args": ["--user-flag"],
                },
            )
            assert headless["render"] == "headless" and "--headless" in headless["command_line"], headless
            line = headless["command_line"]
            assert (
                line[line.index("--scene") + 1] == "res://main.tscn" and line[line.index("--fixed-fps") + 1] == "30"
            ), line
            assert line[line.index("--quit-after") + 1] == "1000000000" and line[-2:] == ["--", "--user-flag"], line
            session.wait_connected()
            failed = session.game("capture", fail=True)
            assert "headless" in failed["content"][0]["text"], failed
            assert failed["structuredContent"]["error"]["code"] == "unavailable", failed
            session.game("wait_frames", frames=2)  # everything else still works headless
            assert session.text("project_config", {"action": "stop"}) == "Stopped"

            # -- a game that dies while the host waits for its reply fails the call at once (issue #239): the host used
            # to poll the closed socket until the timeout, printing an error for every poll
            running = session.json(
                "project_config",
                {"action": "run", "render": "headless", "scene": "res://main.tscn", "fixed_fps": 30},
            )
            session.wait_connected()
            os.kill(running["pid"], signal.SIGSTOP)  # the game cannot answer, so the call is certainly pending
            session.sequence += 1
            request = {
                "jsonrpc": "2.0",
                "id": session.sequence,
                "method": "tools/call",
                "params": {
                    "name": "game_control",
                    "arguments": {"action": "wait_frames", "frames": 100, "timeout": 60},
                },
            }
            session.process.stdin.write(json.dumps(request) + "\n")
            session.process.stdin.flush()
            time.sleep(1.0)
            os.kill(running["pid"], signal.SIGKILL)
            started = time.monotonic()
            assert session.selector.select(20), "the host kept waiting on a dead bridge"
            gone = json.loads(session.process.stdout.readline())["result"]
            assert gone.get("isError") and "disconnected" in gone["content"][0]["text"], gone
            assert time.monotonic() - started < 20
            # let the server notice the death on its own (it logs that), then stop has nothing left to do
            noticed = f"Game process {running['pid']} exited"
            for _ in range(300):
                if noticed.encode() in os.pread(errors.fileno(), 1 << 20, 0):
                    break
                time.sleep(0.1)
            else:
                raise AssertionError("the server never noticed that the game died")
            session.tool("project_config", {"action": "stop"}, fail=True)

            # -- bad run arguments
            session.tool("project_config", {"action": "run", "render": "sideways"}, fail=True)
            session.tool("project_config", {"action": "run", "scene": "res://missing.tscn"}, fail=True)

            # -- the game of another project (a git worktree) through the same server: iron_cli game commands with `project`
            other = Path(directory) / "worktree"
            other.mkdir()
            (other / "project.iron").write_text(PROJECT.replace("MCP Game Test", "MCP Game Worktree"))
            (other / "main.tscn").write_text(MAIN_SCENE)
            own = session.tool("iron_cli", {"command": "game status"}, fail=True)
            assert "another project" in own["content"][0]["text"], own
            other_start = session.json(
                "iron_cli",
                {"command": "game start", "project": str(other), "args": {"render": "background", "timeout": 90}},
            )
            assert other_start["ok"], other_start
            other_pid = int(other_start["result"]["pid"])
            assert other_pid > 0 and Path(f"/proc/{other_pid}").exists() or sys.platform != "linux", other_start
            try:
                status = session.json("iron_cli", {"command": "game status", "project": str(other)})["result"]
                assert status["running"] and status["connected"] and status["pid"] == other_pid, status
                shot = Path(directory) / "other.png"
                captured = session.json(
                    "iron_cli", {"command": "game capture", "project": str(other), "args": {"output": str(shot)}}
                )["result"]
                assert captured["width"] > 0 and shot.read_bytes()[:8] == b"\x89PNG\r\n\x1a\n", captured
                _, _, other_colors = png_info(shot.read_bytes(), directory, "other_decoded.png")
                assert len(other_colors) >= 2, other_colors
                tree = session.json(
                    "iron_cli", {"command": "game tree", "project": str(other), "args": {"depth": 2}}
                )["result"]["tree"]
                main_node = next(child for child in tree["children"] if child["name"] == "Main")
                assert {"Backdrop", "Marker"} <= {child["name"] for child in main_node["children"]}, tree
            finally:
                stopped = session.json("iron_cli", {"command": "game stop", "project": str(other)})
            assert stopped["ok"] and stopped["result"]["stopped"], stopped
            assert not (other / ".iron" / "game.json").exists(), "game.json left behind"
            if sys.platform.startswith("linux"):
                deadline = time.monotonic() + 10
                while Path(f"/proc/{other_pid}").exists() and time.monotonic() < deadline:
                    time.sleep(0.1)
                assert not Path(f"/proc/{other_pid}").exists(), "the worktree's game is still running"
                leftovers = subprocess.run(["pgrep", "-f", str(other)], capture_output=True, text=True).stdout.split()
                assert not leftovers, f"processes left for the worktree: {leftovers}"
            idle = session.json("iron_cli", {"command": "game status", "project": str(other)})["result"]
            assert idle["running"] is False, idle

            session.process.stdin.close()
            assert session.process.wait(timeout=30) == 0
            errors.seek(0)
            log_text = errors.read()
            assert not any(text in log_text for text in ["ERROR:", "leaked", "not have been freed"]), log_text
            print(
                "IRON_MCP_GAME_PASS: run, capture (PNG), input events, pause/time scale, live tree, log tail, stop, headless capture error, game of another project through iron_cli"
            )
        finally:
            session.selector.close()
            if session.process.poll() is None:
                session.process.terminate()
                try:
                    session.process.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    session.process.kill()
                    session.process.wait()
            session.process.stdout.close()
            kill_processes_for(directory)  # games of this project and of the worktree, if the test failed before `stop`
            errors.seek(0)
            if session.process.returncode:
                print(errors.read())


if __name__ == "__main__":
    main()
