// Public API adapted from Facepunch s&box (MIT), Scene/Components/Navigation/NavMeshAgent.cs.
// Uses Iron's navigation map and reciprocal avoidance solver. Dimensions and speeds are SI.
#nullable enable
using Godot;
using System;
using Nav = Godot.NavigationServer3D;

namespace Iron.Gameplay;

/// <summary>Follow a navigation map or explicit path. Positions and path corners are world-space metres.</summary>
public sealed partial class NavMeshAgent : Component
{
    [Export] public float Height { get; set; } = 64 * 0.0254f;
    [Export] public float Radius { get; set; } = 16 * 0.0254f;
    [Export] public float MaxSpeed { get; set; } = 120 * 0.0254f;
    [Export] public float Acceleration { get; set; } = 120 * 0.0254f;
    [Export] public float Separation { get; set; } = 0.25f;
    [Export] public bool UpdatePosition { get; set; } = true;
    [Export] public bool UpdateRotation { get; set; }
    [Export(PropertyHint.Layers3DNavigation)] public uint NavigationLayers { get; set; } = 1;

    public Vector3 AgentPosition { get; private set; }
    public Vector3? TargetPosition { get; private set; }
    public Vector3 WishVelocity { get; private set; }
    public bool IsNavigating => _index < _path.Length;
    /// <summary>True until a route is available or Stop cancels the request.
    /// Empty maps and unmatched navigation layers wait for a map or layer change.</summary>
    public bool IsPathPending => _pending || (!_manual && TargetPosition.HasValue && _path.Length == 0);

    private Vector3[] _path = Array.Empty<Vector3>();
    private int _index;
    private bool _pending, _manual;
    private Vector3 _velocity;
    private Vector3? _safe;
    private Rid _map, _agent;
    private ulong _iteration;
    private uint _layers;

    /// <summary>Assign velocity to drive directly until the next Stop, MoveTo or SetPath.</summary>
    public Vector3 Velocity
    {
        get => _velocity;
        set
        {
            Validate(value);
            Stop();
            _velocity = WishVelocity = value;
        }
    }

    private static void Validate(Vector3 v)
    {
        if (!v.IsFinite()) throw new ArgumentException("Expected a finite navigation vector");
    }

    public void SetAgentPosition(Vector3 position)
    {
        Validate(position);
        AgentPosition = position;
        _safe = null;
        if (TargetPosition.HasValue && !_manual) _pending = true;
        if (Active && UpdatePosition && GameObject is Node3D node) node.GlobalPosition = position;
    }

    public void MoveTo(Vector3 targetPosition)
    {
        Validate(targetPosition);
        if (!_manual && TargetPosition == targetPosition) return;
        _manual = false;
        _pending = true;
        TargetPosition = targetPosition;
        _safe = null;
        _path = Array.Empty<Vector3>();
        _index = 0;
    }

    public void Stop()
    {
        TargetPosition = null;
        _pending = _manual = false;
        _path = Array.Empty<Vector3>();
        _index = 0;
        _velocity = WishVelocity = Vector3.Zero;
        _safe = null;
        if (_agent.IsValid) Nav.AgentSetVelocity(_agent, Vector3.Zero);
    }

    public void SetPath(Vector3[] path)
    {
        ArgumentNullException.ThrowIfNull(path);
        foreach (var point in path) Validate(point);
        Stop();
        if (path.Length == 0) return;
        _path = (Vector3[])path.Clone();
        _manual = true;
        TargetPosition = path[^1];
    }

    public new Vector3[] GetPath() => _path[_index..];

    public Vector3 GetLookAhead(float distance)
    {
        if (!float.IsFinite(distance)) throw new ArgumentOutOfRangeException(nameof(distance));
        var at = AgentPosition;
        for (int i = _index; i < _path.Length && distance > 0; ++i)
        {
            float length = at.DistanceTo(_path[i]);
            if (distance < length) return at.MoveToward(_path[i], distance);
            distance -= length;
            at = _path[i];
        }
        return at;
    }

    protected override void OnEnabled()
    {
        if (GameObject is Node3D node) AgentPosition = node.GlobalPosition;
    }

    protected override void OnDisabled()
    {
        Stop();
        ReleaseAgent();
        _map = default;
    }

    private void ReleaseAgent()
    {
        if (!_agent.IsValid) return;
        Nav.AgentSetAvoidanceCallback(_agent, default);
        Nav.FreeRid(_agent);
        _agent = default;
        _safe = null;
    }

    private void VelocityComputed(Vector3 safe)
    {
        if (Active && _agent.IsValid && safe.IsFinite()) _safe = safe;
    }

    private Vector3 Steer(Vector3 desired, float speed)
    {
        if (!_map.IsValid || !(Separation > 0) || !(Radius > 0) || !(Height > 0) || speed <= 0)
        {
            ReleaseAgent();
            return desired;
        }
        if (!_agent.IsValid)
        {
            _agent = Nav.AgentCreate();
            Nav.AgentSetMap(_agent, _map);
            Nav.AgentSetAvoidanceCallback(_agent, Callable.From<Vector3>(VelocityComputed));
            Nav.AgentSetAvoidanceEnabled(_agent, true);
        }
        Nav.AgentSetPosition(_agent, AgentPosition);
        Nav.AgentSetRadius(_agent, Radius);
        Nav.AgentSetHeight(_agent, Height);
        Nav.AgentSetMaxSpeed(_agent, speed);
        Nav.AgentSetNeighborDistance(_agent, Radius * 10);
        Nav.AgentSetVelocity(_agent, desired);
        var safe = _safe;
        _safe = null;
        // The 2D avoidance solver works on XZ. Keep the requested slope velocity.
        if (safe is not Vector3 v || desired.IsZeroApprox()) return desired;
        return desired.Lerp(new Vector3(v.X, desired.Y, v.Z), Math.Clamp(Separation, 0, 1)).LimitLength(speed);
    }

    protected override void OnFixedUpdate()
    {
        if (GameObject is not Node3D node || Delta <= 0) return;
        var map = node.GetWorld3D().NavigationMap;
        if (_map != map)
        {
            ReleaseAgent();
            _map = map;
            if (TargetPosition.HasValue && !_manual) _pending = true;
        }
        if (!_manual && TargetPosition is Vector3 target)
        {
            ulong iteration = map.IsValid ? Nav.MapGetIterationId(map) : 0;
            // A map cannot answer path queries until its first synchronization.
            if (iteration == 0)
            {
                _pending = true;
                _velocity = WishVelocity = Vector3.Zero;
                return;
            }
            if (_pending || _iteration != iteration || _layers != NavigationLayers)
            {
                _iteration = iteration;
                _layers = NavigationLayers;
                _pending = false;
                _index = 0;
                _path = Nav.MapGetPath(map, AgentPosition, target, true, NavigationLayers);
                _safe = null;
            }
            // The first map iteration can precede its asynchronous region builds.
            // Retain the target without polling for a path on every physics tick.
            if (_path.Length == 0)
            {
                _velocity = WishVelocity = Vector3.Zero;
                if (_agent.IsValid) Nav.AgentSetVelocity(_agent, Vector3.Zero);
                return;
            }
        }
        float dt = (float)Delta;
        float speed = Math.Max(0, MaxSpeed);
        float acceleration = Math.Max(0, Acceleration);
        if (IsNavigating)
        {
            while (IsNavigating && AgentPosition.DistanceSquaredTo(_path[_index]) < 0.000001f) ++_index;
            if (!IsNavigating) { Stop(); return; }
            var offset = _path[_index] - AgentPosition;
            float braking = Mathf.Sqrt(2 * acceleration * offset.Length());
            WishVelocity = offset.Normalized() * Math.Min(speed, braking);
        }
        var desired = Steer(WishVelocity.LimitLength(speed), speed);
        _velocity = _velocity.MoveToward(desired, acceleration * dt).LimitLength(speed);
        var movement = _velocity * dt;
        if (IsNavigating)
        {
            var offset = _path[_index] - AgentPosition;
            if (movement.Dot(offset) >= offset.LengthSquared())
            {
                movement = offset;
                ++_index;
                _velocity = Vector3.Zero;
            }
        }
        AgentPosition += movement;
        if (UpdatePosition) node.GlobalPosition = AgentPosition;
        var flat = new Vector3(movement.X, 0, movement.Z);
        if (UpdateRotation && !flat.IsZeroApprox()) node.LookAt(node.GlobalPosition + flat, Vector3.Up);
        if (TargetPosition.HasValue && !IsNavigating) Stop();
    }
}
