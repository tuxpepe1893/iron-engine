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


# Output of a binary that cannot run the embedded display cases, and why (main/main.cpp, argument checks).
EMBEDDED_UNSUPPORTED = (
    ("--embedded is only supported on macOS", "this is not a macOS binary"),
    (
        '"--embedded" requires "--remote-debug <uri>", "--wid <window_id>", and "--editor-pid <pid>"',
        "this is an editor binary, which only starts embedded mode for a running editor (it needs --wid and --editor-pid); "
        "run the embedded cases with the game binary of the embedded app layout",
    ),
)


def embedded_unsupported(output):
    """Why the binary cannot run embedded mode here, or None when it got past the argument checks."""
    for marker, reason in EMBEDDED_UNSUPPORTED:
        if marker in output:
            return reason
    return None


def skip_case(report, name, command, reason):
    report["cases"].append({"name": name, "command": command, "status": "skip", "reason": reason})
    print(name, "SKIP:", reason, flush=True)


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
    unsupported = embedded_unsupported(output)
    if unsupported:
        # Not a failure of the engine: the binary cannot start embedded mode in this layout. Say so, do not print False.
        for name in ("embedded-missing-host", "embedded-healthy", "embedded-invalid-loop", "embedded-invalid-scene"):
            skip_case(report, name, command, unsupported)
        return finish(report, work)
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
    return finish(report, work)


def finish(report, work):
    skipped = [case["name"] for case in report["cases"] if case["status"] == "skip"]
    report["status"] = "pass" if all(case["status"] in ("pass", "skip") for case in report["cases"]) else "fail"
    report["skipped"] = skipped
    (work / "report.json").write_text(json.dumps(report, indent=2) + "\n")
    if skipped:
        print(f"{len(skipped)} case(s) skipped, not verified: {', '.join(skipped)}", flush=True)
    return int(report["status"] != "pass")


if __name__ == "__main__":
    raise SystemExit(main())
