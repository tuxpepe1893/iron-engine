#!/usr/bin/env python3

import glob
import os
import re
import subprocess
import sys

if len(sys.argv) < 2:
    print("Invalid usage of dotnet_format.py, it should be called with a path to one or multiple files.")
    sys.exit(1)

# Create dummy generated files, if needed.
for path in [
    "modules/mono/SdkPackageVersions.props",
]:
    if os.path.exists(path):
        continue
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write("<Project />")

# Avoid importing GeneratedIncludes.props.
os.environ["GodotSkipGenerated"] = "true"

# Match all the input files to their respective C# project.
projects = {
    path: [f for f in sys.argv[1:] if os.path.commonpath([f, path]) == path]
    for path in [os.path.dirname(f) for f in glob.glob("**/*.csproj", recursive=True)]
}


def needs_engine_sdk(project_file, seen=None):
    """True if the project, or a project it references, builds with the Godot.NET.Sdk package.

    That package restores from the local feed of a built engine (bin/GodotSharp/Tools/nupkgs), which a plain
    checkout does not have, so dotnet format cannot load such projects.
    """
    seen = set() if seen is None else seen
    project_file = os.path.normpath(project_file)
    if project_file in seen or not os.path.exists(project_file):
        return False
    seen.add(project_file)
    with open(project_file, encoding="utf-8-sig") as f:
        text = f.read()
    if 'Sdk="Godot.NET.Sdk/' in text:
        return True
    references = re.findall(r'<ProjectReference\s+Include="([^"]+\.csproj)"', text)
    return any(
        needs_engine_sdk(os.path.join(os.path.dirname(project_file), reference.replace("\\", "/")), seen)
        for reference in references
    )


# Run dotnet format on all projects with more than 0 modified files.
for path, files in projects.items():
    if files and not any(needs_engine_sdk(project_file) for project_file in glob.glob(os.path.join(path, "*.csproj"))):
        try:
            result = subprocess.run(["dotnet", "format", path, "--include", *files], check=False)
        except FileNotFoundError:
            print(
                "Couldn't find \"dotnet\" executable. Install the .NET SDK and ensure it's in your PATH. "
                "Alternatively, if using prek, pass `--skip dotnet-format` to skip this hook."
            )
            sys.exit(1)
        if result.returncode:
            sys.exit(result.returncode)
