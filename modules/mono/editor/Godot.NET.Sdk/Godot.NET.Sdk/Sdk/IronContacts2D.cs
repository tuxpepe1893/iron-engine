// Box2D gameplay listener mappings based on Facepunch s&box 41ce7bed, MIT, Copyright (c) 2025 Facepunch Studios Ltd.
// Sandbox.Engine/Systems/Physics/2d/ScenePhysics2dSystem.Contacts.cs
#nullable enable
using Godot;
using System.Collections.Generic;
using System.Linq;

namespace Iron.Gameplay;

/// <summary>Captured identity of one Box2D attachment. IDs and Shape remain available after
/// deletion. ShapeOwner also resolves compound CollisionPolygon2D owners.</summary>
public readonly record struct CollisionSource2D(Box2DShapeReference Shape, ulong BodyId, ulong ColliderId,
    bool IsTrigger, ulong MaterialId)
{
    public CollisionObject2D? Body => GodotObject.InstanceFromId(BodyId) as CollisionObject2D;
    public Node2D? ShapeOwner => GodotObject.InstanceFromId(ColliderId) as Node2D;
    public CollisionShape2D? Collider => ShapeOwner as CollisionShape2D;
    public Node? GameObject => Body;
    public ulong GameObjectId => BodyId;
    public SboxSurface? GetSurface(SboxScene scene) => scene.GetSurface(MaterialId);
}

/// <summary>World position in pixels, post-step relative velocity of Self at the point in
/// pixels/s and normal from Self to Other. NormalSpeed is positive for approach. Impulse
/// sums the normal impulses of all fixtures and substeps in mass times pixels/s.</summary>
public readonly record struct PhysicsContact2D(Vector2 Point, Vector2 Speed, Vector2 Normal, float NormalSpeed, float Impulse);
public readonly record struct Collision2D(CollisionSource2D Self, CollisionSource2D Other, PhysicsContact2D Contact);
public readonly record struct CollisionStop2D(CollisionSource2D Self, CollisionSource2D Other);
public readonly record struct TriggerContact2D(CollisionSource2D Self, CollisionSource2D Other);

public abstract partial class Component
{
    public partial interface ICollisionListener
    {
        void OnCollisionStart(Collision2D collision) { }
        void OnCollisionUpdate(Collision2D collision) { }
        void OnCollisionStop(CollisionStop2D collision) { }
    }

    public partial interface ITriggerListener
    {
        // Attach Trigger to an Area2D. Both participants get one callback per attachment
        // pair and separate Node callbacks per object. Override TriggerContact2D to handle
        // polygon owners or exits after a CollisionShape2D was freed.
        void OnTriggerEnter(CollisionShape2D other) { }
        void OnTriggerStay(CollisionShape2D other) { }
        void OnTriggerExit(CollisionShape2D other) { }
        void OnTriggerEnter(CollisionShape2D self, CollisionShape2D other) => OnTriggerEnter(other);
        void OnTriggerStay(CollisionShape2D self, CollisionShape2D other) => OnTriggerStay(other);
        void OnTriggerExit(CollisionShape2D self, CollisionShape2D other) => OnTriggerExit(other);
        void OnTriggerEnter(TriggerContact2D contact)
        {
            if (contact.Self.Collider is { } a && contact.Other.Collider is { } b) OnTriggerEnter(a, b);
        }
        void OnTriggerStay(TriggerContact2D contact)
        {
            if (contact.Self.Collider is { } a && contact.Other.Collider is { } b) OnTriggerStay(a, b);
        }
        void OnTriggerExit(TriggerContact2D contact)
        {
            if (contact.Self.Collider is { } a && contact.Other.Collider is { } b) OnTriggerExit(a, b);
        }
    }
}

internal sealed partial class ContactListenerState
{
    private readonly record struct Pair2D(Box2DShapeReference Self, Box2DShapeReference Other);

    private sealed class Overlaps2D
    {
        internal readonly Dictionary<Pair2D, TriggerContact2D> Shapes = new();
        internal readonly Dictionary<ulong, TriggerContact2D> Objects = new();

        internal void Add(CollisionSource2D self, CollisionSource2D other)
        {
            TriggerContact2D value = new(self, other);
            Shapes.TryAdd(new(self.Shape, other.Shape), value);
            Objects.TryAdd(other.BodyId, value);
        }
    }

    private sealed partial class Snapshot
    {
        private readonly Dictionary<Rid, Dictionary<Pair2D, Collision2D>> _bodies2D = new();
        private readonly Dictionary<Rid, Dictionary<Box2DShapeReference, CollisionSource2D>> _sources2D = new();
        internal readonly Dictionary<ulong, Overlaps2D> Sensors2D = new();
        private bool _readSensors2D;

        private static CollisionSource2D Source2D(CollisionObject2D owner, int index, Box2DShapeReference shape)
        {
            var collider = owner.ShapeOwnerGetOwner(owner.ShapeFindOwner(index));
            return new(shape, owner.GetInstanceId(), collider?.GetInstanceId() ?? 0, owner is Area2D, 0);
        }

        private CollisionSource2D Source2D(PhysicsBody2D body, Box2DShapeReference shape, ulong material)
        {
            if (!_sources2D.TryGetValue(shape.Owner, out var sources))
            {
                _sources2D.Add(shape.Owner, sources = new());
                foreach (int id in body.GetShapeOwners())
                {
                    uint owner = (uint)id;
                    for (int i = 0; i < body.ShapeOwnerGetShapeCount(owner); ++i)
                    {
                        int index = body.ShapeOwnerGetShapeIndex(owner, i);
                        if (Box2D.TryGetShapeReference(shape.Owner, index, out var reference))
                            sources[reference] = Source2D(body, index, reference);
                    }
                }
            }
            return sources.TryGetValue(shape, out var source)
                ? source with { MaterialId = material } : new(shape, body.GetInstanceId(), 0, false, material);
        }

        internal Dictionary<Pair2D, Collision2D> Solids2D(PhysicsBody2D body)
        {
            Rid rid = body.GetRid();
            if (_bodies2D.TryGetValue(rid, out var result)) return result;
            _bodies2D.Add(rid, result = new());

            // One attachment can produce many native fixtures (e.g. a chain). Their
            // contact IDs and A/B order can change while the same two shapes touch.
            Pair2D Relative(Box2DContactManifold m) => m.ShapeA.Body == rid
                ? new(m.ShapeA, m.ShapeB) : new(m.ShapeB, m.ShapeA);
            foreach (var group in Box2D.BodyGetContactManifolds(rid, 4096).GroupBy(Relative))
            {
                var pair = group.Key;
                ulong id = PhysicsServer2D.BodyGetObjectInstanceId(pair.Other.Owner);
                if (GodotObject.InstanceFromId(id) is not PhysicsBody2D other) continue;
                float depth = float.PositiveInfinity, impulse = 0;
                Box2DManifoldPoint sample = default;
                Box2DContactManifold best = default;
                foreach (var manifold in group)
                foreach (var point in manifold.Points)
                {
                    impulse += point.TotalNormalImpulse;
                    if (point.Separation >= depth) continue;
                    depth = point.Separation;
                    sample = point;
                    best = manifold;
                }
                if (!float.IsFinite(depth)) continue;
                bool first = best.ShapeA.Body == rid;
                var selfSource = Source2D(body, pair.Self, first ? best.MaterialIdA : best.MaterialIdB);
                var otherSource = Source2D(other, pair.Other, first ? best.MaterialIdB : best.MaterialIdA);
                var position = (sample.AnchorA + sample.AnchorB) * 0.5f;
                var normal = first ? best.Normal : -best.Normal;
                Box2D.BodyTryGetWorldPointVelocity(rid, position, out var va);
                Box2D.BodyTryGetWorldPointVelocity(pair.Other.Owner, position, out var vb);
                var speed = va - vb;
                result[pair] = new(selfSource, otherSource, new(position, speed, normal, speed.Dot(normal), impulse));
            }
            return result;
        }

        internal void ReadSensors2D(SceneTree tree)
        {
            if (_readSensors2D) return;
            _readSensors2D = true;
            void Add(CollisionSource2D a, CollisionSource2D b)
            {
                if (!Sensors2D.TryGetValue(a.BodyId, out var overlaps))
                    Sensors2D.Add(a.BodyId, overlaps = new());
                overlaps.Add(a, b);
            }
            foreach (var node in tree.GetNodesInGroup("iron_trigger_2d"))
            {
                if (node is not Trigger { Active: true, GameObject: Area2D area } ||
                    !area.Monitoring || area.IsQueuedForDeletion()) continue;
                int count = PhysicsServer2D.AreaGetShapeCount(area.GetRid());
                for (int i = 0; i < count; ++i)
                {
                    if (!Box2D.TryGetShapeReference(area.GetRid(), i, out var sensor)) continue;
                    var self = Source2D(area, i, sensor);
                    foreach (var overlap in Box2D.AreaGetShapeOverlaps(sensor, 65536))
                    {
                        if (GodotObject.InstanceFromId(overlap.ColliderId) is not CollisionObject2D visitor) continue;
                        var other = Source2D(visitor, overlap.ShapeIndex, overlap.Visitor);
                        Add(self, other);
                        Add(other, self);
                    }
                }
            }
        }
    }

    private static readonly Overlaps2D Empty2D = new();
    private static readonly Dictionary<Pair2D, Collision2D> NoContacts2D = new();
    private Dictionary<Pair2D, Collision2D> _contacts2D = NoContacts2D;
    private Overlaps2D _overlaps2D = Empty2D;

    private void Dispatch2D(Component component, Snapshot frame)
    {
        Node? node = component.GameObject;
        while (node != null && node is not CollisionObject2D) node = node.GetParent();
        if (node == null && _contacts2D == NoContacts2D && _overlaps2D == Empty2D) return;
        if (component is Component.ICollisionListener collisions)
        {
            var previous = _contacts2D;
            var next = node is PhysicsBody2D body ? frame.Solids2D(body) : NoContacts2D;
            _contacts2D = next;
            foreach (var (pair, old) in previous)
            {
                if (!component.Active) return;
                if (!next.ContainsKey(pair)) collisions.OnCollisionStop(new CollisionStop2D(old.Self, old.Other));
            }
            foreach (var (pair, hit) in next)
            {
                if (!component.Active) return;
                if (previous.ContainsKey(pair)) collisions.OnCollisionUpdate(hit);
                else collisions.OnCollisionStart(hit);
            }
        }
        if (component is not Component.ITriggerListener triggers || !component.Active) return;
        frame.ReadSensors2D(component.GetTree());
        var current = node != null && frame.Sensors2D.TryGetValue(node.GetInstanceId(), out var found) ? found : Empty2D;
        var last = _overlaps2D;
        _overlaps2D = current;
        foreach (var (pair, old) in last.Shapes)
        {
            if (!component.Active) return;
            if (!current.Shapes.ContainsKey(pair)) triggers.OnTriggerExit(old);
        }
        // The Trigger relay already sends Node events to its own listeners from engine
        // signals. Only send the reverse object notification to visitors without a relay.
        if (node is not Area2D area || area.GetComponent<Trigger>() == null)
        {
            foreach (var (id, old) in last.Objects)
            {
                if (!component.Active) return;
                if (!current.Objects.ContainsKey(id) && old.Self.Body is { } a && old.Other.Body is { } b)
                    triggers.OnTriggerExit(a, b);
            }
            foreach (var (id, value) in current.Objects)
            {
                if (!component.Active) return;
                if (value.Self.Body is not { } a || value.Other.Body is not { } b) continue;
                if (last.Objects.ContainsKey(id)) triggers.OnTriggerStay(a, b);
                else triggers.OnTriggerEnter(a, b);
            }
        }
        foreach (var (pair, value) in current.Shapes)
        {
            if (!component.Active) return;
            if (last.Shapes.ContainsKey(pair)) triggers.OnTriggerStay(value);
            else triggers.OnTriggerEnter(value);
        }
    }
}
