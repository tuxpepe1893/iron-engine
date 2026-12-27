namespace Godot;

public enum BoxWorldExecutionMode { Native = 0, ManagedSerial = 1 }

/// <summary>State of a native physics capture and its separate replay world.
/// Frame counts completed simulation steps. Body indices are local to the current frame.</summary>
public readonly record struct BoxRecordingInfo(bool Recording, int Bytes, int Frame, int Frames,
    bool AtEnd, bool Diverged, int DivergeFrame, int Bodies, int Queries)
{
    internal static bool Read(Variant result, out BoxRecordingInfo info)
    {
        using var data = result.AsGodotDictionary();
        info = default;
        if (data.Count == 0) return false;
        info = new(data["recording"].AsBool(), data["bytes"].AsInt32(), data["frame"].AsInt32(),
            data["frames"].AsInt32(), data["at_end"].AsBool(), data["diverged"].AsBool(),
            data["diverge_frame"].AsInt32(), data["bodies"].AsInt32(), data["queries"].AsInt32());
        return true;
    }
}

/// <summary>The recorded operation, with shared values for the two native replay formats.</summary>
public enum BoxReplayQueryType
{
    OverlapAabb = 0, OverlapShape = 1, CastRay = 2, CastShape = 3,
    CollideMover = 4, CastRayClosest = 5, CastMover = 6
}

/// <summary>One query in a replay frame. Coordinates are in world pixels.
/// Only ray and shape casts supply geometry for individual hits.</summary>
public readonly record struct Box2DReplayQuery(BoxReplayQueryType Type, ulong CategoryBits, ulong MaskBits,
    Rect2 Bounds, Vector2 Origin, Vector2 Translation, int HitCount)
{
    public bool HasHitGeometry => Type is BoxReplayQueryType.CastRay or BoxReplayQueryType.CastRayClosest or BoxReplayQueryType.CastShape;
}

/// <summary>ShapeId is an opaque identifier in the replay world. It can outlive its shape.
/// Point, Normal and Fraction are zero when the query supplies only shape identity.</summary>
public readonly record struct Box2DReplayQueryHit(ulong ShapeId, Vector2 Point, Vector2 Normal, float Fraction);

/// <summary>One query in a replay frame. Coordinates are in world metres.
/// Only ray and shape casts supply geometry for individual hits.</summary>
public readonly record struct Box3DReplayQuery(BoxReplayQueryType Type, ulong CategoryBits, ulong MaskBits,
    Aabb Bounds, Vector3 Origin, Vector3 Translation, int HitCount, ulong Id, string Name, ulong Key)
{
    public bool HasHitGeometry => Type is BoxReplayQueryType.CastRay or BoxReplayQueryType.CastRayClosest or BoxReplayQueryType.CastShape;
}

/// <summary>ShapeId is an opaque identifier in the replay world. It can outlive its shape.
/// Point, Normal and Fraction are zero when the query supplies only shape identity.</summary>
public readonly record struct Box3DReplayQueryHit(ulong ShapeId, Vector3 Point, Vector3 Normal, float Fraction);

/// <summary>Per-attachment event requests. Contacts and hits use either participant's request.
/// Sensors controls whether areas can detect the body attachment, including for area effects.</summary>
public readonly record struct BoxShapeEvents(bool Contacts, bool Hits, bool Sensors);

public readonly struct BoxCollisionFilter
{
    public ulong CategoryBits { get; }
    public ulong MaskBits { get; }
    public int GroupIndex { get; }
    public BoxCollisionFilter(ulong categoryBits, ulong maskBits, int groupIndex = 0)
    { CategoryBits = categoryBits; MaskBits = maskBits; GroupIndex = groupIndex; }
}

/// <summary>One attachment hit. Position is in world pixels, normal is a world direction and
/// fraction is relative to the whole motion. ShapeGeneration survives attachment index changes.</summary>
public readonly record struct Box2DCastHit(Rid Collider, ulong ColliderId, int ShapeIndex, ulong ShapeGeneration,
    bool IsArea, Vector2 Position, Vector2 Normal, float Fraction, ulong MaterialId)
{
    /// <summary>Zero-based terrain edge in path order, or -1 for other shapes.</summary>
    public int SegmentIndex { get; init; } = -1;
}

public readonly struct Box2DQueryHit
{
    public Rid Collider { get; }
    public ulong ColliderId { get; }
    public int ShapeIndex { get; }
    public ulong ShapeGeneration { get; }
    public bool IsArea { get; }
    public Vector2 Position { get; }
    public Vector2 Normal { get; }
    public float Fraction { get; }
    /// <summary>Zero-based terrain edge in path order, or -1 for other shapes.</summary>
    public int SegmentIndex { get; }
    internal Box2DQueryHit(Collections.Dictionary data, bool ray)
    {
        Collider = data["rid"].AsRid(); ColliderId = data["collider_id"].AsUInt64();
        ShapeIndex = data["shape"].AsInt32(); ShapeGeneration = data["generation"].AsUInt64();
        IsArea = data["is_area"].AsBool();
        SegmentIndex = data["segment_index"].AsInt32();
        Position = ray ? data["position"].AsVector2() : default;
        Normal = ray ? data["normal"].AsVector2() : default;
        Fraction = ray ? data["fraction"].AsSingle() : 0;
    }
}


/// <summary>One native ray or shape sweep hit. Position and normal are in world space. Fraction
/// is relative to the entire motion. TriangleIndex and ChildIndex are the native subshape indices
/// when applicable. ShapeGeneration identifies the attachment across index changes.</summary>
public readonly record struct Box3DCastHit(Rid Collider, ulong ColliderId, int ShapeIndex, ulong ShapeGeneration,
    bool IsArea, Vector3 Position, Vector3 Normal, float Fraction, ulong MaterialId, int TriangleIndex, int ChildIndex);

public readonly struct Box3DQueryHit
{
    public Rid Collider { get; }
    public ulong ColliderId { get; }
    public int ShapeIndex { get; }
    public ulong ShapeGeneration { get; }
    public bool IsArea { get; }
    public Vector3 Position { get; }
    public Vector3 Normal { get; }
    public float Fraction { get; }
    /// <summary>Box3D surface user ID. Initial overlaps use the attachment default.</summary>
    public ulong MaterialId { get; }
    internal Box3DQueryHit(Collections.Dictionary data, bool ray)
    {
        Collider = data["rid"].AsRid(); ColliderId = data["collider_id"].AsUInt64();
        ShapeIndex = data["shape"].AsInt32(); ShapeGeneration = data["generation"].AsUInt64();
        IsArea = data["is_area"].AsBool();
        Position = ray ? data["position"].AsVector3() : default;
        MaterialId = data["material_id"].AsUInt64();
        Normal = ray ? data["normal"].AsVector3() : default;
        Fraction = ray ? data["fraction"].AsSingle() : 0;
    }
}


/// <summary>Box2D surface coefficients for an individual attachment. TangentSpeed is in pixels per
/// second along the contact tangent. On a horizontal floor, positive speed carries objects left.
/// MaterialId is copied to contact hit events. CustomColor is the native debug draw color.</summary>
public readonly record struct Box2DSurfaceMaterial(float Friction, float Restitution,
    float RollingResistance = 0, float TangentSpeed = 0, ulong MaterialId = 0, uint CustomColor = 0);

/// <summary>Mixed contact coefficients for one unordered pair of 64-bit surface material IDs.</summary>
public readonly record struct Box2DMaterialPair(float Friction, float Restitution);

/// <summary>A Box2D contact point. The point ID is local to a contact. The anchors are each
/// body's estimate of the world contact position in pixels. Negative separation means overlap.
/// Impulses are in mass times pixels per second. TotalNormalImpulse includes all substeps
/// and restitution. A speculative point need not have applied an impulse.</summary>
public readonly record struct Box2DManifoldPoint(int Id, bool Persisted, Vector2 AnchorA, Vector2 AnchorB,
    float Separation, float NormalImpulse, float TangentImpulse, float TotalNormalImpulse);

/// <summary>A snapshot of a native fixture pair, ordered by Box2D regardless of which side was
/// queried. Normal points from A to B. ContactId tracks the pair within its current space while
/// it exists. RollingImpulse uses mass times squared pixels per second.</summary>
public readonly record struct Box2DContactManifold(ulong ContactId, Box2DShapeInstance ShapeA, Box2DShapeInstance ShapeB,
    ulong MaterialIdA, ulong MaterialIdB, Vector2 Normal, float RollingImpulse, Box2DManifoldPoint[] Points);

/// <summary>One solid fixture pair in the last completed Box2D step. ContactId matches
/// Box2DContactManifold within Space. BeginStep distinguishes successive touches if a contact separates and
/// touches again. The shapes, object instance IDs and base material IDs are captured at begin.
/// An attachment or object may have been removed by the time a snapshot is read.</summary>
public readonly record struct Box2DContactPair(Rid Space, ulong ContactId, ulong BeginStep,
    Box2DShapeInstance ShapeA, Box2DShapeInstance ShapeB, ulong InstanceIdA, ulong InstanceIdB,
    ulong MaterialIdA, ulong MaterialIdB);

/// <summary>One transition in a space's contact state. Began is true on entry and false on exit.
/// Step counts completed physics steps in that space, starting at one.</summary>
public readonly record struct Box2DContactEvent(ulong Step, bool Began, Box2DContactPair Pair);

public readonly struct Box2DContactHitEvent
{
    public Box2DShapeInstance ShapeA { get; }
    public Box2DShapeInstance ShapeB { get; }
    public Vector2 Point { get; }
    public Vector2 Normal { get; }
    public float ApproachSpeed { get; }
    public ulong MaterialIdA { get; }
    public ulong MaterialIdB { get; }
    /// <summary>Low 32 bits of MaterialIdA for compatibility.</summary>
    public int MaterialA => unchecked((int)MaterialIdA);
    /// <summary>Low 32 bits of MaterialIdB for compatibility.</summary>
    public int MaterialB => unchecked((int)MaterialIdB);
    internal Box2DContactHitEvent(Collections.Dictionary data)
    {
        ShapeA = new(data["body_a"].AsRid(), data["generation_a"].AsUInt64());
        ShapeB = new(data["body_b"].AsRid(), data["generation_b"].AsUInt64());
        Point = data["point"].AsVector2(); Normal = data["normal"].AsVector2();
        ApproachSpeed = data["approach_speed"].AsSingle();
        MaterialIdA = data["material_a"].AsUInt64(); MaterialIdB = data["material_b"].AsUInt64();
    }
}

/// <summary>One solid shape pair in the last completed Box3D step. Space and ContactId match
/// Box3DContactManifold. BeginStep distinguishes successive touches if a contact separates and
/// touches again. The shapes, object instance IDs and base material IDs are captured at begin.
/// An attachment or object may have been removed by the time a snapshot is read.</summary>
public readonly record struct Box3DContactPair(Rid Space, ulong ContactId, ulong BeginStep,
    Box3DShapeInstance ShapeA, Box3DShapeInstance ShapeB, ulong InstanceIdA, ulong InstanceIdB,
    ulong MaterialIdA, ulong MaterialIdB);

/// <summary>One transition in a space's contact state. Began is true on entry and false on exit.
/// Step counts completed physics steps in that space, starting at one.</summary>
public readonly record struct Box3DContactEvent(ulong Step, bool Began, Box3DContactPair Pair);

public readonly struct Box3DContactHitEvent
{
    public Box3DShapeInstance ShapeA { get; }
    public Box3DShapeInstance ShapeB { get; }
    public Vector3 Point { get; }
    public Vector3 Normal { get; }
    public float ApproachSpeed { get; }
    public ulong MaterialA { get; }
    public ulong MaterialB { get; }
    internal Box3DContactHitEvent(Collections.Dictionary data)
    {
        ShapeA = new(data["body_a"].AsRid(), data["generation_a"].AsUInt64());
        ShapeB = new(data["body_b"].AsRid(), data["generation_b"].AsUInt64());
        Point = data["point"].AsVector3(); Normal = data["normal"].AsVector3();
        ApproachSpeed = data["approach_speed"].AsSingle();
        MaterialA = data["material_a"].AsUInt64(); MaterialB = data["material_b"].AsUInt64();
    }
}

public readonly struct Box2DShapeInstance : System.IEquatable<Box2DShapeInstance>
{
    public Rid Body { get; }
    public ulong Generation { get; }
    internal Box2DShapeInstance(Rid body, ulong generation) { Body = body; Generation = generation; }
    public bool Equals(Box2DShapeInstance other) => Body == other.Body && Generation == other.Generation;
    public override bool Equals(object obj) => obj is Box2DShapeInstance other && Equals(other);
    public override int GetHashCode() => System.HashCode.Combine(Body, Generation);
    public static bool operator ==(Box2DShapeInstance a, Box2DShapeInstance b) => a.Equals(b);
    public static bool operator !=(Box2DShapeInstance a, Box2DShapeInstance b) => !a.Equals(b);
}

/// <summary>A specific attachment on a Box3D body or area. The generation survives index shifts
/// and shape rebuilds. Removing the attachment invalidates the reference.</summary>
public readonly record struct Box3DShapeReference(Rid Owner, ulong Generation)
{
    public static implicit operator Box3DShapeReference(Box3DShapeInstance instance) => new(instance.Body, instance.Generation);
}

/// <summary>World-space nearest point and distance. Solid interiors return the query point and zero
/// distance. Concave polygons and height maps are surfaces and always report Inside as false.</summary>
public readonly record struct Box3DShapePoint(bool Inside, Vector3 ClosestPoint, float Distance);

/// <summary>Direct shape intersection in world space. Fraction is measured along the input segment.
/// The three indices and iteration count are native metadata and depend on shape type.</summary>
public readonly record struct Box3DShapeRayHit(Vector3 Position, Vector3 Normal, float Fraction,
    int Iterations, int TriangleIndex, int ChildIndex, int MaterialIndex)
{
    /// <summary>Full user material ID of the intersected surface, including triangle overrides.</summary>
    public ulong MaterialId { get; init; }
}

/// <summary>Closest hit on a body at a supplied pose. Position and normal are in world space.
/// Fraction is relative to the full segment. MaterialId is the native surface ID at the hit,
/// including per-triangle overrides where supported.</summary>
public readonly record struct Box3DBodyCastHit(Box3DShapeInstance Shape, ulong ColliderId, int ShapeIndex,
    Vector3 Position, Vector3 Normal, float Fraction, int TriangleIndex, ulong MaterialId, int Iterations);

/// <summary>One directional overlap. Both attachments, their owners' instance IDs and the
/// visitor type are captured at entry. The references survive shape index shifts, but their
/// attachments or owners may have been removed by the time an exit is read.</summary>
public readonly record struct Box3DSensorPair(Rid Space, ulong BeginStep,
    Box3DShapeReference Sensor, Box3DShapeReference Visitor, ulong AreaInstanceId,
    ulong VisitorInstanceId, bool VisitorIsArea);

/// <summary>One sensor entry (Began) or exit. Step counts completed steps from one in Pair.Space.</summary>
public readonly record struct Box3DSensorEvent(ulong Step, bool Began, Box3DSensorPair Pair);

/// <summary>One overlapping body or area attachment. Visitor remains usable for direct shape queries
/// after index shifts. ShapeIndex is the current index at the time of the overlap query.</summary>
public readonly record struct Box3DSensorOverlap(Box3DShapeReference Visitor, ulong ColliderId, int ShapeIndex, bool IsArea);

/// <summary>Native feature that generated a mesh contact.</summary>
public enum Box3DTriangleFeature
{
    None, TriangleFace, HullFace, Edge1, Edge2, Edge3, Vertex1, Vertex2, Vertex3
}

/// <summary>Native mesh contact diagnostics. Snapped indicates a normal aligned to the triangle.</summary>
[System.Flags]
public enum Box3DMeshContactFlags
{
    None = 0, HullFace = 1, Snapped = 2, Deep = 4
}

/// <summary>A point from a native Box3D manifold. AnchorA and AnchorB estimate the world position
/// in meters from each body's center of mass. Negative Separation means penetration. NormalImpulse
/// is from the final substep and TotalNormalImpulse includes all substeps and restitution, in N·s.
/// NormalVelocity is pre-solve speed in m/s, negative for approach, and requires hit events.
/// Use Id and TriangleIndex together to match persisted points within a contact.</summary>
public readonly record struct Box3DManifoldPoint(uint Id, bool Persisted, Vector3 AnchorA, Vector3 AnchorB,
    float Separation, float NormalImpulse, float TotalNormalImpulse, float NormalVelocity, int TriangleIndex,
    Box3DTriangleFeature TriangleFeature, Box3DMeshContactFlags MeshFlags)
{
    /// <summary>Effective user material IDs at this point, including the mesh triangle slot.</summary>
    public ulong MaterialIdA { get; init; }
    public ulong MaterialIdB { get; init; }
}

/// <summary>Snapshot of one Box3D manifold. ContactId identifies a touching pair within Space for
/// the contact lifetime. Multiple mesh manifolds share this ID. ManifoldIndex is local to this
/// snapshot. Normal points from ShapeA to ShapeB regardless of which side was queried. Material
/// IDs are the current base surface identifiers. FrictionImpulse is in N·s, RollingImpulse and
/// TwistImpulse in N·m·s. These three impulses describe the final substep.</summary>
public readonly record struct Box3DContactManifold(Rid Space, ulong ContactId, int ManifoldIndex,
    Box3DShapeInstance ShapeA, Box3DShapeInstance ShapeB, ulong MaterialIdA, ulong MaterialIdB,
    Vector3 Normal, Vector3 FrictionImpulse, Vector3 RollingImpulse, float TwistImpulse, Box3DManifoldPoint[] Points);

/// <summary>Box2D collision settings for a single body. Smaller nonnegative SafetyFactor values
/// trigger continuous collision tests sooner when the space has continuous collision enabled.
/// Box2D recommends 0.01 to 0.5. AllowFastRotation bypasses the usual angular speed cap for
/// axially symmetric objects such as wheels. EnableContactRecycling affects new contacts only.</summary>
public readonly record struct Box2DCollisionTuning(float SafetyFactor, bool AllowFastRotation = false, bool EnableContactRecycling = true)
{
    /// <summary>Creates the native defaults. Use new Box2DCollisionTuning() to restore them.</summary>
    public Box2DCollisionTuning() : this(.5f) { }
}

/// <summary>Current collision tuning and the separate Godot continuous collision (bullet) flag.
/// Live indicates that the native body was queried. Detached bodies report stored settings.</summary>
public readonly record struct Box2DCollisionState(Box2DCollisionTuning Tuning, bool Bullet, bool Live);

/// <summary>Strongest interacting contact point in a predicted step. Shape is on the tracked body.
/// Normal points from Collider toward Shape. Point is in world pixels, NormalImpulse in kg·px/s
/// and MaterialId identifies the opposing fixture. Attachment identities refer to the live space.</summary>
public readonly record struct Box2DPredictedContact(Box2DShapeInstance Shape, Box2DShapeInstance Collider,
    Vector2 Point, Vector2 Normal, float NormalImpulse, ulong MaterialId);

/// <summary>End of one simulated step. Time is elapsed seconds. Transform excludes scale and skew.
/// Velocities are in pixels per second and radians per second. Contact is null during free travel.</summary>
public readonly record struct Box2DTrajectorySample(float Time, Transform2D Transform, Vector2 LinearVelocity,
    float AngularVelocity, bool Awake, Box2DPredictedContact? Contact);

/// <summary>Native Box2D motion snapshot. The rigid transform excludes scale and skew.
/// Centers are in pixels. LinearVelocity is the world velocity of the center of mass in
/// pixels per second. AngularVelocity is in radians per second. Inertia uses squared pixels.
/// Damping and gravity scale are the current solver values after any overrides.</summary>
public readonly record struct Box2DMotionState(Transform2D Transform, Vector2 LinearVelocity, float AngularVelocity,
    Vector2 LocalCenter, Vector2 WorldCenter, float Mass, float Inertia, float LinearDamping, float AngularDamping,
    float GravityScale, bool FixedRotation, bool SleepEnabled, bool Awake);

/// <summary>World bounds including broad-phase padding, center of mass and motion extents
/// in pixels. MaxExtent is measured from the center of mass. MaxExtentOrigin is a conservative
/// radius from the body origin. MinExtent times SafetyFactor is the threshold for continuous
/// collision checks on dynamic bodies.</summary>
public readonly record struct Box2DMotionBounds(Rect2 Bounds, Vector2 WorldCenter, float MinExtent,
    float MaxExtent, float MaxExtentOrigin);

/// <summary>Box3D collision settings for a single body. Smaller nonnegative SafetyFactor values
/// trigger continuous collision tests sooner when the space has continuous collision enabled.
/// Box3D recommends 0.01 to 0.5. AllowFastRotation bypasses the usual angular speed cap for
/// axially symmetric objects such as wheels. EnableContactRecycling affects new contacts only.</summary>
public readonly record struct Box3DCollisionTuning(float SafetyFactor, bool AllowFastRotation = false, bool EnableContactRecycling = true)
{
    /// <summary>Creates the native defaults. Use new Box3DCollisionTuning() to restore them.</summary>
    public Box3DCollisionTuning() : this(.5f) { }
}

/// <summary>Current collision tuning and the separate Godot continuous collision (bullet) flag.
/// Live indicates that the native body was queried. Detached bodies report stored settings.</summary>
public readonly record struct Box3DCollisionState(Box3DCollisionTuning Tuning, bool Bullet, bool Live);

/// <summary>Live rigid solver pose and center-of-mass motion in world space, in meters and radians
/// per second. LocalCenter is relative to the body origin. Inertia is the full local inertia
/// tensor about the center of mass in kg·m². Mass is in kg. Damping and gravity scale are the
/// values used by the solver, including overrides for custom integration.</summary>
public readonly record struct Box3DMotionState(Transform3D Transform, Vector3 LinearVelocity,
    Vector3 AngularVelocity, Vector3 LocalCenter, Vector3 WorldCenter, float Mass, Basis Inertia,
    float LinearDamping, float AngularDamping, float GravityScale, bool FixedRotation, bool SleepEnabled, bool Awake);

/// <summary>Aggregate world bounds including broad-phase padding, world center of mass, and native
/// motion extents in meters. MaxExtent and MaxExtentOrigin use body-local axes relative to the
/// center of mass and the body origin respectively. MinExtent times SafetyFactor is the body's
/// motion threshold for continuous collision checks.</summary>
public readonly record struct Box3DMotionBounds(Aabb Bounds, Vector3 WorldCenter, float MinExtent,
    Vector3 MaxExtent, Vector3 MaxExtentOrigin);

/// <summary>Mixed contact coefficients for one unordered pair of 64-bit surface material IDs.</summary>
public readonly record struct Box3DMaterialPair(float Friction, float Restitution);

/// <summary>Mass properties of one Box3D attachment before scaling to the body's explicit mass.
/// Density is in kg/m³, mass in kg, Center is body-local in meters, and Inertia is the local
/// tensor about this attachment's center in kg·m². Only Density is available when Live is false.</summary>
public readonly record struct Box3DShapeMassData(float Density, float Mass, Vector3 Center, Basis Inertia, bool Live);

/// <summary>Box3D base surface for one body attachment. Use nonnegative finite coefficients, usually
/// from zero to one. TangentVelocity is conveyor speed in meters per second in the body's local axes
/// (attachment transforms are baked into geometry). Contacts project it onto the tangent plane.
/// UserMaterialId is carried by hit events. CustomColor packs native debug RGB in the low 24 bits
/// and an optional Box3D preset in the high byte. Zero uses automatic debug coloring.</summary>
public readonly record struct Box3DSurfaceMaterial(float Friction, float Restitution = 0, float RollingResistance = 0,
    Vector3 TangentVelocity = default, ulong UserMaterialId = 0, uint CustomColor = 0);

/// <summary>Effective material, whether this attachment overrides the body defaults and whether
/// the readback came from a live native shape. Detached or disabled instances use cached settings.</summary>
public readonly record struct Box3DSurfaceState(Box3DSurfaceMaterial Material, bool Overridden, bool Live);

public readonly struct Box3DShapeInstance : System.IEquatable<Box3DShapeInstance>
{
    public Rid Body { get; }
    public ulong Generation { get; }
    internal Box3DShapeInstance(Rid body, ulong generation) { Body = body; Generation = generation; }
    public bool Equals(Box3DShapeInstance other) => Body == other.Body && Generation == other.Generation;
    public override bool Equals(object obj) => obj is Box3DShapeInstance other && Equals(other);
    public override int GetHashCode() => System.HashCode.Combine(Body, Generation);
    public static bool operator ==(Box3DShapeInstance a, Box3DShapeInstance b) => a.Equals(b);
    public static bool operator !=(Box3DShapeInstance a, Box3DShapeInstance b) => !a.Equals(b);
}

/// <summary>Phase timings for the last Box3D step in milliseconds. Phases may overlap.</summary>
public readonly struct Box3DWorldProfile
{
    public float Step { get; }
    public float Pairs { get; }
    public float Collide { get; }
    public float Solve { get; }
    public float SolverSetup { get; }
    public float Constraints { get; }
    public float PrepareConstraints { get; }
    public float IntegrateVelocities { get; }
    public float WarmStart { get; }
    public float SolveImpulses { get; }
    public float IntegratePositions { get; }
    public float RelaxImpulses { get; }
    public float Restitution { get; }
    public float StoreImpulses { get; }
    public float SplitIslands { get; }
    public float Transforms { get; }
    public float SensorHits { get; }
    public float JointEvents { get; }
    public float HitEvents { get; }
    public float Refit { get; }
    public float Bullets { get; }
    public float SleepIslands { get; }
    public float Sensors { get; }

    internal Box3DWorldProfile(Collections.Dictionary data)
    {
        Step = data["step"].AsSingle();
        Pairs = data["pairs"].AsSingle();
        Collide = data["collide"].AsSingle();
        Solve = data["solve"].AsSingle();
        SolverSetup = data["solverSetup"].AsSingle();
        Constraints = data["constraints"].AsSingle();
        PrepareConstraints = data["prepareConstraints"].AsSingle();
        IntegrateVelocities = data["integrateVelocities"].AsSingle();
        WarmStart = data["warmStart"].AsSingle();
        SolveImpulses = data["solveImpulses"].AsSingle();
        IntegratePositions = data["integratePositions"].AsSingle();
        RelaxImpulses = data["relaxImpulses"].AsSingle();
        Restitution = data["restitution"].AsSingle();
        StoreImpulses = data["storeImpulses"].AsSingle();
        SplitIslands = data["splitIslands"].AsSingle();
        Transforms = data["transforms"].AsSingle();
        SensorHits = data["sensorHits"].AsSingle();
        JointEvents = data["jointEvents"].AsSingle();
        HitEvents = data["hitEvents"].AsSingle();
        Refit = data["refit"].AsSingle();
        Bullets = data["bullets"].AsSingle();
        SleepIslands = data["sleepIslands"].AsSingle();
        Sensors = data["sensors"].AsSingle();
    }
}

/// <summary>Live native object counts, memory usage in bytes and solver statistics. Includes internal bodies and joints.</summary>
public readonly struct Box3DWorldCounters
{
    public long ByteCount { get; }
    public int BodyCount { get; }
    public int ShapeCount { get; }
    public int ContactCount { get; }
    public int JointCount { get; }
    public int IslandCount { get; }
    public int StackUsed { get; }
    public int ArenaCapacity { get; }
    public int StaticTreeHeight { get; }
    public int TreeHeight { get; }
    public int SatCallCount { get; }
    public int SatCacheHitCount { get; }
    public int TaskCount { get; }
    public int EnqueueCount { get; }
    public System.ReadOnlyMemory<int> ColorCounts { get; }
    public System.ReadOnlyMemory<int> ManifoldCounts { get; }
    public int AwakeContactCount { get; }
    public int RecycledContactCount { get; }
    public int DistanceIterations { get; }
    public int PushBackIterations { get; }
    public int RootIterations { get; }
    public int AwakeBodyCount { get; }

    internal Box3DWorldCounters(Collections.Dictionary data)
    {
        ByteCount = data["byteCount"].AsInt64();
        BodyCount = data["bodyCount"].AsInt32();
        ShapeCount = data["shapeCount"].AsInt32();
        ContactCount = data["contactCount"].AsInt32();
        JointCount = data["jointCount"].AsInt32();
        IslandCount = data["islandCount"].AsInt32();
        StackUsed = data["stackUsed"].AsInt32();
        ArenaCapacity = data["arenaCapacity"].AsInt32();
        StaticTreeHeight = data["staticTreeHeight"].AsInt32();
        TreeHeight = data["treeHeight"].AsInt32();
        SatCallCount = data["satCallCount"].AsInt32();
        SatCacheHitCount = data["satCacheHitCount"].AsInt32();
        TaskCount = data["taskCount"].AsInt32();
        EnqueueCount = data["enqueueCount"].AsInt32();
        ColorCounts = data["colorCounts"].AsInt32Array();
        ManifoldCounts = data["manifoldCounts"].AsInt32Array();
        AwakeContactCount = data["awakeContactCount"].AsInt32();
        RecycledContactCount = data["recycledContactCount"].AsInt32();
        DistanceIterations = data["distanceIterations"].AsInt32();
        PushBackIterations = data["pushBackIterations"].AsInt32();
        RootIterations = data["rootIterations"].AsInt32();
        AwakeBodyCount = data["awakeBodyCount"].AsInt32();
    }
}

/// <summary>Peak counts sampled at the beginning of each step since space creation. Dynamic bodies include kinematic bodies. Dynamic shape counts cover the dynamic tree only.</summary>
public readonly struct Box3DWorldCapacity
{
    public int StaticShapeCount { get; }
    public int DynamicShapeCount { get; }
    public int StaticBodyCount { get; }
    public int DynamicBodyCount { get; }
    public int ContactCount { get; }

    internal Box3DWorldCapacity(Collections.Dictionary data)
    {
        StaticShapeCount = data["staticShapeCount"].AsInt32();
        DynamicShapeCount = data["dynamicShapeCount"].AsInt32();
        StaticBodyCount = data["staticBodyCount"].AsInt32();
        DynamicBodyCount = data["dynamicBodyCount"].AsInt32();
        ContactCount = data["contactCount"].AsInt32();
    }
}

public readonly struct Box2DWorldProfile
{
    public float Step { get; }
    public float Pairs { get; }
    public float Collide { get; }
    public float Solve { get; }
    public float SolverSetup { get; }
    public float Constraints { get; }
    public float PrepareConstraints { get; }
    public float IntegrateVelocities { get; }
    public float WarmStart { get; }
    public float SolveImpulses { get; }
    public float IntegratePositions { get; }
    public float RelaxImpulses { get; }
    public float Restitution { get; }
    public float StoreImpulses { get; }
    public float SplitIslands { get; }
    public float Transforms { get; }
    public float SensorHits { get; }
    public float JointEvents { get; }
    public float HitEvents { get; }
    public float Refit { get; }
    public float Bullets { get; }
    public float SleepIslands { get; }
    public float Sensors { get; }
    internal Box2DWorldProfile(Collections.Dictionary data)
    {
        Step = data["step"].AsSingle();
        Pairs = data["pairs"].AsSingle();
        Collide = data["collide"].AsSingle();
        Solve = data["solve"].AsSingle();
        SolverSetup = data["solverSetup"].AsSingle();
        Constraints = data["constraints"].AsSingle();
        PrepareConstraints = data["prepareConstraints"].AsSingle();
        IntegrateVelocities = data["integrateVelocities"].AsSingle();
        WarmStart = data["warmStart"].AsSingle();
        SolveImpulses = data["solveImpulses"].AsSingle();
        IntegratePositions = data["integratePositions"].AsSingle();
        RelaxImpulses = data["relaxImpulses"].AsSingle();
        Restitution = data["restitution"].AsSingle();
        StoreImpulses = data["storeImpulses"].AsSingle();
        SplitIslands = data["splitIslands"].AsSingle();
        Transforms = data["transforms"].AsSingle();
        SensorHits = data["sensorHits"].AsSingle();
        JointEvents = data["jointEvents"].AsSingle();
        HitEvents = data["hitEvents"].AsSingle();
        Refit = data["refit"].AsSingle();
        Bullets = data["bullets"].AsSingle();
        SleepIslands = data["sleepIslands"].AsSingle();
        Sensors = data["sensors"].AsSingle();
    }
}

/// <summary>Peak counts sampled at the beginning of each step since space creation. Dynamic bodies include kinematic bodies. Dynamic shape counts cover the dynamic tree only.</summary>
public readonly struct Box2DWorldCapacity
{
    public int StaticShapeCount { get; }
    public int DynamicShapeCount { get; }
    public int StaticBodyCount { get; }
    public int DynamicBodyCount { get; }
    public int ContactCount { get; }
    /// <summary>Peak temporary arena allocation in bytes.</summary>
    public int ArenaByteCount { get; }

    internal Box2DWorldCapacity(Collections.Dictionary data)
    {
        StaticShapeCount = data["staticShapeCount"].AsInt32();
        DynamicShapeCount = data["dynamicShapeCount"].AsInt32();
        StaticBodyCount = data["staticBodyCount"].AsInt32();
        DynamicBodyCount = data["dynamicBodyCount"].AsInt32();
        ContactCount = data["contactCount"].AsInt32();
        ArenaByteCount = data["arenaByteCount"].AsInt32();
    }
}

public readonly struct Box2DWorldCounters
{
    public int BodyCount { get; }
    public int ShapeCount { get; }
    public int ContactCount { get; }
    public int JointCount { get; }
    public int IslandCount { get; }
    public int StackUsed { get; }
    public int StaticTreeHeight { get; }
    public int TreeHeight { get; }
    /// <summary>Total native Box2D allocation across all spaces, capped at int.MaxValue.
    /// Use AllocatedBytes for the full count.</summary>
    public int ByteCount => (int)System.Math.Min(AllocatedBytes, int.MaxValue);
    public long AllocatedBytes { get; }
    public int EnqueueCount { get; }
    public int AwakeContactCount { get; }
    public int RecycledContactCount { get; }
    public int TaskCount { get; }
    public int AwakeBodyCount { get; }
    public System.ReadOnlyMemory<int> ColorCounts { get; }
    internal Box2DWorldCounters(Collections.Dictionary data)
    {
        BodyCount = data["bodyCount"].AsInt32();
        ShapeCount = data["shapeCount"].AsInt32();
        ContactCount = data["contactCount"].AsInt32();
        JointCount = data["jointCount"].AsInt32();
        IslandCount = data["islandCount"].AsInt32();
        StackUsed = data["stackUsed"].AsInt32();
        StaticTreeHeight = data["staticTreeHeight"].AsInt32();
        TreeHeight = data["treeHeight"].AsInt32();
        AllocatedBytes = data["byteCount"].AsInt64();
        EnqueueCount = data["enqueueCount"].AsInt32();
        AwakeContactCount = data["awakeContactCount"].AsInt32();
        RecycledContactCount = data["recycledContactCount"].AsInt32();
        TaskCount = data["taskCount"].AsInt32();
        AwakeBodyCount = data["awakeBodyCount"].AsInt32();
        ColorCounts = data["colorCounts"].AsInt32Array();
    }
}

public readonly struct Box2DCollisionWitness
{
    public Vector2 BodyPoint { get; }
    public Vector2 QueryPoint { get; }
    internal Box2DCollisionWitness(Vector2 bodyPoint, Vector2 queryPoint)
    {
        BodyPoint = bodyPoint;
        QueryPoint = queryPoint;
    }
}

public readonly struct Box2DBodyMoveEvent
{
    public Rid Body { get; }
    public Transform2D Transform { get; }
    public bool FellAsleep { get; }

    internal Box2DBodyMoveEvent(Rid body, Transform2D transform, bool fellAsleep)
    {
        Body = body;
        Transform = transform;
        FellAsleep = fellAsleep;
    }
}

public readonly struct Box3DBodyMoveEvent
{
    public Rid Body { get; }
    public Transform3D Transform { get; }
    public bool FellAsleep { get; }

    internal Box3DBodyMoveEvent(Rid body, Transform3D transform, bool fellAsleep)
    {
        Body = body;
        Transform = transform;
        FellAsleep = fellAsleep;
    }
}

/// <summary>Box2D solver types. Pins use the revolute solver and grooves use the wheel
/// solver. Native joint inspection excludes internal collision filters (type 1).</summary>
public enum Box2DNativeJointType
{
    Distance = 0, Motor = 2, Mover = 3, Pogo = 4, Prismatic = 5, Revolute = 6,
    Weld = 7, Wheel = 8, MotionLock = 9,
}

/// <summary>Live Box2D joint diagnostics. An empty body RID denotes a world frame.
/// Awake means at least one endpoint is awake. Separations are in pixels and radians.
/// Force and torque thresholds use pixels and squared pixels as their length units.</summary>
public readonly record struct Box2DNativeJointState(Box2DNativeJointType Type, Rid BodyA, Rid BodyB,
    Transform2D FrameA, Transform2D FrameB, bool Awake, bool CollideConnected, float Hertz,
    float DampingRatio, float ForceThreshold, float TorqueThreshold, float LinearSeparation, float AngularSeparation);

public readonly record struct Box2DJointEvent(Rid Joint, Vector2 Force, float Torque);
public readonly record struct Box3DJointEvent(Rid Joint, Vector3 Force, Vector3 Torque);

/// <summary>Mass of one Box2D attachment before the body's mass override. Density is in kg/m²,
/// mass in kg, center in body-local pixels and inertia in kg·px² about that center.
/// Live indicates that native fixtures are available.</summary>
public readonly record struct Box2DShapeMassData(float Density, float Mass, Vector2 Center, float Inertia, bool Live);

/// <summary>Native fixture geometry. Bounds are a padded world rectangle in pixels. Mass uses
/// fixture density before the body's mass override. Center is in body-local pixels and inertia is
/// about that center in kg·px². Massless attachments report a zero center and inertia.</summary>
public readonly record struct Box2DShapeGeometry(Rect2 Bounds, float Mass, Vector2 Center, float Inertia, int PieceCount);

/// <summary>Nearest world point on or inside an attachment and its distance from the query in pixels.</summary>
public readonly record struct Box2DShapePoint(bool Inside, Vector2 ClosestPoint, float Distance);

/// <summary>First attachment hit in world pixels, outward normal and fraction along the ray segment.</summary>
public readonly record struct Box2DShapeRayHit(Vector2 Position, Vector2 Normal, float Fraction);

/// <summary>One body or area attachment. The generation survives index changes and
/// fixture rebuilds. Removing the attachment invalidates the reference.</summary>
public readonly record struct Box2DShapeReference(Rid Owner, ulong Generation)
{
    public static implicit operator Box2DShapeReference(Box2DShapeInstance instance) => new(instance.Body, instance.Generation);
}

/// <summary>One directional overlap. Both attachments, their owners' instance IDs and the
/// visitor type are captured at entry. The references survive shape index shifts, but their
/// attachments or owners may have been removed by the time an exit is read.</summary>
public readonly record struct Box2DSensorPair(Rid Space, ulong BeginStep,
    Box2DShapeReference Sensor, Box2DShapeReference Visitor, ulong AreaInstanceId,
    ulong VisitorInstanceId, bool VisitorIsArea);

/// <summary>One sensor entry (Began) or exit. Step counts completed steps from one in Pair.Space.</summary>
public readonly record struct Box2DSensorEvent(ulong Step, bool Began, Box2DSensorPair Pair);

/// <summary>One overlapping visitor attachment and its current index on the owning body or area.</summary>
public readonly record struct Box2DSensorOverlap(Box2DShapeReference Visitor, ulong ColliderId, int ShapeIndex, bool IsArea);

/// <summary>Closest hit on a body at a supplied pose. Position is in world pixels and Normal
/// is in world space. Fraction is relative to the full motion. MaterialId is the native
/// surface ID of the attachment at the hit.</summary>
public readonly record struct Box2DBodyCastHit(Box2DShapeInstance Shape, ulong ColliderId, int ShapeIndex,
    Vector2 Position, Vector2 Normal, float Fraction, ulong MaterialId, int Iterations)
{
    /// <summary>Zero-based terrain edge in path order, or -1 for other shapes.</summary>
    public int SegmentIndex { get; init; } = -1;
}

/// <summary>World origin and two world-axis center offsets in pixels. Separate the centers by at
/// least one Box2D linear slop and use a radius greater than twice that slop.</summary>
public readonly record struct Box2DMoverCapsule(Vector2 Origin, Vector2 CenterA, Vector2 CenterB, float Radius);

/// <summary>Contact point in world pixels. Offset is the signed distance along Normal from the
/// capsule origin to the displacement constraint. PushLimit caps correction in pixels.</summary>
public readonly record struct Box2DMoverPlane(Rid Collider, ulong ColliderId, int ShapeIndex, ulong ShapeGeneration,
    Vector2 Point, Vector2 Normal, float Offset, ulong MaterialId = 0, float PushLimit = float.MaxValue, bool ClipVelocity = true)
{
    /// <summary>Zero-based terrain edge in path order, or -1 for other shapes.</summary>
    public int SegmentIndex { get; init; } = -1;
}

/// <summary>Corrected displacement, clipped velocity and per-plane pushes in input order.</summary>
public readonly record struct Box2DMoverSolution(Vector2 Delta, Vector2 Velocity, float[] Pushes, int Iterations);

public readonly record struct Box2DConstraintState(Vector2 Force, float Torque, float LinearSeparation,
    float AngularSeparation, float Hertz, float DampingRatio);

public readonly record struct Box2DPinDrive(
    float Angle, float Speed, bool MotorEnabled, float MotorSpeed,
    float MaxMotorTorque, float MotorTorque, bool SpringEnabled, float TargetAngle,
    float SpringHertz, float SpringDampingRatio, float MaxSpringTorque, bool LimitsEnabled,
    float LowerLimit, float UpperLimit);

public readonly record struct Box2DDistanceDrive(
    float Length, float RestLength, bool SpringEnabled, float SpringHertz,
    float SpringDampingRatio, float SpringForce, float LowerSpringForce, float UpperSpringForce,
    bool MotorEnabled, float MotorSpeed, float MaxMotorForce, float MotorForce,
    bool LimitsEnabled, float LowerLimit, float UpperLimit);

/// <summary>Motion locks, world-space X direction and relative frame displacement.
/// Translation is in joint-frame pixels and angle is in radians, including motion on unlocked axes.</summary>
public readonly record struct Box2DMotionLockState(bool LockX, bool LockY, bool LockRotation,
    Vector2 Axis, Vector2 Translation, float Angle);

/// <summary>Commanded and current relative velocity in px/s and force in kg·px/s² per world axis.</summary>
public readonly record struct Box2DMoverDrive(Vector2 Velocity, Vector2 MaxForce, Vector2 CurrentVelocity, Vector2 Force);

/// <summary>Pogo rest length in pixels, spring tuning and separate pulling and pushing caps in kg·px/s².</summary>
public readonly record struct Box2DPogoSettings(float RestLength, float Hertz, float DampingRatio,
    float MaxTensionForce, float MaxCompressionForce);

/// <summary>Signed extension in pixels, internal impulse in kg·px/s and spring speed in px/s.
/// Pass Impulse and Speed to JointMakePogo to preserve spring state when rebuilding the contact.</summary>
public readonly record struct Box2DPogoDrive(Box2DPogoSettings Settings, Vector2 Normal, float Length,
    float Impulse, float Speed, Vector2 Force);

/// <summary>Current world anchor and body angle, spring target and commanded relative velocities.
/// Positions use pixels, angles use radians, velocities use the corresponding units per second.</summary>
public readonly record struct Box2DMotorDrive(
    Vector2 Position, float Angle, Vector2 TargetPosition, float TargetAngle,
    Vector2 LinearVelocity, float AngularVelocity, float MaxVelocityForce, float MaxVelocityTorque,
    float LinearHertz, float LinearDampingRatio, float MaxSpringForce,
    float AngularHertz, float AngularDampingRatio, float MaxSpringTorque);

/// <summary>Independent linear and angular weld springs. Zero hertz selects the rigid constraint on that axis.</summary>
public readonly record struct Box2DWeldTuning(float LinearHertz, float LinearDampingRatio,
    float AngularHertz, float AngularDampingRatio);

/// <summary>Prismatic travel in pixels, speed in pixels per second and signed motor force along the axis.</summary>
public readonly record struct Box2DPrismaticDrive(
    float Translation, float Speed, bool MotorEnabled, float MotorSpeed, float MaxMotorForce, float MotorForce,
    bool SpringEnabled, float TargetTranslation, float SpringHertz, float SpringDampingRatio,
    bool LimitsEnabled, float LowerLimit, float UpperLimit);

/// <summary>Signed wheel travel stops in pixels from the first groove endpoint.</summary>
public readonly record struct Box2DGrooveLimits(bool Enabled, float Lower, float Upper);

public readonly record struct Box2DGrooveDrive(bool MotorEnabled, float MotorSpeed, float MaxMotorTorque,
    float MotorTorque, bool SpringEnabled, float SpringHertz, float SpringDampingRatio);

/// <summary>Box3D solver types. Pin and cone-twist joints both use the spherical solver.
/// The internal filter type (2) is excluded from native joint inspection.</summary>
public enum Box3DNativeJointType
{
    Parallel = 0, Distance = 1, Motor = 3, Prismatic = 4, Revolute = 5, Spherical = 6,
    Weld = 7, Wheel = 8, Mover = 9, Pogo = 10, MotionLock = 11, Tire = 12,
}

/// <summary>Live solver diagnostics. A default endpoint RID denotes the world, otherwise the frame
/// is local to its body. Separation is constraint error in meters and radians, not anchor distance.
/// AngularSeparation is unavailable for wheels. Thresholds are in newtons and newton-meters.</summary>
public readonly record struct Box3DNativeJointState(Box3DNativeJointType Type, Rid BodyA, Rid BodyB,
    Transform3D FrameA, Transform3D FrameB, bool Awake, bool CollideConnected, float Hertz,
    float DampingRatio, float ForceThreshold, float TorqueThreshold, float LinearSeparation, float? AngularSeparation);

/// <summary>Net world-space constraint force in newtons and torque in newton-meters.</summary>
public readonly record struct Box3DJointReaction(Vector3 Force, Vector3 Torque);

/// <summary>Angular drive of a pin or cone-twist joint. MotorVelocity and TargetRotation are
/// expressed in joint frame A. MotorTorque is in world coordinates. Torque and angles are zero
/// while detached. Twist is about local Z for a pin and local X for a cone-twist joint.</summary>
public readonly record struct Box3DSphericalDrive(bool Live, bool MotorEnabled, Vector3 MotorVelocity,
    float MaxMotorTorque, bool SpringEnabled, Quaternion TargetRotation, float SpringHertz,
    float SpringDampingRatio, Vector3 MotorTorque, float ConeAngle, float TwistAngle);

/// <summary>Hinge settings and signed motion about joint frame A's local Z axis.
/// Angle, speed and motor torque are zero while detached. Angles use radians.</summary>
public readonly record struct Box3DHingeDrive(bool Live, bool MotorEnabled, float MotorSpeed, float MaxMotorTorque,
    bool SpringEnabled, float TargetAngle, float SpringHertz, float SpringDampingRatio, float MaxSpringTorque,
    bool LimitsEnabled, float LowerLimit, float UpperLimit, float Angle, float Speed, float MotorTorque);

/// <summary>Distance joint configuration and radial motion. Positive speed increases anchor separation.
/// CurrentLength, Speed and MotorForce are zero while detached. Length is the configured rest distance.</summary>
public readonly record struct Box3DDistanceDrive(bool Live, float Length, bool SpringEnabled, float SpringHertz,
    float SpringDampingRatio, float LowerSpringForce, float UpperSpringForce, bool LimitsEnabled, float LowerLimit,
    float UpperLimit, bool MotorEnabled, float MotorSpeed, float MaxMotorForce, float CurrentLength, float Speed, float MotorForce);

public readonly record struct Box3DSliderDrive(bool Live, bool MotorEnabled, float MotorSpeed, float MaxMotorForce,
    bool SpringEnabled, float TargetTranslation, float SpringHertz, float SpringDampingRatio, bool LimitsEnabled,
    float LowerLimit, float UpperLimit, float Translation, float Speed, float MotorForce);

/// <summary>Pogo spring settings and signed length along frame B's Y axis. Speed and Impulse are
/// internal spring state for warm starts. Measurements are zero while detached.</summary>
public readonly record struct Box3DPogoState(bool Live, Transform3D FrameA, Transform3D FrameB,
    Vector3 Normal, float RestLength, float Hertz, float DampingRatio, float MaxTension, float MaxCompression,
    float CurrentLength, float Speed, float Impulse);

/// <summary>Mover settings and actual relative velocity projected onto frame B's XZ plane.
/// Both velocities use world axes. ActualVelocity is zero while detached.</summary>
public readonly record struct Box3DMoverState(bool Live, Transform3D FrameA, Transform3D FrameB,
    Vector3 Velocity, float MaxForce, Vector3 ActualVelocity);

/// <summary>Box3D tire settings in meters, seconds and newtons. Construct with new() for native defaults.</summary>
public readonly record struct Box3DTireSettings
{
    public Box3DTireSettings() { }

    public float Radius { get; init; } = .5f;
    public float HalfWidth { get; init; } = .1f;
    public float MaxSuspensionLength { get; init; } = .1f;
    public float RestLength { get; init; } = .1f;
    public float SuspensionHertz { get; init; } = 1;
    public float SuspensionDampingRatio { get; init; } = .5f;
    public float BumpDampingRatio { get; init; } = .5f;
    public float MaxSuspensionForce { get; init; } = float.MaxValue;
    public float BumpStopHertz { get; init; } = 0;
    public float BumpStopDampingRatio { get; init; } = 1;
    public float LateralFriction { get; init; } = .8f;
    public float RollingFriction { get; init; } = .8f;
    public float RollingResistance { get; init; } = .02f;
    public float BrakeForce { get; init; } = 0;
    public float TireForceHeight { get; init; } = 0;

    internal Collections.Dictionary ToDictionary(Vector4 impulses) => new()
    {
        ["radius"] = Radius,
        ["half_width"] = HalfWidth,
        ["max_suspension_length"] = MaxSuspensionLength,
        ["rest_length"] = RestLength,
        ["suspension_hertz"] = SuspensionHertz,
        ["suspension_damping_ratio"] = SuspensionDampingRatio,
        ["bump_damping_ratio"] = BumpDampingRatio,
        ["max_suspension_force"] = MaxSuspensionForce,
        ["bump_stop_hertz"] = BumpStopHertz,
        ["bump_stop_damping_ratio"] = BumpStopDampingRatio,
        ["lateral_friction"] = LateralFriction,
        ["rolling_friction"] = RollingFriction,
        ["rolling_resistance"] = RollingResistance,
        ["brake_force"] = BrakeForce,
        ["tire_force_height"] = TireForceHeight,
        ["impulses"] = impulses
    };

    internal static Box3DTireSettings Read(Collections.Dictionary data) => new()
    {
        Radius = data["radius"].AsSingle(),
        HalfWidth = data["half_width"].AsSingle(),
        MaxSuspensionLength = data["max_suspension_length"].AsSingle(),
        RestLength = data["rest_length"].AsSingle(),
        SuspensionHertz = data["suspension_hertz"].AsSingle(),
        SuspensionDampingRatio = data["suspension_damping_ratio"].AsSingle(),
        BumpDampingRatio = data["bump_damping_ratio"].AsSingle(),
        MaxSuspensionForce = data["max_suspension_force"].AsSingle(),
        BumpStopHertz = data["bump_stop_hertz"].AsSingle(),
        BumpStopDampingRatio = data["bump_stop_damping_ratio"].AsSingle(),
        LateralFriction = data["lateral_friction"].AsSingle(),
        RollingFriction = data["rolling_friction"].AsSingle(),
        RollingResistance = data["rolling_resistance"].AsSingle(),
        BrakeForce = data["brake_force"].AsSingle(),
        TireForceHeight = data["tire_force_height"].AsSingle(),
    };
}

/// <summary>Tire configuration and live measurements. Impulses contains suspension, bottom-out, lateral
/// and rolling impulses, in that order. Detached tires report zero forces, length and impulses.</summary>
public readonly record struct Box3DTireState(bool Live, Vector3 Point, Vector3 Normal, Transform3D Mount,
    Box3DTireSettings Settings, float SuspensionLength, float NormalForce, float LateralForce, float RollingForce,
    bool Saturated, Vector4 Impulses);

/// <summary>Unattached capsule for kinematic motion. CenterA and CenterB are hemisphere offsets from
/// the world-space Origin, in world axes. Separate them by at least the Box3D linear slop (normally
/// 0.005 m) and use a positive radius. The capsule translates without rotating.</summary>
public readonly record struct Box3DMoverCapsule(Vector3 Origin, Vector3 CenterA, Vector3 CenterB, float Radius);

/// <summary>Point is on the collider in world space. Plane constrains displacement from the query origin.
/// Use a finite PushLimit in meters and disable ClipVelocity for soft obstacles. Indices identify the
/// source triangle, compound child and material where supported by Box3D.</summary>
public readonly record struct Box3DMoverPlane(Rid Collider, ulong ColliderId, int ShapeIndex, ulong ShapeGeneration,
    Vector3 Point, Plane Plane, int TriangleIndex, int ChildIndex, int MaterialIndex,
    float PushLimit = float.MaxValue, bool ClipVelocity = true);

/// <summary>First impact during a moving-body sweep. Normal points from the body to the capsule.
/// Point is in world coordinates. Fraction is the elapsed portion of both sweeps.</summary>
public readonly record struct Box3DMoverImpact(Rid Collider, ulong ColliderId, int ShapeIndex, ulong ShapeGeneration,
    Vector3 Point, Vector3 Normal, float Fraction);

/// <summary>Corrected displacement, clipped velocity, per-plane push distances in input order and
/// native solver iteration counter. Apply Delta relative to the original query position.</summary>
public readonly record struct Box3DMoverSolution(Vector3 Delta, Vector3 Velocity, float[] Pushes, int Iterations);

/// <summary>Parallel spring settings, frame B's origin in frame A and the angle between Z axes in radians.
/// Detached joints return zero offset and angle.</summary>
public readonly record struct Box3DParallelState(bool Live, Transform3D FrameA, Transform3D FrameB,
    float Hertz, float DampingRatio, float MaxTorque, Vector3 Offset, float AxisAngle);

/// <summary>Frame-relative locks, frame B's origin in frame A and the angle between Z axes in radians.
/// Detached joints return zero offset and angle.</summary>
public readonly record struct Box3DMotionLockState(bool Live, Transform3D FrameA, Transform3D FrameB,
    bool LockLinearX, bool LockLinearY, bool LockLinearZ, bool LockAngularXY, Vector3 Offset, float AxisAngle);

/// <summary>Motor joint settings and relative world-space velocities of anchor B with respect to A.
/// Measured velocities are zero while detached. Force and torque limits are independent for each drive.</summary>
public readonly record struct Box3DMotorState(bool Live, Transform3D FrameA, Transform3D FrameB,
    Vector3 LinearVelocity, float MaxVelocityForce, Vector3 AngularVelocity, float MaxVelocityTorque,
    float LinearHertz, float LinearDampingRatio, float MaxSpringForce,
    float AngularHertz, float AngularDampingRatio, float MaxSpringTorque,
    Vector3 ActualLinearVelocity, Vector3 ActualAngularVelocity);

/// <summary>Weld tuning and separation between anchor frames in meters and radians.
/// Detached joints return zero for both separations.</summary>
public readonly record struct Box3DWeldState(bool Live, float LinearHertz, float LinearDampingRatio,
    float AngularHertz, float AngularDampingRatio, float LinearSeparation, float AngularSeparation);

/// <summary>Wheel configuration and current readings. Measured speed, angle and torques are zero while detached.</summary>
public readonly record struct Box3DWheelState(bool Live,
    bool EnableSuspensionSpring,
    float SuspensionHertz,
    float SuspensionDampingRatio,
    bool EnableSuspensionLimit,
    float LowerSuspensionLimit,
    float UpperSuspensionLimit,
    bool EnableSpinMotor,
    float SpinSpeed,
    float MaxSpinTorque,
    bool EnableSteering,
    float TargetSteeringAngle,
    float SteeringHertz,
    float SteeringDampingRatio,
    float MaxSteeringTorque,
    bool EnableSteeringLimit,
    float LowerSteeringLimit,
    float UpperSteeringLimit,
    float ActualSpinSpeed,
    float SpinTorque,
    float SteeringAngle,
    float SteeringTorque);

// Managed native capabilities use engine-owned RIDs and copied values. Native
// userData pointers remain private to the adapters; user metadata is a Variant.
public static class Box2D
{
    /// <summary>Capture a native world at a step boundary and begin logging its mutations.</summary>
    public static bool SpaceStartRecording(Rid space) =>
        PhysicsServer2D.Singleton.Call("space_start_recording", space).AsBool();

    /// <summary>Finalize the capture for isolated replay. The original world can keep running.</summary>
    public static bool SpaceStopRecording(Rid space) =>
        PhysicsServer2D.Singleton.Call("space_stop_recording", space).AsBool();

    /// <summary>Release the capture and any replay world owned by this space.</summary>
    public static bool SpaceClearRecording(Rid space) =>
        PhysicsServer2D.Singleton.Call("space_clear_recording", space).AsBool();

    public static bool SpaceTryGetRecordingInfo(Rid space, out BoxRecordingInfo info)
    {
        using var result = PhysicsServer2D.Singleton.Call("space_get_recording_info", space);
        return BoxRecordingInfo.Read(result, out info);
    }

    public static bool SpaceReplaySeek(Rid space, int frame) =>
        PhysicsServer2D.Singleton.Call("space_replay_seek", space, frame).AsBool();

    public static bool SpaceReplayStep(Rid space) =>
        PhysicsServer2D.Singleton.Call("space_replay_step", space).AsBool();

    public static bool SpaceReplayRestart(Rid space) =>
        PhysicsServer2D.Singleton.Call("space_replay_restart", space).AsBool();

    /// <summary>Read a zero-based query from the current replay frame. See BoxRecordingInfo.Queries.</summary>
    public static bool SpaceTryGetReplayQuery(Rid space, int index, out Box2DReplayQuery query)
    {
        using var result = PhysicsServer2D.Singleton.Call("space_get_replay_query", space, index);
        using var data = result.AsGodotDictionary();
        query = default;
        if (data.Count == 0) return false;
        query = new((BoxReplayQueryType)data["type"].AsInt32(), data["category_bits"].AsUInt64(),
            data["mask_bits"].AsUInt64(), data["bounds"].AsRect2(), data["origin"].AsVector2(),
            data["translation"].AsVector2(), data["hits"].AsInt32());
        return true;
    }

    /// <summary>Read one hit without rerunning the query against the live simulation.</summary>
    public static bool SpaceTryGetReplayQueryHit(Rid space, int index, int hit, out Box2DReplayQueryHit result)
    {
        using var response = PhysicsServer2D.Singleton.Call("space_get_replay_query_hit", space, index, hit);
        using var data = response.AsGodotDictionary();
        result = default;
        if (data.Count == 0) return false;
        result = new(data["shape"].AsUInt64(), data["point"].AsVector2(), data["normal"].AsVector2(),
            data["fraction"].AsSingle());
        return true;
    }

    /// <summary>Read a body's world pose by replay index, independent of live RIDs.</summary>
    public static bool SpaceTryGetReplayBodyTransform(Rid space, int index, out Transform2D transform)
    {
        using var result = PhysicsServer2D.Singleton.Call("space_get_replay_body_transform", space, index);
        bool valid = result.VariantType == Variant.Type.Transform2D;
        transform = valid ? result.AsTransform2D() : default;
        return valid;
    }

    /// <summary>Set the restitution solver iteration count (0 through 63).</summary>
    public static bool SpaceTrySetRestitutionIterations(Rid space, int iterations) =>
        PhysicsServer2D.Singleton.Call("space_set_restitution_iterations", space, iterations).AsBool();

    public static bool SpaceTryGetRestitutionIterations(Rid space, out int iterations)
    {
        iterations = PhysicsServer2D.Singleton.Call("space_get_restitution_iterations", space).AsInt32();
        return iterations >= 0;
    }

    public static bool SpaceEnableRestitutionPropagation(Rid space, bool enabled) =>
        PhysicsServer2D.Singleton.Call("space_enable_restitution_propagation", space, enabled).AsBool();

    public static bool SpaceIsRestitutionPropagationEnabled(Rid space) =>
        PhysicsServer2D.Singleton.Call("space_is_restitution_propagation_enabled", space).AsBool();

    /// <summary>Reads the padded broad-phase bounds. An empty space has zero bounds.</summary>
    public static bool SpaceTryGetBounds(Rid space, out Rect2 bounds)
    {
        using var data = PhysicsServer2D.Singleton.Call("space_get_bounds", space);
        bool valid = data.VariantType == Variant.Type.Rect2;
        bounds = valid ? data.AsRect2() : default;
        return valid;
    }

    public static bool JointSetEventThresholds(Rid joint, float force, float torque) =>
        PhysicsServer2D.Singleton.Call("joint_set_event_thresholds", joint, force, torque).AsBool();

    public static bool JointTryGetEventThresholds(Rid joint, out Vector2 thresholds)
    {
        thresholds = PhysicsServer2D.Singleton.Call("joint_get_event_thresholds", joint).AsVector2();
        return thresholds.X >= 0 && thresholds.Y >= 0;
    }

    /// <summary>Returns a snapshot of the last step, skipping deleted and rebuilt joints.</summary>
    public static Box2DJointEvent[] SpaceGetJointEvents(Rid space)
    {
        using var data = PhysicsServer2D.Singleton.Call("space_get_joint_events", space).AsGodotArray();
        var events = new Box2DJointEvent[data.Count];
        for (int i = 0; i < events.Length; ++i)
        {
            using var entry = data[i].AsGodotDictionary();
            events[i] = new(entry["joint"].AsRid(), entry["force"].AsVector2(), entry["torque"].AsSingle());
        }
        return events;
    }

    /// <summary>Lists live solver joints attached to a body in unspecified order, excluding internal
    /// collision filters. Returns an empty array if unavailable. Main thread only.</summary>
    public static Rid[] BodyGetNativeJoints(Rid body)
    {
        using var data = PhysicsServer2D.Singleton.Call("body_get_native_joints", body).AsGodotArray();
        var joints = new Rid[data.Count];
        for (int i = 0; i < joints.Length; ++i)
            joints[i] = data[i].AsRid();
        return joints;
    }

    /// <summary>Reads a live solver joint on the main thread outside a physics step.
    /// Detached joints and internal collision filters return false.</summary>
    public static bool JointTryGetNativeState(Rid joint, out Box2DNativeJointState state)
    {
        using var data = PhysicsServer2D.Singleton.Call("joint_get_native_state", joint).AsGodotDictionary();
        state = data.Count == 0 ? default : new((Box2DNativeJointType)data["type"].AsInt32(),
            data["body_a"].AsRid(), data["body_b"].AsRid(), data["frame_a"].AsTransform2D(),
            data["frame_b"].AsTransform2D(), data["awake"].AsBool(), data["collide_connected"].AsBool(),
            data["hertz"].AsSingle(), data["damping_ratio"].AsSingle(), data["force_threshold"].AsSingle(),
            data["torque_threshold"].AsSingle(), data["linear_separation"].AsSingle(),
            data["angular_separation"].AsSingle());
        return data.Count != 0;
    }

    /// <summary>Wakes the bodies attached to a live solver joint. Returns false if unavailable.
    /// Call on the main thread outside a physics step.</summary>
    public static bool JointWakeBodies(Rid joint) =>
        PhysicsServer2D.Singleton.Call("joint_wake_bodies", joint).AsBool();

    public static bool JointSetConstraintTuning(Rid joint, float hertz, float dampingRatio) =>
        PhysicsServer2D.Singleton.Call("joint_set_constraint_tuning", joint, hertz, dampingRatio).AsBool();

    public static bool JointTryGetConstraintState(Rid joint, out Box2DConstraintState state)
    {
        using var data = PhysicsServer2D.Singleton.Call("joint_get_constraint_state", joint).AsGodotDictionary();
        state = data.Count == 0 ? default : new(data["force"].AsVector2(), data["torque"].AsSingle(),
            data["linear_separation"].AsSingle(), data["angular_separation"].AsSingle(),
            data["hertz"].AsSingle(), data["damping_ratio"].AsSingle());
        return data.Count != 0;
    }

    public static bool PinJointSetSpring(Rid joint, bool enabled, float targetAngle, float hertz, float dampingRatio, float maxTorque = float.MaxValue) =>
        PhysicsServer2D.Singleton.Call("pin_joint_set_spring", joint, enabled, targetAngle, hertz, dampingRatio, maxTorque).AsBool();

    public static bool PinJointSetMotor(Rid joint, bool enabled, float speed, float maxTorque) =>
        PhysicsServer2D.Singleton.Call("pin_joint_set_motor", joint, enabled, speed, maxTorque).AsBool();

    /// <summary>Sets the positive rest length of a damped spring in pixels. Box2D clamps the length to its stable range.</summary>
    public static bool DistanceJointSetLength(Rid joint, float length) =>
        PhysicsServer2D.Singleton.Call("distance_joint_set_length", joint, length).AsBool();

    /// <summary>Sets frequency in hertz and damping ratio. Frequency stays fixed when body mass changes
    /// until standard stiffness is set. Disabled springs hold the rest length. Enabled zero-hertz springs
    /// permit motor and limit operation without a restoring force.</summary>
    public static bool DistanceJointSetSpring(Rid joint, bool enabled, float hertz, float dampingRatio) =>
        PhysicsServer2D.Singleton.Call("distance_joint_set_spring", joint, enabled, hertz, dampingRatio).AsBool();

    public static bool DistanceJointSetMotor(Rid joint, bool enabled, float speed, float maxForce) =>
        PhysicsServer2D.Singleton.Call("distance_joint_set_motor", joint, enabled, speed, maxForce).AsBool();

    public static bool DistanceJointSetLimits(Rid joint, bool enabled, float lower, float upper) =>
        PhysicsServer2D.Singleton.Call("distance_joint_set_limits", joint, enabled, lower, upper).AsBool();

    public static bool DistanceJointSetSpringForceRange(Rid joint, float lower, float upper) =>
        PhysicsServer2D.Singleton.Call("distance_joint_set_spring_force_range", joint, lower, upper).AsBool();

    public static bool DistanceJointEnableSpring(Rid joint, bool enabled) =>
        PhysicsServer2D.Singleton.Call("distance_joint_enable_spring", joint, enabled).AsBool();

    public static bool PinJointTryGetDrive(Rid joint, out Box2DPinDrive drive)
    {
        using var data = PhysicsServer2D.Singleton.Call("pin_joint_get_drive", joint).AsGodotDictionary();
        drive = data.Count == 0 ? default : new(
            data["angle"].AsSingle(), data["speed"].AsSingle(),
            data["motor_enabled"].AsBool(), data["motor_speed"].AsSingle(),
            data["max_motor_torque"].AsSingle(), data["motor_torque"].AsSingle(),
            data["spring_enabled"].AsBool(), data["target_angle"].AsSingle(),
            data["spring_hertz"].AsSingle(), data["spring_damping_ratio"].AsSingle(),
            data["max_spring_torque"].AsSingle(), data["limits_enabled"].AsBool(),
            data["lower_limit"].AsSingle(), data["upper_limit"].AsSingle());
        return data.Count != 0;
    }

    public static bool DistanceJointTryGetDrive(Rid joint, out Box2DDistanceDrive drive)
    {
        using var data = PhysicsServer2D.Singleton.Call("distance_joint_get_drive", joint).AsGodotDictionary();
        drive = data.Count == 0 ? default : new(
            data["length"].AsSingle(), data["rest_length"].AsSingle(),
            data["spring_enabled"].AsBool(), data["spring_hertz"].AsSingle(),
            data["spring_damping_ratio"].AsSingle(), data["spring_force"].AsSingle(),
            data["lower_spring_force"].AsSingle(), data["upper_spring_force"].AsSingle(),
            data["motor_enabled"].AsBool(), data["motor_speed"].AsSingle(),
            data["max_motor_force"].AsSingle(), data["motor_force"].AsSingle(),
            data["limits_enabled"].AsBool(), data["lower_limit"].AsSingle(),
            data["upper_limit"].AsSingle());
        return data.Count != 0;
    }

    /// <summary>Locks selected components of body B's motion relative to A. Supply a world-space
    /// anchor in pixels and a nonzero world-space X direction. The frame follows body A. Pass an
    /// empty body RID for a world lock. The initial relative angle is the rotation target.</summary>
    public static bool JointMakeMotionLock(Rid joint, Vector2 anchor, Vector2 axis, Rid bodyA, Rid bodyB,
        bool lockX, bool lockY, bool lockRotation) =>
        PhysicsServer2D.Singleton.Call("joint_make_motion_lock", joint, anchor, axis, bodyA, bodyB,
            lockX, lockY, lockRotation).AsBool();

    /// <summary>Changes the active locks without moving the reference frame. Re-enabling a lock
    /// restores that component to its value at joint creation.</summary>
    public static bool MotionLockJointSetLocks(Rid joint, bool lockX, bool lockY, bool lockRotation) =>
        PhysicsServer2D.Singleton.Call("motion_lock_joint_set_locks", joint, lockX, lockY, lockRotation).AsBool();

    public static bool MotionLockJointTryGetState(Rid joint, out Box2DMotionLockState state)
    {
        using var data = PhysicsServer2D.Singleton.Call("motion_lock_joint_get_state", joint).AsGodotDictionary();
        state = data.Count == 0 ? default : new(data["lock_x"].AsBool(), data["lock_y"].AsBool(),
            data["lock_rotation"].AsBool(), data["axis"].AsVector2(),
            data["translation"].AsVector2(), data["angle"].AsSingle());
        return data.Count != 0;
    }

    /// <summary>Moves body B relative to A without applying torque. Omit B to move a body relative to the world.</summary>
    public static bool JointMakeMover(Rid joint, Rid bodyA, Rid bodyB = default) =>
        PhysicsServer2D.Singleton.Call("joint_make_mover", joint, bodyA, bodyB).AsBool();

    /// <summary>Sets world-axis relative velocity in px/s. Each force cap is independent. Zero disables an axis.</summary>
    public static bool MoverJointSetVelocity(Rid joint, Vector2 velocity, Vector2 maxForce) =>
        PhysicsServer2D.Singleton.Call("mover_joint_set_velocity", joint, velocity, maxForce).AsBool();

    public static bool MoverJointTryGetDrive(Rid joint, out Box2DMoverDrive drive)
    {
        using var data = PhysicsServer2D.Singleton.Call("mover_joint_get_drive", joint).AsGodotDictionary();
        drive = data.Count == 0 ? default : new(data["velocity"].AsVector2(), data["max_force"].AsVector2(),
            data["current_velocity"].AsVector2(), data["force"].AsVector2());
        return data.Count != 0;
    }

    /// <summary>Creates a suspension spring from the ground contact to the body anchor, both in world pixels.
    /// Pass a default ground RID for a fixed contact. The extension axis follows the body, while the
    /// contact normal sets the world-space force direction. Both direction vectors must be nonzero.</summary>
    public static bool JointMakePogo(Rid joint, Rid ground, Rid body, Vector2 contact, Vector2 anchor,
        Vector2 axis, Vector2 normal, Box2DPogoSettings settings, float impulse = 0, float speed = 0) =>
        PhysicsServer2D.Singleton.Call("joint_make_pogo", joint, ground, body, contact, anchor, axis, normal,
            settings.RestLength, settings.Hertz, settings.DampingRatio, settings.MaxTensionForce,
            settings.MaxCompressionForce, impulse, speed).AsBool();

    /// <summary>Sets rest length in pixels and spring tuning. Zero hertz disables and resets the spring.</summary>
    public static bool PogoJointSetSpring(Rid joint, float restLength, float hertz, float dampingRatio) =>
        PhysicsServer2D.Singleton.Call("pogo_joint_set_spring", joint, restLength, hertz, dampingRatio).AsBool();

    public static bool PogoJointTryGetDrive(Rid joint, out Box2DPogoDrive drive)
    {
        using var data = PhysicsServer2D.Singleton.Call("pogo_joint_get_drive", joint).AsGodotDictionary();
        drive = data.Count == 0 ? default : new(
            new(data["rest_length"].AsSingle(), data["hertz"].AsSingle(), data["damping_ratio"].AsSingle(),
                data["max_tension_force"].AsSingle(), data["max_compression_force"].AsSingle()),
            data["normal"].AsVector2(), data["length"].AsSingle(), data["impulse"].AsSingle(),
            data["speed"].AsSingle(), data["force"].AsVector2());
        return data.Count != 0;
    }

    /// <summary>Creates a motor on an allocated joint RID at a world-space anchor in pixels.
    /// Body B moves relative to body A. Omit body B to drive a single body relative to the world.
    /// All drives start disabled. A failed call preserves the old joint.</summary>
    public static bool JointMakeMotor(Rid joint, Vector2 anchor, Rid bodyA, Rid bodyB = default) =>
        PhysicsServer2D.Singleton.Call("joint_make_motor", joint, anchor, bodyA, bodyB).AsBool();

    /// <summary>Commands relative anchor velocity in world axes (px/s) and relative angular velocity
    /// (rad/s). A zero force or torque cap disables the corresponding velocity drive.</summary>
    public static bool MotorJointSetVelocity(Rid joint, Vector2 linearVelocity, float angularVelocity,
        float maxForce, float maxTorque) =>
        PhysicsServer2D.Singleton.Call("motor_joint_set_velocity", joint, linearVelocity, angularVelocity,
            maxForce, maxTorque).AsBool();

    /// <summary>Sets the spring target for the driven anchor (pixels) and body angle (radians).
    /// The world-space pose is stored relative to the reference body and follows its motion.</summary>
    public static bool MotorJointSetTarget(Rid joint, Vector2 position, float angle) =>
        PhysicsServer2D.Singleton.Call("motor_joint_set_target", joint, position, angle).AsBool();

    /// <summary>Configures both springs. Zero frequency or cap disables that spring.
    /// Force is in kg·px/s² and torque is in kg·px²/s², as for the velocity drives.</summary>
    public static bool MotorJointSetSpring(Rid joint, float linearHertz, float linearDampingRatio,
        float maxForce, float angularHertz, float angularDampingRatio, float maxTorque) =>
        PhysicsServer2D.Singleton.Call("motor_joint_set_spring", joint, linearHertz, linearDampingRatio,
            maxForce, angularHertz, angularDampingRatio, maxTorque).AsBool();

    /// <summary>Reads motor pose and commands. See JointTryGetConstraintState for net force and torque.</summary>
    public static bool MotorJointTryGetDrive(Rid joint, out Box2DMotorDrive drive)
    {
        using var data = PhysicsServer2D.Singleton.Call("motor_joint_get_drive", joint).AsGodotDictionary();
        drive = data.Count == 0 ? default : new(
            data["position"].AsVector2(), data["angle"].AsSingle(),
            data["target_position"].AsVector2(), data["target_angle"].AsSingle(),
            data["linear_velocity"].AsVector2(), data["angular_velocity"].AsSingle(),
            data["max_velocity_force"].AsSingle(), data["max_velocity_torque"].AsSingle(),
            data["linear_hertz"].AsSingle(), data["linear_damping_ratio"].AsSingle(),
            data["max_spring_force"].AsSingle(), data["angular_hertz"].AsSingle(),
            data["angular_damping_ratio"].AsSingle(), data["max_spring_torque"].AsSingle());
        return data.Count != 0;
    }

    /// <summary>Welds two bodies at a world-space anchor in pixels, preserving their initial relative
    /// pose. Omit the second body to weld the first to the world. A failed call preserves the old joint.</summary>
    public static bool JointMakeWeld(Rid joint, Vector2 anchor, Rid bodyA, Rid bodyB = default) =>
        PhysicsServer2D.Singleton.Call("joint_make_weld", joint, anchor, bodyA, bodyB).AsBool();

    /// <summary>Sets nonnegative linear and angular spring frequencies and damping ratios.
    /// Use zero hertz for a rigid constraint. The linear force cap does not limit torque.</summary>
    public static bool WeldJointSetTuning(Rid joint, float linearHertz, float linearDampingRatio,
        float angularHertz, float angularDampingRatio) =>
        PhysicsServer2D.Singleton.Call("weld_joint_set_tuning", joint, linearHertz, linearDampingRatio,
            angularHertz, angularDampingRatio).AsBool();

    /// <summary>Reads both weld springs. Use JointTryGetConstraintState to read force, torque and separation.</summary>
    public static bool WeldJointTryGetTuning(Rid joint, out Box2DWeldTuning tuning)
    {
        using var data = PhysicsServer2D.Singleton.Call("weld_joint_get_tuning", joint).AsGodotDictionary();
        tuning = data.Count == 0 ? default : new(
            data["linear_hertz"].AsSingle(), data["linear_damping_ratio"].AsSingle(),
            data["angular_hertz"].AsSingle(), data["angular_damping_ratio"].AsSingle());
        return data.Count != 0;
    }

    /// <summary>Replaces a joint with a linear slide at a world-space anchor and axis, locking the
    /// initial relative angle. Body B slides relative to A. With one body it slides relative to the world.</summary>
    public static bool JointMakePrismatic(Rid joint, Vector2 anchor, Vector2 axis, Rid bodyA, Rid bodyB = default) =>
        PhysicsServer2D.Singleton.Call("joint_make_prismatic", joint, anchor, axis, bodyA, bodyB).AsBool();

    /// <summary>Sets the signed target speed in pixels per second and force cap in kg·px/s².</summary>
    public static bool PrismaticJointSetMotor(Rid joint, bool enabled, float speed, float maxForce) =>
        PhysicsServer2D.Singleton.Call("prismatic_joint_set_motor", joint, enabled, speed, maxForce).AsBool();

    /// <summary>Sets signed lower and upper travel stops in pixels from the initial anchor.</summary>
    public static bool PrismaticJointSetLimits(Rid joint, bool enabled, float lower, float upper) =>
        PhysicsServer2D.Singleton.Call("prismatic_joint_set_limits", joint, enabled, lower, upper).AsBool();

    /// <summary>Sets the signed spring target in pixels from the initial anchor.</summary>
    public static bool PrismaticJointSetSpring(Rid joint, bool enabled, float target, float hertz, float dampingRatio) =>
        PhysicsServer2D.Singleton.Call("prismatic_joint_set_spring", joint, enabled, target, hertz, dampingRatio).AsBool();

    public static bool PrismaticJointTryGetDrive(Rid joint, out Box2DPrismaticDrive drive)
    {
        using var data = PhysicsServer2D.Singleton.Call("prismatic_joint_get_drive", joint).AsGodotDictionary();
        drive = data.Count == 0 ? default : new(
            data["translation"].AsSingle(), data["speed"].AsSingle(),
            data["motor_enabled"].AsBool(), data["motor_speed"].AsSingle(),
            data["max_motor_force"].AsSingle(), data["motor_force"].AsSingle(),
            data["spring_enabled"].AsBool(), data["target_translation"].AsSingle(),
            data["hertz"].AsSingle(), data["damping_ratio"].AsSingle(),
            data["limits_enabled"].AsBool(), data["lower_limit"].AsSingle(), data["upper_limit"].AsSingle());
        return data.Count != 0;
    }

    /// <summary>Sets the live wheel's signed travel range in pixels from the first groove endpoint toward the second.
    /// Wakes the attached bodies. Disabling limits permits free axial travel. Recreating the groove restores its original stops.</summary>
    public static bool GrooveJointSetLimits(Rid joint, bool enabled, float lower, float upper) =>
        PhysicsServer2D.Singleton.Call("groove_joint_set_limits", joint, enabled, lower, upper).AsBool();

    /// <summary>Reads both stops even when disabled. Returns false for an unavailable groove joint.</summary>
    public static bool GrooveJointTryGetLimits(Rid joint, out Box2DGrooveLimits limits)
    {
        using var data = PhysicsServer2D.Singleton.Call("groove_joint_get_drive", joint).AsGodotDictionary();
        limits = data.Count == 0 ? default : new(data["limits_enabled"].AsBool(), data["lower_limit"].AsSingle(), data["upper_limit"].AsSingle());
        return data.Count != 0;
    }

    public static bool GrooveJointSetMotor(Rid joint, bool enabled, float speed, float maxTorque) =>
        PhysicsServer2D.Singleton.Call("groove_joint_set_motor", joint, enabled, speed, maxTorque).AsBool();

    public static bool GrooveJointSetSpring(Rid joint, bool enabled, float hertz, float dampingRatio) =>
        PhysicsServer2D.Singleton.Call("groove_joint_set_spring", joint, enabled, hertz, dampingRatio).AsBool();

    public static bool GrooveJointTryGetDrive(Rid joint, out Box2DGrooveDrive drive)
    {
        using var data = PhysicsServer2D.Singleton.Call("groove_joint_get_drive", joint).AsGodotDictionary();
        drive = data.Count == 0 ? default : new(data["motor_enabled"].AsBool(), data["speed"].AsSingle(),
            data["max_torque"].AsSingle(), data["motor_torque"].AsSingle(), data["spring_enabled"].AsBool(),
            data["hertz"].AsSingle(), data["damping_ratio"].AsSingle());
        return data.Count != 0;
    }

    private static readonly StringName BodyCastRayAtPoseMethod = "body_cast_ray_at_pose";
    private static readonly StringName BodyCastShapeAtPoseMethod = "body_cast_shape_at_pose";
    private static readonly StringName BodyOverlapsShapeAtPoseMethod = "body_overlaps_shape_at_pose";

    private static bool ReadBodyCastHit(Collections.Dictionary data, out Box2DBodyCastHit hit)
    {
        hit = data.Count == 0 ? default : new(new(data["rid"].AsRid(), data["generation"].AsUInt64()),
            data["collider_id"].AsUInt64(), data["shape"].AsInt32(), data["position"].AsVector2(),
            data["normal"].AsVector2(), data["fraction"].AsSingle(),
            data["material_id"].AsUInt64(), data["iterations"].AsInt32()) { SegmentIndex = data["segment_index"].AsInt32() };
        return data.Count != 0;
    }

    /// <summary>Casts a world segment against a live body at a hypothetical rigid pose without moving it.
    /// The 64-bit mask selects target layers. Max fraction must be greater than zero and at most one.
    /// Main thread only. Invalid inputs, locked spaces and misses return false.</summary>
    public static bool BodyTryCastRayAtPose(Rid body, Transform2D pose, Vector2 from, Vector2 to,
        out Box2DBodyCastHit hit, ulong collisionMask = ulong.MaxValue, float maxFraction = 1)
    {
        using var data = PhysicsServer2D.Singleton.Call(BodyCastRayAtPoseMethod, body, pose, from, to,
            collisionMask, maxFraction).AsGodotDictionary();
        return ReadBodyCastHit(data, out hit);
    }

    /// <summary>Sweeps a circle, capsule, rectangle, segment or convex polygon from a rigid world transform
    /// against only this body at the supplied rigid pose. Margin expands the query in pixels.
    /// CanEncroach allows a small approach when initially touching with a positive proxy radius.
    /// World boundaries ignore this flag and skip probes already penetrating the boundary.
    /// As with BodyTryCastRayAtPose, call on the main thread. Misses and invalid input return false.</summary>
    public static bool BodyTryCastShapeAtPose(Rid body, Transform2D pose, Shape2D shape, Transform2D transform,
        Vector2 translation, out Box2DBodyCastHit hit, ulong collisionMask = ulong.MaxValue, float margin = 0,
        float maxFraction = 1, bool canEncroach = false)
    {
        hit = default;
        if (!GodotObject.IsInstanceValid(shape)) return false;
        using var data = PhysicsServer2D.Singleton.Call(BodyCastShapeAtPoseMethod, body, pose, shape.GetRid(),
            transform, translation, collisionMask, margin, maxFraction, canEncroach).AsGodotDictionary();
        System.GC.KeepAlive(shape);
        return ReadBodyCastHit(data, out hit);
    }

    /// <summary>Tests the same convex query shapes as BodyTryCastShapeAtPose, without sweeping or moving
    /// the body. Call on the main thread with rigid world transforms. Invalid queries return false.</summary>
    public static bool BodyOverlapsShapeAtPose(Rid body, Transform2D pose, Shape2D shape, Transform2D transform,
        ulong collisionMask = ulong.MaxValue, float margin = 0)
    {
        if (!GodotObject.IsInstanceValid(shape)) return false;
        bool overlaps = PhysicsServer2D.Singleton.Call(BodyOverlapsShapeAtPoseMethod, body, pose, shape.GetRid(),
            transform, collisionMask, margin).AsBool();
        System.GC.KeepAlive(shape);
        return overlaps;
    }

    private static readonly StringName CastMoverMethod = "space_cast_mover";
    private static readonly StringName CollideMoverMethod = "space_collide_mover";
    private static readonly StringName SolveMoverPlanesMethod = "mover_solve_planes";

    /// <summary>Queries solid bodies on the main thread. Returns true for any valid cast, with fraction
    /// 1 for unobstructed travel. For existing contacts use SpaceCollideMover. Exclude the character's
    /// own body. The mask selects 64-bit categories regardless of target masks.</summary>
    public static bool SpaceTryCastMover(Rid space, Box2DMoverCapsule mover, Vector2 translation,
        out float fraction, ulong collisionMask = ulong.MaxValue, Collections.Array<Rid> exclude = null)
    {
        using var empty = new Collections.Array();
        fraction = PhysicsServer2D.Singleton.Call(CastMoverMethod, space, mover.Origin, mover.CenterA, mover.CenterB,
            mover.Radius, translation, collisionMask, exclude == null ? Variant.From(empty) : Variant.From(exclude)).AsSingle();
        return fraction >= 0 && fraction <= 1;
    }

    private static Box2DMoverPlane[] ReadMoverPlanes(Collections.Array data)
    {
        var planes = new Box2DMoverPlane[data.Count];
        for (int i = 0; i < planes.Length; ++i)
        {
            using var item = data[i].AsGodotDictionary();
            planes[i] = new(item["rid"].AsRid(), item["collider_id"].AsUInt64(), item["shape"].AsInt32(),
                item["generation"].AsUInt64(), item["point"].AsVector2(), item["normal"].AsVector2(), item["offset"].AsSingle(),
                item["material_id"].AsUInt64()) { SegmentIndex = item["segment_index"].AsInt32() };
        }
        return planes;
    }

    /// <summary>Collects solid body contacts on the main thread, ignoring sensors. Returns
    /// empty on invalid input or no contacts. Request 1 to 4096 planes. Exclude the mover's own body.</summary>
    public static Box2DMoverPlane[] SpaceCollideMover(Rid space, Box2DMoverCapsule mover,
        ulong collisionMask = ulong.MaxValue, Collections.Array<Rid> exclude = null, int maxResults = 32)
    {
        using var empty = new Collections.Array();
        using var data = PhysicsServer2D.Singleton.Call(CollideMoverMethod, space, mover.Origin, mover.CenterA, mover.CenterB,
            mover.Radius, collisionMask, exclude == null ? Variant.From(empty) : Variant.From(exclude), maxResults).AsGodotArray();
        return ReadMoverPlanes(data);
    }

    /// <summary>On the main thread, corrects target displacement relative to the queried capsule
    /// origin. Clips inward velocity on planes that supplied a push and have ClipVelocity enabled.
    /// Empty input preserves both vectors. Invalid planes or negative push limits return false.</summary>
    public static bool TrySolveMoverPlanes(Vector2 targetDelta, Vector2 velocity,
        System.ReadOnlySpan<Box2DMoverPlane> planes, out Box2DMoverSolution solution)
    {
        solution = default;
        if (planes.Length > 4096) return false;
        var equations = new Vector3[planes.Length];
        var limits = new float[planes.Length];
        var clips = new byte[planes.Length];
        for (int i = 0; i < planes.Length; ++i)
        {
            var normal = planes[i].Normal;
            equations[i] = new(normal.X, normal.Y, planes[i].Offset);
            limits[i] = planes[i].PushLimit;
            clips[i] = (byte)(planes[i].ClipVelocity ? 1 : 0);
        }
        using var data = PhysicsServer2D.Singleton.Call(SolveMoverPlanesMethod, targetDelta, velocity, equations, limits, clips).AsGodotDictionary();
        if (data.Count == 0) return false;
        solution = new(data["delta"].AsVector2(), data["velocity"].AsVector2(), data["pushes"].AsFloat32Array(), data["iterations"].AsInt32());
        return true;
    }

    private static readonly StringName SetCollisionTuningMethod = "body_set_collision_tuning";
    private static readonly StringName GetCollisionTuningMethod = "body_get_collision_tuning";
    private static readonly StringName GetMotionBoundsMethod = "body_get_motion_bounds";

    /// <summary>Sets all three collision options together on the main thread, including before
    /// attachment to a space. Settings survive space changes. Leaves the body's bullet flag and
    /// existing contact manifolds intact. Invalid values or a locked space return false.</summary>
    public static bool BodyTrySetCollisionTuning(Rid body, Box2DCollisionTuning tuning) =>
        PhysicsServer2D.Singleton.Call(SetCollisionTuningMethod, body, tuning.SafetyFactor,
            tuning.AllowFastRotation, tuning.EnableContactRecycling).AsBool();

    /// <summary>Reads native or stored settings on the main thread. Returns false for invalid
    /// bodies and locked spaces. Use a with-expression on Tuning to change individual options.</summary>
    public static bool BodyTryGetCollisionTuning(Rid body, out Box2DCollisionState state)
    {
        using var data = PhysicsServer2D.Singleton.Call(GetCollisionTuningMethod, body).AsGodotDictionary();
        state = data.Count == 0 ? default : new(new(data["safety_factor"].AsSingle(), data["allow_fast_rotation"].AsBool(),
            data["enable_contact_recycling"].AsBool()), data["bullet"].AsBool(), data["live"].AsBool());
        return data.Count != 0;
    }

    private static readonly StringName GetMotionStateMethod = "body_get_motion_state";
    private static readonly StringName SetTargetTransformMethod = "body_set_target_transform";
    private static readonly StringName GetPointVelocityMethod = "body_get_point_velocity";
    private static readonly StringName ClearForcesMethod = "body_clear_forces";

    /// <summary>Enables or disables a body without detaching it from its space. Disabled bodies
    /// do not move, collide or participate in spatial queries. Their attachments and joints survive.
    /// Disabling discards dynamic velocity and accumulated forces. Enabling restores constant forces
    /// and wakes nonstatic bodies at their current pose. The setting persists across space changes.
    /// Call on the main thread outside a step.</summary>
    public static bool BodyTrySetSimulationEnabled(Rid body, bool enabled) =>
        PhysicsServer2D.Singleton.Call("body_set_simulation_enabled", body, enabled).AsBool();

    /// <summary>Reads the live Box2D enabled flag or a detached body's stored setting. Defaults to true.
    /// Returns false for invalid handles, locked spaces and calls outside the main thread.</summary>
    public static bool BodyTryGetSimulationEnabled(Rid body, out bool enabled)
    {
        using var value = PhysicsServer2D.Singleton.Call("body_get_simulation_enabled", body);
        enabled = value.VariantType == Variant.Type.Bool && value.AsBool();
        return value.VariantType == Variant.Type.Bool;
    }

    /// <summary>Predicts an enabled dynamic body's path by stepping an isolated copy of its whole space.
    /// Applies a single optional impulse (kg·px/s) at a world-axis offset in pixels from the center of mass.
    /// Returns 1 to 600 steps, optionally ending at the first interacting contact. Delta is seconds per
    /// step (0.00001 to 1). Invalid requests return an empty array. Call on the main thread between steps.
    /// This synchronous preview uses current area forces and damping, constant body loads, native joints,
    /// materials and collision filters. It does not run scripts, recompute area membership or one-way directions, advance static
    /// body conveyor logic or deliver events. Use sparingly as cost grows with world size and step count.</summary>
    public static Box2DTrajectorySample[] BodyPredictTrajectory(Rid body, int steps, float delta,
        Vector2 impulse = default, Vector2 offset = default, bool stopOnContact = false)
    {
        using var data = PhysicsServer2D.Singleton.Call("body_predict_trajectory", body, steps, delta, impulse, offset, stopOnContact).AsGodotArray();
        var samples = new Box2DTrajectorySample[data.Count];
        for (int i = 0; i < samples.Length; ++i)
        {
            using var item = data[i].AsGodotDictionary();
            Box2DPredictedContact? contact = null;
            if (item.ContainsKey("collider"))
            {
                contact = new Box2DPredictedContact(new(body, item["generation"].AsUInt64()),
                    new(item["collider"].AsRid(), item["collider_generation"].AsUInt64()),
                    item["point"].AsVector2(), item["normal"].AsVector2(), item["normal_impulse"].AsSingle(),
                    item["material_id"].AsUInt64());
            }
            samples[i] = new(item["time"].AsSingle(), item["transform"].AsTransform2D(),
                item["linear_velocity"].AsVector2(), item["angular_velocity"].AsSingle(), item["awake"].AsBool(), contact);
        }
        return samples;
    }

    /// <summary>Reads the live solver pose, velocities and effective body parameters. Call on
    /// the main thread outside a physics step. Detached or unavailable bodies return false.</summary>
    public static bool BodyTryGetMotionState(Rid body, out Box2DMotionState state)
    {
        using var data = PhysicsServer2D.Singleton.Call(GetMotionStateMethod, body).AsGodotDictionary();
        state = data.Count == 0 ? default : new(data["transform"].AsTransform2D(),
            data["linear_velocity"].AsVector2(), data["angular_velocity"].AsSingle(),
            data["local_center"].AsVector2(), data["world_center"].AsVector2(),
            data["mass"].AsSingle(), data["inertia"].AsSingle(), data["linear_damping"].AsSingle(),
            data["angular_damping"].AsSingle(), data["gravity_scale"].AsSingle(),
            data["fixed_rotation"].AsBool(), data["sleep_enabled"].AsBool(), data["awake"].AsBool());
        return data.Count != 0;
    }

    /// <summary>Sets velocities to approach a rigid world pose over the next step in seconds.
    /// Useful for moving platforms. The pose does not change immediately and velocities persist
    /// after the step. Fixed rotation ignores the target angle. Contacts, damping and speed limits
    /// may prevent exact arrival. Returns false if the body remains asleep, is static or unavailable,
    /// or input is invalid. Call on the main thread outside a physics step.</summary>
    public static bool BodyTrySetTargetTransform(Rid body, Transform2D target, float timeStep, bool wake = true) =>
        PhysicsServer2D.Singleton.Call(SetTargetTransformMethod, body, target, timeStep, wake).AsBool();

    private static bool TryPointVelocity(Rid body, Vector2 point, bool local, out Vector2 velocity)
    {
        using var data = PhysicsServer2D.Singleton.Call(GetPointVelocityMethod, body, point, local);
        bool valid = data.VariantType == Variant.Type.Vector2;
        velocity = valid ? data.AsVector2() : default;
        return valid;
    }

    /// <summary>Returns the world velocity in pixels per second at a point expressed in the
    /// body's rotating local frame in pixels. Call on the main thread outside a physics step.</summary>
    public static bool BodyTryGetLocalPointVelocity(Rid body, Vector2 localPoint, out Vector2 velocity) =>
        TryPointVelocity(body, localPoint, true, out velocity);

    /// <summary>Returns the world velocity in pixels per second at a world position in pixels,
    /// including rotation. Call on the main thread outside a physics step.</summary>
    public static bool BodyTryGetWorldPointVelocity(Rid body, Vector2 worldPoint, out Vector2 velocity) =>
        TryPointVelocity(body, worldPoint, false, out velocity);

    /// <summary>Clears the dynamic body's accumulated force and torque for the next step.
    /// Velocities, impulses and persistent forces are preserved. Returns false for unavailable
    /// or non-dynamic bodies. Call on the main thread outside a physics step.</summary>
    public static bool BodyClearForces(Rid body) =>
        PhysicsServer2D.Singleton.Call(ClearForcesMethod, body).AsBool();

    /// <summary>Gets live motion extents for a finite dynamic or kinematic body on the main thread.
    /// Returns false for static, detached, empty or unbounded bodies and locked spaces.</summary>
    public static bool BodyTryGetMotionBounds(Rid body, out Box2DMotionBounds bounds)
    {
        using var data = PhysicsServer2D.Singleton.Call(GetMotionBoundsMethod, body).AsGodotDictionary();
        bounds = data.Count == 0 ? default : new(data["bounds"].AsRect2(), data["world_center"].AsVector2(),
            data["min_extent"].AsSingle(), data["max_extent"].AsSingle(), data["max_extent_origin"].AsSingle());
        return data.Count != 0;
    }

    private static readonly StringName SetSleepThresholdsMethod = "space_set_sleep_thresholds";
    private static readonly StringName GetSleepThresholdsMethod = "space_get_sleep_thresholds";
    private static readonly StringName SetBodySleepThresholdMethod = "body_set_sleep_threshold";
    private static readonly StringName GetBodySleepThresholdMethod = "body_get_sleep_threshold";
    private static readonly StringName SetUseWorldSleepThresholdsMethod = "body_set_use_world_sleep_thresholds";
    private static readonly StringName GetUseWorldSleepThresholdsMethod = "body_get_use_world_sleep_thresholds";

    public static bool SpaceTrySetSleepThresholds(Rid space, float linear, float angular)
    {
        if (!float.IsFinite(linear) || !float.IsFinite(angular) || linear < 0 || angular < 0)
            throw new System.ArgumentOutOfRangeException(nameof(linear));
        return PhysicsServer2D.Singleton.Call(SetSleepThresholdsMethod, space, linear, angular).AsBool();
    }

    public static bool SpaceTryGetSleepThresholds(Rid space, out float linear, out float angular)
    {
        var thresholds = PhysicsServer2D.Singleton.Call(GetSleepThresholdsMethod, space).AsVector2();
        linear = thresholds.X; angular = thresholds.Y;
        return linear >= 0 && angular >= 0;
    }

    // Combined native speed threshold; select the per-body policy to use this value.
    public static bool BodyTrySetSleepThreshold(Rid body, float threshold)
    {
        if (!float.IsFinite(threshold) || threshold < 0) throw new System.ArgumentOutOfRangeException(nameof(threshold));
        return PhysicsServer2D.Singleton.Call(SetBodySleepThresholdMethod, body, threshold).AsBool();
    }

    public static bool BodyTryGetSleepThreshold(Rid body, out float threshold)
    {
        threshold = PhysicsServer2D.Singleton.Call(GetBodySleepThresholdMethod, body).AsSingle();
        return threshold >= 0;
    }

    public static bool BodyTrySetUseWorldSleepThresholds(Rid body, bool enabled)
        => PhysicsServer2D.Singleton.Call(SetUseWorldSleepThresholdsMethod, body, enabled).AsBool();

    public static bool BodyTryGetUseWorldSleepThresholds(Rid body, out bool enabled)
    {
        int value = PhysicsServer2D.Singleton.Call(GetUseWorldSleepThresholdsMethod, body).AsInt32();
        enabled = value == 1;
        return value is 0 or 1;
    }

    private static readonly StringName SetIgnoreSpeculativeContactsMethod = "body_set_ignore_speculative_contacts";
    private static readonly StringName GetIgnoreSpeculativeContactsMethod = "body_get_ignore_speculative_contacts";

    /// <summary>
    /// By default only contacts with a positive total normal impulse are reported. Set this to false
    /// to include speculative points in direct body state queries. The contact limit still applies.
    /// </summary>
    public static bool BodyTrySetIgnoreSpeculativeContacts(Rid body, bool enabled)
        => PhysicsServer2D.Singleton.Call(SetIgnoreSpeculativeContactsMethod, body, enabled).AsBool();

    /// <summary>Reads the speculative contact filter for a Box2D body.</summary>
    public static bool BodyTryGetIgnoreSpeculativeContacts(Rid body, out bool enabled)
    {
        int value = PhysicsServer2D.Singleton.Call(GetIgnoreSpeculativeContactsMethod, body).AsInt32();
        enabled = value == 1;
        return value is 0 or 1;
    }

    private static readonly StringName SetAllowedPenetrationMethod = "space_set_allowed_penetration";
    private static readonly StringName GetAllowedPenetrationMethod = "space_get_allowed_penetration";
    public static bool SpaceTrySetAllowedPenetration(Rid space, float distance)
    {
        if (!float.IsFinite(distance) || distance < 0) throw new System.ArgumentOutOfRangeException(nameof(distance));
        return PhysicsServer2D.Singleton.Call(SetAllowedPenetrationMethod, space, distance).AsBool();
    }
    public static bool SpaceTryGetAllowedPenetration(Rid space, out float distance)
    {
        distance = PhysicsServer2D.Singleton.Call(GetAllowedPenetrationMethod, space).AsSingle();
        return distance >= 0;
    }

    private static readonly StringName SetTimeToSleepMethod = "space_set_time_to_sleep";
    private static readonly StringName GetTimeToSleepMethod = "space_get_time_to_sleep";
    public static bool SpaceTrySetTimeToSleep(Rid space, float seconds)
    {
        if (!float.IsFinite(seconds) || seconds < 0) throw new System.ArgumentOutOfRangeException(nameof(seconds));
        return PhysicsServer2D.Singleton.Call(SetTimeToSleepMethod, space, seconds).AsBool();
    }
    public static bool SpaceTryGetTimeToSleep(Rid space, out float seconds)
    {
        seconds = PhysicsServer2D.Singleton.Call(GetTimeToSleepMethod, space).AsSingle();
        return seconds >= 0;
    }

    private static readonly StringName SetExecutionModeMethod = "space_set_execution_mode";
    private static readonly StringName GetExecutionModeMethod = "space_get_execution_mode";
    private static readonly StringName GetLastStepThreadMethod = "space_get_last_step_thread_id";
    public static bool SpaceTrySetExecutionMode(Rid space, BoxWorldExecutionMode mode)
    {
        if (mode is not BoxWorldExecutionMode.Native and not BoxWorldExecutionMode.ManagedSerial) throw new System.ArgumentOutOfRangeException(nameof(mode));
        return PhysicsServer2D.Singleton.Call(SetExecutionModeMethod, space, (int)mode).AsBool();
    }
    public static bool SpaceTryGetExecutionMode(Rid space, out BoxWorldExecutionMode mode)
    {
        int value = PhysicsServer2D.Singleton.Call(GetExecutionModeMethod, space).AsInt32();
        mode = (BoxWorldExecutionMode)value;
        return value is 0 or 1;
    }
    public static ulong SpaceGetLastStepThreadId(Rid space) => PhysicsServer2D.Singleton.Call(GetLastStepThreadMethod, space).AsUInt64();

    private static readonly StringName IntersectShape64Method = "space_intersect_shape64";
    private static readonly StringName CastShape64Method = "space_cast_shape64";

    private static void ValidateShapeQuery(PhysicsShapeQueryParameters2D parameters, int maxResults)
    {
        System.ArgumentNullException.ThrowIfNull(parameters);
        if (!parameters.ShapeRid.IsValid || !parameters.Transform.IsFinite() || parameters.Transform.Determinant() == 0 || !parameters.Motion.IsFinite() || !float.IsFinite(parameters.Margin) || parameters.Margin < 0) throw new System.ArgumentException("A finite, invertible shape query with a nonnegative margin is required.", nameof(parameters));
        if (maxResults < 0 || maxResults > 65536) throw new System.ArgumentOutOfRangeException(nameof(maxResults));
    }

    private static Box2DQueryHit[] ShapeQuery(Rid space, PhysicsShapeQueryParameters2D parameters, ulong collisionMask, int maxResults, bool cast)
    {
        ValidateShapeQuery(parameters, maxResults);
        using var data = PhysicsServer2D.Singleton.Call(cast ? CastShape64Method : IntersectShape64Method, space, parameters, collisionMask, maxResults).AsGodotArray();
        var hits = new Box2DQueryHit[data.Count];
        for (int i = 0; i < hits.Length; ++i) { using var entry = data[i].AsGodotDictionary(); hits[i] = new(entry, cast); }
        return hits;
    }

    private static Box2DCastHit[] ReadCastHits(Collections.Array data)
    {
        var hits = new Box2DCastHit[data.Count];
        for (int i = 0; i < hits.Length; ++i)
        {
            using var item = data[i].AsGodotDictionary();
            hits[i] = new(item["rid"].AsRid(), item["collider_id"].AsUInt64(), item["shape"].AsInt32(),
                item["generation"].AsUInt64(), item["is_area"].AsBool(), item["position"].AsVector2(),
                item["normal"].AsVector2(), item["fraction"].AsSingle(), item["material_id"].AsUInt64())
                { SegmentIndex = item["segment_index"].AsInt32() };
        }
        return hits;
    }

    /// <summary>Returns up to maxResults ray hits nearest first, one per attachment, ignoring zero-fraction
    /// hits. StaticTreeOnly restricts results to static bodies, excluding areas, moving bodies and infinite
    /// world boundaries. Use 0 to 65536 results. Call on the main thread outside a physics step.</summary>
    public static Box2DCastHit[] SpaceIntersectRayAll(Rid space, Vector2 from, Vector2 to,
        ulong collisionMask = ulong.MaxValue, bool collideWithBodies = true, bool collideWithAreas = false,
        Collections.Array<Rid> exclude = null, int maxResults = 32, bool staticTreeOnly = false)
    {
        if (!from.IsFinite() || !to.IsFinite()) throw new System.ArgumentOutOfRangeException(nameof(from));
        if (maxResults < 0 || maxResults > 65536) throw new System.ArgumentOutOfRangeException(nameof(maxResults));
        using var empty = new Collections.Array();
        using var data = PhysicsServer2D.Singleton.Call("space_intersect_ray_all64", space, from, to, collisionMask,
            collideWithBodies, collideWithAreas, exclude == null ? Variant.From(empty) : Variant.From(exclude),
            maxResults, staticTreeOnly).AsGodotArray();
        return ReadCastHits(data);
    }

    /// <summary>Sweeps a circle, capsule, rectangle, segment or convex polygon and returns the nearest hits
    /// per attachment. Margin expands the shape in pixels. Initial overlaps are ignored. Uses the same ordering,
    /// static body scope and thread restrictions as SpaceIntersectRayAll.</summary>
    public static Box2DCastHit[] SpaceCastShapeAll(Rid space, Shape2D shape, Transform2D transform, Vector2 motion,
        ulong collisionMask = ulong.MaxValue, float margin = 0, bool collideWithBodies = true,
        bool collideWithAreas = false, Collections.Array<Rid> exclude = null, int maxResults = 32, bool staticTreeOnly = false)
    {
        System.ArgumentNullException.ThrowIfNull(shape);
        if (maxResults < 0 || maxResults > 65536) throw new System.ArgumentOutOfRangeException(nameof(maxResults));
        using var parameters = new PhysicsShapeQueryParameters2D
        {
            Shape = shape, Transform = transform, Motion = motion, Margin = margin,
            CollideWithBodies = collideWithBodies, CollideWithAreas = collideWithAreas, Exclude = exclude ?? new()
        };
        ValidateShapeQuery(parameters, maxResults);
        using var data = PhysicsServer2D.Singleton.Call("space_cast_shape_all64", space, parameters,
            collisionMask, maxResults, staticTreeOnly).AsGodotArray();
        return ReadCastHits(data);
    }

    public static Box2DQueryHit[] SpaceIntersectShape(Rid space, PhysicsShapeQueryParameters2D parameters, ulong collisionMask = ulong.MaxValue, int maxResults = 32) => ShapeQuery(space, parameters, collisionMask, maxResults, false);
    public static Box2DQueryHit[] SpaceCastShapeAll(Rid space, PhysicsShapeQueryParameters2D parameters, ulong collisionMask = ulong.MaxValue, int maxResults = 32) => ShapeQuery(space, parameters, collisionMask, maxResults, true);
    public static bool SpaceCastShape(Rid space, PhysicsShapeQueryParameters2D parameters, out Box2DQueryHit hit, ulong collisionMask = ulong.MaxValue)
    {
        var hits = ShapeQuery(space, parameters, collisionMask, 1, true);
        hit = hits.Length == 0 ? default : hits[0];
        return hits.Length != 0;
    }

    private static readonly StringName SetCollisionFilterMethod = "object_set_collision_filter";
    private static readonly StringName GetCollisionFilterMethod = "object_get_collision_filter";
    private static readonly StringName IntersectPoint64Method = "space_intersect_point64";
    private static readonly StringName IntersectRay64Method = "space_intersect_ray64";

    public static bool ObjectSetCollisionFilter(Rid bodyOrArea, BoxCollisionFilter filter) => PhysicsServer2D.Singleton.Call(SetCollisionFilterMethod, bodyOrArea, filter.CategoryBits, filter.MaskBits, filter.GroupIndex).AsBool();
    public static bool ObjectTryGetCollisionFilter(Rid bodyOrArea, out BoxCollisionFilter filter)
    {
        using var data = PhysicsServer2D.Singleton.Call(GetCollisionFilterMethod, bodyOrArea).AsGodotDictionary();
        filter = data.Count == 0 ? default : new(data["category"].AsUInt64(), data["mask"].AsUInt64(), data["group"].AsInt32());
        return data.Count != 0;
    }

    public static Box2DQueryHit[] SpaceIntersectPoint(Rid space, Vector2 position, ulong collisionMask = ulong.MaxValue, bool collideWithBodies = true, bool collideWithAreas = false, Collections.Array<Rid> exclude = null, int maxResults = 32)
    {
        if (!position.IsFinite()) throw new System.ArgumentOutOfRangeException(nameof(position));
        if (maxResults < 0 || maxResults > 65536) throw new System.ArgumentOutOfRangeException(nameof(maxResults));
        using var empty = new Collections.Array();
        using var data = PhysicsServer2D.Singleton.Call(IntersectPoint64Method, space, position, collisionMask, collideWithBodies, collideWithAreas, exclude == null ? Variant.From(empty) : Variant.From(exclude), maxResults).AsGodotArray();
        var hits = new Box2DQueryHit[data.Count];
        for (int i = 0; i < hits.Length; ++i) { using var entry = data[i].AsGodotDictionary(); hits[i] = new(entry, false); }
        return hits;
    }

    public static bool SpaceIntersectRay(Rid space, Vector2 from, Vector2 to, out Box2DQueryHit hit, ulong collisionMask = ulong.MaxValue, bool collideWithBodies = true, bool collideWithAreas = false, Collections.Array<Rid> exclude = null, bool hitFromInside = false)
    {
        if (!from.IsFinite() || !to.IsFinite()) throw new System.ArgumentOutOfRangeException(nameof(from));
        using var empty = new Collections.Array();
        using var data = PhysicsServer2D.Singleton.Call(IntersectRay64Method, space, from, to, collisionMask, collideWithBodies, collideWithAreas, exclude == null ? Variant.From(empty) : Variant.From(exclude), hitFromInside).AsGodotDictionary();
        hit = data.Count == 0 ? default : new(data, true);
        return data.Count != 0;
    }

    public static void SpaceExplode64(Rid space, Vector2 position, float radius, float falloff, float impulsePerLength, ulong collisionMask = ulong.MaxValue)
    {
        if (!position.IsFinite() || !float.IsFinite(radius) || !float.IsFinite(falloff) || !float.IsFinite(impulsePerLength) || radius < 0 || falloff < 0) throw new System.ArgumentOutOfRangeException(nameof(radius));
        PhysicsServer2D.Singleton.Call(ExplodeMethod, space, position, radius, falloff, impulsePerLength, collisionMask);
    }

    private static readonly StringName GetContactManifoldsMethod = "body_get_contact_manifolds";

    /// <summary>Reads touching solid contacts, including speculative points, independently of hit events
    /// and the body's reported-contact limit. Main thread only. Returns empty for invalid or locked
    /// bodies or limits outside 1 to 4096. The limit counts manifolds, each with up to two points.</summary>
    public static Box2DContactManifold[] BodyGetContactManifolds(Rid body, int maxResults = 64) =>
        GetContactManifolds(body, 0, maxResults);

    /// <summary>Like BodyGetContactManifolds, restricted to all fixtures of a single attachment.
    /// A disabled or removed attachment returns an empty array.</summary>
    public static Box2DContactManifold[] ShapeGetContactManifolds(Box2DShapeInstance instance, int maxResults = 64) =>
        instance.Generation == 0 ? [] : GetContactManifolds(instance.Body, instance.Generation, maxResults);

    private static Box2DContactManifold[] GetContactManifolds(Rid body, ulong generation, int limit)
    {
        using var data = PhysicsServer2D.Singleton.Call(GetContactManifoldsMethod, body, generation, limit).AsGodotArray();
        var result = new Box2DContactManifold[data.Count];
        for (int i = 0; i < result.Length; ++i)
        {
            using var entry = data[i].AsGodotDictionary();
            using var samples = entry["points"].AsGodotArray();
            var points = new Box2DManifoldPoint[samples.Count];
            for (int j = 0; j < points.Length; ++j)
            {
                using var point = samples[j].AsGodotDictionary();
                points[j] = new(point["id"].AsInt32(), point["persisted"].AsBool(),
                    point["anchor_a"].AsVector2(), point["anchor_b"].AsVector2(), point["separation"].AsSingle(),
                    point["normal_impulse"].AsSingle(), point["tangent_impulse"].AsSingle(), point["total_normal_impulse"].AsSingle());
            }
            result[i] = new(entry["contact_id"].AsUInt64(),
                new(entry["body_a"].AsRid(), entry["generation_a"].AsUInt64()),
                new(entry["body_b"].AsRid(), entry["generation_b"].AsUInt64()),
                entry["material_a"].AsUInt64(), entry["material_b"].AsUInt64(), entry["normal"].AsVector2(),
                entry["rolling_impulse"].AsSingle(), points);
        }
        return result;
    }

    private static readonly StringName EnableHitEventsMethod = "body_enable_hit_events";
    private static readonly StringName AreHitEventsEnabledMethod = "body_are_hit_events_enabled";
    private static readonly StringName GetContactHitEventsMethod = "space_get_contact_hit_events";
    /// <summary>Overrides event requests for one solid body attachment, including when detached or disabled.
    /// Contacts is sampled when a new contact forms. Hits and sensor detection change on subsequent steps.
    /// Does not disable solid collision response. Call on the main thread outside a physics step.</summary>
    public static bool TrySetShapeEvents(Box2DShapeInstance shape, BoxShapeEvents events) =>
        PhysicsServer2D.Singleton.Call("body_set_shape_events", shape.Body, shape.Generation,
            events.Contacts, events.Hits, events.Sensors).AsBool();

    /// <summary>Restores contact and sensor detection and inherits the current body hit setting.</summary>
    public static bool TryResetShapeEvents(Box2DShapeInstance shape) =>
        PhysicsServer2D.Singleton.Call("body_reset_shape_events", shape.Body, shape.Generation).AsBool();

    /// <summary>Reads the effective settings for a body attachment. Returns false for separation rays,
    /// expired handles, locked spaces or calls outside the main thread.</summary>
    public static bool TryGetShapeEvents(Box2DShapeInstance shape, out BoxShapeEvents events, out bool overridden)
    {
        using var data = PhysicsServer2D.Singleton.Call("body_get_shape_events", shape.Body, shape.Generation).AsGodotDictionary();
        overridden = data.Count != 0 && data["overridden"].AsBool();
        events = data.Count == 0 ? default : new(data["contacts"].AsBool(), data["hits"].AsBool(), data["sensors"].AsBool());
        return data.Count != 0;
    }

    public static bool BodyEnableHitEvents(Rid body, bool enabled) => PhysicsServer2D.Singleton.Call(EnableHitEventsMethod, body, enabled).AsBool();
    public static bool BodyAreHitEventsEnabled(Rid body) => PhysicsServer2D.Singleton.Call(AreHitEventsEnabledMethod, body).AsBool();
    private static readonly StringName GetSensorEvents2DMethod = "space_get_sensor_events";

    /// <summary>Copies area attachment transitions in the last completed step. Read once per
    /// physics tick on the main thread. Reads leave events available until the next step.
    /// An optional body or area RID selects either side, including a freed owner. Entries
    /// precede exits. Multiple overlapping pieces of a compound attachment produce a single
    /// pair. Locked or invalid spaces return empty. No monitor callback is required.</summary>
    public static Box2DSensorEvent[] SpaceGetSensorEvents(Rid space, Rid bodyOrArea = default)
    {
        using var data = PhysicsServer2D.Singleton.Call(GetSensorEvents2DMethod, space, bodyOrArea).AsGodotArray();
        var result = new Box2DSensorEvent[data.Count];
        for (int i = 0; i < result.Length; ++i)
        {
            using var item = data[i].AsGodotDictionary();
            result[i] = new(item["step"].AsUInt64(), item["began"].AsBool(),
                new(space, item["begin_step"].AsUInt64(),
                    new(item["area"].AsRid(), item["sensor_generation"].AsUInt64()),
                    new(item["visitor"].AsRid(), item["visitor_generation"].AsUInt64()),
                    item["area_instance_id"].AsUInt64(), item["visitor_instance_id"].AsUInt64(),
                    item["visitor_is_area"].AsBool()));
        }
        return result;
    }

    private static readonly StringName GetContactEventsMethod = "space_get_contact_events";
    private static readonly StringName GetTouchingPairsMethod = "space_get_touching_pairs";

    private static Box2DContactPair ReadContactPair(Rid space, Collections.Dictionary data) =>
        new(space, data["contact_id"].AsUInt64(), data["begin_step"].AsUInt64(),
            new(data["body_a"].AsRid(), data["generation_a"].AsUInt64()),
            new(data["body_b"].AsRid(), data["generation_b"].AsUInt64()),
            data["instance_id_a"].AsUInt64(), data["instance_id_b"].AsUInt64(),
            data["material_a"].AsUInt64(), data["material_b"].AsUInt64());

    /// <summary>Copies all solid contact transitions for the last completed space step, with ends
    /// before begins. Poll once per physics tick on the main thread. Reads do not consume events.
    /// A nonempty body RID filters either side and can still match an exit after the body was freed.
    /// Hit events and reported contacts need not be enabled. Invalid or locked spaces return empty.</summary>
    public static Box2DContactEvent[] SpaceGetContactEvents(Rid space, Rid body = default)
    {
        using var data = PhysicsServer2D.Singleton.Call(GetContactEventsMethod, space, body).AsGodotArray();
        var result = new Box2DContactEvent[data.Count];
        for (int i = 0; i < result.Length; ++i)
        {
            using var item = data[i].AsGodotDictionary();
            result[i] = new(item["step"].AsUInt64(), item["began"].AsBool(), ReadContactPair(space, item));
        }
        return result;
    }

    /// <summary>Copies solid fixture pairs touching at the last completed step, optionally restricted
    /// to either side of a body RID. Compound attachments may produce several fixture pairs.
    /// Changes made between steps appear after the next step. Call on the main thread. Invalid or
    /// locked spaces return empty.</summary>
    public static Box2DContactPair[] SpaceGetTouchingPairs(Rid space, Rid body = default)
    {
        using var data = PhysicsServer2D.Singleton.Call(GetTouchingPairsMethod, space, body).AsGodotArray();
        var result = new Box2DContactPair[data.Count];
        for (int i = 0; i < result.Length; ++i)
        {
            using var item = data[i].AsGodotDictionary();
            result[i] = ReadContactPair(space, item);
        }
        return result;
    }

    public static Box2DContactHitEvent[] SpaceGetContactHitEvents(Rid space)
    {
        using var data = PhysicsServer2D.Singleton.Call(GetContactHitEventsMethod, space).AsGodotArray();
        var result = new Box2DContactHitEvent[data.Count];
        for (int i = 0; i < data.Count; ++i)
        {
            using var entry = data[i].AsGodotDictionary();
            result[i] = new(entry);
        }
        return result;
    }

    private static readonly StringName GetShapeGenerationMethod = "body_get_shape_generation";
    private static readonly StringName IsShapeGenerationValidMethod = "body_is_shape_generation_valid";
    private static readonly StringName GetShapeInstanceTransformMethod = "body_get_shape_instance_transform";
    private static readonly StringName SetShapeInstanceTransformMethod = "body_set_shape_instance_transform";
    private static readonly StringName SetShapeInstanceDisabledMethod = "body_set_shape_instance_disabled";

    private static readonly StringName ApplyShapeWindMethod = "body_apply_shape_wind";
    private static readonly StringName ApplyShapeBuoyancyMethod = "body_apply_shape_buoyancy";

    /// <summary>Submits wind in world pixels per second for one step. Requires a dynamic circle, capsule or convex polygon in a space that has stepped.</summary>
    public static bool TryApplyWind(Box2DShapeInstance instance, Vector2 wind, float drag, float lift, bool wake = true)
        => PhysicsServer2D.Singleton.Call(ApplyShapeWindMethod, instance.Body, instance.Generation, wind, drag, lift, wake).AsBool();

    /// <summary>Submits buoyancy for one step. Use a unit normal pointing out of the water and a point on the surface in world pixels. Specify current in pixels per second and density in kilograms per square meter.</summary>
    public static bool TryApplyBuoyancy(Box2DShapeInstance instance, Vector2 waterNormal, Vector2 waterPosition, float density,
        Vector2 waterVelocity, float linearDrag, float angularDrag, bool wake = true)
        => PhysicsServer2D.Singleton.Call(ApplyShapeBuoyancyMethod, instance.Body, instance.Generation, waterNormal, waterPosition,
            density, waterVelocity, linearDrag, angularDrag, wake).AsBool();

    public static Box2DShapeInstance BodyGetShapeInstance(Rid body, int shapeIndex)
    {
        System.ArgumentOutOfRangeException.ThrowIfNegative(shapeIndex);
        ulong generation = PhysicsServer2D.Singleton.Call(GetShapeGenerationMethod, body, shapeIndex).AsUInt64();
        if (generation == 0) throw new System.InvalidOperationException("The body or shape attachment no longer exists.");
        return new(body, generation);
    }

    public static bool IsShapeInstanceValid(Box2DShapeInstance instance) => PhysicsServer2D.Singleton.Call(IsShapeGenerationValidMethod, instance.Body, instance.Generation).AsBool();

    private static readonly StringName ObjectShapeGenerationMethod = "object_get_shape_generation";
    private static readonly StringName ShapeAabbMethod = "object_get_shape_aabb";
    private static readonly StringName ShapePointMethod = "object_query_shape_point";
    private static readonly StringName ShapeRayMethod = "object_cast_shape_ray";
    private static readonly StringName ShapeOverlapsMethod = "area_get_shape_overlaps";

    /// <summary>Resolves an attachment on a body or area, including disabled or detached attachments.
    /// All direct shape queries run on the main thread and require an unlocked space.</summary>
    public static bool TryGetShapeReference(Rid bodyOrArea, int shapeIndex, out Box2DShapeReference shape)
    {
        ulong generation = PhysicsServer2D.Singleton.Call(ObjectShapeGenerationMethod, bodyOrArea, shapeIndex).AsUInt64();
        shape = generation == 0 ? default : new(bodyOrArea, generation);
        return generation != 0;
    }

    /// <summary>Overrides the 64-bit category, mask and signed group of one body or area attachment.
    /// Applies to all native pieces. Survives owner filter changes, rebuilds and space changes.
    /// Call on the main thread outside a step. Sensor overlap changes appear after the next step.</summary>
    public static bool TrySetShapeCollisionFilter(Box2DShapeReference shape, BoxCollisionFilter filter) =>
        PhysicsServer2D.Singleton.Call("object_set_shape_collision_filter", shape.Owner, shape.Generation,
            filter.CategoryBits, filter.MaskBits, filter.GroupIndex).AsBool();

    /// <summary>Restores inheritance from the owner's current filter. Returns false for an unavailable attachment.</summary>
    public static bool TryResetShapeCollisionFilter(Box2DShapeReference shape) =>
        PhysicsServer2D.Singleton.Call("object_reset_shape_collision_filter", shape.Owner, shape.Generation).AsBool();

    /// <summary>Gets the effective filter, including for a detached or disabled attachment.
    /// Overridden is true only if the attachment has its own filter.</summary>
    public static bool TryGetShapeCollisionFilter(Box2DShapeReference shape, out BoxCollisionFilter filter, out bool overridden)
    {
        using var data = PhysicsServer2D.Singleton.Call("object_get_shape_collision_filter",
            shape.Owner, shape.Generation).AsGodotDictionary();
        overridden = data.Count != 0 && data["overridden"].AsBool();
        filter = data.Count == 0 ? default : new(data["category"].AsUInt64(), data["mask"].AsUInt64(), data["group"].AsInt32());
        return data.Count != 0;
    }

    /// <summary>Gets native world bounds, including Box2D padding. Returns false for infinite boundaries
    /// or if the attachment has no live shape.</summary>
    public static bool TryGetShapeAabb(Box2DShapeReference shape, out Rect2 bounds)
    {
        var data = PhysicsServer2D.Singleton.Call(ShapeAabbMethod, shape.Owner, shape.Generation);
        bounds = data.VariantType == Variant.Type.Rect2 ? data.AsRect2() : default;
        return data.VariantType == Variant.Type.Rect2;
    }

    /// <summary>Finds the closest point on an enabled body or area attachment in world pixels.
    /// For a point inside a solid the distance is zero.</summary>
    public static bool TryQueryShapePoint(Box2DShapeReference shape, Vector2 point, out Box2DShapePoint result)
    {
        using var data = PhysicsServer2D.Singleton.Call(ShapePointMethod, shape.Owner, shape.Generation, point).AsGodotDictionary();
        result = data.Count == 0 ? default : new(data["inside"].AsBool(), data["closest_point"].AsVector2(), data["distance"].AsSingle());
        return data.Count != 0;
    }

    /// <summary>Casts a segment in world pixels against one body or area attachment regardless of
    /// collision masks. Returns false for unavailable shapes, misses and invalid segments.</summary>
    public static bool TryCastShapeRay(Box2DShapeReference shape, Vector2 from, Vector2 to, out Box2DShapeRayHit hit)
    {
        using var data = PhysicsServer2D.Singleton.Call(ShapeRayMethod, shape.Owner, shape.Generation, from, to).AsGodotDictionary();
        hit = data.Count == 0 ? default : new(data["position"].AsVector2(), data["normal"].AsVector2(), data["fraction"].AsSingle());
        return data.Count != 0;
    }

    /// <summary>Requests 1 to 65536 visitor attachments for one area sensor from the last completed
    /// step, counting each compound attachment once. Skips destroyed shapes and unmonitorable areas.
    /// Returns an empty array for invalid sensors, invalid limits or no overlaps.</summary>
    public static Box2DSensorOverlap[] AreaGetShapeOverlaps(Box2DShapeReference sensor, int maxResults = 32)
    {
        using var data = PhysicsServer2D.Singleton.Call(ShapeOverlapsMethod, sensor.Owner, sensor.Generation, maxResults).AsGodotArray();
        var hits = new Box2DSensorOverlap[data.Count];
        for (int i = 0; i < hits.Length; ++i)
        {
            using var item = data[i].AsGodotDictionary();
            hits[i] = new(new(item["rid"].AsRid(), item["generation"].AsUInt64()), item["collider_id"].AsUInt64(),
                item["shape"].AsInt32(), item["is_area"].AsBool());
        }
        return hits;
    }

    /// <summary>Reads a circle, capsule, rectangle or convex polygon attachment on the main thread.
    /// Disabled or detached attachments return their stored density with Live false and zero mass data.
    /// Returns false for an expired handle, unsupported shape or locked space.</summary>
    public static bool TryGetShapeMassData(Box2DShapeInstance instance, out Box2DShapeMassData data)
    {
        using var values = PhysicsServer2D.Singleton.Call("body_get_shape_mass_data", instance.Body,
            instance.Generation).AsGodotDictionary();
        data = values.Count == 0 ? default : new(values["density"].AsSingle(), values["mass"].AsSingle(),
            values["center"].AsVector2(), values["inertia"].AsSingle(), values["live"].AsBool());
        return values.Count != 0;
    }

    /// <summary>Sets one attachment's density in kg/m² from 1e-9 to 1e9, or zero to omit its mass.
    /// The default is 1. Changing a live dynamic attachment wakes its body and recalculates automatic
    /// center and inertia while preserving the requested body mass and custom overrides.
    /// Survives rebuilds and space changes. Call on the main thread outside a step.</summary>
    public static bool TrySetShapeDensity(Box2DShapeInstance instance, float density) =>
        PhysicsServer2D.Singleton.Call("body_set_shape_density", instance.Body, instance.Generation, density).AsBool();

    /// <summary>Queries all pieces of a finite attachment. Returns false for unbounded world boundaries,
    /// disabled or stale handles, locked spaces, or calls outside the main thread.</summary>
    public static bool TryGetShapeGeometry(Box2DShapeInstance instance, out Box2DShapeGeometry geometry)
    {
        using var data = PhysicsServer2D.Singleton.Call("body_get_shape_geometry", instance.Body, instance.Generation).AsGodotDictionary();
        geometry = data.Count == 0 ? default : new(data["bounds"].AsRect2(), data["mass"].AsSingle(),
            data["center"].AsVector2(), data["inertia"].AsSingle(), data["piece_count"].AsInt32());
        return data.Count != 0;
    }

    /// <summary>Queries a world point in pixels against only this attachment. A valid outside query
    /// returns true with Inside set to false. Interior points have zero distance.</summary>
    public static bool TryQueryShapePoint(Box2DShapeInstance instance, Vector2 point, out Box2DShapePoint result)
    {
        using var data = PhysicsServer2D.Singleton.Call("body_query_shape_point", instance.Body, instance.Generation, point).AsGodotDictionary();
        result = data.Count == 0 ? default : new(data["inside"].AsBool(), data["closest_point"].AsVector2(),
            data["distance"].AsSingle());
        return data.Count != 0;
    }

    /// <summary>Casts a world segment in pixels against this attachment alone, ignoring collision masks.
    /// Initial overlap can return fraction zero and a zero normal. Returns false for misses or invalid input.</summary>
    public static bool TryCastShapeRay(Box2DShapeInstance instance, Vector2 from, Vector2 to, out Box2DShapeRayHit hit)
    {
        using var data = PhysicsServer2D.Singleton.Call("body_cast_shape_ray", instance.Body, instance.Generation, from, to).AsGodotDictionary();
        hit = data.Count == 0 ? default : new(data["position"].AsVector2(), data["normal"].AsVector2(),
            data["fraction"].AsSingle());
        return data.Count != 0;
    }

    /// <summary>Overrides friction and restitution for contacts between two material IDs in this space.
    /// IDs may match and zero is a valid ID. Coefficients must be finite and nonnegative.
    /// Applies on the next active contact update without waking bodies or changing their surfaces.
    /// Call on the main thread outside a step.</summary>
    public static bool SpaceTrySetMaterialPair(Rid space, ulong materialA, ulong materialB, Box2DMaterialPair pair) =>
        PhysicsServer2D.Singleton.Call("space_set_material_pair", space, materialA, materialB,
            pair.Friction, pair.Restitution).AsBool();

    /// <summary>Reads an explicit override in either ID order. Returns false for missing pairs or unavailable spaces.</summary>
    public static bool SpaceTryGetMaterialPair(Rid space, ulong materialA, ulong materialB, out Box2DMaterialPair pair)
    {
        using var value = PhysicsServer2D.Singleton.Call("space_get_material_pair", space, materialA, materialB);
        pair = default;
        if (value.VariantType != Variant.Type.Vector2) return false;
        var coefficients = value.AsVector2();
        pair = new(coefficients.X, coefficients.Y);
        return true;
    }

    /// <summary>Removes the override, restoring the project's mixing rules. Returns true only if a pair was removed.</summary>
    public static bool SpaceClearMaterialPair(Rid space, ulong materialA, ulong materialB) =>
        PhysicsServer2D.Singleton.Call("space_clear_material_pair", space, materialA, materialB).AsBool();

    /// <summary>Creates an immutable native chain for static bodies. Supply 2 to 65536 points in local pixels
    /// (3 or more for a loop, without duplicating its first point). A left-to-right edge faces up in Godot.
    /// Open chains accept two optional ghost points, immediately before and after the path, to join terrain chunks.
    /// Otherwise the end edges extend linearly for smoothing. Avoid self-intersections and edges at or below
    /// native linear slop. Returns an invalid RID on invalid input. Attach with PhysicsServer2D.BodyAddShape.
    /// Free the returned RID with PhysicsServer2D.FreeRid after its last use.</summary>
    public static Rid TerrainChainShapeCreate(Vector2[] points, bool loop = false, Vector2[] ghosts = null)
    {
        if (points == null) throw new System.ArgumentNullException(nameof(points));
        return PhysicsServer2D.Singleton.Call("terrain_chain_shape_create", points, loop, ghosts ?? System.Array.Empty<Vector2>()).AsRid();
    }

    /// <summary>Sets one terrain edge's full material. Index zero connects points zero and one.
    /// Overrides survive rebuilds and take precedence over the attachment and body defaults.</summary>
    public static bool TrySetTerrainSegmentMaterial(Box2DShapeInstance instance, int segment, Box2DSurfaceMaterial material) =>
        segment >= 0 && PhysicsServer2D.Singleton.Call("body_set_shape_material", instance.Body, instance.Generation,
            material.Friction, material.Restitution, material.RollingResistance, material.TangentSpeed,
            material.MaterialId, material.CustomColor, segment).AsBool();

    /// <summary>Restores inheritance from the terrain attachment for one edge.</summary>
    public static bool TryResetTerrainSegmentMaterial(Box2DShapeInstance instance, int segment) =>
        segment >= 0 && PhysicsServer2D.Singleton.Call("body_reset_shape_material", instance.Body, instance.Generation, segment).AsBool();

    /// <summary>Returns the effective edge material. Overridden indicates an edge-specific override.</summary>
    public static bool TryGetTerrainSegmentMaterial(Box2DShapeInstance instance, int segment, out Box2DSurfaceMaterial material, out bool overridden)
    {
        if (segment < 0) { material = default; overridden = false; return false; }
        using var data = PhysicsServer2D.Singleton.Call("body_get_shape_material", instance.Body, instance.Generation, segment).AsGodotDictionary();
        return ReadShapeMaterial(data, out material, out overridden);
    }

    /// <summary>Overrides the attachment default. Explicit terrain edge materials take precedence. The override survives shape
    /// rebuilds, disabling, and space changes. The shape resource and other attachments are unchanged.</summary>
    public static bool TrySetShapeMaterial(Box2DShapeInstance instance, Box2DSurfaceMaterial material) =>
        PhysicsServer2D.Singleton.Call("body_set_shape_material", instance.Body, instance.Generation,
            material.Friction, material.Restitution, material.RollingResistance, material.TangentSpeed,
            material.MaterialId, material.CustomColor).AsBool();

    /// <summary>Sets signed tangent speed in pixels per second. Body friction and bounce continue
    /// to apply unless the attachment has a full material override.</summary>
    public static bool TrySetShapeConveyorSpeed(Box2DShapeInstance instance, float speed) =>
        PhysicsServer2D.Singleton.Call("body_set_shape_conveyor_speed", instance.Body, instance.Generation, speed).AsBool();

    /// <summary>Restores body defaults and clears attachment conveyor speed. Explicit terrain edge overrides persist.</summary>
    public static bool TryResetShapeMaterial(Box2DShapeInstance instance) =>
        PhysicsServer2D.Singleton.Call("body_reset_shape_material", instance.Body, instance.Generation).AsBool();

    /// <summary>Returns the effective surface. Overridden indicates a full material override.
    /// A conveyor speed set alone leaves overridden false.</summary>
    public static bool TryGetShapeMaterial(Box2DShapeInstance instance, out Box2DSurfaceMaterial material, out bool overridden)
    {
        using var data = PhysicsServer2D.Singleton.Call("body_get_shape_material", instance.Body, instance.Generation).AsGodotDictionary();
        return ReadShapeMaterial(data, out material, out overridden);
    }

    private static bool ReadShapeMaterial(Collections.Dictionary data, out Box2DSurfaceMaterial material, out bool overridden)
    {
        overridden = data.Count != 0 && data["overridden"].AsBool();
        material = data.Count == 0 ? default : new(data["friction"].AsSingle(), data["restitution"].AsSingle(),
            data["rolling_resistance"].AsSingle(), data["tangent_speed"].AsSingle(),
            data["material_id"].AsUInt64(), data["custom_color"].AsUInt32());
        return data.Count != 0;
    }

    public static bool TryGetShapeTransform(Box2DShapeInstance instance, out Transform2D transform)
    {
        var result = PhysicsServer2D.Singleton.Call(GetShapeInstanceTransformMethod, instance.Body, instance.Generation);
        transform = result.VariantType == Variant.Type.Nil ? default : result.AsTransform2D();
        return result.VariantType != Variant.Type.Nil;
    }

    public static bool TrySetShapeTransform(Box2DShapeInstance instance, Transform2D transform) => PhysicsServer2D.Singleton.Call(SetShapeInstanceTransformMethod, instance.Body, instance.Generation, transform).AsBool();

    public static bool TrySetShapeDisabled(Box2DShapeInstance instance, bool disabled) => PhysicsServer2D.Singleton.Call(SetShapeInstanceDisabledMethod, instance.Body, instance.Generation, disabled).AsBool();

    private static readonly StringName SetSubstepsMethod = "space_set_substeps";
    private static readonly StringName GetSubstepsMethod = "space_get_substeps";
    private static readonly StringName SetContactTuningMethod = "space_set_contact_tuning";
    private static readonly StringName GetContactTuningMethod = "space_get_contact_tuning";
    private static readonly StringName SetJointTuningMethod = "space_set_joint_tuning";
    private static readonly StringName GetJointTuningMethod = "space_get_joint_tuning";

    public static void SpaceSetSubsteps(Rid space, int substeps)
    {
        if (substeps < 1 || substeps > 64) throw new System.ArgumentOutOfRangeException(nameof(substeps));
        PhysicsServer2D.Singleton.Call(SetSubstepsMethod, space, substeps);
    }
    public static int SpaceGetSubsteps(Rid space) => PhysicsServer2D.Singleton.Call(GetSubstepsMethod, space).AsInt32();

    private static readonly StringName IsMutableMethod = "space_is_mutable";
    // True when the space can be modified now: called from the main thread and not inside a physics step or callback.
    public static bool SpaceIsMutable(Rid space) => PhysicsServer2D.Singleton.Call(IsMutableMethod, space).AsBool();

    public static void SpaceSetContactTuning(Rid space, float hertz, float dampingRatio, float pushSpeed)
    {
        var tuning = new Vector3(hertz, dampingRatio, pushSpeed);
        if (!tuning.IsFinite() || hertz < 0 || dampingRatio < 0 || pushSpeed < 0) throw new System.ArgumentOutOfRangeException(nameof(hertz));
        PhysicsServer2D.Singleton.Call(SetContactTuningMethod, space, tuning);
    }
    public static (float Hertz, float DampingRatio, float PushSpeed) SpaceGetContactTuning(Rid space)
    {
        var tuning = PhysicsServer2D.Singleton.Call(GetContactTuningMethod, space).AsVector3();
        return (tuning.X, tuning.Y, tuning.Z);
    }

    public static void SpaceSetJointTuning(Rid space, float hertz, float dampingRatio)
    {
        var tuning = new Vector2(hertz, dampingRatio);
        if (!tuning.IsFinite() || hertz < 0 || dampingRatio < 0) throw new System.ArgumentOutOfRangeException(nameof(hertz));
        PhysicsServer2D.Singleton.Call(SetJointTuningMethod, space, tuning);
    }
    public static (float Hertz, float DampingRatio) SpaceGetJointTuning(Rid space)
    {
        var tuning = PhysicsServer2D.Singleton.Call(GetJointTuningMethod, space).AsVector2();
        return (tuning.X, tuning.Y);
    }

    private static readonly StringName EnableSleepingMethod = "space_enable_sleeping";
    private static readonly StringName IsSleepingEnabledMethod = "space_is_sleeping_enabled";
    public static void SpaceEnableSleeping(Rid space, bool enabled) => PhysicsServer2D.Singleton.Call(EnableSleepingMethod, space, enabled);
    public static bool SpaceIsSleepingEnabled(Rid space) => PhysicsServer2D.Singleton.Call(IsSleepingEnabledMethod, space).AsBool();

    private static readonly StringName EnableContinuousMethod = "space_enable_continuous";
    private static readonly StringName IsContinuousEnabledMethod = "space_is_continuous_enabled";
    public static void SpaceEnableContinuous(Rid space, bool enabled) => PhysicsServer2D.Singleton.Call(EnableContinuousMethod, space, enabled);
    public static bool SpaceIsContinuousEnabled(Rid space) => PhysicsServer2D.Singleton.Call(IsContinuousEnabledMethod, space).AsBool();

    private static readonly StringName EnableWarmStartingMethod = "space_enable_warm_starting";
    private static readonly StringName IsWarmStartingEnabledMethod = "space_is_warm_starting_enabled";
    public static void SpaceEnableWarmStarting(Rid space, bool enabled) => PhysicsServer2D.Singleton.Call(EnableWarmStartingMethod, space, enabled);
    public static bool SpaceIsWarmStartingEnabled(Rid space) => PhysicsServer2D.Singleton.Call(IsWarmStartingEnabledMethod, space).AsBool();

    private static readonly StringName SetRestitutionThresholdMethod = "space_set_restitution_threshold";
    private static readonly StringName GetRestitutionThresholdMethod = "space_get_restitution_threshold";
    public static void SpaceSetRestitutionThreshold(Rid space, float value)
    {
        if (!float.IsFinite(value) || value < 0) throw new System.ArgumentOutOfRangeException(nameof(value));
        PhysicsServer2D.Singleton.Call(SetRestitutionThresholdMethod, space, value);
    }
    public static float SpaceGetRestitutionThreshold(Rid space) => PhysicsServer2D.Singleton.Call(GetRestitutionThresholdMethod, space).AsSingle();

    private static readonly StringName SetHitEventThresholdMethod = "space_set_hit_event_threshold";
    private static readonly StringName GetHitEventThresholdMethod = "space_get_hit_event_threshold";
    public static void SpaceSetHitEventThreshold(Rid space, float value)
    {
        if (!float.IsFinite(value) || value < 0) throw new System.ArgumentOutOfRangeException(nameof(value));
        PhysicsServer2D.Singleton.Call(SetHitEventThresholdMethod, space, value);
    }
    public static float SpaceGetHitEventThreshold(Rid space) => PhysicsServer2D.Singleton.Call(GetHitEventThresholdMethod, space).AsSingle();

    private static readonly StringName SetMaximumLinearSpeedMethod = "space_set_maximum_linear_speed";
    private static readonly StringName GetMaximumLinearSpeedMethod = "space_get_maximum_linear_speed";
    public static void SpaceSetMaximumLinearSpeed(Rid space, float value)
    {
        if (!float.IsFinite(value) || value <= 0) throw new System.ArgumentOutOfRangeException(nameof(value));
        PhysicsServer2D.Singleton.Call(SetMaximumLinearSpeedMethod, space, value);
    }
    public static float SpaceGetMaximumLinearSpeed(Rid space) => PhysicsServer2D.Singleton.Call(GetMaximumLinearSpeedMethod, space).AsSingle();

    private static readonly StringName GetProfileMethod = "space_get_profile";
    /// <summary>Phase timings for the last step in milliseconds. Phases may overlap.
    /// Call on the main thread outside a step. Returns default when unavailable.</summary>
    public static Box2DWorldProfile SpaceGetProfile(Rid space)
    {
        using var data = PhysicsServer2D.Singleton.Call(GetProfileMethod, space).AsGodotDictionary();
        return data.Count == 0 ? default : new(data);
    }

    private static readonly StringName GetCountersMethod = "space_get_counters";
    /// <summary>Live simulation counters, including internal objects. EnqueueCount reports
    /// submitted tasks, AwakeContactCount covers awake contacts and RecycledContactCount counts
    /// reused contacts from the last step. Allocation bytes cover all Box2D spaces.
    /// Call on the main thread outside a step. Returns default when unavailable.</summary>
    public static Box2DWorldCounters SpaceGetCounters(Rid space)
    {
        using var data = PhysicsServer2D.Singleton.Call(GetCountersMethod, space).AsGodotDictionary();
        return data.Count == 0 ? default : new(data);
    }

    /// <summary>Peak counts sampled at the beginning of each step since space creation. Dynamic bodies include kinematic bodies. Dynamic shape counts cover the dynamic tree only.
    /// Call on the main thread outside a physics step. Returns default when unavailable.</summary>
    public static Box2DWorldCapacity SpaceGetMaxCapacity(Rid space)
    {
        using var data = PhysicsServer2D.Singleton.Call("space_get_max_capacity", space).AsGodotDictionary();
        return data.Count == 0 ? default : new(data);
    }

    /// <summary>Native Box2D workers including the calling thread, or zero if unavailable. Main thread only.</summary>
    public static int SpaceGetWorkerCount(Rid space) =>
        PhysicsServer2D.Singleton.Call("space_get_worker_count", space).AsInt32();

    /// <summary>Sets the worker count (1 to 32) for this space only. Changing the count recreates
    /// worker contexts and resets per-worker statistics. ManagedSerial steps still run on
    /// the main thread. Call on the main thread outside a step.</summary>
    public static bool SpaceTrySetWorkerCount(Rid space, int count) =>
        PhysicsServer2D.Singleton.Call("space_set_worker_count", space, count).AsBool();

    /// <summary>Computes a 64-bit diagnostic checksum of the live native simulation. Compare
    /// corresponding ticks of matching builds to detect divergence. Game state and managed data
    /// are excluded. Call on the main thread outside a step. Returns false when unavailable.</summary>
    public static bool SpaceTryGetStateHash(Rid space, out ulong hash)
    {
        using var value = PhysicsServer2D.Singleton.Call("space_get_state_hash", space);
        bool available = value.VariantType == Variant.Type.Int;
        hash = available ? value.AsUInt64() : 0;
        return available;
    }

    private static readonly StringName BodyCollideShapeMethod = "body_collide_shape_contacts";
    private static readonly StringName SetDebugContactsMethod = "space_set_debug_contacts";
    private static readonly StringName GetDebugContactsMethod = "space_get_debug_contacts";
    private static readonly StringName ExplodeMethod = "space_explode";
    private static readonly StringName EventsMethod = "space_get_body_motion_events";
    private static readonly StringName SetDataMethod = "body_set_user_data";
    private static readonly StringName GetDataMethod = "body_get_user_data";

    public static void SpaceSetDebugContacts(Rid space, int maxContacts)
    {
        if (maxContacts < 0 || maxContacts > 65536) throw new System.ArgumentOutOfRangeException(nameof(maxContacts));
        PhysicsServer2D.Singleton.Call(SetDebugContactsMethod, space, maxContacts);
    }

    public static Vector2[] SpaceGetDebugContacts(Rid space)
    {
        return PhysicsServer2D.Singleton.Call(GetDebugContactsMethod, space).AsVector2Array();
    }

    public static Box2DCollisionWitness[] BodyCollideShape(Rid body, int bodyShape, Shape2D shape, Transform2D transform, Vector2 motion = default, int maxResults = 32)
    {
        System.ArgumentNullException.ThrowIfNull(shape);
        System.ArgumentOutOfRangeException.ThrowIfNegative(bodyShape);
        if (maxResults < 1 || maxResults > 4096) throw new System.ArgumentOutOfRangeException(nameof(maxResults));
        if (!transform.IsFinite() || !motion.IsFinite()) throw new System.ArgumentException("Query transform and motion must be finite.");
        var raw = PhysicsServer2D.Singleton.Call(BodyCollideShapeMethod, body, bodyShape, shape.GetRid(), transform, motion, maxResults).AsVector2Array();
        var result = new Box2DCollisionWitness[raw.Length / 2];
        for (int i = 0; i < result.Length; ++i) result[i] = new(raw[2 * i], raw[2 * i + 1]);
        return result;
    }

    public static void SpaceExplode(Rid space, Vector2 position, float radius, float falloff, float impulsePerLength, uint collisionMask = uint.MaxValue)
    {
        PhysicsServer2D.Singleton.Call(ExplodeMethod, space, position, radius, falloff, impulsePerLength, collisionMask);
    }

    public static void BodySetUserData(Rid body, Variant data)
    {
        PhysicsServer2D.Singleton.Call(SetDataMethod, body, data);
    }

    public static Variant BodyGetUserData(Rid body)
    {
        return PhysicsServer2D.Singleton.Call(GetDataMethod, body);
    }

    public static Box2DBodyMoveEvent[] SpaceGetBodyMoveEvents(Rid space)
    {
        using var raw = PhysicsServer2D.Singleton.Call(EventsMethod, space).AsGodotArray();
        var result = new Box2DBodyMoveEvent[raw.Count];
        for (int i = 0; i < result.Length; ++i)
        {
            using var entry = raw[i].AsGodotDictionary();
            result[i] = new Box2DBodyMoveEvent(entry["body"].AsRid(), entry["transform"].AsTransform2D(), entry["fell_asleep"].AsBool());
        }
        return result;
    }
}

public static class Box3D
{
    /// <summary>Capture a native world at a step boundary and begin logging its mutations.</summary>
    public static bool SpaceStartRecording(Rid space) =>
        PhysicsServer3D.Singleton.Call("space_start_recording", space).AsBool();

    /// <summary>Finalize the capture for isolated replay. The original world can keep running.</summary>
    public static bool SpaceStopRecording(Rid space) =>
        PhysicsServer3D.Singleton.Call("space_stop_recording", space).AsBool();

    /// <summary>Release the capture and any replay world owned by this space.</summary>
    public static bool SpaceClearRecording(Rid space) =>
        PhysicsServer3D.Singleton.Call("space_clear_recording", space).AsBool();

    public static bool SpaceTryGetRecordingInfo(Rid space, out BoxRecordingInfo info)
    {
        using var result = PhysicsServer3D.Singleton.Call("space_get_recording_info", space);
        return BoxRecordingInfo.Read(result, out info);
    }

    public static bool SpaceReplaySeek(Rid space, int frame) =>
        PhysicsServer3D.Singleton.Call("space_replay_seek", space, frame).AsBool();

    public static bool SpaceReplayStep(Rid space) =>
        PhysicsServer3D.Singleton.Call("space_replay_step", space).AsBool();

    public static bool SpaceReplayRestart(Rid space) =>
        PhysicsServer3D.Singleton.Call("space_replay_restart", space).AsBool();

    /// <summary>Read a zero-based query from the current replay frame. See BoxRecordingInfo.Queries.</summary>
    public static bool SpaceTryGetReplayQuery(Rid space, int index, out Box3DReplayQuery query)
    {
        using var result = PhysicsServer3D.Singleton.Call("space_get_replay_query", space, index);
        using var data = result.AsGodotDictionary();
        query = default;
        if (data.Count == 0) return false;
        query = new((BoxReplayQueryType)data["type"].AsInt32(), data["category_bits"].AsUInt64(),
            data["mask_bits"].AsUInt64(), data["bounds"].AsAabb(), data["origin"].AsVector3(),
            data["translation"].AsVector3(), data["hits"].AsInt32(),
            data["id"].AsUInt64(), data["name"].AsString(), data["key"].AsUInt64());
        return true;
    }

    /// <summary>Read one hit without rerunning the query against the live simulation.</summary>
    public static bool SpaceTryGetReplayQueryHit(Rid space, int index, int hit, out Box3DReplayQueryHit result)
    {
        using var response = PhysicsServer3D.Singleton.Call("space_get_replay_query_hit", space, index, hit);
        using var data = response.AsGodotDictionary();
        result = default;
        if (data.Count == 0) return false;
        result = new(data["shape"].AsUInt64(), data["point"].AsVector3(), data["normal"].AsVector3(),
            data["fraction"].AsSingle());
        return true;
    }

    /// <summary>Read a body's world pose by replay index, independent of live RIDs.</summary>
    public static bool SpaceTryGetReplayBodyTransform(Rid space, int index, out Transform3D transform)
    {
        using var result = PhysicsServer3D.Singleton.Call("space_get_replay_body_transform", space, index);
        bool valid = result.VariantType == Variant.Type.Transform3D;
        transform = valid ? result.AsTransform3D() : default;
        return valid;
    }

    /// <summary>Set the restitution solver iteration count (0 through 63).</summary>
    public static bool SpaceTrySetRestitutionIterations(Rid space, int iterations) =>
        PhysicsServer3D.Singleton.Call("space_set_restitution_iterations", space, iterations).AsBool();

    public static bool SpaceTryGetRestitutionIterations(Rid space, out int iterations)
    {
        iterations = PhysicsServer3D.Singleton.Call("space_get_restitution_iterations", space).AsInt32();
        return iterations >= 0;
    }

    public static bool SpaceEnableRestitutionPropagation(Rid space, bool enabled) =>
        PhysicsServer3D.Singleton.Call("space_enable_restitution_propagation", space, enabled).AsBool();

    public static bool SpaceIsRestitutionPropagationEnabled(Rid space) =>
        PhysicsServer3D.Singleton.Call("space_is_restitution_propagation_enabled", space).AsBool();

    /// <summary>Reads the padded broad-phase bounds. An empty space has zero bounds.</summary>
    public static bool SpaceTryGetBounds(Rid space, out Aabb bounds)
    {
        using var data = PhysicsServer3D.Singleton.Call("space_get_bounds", space);
        bool valid = data.VariantType == Variant.Type.Aabb;
        bounds = valid ? data.AsAabb() : default;
        return valid;
    }

    /// <summary>Controls isotropic inertia detection when mass data is next computed. Range 0 through 1.</summary>
    public static bool SpaceTrySetIsotropicInertiaTolerance(Rid space, float tolerance) =>
        PhysicsServer3D.Singleton.Call("space_set_isotropic_inertia_tolerance", space, tolerance).AsBool();

    public static bool SpaceTryGetIsotropicInertiaTolerance(Rid space, out float tolerance)
    {
        tolerance = PhysicsServer3D.Singleton.Call("space_get_isotropic_inertia_tolerance", space).AsSingle();
        return tolerance >= 0;
    }

    public static bool JointSetEventThresholds(Rid joint, float force, float torque) =>
        PhysicsServer3D.Singleton.Call("joint_set_event_thresholds", joint, force, torque).AsBool();

    public static bool JointTryGetEventThresholds(Rid joint, out Vector2 thresholds)
    {
        thresholds = PhysicsServer3D.Singleton.Call("joint_get_event_thresholds", joint).AsVector2();
        return thresholds.X >= 0 && thresholds.Y >= 0;
    }

    /// <summary>Returns a snapshot of the last step, skipping deleted and rebuilt joints.</summary>
    public static Box3DJointEvent[] SpaceGetJointEvents(Rid space)
    {
        using var data = PhysicsServer3D.Singleton.Call("space_get_joint_events", space).AsGodotArray();
        var events = new Box3DJointEvent[data.Count];
        for (int i = 0; i < events.Length; ++i)
        {
            using var entry = data[i].AsGodotDictionary();
            events[i] = new(entry["joint"].AsRid(), entry["force"].AsVector3(), entry["torque"].AsVector3());
        }
        return events;
    }

    /// <summary>Lists live solver joints attached to a body in unspecified order, excluding collision filters
    /// and adapter-solved generic 6DOF joints. Returns an empty array if unavailable. Main thread only.</summary>
    public static Rid[] BodyGetNativeJoints(Rid body)
    {
        using var data = PhysicsServer3D.Singleton.Call("body_get_native_joints", body).AsGodotArray();
        var joints = new Rid[data.Count];
        for (int i = 0; i < joints.Length; ++i)
            joints[i] = data[i].AsRid();
        return joints;
    }

    /// <summary>Reads a live solver joint on the main thread outside a physics step.
    /// Detached joints, collision filters and generic 6DOF joints return false.</summary>
    public static bool JointTryGetNativeState(Rid joint, out Box3DNativeJointState state)
    {
        using var data = PhysicsServer3D.Singleton.Call("joint_get_native_state", joint).AsGodotDictionary();
        state = data.Count == 0 ? default : new((Box3DNativeJointType)data["type"].AsInt32(),
            data["body_a"].AsRid(), data["body_b"].AsRid(), data["frame_a"].AsTransform3D(),
            data["frame_b"].AsTransform3D(), data["awake"].AsBool(), data["collide_connected"].AsBool(),
            data["hertz"].AsSingle(), data["damping_ratio"].AsSingle(), data["force_threshold"].AsSingle(),
            data["torque_threshold"].AsSingle(), data["linear_separation"].AsSingle(),
            data.TryGetValue("angular_separation", out var angle) ? angle.AsSingle() : null);
        return data.Count != 0;
    }

    /// <summary>Wakes the bodies attached to a live solver joint. Returns false if unavailable.
    /// Call on the main thread outside a physics step.</summary>
    public static bool JointWakeBodies(Rid joint) =>
        PhysicsServer3D.Singleton.Call("joint_wake_bodies", joint).AsBool();

    /// <summary>Reads the current net reaction of a live pin, hinge, slider or cone-twist joint.
    /// No event thresholds need to be enabled.</summary>
    public static bool JointTryGetReaction(Rid joint, out Box3DJointReaction reaction)
    {
        using var data = PhysicsServer3D.Singleton.Call("joint_get_reaction", joint).AsGodotDictionary();
        reaction = data.Count == 0 ? default : new(data["force"].AsVector3(), data["torque"].AsVector3());
        return data.Count != 0;
    }

    /// <summary>Drives frame B relative to frame A at an angular velocity in radians per second,
    /// with a nonnegative torque cap in newton-meters. Applies to pins and cone-twist joints.</summary>
    public static bool SphericalJointSetMotor(Rid joint, bool enabled, Vector3 velocity, float maxTorque) =>
        PhysicsServer3D.Singleton.Call("spherical_joint_set_motor", joint, enabled, velocity, maxTorque).AsBool();

    /// <summary>Replaces the motor target with zero velocity to resist relative rotation.
    /// Disabling friction disables this motor. The angular spring remains independent.</summary>
    public static bool SphericalJointSetFriction(Rid joint, bool enabled, float maxTorque) =>
        SphericalJointSetMotor(joint, enabled, Vector3.Zero, maxTorque);

    /// <summary>Drives frame B toward a normalized target rotation relative to frame A.
    /// The spring frequency in hertz and the damping ratio must be nonnegative.</summary>
    public static bool SphericalJointSetSpring(Rid joint, bool enabled, Quaternion target, float hertz, float dampingRatio) =>
        PhysicsServer3D.Singleton.Call("spherical_joint_set_spring", joint, enabled, target, hertz, dampingRatio).AsBool();

    /// <summary>Reads the native angular drive or its cached settings while detached.</summary>
    public static bool SphericalJointTryGetDrive(Rid joint, out Box3DSphericalDrive drive)
    {
        using var data = PhysicsServer3D.Singleton.Call("spherical_joint_get_drive", joint).AsGodotDictionary();
        bool live = data.Count != 0 && data["live"].AsBool();
        drive = data.Count == 0 ? default : new(live, data["motor_enabled"].AsBool(), data["motor_velocity"].AsVector3(),
            data["max_motor_torque"].AsSingle(), data["spring_enabled"].AsBool(), data["target_rotation"].AsQuaternion(),
            data["spring_hertz"].AsSingle(), data["spring_damping_ratio"].AsSingle(),
            live ? data["motor_torque"].AsVector3() : Vector3.Zero, live ? data["cone_angle"].AsSingle() : 0,
            live ? data["twist_angle"].AsSingle() : 0);
        return data.Count != 0;
    }

    /// <summary>Drives the hinge at the requested relative speed in radians per second,
    /// limited to a nonnegative maximum torque in newton-meters.</summary>
    public static bool HingeJointSetMotor(Rid joint, bool enabled, float speed, float maxTorque) =>
        PhysicsServer3D.Singleton.Call("hinge_joint_set_motor", joint, enabled, speed, maxTorque).AsBool();

    /// <summary>Drives the hinge toward a target in [-pi, pi] radians. Frequency, damping ratio
    /// and torque cap in newton-meters must be nonnegative. The default torque cap is unrestricted.</summary>
    public static bool HingeJointSetSpring(Rid joint, bool enabled, float target, float hertz, float dampingRatio,
        float maxTorque = float.MaxValue) =>
        PhysicsServer3D.Singleton.Call("hinge_joint_set_spring", joint, enabled, target, hertz, dampingRatio, maxTorque).AsBool();

    /// <summary>Reads native hinge settings, or their cached values until the endpoints share a space.</summary>
    public static bool HingeJointTryGetDrive(Rid joint, out Box3DHingeDrive drive)
    {
        using var data = PhysicsServer3D.Singleton.Call("hinge_joint_get_drive", joint).AsGodotDictionary();
        bool live = data.Count != 0 && data["live"].AsBool();
        drive = data.Count == 0 ? default : new(live, data["motor_enabled"].AsBool(), data["motor_speed"].AsSingle(),
            data["max_motor_torque"].AsSingle(), data["spring_enabled"].AsBool(), data["target_angle"].AsSingle(),
            data["spring_hertz"].AsSingle(), data["spring_damping_ratio"].AsSingle(), data["max_spring_torque"].AsSingle(),
            data["limits_enabled"].AsBool(), data["lower_limit"].AsSingle(), data["upper_limit"].AsSingle(),
            live ? data["angle"].AsSingle() : 0, live ? data["speed"].AsSingle() : 0, live ? data["motor_torque"].AsSingle() : 0);
        return data.Count != 0;
    }

    /// <summary>Creates a spring supporting the character along a contact normal. A default support RID
    /// makes frameA a world frame. Set spring and force limits before stepping. Release with PhysicsServer3D.FreeRid.</summary>
    public static Rid PogoJointCreate(Rid support, Transform3D frameA, Rid character, Transform3D frameB,
        float impulse = 0, float velocity = 0) =>
        PhysicsServer3D.Singleton.Call("pogo_joint_create", support, frameA, character, frameB, impulse, velocity).AsRid();

    /// <summary>Rebinds a joint RID. Optionally carry over Impulse and Speed from the previous pogo state.</summary>
    public static bool PogoJointMake(Rid joint, Rid support, Transform3D frameA, Rid character, Transform3D frameB,
        float impulse = 0, float velocity = 0) =>
        PhysicsServer3D.Singleton.Call("pogo_joint_make", joint, support, frameA, character, frameB, impulse, velocity).AsBool();

    public static bool PogoJointSetFrames(Rid joint, Transform3D frameA, Transform3D frameB) =>
        PhysicsServer3D.Singleton.Call("pogo_joint_set_frames", joint, frameA, frameB).AsBool();

    /// <summary>Sets rest length in meters, frequency in hertz and damping ratio. Zero frequency disables the spring.</summary>
    public static bool PogoJointSetSpring(Rid joint, float restLength, float hertz, float dampingRatio) =>
        PhysicsServer3D.Singleton.Call("pogo_joint_set_spring", joint, restLength, hertz, dampingRatio).AsBool();

    /// <summary>Sets nonnegative force caps in newtons for pulling toward and pushing away from the support.</summary>
    public static bool PogoJointSetForceLimits(Rid joint, float maxTension, float maxCompression) =>
        PhysicsServer3D.Singleton.Call("pogo_joint_set_force_limits", joint, maxTension, maxCompression).AsBool();

    /// <summary>Sets the world-space unit normal along which the spring applies force.</summary>
    public static bool PogoJointSetNormal(Rid joint, Vector3 normal) =>
        PhysicsServer3D.Singleton.Call("pogo_joint_set_normal", joint, normal).AsBool();

    public static bool PogoJointTryGetState(Rid joint, out Box3DPogoState state)
    {
        using var data = PhysicsServer3D.Singleton.Call("pogo_joint_get_state", joint).AsGodotDictionary();
        bool live = data.Count != 0 && data["live"].AsBool();
        state = data.Count == 0 ? default : new(live, data["frame_a"].AsTransform3D(), data["frame_b"].AsTransform3D(),
            data["normal"].AsVector3(), data["rest_length"].AsSingle(), data["hertz"].AsSingle(),
            data["damping_ratio"].AsSingle(), data["max_tension"].AsSingle(), data["max_compression"].AsSingle(),
            live ? data["current_length"].AsSingle() : 0, live ? data["speed"].AsSingle() : 0,
            live ? data["impulse"].AsSingle() : 0);
        return data.Count != 0;
    }

    /// <summary>Creates a planar velocity drive for the character relative to its support or the world.
    /// A default support RID selects the world. Release with PhysicsServer3D.FreeRid.</summary>
    public static Rid MoverJointCreate(Rid support, Transform3D frameA, Rid character, Transform3D frameB) =>
        PhysicsServer3D.Singleton.Call("mover_joint_create", support, frameA, character, frameB).AsRid();

    public static bool MoverJointMake(Rid joint, Rid support, Transform3D frameA, Rid character, Transform3D frameB) =>
        PhysicsServer3D.Singleton.Call("mover_joint_make", joint, support, frameA, character, frameB).AsBool();

    public static bool MoverJointSetFrames(Rid joint, Transform3D frameA, Transform3D frameB) =>
        PhysicsServer3D.Singleton.Call("mover_joint_set_frames", joint, frameA, frameB).AsBool();

    /// <summary>Sets a world-space target in meters per second and maximum force in newtons.
    /// Only motion in the XZ plane of the character's joint frame is driven.</summary>
    public static bool MoverJointSetVelocity(Rid joint, Vector3 velocity, float maxForce) =>
        PhysicsServer3D.Singleton.Call("mover_joint_set_velocity", joint, velocity, maxForce).AsBool();

    public static bool MoverJointTryGetState(Rid joint, out Box3DMoverState state)
    {
        using var data = PhysicsServer3D.Singleton.Call("mover_joint_get_state", joint).AsGodotDictionary();
        bool live = data.Count != 0 && data["live"].AsBool();
        state = data.Count == 0 ? default : new(live, data["frame_a"].AsTransform3D(), data["frame_b"].AsTransform3D(),
            data["velocity"].AsVector3(), data["max_force"].AsSingle(),
            live ? data["actual_velocity"].AsVector3() : Vector3.Zero);
        return data.Count != 0;
    }

    /// <summary>Creates a tire between a support plane and a chassis mount. The point is support-local
    /// or world-space when support is default. The unit normal is world-space. Mount X points up and Z along
    /// the axle. Release the returned RID with PhysicsServer3D.FreeRid. Failure returns an invalid RID.</summary>
    public static Rid TireJointCreate(Rid support, Vector3 point, Vector3 normal, Rid chassis, Transform3D mount,
        Box3DTireSettings? settings = null, Vector4 impulses = default)
    {
        using var options = (settings ?? new Box3DTireSettings()).ToDictionary(impulses);
        return PhysicsServer3D.Singleton.Call("tire_joint_create", support, point, normal, chassis, mount, options).AsRid();
    }

    /// <summary>Rebinds a joint RID. Pass the previous state's Impulses to warm start a replacement tire.</summary>
    public static bool TireJointMake(Rid joint, Rid support, Vector3 point, Vector3 normal, Rid chassis, Transform3D mount,
        Box3DTireSettings? settings = null, Vector4 impulses = default)
    {
        using var options = (settings ?? new Box3DTireSettings()).ToDictionary(impulses);
        return PhysicsServer3D.Singleton.Call("tire_joint_make", joint, support, point, normal, chassis, mount, options).AsBool();
    }

    /// <summary>Updates the support-local contact point and unit world-space normal.</summary>
    public static bool TireJointSetContact(Rid joint, Vector3 point, Vector3 normal) =>
        PhysicsServer3D.Singleton.Call("tire_joint_set_contact", joint, point, normal).AsBool();

    /// <summary>Changes the chassis-local suspension mount without resetting the tire.</summary>
    public static bool TireJointSetMount(Rid joint, Transform3D mount) =>
        PhysicsServer3D.Singleton.Call("tire_joint_set_mount", joint, mount).AsBool();

    /// <summary>Sets a nonnegative braking force in newtons.</summary>
    public static bool TireJointSetBrakeForce(Rid joint, float force) =>
        PhysicsServer3D.Singleton.Call("tire_joint_set_brake_force", joint, force).AsBool();

    public static bool TireJointTryGetState(Rid joint, out Box3DTireState state)
    {
        using var data = PhysicsServer3D.Singleton.Call("tire_joint_get_state", joint).AsGodotDictionary();
        bool live = data.Count != 0 && data["live"].AsBool();
        state = data.Count == 0 ? default : new(live, data["point"].AsVector3(), data["normal"].AsVector3(),
            data["mount"].AsTransform3D(), Box3DTireSettings.Read(data), live ? data["suspension_length"].AsSingle() : 0,
            live ? data["normal_force"].AsSingle() : 0, live ? data["lateral_force"].AsSingle() : 0,
            live ? data["rolling_force"].AsSingle() : 0, live && data["saturated"].AsBool(),
            live ? data["impulses"].AsVector4() : Vector4.Zero);
        return data.Count != 0;
    }

    private static readonly StringName BodyCastRayAtPoseMethod = "body_cast_ray_at_pose";
    private static readonly StringName BodyCastShapeAtPoseMethod = "body_cast_shape_at_pose";
    private static readonly StringName BodyOverlapsShapeAtPoseMethod = "body_overlaps_shape_at_pose";

    private static bool ReadBodyCastHit(Collections.Dictionary data, out Box3DBodyCastHit hit)
    {
        hit = data.Count == 0 ? default : new(new(data["rid"].AsRid(), data["generation"].AsUInt64()),
            data["collider_id"].AsUInt64(), data["shape"].AsInt32(), data["position"].AsVector3(),
            data["normal"].AsVector3(), data["fraction"].AsSingle(), data["triangle_index"].AsInt32(),
            data["material_id"].AsUInt64(), data["iterations"].AsInt32());
        return data.Count != 0;
    }

    /// <summary>Casts a world segment against a live body at a hypothetical rigid pose without moving it.
    /// The 64-bit mask selects target layers. Max fraction must be greater than zero and at most one.
    /// Main thread only. Invalid inputs, locked spaces and misses return false.</summary>
    public static bool BodyTryCastRayAtPose(Rid body, Transform3D pose, Vector3 from, Vector3 to,
        out Box3DBodyCastHit hit, ulong collisionMask = ulong.MaxValue, float maxFraction = 1)
    {
        using var data = PhysicsServer3D.Singleton.Call(BodyCastRayAtPoseMethod, body, pose, from, to,
            collisionMask, maxFraction).AsGodotDictionary();
        return ReadBodyCastHit(data, out hit);
    }

    /// <summary>Sweeps a sphere, capsule, box, cylinder or convex polygon from a rigid world transform
    /// against only this body at the supplied rigid pose. Margin expands the query in meters.
    /// CanEncroach allows a small approach when initially touching with a positive proxy radius.
    /// As with BodyTryCastRayAtPose, call on the main thread. Misses and invalid input return false.</summary>
    public static bool BodyTryCastShapeAtPose(Rid body, Transform3D pose, Shape3D shape, Transform3D transform,
        Vector3 translation, out Box3DBodyCastHit hit, ulong collisionMask = ulong.MaxValue, float margin = 0,
        float maxFraction = 1, bool canEncroach = false)
    {
        hit = default;
        if (!GodotObject.IsInstanceValid(shape)) return false;
        using var data = PhysicsServer3D.Singleton.Call(BodyCastShapeAtPoseMethod, body, pose, shape.GetRid(),
            transform, translation, collisionMask, margin, maxFraction, canEncroach).AsGodotDictionary();
        System.GC.KeepAlive(shape);
        return ReadBodyCastHit(data, out hit);
    }

    /// <summary>Tests the same convex query shapes as BodyTryCastShapeAtPose, without sweeping or moving
    /// the body. Call on the main thread with rigid world transforms. Invalid queries return false.</summary>
    public static bool BodyOverlapsShapeAtPose(Rid body, Transform3D pose, Shape3D shape, Transform3D transform,
        ulong collisionMask = ulong.MaxValue, float margin = 0)
    {
        if (!GodotObject.IsInstanceValid(shape)) return false;
        bool overlaps = PhysicsServer3D.Singleton.Call(BodyOverlapsShapeAtPoseMethod, body, pose, shape.GetRid(),
            transform, collisionMask, margin).AsBool();
        System.GC.KeepAlive(shape);
        return overlaps;
    }

    private static readonly StringName CastMoverMethod = "space_cast_mover";
    private static readonly StringName CollideMoverMethod = "space_collide_mover";
    private static readonly StringName BodyCollideMoverMethod = "body_collide_mover";
    private static readonly StringName BodyTimeOfImpactMoverMethod = "body_time_of_impact_mover";
    private static readonly StringName SolveMoverPlanesMethod = "mover_solve_planes";

    /// <summary>Queries solid bodies on the main thread. Returns true for any valid cast, with fraction
    /// 1 for unobstructed travel. For existing contacts use SpaceCollideMover. Exclude the character's
    /// own body. The mask selects 64-bit categories regardless of target masks.</summary>
    public static bool SpaceTryCastMover(Rid space, Box3DMoverCapsule mover, Vector3 translation,
        out float fraction, ulong collisionMask = ulong.MaxValue, Collections.Array<Rid> exclude = null)
    {
        using var empty = new Collections.Array();
        fraction = PhysicsServer3D.Singleton.Call(CastMoverMethod, space, mover.Origin, mover.CenterA, mover.CenterB,
            mover.Radius, translation, collisionMask, exclude == null ? Variant.From(empty) : Variant.From(exclude)).AsSingle();
        return fraction >= 0 && fraction <= 1;
    }

    private static Box3DMoverPlane[] ReadMoverPlanes(Collections.Array data)
    {
        var planes = new Box3DMoverPlane[data.Count];
        for (int i = 0; i < planes.Length; ++i)
        {
            using var item = data[i].AsGodotDictionary();
            planes[i] = new(item["rid"].AsRid(), item["collider_id"].AsUInt64(), item["shape"].AsInt32(),
                item["generation"].AsUInt64(), item["point"].AsVector3(), item["plane"].AsPlane(),
                item["triangle_index"].AsInt32(), item["child_index"].AsInt32(), item["material_index"].AsInt32());
        }
        return planes;
    }

    /// <summary>Collects solid body contacts on the main thread, ignoring mesh back faces. Returns
    /// empty on invalid input or no contacts. Request 1 to 4096 planes. Exclude the mover's own body.</summary>
    public static Box3DMoverPlane[] SpaceCollideMover(Rid space, Box3DMoverCapsule mover,
        ulong collisionMask = ulong.MaxValue, Collections.Array<Rid> exclude = null, int maxResults = 32)
    {
        using var empty = new Collections.Array();
        using var data = PhysicsServer3D.Singleton.Call(CollideMoverMethod, space, mover.Origin, mover.CenterA, mover.CenterB,
            mover.Radius, collisionMask, exclude == null ? Variant.From(empty) : Variant.From(exclude), maxResults).AsGodotArray();
        return ReadMoverPlanes(data);
    }

    /// <summary>Queries sphere, capsule, hull and half-space contacts at a supplied rigid world pose
    /// without moving the body. Main thread only. Returns empty on invalid input or no contacts.
    /// Request 1 to 4096 planes.</summary>
    public static Box3DMoverPlane[] BodyCollideMover(Rid body, Box3DMoverCapsule mover, Transform3D pose,
        ulong collisionMask = ulong.MaxValue, int maxResults = 32)
    {
        using var data = PhysicsServer3D.Singleton.Call(BodyCollideMoverMethod, body, mover.Origin, mover.CenterA,
            mover.CenterB, mover.Radius, pose, collisionMask, maxResults).AsGodotArray();
        return ReadMoverPlanes(data);
    }

    /// <summary>Sweeps a capsule against a body traveling between two rigid world poses. Uses sphere,
    /// capsule and hull shapes and skips initial overlaps. Main thread only. Returns false for a miss
    /// or invalid input. Neither pose is applied to the live body.</summary>
    public static bool BodyTryTimeOfImpactMover(Rid body, Box3DMoverCapsule mover, Vector3 translation,
        Transform3D start, Transform3D end, out Box3DMoverImpact impact, ulong collisionMask = ulong.MaxValue)
    {
        using var data = PhysicsServer3D.Singleton.Call(BodyTimeOfImpactMoverMethod, body, mover.Origin, mover.CenterA,
            mover.CenterB, mover.Radius, translation, start, end, collisionMask).AsGodotDictionary();
        impact = data.Count == 0 ? default : new(data["rid"].AsRid(), data["collider_id"].AsUInt64(),
            data["shape"].AsInt32(), data["generation"].AsUInt64(), data["point"].AsVector3(),
            data["normal"].AsVector3(), data["fraction"].AsSingle());
        return data.Count != 0;
    }

    /// <summary>Solves a desired translation against up to 4096 displacement planes from the same
    /// origin. Clips inward velocity on planes that supplied a push and have ClipVelocity enabled.
    /// Empty input preserves both vectors. Invalid planes or negative push limits return false.</summary>
    public static bool TrySolveMoverPlanes(Vector3 targetDelta, Vector3 velocity,
        System.ReadOnlySpan<Box3DMoverPlane> planes, out Box3DMoverSolution solution)
    {
        solution = default;
        if (planes.Length > 4096) return false;
        var equations = new Vector4[planes.Length];
        var limits = new float[planes.Length];
        var clips = new byte[planes.Length];
        for (int i = 0; i < planes.Length; ++i)
        {
            var normal = planes[i].Plane.Normal;
            equations[i] = new(normal.X, normal.Y, normal.Z, planes[i].Plane.D);
            limits[i] = planes[i].PushLimit;
            clips[i] = (byte)(planes[i].ClipVelocity ? 1 : 0);
        }
        using var data = PhysicsServer3D.Singleton.Call(SolveMoverPlanesMethod, targetDelta, velocity, equations, limits, clips).AsGodotDictionary();
        if (data.Count == 0) return false;
        solution = new(data["delta"].AsVector3(), data["velocity"].AsVector3(), data["pushes"].AsFloat32Array(), data["iterations"].AsInt32());
        return true;
    }

    /// <summary>Creates a spring aligning the frame Z axes without restricting translation or twist.
    /// Either local frame may be a world frame by passing a default RID for that body.
    /// Release the returned joint with PhysicsServer3D.FreeRid. Failure returns an invalid RID.</summary>
    public static Rid ParallelJointCreate(Rid bodyA, Transform3D frameA, Rid bodyB, Transform3D frameB) =>
        PhysicsServer3D.Singleton.Call("parallel_joint_create", bodyA, frameA, bodyB, frameB).AsRid();

    /// <summary>Rebinds a joint RID. Invalid inputs preserve the previous binding.</summary>
    public static bool ParallelJointMake(Rid joint, Rid bodyA, Transform3D frameA, Rid bodyB, Transform3D frameB) =>
        PhysicsServer3D.Singleton.Call("parallel_joint_make", joint, bodyA, frameA, bodyB, frameB).AsBool();

    public static bool ParallelJointSetFrames(Rid joint, Transform3D frameA, Transform3D frameB) =>
        PhysicsServer3D.Singleton.Call("parallel_joint_set_frames", joint, frameA, frameB).AsBool();

    /// <summary>Creates a motion lock with all restrictions initially off.
    /// Either local frame may be a world frame by passing a default RID for that body.
    /// Release the returned joint with PhysicsServer3D.FreeRid. Failure returns an invalid RID.</summary>
    public static Rid MotionLockJointCreate(Rid bodyA, Transform3D frameA, Rid bodyB, Transform3D frameB) =>
        PhysicsServer3D.Singleton.Call("motion_lock_joint_create", bodyA, frameA, bodyB, frameB).AsRid();

    /// <summary>Rebinds a joint RID. Invalid inputs preserve the previous binding.</summary>
    public static bool MotionLockJointMake(Rid joint, Rid bodyA, Transform3D frameA, Rid bodyB, Transform3D frameB) =>
        PhysicsServer3D.Singleton.Call("motion_lock_joint_make", joint, bodyA, frameA, bodyB, frameB).AsBool();

    public static bool MotionLockJointSetFrames(Rid joint, Transform3D frameA, Transform3D frameB) =>
        PhysicsServer3D.Singleton.Call("motion_lock_joint_set_frames", joint, frameA, frameB).AsBool();

    /// <summary>Tunes alignment stiffness and damping. The torque limit is in newton-meters.
    /// Set maxTorque to zero to disable the alignment drive.</summary>
    public static bool ParallelJointSetSpring(Rid joint, float hertz, float dampingRatio, float maxTorque = float.MaxValue) =>
        PhysicsServer3D.Singleton.Call("parallel_joint_set_spring", joint, hertz, dampingRatio, maxTorque).AsBool();

    public static bool ParallelJointTryGetState(Rid joint, out Box3DParallelState state)
    {
        using var data = PhysicsServer3D.Singleton.Call("parallel_joint_get_state", joint).AsGodotDictionary();
        bool live = data.Count != 0 && data["live"].AsBool();
        state = data.Count == 0 ? default : new(live, data["frame_a"].AsTransform3D(), data["frame_b"].AsTransform3D(),
            data["hertz"].AsSingle(), data["damping_ratio"].AsSingle(), data["max_torque"].AsSingle(),
            live ? data["offset"].AsVector3() : Vector3.Zero, live ? data["axis_angle"].AsSingle() : 0);
        return data.Count != 0;
    }

    /// <summary>Restricts relative displacement along one axis of frame A.</summary>
    public static bool MotionLockJointSetLinearLock(Rid joint, Vector3.Axis axis, bool enabled) =>
        PhysicsServer3D.Singleton.Call("motion_lock_joint_set_linear_lock", joint, (int)axis, enabled).AsBool();

    /// <summary>Locks relative rotation about X and Y while leaving twist around frame A's Z axis free.</summary>
    public static bool MotionLockJointSetAngularLock(Rid joint, bool enabled) =>
        PhysicsServer3D.Singleton.Call("motion_lock_joint_set_angular_lock", joint, enabled).AsBool();

    public static bool MotionLockJointTryGetState(Rid joint, out Box3DMotionLockState state)
    {
        using var data = PhysicsServer3D.Singleton.Call("motion_lock_joint_get_state", joint).AsGodotDictionary();
        bool live = data.Count != 0 && data["live"].AsBool();
        state = data.Count == 0 ? default : new(live, data["frame_a"].AsTransform3D(), data["frame_b"].AsTransform3D(),
            data["lock_linear_x"].AsBool(), data["lock_linear_y"].AsBool(), data["lock_linear_z"].AsBool(),
            data["lock_angular_xy"].AsBool(), live ? data["offset"].AsVector3() : Vector3.Zero,
            live ? data["axis_angle"].AsSingle() : 0);
        return data.Count != 0;
    }

    /// <summary>Creates a motor with all drives initially off. With a default bodyB, frameB is a world frame.
    /// Release the returned joint with PhysicsServer3D.FreeRid. Failure returns an invalid RID.</summary>
    public static Rid MotorJointCreate(Rid bodyA, Transform3D frameA, Rid bodyB, Transform3D frameB) =>
        PhysicsServer3D.Singleton.Call("motor_joint_create", bodyA, frameA, bodyB, frameB).AsRid();

    /// <summary>Replaces an existing joint binding with a new motor, preserving the binding if validation fails.</summary>
    public static bool MotorJointMake(Rid joint, Rid bodyA, Transform3D frameA, Rid bodyB, Transform3D frameB) =>
        PhysicsServer3D.Singleton.Call("motor_joint_make", joint, bodyA, frameA, bodyB, frameB).AsBool();

    /// <summary>Moves the two anchor frames without resetting the drives.</summary>
    public static bool MotorJointSetFrames(Rid joint, Transform3D frameA, Transform3D frameB) =>
        PhysicsServer3D.Singleton.Call("motor_joint_set_frames", joint, frameA, frameB).AsBool();

    /// <summary>Drives anchor B relative to A in world axes, in meters per second. Zero force disables this drive.</summary>
    public static bool MotorJointSetLinearVelocity(Rid joint, Vector3 velocity, float maxForce) =>
        PhysicsServer3D.Singleton.Call("motor_joint_set_linear_velocity", joint, velocity, maxForce).AsBool();

    /// <summary>Drives body B relative to A in world axes, in radians per second. Zero torque disables this drive.</summary>
    public static bool MotorJointSetAngularVelocity(Rid joint, Vector3 velocity, float maxTorque) =>
        PhysicsServer3D.Singleton.Call("motor_joint_set_angular_velocity", joint, velocity, maxTorque).AsBool();

    /// <summary>Pulls the anchor origins together. Zero frequency or zero maximum force disables this spring.</summary>
    public static bool MotorJointSetLinearSpring(Rid joint, float hertz, float dampingRatio, float maxForce) =>
        PhysicsServer3D.Singleton.Call("motor_joint_set_linear_spring", joint, hertz, dampingRatio, maxForce).AsBool();

    /// <summary>Aligns anchor orientations. Zero frequency or zero maximum torque disables this spring.</summary>
    public static bool MotorJointSetAngularSpring(Rid joint, float hertz, float dampingRatio, float maxTorque) =>
        PhysicsServer3D.Singleton.Call("motor_joint_set_angular_spring", joint, hertz, dampingRatio, maxTorque).AsBool();

    public static bool MotorJointTryGetState(Rid joint, out Box3DMotorState state)
    {
        using var data = PhysicsServer3D.Singleton.Call("motor_joint_get_state", joint).AsGodotDictionary();
        bool live = data.Count != 0 && data["live"].AsBool();
        state = data.Count == 0 ? default : new(live, data["frame_a"].AsTransform3D(), data["frame_b"].AsTransform3D(),
            data["linear_velocity"].AsVector3(), data["max_velocity_force"].AsSingle(),
            data["angular_velocity"].AsVector3(), data["max_velocity_torque"].AsSingle(),
            data["linear_hertz"].AsSingle(), data["linear_damping_ratio"].AsSingle(), data["max_spring_force"].AsSingle(),
            data["angular_hertz"].AsSingle(), data["angular_damping_ratio"].AsSingle(), data["max_spring_torque"].AsSingle(),
            live ? data["actual_linear_velocity"].AsVector3() : Vector3.Zero,
            live ? data["actual_angular_velocity"].AsVector3() : Vector3.Zero);
        return data.Count != 0;
    }

    /// <summary>Aligns two rigid local frames. With a default bodyB, frameB is in world coordinates.
    /// On success, release the returned joint with PhysicsServer3D.FreeRid. Failure returns an invalid RID.</summary>
    public static Rid WeldJointCreate(Rid bodyA, Transform3D frameA, Rid bodyB, Transform3D frameB) =>
        PhysicsServer3D.Singleton.Call("weld_joint_create", bodyA, frameA, bodyB, frameB).AsRid();

    /// <summary>Replaces an existing joint with a weld. Invalid inputs preserve the previous binding.</summary>
    public static bool WeldJointMake(Rid joint, Rid bodyA, Transform3D frameA, Rid bodyB, Transform3D frameB) =>
        PhysicsServer3D.Singleton.Call("weld_joint_make", joint, bodyA, frameA, bodyB, frameB).AsBool();

    /// <summary>Sets the positional spring frequency and damping ratio. Zero hertz restores rigid translation.</summary>
    public static bool WeldJointSetLinearSpring(Rid joint, float hertz, float dampingRatio) =>
        PhysicsServer3D.Singleton.Call("weld_joint_set_linear_spring", joint, hertz, dampingRatio).AsBool();

    /// <summary>Sets the rotational spring frequency and damping ratio. Zero hertz restores rigid rotation.</summary>
    public static bool WeldJointSetAngularSpring(Rid joint, float hertz, float dampingRatio) =>
        PhysicsServer3D.Singleton.Call("weld_joint_set_angular_spring", joint, hertz, dampingRatio).AsBool();

    public static bool WeldJointTryGetState(Rid joint, out Box3DWeldState state)
    {
        using var data = PhysicsServer3D.Singleton.Call("weld_joint_get_state", joint).AsGodotDictionary();
        bool live = data.Count != 0 && data["live"].AsBool();
        state = data.Count == 0 ? default : new(live, data["linear_hertz"].AsSingle(), data["linear_damping_ratio"].AsSingle(),
            data["angular_hertz"].AsSingle(), data["angular_damping_ratio"].AsSingle(),
            live ? data["linear_separation"].AsSingle() : 0, live ? data["angular_separation"].AsSingle() : 0);
        return data.Count != 0;
    }

    /// <summary>Creates a wheel with suspension along chassis frame X and spin about wheel frame Z.
    /// Release the returned joint with PhysicsServer3D.FreeRid. Frames must be rigid local transforms.</summary>
    public static Rid WheelJointCreate(Rid chassis, Transform3D frameA, Rid wheel, Transform3D frameB) =>
        PhysicsServer3D.Singleton.Call("wheel_joint_create", chassis, frameA, wheel, frameB).AsRid();

    /// <summary>Bind a wheel to an existing joint RID. Invalid frames or bodies leave the old joint intact.</summary>
    public static bool WheelJointMake(Rid joint, Rid chassis, Transform3D frameA, Rid wheel, Transform3D frameB) =>
        PhysicsServer3D.Singleton.Call("wheel_joint_make", joint, chassis, frameA, wheel, frameB).AsBool();

    public static bool WheelJointSetSuspension(Rid joint, bool enabled, float suspensionHertz, float suspensionDampingRatio) =>
        PhysicsServer3D.Singleton.Call("wheel_joint_set_suspension", joint, enabled, suspensionHertz, suspensionDampingRatio).AsBool();

    public static bool WheelJointSetSuspensionLimits(Rid joint, bool enabled, float lower, float upper) =>
        PhysicsServer3D.Singleton.Call("wheel_joint_set_suspension_limits", joint, enabled, lower, upper).AsBool();

    public static bool WheelJointSetSpinMotor(Rid joint, bool enabled, float spinSpeed, float maxSpinTorque) =>
        PhysicsServer3D.Singleton.Call("wheel_joint_set_spin_motor", joint, enabled, spinSpeed, maxSpinTorque).AsBool();

    public static bool WheelJointSetSteering(Rid joint, bool enabled, float targetSteeringAngle, float steeringHertz, float steeringDampingRatio, float maxSteeringTorque) =>
        PhysicsServer3D.Singleton.Call("wheel_joint_set_steering", joint, enabled, targetSteeringAngle, steeringHertz, steeringDampingRatio, maxSteeringTorque).AsBool();

    public static bool WheelJointSetSteeringLimits(Rid joint, bool enabled, float lower, float upper) =>
        PhysicsServer3D.Singleton.Call("wheel_joint_set_steering_limits", joint, enabled, lower, upper).AsBool();

    public static bool WheelJointTryGetState(Rid joint, out Box3DWheelState state)
    {
        using var data = PhysicsServer3D.Singleton.Call("wheel_joint_get_state", joint).AsGodotDictionary();
        bool live = data.Count != 0 && data["live"].AsBool();
        state = data.Count == 0 ? default : new(live,
            data["enable_suspension_spring"].AsBool(),
            data["suspension_hertz"].AsSingle(),
            data["suspension_damping_ratio"].AsSingle(),
            data["enable_suspension_limit"].AsBool(),
            data["lower_suspension_limit"].AsSingle(),
            data["upper_suspension_limit"].AsSingle(),
            data["enable_spin_motor"].AsBool(),
            data["spin_speed"].AsSingle(),
            data["max_spin_torque"].AsSingle(),
            data["enable_steering"].AsBool(),
            data["target_steering_angle"].AsSingle(),
            data["steering_hertz"].AsSingle(),
            data["steering_damping_ratio"].AsSingle(),
            data["max_steering_torque"].AsSingle(),
            data["enable_steering_limit"].AsBool(),
            data["lower_steering_limit"].AsSingle(),
            data["upper_steering_limit"].AsSingle(),
            live ? data["actual_spin_speed"].AsSingle() : 0,
            live ? data["spin_torque"].AsSingle() : 0,
            live ? data["steering_angle"].AsSingle() : 0,
            live ? data["steering_torque"].AsSingle() : 0);
        return data.Count != 0;
    }

    /// <summary>Creates a rigid distance joint between local anchors. With a default bodyB, localB is a world point.
    /// Returns an invalid RID on failure. Release a successful joint with PhysicsServer3D.FreeRid.</summary>
    public static Rid DistanceJointCreate(Rid bodyA, Vector3 localA, Rid bodyB, Vector3 localB, float length) =>
        PhysicsServer3D.Singleton.Call("distance_joint_create", bodyA, localA, bodyB, localB, length).AsRid();

    /// <summary>Configures an existing joint RID. Invalid inputs leave its previous binding intact.</summary>
    public static bool DistanceJointMake(Rid joint, Rid bodyA, Vector3 localA, Rid bodyB, Vector3 localB, float length) =>
        PhysicsServer3D.Singleton.Call("distance_joint_make", joint, bodyA, localA, bodyB, localB, length).AsBool();

    /// <summary>Sets a positive rest distance in meters, subject to Box3D's minimum length.</summary>
    public static bool DistanceJointSetLength(Rid joint, float length) =>
        PhysicsServer3D.Singleton.Call("distance_joint_set_length", joint, length).AsBool();

    /// <summary>Enable spring mode to use limits and motors. Zero hertz permits free motion within the limits.
    /// Disabling spring mode restores the rigid rest length.</summary>
    public static bool DistanceJointSetSpring(Rid joint, bool enabled, float hertz, float dampingRatio) =>
        PhysicsServer3D.Singleton.Call("distance_joint_set_spring", joint, enabled, hertz, dampingRatio).AsBool();

    /// <summary>Bounds the signed spring force in newtons. Negative forces pull the anchors together.</summary>
    public static bool DistanceJointSetSpringForceRange(Rid joint, float lower, float upper) =>
        PhysicsServer3D.Singleton.Call("distance_joint_set_spring_force_range", joint, lower, upper).AsBool();

    /// <summary>Sets ordered nonnegative distances in meters. Equal enabled limits select rigid rest-length mode.</summary>
    public static bool DistanceJointSetLimits(Rid joint, bool enabled, float lower, float upper) =>
        PhysicsServer3D.Singleton.Call("distance_joint_set_limits", joint, enabled, lower, upper).AsBool();

    /// <summary>Sets target separation speed in meters per second and the maximum force in newtons.</summary>
    public static bool DistanceJointSetMotor(Rid joint, bool enabled, float speed, float maxForce) =>
        PhysicsServer3D.Singleton.Call("distance_joint_set_motor", joint, enabled, speed, maxForce).AsBool();

    public static bool DistanceJointTryGetDrive(Rid joint, out Box3DDistanceDrive drive)
    {
        using var data = PhysicsServer3D.Singleton.Call("distance_joint_get_drive", joint).AsGodotDictionary();
        bool live = data.Count != 0 && data["live"].AsBool();
        drive = data.Count == 0 ? default : new(live, data["length"].AsSingle(), data["spring_enabled"].AsBool(),
            data["spring_hertz"].AsSingle(), data["spring_damping_ratio"].AsSingle(), data["lower_spring_force"].AsSingle(),
            data["upper_spring_force"].AsSingle(), data["limits_enabled"].AsBool(), data["lower_limit"].AsSingle(),
            data["upper_limit"].AsSingle(), data["motor_enabled"].AsBool(), data["motor_speed"].AsSingle(),
            data["max_motor_force"].AsSingle(), live ? data["current_length"].AsSingle() : 0,
            live ? data["speed"].AsSingle() : 0, live ? data["motor_force"].AsSingle() : 0);
        return data.Count != 0;
    }

    public static bool SliderJointSetLimits(Rid joint, bool enabled, float lower, float upper) =>
        PhysicsServer3D.Singleton.Call("slider_joint_set_limits", joint, enabled, lower, upper).AsBool();

    public static bool SliderJointSetMotor(Rid joint, bool enabled, float speed, float maxForce) =>
        PhysicsServer3D.Singleton.Call("slider_joint_set_motor", joint, enabled, speed, maxForce).AsBool();

    public static bool SliderJointSetSpring(Rid joint, bool enabled, float target, float hertz, float dampingRatio) =>
        PhysicsServer3D.Singleton.Call("slider_joint_set_spring", joint, enabled, target, hertz, dampingRatio).AsBool();

    public static bool SliderJointTryGetDrive(Rid joint, out Box3DSliderDrive drive)
    {
        using var data = PhysicsServer3D.Singleton.Call("slider_joint_get_drive", joint).AsGodotDictionary();
        bool live = data.Count != 0 && data["live"].AsBool();
        drive = data.Count == 0 ? default : new(live, data["motor_enabled"].AsBool(), data["motor_speed"].AsSingle(),
            data["max_motor_force"].AsSingle(), data["spring_enabled"].AsBool(), data["target_translation"].AsSingle(),
            data["spring_hertz"].AsSingle(), data["spring_damping_ratio"].AsSingle(), data["limits_enabled"].AsBool(),
            data["lower_limit"].AsSingle(), data["upper_limit"].AsSingle(), live ? data["translation"].AsSingle() : 0,
            live ? data["speed"].AsSingle() : 0, live ? data["motor_force"].AsSingle() : 0);
        return data.Count != 0;
    }

    private static readonly StringName SetSleepThresholdsMethod = "space_set_sleep_thresholds";
    private static readonly StringName GetSleepThresholdsMethod = "space_get_sleep_thresholds";
    private static readonly StringName SetBodySleepThresholdMethod = "body_set_sleep_threshold";
    private static readonly StringName GetBodySleepThresholdMethod = "body_get_sleep_threshold";
    private static readonly StringName SetUseWorldSleepThresholdsMethod = "body_set_use_world_sleep_thresholds";
    private static readonly StringName GetUseWorldSleepThresholdsMethod = "body_get_use_world_sleep_thresholds";

    public static bool SpaceTrySetSleepThresholds(Rid space, float linear, float angular)
    {
        if (!float.IsFinite(linear) || !float.IsFinite(angular) || linear < 0 || angular < 0)
            throw new System.ArgumentOutOfRangeException(nameof(linear));
        return PhysicsServer3D.Singleton.Call(SetSleepThresholdsMethod, space, linear, angular).AsBool();
    }

    public static bool SpaceTryGetSleepThresholds(Rid space, out float linear, out float angular)
    {
        var thresholds = PhysicsServer3D.Singleton.Call(GetSleepThresholdsMethod, space).AsVector2();
        linear = thresholds.X; angular = thresholds.Y;
        return linear >= 0 && angular >= 0;
    }

    // Combined native speed threshold; select the per-body policy to use this value.
    public static bool BodyTrySetSleepThreshold(Rid body, float threshold)
    {
        if (!float.IsFinite(threshold) || threshold < 0) throw new System.ArgumentOutOfRangeException(nameof(threshold));
        return PhysicsServer3D.Singleton.Call(SetBodySleepThresholdMethod, body, threshold).AsBool();
    }

    public static bool BodyTryGetSleepThreshold(Rid body, out float threshold)
    {
        threshold = PhysicsServer3D.Singleton.Call(GetBodySleepThresholdMethod, body).AsSingle();
        return threshold >= 0;
    }

    public static bool BodyTrySetUseWorldSleepThresholds(Rid body, bool enabled)
        => PhysicsServer3D.Singleton.Call(SetUseWorldSleepThresholdsMethod, body, enabled).AsBool();

    public static bool BodyTryGetUseWorldSleepThresholds(Rid body, out bool enabled)
    {
        int value = PhysicsServer3D.Singleton.Call(GetUseWorldSleepThresholdsMethod, body).AsInt32();
        enabled = value == 1;
        return value is 0 or 1;
    }

    private static readonly StringName SetAllowedPenetrationMethod = "space_set_allowed_penetration";
    private static readonly StringName GetAllowedPenetrationMethod = "space_get_allowed_penetration";
    public static bool SpaceTrySetAllowedPenetration(Rid space, float distance)
    {
        if (!float.IsFinite(distance) || distance < 0) throw new System.ArgumentOutOfRangeException(nameof(distance));
        return PhysicsServer3D.Singleton.Call(SetAllowedPenetrationMethod, space, distance).AsBool();
    }
    public static bool SpaceTryGetAllowedPenetration(Rid space, out float distance)
    {
        distance = PhysicsServer3D.Singleton.Call(GetAllowedPenetrationMethod, space).AsSingle();
        return distance >= 0;
    }

    private static readonly StringName SetTimeToSleepMethod = "space_set_time_to_sleep";
    private static readonly StringName GetTimeToSleepMethod = "space_get_time_to_sleep";
    public static bool SpaceTrySetTimeToSleep(Rid space, float seconds)
    {
        if (!float.IsFinite(seconds) || seconds < 0) throw new System.ArgumentOutOfRangeException(nameof(seconds));
        return PhysicsServer3D.Singleton.Call(SetTimeToSleepMethod, space, seconds).AsBool();
    }
    public static bool SpaceTryGetTimeToSleep(Rid space, out float seconds)
    {
        seconds = PhysicsServer3D.Singleton.Call(GetTimeToSleepMethod, space).AsSingle();
        return seconds >= 0;
    }

    private static readonly StringName SetSubstepsMethod = "space_set_substeps";
    private static readonly StringName GetSubstepsMethod = "space_get_substeps";
    private static readonly StringName SetContactTuningMethod = "space_set_contact_tuning";
    private static readonly StringName GetContactTuningMethod = "space_get_contact_tuning";

    public static void SpaceSetSubsteps(Rid space, int substeps)
    {
        if (substeps < 1 || substeps > 64) throw new System.ArgumentOutOfRangeException(nameof(substeps));
        PhysicsServer3D.Singleton.Call(SetSubstepsMethod, space, substeps);
    }
    public static int SpaceGetSubsteps(Rid space) => PhysicsServer3D.Singleton.Call(GetSubstepsMethod, space).AsInt32();

    private static readonly StringName IsMutableMethod = "space_is_mutable";
    // True when the space can be modified now: called from the main thread and not inside a physics step or callback.
    public static bool SpaceIsMutable(Rid space) => PhysicsServer3D.Singleton.Call(IsMutableMethod, space).AsBool();

    /// <summary>Phase timings for the last Box3D step in milliseconds. Phases may overlap.
    /// Call on the main thread outside a physics step. Returns default when unavailable.</summary>
    public static Box3DWorldProfile SpaceGetProfile(Rid space)
    {
        using var data = PhysicsServer3D.Singleton.Call("space_get_profile", space).AsGodotDictionary();
        return data.Count == 0 ? default : new(data);
    }

    /// <summary>Live native object counts, memory usage in bytes and solver statistics. Includes internal bodies and joints.
    /// Call on the main thread outside a physics step. Returns default when unavailable.</summary>
    public static Box3DWorldCounters SpaceGetCounters(Rid space)
    {
        using var data = PhysicsServer3D.Singleton.Call("space_get_counters", space).AsGodotDictionary();
        return data.Count == 0 ? default : new(data);
    }

    /// <summary>Peak counts sampled at the beginning of each step since space creation. Dynamic bodies include kinematic bodies. Dynamic shape counts cover the dynamic tree only.
    /// Call on the main thread outside a physics step. Returns default when unavailable.</summary>
    public static Box3DWorldCapacity SpaceGetMaxCapacity(Rid space)
    {
        using var data = PhysicsServer3D.Singleton.Call("space_get_max_capacity", space).AsGodotDictionary();
        return data.Count == 0 ? default : new(data);
    }

    /// <summary>Native Box3D workers including the calling thread, or zero if unavailable. Main thread only.</summary>
    public static int SpaceGetWorkerCount(Rid space) =>
        PhysicsServer3D.Singleton.Call("space_get_worker_count", space).AsInt32();

    /// <summary>Sets the worker count (1 to 32) for this space only. Changing the count recreates
    /// worker contexts and resets per-worker statistics. Main thread only, outside a step.</summary>
    public static bool SpaceTrySetWorkerCount(Rid space, int count) =>
        PhysicsServer3D.Singleton.Call("space_set_worker_count", space, count).AsBool();

    public static void SpaceSetContactTuning(Rid space, float hertz, float dampingRatio, float pushSpeed)
    {
        var tuning = new Vector3(hertz, dampingRatio, pushSpeed);
        if (!tuning.IsFinite() || hertz < 0 || dampingRatio < 0 || pushSpeed < 0) throw new System.ArgumentOutOfRangeException(nameof(hertz));
        PhysicsServer3D.Singleton.Call(SetContactTuningMethod, space, tuning);
    }
    public static (float Hertz, float DampingRatio, float PushSpeed) SpaceGetContactTuning(Rid space)
    {
        var tuning = PhysicsServer3D.Singleton.Call(GetContactTuningMethod, space).AsVector3();
        return (tuning.X, tuning.Y, tuning.Z);
    }


    private static readonly StringName EnableSleepingMethod = "space_enable_sleeping";
    private static readonly StringName IsSleepingEnabledMethod = "space_is_sleeping_enabled";
    public static void SpaceEnableSleeping(Rid space, bool enabled) => PhysicsServer3D.Singleton.Call(EnableSleepingMethod, space, enabled);
    public static bool SpaceIsSleepingEnabled(Rid space) => PhysicsServer3D.Singleton.Call(IsSleepingEnabledMethod, space).AsBool();

    private static readonly StringName EnableContinuousMethod = "space_enable_continuous";
    private static readonly StringName IsContinuousEnabledMethod = "space_is_continuous_enabled";
    public static void SpaceEnableContinuous(Rid space, bool enabled) => PhysicsServer3D.Singleton.Call(EnableContinuousMethod, space, enabled);
    public static bool SpaceIsContinuousEnabled(Rid space) => PhysicsServer3D.Singleton.Call(IsContinuousEnabledMethod, space).AsBool();

    private static readonly StringName EnableWarmStartingMethod = "space_enable_warm_starting";
    private static readonly StringName IsWarmStartingEnabledMethod = "space_is_warm_starting_enabled";
    public static void SpaceEnableWarmStarting(Rid space, bool enabled) => PhysicsServer3D.Singleton.Call(EnableWarmStartingMethod, space, enabled);
    public static bool SpaceIsWarmStartingEnabled(Rid space) => PhysicsServer3D.Singleton.Call(IsWarmStartingEnabledMethod, space).AsBool();

    private static readonly StringName SetRestitutionThresholdMethod = "space_set_restitution_threshold";
    private static readonly StringName GetRestitutionThresholdMethod = "space_get_restitution_threshold";
    public static void SpaceSetRestitutionThreshold(Rid space, float value)
    {
        if (!float.IsFinite(value) || value < 0) throw new System.ArgumentOutOfRangeException(nameof(value));
        PhysicsServer3D.Singleton.Call(SetRestitutionThresholdMethod, space, value);
    }
    public static float SpaceGetRestitutionThreshold(Rid space) => PhysicsServer3D.Singleton.Call(GetRestitutionThresholdMethod, space).AsSingle();

    private static readonly StringName SetMaximumLinearSpeedMethod = "space_set_maximum_linear_speed";
    private static readonly StringName GetMaximumLinearSpeedMethod = "space_get_maximum_linear_speed";
    public static void SpaceSetMaximumLinearSpeed(Rid space, float value)
    {
        if (!float.IsFinite(value) || value <= 0) throw new System.ArgumentOutOfRangeException(nameof(value));
        PhysicsServer3D.Singleton.Call(SetMaximumLinearSpeedMethod, space, value);
    }
    public static float SpaceGetMaximumLinearSpeed(Rid space) => PhysicsServer3D.Singleton.Call(GetMaximumLinearSpeedMethod, space).AsSingle();


    private static readonly StringName SetExecutionModeMethod = "space_set_execution_mode";
    private static readonly StringName GetExecutionModeMethod = "space_get_execution_mode";
    private static readonly StringName GetLastStepThreadMethod = "space_get_last_step_thread_id";
    public static bool SpaceTrySetExecutionMode(Rid space, BoxWorldExecutionMode mode)
    {
        if (mode is not BoxWorldExecutionMode.Native and not BoxWorldExecutionMode.ManagedSerial) throw new System.ArgumentOutOfRangeException(nameof(mode));
        return PhysicsServer3D.Singleton.Call(SetExecutionModeMethod, space, (int)mode).AsBool();
    }
    public static bool SpaceTryGetExecutionMode(Rid space, out BoxWorldExecutionMode mode)
    {
        int value = PhysicsServer3D.Singleton.Call(GetExecutionModeMethod, space).AsInt32();
        mode = (BoxWorldExecutionMode)value;
        return value is 0 or 1;
    }
    public static ulong SpaceGetLastStepThreadId(Rid space) => PhysicsServer3D.Singleton.Call(GetLastStepThreadMethod, space).AsUInt64();

    private static readonly StringName OverlapShape64Method = "space_overlap_shape64";
    private static readonly StringName CastShape64Method = "space_cast_shape64";

    private static void ValidateShapeQuery(Shape3D shape, Transform3D transform, Vector3 motion, float margin)
    {
        System.ArgumentNullException.ThrowIfNull(shape);
        if (!transform.IsFinite() || transform.Basis.Determinant() == 0 || !motion.IsFinite() || !float.IsFinite(margin) || margin < 0) throw new System.ArgumentException("A finite, invertible shape query with a nonnegative margin is required.");
    }

    private static Box3DCastHit[] ReadCastHits(Collections.Array data)
    {
        var hits = new Box3DCastHit[data.Count];
        for (int i = 0; i < hits.Length; ++i)
        {
            using var item = data[i].AsGodotDictionary();
            hits[i] = new(item["rid"].AsRid(), item["collider_id"].AsUInt64(), item["shape"].AsInt32(),
                item["generation"].AsUInt64(), item["is_area"].AsBool(), item["position"].AsVector3(),
                item["normal"].AsVector3(), item["fraction"].AsSingle(), item["material_id"].AsUInt64(),
                item["triangle_index"].AsInt32(), item["child_index"].AsInt32());
        }
        return hits;
    }

    /// <summary>Returns up to maxResults ray hits nearest first, one per attachment, ignoring initial
    /// overlaps. StaticTreeOnly queries the static tree, excluding areas, moving bodies and infinite
    /// world boundaries. Use 0 to 65536 results. Call on the main thread outside a physics step.</summary>
    public static Box3DCastHit[] SpaceIntersectRayAll(Rid space, Vector3 from, Vector3 to,
        ulong collisionMask = ulong.MaxValue, bool collideWithBodies = true, bool collideWithAreas = false,
        Collections.Array<Rid> exclude = null, int maxResults = 32, bool staticTreeOnly = false)
    {
        if (!from.IsFinite() || !to.IsFinite()) throw new System.ArgumentOutOfRangeException(nameof(from));
        if (maxResults < 0 || maxResults > 65536) throw new System.ArgumentOutOfRangeException(nameof(maxResults));
        using var empty = new Collections.Array();
        using var data = PhysicsServer3D.Singleton.Call("space_intersect_ray_all64", space, from, to, collisionMask,
            collideWithBodies, collideWithAreas, exclude == null ? Variant.From(empty) : Variant.From(exclude),
            maxResults, staticTreeOnly).AsGodotArray();
        return ReadCastHits(data);
    }

    /// <summary>Sweeps a sphere, capsule, box, cylinder or convex polygon and returns the nearest hits
    /// per attachment. Margin expands the shape in meters. Uses the same ordering, static-tree scope,
    /// initial overlap handling and thread restrictions as SpaceIntersectRayAll.</summary>
    public static Box3DCastHit[] SpaceCastShapeAll(Rid space, Shape3D shape, Transform3D transform, Vector3 motion,
        ulong collisionMask = ulong.MaxValue, float margin = 0, bool collideWithBodies = true,
        bool collideWithAreas = false, Collections.Array<Rid> exclude = null, int maxResults = 32, bool staticTreeOnly = false)
    {
        ValidateShapeQuery(shape, transform, motion, margin);
        if (maxResults < 0 || maxResults > 65536) throw new System.ArgumentOutOfRangeException(nameof(maxResults));
        using var parameters = new PhysicsShapeQueryParameters3D
        {
            Shape = shape, Transform = transform, Motion = motion, Margin = margin,
            CollideWithBodies = collideWithBodies, CollideWithAreas = collideWithAreas, Exclude = exclude ?? new()
        };
        using var data = PhysicsServer3D.Singleton.Call("space_cast_shape_all64", space, parameters,
            collisionMask, maxResults, staticTreeOnly).AsGodotArray();
        return ReadCastHits(data);
    }

    public static Box3DQueryHit[] SpaceOverlapShape(Rid space, Shape3D shape, Transform3D transform, ulong collisionMask = ulong.MaxValue, float margin = 0, bool collideWithBodies = true, bool collideWithAreas = false, Collections.Array<Rid> exclude = null, int maxResults = 32) =>
        SpaceOverlapShapeCore(space, shape, transform, collisionMask, margin, collideWithBodies, collideWithAreas, exclude, maxResults, false);

    /// <summary>Queries only finite static bodies. Skips moving bodies, areas and world boundaries.</summary>
    public static Box3DQueryHit[] SpaceOverlapStaticShape(Rid space, Shape3D shape, Transform3D transform, ulong collisionMask = ulong.MaxValue, float margin = 0, Collections.Array<Rid> exclude = null, int maxResults = 32) =>
        SpaceOverlapShapeCore(space, shape, transform, collisionMask, margin, true, false, exclude, maxResults, true);

    private static Box3DQueryHit[] SpaceOverlapShapeCore(Rid space, Shape3D shape, Transform3D transform, ulong collisionMask, float margin, bool collideWithBodies, bool collideWithAreas, Collections.Array<Rid> exclude, int maxResults, bool staticTreeOnly)
    {
        ValidateShapeQuery(shape, transform, Vector3.Zero, margin);
        if (maxResults < 0 || maxResults > 65536) throw new System.ArgumentOutOfRangeException(nameof(maxResults));
        using var parameters = new PhysicsShapeQueryParameters3D { Shape = shape, Transform = transform, Margin = margin, CollideWithBodies = collideWithBodies, CollideWithAreas = collideWithAreas, Exclude = exclude ?? new() };
        using var data = PhysicsServer3D.Singleton.Call(OverlapShape64Method, space, parameters, collisionMask, maxResults, staticTreeOnly).AsGodotArray();
        return ReadOverlapHits(data);
    }

    public static bool SpaceCastShape(Rid space, Shape3D shape, Transform3D transform, Vector3 motion, out Box3DQueryHit hit, ulong collisionMask = ulong.MaxValue, float margin = 0, bool collideWithBodies = true, bool collideWithAreas = false, Collections.Array<Rid> exclude = null)
    {
        ValidateShapeQuery(shape, transform, motion, margin);
        using var parameters = new PhysicsShapeQueryParameters3D { Shape = shape, Transform = transform, Motion = motion, Margin = margin, CollideWithBodies = collideWithBodies, CollideWithAreas = collideWithAreas, Exclude = exclude ?? new() };
        using var data = PhysicsServer3D.Singleton.Call(CastShape64Method, space, parameters, collisionMask).AsGodotDictionary();
        hit = data.Count == 0 ? default : new(data, true);
        return data.Count != 0;
    }


    private static readonly StringName SetCollisionFilterMethod = "object_set_collision_filter";
    private static readonly StringName GetCollisionFilterMethod = "object_get_collision_filter";
    private static readonly StringName IntersectPoint64Method = "space_intersect_point64";
    private static readonly StringName IntersectRay64Method = "space_intersect_ray64";

    public static bool ObjectSetCollisionFilter(Rid bodyOrArea, BoxCollisionFilter filter) => PhysicsServer3D.Singleton.Call(SetCollisionFilterMethod, bodyOrArea, filter.CategoryBits, filter.MaskBits, filter.GroupIndex).AsBool();
    public static bool ObjectTryGetCollisionFilter(Rid bodyOrArea, out BoxCollisionFilter filter)
    {
        using var data = PhysicsServer3D.Singleton.Call(GetCollisionFilterMethod, bodyOrArea).AsGodotDictionary();
        filter = data.Count == 0 ? default : new(data["category"].AsUInt64(), data["mask"].AsUInt64(), data["group"].AsInt32());
        return data.Count != 0;
    }

    public static Box3DQueryHit[] SpaceIntersectPoint(Rid space, Vector3 position, ulong collisionMask = ulong.MaxValue, bool collideWithBodies = true, bool collideWithAreas = false, Collections.Array<Rid> exclude = null, int maxResults = 32) =>
        SpaceIntersectPointCore(space, position, collisionMask, collideWithBodies, collideWithAreas, exclude, maxResults, false);

    /// <summary>Queries only finite static bodies. Skips moving bodies, areas and world boundaries.</summary>
    public static Box3DQueryHit[] SpaceIntersectStaticPoint(Rid space, Vector3 position, ulong collisionMask = ulong.MaxValue, Collections.Array<Rid> exclude = null, int maxResults = 32) =>
        SpaceIntersectPointCore(space, position, collisionMask, true, false, exclude, maxResults, true);

    private static Box3DQueryHit[] SpaceIntersectPointCore(Rid space, Vector3 position, ulong collisionMask, bool collideWithBodies, bool collideWithAreas, Collections.Array<Rid> exclude, int maxResults, bool staticTreeOnly)
    {
        if (!position.IsFinite()) throw new System.ArgumentOutOfRangeException(nameof(position));
        if (maxResults < 0 || maxResults > 65536) throw new System.ArgumentOutOfRangeException(nameof(maxResults));
        using var empty = new Collections.Array();
        using var data = PhysicsServer3D.Singleton.Call(IntersectPoint64Method, space, position, collisionMask, collideWithBodies, collideWithAreas, exclude == null ? Variant.From(empty) : Variant.From(exclude), maxResults, staticTreeOnly).AsGodotArray();
        return ReadOverlapHits(data);
    }

    /// <summary>Returns finite static broad-phase candidates in tree order. Padded bounds may yield false positives.
    /// Use SpaceOverlapStaticShape with a box to test actual geometry.</summary>
    public static Box3DQueryHit[] SpaceOverlapStaticAabb(Rid space, Aabb bounds, ulong collisionMask = ulong.MaxValue,
        Collections.Array<Rid> exclude = null, int maxResults = 32)
    {
        if (!bounds.Position.IsFinite() || !bounds.End.IsFinite() || bounds.Size.X < 0 || bounds.Size.Y < 0 || bounds.Size.Z < 0)
            throw new System.ArgumentOutOfRangeException(nameof(bounds));
        if (maxResults < 0 || maxResults > 65536) throw new System.ArgumentOutOfRangeException(nameof(maxResults));
        using var empty = new Collections.Array();
        using var data = PhysicsServer3D.Singleton.Call("space_overlap_static_aabb64", space, bounds, collisionMask,
            exclude == null ? Variant.From(empty) : Variant.From(exclude), maxResults).AsGodotArray();
        return ReadOverlapHits(data);
    }

    private static Box3DQueryHit[] ReadOverlapHits(Collections.Array data)
    {
        var hits = new Box3DQueryHit[data.Count];
        for (int i = 0; i < hits.Length; ++i) { using var entry = data[i].AsGodotDictionary(); hits[i] = new(entry, false); }
        return hits;
    }

    public static bool SpaceIntersectRay(Rid space, Vector3 from, Vector3 to, out Box3DQueryHit hit, ulong collisionMask = ulong.MaxValue, bool collideWithBodies = true, bool collideWithAreas = false, Collections.Array<Rid> exclude = null, bool hitFromInside = false)
    {
        if (!from.IsFinite() || !to.IsFinite()) throw new System.ArgumentOutOfRangeException(nameof(from));
        using var empty = new Collections.Array();
        using var data = PhysicsServer3D.Singleton.Call(IntersectRay64Method, space, from, to, collisionMask, collideWithBodies, collideWithAreas, exclude == null ? Variant.From(empty) : Variant.From(exclude), hitFromInside).AsGodotDictionary();
        hit = data.Count == 0 ? default : new(data, true);
        return data.Count != 0;
    }

    public static void SpaceExplode64(Rid space, Vector3 position, float radius, float falloff, float impulsePerArea, ulong collisionMask = ulong.MaxValue)
    {
        if (!position.IsFinite() || !float.IsFinite(radius) || !float.IsFinite(falloff) || !float.IsFinite(impulsePerArea) || radius < 0 || falloff < 0) throw new System.ArgumentOutOfRangeException(nameof(radius));
        PhysicsServer3D.Singleton.Call(ExplodeMethod, space, position, radius, falloff, impulsePerArea, collisionMask);
    }


    /// <summary>Report contacts at or beyond this penetration in metres. Zero disables filtering without changing collision response.</summary>
    public static void BodySetContactsReportedDepthThreshold(Rid body, float threshold)
    {
        if (!float.IsFinite(threshold) || threshold < 0) throw new System.ArgumentOutOfRangeException(nameof(threshold));
        PhysicsServer3D.Singleton.Call("body_set_contacts_reported_depth_threshold", body, threshold);
    }

    public static float BodyGetContactsReportedDepthThreshold(Rid body) =>
        PhysicsServer3D.Singleton.Call("body_get_contacts_reported_depth_threshold", body).AsSingle();

    private static readonly StringName EnableHitEventsMethod = "body_enable_hit_events";
    private static readonly StringName AreHitEventsEnabledMethod = "body_are_hit_events_enabled";
    private static readonly StringName GetContactHitEventsMethod = "space_get_contact_hit_events";
    /// <summary>Overrides event requests for one solid body attachment, including when detached or disabled.
    /// Contacts is sampled when a new contact forms. Hits and sensor detection change on subsequent steps.
    /// Does not disable solid collision response. Call on the main thread outside a physics step.</summary>
    public static bool TrySetShapeEvents(Box3DShapeInstance shape, BoxShapeEvents events) =>
        PhysicsServer3D.Singleton.Call("body_set_shape_events", shape.Body, shape.Generation,
            events.Contacts, events.Hits, events.Sensors).AsBool();

    /// <summary>Restores contact and sensor detection and inherits the current body hit setting.</summary>
    public static bool TryResetShapeEvents(Box3DShapeInstance shape) =>
        PhysicsServer3D.Singleton.Call("body_reset_shape_events", shape.Body, shape.Generation).AsBool();

    /// <summary>Reads the effective settings for a body attachment. Returns false for separation rays,
    /// expired handles, locked spaces or calls outside the main thread.</summary>
    public static bool TryGetShapeEvents(Box3DShapeInstance shape, out BoxShapeEvents events, out bool overridden)
    {
        using var data = PhysicsServer3D.Singleton.Call("body_get_shape_events", shape.Body, shape.Generation).AsGodotDictionary();
        overridden = data.Count != 0 && data["overridden"].AsBool();
        events = data.Count == 0 ? default : new(data["contacts"].AsBool(), data["hits"].AsBool(), data["sensors"].AsBool());
        return data.Count != 0;
    }

    public static bool BodyEnableHitEvents(Rid body, bool enabled) => PhysicsServer3D.Singleton.Call(EnableHitEventsMethod, body, enabled).AsBool();
    public static bool BodyAreHitEventsEnabled(Rid body) => PhysicsServer3D.Singleton.Call(AreHitEventsEnabledMethod, body).AsBool();
    private static readonly StringName GetSensorEvents3DMethod = "space_get_sensor_events";

    /// <summary>Copies area attachment transitions in the last completed step. Read once per
    /// physics tick on the main thread. Reads leave events available until the next step.
    /// An optional body or area RID selects either side, including a freed owner. Entries
    /// precede exits. Locked or invalid spaces return empty. No monitor callback is required.</summary>
    public static Box3DSensorEvent[] SpaceGetSensorEvents(Rid space, Rid bodyOrArea = default)
    {
        using var data = PhysicsServer3D.Singleton.Call(GetSensorEvents3DMethod, space, bodyOrArea).AsGodotArray();
        var result = new Box3DSensorEvent[data.Count];
        for (int i = 0; i < result.Length; ++i)
        {
            using var item = data[i].AsGodotDictionary();
            result[i] = new(item["step"].AsUInt64(), item["began"].AsBool(),
                new(space, item["begin_step"].AsUInt64(),
                    new(item["area"].AsRid(), item["sensor_generation"].AsUInt64()),
                    new(item["visitor"].AsRid(), item["visitor_generation"].AsUInt64()),
                    item["area_instance_id"].AsUInt64(), item["visitor_instance_id"].AsUInt64(),
                    item["visitor_is_area"].AsBool()));
        }
        return result;
    }

    private static readonly StringName GetContactEventsMethod = "space_get_contact_events";
    private static readonly StringName GetTouchingPairsMethod = "space_get_touching_pairs";

    private static Box3DContactPair ReadContactPair(Rid space, Collections.Dictionary data) =>
        new(space, data["contact_id"].AsUInt64(), data["begin_step"].AsUInt64(),
            new(data["body_a"].AsRid(), data["generation_a"].AsUInt64()),
            new(data["body_b"].AsRid(), data["generation_b"].AsUInt64()),
            data["instance_id_a"].AsUInt64(), data["instance_id_b"].AsUInt64(),
            data["material_a"].AsUInt64(), data["material_b"].AsUInt64());

    /// <summary>Copies all solid contact transitions for the last completed space step, with ends
    /// before begins. Poll once per physics tick on the main thread. Reads do not consume events.
    /// A nonempty body RID filters either side and can still match an exit after the body was freed.
    /// Hit events and reported contacts need not be enabled. Invalid or locked spaces return empty.</summary>
    public static Box3DContactEvent[] SpaceGetContactEvents(Rid space, Rid body = default)
    {
        using var data = PhysicsServer3D.Singleton.Call(GetContactEventsMethod, space, body).AsGodotArray();
        var result = new Box3DContactEvent[data.Count];
        for (int i = 0; i < result.Length; ++i)
        {
            using var item = data[i].AsGodotDictionary();
            result[i] = new(item["step"].AsUInt64(), item["began"].AsBool(), ReadContactPair(space, item));
        }
        return result;
    }

    /// <summary>Copies solid shape pairs touching at the last completed step, optionally restricted
    /// to either side of a body RID. There is one pair per contact even for multiple mesh manifolds.
    /// Changes made between steps appear after the next step. Call on the main thread. Invalid or
    /// locked spaces return empty.</summary>
    public static Box3DContactPair[] SpaceGetTouchingPairs(Rid space, Rid body = default)
    {
        using var data = PhysicsServer3D.Singleton.Call(GetTouchingPairsMethod, space, body).AsGodotArray();
        var result = new Box3DContactPair[data.Count];
        for (int i = 0; i < result.Length; ++i)
        {
            using var item = data[i].AsGodotDictionary();
            result[i] = ReadContactPair(space, item);
        }
        return result;
    }

    public static Box3DContactHitEvent[] SpaceGetContactHitEvents(Rid space)
    {
        using var data = PhysicsServer3D.Singleton.Call(GetContactHitEventsMethod, space).AsGodotArray();
        var result = new Box3DContactHitEvent[data.Count];
        for (int i = 0; i < data.Count; ++i)
        {
            using var entry = data[i].AsGodotDictionary();
            result[i] = new(entry);
        }
        return result;
    }
    private static readonly StringName SetHitEventThresholdMethod = "space_set_hit_event_threshold";
    private static readonly StringName GetHitEventThresholdMethod = "space_get_hit_event_threshold";
    public static void SpaceSetHitEventThreshold(Rid space, float value)
    {
        if (!float.IsFinite(value) || value < 0) throw new System.ArgumentOutOfRangeException(nameof(value));
        PhysicsServer3D.Singleton.Call(SetHitEventThresholdMethod, space, value);
    }
    public static float SpaceGetHitEventThreshold(Rid space) => PhysicsServer3D.Singleton.Call(GetHitEventThresholdMethod, space).AsSingle();

    private static readonly StringName GetShapeGenerationMethod = "body_get_shape_generation";
    private static readonly StringName IsShapeGenerationValidMethod = "body_is_shape_generation_valid";
    private static readonly StringName GetShapeInstanceTransformMethod = "body_get_shape_instance_transform";
    private static readonly StringName SetShapeInstanceTransformMethod = "body_set_shape_instance_transform";
    private static readonly StringName SetShapeInstanceDisabledMethod = "body_set_shape_instance_disabled";

    private static readonly StringName ApplyShapeWindMethod = "body_apply_shape_wind";
    private static readonly StringName ApplyShapeBuoyancyMethod = "body_apply_shape_buoyancy";

    /// <summary>Submits wind in world meters per second for one step. Requires a dynamic sphere, capsule or hull in a space that has stepped.</summary>
    public static bool TryApplyWind(Box3DShapeInstance instance, Vector3 wind, float drag, float lift, bool wake = true)
        => PhysicsServer3D.Singleton.Call(ApplyShapeWindMethod, instance.Body, instance.Generation, wind, drag, lift, wake).AsBool();

    /// <summary>Submits buoyancy for one step. Use a unit normal pointing out of the water and a point on the surface in world coordinates.</summary>
    public static bool TryApplyBuoyancy(Box3DShapeInstance instance, Vector3 waterNormal, Vector3 waterPosition, float density,
        Vector3 waterVelocity, float linearDrag, float angularDrag, bool wake = true)
        => PhysicsServer3D.Singleton.Call(ApplyShapeBuoyancyMethod, instance.Body, instance.Generation, waterNormal, waterPosition,
            density, waterVelocity, linearDrag, angularDrag, wake).AsBool();

    public static Box3DShapeInstance BodyGetShapeInstance(Rid body, int shapeIndex)
    {
        System.ArgumentOutOfRangeException.ThrowIfNegative(shapeIndex);
        ulong generation = PhysicsServer3D.Singleton.Call(GetShapeGenerationMethod, body, shapeIndex).AsUInt64();
        if (generation == 0) throw new System.InvalidOperationException("The body or shape attachment no longer exists.");
        return new(body, generation);
    }

    public static bool IsShapeInstanceValid(Box3DShapeInstance instance) => PhysicsServer3D.Singleton.Call(IsShapeGenerationValidMethod, instance.Body, instance.Generation).AsBool();

    private static readonly StringName ObjectShapeGenerationMethod = "object_get_shape_generation";
    private static readonly StringName ShapeAabbMethod = "object_get_shape_aabb";
    private static readonly StringName ShapePointMethod = "object_query_shape_point";
    private static readonly StringName ShapeRayMethod = "object_cast_shape_ray";
    private static readonly StringName ShapeOverlapsMethod = "area_get_shape_overlaps";

    /// <summary>Resolves an attachment on a body or area, including disabled or detached attachments.
    /// All direct shape queries run on the main thread and require an unlocked space.</summary>
    public static bool TryGetShapeReference(Rid bodyOrArea, int shapeIndex, out Box3DShapeReference shape)
    {
        ulong generation = PhysicsServer3D.Singleton.Call(ObjectShapeGenerationMethod, bodyOrArea, shapeIndex).AsUInt64();
        shape = generation == 0 ? default : new(bodyOrArea, generation);
        return generation != 0;
    }

    /// <summary>Overrides the 64-bit category, mask and signed group of one body or area attachment.
    /// Areas scan with their own masks. Solid contacts accept either mask. Survives owner filter changes, rebuilds and space changes.
    /// Call on the main thread outside a step. Sensor overlap changes appear after the next step.</summary>
    public static bool TrySetShapeCollisionFilter(Box3DShapeReference shape, BoxCollisionFilter filter) =>
        PhysicsServer3D.Singleton.Call("object_set_shape_collision_filter", shape.Owner, shape.Generation,
            filter.CategoryBits, filter.MaskBits, filter.GroupIndex).AsBool();

    /// <summary>Restores inheritance from the owner's current filter. Returns false for an unavailable attachment.</summary>
    public static bool TryResetShapeCollisionFilter(Box3DShapeReference shape) =>
        PhysicsServer3D.Singleton.Call("object_reset_shape_collision_filter", shape.Owner, shape.Generation).AsBool();

    /// <summary>Gets the effective filter, including for a detached or disabled attachment.
    /// Overridden is true only if the attachment has its own filter.</summary>
    public static bool TryGetShapeCollisionFilter(Box3DShapeReference shape, out BoxCollisionFilter filter, out bool overridden)
    {
        using var data = PhysicsServer3D.Singleton.Call("object_get_shape_collision_filter",
            shape.Owner, shape.Generation).AsGodotDictionary();
        overridden = data.Count != 0 && data["overridden"].AsBool();
        filter = data.Count == 0 ? default : new(data["category"].AsUInt64(), data["mask"].AsUInt64(), data["group"].AsInt32());
        return data.Count != 0;
    }

    /// <summary>Gets native world bounds, including Box3D padding. Returns false for infinite boundaries
    /// or if the attachment has no live shape.</summary>
    public static bool TryGetShapeAabb(Box3DShapeReference shape, out Aabb bounds)
    {
        var data = PhysicsServer3D.Singleton.Call(ShapeAabbMethod, shape.Owner, shape.Generation);
        bounds = data.VariantType == Variant.Type.Aabb ? data.AsAabb() : default;
        return data.VariantType == Variant.Type.Aabb;
    }

    /// <summary>Finds the nearest point on a live shape or inside its solid volume. Uses the Box3D
    /// overlap tolerance at solid boundaries. Mesh queries search triangles on both sides.</summary>
    public static bool TryQueryShapePoint(Box3DShapeReference shape, Vector3 point, out Box3DShapePoint result)
    {
        using var data = PhysicsServer3D.Singleton.Call(ShapePointMethod, shape.Owner, shape.Generation, point).AsGodotDictionary();
        result = data.Count == 0 ? default : new(data["inside"].AsBool(), data["closest_point"].AsVector3(), data["distance"].AsSingle());
        return data.Count != 0;
    }

    /// <summary>Tests a world-space segment against exactly one attachment regardless of layer masks.
    /// Native initial overlaps can return fraction zero with a zero normal. Misses, zero-length segments
    /// and unavailable shapes return false.</summary>
    public static bool TryCastShapeRay(Box3DShapeReference shape, Vector3 from, Vector3 to, out Box3DShapeRayHit hit)
    {
        using var data = PhysicsServer3D.Singleton.Call(ShapeRayMethod, shape.Owner, shape.Generation, from, to).AsGodotDictionary();
        hit = data.Count == 0 ? default : new(data["position"].AsVector3(), data["normal"].AsVector3(), data["fraction"].AsSingle(),
            data["iterations"].AsInt32(), data["triangle_index"].AsInt32(), data["child_index"].AsInt32(), data["material_index"].AsInt32())
            { MaterialId = data["material_id"].AsUInt64() };
        return data.Count != 0;
    }

    /// <summary>Requests 1 to 65536 visitor attachments for one area sensor from the last completed
    /// step, including concave visitors. Results omit destroyed attachments and unmonitorable areas.
    /// Returns an empty array for invalid sensors, invalid limits or no overlaps.</summary>
    public static Box3DSensorOverlap[] AreaGetShapeOverlaps(Box3DShapeReference sensor, int maxResults = 32)
    {
        using var data = PhysicsServer3D.Singleton.Call(ShapeOverlapsMethod, sensor.Owner, sensor.Generation, maxResults).AsGodotArray();
        var hits = new Box3DSensorOverlap[data.Count];
        for (int i = 0; i < hits.Length; ++i)
        {
            using var item = data[i].AsGodotDictionary();
            hits[i] = new(new(item["rid"].AsRid(), item["generation"].AsUInt64()), item["collider_id"].AsUInt64(),
                item["shape"].AsInt32(), item["is_area"].AsBool());
        }
        return hits;
    }

    private static readonly StringName GetContactManifoldsMethod = "body_get_contact_manifolds";

    /// <summary>Copies touching solid contact manifolds, including speculative points, independently
    /// of hit events, reported-contact limits and depth filtering. Call on the main thread. Request
    /// 1 to 4096 manifolds, each with up to four points. Returns empty for invalid input, detached
    /// bodies or locked spaces. Returned data remains readable after the next step.</summary>
    public static Box3DContactManifold[] BodyGetContactManifolds(Rid body, int maxResults = 64) =>
        GetContactManifolds(body, 0, maxResults);

    /// <summary>Like BodyGetContactManifolds, restricted to a single attachment before applying
    /// the result limit. Disabled and removed attachments return an empty array.</summary>
    public static Box3DContactManifold[] ShapeGetContactManifolds(Box3DShapeInstance instance, int maxResults = 64) =>
        instance.Generation == 0 ? [] : GetContactManifolds(instance.Body, instance.Generation, maxResults);

    private static Box3DContactManifold[] GetContactManifolds(Rid body, ulong generation, int limit)
    {
        using var data = PhysicsServer3D.Singleton.Call(GetContactManifoldsMethod, body, generation, limit).AsGodotArray();
        var result = new Box3DContactManifold[data.Count];
        for (int i = 0; i < result.Length; ++i)
        {
            using var entry = data[i].AsGodotDictionary();
            using var samples = entry["points"].AsGodotArray();
            var points = new Box3DManifoldPoint[samples.Count];
            for (int j = 0; j < points.Length; ++j)
            {
                using var point = samples[j].AsGodotDictionary();
                points[j] = new(point["id"].AsUInt32(), point["persisted"].AsBool(), point["anchor_a"].AsVector3(),
                    point["anchor_b"].AsVector3(), point["separation"].AsSingle(), point["normal_impulse"].AsSingle(),
                    point["total_normal_impulse"].AsSingle(), point["normal_velocity"].AsSingle(), point["triangle_index"].AsInt32(),
                    (Box3DTriangleFeature)point["triangle_feature"].AsInt32(), (Box3DMeshContactFlags)point["mesh_flags"].AsInt32())
                    { MaterialIdA = point["material_a"].AsUInt64(), MaterialIdB = point["material_b"].AsUInt64() };
            }
            result[i] = new(entry["space"].AsRid(), entry["contact_id"].AsUInt64(), entry["manifold_index"].AsInt32(),
                new(entry["body_a"].AsRid(), entry["generation_a"].AsUInt64()),
                new(entry["body_b"].AsRid(), entry["generation_b"].AsUInt64()),
                entry["material_a"].AsUInt64(), entry["material_b"].AsUInt64(), entry["normal"].AsVector3(),
                entry["friction_impulse"].AsVector3(), entry["rolling_impulse"].AsVector3(), entry["twist_impulse"].AsSingle(), points);
        }
        return result;
    }

    private static readonly StringName SetCollisionTuningMethod = "body_set_collision_tuning";
    private static readonly StringName GetCollisionTuningMethod = "body_get_collision_tuning";
    private static readonly StringName GetMotionBoundsMethod = "body_get_motion_bounds";

    /// <summary>Sets all three collision options together on the main thread, including before
    /// attachment to a space. Settings survive space changes. Leaves the body's bullet flag and
    /// existing contact manifolds intact. Invalid values or a locked space return false.</summary>
    public static bool BodyTrySetCollisionTuning(Rid body, Box3DCollisionTuning tuning) =>
        PhysicsServer3D.Singleton.Call(SetCollisionTuningMethod, body, tuning.SafetyFactor,
            tuning.AllowFastRotation, tuning.EnableContactRecycling).AsBool();

    /// <summary>Reads native or stored settings on the main thread. Returns false for invalid
    /// bodies and locked spaces. Use a with-expression on Tuning to change individual options.</summary>
    public static bool BodyTryGetCollisionTuning(Rid body, out Box3DCollisionState state)
    {
        using var data = PhysicsServer3D.Singleton.Call(GetCollisionTuningMethod, body).AsGodotDictionary();
        state = data.Count == 0 ? default : new(new(data["safety_factor"].AsSingle(), data["allow_fast_rotation"].AsBool(),
            data["enable_contact_recycling"].AsBool()), data["bullet"].AsBool(), data["live"].AsBool());
        return data.Count != 0;
    }

    private static readonly StringName GetMotionStateMethod = "body_get_motion_state";
    private static readonly StringName SetTargetTransformMethod = "body_set_target_transform";
    private static readonly StringName GetPointVelocityMethod = "body_get_point_velocity";
    private static readonly StringName ClearForcesMethod = "body_clear_forces";

    /// <summary>Enables or disables a body without detaching it from its space. Disabled bodies
    /// do not move, collide or participate in space queries. Their attachments and joints survive.
    /// Disabling discards motion, pending targets and queued one-step forces. Enabling restores constant forces
    /// and wakes nonstatic bodies at their current pose. The setting persists across space changes.
    /// Call on the main thread outside a step.</summary>
    public static bool BodyTrySetSimulationEnabled(Rid body, bool enabled) =>
        PhysicsServer3D.Singleton.Call("body_set_simulation_enabled", body, enabled).AsBool();

    /// <summary>Reads the live Box3D enabled flag or a detached body's stored setting. Defaults to true.
    /// Returns false for invalid handles, locked spaces and calls outside the main thread.</summary>
    public static bool BodyTryGetSimulationEnabled(Rid body, out bool enabled)
    {
        using var value = PhysicsServer3D.Singleton.Call("body_get_simulation_enabled", body);
        enabled = value.VariantType == Variant.Type.Bool && value.AsBool();
        return value.VariantType == Variant.Type.Bool;
    }

    /// <summary>Reads the live solver pose, velocities and effective body parameters. Call on
    /// the main thread outside a physics step. Detached or unavailable bodies return false.</summary>
    public static bool BodyTryGetMotionState(Rid body, out Box3DMotionState state)
    {
        using var data = PhysicsServer3D.Singleton.Call(GetMotionStateMethod, body).AsGodotDictionary();
        state = data.Count == 0 ? default : new(data["transform"].AsTransform3D(),
            data["linear_velocity"].AsVector3(), data["angular_velocity"].AsVector3(),
            data["local_center"].AsVector3(), data["world_center"].AsVector3(),
            data["mass"].AsSingle(), data["inertia"].AsBasis(), data["linear_damping"].AsSingle(),
            data["angular_damping"].AsSingle(), data["gravity_scale"].AsSingle(),
            data["fixed_rotation"].AsBool(), data["sleep_enabled"].AsBool(), data["awake"].AsBool());
        return data.Count != 0;
    }

    /// <summary>Sets velocities to approach a rigid world pose over the next step in seconds.
    /// A successful command replaces a queued kinematic animation target. Velocities persist
    /// after the step. Fixed rotation ignores the target orientation. Angular velocity approximates the shortest arc.
    /// Contacts, damping and speed limits
    /// may prevent exact arrival. Returns false if the body remains asleep, is static or unavailable,
    /// or input is invalid. Call on the main thread outside a physics step.</summary>
    public static bool BodyTrySetTargetTransform(Rid body, Transform3D target, float timeStep, bool wake = true) =>
        PhysicsServer3D.Singleton.Call(SetTargetTransformMethod, body, target, timeStep, wake).AsBool();

    private static bool TryPointVelocity(Rid body, Vector3 point, bool local, out Vector3 velocity)
    {
        using var data = PhysicsServer3D.Singleton.Call(GetPointVelocityMethod, body, point, local);
        bool valid = data.VariantType == Variant.Type.Vector3;
        velocity = valid ? data.AsVector3() : default;
        return valid;
    }

    /// <summary>Returns the world velocity in meters per second at a point expressed in the
    /// body's rotating local frame in meters. Call on the main thread outside a physics step.</summary>
    public static bool BodyTryGetLocalPointVelocity(Rid body, Vector3 localPoint, out Vector3 velocity) =>
        TryPointVelocity(body, localPoint, true, out velocity);

    /// <summary>Returns the world velocity in meters per second at a world position in meters,
    /// including rotation. Call on the main thread outside a physics step.</summary>
    public static bool BodyTryGetWorldPointVelocity(Rid body, Vector3 worldPoint, out Vector3 velocity) =>
        TryPointVelocity(body, worldPoint, false, out velocity);

    /// <summary>Clears one-step forces and torques queued through PhysicsServer3D on a live dynamic body.
    /// Persistent forces, impulses and native wind and buoyancy are unaffected. Main thread only.</summary>
    public static bool BodyClearForces(Rid body) =>
        PhysicsServer3D.Singleton.Call(ClearForcesMethod, body).AsBool();

    /// <summary>Gets live motion extents for a finite dynamic or kinematic body on the main thread.
    /// Returns false for static, detached, empty or unbounded bodies and locked spaces.</summary>
    public static bool BodyTryGetMotionBounds(Rid body, out Box3DMotionBounds bounds)
    {
        using var data = PhysicsServer3D.Singleton.Call(GetMotionBoundsMethod, body).AsGodotDictionary();
        bounds = data.Count == 0 ? default : new(data["bounds"].AsAabb(), data["world_center"].AsVector3(),
            data["min_extent"].AsSingle(), data["max_extent"].AsVector3(), data["max_extent_origin"].AsVector3());
        return data.Count != 0;
    }

    /// <summary>Overrides friction and restitution for contacts between two material IDs in this space.
    /// IDs may match and zero is a valid ID. Coefficients must be finite and nonnegative.
    /// Applies on the next active contact update without waking bodies or changing their surfaces.
    /// Call on the main thread outside a step.</summary>
    public static bool SpaceTrySetMaterialPair(Rid space, ulong materialA, ulong materialB, Box3DMaterialPair pair) =>
        PhysicsServer3D.Singleton.Call("space_set_material_pair", space, materialA, materialB,
            pair.Friction, pair.Restitution).AsBool();

    /// <summary>Reads an explicit override in either ID order. Returns false for missing pairs or unavailable spaces.</summary>
    public static bool SpaceTryGetMaterialPair(Rid space, ulong materialA, ulong materialB, out Box3DMaterialPair pair)
    {
        using var value = PhysicsServer3D.Singleton.Call("space_get_material_pair", space, materialA, materialB);
        pair = default;
        if (value.VariantType != Variant.Type.Vector2) return false;
        var coefficients = value.AsVector2();
        pair = new(coefficients.X, coefficients.Y);
        return true;
    }

    /// <summary>Removes the override, restoring the default mixing rules. Returns true only if a pair was removed.</summary>
    public static bool SpaceClearMaterialPair(Rid space, ulong materialA, ulong materialB) =>
        PhysicsServer3D.Singleton.Call("space_clear_material_pair", space, materialA, materialB).AsBool();

    /// <summary>Reads a sphere, capsule, box, cylinder or convex polygon attachment on the main thread.
    /// Disabled or detached attachments report stored density with Live false and zero mass data.
    /// Returns false for expired handles, unsupported shapes or locked spaces.</summary>
    public static bool TryGetShapeMassData(Box3DShapeInstance instance, out Box3DShapeMassData data)
    {
        using var values = PhysicsServer3D.Singleton.Call("body_get_shape_mass_data", instance.Body,
            instance.Generation).AsGodotDictionary();
        data = values.Count == 0 ? default : new(values["density"].AsSingle(), values["mass"].AsSingle(),
            values["center"].AsVector3(), values["inertia"].AsBasis(), values["live"].AsBool());
        return values.Count != 0;
    }

    /// <summary>Sets one attachment's density in kg/m³, from 1e-9 to 1e9, or zero to omit its mass.
    /// The default is 1. This updates automatic center and inertia while keeping explicit body mass
    /// and custom overrides. Survives rebuilds and space changes. Call on the main thread.</summary>
    public static bool TrySetShapeDensity(Box3DShapeInstance instance, float density) =>
        PhysicsServer3D.Singleton.Call("body_set_shape_density", instance.Body, instance.Generation, density).AsBool();

    private static readonly StringName GetShapeSurfaceMethod = "body_get_shape_surface_material";
    private static readonly StringName SetShapeSurfaceMethod = "body_set_shape_surface_material";
    private static readonly StringName ClearShapeSurfaceMethod = "body_clear_shape_surface_material";

    /// <summary>Assigns one byte per source triangle on a concave polygon or heightmap attachment.
    /// For heightmaps, use two bytes per grid cell in row-major order, including holes. The first triangle
    /// touches the minimum X/Z corner. Backfaces share the front slot. Empty input clears the map.
    /// Changing the map rebuilds this attachment. Slot zero is the base surface. Slots through the highest
    /// mapped value inherit it until overridden. Shrinking the range discards overrides beyond it.</summary>
    public static bool TrySetMeshMaterialSlots(Box3DShapeInstance instance, byte[] slots) =>
        slots != null && PhysicsServer3D.Singleton.Call("body_set_mesh_material_slots", instance.Body, instance.Generation, slots).AsBool();

    /// <summary>Reads the source-order slot map. An empty map means all faces use the base surface.
    /// Native ray triangle indices can differ from source order. Read MaterialIndex on a shape ray hit.</summary>
    public static bool TryGetMeshMaterialSlots(Box3DShapeInstance instance, out byte[] slots)
    {
        var value = PhysicsServer3D.Singleton.Call("body_get_mesh_material_slots", instance.Body, instance.Generation);
        slots = value.VariantType == Variant.Type.PackedByteArray ? value.AsByteArray() : null;
        return slots != null;
    }

    /// <summary>Changes a nonzero mesh slot without rebuilding geometry. Wakes touching bodies.</summary>
    public static bool TrySetMeshMaterial(Box3DShapeInstance instance, int slot, Box3DSurfaceMaterial material) =>
        slot > 0 && PhysicsServer3D.Singleton.Call(SetShapeSurfaceMethod, instance.Body, instance.Generation, material.Friction,
            material.Restitution, material.RollingResistance, material.TangentVelocity, material.UserMaterialId, material.CustomColor, slot).AsBool();

    /// <summary>Restores inheritance from the attachment's base for a nonzero slot.</summary>
    public static bool TryClearMeshMaterial(Box3DShapeInstance instance, int slot) =>
        slot > 0 && PhysicsServer3D.Singleton.Call(ClearShapeSurfaceMethod, instance.Body, instance.Generation, slot).AsBool();

    /// <summary>Reads an effective nonzero slot. Overridden indicates an explicit material on that slot.</summary>
    public static bool TryGetMeshMaterial(Box3DShapeInstance instance, int slot, out Box3DSurfaceState state)
    {
        if (slot <= 0) { state = default; return false; }
        using var data = PhysicsServer3D.Singleton.Call(GetShapeSurfaceMethod, instance.Body, instance.Generation, slot).AsGodotDictionary();
        return ReadSurfaceState(data, out state);
    }

    /// <summary>Reads the effective surface on the main thread. Returns false for expired attachments,
    /// separation rays or a locked space. Use the returned Material with a with-expression for partial changes.</summary>
    public static bool TryGetShapeSurfaceMaterial(Box3DShapeInstance instance, out Box3DSurfaceState state)
    {
        using var data = PhysicsServer3D.Singleton.Call(GetShapeSurfaceMethod, instance.Body, instance.Generation).AsGodotDictionary();
        return ReadSurfaceState(data, out state);
    }

    private static bool ReadSurfaceState(Collections.Dictionary data, out Box3DSurfaceState state)
    {
        state = data.Count == 0 ? default : new(new(data["friction"].AsSingle(), data["restitution"].AsSingle(),
            data["rolling_resistance"].AsSingle(), data["tangent_velocity"].AsVector3(), data["user_material_id"].AsUInt64(),
            data["custom_color"].AsUInt32()), data["overridden"].AsBool(), data["live"].AsBool());
        return data.Count != 0;
    }

    /// <summary>Overrides the base surface and inherited mesh slots on the main thread. Wakes touching bodies.
    /// The override survives shape rebuilds, disabling, index shifts and space changes. It leaves other uses
    /// of the same shape resource untouched. Returns false for invalid input without altering the surface.</summary>
    public static bool TrySetShapeSurfaceMaterial(Box3DShapeInstance instance, Box3DSurfaceMaterial material) =>
        PhysicsServer3D.Singleton.Call(SetShapeSurfaceMethod, instance.Body, instance.Generation, material.Friction,
            material.Restitution, material.RollingResistance, material.TangentVelocity, material.UserMaterialId, material.CustomColor).AsBool();

    /// <summary>Restores the body's current friction and bounce magnitudes and Box3D defaults for other
    /// fields, including zero conveyor velocity. Future body parameter changes apply to this attachment.</summary>
    public static bool TryClearShapeSurfaceMaterial(Box3DShapeInstance instance) =>
        PhysicsServer3D.Singleton.Call(ClearShapeSurfaceMethod, instance.Body, instance.Generation).AsBool();

    public static bool TryGetShapeTransform(Box3DShapeInstance instance, out Transform3D transform)
    {
        var result = PhysicsServer3D.Singleton.Call(GetShapeInstanceTransformMethod, instance.Body, instance.Generation);
        transform = result.VariantType == Variant.Type.Nil ? default : result.AsTransform3D();
        return result.VariantType != Variant.Type.Nil;
    }

    public static bool TrySetShapeTransform(Box3DShapeInstance instance, Transform3D transform) => PhysicsServer3D.Singleton.Call(SetShapeInstanceTransformMethod, instance.Body, instance.Generation, transform).AsBool();

    public static bool TrySetShapeDisabled(Box3DShapeInstance instance, bool disabled) => PhysicsServer3D.Singleton.Call(SetShapeInstanceDisabledMethod, instance.Body, instance.Generation, disabled).AsBool();

    private static readonly StringName SetDebugContactsMethod = "space_set_debug_contacts";
    private static readonly StringName GetDebugContactsMethod = "space_get_debug_contacts";
    private static readonly StringName ExplodeMethod = "space_explode";
    private static readonly StringName EventsMethod = "space_get_body_motion_events";
    private static readonly StringName SetDataMethod = "body_set_user_data";
    private static readonly StringName GetDataMethod = "body_get_user_data";

    public static void SpaceSetDebugContacts(Rid space, int maxContacts)
    {
        if (maxContacts < 0 || maxContacts > 65536) throw new System.ArgumentOutOfRangeException(nameof(maxContacts));
        PhysicsServer3D.Singleton.Call(SetDebugContactsMethod, space, maxContacts);
    }

    public static Vector3[] SpaceGetDebugContacts(Rid space)
    {
        return PhysicsServer3D.Singleton.Call(GetDebugContactsMethod, space).AsVector3Array();
    }

    public static void SpaceExplode(Rid space, Vector3 position, float radius, float falloff, float impulsePerArea, uint collisionMask = uint.MaxValue)
    {
        PhysicsServer3D.Singleton.Call(ExplodeMethod, space, position, radius, falloff, impulsePerArea, collisionMask);
    }

    public static void BodySetUserData(Rid body, Variant data)
    {
        PhysicsServer3D.Singleton.Call(SetDataMethod, body, data);
    }

    public static Variant BodyGetUserData(Rid body)
    {
        return PhysicsServer3D.Singleton.Call(GetDataMethod, body);
    }

    public static Box3DBodyMoveEvent[] SpaceGetBodyMoveEvents(Rid space)
    {
        using var raw = PhysicsServer3D.Singleton.Call(EventsMethod, space).AsGodotArray();
        var result = new Box3DBodyMoveEvent[raw.Count];
        for (int i = 0; i < result.Length; ++i)
        {
            using var entry = raw[i].AsGodotDictionary();
            result[i] = new Box3DBodyMoveEvent(entry["body"].AsRid(), entry["transform"].AsTransform3D(), entry["fell_asleep"].AsBool());
        }
        return result;
    }
}
