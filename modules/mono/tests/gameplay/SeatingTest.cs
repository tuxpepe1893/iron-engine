using Godot;
using Iron.Gameplay;
using System;

public partial class SeatingTest : Node
{
    private partial class Seat : BaseChair
    {
        public bool Locked;
        public override bool CanLeave(PlayerController player) => !Locked;
    }

    private int _tick;
    private Seat _seat;
    private PlayerController _player, _other;
    private Node3D _anchor, _eye, _exit;

    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    private PlayerController CreatePlayer()
    {
        var body = new CharacterBody3D { CollisionMask = 17, CollisionLayer = 4 };
        AddChild(body);
        var player = body.AddComponent<PlayerController>();
        player.UseInputControls = player.UseLookControls = player.Automatic = false;
        return player;
    }

    public override void _Ready()
    {
        _player = CreatePlayer();
        _other = CreatePlayer();
        _eye = new Node3D { Position = Vector3.Up * 1.7f };
        _player.Body.AddChild(_eye);
        _player.Eye = _eye;
        _anchor = new Node3D { Position = Vector3.Right * 3 };
        AddChild(_anchor);
        _seat = _anchor.AddComponent<Seat>();
        _seat.EyePosition = new Node3D { Position = Vector3.Up };
        _anchor.AddChild(_seat.EyePosition);
        var behind = new Node3D { Position = Vector3.Back * 2 };
        _exit = new Node3D { Position = Vector3.Forward * 2 };
        _anchor.AddChild(behind);
        _anchor.AddChild(_exit);
        _seat.ExitPoints = new[] { behind, _exit };
    }

    public override void _PhysicsProcess(double delta)
    {
        try
        {
            switch (++_tick)
            {
                case 2:
                    Check(_player.StartPressing(_seat), "Chair accepts player use");
                    _player.StopPressing();
                    Check(_player.Seat == _seat && _seat.GetOccupant() == _player, "Seat and rider agree");
                    Check(!_other.StartPressing(_seat) && !_seat.Sit(_other), "Exclusive occupancy");
                    Check(_player.Body.CollisionLayer == 0 && _player.Body.CollisionMask == 0, "Suspend collisions");
                    _anchor.Position = new Vector3(4, 1, 7);
                    _anchor.RotateY(1.2f);
                    _player.WishVelocity = Vector3.Right;
                    _player.Jump(Vector3.Up);
                    break;
                case 5:
                    Check(_player.Body.GlobalPosition.IsEqualApprox(_anchor.GlobalPosition), "Follow moving seat");
                    Check(_player.EyePosition.IsEqualApprox(_seat.EyePosition.GlobalPosition), "Seated eye");
                    Check(!_player.TryJump() && _player.Velocity.IsZeroApprox() && _player.WishVelocity.IsZeroApprox(), "Movement suppressed");
                    _seat.Locked = true;
                    _player.UpdateLookAt(true);
                    Check(_player.IsSitting, "CanLeave veto");
                    _player.UpdateLookAt(false);
                    _seat.Locked = false;
                    _player.UpdateLookAt(true);
                    Check(!_player.IsSitting && !_seat.IsOccupied, "Empty use exits");
                    Check(_player.Body.GlobalPosition.IsEqualApprox(_exit.GlobalPosition), "Forward exit selected");
                    Check(_eye.Position.IsEqualApprox(Vector3.Up * 1.7f), "Eye reset");
                    Check(_player.Body.CollisionLayer == 4 && _player.Body.CollisionMask == 17, "Restore collision filters");
                    Check(_seat.Sit(_other), "Reuse seat");
                    _other.Enabled = false;
                    Check(!_seat.IsOccupied && _other.Body.CollisionLayer == 4, "Disabled rider frees seat");
                    Check(_seat.Sit(_player), "Reseat");
                    _anchor.QueueFree();
                    break;
                case 9:
                    Check(!_player.IsSitting && _player.Body.CollisionMask == 17 && _player.Velocity.Y < 0, "Deletion releases rider");
                    GD.Print("IRON_GAMEPLAY_SEATING_PASS");
                    GetTree().Quit();
                    break;
            }
        }
        catch (Exception ex)
        {
            GD.PushError(ex.ToString());
            GetTree().Quit(1);
        }
    }
}
