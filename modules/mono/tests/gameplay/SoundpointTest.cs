using Godot;
using Iron.Gameplay;
using System;

public partial class SoundpointTest : Node
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    private static void Write(string path, string text)
    {
        using var file = FileAccess.Open(path, FileAccess.ModeFlags.Write);
        file.StoreString(text);
    }

    public override async void _Ready()
    {
        try
        {
            const string project = "user://soundpoint/project.sbproj";
            const string assets = "user://soundpoint/Assets/";
            DirAccess.MakeDirRecursiveAbsolute(assets + "clips");
            var silence = new AudioStreamWav
            {
                Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = 8000, Data = new byte[32000]
            };
            Check(silence.SaveToWav(assets + "clips/silence.wav") == Error.Ok, "Create silence fixture");
            Write(project, """{"Metadata":{"StartupScene":"main.scene"}}""");
            Write(assets + "point.sound", """
                {"Sounds":["clips/silence.vsnd","custom.vsnd"],"SelectionMode":"Forward",
                 "Pitch":"0.75 0.75","Volume":"0.5","Distance":100,"DistanceAttenuation":true}
                """);
            Write(assets + "main.scene", """
                {"GameObjects":[
                  {"Name":"Point","Position":"0,0,20","Components":[
                    {"__type":"Sandbox.SoundPointComponent","SoundEvent":"point.sound",
                     "__guid":"08c1a7ed-42ae-44f4-a70f-42b0af236592","TargetMixer":{"Name":"game"}}]},
                  {"Name":"Interface","Components":[
                    {"__type":"Sandbox.SoundPointComponent","SoundEvent":"clips/silence.wav",
                     "PlayOnStart":false,"SoundOverride":true,"Force2d":true,"Pitch":1.5,"Volume":0.25}]},
                  {"Name":"Bad","Components":[
                    {"__type":"Sandbox.SoundPointComponent","SoundEvent":"../Assets/clips/silence.wav"}]}
                ]}
                """);
            var scene = SboxScene.LoadProject(project, resolveSound: path =>
            {
                Check(!path.Contains(".."), "Unsafe path reached resolver");
                return path == "custom.vsnd" ? silence : null;
            });
            Check(scene.Warnings.Count == 1 && scene.Warnings[0].Contains("Bad"), "Unsafe path handling");
            var owner = scene.Root.GetNode<Node3D>("Point");
            var point = owner.GetComponent<SoundPointComponent>(true);
            var ui = scene.Root.GetNode("Interface").GetComponent<SoundPointComponent>(true);
            Check(point == scene.Objects[Guid.Parse("08c1a7ed-42ae-44f4-a70f-42b0af236592")] &&
                point.SoundEvent is AudioStreamRandomizer pool &&
                pool.PlaybackMode == AudioStreamRandomizer.PlaybackModeEnum.Sequential &&
                pool.GetStream(0) == ui.SoundEvent && ui.SoundEvent is AudioStreamWav && pool.GetStream(1) == silence,
                "GUID, ordered event, cached WAV, or resolver");
            AddChild(scene.Root);
            async System.Threading.Tasks.Task Frame() => await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await Frame();
            await Frame();
            var spatial = point.GetChild<AudioStreamPlayer3D>(0);
            Check(point.IsActive && !ui.IsActive && spatial.GlobalPosition.IsEqualApprox(owner.GlobalPosition) &&
                Mathf.IsEqualApprox(spatial.MaxDistance, 2.54f) && spatial.Bus == "Master" &&
                Mathf.IsEqualApprox(spatial.PitchScale, .75f) && Mathf.IsEqualApprox(spatial.VolumeLinear, .5f),
                "PlayOnStart, position, mixer fallback, event distance, pitch and volume");

            owner.Position += Vector3.Right;
            point.DistanceAttenuationOverride = true;
            point.DistanceAttenuation = false;
            ui.StartSound();
            ui.StartSound();
            await Frame();
            var local = ui.GetChild<AudioStreamPlayer>(0);
            Check(ui.IsActive && ui.GetChildCount() == 1 && Mathf.IsEqualApprox(local.VolumeLinear, .25f) &&
                Mathf.IsEqualApprox(local.PitchScale, 1.5f) && spatial.GlobalPosition.IsEqualApprox(owner.GlobalPosition) &&
                spatial.MaxDistance == 0 && spatial.AttenuationModel == AudioStreamPlayer3D.AttenuationModelEnum.Disabled,
                "Live attenuation, tracking and local playback");
            ui.StopSound();
            Check(!ui.IsActive, "StopSound");
            ui.Repeat = true;
            ui.MinRepeatTime = ui.MaxRepeatTime = 0;
            await Frame();
            Check(ui.IsActive, "Repeat without PlayOnStart");
            ((Component.ITemporaryEffect)ui).DisableLooping();
            ui.StopSound();
            point.Enabled = false;
            await Frame();
            Check(!ui.IsActive && !point.IsActive, "Loop shutdown and disable");
            point.Enabled = true;
            await Frame();
            Check(point.IsActive, "Replay on enable");

            var direct = SboxScene.Parse("""
                {"RootObject":{"Name":"Direct","Components":[
                    {"__type":"Sandbox.SoundPointComponent","SoundEvent":"event.sound"}]}}
                """, resolveSound: path => path == "event.sound" ? silence : null);
            Check(direct.Root.GetNode("Direct").GetComponent<SoundPointComponent>(true).SoundEvent == silence,
                "Explicit event resolver");
            direct.Root.Free();
            GD.Print("IRON_GAMEPLAY_SOUNDPOINT_PASS");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
