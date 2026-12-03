#!/usr/bin/env python3
"""Check macOS startup failures and successful application exit codes."""

import argparse
import hashlib
import json
import os
import socket
import subprocess
import threading
from pathlib import Path


def reference(path):
    return {"path": str(path), "sha256": hashlib.sha256(path.read_bytes()).hexdigest()}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--engine",
        type=Path,
        default=Path(os.environ.get("IRON_ENGINE", "/Applications/Iron Engine.app/Contents/MacOS/iron-engine")),
    )
    parser.add_argument("--report-dir", type=Path, required=True)
    args = parser.parse_args()
    engine = args.engine.resolve(strict=True)
    work = args.report_dir.resolve()
    work.mkdir(parents=True, exist_ok=False)
    project = work / "project"
    project.mkdir()
    (project / "project.iron").write_text(
        'config_version=5\n[application]\nconfig/name="StartupProbe"\nrun/main_scene="res://Main.tscn"\n'
    )
    (project / "Main.tscn").write_text('[gd_scene format=3]\n[node name="Main" type="Node"]\n')
    report = {"schema": 1, "kind": "macos-startup", "engine": reference(engine), "cases": []}
    for label, extra, failure in (
        ("healthy", [], False),
        ("invalid-loop", ["--main-loop", "IronMissingMainLoop"], True),
        ("invalid-scene", ["res://missing.tscn"], True),
    ):
        command = [
            str(engine),
            "--headless",
            "--audio-driver",
            "Dummy",
            "--path",
            str(project),
            "--quit-after",
            "2",
            *extra,
        ]
        log = work / (label + ".log")
        with log.open("w") as output:
            result = subprocess.run(command, env=os.environ, stdout=output, stderr=subprocess.STDOUT, timeout=90)
        output = log.read_text()
        marker = (
            "MainLoop type doesn't exist: IronMissingMainLoop"
            if label == "invalid-loop"
            else "Failed loading scene: res://missing.tscn"
        )
        passed = (
            result.returncode > 0 and marker in output if failure else result.returncode == 0 and "ERROR:" not in output
        )
        report["cases"].append({
            "name": label,
            "command": command,
            "exit_code": result.returncode,
            "log": reference(log),
            "status": "pass" if passed else "fail",
        })
        print(label, result.returncode, passed, flush=True)
    embedded = [
        str(engine),
        "--embedded",
        "--display-driver",
        "embedded",
        "--rendering-method",
        "gl_compatibility",
        "--rendering-driver",
        "opengl3",
        "--background",
        "--audio-driver",
        "Dummy",
        "--path",
        str(project),
        "--quit-after",
        "2",
    ]
    command = [*embedded, "--disable-crash-handler"]
    log = work / "embedded-missing-host.log"
    with log.open("w") as output:
        result = subprocess.run(command, stdout=output, stderr=subprocess.STDOUT, timeout=60)
    output = log.read_text()
    passed = (
        result.returncode > 0
        and "Embedded display requires an active debugger connection" in output
        and "falling back to" not in output
    )
    report["cases"].append({
        "name": "embedded-missing-host",
        "command": command,
        "exit_code": result.returncode,
        "log": reference(log),
        "status": "pass" if passed else "fail",
    })
    print("embedded-missing-host", result.returncode, passed, flush=True)
    # Receive the real embedded display protocol over a loopback debugger transport.
    # This exercises embedded initialization/exit without opening a desktop window.
    for label, extra in (
        ("healthy", []),
        ("invalid-loop", ["--main-loop", "IronMissingMainLoop"]),
        ("invalid-scene", ["res://missing.tscn"]),
    ):
        received = bytearray()
        transport_errors = []
        with socket.socket() as listener:
            listener.bind(("127.0.0.1", 0))
            listener.listen(1)
            listener.settimeout(60)

            def receive():
                try:
                    with listener.accept()[0] as peer:
                        peer.settimeout(60)
                        while data := peer.recv(65536):
                            received.extend(data)
                except OSError as error:
                    transport_errors.append(str(error))

            thread = threading.Thread(target=receive, daemon=True)
            thread.start()
            command = [*embedded, "--remote-debug", f"tcp://127.0.0.1:{listener.getsockname()[1]}", *extra]
            log = work / ("embedded-" + label + ".log")
            with log.open("w") as output:
                result = subprocess.run(command, stdout=output, stderr=subprocess.STDOUT, timeout=60)
            thread.join(timeout=5)
        output = log.read_text()
        protocol = work / ("embedded-" + label + ".protocol")
        protocol.write_bytes(received)
        context_sent = b"game_view:set_context_id" in received
        marker = (
            "MainLoop type doesn't exist: IronMissingMainLoop"
            if label == "invalid-loop"
            else "Failed loading scene: res://missing.tscn"
        )
        expected = (
            (result.returncode == 0 and "ERROR:" not in output)
            if label == "healthy"
            else (result.returncode > 0 and (marker in output or marker.encode() in received))
        )
        passed = expected and context_sent and not thread.is_alive() and not transport_errors
        report["cases"].append({
            "name": "embedded-" + label,
            "command": command,
            "exit_code": result.returncode,
            "log": reference(log),
            "protocol": reference(protocol),
            "context_sent": context_sent,
            "transport_errors": transport_errors,
            "status": "pass" if passed else "fail",
        })
        print("embedded-" + label, result.returncode, passed, flush=True)
    report["status"] = "pass" if all(case["status"] == "pass" for case in report["cases"]) else "fail"
    (work / "report.json").write_text(json.dumps(report, indent=2) + "\n")
    return int(report["status"] != "pass")


if __name__ == "__main__":
    raise SystemExit(main())
