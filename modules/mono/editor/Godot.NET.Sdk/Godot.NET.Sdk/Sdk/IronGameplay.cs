// Component API adapted from Facepunch s&box 41ce7bed, MIT, Copyright (c) 2025 Facepunch Studios Ltd.
// Sandbox.Engine/Scene/{Components/Component*,GameObject/ComponentList,GameObject/GameObject,GameObject/GameObject.Clone,GameObject/GameObject.GetComponent}.cs
// Sandbox.Engine/Scene/{GameObject/GameObject.Destroy,Components/Effects/TemporaryEffect,Components/Markers/ITemporaryEffect}.cs
// Sandbox.Engine/Scene/Components/{Particles/Emitter/ParticleEmitter,Audio/SoundPointComponent}.cs
// Sandbox.Engine/Scene/Components/{Markers/ITriggerListener,Collider/CollisionEventSystem,Game/TriggerHurt}.cs
// Sandbox.Engine/Scene/Components/{Markers/IPressable,Game/PlayerController/PlayerController.Pressing}.cs
// Sandbox.Engine/Scene/Components/Game/PlayerController/{MovementMath,Modes/Walk,PlayerController.Input,PlayerController.DefaultControls}.cs
// Sandbox.Engine/Scene/Components/Game/{BaseChair,PlayerController/Modes/Sit}.cs
// Sandbox.Engine/Scene/Components/Game/PlayerController/PlayerController.{Footsteps,DefaultControls}.cs
// Sandbox.Engine/Scene/Components/Game/PlayerController/PlayerController.{Trace,Input}.cs
// Sandbox.Engine/Scene/Components/Game/PlayerController/{PlayerController.Events,Modes/MoveMode.Camera}.cs
// Sandbox.Engine/Scene/Components/CharacterController/CharacterController.cs
// Sandbox.System/Tasks/TaskSource.cs (delays implemented with the Iron scene clock).
#nullable enable
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Iron.Gameplay;

/// <summary>Resolve a sibling component, creating it when absent, before OnAwake.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class RequireComponentAttribute : Attribute { }

/// <summary>Declare an event interface, e.g. IHit : ISceneEvent&lt;IHit&gt;, to post typed callbacks.</summary>
public interface ISceneEvent<T>
{
    public static void Post(Action<T> action)
    {
        if (Engine.GetMainLoop() is SceneTree tree) tree.RunEvent(action);
    }

    public static void PostToGameObject(Node? go, Action<T> action, FindMode find = FindMode.EnabledInSelfAndDescendants)
    {
        if (GodotObject.IsInstanceValid(go) && !go!.IsQueuedForDeletion()) go.RunEvent(action, find);
    }
}

[Flags]
public enum FindMode
{
    Enabled = 1, Disabled = 2, InSelf = 4, InParent = 8, InAncestors = 16, InChildren = 32, InDescendants = 64,
    EnabledInSelf = Enabled | InSelf,
    EnabledInSelfAndDescendants = EnabledInSelf | InDescendants,
    EnabledInSelfAndChildren = EnabledInSelf | InChildren,
    DisabledInSelf = Disabled | InSelf,
    DisabledInSelfAndDescendants = DisabledInSelf | InDescendants,
    DisabledInSelfAndChildren = DisabledInSelf | InChildren,
    EverythingInSelf = EnabledInSelf | Disabled,
    EverythingInSelfAndDescendants = EverythingInSelf | InDescendants,
    EverythingInSelfAndChildren = EverythingInSelf | InChildren
}

/// <summary>Game-time waits scoped to a component's attachment and the enabled lifetime of its owner.</summary>
public sealed class TaskSource
{
    private readonly Component _component;
    private readonly CancellationTokenSource _lifetime = new();

    internal TaskSource(Component component) => _component = component;

    public bool IsValid
    {
        get
        {
            if (_lifetime.IsCancellationRequested || !GodotObject.IsInstanceValid(_component) ||
                !_component.IsInsideTree() || _component.IsQueuedForDeletion()) return false;
            bool inherit = true;
            for (Node? node = _component.GameObject; node != null; node = node.GetParent())
            {
                if (node.IsQueuedForDeletion()) return false;
                if (!inherit || node.ProcessMode == Node.ProcessModeEnum.Inherit) continue;
                if (node.ProcessMode == Node.ProcessModeEnum.Disabled) return false;
                inherit = false;
            }
            return true;
        }
    }

    internal void Expire()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    public Task Delay(int ms, CancellationToken ct = default) => Wait(ms / 1000.0, ct);
    public Task DelaySeconds(float seconds, CancellationToken ct = default) => Wait(seconds, ct);

    private async Task Wait(double remaining, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsValid) throw new TaskCanceledException();
        if (!double.IsFinite(remaining)) throw new ArgumentOutOfRangeException(nameof(remaining));
        if (remaining <= 0) return;

        // Track the scaled game clock independently of the component's own processing mode.
        var tree = _component.GetTree();
        var completion = new TaskCompletionSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, ct);
        using var registration = linked.Token.Register(() => completion.TrySetCanceled(linked.Token));
        void Tick()
        {
            if (!IsValid) completion.TrySetCanceled();
            else if (!tree.Paused && (remaining -= _component.GetProcessDeltaTime()) <= 0)
                completion.TrySetResult();
        }

        tree.ProcessFrame += Tick;
        try { await completion.Task; }
        finally
        {
            if (GodotObject.IsInstanceValid(tree)) tree.ProcessFrame -= Tick;
        }
    }
}

/// <summary>A behavior attached to a scene node. The parent is the game object.</summary>
public abstract partial class Component : Node
{
    private bool _awake;
    private bool _started;
    private bool _entered;
    private bool _destroyed;
    public Node GameObject => GetParent();
    public SceneTree? Scene => IsInsideTree() ? GetTree() : null;
    public ComponentList Components => new(GameObject);
    public bool Active { get; private set; }
    public double Delta { get; private set; }

    private TaskSource? _tasks;
    protected TaskSource Task => _tasks ??= new TaskSource(this);

    private void CancelTasks()
    {
        var tasks = _tasks;
        _tasks = null;
        tasks?.Expire();
    }

    /// <summary>Invoke once after scaled game time, only if active when the delay completes.</summary>
    public void Invoke(float secondsDelay, Action action, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (!float.IsFinite(secondsDelay)) throw new ArgumentOutOfRangeException(nameof(secondsDelay));
        _ = InvokeAsync(secondsDelay, action, ct);
    }

    private async Task InvokeAsync(float secondsDelay, Action action, CancellationToken ct)
    {
        var source = Task;
        try { await source.DelaySeconds(secondsDelay, ct); }
        catch (OperationCanceledException) { return; }
        if (ct.IsCancellationRequested || !source.IsValid || !Active) return;
        try { action(); }
        catch (Exception error) { GD.PushWarning(error.ToString()); }
    }

    public bool Enabled
    {
        get => ProcessMode != ProcessModeEnum.Disabled;
        set
        {
            if (Enabled == value) return;
            ProcessMode = value ? ProcessModeEnum.Inherit : ProcessModeEnum.Disabled;
        }
    }

    // Runtime callbacks follow the corresponding virtual hooks. They can be assigned
    // or removed while active because the engine already processes both tick types.
    public Action? OnComponentEnabled { get; set; }
    public Action? OnComponentStart { get; set; }
    public Action? OnComponentUpdate { get; set; }
    public Action? OnComponentFixedUpdate { get; set; }
    public Action? OnComponentDisabled { get; set; }
    public Action? OnComponentDestroy { get; set; }

    protected virtual void OnAwake() { }
    protected virtual void OnEnabled() { }
    protected virtual void OnDisabled() { }
    protected virtual void OnStart() { }
    protected virtual void OnUpdate() { }
    protected virtual void OnFixedUpdate() { }
    protected virtual void OnDestroy() { }
    protected virtual void OnParentChanged(Node? oldParent, Node newParent) { }

    /// <summary>Called before the parent of this component's owner is destroyed through the gameplay API.</summary>
    public virtual void OnParentDestroy() { }

    /// <summary>An object that can be used by a player or another gameplay component.</summary>
    public interface IPressable
    {
        public record struct Event(Component Source, PressRay? Ray = null);
        public record struct Tooltip(string Title, string Icon, string Description, bool Enabled = true,
            IPressable? Pressable = null);

        void Hover(Event e) { }
        void Look(Event e) { }
        void Blur(Event e) { }
        bool CanPress(Event e) => true;
        bool Press(Event e);
        bool Pressing(Event e) => true;
        void Release(Event e) { }
        Tooltip? GetTooltip(Event e) => null;
    }

    /// <summary>Object-level trigger events. Self is the monitoring area, other is a body or area.</summary>
    public partial interface ITriggerListener
    {
        void OnTriggerEnter(Node other) { }
        void OnTriggerExit(Node other) { }
        void OnTriggerEnter(Node self, Node other) => OnTriggerEnter(other);
        void OnTriggerExit(Node self, Node other) => OnTriggerExit(other);
    }

    public interface ITemporaryEffect
    {
        bool IsActive { get; }
        void DisableLooping() { }

        public static void DisableLoopingEffects(Node go)
        {
            if (go.IsDestroyed) return;
            go.RunEvent<ITemporaryEffect>(static effect => effect.DisableLooping(), FindMode.EverythingInSelfAndDescendants);
        }
    }

    private bool _changingParent;

    // Native Reparent exits and re-enters the subtree. A move between active owners
    // should neither restart component lifecycles nor cancel pending game-time waits.
    internal static void MoveOwner(Node owner, Node destination, bool keepWorldPosition)
    {
        var previous = owner.GetParent();
        if (previous == destination) return;
        if (previous == null)
        {
            if (keepWorldPosition && owner is Node3D spatial && destination is Node3D parent3D && !spatial.TopLevel)
                spatial.Transform = parent3D.GlobalTransform.AffineInverse() * spatial.Transform;
            if (keepWorldPosition && owner is Node2D planar && destination is Node2D parent2D && !planar.TopLevel)
                planar.Transform = parent2D.GlobalTransform.AffineInverse() * planar.Transform;
            destination.AddChild(owner);
        }
        else
        {
            var moving = owner.Components.GetAll<Component>(FindMode.EverythingInSelfAndDescendants);
            if (moving.Any(c => c._changingParent))
                throw new InvalidOperationException("Already moving this hierarchy.");
            foreach (var component in moving) component._changingParent = true;
            try { owner.Reparent(destination, keepWorldPosition); }
            finally
            {
                foreach (var component in moving) component._changingParent = false;
                foreach (var component in moving)
                {
                    if (!IsInstanceValid(component)) continue;
                    if (component._tasks is { IsValid: false }) component.CancelTasks();
                    component.RefreshActive();
                }
            }
        }
        if (owner.GetParent() != destination)
            throw new InvalidOperationException("Cannot change parent while the hierarchy is locked.");
        owner.Components.ForEach(nameof(OnParentChanged), false, c => c.OnParentChanged(previous, destination));
    }

    private void SetActive(bool value)
    {
        if (Active == value) return;
        Active = value;
        if (value)
        {
            OnEnabled();
            OnComponentEnabled?.Invoke();
        }
        else
        {
            _contacts = null;
            OnDisabled();
            OnComponentDisabled?.Invoke();
        }
    }

    public sealed override void _EnterTree()
    {
        if (!_awake)
        {
            _awake = true;
            OnAwake();
        }
        _entered = true;
        if (!_changingParent) RefreshActive();
    }

    private void RefreshActive()
    {
        bool active = _entered && !IsQueuedForDeletion();
        for (Node? node = this; active && node != null; node = node.GetParent())
        {
            if (node.ProcessMode == ProcessModeEnum.Inherit) continue;
            active = node.ProcessMode != ProcessModeEnum.Disabled;
            break;
        }
        SetActive(active);
    }

    public sealed override void _ExitTree()
    {
        _entered = false;
        if (_changingParent) return;
        CancelTasks();
        SetActive(false);
    }

    // Do not root script types across assembly reloads.
    private static readonly ConditionalWeakTable<Type, PropertyInfo[]> Requirements = new();

    private static PropertyInfo[] GetRequirements(Type type)
    {
        var properties = new List<PropertyInfo>();
        for (Type? current = type; current != null && current != typeof(Component); current = current.BaseType)
        {
            foreach (var property in current.GetProperties(BindingFlags.Instance | BindingFlags.Public |
                BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (property.IsDefined(typeof(RequireComponentAttribute), false) &&
                    typeof(Component).IsAssignableFrom(property.PropertyType) &&
                    property.CanRead && property.CanWrite && property.GetIndexParameters().Length == 0)
                    properties.Add(property);
            }
        }
        return properties.ToArray();
    }

    internal void ResolveRequirements()
    {
        var owner = GameObject;
        if (owner == null || owner.IsQueuedForDeletion() || IsQueuedForDeletion()) return;
        foreach (var property in Requirements.GetValue(GetType(), GetRequirements))
        {
            if (property.GetValue(this) is Component existing && GodotObject.IsInstanceValid(existing) &&
                !existing.IsQueuedForDeletion()) continue;
            var type = property.PropertyType;
            var sibling = Components.Get(type, FindMode.EverythingInSelf);
            if (sibling == null)
            {
                if (type.IsAbstract)
                    throw new InvalidOperationException($"Missing concrete component for {GetType()}.{property.Name}");
                sibling = (Component)Activator.CreateInstance(type, nonPublic: true)!;
                Components.Attach(sibling);
            }
            property.SetValue(this, sibling);
        }
    }

    public sealed override void _Notification(int what)
    {
        // Already visible to sibling lookups (including cycles), before tree entry locks the parent.
        if (what == NotificationParented) ResolveRequirements();
        if (_changingParent && (what == NotificationEnabled || what == NotificationDisabled)) return;
        if (what == NotificationEnabled && _entered && !IsQueuedForDeletion()) SetActive(true);
        if (what == NotificationDisabled)
        {
            if (Enabled) CancelTasks();
            SetActive(false);
        }
        if (what == NotificationPredelete && !_destroyed)
        {
            _destroyed = true;
            CancelTasks();
            SetActive(false);
            try { OnDestroy(); }
            catch (Exception error) { GD.PushError(error.ToString()); }
            OnComponentDestroy?.Invoke();
        }
    }

    private bool BeginTick(double delta)
    {
        if (!Active || IsQueuedForDeletion()) return false;
        Delta = delta;
        if (!_started)
        {
            _started = true;
            try { OnStart(); }
            catch (Exception error) { GD.PushError(error.ToString()); }
            OnComponentStart?.Invoke();
        }
        return Active && !IsQueuedForDeletion();
    }

    public sealed override void _Process(double delta)
    {
        if (!BeginTick(delta)) return;
        try { OnUpdate(); }
        catch (Exception error) { GD.PushError(error.ToString()); }
        OnComponentUpdate?.Invoke();
    }

    public sealed override void _PhysicsProcess(double delta)
    {
        if (!BeginTick(delta)) return;
        if (this is ICollisionListener or ITriggerListener)
        {
            try { (_contacts ??= new ContactListenerState()).Dispatch(this); }
            catch (Exception error) { GD.PushError(error.ToString()); }
            if (!Active || IsQueuedForDeletion()) return;
        }
        try { OnFixedUpdate(); }
        catch (Exception error) { GD.PushError(error.ToString()); }
        OnComponentFixedUpdate?.Invoke();
    }

    public void Destroy()
    {
        if (!IsInstanceValid(this) || IsQueuedForDeletion()) return;
        QueueFree();
        CancelTasks();
        SetActive(false);
    }

    public void DestroyGameObject()
    {
        if (IsInstanceValid(this)) GameObject?.Destroy();
    }
}

/// <summary>Opt-in stair traversal and slope settings for a Y-up PlayerController.</summary>
public sealed partial class MoveModeWalk : Component
{
    [Export] public float StepUpHeight { get; set; } = 0.4572f;
    [Export] public float StepDownHeight { get; set; } = 0.4572f;
    [Export(PropertyHint.Range, "0,89,0.1")] public float GroundAngle { get; set; } = 45.573f;
    [Export] public bool ConstantSpeedOnSlopes { get; set; } = true;

    private static readonly StringName ProbeStepWall = "body_probe_step_wall";
    private static readonly bool HasStepProbe = PhysicsServer3D.Singleton.HasMethod(ProbeStepWall);
    private CapsuleShape3D? _stepHull;
    private Vector3 _landing;
    private Vector3 _direction;
    private float _remaining;
    private Node3D? _support;
    private bool _descending;
    internal Node3D? Support => _support;
    internal bool Stepping => _support != null && !_support.IsDestroyed;

    protected override void OnEnabled()
    {
        if (GameObject.GetComponent<PlayerController>() is { } player) player.Walk = this;
    }

    protected override void OnDisabled()
    {
        if (GameObject.GetComponent<PlayerController>() is { } player && player.Walk == this) player.Walk = null;
        _stepHull?.Dispose();
        _stepHull = null;
        Reset();
    }

    internal void Reset()
    {
        _support = null;
        _descending = false;
    }

    public bool IsStandableSurface(SceneTraceResult hit) => hit.Hit && !hit.StartedSolid &&
        hit.Normal.Y >= Mathf.Cos(Mathf.DegToRad(Math.Clamp(GroundAngle, 0, 89)));

    private float TryLift(CharacterBody3D body, CollisionShape3D? collider, Vector3 motion)
    {
        if (StepUpHeight <= 0 || motion.LengthSquared() < 1e-8f || collider?.Shape is not CapsuleShape3D capsule ||
            !collider.GlobalBasis.Y.IsEqualApprox(Vector3.Up) || !collider.GlobalBasis.Scale.IsEqualApprox(Vector3.One))
            return 0;

        // Keep resting floor and wall contacts out of the initial overlap test.
        var center = collider.GlobalPosition;
        var direction = motion.Normalized();
        float skin = Math.Min(0.003f, capsule.Radius * 0.05f);
        // Reuse the same inset capsule across all stair probes. Recreating a physics
        // resource per moving character per tick is costly in crowded scenes.
        float height = capsule.Height - 2 * skin, radius = capsule.Radius - skin;
        if (_stepHull == null || _stepHull.Height != height || _stepHull.Radius != radius)
        {
            _stepHull?.Dispose();
            _stepHull = new CapsuleShape3D { Radius = radius, Height = height };
        }
        Vector3 end = center + motion + direction * 0.013f;
        // The native query returns a fraction, -1 for no lift or -2 when a
        // descendant could hide another hit. Keep the scene trace for that case.
        float fraction = HasStepProbe
            ? PhysicsServer3D.Singleton.Call(ProbeStepWall, body.GetRid(), _stepHull.GetRid(), center, end,
                body.CollisionMask, Mathf.Cos(Mathf.DegToRad(Math.Clamp(GroundAngle, 0, 89)))).AsSingle()
            : -2;
        if (fraction == -1) return 0;
        var trace = body.GetWorld3D().Trace.WithMask(body.CollisionMask).IgnoreGameObjectHierarchy(body);
        var hull = trace.Shape(_stepHull, center, center);
        if (fraction == -2)
        {
            var wall = hull.FromTo(center, end).Run();
            if (!wall.Hit || wall.StartedSolid || IsStandableSurface(wall)) return 0;
            fraction = wall.Fraction;
        }

        // Probe just beyond the front edge, not the rounded side of the capsule.
        var forward = direction * (center.DistanceTo(center.Lerp(end, fraction)) + capsule.Radius + 0.02f);
        var foot = center - Vector3.Up * (capsule.Height * 0.5f);
        var top = trace.Ray(foot + forward + Vector3.Up * (StepUpHeight + 0.02f), foot + forward).Run();
        if (!IsStandableSurface(top) || top.GameObject is not Node3D support ||
            support is RigidBody3D { Freeze: false }) return 0;
        float rise = top.EndPosition.Y - foot.Y;
        if (rise <= 0.005f || rise > StepUpHeight + 0.001f) return 0;

        // Validate the entire rise and crossing, including ceilings and overhangs. Only
        // move vertically here. MoveAndSlide still owns all horizontal displacement.
        var lifted = center + Vector3.Up * (rise + skin);
        if (hull.FromTo(center, lifted).Run().Hit || hull.FromTo(lifted, lifted + forward).Run().Hit ||
            body.TestMove(body.GlobalTransform, lifted - center) ||
            body.TestMove(new Transform3D(body.GlobalBasis, body.GlobalPosition + (lifted - center)), forward)) return 0;
        body.GlobalPosition += lifted - center;
        _support = support;
        _landing = lifted + forward;
        _direction = direction;
        _remaining = 0.4f;
        return rise;
    }

    private void FollowEdge(CharacterBody3D body, CollisionShape3D? collider, Vector3 motion)
    {
        if (StepDownHeight <= 0 || collider?.Shape is not CapsuleShape3D capsule ||
            motion.LengthSquared() < 1e-8f || _descending) return;

        // A capsule can contact a steep edge for a few ticks before its full
        // width clears the tread. Require a real walkable floor below its axis.
        var foot = collider.GlobalPosition - Vector3.Up * (capsule.Height / 2);
        var floor = body.GetWorld3D().Trace.Ray(foot + Vector3.Up * 0.01f, foot + Vector3.Down * StepDownHeight)
            .WithMask(body.CollisionMask).IgnoreGameObjectHierarchy(body).Run();
        if (!IsStandableSurface(floor) || floor.GameObject is not Node3D support ||
            foot.Y - floor.EndPosition.Y <= 0.01f) return;
        _support = support;
        _descending = true;
        _direction = motion.Normalized();
        _landing = collider.GlobalPosition + _direction * capsule.Radius;
        _remaining = 0.25f;
    }

    internal float Move(CharacterBody3D body, CollisionShape3D? collider, bool grounded, float dt)
    {
        float angle = body.FloorMaxAngle;
        float snap = body.FloorSnapLength;
        bool constant = body.FloorConstantSpeed;
        var before = body.GlobalPosition;
        var motion = body.Velocity.Slide(Vector3.Up) * dt;
        try
        {
            body.FloorMaxAngle = Mathf.DegToRad(Math.Clamp(GroundAngle, 0, 89));
            body.FloorConstantSpeed = ConstantSpeedOnSlopes;
            // A rounded capsule needs to advance past the lip before it has floor
            // contact. Stop supporting it on a reversal, interruption or timeout.
            _remaining -= dt;
            bool wasOnFloor = body.IsOnFloor();
            if (!grounded || !Stepping || collider == null || _remaining <= 0 || motion.Dot(_direction) <= 0 ||
                (_landing - collider.GlobalPosition).Dot(_direction) <= 0) Reset();
            float rise = grounded && !Stepping ? TryLift(body, collider, motion) : 0;
            bool snapToFloor = grounded && (!Stepping || _descending);
            body.FloorSnapLength = snapToFloor ? Math.Max(0, StepDownHeight) : 0;
            if (Stepping) body.Velocity = body.Velocity.Slide(Vector3.Up);
            body.MoveAndSlide();
            if (snapToFloor && !body.IsOnFloor()) body.ApplyFloorSnap();
            if (body.IsOnFloor()) Reset();
            else if (snapToFloor && wasOnFloor) FollowEdge(body, collider, motion);
            else if (!_descending && body.IsOnWall()) Reset();
            if (rise > 0) return rise;

            var travel = body.GlobalPosition - before;
            float slopeDrop = travel.Slide(Vector3.Up).Length() * Mathf.Tan(body.FloorMaxAngle);
            return grounded && body.IsOnFloor() && -travel.Y > slopeDrop + 0.01f ? travel.Y : 0;
        }
        finally
        {
            body.FloorMaxAngle = angle;
            body.FloorSnapLength = snap;
            body.FloorConstantSpeed = constant;
        }
    }
}

/// <summary>Optional water movement for a PlayerController with one upright capsule.</summary>
public sealed partial class MoveModeSwim : Component
{
    [Export(PropertyHint.Range, "0,1,0.01")] public float SwimLevel { get; set; } = 0.7f;
    [Export] public float SwimSpeed { get; set; } = 3;
    [Export] public float Drag { get; set; } = 3.3f;
    [Export] public bool AssistBankExits { get; set; } = true;
    public float WaterLevel { get; private set; }
    public bool IsExitingWater => _bank != null;

    private Node3D? _bank;
    private Vector3 _localLanding;
    private float _elapsed;
    private float _retry;

    protected override void OnEnabled()
    {
        if (GameObject.GetComponent<PlayerController>() is { } player) player.Swim = this;
    }

    protected override void OnDisabled()
    {
        if (GameObject.GetComponent<PlayerController>() is { } player && player.Swim == this) player.Swim = null;
        Reset();
    }

    internal void Reset()
    {
        CancelExit();
        _retry = 0;
        WaterLevel = 0;
    }

    public void CancelExit()
    {
        if (IsExitingWater) _retry = 0.5f;
        _bank = null;
    }

    internal bool Scan(PlayerController player, CollisionShape3D? collider, float dt)
    {
        bool swimming = player.IsSwimming && !IsExitingWater;
        WaterLevel = 0;
        _retry = Math.Max(0, _retry - dt);
        if (collider?.Shape is not CapsuleShape3D capsule)
        {
            CancelExit();
            return false;
        }
        if (player.IsClimbing || !AssistBankExits) CancelExit();

        var body = player.Body;
        var middle = collider.GlobalPosition;
        float bottom = middle.Y - capsule.Height / 2;
        var hits = body.GetWorld3D().Trace.Shape(capsule, middle, middle).HitTriggersOnly()
            .WithMask(body.CollisionMask).IgnoreGameObjectHierarchy(body).WithTag("water").RunAll();
        foreach (var hit in hits)
        {
            if (hit.GameObject is not Area3D area || area.IsDestroyed ||
                area.ShapeOwnerGetOwner(area.ShapeFindOwner(hit.ShapeIndex)) is not CollisionShape3D shape ||
                shape.Shape is not BoxShape3D box || !shape.GlobalBasis.Y.Normalized().IsEqualApprox(Vector3.Up)) continue;

            float half = shape.GlobalBasis.Y.Length() * box.Size.Y / 2;
            float high = Math.Min(shape.GlobalPosition.Y + half, bottom + capsule.Height);
            float low = Math.Max(shape.GlobalPosition.Y - half, bottom);
            float fraction = Math.Clamp((high - low) / capsule.Height, 0, 1);
            WaterLevel = Math.Max(WaterLevel, Mathf.Ceil(fraction * 100) / 100);
        }
        return swimming && !player.IsSwimming && !player.IsClimbing && _retry <= 0 && body.Velocity.Y > 0;
    }

    internal Vector3 SwimInput(PlayerController player, Vector3 input, bool jump, bool dive)
    {
        var wish = player.EyeTransform.Basis * input;
        if (jump) wish += Vector3.Up;
        if (dive) wish += Vector3.Down;
        return wish.LimitLength() * Math.Max(0, SwimSpeed);
    }

    private void TryExit(PlayerController player, CollisionShape3D collider)
    {
        var body = player.Body;
        var wish = player.WishVelocity.Slide(Vector3.Up);
        if (!AssistBankExits || _retry > 0 || WaterLevel is < 0.35f or > 0.9f ||
            body.Velocity.Y < -4.57f || wish.Length() < 0.25f || body.GetGravity().Y >= 0 ||
            collider.Shape is not CapsuleShape3D capsule) return;

        // Sweep the hull to the wall, above it, across and down onto walkable ground.
        var center = collider.GlobalPosition;
        var direction = wish.Normalized();
        var trace = body.GetWorld3D().Trace.WithMask(body.CollisionMask).IgnoreGameObjectHierarchy(body);
        SceneTraceResult Sweep(Vector3 a, Vector3 b) => trace.Shape(capsule, a, b).Run();
        float slope = Mathf.Cos(body.FloorMaxAngle);
        var wall = Sweep(center, center + direction * 0.61f);
        if (!wall.Hit || wall.StartedSolid || wall.Normal.Y >= slope) return;

        float waterRise = WaterLevel * capsule.Height;
        var high = center + Vector3.Up * (waterRise + 0.86f);
        var across = high + direction * (wall.Distance + capsule.Radius * 2 + 0.15f);
        if (Sweep(center, high).Hit || Sweep(high, across).Hit) return;
        var down = Sweep(across, across - Vector3.Up * (0.86f + SwimLevel * capsule.Height));
        if (!down.Hit || down.StartedSolid || down.Normal.Y < slope || down.GameObject is not Node3D bank ||
            down.EndPosition.Y > center.Y + waterRise + 0.813f) return;

        // Reserve headroom for the apex of the gravity arc, including clearance above the landing.
        float rise = down.EndPosition.Y - center.Y + 0.46f;
        var apex = center + Vector3.Up * rise;
        if (rise <= 0 || Sweep(center, apex).Hit || Sweep(apex, apex + (across - high)).Hit) return;
        _bank = bank;
        _localLanding = bank.ToLocal(down.EndPosition);
        _elapsed = 0;
        body.Velocity = body.Velocity.Slide(Vector3.Up) + Vector3.Up * Mathf.Sqrt(-2 * body.GetGravity().Y * rise);
    }

    internal void Move(PlayerController player, CollisionShape3D collider, float dt)
    {
        var body = player.Body;
        if (!IsExitingWater) TryExit(player, collider);
        if (_bank != null)
        {
            _elapsed += dt;
            if (_bank.IsDestroyed || _elapsed > 1.5f) CancelExit();
            else
            {
                var delta = _bank.ToGlobal(_localLanding) - collider.GlobalPosition;
                var flat = delta.Slide(Vector3.Up);
                if (flat.Dot(player.WishVelocity) < -0.25f || delta.Length() > 3.25f) CancelExit();
                else
                {
                    var target = (flat * 10).LimitLength(3.05f);
                    var horizontal = body.Velocity.Slide(Vector3.Up).MoveToward(target, 15.24f * dt);
                    body.Velocity = horizontal + Vector3.Up * (body.Velocity.Y + body.GetGravity().Y * dt);
                    body.MoveAndSlide();
                    if (body.Velocity.Y <= 0 && (body.IsOnFloor() || delta.Y > 0.05f)) CancelExit();
                    return;
                }
            }
        }
        body.Velocity = body.Velocity.Lerp(player.WishVelocity, 1 - Mathf.Exp(-Math.Max(0.01f, Drag) * dt));
        body.MoveAndSlide();
    }
}

/// <summary>Optional ladder movement for a PlayerController on the same CharacterBody3D.</summary>
public sealed partial class MoveModeLadder : Component
{
    [Export] public float Speed { get; set; } = 1;
    public TagSet ClimbableTags { get; } = new() { "ladder" };
    public Area3D? ClimbingObject { get; private set; }
    public Basis ClimbingRotation { get; private set; } = Basis.Identity;

    private bool _waitingForExit;
    private Vector3 _center;
    private PlayerController? _controller;

    protected override void OnEnabled()
    {
        _controller = GameObject.GetComponent<PlayerController>();
        if (_controller != null) _controller.Ladder = this;
    }

    protected override void OnDisabled()
    {
        if (IsInstanceValid(_controller) && _controller!.Ladder == this) _controller.Ladder = null;
        Reset();
    }

    internal void Reset()
    {
        ClimbingObject = null;
        _waitingForExit = false;
    }

    internal void Detach()
    {
        ClimbingObject = null;
        _waitingForExit = true;
    }

    internal void Scan(PlayerController player, CollisionShape3D? collider)
    {
        var previous = ClimbingObject;
        ClimbingObject = null;
        if (collider?.Shape is not CapsuleShape3D capsule) return;
        var body = player.Body;
        var middle = collider.GlobalPosition;
        var hits = body.GetWorld3D().Trace.Shape(capsule, middle, middle).HitTriggersOnly()
            .WithMask(body.CollisionMask).IgnoreGameObjectHierarchy(body).WithAnyTags(ClimbableTags).RunAll();

        if (_waitingForExit)
        {
            _waitingForExit = hits.Length != 0;
            return;
        }

        foreach (var hit in hits)
        {
            if (hit.GameObject is not Area3D area || area.IsDestroyed ||
                area.ShapeOwnerGetOwner(area.ShapeFindOwner(hit.ShapeIndex)) is not CollisionShape3D shape ||
                shape.Shape is not BoxShape3D box) continue;
            if (previous != area && (ClimbingObject != null ||
                shape.ToGlobal(Vector3.Up * box.Size.Y * 0.5f).Y < middle.Y)) continue;

            // Use the actual trigger shape, which can be offset and rotated within the area.
            var basis = shape.GlobalBasis;
            var size = (box.Size * basis.Scale).Abs();
            var forward = (size.X <= size.Z ? basis.X : basis.Z).Normalized();
            _center = shape.GlobalPosition;
            if (previous == area ? forward.Dot(ClimbingRotation.Z) > 0 : forward.Dot(_center - middle) < 0)
                forward = -forward;
            ClimbingObject = area;
            ClimbingRotation = Basis.LookingAt(forward, basis.Y.Normalized());
            if (previous == area) break;
        }
        if (previous == null && ClimbingObject != null) body.Velocity = Vector3.Zero;
        if (previous != null && ClimbingObject == null) body.Velocity = body.Velocity.LimitLength(Math.Max(0, player.RunSpeed));
    }

    internal Vector3 ClimbInput(PlayerController player, Vector3 input)
    {
        float forward = -input.Z;
        if (player.EyeTransform.Basis.GetEuler().X < Mathf.DegToRad(-50)) forward = -forward;
        return ClimbingRotation.Y * (forward * 17.78f * Math.Max(0, Speed) * (player.IsDucking ? 0.5f : 1));
    }

    internal Vector3 Velocity(PlayerController player)
    {
        var right = ClimbingRotation.X;
        float sideways = (_center - player.Body.GlobalPosition).Dot(right);
        return player.WishVelocity.Project(ClimbingRotation.Y) + right * (sideways * 5);
    }
}

/// <summary>Composed world-space camera pose, field of view in degrees and clipping distances in metres.</summary>
public record struct CameraView(Vector3 Position, Quaternion Rotation, float FieldOfView, float ZNear, float ZFar)
{
    public readonly Transform3D Transform => new(new Basis(Rotation), Position);
    public readonly PressRay ForwardRay => new(Position, Rotation * Vector3.Forward);
}

/// <summary>Modify the player view in ascending order, then observe the completed view.</summary>
public interface ICameraModifier
{
    int CameraOrder => 0;
    void ModifyCamera(Camera3D camera, ref CameraView view) { }
    void PostCameraSetup(Camera3D camera, in CameraView view) { }
}

/// <summary>A local seat. The player keeps its original scene parent so removing a seat cannot free its rider.</summary>
public partial class BaseChair : Component, Component.IPressable
{
    [Export] public Node3D? SeatPosition { get; set; }
    [Export] public Node3D? EyePosition { get; set; }
    [Export] public Node3D[] ExitPoints { get; set; } = Array.Empty<Node3D>();
    [Export] public bool AllowWeapons { get; set; } = true;
    [Export] public Vector2 PitchRange { get; set; } = new(-90, 70);
    [Export] public Vector2 YawRange { get; set; } = new(-120, 120);
    [Export] public string TooltipTitle { get; set; } = "Sit";
    [Export] public string TooltipIcon { get; set; } = "airline_seat_recline_normal";
    [Export] public string TooltipDescription { get; set; } = "";

    private PlayerController? _occupant;
    internal Node3D? Anchor => Live(SeatPosition) ? SeatPosition : GameObject as Node3D;
    internal static bool Live(Node3D? node) => IsInstanceValid(node) && !node!.IsDestroyed && node.IsInsideTree();
    public PlayerController? GetOccupant() => _occupant;
    public bool IsOccupied => _occupant != null;

    public virtual bool CanEnter(PlayerController player) => Active && !this.IsDestroyed && !IsOccupied &&
        player is { Active: true } && !player.IsDestroyed && !player.IsSitting && Live(Anchor) &&
        Anchor != player.Body && !player.Body.IsAncestorOf(Anchor) && Anchor!.GetWorld3D() == player.Body.GetWorld3D();
    public virtual bool CanLeave(PlayerController player) => true;

    public bool CanPress(IPressable.Event e) => e.Source is PlayerController player && CanEnter(player);
    public bool Press(IPressable.Event e) => e.Source is PlayerController player && Sit(player);
    public virtual IPressable.Tooltip? GetTooltip(IPressable.Event e) =>
        IsOccupied || (string.IsNullOrWhiteSpace(TooltipTitle) && string.IsNullOrWhiteSpace(TooltipIcon))
            ? null : new(TooltipTitle, TooltipIcon, TooltipDescription);

    public bool Sit(PlayerController player)
    {
        if (IsOccupied || !CanEnter(player) || player.IsSitting) return false;
        _occupant = player;
        player.EnterSeat(this);
        return true;
    }

    public Vector3 FindBestExitPoint()
    {
        var origin = Live(Anchor) ? Anchor!.GlobalPosition : _occupant?.Body.GlobalPosition ?? Vector3.Zero;
        var forward = _occupant != null ? -_occupant.Body.GlobalBasis.Z : Vector3.Forward;
        var result = origin;
        float best = float.NegativeInfinity;
        foreach (var point in ExitPoints ?? Array.Empty<Node3D>())
        {
            if (!Live(point)) continue;
            float score = forward.Dot((point.GlobalPosition - origin).Normalized());
            if (score <= best) continue;
            best = score;
            result = point.GlobalPosition;
        }
        return result;
    }

    public void AskToLeave(PlayerController player)
    {
        if (player == _occupant && CanLeave(player)) Eject(player);
    }

    public void Eject(PlayerController player)
    {
        if (player == null || player != _occupant) return;
        var exit = player.Body.IsInsideTree() ? FindBestExitPoint() : (Vector3?)null;
        _occupant = null;
        player.LeaveSeat(exit);
    }

    protected override void OnDisabled()
    {
        if (_occupant != null) Eject(_occupant);
    }
}

/// <summary>Footfall sounds on a floor body or one of its individual collision shapes.</summary>
public sealed partial class FootstepSurface : Component
{
    [Export] public AudioStream? FootLeft { get; set; }
    [Export] public AudioStream? FootRight { get; set; }
}

/// <summary>Ground movement for a Y-up CharacterBody3D. Distances are in metres and times in seconds.</summary>
public sealed partial class PlayerController : PressControllerBase
{
    public interface IEvents : ISceneEvent<IEvents>
    {
        void PreInput() { }
        /// <summary>Modify the sensitivity-adjusted pitch and yaw delta before clamping.</summary>
        void OnEyeAngles(ref Vector2 angles) { }
        Component? GetUsableComponent(Node hit) => null;
        void StartPressing(Component target) { }
        void StopPressing(Component target) { }
        void FailPressing() { }
        void OnJumped() { }
        void OnStep(float height) { }
        void OnLanded(float distance, Vector3 impactVelocity) { }
    }

    [Export] public bool UseInputControls { get; set; } = true;
    /// <summary>Optional camera output. Keep the Eye pivot separate from the camera it drives.</summary>
    [Export] public Camera3D? Camera { get; set; }
    [Export] public bool UseCameraControls { get; set; } = true;
    [Export] public bool ThirdPerson { get; set; } = true;
    [Export] public string ToggleCameraModeButton { get; set; } = "view";
    [Export] public Vector3 CameraOffset { get; set; } = new(0, 0.3f, 6.5f);
    [Export] public float CameraRadius { get; set; } = 0.2f;
    [Export] public float CameraReturnSpeed { get; set; } = 6;
    [Export(PropertyHint.Layers3DPhysics)] public uint CameraCollisionMask { get; set; } = uint.MaxValue;
    public TagSet CameraCollisionIgnore { get; } = new();
    public CameraView? View { get; private set; }

    private Camera3D? _output;
    private Transform3D _originalTransform;
    private float _originalFov, _originalNear, _originalFar;
    private float _cameraDistance;
    private bool _viewHeld;

    private void ReleaseCamera()
    {
        if (IsInstanceValid(_output) && !_output!.IsDestroyed)
        {
            _output.Transform = _originalTransform;
            _output.Fov = _originalFov;
            _output.Near = _originalNear;
            _output.Far = _originalFar;
        }
        _output = null;
        View = null;
        _viewHeld = false;
    }

    private Vector3 CameraPosition(Node3D eye, Vector3 origin, Basis rotation)
    {
        var offset = rotation * CameraOffset;
        float length = offset.Length();
        if (!ThirdPerson || length < 0.0001f || !offset.IsFinite())
        {
            _cameraDistance = 0;
            return origin;
        }
        var trace = eye.GetWorld3D().Trace.Ray(origin, origin + offset)
            .WithMask(CameraCollisionMask).IgnoreGameObjectHierarchy(GameObject);
        if (!CameraCollisionIgnore.IsEmpty) trace = trace.WithoutTags(CameraCollisionIgnore);
        if (CameraRadius > 0) trace = trace.Radius(CameraRadius);
        var hit = trace.Run();
        // Retract immediately on an obstruction. Only ease the unobstructed return.
        float limit = hit.StartedSolid ? 0 : hit.Hit ? Math.Max(0, hit.Distance - 0.005f) : length;
        if (_cameraDistance >= limit || CameraReturnSpeed <= 0) _cameraDistance = limit;
        else _cameraDistance = Mathf.Lerp(_cameraDistance, limit, 1 - Mathf.Exp(-CameraReturnSpeed * (float)Delta));
        return origin + offset * (_cameraDistance / length);
    }

    private void UpdateCamera()
    {
        var camera = Camera;
        var eye = Eye ?? Body;
        if (!UseCameraControls || !IsInstanceValid(camera) || camera!.IsDestroyed || !camera.IsInsideTree() ||
            !camera.Current || !IsInstanceValid(eye) || eye.IsDestroyed || !eye.IsInsideTree() ||
            camera == eye || camera.IsAncestorOf(eye) || camera.IsAncestorOf(Body))
        {
            if (_output != null) ReleaseCamera();
            return;
        }
        if (_output != camera)
        {
            ReleaseCamera();
            _output = camera;
            _originalTransform = camera.Transform;
            _originalFov = camera.Fov;
            _originalNear = camera.Near;
            _originalFar = camera.Far;
            _cameraDistance = CameraOffset.Length();
        }

        bool toggle = !string.IsNullOrWhiteSpace(ToggleCameraModeButton) && GameInput.Down(ToggleCameraModeButton, false);
        if (toggle && !_viewHeld) ThirdPerson = !ThirdPerson;
        _viewHeld = toggle;

        var pose = EyeTransform;
        var basis = pose.Basis;
        var view = new CameraView(CameraPosition(eye, pose.Origin, basis), basis.GetRotationQuaternion(), _originalFov, _originalNear, _originalFar);
        var modifiers = Components.GetAll<ICameraModifier>().OrderBy(m => m.CameraOrder).ToArray();
        foreach (var modifier in modifiers)
        {
            if (modifier is not Component { Active: true } component || component.IsDestroyed) continue;
            modifier.ModifyCamera(camera, ref view);
            if (!Active || _output != camera || camera.IsDestroyed) return;
        }
        camera.GlobalTransform = view.Transform;
        camera.Fov = view.FieldOfView;
        camera.Near = view.ZNear;
        camera.Far = view.ZFar;
        View = view;
        foreach (var modifier in modifiers)
        {
            if (modifier is not Component { Active: true } component || component.IsDestroyed) continue;
            modifier.PostCameraSetup(camera, in view);
            if (!Active || _output != camera || camera.IsDestroyed) return;
        }
    }

    [Export] public bool RotateWithGround { get; set; } = true;
    [Export] public bool UseLookControls { get; set; } = true;
    [Export] public float LookSensitivity { get; set; } = 1;
    [Export] public float PitchClamp { get; set; } = 89;
    [Export] public float WalkSpeed { get; set; } = 2.8f;
    [Export] public float RunSpeed { get; set; } = 8.1f;
    [Export] public bool RunByDefault { get; set; }
    [Export] public string AltMoveButton { get; set; } = "run";
    [Export] public string DuckButton { get; set; } = "duck";
    [Export] public float DuckedSpeed { get; set; } = 1.78f;
    [Export] public float DuckedHeight { get; set; } = 0.9144f;
    [Export] public float DuckDuration { get; set; } = 0.4f;
    [Export] public float UnduckDuration { get; set; } = 0.2f;
    [Export] public float JumpSpeed { get; set; } = 4.5f;
    [Export] public float CoyoteTime { get; set; }
    [Export] public bool HoldToJump { get; set; }
    [Export] public float GroundAcceleration { get; set; } = 10;
    [Export] public float Friction { get; set; } = 4;
    [Export] public float StopSpeed { get; set; } = 2.54f;
    [Export] public float BrakePower { get; set; } = 1;
    [Export] public bool EnableAirStrafing { get; set; } = true;
    [Export] public float AirAcceleration { get; set; } = 10;
    [Export] public float AirSpeedCap { get; set; } = 0.762f;

    [Export] public bool EnableFootstepSounds { get; set; } = true;
    [Export] public float FootstepVolume { get; set; } = 1;
    [Export] public string FootstepMixer { get; set; } = "Master";
    /// <summary>Metres per footfall. Zero leaves the cadence to animation callbacks.</summary>
    [Export] public float FootstepDistance { get; set; }

    private float _stride;
    private int _nextFoot;
    private readonly Node?[] _footVoices = new Node?[2];

    private void StopFootsteps()
    {
        _stride = 0;
        _nextFoot = 0;
        for (int i = 0; i < _footVoices.Length; i++)
        {
            if (IsInstanceValid(_footVoices[i])) _footVoices[i]!.QueueFree();
            _footVoices[i] = null;
        }
    }

    // One voice per foot allows both landing sounds to play together and bounds
    // the number of audio nodes even if an asset is mistakenly set to loop.
    private T FootVoice<T>(int foot) where T : Node, new()
    {
        if (_footVoices[foot] is T voice && !voice.IsDestroyed) return voice;
        if (IsInstanceValid(_footVoices[foot])) _footVoices[foot]!.QueueFree();
        var fresh = new T();
        AddChild(fresh, false, InternalMode.Back);
        _footVoices[foot] = fresh;
        return fresh;
    }

    /// <summary>Play a grounded footfall with linear gain. Foot zero is left, one is right.</summary>
    public void PlayFootstepSound(Vector3 worldPosition, float volume, int foot)
    {
        float gain = volume * FootstepVolume;
        if (!Active || !EnableFootstepSounds || foot is < 0 or > 1 || !worldPosition.IsFinite() ||
            !(volume > 0 && gain > 0) || !float.IsFinite(gain) || GroundObject is not { } ground) return;
        var sounds = GroundComponent?.GetComponent<FootstepSurface>() ?? ground.GetComponent<FootstepSurface>();
        var stream = foot == 0 ? sounds?.FootLeft : sounds?.FootRight;
        if (!IsInstanceValid(stream)) return;
        float db = Mathf.LinearToDb(gain);
        if ((View.HasValue && !ThirdPerson) || (Camera == null && Eye is Camera3D { Current: true }))
        {
            var voice = FootVoice<AudioStreamPlayer>(foot);
            voice.Stream = stream;
            voice.Bus = FootstepMixer;
            voice.VolumeDb = db;
            voice.Play();
        }
        else
        {
            var voice = FootVoice<AudioStreamPlayer3D>(foot);
            voice.GlobalPosition = worldPosition;
            voice.Stream = stream;
            voice.Bus = FootstepMixer;
            voice.VolumeDb = db;
            voice.Play();
        }
    }

    /// <summary>Animation event hook using the movement speed attenuation from PlayerController.Footsteps.</summary>
    public void OnFootstepEvent(Vector3 worldPosition, float volume, int foot)
    {
        float scaled = volume * Math.Clamp(WishVelocity.Length() / 10.16f, 0, 1);
        if (scaled > 0.1f) PlayFootstepSound(worldPosition, scaled, foot);
    }

    private void UpdateFootsteps(Vector3 start, float dt, bool grounded, float fall, Vector3 impact)
    {
        if (!EnableFootstepSounds || GroundObject == null)
        {
            _stride = 0;
            return;
        }
        if (!grounded)
        {
            _stride = 0;
            if (fall > 0.0254f)
            {
                float gain = Mathf.Lerp(0.5f, 5, Mathf.Clamp((-impact.Y - 1.27f) / 19.05f, 0, 1));
                PlayFootstepSound(Body.GlobalPosition, gain, 0);
                PlayFootstepSound(Body.GlobalPosition, gain, 1);
            }
            return;
        }
        if (!(FootstepDistance > 0) || WishVelocity.IsZeroApprox()) return;
        var travel = Body.GlobalPosition - start - GroundVelocity * dt;
        _stride += travel.Slide(Vector3.Up).Length();
        if (_stride < FootstepDistance) return;
        _stride %= FootstepDistance;
        OnFootstepEvent(Body.GlobalPosition, 1, _nextFoot);
        _nextFoot ^= 1;
    }

    public BaseChair? Seat { get; private set; }
    public bool IsSitting => Seat != null;
    private uint _seatLayer, _seatMask;
    private Node3D? _seatEye;
    private Transform3D _standingEye;
    private float _seatYaw;

    internal void EnterSeat(BaseChair seat)
    {
        Seat = seat;
        _seatLayer = Body.CollisionLayer;
        _seatMask = Body.CollisionMask;
        Body.CollisionLayer = Body.CollisionMask = 0;
        _seatEye = BaseChair.Live(Eye) && Eye!.GetParent() == Body ? Eye : null;
        if (_seatEye != null)
        {
            _standingEye = _seatEye.Transform;
            _seatEye.Rotation = Vector3.Zero;
        }
        _seatYaw = 0;
        _pivotlessPitch = 0;
        _launched = false;
        _airTime = float.PositiveInfinity;
        _fallDistance = 0;
        ClearGround();
        Ladder?.Reset();
        Swim?.Reset();
        Walk?.Reset();
        FollowSeat(seat);
    }

    private void FollowSeat(BaseChair seat)
    {
        var anchor = seat.Anchor;
        if (!BaseChair.Live(anchor))
        {
            seat.Eject(this);
            return;
        }
        Body.Velocity = WishVelocity = Vector3.Zero;
        var basis = anchor!.GlobalBasis.Orthonormalized() * new Basis(Vector3.Up, Mathf.DegToRad(_seatYaw));
        Body.GlobalTransform = new Transform3D(basis.ScaledLocal(Body.GlobalBasis.Scale), anchor.GlobalPosition);
        if (BaseChair.Live(_seatEye))
            _seatEye!.Position = BaseChair.Live(seat.EyePosition)
                ? Body.ToLocal(seat.EyePosition!.GlobalPosition) : _standingEye.Origin;
    }

    internal void LeaveSeat(Vector3? exit)
    {
        Seat = null;
        _pivotlessPitch = 0;
        Body.CollisionLayer = _seatLayer;
        Body.CollisionMask = _seatMask;
        if (IsInstanceValid(_seatEye)) _seatEye!.Transform = _standingEye;
        _seatEye = null;
        if (exit.HasValue)
        {
            var yaw = Body.GlobalRotation.Y;
            Body.GlobalRotation = new Vector3(0, yaw, 0);
            Body.GlobalPosition = exit.Value;
        }
        PreventGrounding(0.02f);
    }

    public CharacterBody3D Body => (CharacterBody3D)GameObject;
    public Vector3 WishVelocity { get; set; }
    public Vector3 Velocity => Body.Velocity;
    public Vector3 GroundVelocity => IsOnGround ? Body.GetPlatformVelocity() : Vector3.Zero;
    internal MoveModeLadder? Ladder { get; set; }
    public bool IsClimbing => Ladder is { Active: true, ClimbingObject: { } area } && !area.IsDestroyed;
    internal MoveModeSwim? Swim { get; set; }
    public bool IsSwimming => !IsClimbing && Swim is { Active: true } swim &&
        (swim.IsExitingWater || swim.WaterLevel > Math.Clamp(swim.SwimLevel, 0, 1));
    internal MoveModeWalk? Walk { get; set; }
    public bool IsOnGround => !IsSitting && _preventGrounding <= 0 && !IsClimbing && !IsSwimming && !_launched &&
        (Body.IsOnFloor() || Walk is { Active: true, Stepping: true });
    public Vector3 GroundNormal => IsOnGround && Body.IsOnFloor() ? Body.GetFloorNormal() : Vector3.Up;
    public bool IsAirborne => !IsOnGround;
    public bool CanCoyoteJump => IsAirborne && _airTime <= CoyoteTime && CoyoteTime > 0;
    /// <summary>When Eye is unassigned, derive eye height from the current upright capsule.</summary>
    [Export] public bool UseCapsuleEye { get; set; }
    [Export] public float EyeDistanceFromTop { get; set; } = 0.2032f;
    /// <summary>Negative values reuse EyeDistanceFromTop.</summary>
    [Export] public float DuckedEyeDistanceFromTop { get; set; } = -1;

    private float _pivotlessPitch;
    private Node3D? EyePivot => IsInstanceValid(Eye) && Eye != Body ? Eye : null;

    /// <summary>Pitch (positive down) and yaw (positive left) in degrees. Yaw is seat-relative when seated.</summary>
    public Vector2 EyeAngles
    {
        get => new(EyePivot is { } pivot ? -pivot.RotationDegrees.X : _pivotlessPitch,
            IsSitting ? _seatYaw : Body.GlobalRotationDegrees.Y);
        set
        {
            if (!value.IsFinite()) throw new ArgumentOutOfRangeException(nameof(value));
            float pitch;
            if (Seat is { } seat)
            {
                _seatYaw = Mathf.Clamp(value.Y, seat.YawRange.X, seat.YawRange.Y);
                pitch = -Mathf.Clamp(-value.X, seat.PitchRange.X, seat.PitchRange.Y);
            }
            else
            {
                float yawDelta = Mathf.AngleDifference(Body.GlobalRotation.Y, Mathf.DegToRad(value.Y));
                if (yawDelta != 0) Body.GlobalRotate(Vector3.Up, yawDelta);
                float limit = Math.Clamp(PitchClamp, 0, 90);
                pitch = Mathf.Clamp(value.X, -limit, limit);
            }
            if (EyePivot is { } pivot)
            {
                var angles = pivot.RotationDegrees;
                angles.X = -pitch;
                pivot.RotationDegrees = angles;
            }
            else _pivotlessPitch = pitch;
        }
    }

    /// <summary>World-space first-person pose, independent of camera offset and view modifiers.</summary>
    public Transform3D EyeTransform
    {
        get
        {
            if (EyePivot is { } pivot) return pivot.GlobalTransform.Orthonormalized();
            var origin = Body.GlobalPosition;
            if (Seat is { } seat && BaseChair.Live(seat.EyePosition))
                origin = seat.EyePosition!.GlobalPosition;
            else if (UseCapsuleEye && UprightCapsule() is { } capsule)
            {
                float low = DuckedEyeDistanceFromTop < 0 ? EyeDistanceFromTop : DuckedEyeDistanceFromTop;
                float offset = Mathf.Lerp(EyeDistanceFromTop, low, Mathf.SmoothStep(0, 1, _duckFraction));
                origin = _collider!.GlobalPosition + Vector3.Up * (capsule.Height * 0.5f - offset);
            }
            var basis = Body.GlobalBasis.Orthonormalized() * new Basis(Vector3.Right, -Mathf.DegToRad(_pivotlessPitch));
            return new Transform3D(basis, origin);
        }
    }

    public Vector3 EyePosition => EyeTransform.Origin;

    private Node3D? _ground;
    private Node? _groundShape;
    private float _groundYaw;
    private float _preventGrounding;
    private KinematicCollision3D? _snapContact;

    public Node3D? GroundObject => IsOnGround && _ground != null && !_ground.IsDestroyed ? _ground : null;
    public Node? GroundComponent => GroundObject != null && _groundShape != null && !_groundShape.IsDestroyed ? _groundShape : null;
    public bool GroundIsDynamic => GroundObject is RigidBody3D { Freeze: false };
    public PhysicsMaterial? GroundSurface => GroundObject switch
    {
        StaticBody3D floor => floor.PhysicsMaterialOverride,
        RigidBody3D floor => floor.PhysicsMaterialOverride,
        _ => null
    };
    public float GroundFriction => GroundSurface?.Friction ?? (IsOnGround ? 1 : 0);
    public float TimeSinceGrounded { get; private set; }
    public float TimeSinceUngrounded { get; private set; }

    /// <summary>Temporarily suppress floor attachment, snapping, assisted steps and coyote jumps.</summary>
    public void PreventGrounding(float seconds)
    {
        if (!float.IsFinite(seconds) || seconds <= 0) return;
        _preventGrounding = Math.Max(_preventGrounding, seconds);
        _airTime = float.PositiveInfinity;
        Walk?.Reset();
        ClearGround();
    }

    public void RestoreGrounding() => _preventGrounding = 0;

    private void ClearGround()
    {
        _ground = null;
        _groundShape = null;
        TimeSinceUngrounded = 0;
    }

    private void TrackGround(float dt)
    {
        if (!IsOnGround)
        {
            TimeSinceGrounded += dt;
            ClearGround();
            return;
        }
        TimeSinceGrounded = 0;
        TimeSinceUngrounded += dt;

        var body = Body;
        var previous = _ground;
        _ground = null;
        _groundShape = null;
        if (Walk is { Stepping: true } walk)
        {
            _ground = walk.Support;
        }
        else
        {
            // A slide can contain both walls and floor contacts. Match the normal
            // selected by CharacterBody3D instead of assuming the last hit is ground.
            var normal = body.GetFloorNormal();
            float best = 0;
            void Inspect(KinematicCollision3D collision)
            {
                for (int i = 0; i < collision.GetCollisionCount(); i++)
                {
                    var axis = collision.GetNormal(i);
                    float score = normal.Dot(axis);
                    if (axis.Y <= 0 || score <= best || collision.GetCollider(i) is not Node3D support) continue;
                    best = score;
                    _ground = support;
                    _groundShape = collision.GetColliderShape(i) as Node;
                }
            }
            for (int i = body.GetSlideCollisionCount() - 1; i >= 0 && best < 0.9999f; --i)
                Inspect(body.GetSlideCollision(i));
            // Floor snapping doesn't necessarily populate the slide list.
            if (_ground == null)
            {
                _snapContact ??= new KinematicCollision3D();
                if (body.TestMove(body.GlobalTransform, Vector3.Down * 0.02f, _snapContact, body.SafeMargin, true, 4))
                    Inspect(_snapContact);
            }
        }

        if (_ground == null || _ground.IsDestroyed) return;
        float yaw = _ground.GlobalRotation.Y;
        if (RotateWithGround && previous == _ground && !_ground.IsAncestorOf(body) &&
            _ground is CollisionObject3D platform && (platform.CollisionLayer & body.PlatformFloorLayers) != 0)
        {
            float turn = Mathf.AngleDifference(_groundYaw, yaw);
            if (turn != 0) body.GlobalRotate(Vector3.Up, turn);
        }
        _groundYaw = yaw;
    }

    private CollisionShape3D? _collider;
    private CapsuleShape3D? _privateCapsule;
    private float _standingHeight;
    private float _duckFraction;

    public bool IsDucking => _duckFraction > 0;
    public float CurrentHeight => FindCapsule()?.Height ?? 0;

    private CapsuleShape3D? FindCapsule()
    {
        if (!IsInstanceValid(_collider) || _collider!.GetParent() != Body || _collider.Disabled ||
            _collider.Shape is not CapsuleShape3D)
        {
            _collider = Body.GetChildren().OfType<CollisionShape3D>()
                .FirstOrDefault(shape => !shape.Disabled && shape.Shape is CapsuleShape3D);
        }
        return _collider?.Shape as CapsuleShape3D;
    }

    private CapsuleShape3D? UprightCapsule()
    {
        var capsule = FindCapsule();
        if (capsule == null || !_collider!.GlobalBasis.Y.IsEqualApprox(Vector3.Up) ||
            !_collider.GlobalBasis.Scale.IsEqualApprox(Vector3.One) ||
            !Body.GlobalBasis.Y.IsEqualApprox(Vector3.Up)) return null;
        return capsule;
    }

    /// <summary>World-axis bounds relative to the body origin. Height changes keep the capsule base fixed.</summary>
    public Aabb BodyBox(float scale = 1, float heightScale = 1)
    {
        if (!Active) throw new InvalidOperationException("BodyBox needs an active player.");
        var capsule = UprightCapsule() ??
            throw new InvalidOperationException("BodyBox needs an enabled, upright unit-scale capsule.");
        float radius = capsule.Radius * scale;
        float height = capsule.Height * heightScale;
        if (!(radius > 0) || !float.IsFinite(2 * radius)) throw new ArgumentOutOfRangeException(nameof(scale));
        if (!(height > 0) || !float.IsFinite(height)) throw new ArgumentOutOfRangeException(nameof(heightScale));
        var bottom = _collider!.GlobalPosition - Body.GlobalPosition - Vector3.Up * (capsule.Height * 0.5f);
        return new Aabb(bottom - new Vector3(radius, 0, radius), new Vector3(2 * radius, height, 2 * radius));
    }

    /// <summary>Sweep the current posture's box between two world-space body origins, ignoring the player's subtree.</summary>
    public SceneTraceResult TraceBody(Vector3 from, Vector3 to, float scale = 1, float heightScale = 1)
    {
        var bounds = BodyBox(scale, heightScale);
        return Body.GetWorld3D().Trace.Box(bounds, from, to)
            .WithMask(IsSitting ? _seatMask : Body.CollisionMask).IgnoreGameObjectHierarchy(Body).Run();
    }

    /// <summary>Preview the fully standing body origin and test the space needed to stand without changing posture.</summary>
    public bool CanUnduck(out Vector3 newPosition)
    {
        newPosition = default;
        if (!Active || IsSitting || UprightCapsule() is not { } capsule) return false;
        newPosition = Body.GlobalPosition;
        if (!IsDucking) return true;
        float growth = _standingHeight - capsule.Height;
        if (IsAirborne) newPosition -= Vector3.Up * growth;
        return HasExpansionRoom(capsule, growth);
    }

    private bool HasExpansionRoom(CapsuleShape3D capsule, float growth)
    {
        if (growth <= 0) return true;
        // Sweep only the cap that moves. Keep resting contacts with the floor and walls out of the query.
        var axis = IsOnGround ? Vector3.Up : Vector3.Down;
        float skin = Math.Min(0.001f, capsule.Radius * 0.01f);
        var start = _collider!.GlobalPosition + axis * (capsule.Height * 0.5f - capsule.Radius);
        var hit = Body.GetWorld3D().Trace.Sphere(capsule.Radius - skin, start, start + axis * (growth + skin))
            .WithMask(Body.CollisionMask).IgnoreGameObjectHierarchy(Body).Run();
        return !hit.Hit && !hit.StartedSolid;
    }

    /// <summary>Immediately change posture if the capsule can expand safely. Call during a physics tick.</summary>
    public void UpdateDucking(bool wantsDuck) => ChangePosture(wantsDuck, 1);

    private void ChangePosture(bool wantsDuck, float step)
    {
        if (!Active || IsSitting || (!wantsDuck && !IsDucking) || UprightCapsule() is not { } capsule) return;

        if (!IsDucking) _standingHeight = capsule.Height;
        float low = Math.Clamp(DuckedHeight, 2 * capsule.Radius, _standingHeight);
        float fraction = Mathf.MoveToward(_duckFraction, wantsDuck ? 1 : 0, step);
        float target = Mathf.Lerp(_standingHeight, low, Mathf.SmoothStep(0, 1, fraction));
        float change = target - capsule.Height;
        if (change > 0 && !HasExpansionRoom(capsule, _standingHeight - capsule.Height)) return;
        _duckFraction = fraction;
        if (change == 0) return;
        if (capsule != _privateCapsule)
        {
            // Instanced players may share the same authored shape resource.
            _privateCapsule = (CapsuleShape3D)capsule.Duplicate();
            _collider!.Shape = _privateCapsule;
        }
        _privateCapsule.Height = target;
        _collider!.Position += Vector3.Up * (change * 0.5f);
        if (IsInstanceValid(Eye) && Eye!.GetParent() == Body && Eye != _collider)
            Eye.Position += Vector3.Up * change;
        // Grounded players keep their feet fixed. In the air keep the head fixed instead.
        if (IsAirborne) Body.GlobalPosition -= Vector3.Up * change;
    }

    private bool _launched;
    private bool _jumpHeld;
    private float _airTime;
    private float _fallDistance;

    protected override void OnEnabled()
    {
        if (GameObject is not CharacterBody3D)
        {
            GD.PushWarning("PlayerController needs a CharacterBody3D owner.");
            Enabled = false;
        }
        _airTime = float.PositiveInfinity;
        _fallDistance = 0;
        _jumpHeld = false;
        _preventGrounding = 0;
        TimeSinceGrounded = 0;
        ClearGround();
        Ladder = GameObject.GetComponent<MoveModeLadder>();
        Swim = GameObject.GetComponent<MoveModeSwim>();
        Walk = GameObject.GetComponent<MoveModeWalk>();
    }

    protected override void OnDisabled()
    {
        StopFootsteps();
        Seat?.Eject(this);
        ReleaseCamera();
        base.OnDisabled();
        ClearGround();
        Ladder?.Reset();
        Swim?.Reset();
        Walk?.Reset();
    }

    protected override void OnUpdate()
    {
        if (UseLookControls) ApplyLookInput(GameInput.AnalogLook);
        if (!Active || this.IsDestroyed) return;
        if (Camera != null || _output != null) UpdateCamera();
    }

    /// <summary>Run one raw look delta through sensitivity and gameplay modifiers, even under manual input.</summary>
    public void ApplyLookInput(Vector2 input)
    {
        if (!Active || !input.IsFinite()) return;
        var delta = input * LookSensitivity;
        foreach (var listener in Components.GetAll<IEvents>())
        {
            if (listener is not Component { Active: true } component || component.IsDestroyed) continue;
            listener.OnEyeAngles(ref delta);
            if (!Active || this.IsDestroyed || GameObject.IsDestroyed || !delta.IsFinite()) return;
        }
        if (delta == Vector2.Zero) return;
        var angles = EyeAngles + delta;
        if (angles.IsFinite()) EyeAngles = angles;
    }

    /// <summary>Attempt a normal jump from the floor or within the coyote window.</summary>
    public bool TryJump()
    {
        if (IsSitting) return false;
        if (Active && IsClimbing)
        {
            Jump(Ladder!.ClimbingRotation.Z * 5.08f);
            return true;
        }
        if (!Active || JumpSpeed <= 0 || (!IsOnGround && !CanCoyoteJump)) return false;
        Jump(Vector3.Up * JumpSpeed);
        return true;
    }

    /// <summary>Launch along a world-space vector, preserving perpendicular momentum.</summary>
    public void Jump(Vector3 velocity)
    {
        if (!Active || IsSitting || !velocity.IsFinite() || velocity.IsZeroApprox()) return;
        if (IsClimbing) Ladder!.Detach();
        Walk?.Reset();
        var direction = velocity.Normalized();
        Body.Velocity = Body.Velocity.Slide(direction) + velocity;
        _launched = true;
        ClearGround();
        _airTime = float.PositiveInfinity;
        _fallDistance = 0;
        IEvents.PostToGameObject(GameObject, static listener => listener.OnJumped());
    }

    private void UpdateAutomaticUse()
    {
        // Preserve existing scenes that already drive use through a sibling controller.
        if (Automatic)
        {
            if (UseInputControls && GameObject.GetComponent<PressController>() == null) UpdateLookAt();
            else ResetInteraction();
        }
    }

    private Vector3 Accelerate(Vector3 horizontal, float dt)
    {
        if (IsOnGround)
        {
            float speed = horizontal.Length();
            float drop = Math.Max(speed, StopSpeed) * Math.Max(0, Friction) * Math.Clamp(BrakePower, 0, 1) * dt;
            horizontal = horizontal.MoveToward(Vector3.Zero, drop);
        }
        else if (!EnableAirStrafing) return horizontal;

        // Limit the gain along the wish direction, preserving perpendicular momentum.
        var wish = WishVelocity.Slide(Vector3.Up);
        float wishSpeed = wish.Length();
        if (wishSpeed <= 0) return horizontal;
        var direction = wish / wishSpeed;
        float cap = IsOnGround ? wishSpeed : Math.Min(wishSpeed, Math.Max(AirSpeedCap, 0));
        float available = cap - horizontal.Dot(direction);
        if (available <= 0) return horizontal;
        float acceleration = IsOnGround ? GroundAcceleration : AirAcceleration;
        return horizontal + direction * Math.Min(available, Math.Max(0, acceleration) * wishSpeed * dt);
    }

    protected override void OnFixedUpdate()
    {
        float dt = (float)Delta;
        _preventGrounding = Math.Max(0, _preventGrounding - dt);
        if (Seat is { } seat)
        {
            FollowSeat(seat);
            UpdateAutomaticUse();
            return;
        }
        bool surfaced = false;
        if (Ladder != null || Swim != null)
        {
            var collider = FindCapsule() != null ? _collider : null;
            if (Ladder is { Active: true } ladder) ladder.Scan(this, collider);
            if (Swim is { Active: true } swim) surfaced = swim.Scan(this, collider, dt);
            if (IsClimbing || IsSwimming)
            {
                Walk?.Reset();
                _airTime = float.PositiveInfinity;
                _fallDistance = 0;
                _launched = false;
            }
        }
        if (UseInputControls)
        {
            IEvents.PostToGameObject(GameObject, static listener => listener.PreInput());
            if (!Active || GameObject.IsDestroyed) return;
            bool duck = !string.IsNullOrWhiteSpace(DuckButton) && GameInput.Down(DuckButton, false);
            if (!IsSwimming && !string.IsNullOrWhiteSpace(DuckButton))
            {
                float duration = duck ? DuckDuration : UnduckDuration;
                ChangePosture(duck, IsAirborne || duration <= 0 ? 1 : dt / duration);
            }
            bool running = RunByDefault != GameInput.Down(AltMoveButton, false);
            var input = GameInput.AnalogMove.LimitLength();
            bool jump = GameInput.Down("jump", false);
            WishVelocity = IsClimbing ? Ladder!.ClimbInput(this, input) :
                IsSwimming ? Swim!.SwimInput(this, input, jump, duck) :
                input.Rotated(Vector3.Up, Body.GlobalRotation.Y) * Math.Max(0, IsDucking ? DuckedSpeed : running ? RunSpeed : WalkSpeed);
            if (jump && surfaced && JumpSpeed > 0) Jump(Vector3.Up * JumpSpeed);
            else if (jump && !IsSwimming && (!_jumpHeld || (HoldToJump && IsOnGround))) TryJump();
            _jumpHeld = jump;
        }
        if (!Active || GameObject.IsDestroyed) return;
        UpdateAutomaticUse();
        if (IsSitting) return;
        if (!Active || GameObject.IsDestroyed) return;
        var body = Body;
        if (IsClimbing)
        {
            TrackGround(dt);
            body.Velocity = Ladder!.Velocity(this);
            body.MoveAndSlide();
            return;
        }
        if (IsSwimming && IsInstanceValid(_collider))
        {
            TrackGround(dt);
            Swim!.Move(this, _collider!, dt);
            return;
        }
        bool grounded = IsOnGround;
        var horizontal = Accelerate(body.Velocity.Slide(Vector3.Up), dt);
        var gravity = body.GetGravity() * (dt * 0.5f);
        var impact = horizontal + Vector3.Up * body.Velocity.Y + gravity;
        var start = body.GlobalPosition;
        body.Velocity = impact;
        float step = 0;
        if (_preventGrounding > 0)
        {
            float snap = body.FloorSnapLength;
            uint layers = body.PlatformFloorLayers;
            try
            {
                body.FloorSnapLength = 0;
                body.PlatformFloorLayers = 0;
                body.MoveAndSlide();
            }
            finally
            {
                body.FloorSnapLength = snap;
                body.PlatformFloorLayers = layers;
            }
        }
        else if (Walk is { Active: true } walk)
            step = walk.Move(body, FindCapsule() != null ? _collider : null, grounded, dt);
        else
            body.MoveAndSlide();
        // A recovery contact at takeoff can report a floor for one more step.
        // Do not grant another jump while the launch is still ascending.
        _launched = _launched && body.Velocity.Y > 0;
        TrackGround(dt);
        if (!grounded) _fallDistance += Math.Max(0, start.Y - body.GlobalPosition.Y);
        UpdateFootsteps(start, dt, grounded, _fallDistance, impact);
        if (IsOnGround)
        {
            _airTime = 0;
            var distance = _fallDistance;
            _fallDistance = 0;
            if (step != 0)
                IEvents.PostToGameObject(body, listener => listener.OnStep(step));
            if (!grounded && distance > 0.0254f)
                IEvents.PostToGameObject(body, listener => listener.OnLanded(distance, impact));
        }
        else
        {
            _airTime += dt;
            body.Velocity += gravity;
        }
    }
}

/// <summary>World-space origin and normalized forward direction of a use interaction.</summary>
public readonly record struct PressRay(Vector3 Position, Vector3 Forward);

/// <summary>Use nearby pressables with a Box3D trace from Eye or the owner's negative Z axis.</summary>
public sealed partial class PressController : PressControllerBase
{
    protected override void OnFixedUpdate()
    {
        if (Automatic) UpdateLookAt();
    }
}

/// <summary>Shared targeting and hold state for player and standalone use interactions.</summary>
public abstract partial class PressControllerBase : Component
{
    [Export] public Node3D? Eye { get; set; }
    [Export] public float ReachLength { get; set; } = 2;
    [Export] public float AimRadius { get; set; } = 0.1f;
    [Export] public string UseButton { get; set; } = "use";
    [Export] public bool EnablePressing { get; set; } = true;
    [Export] public bool Automatic { get; set; } = true;
    public Component? Hovered { get; private set; }
    public Component? Pressed { get; private set; }
    public List<IPressable.Tooltip> Tooltips { get; } = new();

    private bool _wasDown;
    private PressRay? _ray;
    private Node3D? _hitNode;
    private Vector3 _localHit;
    private readonly HashSet<Component> _seen = new();

    private IPressable.Event Interaction => new(this, _ray);
    private static bool Available(Component? target) => target is { Active: true } &&
        !target.IsDestroyed && !target.GameObject.IsDestroyed;

    private float Reach => this is PlayerController player
        ? ReachLength * Mathf.Abs(player.Body.GlobalBasis.Scale.Z) : ReachLength;

    public void UpdateLookAt() =>
        UpdateLookAt(!string.IsNullOrWhiteSpace(UseButton) && GameInput.Down(UseButton, complainOnMissing: false));

    /// <summary>Call once per physics tick with Automatic off to provide custom input.</summary>
    public void UpdateLookAt(bool useDown)
    {
        var eye = Eye ?? GameObject as Node3D;
        if (!Active || !EnablePressing || !IsInstanceValid(eye) || !eye!.IsInsideTree() || eye.IsQueuedForDeletion())
        {
            ResetInteraction();
            return;
        }

        bool start = useDown && !_wasDown;
        _wasDown = useDown;
        Tooltips.Clear();
        var pose = this is PlayerController player ? player.EyeTransform : eye.GlobalTransform;
        var ray = new PressRay(pose.Origin, -pose.Basis.Z.Normalized());
        _ray = ray;
        if (Pressed != null)
        {
            var target = Pressed;
            if (useDown && Available(target) && IsInstanceValid(_hitNode) && !_hitNode!.IsDestroyed &&
                _hitNode.IsInsideTree() && ray.Position.DistanceTo(_hitNode.ToGlobal(_localHit)) <= Reach)
            {
                if (target is not IPressable held) return;
                AddTooltip(held, true);
                if (Pressed != target) return;
                if (Available(target) && held.Pressing(Interaction) && Available(target)) return;
            }
            if (Pressed == target) StopPressing();
            return;
        }

        var next = FindTarget(eye.GetWorld3D(), ray);
        if (!Active) return;
        if (next != Hovered)
        {
            ClearHover();
            if (!Active) return;
            if (Available(next))
            {
                Hovered = next;
                next!.TreeExiting += TargetExiting;
                (next as IPressable)?.Hover(Interaction);
            }
        }
        if (Hovered is IPressable hovered && Available(Hovered)) hovered.Look(Interaction);
        if (start && Active && Pressed == null) StartPressing(Hovered);
    }

    private Component? FindTarget(World3D world, PressRay ray)
    {
        _seen.Clear();
        float reach = Reach;
        if (!float.IsFinite(reach) || reach <= 0) return null;
        for (int pass = 0; pass < 3; pass++)
        {
            float radius = pass == 0 ? 0 : AimRadius * pass / 2;
            if (pass > 0 && (!float.IsFinite(radius) || radius <= 0 || radius >= reach)) break;
            var trace = world.Trace.Ray(ray.Position, ray.Position + ray.Forward * (reach - radius))
                .IgnoreGameObjectHierarchy(GameObject).HitTriggers();
            if (radius > 0) trace = trace.Radius(radius);
            foreach (var hit in trace.RunAll())
            {
                if (hit.GameObject is Node3D collider && !collider.IsDestroyed)
                {
                    if (this is PlayerController)
                    {
                        Component? selected = null;
                        PlayerController.IEvents.PostToGameObject(GameObject, listener =>
                            selected = listener.GetUsableComponent(collider) ?? selected);
                        if (!Active || collider.IsDestroyed) return null;
                        if (Available(selected))
                        {
                            if (selected is IPressable custom)
                            {
                                bool canPress = custom.CanPress(Interaction);
                                if (!Available(selected)) return null;
                                AddTooltip(custom, canPress);
                                if (!canPress || !Available(selected) || collider.IsDestroyed) return null;
                            }
                            _hitNode = collider;
                            _localHit = collider.ToLocal(hit.HitPosition);
                            return selected;
                        }
                    }
                    foreach (var pressable in collider.GetComponentsInParent<IPressable>())
                    {
                        if (pressable is not Component target || !_seen.Add(target) || !Available(target)) continue;
                        bool canPress = pressable.CanPress(Interaction);
                        if (!Available(target)) continue;
                        AddTooltip(pressable, canPress);
                        if (!canPress || !Available(target) || collider.IsDestroyed) continue;
                        _hitNode = collider;
                        _localHit = collider.ToLocal(hit.HitPosition);
                        return target;
                    }
                }
                // Keep the front of the assist sphere in front of the ray's first solid hit.
                if (hit.IsTrigger) continue;
                if (pass == 0) reach = hit.Distance;
                break;
            }
        }
        return null;
    }

    private void AddTooltip(IPressable target, bool enabled)
    {
        if (target.GetTooltip(Interaction) is { } tip)
            Tooltips.Add(tip with { Enabled = enabled && tip.Enabled, Pressable = target });
    }

    private bool FailPressing()
    {
        if (this is PlayerController player && Active)
        {
            player.Seat?.AskToLeave(player);
            PlayerController.IEvents.PostToGameObject(GameObject, static listener => listener.FailPressing());
        }
        return false;
    }

    public bool StartPressing(Component? target)
    {
        StopPressing();
        if (!Active || !EnablePressing || Pressed != null) return false;
        if (target == null || !Available(target)) return FailPressing();
        var action = target as IPressable;
        if (action == null ? this is not PlayerController : !action.CanPress(Interaction)) return FailPressing();
        if (target != Hovered)
        {
            ClearHover();
            Tooltips.Clear();
        }
        if (!Active || Pressed != null || !Available(target)) return false;
        if (action != null && !action.Press(Interaction)) return FailPressing();
        // Pickup is a one-shot interaction. The item may already be holstered or consumed.
        if (action is BaseInventoryItem)
        {
            ClearHover();
            Tooltips.Clear();
            return true;
        }
        if (!Active || Pressed != null || !Available(target))
        {
            if (IsInstanceValid(target)) action?.Release(Interaction);
            return false;
        }
        if (target != Hovered)
        {
            _hitNode = target.GameObject as Node3D;
            _localHit = default;
            target.TreeExiting += TargetExiting;
        }
        Pressed = target;
        if (this is PlayerController)
            PlayerController.IEvents.PostToGameObject(GameObject, listener => listener.StartPressing(target));
        return Pressed == target;
    }

    public void StopPressing()
    {
        var previous = Pressed;
        Pressed = null;
        if (!IsInstanceValid(previous)) return;
        if (previous != Hovered) previous!.TreeExiting -= TargetExiting;
        if (this is PlayerController)
            PlayerController.IEvents.PostToGameObject(GameObject, listener => listener.StopPressing(previous!));
        if (IsInstanceValid(previous)) (previous as IPressable)?.Release(Interaction);
    }

    private void ClearHover()
    {
        var previous = Hovered;
        Hovered = null;
        if (!IsInstanceValid(previous)) return;
        previous!.TreeExiting -= TargetExiting;
        (previous as IPressable)?.Blur(Interaction);
    }

    private void TargetExiting()
    {
        StopPressing();
        ClearHover();
        Tooltips.Clear();
    }

    protected void ResetInteraction()
    {
        TargetExiting();
        _wasDown = false;
        _ray = null;
        _hitNode = null;
        _seen.Clear();
    }

    protected override void OnDisabled() => ResetInteraction();
}

/// <summary>Forward native area overlaps to active listeners on this owner and its descendants.</summary>
public sealed partial class Trigger : Component
{
    private readonly HashSet<Node> _touching = new();
    private Node? _area;

    public IEnumerable<Node> Touching => _touching.Where(static n => !n.IsDestroyed).ToArray();

    protected override void OnEnabled()
    {
        _area = GameObject;
        switch (_area)
        {
            case Area2D flat:
                AddToGroup("iron_trigger_2d");
                flat.BodyEntered += Enter;
                flat.BodyExited += Exit;
                flat.AreaEntered += Enter;
                flat.AreaExited += Exit;
                if (flat.Monitoring)
                {
                    _touching.UnionWith(flat.GetOverlappingBodies());
                    _touching.UnionWith(flat.GetOverlappingAreas());
                }
                break;
            case Area3D spatial:
                spatial.BodyEntered += Enter;
                spatial.BodyExited += Exit;
                spatial.AreaEntered += Enter;
                spatial.AreaExited += Exit;
                if (spatial.Monitoring)
                {
                    _touching.UnionWith(spatial.GetOverlappingBodies());
                    _touching.UnionWith(spatial.GetOverlappingAreas());
                }
                break;
            default:
                GD.PushWarning("Attach Trigger to an Area2D or Area3D.");
                break;
        }
    }

    protected override void OnDisabled()
    {
        switch (_area)
        {
            case Area2D flat:
                RemoveFromGroup("iron_trigger_2d");
                flat.BodyEntered -= Enter;
                flat.BodyExited -= Exit;
                flat.AreaEntered -= Enter;
                flat.AreaExited -= Exit;
                break;
            case Area3D spatial:
                spatial.BodyEntered -= Enter;
                spatial.BodyExited -= Exit;
                spatial.AreaEntered -= Enter;
                spatial.AreaExited -= Exit;
                break;
        }
        _area = null;
        _touching.Clear();
    }

    // Imported sensors deliver both sides from the shared Box3D snapshot instead.
    private bool Imported => _area is Area3D area && area.IsInGroup("sbox_trigger");

    protected override void OnFixedUpdate()
    {
        if (_area is not { } area || Imported) return;
        foreach (var other in Touching)
            area.RunEvent<ITriggerListener>(listener => listener.OnTriggerStay(area, other));
    }

    private void Enter(Node other)
    {
        if (_area is { } area && !area.IsDestroyed && !other.IsDestroyed && _touching.Add(other) && !Imported)
            area.RunEvent<ITriggerListener>(listener => listener.OnTriggerEnter(area, other));
    }

    private void Exit(Node other)
    {
        if (_touching.Remove(other) && !Imported && _area is { } area && !area.IsDestroyed && IsInstanceValid(other))
            area.RunEvent<ITriggerListener>(listener => listener.OnTriggerExit(area, other));
    }
}

/// <summary>Host-only periodic damage to distinct active damageables in a trigger.</summary>
public sealed partial class TriggerHurt : Component
{
    [RequireComponent] public Trigger Trigger { get; private set; } = null!;
    [Export] public float Damage { get; set; } = 10;
    [Export] public float Rate { get; set; } = 1;
    public TagSet DamageTags { get; set; } = new();
    public TagSet Include { get; set; } = new();
    public TagSet Exclude { get; set; } = new();
    private double _elapsed;

    protected override void OnFixedUpdate()
    {
        if (!global::Iron.Networking.Networking.IsHost || Trigger.IsDestroyed || !Trigger.Active) return;
        _elapsed += Delta;
        if (_elapsed < Rate) return;

        var origin = GameObject switch
        {
            Node3D spatial => spatial.GlobalPosition,
            Node2D flat => new Vector3(flat.GlobalPosition.X, flat.GlobalPosition.Y, 0),
            _ => Vector3.Zero
        };
        // Several hitboxes may share an owner. Snapshot before callbacks can remove targets.
        var targets = Trigger.Touching.SelectMany(node => node.GetComponentsInParent<IDamageable>()).Distinct().ToArray();
        foreach (var target in targets)
        {
            if (target is not Component component || component.IsDestroyed || !component.Active ||
                component.GameObject.IsDestroyed) continue;
            var tags = component.GameObject.Tags;
            if ((!Exclude.IsEmpty && tags.HasAny(Exclude)) || (!Include.IsEmpty && !tags.HasAny(Include))) continue;
            var hit = new DamageInfo(Damage, GameObject, null, null) { Origin = origin, Position = origin };
            hit.Tags.Add(DamageTags);
            _elapsed = 0;
            target.OnDamage(hit);
        }
    }
}

/// <summary>Bridge a native particle, audio or animation node to TemporaryEffect lifetime tracking.</summary>
public sealed partial class NativeEffect : Component, Component.ITemporaryEffect
{
    private double _tail;

    /// <summary>Attach one tracker per supported node in the current subtree, including disabled nodes.</summary>
    public static void TrackHierarchy(Node root)
    {
        foreach (var node in root.GetAllObjects(false))
        {
            if (node is CpuParticles2D or CpuParticles3D or GpuParticles2D or GpuParticles3D or
                AudioStreamPlayer or AudioStreamPlayer2D or AudioStreamPlayer3D or AnimationPlayer)
                node.GetOrAddComponent<NativeEffect>();
        }
    }

    public bool IsActive => GameObject switch
    {
        CpuParticles2D p => p.IsVisibleInTree() && (p.Emitting || p.IsProcessingInternal()),
        CpuParticles3D p => p.IsVisibleInTree() && (p.Emitting || p.IsProcessingInternal()),
        GpuParticles2D p => p.IsVisibleInTree() && (p.Emitting || (p.OneShot && p.IsProcessingInternal()) || _tail > 0),
        GpuParticles3D p => p.IsVisibleInTree() && (p.Emitting || (p.OneShot && p.IsProcessingInternal()) || _tail > 0),
        AudioStreamPlayer player => player.Playing,
        AudioStreamPlayer2D player => player.Playing,
        AudioStreamPlayer3D player => player.Playing,
        AnimationPlayer player => player.IsPlaying(),
        _ => false
    };

    // GPU loop shutdown has no Finished signal. Reserve one scaled particle lifetime
    // for the last emission, without a synchronous renderer query every frame.
    protected override void OnUpdate()
    {
        switch (GameObject)
        {
            case GpuParticles2D p:
                UpdateTail(p.Emitting, p.OneShot, p.Lifetime, p.SpeedScale);
                break;
            case GpuParticles3D p:
                UpdateTail(p.Emitting, p.OneShot, p.Lifetime, p.SpeedScale);
                break;
        }
    }

    private void UpdateTail(bool emitting, bool oneShot, double lifetime, double speed)
    {
        if (oneShot) _tail = 0;
        else if (emitting) _tail = lifetime;
        else _tail = Math.Max(0, _tail - Delta * speed);
    }

    private static bool Loops(AudioStream? stream) => stream switch
    {
        AudioStreamWav wav => wav.LoopMode != AudioStreamWav.LoopModeEnum.Disabled,
        AudioStreamMP3 mp3 => mp3.Loop,
        AudioStreamOggVorbis ogg => ogg.Loop,
        AudioStreamPlaylist playlist => playlist.Loop,
        _ => false
    };

    /// <summary>Stop looping players locally and let one-shot effects finish on their own.</summary>
    public void DisableLooping()
    {
        switch (GameObject)
        {
            case CpuParticles2D { OneShot: false, Emitting: true } p:
                p.Emitting = false;
                break;
            case CpuParticles3D { OneShot: false, Emitting: true } p:
                p.Emitting = false;
                break;
            case GpuParticles2D { OneShot: false, Emitting: true } p:
                _tail = p.Lifetime;
                p.Emitting = false;
                break;
            case GpuParticles3D { OneShot: false, Emitting: true } p:
                _tail = p.Lifetime;
                p.Emitting = false;
                break;
            case AudioStreamPlayer player when Loops(player.Stream):
                player.Stop();
                break;
            case AudioStreamPlayer2D player when Loops(player.Stream):
                player.Stop();
                break;
            case AudioStreamPlayer3D player when Loops(player.Stream):
                player.Stop();
                break;
            case AnimationPlayer player when player.IsPlaying() &&
                player.GetAnimation(player.CurrentAnimation).LoopMode != Animation.LoopModeEnum.None:
                player.Stop(keepState: true);
                break;
        }
    }
}

/// <summary>Remove an effect owner after its timer expires and its active effects finish.</summary>
public sealed partial class TemporaryEffect : Component
{
    [Export] public float DestroyAfterSeconds { get; set; } = 1f;
    [Export] public bool WaitForChildEffects { get; set; } = true;
    [Export] public bool BecomeOrphan { get; set; }
    private double _elapsed;

    protected override void OnEnabled() => _elapsed = 0;

    protected override void OnUpdate()
    {
        _elapsed += Delta;
        if (_elapsed <= DestroyAfterSeconds || GameObject.IsDestroyed) return;
        if (WaitForChildEffects && Components.HasActiveEffects()) return;
        DestroyGameObject();
    }

    public override void OnParentDestroy()
    {
        if (BecomeOrphan && Scene?.CurrentScene is { } scene && !scene.IsDestroyed)
            CreateOrphans(GameObject);
    }

    public static void CreateOrphans(Node gameObject, bool disableLooping = true)
    {
        foreach (var effect in gameObject.GetComponentsInChildren<TemporaryEffect>())
        {
            if (!IsInstanceValid(effect) || effect.IsQueuedForDeletion() || effect.GameObject.IsDestroyed) continue;
            effect.GameObject.SetParent(null);
            if (disableLooping) ITemporaryEffect.DisableLoopingEffects(effect.GameObject);
        }
    }
}

/// <summary>Searches scene children directly. Removed components and queued deletions are excluded.</summary>
public readonly struct ComponentList
{
    private readonly Node _owner;
    public ComponentList(Node owner) => _owner = owner ?? throw new ArgumentNullException(nameof(owner));
    public int Count => Enumerate<Component>(FindMode.EverythingInSelf).Count();

    public T Create<T>(bool startEnabled = true) where T : Component, new()
    {
        if (_owner.IsQueuedForDeletion()) throw new InvalidOperationException("Cannot attach to a deleted node.");
        var component = new T { Enabled = startEnabled };
        Attach(component);
        return component;
    }

    internal void Attach(Component component)
    {
        _owner.AddChild(component);
        if (component.GetParent() != _owner)
        {
            component.Free();
            throw new InvalidOperationException("Cannot attach a component during a locked scene change.");
        }
    }

    private IEnumerable<Node> Owners(FindMode mode)
    {
        if ((mode & FindMode.InSelf) != 0) yield return _owner;
        if ((mode & (FindMode.InChildren | FindMode.InDescendants)) != 0)
            foreach (var node in GameplayExtensions.Descendants(_owner, (mode & FindMode.InDescendants) != 0))
                yield return node;
        if ((mode & (FindMode.InParent | FindMode.InAncestors)) != 0)
        {
            for (var node = _owner.GetParent(); node != null; node = node.GetParent())
            {
                yield return node;
                if ((mode & FindMode.InAncestors) == 0) break;
            }
        }
    }

    private IEnumerable<T> Enumerate<T>(FindMode mode)
    {
        if (!GodotObject.IsInstanceValid(_owner) || _owner.IsQueuedForDeletion()) yield break;
        const FindMode states = FindMode.Enabled | FindMode.Disabled;
        // Upstream treats neither state flag the same as both.
        if ((mode & states) == 0) mode |= states;
        foreach (var owner in Owners(mode))
        {
            if (owner.IsQueuedForDeletion()) continue;
            for (int i = 0; i < owner.GetChildCount(); ++i)
            {
                if (owner.GetChild(i) is not Component component || component.IsQueuedForDeletion()) continue;
                if ((mode & (component.Active ? FindMode.Enabled : FindMode.Disabled)) == 0) continue;
                if (component is T match) yield return match;
            }
        }
    }

    internal bool HasActiveEffects() =>
        Enumerate<Component.ITemporaryEffect>(FindMode.EnabledInSelfAndDescendants).Any(effect => effect.IsActive);

    internal void Execute<T>(Action<T> action, FindMode find, bool scene = false)
    {
        ArgumentNullException.ThrowIfNull(action);
        const FindMode states = FindMode.Enabled | FindMode.Disabled;
        var filter = find & states;
        // Callbacks may add, disable, remove or destroy other receivers.
        var receivers = new List<Component>();
        List<Component>? inactive = null;
        foreach (var component in Enumerate<Component>(find | states))
        {
            if (component is not T) continue;
            if (filter != 0 && (filter & (component.Active ? FindMode.Enabled : FindMode.Disabled)) == 0) continue;
            if (scene && !component.Active) (inactive ??= new()).Add(component);
            else receivers.Add(component);
        }
        if (inactive != null) receivers.AddRange(inactive);
        foreach (var component in receivers)
        {
            if (!GodotObject.IsInstanceValid(component) || component.IsQueuedForDeletion() ||
                component.GameObject is not { } owner || owner.IsQueuedForDeletion()) continue;
            try { action((T)(object)component); }
            catch (Exception error) when (scene) { GD.PushWarning(error.ToString()); }
        }
    }

    /// <summary>Snapshot matches so adding or removing siblings during iteration is safe.</summary>
    public IEnumerable<T> GetAll<T>(FindMode mode = FindMode.EnabledInSelfAndDescendants) =>
        Enumerate<T>(mode).ToArray();
    public Component? Get(Type type, FindMode find = FindMode.EnabledInSelf) =>
        Enumerate<Component>(find).FirstOrDefault(type.IsInstanceOfType);
    public IEnumerable<Component> GetAll(Type type, FindMode find) =>
        Enumerate<Component>(find).Where(type.IsInstanceOfType).ToArray();
    public Component? FirstOrDefault(Func<Component, bool> value) =>
        Enumerate<Component>(FindMode.EverythingInSelf).FirstOrDefault(value);

    public void ForEach(string name, bool includeDisabled, Action<Component> action) =>
        ForEach<Component>(name, includeDisabled, action);

    public void ForEach<T>(string name, bool includeDisabled, Action<T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var items = Enumerate<Component>(FindMode.EverythingInSelf).ToArray();
        for (int i = items.Length - 1; i >= 0; i--)
        {
            var item = items[i];
            if (!GodotObject.IsInstanceValid(item) || item.IsQueuedForDeletion() || item.GameObject != _owner ||
                _owner.IsQueuedForDeletion() || (!includeDisabled && !item.Active) || item is not T target) continue;
            try { action(target); }
            catch (Exception error) { GD.PushWarning($"Exception calling {name} on {item}: {error}"); }
        }
    }

    /// <summary>Move among sibling components, ignoring ordinary child nodes when counting slots.</summary>
    public void Move(Component baseComponent, int delta)
    {
        var siblings = Enumerate<Component>(FindMode.EverythingInSelf).ToArray();
        int index = Array.IndexOf(siblings, baseComponent);
        if (index < 0) return;
        int target = (int)Math.Clamp((long)index + delta, 0, siblings.Length - 1);
        if (target != index) _owner.MoveChild(baseComponent, siblings[target].GetIndex());
    }

    public IEnumerable<Component> GetAll(FindMode mode = FindMode.EverythingInSelf) => GetAll<Component>(mode);
    public T? Get<T>(FindMode mode) where T : class => Enumerate<T>(mode).FirstOrDefault();
    public T? Get<T>(bool includeDisabled = false) where T : class =>
        Get<T>(includeDisabled ? FindMode.EverythingInSelf : FindMode.EnabledInSelf);
    public bool TryGet<T>(out T? component, FindMode mode = FindMode.EnabledInSelf) where T : class =>
        (component = Get<T>(mode)) != null;
    public T GetOrCreate<T>(FindMode mode = FindMode.EverythingInSelf) where T : Component, new() =>
        Get<T>(mode) ?? Create<T>();

    public T? GetInParent<T>(bool includeDisabled = false) where T : class =>
        Get<T>(FindMode.InParent | (includeDisabled ? 0 : FindMode.Enabled));
    public T? GetInParentOrSelf<T>(bool includeDisabled = false) where T : class =>
        Get<T>(FindMode.InParent | FindMode.InSelf | (includeDisabled ? 0 : FindMode.Enabled));
    public T? GetInAncestors<T>(bool includeDisabled = false) where T : class =>
        Get<T>(FindMode.InAncestors | (includeDisabled ? 0 : FindMode.Enabled));
    public T? GetInAncestorsOrSelf<T>(bool includeDisabled = false) where T : class =>
        Get<T>(FindMode.InAncestors | FindMode.InSelf | (includeDisabled ? 0 : FindMode.Enabled));
    public T? GetInChildren<T>(bool includeDisabled = false) where T : class =>
        Get<T>(FindMode.InChildren | (includeDisabled ? 0 : FindMode.Enabled));
    public T? GetInChildrenOrSelf<T>(bool includeDisabled = false) where T : class =>
        Get<T>(FindMode.InChildren | FindMode.InSelf | (includeDisabled ? 0 : FindMode.Enabled));
    public T? GetInDescendants<T>(bool includeDisabled = false) where T : class =>
        Get<T>(FindMode.InDescendants | (includeDisabled ? 0 : FindMode.Enabled));
    public T? GetInDescendantsOrSelf<T>(bool includeDisabled = false) where T : class =>
        Get<T>(FindMode.InDescendants | FindMode.InSelf | (includeDisabled ? 0 : FindMode.Enabled));
}

/// <summary>Spawn settings. The 3D transform is relative to Parent, which defaults to the current scene.</summary>
public struct CloneConfig
{
    public Transform3D Transform;
    public Node? Parent;
    public bool StartEnabled;
    public string? Name;

    public CloneConfig() : this(Transform3D.Identity) { }

    public CloneConfig(Transform3D transform, Node? parent = null, bool startEnabled = true, string? name = null)
    {
        Transform = transform;
        Parent = parent;
        StartEnabled = startEnabled;
        Name = name;
    }
}

/// <summary>Instantiate a packed scene or duplicate a live node hierarchy using native scene serialization.</summary>
public static class GameObject
{
    /// <summary>Move go beside anchor. Use the named before argument to distinguish Godot's two-argument AddSibling.</summary>
    public static void AddSibling(this Node anchor, Node go, bool before, bool keepWorldPosition = true)
    {
        if (!GameplayExtensions.IsObject(anchor) || anchor == go || anchor.GetParent() is not { } parent ||
            (anchor.IsInsideTree() && anchor.GetTree().CurrentScene == anchor))
            throw new InvalidOperationException("A sibling needs a distinct, parented anchor below the scene.");
        go.SetParent(parent, keepWorldPosition);
        if (anchor.GetParent() != parent || go.GetParent() != parent) return;
        int index = anchor.GetIndex();
        if (go.GetIndex() < index) index--;
        parent.MoveChild(go, before ? index : index + 1);
    }

    public static Node? Clone(string prefabPath, CloneConfig? config = null)
    {
        if (!ResourceLoader.Exists(prefabPath, "PackedScene")) return null;
        return ResourceLoader.Load<PackedScene>(prefabPath)?.Clone(config);
    }

    public static Node? Clone(string prefabPath, Transform3D transform, Node? parent = null,
        bool startEnabled = true, string? name = null) =>
        Clone(prefabPath, new CloneConfig(transform, parent, startEnabled, name));

    public static Node Clone(this PackedScene prefabFile, CloneConfig? config = null)
    {
        if (!GodotObject.IsInstanceValid(prefabFile) || !prefabFile.CanInstantiate())
            throw new InvalidOperationException("The packed scene cannot be instantiated.");
        return Spawn(prefabFile.Instantiate(), config ?? new CloneConfig(), prefab: true);
    }

    public static Node Clone(this PackedScene prefabFile, Transform3D transform, Node? parent = null,
        bool startEnabled = true, string? name = null) =>
        prefabFile.Clone(new CloneConfig(transform, parent, startEnabled, name));

    public static Node Clone(this Node original, in CloneConfig cloneConfig)
    {
        if (!GodotObject.IsInstanceValid(original) || original.IsQueuedForDeletion() || original is Component)
            throw new InvalidOperationException("Clone a live owner node, not a component or deleted node.");
        // Copy the live hierarchy directly, including runtime children absent from the original scene file.
        const Node.DuplicateFlags flags = Node.DuplicateFlags.Signals | Node.DuplicateFlags.Groups | Node.DuplicateFlags.Scripts;
        return Spawn(original.Duplicate((int)flags), cloneConfig, prefab: false);
    }

    public static Node Clone(this Node original, Transform3D transform, Node? parent = null,
        bool startEnabled = true, string? name = null) =>
        original.Clone(new CloneConfig(transform, parent, startEnabled, name));

    public static Node Clone(this Node original) => original.Clone(Transform3D.Identity);
    public static Node Clone(this Node original, Vector3 position) => original.Clone(new Transform3D(Basis.Identity, position));
    public static Node Clone(this Node original, Vector3 position, Quaternion rotation) =>
        original.Clone(new Transform3D(new Basis(rotation), position));
    public static Node Clone(this Node original, Vector3 position, Quaternion rotation, Vector3 scale) =>
        original.Clone(new Transform3D(new Basis(rotation) * Basis.FromScale(scale), position));
    public static Node Clone(this Node original, Node parent, Vector3 position, Quaternion rotation, Vector3 scale) =>
        original.Clone(new Transform3D(new Basis(rotation) * Basis.FromScale(scale), position), parent);

    private static Node Spawn(Node copy, in CloneConfig config, bool prefab)
    {
        if (copy == null) throw new InvalidOperationException("Failed to instantiate the node hierarchy.");
        try
        {
            var parent = config.Parent ?? (Engine.GetMainLoop() as SceneTree)?.CurrentScene;
            if (parent == null || !GodotObject.IsInstanceValid(parent) || parent.IsQueuedForDeletion() || parent is Component)
                throw new InvalidOperationException("A clone needs a valid parent or current scene.");
            if (config.Name != null) copy.Name = config.Name;
            if (copy is Node3D spatial)
            {
                // Live clones inherit scale. Prefabs also preserve their authored position and rotation.
                var transform = config.Transform;
                if (prefab)
                {
                    transform.Origin += spatial.Position;
                    transform.Basis = new Basis(transform.Basis.GetRotationQuaternion() * spatial.Quaternion) *
                        Basis.FromScale(transform.Basis.Scale * spatial.Scale);
                }
                else transform.Basis *= Basis.FromScale(spatial.Scale);
                spatial.Transform = transform;
            }
            else if (config.Transform != Transform3D.Identity)
                throw new InvalidOperationException("A 3D spawn transform requires a Node3D root.");

            if (!config.StartEnabled) copy.ProcessMode = Node.ProcessModeEnum.Disabled;
            else if (copy.ProcessMode == Node.ProcessModeEnum.Disabled) copy.ProcessMode = Node.ProcessModeEnum.Inherit;

            // Native duplication attaches scripts after parenting. Restore dependencies before tree entry.
            foreach (var component in copy.Components.GetAll<Component>(FindMode.EverythingInSelfAndDescendants))
                component.ResolveRequirements();
            parent.AddChild(copy, forceReadableName: true);
            if (copy.GetParent() != parent)
                throw new InvalidOperationException("Cannot spawn while the scene parent is locked.");
            return copy;
        }
        catch
        {
            if (GodotObject.IsInstanceValid(copy) && copy.GetParent() == null) copy.Free();
            throw;
        }
    }
}

public static class GameplayExtensions
{
    /// <summary>Find active components in the current scene by class, base class or interface.</summary>
    public static IEnumerable<T> GetAll<T>(this SceneTree tree)
    {
        if (tree.CurrentScene is not { } root) yield break;
        foreach (var item in root.Components.GetAll<T>())
            yield return item;
    }

    public static void GetAll<T>(this SceneTree tree, List<T> target) => target.AddRange(tree.GetAll<T>());
    public static T? Get<T>(this SceneTree tree) where T : class =>
        tree.CurrentScene?.Components.Get<T>(FindMode.EnabledInSelfAndDescendants);
    public static IEnumerable<T> GetAllComponents<T>(this SceneTree tree) => tree.GetAll<T>();
    public static IEnumerable<Component> GetAllComponents(this SceneTree tree, Type type) =>
        tree.GetAll<Component>().Where(type.IsInstanceOfType);

    /// <summary>Broadcast to the current scene. Only the enabled and disabled flags apply.</summary>
    public static void RunEvent<T>(this SceneTree tree, Action<T> action, FindMode find = FindMode.EnabledInSelfAndDescendants)
    {
        if (tree.CurrentScene is not { } root || root.IsQueuedForDeletion()) return;
        var scope = (find & (FindMode.Enabled | FindMode.Disabled)) | FindMode.InSelf | FindMode.InDescendants;
        root.Components.Execute(action, scope, scene: true);
    }

    // A child callback may destroy the same parent again. Keep the guard only
    // while handling callbacks, then rely on the native deletion queue.
    private static readonly HashSet<Node> Destroying = new();

    private static void DestroyOwner(Node owner, bool immediate)
    {
        if (!GodotObject.IsInstanceValid(owner) || Destroying.Contains(owner)) return;
        var tree = Engine.GetMainLoop() as SceneTree;
        if (owner == tree?.Root || owner == tree?.CurrentScene)
            throw new InvalidOperationException("Use scene transitions to replace the current scene.");
        if (owner.IsQueuedForDeletion())
        {
            if (immediate) owner.Free();
            return;
        }
        if (owner is Component behavior)
        {
            if (immediate) behavior.Free();
            else behavior.Destroy();
            return;
        }

        Destroying.Add(owner);
        try
        {
            // Give each direct child a chance to reparent before descending into
            // the remaining branches. Disabled listeners receive this callback too.
            var children = owner.Children;
            foreach (var child in children)
            {
                if (!IsObject(child) || child.GetParent() != owner) continue;
                child.Components.ForEach(nameof(Component.OnParentDestroy), true, c => c.OnParentDestroy());
            }
            if (!GodotObject.IsInstanceValid(owner)) return;
            foreach (var child in owner.Children)
                if (IsObject(child) && child.GetParent() == owner) DestroyOwner(child, immediate);
            if (!GodotObject.IsInstanceValid(owner)) return;
            if (immediate) owner.Free();
            else owner.QueueFree();
        }
        finally { Destroying.Remove(owner); }
    }

    internal static bool IsObject(Node? node, bool enabledOnly = false) =>
        node is not null and not Component && GodotObject.IsInstanceValid(node) && !node.IsQueuedForDeletion() &&
        (!enabledOnly || node.ProcessMode != Node.ProcessModeEnum.Disabled);

    // Use the same depth-first owner order for object traversal and component queries.
    internal static IEnumerable<Node> Descendants(Node parent, bool recursive, bool enabledOnly = false)
    {
        Stack<(Node Parent, int Next)>? ancestors = null;
        int index = 0;
        while (true)
        {
            if (index >= parent.GetChildCount())
            {
                if (ancestors == null || !ancestors.TryPop(out var previous)) yield break;
                (parent, index) = previous;
                continue;
            }
            var child = parent.GetChild(index++);
            if (!IsObject(child, enabledOnly)) continue;
            yield return child;
            if (!recursive || child.GetChildCount() == 0) continue;
            (ancestors ??= new()).Push((parent, index));
            parent = child;
            index = 0;
        }
    }

    extension(Node node)
    {
        /// <summary>True during gameplay destruction, while queued for deletion, or after native deletion.</summary>
        public bool IsDestroyed => !GodotObject.IsInstanceValid(node) || node.IsQueuedForDeletion() || Destroying.Contains(node);

        /// <summary>Notify child components and schedule deletion at the end of the frame.</summary>
        public void Destroy() => DestroyOwner(node, immediate: false);

        /// <summary>Notify child components and free the hierarchy now. Only use while the tree is unlocked.</summary>
        public void DestroyImmediate() => DestroyOwner(node, immediate: true);

        /// <summary>Assign a parent without changing the local transform. Null selects the current scene.</summary>
        public Node? Parent
        {
            get => node.GetParent();
            set => node.SetParent(value, keepWorldPosition: false);
        }

        /// <summary>Change owner hierarchy, preserving world transform by default for live 2D and 3D nodes.</summary>
        public void SetParent(Node? value, bool keepWorldPosition = true)
        {
            var tree = Engine.GetMainLoop() as SceneTree;
            var parent = value ?? tree?.CurrentScene;
            if (!IsObject(node) || parent == null || !IsObject(parent) || node == tree?.Root ||
                node == tree?.CurrentScene || node == parent || node.IsAncestorOf(parent))
                throw new InvalidOperationException("Invalid game object or cyclic parent change.");
            if (keepWorldPosition && (!parent.IsInsideTree() || (node.GetParent() != null && !node.IsInsideTree())))
                throw new InvalidOperationException("Use keepWorldPosition: false for detached hierarchies.");
            Component.MoveOwner(node, parent, keepWorldPosition);
        }

        /// <summary>Whether the object is a direct child of the current scene.</summary>
        public bool IsRoot => IsObject(node) && node.IsInsideTree() &&
            node.GetTree().CurrentScene is { } scene && node.GetParent() == scene;

        /// <summary>The highest object below the current scene, or null outside that hierarchy.</summary>
        public Node? Root
        {
            get
            {
                if (!IsObject(node) || !node.IsInsideTree() || node.GetTree().CurrentScene is not { } scene) return null;
                for (Node? current = node; current != null && current != scene; current = current.GetParent())
                {
                    if (!IsObject(current)) return null;
                    if (current.GetParent() == scene) return current;
                }
                return null;
            }
        }

        public IReadOnlyList<Node> Children => IsObject(node) ? Descendants(node, false).ToArray() : [];

        /// <summary>True when ancestor is this object or one of its parents.</summary>
        public bool IsAncestor(Node? ancestor) => IsObject(node) && IsObject(ancestor) &&
            (node == ancestor || ancestor!.IsAncestorOf(node));

        /// <summary>True when descendant is this object or one of its descendants.</summary>
        public bool IsDescendant(Node? descendant) => IsObject(node) && IsObject(descendant) &&
            (node == descendant || node.IsAncestorOf(descendant!));

        public Node? GetNextSibling(bool enabledOnly)
        {
            if (!IsObject(node) || node.GetParent() is not { } parent) return null;
            for (int i = node.GetIndex() + 1; i < parent.GetChildCount(); i++)
            {
                var sibling = parent.GetChild(i);
                if (IsObject(sibling, enabledOnly)) return sibling;
            }
            return null;
        }

        /// <summary>Yield self, then snapshot descendants in depth-first order, optionally pruning disabled branches.</summary>
        public IEnumerable<Node> GetAllObjects(bool enabled)
        {
            if (!IsObject(node, enabled)) yield break;
            yield return node;
            if (!IsObject(node)) yield break;
            var snapshot = Descendants(node, true, enabled).ToArray();
            foreach (var child in snapshot)
                if (IsObject(child)) yield return child;
        }

        public ComponentList Components => new(node is Component component ? component.GameObject : node);
        public void RunEvent<T>(Action<T> action, FindMode find = FindMode.EnabledInSelfAndDescendants) =>
            node.Components.Execute(action, find);
        public T AddComponent<T>(bool startEnabled = true) where T : Component, new() =>
            node.Components.Create<T>(startEnabled);
        public T GetOrAddComponent<T>(bool startEnabled = true) where T : Component, new() =>
            node.Components.Get<T>(true) ?? node.AddComponent<T>(startEnabled);
        public T? GetComponent<T>(bool includeDisabled = false) where T : class =>
            node.Components.Get<T>(includeDisabled);
        public IEnumerable<T> GetComponents<T>(bool includeDisabled = false) =>
            node.Components.GetAll<T>(includeDisabled ? FindMode.EverythingInSelf : FindMode.EnabledInSelf);
        public IEnumerable<T> GetComponentsInChildren<T>(bool includeDisabled = false, bool includeSelf = true) =>
            node.Components.GetAll<T>(Scope(FindMode.InDescendants, includeDisabled, includeSelf));
        public T? GetComponentInChildren<T>(bool includeDisabled = false, bool includeSelf = true) where T : class =>
            node.GetComponentsInChildren<T>(includeDisabled, includeSelf).FirstOrDefault();
        public IEnumerable<T> GetComponentsInParent<T>(bool includeDisabled = false, bool includeSelf = true) =>
            node.Components.GetAll<T>(Scope(FindMode.InAncestors, includeDisabled, includeSelf));
        public T? GetComponentInParent<T>(bool includeDisabled = false, bool includeSelf = true) where T : class =>
            node.GetComponentsInParent<T>(includeDisabled, includeSelf).FirstOrDefault();
    }

    private static FindMode Scope(FindMode mode, bool disabled, bool self) =>
        mode | FindMode.Enabled | (disabled ? FindMode.Disabled : 0) | (self ? FindMode.InSelf : 0);
}

/// <summary>Script-driven Y-up character mover. Call Move in a physics tick after updating velocity.</summary>
public sealed partial class CharacterController : Component
{
    public CharacterBody3D Body => (CharacterBody3D)GameObject;
    [Export] public float Acceleration { get; set; } = 10;
    [Export] public float Bounciness { get; set; } = 0.3f;
    [Export] public float GroundAngle { get; set; } = 45;
    [Export] public float StepHeight { get; set; } = 0.4572f;
    [Export] public CollisionShape3D? Collider { get; set; }
    [Export] public MoveModeWalk? Walk { get; set; }
    public Vector3 Velocity { get => Body.Velocity; set => Body.Velocity = value; }
    public bool IsOnGround { get; private set; }
    public Node3D? GroundObject { get; private set; }
    public Aabb BoundingBox => Collider?.Shape is CapsuleShape3D capsule
        ? new(new Vector3(-capsule.Radius, 0, -capsule.Radius), new Vector3(2 * capsule.Radius, capsule.Height, 2 * capsule.Radius))
        : default;

    public void Accelerate(Vector3 wish)
    {
        float speed = wish.Length();
        if (speed <= 0) return;
        Vector3 direction = wish / speed;
        float room = speed - Velocity.Dot(direction);
        if (room > 0) Velocity += direction * Math.Min(room, speed * Math.Max(0, Acceleration) * (float)GetPhysicsProcessDeltaTime());
    }

    public void ApplyFriction(float frictionAmount, float stopSpeed = 3.556f)
    {
        float speed = Velocity.Length();
        if (speed <= 0) return;
        float drop = Math.Max(speed, stopSpeed) * Math.Max(0, frictionAmount) * (float)GetPhysicsProcessDeltaTime();
        Velocity *= Math.Max(0, 1 - drop / speed);
    }

    public void Punch(Vector3 amount)
    {
        IsOnGround = false;
        GroundObject = null;
        Walk?.Reset();
        Velocity += amount;
    }

    public SceneTraceResult TraceDirection(Vector3 displacement)
    {
        if (Collider?.Shape is not CapsuleShape3D shape) throw new InvalidOperationException("Character requires a capsule");
        Vector3 start = Collider.GlobalPosition;
        return Body.GetWorld3D().Trace.WithMask(Body.CollisionMask).IgnoreGameObjectHierarchy(Body)
            .Capsule(shape.Height, shape.Radius, start, start + displacement).Run();
    }

    public void MoveTo(Vector3 targetPosition, bool useStep = true)
    {
        Vector3 saved = Velocity;
        try
        {
            Velocity = (targetPosition - Body.GlobalPosition) / (float)GetPhysicsProcessDeltaTime();
            Slide(useStep);
        }
        finally { Velocity = saved; }
    }

    public void Move() => Slide(true);

    private void Slide(bool useStep)
    {
        Vector3 incoming = Velocity;
        Body.FloorMaxAngle = Mathf.DegToRad(Math.Clamp(GroundAngle, 0, 89));
        if (Walk != null && useStep)
        {
            Walk.GroundAngle = GroundAngle;
            Walk.StepUpHeight = Walk.StepDownHeight = Math.Max(0, StepHeight);
            Walk.Move(Body, Collider, IsOnGround && Velocity.Y <= 0, (float)GetPhysicsProcessDeltaTime());
        }
        else
        {
            Walk?.Reset();
            float snap = Body.FloorSnapLength;
            Body.FloorSnapLength = 0;
            try { Body.MoveAndSlide(); }
            finally { Body.FloorSnapLength = snap; }
        }
        // Recovery contacts may still report the floor during takeoff.
        IsOnGround = Body.IsOnFloor() && Velocity.Y <= 40 * SboxScene.MetresPerInch;
        GroundObject = null;
        for (int i = 0; i < Body.GetSlideCollisionCount(); ++i)
        {
            var hit = Body.GetSlideCollision(i);
            Vector3 normal = hit.GetNormal();
            if (normal.Y >= Mathf.Cos(Body.FloorMaxAngle))
            {
                if (IsOnGround) GroundObject = hit.GetCollider() as Node3D;
                continue;
            }
            float speed = -incoming.Dot(normal);
            if (speed > 0) Velocity += normal * speed * Math.Clamp(Bounciness, 0, 1);
            incoming = incoming.Slide(normal);
        }
    }
}
