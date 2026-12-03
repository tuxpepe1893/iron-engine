using Godot;
using System;

public partial class Redot : Node
{
    private int checks;
    private void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        checks++;
    }

    public override async void _Ready()
    {
        try
        {
            Check(Mathf.IsEqualApprox(Mathf.Sigmoid(0f), 0.5f), "Sigmoid midpoint");
            Check(Mathf.RemapDefault(3f, 2f, 2f, 4f, 8f, 9f) == 9f, "Degenerate remap");
            for (int i = 0; i <= 100; i++)
            {
                float t = i / 100f;
                float value = Mathf.MonotonicCubicInterpolate(1f, 2f, -20f, 30f, t);
                Check(value >= 1f && value <= 2f, "Monotonic interpolation overshoot");
            }
            Check(Vector3.One.MonotonicCubicInterpolate(Vector3.One * 2, Vector3.Zero, Vector3.One * 3, 0.5f).IsEqualApprox(Vector3.One * 1.5f), "Vector monotonic interpolation");
            Check(Quaternion.Identity.SphericalMonotonicCubicInterpolate(Quaternion.Identity, Quaternion.Identity, Quaternion.Identity, 0.5f).IsEqualApprox(Quaternion.Identity), "Quaternion monotonic interpolation");
            Check(new Color(0.5f, 0.25f, 0.1f).ApplyIntensity(2).R > 0.5f, "Color intensity");
            using (var grid = new AStarGrid2D { Region = new Rect2I(0, 0, 100, 100) })
            {
                grid.Update();
                grid.MaxTraversals = 1;
                Check(grid.GetIdPath(Vector2I.Zero, new Vector2I(99, 99)).Count == 0, "AStar traversal bound");
                grid.MaxTraversals = 0;
                Check(grid.GetIdPath(Vector2I.Zero, new Vector2I(99, 99)).Count > 0, "AStar unlimited path");
            }
            using (var frames = new ImageFrames())
            {
                foreach (string extension in new[] { "gif", "apng", "webp" })
                {
                    byte[] bytes = FileAccess.GetFileAsBytes($"res://fixtures/raw_{extension}.bin");
                    Error result = extension switch
                    {
                        "gif" => frames.LoadGifFromBuffer(bytes, 0),
                        "apng" => frames.LoadApngFromBuffer(bytes, 0),
                        _ => frames.LoadWebpFromBuffer(bytes, 0),
                    };
                    Check(result == Error.Ok, "Animated " + extension + " load");
                    Check(frames.FrameCount > 0 && frames.GetFrameImage(0).GetWidth() > 0, "Decoded animation frames");
                }
            }
            foreach (string extension in new[] { "gif", "apng", "webp" })
            {
                using var importedFrames = ResourceLoader.Load<ImageFrames>($"res://fixtures/image_frames.{extension}");
                using var importedSprites = ResourceLoader.Load<SpriteFrames>($"res://fixtures/sprite_frames.{extension}");
                // Exercise the legacy AnimatedTexture importer intentionally.
#pragma warning disable CS0618
                using var importedTexture = ResourceLoader.Load<AnimatedTexture>($"res://fixtures/animated_texture.{extension}");
#pragma warning restore CS0618
                Check(importedFrames.FrameCount > 0, "ImageFrames import " + extension);
                Check(importedSprites.GetFrameCount("default") == importedFrames.FrameCount, "SpriteFrames import " + extension);
                Check(importedTexture.Frames == importedFrames.FrameCount, "AnimatedTexture import " + extension);
            }
            using (var sound = new SoundSmith())
            {
                sound.SetChannels(2);
                sound.SetSampleRate(48000);
                sound.SetTempo(2);
                sound.SetPitch(1.25f);
                float[] samples = new float[96000];
                for (int i = 0; i < samples.Length; i++) samples[i] = MathF.Sin(i / 2 * MathF.Tau * 440 / 48000);
                float[] output = sound.Process(samples);
                Check(output.Length == samples.Length / 2, "SoundSmith tempo duration");
                Check(Array.TrueForAll(output, float.IsFinite), "SoundSmith finite samples");
                sound.Reset();
            }
            using (var config = new SceneReplicationConfig())
            {
                var path = new NodePath(".:position");
                config.AddProperty(path);
                config.PropertySetPrecision(path, SceneReplicationConfig.ReplicationPrecision.Half);
                Check(config.PropertyGetPrecision(path) == SceneReplicationConfig.ReplicationPrecision.Half, "FP16 replication setting");
            }
            var mode7 = new Mode7Sprite2D { Mode7Enabled = true, Mode7ProjectionStrength = 0.75f };
            AddChild(mode7);
            Check(mode7.Mode7Enabled && mode7.Mode7ProjectionStrength == 0.75f, "Mode7 bindings");
            mode7.QueueFree();
            var parallax = new Parallax2D { RepeatSize = new Vector2(32, 32) };
            AddChild(parallax);
            parallax.ManualScroll = new Vector2(8, 12);
            parallax.QueueFree();
            using (var region = new WorldScape3DRegion())
            {
                region.RegionSize = 64;
                region.SanitizeMaps();
                Check(region.HeightMap.GetWidth() == 64, "WorldScape height map allocation");
                region.HeightMap.SetPixel(4, 5, new Color(7, 0, 0));
                Check(region.HeightMap.GetPixel(4, 5).R == 7, "WorldScape height map storage");
            }
            var camera = new Camera3D { Position = new Vector3(4, 20, 5) };
            AddChild(camera);
            camera.MakeCurrent();
            var terrain = new WorldScape3D();
            AddChild(terrain);
            terrain.RegionSize = WorldScape3D.RegionSizeEnum.Size512;
            using (var blank = terrain.Data.AddRegionBlank(Vector2I.Zero))
            {
                terrain.Data.SetHeight(new Vector3(4, 0, 5), 7);
                Check(Mathf.IsEqualApprox(terrain.Data.GetHeight(new Vector3(4, 0, 5)), 7), "WorldScape runtime height query");
            }
            for (int i = 0; i < 3; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            terrain.QueueFree();
            camera.QueueFree();
            var mesh = new MeshInstance3D { Mesh = new BoxMesh() };
            AddChild(mesh);
            var hit = mesh.IntersectRay(new Vector3(0, 0, 3), Vector3.Forward, true);
            Check(hit["success"].AsBool() && hit.ContainsKey("uv"), "Mesh ray and UV intersection");
            Check(mesh.IntersectSegment(new Vector3(0, 0, 3), new Vector3(0, 0, -3))["success"].AsBool(), "Mesh segment intersection");
            mesh.QueueFree();
            using (var resource = new Resource())
            {
                resource.ResourceName = "Redot serialization";
                string encoded = GD.VarToStrWithObjects(resource);
                using var decoded = GD.StrToVarWithObjects(encoded).AsGodotObject() as Resource;
                Check(decoded?.ResourceName == resource.ResourceName, "Trusted object serialization");
                using var file = new ConfigFile();
                file.SetValue("redot", "resource", resource);
                using var loaded = new ConfigFile();
                Check(loaded.Parse(file.EncodeToText(true), true) == Error.Ok, "Trusted ConfigFile serialization");
            }
            Check(OS.GetRealPath(OS.GetExecutablePath()).Length > 0, "Canonical filesystem path");
            Check(ClassDB.ClassHasMethod("LightmapGI", "bake"), "Runtime lightmap binding");
            int timeouts = 0;
            var timer = new Godot.Timer { ProcessType = Godot.Timer.TimerProcessType.Frames, WaitTime = 3, OneShot = true };
            AddChild(timer);
            timer.Timeout += () => timeouts++;
            timer.Start();
            for (int i = 0; i < 5; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(timeouts == 1, "Frame timer timeout");
            timer.QueueFree();
            GD.Print($"IRON_REDOT_PASS: {checks} checks");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr(error);
            GetTree().Quit(1);
        }
    }
}
