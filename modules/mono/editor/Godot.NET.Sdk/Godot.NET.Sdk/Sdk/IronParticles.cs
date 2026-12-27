// Adapted from Facepunch s&box 41ce7bed, MIT, Copyright (c) 2025 Facepunch Studios Ltd.
// Scene/Components/Particles: ParticleEffect, ParticleEmitter and the cone, box, ring and sphere emitters.
#nullable enable
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Iron.Gameplay;

/// <summary>Manual emission into a shared GPU simulation. Public positions and velocities use metres.</summary>
public sealed partial class ParticleEffect : Component, Component.ITemporaryEffect
{
    // Duplicate and packed scenes must remap the local GPU node and renderer
    // links. Keep the live simulation counters and emission queues instance-local.
    [Export] public GpuParticles3D Particles { get; internal set; } = null!;
    public ParticleProcessMaterial Material => (ParticleProcessMaterial)Particles.ProcessMaterial;
    public int MaxParticles => Particles.Amount;
    public long TotalEmitted { get; private set; }
    public bool IsActive => _live > 0;
    [Export] internal Vector2 Speed;
    [Export] internal Vector3 InitialVelocity;
    [Export] internal float StartDelay;
    [Export] internal Vector3 Force;
    [Export] internal bool LocalForce;
    // Retain a conservative slot reservation for the maximum lifetime, grouped by emission tick.
    private readonly Queue<(double Until, int Count)> _batches = new();
    private double _time;
    private int _live, _pending;

    public bool Emit(Vector3 position, Vector3 velocity)
    {
        if (!Active || !IsInstanceValid(Particles) || _live >= MaxParticles || !Particles.IsInsideTree() ||
            !position.IsFinite() || !velocity.IsFinite()) return false;
        var frame = Particles.GlobalTransform;
        if (Particles.LocalCoords) position = frame.AffineInverse() * position;
        // ParticleProcessMaterial rotates even explicitly supplied velocities by EMISSION_TRANSFORM.
        velocity = frame.Basis.Inverse() * velocity;
        Particles.EmitParticle(new Transform3D(Basis.Identity, position), velocity, Colors.White, default,
            (uint)(GpuParticles3D.EmitFlags.Position | GpuParticles3D.EmitFlags.Velocity));
        _live++;
        _pending++;
        TotalEmitted++;
        return true;
    }

    protected override void OnFixedUpdate()
    {
        if (!IsInstanceValid(Particles)) return;
        if (_pending > 0)
        {
            _batches.Enqueue((_time + Particles.Lifetime, _pending));
            _pending = 0;
        }
        _time += Delta * Particles.SpeedScale;
        while (_batches.TryPeek(out var batch) && batch.Until <= _time) _live -= _batches.Dequeue().Count;
        if (Force != Vector3.Zero && LocalForce != Particles.LocalCoords)
        {
            var rotation = Particles.GlobalBasis.Orthonormalized();
            Material.Gravity = LocalForce ? rotation * Force : rotation.Transposed() * Force;
        }
    }

    protected override void OnEnabled() { if (IsInstanceValid(Particles)) Particles.Visible = true; }
    protected override void OnDisabled() { if (IsInstanceValid(Particles)) Particles.Visible = false; }
}

public sealed partial class ParticleSpriteRenderer : Component
{
    [Export] public QuadMesh Sprite { get; internal set; } = null!;
    public StandardMaterial3D Material => (StandardMaterial3D)Sprite.Material;
    [Export] internal ParticleEffect Effect = null!;
    [Export] internal int Pass;
    protected override void OnEnabled() => Effect.Particles.SetDrawPassMesh(Pass, Sprite);
    protected override void OnDisabled()
    {
        if (IsInstanceValid(Effect) && IsInstanceValid(Effect.Particles)) Effect.Particles.SetDrawPassMesh(Pass, null);
    }
}

public abstract partial class ParticleEmitter : Component, Component.ITemporaryEffect
{
    [Export] public ParticleEffect Effect { get; internal set; } = null!;
    [Export] public bool Loop { get; set; } = true;
    [Export] public bool DestroyOnEnd { get; set; }
    [Export] public float Duration { get; set; } = 10;
    [Export] public float Delay { get; set; }
    [Export] public float Burst { get; set; } = 100;
    [Export] public float Rate { get; set; }
    /// <summary>Particles per 100 source units (2.54 metres).</summary>
    [Export] public float RateOverDistance { get; set; }
    public bool IsActive => !_suspended && !_finished;
    private double _elapsed, _distance;
    private int _emitted;
    private bool _burst, _finished, _suspended;
    private Vector3? _previous;
    [Export] internal Curve? RateCurve;

    protected override void OnEnabled() => ResetEmitter();
    public void DisableLooping() { if (Loop) _suspended = true; }
    public void ResetEmitter()
    {
        _elapsed = _distance = _emitted = 0;
        _burst = _finished = _suspended = false;
        _previous = null;
    }

    protected static float Random(float min = 0, float max = 1) => (float)GD.RandRange(min, max);
    protected static Vector3 UnitVector()
    {
        float angle = Random(0, Mathf.Tau), y = Random(-1, 1), r = Mathf.Sqrt(Math.Max(0, 1 - y * y));
        return new Vector3(r * Mathf.Cos(angle), y, r * Mathf.Sin(angle));
    }

    protected abstract void Sample(Transform3D world, ref Vector3 position, ref Vector3 velocity);

    public bool Emit()
    {
        if (!Active || !IsInstanceValid(Effect) || !Effect.Active || GameObject is not Node3D owner) return false;
        var world = owner.GlobalTransform;
        var position = world.Origin;
        var velocity = UnitVector() * Random(Effect.Speed.X, Effect.Speed.Y);
        velocity += Effect.Particles.LocalCoords ? Effect.Particles.GlobalBasis.Orthonormalized() * Effect.InitialVelocity :
            Effect.InitialVelocity;
        Sample(world, ref position, ref velocity);
        return Effect.Emit(position, velocity);
    }

    protected override void OnFixedUpdate()
    {
        if (_suspended || !IsInstanceValid(Effect) || !Effect.Active || GameObject is not Node3D owner) return;
        if (_finished)
        {
            if (DestroyOnEnd && !Effect.IsActive && !owner.IsDestroyed) owner.Destroy();
            return;
        }
        _elapsed += Delta * Effect.Particles.SpeedScale;
        double time = _elapsed - Delay - Effect.StartDelay;
        if (time < 0) return;
        double run = Math.Clamp(time, 0, Math.Max(0, Duration));
        float rate = RateCurve?.Sample(Duration > 0 ? (float)run / Duration : 0) ?? Rate;
        double count = _burst ? 0 : Burst;
        _burst = true;
        int expected = (int)Math.Clamp(Math.Ceiling(rate * run), 0, int.MaxValue);
        count += Math.Max(0, expected - _emitted);
        _emitted = Math.Max(_emitted, expected);
        if (_previous is Vector3 last && RateOverDistance > 0)
        {
            _distance += owner.GlobalPosition.DistanceTo(last) * RateOverDistance / (100 * SboxScene.MetresPerInch);
            count += Math.Floor(_distance);
            _distance %= 1;
        }
        _previous = owner.GlobalPosition;
        int budget = (int)Math.Clamp(count, 0, Effect.MaxParticles);
        for (int i = 0; i < budget; ++i)
            if (!Emit()) break;
        if (time < Duration) return;
        if (Loop) ResetEmitter();
        else _finished = true;
    }
}

public sealed partial class ParticleBoxEmitter : ParticleEmitter
{
    [Export] public Vector3 Size { get; set; }
    [Export] public bool OnEdge { get; set; }
    protected override void Sample(Transform3D world, ref Vector3 position, ref Vector3 velocity)
    {
        var offset = new Vector3(Random(-.5f, .5f), Random(-.5f, .5f), Random(-.5f, .5f));
        if (OnEdge) offset[(int)(GD.Randi() % 3)] = Random() < .5f ? -.5f : .5f;
        position += world.Basis * (offset * Size);
    }
}

public sealed partial class ParticleSphereEmitter : ParticleEmitter
{
    [Export] public float Radius;
    [Export] public float MinimumRadius;
    [Export] public float Velocity;
    [Export] public float RadialVelocity;
    [Export] public bool OnEdge;
    [Export] public bool LocalDirection;
    protected override void Sample(Transform3D world, ref Vector3 position, ref Vector3 velocity)
    {
        var axis = UnitVector();
        if (LocalDirection) axis = world.Basis.Orthonormalized() * axis;
        float minimum = Radius > 0 ? Math.Clamp(MinimumRadius / Radius, 0, 1) : 0;
        float fraction = Mathf.Lerp(minimum, 1, MathF.Cbrt(Random()));
        position += axis * world.Basis.Scale * Radius * (OnEdge ? 1 : fraction);
        velocity += axis * (Velocity * fraction + RadialVelocity);
    }
}

public sealed partial class ParticleConeEmitter : ParticleEmitter
{
    [Export] public float ConeAngle;
    [Export] public float ConeNear;
    [Export] public float ConeFar;
    [Export] public float VelocityMultiplier;
    [Export] public float VelocityRandom;
    [Export] public float CenterBias;
    [Export] public float CenterBiasVelocity;
    [Export] public bool InVolume;
    [Export] public bool OnEdge;
    protected override void Sample(Transform3D world, ref Vector3 position, ref Vector3 velocity)
    {
        float length = InVolume || OnEdge ? Random(ConeNear, ConeFar) : ConeNear;
        float angle = Random(0, Mathf.Tau);
        float fraction = OnEdge ? 1 : Mathf.Sqrt(Random());
        if (CenterBias > 0) fraction *= Mathf.Pow(Random(), CenterBias);
        float r = Mathf.Tan(Mathf.DegToRad(ConeAngle)) * fraction;
        var direction = new Vector3(-Mathf.Sin(angle) * r, Mathf.Cos(angle) * r, -1);
        position += world.Basis * (direction * length - Vector3.Forward * ConeNear);
        var axis = world.Basis.Orthonormalized() * direction.Normalized();
        if (VelocityRandom > 0) axis = axis.Lerp(UnitVector(), VelocityRandom).Normalized();
        float bias = CenterBiasVelocity > 0 ? Mathf.Pow(1 - fraction, CenterBiasVelocity) : 1;
        velocity = axis * (velocity.Length() * VelocityMultiplier * bias);
    }
}

public sealed partial class ParticleRingEmitter : ParticleEmitter
{
    [Export] public float Radius;
    [Export] public float Thickness;
    [Export] public float AngleStart;
    [Export] public float Angle;
    [Export] public float Flatness;
    [Export] public float VelocityFromCenter;
    [Export] public float VelocityFromRing;
    protected override void Sample(Transform3D world, ref Vector3 position, ref Vector3 velocity)
    {
        float angle = Mathf.DegToRad(AngleStart + Random() * Angle);
        var jitter = UnitVector() * (MathF.Cbrt(Random()) * Thickness);
        jitter.Y *= 1 - Flatness;
        var offset = world.Basis * (new Vector3(-Mathf.Cos(angle), 0, -Mathf.Sin(angle)) * Radius + jitter);
        position += offset;
        velocity += offset.Normalized() * VelocityFromCenter + (world.Basis * jitter).Normalized() * VelocityFromRing;
    }
}

public sealed partial class SboxScene
{
    private readonly List<(Node3D Owner, JsonElement Data)> _particleParts = new();
    private readonly record struct ParticleValue(Vector2 Range, Curve? Curve = null)
    {
        public float Value => Curve?.Sample(.5f) ?? (Range.X + Range.Y) * .5f;
        public CurveTexture? Texture => Curve == null ? null : new CurveTexture { Curve = Curve };
    }

    private static ParticleValue ParticleNumber(JsonElement data, string key, float fallback = 0)
    {
        if (!data.TryGetProperty(key, out var field) || field.ValueKind == JsonValueKind.Null)
            return new(Vector2.One * fallback);
        if (field.ValueKind == JsonValueKind.Number) return new(Vector2.One * Number(data, key));
        string type = Text(field, "Type");
        if (type is "Curve" or "CurveRange" && field.TryGetProperty("CurveA", out var first) &&
            ParticleCurve(first) is { } curve)
        {
            if (type == "CurveRange" && field.TryGetProperty("CurveB", out var second) && ParticleCurve(second) is { } other)
            {
                var mean = new Curve { MinValue = Math.Min(curve.MinValue, other.MinValue), MaxValue = Math.Max(curve.MaxValue, other.MaxValue) };
                for (int i = 0; i <= 32; i++)
                {
                    float t = i / 32f;
                    mean.AddPoint(new Vector2(t, (curve.Sample(t) + other.Sample(t)) * .5f));
                }
                curve = mean;
            }
            return new(Vector2.One, curve);
        }
        if (!field.TryGetProperty("Constants", out _)) return new(Vector2.One * fallback);
        var v = Values(Text(field, "Constants"), 4);
        return new(type == "Range" ? new Vector2(Math.Min(v[0], v[1]), Math.Max(v[0], v[1])) : Vector2.One * v[0]);
    }

    private static Curve? ParticleCurve(JsonElement input)
    {
        var frames = input;
        float min = 0, max = 1;
        if (input.ValueKind == JsonValueKind.Object)
        {
            if (!input.TryGetProperty("frames", out frames)) return null;
            var range = Values(Text(input, "rangey", "0,1"), 2);
            (min, max) = (range[0], range[1]);
        }
        if (frames.ValueKind != JsonValueKind.Array || frames.GetArrayLength() == 0) return null;
        if (frames.GetArrayLength() > 512) throw new FormatException("Too many particle curve keys");
        var result = new Curve { MinValue = Math.Min(0, Math.Min(min, max)), MaxValue = Math.Max(1, Math.Max(min, max)) };
        foreach (var frame in frames.EnumerateArray())
        {
            float x = Math.Clamp(Number(frame, "x"), 0, 1), y = Mathf.Lerp(min, max, Number(frame, "y"));
            result.AddPoint(new Vector2(x, y), -Number(frame, "in") * (max - min), Number(frame, "out") * (max - min));
        }
        return result;
    }

    private void BindParticles(Func<string, Texture2D?>? resolve)
    {
        // Resolve after all components exist, including emitters on descendants and out-of-order siblings.
        var effects = new Dictionary<Node3D, ParticleEffect>();
        int remaining = 262144;
        foreach (var (owner, data) in _particleParts)
        {
            if (Text(data, "__type") != "Sandbox.ParticleEffect") continue;
            if (effects.ContainsKey(owner)) throw new FormatException($"Multiple particle effects on {owner.Name}");
            int requested = (int)Math.Clamp(Number(data, "MaxParticles", 1000), 0, 10000000);
            int amount = Math.Min(requested, Math.Min(65536, remaining));
            if (amount != requested || amount == 0) Warnings.Add($"Particle capacity limited to {amount} on {owner.Name}");
            if (amount == 0) continue;
            remaining -= amount;
            var effect = new ParticleEffect { Name = "ParticleEffect" };
            Attach(owner, effect, data);
            ConfigureEffect(effect, owner, data, amount);
            effects.Add(owner, effect);
        }
        var passes = new Dictionary<ParticleEffect, int>();
        foreach (var (owner, data) in _particleParts)
        {
            string type = Text(data, "__type");
            if (type == "Sandbox.ParticleEffect") continue;
            ParticleEffect? effect = null;
            for (Node? node = owner; node != null; node = node.GetParent())
                if (node is Node3D spatial && effects.TryGetValue(spatial, out effect)) break;
            if (effect == null)
            {
                Warnings.Add($"No ParticleEffect for {type} on {owner.Name}");
                continue;
            }
            if (type == "Sandbox.ParticleSpriteRenderer")
            {
                int pass = passes.GetValueOrDefault(effect);
                if (pass >= 4) { Warnings.Add($"Too many particle sprite passes on {owner.Name}"); continue; }
                ImportSprite(owner, data, effect, pass, resolve);
                passes[effect] = pass + 1;
            }
            else ImportEmitter(type, owner, data, effect);
        }
        foreach (var (owner, effect) in effects)
            if (!passes.ContainsKey(effect)) Warnings.Add($"No supported particle renderer on {owner.Name}");
        _particleParts.Clear();
    }

    private void ConfigureEffect(ParticleEffect effect, Node3D owner, JsonElement data, int amount)
    {
        ParticleValue V(string key, float fallback = 0) => ParticleNumber(data, key, fallback);
        var life = V("Lifetime", 1).Range;
        float longest = Math.Clamp(life.Y, .01f, 3600);
        var material = new ParticleProcessMaterial
        {
            LifetimeRandomness = 1 - Math.Clamp(life.X, .01f, longest) / longest,
            Gravity = Vector3.Zero, Damping = V("Damping").Range
        };
        if (Flag(data, "Force"))
        {
            effect.Force = Position(data, "ForceDirection") * V("ForceScale", 1).Value;
            effect.LocalForce = Text(data, "ForceSpace") == "Local";
            material.Gravity = effect.Force;
        }
        if (Flag(data, "Collision"))
        {
            material.CollisionMode = V("DieOnCollisionChance").Value >= 1 ?
                ParticleProcessMaterial.CollisionModeEnum.HideOnContact : ParticleProcessMaterial.CollisionModeEnum.Rigid;
            material.CollisionBounce = Math.Clamp(V("Bounce", 1).Value, 0, 1);
            material.CollisionFriction = Math.Clamp(V("Friction", 1).Value, 0, 1);
        }
        if (Flag(data, "ApplyShape"))
        {
            var scale = V("Scale", 1);
            material.Scale = scale.Range * V("InitialScale", 1).Range;
            material.ScaleCurve = scale.Texture;
        }
        if (Flag(data, "ApplyRotation"))
        {
            var roll = V("Roll");
            material.Angle = roll.Range + V("InitialRoll").Range;
            material.AngleCurve = roll.Texture;
        }
        var tint = Colors.White;
        if (Flag(data, "ApplyColor"))
        {
            var values = Values(Text(data, "Tint", "1,1,1,1"), 4);
            float brightness = V("Brightness", 1).Value;
            tint = new Color(values[0] * brightness, values[1] * brightness, values[2] * brightness, values[3]);
            if (data.TryGetProperty("Gradient", out var gradient) && gradient.ValueKind == JsonValueKind.Object)
            {
                Color Read(JsonElement g, string key)
                {
                    var v = Values(Text(g, key, "1,1,1,1"), 4);
                    return new Color(v[0], v[1], v[2], v[3]);
                }
                if (Text(gradient, "Type") == "Range")
                    material.ColorInitialRamp = new GradientTexture1D { Gradient = new Gradient
                        { Colors = [Read(gradient, "ConstantA"), Read(gradient, "ConstantB")] } };
                else if (Text(gradient, "Type") == "Gradient" && gradient.TryGetProperty("GradientA", out var g) &&
                    g.TryGetProperty("color", out var keys) && keys.GetArrayLength() > 0)
                {
                    var colors = keys.EnumerateArray().OrderBy(k => Number(k, "t")).ToArray();
                    material.ColorRamp = new GradientTexture1D { Gradient = new Gradient {
                        Colors = colors.Select(k => Read(k, "c")).ToArray(),
                        Offsets = colors.Select(k => Math.Clamp(Number(k, "t"), 0, 1)).ToArray() } };
                }
                else tint *= Read(gradient, "ConstantA");
            }
        }
        if (Flag(data, "ApplyAlpha"))
        {
            var alpha = V("Alpha", 1);
            if (alpha.Curve != null) material.AlphaCurve = alpha.Texture;
            else tint.A *= alpha.Value;
        }
        material.Color = tint;
        effect.Speed = V("StartVelocity").Range * MetresPerInch;
        effect.StartDelay = Math.Max(0, V("StartDelay").Value);
        if (data.TryGetProperty("InitialVelocity", out var initial) && initial.ValueKind == JsonValueKind.Object)
            effect.InitialVelocity = new Vector3(-ParticleNumber(initial, "Y").Value, ParticleNumber(initial, "Z").Value,
                -ParticleNumber(initial, "X").Value) * MetresPerInch;
        float extent = Math.Clamp(10 + effect.Speed.Abs().Y * longest + effect.InitialVelocity.Length() * longest +
            .5f * effect.Force.Length() * longest * longest, 10, 10000);
        effect.Particles = new GpuParticles3D
        {
            Name = "Particles", Emitting = false, Amount = amount, Lifetime = longest,
            SpeedScale = Math.Max(0, Number(data, "TimeScale", 1)), ProcessMaterial = material,
            LocalCoords = V("LocalSpace", Text(data, "Space") == "Local" ? 1 : 0).Value >= .5f,
            CollisionBaseSize = Math.Max(.001f, Number(data, "CollisionRadius", 1) * MetresPerInch),
            VisibilityAabb = new Aabb(-Vector3.One * extent, Vector3.One * (extent * 2))
        };
        owner.AddChild(effect.Particles, true);
        effect.Particles.Owner = Root;
    }

    private void ImportSprite(Node3D owner, JsonElement data, ParticleEffect effect, int pass, Func<string, Texture2D?>? resolve)
    {
        string path = Text(data, "Texture");
        var texture = path.Length > 0 ? resolve?.Invoke(path) : null;
        if (texture == null && path.Length > 0) Warnings.Add($"Unresolved particle texture {path} on {owner.Name}, using a soft disc");
        texture ??= new GradientTexture2D
        {
            Fill = GradientTexture2D.FillEnum.Radial, FillFrom = Vector2.One * .5f, FillTo = new Vector2(.5f, 1),
            Gradient = new Gradient { Colors = [Colors.White, new Color(1, 1, 1, 0)] }
        };
        float feather = Math.Max(0, Number(data, "DepthFeather")) * MetresPerInch;
        var material = new StandardMaterial3D
        {
            VertexColorUseAsAlbedo = true, AlbedoTexture = texture, CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
            Transparency = Flag(data, "Opaque") ? BaseMaterial3D.TransparencyEnum.Disabled : BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = Flag(data, "Additive") ? BaseMaterial3D.BlendModeEnum.Add : BaseMaterial3D.BlendModeEnum.Mix,
            ShadingMode = Flag(data, "Lighting") ? BaseMaterial3D.ShadingModeEnum.PerPixel : BaseMaterial3D.ShadingModeEnum.Unshaded,
            TextureFilter = Text(data, "TextureFilter") == "Point" ? BaseMaterial3D.TextureFilterEnum.Nearest : BaseMaterial3D.TextureFilterEnum.Linear,
            ProximityFadeEnabled = feather > 0, ProximityFadeDistance = Math.Max(.001f, feather),
            DisableFog = Number(data, "FogStrength", 1) <= 0
        };
        float size = Math.Max(.001f, Number(data, "Scale", 1)) * MetresPerInch;
        var pivot = Values(Text(data, "Pivot", "0.5,0.5"), 2);
        var quad = new QuadMesh { Size = Vector2.One * size, Material = material,
            CenterOffset = new Vector3(.5f - pivot[0], pivot[1] - .5f, 0) * size };
        var gpu = effect.Particles;
        gpu.DrawPasses = pass + 1;
        gpu.SetDrawPassMesh(pass, quad);
        if (pass == 0 || Flag(data, "Shadows"))
            gpu.CastShadow = Flag(data, "Shadows") ? GeometryInstance3D.ShadowCastingSetting.On : GeometryInstance3D.ShadowCastingSetting.Off;
        if (Text(data, "SortMode", "Unsorted") != "Unsorted") gpu.DrawOrder = GpuParticles3D.DrawOrderEnum.ViewDepth;
        if (Flag(data, "FaceVelocity")) gpu.TransformAlign = GpuParticles3D.TransformAlignEnum.ZBillboardYToVelocity;
        Attach(owner, new ParticleSpriteRenderer { Name = "ParticleSpriteRenderer", Effect = effect, Sprite = quad, Pass = pass }, data);
    }

    private void ImportEmitter(string type, Node3D owner, JsonElement data, ParticleEffect effect)
    {
        float V(string key, float fallback = 0) => ParticleNumber(data, key, fallback).Value;
        float M(string key, float fallback = 0) => V(key, fallback) * MetresPerInch;
        bool edge = Flag(data, "OnEdge");
        ParticleEmitter emitter = type switch
        {
            "Sandbox.ParticleSphereEmitter" => new ParticleSphereEmitter
            {
                Radius = M("Radius", 20), MinimumRadius = M("MinimumRadius"), Velocity = M("Velocity", 100),
                RadialVelocity = M("RadialVelocity"), LocalDirection = Flag(data, "LocalDirection"), OnEdge = edge
            },
            "Sandbox.ParticleBoxEmitter" => new ParticleBoxEmitter
            {
                Size = data.TryGetProperty("Size", out _) ? Position(data, "Size").Abs() : Vector3.One * (50 * MetresPerInch), OnEdge = edge
            },
            "Sandbox.ParticleConeEmitter" => new ParticleConeEmitter
            {
                ConeAngle = Math.Clamp(V("ConeAngle", 30), 0, 89.9f), ConeNear = M("ConeNear", 1), ConeFar = M("ConeFar", 50),
                InVolume = Flag(data, "InVolume"), OnEdge = edge, VelocityMultiplier = V("VelocityMultiplier", 1),
                VelocityRandom = Math.Clamp(V("VelocityRandom"), 0, 1), CenterBias = V("CenterBias"), CenterBiasVelocity = V("CenterBiasVelocity")
            },
            _ => new ParticleRingEmitter
            {
                Radius = M("Radius", 50), Thickness = M("Thickness", 10), AngleStart = V("AngleStart"), Angle = V("Angle", 360),
                Flatness = Math.Clamp(V("Flatness"), 0, 1), VelocityFromCenter = M("VelocityFromCenter"), VelocityFromRing = M("VelocityFromRing")
            }
        };
        emitter.Name = type[8..];
        emitter.Effect = effect;
        emitter.Loop = Flag(data, "Loop", true);
        emitter.DestroyOnEnd = Flag(data, "DestroyOnEnd");
        emitter.Duration = Math.Max(0, V("Duration", 10));
        emitter.Delay = Math.Max(0, V("Delay"));
        emitter.Burst = Math.Max(0, V("Burst", 100));
        var rate = ParticleNumber(data, "Rate");
        emitter.Rate = Math.Max(0, rate.Value);
        emitter.RateCurve = rate.Curve;
        emitter.RateOverDistance = Math.Max(0, V("RateOverDistance"));
        Attach(owner, emitter, data);
    }
}
