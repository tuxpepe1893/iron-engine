// Scene API adapted from Facepunch Studios' s&box (MIT), 41ce7bed,
// Sandbox.Engine/Scene/Scene/Scene.Trace.cs. Iron queries the active Box2D space.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Godot;

public partial class World2D
{
    /// <summary>Start a Box2D scene query. Execute during the physics tick.</summary>
    public SceneTrace2DQuery Trace => new(this);
}

/// <summary>One hit per collider. EndPosition tracks the trace origin, HitPosition the contact point.</summary>
public readonly struct SceneTrace2DResult
{
    public bool Hit { get; }
    public bool StartedSolid { get; }
    public Vector2 StartPosition { get; }
    public Vector2 EndPosition { get; }
    public Vector2 HitPosition { get; }
    public Vector2 Direction { get; }
    public Vector2 Normal { get; }
    public float Fraction { get; }
    public float Distance => StartPosition.DistanceTo(EndPosition);
    public Rid Collider { get; }
    public ulong ColliderId { get; }
    public int ShapeIndex { get; }
    public ulong ShapeGeneration { get; }
    public bool IsTrigger { get; }
    public Node? GameObject => ColliderId == 0 ? null : GodotObject.InstanceFromId(ColliderId) as Node;
    public bool HasTag(string tag) => GameObject?.Tags.Has(tag) == true;

    internal SceneTrace2DResult(Vector2 from, Vector2 to, Box2DQueryHit? hit = null, bool overlap = false)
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
        IsTrigger = hit?.IsArea ?? false;
    }
}

/// <summary>Immutable world-space trace builder. Each filter further restricts the selected colliders.</summary>
public readonly struct SceneTrace2DQuery
{
    private readonly World2D _world;
    private Vector2 From { get; init; }
    private Vector2 To { get; init; }
    private float Rotation { get; init; }
    private Vector2 ShapeOffset { get; init; }
    private ulong Mask { get; init; } = ulong.MaxValue;
    private bool Bodies { get; init; } = true;
    private bool Areas { get; init; }
    private Func<Shape2D>? CreateShape { get; init; }
    private Shape2D? BorrowedShape { get; init; }
    private bool SkipStatic { get; init; }
    private bool SkipDynamic { get; init; }
    private bool SkipKeyframed { get; init; }
    private Predicate<Node?>? Accept { get; init; }

    internal SceneTrace2DQuery(World2D world) => _world = world;

    public SceneTrace2DQuery FromTo(Vector2 from, Vector2 to)
    {
        if (!from.IsFinite() || !to.IsFinite() || !(to - from).IsFinite())
            throw new ArgumentException("Trace endpoints and motion must be finite.");
        return this with { From = from, To = to };
    }

    public SceneTrace2DQuery Ray(Vector2 from, Vector2 to) =>
        FromTo(from, to) with { CreateShape = null, BorrowedShape = null, ShapeOffset = default };

    public SceneTrace2DQuery Circle(float radius, Vector2 from, Vector2 to) => FromTo(from, to).Radius(radius);
    public SceneTrace2DQuery Box(Vector2 size, Vector2 from, Vector2 to) => FromTo(from, to).Size(size);
    public SceneTrace2DQuery Box(Rect2 bounds, Vector2 from, Vector2 to) => FromTo(from, to).Size(bounds);

    public SceneTrace2DQuery Radius(float radius)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(radius);
        if (!float.IsFinite(radius)) throw new ArgumentOutOfRangeException(nameof(radius));
        return this with { CreateShape = () => new CircleShape2D { Radius = radius }, BorrowedShape = null, ShapeOffset = default };
    }

    /// <summary>Full box dimensions in local space.</summary>
    public SceneTrace2DQuery Size(Vector2 size)
    {
        if (!size.IsFinite() || size.X <= 0 || size.Y <= 0)
            throw new ArgumentOutOfRangeException(nameof(size));
        return this with { CreateShape = () => new RectangleShape2D { Size = size }, BorrowedShape = null, ShapeOffset = default };
    }

    /// <summary>Local box bounds relative to the trace origin. Rotation also rotates the center offset.</summary>
    public SceneTrace2DQuery Size(Rect2 bounds)
    {
        if (!bounds.IsFinite() || !bounds.End.IsFinite()) throw new ArgumentOutOfRangeException(nameof(bounds));
        return Size(bounds.Size) with { ShapeOffset = bounds.GetCenter() };
    }

    /// <summary>Local lower and upper corners relative to the trace origin.</summary>
    public SceneTrace2DQuery Size(Vector2 mins, Vector2 maxs) => Size(new Rect2(mins, maxs - mins));

    /// <summary>Y-axis capsule with total height including both hemispheres.</summary>
    public SceneTrace2DQuery Capsule(float height, float radius, Vector2 from, Vector2 to)
    {
        if (!float.IsFinite(radius) || radius <= 0) throw new ArgumentOutOfRangeException(nameof(radius));
        if (!float.IsFinite(height) || height < 2 * radius) throw new ArgumentOutOfRangeException(nameof(height));
        return FromTo(from, to) with
        {
            CreateShape = () => new CapsuleShape2D { Radius = radius, Height = height },
            BorrowedShape = null,
            ShapeOffset = default
        };
    }

    /// <summary>The caller retains ownership of this shape and must keep it alive through execution.</summary>
    public SceneTrace2DQuery Shape(Shape2D shape, Vector2 from, Vector2 to) =>
        FromTo(from, to) with { CreateShape = null, ShapeOffset = default, BorrowedShape = shape ?? throw new ArgumentNullException(nameof(shape)) };

    /// <summary>Rotate a swept shape by an angle in radians about its local origin.</summary>
    public SceneTrace2DQuery Rotated(float rotation)
    {
        if (!float.IsFinite(rotation)) throw new ArgumentOutOfRangeException(nameof(rotation));
        return this with { Rotation = rotation };
    }

    public SceneTrace2DQuery WithMask(ulong mask) => this with { Mask = mask };
    public SceneTrace2DQuery HitTriggers() => this with { Bodies = true, Areas = true };
    public SceneTrace2DQuery HitTriggersOnly() => this with { Bodies = false, Areas = true };

    private SceneTrace2DQuery Filter(Predicate<Node?> test)
    {
        var previous = Accept;
        return this with { Accept = previous == null ? test : node => previous(node) && test(node) };
    }

    public SceneTrace2DQuery IgnoreStatic() => this with { SkipStatic = true };
    public SceneTrace2DQuery IgnoreDynamic() => this with { SkipDynamic = true };
    public SceneTrace2DQuery IgnoreKeyframed() => this with { SkipKeyframed = true };

    public SceneTrace2DQuery IgnoreGameObject(Node target) => Filter(node => node != target);
    public SceneTrace2DQuery IgnoreGameObjectHierarchy(Node target) =>
        Filter(node => node == null || (node != target && !target.IsAncestorOf(node)));
    public SceneTrace2DQuery WithTag(string tag) => Filter(node => node?.Tags.Has(tag) == true);
    public SceneTrace2DQuery WithAllTags(params IEnumerable<string> tags)
    {
        string[] snapshot = tags.ToArray();
        return Filter(node => node?.Tags.HasAll(snapshot) == true);
    }
    public SceneTrace2DQuery WithAnyTags(params IEnumerable<string> tags)
    {
        string[] snapshot = tags.ToArray();
        return Filter(node => node?.Tags.HasAny(snapshot) == true);
    }
    public SceneTrace2DQuery WithoutTags(params IEnumerable<string> tags)
    {
        string[] snapshot = tags.ToArray();
        return Filter(node => node?.Tags.HasAny(snapshot) != true);
    }

    public SceneTrace2DResult Run()
    {
        foreach (var hit in Query()) return hit;
        return new(From, To);
    }

    /// <summary>Returns the closest hit on each matching collider in order of increasing travel.</summary>
    public SceneTrace2DResult[] RunAll() => Query().ToArray();

    private bool MatchesBodyMode(Box2DQueryHit hit)
    {
        // Areas have no body mode. Body RIDs can belong to tile maps, frozen bodies or no node at all.
        if (hit.IsArea || !(SkipStatic || SkipDynamic || SkipKeyframed)) return true;
        return PhysicsServer2D.BodyGetMode(hit.Collider) switch
        {
            PhysicsServer2D.BodyMode.Static => !SkipStatic,
            PhysicsServer2D.BodyMode.Kinematic => !SkipKeyframed,
            PhysicsServer2D.BodyMode.Rigid or PhysicsServer2D.BodyMode.RigidLinear => !SkipDynamic,
            _ => true
        };
    }

    private IEnumerable<SceneTrace2DResult> Query()
    {
        if (_world == null) throw new InvalidOperationException("Start a trace with World2D.Trace.");
        if (Mask == 0) yield break;
        Rid space = _world.Space;
        using var owned = CreateShape?.Invoke();
        Shape2D? shape = owned ?? BorrowedShape;
        var offset = ShapeOffset.Rotated(Rotation);
        if (!(From + offset).IsFinite() || !(To + offset).IsFinite())
            throw new InvalidOperationException("Offset trace endpoints must be finite.");
        // Overlap at the starting pose first. A nonzero Motion would test the entire swept volume.
        using var parameters = shape == null ? null : new PhysicsShapeQueryParameters2D
        {
            Shape = shape,
            Transform = new Transform2D(Rotation, From + offset),
            CollideWithBodies = Bodies,
            CollideWithAreas = Areas
        };
        var exclude = new Collections.Array<Rid>();
        using var storage = (Collections.Array?)exclude;
        // Casts can skip initial penetration. Page through overlaps before advancing the shape.
        const int batch = 32;
        while (true)
        {
            if (parameters != null) parameters.Exclude = exclude;
            var overlaps = parameters == null
                ? Box2D.SpaceIntersectPoint(space, From, Mask, Bodies, Areas, exclude, batch)
                : Box2D.SpaceIntersectShape(space, parameters, Mask, batch);
            int before = exclude.Count;
            foreach (var hit in overlaps)
            {
                if (exclude.Contains(hit.Collider)) continue;
                exclude.Add(hit.Collider);
                if (!MatchesBodyMode(hit)) continue;
                var result = new SceneTrace2DResult(From, To, hit, true);
                if (Accept == null || Accept(result.GameObject)) yield return result;
            }
            if (overlaps.Length < batch || exclude.Count == before) break;
        }
        if (From == To) yield break;
        if (parameters != null) parameters.Motion = To - From;
        while (true)
        {
            // The native setter copies the exclusion list. Refresh it for every nearest-hit cast.
            if (parameters != null) parameters.Exclude = exclude;
            Box2DQueryHit next;
            bool found = parameters == null
                ? Box2D.SpaceIntersectRay(space, From, To, out next, Mask, Bodies, Areas, exclude)
                : Box2D.SpaceCastShape(space, parameters, out next, Mask);
            if (!found) yield break;
            if (exclude.Contains(next.Collider)) yield break;
            exclude.Add(next.Collider);
            if (!MatchesBodyMode(next)) continue;
            var result = new SceneTrace2DResult(From, To, next);
            if (Accept == null || Accept(result.GameObject)) yield return result;
        }
    }
}
