namespace Godot;

public enum BoxWorldExecutionMode { Native = 0, ManagedSerial = 1 }

public readonly struct BoxCollisionFilter
{
    public ulong CategoryBits { get; }
    public ulong MaskBits { get; }
    public int GroupIndex { get; }
    public BoxCollisionFilter(ulong categoryBits, ulong maskBits, int groupIndex = 0)
    { CategoryBits = categoryBits; MaskBits = maskBits; GroupIndex = groupIndex; }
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
    internal Box2DQueryHit(Collections.Dictionary data, bool ray)
    {
        Collider = data["rid"].AsRid(); ColliderId = data["collider_id"].AsUInt64();
        ShapeIndex = data["shape"].AsInt32(); ShapeGeneration = data["generation"].AsUInt64();
        IsArea = data["is_area"].AsBool();
        Position = ray ? data["position"].AsVector2() : default;
        Normal = ray ? data["normal"].AsVector2() : default;
        Fraction = ray ? data["fraction"].AsSingle() : 0;
    }
}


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
    internal Box3DQueryHit(Collections.Dictionary data, bool ray)
    {
        Collider = data["rid"].AsRid(); ColliderId = data["collider_id"].AsUInt64();
        ShapeIndex = data["shape"].AsInt32(); ShapeGeneration = data["generation"].AsUInt64();
        IsArea = data["is_area"].AsBool();
        Position = ray ? data["position"].AsVector3() : default;
        Normal = ray ? data["normal"].AsVector3() : default;
        Fraction = ray ? data["fraction"].AsSingle() : 0;
    }
}


public readonly struct Box2DContactHitEvent
{
    public Box2DShapeInstance ShapeA { get; }
    public Box2DShapeInstance ShapeB { get; }
    public Vector2 Point { get; }
    public Vector2 Normal { get; }
    public float ApproachSpeed { get; }
    public int MaterialA { get; }
    public int MaterialB { get; }
    internal Box2DContactHitEvent(Collections.Dictionary data)
    {
        ShapeA = new(data["body_a"].AsRid(), data["generation_a"].AsUInt64());
        ShapeB = new(data["body_b"].AsRid(), data["generation_b"].AsUInt64());
        Point = data["point"].AsVector2(); Normal = data["normal"].AsVector2();
        ApproachSpeed = data["approach_speed"].AsSingle();
        MaterialA = data["material_a"].AsInt32(); MaterialB = data["material_b"].AsInt32();
    }
}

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
    public int ByteCount { get; }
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
        ByteCount = data["byteCount"].AsInt32();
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

// Managed native capabilities use engine-owned RIDs and copied values. Native
// userData pointers remain private to the adapters; user metadata is a Variant.
public static class Box2D
{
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

    private static readonly StringName EnableHitEventsMethod = "body_enable_hit_events";
    private static readonly StringName AreHitEventsEnabledMethod = "body_are_hit_events_enabled";
    private static readonly StringName GetContactHitEventsMethod = "space_get_contact_hit_events";
    public static bool BodyEnableHitEvents(Rid body, bool enabled) => PhysicsServer2D.Singleton.Call(EnableHitEventsMethod, body, enabled).AsBool();
    public static bool BodyAreHitEventsEnabled(Rid body) => PhysicsServer2D.Singleton.Call(AreHitEventsEnabledMethod, body).AsBool();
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

    public static Box2DShapeInstance BodyGetShapeInstance(Rid body, int shapeIndex)
    {
        System.ArgumentOutOfRangeException.ThrowIfNegative(shapeIndex);
        ulong generation = PhysicsServer2D.Singleton.Call(GetShapeGenerationMethod, body, shapeIndex).AsUInt64();
        if (generation == 0) throw new System.InvalidOperationException("The body or shape attachment no longer exists.");
        return new(body, generation);
    }

    public static bool IsShapeInstanceValid(Box2DShapeInstance instance) => PhysicsServer2D.Singleton.Call(IsShapeGenerationValidMethod, instance.Body, instance.Generation).AsBool();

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
    public static Box2DWorldProfile SpaceGetProfile(Rid space)
    {
        using var data = PhysicsServer2D.Singleton.Call(GetProfileMethod, space).AsGodotDictionary();
        return new(data);
    }

    private static readonly StringName GetCountersMethod = "space_get_counters";
    public static Box2DWorldCounters SpaceGetCounters(Rid space)
    {
        using var data = PhysicsServer2D.Singleton.Call(GetCountersMethod, space).AsGodotDictionary();
        return new(data);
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

    public static Box3DQueryHit[] SpaceOverlapShape(Rid space, Shape3D shape, Transform3D transform, ulong collisionMask = ulong.MaxValue, float margin = 0, bool collideWithBodies = true, bool collideWithAreas = false, Collections.Array<Rid> exclude = null, int maxResults = 32)
    {
        ValidateShapeQuery(shape, transform, Vector3.Zero, margin);
        if (maxResults < 0 || maxResults > 65536) throw new System.ArgumentOutOfRangeException(nameof(maxResults));
        using var parameters = new PhysicsShapeQueryParameters3D { Shape = shape, Transform = transform, Margin = margin, CollideWithBodies = collideWithBodies, CollideWithAreas = collideWithAreas, Exclude = exclude ?? new() };
        using var data = PhysicsServer3D.Singleton.Call(OverlapShape64Method, space, parameters, collisionMask, maxResults).AsGodotArray();
        var hits = new Box3DQueryHit[data.Count];
        for (int i = 0; i < hits.Length; ++i) { using var entry = data[i].AsGodotDictionary(); hits[i] = new(entry, false); }
        return hits;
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

    public static Box3DQueryHit[] SpaceIntersectPoint(Rid space, Vector3 position, ulong collisionMask = ulong.MaxValue, bool collideWithBodies = true, bool collideWithAreas = false, Collections.Array<Rid> exclude = null, int maxResults = 32)
    {
        if (!position.IsFinite()) throw new System.ArgumentOutOfRangeException(nameof(position));
        if (maxResults < 0 || maxResults > 65536) throw new System.ArgumentOutOfRangeException(nameof(maxResults));
        using var empty = new Collections.Array();
        using var data = PhysicsServer3D.Singleton.Call(IntersectPoint64Method, space, position, collisionMask, collideWithBodies, collideWithAreas, exclude == null ? Variant.From(empty) : Variant.From(exclude), maxResults).AsGodotArray();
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


    private static readonly StringName EnableHitEventsMethod = "body_enable_hit_events";
    private static readonly StringName AreHitEventsEnabledMethod = "body_are_hit_events_enabled";
    private static readonly StringName GetContactHitEventsMethod = "space_get_contact_hit_events";
    public static bool BodyEnableHitEvents(Rid body, bool enabled) => PhysicsServer3D.Singleton.Call(EnableHitEventsMethod, body, enabled).AsBool();
    public static bool BodyAreHitEventsEnabled(Rid body) => PhysicsServer3D.Singleton.Call(AreHitEventsEnabledMethod, body).AsBool();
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

    public static Box3DShapeInstance BodyGetShapeInstance(Rid body, int shapeIndex)
    {
        System.ArgumentOutOfRangeException.ThrowIfNegative(shapeIndex);
        ulong generation = PhysicsServer3D.Singleton.Call(GetShapeGenerationMethod, body, shapeIndex).AsUInt64();
        if (generation == 0) throw new System.InvalidOperationException("The body or shape attachment no longer exists.");
        return new(body, generation);
    }

    public static bool IsShapeInstanceValid(Box3DShapeInstance instance) => PhysicsServer3D.Singleton.Call(IsShapeGenerationValidMethod, instance.Body, instance.Generation).AsBool();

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
