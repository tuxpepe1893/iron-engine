// Listener contracts adapted from Facepunch s&box 41ce7bed, MIT, Copyright (c) 2025 Facepunch Studios Ltd.
// Sandbox.Engine/Scene/Components/{Markers/ICollisionListener,Markers/ITriggerListener,Collider/CollisionEventSystem}.cs
#nullable enable
using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Iron.Gameplay;

/// <summary>Captured identity of one attachment. IDs and Shape remain available on exit even
/// after a node was freed. Body, Collider and GameObject resolve only while their nodes exist.
/// For an imported sensor Body is the generated Area3D and GameObject is its source parent.</summary>
public readonly record struct CollisionSource(Box3DShapeReference Shape, ulong BodyId, ulong ColliderId,
    ulong GameObjectId, bool IsTrigger, ulong MaterialId)
{
    public CollisionObject3D? Body => GodotObject.InstanceFromId(BodyId) as CollisionObject3D;
    public CollisionShape3D? Collider => GodotObject.InstanceFromId(ColliderId) as CollisionShape3D;
    public Node? GameObject => GodotObject.InstanceFromId(GameObjectId) as Node;
    public SboxSurface? GetSurface(SboxScene scene) => scene.GetSurface(MaterialId);
}

/// <summary>World-space contact in metres. Normal points from Self to Other. Speed is Self's
/// point velocity relative to Other after the step. NormalSpeed is positive for approach.
/// Impulse sums the normal impulses of all points and substeps in newton-seconds.</summary>
public readonly record struct PhysicsContact(Vector3 Point, Vector3 Speed, Vector3 Normal, float NormalSpeed, float Impulse);
public readonly record struct Collision(CollisionSource Self, CollisionSource Other, PhysicsContact Contact);
public readonly record struct CollisionStop(CollisionSource Self, CollisionSource Other);
public readonly record struct TriggerContact(CollisionSource Self, CollisionSource Other);

public abstract partial class Component
{
    private ContactListenerState? _contacts;

    /// <summary>One event per solid Box2D or Box3D shape pair on the owning body or an ancestor.
    /// Start is followed by Update on subsequent physics ticks, then Stop on separation.</summary>
    public partial interface ICollisionListener
    {
        void OnCollisionStart(Collision collision) { }
        void OnCollisionUpdate(Collision collision) { }
        void OnCollisionStop(CollisionStop collision) { }
    }

    public partial interface ITriggerListener
    {
        void OnTriggerStay(Node other) { }
        void OnTriggerStay(Node self, Node other) => OnTriggerStay(other);

        // Imported 3D triggers report every attachment pair in addition to the deduplicated
        // Node events. Override TriggerContact to receive exits even for deleted colliders.
        void OnTriggerEnter(CollisionShape3D other) { }
        void OnTriggerStay(CollisionShape3D other) { }
        void OnTriggerExit(CollisionShape3D other) { }
        void OnTriggerEnter(CollisionShape3D self, CollisionShape3D other) => OnTriggerEnter(other);
        void OnTriggerStay(CollisionShape3D self, CollisionShape3D other) => OnTriggerStay(other);
        void OnTriggerExit(CollisionShape3D self, CollisionShape3D other) => OnTriggerExit(other);
        void OnTriggerEnter(TriggerContact contact)
        {
            if (contact.Self.Collider is { } a && contact.Other.Collider is { } b) OnTriggerEnter(a, b);
        }
        void OnTriggerStay(TriggerContact contact)
        {
            if (contact.Self.Collider is { } a && contact.Other.Collider is { } b) OnTriggerStay(a, b);
        }
        void OnTriggerExit(TriggerContact contact)
        {
            if (contact.Self.Collider is { } a && contact.Other.Collider is { } b) OnTriggerExit(a, b);
        }
    }
}

/// <summary>Gameplay dispatch controls. They do not change physical response or native
/// Box3D shape flags. Existing Iron bodies deliver both transitions and updates by default.</summary>
public static class CollisionEventExtensions
{
    extension(PhysicsBody3D body)
    {
        public bool CollisionEventsEnabled
        {
            get => body.GetMeta("iron_collision_events", true).AsBool();
            set => body.SetMeta("iron_collision_events", value);
        }

        public bool CollisionUpdateEventsEnabled
        {
            get => body.GetMeta("iron_collision_updates", true).AsBool();
            set => body.SetMeta("iron_collision_updates", value);
        }
    }
}

internal sealed partial class ContactListenerState
{
    private readonly record struct Pair(Box3DShapeReference Self, Box3DShapeReference Other);
    private sealed class Overlaps
    {
        internal readonly Dictionary<Pair, TriggerContact> Shapes = new();
        internal readonly Dictionary<ulong, TriggerContact> Objects = new();

        internal void Add(CollisionSource self, CollisionSource other)
        {
            TriggerContact value = new(self, other);
            Shapes.TryAdd(new(self.Shape, other.Shape), value);
            Objects.TryAdd(other.GameObjectId, value);
        }
    }

    // Snapshots store numeric identities only, without retaining scene nodes. A body with many
    // listeners reads its manifolds once per fixed tick. Only imported sensors are enumerated.
    private sealed partial class Snapshot
    {
        internal ulong Tick;
        internal readonly Dictionary<Rid, Dictionary<Pair, Collision>> Bodies = new();
        internal readonly Dictionary<ulong, Overlaps> Sensors = new();
        private bool _readSensors;

        private static CollisionSource Source(CollisionObject3D owner, int index, Box3DShapeReference shape)
        {
            var node = owner is Area3D && owner.IsInGroup("sbox_trigger") ? owner.GetParent() : owner;
            var collider = owner.ShapeOwnerGetOwner(owner.ShapeFindOwner(index)) as CollisionShape3D;
            return new(shape, owner.GetInstanceId(), collider?.GetInstanceId() ?? 0, node.GetInstanceId(), owner is Area3D, 0);
        }

        private static CollisionSource Source(PhysicsBody3D body, Box3DShapeInstance shape, ulong material)
        {
            foreach (int id in body.GetShapeOwners())
            {
                uint owner = (uint)id;
                for (int i = 0; i < body.ShapeOwnerGetShapeCount(owner); ++i)
                {
                    int index = body.ShapeOwnerGetShapeIndex(owner, i);
                    if (Box3D.BodyGetShapeInstance(shape.Body, index) == shape)
                        return Source(body, index, shape) with { MaterialId = material };
                }
            }
            return new(shape, body.GetInstanceId(), 0, body.GetInstanceId(), false, material);
        }

        internal Dictionary<Pair, Collision> Solids(PhysicsBody3D body)
        {
            Rid rid = body.GetRid();
            if (Bodies.TryGetValue(rid, out var result)) return result;
            Bodies.Add(rid, result = new());
            // Mesh contacts may span several manifolds. Report the deepest point, summing
            // every normal impulse rather than sending one notification per triangle.
            foreach (var group in System.Linq.Enumerable.GroupBy(Box3D.BodyGetContactManifolds(rid, 4096), m => m.ContactId))
            {
                float depth = float.PositiveInfinity, impulse = 0;
                Box3DManifoldPoint sample = default;
                Box3DContactManifold best = default;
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
                var a = first ? best.ShapeA : best.ShapeB;
                var b = first ? best.ShapeB : best.ShapeA;
                var id = PhysicsServer3D.BodyGetObjectInstanceId(b.Body);
                if (GodotObject.InstanceFromId(id) is not PhysicsBody3D other) continue;
                var selfSource = Source(body, a, first ? sample.MaterialIdA : sample.MaterialIdB);
                var otherSource = Source(other, b, first ? sample.MaterialIdB : sample.MaterialIdA);
                var position = (sample.AnchorA + sample.AnchorB) * 0.5f;
                var normal = first ? best.Normal : -best.Normal;
                Box3D.BodyTryGetWorldPointVelocity(rid, position, out var va);
                Box3D.BodyTryGetWorldPointVelocity(b.Body, position, out var vb);
                var speed = va - vb;
                result[new(a, b)] = new(selfSource, otherSource, new(position, speed, normal, speed.Dot(normal), impulse));
            }
            return result;
        }

        internal void ReadSensors(SceneTree tree)
        {
            if (_readSensors) return;
            _readSensors = true;
            void Add(CollisionSource a, CollisionSource b)
            {
                if (!Sensors.TryGetValue(a.GameObjectId, out var overlaps))
                    Sensors.Add(a.GameObjectId, overlaps = new());
                overlaps.Add(a, b);
            }

            foreach (var node in tree.GetNodesInGroup("sbox_trigger"))
            {
                if (node is not Area3D area || !area.Monitoring || area.IsQueuedForDeletion()) continue;
                int count = PhysicsServer3D.AreaGetShapeCount(area.GetRid());
                for (int index = 0; index < count; ++index)
                {
                    if (!Box3D.TryGetShapeReference(area.GetRid(), index, out var sensor)) continue;
                    var self = Source(area, index, sensor);
                    foreach (var overlap in Box3D.AreaGetShapeOverlaps(sensor, 65536))
                    {
                        if (GodotObject.InstanceFromId(overlap.ColliderId) is not CollisionObject3D visitor) continue;
                        var other = Source(visitor, overlap.ShapeIndex, overlap.Visitor);
                        if (self.GameObjectId == other.GameObjectId) continue;
                        Add(self, other);
                        Add(other, self);
                    }
                }
            }
        }
    }

    private static readonly ConditionalWeakTable<SceneTree, Snapshot> Frames = new();
    private static readonly Overlaps Empty = new();
    private static readonly Dictionary<Pair, Collision> NoContacts = new();
    private Dictionary<Pair, Collision> _contacts = NoContacts;
    private Overlaps _overlaps = Empty;

    internal void Dispatch(Component component)
    {
        var tree = component.GetTree();
        var tick = Engine.GetPhysicsFrames();
        if (!Frames.TryGetValue(tree, out var frame) || frame.Tick != tick)
        {
            frame = new Snapshot { Tick = tick };
            Frames.AddOrUpdate(tree, frame);
        }
        Dispatch2D(component, frame);
        if (!component.Active) return;
        if (component is Component.ICollisionListener collisions)
        {
            var next = NoContacts;
            bool updates = false;
            for (Node? node = component.GameObject; node != null; node = node.GetParent())
                if (node is PhysicsBody3D body)
                {
                    if (body.CollisionEventsEnabled)
                    {
                        next = frame.Solids(body);
                        updates = body.CollisionUpdateEventsEnabled;
                    }
                    break;
                }
            var previous = _contacts;
            _contacts = next;
            foreach (var (pair, old) in previous)
            {
                if (!component.Active) return;
                if (!next.ContainsKey(pair)) collisions.OnCollisionStop(new CollisionStop(old.Self, old.Other));
            }
            foreach (var (pair, hit) in next)
            {
                if (!component.Active) return;
                if (!previous.ContainsKey(pair)) collisions.OnCollisionStart(hit);
                else if (updates) collisions.OnCollisionUpdate(hit);
            }
        }
        if (component is not Component.ITriggerListener triggers || !component.Active) return;
        frame.ReadSensors(tree);
        var current = Empty;
        for (Node? node = component.GameObject; node != null; node = node.GetParent())
            if (frame.Sensors.TryGetValue(node.GetInstanceId(), out var overlaps)) { current = overlaps; break; }
        var last = _overlaps;
        _overlaps = current;
        foreach (var (pair, old) in last.Shapes)
        {
            if (!component.Active) return;
            if (!current.Shapes.ContainsKey(pair)) triggers.OnTriggerExit(old);
        }
        foreach (var (id, old) in last.Objects)
        {
            if (!component.Active) return;
            if (!current.Objects.ContainsKey(id) && old.Self.Body is { } a && old.Other.GameObject is { } b)
                triggers.OnTriggerExit(a, b);
        }
        foreach (var (id, value) in current.Objects)
        {
            if (!component.Active) return;
            if (value.Self.Body is not { } a || value.Other.GameObject is not { } b) continue;
            if (last.Objects.ContainsKey(id)) triggers.OnTriggerStay(a, b);
            else triggers.OnTriggerEnter(a, b);
        }
        foreach (var (pair, value) in current.Shapes)
        {
            if (!component.Active) return;
            if (last.Shapes.ContainsKey(pair)) triggers.OnTriggerStay(value);
            else triggers.OnTriggerEnter(value);
        }
    }
}
