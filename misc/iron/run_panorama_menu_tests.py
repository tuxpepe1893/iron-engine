#!/usr/bin/env python3
"""Panorama menu kit test in a real engine binary.

Runs a throwaway project whose main scene is a PanoramaGameMenu (main menu) and whose play scene holds a pause menu,
plays the editor's side of the MCP game bridge, and checks over it that

  * every kit menu (main, pause, settings, loading, credits) loads without errors and has the expected button ids,
  * clicking Settings opens the settings layout, its tabs switch, Back returns to the main menu,
  * Continue only shows when the game says a save exists,
  * the confirm dialog guards Quit and Main Menu,
  * the settings screen lists the project's audio buses and key bindings and Apply writes the settings file,
  * Play loads the play scene (threaded, with the loading screen) and the pause menu there toggles with ui_cancel.

With --render (needs a display: it is run under xvfb-run when there is none, with the OpenGL renderer) every menu is also
captured to a PNG in --out, which is how the kit's look is reviewed.
"""

import argparse
import base64
import contextlib
import json
import os
import secrets
import shutil
import signal
import socket
import subprocess
import tempfile
import time
from pathlib import Path

from engine_defaults import default_engine

KEY_EVENT = (
    'Object(InputEventKey,"resource_local_to_scene":false,"resource_name":"","device":-1,"window_id":0,"alt_pressed":false,'
    '"shift_pressed":false,"ctrl_pressed":false,"meta_pressed":false,"pressed":false,"keycode":0,"physical_keycode":%d,'
    '"key_label":0,"unicode":0,"location":0,"echo":false,"script":null)'
)

PROJECT = """config_version=5

[application]

config/name="Menu Test Game"
config/version="1.2.3"
run/main_scene="res://Main.tscn"

[input]

move_forward={
"deadzone": 0.5,
"events": [%s]
}
jump={
"deadzone": 0.5,
"events": [%s]
}

[panorama]

menus/settings_path="user://menu_test_settings.cfg"

[rendering]

renderer/rendering_method="gl_compatibility"
"""

BUSES = """[gd_resource type="AudioBusLayout" format=3]

[resource]
bus/1/name = &"Music"
bus/1/solo = false
bus/1/mute = false
bus/1/bypass_fx = false
bus/1/volume_db = 0.0
bus/1/send = &"Master"
bus/2/name = &"SFX"
bus/2/solo = false
bus/2/mute = false
bus/2/bypass_fx = false
bus/2/volume_db = 0.0
bus/2/send = &"Master"
"""

MAIN_SCENE = """[gd_scene format=3]

[node name="Menu" type="PanoramaGameMenu"]
play_scene = "res://Play.tscn"
main_menu_scene = "res://Main.tscn"
settings_path = "user://menu_test_settings.cfg"
"""

PLAY_SCENE = """[gd_scene format=3]

[node name="Play" type="Node"]

[node name="Pause" type="PanoramaGameMenu" parent="."]
menu = 1
main_menu_scene = "res://Main.tscn"
settings_path = "user://menu_test_settings.cfg"
"""

MENU_IDS = {
    "main_menu.html": ["play", "settings", "credits", "quit", "continue"],
    "pause_menu.html": ["resume", "settings", "main_menu", "quit"],
    "settings.html": [
        "apply",
        "back",
        "tab-video",
        "tab-audio",
        "tab-controls",
        "tab-gameplay",
        "window_mode",
        "vsync",
        "resolution_scale",
        "max_fps",
        "msaa",
        "brightness",
        "master",
        "music",
        "sfx",
        "voice",
        "language",
        "subtitles",
    ],
    "loading.html": ["bar", "percent", "tip"],
    "credits.html": ["back", "roll"],
}


def find(tree, panel_id):
    if tree.get("id") == panel_id:
        return tree
    for child in tree.get("children", []):
        found = find(child, panel_id)
        if found:
            return found
    return None


def walk(tree):
    yield tree
    for child in tree.get("children", []):
        yield from walk(child)


class Bridge:
    """The editor's end of the MCP game bridge: sends ui_action commands to the running game."""

    def __init__(self, server, token):
        connection, _ = server.accept()
        connection.settimeout(120)
        self.connection = connection
        self.stream = connection.makefile("rw")
        assert json.loads(self.stream.readline()).get("token") == token
        self.stream.write(json.dumps({"authenticated": token}) + "\n")
        self.stream.flush()
        self.checks = 0

    def command(self, arguments):
        self.stream.write(json.dumps({"action": "ui_action", "args": arguments}) + "\n")
        self.stream.flush()
        return json.loads(self.stream.readline())

    def ui(self, action, fail=False, **arguments):
        response = self.command({"action": action, **arguments})
        assert bool(response.get("isError")) == fail, (action, arguments, response)
        self.checks += 1
        if fail:
            return response
        text = next((item["text"] for item in response["content"] if item.get("type") == "text"), "")
        try:
            return json.loads(text)
        except ValueError:
            return text

    def raw(self, command, **arguments):
        """Any other bridge command (trigger_action, engine_api, ...)."""
        self.stream.write(json.dumps({"action": command, "args": arguments}) + "\n")
        self.stream.flush()
        response = json.loads(self.stream.readline())
        self.checks += 1
        return response

    def engine_get(self, target, prop):
        response = self.raw("engine_api", action="get", target=target, property=prop)
        assert not response.get("isError"), response
        return json.loads(response["content"][0]["text"])

    def capture(self, path, width=1920, height=1080):
        response = self.command({"action": "capture", "width": width, "height": height})
        assert not response.get("isError"), response
        image = next(item for item in response["content"] if item["type"] == "image")
        Path(path).write_bytes(base64.b64decode(image["data"]))
        self.checks += 1

    def wait_for_view(self, predicate, timeout=60):
        deadline = time.monotonic() + timeout
        while True:
            response = self.command({"action": "list_views"})
            if not response.get("isError"):
                views = json.loads(response["content"][0]["text"])
                match = [v for v in views if predicate(v)]
                if match:
                    return match[0]
            assert time.monotonic() < deadline, ("no matching view", response)
            time.sleep(0.2)

    def settle(self, seconds=0.35):
        time.sleep(seconds)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument(
        "--engine",
        type=Path,
        default=default_engine(),
        help="Iron Engine binary (default: $IRON_ENGINE, else the newest bin/ build)",
    )
    parser.add_argument(
        "--render", action="store_true", help="also render every menu to a PNG (needs a display or xvfb-run)"
    )
    parser.add_argument("--out", type=Path, help="with --render: directory for the PNGs")
    parser.add_argument(
        "--kit-dir",
        type=Path,
        help="run the menus from this directory (linked as res://ui/menus, which takes precedence over the embedded kit), e.g. modules/panorama/menu_kit",
    )
    args = parser.parse_args()
    engine = args.engine.resolve()
    if args.render:
        assert args.out, "--render needs --out"
        args.out.mkdir(parents=True, exist_ok=True)

    with tempfile.TemporaryDirectory(prefix="iron-panorama-menus-") as directory:
        project = Path(directory)
        (project / "project.iron").write_text(PROJECT % (KEY_EVENT % 87, KEY_EVENT % 32))
        (project / "default_bus_layout.tres").write_text(BUSES)
        (project / "Main.tscn").write_text(MAIN_SCENE)
        (project / "Play.tscn").write_text(PLAY_SCENE)
        if args.kit_dir:
            (project / "ui").mkdir()
            (project / "ui" / "menus").symlink_to(args.kit_dir.resolve(), target_is_directory=True)
        (project / "credits.txt").write_text("## Menu Test Game\n# Programming\nAda Lovelace\n# Art\nGrace Hopper\n")

        # Settings are written to a throwaway user data directory (shared by both runs below).
        environment = dict(
            os.environ, XDG_DATA_HOME=str(project / "userdata"), XDG_CONFIG_HOME=str(project / "userconfig")
        )
        log = tempfile.TemporaryFile(mode="w+")
        try:
            with launch(engine, project, args, environment, log) as bridge:
                run_checks(bridge, project, args)
                checks = bridge.checks
            # A second run: the settings the first one saved are applied when the game starts, before any menu is shown.
            with launch(engine, project, args, environment, log) as bridge:
                run_startup_checks(bridge)
                checks += bridge.checks
            print(f"IRON_PANORAMA_MENUS_PASS: {checks} checks{', rendered to ' + str(args.out) if args.render else ''}")
        except BaseException:
            log.seek(0)
            print(log.read())
            raise


@contextlib.contextmanager
def launch(engine, project, args, environment, log):
    """Starts the game with the MCP bridge and yields the editor's end of it."""
    token = secrets.token_hex(16)
    server = socket.socket()
    server.bind(("127.0.0.1", 0))
    server.listen(1)
    server.settimeout(120)
    command = [
        str(engine),
        "--audio-driver",
        "Dummy",
        "--path",
        str(project),
        "--mcp-bridge-port",
        str(server.getsockname()[1]),
        "--resolution",
        "1280x720",
    ]
    if args.render:
        command += ["--rendering-driver", "opengl3"]
        if not os.environ.get("DISPLAY"):
            if not shutil.which("xvfb-run"):
                raise SystemExit("--render needs a display: set DISPLAY or install xvfb-run")
            command = ["xvfb-run", "-a", "-s", "-screen 0 1920x1080x24"] + command
    else:
        command += ["--headless"]
    # Own process group, so teardown also reaches the engine and Xvfb that an xvfb-run wrapper starts.
    game = subprocess.Popen(
        command,
        env=dict(environment, IRON_ENGINE_MCP_BRIDGE_TOKEN=token),
        stdout=log,
        stderr=subprocess.STDOUT,
        start_new_session=True,
    )
    try:
        yield Bridge(server, token)
    finally:
        server.close()
        stop_process_group(game)


def stop_process_group(process, timeout=30):
    """Terminates the process and every child it started (xvfb-run leaves the engine and Xvfb behind otherwise)."""
    with contextlib.suppress(ProcessLookupError):
        os.killpg(process.pid, signal.SIGTERM)
    try:
        process.wait(timeout=timeout)
    except subprocess.TimeoutExpired:
        pass
    with contextlib.suppress(ProcessLookupError):
        os.killpg(process.pid, signal.SIGKILL)
    process.wait()


def run_startup_checks(bridge):
    bridge.wait_for_view(lambda v: v["layout"].endswith("main_menu.html"))
    # PanoramaServer applied the saved file: the frame cap, and the key binding that was changed.
    max_fps = bridge.engine_get("Engine", "max_fps")
    assert (max_fps.get("value") if isinstance(max_fps, dict) else max_fps) == 60, max_fps
    bridge.ui("simulate_click", panel_id="settings")
    bridge.wait_for_view(lambda v: v["layout"].endswith("settings.html"))
    bridge.settle(0.5)
    bridge.ui("simulate_click", panel_id="tab-controls")
    assert find(bridge.ui("dump_tree"), "bind-jump")["text"] == "K"


def run_checks(bridge, project, args):
    ui = bridge.ui

    def shot(name):
        if args.render:
            bridge.settle(0.5)
            bridge.capture(args.out / f"{name}.png")

    # -- the main menu is the main scene --
    view = bridge.wait_for_view(lambda v: v["layout"].endswith("main_menu.html"))
    assert view["error_count"] == 0, view
    tree = ui("dump_tree")
    for panel_id in MENU_IDS["main_menu.html"]:
        assert find(tree, panel_id), f"main menu has no #{panel_id}"
    assert find(tree, "play")["type"] == "TextButton"
    assert find(tree, "continue")["visible"] is False, "Continue must be hidden without a save game"
    title = find(tree, "title")["text"]
    assert title == "Menu Test Game", title
    assert find(tree, "version")["text"] == "v1.2.3", find(tree, "version")
    bridge.settle()
    shot("main_menu")

    # The keyboard/gamepad focus moves with ui_down; the focused entry is highlighted.
    ui("run_js", source="document.getElementById('settings').focus(); 1")
    bridge.settle(0.3)
    assert find(ui("dump_tree"), "settings").get("focus") is True
    shot("main_menu_focus")

    # With a save game, Continue shows and Play becomes New Game.
    ui(
        "send_event",
        name="menu_state",
        data={"menu": "main", "title": "Menu Test Game", "has_save": True, "can_play": True},
    )
    tree = ui("dump_tree")
    assert find(tree, "continue")["visible"] is True
    assert find(tree, "play")["text"] == "New Game", find(tree, "play")
    shot("main_menu_with_save")
    ui(
        "send_event",
        name="menu_state",
        data={"menu": "main", "title": "Menu Test Game", "has_save": False, "can_play": True},
    )

    # -- Settings opens the settings layout --
    clicked = ui("simulate_click", panel_id="settings")
    assert clicked["clicked"] is True
    view = bridge.wait_for_view(lambda v: v["layout"].endswith("settings.html"))
    assert view["error_count"] == 0, view
    bridge.settle(0.5)
    tree = ui("dump_tree")
    for panel_id in MENU_IDS["settings.html"]:
        assert find(tree, panel_id), f"settings has no #{panel_id}"
    assert find(tree, "page-video")["visible"] is True
    assert find(tree, "page-audio")["visible"] is False
    # The project has Master, Music and SFX buses, but no Voice bus.
    assert find(tree, "music")["enabled"] is True and find(tree, "voice")["enabled"] is False, find(tree, "voice")
    shot("settings_video")
    # A drop-down opens over the page and lists its options.
    assert ui("simulate_click", panel_id="window_mode")["clicked"] is True
    shot("settings_dropdown_open")
    assert ui("simulate_click", panel_id="window_mode")["clicked"] is True
    for tab in ("audio", "controls", "gameplay"):
        assert ui("simulate_click", panel_id=f"tab-{tab}")["clicked"] is True
        tree = ui("dump_tree")
        for other in ("video", "audio", "controls", "gameplay"):
            assert find(tree, f"page-{other}")["visible"] is (other == tab), (tab, other)
        if tab == "controls":
            assert find(tree, "bind-move_forward") and find(tree, "bind-jump"), "the project key bindings are listed"
            assert "W" in find(tree, "bind-move_forward")["text"], find(tree, "bind-move_forward")
        shot(f"settings_{tab}")
    # Rebinding by pressing a key (a synthetic keydown stands in for the keyboard), then Apply applies and saves it.
    assert ui("simulate_click", panel_id="tab-controls")["clicked"] is True
    assert ui("simulate_click", panel_id="bind-jump")["clicked"] is True
    assert "Press" in find(ui("dump_tree"), "bind-jump")["text"]
    ui(
        "run_js",
        source="var ev = new KeyboardEvent('keydown', { key: 'k', code: 'KeyK' }); ev.godotPhysicalKeycode = 75; document.dispatchEvent(ev); 1",
    )
    assert find(ui("dump_tree"), "bind-jump")["text"] == "K *", find(ui("dump_tree"), "bind-jump")
    shot("settings_controls_rebound")
    assert ui("simulate_click", panel_id="tab-video")["clicked"] is True
    ui("run_js", source="document.getElementById('max_fps').value = '60'")
    assert ui("run_js", source="document.getElementById('max_fps').value")["result"] == "60"
    assert ui("simulate_click", panel_id="apply")["clicked"] is True
    bridge.settle()
    assert ui("run_js", source="document.getElementById('max_fps').value")["result"] == "60"
    assert find(ui("dump_tree"), "bind-jump")["text"] == "K", find(
        ui("dump_tree"), "bind-jump"
    )  # the engine's InputMap was rebound
    shot("settings_applied")
    assert ui("simulate_click", panel_id="back")["clicked"] is True
    view = bridge.wait_for_view(lambda v: v["layout"].endswith("main_menu.html"))
    assert view["error_count"] == 0, view

    # -- Credits and back --
    assert ui("simulate_click", panel_id="credits")["clicked"] is True
    bridge.wait_for_view(lambda v: v["layout"].endswith("credits.html"))
    bridge.settle(0.6)
    tree = ui("dump_tree")
    for panel_id in MENU_IDS["credits.html"]:
        assert find(tree, panel_id), f"credits has no #{panel_id}"
    lines = [panel["text"] for panel in walk(find(tree, "roll")) if panel["type"] == "Label"]
    assert "Ada Lovelace" in lines, lines
    shot("credits")
    assert ui("simulate_click", panel_id="back")["clicked"] is True
    bridge.wait_for_view(lambda v: v["layout"].endswith("main_menu.html"))

    # -- the other kit menus, loaded into the same view --
    for name in ("pause_menu.html", "loading.html"):
        loaded = ui("load_layout", path=f"panorama://menu_kit/{name}")
        assert loaded["ok"] is True, loaded
        assert "errors" not in loaded, loaded
        bridge.settle(0.4)
        tree = ui("dump_tree")
        for panel_id in MENU_IDS[name]:
            assert find(tree, panel_id), f"{name} has no #{panel_id}"
        if name == "loading.html":
            ui("send_event", name="menu_loading", data={"progress": 0.62})
            assert find(ui("dump_tree"), "percent")["text"] == "62%"
            assert abs(find(ui("dump_tree"), "bar")["value"] - 0.62) < 0.01
        shot(name.replace(".html", ""))
    # The pause menu's Quit and Main Menu ask first.
    ui("load_layout", path="panorama://menu_kit/pause_menu.html")
    ui("send_event", name="menu_state", data={"menu": "pause", "can_return_to_main": True})
    assert ui("simulate_click", panel_id="quit")["clicked"] is True
    tree = ui("dump_tree")
    assert find(tree, "dialog-confirm") and find(tree, "dialog-cancel"), "Quit must ask for confirmation"
    shot("pause_menu_confirm")
    assert ui("simulate_click", panel_id="dialog-cancel")["clicked"] is True
    assert find(ui("dump_tree"), "dialog-confirm") is None
    assert ui("simulate_click", panel_id="main_menu")["clicked"] is True
    assert find(ui("dump_tree"), "dialog-confirm"), "Main Menu must ask for confirmation"
    assert ui("simulate_click", panel_id="dialog-cancel")["clicked"] is True

    # -- Play loads the play scene; its pause menu starts closed --
    ui("load_layout", path="panorama://menu_kit/main_menu.html")
    assert ui("simulate_click", panel_id="play")["clicked"] is True
    pause = bridge.wait_for_view(lambda v: v["layout"].endswith("pause_menu.html") and "Pause" in v["path"], timeout=60)
    assert pause["error_count"] == 0, pause
    assert find(ui("dump_tree", view=pause["path"]), "resume") is not None
    assert find(ui("dump_tree", view=pause["path"]), "resume")["visible"] is False, (
        "A closed pause menu must report hidden panels"
    )
    # ui_cancel (here sent as a real input action) opens the pause menu, which pauses the game, and closes it again.
    assert bridge.engine_get("SceneTree", "paused") in (False, {"value": False}), bridge.engine_get(
        "SceneTree", "paused"
    )
    for expected in (True, False):
        response = bridge.raw("trigger_action", action_name="ui_cancel", seconds=0.05)
        assert response.get("status") == "triggered_action", response
        deadline = time.monotonic() + 10
        while True:
            paused = bridge.engine_get("SceneTree", "paused")
            paused = paused.get("value") if isinstance(paused, dict) else paused
            if paused is expected:
                break
            assert time.monotonic() < deadline, f"ui_cancel did not {'open' if expected else 'close'} the pause menu"
            time.sleep(0.1)
        if expected:
            assert find(ui("dump_tree", view=pause["path"]), "resume")["visible"] is True
            shot("pause_menu_in_game")


if __name__ == "__main__":
    main()
