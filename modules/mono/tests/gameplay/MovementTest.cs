using Godot;
using Iron.Gameplay;
using System;

public partial class MovementTest : Node
{
    private partial class Listener : Component, PlayerController.IEvents
    {
        public int Inputs, Jumps, Landings;
        public float LastDistance;
        public Vector3 LastImpact;
        public void PreInput() => Inputs++;
        public void OnJumped() => Jumps++;
        public void OnLanded(float distance, Vector3 impactVelocity)
        {
            Landings++;
            LastDistance = distance;
            LastImpact = impactVelocity;
        }
    }

    private int _tick;
    private PlayerController _player, _bot;
    private Listener _events;
    private int _landings;
    private float _maxHeight;

    private PlayerController Spawn(float x)
    {
        var body = new CharacterBody3D { Position = new Vector3(x, 0.1f, 0), FloorSnapLength = 0.15f };
        body.AddChild(new CollisionShape3D
        {
            Shape = new CapsuleShape3D { Radius = 0.3f, Height = 1.8f },
            Position = Vector3.Up * 0.9f
        });
        AddChild(body);
        return body.AddComponent<PlayerController>();
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    public override void _Ready()
    {
        GameInput.InstallDefaultActions();
        var ground = new StaticBody3D { Position = Vector3.Down * 0.5f };
        ground.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(20, 1, 30) } });
        AddChild(ground);
        _player = Spawn(0);
        _player.JumpSpeed = 3;
        _player.Eye = new Node3D { Position = Vector3.Up * 1.5f };
        _player.Body.AddChild(_player.Eye);
        _player.PitchClamp = 5;
        _events = _player.Body.AddComponent<Listener>();
        _bot = Spawn(-5);
        _bot.UseInputControls = false;
        _bot.UseLookControls = false;
        _bot.CoyoteTime = 0.12f;
    }

    public override void _PhysicsProcess(double delta)
    {
        try
        {
            _maxHeight = Math.Max(_maxHeight, _player.Body.Position.Y);
            switch (++_tick)
            {
                case 16:
                    Check(_player.IsOnGround && _bot.IsOnGround && _events.Inputs > 0,
                        $"Land on floor at {_player.Body.Position}, velocity {_player.Velocity}");
                    GameInput.SetAction("forward", true);
                    GameInput.SetAction("right", true);
                    _bot.WishVelocity = Vector3.Left * 2;
                    break;
                case 24:
                    Check(Mathf.IsEqualApprox(_player.WishVelocity.Length(), _player.WalkSpeed) &&
                        _player.Body.Position.X > 0 && _player.Body.Position.Z < 0, "Normalize diagonal walk");
                    Check(_bot.Body.Position.X < -5.1f, "Custom wish velocity");
                    GameInput.SetAction("run", true);
                    _bot.Body.GlobalPosition = new Vector3(-12, 0, 0);
                    break;
                case 27:
                    Check(_bot.IsAirborne && _bot.CanCoyoteJump && _bot.TryJump() &&
                        !_bot.TryJump() && _bot.Velocity.Y > 0, "Single coyote jump after leaving a ledge");
                    break;
                case 33:
                    Check(_player.Velocity.Length() > _player.WalkSpeed &&
                        Mathf.IsEqualApprox(_player.WishVelocity.Length(), _player.RunSpeed), "Run acceleration");
                    GameInput.ReleaseActions();
                    break;
                case 44:
                    Check(_player.Velocity.Length() < _player.RunSpeed * 0.65f, "Ground braking");
                    _landings = _events.Landings;
                    GameInput.SetAction("jump", true);
                    break;
                case 48:
                    Check(_player.IsAirborne && !_player.TryJump() && _events.Jumps == 1, "Jump and reject double jump");
                    GameInput.SetAction("look_down", true);
                    GameInput.SetAction("look_right", true);
                    break;
                case 56:
                    Check(_player.Body.Rotation.Y < 0 && Mathf.IsEqualApprox(_player.Eye.RotationDegrees.X, -5),
                        "Yaw and pitch clamp");
                    GameInput.ReleaseAction("look_down");
                    GameInput.ReleaseAction("look_right");
                    break;
                case 98:
                    Check(_maxHeight > 0.3f && _player.IsOnGround && _events.Jumps == 1 &&
                        _events.Landings == _landings + 1 && _events.LastDistance > 0.3f && _events.LastImpact.Y < 0,
                        $"Jump landing: height {_maxHeight}, landings {_events.Landings}, impact {_events.LastImpact}");
                    _player.HoldToJump = true;
                    break;
                case 99:
                    Check(_player.IsAirborne && !_player.CanCoyoteJump, "No stale ground contact at takeoff");
                    break;
                case 101:
                    Check(_events.Jumps == 2 && _player.IsAirborne, "Hold jump opt-in");
                    GameInput.ReleaseActions();
                    GD.Print("IRON_GAMEPLAY_MOVEMENT_PASS");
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
