#!/usr/bin/env python3
"""Collect the licence and notice files of the managed assemblies that are redistributed with the editor.

The editor ships third-party assemblies next to its own: the NuGet packages that GodotTools and the hot reload compiler
reference end up in bin/GodotSharp/Tools and bin/GodotSharp/Api/*. Their licences require the notice to travel with them,
so build_assemblies.py runs `stage_managed_licenses` after building and every packaging step copies the result
(bin/GodotSharp/Tools/licenses, see misc/iron/release_notices.py).

For every redistributed package this copies the licence/notice files found in the package from the NuGet cache. A package
that carries no licence text of its own must be listed in `LICENSE_TEXT_FROM_EXPRESSION` with a reason: its text is then
generated from the SPDX licence expression of its nuspec and the bundled canonical text in `licenses/`. Anything else
(a package without notice files and not in that list, a licence expression without a bundled text, a DLL that no known
package, first-party project or .NET runtime component accounts for) fails the build.
"""

import json
import os
import re
import shutil
import sys
import xml.etree.ElementTree as ET

BUNDLED_TEXTS = os.path.join(os.path.dirname(os.path.abspath(__file__)), "licenses")

# SPDX expression -> canonical text file in modules/mono/build_scripts/licenses.
CANONICAL_TEXTS = {"MIT": "MIT.txt", "Apache-2.0": "Apache-2.0.txt"}

# Packages whose nupkg has no licence text file (LICENSE*, LICENCE*, COPYING*), only a licence expression in the nuspec.
# The text is generated from CANONICAL_TEXTS. Adding a package here is a review decision: write why.
LICENSE_TEXT_FROM_EXPRESSION = {
    "Microsoft.CodeAnalysis.Common": "the nupkg has only ThirdPartyNotices.rtf (third-party notices); licence MIT by expression",
    "Microsoft.CodeAnalysis.CSharp": "the nupkg has only ThirdPartyNotices.rtf (third-party notices); licence MIT by expression",
    "System.IO.Hashing": "the nupkg has only THIRD-PARTY-NOTICES.TXT, which quotes the .NET runtime MIT text for its sources",
    "Microsoft.Build.Locator": "the nupkg has no notice file; licence MIT by expression",
    "Microsoft.VisualStudio.SolutionPersistence": "the nupkg has only a NOTICE (third-party notices); licence MIT by expression",
    "NuGet.Frameworks": "the nupkg has no notice file; licence Apache-2.0 by expression",
    "JetBrains.Lifetimes": "the nupkg has only THIRD-PARTY-NOTICES.TXT; licence Apache-2.0 by expression",
    "JetBrains.RdFramework": "the nupkg has only THIRD-PARTY-NOTICES.TXT; licence Apache-2.0 by expression",
    "JetBrains.Rider.PathLocator": "the nupkg has no notice file; licence Apache-2.0 by expression",
}

# Assemblies in bin/GodotSharp that are part of the engine itself.
FIRST_PARTY_PREFIXES = ("Godot", "Iron.")

# Assemblies copied from the .NET runtime or SDK by the build (MIT, dotnet/runtime). The .NET runtime of an exported game
# needs its own THIRD-PARTY-NOTICES.TXT, see THIRD_PARTY_NOTICES.md.
RUNTIME_ASSEMBLIES = {"System.Collections.Immutable.dll", "System.Reflection.Metadata.dll"}

# Root-level package files that are licence or notice files.
_NOTICE_FILE = re.compile(r"^(licen[cs]e|copying|notice|third[-_ ]?party)", re.I)
_TEXT_FILE = re.compile(r"^(licen[cs]e|copying)", re.I)

REDISTRIBUTED_DIRECTORIES = ("Tools", "Api/Debug", "Api/Release")

_NS = re.compile(r"^\{.*?\}")


class LicenseError(RuntimeError):
    pass


def _read_nuspec(package_dir):
    nuspecs = [name for name in os.listdir(package_dir) if name.endswith(".nuspec")]
    if len(nuspecs) != 1:
        raise LicenseError(f"{package_dir}: expected exactly one .nuspec, found {nuspecs}")
    metadata = {}
    for element in ET.parse(os.path.join(package_dir, nuspecs[0])).getroot().iter():
        tag = _NS.sub("", element.tag)
        if tag in ("id", "version", "authors", "copyright", "projectUrl", "license"):
            metadata[tag] = (element.text or "").strip()
            if tag == "license":
                metadata["licenseType"] = element.get("type", "")
    return metadata


def redistributed_packages(assets_files, godot_sharp_dir):
    """Returns {package id: (version, package directory, [assembly names])} of the NuGet packages whose runtime assemblies
    are present in the output directories of bin/GodotSharp."""
    present = set()
    for directory in REDISTRIBUTED_DIRECTORIES:
        path = os.path.join(godot_sharp_dir, *directory.split("/"))
        if os.path.isdir(path):
            present.update(name for name in os.listdir(path) if name.endswith(".dll"))
    found = {}
    for assets_file in assets_files:
        if not os.path.isfile(assets_file):
            continue
        with open(assets_file, encoding="utf-8") as stream:
            assets = json.load(stream)
        folders = list(assets.get("packageFolders", {}))
        for target in assets["targets"].values():
            for name, entry in target.items():
                if entry.get("type") != "package":
                    continue
                dlls = sorted(
                    {os.path.basename(f) for f in entry.get("runtime", {}) if f.lower().endswith(".dll")} & present
                )
                if not dlls:
                    continue
                package_id, version = name.split("/")
                relative = assets["libraries"][name]["path"]
                directory = next((os.path.join(f, relative) for f in folders if os.path.isdir(os.path.join(f, relative))), None)
                if directory is None:
                    raise LicenseError(f"{name} is not in the NuGet cache folders {folders}")
                known = found.setdefault(package_id, (version, directory, []))
                known[2].extend(d for d in dlls if d not in known[2])
    return found, present


def stage_managed_licenses(assets_files, godot_sharp_dir, output_dir=None):
    """Copy the licence files of the redistributed packages into `output_dir` (default bin/GodotSharp/Tools/licenses)
    and write index.json. Returns the index. Raises LicenseError when a package or an assembly is not accounted for."""
    if output_dir is None:
        output_dir = os.path.join(godot_sharp_dir, "Tools", "licenses")
    packages, present = redistributed_packages(assets_files, godot_sharp_dir)
    if not packages:
        raise LicenseError(f"no redistributed NuGet package found for {assets_files}: build GodotTools first")

    owned = {dll for _, _, dlls in packages.values() for dll in dlls}
    unknown = sorted(
        name
        for name in present
        if name not in owned and not name.startswith(FIRST_PARTY_PREFIXES) and name not in RUNTIME_ASSEMBLIES
    )
    if unknown:
        raise LicenseError(
            f"redistributed assemblies without a known package: {', '.join(unknown)}. "
            "Add their package to the project and licence handling in modules/mono/build_scripts/managed_licenses.py."
        )

    if os.path.isdir(output_dir):
        shutil.rmtree(output_dir)
    os.makedirs(output_dir)

    index = []
    for package_id in sorted(packages):
        version, directory, dlls = packages[package_id]
        meta = _read_nuspec(directory)
        files = sorted(
            name for name in os.listdir(directory) if os.path.isfile(os.path.join(directory, name)) and _NOTICE_FILE.match(name)
        )
        # `<license type="file">` names a file inside the package.
        if meta.get("licenseType") == "file" and meta.get("license"):
            if not os.path.isfile(os.path.join(directory, meta["license"])):
                raise LicenseError(f"{package_id} {version}: the nuspec names the licence file {meta['license']}, not in the package")
            if meta["license"] not in files:
                files.append(meta["license"])
        expression = meta.get("license", "") if meta.get("licenseType") == "expression" else ""
        has_text = any(_TEXT_FILE.match(name) for name in files)

        target = os.path.join(output_dir, f"{package_id}-{version}")
        os.makedirs(target)
        for name in files:
            shutil.copy2(os.path.join(directory, name), os.path.join(target, name))

        generated = False
        if not has_text:
            if package_id not in LICENSE_TEXT_FROM_EXPRESSION:
                raise LicenseError(
                    f"{package_id} {version} carries no licence text file (found: {files or 'no notice files'}). "
                    "Check its licence and add it to LICENSE_TEXT_FROM_EXPRESSION in managed_licenses.py with the reason."
                )
            if expression not in CANONICAL_TEXTS:
                raise LicenseError(
                    f"{package_id} {version}: licence expression '{expression}' has no bundled text in {BUNDLED_TEXTS}"
                )
            with open(os.path.join(BUNDLED_TEXTS, CANONICAL_TEXTS[expression]), encoding="utf-8") as stream:
                text = stream.read()
            copyright_line = meta.get("copyright") or f"Copyright {meta.get('authors', '')}"
            project_line = f"Project: {meta['projectUrl']}\n" if meta.get("projectUrl") else ""
            with open(os.path.join(target, "LICENSE.txt"), "w", encoding="utf-8", newline="\n") as stream:
                stream.write(
                    f"{package_id} {version}\n{copyright_line}\nLicense: {expression} (declared in the package's nuspec)\n"
                    f"{project_line}\n{text}"
                )
            generated = True
        elif package_id in LICENSE_TEXT_FROM_EXPRESSION:
            raise LicenseError(f"{package_id} {version} now ships a licence text: remove it from LICENSE_TEXT_FROM_EXPRESSION")

        index.append(
            {
                "package": package_id,
                "version": version,
                "license": meta.get("license", ""),
                "copyright": meta.get("copyright", ""),
                "authors": meta.get("authors", ""),
                "project": meta.get("projectUrl", ""),
                "assemblies": dlls,
                "files": files + (["LICENSE.txt"] if generated else []),
            }
        )

    with open(os.path.join(output_dir, "index.json"), "w", encoding="utf-8", newline="\n") as stream:
        json.dump(index, stream, indent=2)
        stream.write("\n")
    return index


def default_assets_files(module_dir):
    return [
        os.path.join(module_dir, "editor", "GodotTools", "GodotTools", "obj", "project.assets.json"),
        os.path.join(module_dir, "editor", "GodotTools", "GodotTools.OpenVisualStudio", "obj", "project.assets.json"),
        os.path.join(module_dir, "glue", "GodotSharp", "Iron.HotReload.Compiler", "obj", "project.assets.json"),
    ]


if __name__ == "__main__":
    module = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    root = os.path.dirname(os.path.dirname(module))
    try:
        result = stage_managed_licenses(default_assets_files(module), os.path.join(root, "bin", "GodotSharp"))
    except LicenseError as error:
        print(f"error: {error}", file=sys.stderr)
        sys.exit(1)
    for entry in result:
        print(f"{entry['package']} {entry['version']} ({entry['license']}): {', '.join(entry['files'])}")
