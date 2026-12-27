using Godot;
using Iron.Gameplay;
using System;

public partial class SwimmingTest : Node
{
    private partial class Listener : Component, PlayerController.IEvents
    {
        public int Jumps;
        public void OnJumped() => Jumps++;
    }

    private int _tick;
    private PlayerController _player, _bot;
    private MoveModeSwim _swim, _assist;
    private Listener _listener;
    private Area3D _water;
    private StaticBody3D _ceiling;

    private T Box<T>(Vector3 position, Vector3 size) where T : CollisionObject3D, new()
    {
        var obj = new T { Position = position };
        obj.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size } });
        AddChild(obj);
        return obj;
    }

    private PlayerController Spawn(float x, out MoveModeSwim swim)
    {
        var body = new CharacterBody3D { Position = Vector3.Right * x };
        body.AddChild(new CollisionShape3D
        {
            Shape = new CapsuleShape3D { Height = 1.8f, Radius = 0.3f }, Position = Vector3.Up * 0.9f
        });
        var eye = new Node3D { Position = Vector3.Up * 1.5f };
        body.AddChild(eye);
        AddChild(body);
        var player = body.AddComponent<PlayerController>();
        player.Eye = eye;
        swim = body.AddComponent<MoveModeSwim>();
        return player;
    }

    public override void _Ready()
    {
        GameInput.InstallDefaultActions();
        _player = Spawn(0, out _swim);
        _listener = _player.Body.AddComponent<Listener>();
        _water = Box<Area3D>(Vector3.Down * 2.5f, new Vector3(6, 6, 6));
        _bot = Spawn(8, out _assist);
        _bot.UseInputControls = false;
        _bot.WishVelocity = Vector3.Forward;
        var pond = Box<Area3D>(new Vector3(8, -1.5f, 0), new Vector3(6, 6, 6));
        pond.Tags.Add("water");
        Box<StaticBody3D>(new Vector3(8, 0.8f, -2.7f), new Vector3(4, 2, 4));
        _ceiling = Box<StaticBody3D>(new Vector3(8, 3, 0), new Vector3(4, 1, 4));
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
                case 4:
                    Check(_swim.WaterLevel == 0 && !_player.IsSwimming, "Ignore untagged area");
                    _water.Tags.Add("water");
                    break;
                case 7:
                    Check(_swim.WaterLevel is > 0 and < 0.7f && !_player.IsSwimming, "Shallow water");
                    Check(_bot.IsSwimming && !_assist.IsExitingWater, "Ceiling blocks assisted exit");
                    _ceiling.QueueFree();
                    _water.Position = Vector3.Down * 1.5f;
                    body.Velocity = Vector3.Zero;
                    body.Position = Vector3.Zero;
                    break;
                case 11:
                    Check(_player.IsSwimming && _swim.WaterLevel is > 0.82f and < 0.86f && body.Velocity.IsZeroApprox(),
                        $"Partial immersion and idle drag: {_swim.WaterLevel} {body.Velocity}");
                    Check(_assist.IsExitingWater, $"Launch over bank: {_bot.Body.Position} {_bot.Velocity}");
                    GameInput.SetAction("duck", true);
                    break;
                case 24:
                    Check(body.Velocity.Y < -1 && !_player.IsDucking, "Dive without shrinking capsule");
                    GameInput.ReleaseActions();
                    _player.Eye.RotationDegrees = Vector3.Left * 60;
                    GameInput.SetAction("forward", true);
                    break;
                case 34:
                    Check(_swim.WaterLevel == 1 && _player.WishVelocity.Y < -2 && body.Velocity.Z < 0, "Swim towards gaze");
                    GameInput.ReleaseActions();
                    GameInput.SetAction("jump", true);
                    break;
                case 38:
                    Check(_player.WishVelocity.IsEqualApprox(Vector3.Up * _swim.SwimSpeed), "Swim straight up regardless of pitch");
                    body.Position = Vector3.Up * 0.21f;
                    body.Velocity = Vector3.Up * 2;
                    break;
                case 46:
                    Check(!_player.IsSwimming && _listener.Jumps == 1 && body.Velocity.Y > 3, "One surface jump");
                    GameInput.ReleaseActions();
                    body.Velocity = Vector3.Zero;
                    body.Position = Vector3.Zero;
                    _player.Body.AddComponent<MoveModeLadder>();
                    _water.Tags.Add("ladder");
                    break;
                case 51:
                    Check(_player.IsClimbing && !_player.IsSwimming && _swim.WaterLevel > 0.7f, "Ladder priority while sampling water");
                    _water.Tags.Remove("ladder");
                    break;
                case 56:
                    Check(!_player.IsClimbing && _player.IsSwimming, "Return to swimming");
                    _water.QueueFree();
                    break;
                case 62:
                    Check(!_player.IsSwimming && _swim.WaterLevel == 0 && body.Velocity.Y < 0, "Gravity after removal");
                    break;
                case 88:
                    Check(!_assist.IsExitingWater && !_bot.IsSwimming && _bot.IsOnGround && _bot.Body.Position.Y > 1.75f,
                        $"Land after bank exit: {_bot.Body.Position} {_bot.Velocity}");
                    GD.Print("IRON_GAMEPLAY_SWIMMING_PASS");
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
