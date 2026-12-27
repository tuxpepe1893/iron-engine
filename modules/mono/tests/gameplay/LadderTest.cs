using Godot;
using Iron.Gameplay;
using System;

public partial class LadderTest : Node
{
    private int _tick;
    private PlayerController _player;
    private MoveModeLadder _mode;
    private Area3D _area;
    private CollisionShape3D _trigger;
    private float _height;

    public override void _Ready()
    {
        GameInput.InstallDefaultActions();
        var body = new CharacterBody3D { Position = new Vector3(0.4f, 1, 0.2f) };
        body.AddChild(new CollisionShape3D
        {
            Shape = new CapsuleShape3D { Height = 1.8f, Radius = 0.3f }, Position = Vector3.Up * 0.9f
        });
        var eye = new Node3D { Position = Vector3.Up * 1.5f };
        body.AddChild(eye);
        AddChild(body);
        _player = body.AddComponent<PlayerController>();
        _player.Eye = eye;
        _mode = body.AddComponent<MoveModeLadder>();
        _mode.Speed = 0.2f;
        _area = new Area3D { Position = Vector3.Right * 4 };
        _trigger = new CollisionShape3D
        {
            Shape = new BoxShape3D { Size = new Vector3(0.6f, 8, 2) },
            RotationDegrees = Vector3.Up * 90,
            Position = new Vector3(-4, 3, 0)
        };
        _area.AddChild(_trigger);
        AddChild(_area);
    }

    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new Exception(reason);
    }

    public override void _PhysicsProcess(double delta)
    {
        try
        {
            var body = _player.Body;
            switch (++_tick)
            {
                case 5:
                    Check(!_player.IsClimbing, "Ignore untagged areas");
                    _area.Tags.Add("ladder");
                    break;
                case 9:
                    Check(_player.IsClimbing && _mode.ClimbingObject == _area, "Attach to ladder");
                    Check(_player.Velocity.Y == 0 && body.Position.X < 0.4f, "Suspend gravity and centre on rungs");
                    Check(_mode.ClimbingRotation.Z.Dot(Vector3.Back) > 0.99f, "Thin axis faces player");
                    _height = body.Position.Y;
                    GameInput.SetAction("forward", true);
                    break;
                case 21:
                    Check(body.Position.Y > _height + 0.5f, "Climb up");
                    _height = body.Position.Y;
                    _player.Eye.RotationDegrees = Vector3.Left * 60;
                    break;
                case 29:
                    Check(body.Position.Y < _height - 0.3f, "Look down to reverse direction");
                    GameInput.ReleaseActions();
                    break;
                case 31:
                    GameInput.SetAction("jump", true);
                    break;
                case 34:
                    Check(!_player.IsClimbing && body.Velocity.Z > 4 && body.Velocity.Y < 0,
                        $"Jump away without immediate reattachment: {body.Velocity}");
                    GameInput.ReleaseActions();
                    break;
                case 46:
                    Check(body.Position.Z > 1, "Clear trigger");
                    body.Position = new Vector3(0, 7.5f, 0.2f);
                    break;
                case 49:
                    Check(!_player.IsClimbing, "Do not grab a ladder below the waist");
                    body.Position = new Vector3(0, 1, 0.2f);
                    _player.UseInputControls = false;
                    _player.WishVelocity = Vector3.Up;
                    break;
                case 54:
                    Check(_player.IsClimbing && body.Velocity.Y > 0, "Reattach with scripted movement");
                    _area.QueueFree();
                    break;
                case 58:
                    Check(!_player.IsClimbing && _mode.ClimbingObject == null && body.Velocity.Y < 1, "Resume gravity after removal");
                    GD.Print("IRON_GAMEPLAY_LADDER_PASS");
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
