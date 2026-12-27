#!/usr/bin/env python3
"""Multi-process Iron networking test: one headless host and three headless clients on localhost.

--suite=session (default) covers spawn replication, [Sync] convergence with interpolation, Rpc.Broadcast/Owner/Host,
(called directly, from Godot's Call()/Callable and as generic methods), ownership transfer, client input through user
commands, typed messages and requests (relayed between clients), client disconnect, host migration (graceful, or with
--host-loss after killing the host), LAN lobby discovery, and network files and server packages that only the host has
(installed by clients before they load in), over ENet, WebSocket or WebRTC (--transport). WebRTC needs a WebRTC
implementation: pass --webrtc-extension with the addons/webrtc_native folder of the webrtc-native GDExtension
(https://github.com/godotengine/webrtc-native).
--suite=webrtc-loopback runs the WebRTC transport in one process (WebSocket signaling plus in-process
WebRTCPeerConnectionLoopback connections), which needs no extension.
--suite=leave-together runs an ENet server and three client transports in one process; two clients close in the same
frame and the server must not log send errors for the peer whose disconnect it has not been told about yet.
--suite=encryption runs ENet over DTLS and WebSocket over TLS in one process: a generated self-signed certificate, clients that pin it or
accept any certificate connect; clients that trust only the system, pin another certificate or speak plain ENet do not.
--suite=dedicated-server starts the project with --dedicated-server and --server-* options, joins it with clients
and drives its console over stdin (status, kick, ban, unban, quit), then runs `iron server --wait` through the CLI.
--suite=compression runs two ENet connections in one process, one with Networking.Compression on and one off, sends the same state-like
  packets over both and checks they arrive intact and that the compressed link used under half the wire bytes (ENet's own counters).
--suite=mount-files runs GodotNetworkWorld.MountFiles in one process: network files that collide with a game file (data and
scene) must never replace it, not even when the host sends the path again with other content.
--suite=mounts has a host that owns a game mount and runs a scene using one of its textures, and three clients: one that has the
game (it is mounted at join and shows the real texture), one that does not (the missing mount is reported, the scene loads with a
placeholder and one warning names the mount) and one whose game refuses to join without it. No mounted file is sent.
--suite=net-tools starts a dedicated server and a client with --net-console and drives the network console of both over stdin:
netsim, netstats, status, addempty, kick and disconnect, checking that the numbers come from the real ENet connection.
--suite=net-profiler runs a client with a fake editor debugger attached: with the Network Profiler enabled, the game
sends per-message-type traffic frames in the format the editor's Network Profiler reads.
--suite=inventory runs a host and an owning ENet client with the gameplay SDK. A spawned holder sends its initial
inventory and subsequent selection, slot, ammo and drop changes in response to reliable owner requests.
The owner fires and reloads a weapon through host RPCs. After handoff, the successor verifies both item IDs,
selection and both magazines, then fires both triggers at a local target and reloads the remaining reserves.
--suite=voice runs voice chat between a host and a client (--transport applies): tones are captured through
AudioEffectCapture, encoded, relayed and decoded, and each side checks the pitch and level it hears, voice through a
networked object, worldspace playback, lip sync (the mouth value and a face blend shape follow the tone) and a host-side mute.
See misc/iron/networking_tests/ for the scripts.
"""

import argparse
import os
import queue
import random
import re
import shutil
import socket
import subprocess
import sys
import tempfile
import threading
import time
from pathlib import Path
from xml.sax.saxutils import escape

from engine_defaults import default_engine
from godot_debugger import FakeEditor

HERE = Path(__file__).resolve().parent
# The engine logs this for every client the encryption suite expects to be refused (wrong certificate, plain peer).
REFUSED_HANDSHAKE = "ERROR: TLS handshake error:"

PROJECT_FILES = (
    "project.iron",
    "NetTest.csproj",
    "Main.tscn",
    "NetTest.cs",
    "NetBall.cs",
    "WebRtcLoopbackTest.cs",
    "LeaveTogetherTest.cs",
    "CompressionTest.cs",
    "EncryptionTest.cs",
    "MountFilesTest.cs",
    "game_data.json",
    "Level.tscn",
    "DedicatedClient.cs",
    "VoiceTest.cs",
    "VoiceTalker.cs",
    "MountNetTest.cs",
    "NetFixtureMount.cs",
    "MountLevel.tscn",
)
ROLES = ("host", "c1", "c2", "c3")
CLIENT_CHECKS = (
    "content",
    "spawn",
    "sync",
    "interpolate",
    "transform",
    "proxy",
    "rpc-broadcast",
    "rpc-godot-call",
    "rpc-generic",
    "request",
)
EXPECTED = {
    "host": ("content-served", "input", "message", "rpc-host", "owner-sync", "client-disconnect", "host-left"),
    "c1": CLIENT_CHECKS
    + ("lan-discovery", "lan-filter", "ownership", "rpc-owner", "became-host", "migrated-session", "rpc-host-after-migration"),
    "c2": CLIENT_CHECKS + ("relayed-message", "ownership-seen", "host-changed", "post-migration"),
    "c3": CLIENT_CHECKS + ("ownership-seen", "client-left"),
}
SINGLE_SUITES = {
    # suite: (role, checks)
    "webrtc-loopback": (
        "webrtc",
        ("unavailable-reported", "connect", "packets", "address", "kick", "client-close", "connect-failed", "rejoin"),
    ),
    "leave-together": ("leave", ("connect", "leave-together", "stayer-notified")),
    "encryption": (
        "encryption",
        (
            "dtls-pinned",
            "dtls-unverified",
            "dtls-other-certificate",
            "dtls-system-trust",
            "dtls-plain-client",
            "wss-pinned",
            "wss-system-trust",
            "expired-generated-renewed",
            "expired-user-refused",
        ),
    ),
    "compression": ("compression", ("compressed-intact", "plain-intact", "smaller-on-the-wire")),
    "mount-files": (
        "mount",
        (
            "baseline",
            "collision-skipped",
            "network-file-mounted",
            "collision-skipped-again",
            "game-scene-unchanged",
            "not-network-content",
            "network-file-updated",
        ),
    ),
}


def free_port():
    """A base port whose offsets 0-3 and 100 are free (ENet/WebSocket listeners and LAN discovery)."""
    for _ in range(200):
        base = random.randint(20000, 60000)
        sockets = []
        try:
            for offset in (0, 1, 2, 3, 100):
                for kind in (socket.SOCK_DGRAM, socket.SOCK_STREAM):
                    s = socket.socket(socket.AF_INET, kind)
                    sockets.append(s)
                    s.bind(("0.0.0.0", base + offset))
            return base
        except OSError:
            continue
        finally:
            for s in sockets:
                s.close()
    raise RuntimeError("no free UDP port range")


class EarlyFailure(Exception):
    pass


class SingleDone(Exception):
    pass


class Process:
    def __init__(self, role, command, env, stdin=False):
        self.role = role
        self.lines = []
        self.events = queue.Queue()
        self.proc = subprocess.Popen(
            command,
            env=env,
            text=True,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            bufsize=1,
            stdin=subprocess.PIPE if stdin else subprocess.DEVNULL,
        )
        threading.Thread(target=self._pump, daemon=True).start()

    def _pump(self):
        for line in self.proc.stdout:
            line = line.rstrip("\n")
            self.lines.append(line)
            self.events.put(line)

    def wait_for(self, needle, deadline):
        while time.monotonic() < deadline:
            if any(needle in line for line in self.lines):
                return True
            if self.proc.poll() is not None and self.events.empty():
                return any(needle in line for line in self.lines)
            time.sleep(0.05)
        return False

    def send(self, line):
        self.proc.stdin.write(line + "\n")
        self.proc.stdin.flush()

    def kill(self):
        if self.proc.poll() is None:
            self.proc.kill()
        self.proc.wait()


VOICE_CHECKS = {
    "vhost": ("spawned-talker", "capture", "hears-client", "mute"),
    "vclient": ("global-voice", "worldspace-playback", "lip-sync", "object-voice"),
}
MOUNT_CHECKS = {
    "mhost": ("scene-mount-required", "host-has-real-texture"),
    "mfull": ("mounted-on-join", "nothing-missing", "real-texture"),
    "mmissing": ("missing-reported", "continued-with-scene", "placeholder-texture", "not-mounted"),
    "mrefuse": ("refused",),
}
DEDICATED_CHECKS = (
    "listening",
    "game-sees-flag",
    "join-with-password",
    "status",
    "wrong-password",
    "invite-code",
    "invite-code-used",
    "kick",
    "ban",
    "banned-name",
    "banned-address",
    "unban",
    "quit",
    "exit-code",
    "cli-server",
)


NET_TOOLS_CHECKS = (
    "listening",
    "client-joined",
    "server-netstats",
    "server-netsim",
    "lag-in-ping",
    "client-netsim",
    "lag-in-client-ping",
    "empty-connections",
    "empty-kick",
    "client-status",
    "client-disconnect",
    "quit",
)


def run_net_tools(engine, project, env, port, deadline, processes):
    """Drive the network console of a dedicated server and of a client started with --net-console."""
    silent = [str(engine), "--headless", "--audio-driver", "Dummy", "--path", str(project)]
    server = Process(
        "server",
        silent
        + ["--dedicated-server", f"--server-port={port}", "--server-name=net-tools", "--", "--role=server"],
        env,
        stdin=True,
    )
    processes.append(server)

    def ok(check):
        server.lines.append(f"NET_OK server {check}")

    def run(process, line, needle):
        """Send a console line and return the output lines that follow, once one contains needle."""
        start = len(process.lines)
        process.send(line)
        while time.monotonic() < deadline:
            if any(needle in text for text in process.lines[start:]):
                time.sleep(0.2)
                return process.lines[start:]
            if process.proc.poll() is not None:
                break
            time.sleep(0.05)
        return None

    def ping_of(lines, name):
        for text in lines or ():
            match = re.search(rf"{name}\s+ConnectionStats\(ping (\d+)ms", text)
            if match:
                return int(match.group(1))
        return None

    if not server.wait_for(f"listening on ENet port {port}", deadline):
        return
    ok("listening")
    alice = Process(
        "alice",
        silent + ["--", "--role=dclient", f"--port={port}", "--name=alice", "--net-console"],
        env,
        stdin=True,
    )
    processes.append(alice)
    if not alice.wait_for("NET_OK alice joined", deadline):
        return
    ok("client-joined")

    out = run(server, "netstats", "this machine")
    text = "\n".join(out or ())
    if (
        re.search(r"Hello\s+in 1 ", text)
        and re.search(r"Welcome\s+in 0 \(0 B\)\s+out 1 ", text)
        and ping_of(out, "alice") is not None
    ):
        ok("server-netstats")
    out = run(server, "netsim lag 150 jitter 20", "Simulating")
    if out and any("lag 150ms, jitter 20ms" in line for line in out):
        ok("server-netsim")
    # The server adds its simulated lag to the ping it reports for every connection.
    ping = ping_of(run(server, "netstats", "this machine"), "alice")
    if ping is not None and ping >= 150:
        ok("lag-in-ping")
    run(server, "netsim off", "Simulating")
    out = run(alice, "netsim lag 200", "Simulating")
    ping = ping_of(run(alice, "netstats", "this machine"), "this machine")
    if out and ping is not None and ping >= 200:
        ok("client-netsim")
        ok("lag-in-client-ping")
    run(alice, "netsim off", "Simulating")

    out = run(server, "addempty 2", "Added 2")
    status = run(server, "status", "Empty-2")
    if out and status and any("Empty-1" in line for line in status):
        ok("empty-connections")
    run(server, "kick Empty-1", "Kicked")
    status = run(server, "status", "alice")
    if status and not any("Empty-1" in line for line in status) and any("Empty-2" in line for line in status):
        ok("empty-kick")
    status = run(alice, "status", "alice")
    if status and any("B/s" in line for line in status):
        ok("client-status")
    alice.send("disconnect")
    if alice.wait_for("NET_LOG alice ended:", deadline):
        try:
            if alice.proc.wait(timeout=max(1, deadline - time.monotonic())) == 0:
                ok("client-disconnect")
        except subprocess.TimeoutExpired:
            pass
    server.send("quit")
    try:
        if server.proc.wait(timeout=max(1, deadline - time.monotonic())) == 0:
            ok("quit")
    except subprocess.TimeoutExpired:
        return
    server.lines.append("NET_DONE server")


NET_PROFILER_CHECKS = (
    "debugger-connected",
    "frames-after-enable",
    "frame-format",
    "handshake-counted",
    "bytes-counted",
    "stops-when-disabled",
)
PROFILER_CHANNEL = "multiplayer:rpc"


def run_net_profiler(engine, project, env, port, deadline, processes):
    """Attach a fake editor debugger to a dedicated server, switch the Network Profiler on and read its frames."""
    editor = FakeEditor(port + 3)
    server = Process(
        "server",
        [str(engine), "--headless", "--audio-driver", "Dummy", "--path", str(project), "--remote-debug", f"tcp://127.0.0.1:{port + 3}"]
        + ["--dedicated-server", f"--server-port={port}", "--server-name=net-profiler", "--", "--role=server"],
        env,
        stdin=True,
    )
    processes.append(server)

    def ok(check):
        server.lines.append(f"NET_OK server {check}")

    def wait(condition):
        while time.monotonic() < deadline and not condition():
            time.sleep(0.05)
        return condition()

    def frames():
        return [data for name, _, data in editor.snapshot() if name == PROFILER_CHANNEL]

    try:
        if not wait(lambda: editor.snapshot()):
            return
        ok("debugger-connected")
        thread = editor.snapshot()[0][1]
        if not server.wait_for(f"listening on ENet port {port}", deadline):
            return
        time.sleep(0.5)
        if frames():
            server.lines.append("NET_FAIL server profiler frames before the profiler was enabled")
        editor.send("profiler:" + PROFILER_CHANNEL, [True], thread)
        time.sleep(0.5)
        alice = Process(
            "alice",
            [str(engine), "--headless", "--audio-driver", "Dummy", "--path", str(project)]
            + ["--", "--role=dclient", f"--port={port}", "--name=alice"],
            env,
        )
        processes.append(alice)
        if not alice.wait_for("NET_OK alice joined", deadline) or not wait(frames):
            return
        ok("frames-after-enable")
        time.sleep(1.0)
        rows = {}
        well_formed = True
        for data in frames():
            if not data or data[0] != len(data) - 1 or data[0] % 6:
                well_formed = False
                continue
            for i in range(1, len(data), 6):
                row_id, path, in_count, in_bytes, out_count, out_bytes = data[i : i + 6]
                total = rows.setdefault(path, [row_id, 0, 0, 0, 0])
                well_formed &= total[0] == row_id and path.startswith("Iron/") and min(in_count, in_bytes, out_count, out_bytes) >= 0
                total[1:] = [total[1] + in_count, total[2] + in_bytes, total[3] + out_count, total[4] + out_bytes]
        if well_formed and rows and len({row[0] for row in rows.values()}) == len(rows):
            ok("frame-format")
        # The server received alice's Hello and sent her one Welcome after the profiler started.
        if rows.get("Iron/Hello", [0, 0])[1] == 1 and rows.get("Iron/Welcome", [0, 0, 0, 0])[3] == 1:
            ok("handshake-counted")
        if rows.get("Iron/Hello", [0, 0, 0])[2] > 0 and rows.get("Iron/Welcome", [0] * 5)[4] > 0:
            ok("bytes-counted")
        editor.send("profiler:" + PROFILER_CHANNEL, [False], thread)
        time.sleep(0.5)
        count = len(frames())
        time.sleep(1.5)
        if len(frames()) == count:
            ok("stops-when-disabled")
        server.send("quit")
        for process in (server, alice):
            process.proc.wait(timeout=max(1, deadline - time.monotonic()))
        server.lines.append("NET_DONE server")
    finally:
        editor.close()


def run_dedicated(engine, project, env, port, deadline, processes):
    """Drive a --dedicated-server process through its console. Results are NET_OK server lines on the server process."""
    silent = [str(engine), "--headless", "--audio-driver", "Dummy"]
    server = Process(
        "server",
        silent
        + [
            "--path",
            str(project),
            "--dedicated-server",
            f"--server-port={port}",
            "--server-name=integration-dedicated",
            "--server-max-players=3",
            "--server-password=sesame",
            "--server-data=mode=ctf",
            "--",
            "--role=server",
        ],
        env,
        stdin=True,
    )
    processes.append(server)

    def ok(check):
        server.lines.append(f"NET_OK server {check}")

    def expect(process, needle, check, start=0):
        while time.monotonic() < deadline:
            if any(needle in line for line in process.lines[start:]):
                ok(check)
                return True
            if process.proc.poll() is not None:
                time.sleep(0.2)
                if any(needle in line for line in process.lines[start:]):
                    ok(check)
                    return True
                return False
            time.sleep(0.05)
        return False

    def client(name, password="sesame", invite=None):
        extra = [f"--invite={invite}"] if invite else []
        c = Process(
            name,
            silent
            + [
                "--path",
                str(project),
                "--",
                "--role=dclient",
                f"--port={port}",
                f"--name={name}",
                f"--password={password}",
            ]
            + extra,
            env,
        )
        processes.append(c)
        return c

    def command(line, needle, check):
        start = len(server.lines)
        server.send(line)
        return expect(server, needle, check, start)

    if not expect(server, f"listening on ENet port {port}", "listening"):
        return
    expect(server, "NET_LOG server dedicated=True", "game-sees-flag")
    alice = client("alice")
    if not expect(alice, "NET_OK alice joined", "join-with-password"):
        return
    command("status", "alice", "status")
    mallory = client("mallory", "wrong")
    expect(mallory, "ended: Wrong password", "wrong-password")
    # A one-use invite code from the console gets a player in without the password, once.
    start = len(server.lines)
    server.send("invite")
    code = None
    while code is None and time.monotonic() < deadline:
        for line in server.lines[start:]:
            if "Invite" in line and "#" in line:
                code = line.rsplit("#", 1)[1].split()[0].rstrip(")")
                break
        time.sleep(0.05)
    if code:
        guest = client("guest", "", code)
        if expect(guest, "NET_OK guest joined", "invite-code"):
            reuse = client("reuse", "", code)
            expect(reuse, "ended: Wrong password", "invite-code-used")
    command("kick alice behave", "Kicked alice", "kick-command")
    expect(alice, "ended: behave", "kick")
    carol = client("carol")
    if not expect(carol, "NET_OK carol joined", "carol-joined"):
        return
    command("ban carol cheating", "Banned carol", "ban-command")
    expect(carol, "ended: cheating", "ban")
    carol2 = client("carol")
    expect(carol2, "ended: Banned: cheating", "banned-name")
    dave = client("dave")
    expect(dave, "ended: Banned: cheating", "banned-address")
    command("unban 127.0.0.1", "Unbanned 127.0.0.1", "unban-address")
    command("unban carol", "Unbanned carol", "unban-name")
    erin = client("erin")
    if not expect(erin, "NET_OK erin joined", "unban"):
        return
    server.send("quit")
    expect(erin, "ended: The host", "quit")
    try:
        server.proc.wait(timeout=max(1, deadline - time.monotonic()))
    except subprocess.TimeoutExpired:
        return
    if server.proc.returncode == 0:
        ok("exit-code")
    server.lines.append("NET_DONE server")

    # The CLI path: `iron server --wait` hosts the same lobby headless and reports when it stops.
    cli = subprocess.run(
        silent
        + [
            "--cli",
            "server",
            "--project",
            str(project),
            "--wait",
            "--quit-after",
            "90",
            "--port",
            str(port + 2),
            "--name",
            "cli-dedicated",
            "--timeout",
            "60",
            "--",
            "--role=server",
        ],
        env=env,
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        timeout=max(30, deadline - time.monotonic()),
    )
    envelope = None
    for line in reversed(cli.stdout.splitlines()):
        if line.startswith("{"):
            try:
                import json

                envelope = json.loads(line)
                break
            except ValueError:
                continue
    if (
        envelope
        and envelope.get("ok")
        and "cli-dedicated: listening on ENet port" in envelope["result"].get("stdout", "")
    ):
        ok("cli-server")
    else:
        server.lines.append("NET_LOG server cli output: " + cli.stdout[-2000:].replace("\n", " | "))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--engine",
        type=Path,
        default=default_engine(),
        help="Iron editor binary (default: $IRON_ENGINE, else the newest bin/ build, else the installed app)",
    )
    parser.add_argument(
        "--packages", type=Path, help="NuGet package cache to use (default: a fresh one in the temp dir)"
    )
    parser.add_argument("--timeout", type=float, default=150.0, help="hard timeout in seconds for the whole run")
    parser.add_argument(
        "--suite",
        choices=("session", "dedicated-server", "net-tools", "net-profiler", "voice", "mounts", "inventory") + tuple(SINGLE_SUITES),
        default="session",
        help="what to run (default: the 4-process session suite)",
    )
    parser.add_argument(
        "--transport",
        choices=("enet", "ws", "webrtc"),
        default="enet",
        help="session suite transport: ENet (default), WebSocket or WebRTC",
    )
    parser.add_argument(
        "--webrtc-extension",
        type=Path,
        help="addons/webrtc_native folder of the webrtc-native extension (needed by --transport webrtc)",
    )
    parser.add_argument(
        "--host-loss",
        action="store_true",
        help="session suite: kill the host process instead of letting it leave: clients must elect c1 on their own",
    )
    parser.add_argument("--keep", action="store_true", help="keep the staged project")
    parser.add_argument("--full-log", action="store_true", help="print every output line of every process")
    args = parser.parse_args()
    if args.suite == "session" and args.transport == "webrtc" and not args.webrtc_extension:
        parser.error("--transport webrtc needs --webrtc-extension (or use --suite webrtc-loopback)")
    engine = Path(args.engine).resolve()
    start = time.monotonic()
    deadline = start + args.timeout

    temp = Path(tempfile.mkdtemp(prefix="iron-networking-"))
    expected = EXPECTED
    processes = []
    failures = []
    timed_out = False
    try:
        project = temp / "project"
        project.mkdir()
        files = PROJECT_FILES
        if args.suite == "inventory":
            files = ("project.iron", "NetTest.csproj", "Main.tscn", "InventoryNetTest.cs", "InventoryHolder.cs")
        for name in files:
            shutil.copy2(HERE / "networking_tests" / name, project / name)
        if args.suite == "inventory":
            scene = project / "Main.tscn"
            scene.write_text(scene.read_text().replace("res://NetTest.cs", "res://InventoryNetTest.cs"))
            csproj = project / "NetTest.csproj"
            csproj.write_text(csproj.read_text().replace("</PropertyGroup>", "<IronGameplay>true</IronGameplay></PropertyGroup>"))
        if args.webrtc_extension:
            shutil.copytree(args.webrtc_extension, project / "addons" / "webrtc_native")
        feed = escape(str(engine.parent / "GodotSharp/Tools/nupkgs"), {'"': "&quot;"})
        (project / "NuGet.Config").write_text(
            f'<configuration><packageSources><clear/><add key="Iron" value="{feed}"/><add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>\n'
        )
        env = dict(os.environ, NUGET_PACKAGES=str(args.packages.resolve() if args.packages else temp / "packages"))
        build = subprocess.run(
            ["dotnet", "build", str(project / "NetTest.csproj"), "--nologo", "-v:q"],
            env=env,
            text=True,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            timeout=max(30, deadline - time.monotonic()),
        )
        if build.returncode:
            print(build.stdout)
            raise SystemExit("NET_TEST_FAIL: building the test project failed")
        imported = subprocess.run(
            [str(engine), "--headless", "--audio-driver", "Dummy", "--editor", "--import", "--path", str(project)],
            env=env,
            text=True,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            timeout=max(30, deadline - time.monotonic()),
        )
        if imported.returncode:
            print(imported.stdout)
            raise SystemExit("NET_TEST_FAIL: importing the test project failed")

        port = free_port()

        def launch(role, name=None, extra=()):
            command = [
                str(engine),
                "--headless",
                "--audio-driver",
                "Dummy",
                "--max-fps",
                "60",
                "--path",
                str(project),
                "--",
                f"--role={role}",
                f"--port={port}",
                f"--transport={args.transport}",
            ] + (["--host-loss"] if args.host_loss and role in ROLES else []) + list(extra)
            process = Process(name or role, command, env)
            processes.append(process)
            return process

        if args.suite == "dedicated-server":
            expected = {"server": DEDICATED_CHECKS}
            run_dedicated(engine, project, env, port, deadline, processes)
            raise SingleDone()

        if args.suite == "net-tools":
            expected = {"server": NET_TOOLS_CHECKS}
            run_net_tools(engine, project, env, port, deadline, processes)
            raise SingleDone()

        if args.suite == "net-profiler":
            expected = {"server": NET_PROFILER_CHECKS}
            run_net_profiler(engine, project, env, port, deadline, processes)
            raise SingleDone()

        if args.suite == "inventory":
            expected = {
                "ihost": ("spawn", "switch", "fire", "reload", "refire", "secondary", "move", "drop", "holster", "handoff"),
                "iclient": (
                    "snapshot", "readonly", "ammo", "fire", "reload", "refire", "secondary", "move", "drop", "holster",
                    "became-host", "restored", "promoted-fire", "promoted-secondary", "promoted-reload", "writable",
                ),
            }
            host = launch("ihost")
            if not host.wait_for("NET_LISTENING", deadline):
                raise EarlyFailure("NET_TEST_FAIL: inventory host did not start listening")
            launch("iclient")
            while time.monotonic() < deadline and any(p.proc.poll() is None for p in processes):
                if any(any(line.startswith("NET_FAIL") for line in p.lines) for p in processes):
                    break
                time.sleep(0.1)
            timed_out = time.monotonic() >= deadline
            raise SingleDone()

        if args.suite == "voice":
            expected = VOICE_CHECKS
            vhost = launch("vhost")
            if not vhost.wait_for("NET_LISTENING", deadline):
                raise EarlyFailure("NET_TEST_FAIL: vhost did not start listening")
            launch("vclient")
            while time.monotonic() < deadline and any(p.proc.poll() is None for p in processes):
                if any(any(line.startswith("NET_FAIL") for line in p.lines) for p in processes):
                    break
                time.sleep(0.1)
            timed_out = time.monotonic() >= deadline
            raise SingleDone()

        if args.suite == "mounts":
            expected = MOUNT_CHECKS
            mhost = launch("mhost", extra=["--mount"])
            if not mhost.wait_for("NET_LISTENING", deadline):
                raise EarlyFailure("NET_TEST_FAIL: mhost did not start listening")
            launch("mfull", extra=["--mount"])
            if not mhost.wait_for("NET_LOG host active mfull", deadline):
                raise EarlyFailure("NET_TEST_FAIL: mfull did not join")
            launch("mmissing")
            if not mhost.wait_for("NET_LOG host active mmissing", deadline):
                raise EarlyFailure("NET_TEST_FAIL: mmissing did not join")
            launch("mrefuse")
            while time.monotonic() < deadline and any(p.proc.poll() is None for p in processes):
                if any(any(line.startswith("NET_FAIL") for line in p.lines) for p in processes):
                    break
                time.sleep(0.1)
            timed_out = time.monotonic() >= deadline
            for p in processes:
                # One warning names the missing mount, however many resources were replaced; a client that has the game gets none.
                warned = sum("Mount 'netfix'" in line and "is not installed" in line and "replaced by placeholders" in line for line in p.lines)
                if warned != (1 if p.role == "mmissing" else 0):
                    failures.append(f"{p.role}: {warned} placeholder warnings for the mount, expected {1 if p.role == 'mmissing' else 0}")
            raise SingleDone()

        if args.suite != "session":
            name, checks = SINGLE_SUITES[args.suite]
            expected = {name: checks}
            launch(args.suite, name)
            while time.monotonic() < deadline and any(p.proc.poll() is None for p in processes):
                if any(any(line.startswith("NET_FAIL") for line in p.lines) for p in processes):
                    break
                time.sleep(0.1)
            timed_out = time.monotonic() >= deadline
            raise SingleDone()

        host = launch("host")
        if not host.wait_for("NET_LISTENING", deadline):
            raise EarlyFailure("NET_TEST_FAIL: host did not start listening")
        # Join one at a time so the join order (and so the migration successor) is c1, c2, c3.
        launch("c1")
        if not host.wait_for("NET_LOG host active c1", deadline):
            raise EarlyFailure("NET_TEST_FAIL: c1 did not join")
        launch("c2")
        if not host.wait_for("NET_LOG host active c2", deadline):
            raise EarlyFailure("NET_TEST_FAIL: c2 did not join")
        launch("c3")

        while time.monotonic() < deadline and any(p.proc.poll() is None for p in processes):
            if any(any(line.startswith("NET_FAIL") for line in p.lines) for p in processes):
                break
            if args.host_loss and host.proc.poll() is None and "NET_KILL_HOST" in host.lines:
                host.kill()
            time.sleep(0.1)
        timed_out = time.monotonic() >= deadline
    except EarlyFailure as failure:
        failures.append(str(failure))
    except SingleDone:
        pass
    finally:
        for p in processes:
            p.kill()

    if timed_out:
        failures.append(f"hard timeout after {args.timeout:.0f}s")
    expected = dict(expected)
    host_loss = args.host_loss and args.suite == "session"
    if host_loss:
        expected["host"] = tuple(check for check in expected["host"] if check != "host-left")
    killed = {"host"} if host_loss else set()
    for p in processes:
        ok = {line.split()[2] for line in p.lines if line.startswith(f"NET_OK {p.role} ")}
        for check in expected.get(p.role, ()):
            if check not in ok:
                failures.append(f"{p.role}: missing {check}")
        if f"NET_DONE {p.role}" not in p.lines and p.role in expected and p.role not in killed:
            failures.append(f"{p.role}: did not finish")
        failures += [line for line in p.lines if line.startswith("NET_FAIL")]
        failures += [
            f"{p.role}: {line}"
            for line in p.lines
            if (line.startswith("ERROR:") or line.startswith("SCRIPT ERROR:"))
            and not (args.suite == "encryption" and line.startswith(REFUSED_HANDSHAKE))
        ]
        if p.proc.returncode not in (0, None) and not timed_out and p.role not in killed:
            failures.append(f"{p.role}: exit code {p.proc.returncode}")
    for p in processes:
        print(f"===== {p.role} =====")
        for line in p.lines:
            if args.full_log or line.startswith("NET_") or "ERROR" in line or "Iron.Networking" in line:
                print(line)
    total = sum(len(checks) for checks in expected.values())
    passed = total - sum(1 for f in failures if ": missing " in f)
    print(f"checks passed: {passed}/{total} in {time.monotonic() - start:.1f}s")
    if args.keep:
        print(f"staged project kept at {temp}")
    else:
        shutil.rmtree(temp, ignore_errors=True)
    if failures:
        for message in failures:
            print("FAIL", message)
        raise SystemExit("NET_TEST_FAIL")
    print("NET_TEST_PASS")


if __name__ == "__main__":
    sys.exit(main())
