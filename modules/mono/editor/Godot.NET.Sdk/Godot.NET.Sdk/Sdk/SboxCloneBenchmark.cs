// Adapted from Facepunch s&box game/addons/benchmark/Code/TestComponents/CloneAndDelete.cs.
// Copyright (c) 2025 Facepunch Studios Ltd. MIT, see THIRD_PARTY_NOTICES.md.
#nullable enable
using Godot;
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Iron.Gameplay.Benchmarks;

public static partial class BenchmarkComponents
{
    internal static void RegisterClone(SboxComponentRegistry registry) =>
        registry.Register<CloneAndDelete>(nameof(CloneAndDelete),
            (component, data, scene) => component.Configure(data, scene, registry));
}

/// <summary>Replace a batch of live object clones or resolved prefab instances on each update.</summary>
public sealed partial class CloneAndDelete : Component
{
    public const int MaxInstances = 4096;
    public const int MaxSpawnedNodes = 65536;
    public const int MaxParticleSlots = 262144;

    [Export] public Node3D? Prefab { get; set; }
    [Export] public int Amount { get; set; } = 1000;
    public string PrefabPath { get; private set; } = "";
    public IReadOnlyList<Node3D> Spawned => _spawned;
    public int Generation { get; private set; }

    private readonly List<Node3D> _spawned = new();
    private List<string>? _warnings;
    private Func<Node3D>? _factory;
    private Node3D? _batch;

    internal void Configure(JsonElement data, SboxScene scene, SboxComponentRegistry registry)
    {
        _warnings = scene.Warnings;
        if (data.TryGetProperty("Amount", out var count)) Amount = count.GetInt32();
        if (Amount < 0 || Amount > MaxInstances)
            Warn($"Expected 0 to {MaxInstances} clones, got {Amount}.");
        if (data.TryGetProperty("Prefab", out var reference))
        {
            Prefab = scene.ResolveReference(reference) as Node3D;
            if (Prefab == null && reference.ValueKind == JsonValueKind.Object &&
                reference.TryGetProperty("prefab", out var path))
            {
                PrefabPath = path.GetString() ?? "";
                try { _factory = scene.PrefabFactory(PrefabPath, registry, InspectTemplate); }
                catch (Exception error)
                {
                    Warn($"Could not resolve '{PrefabPath}': {error.Message}");
                    return;
                }
            }
        }
        if (Prefab == null && _factory == null) Warn($"Unresolved template '{PrefabPath}'.");
        if (Prefab != null) InspectTemplate(Prefab);
    }

    private void InspectTemplate(Node3D template)
    {
        if (Amount <= 0 || Amount > MaxInstances) return;
        try
        {
            Validate(template, MaxSpawnedNodes / Amount);
            LimitParticles(template, Amount, apply: false);
        }
        catch (FormatException error) { Warn(error.Message); }
    }

    private void Warn(string reason)
    {
        string message = $"CloneAndDelete: {reason}";
        if (_warnings == null) GD.PushWarning(message);
        else if (!_warnings.Contains(message)) _warnings.Add(message);
    }

    private static int Validate(Node3D template, int budget)
    {
        var pending = new Stack<Node>();
        pending.Push(template);
        int count = 0;
        while (pending.TryPop(out var node))
        {
            if (node is CloneAndDelete or GridScene or InstancePlaceholder ||
                (node is not Component && node.GetScript().VariantType != Variant.Type.Nil))
                throw new FormatException($"Recursive or unsupported template '{template.Name}'.");
            if (++count > budget || node.GetChildCount() > budget - count - pending.Count)
                throw new FormatException($"Batch exceeds {MaxSpawnedNodes} spawned nodes.");
            foreach (var child in node.GetChildren()) pending.Push(child);
        }
        return count;
    }

    // The authored medium template requests hundreds of thousands of particle
    // slots per effect. Distribute the scene budget before GPU buffers are created.
    private void LimitParticles(Node3D instance, int amount, bool apply = true)
    {
        var effects = instance.FindChildren("*", "GPUParticles3D", recursive: true, owned: false);
        if (effects.Count == 0) return;
        int capacity = Math.Max(1, MaxParticleSlots / amount / effects.Count);
        foreach (GpuParticles3D particles in effects)
        {
            if (particles.Amount <= capacity) continue;
            if (apply) particles.Amount = capacity;
            Warn($"Limited cloned GPU particles to {capacity} slots per effect ({MaxParticleSlots} per batch).");
        }
    }

    private static Vector3 PositionInSphere()
    {
        float y = 2 * GD.Randf() - 1;
        float angle = Mathf.Tau * GD.Randf();
        float radius = MathF.Sqrt(1 - y * y);
        var unit = new Vector3(radius * MathF.Cos(angle), y, radius * MathF.Sin(angle));
        return unit * (MathF.Cbrt(GD.Randf()) * 1000 * SboxScene.MetresPerInch);
    }

    protected override void OnUpdate()
    {
        // Delete immediately so the old and new generations never run together.
        if (IsInstanceValid(_batch)) _batch!.Free();
        _batch = null;
        _spawned.Clear();
        int amount = Amount;
        if (amount == 0) return;
        if (amount < 0 || amount > MaxInstances)
        {
            Warn($"Expected 0 to {MaxInstances} clones, got {amount}.");
            return;
        }

        var template = Prefab;
        if (template != null && (!IsInstanceValid(template) || template.IsQueuedForDeletion())) return;
        if (template == null && _factory == null) return;
        var batch = new Node3D { Name = "Clones", TopLevel = true };
        try
        {
            int remaining = MaxSpawnedNodes;
            if (template != null) Validate(template, remaining / amount);
            for (int i = 0; i < amount; ++i)
            {
                var position = PositionInSphere();
                if (template != null)
                {
                    var clone = (Node3D)template.Clone(new Transform3D(Basis.Identity, position), batch, name: $"Clone_{i}");
                    LimitParticles(clone, amount);
                    _spawned.Add(clone);
                    continue;
                }

                // Freshly bind each resolved prefab so local references and non-exported
                // [Property] values survive even when the game has no packed scene.
                var instance = _factory!();
                try
                {
                    remaining -= Validate(instance, remaining / (amount - i));
                    instance.Name = $"Clone_{i}";
                    instance.Position += position;
                    LimitParticles(instance, amount);
                    batch.AddChild(instance);
                    _spawned.Add(instance);
                }
                catch
                {
                    if (instance.GetParent() == null) instance.Free();
                    throw;
                }
            }
            _batch = batch;
            AddChild(batch);
            ++Generation;
        }
        catch (Exception error)
        {
            if (IsInstanceValid(batch)) batch.Free();
            _spawned.Clear();
            _batch = null;
            Warn(error.Message);
        }
    }

    protected override void OnDisabled()
    {
        // Disable and tree-exit notifications can arrive while the parent is locked.
        if (IsInstanceValid(_batch)) _batch!.QueueFree();
        _batch = null;
        _spawned.Clear();
    }
}
