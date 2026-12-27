#!/usr/bin/env python3

import os
import os.path
import platform
import shlex
import shutil
import subprocess
import sys
import tempfile
from dataclasses import dataclass

# The one place that decides which target framework C# projects need. It is written to
# SdkPackageVersions.props, from where the SDK (the GODOT0001 check) and the editor's project
# generator and upgrader read it. The Iron CLI project template repeats it in
# modules/iron_cli (IronCLIUtil::dotnet_target_framework), which cannot read the props.
MINIMUM_TARGET_FRAMEWORK = "net11.0"
MINIMUM_TARGET_FRAMEWORK_VERSION = MINIMUM_TARGET_FRAMEWORK.removeprefix("net")


def find_dotnet_cli():
    if os.name == "nt":
        for hint_dir in os.environ["PATH"].split(os.pathsep):
            hint_dir = hint_dir.strip('"')
            hint_path = os.path.join(hint_dir, "dotnet")
            if os.path.isfile(hint_path) and os.access(hint_path, os.X_OK):
                return hint_path
            if os.path.isfile(hint_path + ".exe") and os.access(hint_path + ".exe", os.X_OK):
                return hint_path + ".exe"
    else:
        for hint_dir in os.environ["PATH"].split(os.pathsep):
            hint_dir = hint_dir.strip('"')
            hint_path = os.path.join(hint_dir, "dotnet")
            if os.path.isfile(hint_path) and os.access(hint_path, os.X_OK):
                return hint_path


def find_msbuild_standalone_windows():
    msbuild_tools_path = find_msbuild_tools_path_reg()

    if msbuild_tools_path:
        return os.path.join(msbuild_tools_path, "MSBuild.exe")

    return None


def find_msbuild_tools_path_reg():
    import subprocess

    program_files = os.getenv("PROGRAMFILES(X86)")
    if not program_files:
        program_files = os.getenv("PROGRAMFILES")
    vswhere = os.path.join(program_files, "Microsoft Visual Studio", "Installer", "vswhere.exe")

    vswhere_args = ["-latest", "-products", "*", "-requires", "Microsoft.Component.MSBuild"]

    try:
        lines = subprocess.check_output([vswhere] + vswhere_args).splitlines()

        for line in lines:
            parts = line.decode("utf-8").split(":", 1)

            if len(parts) < 2 or parts[0] != "installationPath":
                continue

            val = parts[1].strip()

            if not val:
                raise ValueError("Value of `installationPath` entry is empty")

            # Since VS2019, the directory is simply named "Current"
            return os.path.join(val, "MSBuild", "Current", "Bin")

        raise ValueError("Cannot find `installationPath` entry")
    except ValueError as e:
        print("Error reading output from vswhere: " + str(e))
    except OSError:
        pass  # Fine, vswhere not found
    except (subprocess.CalledProcessError, OSError):
        pass


@dataclass
class ToolsLocation:
    dotnet_cli: str = ""
    msbuild_standalone: str = ""


def find_any_msbuild_tool():
    # Preference order: dotnet CLI > Standalone MSBuild (Windows). The C# projects target .NET 11, so only the .NET 11
    # SDK's MSBuild (through the dotnet CLI) or a Visual Studio MSBuild that supports it can build them.

    # Find dotnet CLI
    dotnet_cli = find_dotnet_cli()
    if dotnet_cli:
        return ToolsLocation(dotnet_cli=dotnet_cli)

    # Find standalone MSBuild
    if os.name == "nt":
        msbuild_standalone = find_msbuild_standalone_windows()
        if msbuild_standalone:
            return ToolsLocation(msbuild_standalone=msbuild_standalone)

    return None


def run_msbuild(
    tools: ToolsLocation, sln: str, chdir_to: str, msbuild_args: list[str] | None = None, no_documentation=False
):
    # Preference order: dotnet CLI > Standalone MSBuild
    if tools.dotnet_cli:
        args = [tools.dotnet_cli, "msbuild"]
    elif tools.msbuild_standalone:
        args = [tools.msbuild_standalone]
    else:
        raise RuntimeError("Path to MSBuild or dotnet CLI not provided.")

    args += [sln]

    if msbuild_args:
        args += msbuild_args

    if no_documentation:
        # These local SDK-cache packages are not published. NuGet package
        # analysis would otherwise recommend adding repository documentation.
        args += ["/p:GenerateDocumentationFile=false", "/p:DocumentationFile=", "/p:NoPackageAnalysis=true"]

    print("Running MSBuild: ", " ".join(shlex.quote(arg) for arg in args), flush=True)

    msbuild_env = os.environ.copy()

    # Needed when running from Developer Command Prompt for VS
    if "PLATFORM" in msbuild_env:
        del msbuild_env["PLATFORM"]

    # We want to control cwd when running msbuild, because that's where the search for global.json begins.
    return subprocess.call(args, env=msbuild_env, cwd=chdir_to)


def build_godot_api(
    msbuild_tool, module_dir, output_dir, push_nupkgs_local, precision, no_deprecated, werror, no_documentation=False
):
    target_filenames = [
        "GodotSharp.dll",
        "GodotSharp.pdb",
        "GodotSharp.xml",
        "GodotSharpEditor.dll",
        "GodotSharpEditor.pdb",
        "GodotSharpEditor.xml",
        "GodotPlugins.dll",
        "GodotPlugins.pdb",
        "GodotPlugins.runtimeconfig.json",
        "Iron.HotReload.dll",
        "Iron.HotReload.pdb",
        "Iron.Networking.dll",
        "Iron.Networking.pdb",
        "Iron.Networking.xml",
        "Iron.Mounting.dll",
        "Iron.Mounting.pdb",
        "Iron.Mounting.xml",
    ]

    if no_documentation:
        target_filenames = [name for name in target_filenames if not name.endswith(".xml")]

    hot_reload_compiler_filenames = [
        "Iron.HotReload.Compiler.dll",
        "Iron.HotReload.Compiler.pdb",
        "Microsoft.CodeAnalysis.dll",
        "Microsoft.CodeAnalysis.CSharp.dll",
        "System.IO.Hashing.dll",
    ]
    # Roslyn's other dependencies. They are part of the .NET runtime, so they only get copied if a build produced them.
    hot_reload_compiler_optional_filenames = [
        "System.Collections.Immutable.dll",
        "System.Reflection.Metadata.dll",
    ]

    for build_config in ["Debug", "Release"]:
        editor_api_dir = os.path.join(output_dir, "GodotSharp", "Api", build_config)

        targets = [os.path.join(editor_api_dir, filename) for filename in target_filenames]

        args = ["/restore", "/t:Build", "/p:Configuration=" + build_config, "/p:NoWarn=1591"]
        if push_nupkgs_local:
            args += ["/p:ClearNuGetLocalCache=true", "/p:PushNuGetToLocalSource=" + push_nupkgs_local]
        if precision == "double":
            args += ["/p:GodotFloat64=true"]
        if no_deprecated:
            args += ["/p:GodotNoDeprecated=true"]
        if werror:
            args += ["/p:TreatWarningsAsErrors=true"]

        sln = os.path.join(module_dir, "glue/GodotSharp/GodotSharp.sln")
        exit_code = run_msbuild(
            msbuild_tool, sln=sln, chdir_to=module_dir, msbuild_args=args, no_documentation=no_documentation
        )
        if exit_code != 0:
            return exit_code

        # Copy targets

        core_src_dir = os.path.abspath(os.path.join(sln, os.pardir, "GodotSharp", "bin", build_config))
        editor_src_dir = os.path.abspath(os.path.join(sln, os.pardir, "GodotSharpEditor", "bin", build_config))
        plugins_src_dir = os.path.abspath(os.path.join(sln, os.pardir, "GodotPlugins", "bin", build_config, "net11.0"))

        if not os.path.isdir(editor_api_dir):
            assert not os.path.isfile(editor_api_dir)
            os.makedirs(editor_api_dir)

        def copy_target(target_path):
            from shutil import copy

            filename = os.path.basename(target_path)

            src_path = os.path.join(core_src_dir, filename)
            if not os.path.isfile(src_path):
                src_path = os.path.join(editor_src_dir, filename)
            if not os.path.isfile(src_path):
                src_path = os.path.join(plugins_src_dir, filename)

            print(f"Copying assembly to {target_path}...")
            copy(src_path, target_path)

        for scons_target in targets:
            copy_target(scons_target)

        # The in-process hot reload compiler and the Roslyn assemblies it needs are engine-side. They are built when
        # the Iron.HotReload.Compiler project exists and are left out of the NuGet package.
        from shutil import copy

        compiler_src_dir = os.path.abspath(
            os.path.join(sln, os.pardir, "Iron.HotReload.Compiler", "bin", build_config, "net11.0")
        )
        missing_compiler_files = []
        for filename in hot_reload_compiler_filenames + hot_reload_compiler_optional_filenames:
            src_path = os.path.join(compiler_src_dir, filename)
            if not os.path.isfile(src_path):
                src_path = os.path.join(core_src_dir, filename)
            if os.path.isfile(src_path):
                print(f"Copying assembly to {os.path.join(editor_api_dir, filename)}...")
                copy(src_path, os.path.join(editor_api_dir, filename))
            elif filename in hot_reload_compiler_filenames:
                missing_compiler_files.append(filename)

        if missing_compiler_files:
            if build_config == "Release":
                # Not an error: the compiler and Roslyn are engine-side tools for C# hot reload in the editor and in
                # debug runs (Debug), and Release assemblies are what exported games use, which never hot reload.
                print(
                    f"Note: the {build_config} API assemblies do not include the hot reload compiler's dependencies "
                    f"({', '.join(missing_compiler_files)}). Only the Debug assemblies need them; this is not an error."
                )
            else:
                print(
                    f"WARNING: the hot reload compiler assemblies were not found in {compiler_src_dir} "
                    f"({', '.join(missing_compiler_files)}); C# hot reload will not work in the editor."
                )

    return 0


# The Borealis 3D renderer (thirdparty/borealis + drivers/borealis/managed/Iron.Borealis) is loaded at run time from
# <output>/GodotSharp/Borealis: its assemblies, the shader sources (game/core/shaders) and the Slang libraries Borealis
# compiles them with, under the native folder name Borealis looks for (game/bin/<native>).
BOREALIS_NATIVE_FOLDERS = {"linux": "linuxsteamrt64", "windows": "win64", "macos": "osxarm64"}
BOREALIS_SLANG_LIBRARY = {"linux": "libslang.so", "windows": "slang.dll", "macos": "libslang.dylib"}


def borealis_platform(system=None, machine=None):
    """The (OS, install_slang.py platform folder, Borealis native folder) of the host, e.g. ("linux", "linux-x86_64", "linuxsteamrt64")."""
    os_name = {"Linux": "linux", "Windows": "windows", "Darwin": "macos"}.get(system or platform.system())
    arch = {"x86_64": "x86_64", "amd64": "x86_64", "arm64": "aarch64", "aarch64": "aarch64"}.get(
        (machine or platform.machine()).lower()
    )
    if os_name is None or arch is None:
        raise RuntimeError(
            f"Borealis has no Slang release for {system or platform.system()} {machine or platform.machine()}."
        )
    return os_name, f"{os_name}-{arch}", BOREALIS_NATIVE_FOLDERS[os_name]


def check_borealis_slang(repository_dir, platform_folder):
    """Returns the folder with the downloaded Slang libraries, or None after printing how to get them."""
    os_name = platform_folder.split("-")[0]
    slang_dir = os.path.join(repository_dir, "thirdparty", "slang", platform_folder)
    if not os.path.isfile(os.path.join(slang_dir, BOREALIS_SLANG_LIBRARY[os_name])):
        print(
            f"error: the Slang libraries for Borealis are missing: {os.path.join(slang_dir, BOREALIS_SLANG_LIBRARY[os_name])} "
            f"does not exist.\nRun `python3 misc/scripts/install_slang.py` (from the repository root) to download them, "
            f"then build again.",
            file=sys.stderr,
        )
        return None
    return slang_dir


def copy_borealis_runtime(repository_dir, output_dir, build_dir, platform_folder, native_folder):
    """Copies a built Iron.Borealis (its output folder is build_dir), the shader sources and the Slang libraries into
    <output_dir>/GodotSharp/Borealis. Returns False (after printing why) if the Slang libraries are missing."""
    slang_dir = check_borealis_slang(repository_dir, platform_folder)
    if slang_dir is None:
        return False

    target = os.path.join(output_dir, "GodotSharp", "Borealis")
    # The precompiled shaders (*_c beside the sources, see precompile_borealis_shaders) survive the copy: they are only
    # recompiled when a shader, the compiler or Slang changed, which takes minutes.
    kept = stash_borealis_precompiled(target)
    if os.path.isdir(target):
        shutil.rmtree(target)
    os.makedirs(target)

    # Iron.Borealis and the vendored assemblies (the project references copy them next to it).
    copied = []
    for filename in sorted(os.listdir(build_dir)):
        if filename.endswith((".dll", ".pdb")) or filename == "Iron.Borealis.deps.json":
            shutil.copy2(os.path.join(build_dir, filename), os.path.join(target, filename))
            copied.append(filename)
    if "Iron.Borealis.dll" not in copied:
        print(f"error: Iron.Borealis.dll was not found in {build_dir}.", file=sys.stderr)
        return False

    borealis_dir = os.path.join(repository_dir, "thirdparty", "borealis")
    game_dir = os.path.join(target, "game")
    shutil.copytree(os.path.join(borealis_dir, "game", "core", "shaders"), os.path.join(game_dir, "core", "shaders"))
    # Iron's own shaders (iron_vertex_color, iron_sky_panorama): a second content folder, game/iron, which BorealisDevice searches.
    shutil.copytree(
        os.path.join(repository_dir, "drivers", "borealis", "shaders"), os.path.join(game_dir, "iron", "shaders")
    )
    # The licenses that go with the shaders and the vendored code.
    shutil.copy2(os.path.join(borealis_dir, "LICENSE.md"), os.path.join(target, "LICENSE.md"))
    shutil.copytree(
        os.path.join(borealis_dir, "game", "thirdpartylegalnotices"), os.path.join(game_dir, "thirdpartylegalnotices")
    )
    # The Slang libraries (and their licenses), where Borealis looks: game/bin/<native>. Symlinks stay symlinks.
    shutil.copytree(slang_dir, os.path.join(game_dir, "bin", native_folder), symlinks=True)
    restore_borealis_precompiled(kept, game_dir)
    print(f"Copied Borealis ({len(copied)} assemblies, shaders, Slang) to {target}")
    return True


def stash_borealis_precompiled(target):
    """Moves the precompiled shaders (<target>/game/**/*_c) of an earlier build to a temporary folder; returns it (or None)."""
    game_dir = os.path.join(target, "game")
    if not os.path.isdir(game_dir):
        return None
    stash = tempfile.mkdtemp(prefix="iron_borealis_c_")
    for folder, _, files in os.walk(game_dir):
        for name in files:
            if name.endswith("_c"):
                relative = os.path.relpath(os.path.join(folder, name), game_dir)
                os.makedirs(os.path.dirname(os.path.join(stash, relative)), exist_ok=True)
                shutil.move(os.path.join(folder, name), os.path.join(stash, relative))
    return stash


def restore_borealis_precompiled(stash, game_dir):
    """Puts the stashed precompiled shaders back beside the shader sources that still exist."""
    if not stash:
        return
    for folder, _, files in os.walk(stash):
        for name in files:
            relative = os.path.relpath(os.path.join(folder, name), stash)
            if os.path.isfile(os.path.join(game_dir, relative[:-2])):
                shutil.copy2(os.path.join(folder, name), os.path.join(game_dir, relative))
    shutil.rmtree(stash, ignore_errors=True)


def precompile_borealis_shaders(msbuild_tool, repository_dir, output_dir, platform_folder, no_documentation=False):
    """Compiles Borealis' shaders at build time (drivers/borealis/tools/Iron.Borealis.Precompile) into *_c files beside the
    sources in <output_dir>/GodotSharp/Borealis/game. The runtime reads them before it compiles anything, so a fresh user
    folder draws real materials from the first frame (drivers/borealis/README.md, "Shader precompile"). Entries are keyed by
    Slang's version, the compiler and the text of every file read, so a changed shader or Slang makes them stale (the runtime
    then compiles that shader itself, and says so); they do not depend on where the install folder is.

    A failure only costs the first run time, so it is a warning. IRON_BOREALIS_SKIP_PRECOMPILE=1 skips the step (a quick
    developer build). Returns 0."""
    if os.environ.get("IRON_BOREALIS_SKIP_PRECOMPILE") == "1":
        print("warning: IRON_BOREALIS_SKIP_PRECOMPILE=1: Borealis' shaders are not precompiled, a first run compiles them (about 45 s).")
        return 0
    tool_dir = os.path.join(repository_dir, "drivers", "borealis", "tools", "Iron.Borealis.Precompile")
    exit_code = run_msbuild(
        msbuild_tool,
        sln=os.path.join(tool_dir, "Iron.Borealis.Precompile.csproj"),
        chdir_to=repository_dir,
        msbuild_args=["/restore", "/t:Build", "/p:Configuration=Release"],
        no_documentation=no_documentation,
    )
    if exit_code != 0:
        print("warning: the Borealis shader precompile tool did not build; shaders compile at run time.", file=sys.stderr)
        return 0
    dll = os.path.join(tool_dir, "bin", "Release", "net11.0", "Iron.Borealis.Precompile.dll")
    game_dir = os.path.join(output_dir, "GodotSharp", "Borealis", "game")
    slang_dir = os.path.join(game_dir, "bin", BOREALIS_NATIVE_FOLDERS[borealis_platform()[0]])
    scratch = os.path.join(tool_dir, "obj", "scratch")
    dotnet = msbuild_tool.dotnet_cli or "dotnet"
    print("Precompiling Borealis' shaders (minutes when a shader or Slang changed, seconds otherwise)...", flush=True)
    exit_code = subprocess.call([dotnet, dll, game_dir, slang_dir, scratch], cwd=repository_dir)
    if exit_code != 0:
        print(
            "warning: not every Borealis shader precompiled; the others compile at run time (see the output above).",
            file=sys.stderr,
        )
    return 0


def build_borealis(msbuild_tool, module_dir, output_dir, no_documentation=False):
    """Builds drivers/borealis/managed/Iron.Borealis (Release) and installs it into <output_dir>/GodotSharp/Borealis."""
    repository_dir = os.path.abspath(os.path.join(module_dir, os.pardir, os.pardir))
    _, platform_folder, native_folder = borealis_platform()

    project_dir = os.path.join(repository_dir, "drivers", "borealis", "managed", "Iron.Borealis")
    args = ["/restore", "/t:Build", "/p:Configuration=Release"]
    exit_code = run_msbuild(
        msbuild_tool,
        sln=os.path.join(project_dir, "Iron.Borealis.csproj"),
        chdir_to=repository_dir,
        msbuild_args=args,
        no_documentation=no_documentation,
    )
    if exit_code != 0:
        return exit_code

    build_dir = os.path.join(project_dir, "bin", "Release", "net11.0")
    if not copy_borealis_runtime(repository_dir, output_dir, build_dir, platform_folder, native_folder):
        return 1
    return precompile_borealis_shaders(msbuild_tool, repository_dir, output_dir, platform_folder, no_documentation)


def write_file_if_different(path, content):
    if os.path.isfile(path):
        with open(path, "r", encoding="utf-8") as f:
            existing_content = f.read()
        if existing_content == content:
            return
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write(content)


def generate_sdk_package_versions():
    # I can't believe importing files in Python is so convoluted when not
    # following the golden standard for packages/modules.
    import os
    import sys
    from os.path import dirname

    # We want ../../../methods.py.
    script_path = dirname(os.path.abspath(__file__))
    root_path = dirname(dirname(dirname(script_path)))

    sys.path.insert(0, root_path)
    from methods import get_version_info

    version_info = get_version_info("")
    sys.path.remove(root_path)

    version_status = version_info["status"]
    godotsharp_version_str = "{major}.{minor}.{patch}".format(**version_info)
    if version_status != "stable":
        # Pre-releases and development builds.

        # If version was overridden to be e.g. "beta3", we insert a dot between
        # "beta" and "3" to follow SemVer 2.0.
        import re

        match = re.search(r"[\d]+$", version_status)
        if match:
            pos = match.start()
            godotsharp_version_status = f"{version_status[:pos]}.{version_status[pos:]}"
        else:
            # If the version status is not numbered, it must be a development build.
            godotsharp_version_status = version_status

        godotsharp_version_str += f"-{godotsharp_version_status}"

    import version

    # The public Godot SDK uses the same package IDs. Keep its NuGet cache
    # entries distinct from Iron builds even when the upstream API is stable.
    separator = "-" if version_status == "stable" else "."
    godotsharp_version_str += f"{separator}iron.{version.iron_version}"

    version_defines = (
        [
            f"GODOT{version.major}",
            f"GODOT{version.major}_{version.minor}",
            f"GODOT{version.major}_{version.minor}_{version.patch}",
        ]
        + [f"GODOT{v}_OR_GREATER" for v in range(4, version.major + 1)]
        + [f"GODOT{version.major}_{v}_OR_GREATER" for v in range(0, version.minor + 1)]
        + [f"GODOT{version.major}_{version.minor}_{v}_OR_GREATER" for v in range(0, version.patch + 1)]
    )

    props = f"""<Project>
  <PropertyGroup>
    <PackageVersion_GodotSharp>{godotsharp_version_str}</PackageVersion_GodotSharp>
    <PackageVersion_Godot_NET_Sdk>{godotsharp_version_str}</PackageVersion_Godot_NET_Sdk>
    <PackageVersion_Godot_SourceGenerators>{godotsharp_version_str}</PackageVersion_Godot_SourceGenerators>
    <GodotMinimumTargetFramework>{MINIMUM_TARGET_FRAMEWORK}</GodotMinimumTargetFramework>
    <GodotMinimumTargetFrameworkVersion>{MINIMUM_TARGET_FRAMEWORK_VERSION}</GodotMinimumTargetFrameworkVersion>
    <_GodotVersionConstants>{";".join(version_defines)}</_GodotVersionConstants>
  </PropertyGroup>
</Project>
"""

    # We write in ../SdkPackageVersions.props.
    write_file_if_different(os.path.join(dirname(script_path), "SdkPackageVersions.props"), props)

    # Also write the versioned docs URL to a constant for the Source Generators.

    constants = """namespace Godot.SourceGenerators
{{
// TODO: This is currently disabled because of https://github.com/dotnet/roslyn/issues/52904
#pragma warning disable IDE0040 // Add accessibility modifiers.
    partial class Common
    {{
        public const string VersionDocsUrl = "https://docs.godotengine.org/en/{docs_branch}";
    }}
}}
""".format(**version_info)

    generators_dir = os.path.join(
        dirname(script_path),
        "editor",
        "Godot.NET.Sdk",
        "Godot.SourceGenerators",
        "Generated",
    )
    os.makedirs(generators_dir, exist_ok=True)

    write_file_if_different(os.path.join(generators_dir, "Common.Constants.cs"), constants)


def build_all(
    msbuild_tool,
    module_dir,
    output_dir,
    godot_platform,
    dev_debug,
    push_nupkgs_local,
    precision,
    no_deprecated,
    werror,
    no_documentation=False,
):
    # Borealis needs the Slang libraries, which are a download (a fresh worktree has none): say so before the long builds, not after them.
    repository_dir = os.path.abspath(os.path.join(module_dir, os.pardir, os.pardir))
    if check_borealis_slang(repository_dir, borealis_platform()[1]) is None:
        return 1

    # Generate SdkPackageVersions.props and VersionDocsUrl constant
    generate_sdk_package_versions()

    # Godot API
    exit_code = build_godot_api(
        msbuild_tool, module_dir, output_dir, push_nupkgs_local, precision, no_deprecated, werror, no_documentation
    )
    if exit_code != 0:
        return exit_code

    # GodotTools
    sln = os.path.join(module_dir, "editor/GodotTools/GodotTools.sln")
    args = ["/restore", "/t:Build", "/p:Configuration=" + ("Debug" if dev_debug else "Release")] + (
        ["/p:GodotPlatform=" + godot_platform] if godot_platform else []
    )
    if push_nupkgs_local:
        args += ["/p:ClearNuGetLocalCache=true", "/p:PushNuGetToLocalSource=" + push_nupkgs_local]
    if precision == "double":
        args += ["/p:GodotFloat64=true"]
    exit_code = run_msbuild(
        msbuild_tool, sln=sln, chdir_to=module_dir, msbuild_args=args, no_documentation=no_documentation
    )
    if exit_code != 0:
        return exit_code

    # Godot.NET.Sdk
    args = ["/restore", "/t:Build", "/p:Configuration=Release"]
    if push_nupkgs_local:
        args += ["/p:ClearNuGetLocalCache=true", "/p:PushNuGetToLocalSource=" + push_nupkgs_local]
    if precision == "double":
        args += ["/p:GodotFloat64=true"]
    if no_deprecated:
        args += ["/p:GodotNoDeprecated=true"]
    sln = os.path.join(module_dir, "editor/Godot.NET.Sdk/Godot.NET.Sdk.sln")
    exit_code = run_msbuild(
        msbuild_tool, sln=sln, chdir_to=module_dir, msbuild_args=args, no_documentation=no_documentation
    )
    if exit_code != 0:
        return exit_code

    # Borealis, the 3D renderer: <output>/GodotSharp/Borealis
    exit_code = build_borealis(msbuild_tool, module_dir, output_dir, no_documentation)
    if exit_code != 0:
        return exit_code

    # Licences and notices of the third-party assemblies in bin/GodotSharp (fails if one is not accounted for).
    import managed_licenses

    try:
        index = managed_licenses.stage_managed_licenses(
            managed_licenses.default_assets_files(module_dir), os.path.join(output_dir, "GodotSharp")
        )
    except managed_licenses.LicenseError as error:
        print(f"error: {error}", file=sys.stderr)
        return 1
    print(f"Collected the licences of {len(index)} redistributed NuGet packages in bin/GodotSharp/Tools/licenses")

    return 0


def main():
    import argparse

    parser = argparse.ArgumentParser(description="Builds all Iron Engine .NET solutions")
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--godot-output-dir", type=str)
    mode.add_argument(
        "--generate-sdk-metadata-only",
        action="store_true",
        help="Generate package versions and source generator constants for standalone managed tests.",
    )
    parser.add_argument(
        "--dev-debug",
        action="store_true",
        default=False,
        help="Build GodotTools and Godot.NET.Sdk with 'Configuration=Debug'",
    )
    parser.add_argument("--godot-platform", type=str, default="")
    parser.add_argument("--push-nupkgs-local", type=str, default="")
    parser.add_argument(
        "--precision", type=str, default="single", choices=["single", "double"], help="Floating-point precision level"
    )
    parser.add_argument(
        "--no-deprecated",
        action="store_true",
        default=False,
        help="Build GodotSharp without using deprecated features. This is required, if the engine was built with 'deprecated=no'.",
    )
    parser.add_argument("--werror", action="store_true", default=False, help="Treat compiler warnings as errors.")

    parser.add_argument("--no-documentation", action="store_true", help="Do not generate or copy XML API documentation")

    args = parser.parse_args()

    if args.generate_sdk_metadata_only:
        generate_sdk_package_versions()
        return

    this_script_dir = os.path.dirname(os.path.realpath(__file__))
    module_dir = os.path.abspath(os.path.join(this_script_dir, os.pardir))

    output_dir = os.path.abspath(args.godot_output_dir)

    # GodotTools (the editor's C# plugin) copies its output to <repository>/bin/GodotSharp and reads the API
    # assemblies from there, so a different output directory would leave it building against the wrong files.
    repository_dir = os.path.abspath(os.path.join(module_dir, os.pardir, os.pardir))
    expected_output_dir = os.path.join(repository_dir, "bin")
    if os.path.normcase(os.path.realpath(output_dir)) != os.path.normcase(os.path.realpath(expected_output_dir)):
        print(
            f"error: --godot-output-dir is '{output_dir}', but it must be '{expected_output_dir}'.\n"
            "GodotTools hardwires <repository>/bin/GodotSharp, so the assemblies can only be built into the bin "
            "directory of the repository this script belongs to. Copy the finished bin/GodotSharp directory "
            "next to another engine binary if you need it elsewhere.",
            file=sys.stderr,
        )
        sys.exit(1)

    push_nupkgs_local = os.path.abspath(args.push_nupkgs_local) if args.push_nupkgs_local else None

    msbuild_tool = find_any_msbuild_tool()

    if msbuild_tool is None:
        print(
            "error: Unable to find the dotnet CLI or MSBuild. Install the .NET 11 SDK and make sure `dotnet` is on "
            "PATH (the C# projects target net11.0).",
            file=sys.stderr,
        )
        sys.exit(1)

    exit_code = build_all(
        msbuild_tool,
        module_dir,
        output_dir,
        args.godot_platform,
        args.dev_debug,
        push_nupkgs_local,
        args.precision,
        args.no_deprecated,
        args.werror,
        args.no_documentation,
    )
    sys.exit(exit_code)


if __name__ == "__main__":
    main()
