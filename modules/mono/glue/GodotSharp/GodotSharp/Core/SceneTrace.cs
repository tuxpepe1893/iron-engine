// Scene API adapted from Facepunch Studios' s&box (MIT), 41ce7bed,
// Sandbox.Engine/Scene/Scene/Scene.Trace.cs. Iron queries the active Box3D space.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Godot;

public partial class World3D
{
    /// <summary>Start a Box3D scene query. Execute during the physics tick.</summary>
    public SceneTrace Trace => new(this);
}

/// <summary>One hit per collider. EndPosition tracks the trace origin, HitPosition the contact point.</summary>
public readonly struct SceneTraceResult
{
    public bool Hit { get; }
    public bool StartedSolid { get; }
    public Vector3 StartPosition { get; }
    public Vector3 EndPosition { get; }
    public Vector3 HitPosition { get; }
    public Vector3 Direction { get; }
    public Vector3 Normal { get; }
    public float Fraction { get; }
    public float Distance => StartPosition.DistanceTo(EndPosition);
    public Rid Collider { get; }
    public ulong ColliderId { get; }
    public int ShapeIndex { get; }
    public ulong ShapeGeneration { get; }
    /// <summary>Box3D surface user ID. Initial overlaps use the attachment default.</summary>
    public ulong MaterialId { get; }
    public bool IsTrigger { get; }
    public Node? GameObject => ColliderId == 0 ? null : GodotObject.InstanceFromId(ColliderId) as Node;
    public bool HasTag(string tag) => GameObject?.Tags.Has(tag) == true;

    internal SceneTraceResult(Vector3 from, Vector3 to, Box3DQueryHit? hit = null, bool overlap = false)
    {
        Hit = hit.HasValue;
        StartedSolid = overlap;
        StartPosition = from;
        Direction = (to - from).Normalized();
        Fraction = hit?.Fraction ?? 1;
        EndPosition = from.Lerp(to, Fraction);
        HitPosition = overlap ? from : hit?.Position ?? to;
        Normal = hit?.Normal ?? default;
        Collider = hit?.Collider ?? default;
        ColliderId = hit?.ColliderId ?? 0;
        ShapeIndex = hit?.ShapeIndex ?? -1;
        ShapeGeneration = hit?.ShapeGeneration ?? 0;
        MaterialId = hit?.MaterialId ?? 0;
        IsTrigger = hit?.IsArea ?? false;
    }
}

/// <summary>Immutable world-space trace builder. Each filter further restricts the selected colliders.</summary>
public readonly struct SceneTrace
{
    private readonly World3D _world;
    private Vector3 From { get; init; }
    private Vector3 To { get; init; }
    private Quaternion Rotation { get; init; } = Quaternion.Identity;
    private Vector3 ShapeOffset { get; init; }
    private ulong Mask { get; init; } = ulong.MaxValue;
    private bool Bodies { get; init; } = true;
    private bool Areas { get; init; }
    private Func<Shape3D>? CreateShape { get; init; }
    private Shape3D? BorrowedShape { get; init; }
    private bool SkipStatic { get; init; }
    private bool SkipDynamic { get; init; }
    private bool SkipKeyframed { get; init; }
    private Predicate<Node?>? Accept { get; init; }

    internal SceneTrace(World3D world) => _world = world;

    public SceneTrace FromTo(Vector3 from, Vector3 to)
    {
        if (!from.IsFinite() || !to.IsFinite() || !(to - from).IsFinite())
            throw new ArgumentException("Trace endpoints and motion must be finite.");
        return this with { From = from, To = to };
    }

    public SceneTrace Ray(Vector3 from, Vector3 to) =>
        FromTo(from, to) with { CreateShape = null, BorrowedShape = null, ShapeOffset = default };

    public SceneTrace Sphere(float radius, Vector3 from, Vector3 to) => FromTo(from, to).Radius(radius);
    public SceneTrace Box(Vector3 size, Vector3 from, Vector3 to) => FromTo(from, to).Size(size);
    public SceneTrace Box(Aabb bounds, Vector3 from, Vector3 to) => FromTo(from, to).Size(bounds);

    public SceneTrace Radius(float radius)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(radius);
        if (!float.IsFinite(radius)) throw new ArgumentOutOfRangeException(nameof(radius));
        return this with { CreateShape = () => new SphereShape3D { Radius = radius }, BorrowedShape = null, ShapeOffset = default };
    }

    /// <summary>Full box dimensions in local space.</summary>
    public SceneTrace Size(Vector3 size)
    {
        if (!size.IsFinite() || size.X <= 0 || size.Y <= 0 || size.Z <= 0)
            throw new ArgumentOutOfRangeException(nameof(size));
        return this with { CreateShape = () => new BoxShape3D { Size = size }, BorrowedShape = null, ShapeOffset = default };
    }

    /// <summary>Local box bounds relative to the trace origin. Rotation also rotates the center offset.</summary>
    public SceneTrace Size(Aabb bounds)
    {
        if (!bounds.IsFinite() || !bounds.End.IsFinite()) throw new ArgumentOutOfRangeException(nameof(bounds));
        return Size(bounds.Size) with { ShapeOffset = bounds.GetCenter() };
    }

    /// <summary>Local lower and upper corners relative to the trace origin.</summary>
    public SceneTrace Size(Vector3 mins, Vector3 maxs) => Size(new Aabb(mins, maxs - mins));

    /// <summary>Y-axis capsule with total height including both hemispheres.</summary>
    public SceneTrace Capsule(float height, float radius, Vector3 from, Vector3 to)
    {
        if (!float.IsFinite(radius) || radius <= 0) throw new ArgumentOutOfRangeException(nameof(radius));
        if (!float.IsFinite(height) || height < 2 * radius) throw new ArgumentOutOfRangeException(nameof(height));
        return FromTo(from, to) with
        {
            CreateShape = () => new CapsuleShape3D { Radius = radius, Height = height },
            BorrowedShape = null,
            ShapeOffset = default
        };
    }

    /// <summary>The caller retains ownership of this shape and must keep it alive through execution.</summary>
    public SceneTrace Shape(Shape3D shape, Vector3 from, Vector3 to) =>
        FromTo(from, to) with { CreateShape = null, ShapeOffset = default, BorrowedShape = shape ?? throw new ArgumentNullException(nameof(shape)) };

    public SceneTrace Rotated(Quaternion rotation)
    {
        if (!rotation.IsNormalized()) throw new ArgumentException("Expected a unit quaternion.", nameof(rotation));
        return this with { Rotation = rotation };
    }

    public SceneTrace WithMask(ulong mask) => this with { Mask = mask };
    public SceneTrace HitTriggers() => this with { Bodies = true, Areas = true };
    public SceneTrace HitTriggersOnly() => this with { Bodies = false, Areas = true };

    private SceneTrace Filter(Predicate<Node?> test)
    {
        var previous = Accept;
        return this with { Accept = previous == null ? test : node => previous(node) && test(node) };
    }

    public SceneTrace IgnoreStatic() => this with { SkipStatic = true };
    public SceneTrace IgnoreDynamic() => this with { SkipDynamic = true };
    public SceneTrace IgnoreKeyframed() => this with { SkipKeyframed = true };

    public SceneTrace IgnoreGameObject(Node target) => Filter(node => node != target);
    public SceneTrace IgnoreGameObjectHierarchy(Node target) =>
        Filter(node => node == null || (node != target && !target.IsAncestorOf(node)));
    public SceneTrace WithTag(string tag) => Filter(node => node?.Tags.Has(tag) == true);
    public SceneTrace WithAllTags(params IEnumerable<string> tags)
    {
        string[] snapshot = tags.ToArray();
        return Filter(node => node?.Tags.HasAll(snapshot) == true);
    }
    public SceneTrace WithAnyTags(params IEnumerable<string> tags)
    {
        string[] snapshot = tags.ToArray();
        return Filter(node => node?.Tags.HasAny(snapshot) == true);
    }
    public SceneTrace WithoutTags(params IEnumerable<string> tags)
    {
        string[] snapshot = tags.ToArray();
        return Filter(node => node?.Tags.HasAny(snapshot) != true);
    }

    public SceneTraceResult Run()
    {
        foreach (var hit in Query()) return hit;
        return new(From, To);
    }

    /// <summary>Returns the closest hit on each matching collider in order of increasing travel.</summary>
    public SceneTraceResult[] RunAll() => Query().ToArray();

    private bool MatchesBodyMode(Box3DQueryHit hit)
    {
        // Areas have no body mode. Body RIDs can belong to tile maps, frozen bodies or no node at all.
        if (hit.IsArea || !(SkipStatic || SkipDynamic || SkipKeyframed)) return true;
        return PhysicsServer3D.BodyGetMode(hit.Collider) switch
        {
            PhysicsServer3D.BodyMode.Static => !SkipStatic,
            PhysicsServer3D.BodyMode.Kinematic => !SkipKeyframed,
            PhysicsServer3D.BodyMode.Rigid or PhysicsServer3D.BodyMode.RigidLinear => !SkipDynamic,
            _ => true
        };
    }

    private IEnumerable<SceneTraceResult> Query()
    {
        if (_world == null) throw new InvalidOperationException("Start a trace with World3D.Trace.");
        if (Mask == 0) yield break;
        Rid space = _world.Space;
        using var owned = CreateShape?.Invoke();
        Shape3D? shape = owned ?? BorrowedShape;
        var offset = Rotation * ShapeOffset;
        if (!(From + offset).IsFinite() || !(To + offset).IsFinite())
            throw new InvalidOperationException("Offset trace endpoints must be finite.");
        var transform = new Transform3D(new Basis(Rotation), From + offset);
        var exclude = new Collections.Array<Rid>();
        using var storage = (Collections.Array?)exclude;
        // Casts can skip initial penetration. Page through overlaps before advancing the shape.
        const int batch = 32;
        while (true)
        {
            var overlaps = shape == null
                ? Box3D.SpaceIntersectPoint(space, From, Mask, Bodies, Areas, exclude, batch)
                : Box3D.SpaceOverlapShape(space, shape, transform, Mask, 0, Bodies, Areas, exclude, batch);
            int before = exclude.Count;
            foreach (var hit in overlaps)
            {
                if (exclude.Contains(hit.Collider)) continue;
                exclude.Add(hit.Collider);
                if (!MatchesBodyMode(hit)) continue;
                var result = new SceneTraceResult(From, To, hit, true);
                if (Accept == null || Accept(result.GameObject)) yield return result;
            }
            if (overlaps.Length < batch || exclude.Count == before) break;
        }
        if (From == To) yield break;
        Box3DQueryHit next;
        while (shape == null
            ? Box3D.SpaceIntersectRay(space, From, To, out next, Mask, Bodies, Areas, exclude)
            : Box3D.SpaceCastShape(space, shape, transform, To - From, out next, Mask, 0, Bodies, Areas, exclude))
        {
            if (exclude.Contains(next.Collider)) yield break;
            exclude.Add(next.Collider);
            if (!MatchesBodyMode(next)) continue;
            var result = new SceneTraceResult(From, To, next);
            if (Accept == null || Accept(result.GameObject)) yield return result;
        }
    }
}
