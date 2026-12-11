#!/usr/bin/env python3

"""Downloads the pinned Slang release and installs the runtime libraries Borealis loads.

Borealis (thirdparty/borealis, the 3D renderer) compiles its Slang shaders at run time through the native Slang
compiler, which is not committed. This script downloads the pinned release archive for a platform, verifies its
SHA-256, and extracts only what Borealis.Slang loads (libslang plus the compiler, glslang, GLSL module and runtime
libraries it pulls in) and the licence texts into thirdparty/slang/<platform>/. The 150 MB libslang-llvm is not
extracted: Borealis only targets SPIR-V and never loads it. thirdparty/slang/ is ignored by git.

Usage:
    python3 misc/scripts/install_slang.py                       # the host platform
    python3 misc/scripts/install_slang.py --platform macos-aarch64
    python3 misc/scripts/install_slang.py --all                 # every platform below
    python3 misc/scripts/install_slang.py --archive FILE        # a local copy of the archive (still verified)
"""

import argparse
import fnmatch
import hashlib
import os
import platform
import shutil
import stat
import sys
import tarfile
import tempfile
import urllib.request
import zipfile
from pathlib import PurePosixPath

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "../../"))

from misc.utility.color import Ansi, color_print

# Check for the latest version: https://github.com/shader-slang/slang/releases/latest
# Borealis is built against this one (the s&box pin, "2026.14"): do not bump it without testing the renderer.
SLANG_VERSION = "2026.14.1"
SLANG_URL = f"https://github.com/shader-slang/slang/releases/download/v{SLANG_VERSION}/"

# Platform -> (archive name, SHA-256 of the archive). The folder Borealis looks in is
# game/bin/{linuxsteamrt64,win64,osxarm64}; build_assemblies.py copies thirdparty/slang/<platform>/ there.
ARCHIVES = {
    "linux-x86_64": (
        f"slang-{SLANG_VERSION}-linux-x86_64.tar.gz",
        "21f2d7847385a770e569fb61b1507a7794d742d97850bce0432bff0032ca005f",
    ),
    "linux-aarch64": (
        f"slang-{SLANG_VERSION}-linux-aarch64.tar.gz",
        "438325c6529ba658f571614d9d551cdff09e730836d29c26c290afc8ed996985",
    ),
    "windows-x86_64": (
        f"slang-{SLANG_VERSION}-windows-x86_64.zip",
        "5ed0a59d650a0af0aca45d5db4e083b3d8fb5cea05748747dd95dfbe9c580658",
    ),
    "windows-aarch64": (
        f"slang-{SLANG_VERSION}-windows-aarch64.zip",
        "5067047bb35ae5675b06a3467d0b302d9816727450a803cb3770660bef684f37",
    ),
    "macos-aarch64": (
        f"slang-{SLANG_VERSION}-macos-aarch64.zip",
        "2976c3a9a6f4d77b5734d00b5d841d1ff087d9965d9006b9b4d73edd0062cb7d",
    ),
    "macos-x86_64": (
        f"slang-{SLANG_VERSION}-macos-x86_64.zip",
        "a3da109bfb732ab3f09beb6999f9831d9be440fa9a1843006b7ea56498f545d6",
    ),
}

# The runtime libraries Borealis.Slang loads (SlangApi.Load: libslang, which forwards to the compiler, whose GLSL and
# glslang modules and runtime sit beside it), by the OS part of the platform name: (folder in the archive, patterns).
LIBRARIES = {
    "linux": (
        "lib",
        [
            "libslang.so",
            "libslang-compiler.so*",
            "libslang-glslang-*.so",
            "libslang-glsl-module-*.so",
            "libslang-rt.so*",
        ],
    ),
    "macos": (
        "lib",
        [
            "libslang.dylib",
            "libslang-compiler*.dylib",
            "libslang-glslang-*.dylib",
            "libslang-glsl-module-*.dylib",
            "libslang-rt*.dylib",
        ],
    ),
    "windows": (
        "bin",
        ["slang.dll", "slang-compiler.dll", "slang-glslang.dll", "slang-glsl-module.dll", "slang-rt.dll"],
    ),
}

ROOT = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "../.."))
INSTALL_ROOT = os.path.join(ROOT, "thirdparty", "slang")
MARKER = ".installed"


def host_platform():
    system = {"Linux": "linux", "Windows": "windows", "Darwin": "macos"}.get(platform.system())
    machine = {"x86_64": "x86_64", "amd64": "x86_64", "arm64": "aarch64", "aarch64": "aarch64"}.get(
        platform.machine().lower()
    )
    if system is None or machine is None:
        raise SystemExit(f"No Slang {SLANG_VERSION} release for {platform.system()} {platform.machine()}.")
    return f"{system}-{machine}"


def sha256_of(path):
    digest = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            digest.update(block)
    return digest.hexdigest()


def download(url, destination):
    print(f"Downloading {url} ...")
    with urllib.request.urlopen(url) as response, open(destination, "wb") as out:
        shutil.copyfileobj(response, out)


class Entry:
    """One archive member: its path inside the archive, its kind, and a way to read it."""

    def __init__(self, name, link_target, reader):
        self.name = name  # normalised, relative, forward slashes
        self.link_target = link_target  # None, or the symlink's target as written
        self.reader = reader  # () -> bytes, only for regular files


def safe_name(name):
    path = PurePosixPath(name.replace("\\", "/"))
    if path.is_absolute() or ".." in path.parts:
        raise SystemExit(f"Refusing archive member with an unsafe path: {name}")
    return str(path)


def entries_of(archive_path):
    """Yields an Entry for each file and symlink of the archive (directories are skipped)."""
    if archive_path.endswith((".tar.gz", ".tgz")):
        tar = tarfile.open(archive_path, "r:gz")
        for member in tar.getmembers():
            if member.isdir():
                continue
            name = safe_name(member.name)
            if member.issym():
                yield Entry(name, member.linkname, None)
            elif member.isfile():
                yield Entry(name, None, lambda m=member: tar.extractfile(m).read())
    else:
        zf = zipfile.ZipFile(archive_path)
        for info in zf.infolist():
            if info.is_dir():
                continue
            name = safe_name(info.filename)
            mode = info.external_attr >> 16
            if stat.S_ISLNK(mode):
                yield Entry(name, zf.read(info).decode(), None)
            else:
                yield Entry(name, None, lambda i=info: zf.read(i))


def select(entries, os_name):
    """The (archive name, output name) pairs to install."""
    folder, patterns = LIBRARIES[os_name]
    selected = []
    for entry in entries:
        path = PurePosixPath(entry.name)
        top = path.parts[0] if len(path.parts) > 1 else ""
        if top == folder and len(path.parts) == 2 and any(fnmatch.fnmatchcase(path.name, p) for p in patterns):
            selected.append((entry, path.name))
        elif entry.name == "LICENSE" or (top == "LICENSES" and len(path.parts) == 2):
            selected.append((entry, entry.name))
    return selected


def install(platform_name, archive=None):
    name, expected = ARCHIVES[platform_name]
    os_name = platform_name.split("-")[0]
    destination = os.path.join(INSTALL_ROOT, platform_name)
    marker_text = f"{SLANG_VERSION} {expected}\n"

    marker_path = os.path.join(destination, MARKER)
    if archive is None and os.path.isfile(marker_path):
        with open(marker_path) as f:
            if f.read() == marker_text:
                print(f"Slang {SLANG_VERSION} is already installed in {destination}.")
                return destination

    with tempfile.TemporaryDirectory(prefix="slang-", ignore_cleanup_errors=True) as scratch:
        if archive is None:
            archive = os.path.join(scratch, name)
            download(SLANG_URL + name, archive)
        actual = sha256_of(archive)
        if actual != expected:
            raise SystemExit(f"SHA-256 mismatch for {archive}:\n  expected {expected}\n  got      {actual}")
        print(f"SHA-256 verified ({expected[:16]}...).")

        selected = select(list(entries_of(archive)), os_name)
        names = {out for _, out in selected}
        library_names = [out for _, out in selected if "/" not in out and out != "LICENSE"]
        if not any(n.startswith(("libslang.", "slang.")) for n in library_names):
            raise SystemExit(f"{name} has no Slang library to install; is the archive layout different?")

        if os.path.isdir(destination):
            print(f"Removing existing Slang installation in {destination} ...")
            shutil.rmtree(destination)
        os.makedirs(destination)
        for entry, out in sorted(selected, key=lambda s: s[1]):
            target = os.path.join(destination, *out.split("/"))
            os.makedirs(os.path.dirname(target), exist_ok=True)
            if entry.link_target is not None:
                # A symlink inside the same folder (libslang.so -> libslang-compiler.so.<version>). Keep it as a
                # symlink where the host allows, else copy what it points to.
                link_to = PurePosixPath(entry.link_target)
                if link_to.name not in names or len(link_to.parts) != 1:
                    raise SystemExit(f"Unexpected symlink {entry.name} -> {entry.link_target}")
                try:
                    os.symlink(link_to.name, target)
                except (OSError, NotImplementedError):
                    shutil.copyfile(os.path.join(destination, link_to.name), target)
                continue
            with open(target, "wb") as f:
                f.write(entry.reader())
            if os_name != "windows" and not out.startswith("LICENSE"):
                os.chmod(target, 0o755)

        with open(marker_path, "w") as f:
            f.write(marker_text)
    print(f"Installed {len(selected)} files to {destination}.")
    return destination


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("--platform", choices=sorted(ARCHIVES), help="default: the host platform")
    parser.add_argument("--all", action="store_true", help="install every platform")
    parser.add_argument("--archive", help="use this local archive instead of downloading (for one platform)")
    args = parser.parse_args()

    if args.all and args.archive:
        parser.error("--archive needs a single platform")
    platforms = sorted(ARCHIVES) if args.all else [args.platform or host_platform()]
    for platform_name in platforms:
        print(f"Slang {SLANG_VERSION} for {platform_name}")
        install(platform_name, args.archive)

    color_print(f'{Ansi.GREEN}Slang {SLANG_VERSION} was installed to "{os.path.relpath(INSTALL_ROOT, ROOT)}".')
    color_print(f"{Ansi.GREEN}Apache-2.0 WITH LLVM-exception; the licence texts are installed beside the libraries.")


if __name__ == "__main__":
    main()
