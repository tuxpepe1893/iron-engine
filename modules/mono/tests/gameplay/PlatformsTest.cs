using Godot;
using Iron.Gameplay;
using System;

public partial class PlatformsTest : Node
{
    private int _tick;
    private AnimatableBody3D _platform;
    private CollisionShape3D _deck;
    private PlayerController _rider, _fixed;
    private float _yaw;

    private PlayerController Spawn(float x)
    {
        var body = new CharacterBody3D { Position = new Vector3(x, 0.1f, 0), FloorSnapLength = 0.15f };
        body.AddChild(new CollisionShape3D
        {
            Shape = new CapsuleShape3D { Height = 1.8f, Radius = 0.3f }, Position = Vector3.Up * 0.9f
        });
        AddChild(body);
        var player = body.AddComponent<PlayerController>();
        player.UseInputControls = false;
        player.UseLookControls = false;
        player.CoyoteTime = 0.2f;
        return player;
    }

    public override void _Ready()
    {
        _platform = new AnimatableBody3D
        {
            Position = Vector3.Down * 0.5f,
            RotationDegrees = Vector3.Up * 175,
            PhysicsMaterialOverride = new PhysicsMaterial { Friction = 0.45f }
        };
        _deck = new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(12, 1, 12) } };
        _platform.AddChild(_deck);
        AddChild(_platform);
        _rider = Spawn(0);
        _fixed = Spawn(2);
        _fixed.RotateWithGround = false;
    }

    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new Exception(reason);
    }

    public override void _PhysicsProcess(double delta)
    {
        try
        {
            var body = _rider.Body;
            switch (++_tick)
            {
                case 21:
                    Check(_rider.GroundObject == _platform && _rider.GroundComponent == _deck, "Identify floor and shape");
                    Check(!_rider.GroundIsDynamic && _rider.GroundSurface == _platform.PhysicsMaterialOverride &&
                        Mathf.IsEqualApprox(_rider.GroundFriction, 0.45f), "Platform material");
                    Check(_rider.TimeSinceGrounded == 0 && _rider.TimeSinceUngrounded > 0.1f, "Ground timer");
                    _platform.RotationDegrees = Vector3.Up * -175;
                    break;
                case 27:
                    Check(Mathf.Abs(body.GlobalRotationDegrees.Y - 10) < 0.2f &&
                        Mathf.Abs(_fixed.Body.GlobalRotationDegrees.Y) < 0.2f, $"Yaw wrap and opt-out: {body.GlobalRotationDegrees}");
                    _rider.PreventGrounding(0.5f);
                    _rider.PreventGrounding(0.01f);
                    Check(_rider.IsAirborne && !_rider.TryJump() && _rider.GroundObject == null, "Detach and suppress coyote jumps");
                    break;
                case 34:
                    Check(_rider.IsAirborne && _rider.TimeSinceGrounded > 0.08f && _rider.TimeSinceUngrounded == 0, "Overlapping suppression");
                    Check(Mathf.IsEqualApprox(body.FloorSnapLength, 0.15f) && body.PlatformFloorLayers != 0, "Restore native settings");
                    _rider.RestoreGrounding();
                    break;
                case 39:
                    Check(_rider.GroundObject == _platform, "Explicit grounding restore");
                    _rider.PreventGrounding(0.05f);
                    break;
                case 45:
                    Check(_rider.IsOnGround && _rider.TryJump() && _rider.GroundComponent == null, "Timed restore and jump");
                    _yaw = body.GlobalRotationDegrees.Y;
                    _platform.RotationDegrees = Vector3.Up * -165;
                    break;
                case 51:
                    Check(_rider.IsAirborne && _rider.TimeSinceGrounded > 0.06f &&
                        Mathf.Abs(body.GlobalRotationDegrees.Y - _yaw) < 0.2f, "No platform turn after jumping");
                    _platform.QueueFree();
                    break;
                case 56:
                    Check(_fixed.IsAirborne && _fixed.GroundObject == null && _fixed.GroundSurface == null, "Removed support");
                    GD.Print("IRON_GAMEPLAY_PLATFORMS_PASS");
                    GetTree().Quit();
                    break;
            }
        }
        catch (Exception error)
        {
            GD.PrintErr(error);
            GetTree().Quit(1);
        }
    }
}
