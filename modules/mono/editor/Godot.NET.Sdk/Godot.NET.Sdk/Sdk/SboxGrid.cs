// Adapted from Facepunch s&box game/addons/benchmark/Code/GridScene.cs, MIT.
#nullable enable
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Iron.Gameplay.Benchmarks;

public static partial class BenchmarkComponents
{
    internal static void RegisterGrid(SboxComponentRegistry registry) =>
        registry.Register<GridScene>("GridScene", (grid, data, scene) => grid.Configure(data, scene, registry));
}

/// <summary>Spawn the benchmark's planar or cubic layout, then orbit around its world origin.
/// Set StandalonePreview to false before attaching for runner-controlled warm-up and sampling.</summary>
public sealed partial class GridScene : Component
{
    public const int MaxInstances = 32768;
    public const int MaxSpawnedNodes = 131072;

    [Export] public string TestName { get; set; } = "";
    [Export] public float Duration { get; set; } = 5;
    [Export] public int Size { get; set; } = 10;
    [Export] public int Spacing { get; set; } = 128;
    [Export] public bool DoZAxis { get; set; } = true;
    [Export] public bool StaticCamera { get; set; }
    [Export] public bool WaitForSleep { get; set; }
    [Export] public int OrbitLoops { get; set; } = 1;
    [Export] public bool StandalonePreview { get; set; } = true;
    [Export] public Camera3D? Camera { get; set; }

    /// <summary>Trusted live template. Takes precedence over external prefab resolution.</summary>
    [Export] public Node3D? Prefab { get; set; }
    public string PrefabPath { get; private set; } = "";
    public IReadOnlyList<Node3D> Created => _created;
    public bool IsRunning => _running;
    public bool IsSampling { get; private set; }
    public double SampleTime { get; private set; }
    public float SampleDuration { get; private set; }

    readonly List<Node3D> _created = new();
    readonly List<RigidBody3D> _bodies = new();
    List<string>? _warnings;
    Node3D? _container;
    Func<Node3D>? _factory;
    bool _running;
    double _previewTime;

    internal void Configure(JsonElement data, SboxScene scene, SboxComponentRegistry registry)
    {
        _warnings = scene.Warnings;
        int Integer(string key, int fallback) => data.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number &&
            v.TryGetInt32(out int result) ? result : fallback;
        bool Flag(string key, bool fallback) => data.TryGetProperty(key, out var v) &&
            v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;
        if (data.TryGetProperty("TestName", out var name) && name.ValueKind == JsonValueKind.String)
            TestName = name.GetString() ?? "";
        if (data.TryGetProperty("Duration", out var seconds) && seconds.ValueKind == JsonValueKind.Number &&
            seconds.TryGetSingle(out float duration) && float.IsFinite(duration) && duration > 0) Duration = duration;
        Size = Integer("Size", Size);
        Spacing = Integer("Spacing", Spacing);
        DoZAxis = Flag("DoZAxis", DoZAxis);
        StaticCamera = Flag("StaticCamera", StaticCamera);
        WaitForSleep = Flag("WaitForSleep", WaitForSleep);
        OrbitLoops = Integer("OrbitLoops", OrbitLoops);
        var cameras = scene.Root.FindChildren("*", "Camera3D", true, false).OfType<Camera3D>();
        Camera = cameras.FirstOrDefault(camera => camera.Current) ?? cameras.FirstOrDefault();

        if (!data.TryGetProperty("Prefab", out var reference) || reference.ValueKind == JsonValueKind.Null) return;
        Prefab = scene.ResolveReference(reference) as Node3D;
        if (Prefab == null)
        {
            if (reference.ValueKind == JsonValueKind.Object && reference.TryGetProperty("prefab", out var path) &&
                path.ValueKind == JsonValueKind.String) PrefabPath = path.GetString() ?? "";
            if (PrefabPath.Length != 0)
            {
                if (!ValidateSize()) return;
                try { _factory = scene.PrefabFactory(PrefabPath, registry, root => ValidateTemplate(root)); }
                catch (Exception error)
                {
                    Warn($"Could not resolve '{PrefabPath}': {error.Message}");
                    return;
                }
                if (_factory != null) return;
            }
            Warn($"Unresolved template '{PrefabPath}'. Assign Prefab before starting the grid.");
        }
        else ValidateTemplate(Prefab);
    }

    void Warn(string reason)
    {
        string message = $"GridScene '{TestName}': {reason}";
        if (_warnings != null)
        {
            if (!_warnings.Contains(message)) _warnings.Add(message);
        }
        else GD.PushWarning(message);
    }

    bool ValidateSize()
    {
        long plane = (long)Size * Size;
        if (Size <= 0 || plane > MaxInstances || (DoZAxis && plane * Size > MaxInstances))
        {
            Warn($"Invalid grid size {Size}. Expected 1 to {MaxInstances} instances.");
            return false;
        }
        return true;
    }

    bool ValidateTemplate(Node3D template)
    {
        if (!ValidateSize()) return false;
        int remaining = MaxSpawnedNodes / (Size * Size * (DoZAxis ? Size : 1));
        var stack = new Stack<Node>();
        stack.Push(template);
        while (stack.TryPop(out var current))
        {
            // A template may contain other explicitly bound gameplay components. Do not
            // instantiate nested grids, scene placeholders or unrelated scripted nodes.
            if (current is GridScene or CloneAndDelete or InstancePlaceholder ||
                (current is not Component && current.GetScript().VariantType != Variant.Type.Nil))
            {
                Warn($"Skipped recursive or unsupported template '{template.Name}'.");
                return false;
            }
            if (--remaining < 0 || current.GetChildCount() > remaining - stack.Count)
            {
                Warn($"Template '{template.Name}' exceeds the limit of {MaxSpawnedNodes} spawned nodes.");
                return false;
            }
            foreach (Node child in current.GetChildren()) stack.Push(child);
        }
        return true;
    }

    protected override void OnEnabled()
    {
        if (StandalonePreview) Start();
    }

    protected override void OnDisabled() => End();
    protected override void OnUpdate() => Advance(Delta);

    /// <summary>Begin preview or warm-up. Repeated calls never multiply an existing grid.</summary>
    public void Start()
    {
        if (_running) return;
        _running = true;
        SampleTime = _previewTime = 0;
        UpdateCamera();
        var template = Prefab;
        var factory = template == null ? _factory : null;
        if (factory != null)
        {
            if (!ValidateSize()) return;
        }
        else if (!IsInstanceValid(template) || template!.IsQueuedForDeletion() || !ValidateTemplate(template)) return;
        // A detached container avoids changing siblings during tree entry. All clone transforms
        // are ready before any component activates. Source inches map to Iron metres, Y up.
        var container = new Node3D { Name = "Grid", TopLevel = true };
        _container = container;
        try
        {
            float step = Spacing * SboxScene.MetresPerInch;
            float half = Size * step * .5f;
            for (int x = 0; x < Size; ++x)
                for (int y = 0; y < Size; ++y)
                    for (int z = 0; z < (DoZAxis ? Size : 1); ++z)
                    {
                        var position = new Vector3(half - y * step, DoZAxis ? z * step - half : 0, half - x * step);
                        string name = $"Cell_{x}_{y}_{z}";
                        Node3D instance;
                        if (factory == null)
                            instance = (Node3D)template!.Clone(new Transform3D(Basis.Identity, position), container, name: name);
                        else
                        {
                            // Duplicate() loses non-exported script fields and cross-references.
                            // Rebind each detached instance before activating the complete grid.
                            instance = factory();
                            container.AddChild(instance);
                            if (!ValidateTemplate(instance)) { End(); return; }
                            instance.Name = name;
                            instance.Transform = new Transform3D(Basis.FromScale(instance.Scale), position);
                        }
                        _created.Add(instance);
                        if (instance is RigidBody3D body) _bodies.Add(body);
                        foreach (var child in GameplayExtensions.Descendants(instance, true))
                            if (child is RigidBody3D nested) _bodies.Add(nested);
                    }
            AddChild(container);
        }
        catch (Exception e)
        {
            Warn($"Could not clone grid: {e.Message}");
            End();
        }
    }

    /// <summary>When requested, wait until at least 99% of the remaining bodies sleep.</summary>
    public bool IsReady()
    {
        if (!WaitForSleep) return true;
        int awake = 0, count = 0;
        foreach (var body in _bodies)
        {
            if (!IsInstanceValid(body) || body.IsQueuedForDeletion()) continue;
            count++;
            if (!body.Sleeping) awake++;
        }
        return awake <= count / 100;
    }

    /// <summary>Anchor a complete number of revolutions to this sample, independent of preview time.</summary>
    public void OnBeginSample(float duration = 0)
    {
        Start();
        SampleDuration = float.IsFinite(duration) && duration > 0 ? duration : Duration;
        SampleTime = 0;
        IsSampling = true;
        UpdateCamera();
    }

    public void Advance(double delta)
    {
        if (!_running || !double.IsFinite(delta) || delta < 0) return;
        if (IsSampling) SampleTime += delta;
        else if (StandalonePreview) _previewTime += delta;
        UpdateCamera();
    }

    void UpdateCamera()
    {
        var camera = Camera;
        if (!IsInstanceValid(camera) && IsInsideTree()) camera = GetViewport().GetCamera3D();
        if (!IsInstanceValid(camera) || !camera!.IsInsideTree() || camera.IsQueuedForDeletion()) return;
        double phase = IsSampling && SampleDuration > 0 ? Math.Tau * OrbitLoops * (SampleTime / SampleDuration)
            : StandalonePreview ? _previewTime * .5 : 0;
        float distance = Spacing * SboxScene.MetresPerInch * Size * (DoZAxis ? .75f : .6f);
        var eye = new Vector3(-(float)Math.Cos(phase), 1, -(float)Math.Sin(phase)) * distance;
        camera.GlobalTransform = StaticCamera || eye.IsZeroApprox() ? Transform3D.Identity :
            new Transform3D(Basis.LookingAt(-eye, Vector3.Up), eye);
    }

    public void End()
    {
        _running = IsSampling = false;
        _bodies.Clear();
        _created.Clear();
        if (IsInstanceValid(_container))
        {
            if (_container!.IsInsideTree()) _container.QueueFree();
            else _container.Free();
        }
        _container = null;
    }
}
