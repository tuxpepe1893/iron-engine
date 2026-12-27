using Godot;
using Iron.Gameplay;
using System;
using System.Linq;

public partial class FootstepsTest : Node
{
    private PlayerController _player;
    private FootstepSurface _surface, _override;
    private int _tick;

    private static AudioStreamWav Clip() => new()
    {
        Format = AudioStreamWav.FormatEnum.Format8Bits,
        MixRate = 8000,
        Data = new byte[8000]
    };

    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new Exception(reason);
    }

    public override void _Ready()
    {
        var floor = new StaticBody3D { Position = Vector3.Down * 0.5f };
        var shape = new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(30, 1, 30) } };
        floor.AddChild(shape);
        AddChild(floor);
        _surface = floor.AddComponent<FootstepSurface>();
        _surface.FootLeft = Clip();
        _surface.FootRight = Clip();
        _override = shape.AddComponent<FootstepSurface>();
        _override.FootLeft = Clip();
        _override.FootRight = Clip();
        _override.Enabled = false;
        var body = new CharacterBody3D { Position = Vector3.Up };
        body.AddChild(new CollisionShape3D
        {
            Shape = new CapsuleShape3D { Height = 1.8f, Radius = 0.3f }, Position = Vector3.Up * 0.9f
        });
        AddChild(body);
        _player = body.AddComponent<PlayerController>();
        _player.UseInputControls = _player.UseLookControls = false;
        _player.FootstepVolume = 0.5f;
    }

    private AudioStreamPlayer3D[] Voices() =>
        _player.GetChildren(true).OfType<AudioStreamPlayer3D>().Where(v => !v.IsQueuedForDeletion()).ToArray();

    public override void _PhysicsProcess(double delta)
    {
        try
        {
            switch (++_tick)
            {
                case 3:
                    _player.PlayFootstepSound(Vector3.Zero, 1, 0);
                    Check(Voices().Length == 0, "Airborne sound suppressed");
                    break;
                case 38:
                    Check(Voices().Select(v => v.Stream).SequenceEqual(new[] { _surface.FootLeft, _surface.FootRight }),
                        "Landing plays both floor clips");
                    _override.Enabled = true;
                    _player.PlayFootstepSound(Vector3.Left, 0.5f, 0);
                    var voice = Voices().First();
                    Check(voice.Stream == _override.FootLeft && voice.GlobalPosition == Vector3.Left &&
                        Mathf.IsEqualApprox(voice.VolumeDb, Mathf.LinearToDb(0.25f)), "Shape override, world pose and gain");
                    _player.EnableFootstepSounds = false;
                    _player.PlayFootstepSound(Vector3.Up, 1, 1);
                    Check(Voices().Last().Stream == _surface.FootRight, "Mute");
                    _player.EnableFootstepSounds = true;
                    _player.OnFootstepEvent(Vector3.Up, 1, 1);
                    Check(Voices().Last().Stream == _surface.FootRight, "Idle animation ignored");
                    _player.FootstepDistance = 0.3f;
                    _player.WishVelocity = Vector3.Right * 3;
                    break;
                case 60:
                    Check(Voices().Length == 2 && Voices().Last().Stream == _override.FootRight &&
                        Voices().First().GlobalPosition.X > 0, "Automatic alternating footsteps reuse both voices");
                    var eye = new Camera3D();
                    _player.Body.AddChild(eye);
                    eye.MakeCurrent();
                    _player.Eye = eye;
                    _player.OnFootstepEvent(Vector3.Up, 1, 0);
                    var local = _player.GetChildren(true).OfType<AudioStreamPlayer>().Single();
                    Check(local.Stream == _override.FootLeft && Mathf.IsEqualApprox(local.VolumeDb,
                        Mathf.LinearToDb(0.5f * 3 / 10.16f)), "First-person animation gain and local playback");
                    _player.Enabled = false;
                    break;
                case 65:
                    Check(Voices().Length == 0 && !_player.GetChildren(true).OfType<AudioStreamPlayer>().Any(),
                        "Disabling controller frees voices");
                    GD.Print("IRON_GAMEPLAY_FOOTSTEPS_PASS");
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
