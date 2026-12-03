using Godot;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;

public partial class Benchmark : Node3D
{
    private readonly Stopwatch _clock = new();
    private readonly long[] _frameHistogram = new long[10001];
    private readonly SortedDictionary<double, long> _slowFrames = new();
    private double _worstFrameMs;
    private long _lastFrameTicks;
    private long _frames;
    private long _allocatedAtStart;
    private TimeSpan _pauseAtStart;
    private long _drawnAtStart;
    private Node3D _content;
    private double _seconds = 120;
    private string _scenario = "populated";
    private int _generation;
    private int _nextSample = 1;
    private bool _finishing;
    private string _capturePath;
    private bool _verifyResidency;
    private bool _keepVisible;
    private bool _firstFramePrinted;
    private string _expectedGcMode;

    public override async void _Ready()
    {
        try
        {
            string[] args = OS.GetCmdlineUserArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--seconds") _seconds = double.Parse(args[++i], CultureInfo.InvariantCulture);
                else if (args[i] == "--scenario") _scenario = args[++i];
                else if (args[i] == "--capture") _capturePath = args[++i];
                else if (args[i] == "--verify-residency") _verifyResidency = true;
                else if (args[i] == "--keep-visible") _keepVisible = true;
                else if (args[i] == "--expect-gc-mode") _expectedGcMode = args[++i];
                else throw new ArgumentException("Unknown benchmark argument: " + args[i]);
            }
            if (!double.IsFinite(_seconds) || _seconds < 5 ||
                (_scenario != "empty" && _scenario != "populated" && _scenario != "transitions"))
                throw new ArgumentException("Invalid benchmark duration or scenario");
            if (_expectedGcMode != null && _expectedGcMode != "workstation" && _expectedGcMode != "server")
                throw new ArgumentException("Invalid expected GC mode");
            bool serverGc = System.Runtime.GCSettings.IsServerGC;
            if (_expectedGcMode != null && serverGc != (_expectedGcMode == "server"))
                throw new InvalidOperationException("The runtime did not activate the requested GC mode: " + _expectedGcMode);
            var camera = new Camera3D { Position = new Vector3(22, 19, 28), Current = true };
            AddChild(camera);
            camera.LookAt(Vector3.Zero);
            AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-55, -30, 0), ShadowEnabled = true });
            if (_scenario != "empty") Populate();
            if (_verifyResidency)
            {
                VerifyRuntimeSurface();
                await VerifyResidency();
            }
            _allocatedAtStart = GC.GetTotalAllocatedBytes();
            _pauseAtStart = GC.GetTotalPauseDuration();
            _drawnAtStart = Engine.GetFramesDrawn();
            if (DisplayServer.GetName() != "headless")
            {
                if (_keepVisible) DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.AlwaysOnTop, true);
                DisplayServer.WindowMoveToForeground();
            }
            _clock.Start();
            _lastFrameTicks = Stopwatch.GetTimestamp();
            GD.Print("IRON_BENCHMARK:{\"event\":\"ready\",\"scenario\":\"" + _scenario +
                "\",\"server_gc\":" + (serverGc ? "true" : "false") + "}");
        }
        catch (Exception error) { Fail(error); }
    }

    private void VerifyRuntimeSurface()
    {
        using var values = new Godot.Collections.Array { new Vector3(1, 2, 3) };
        using var variant = Variant.From(values);
        var typed = variant.As<Godot.Collections.Array<Vector3>>();
        using Godot.Collections.Array typedOwner = (Godot.Collections.Array)typed;
        if (typed.Count != 1 || typed[0] != new Vector3(1, 2, 3))
            throw new InvalidOperationException("Generic Variant conversion failed");
        using var mapping = new Godot.Collections.Dictionary { ["score"] = 19 };
        using var mapVariant = Variant.From(mapping);
        var typedMapping = mapVariant.As<Godot.Collections.Dictionary<string, int>>();
        using Godot.Collections.Dictionary typedMappingOwner = (Godot.Collections.Dictionary)typedMapping;
        if (typedMapping["score"] != 19) throw new InvalidOperationException("Generic dictionary conversion failed");

        var scene = GD.Load<PackedScene>("res://RuntimeProbe.tscn");
        var probe = scene.Instantiate<RuntimeProbe>();
        AddChild(probe);
        if (probe.Health != 73 || probe.Call(nameof(RuntimeProbe.InstanceEcho), 7).AsInt32() != 8)
            throw new InvalidOperationException("Native script construction or exported property restoration failed");
        int signalValue = 0;
        probe.Ping += value => signalValue = value;
        probe.EmitSignal(RuntimeProbe.SignalName.Ping, 11);
        if (signalValue != 11) throw new InvalidOperationException("Generated signal dispatch failed");
        Callable.From<int>(value => signalValue = value).Call(12);
        if (signalValue != 12) throw new InvalidOperationException("Delegate trampoline failed");
        using var peer = new OfflineMultiplayerPeer();
        probe.Multiplayer.MultiplayerPeer = peer;
        if (probe.Rpc(nameof(RuntimeProbe.Receive), 21) != Error.Ok || probe.Health != 21)
            throw new InvalidOperationException("RPC metadata or local invocation failed");
        var script = (CSharpScript)probe.GetScript();
        if (script.Call(nameof(RuntimeProbe.StaticEcho), 7).AsInt32() != 9)
            throw new InvalidOperationException("Static script dispatch failed");
        probe.Multiplayer.MultiplayerPeer = null;
        probe.QueueFree();
        GD.Print("IRON_RUNTIME_SURFACE_PASS: constructors, properties, signals, delegates, RPC, static dispatch, generic collections");
    }

    private async System.Threading.Tasks.Task VerifyResidency()
    {
        using var first = new ResourceResidencyGroup(GetTree(), 2, 1);
        using var second = new ResourceResidencyGroup(GetTree(), 2, 1);
        var left = first.LoadAsync("res://Residency.tres");
        var right = second.LoadAsync("res://Residency.tres");
        if (!ReferenceEquals(left, first.LoadAsync("res://Residency.tres")))
            throw new InvalidOperationException("Residency requests were not deduplicated");
        var mesh = (BoxMesh)await left;
        if (!ReferenceEquals(mesh, await right)) throw new InvalidOperationException("Shared resources lost identity");
        first.Dispose();
        if (!GodotObject.IsInstanceValid(mesh) || mesh.Size != new Vector3(2, 3, 4))
            throw new InvalidOperationException("Disposing a resource owner invalidated another consumer");
        if (!second.Release("res://Residency.tres") || second.Count != 0)
            throw new InvalidOperationException("Residency release did not clear ownership");
        // These independently named files must remain separately addressable when
        // the export pack shares their identical payload bytes.
        byte[] a = FileAccess.GetFileAsBytes("res://duplicate-a.bin");
        byte[] b = FileAccess.GetFileAsBytes("res://duplicate-b.bin");
        if (a.Length != 131072 || !a.AsSpan().SequenceEqual(b) || a[1000] != 232)
            throw new InvalidOperationException("Export content aliases changed their payload");
        GD.Print("IRON_RESIDENCY_PASS: shared ownership and exported content identity");
    }

    private void Populate()
    {
        var previous = _content;
        _content = new Node3D { Name = "Content" + _generation };
        AddChild(_content);
        using var image = Image.CreateEmpty(1024, 1024, true, Image.Format.Rgba8);
        image.Fill(new Color(0.2f, 0.5f, 0.8f));
        image.GenerateMipmaps();
        var texture = ImageTexture.CreateFromImage(image);
        var material = new StandardMaterial3D { AlbedoTexture = texture, Roughness = 0.7f };
        var mesh = new BoxMesh { Size = Vector3.One, Material = material };
        var shape = new BoxShape3D { Size = Vector3.One };
        var floor = new StaticBody3D { Position = new Vector3(0, -1, 0) };
        floor.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(40, 1, 40) } });
        floor.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(40, 1, 40) } });
        _content.AddChild(floor);
        for (int z = 0; z < 12; z++)
        {
            for (int x = 0; x < 12; x++)
            {
                var body = new RigidBody3D { Position = new Vector3((x - 6) * 2, 2 + (x % 3), (z - 6) * 2) };
                body.AddChild(new CollisionShape3D { Shape = shape });
                body.AddChild(new MeshInstance3D { Mesh = mesh });
                _content.AddChild(body);
            }
        }
        _content.AddChild(new MeshInstance3D { Name = "Spinner", Mesh = new TorusMesh(), Position = new Vector3(0, 8, 0) });
        var animation = new Animation { Length = 4, LoopMode = Animation.LoopModeEnum.Linear };
        int track = animation.AddTrack(Animation.TrackType.Value);
        animation.TrackSetPath(track, new NodePath("Spinner:rotation"));
        animation.TrackInsertKey(track, 0, Vector3.Zero);
        animation.TrackInsertKey(track, 4, new Vector3(0, Mathf.Tau, 0));
        var library = new AnimationLibrary();
        library.AddAnimation("spin", animation);
        var player = new AnimationPlayer();
        _content.AddChild(player);
        player.AddAnimationLibrary("", library);
        player.Play("spin");
        var pcm = new byte[44100 * 2];
        for (int i = 0; i < 44100; i++)
        {
            short value = (short)(Math.Sin(i * 2 * Math.PI * 220 / 44100) * 256);
            pcm[i * 2] = (byte)value;
            pcm[i * 2 + 1] = (byte)(value >> 8);
        }
        var audio = new AudioStreamPlayer {
            Stream = new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = 44100,
                Data = pcm, LoopMode = AudioStreamWav.LoopModeEnum.Forward, LoopEnd = 44100 },
            VolumeDb = -60
        };
        _content.AddChild(audio);
        audio.Play();
        previous?.QueueFree();
    }

    public override void _Process(double delta)
    {
        if (_finishing || !_clock.IsRunning) return;
        try
        {
            if (!_firstFramePrinted && Engine.GetFramesDrawn() > _drawnAtStart)
            {
                _firstFramePrinted = true;
                GD.Print("IRON_BENCHMARK:{\"event\":\"first_frame\"}");
            }
            long now = Stopwatch.GetTimestamp();
            double milliseconds = (now - _lastFrameTicks) * 1000.0 / Stopwatch.Frequency;
            _lastFrameTicks = now;
            _worstFrameMs = Math.Max(_worstFrameMs, milliseconds);
            double bucket = Math.Ceiling(milliseconds * 100);
            if (bucket < _frameHistogram.Length) _frameHistogram[(int)bucket]++;
            else
            {
                _slowFrames.TryGetValue(bucket, out long count);
                _slowFrames[bucket] = count + 1;
            }
            _frames++;
            double elapsed = _clock.Elapsed.TotalSeconds;
            if (_scenario == "transitions" && (int)(elapsed / 10) > _generation)
            {
                _generation++;
                Populate();
            }
            if (elapsed >= _nextSample)
            {
                _nextSample = (int)elapsed + 1;
                PrintMetrics("sample", elapsed);
            }
            if (elapsed >= _seconds)
            {
                PrintMetrics("complete", elapsed);
                _finishing = true;
                if (_capturePath != null)
                {
                    using var capture = GetViewport().GetTexture().GetImage();
                    if (capture.SavePng(_capturePath) != Error.Ok)
                        throw new InvalidOperationException("Could not save benchmark capture");
                }
                GetTree().CreateTimer(0.25).Timeout += () => GetTree().Quit();
            }
        }
        catch (Exception error) { Fail(error); }
    }

    private double Percentile(double percentile)
    {
        long target = (long)Math.Ceiling(_frames * percentile);
        long count = 0;
        for (int i = 0; i < _frameHistogram.Length; i++)
            if ((count += _frameHistogram[i]) >= target) return i / 100.0;
        foreach (var bucket in _slowFrames)
            if ((count += bucket.Value) >= target) return bucket.Key / 100.0;
        return _worstFrameMs;
    }

    private void PrintMetrics(string kind, double elapsed)
    {
        // Invariant JSON avoids reflective serialization in NativeAOT exports.
        string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
        var gc = GC.GetGCMemoryInfo();
        double nativeMemory = Performance.GetMonitor(Performance.Monitor.MemoryStatic);
        GD.Print("IRON_BENCHMARK:{\"event\":\"" + kind + "\",\"elapsed_seconds\":" + Number(elapsed) +
            ",\"generation\":" + _generation + ",\"frames\":" + _frames +
            ",\"drawn_frames\":" + (Engine.GetFramesDrawn() - _drawnAtStart) +
            ",\"frame_median_ms\":" + Number(Percentile(0.5)) + ",\"frame_p99_ms\":" + Number(Percentile(0.99)) +
            ",\"frame_worst_ms\":" + Number(_worstFrameMs) +
            ",\"managed_live_bytes\":" + GC.GetTotalMemory(false) + ",\"managed_gc_index\":" + gc.Index +
            ",\"managed_committed_bytes\":" + (gc.Index == 0 ? "null" : gc.TotalCommittedBytes.ToString(CultureInfo.InvariantCulture)) +
            ",\"allocated_bytes\":" + (GC.GetTotalAllocatedBytes() - _allocatedAtStart) +
            ",\"gc_pause_ms\":" + Number((GC.GetTotalPauseDuration() - _pauseAtStart).TotalMilliseconds) +
            // Release templates omit allocator tracking; zero must not look like a zero-byte heap.
            ",\"native_static_bytes\":" + (nativeMemory > 0 ? Number(nativeMemory) : "null") +
            ",\"objects\":" + Number(Performance.GetMonitor(Performance.Monitor.ObjectCount)) +
            ",\"resources\":" + Number(Performance.GetMonitor(Performance.Monitor.ObjectResourceCount)) +
            ",\"nodes\":" + Number(Performance.GetMonitor(Performance.Monitor.ObjectNodeCount)) +
            ",\"gpu_video_bytes\":" + Number(Performance.GetMonitor(Performance.Monitor.RenderVideoMemUsed)) +
            ",\"gpu_texture_bytes\":" + Number(Performance.GetMonitor(Performance.Monitor.RenderTextureMemUsed)) + "}");
    }

    private void Fail(Exception error)
    {
        _finishing = true;
        GD.PrintErr("IRON_BENCHMARK_FAIL: " + error);
        GetTree().Quit(1);
    }
}
