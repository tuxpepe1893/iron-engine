using Godot;
using Iron.Gameplay;
using System;

public partial class CrouchingTest : Node
{
    private int _tick;
    private PlayerController _player;
    private StaticBody3D _ceiling;
    private CollisionShape3D _shape;
    private CapsuleShape3D _original;

    private StaticBody3D Platform(float y)
    {
        var body = new StaticBody3D { Position = Vector3.Up * y };
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(20, 1, 20) } });
        AddChild(body);
        return body;
    }

    public override void _Ready()
    {
        GameInput.InstallDefaultActions();
        Platform(-0.5f);
        _ceiling = Platform(4);
        var body = new CharacterBody3D { Position = Vector3.Up * 0.05f };
        _original = new CapsuleShape3D { Radius = 0.3f, Height = 1.8f };
        _shape = new CollisionShape3D { Shape = _original, Position = Vector3.Up * 0.9f };
        body.AddChild(_shape);
        var eye = new Node3D { Position = Vector3.Up * 1.5f };
        body.AddChild(eye);
        AddChild(body);
        _player = body.AddComponent<PlayerController>();
        _player.Eye = eye;
        _player.DuckedHeight = 1;
    }

    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new Exception(reason);
    }

    private void Posture(float height)
    {
        Check(Mathf.IsEqualApprox(_player.CurrentHeight, height), $"Expected {height}, got {_player.CurrentHeight}");
        Check(Mathf.IsEqualApprox(_shape.Position.Y, height / 2), "Feet stay planted");
        Check(Mathf.IsEqualApprox(_player.Eye.Position.Y, height - 0.3f), "Eye follows capsule");
        Check(Mathf.IsEqualApprox(_original.Height, 1.8f), "Shared resource stays unmodified");
    }

    public override void _PhysicsProcess(double delta)
    {
        try
        {
            switch (++_tick)
            {
                case 16:
                    Check(_player.IsOnGround, "Land before crouching");
                    Posture(1.8f);
                    GameInput.SetAction("duck", true);
                    GameInput.SetAction("run", true);
                    GameInput.SetAction("forward", true);
                    break;
                case 26:
                    Check(_player.CurrentHeight is > 1 and < 1.8f, "Timed crouch");
                    Check(Mathf.IsEqualApprox(_player.WishVelocity.Length(), _player.DuckedSpeed), "Crouch overrides run");
                    break;
                case 44:
                    Posture(1);
                    _ceiling.Position = Vector3.Up * 1.7f;
                    break;
                case 47:
                    GameInput.ReleaseActions();
                    break;
                case 66:
                    Check(_player.IsDucking, "Ceiling blocks standing");
                    Posture(1);
                    Check(!_player.CanUnduck(out _), "Preview detects blocked headroom");
                    Check(Mathf.IsEqualApprox(_player.BodyBox().Size.Y, 1), "Body box tracks crouched posture");
                    _player.UpdateDucking(false);
                    Posture(1);
                    _ceiling.Position = Vector3.Up * 4;
                    break;
                case 72:
                    Check(_player.CurrentHeight is > 1 and < 1.8f, "Timed recovery");
                    break;
                case 84:
                    Check(!_player.IsDucking, "Stand automatically once clear");
                    Posture(1.8f);
                    _player.UseInputControls = false;
                    _player.UpdateDucking(true);
                    Posture(1);
                    Check(_player.CanUnduck(out var planted) && planted.IsEqualApprox(_player.Body.GlobalPosition),
                        "Grounded preview keeps feet planted");
                    Posture(1);
                    _player.UpdateDucking(false);
                    Posture(1.8f);
                    _player.Jump(Vector3.Up * 4);
                    break;
                case 91:
                    float head = _player.EyePosition.Y;
                    _player.UpdateDucking(true);
                    Posture(1);
                    Check(Mathf.IsEqualApprox(_player.EyePosition.Y, head), "Keep head fixed in air");
                    Check(_player.CanUnduck(out var landing) &&
                        landing.IsEqualApprox(_player.Body.GlobalPosition - Vector3.Up * 0.8f), "Airborne preview keeps head fixed");
                    Posture(1);
                    _player.UpdateDucking(false);
                    Check(_player.Body.GlobalPosition.IsEqualApprox(landing), "Standing matches predicted position");
                    Posture(1.8f);
                    GD.Print("IRON_GAMEPLAY_CROUCHING_PASS");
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
