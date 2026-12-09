#!/usr/bin/env python3
"""Plays audio through the engine's mixer and checks the samples.

A throwaway C# project generates a 440 Hz sine as an AudioStreamWav in code (16 bit mono, amplitude 0.5, looping),
plays it on buses that end in a bus with an AudioEffectCapture (the capture sees the mixed output of the bus chain
Sub -> Cap -> Master before Master's own processing), reads the captured frames for fixed times and prints their RMS
per channel. This script runs it headless with `--audio-driver Dummy` (the Dummy driver is a real mixer: its thread
calls AudioServer.audio_server_process every 4096 frames in real time) and asserts:

  * nothing playing -> the capture is silent, but frames are being mixed,
  * an AudioStreamPlayer at 0 dB -> RMS 0.5 / sqrt(2) on both channels, -6 dB -> half of that, -80 dB -> silence,
  * stop() -> silence,
  * a fresh AudioEffectStereoEnhance with a delay on a silent bus -> exactly zero output (zeroed delay buffer),
  * AudioStreamPlayer2D left of the AudioListener2D -> louder on the left channel, right of it -> louder on the
    right, on the listener -> equal levels.

    misc/iron/test_audio_mix.py --engine bin/iron.linuxbsd.editor.x86_64.mono
    misc/iron/test_audio_mix.py --engine ... --self-check

`--self-check` proves the level checks can fail: it generates the sine with amplitude 0.25 instead of 0.5 and requires
exactly the three absolute level checks (player_0db, player_minus6db, player_back_to_0db) to fail while the silence,
panning and mirror checks still pass. It exits 0 when the test detects the wrong level.

Needs dotnet and the engine's NuGet packages (bin/GodotSharp/Tools/nupkgs); skipped when they are missing. The
project gets a NuGet.Config with the local feed and NUGET_PACKAGES points to a private folder (no stale 4.8.0-rc cache).
"""

import argparse
import math
import os
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path
from xml.sax.saxutils import quoteattr

sys.path.insert(0, str(Path(__file__).resolve().parent))
from engine_defaults import default_engine  # noqa: E402

PROBE_CS = """using System;
using System.Globalization;
using System.Threading.Tasks;
using Godot;

public partial class AudioProbe : Node
{
    const int MixRate = 44100;
    const float Amplitude = 0.5f;

    AudioEffectCapture _capture;
    AudioStreamWav _stream;
    int _sub;

    public override void _Ready()
    {
        _ = Run();
    }

    AudioStreamWav MakeSine()
    {
        // One second of 440 Hz (exactly 440 periods), 16 bit mono, looping.
        var data = new byte[MixRate * 2];
        for (int i = 0; i < MixRate; i++)
        {
            short s = (short)Math.Round(Amplitude * 32767.0 * Math.Sin(2.0 * Math.PI * 440.0 * i / MixRate));
            data[i * 2] = (byte)(s & 0xff);
            data[i * 2 + 1] = (byte)((s >> 8) & 0xff);
        }
        return new AudioStreamWav
        {
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = MixRate,
            Stereo = false,
            Data = data,
            LoopMode = AudioStreamWav.LoopModeEnum.Forward,
            LoopBegin = 0,
            LoopEnd = MixRate,
        };
    }

    async Task Wait(double seconds)
    {
        ulong end = Time.GetTicksMsec() + (ulong)(seconds * 1000.0);
        while (Time.GetTicksMsec() < end)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }

    // Discards what was captured so far, then reads the capture for `seconds` and prints the RMS per channel.
    async Task Measure(string name, double seconds)
    {
        _capture.ClearBuffer();
        double sumL = 0, sumR = 0;
        long frames = 0;
        ulong end = Time.GetTicksMsec() + (ulong)(seconds * 1000.0);
        while (Time.GetTicksMsec() < end)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            int available = _capture.GetFramesAvailable();
            if (available <= 0)
            {
                continue;
            }
            foreach (Vector2 f in _capture.GetBuffer(available))
            {
                sumL += f.X * f.X;
                sumR += f.Y * f.Y;
            }
            frames += available;
        }
        double l = frames > 0 ? Math.Sqrt(sumL / frames) : 0;
        double r = frames > 0 ? Math.Sqrt(sumR / frames) : 0;
        GD.Print(string.Format(CultureInfo.InvariantCulture, "RMS {0} left={1:F5} right={2:F5} frames={3}", name, l, r, frames));
    }

    AudioStreamPlayer2D MakeSource2D(string name, float x)
    {
        var player = new AudioStreamPlayer2D { Name = name, Stream = _stream, Bus = "Sub", Position = new Vector2(x, 0) };
        AddChild(player);
        return player;
    }

    async Task Run()
    {
        try
        {
            GD.Print("MIX_RATE " + AudioServer.GetMixRate().ToString(CultureInfo.InvariantCulture));
            _stream = MakeSine();

            // Sub -> Cap (AudioEffectCapture) -> Master. A bus applies its volume after its effects, so the capture
            // sits on the bus after the one whose volume is changed.
            AudioServer.AddBus();
            AudioServer.SetBusName(1, "Cap");
            _capture = new AudioEffectCapture { BufferLength = 2.0f };
            AudioServer.AddBusEffect(1, _capture);
            AudioServer.AddBus();
            AudioServer.SetBusName(2, "Sub");
            AudioServer.SetBusSend(2, "Cap");
            _sub = 2;

            GetViewport().AudioListenerEnable2D = true;
            var listener = new AudioListener2D();
            AddChild(listener);
            listener.MakeCurrent();

            await Wait(0.5);

            await Measure("idle", 0.4);

            // A new stereo enhance instance must start with a zeroed delay buffer: silence in, silence out. The right
            // channel is delayed by TimePullout, so that part of its output comes straight from the buffer.
            AudioServer.AddBusEffect(_sub, new AudioEffectStereoEnhance { TimePulloutMs = 40.0f }, 0);
            await Measure("stereo_enhance_idle", 0.5);
            AudioServer.RemoveBusEffect(_sub, 0);
            await Wait(0.3);

            var player = new AudioStreamPlayer { Stream = _stream, Bus = "Sub" };
            AddChild(player);
            player.Play();
            await Wait(0.4);
            await Measure("player_0db", 0.6);

            AudioServer.SetBusVolumeDb(_sub, -6.0206f);
            await Wait(0.4);
            await Measure("player_minus6db", 0.6);

            AudioServer.SetBusVolumeDb(_sub, -80.0f);
            await Wait(0.4);
            await Measure("player_minus80db", 0.6);

            AudioServer.SetBusVolumeDb(_sub, 0.0f);
            await Wait(0.4);
            await Measure("player_back_to_0db", 0.6);

            player.Stop();
            await Wait(0.5);
            await Measure("player_stopped", 0.6);

            var left = MakeSource2D("Left", -300);
            left.Play();
            await Wait(0.4);
            await Measure("2d_left_of_listener", 0.6);
            left.Stop();
            await Wait(0.5);
            await Measure("2d_left_stopped", 0.4);

            var right = MakeSource2D("Right", 300);
            right.Play();
            await Wait(0.4);
            await Measure("2d_right_of_listener", 0.6);
            right.Stop();
            await Wait(0.5);

            var center = MakeSource2D("Center", 0);
            center.Play();
            await Wait(0.4);
            await Measure("2d_on_listener", 0.6);
            center.Stop();

            GD.Print("AUDIO_DONE");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.Print("AUDIO_ERROR " + e);
            GetTree().Quit(1);
        }
    }
}
"""

PROBE_SCENE = """[gd_scene load_steps=2 format=3]

[ext_resource type="Script" path="res://AudioProbe.cs" id="1"]

[node name="Main" type="Node2D"]
script = ExtResource("1")
"""

results: list[tuple[str, bool]] = []


def record(name, ok, detail=""):
    results.append((name, ok))
    print(("PASS " if ok else "FAIL ") + name + ((" - " + detail) if detail and not ok else ""))
    return ok


def write_project(project, nupkgs, nuget_packages, probe_cs=PROBE_CS):
    version = next(nupkgs.glob("Godot.NET.Sdk.*.nupkg")).name[len("Godot.NET.Sdk.") : -len(".nupkg")]
    (project / "project.iron").write_text(
        'config_version=5\n\n[application]\nconfig/name="AudioMixTest"\nrun/main_scene="res://main.tscn"\n\n'
        "[display]\nwindow/size/viewport_width=640\nwindow/size/viewport_height=360\n\n"
        '[dotnet]\nproject/assembly_name="AudioMixTest"\n'
    )
    (project / "AudioMixTest.csproj").write_text(
        f'<Project Sdk="Godot.NET.Sdk/{version}">\n  <PropertyGroup>\n    <TargetFramework>net11.0</TargetFramework>\n'
        "    <EnableDynamicLoading>true</EnableDynamicLoading>\n  </PropertyGroup>\n</Project>\n"
    )
    (project / "NuGet.Config").write_text(
        '<?xml version="1.0" encoding="utf-8"?>\n<configuration>\n  <packageSources>\n    <clear />\n'
        f'    <add key="engine" value={quoteattr(str(nupkgs))} />\n    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />\n'
        "  </packageSources>\n</configuration>\n"
    )
    (project / "AudioProbe.cs").write_text(probe_cs)
    (project / "main.tscn").write_text(PROBE_SCENE)
    env = dict(os.environ, NUGET_PACKAGES=str(nuget_packages), DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1")
    dotnet = shutil.which("dotnet") or "/usr/share/dotnet/dotnet"
    result = subprocess.run(
        [dotnet, "build", "--nologo", "-v", "q"],
        cwd=project,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
        timeout=900,
        env=env,
    )
    return result.returncode, result.stdout


def run_probe(engine, project):
    command = [str(engine), "--headless", "--audio-driver", "Dummy", "--path", str(project)]
    result = subprocess.run(command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=180)
    return result.returncode, result.stdout


def parse(output):
    levels = {}
    for match in re.finditer(r"^RMS (\S+) left=([0-9.]+) right=([0-9.]+) frames=(\d+)", output, re.M):
        levels[match.group(1)] = (float(match.group(2)), float(match.group(3)), int(match.group(4)))
    return levels


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument(
        "--engine",
        type=Path,
        default=default_engine(Path("bin/iron.linuxbsd.editor.x86_64.mono")),
        help="Iron Engine editor binary (default: $IRON_ENGINE, else the newest bin/ build)",
    )
    parser.add_argument(
        "--self-check",
        action="store_true",
        help="generate the sine at half amplitude and require the absolute level checks to fail",
    )
    args = parser.parse_args()
    probe_cs = PROBE_CS
    if args.self_check:
        probe_cs = PROBE_CS.replace("const float Amplitude = 0.5f;", "const float Amplitude = 0.25f;")
        assert probe_cs != PROBE_CS
    engine = args.engine
    if not engine.exists():
        print(f"engine binary not found: {engine}", file=sys.stderr)
        return 2
    nupkgs = engine.resolve().parent / "GodotSharp" / "Tools" / "nupkgs"
    dotnet = shutil.which("dotnet") or "/usr/share/dotnet/dotnet"
    if not (nupkgs.is_dir() and any(nupkgs.glob("Godot.NET.Sdk.*.nupkg")) and Path(dotnet).exists()):
        print(f"SKIP audio mix test (needs dotnet and the NuGet packages in {nupkgs})")
        return 0

    with tempfile.TemporaryDirectory(prefix="iron_audio_mix_") as tmp:
        project = Path(tmp) / "project"
        project.mkdir()
        code, output = write_project(project, nupkgs, Path(tmp) / "nuget-packages", probe_cs)
        if not record("the C# probe project builds", code == 0, output[-3000:]):
            return 1
        code, output = run_probe(engine, project)
        levels = parse(output)
        if not record(
            "the probe ran to the end (exit 0, AUDIO_DONE)",
            code == 0 and "AUDIO_DONE" in output and "AUDIO_ERROR" not in output,
            f"exit {code}\n{output[-3000:]}",
        ):
            return 1
        for line in output.splitlines():
            if line.startswith(("RMS ", "MIX_RATE")):
                print("     " + line)

        full = 0.5 / math.sqrt(2.0)  # RMS of a 0.5 amplitude sine
        silent = 0.002

        def level(name):
            return levels.get(name, (math.nan, math.nan, 0))

        def near(name, expected, tolerance):
            left, right, frames = level(name)
            return record(
                f"{name}: RMS {left:.4f}/{right:.4f} (left/right) is {expected:.4f} +-{tolerance:.3f} over {frames} frames",
                frames > 10000 and abs(left - expected) <= tolerance and abs(right - expected) <= tolerance,
            )

        def quiet(name):
            left, right, frames = level(name)
            return record(
                f"{name}: RMS {left:.5f}/{right:.5f} is below {silent:.3f} over {frames} frames",
                frames > 10000 and left < silent and right < silent,
            )

        record(
            "every measurement captured frames",
            all(
                level(n)[2] > 10000
                for n in (
                    "idle",
                    "stereo_enhance_idle",
                    "player_0db",
                    "player_minus6db",
                    "player_minus80db",
                    "player_back_to_0db",
                    "player_stopped",
                    "2d_left_of_listener",
                    "2d_right_of_listener",
                    "2d_on_listener",
                )
            ),
        )
        quiet("idle")
        # Zero: the first mixed buffer of a fresh effect instance must not contain uninitialized memory. This
        # catches the bug only when the allocator hands out dirty memory, so a pass is evidence, not proof (the
        # deterministic check is the doctest "[AudioEffectStereoEnhance]" in tests/servers).
        sl, sr, sframes = level("stereo_enhance_idle")
        record(
            f"stereo_enhance_idle: RMS {sl:.6f}/{sr:.6f} is 0 (to the 5 printed decimals) over {sframes} frames",
            sframes > 10000 and sl < 1e-5 and sr < 1e-5,
        )
        near("player_0db", full, 0.02)
        near("player_minus6db", full / 2.0, 0.01)
        quiet("player_minus80db")
        near("player_back_to_0db", full, 0.02)
        quiet("player_stopped")

        ll, lr, _ = level("2d_left_of_listener")
        record(
            f"2d_left_of_listener: left {ll:.4f} is at least twice right {lr:.4f} and audible",
            ll > 0.05 and ll >= 2.0 * lr,
        )
        quiet("2d_left_stopped")
        rl, rr, _ = level("2d_right_of_listener")
        record(
            f"2d_right_of_listener: right {rr:.4f} is at least twice left {rl:.4f} and audible",
            rr > 0.05 and rr >= 2.0 * rl,
        )
        cl, cr, _ = level("2d_on_listener")
        record(
            f"2d_on_listener: left {cl:.4f} and right {cr:.4f} are equal and audible",
            cl > 0.05 and abs(cl - cr) <= 0.01,
        )
        record(
            f"left and right sources mirror each other ({ll:.4f}/{lr:.4f} vs {rl:.4f}/{rr:.4f})",
            abs(ll - rr) <= 0.01 and abs(lr - rl) <= 0.01,
        )

    failed = [name for name, ok in results if not ok]
    if args.self_check:
        expected = ("player_0db:", "player_minus6db:", "player_back_to_0db:")
        wrong = [name for name, ok in results if ok == name.startswith(expected)]
        for name in wrong:
            print(f"SELF-CHECK unexpected result: {name}")
        print(
            f"self-check: {len(failed)} of {len(expected)} checks failed as expected"
            if not wrong
            else "self-check FAILED"
        )
        return 1 if wrong else 0
    print(f"{len(results) - len(failed)} of {len(results)} checks passed")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
