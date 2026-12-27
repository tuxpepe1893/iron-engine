#!/usr/bin/env python3
"""Panorama UI integration test through the MCP ui_action tool.

Starts the editor headless with --mcp-server on a throwaway project, then loads a layout, dumps the
panel tree, clicks a button and checks that its JavaScript ran and that its js_event arrived. With
--game it also runs a scene with a PanoramaView and drives it through the game bridge; with --render it
captures a PNG from a game that renders with --background (it runs under xvfb-run when DISPLAY is unset).
"""

import argparse
import base64
import contextlib
import json
import os
import secrets
import selectors
import shutil
import signal
import socket
import struct
import subprocess
import tempfile
import time
from pathlib import Path

from engine_defaults import default_engine

LAYOUT = """<root>
	<styles><include src="hud.css" /></styles>
	<scripts><include src="hud.js" /></scripts>
	<Panel id="Root">
		<Label id="Title" text="Panorama" />
		<TextButton id="Go" text="Go" onactivate="OnGo()" />
		<Label id="Status" text="idle" />
	</Panel>
</root>
"""

CSS = """#Root { flow-children: down; padding: 20px; }
#Title { font-size: 32px; }
Label { color: #ffffff; }
#Go { width: 160px; height: 40px; background-color: #335; }
.Highlight { color: #ffcc00; }
"""

SCRIPT = """var clicks = 0;
function OnGo() {
	clicks++;
	$('#Status').text = 'clicked ' + clicks;
	GameEvents.SendCustomGameEventToServer('go_pressed', { clicks: clicks });
}
GameEvents.Subscribe('set_status', function (data) { $('#Status').text = data.text; });
"""

HTML_LAYOUT = """<!doctype html>
<html><head>
	<style>#Go { width: 160px; height: 40px; } .Row { display: flex; gap: 10px; }</style>
	<script>
		var presses = 0;
		document.getElementById('Go').addEventListener('click', function (event) {
			presses++;
			document.getElementById('Status').textContent = 'html ' + presses + ' ' + event.target.id;
			GameEvents.SendCustomGameEventToServer('html_go', { presses: presses });
		});
	</script>
</head><body>
	<h1 id="Title">Menu</h1>
	<div class="Row"><button id="Go">Go</button><button id="Other" disabled>Other</button></div>
	<p id="Status">idle</p>
</body></html>
"""

BROKEN = """<root>
	<scripts><include src="broken.js" /></scripts>
	<Panel id="Root">
		<Label id="Oops" text="x" />
	</Panel>
</root>
"""


def find(tree, panel_id):
    if tree.get("id") == panel_id:
        return tree
    for child in tree.get("children", []):
        found = find(child, panel_id)
        if found:
            return found
    return None


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--engine",
        type=Path,
        default=default_engine(),
        help="Iron Engine editor binary (default: $IRON_ENGINE, else the newest bin/ build, else the installed app)",
    )
    parser.add_argument("--game", action="store_true", help="also drive a running game through the MCP bridge")
    parser.add_argument(
        "--render", action="store_true", help="also capture a PNG from a game rendering with --background (no window)"
    )
    parser.add_argument("--capture-out", type=Path, help="with --render: write the captured PNG here")
    args = parser.parse_args()
    checks = 0
    with tempfile.TemporaryDirectory(prefix="iron-panorama-") as directory, tempfile.TemporaryFile(mode="w+") as errors:
        project = Path(directory)
        (project / "project.iron").write_text(
            'config_version=5\n[application]\nconfig/name="Panorama Test"\n[rendering]\nrenderer/rendering_method="gl_compatibility"\n'
        )
        ui = project / "ui"
        ui.mkdir()
        (ui / "hud.xml").write_text(LAYOUT)
        (ui / "hud.css").write_text(CSS)
        (ui / "hud.js").write_text(SCRIPT)
        (ui / "menu.html").write_text(HTML_LAYOUT)
        (ui / "broken.xml").write_text(BROKEN)
        (ui / "broken.js").write_text("var fine = 1;\nvar broken = ;\n")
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
            while True:
                if not selector.select(60):
                    raise AssertionError(f"MCP timeout: {method} {params}")
                line = process.stdout.readline()
                if not line:
                    # EOF remains readable forever, so the selector timeout cannot catch an editor crash.
                    raise AssertionError(f"Editor closed MCP output during {method}")
                if line.lstrip().startswith("{"):  # Builds without .NET print notices on stdout first.
                    break
            response = json.loads(line)
            assert response["id"] == sequence, response
            assert "error" not in response, response
            return response["result"]

        def ui_action(action, fail=False, **arguments):
            nonlocal checks
            result = rpc("tools/call", {"name": "ui_action", "arguments": {"action": action, **arguments}})
            assert bool(result.get("isError")) == fail, (action, result)
            checks += 1
            text = next((item["text"] for item in result["content"] if item.get("type") == "text"), "")
            return json.loads(text) if not fail and text.lstrip().startswith(("{", "[")) else result

        try:
            rpc(
                "initialize",
                {
                    "protocolVersion": "2024-11-05",
                    "capabilities": {},
                    "clientInfo": {"name": "Panorama integration", "version": "1"},
                },
            )
            process.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + "\n")
            process.stdin.flush()
            tools = {item["name"] for item in rpc("tools/list", {})["tools"]}
            assert "ui_action" in tools, tools

            types = ui_action("panel_types")
            assert {"Panel", "Label", "TextButton", "Frame"} <= set(types), types
            assert "flow-children" in ui_action("css_properties")
            assert "GameEvents" in ui_action("js_api")["globals"]

            report = ui_action("validate", path="res://ui/hud.xml")
            assert report["ok"] and not report["errors"], report
            assert "res://ui/hud.js" in report["files"], report
            ui_action("validate", fail=True, path="res://ui/broken.xml")
            broken = rpc(
                "tools/call", {"name": "ui_action", "arguments": {"action": "validate", "path": "res://ui/broken.xml"}}
            )
            broken_report = json.loads(broken["content"][0]["text"])
            assert broken_report["errors"][0]["line"] == 2, broken_report
            assert broken_report["errors"][0]["file"] == "res://ui/broken.js", broken_report

            loaded = ui_action("load_layout", path="res://ui/hud.xml")
            assert loaded["ok"] and "errors" not in loaded, loaded
            tree = ui_action("dump_tree", styles=True)
            assert tree["id"] == "Root", tree
            go = find(tree, "Go")
            assert go and go["type"] == "TextButton" and go["rect"]["w"] == 160 and go["rect"]["h"] == 40, go
            assert find(tree, "Title")["style"]["font-size"] == "32px", find(tree, "Title")
            assert find(tree, "Status")["text"] == "idle"

            clicked = ui_action("simulate_click", panel_id="Go")
            assert clicked["clicked"] is True, clicked
            assert clicked.get("js_events") == [{"name": "go_pressed", "data": {"clicks": 1}}], clicked
            status = ui_action("query", selector="#Status")["panels"][0]
            assert status["text"] == "clicked 1", status
            assert ui_action("run_js", source="clicks")["result"] == 1

            ui_action("send_event", name="set_status", data={"text": "from the game"})
            assert ui_action("query", selector="#Status")["panels"][0]["text"] == "from the game"
            ui_action("set_class", panel_id="Title", **{"class": "Highlight"})
            assert ui_action("dump_tree", panel_id="Title", styles=True)["style"]["color"] == "#ffcc00ff"
            ui_action("set_style", panel_id="Go", property="width", value="200px")
            assert ui_action("query", selector="TextButton")["panels"][0]["rect"]["w"] == 200
            ui_action("set_text", panel_id="Title", text="Renamed")
            assert ui_action("query", selector="#Title")["panels"][0]["text"] == "Renamed"
            failed_js = ui_action("run_js", source="\nnotDefined()")
            assert failed_js["errors"][0]["line"] == 2, failed_js
            ui_action("capture", fail=True)  # --headless has no renderer; the tool says so instead of crashing.
            views = ui_action("list_views")
            assert any(view["layout"] == "res://ui/hud.xml" for view in views), views

            # HTML layouts: validated, loaded, styled by CSS type selectors, scripted through the DOM layer.
            report = ui_action("validate", path="res://ui/menu.html")
            assert report["ok"] and not report["errors"], report
            loaded = ui_action("load_layout", path="res://ui/menu.html")
            assert loaded["ok"] and "errors" not in loaded, loaded
            tree = ui_action("dump_tree", styles=True)
            assert tree["tag"] == "body" and find(tree, "Title")["tag"] == "h1", tree
            go = find(tree, "Go")
            assert go["type"] == "TextButton" and go["tag"] == "button" and go["rect"]["w"] == 160, go
            assert find(tree, "Other")["enabled"] is False
            assert find(tree, "Go")["style"]["display"] == "inline-flex", find(tree, "Go")["style"]
            clicked = ui_action("simulate_click", panel_id="Go")
            assert clicked["clicked"] is True and clicked.get("js_events") == [
                {"name": "html_go", "data": {"presses": 1}}
            ], clicked
            assert ui_action("query", selector="#Status")["panels"][0]["text"] == "html 1 Go"
            assert ui_action("run_js", source="document.querySelectorAll('button').length")["result"] == 2

            if args.game:

                def engine_api(action, **arguments):
                    result = rpc("tools/call", {"name": "engine_api", "arguments": {"action": action, **arguments}})
                    assert not result.get("isError"), result
                    return json.loads(result["content"][0]["text"])

                rpc(
                    "tools/call",
                    {
                        "name": "scene_action",
                        "arguments": {
                            "action": "create",
                            "scene_path": "res://Main.tscn",
                            "node_type": "PanoramaView",
                            "node_name": "HUD",
                        },
                    },
                )
                engine_api(
                    "call", target="EditorInterface", method="open_scene_from_path", arguments=["res://Main.tscn"]
                )
                scene = engine_api("call", target="EditorInterface", method="get_edited_scene_root", arguments=[])
                assert scene and scene["class"] == "PanoramaView", scene
                engine_api("set", target=scene["$handle"], property="layout", value="res://ui/hud.xml")
                assert engine_api("call", target="EditorInterface", method="save_scene", arguments=[]) == 0
                assert "res://ui/hud.xml" in (project / "Main.tscn").read_text()
                rpc(
                    "tools/call",
                    {
                        "name": "project_config",
                        "arguments": {
                            "action": "set_setting",
                            "setting": "application/run/main_scene",
                            "value": "res://Main.tscn",
                        },
                    },
                )
                rpc("tools/call", {"name": "project_config", "arguments": {"action": "run"}})
                deadline = time.monotonic() + 30
                while True:
                    response = rpc(
                        "tools/call", {"name": "ui_action", "arguments": {"action": "list_views", "context": "game"}}
                    )
                    if not response.get("isError"):
                        game_views = json.loads(response["content"][0]["text"])
                        if game_views:
                            break
                    assert time.monotonic() < deadline, response
                    time.sleep(0.2)
                assert game_views[0]["layout"] == "res://ui/hud.xml", game_views
                game_click = ui_action("simulate_click", context="game", panel_id="Go")
                assert game_click.get("js_events") == [{"name": "go_pressed", "data": {"clicks": 1}}], game_click
                assert ui_action("query", context="game", selector="#Status")["panels"][0]["text"] == "clicked 1"
                rpc("tools/call", {"name": "project_config", "arguments": {"action": "stop"}})

            process.stdin.close()
            assert process.wait(timeout=30) == 0
            errors.seek(0)
            log = errors.read()
            assert not any(text in log for text in ["leaked", "not have been freed"]), log
            if args.render:
                checks += render_capture(args.engine.resolve(), project, args.capture_out)
            print(
                f"IRON_PANORAMA_PASS: {checks} ui_action checks (validate, load, dump, query, click, JS, js_event, styles{', game bridge' if args.game else ''}{', capture' if args.render else ''})"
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
            if process.returncode:
                errors.seek(0)
                print(errors.read())


def render_capture(engine, project, capture_out):
    """Runs the project's layout in a game that renders with --background and captures it over the bridge.

    The editor's --mcp-server mode never renders, so this script plays the editor's side of the bridge.
    """
    (project / "Main.tscn").write_text(
        '[gd_scene format=3]\n\n[node name="HUD" type="PanoramaView"]\nlayout = "res://ui/hud.xml"\n'
    )
    settings = (project / "project.iron").read_text()
    if "run/main_scene" not in settings:
        (project / "project.iron").write_text(
            settings.replace("[application]\n", '[application]\nrun/main_scene="res://Main.tscn"\n', 1)
        )
    command = [str(engine), "--background", "--audio-driver", "Dummy", "--path", str(project)]
    if not os.environ.get("DISPLAY"):
        if not shutil.which("xvfb-run"):
            raise SystemExit("--render needs a display: set DISPLAY or install xvfb-run")
        command = ["xvfb-run", "-a", "-s", "-screen 0 1280x720x24"] + command
    token = secrets.token_hex(16)
    server = socket.socket()
    server.bind(("127.0.0.1", 0))
    server.listen(1)
    server.settimeout(60)
    # Own process group, so teardown also reaches the engine and Xvfb that an xvfb-run wrapper starts.
    game = subprocess.Popen(
        command + ["--mcp-bridge-port", str(server.getsockname()[1])],
        env=dict(os.environ, IRON_ENGINE_MCP_BRIDGE_TOKEN=token),
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
        start_new_session=True,
    )
    try:
        connection, _ = server.accept()
        connection.settimeout(60)
        stream = connection.makefile("rw")
        assert json.loads(stream.readline()).get("token") == token
        stream.write(json.dumps({"authenticated": token}) + "\n")
        stream.flush()

        def command(arguments):
            stream.write(json.dumps({"action": "ui_action", "args": arguments}) + "\n")
            stream.flush()
            return json.loads(stream.readline())

        deadline = time.monotonic() + 30
        while not json.loads(command({"action": "list_views"})["content"][0]["text"]):
            assert time.monotonic() < deadline, "the game has no PanoramaView"
            time.sleep(0.2)
        time.sleep(0.5)
        capture = command({"action": "capture", "width": 640, "height": 360})
        assert not capture.get("isError"), capture
        image = next(item for item in capture["content"] if item["type"] == "image")
        png = base64.b64decode(image["data"])
        assert png[:8] == b"\x89PNG\r\n\x1a\n" and len(png) > 1000, len(png)
        assert struct.unpack(">II", png[16:24]) == (640, 360), png[16:24]
        if capture_out:
            capture_out.write_bytes(png)
        connection.close()
        return 1
    finally:
        server.close()
        with contextlib.suppress(ProcessLookupError):
            os.killpg(game.pid, signal.SIGTERM)
        try:
            game.wait(timeout=30)
        except subprocess.TimeoutExpired:
            pass
        with contextlib.suppress(ProcessLookupError):
            os.killpg(game.pid, signal.SIGKILL)
        game.wait()


if __name__ == "__main__":
    main()
