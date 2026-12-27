// Adapted from Facepunch s&box 41ce7bed, MIT, Copyright (c) 2025 Facepunch Studios Ltd.
// game/addons/benchmark/Code/TestComponents/{CharacterControllerTest,NavMeshTest}.cs
#nullable enable
using Godot;
using System;
using System.Linq;

namespace Iron.Gameplay.Benchmarks;

public static partial class BenchmarkComponents
{
    internal static void RegisterAgents(SboxComponentRegistry registry)
    {
        registry.Register<CharacterControllerTest>("CharacterControllerTest");
        registry.Register<CharacterControllerText>("CharacterControllerText");
        registry.Register<NavMeshTest>("NavMeshTest", static (test, data, scene) =>
        {
            if (data.TryGetProperty("Body", out var reference))
                test.Body = scene.ResolveReference(reference) as SkinnedModelRenderer;
        });
        registry.Register<NavMeshTestText>("NavMeshTestText");
    }
}

/// <summary>Drive a character along a random, gradually turning heading each physics tick.</summary>
public sealed partial class CharacterControllerTest : Component
{
    [RequireComponent] public CharacterController Controller { get; private set; } = null!;
    private float _angle, _speed, _turnRate;

    protected override void OnEnabled()
    {
        _angle = GD.Randf() * 4;
        _speed = (40 + GD.Randf() * 160) * SboxScene.MetresPerInch;
        _turnRate = GD.Randf() * 3 - 1.5f;
    }

    protected override void OnFixedUpdate()
    {
        if (GameObject is not CharacterBody3D || !IsInstanceValid(Controller) || !Controller.Active) return;
        _angle += (float)Delta * _turnRate;
        // Source X points forward, Y points left and Z points up.
        var wish = new Vector3(-MathF.Cos(_angle), 0, -MathF.Sin(_angle)) * _speed;
        var halfGravity = Vector3.Down * (450 * SboxScene.MetresPerInch * (float)Delta);
        if (Controller.IsOnGround)
        {
            Controller.Velocity = Controller.Velocity with { Y = 0 };
            Controller.Accelerate(wish);
            Controller.ApplyFriction(4);
        }
        else
        {
            Controller.Velocity += halfGravity;
            Controller.Accelerate(wish.LimitLength(50 * SboxScene.MetresPerInch));
            Controller.ApplyFriction(0.1f);
        }
        Controller.Move();
        if (Controller.IsOnGround) Controller.Velocity = Controller.Velocity with { Y = 0 };
        else Controller.Velocity += halfGravity;
    }
}

/// <summary>Pick nearby destinations and feed local locomotion speeds into an optional rig.</summary>
public sealed partial class NavMeshTest : Component
{
    [RequireComponent] public NavMeshAgent Agent { get; private set; } = null!;
    [Export] public SkinnedModelRenderer? Body { get; set; }
    private float _remaining;

    private void Navigate(float radius)
    {
        if (GameObject is not Node3D node || !IsInstanceValid(Agent)) return;
        // Rejection sampling gives the same uniform volume distribution as VectorInSphere.
        Vector3 offset;
        do
        {
            offset = new Vector3(GD.Randf(), GD.Randf(), GD.Randf()) * 2 - Vector3.One;
        } while (offset.LengthSquared() > 1);
        Agent.MoveTo(node.GlobalPosition + offset * (radius * SboxScene.MetresPerInch));
    }

    protected override void OnEnabled()
    {
        _remaining = GD.Randf() * 4;
        Navigate(200);
    }

    protected override void OnFixedUpdate()
    {
        if (GameObject is not Node3D node || !IsInstanceValid(Agent) || !Agent.Active) return;
        _remaining -= (float)Delta;
        if (_remaining < 0)
        {
            _remaining = 2 + GD.Randf() * 8;
            Navigate(400);
        }
        if (!IsInstanceValid(Body) || !Body!.Active) return;
        // Animation graph controls retain the authored speeds in inches per second.
        var velocity = Agent.Velocity / SboxScene.MetresPerInch;
        var wish = Agent.WishVelocity;
        var basis = node.GlobalBasis.Orthonormalized();
        var parameters = Body.Animation.Parameters;
        parameters.TrySet("b_grounded", true);
        parameters.TrySet("wish_groundspeed", new Vector2(wish.X, wish.Z).Length() / SboxScene.MetresPerInch);
        parameters.TrySet("move_y", basis.X.Dot(velocity));
        parameters.TrySet("move_x", -basis.Z.Dot(velocity));
        parameters.TrySet("move_z", velocity.Y);
    }
}

internal static class AgentCounter
{
    internal static void Update<T>(Component owner, ref Label3D? label, string suffix) where T : Component
    {
        if (!GodotObject.IsInstanceValid(label) || label!.GetParent() != owner.GameObject)
        {
            label = owner.GameObject.GetChildren().OfType<Label3D>().FirstOrDefault();
            if (label == null)
            {
                label = new Label3D { Name = "Text" };
                owner.GameObject.AddChild(label, true);
            }
        }
        label.Text = $"{owner.GetTree().GetAllComponents<T>().Count()} {suffix}";
    }
}

public sealed partial class CharacterControllerText : Component
{
    private Label3D? _label;
    protected override void OnFixedUpdate() => AgentCounter.Update<CharacterControllerTest>(this, ref _label, "Controllers");
}

public sealed partial class NavMeshTestText : Component
{
    private Label3D? _label;
    protected override void OnFixedUpdate() => AgentCounter.Update<NavMeshTest>(this, ref _label, "Agents");
}
