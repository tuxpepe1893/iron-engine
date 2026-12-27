#!/usr/bin/env python3
"""Exercise host AI provider settings in a headless Iron editor."""

import argparse
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path
from xml.sax.saxutils import escape

from engine_defaults import default_engine

ROOT = Path(__file__).resolve().parents[2]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, default=default_engine())
    parser.add_argument("--installed", action="store_true")
    args = parser.parse_args()
    engine = args.engine.resolve()
    with tempfile.TemporaryDirectory(prefix="agent-settings-smoke-") as directory:
        root = Path(directory).resolve()
        project = root / "project"
        plugin = project / "addons/agent-settings-smoke"
        plugin.mkdir(parents=True)
        shutil.copy2(ROOT / "misc/iron/tests/AgentSettingsSmoke.cs", plugin)
        (plugin / "plugin.cfg").write_text(
            '[plugin]\nname="Agent settings smoke"\ndescription=""\nauthor=""\nversion="1"\nscript="AgentSettingsSmoke.cs"\n'
        )
        (project / "project.iron").write_text(
            'config_version=5\n[application]\nconfig/name="Agent settings smoke"\n[dotnet]\nproject/assembly_name="AgentSettingsSmoke"\n[editor_plugins]\nenabled=PackedStringArray("res://addons/agent-settings-smoke/plugin.cfg")\n'
        )
        (project / "AgentSettingsSmoke.csproj").write_text(
            '<Project Sdk="Godot.NET.Sdk/4.8.0-iron.0.2.0"><PropertyGroup><TargetFramework>net11.0</TargetFramework><EnableDynamicLoading>true</EnableDynamicLoading></PropertyGroup></Project>\n'
        )
        feed = escape(str(engine.parent / "GodotSharp/Tools/nupkgs"), {'"': "&quot;"})
        (project / "NuGet.Config").write_text(
            f'<configuration><packageSources><clear/><add key="Iron" value="{feed}"/><add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>\n'
        )
        env = {**os.environ, "IRON_ENGINE_AI_HOME": str(root / "ai-settings"), "NUGET_PACKAGES": str(root / "packages")}
        build = subprocess.run(
            ["dotnet", "build", str(project / "AgentSettingsSmoke.csproj")],
            env=env,
            text=True,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
        )
        if build.returncode:
            raise RuntimeError(f"dotnet build exited with {build.returncode}:\n{build.stdout}")

        if args.installed:
            env["IRON_AGENT_SETTINGS_INSTALLED"] = "1"
        else:
            fake = root / "fake-agent"
            fake.write_text(
                f"#!{sys.executable}\n"
                + """import sys, json, os
args=sys.argv[1:]
if args == ["app-server"] and os.path.exists(os.path.join(os.environ["IRON_ENGINE_AI_HOME"], "fail-models")):
 print(json.dumps({"id":1,"error":{"message":"model service unavailable"}}),flush=True)
 raise SystemExit(2)
if args in (["login", "status"], ["status"], ["--version"]):
 print("host agent ready")
elif args in (["login", "--device-auth"], ["login"], ["logout"]):
 print("account operation complete")
elif args == ["app-server"]:
 for line in sys.stdin:
  r=json.loads(line)
  if r["method"]=="initialize": print(json.dumps({"id":1,"result":{}}),flush=True)
  elif r["method"]=="model/list":
   more=r["params"].get("cursor") is None
   print(json.dumps({"id":2,"result":{"data":[{"model":"codex-first" if more else "codex-second","displayName":"Codex First" if more else "Codex Second","supportedReasoningEfforts":[{"reasoningEffort":"low"},{"reasoningEffort":"high"}]}],"nextCursor":"page2" if more else None}}),flush=True)
elif args == ["models"]:
 print("agy-first\\tAgy First\\nagy-second\\tAgy Second")
elif args == ["--list-models"]:
 print("Available models\\n\\ncursor-first - Cursor First")
 for i in range(220): print(f"cursor-extra-{i} - Extra Cursor Model {i}")
 print("cursor-second - Cursor Second")
else:
 raise SystemExit(2)
"""
            )
            fake.chmod(0o755)
            env.update(
                IRON_ENGINE_CODEX_CLI=str(fake), IRON_ENGINE_AGY_CLI=str(fake), IRON_ENGINE_CURSOR_AGENT=str(fake)
            )

        imported = subprocess.run(
            [str(engine), "--headless", "--editor", "--import", "--path", str(project)],
            env=env,
            text=True,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            timeout=60,
        )
        if imported.returncode:
            raise RuntimeError(f"editor --import exited with {imported.returncode}:\n{imported.stdout}")
        result = subprocess.run(
            [str(engine), "--headless", "--editor", "--max-fps", "60", "--path", str(project)],
            env=env,
            text=True,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            timeout=60,
        )
        print(result.stdout)
        if result.returncode or "AGENT_SETTINGS_PASS:" not in result.stdout or "ERROR:" in result.stdout:
            raise RuntimeError(f"Host AI provider settings smoke failed (editor exited with {result.returncode})")


if __name__ == "__main__":
    main()
