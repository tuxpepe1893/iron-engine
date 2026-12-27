// Adapted from Facepunch s&box 41ce7bed, MIT, Copyright (c) 2025 Facepunch Studios Ltd.
// Sandbox.Engine/Scene/DamageInfo.cs, Components/Markers/IDamageable.cs,
// Components/Game/{Prop,RadiusDamage,FireDamage}.cs and Components/Game/Npc/BaseNpc.cs.
#nullable enable
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Damageable = Iron.Gameplay.Component.IDamageable;

namespace Iron.Gameplay;

/// <summary>A hit in world coordinates. Games can derive from this class to carry additional data.</summary>
public class DamageInfo
{
    public Node? Attacker { get; set; }
    public Node? Weapon { get; set; }
    public Node? Hitbox { get; set; }
    /// <summary>The hit shape, typically a Shape2D or Shape3D.</summary>
    public Resource? Shape { get; set; }
    public float Damage { get; set; }
    public Vector3 Origin { get; set; }
    public Vector3 Position { get; set; }
    public Vector3 Normal { get; set; }
    public Vector3? Impulse { get; set; }
    public HitImpulse? ImpulseOnDeath { get; set; }
    public readonly record struct HitImpulse(Vector3 Impulse, int Bone);
    public TagSet Tags { get; set; } = new();

    [Obsolete("Use Tags instead.")]
    public bool IsExplosion
    {
        get => Tags.Has("explosion");
        set => Tags.Set("explosion", value);
    }

    public DamageInfo() { }
    public DamageInfo(float damage, Node? attacker, Node? weapon) : this(damage, attacker, weapon, null) { }
    public DamageInfo(float damage, Node? attacker, Node? weapon, Node? hitbox)
    {
        Damage = damage;
        Attacker = attacker;
        Weapon = weapon;
        Hitbox = hitbox;
    }

    internal DamageInfo CopyHit()
    {
        var copy = (DamageInfo)MemberwiseClone();
        copy.Tags = new TagSet(Tags);
        return copy;
    }
}

public abstract partial class Component
{
    /// <summary>Implement OnDamage to apply game-specific mitigation, health changes and effects.</summary>
    public interface IDamageable
    {
        void OnDamage(in DamageInfo damage);
        /// <summary>Adjust a trace or return true if this component has already handled it.</summary>
        bool OnTraceAttack(in DamageInfo hit) => false;
        float Health { get => 0; set { } }
        float MaxHealth => 0;
        float Armour { get => 0; set { } }
        float MaxArmour => 0;

        /// <summary>Scene-wide notifications published by TakeDamage and TraceAttack on the host.</summary>
        public interface IEvents
        {
            void OnDamaging(DamageEvent e) { }
            void OnDamaged(DamageEvent e) { }
            void OnDying(DyingEvent e) { }
            void OnDied(DeathEvent e) { }
        }

        public sealed class DamageEvent
        {
            public required Node Victim { get; init; }
            public required DamageInfo DamageInfo { get; init; }
            public Node? Instigator { get; set; }
            public float AcceptedDamage { get; set; }
            public bool Cancelled { get; set; }
        }

        public sealed class DyingEvent
        {
            public required Node Victim { get; init; }
            public required DamageInfo DamageInfo { get; init; }
            public Node? Instigator { get; init; }
            public bool Cancelled { get; set; }
            public bool CreateRagdoll { get; set; } = true;
        }

        public sealed class DeathEvent
        {
            public required Node Victim { get; init; }
            public required DamageInfo DamageInfo { get; init; }
            public Node? Instigator { get; init; }
            public Node? Ragdoll { get; init; }
        }
    }
}

/// <summary>Host-owned hit points for characters. Armour absorbs damage before health.</summary>
public sealed partial class HealthPool : Component, Component.IDamageable
{
    [Export] public float Health { get; set; } = 100;
    [Export] public float MaxHealth { get; set; } = 100;
    [Export] public float Armour { get; set; }
    [Export] public float MaxArmour { get; set; } = 100;
    public Node? LastAttacker { get; private set; }
    public bool IsAlive => Health > 0;

    public void OnDamage(in DamageInfo damage)
    {
        if (!global::Iron.Networking.Networking.IsHost || !IsAlive ||
            !float.IsFinite(damage.Damage) || damage.Damage <= 0) return;
        LastAttacker = damage.Attacker;
        float absorbed = Math.Clamp(Armour, 0, damage.Damage);
        Armour -= absorbed;
        Health = Math.Max(0, Health - (damage.Damage - absorbed));
    }

    /// <summary>Heal a living target and return the number of hit points restored.</summary>
    public float Heal(float amount)
    {
        if (!global::Iron.Networking.Networking.IsHost || !IsAlive ||
            !float.IsFinite(amount) || amount <= 0 || Health >= MaxHealth) return 0;
        var previous = Health;
        Health = Math.Min(MaxHealth, Health + amount);
        return Health - previous;
    }
}

/// <summary>Breakable prop on a 3D owner. A nonpositive initial health ignores damage.</summary>
public sealed partial class Prop : Component, Component.IDamageable
{
    private float _health;
    [Export] public float Health
    {
        get => _health;
        set
        {
            if (!float.IsFinite(value) || IsBroken) return;
            _health = Math.Max(0, value);
            MaxHealth = Math.Max(MaxHealth, _health);
        }
    }
    public float MaxHealth { get; private set; }
    public bool IsStatic => GameObject is StaticBody3D;
    [Export] public bool IsFlammable { get; set; }
    [Export] public bool IsExplosive { get; set; }
    [Export] public float ExplosionRadius { get; set; } = 256 * SboxScene.MetresPerInch;
    [Export] public float ExplosionDamage { get; set; } = 80;
    [Export] public float ExplosionForce { get; set; } = 1;
    public bool IsBroken { get; private set; }
    public bool IsOnFire { get; private set; }
    public Node? LastAttacker { get; set; }
    public Action<DamageInfo>? OnPropTakeDamage { get; set; }
    public Action? OnPropBreak { get; set; }

    public void OnDamage(in DamageInfo damage)
    {
        if (ApplyHit(damage)) Kill(damage);
    }

    // The scene-wide event pipeline settles cancellable deaths before calling Kill.
    internal bool ApplyHit(DamageInfo damage)
    {
        if (!global::Iron.Networking.Networking.IsHost || IsBroken || Health <= 0 ||
            !float.IsFinite(damage.Damage) || damage.Damage < 0) return false;
        if (damage.Attacker != null || !damage.Tags.Has("burn")) LastAttacker = damage.Attacker;
        bool impact = damage.Tags.Has("impact");
        if (IsExplosive && impact)
        {
            Health = 0;
            return true;
        }
        if (damage.Damage == 0) return false;
        var ignite = IsFlammable && (!impact || damage.Damage > Health * 0.5f);
        OnPropTakeDamage?.Invoke(damage);
        if (this.IsDestroyed || IsBroken || GameObject.IsDestroyed || !float.IsFinite(damage.Damage)) return false;
        Health -= Math.Max(0, damage.Damage);
        if (Health > 0 && ignite) Ignite();
        return Health <= 0;
    }

    public void Ignite()
    {
        if (!global::Iron.Networking.Networking.IsHost || IsBroken || IsOnFire || GameObject.IsDestroyed) return;
        IsOnFire = true;
        GameObject.GetOrAddComponent<FireDamage>();
    }

    public void Kill(DamageInfo? damage = null)
    {
        if (!global::Iron.Networking.Networking.IsHost || IsBroken || this.IsDestroyed || GameObject.IsDestroyed) return;
        var owner = GameObject;
        Health = 0;
        IsBroken = true;
        if (damage?.Attacker != null) LastAttacker = damage.Attacker;
        try
        {
            OnPropBreak?.Invoke();
            if (owner.IsDestroyed) return;
            // QueueFree runs later. Exclude the whole prop from subsequent traces this frame.
            foreach (var body in GameplayExtensions.Descendants(owner, true).Prepend(owner).OfType<CollisionObject3D>())
            {
                body.CollisionLayer = 0;
                body.CollisionMask = 0;
            }
            if (IsExplosive && owner is Node3D origin && owner.IsInsideTree() && owner.GetParent() is { } parent)
            {
                // Resolve the blast on a physics tick, even for kills during an input event.
                var source = new Node3D { TopLevel = true, Position = origin.GlobalPosition };
                var blast = source.AddComponent<RadiusDamage>();
                blast.Attacker = LastAttacker;
                blast.Ignore = owner;
                blast.Radius = ExplosionRadius;
                blast.DamageAmount = ExplosionDamage;
                blast.PhysicsForceScale = ExplosionForce;
                blast.DamageTags.Add("explosion");
                blast.DestroyAfterDamage = true;
                parent.AddChild(source);
            }
        }
        finally
        {
            if (!owner.IsDestroyed) owner.Destroy();
        }
    }
}

/// <summary>Host-side damage routing. Direct OnDamage calls bypass this event pipeline.</summary>
public static class DamageExtensions
{
    /// <summary>
    /// Sends one hit to active damageables on the nearest owner, starting at the target.
    /// A game can supply a ragdoll factory for uncancelled deaths. Returns true if a receiver processed the hit.
    /// </summary>
    public static bool TakeDamage(this Node target, DamageInfo damage, Func<Damageable.DyingEvent, Node?>? createRagdoll = null)
        => Dispatch(target, damage, false, createRagdoll);

    /// <summary>Runs trace hooks before applying a hit. A handled trace stops normal damage for this hit.</summary>
    public static bool TraceAttack(this Node target, DamageInfo damage, Func<Damageable.DyingEvent, Node?>? createRagdoll = null)
        => Dispatch(target, damage, true, createRagdoll);

    private static bool Live(Node? node) =>
        GodotObject.IsInstanceValid(node) && !node!.IsQueuedForDeletion() && node.IsInsideTree();

    private static bool Active(object receiver, Node? owner = null) =>
        receiver is Component c && Live(c) && c.Active && Live(c.GameObject) && (owner == null || c.GameObject == owner);

    private static bool Dispatch(Node target, DamageInfo damage, bool trace, Func<Damageable.DyingEvent, Node?>? createRagdoll)
    {
        ArgumentNullException.ThrowIfNull(damage);
        if (!global::Iron.Networking.Networking.IsHost || !Live(target)) return false;
        var owner = target is Component component ? component.GameObject : target;
        Damageable[] receivers;
        while (true)
        {
            if (!Live(owner)) return false;
            receivers = owner.GetComponents<Damageable>().Where(r => Active(r, owner)).ToArray();
            if (receivers.Length > 0) break;
            owner = owner.GetParent();
        }

        var hit = damage.CopyHit();
        if (trace)
            foreach (var receiver in receivers)
                if (Active(receiver, owner) && receiver.OnTraceAttack(hit)) return true;
        if (!Live(owner)) return false;

        // Snapshot subscriptions before callbacks. Recheck liveness at delivery because
        // game code can queue a component for deletion or remove it mid-hit.
        var root = owner.GetTree().Root;
        var listeners = root.GetComponentsInChildren<Damageable.IEvents>().ToArray();
        void Publish(Action<Damageable.IEvents> notify)
        {
            foreach (var listener in listeners)
                if (Active(listener)) notify(listener);
        }

        var e = new Damageable.DamageEvent
        {
            Victim = owner, DamageInfo = hit, Instigator = hit.Attacker, AcceptedDamage = hit.Damage
        };
        Publish(listener => listener.OnDamaging(e));
        if (e.Cancelled || !Live(owner) || !float.IsFinite(e.AcceptedDamage)) return false;
        var accepted = hit.CopyHit();
        accepted.Damage = e.AcceptedDamage;
        accepted.Attacker = e.Instigator;
        var health = receivers.FirstOrDefault(r => Active(r, owner) && r.MaxHealth > 0);
        bool wasAlive = health?.Health > 0;
        bool applied = false;
        foreach (var receiver in receivers)
        {
            if (!Active(receiver, owner)) continue;
            if (receiver is Prop prop && receiver == health) prop.ApplyHit(accepted.CopyHit());
            else receiver.OnDamage(accepted.CopyHit());
            applied = true;
        }
        if (!applied) return false;
        Publish(listener => listener.OnDamaged(e));
        if (!wasAlive || health is null || !Active(health, owner) || health.Health > 0) return true;

        var dying = new Damageable.DyingEvent { Victim = owner, DamageInfo = hit, Instigator = accepted.Attacker };
        Publish(listener => listener.OnDying(dying));
        if (!Active(health, owner)) return true;
        if (dying.Cancelled)
        {
            health.Health = Math.Max(1, health.Health);
            return true;
        }
        if (health.Health > 0) return true;
        var death = new Damageable.DeathEvent
        {
            Victim = owner, DamageInfo = hit, Instigator = accepted.Attacker,
            Ragdoll = dying.CreateRagdoll ? createRagdoll?.Invoke(dying) : null
        };
        Publish(listener => listener.OnDied(death));
        if (health is Prop broken && Active(broken, owner) && broken.Health <= 0) broken.Kill(accepted);
        return true;
    }
}

/// <summary>Periodic fire damage to active receivers on the nearest damageable owner.</summary>
public sealed partial class FireDamage : Component
{
    [Export] public float DamagePerSecond { get; set; } = 20;
    private const double Interval = 0.2;
    private double _elapsed;

    protected override void OnEnabled() => _elapsed = Interval / 2;

    protected override void OnFixedUpdate()
    {
        if (!global::Iron.Networking.Networking.IsHost) return;
        _elapsed += Delta;
        if (_elapsed < Interval) return;
        _elapsed %= Interval;
        if (!float.IsFinite(DamagePerSecond) || GameObject.GetComponentInParent<IDamageable>() is not Component owner) return;
        var position = GameObject is Node3D spatial ? spatial.GlobalPosition : Vector3.Zero;
        var damage = new DamageInfo { Damage = DamagePerSecond * (float)Interval, Origin = position, Position = position };
        damage.Tags.Add("fire");
        damage.Tags.Add("burn");
        foreach (var target in owner.GameObject.GetComponents<IDamageable>())
            if (target is Component { Active: true } component && !component.IsDestroyed && !component.GameObject.IsDestroyed)
                target.OnDamage(damage.CopyHit());
    }
}

/// <summary>One-shot host-side blast. Uses metres, kilograms and seconds.</summary>
public sealed partial class RadiusDamage : Component
{
    [Export] public float Radius { get; set; } = 13.0048f;
    [Export] public float PhysicsForceScale { get; set; } = 1;
    [Export] public bool DamageOnEnabled { get; set; } = true;
    [Export] public bool Occlusion { get; set; } = true;
    [Export] public float DamageAmount { get; set; } = 100;
    [Export] public Node? Weapon { get; set; }
    [Export] public Node? Attacker { get; set; }
    [Export] public Node? Ignore { get; set; }
    public TagSet DamageTags { get; set; } = new();

    // Entering the tree may precede physics registration of the other objects.
    internal bool DestroyAfterDamage { get; set; }
    private bool _pending;
    protected override void OnEnabled() => _pending = true;
    protected override void OnFixedUpdate()
    {
        if (!_pending) return;
        _pending = false;
        if (!DamageOnEnabled) return;
        try { Apply(); }
        finally { if (DestroyAfterDamage && !this.IsDestroyed && !GameObject.IsDestroyed) GameObject.Destroy(); }
    }

    public void Apply()
    {
        _pending = false;
        if (!Active || GameObject is not Node3D origin) return;
        var damage = new DamageInfo(DamageAmount, Attacker, IsInstanceValid(Weapon) ? Weapon : origin);
        damage.Tags.Add(DamageTags);
        ApplyDamage(origin.GetWorld3D(), origin.GlobalPosition, Radius, damage, PhysicsForceScale, Ignore, Occlusion);
    }

    private sealed class Target
    {
        public Aabb? Bounds;
        public readonly HashSet<Component> Receivers = new();
        public readonly HashSet<RigidBody3D> Bodies = new();
    }

    private static bool BelongsTo(Node? parent, Node child) =>
        IsInstanceValid(parent) && (parent == child || parent!.IsAncestorOf(child));

    // Shape owner transforms include offsets such as a capsule centred above a character's feet.
    private static Aabb BoundsOf(CollisionObject3D body)
    {
        Aabb? bounds = null;
        foreach (var id in body.GetShapeOwners())
        {
            uint owner = (uint)id;
            if (body.IsShapeOwnerDisabled(owner)) continue;
            var transform = body.GlobalTransform * body.ShapeOwnerGetTransform(owner);
            for (int i = 0; i < body.ShapeOwnerGetShapeCount(owner); i++)
            {
                var size = body.ShapeOwnerGetShape(owner, i) switch
                {
                    BoxShape3D box => box.Size,
                    SphereShape3D sphere => Vector3.One * (2 * sphere.Radius),
                    CapsuleShape3D cap => new Vector3(2 * cap.Radius, cap.Height, 2 * cap.Radius),
                    CylinderShape3D tube => new Vector3(2 * tube.Radius, tube.Height, 2 * tube.Radius),
                    _ => Vector3.Zero
                };
                var boxBounds = transform * new Aabb(-size * 0.5f, size);
                bounds = bounds?.Merge(boxBounds) ?? boxBounds;
            }
        }
        return bounds ?? new Aabb(body.GlobalPosition, Vector3.Zero);
    }

    /// <summary>Apply a radial hit in a specific world during a physics tick. Leaves the input hit unchanged.</summary>
    public static void ApplyDamage(World3D world, Vector3 center, float radius, DamageInfo damage,
        float physicsForce = 1, Node? ignore = null, bool occlusion = true)
    {
        ArgumentNullException.ThrowIfNull(damage);
        if (!global::Iron.Networking.Networking.IsHost || !IsInstanceValid(world) || !center.IsFinite() ||
            !(radius > 0) || !float.IsFinite(radius) || !float.IsFinite(physicsForce) || !float.IsFinite(damage.Damage)) return;

        var targets = new Dictionary<Node3D, Target>();
        foreach (var hit in world.Trace.Sphere(radius, center, center).HitTriggers().RunAll())
        {
            if (hit.GameObject is not CollisionObject3D body || body.IsDestroyed || BelongsTo(ignore, body)) continue;
            var receivers = body.GetComponentsInParent<IDamageable>().OfType<Component>().ToArray();
            var rigid = body as RigidBody3D;
            if (receivers.Length == 0 && (rigid == null || rigid.Freeze)) continue;
            // A compound character shares one visibility test across its colliders.
            var owner = receivers.Select(r => r.GameObject).OfType<Node3D>().LastOrDefault() ?? body;
            if (!targets.TryGetValue(owner, out var target)) targets.Add(owner, target = new Target());
            var bounds = BoundsOf(body);
            target.Bounds = target.Bounds?.Merge(bounds) ?? bounds;
            target.Receivers.UnionWith(receivers);
            if (rigid is { Freeze: false }) target.Bodies.Add(rigid);
        }

        var sight = world.Trace.WithoutTags("trigger", "debris", "player", "npc");
        if (IsInstanceValid(ignore)) sight = sight.IgnoreGameObjectHierarchy(ignore!);
        if (IsInstanceValid(damage.Weapon)) sight = sight.IgnoreGameObjectHierarchy(damage.Weapon!);
        var pending = new Dictionary<Component, DamageInfo>();
        float Amount(Vector3 at) => damage.Damage * Mathf.Clamp(1 - center.DistanceTo(at) / radius, 0, 1);

        foreach (var (owner, target) in targets)
        {
            var bounds = target.Bounds!.Value;
            var at = bounds.GetCenter();
            float area = 1;
            if (occlusion)
            {
                var trace = sight.Ray(center, at).Run();
                if (trace.Hit && (trace.GameObject is not { } obstacle || !BelongsTo(owner, obstacle))) continue;
                var direction = (at - center).Normalized().Abs();
                var size = bounds.Size;
                float facing = direction.X * size.Y * size.Z + direction.Y * size.X * size.Z + direction.Z * size.X * size.Y;
                area = Math.Max(1, facing / (32 * 72 * 0.0254f * 0.0254f));
                at = trace.EndPosition;
            }

            // A 75 kg reference body gains 4 inches/second per damage point, capped at 400 inches/second.
            float variation = (float)GD.RandRange(0.85, 1.15);
            Vector3 Impulse(Node3D node)
            {
                var delta = at - center;
                if (!occlusion || delta.LengthSquared() < 0.0254f * 0.0254f) delta = node.GlobalPosition - center;
                float speed = Math.Clamp(Amount(node.GlobalPosition) * 0.1016f, 0, 10.16f);
                return delta.Normalized() * (75 * speed * physicsForce * variation * (node == owner ? area : 1));
            }

            foreach (var body in target.Bodies)
                body.ApplyImpulse(Impulse(body), occlusion && body == owner ? at - body.GlobalPosition : Vector3.Zero);
            foreach (var receiver in target.Receivers)
            {
                if (pending.ContainsKey(receiver) || receiver.GameObject is not Node3D node) continue;
                var hit = damage.CopyHit();
                hit.Origin = center;
                hit.Position = occlusion ? at : node.GlobalPosition;
                hit.Damage = Amount(node.GlobalPosition);
                hit.Impulse = Impulse(node);
                pending.Add(receiver, hit);
            }
        }

        // Finish all physics queries before invoking game code, which may destroy targets or cause another blast.
        foreach (var (receiver, hit) in pending)
            if (!receiver.IsDestroyed && receiver.Active && !receiver.GameObject.IsDestroyed)
                ((IDamageable)receiver).OnDamage(hit);
    }
}
