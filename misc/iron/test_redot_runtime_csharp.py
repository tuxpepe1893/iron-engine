#!/usr/bin/env python3
"""C# smoke test for the runtime items reimplemented from Redot (NodePath.Slice, GD.DeepEquals, string caches, ...).

Builds a throwaway C# project (like test_audio_mix.py), runs it headless and asserts that every check line printed by
the probe says OK. Covers:

  * NodePath.Slice (positive, negative and open ended bounds, no double free after the slice is disposed),
  * NodePath / StringName null and empty handling and equality with strings,
  * GD.DeepEquals on nested arrays and dictionaries, and on a typed array,
  * GodotObject.ConnectFlags.NoEditor exists and a connection made with it fires outside the editor,
  * BaseButton.DisabledCursorShape round trip, Curve2D.SmoothAllPoints, Viewport.IsCamera3DOverrideEnabled.

    misc/iron/test_redot_runtime_csharp.py --engine bin/iron.linuxbsd.editor.x86_64.mono

Needs dotnet and the engine's NuGet packages (bin/GodotSharp/Tools/nupkgs); skipped when they are missing.
"""

import argparse
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import test_audio_mix as base  # noqa: E402
from engine_defaults import default_engine  # noqa: E402

PROBE_CS = """using System;
using Godot;

public partial class AudioProbe : Node
{
    static void Check(string name, bool ok) => GD.Print("CHECK " + name + (ok ? " OK" : " FAIL"));

    bool _fired;
    void OnSignal() => _fired = true;

    public override void _Ready()
    {
        try
        {
            var path = new NodePath("A/B/C:x:y");
            using (var s = path.Slice(1))
                Check("slice_1", s.ToString() == "C:x:y" || s.ToString() == "B/C:x:y");
            using (var s = path.Slice(0, 2))
                Check("slice_0_2", s.GetNameCount() + s.GetSubNameCount() == 2);
            using (var s = path.Slice(0, -1))
                Check("slice_negative_end", s.GetNameCount() + s.GetSubNameCount() == path.GetNameCount() + path.GetSubNameCount() - 1);
            for (int i = 0; i < 1000; i++)
            {
                using var s = path.Slice(1);
            }
            Check("slice_repeat_no_crash", path.ToString() == "A/B/C:x:y");

            var empty = new NodePath("");
            Check("nodepath_empty", empty.IsEmpty && empty.ToString() == "");
            Check("nodepath_equals_string", path.Equals("A/B/C:x:y") && !path.Equals("A/B"));
            Check("nodepath_equals_nodepath", path.Equals(new NodePath("A/B/C:x:y")));

            // Conversions must not share instances: disposing one must not invalidate another.
            NodePath conv1 = "Shared/Path";
            NodePath conv2 = "Shared/Path";
            conv1.Dispose();
            Check("nodepath_conversion_not_shared", !ReferenceEquals(conv1, conv2) && conv2.ToString() == "Shared/Path" && conv2.GetNameCount() == 2);
            Check("nodepath_equals_null", !path.Equals(null));

            var name = new StringName("hello");
            StringName sconv1 = "shared_name";
            StringName sconv2 = "shared_name";
            sconv1.Dispose();
            Check("stringname_conversion_not_shared", !ReferenceEquals(sconv1, sconv2) && sconv2.ToString() == "shared_name");
            Check("stringname_equals_null", !name.Equals(null));
            Check("stringname_equals_string", name.Equals("hello") && !name.Equals("world"));
            Check("stringname_same_text_equal", name == new StringName("hello"));
            Check("stringname_empty", new StringName("").IsEmpty && new StringName("").ToString() == "");
            Check("stringname_tostring", name.ToString() == "hello" && name.ToString() == "hello");

            var a = new Godot.Collections.Array { 1, new Godot.Collections.Array { 2, 3 }, new Godot.Collections.Dictionary { { "k", new Godot.Collections.Array { 4 } } } };
            var b = new Godot.Collections.Array { 1, new Godot.Collections.Array { 2, 3 }, new Godot.Collections.Dictionary { { "k", new Godot.Collections.Array { 4 } } } };
            var c = new Godot.Collections.Array { 1, new Godot.Collections.Array { 2, 3 }, new Godot.Collections.Dictionary { { "k", new Godot.Collections.Array { 5 } } } };
            Check("deep_equals_true", GD.DeepEquals(a, b));
            Check("deep_equals_false", !GD.DeepEquals(a, c));
            Check("deep_equals_scalar", GD.DeepEquals(1, 1) && !GD.DeepEquals(1, 2));
            var typed = new Godot.Collections.Array<int> { 1, 2, 3 };
            var typed2 = new Godot.Collections.Array<int> { 1, 2, 3 };
            Check("deep_equals_typed", GD.DeepEquals(typed, typed2));

            var timer = new Timer { OneShot = true, WaitTime = 0.01 };
            AddChild(timer);
            timer.Connect(Timer.SignalName.Timeout, Callable.From(OnSignal), (uint)GodotObject.ConnectFlags.NoEditor);
            timer.Timeout += () => { };
            timer.Start();
            Check("connect_no_editor_flag_value", (int)GodotObject.ConnectFlags.NoEditor == 64);

            var button = new Button();
            button.DisabledCursorShape = Control.CursorShape.Forbidden;
            Check("disabled_cursor_shape", button.DisabledCursorShape == Control.CursorShape.Forbidden);

            var curve = new Curve2D();
            curve.AddPoint(new Vector2(0, 0));
            curve.AddPoint(new Vector2(50, 20));
            curve.AddPoint(new Vector2(100, 0));
            curve.SmoothAllPoints();
            Check("curve_smooth_all_points", curve.GetPointIn(1) != Vector2.Zero || curve.GetPointOut(1) != Vector2.Zero);

            Check("viewport_camera3d_override_binding", !GetViewport().IsCamera3DOverrideEnabled());
            CallDeferred(nameof(Finish));
        }
        catch (Exception e)
        {
            GD.Print("PROBE_ERROR " + e);
            GetTree().Quit(1);
        }
    }

    async void Finish()
    {
        await ToSignal(GetTree().CreateTimer(0.3), SceneTreeTimer.SignalName.Timeout);
        Check("connect_no_editor_fires_outside_editor", _fired);
        GD.Print("PROBE_DONE");
        GetTree().Quit();
    }
}
"""


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--engine", type=Path, default=default_engine(Path("bin/iron.linuxbsd.editor.x86_64.mono")))
    args = parser.parse_args()
    engine = args.engine
    if not engine.exists():
        print(f"engine binary not found: {engine}", file=sys.stderr)
        return 2
    nupkgs = engine.resolve().parent / "GodotSharp" / "Tools" / "nupkgs"
    dotnet = shutil.which("dotnet") or "/usr/share/dotnet/dotnet"
    if not (nupkgs.is_dir() and any(nupkgs.glob("Godot.NET.Sdk.*.nupkg")) and Path(dotnet).exists()):
        print(f"SKIP redot runtime C# test (needs dotnet and the NuGet packages in {nupkgs})")
        return 0
    with tempfile.TemporaryDirectory(prefix="iron_redot_cs_") as tmp:
        project = Path(tmp) / "project"
        project.mkdir()
        code, output = base.write_project(project, nupkgs, Path(tmp) / "nuget-packages", PROBE_CS)
        if not base.record("the C# probe project builds", code == 0, output[-3000:]):
            return 1
        code, output = base.run_probe(engine, project)
        base.record("the probe ran to the end", code == 0 and "PROBE_DONE" in output and "PROBE_ERROR" not in output, f"exit {code}\n{output[-3000:]}")
        for match in re.finditer(r"^CHECK (\S+) (OK|FAIL)", output, re.M):
            base.record(match.group(1), match.group(2) == "OK")
    failed = [n for n, ok in base.results if not ok]
    print(f"{len(base.results) - len(failed)} of {len(base.results)} checks passed")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
