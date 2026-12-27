#!/usr/bin/env python3
import argparse
import json
import os
import shutil
import signal
import subprocess
import sys
import tempfile
from pathlib import Path
from xml.sax.saxutils import escape

from engine_defaults import default_engine

ROOT = Path(__file__).resolve().parents[2]


def describe_status(returncode):
    if returncode < 0:
        try:
            return f"killed by {signal.Signals(-returncode).name} ({returncode})"
        except ValueError:
            return f"killed by signal {-returncode}"
    return f"exit code {returncode}"


def dotnet_build(project, stage, env):
    """Builds the temporary project; the failing stage, its status and its full output are reported."""
    build = subprocess.run(
        ["dotnet", "build", str(project / "IronAIContextSmoke.csproj")],
        env=env,
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
    )
    if build.returncode or "0 Error(s)" not in build.stdout:
        print(build.stdout, flush=True)
        raise RuntimeError(f"AI context smoke: dotnet build ({stage}) failed: {describe_status(build.returncode)}")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--engine", type=Path, default=default_engine())
    parser.add_argument("--live", action="store_true")
    parser.add_argument("--model", help="Model for the isolated provider settings")
    parser.add_argument("--provider", choices=("codex", "agy", "cursor"), default="codex")
    args = parser.parse_args()
    engine = args.engine.resolve()
    with tempfile.TemporaryDirectory(prefix="iron-ai-context-") as temporary:
        root = Path(temporary).resolve()
        print(f"AI_SMOKE_TEMP: {root}", flush=True)
        project = root / "project"
        plugin = project / "addons/ai-smoke"
        plugin.mkdir(parents=True)
        outside = root / "outside"
        outside.mkdir()
        external_request = outside / "position-request.txt"
        external_request.write_text(
            "Set ONLY target 0 position to Vector3(1, 2, 3). Return precisely that one property change.\n"
        )
        (project / "linked").symlink_to(outside, target_is_directory=True)
        shutil.copy2(ROOT / "misc/iron/tests/IronAIContextSmoke.cs", plugin)
        (plugin / "plugin.cfg").write_text(
            '[plugin]\nname="AI smoke"\ndescription=""\nauthor=""\nversion="1"\nscript="IronAIContextSmoke.cs"\n'
        )
        (project / "project.iron").write_text(
            'config_version=5\n[application]\nconfig/name="AI context smoke"\n[dotnet]\nproject/assembly_name="IronAIContextSmoke"\n[editor_plugins]\nenabled=PackedStringArray("res://addons/ai-smoke/plugin.cfg")\n[rendering]\nrenderer/rendering_method="gl_compatibility"\n'
        )
        (project / "ExistingNode.cs").write_text(
            'using Godot;\npublic partial class ExistingNode : MeshInstance3D\n{\n    public string State => "before";\n}\n'
        )
        (project / "fixture.tscn").write_text(
            '[gd_scene load_steps=3 format=3]\n[ext_resource type="Script" path="res://ExistingNode.cs" id="Script"]\n[sub_resource type="CapsuleMesh" id="Mesh"]\n[node name="AIContextFixture" type="MeshInstance3D"]\nscript = ExtResource("Script")\nmesh = SubResource("Mesh")\n[node name="Scriptless" type="Node3D" parent="."]\n'
        )
        (project / "IronAIContextSmoke.csproj").write_text(
            '<Project Sdk="Godot.NET.Sdk/4.8.0-iron.0.2.0"><PropertyGroup><TargetFramework>net11.0</TargetFramework><EnableDynamicLoading>true</EnableDynamicLoading></PropertyGroup></Project>\n'
        )
        feed = escape(str(engine.parent / "GodotSharp/Tools/nupkgs"), {'"': "&quot;"})
        (project / "NuGet.Config").write_text(
            f'<configuration><packageSources><clear/><add key="Iron" value="{feed}"/><add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>\n'
        )
        binary = engine
        env = dict(os.environ)
        # Godot.* packages are restored from this engine's own feed under a fixed version. A shared
        # global package folder would hand back (or be rewritten by) the packages of another engine build
        # or a concurrent run, so each run restores into its own folder.
        env["NUGET_PACKAGES"] = str(root / "nuget-packages")
        dotnet_build(project, "before the engine runs", env)
        settings_home = root / "ai-settings"
        settings_home.mkdir()
        settings = {"active_provider": args.provider}
        if args.model:
            settings[args.provider] = {"model": args.model}
        (settings_home / "providers.json").write_text(json.dumps(settings))
        env["IRON_ENGINE_AI_HOME"] = str(settings_home)
        if args.live:
            env["IRON_AI_LIVE"] = "1"
            env["IRON_AI_EXTERNAL_FILE"] = str(external_request)
        else:
            bundle = root / "app"
            bundle.mkdir()
            binary = bundle / "iron-engine"
            shutil.copy2(engine, binary)
            (bundle / "_sc_").touch()
            (bundle / "GodotSharp").symlink_to(engine.parent / "GodotSharp", target_is_directory=True)
            launcher = root / "fake-codex"
            launcher.write_text(
                f"#!{sys.executable}\nPROVIDER={args.provider!r}\n"
                + """import sys,json,time
from pathlib import Path
args=sys.argv[1:]
assert Path('fixture.tscn').is_file(), 'provider working directory is not the project'
if PROVIDER=='codex':
 assert args[0]=='exec'
 assert args[args.index('--sandbox')+1]=='read-only'
 assert '--ephemeral' in args
 prompt=args[-1]
elif PROVIDER=='agy':
 assert args[args.index('--mode')+1]=='plan'
 assert '--sandbox' in args and '--add-dir' in args
 assert '--disable-slash-commands' not in args
 print_arg=next(arg for arg in args if arg.startswith('--print='))
 prompt=print_arg.split('=',1)[1]
else:
 assert '--print' in args and args[args.index('--mode')+1]=='ask'
 assert args[args.index('--sandbox')+1]=='enabled' and '--workspace' in args
 assert '--trust' in args
 prompt=args[-1]
request=prompt.split('USER REQUEST:\\n')[-1]
if request=='SLOW': time.sleep(60)
if request=='NONZERO':
 print('fixture provider failure',file=sys.stderr)
 raise SystemExit(7)
if request=='MALFORMED':
 print('{invalid')
 raise SystemExit(0)
if request.startswith('ASSET'):
 result={'summary':'Icon','assets':[{'name':'ai_test_icon.svg','content':'<svg xmlns="http://www.w3.org/2000/svg" width="32" height="32"><circle cx="16" cy="16" r="12" fill="blue"/></svg>'}]}
 if request=='ASSET_TRAVERSAL': result['assets'][0]['name']='../bad.svg'
else:
 context=json.loads(prompt.split('CONTEXT:\\n')[1].split('\\nUSER REQUEST:')[0])
 existing_after='using Godot;\\npublic partial class ExistingNode : MeshInstance3D\\n{\\n    public string State => "after";\\n}\\n'
 generated='using Godot;\\npublic partial class GeneratedNode : Node3D\\n{\\n    public int Value => 42;\\n}\\n'
 if request in ('EDIT_SCRIPT','SCRIPT_CREATE_ATTACHED','SCRIPT_TOOL','SCRIPT_BAD_ACTION','SCRIPT_BAD_PATH_EDIT'):
  assert context[0]['script']['path']=='res://ExistingNode.cs'
  assert 'State =>' in context[0]['script']['source']
  entry={'target':0,'action':'edit','content':existing_after}
  if request=='SCRIPT_CREATE_ATTACHED': entry.update(action='create',path='res://Other.cs')
  if request=='SCRIPT_TOOL': entry['content']='using Godot;\\n[Tool] public partial class Bad : Node3D {}\\n'
  if request=='SCRIPT_BAD_ACTION': entry['action']='remove'
  if request=='SCRIPT_BAD_PATH_EDIT': entry['path']='res://Other.cs'
  result={'summary':'Script edit','changes':[],'scripts':[entry]}
 elif request.startswith('SCRIPT_') or request=='ADD_SCRIPT':
  assert context[0]['script']['attached']==False
  entry={'target':0,'action':'create','path':'res://GeneratedNode.cs','content':generated}
  if request=='SCRIPT_TRAVERSAL': entry['path']='res://../Bad.cs'
  if request=='SCRIPT_SYMLINK': entry['path']='res://linked/Bad.cs'
  if request=='SCRIPT_EDIT_EMPTY': entry['action']='edit'
  if request=='SCRIPT_EXISTING': entry['path']='res://ExistingNode.cs'
  result={'summary':'Script create','changes':[],'scripts':[entry,entry] if request=='SCRIPT_DUPLICATE' else [entry]}
 else:
  assert context[0]['class']=='MeshInstance3D'
  assert any(o['class']=='CapsuleMesh' for o in context)
  change={'target':0,'property':'position','value':'Vector3(1, 2, 3)'}
  if request=='INVALID_PROPERTY': change['property']='nonexistent'
  if request=='WRONG_TYPE': change['value']='"not a vector"'
  if request=='OBJECT_VALUE': change['value']='Object(Node3D,)'
  if request=='TRAILING': change['value']='Vector3(1, 2, 3) invalid'
  if request=='TRAVERSAL': change['target']=100000
  result={'summary':'Move node','changes':[change,change] if request=='DUPLICATE' else [change]}
if request=='LONG_UTF8': result['summary']='Unicode: '+('é漢'*50000)
encoded=json.dumps(result,ensure_ascii=False)
if PROVIDER=='codex': Path(args[args.index('--output-last-message')+1]).write_text(encoded)
else:
 data=encoded.encode('utf-8')
 if request=='LONG_UTF8':
  split=data.index('é'.encode('utf-8'))+1
  sys.stdout.buffer.write(data[:split]);sys.stdout.buffer.flush();time.sleep(0.1)
  sys.stdout.buffer.write(data[split:]);sys.stdout.buffer.flush()
 else: print(encoded)
"""
            )
            launcher.chmod(0o755)
            env[
                {"codex": "IRON_ENGINE_CODEX_CLI", "agy": "IRON_ENGINE_AGY_CLI", "cursor": "IRON_ENGINE_CURSOR_AGENT"}[
                    args.provider
                ]
            ] = str(launcher)

        def run_engine(arguments, timeout, name):
            log = root / (name + ".log")
            with log.open("w") as output:
                try:
                    result = subprocess.run(
                        [str(binary), *arguments],
                        env=env,
                        text=True,
                        stdout=output,
                        stderr=subprocess.STDOUT,
                        timeout=timeout,
                    )
                except subprocess.TimeoutExpired:
                    print(log.read_text(), flush=True)
                    raise
            result.stdout = log.read_text()
            return result

        imported = run_engine(["--headless", "--editor", "--import", "--path", str(project)], 180, "import")
        if imported.returncode:
            print(imported.stdout, flush=True)
            raise RuntimeError(f"AI context smoke: --import failed: {describe_status(imported.returncode)}")
        result = run_engine(
            ["--headless", "--editor", "--max-fps", "60", "--path", str(project), "fixture.tscn"],
            1250 if args.live else 90,
            "test",
        )
        print(result.stdout)
        if (
            result.returncode
            or "IRON_AI_CONTEXT_PASS:" not in result.stdout
            or "Unicode parsing error" in result.stdout
        ):
            raise RuntimeError(f"AI context smoke: editor run failed: {describe_status(result.returncode)}")
        # CSharpLanguage::finalize reports wrappers still holding a native object at shutdown (#241, #260).
        if "Leaked unsafe reference" in result.stdout:
            raise RuntimeError("AI context smoke: C# wrappers were still alive at shutdown (Leaked unsafe reference)")
        if not args.live:
            dotnet_build(project, "after the engine ran", env)


if __name__ == "__main__":
    main()
