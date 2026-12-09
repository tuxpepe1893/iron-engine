"""Functions used to generate source files during build time"""

import os
import shutil
import subprocess

from methods import get_version_info
from platform_methods import copy_release_notices, lipo


def generate_bundle(target, source, env):
    bin_dir = env.Dir("#bin").abspath
    # Binaries are built by platform/macos/SCsub as `#bin/<short_name>.<platform>.<target>...`.
    stem = get_version_info("", True)["short_name"]

    if env.editor_build:
        # Editor bundle.
        prefix = stem + "." + env["platform"] + "." + env["target"]
        if env.dev_build:
            prefix += ".dev"
        if env["precision"] == "double":
            prefix += ".double"

        # Lipo editor executable.
        target_bin = lipo(bin_dir + "/" + prefix, env.extra_suffix + env.module_version_string)

        # Assemble .app bundle and update version info.
        app_dir = env.Dir(
            "#bin/" + (prefix + env.extra_suffix + env.module_version_string).replace(".", "_") + ".app"
        ).abspath
        templ = env.Dir("#misc/dist/macos_tools.app").abspath
        if os.path.exists(app_dir):
            shutil.rmtree(app_dir)

        # Create the .app bundle directory itself from scratch so that the creation
        # date is accurate, but copy the rest of the template over.
        os.mkdir(app_dir)
        shutil.copytree(
            os.path.join(templ, "Contents"),
            os.path.join(app_dir, "Contents"),
            ignore=shutil.ignore_patterns("Info.plist"),
        )

        if not os.path.isdir(app_dir + "/Contents/MacOS"):
            os.mkdir(app_dir + "/Contents/MacOS")
        if target_bin != "":
            # Must match CFBundleExecutable in misc/dist/macos/editor_info_plist.template.
            shutil.copy(target_bin, app_dir + "/Contents/MacOS/Iron Engine")
        if not os.path.isdir(app_dir + "/Contents/Resources"):
            os.makedirs(app_dir + "/Contents/Resources")
        managed_licenses = None
        if "mono" in env.module_version_string:
            shutil.copytree(env.Dir("#bin/GodotSharp").abspath, app_dir + "/Contents/Resources/GodotSharp")
            managed_licenses = app_dir + "/Contents/Resources/GodotSharp/Tools/licenses"
        # Licenses and notices of the engine, its bundled components and the redistributed managed assemblies.
        copy_release_notices(app_dir + "/Contents/Resources", managed_licenses)
        version = get_version_info("", True)
        # The Liquid Glass icon name is only valid when the bundle carries a catalog that holds it
        # (misc/iron/sync_branding.py --rebuild-catalog on a Mac); otherwise the .icns is used.
        liquid_glass_icon = ""
        if os.path.isfile(app_dir + "/Contents/Resources/Assets.car"):
            liquid_glass_icon = "\t<key>CFBundleIconName</key>\n\t<string>IronEngine</string>\n"
        with open(env.Dir("#misc/dist/macos").abspath + "/editor_info_plist.template", "rt", encoding="utf-8") as fin:
            with open(app_dir + "/Contents/Info.plist", "wt", encoding="utf-8", newline="\n") as fout:
                for line in fin:
                    if line.strip() == "$liquid_glass_icon":
                        fout.write(liquid_glass_icon)
                        continue
                    line = line.replace("$version", "{major}.{minor}.{patch}.{status}.{build}".format(**version))
                    line = line.replace("$short_version", "{major}.{minor}.{patch}".format(**version))
                    if version["build"] != "official" and version["build"] != "steam":
                        line = line.replace("org.ironengine.editor", "org.ironengine.editor." + version["build"])
                    fout.write(line)

        # Sign .app bundle.
        if env["bundle_sign_identity"] != "":
            sign_command = [
                "codesign",
                "-s",
                env["bundle_sign_identity"],
                "--deep",
                "--force",
                "--options=runtime",
                "--entitlements",
            ]
            if env.dev_build:
                sign_command += [env.Dir("#misc/dist/macos").abspath + "/editor_debug.entitlements"]
            else:
                sign_command += [env.Dir("#misc/dist/macos").abspath + "/editor.entitlements"]
            sign_command += [app_dir]
            subprocess.run(sign_command)

    else:
        # Template bundle.
        app_prefix = stem + "." + env["platform"]
        rel_prefix = stem + "." + env["platform"] + "." + "template_release"
        dbg_prefix = stem + "." + env["platform"] + "." + "template_debug"
        if env.dev_build:
            app_prefix += ".dev"
            rel_prefix += ".dev"
            dbg_prefix += ".dev"
        if env["precision"] == "double":
            app_prefix += ".double"
            rel_prefix += ".double"
            dbg_prefix += ".double"

        # Lipo template executables.
        rel_target_bin = lipo(bin_dir + "/" + rel_prefix, env.extra_suffix + env.module_version_string)
        dbg_target_bin = lipo(bin_dir + "/" + dbg_prefix, env.extra_suffix + env.module_version_string)

        # Assemble .app bundle.
        app_dir = env.Dir("#bin/macos_template.app").abspath
        templ = env.Dir("#misc/dist/macos_template.app").abspath
        if os.path.exists(app_dir):
            shutil.rmtree(app_dir)
        shutil.copytree(templ, app_dir)
        if not os.path.isdir(app_dir + "/Contents/MacOS"):
            os.mkdir(app_dir + "/Contents/MacOS")
        if rel_target_bin != "":
            shutil.copy(rel_target_bin, app_dir + "/Contents/MacOS/godot_macos_release.universal")
        if dbg_target_bin != "":
            shutil.copy(dbg_target_bin, app_dir + "/Contents/MacOS/godot_macos_debug.universal")

        copy_release_notices(app_dir + "/Contents/Resources")

        # ZIP .app bundle.
        zip_dir = env.Dir(
            "#bin/" + (app_prefix + env.extra_suffix + env.module_version_string).replace(".", "_")
        ).abspath
        shutil.make_archive(zip_dir, "zip", root_dir=bin_dir, base_dir="macos_template.app")
        shutil.rmtree(app_dir)


def make_debug_macos(target, source, env):
    dst = str(target[0])
    if env["macports_clang"] != "no":
        mpprefix = os.environ.get("MACPORTS_PREFIX", "/opt/local")
        mpclangver = env["macports_clang"]
        dsymutil = f"{mpprefix}/libexec/llvm-{mpclangver}/bin/llvm-dsymutil"
    else:
        dsymutil = "dsymutil"
    subprocess.run([dsymutil, dst, "-o", f"{dst}.dSYM"], check=True)
    if "APPLE_LLVM_CROSS" in os.environ or "osxcross" in env:
        subprocess.run(["llvm-strip", dst], check=True)
    else:
        subprocess.run(["strip", "-u", "-r", dst], check=True)
