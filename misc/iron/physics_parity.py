#!/usr/bin/env python3
"""Digest of the engine source a physics build or stability run was made from."""

import hashlib
import subprocess
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


def source_digest(root=ROOT):
    # Physics behavior also depends on core math, server glue, build rules, and
    # scene fixtures outside the adapter folders. Hash the complete repository
    # input set, including safe untracked work, rather than selecting directories
    # or source suffixes. Git's ignore rules keep compiled output out of the proof.
    names = (
        subprocess
        .check_output(["git", "ls-files", "--cached", "--others", "--exclude-standard", "-z"], cwd=root)
        .decode()
        .split("\0")
    )
    checksum = hashlib.sha256()
    for name in sorted(set(names) - {""}):
        path = root / name
        checksum.update(name.encode())
        checksum.update(b"\0")
        if path.is_symlink():
            checksum.update(b"symlink\0" + str(path.readlink()).encode())
        elif path.is_file():
            with path.open("rb") as stream:
                for block in iter(lambda: stream.read(1024 * 1024), b""):
                    checksum.update(block)
        else:
            checksum.update(b"missing\0")
        checksum.update(b"\0")
    return checksum.hexdigest()

