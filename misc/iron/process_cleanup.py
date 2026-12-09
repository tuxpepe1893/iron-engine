"""Kill the engine processes a test started, so a failing test does not leave games running (MCP games and `iron game`
outlive their controller by design in some modes)."""

import os
import signal
import subprocess


def kill_processes_for(*paths):
    """SIGKILL every process whose command line mentions one of `paths` (temporary project directories). Returns the pids."""
    killed = []
    for path in paths:
        if not path or len(str(path)) < 8:  # never match something as short as "/" or "/tmp"
            continue
        try:
            found = subprocess.run(["pgrep", "-f", "--", str(path)], capture_output=True, text=True).stdout.split()
        except OSError:
            return killed
        for text in found:
            pid = int(text)
            if pid == os.getpid():
                continue
            try:
                os.kill(pid, signal.SIGKILL)
                killed.append(pid)
            except OSError:
                pass
    return killed


def kill_pids(pids):
    for pid in pids:
        try:
            os.kill(int(pid), signal.SIGKILL)
        except (OSError, ValueError):
            pass
