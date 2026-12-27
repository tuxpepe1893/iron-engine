// Adapted from Facepunch s&box 41ce7bed game/addons/benchmark/Code/TestComponents.
// Copyright (c) 2025 Facepunch Studios Ltd. MIT, see THIRD_PARTY_NOTICES.md.
#nullable enable
using Godot;
using System;
using System.Linq;

namespace Iron.Gameplay.Benchmarks;

/// <summary>Explicit bindings for the public benchmark addon. No source code is loaded.</summary>
public static partial class BenchmarkComponents
{
    public static SboxComponentRegistry CreateRegistry()
    {
        var registry = new SboxComponentRegistry()
            .Register<ProceduralMove>(nameof(ProceduralMove))
            .Register<CollisionEventsTest>(nameof(CollisionEventsTest))
            .Register<CollisionListenerTest>(nameof(CollisionListenerTest))
            .Register<TriggerListenerTest>(nameof(TriggerListenerTest))
            .Register<RigidBodyText>(nameof(RigidBodyText));
        RegisterAgents(registry);
        RegisterGrid(registry);
        RegisterClone(registry);
        return registry;
    }
}

public sealed partial class ProceduralMove : Component
{
    [Export, Property] public Vector3 MoveVector { get; set; }
    [Export, Property(VectorMode = SboxVectorMode.Raw)] public Vector3 RotationSpeed { get; set; }
    [Export, Property] public float Speed { get; set; } = 1;
    [Export, Property] public bool RandomizeMovement { get; set; }
    private Vector3 _origin;

    protected override void OnStart()
    {
        _origin = ((Node3D)GameObject).GlobalPosition;
        if (!RandomizeMovement) return;
        static float Sample(float magnitude) => (GD.Randf() * 2 - 1) * magnitude;
        MoveVector = new(Sample(MoveVector.X), Sample(MoveVector.Y), Sample(MoveVector.Z));
        Speed *= GD.Randf() + 0.5f;
    }

    protected override void OnFixedUpdate()
    {
        var owner = (Node3D)GameObject;
        // A default TimeSince measures scaled time since the shared clock started.
        float now = default(TimeSince).Relative;
        owner.GlobalPosition = _origin + MoveVector * (0.5f + 0.5f * MathF.Sin(now * Speed));
        if (RotationSpeed == Vector3.Zero) return;
        Vector3 angles = RotationSpeed * ((float)Delta * Mathf.Pi / 180);
        owner.Quaternion = (owner.Quaternion * new Quaternion(Vector3.Up, angles.Y)
            * new Quaternion(Vector3.Left, angles.X) * new Quaternion(Vector3.Forward, angles.Z)).Normalized();
    }
}

public sealed partial class CollisionEventsTest : Component
{
    [Export, Property] public bool UpdateEvents { get; set; } = true;
    [Export, Property] public bool DisableSleep { get; set; }

    protected override void OnStart()
    {
        if (GameObject is not RigidBody3D body) return;
        body.CollisionEventsEnabled = true;
        body.CollisionUpdateEventsEnabled = UpdateEvents;
        if (DisableSleep) body.CanSleep = false;
    }
}

public sealed partial class CollisionListenerTest : Component, Component.ICollisionListener
{
    public static int StartCount, UpdateCount, StopCount;
    public void OnCollisionStart(Collision collision) => StartCount++;
    public void OnCollisionUpdate(Collision collision) => UpdateCount++;
    public void OnCollisionStop(CollisionStop collision) => StopCount++;
}

public sealed partial class TriggerListenerTest : Component, Component.ITriggerListener
{
    public static int ColliderEnterCount, ColliderExitCount, ObjectEnterCount, ObjectExitCount;
    public void OnTriggerEnter(TriggerContact contact) => ColliderEnterCount++;
    public void OnTriggerExit(TriggerContact contact) => ColliderExitCount++;
    public void OnTriggerEnter(Node self, Node other) => ObjectEnterCount++;
    public void OnTriggerExit(Node self, Node other) => ObjectExitCount++;
}

public sealed partial class RigidBodyText : Component
{
    private Label3D? _label;

    protected override void OnStart() => _label = GameObject.GetChildren().OfType<Label3D>().FirstOrDefault();

    protected override void OnFixedUpdate()
    {
        if (!IsInstanceValid(_label)) return;
        var scene = GetTree().CurrentScene ?? GetTree().Root;
        _label!.Text = $"{scene.FindChildren("*", "RigidBody3D", true, false).Count} RigidBodies";
    }
}

/// <summary>Local, per-frame wall time measurements. The durations are in seconds,
/// frame time percentiles in milliseconds. No data is submitted to a service.</summary>
public sealed record BenchmarkResult(string Name, bool Headless, int Instances, bool Ready,
    double StartDuration, double ReadyDuration, double EndDuration, double Elapsed,
    int Frames, double FramesPerSecond, double MedianMs, double P95Ms, double P99Ms);

/// <summary>Run an attached grid with StandalonePreview disabled. Use the main thread.</summary>
public static class BenchmarkRunner
{
    /// <summary>Measure a fixed number of simulation frames. Launch Iron with --fixed-fps 60
    /// for matching simulation time and a repeatable camera orbit across machines.</summary>
    public static System.Threading.Tasks.Task<BenchmarkResult> MeasureFramesAsync(GridScene grid, int frames,
        System.Threading.CancellationToken cancellation = default)
    {
        if (frames < 1 || frames > 36000) throw new ArgumentOutOfRangeException(nameof(frames));
        return RunAsync(grid, frames / 60f, frames, cancellation);
    }

    public static System.Threading.Tasks.Task<BenchmarkResult> MeasureAsync(GridScene grid,
        float duration = 0, System.Threading.CancellationToken cancellation = default) =>
        RunAsync(grid, duration, 0, cancellation);

    private static async System.Threading.Tasks.Task<BenchmarkResult> RunAsync(GridScene grid,
        float duration, int frames, System.Threading.CancellationToken cancellation)
    {
        if (!GodotObject.IsInstanceValid(grid) || !grid.Active || grid.StandalonePreview || grid.IsRunning)
            throw new InvalidOperationException("Expected an active, idle grid with StandalonePreview disabled");
        if (duration == 0) duration = grid.Duration;
        if (!float.IsFinite(duration) || duration <= 0 || duration > 600)
            throw new ArgumentOutOfRangeException(nameof(duration), "Use a duration in (0, 600] seconds");
        cancellation.ThrowIfCancellationRequested();
        var tree = grid.GetTree();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var times = new System.Collections.Generic.List<double>();
        void Check()
        {
            cancellation.ThrowIfCancellationRequested();
            if (!GodotObject.IsInstanceValid(grid) || !grid.Active || grid.IsQueuedForDeletion())
                throw new OperationCanceledException("Grid removed or disabled");
        }
        double startup, warmup, elapsed, shutdown;
        int instances;
        bool ready;
        try
        {
            grid.Start();
            startup = timer.Elapsed.TotalSeconds;
            instances = grid.Created.Count;
            timer.Restart();
            while (!grid.IsReady() && timer.Elapsed.TotalSeconds < 120)
            {
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                Check();
            }
            ready = grid.IsReady();
            warmup = timer.Elapsed.TotalSeconds;
            int settledFrames = 0;
            timer.Restart();
            do
            {
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                Check();
            } while (frames > 0 ? ++settledFrames < 30 : timer.Elapsed.TotalSeconds < 0.5);
            grid.OnBeginSample(duration);
            timer.Restart();
            elapsed = 0;
            do
            {
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                Check();
                double now = timer.Elapsed.TotalSeconds;
                times.Add((now - elapsed) * 1000);
                elapsed = now;
                if (times.Count >= 2_000_000) throw new InvalidOperationException("Frame sample limit reached");
            } while (frames > 0 ? times.Count < frames : elapsed < duration);
        }
        finally
        {
            timer.Restart();
            if (GodotObject.IsInstanceValid(grid)) grid.End();
            shutdown = timer.Elapsed.TotalSeconds;
        }
        times.Sort();
        double Percentile(double p) => times[(int)Math.Ceiling(times.Count * p) - 1];
        return new(grid.TestName, DisplayServer.GetName() == "headless", instances, ready, startup, warmup, shutdown,
            elapsed, times.Count, times.Count / elapsed, Percentile(.5), Percentile(.95), Percentile(.99));
    }
}
