using Godot;
using Iron.Gameplay;
using System;
using Pressable = Iron.Gameplay.Component.IPressable;

public partial class AimTest : Node
{
    private partial class Filter : Component, PlayerController.IEvents
    {
        public Vector2 Seen;
        public float Gain = 1;
        public int Calls;
        public void OnEyeAngles(ref Vector2 angles)
        {
            Calls++;
            Seen = angles;
            angles *= Gain;
        }
    }

    private partial class Switch : Component, Pressable
    {
        public PressRay? LastRay;
        public bool Press(Pressable.Event e)
        {
            LastRay = e.Ray;
            return true;
        }
    }

    private PlayerController _player;
    private Camera3D _camera;
    private Filter _root, _child;
    private Switch _switch;
    private int _tick;

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    public override void _Ready()
    {
        GameInput.InstallDefaultActions();
        var floor = new StaticBody3D { Position = Vector3.Down * 0.5f };
        floor.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(10, 1, 10) } });
        AddChild(floor);
        var panel = new StaticBody3D { Position = new Vector3(0, 1.6f, -1.5f) };
        panel.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = Vector3.One * 0.3f } });
        AddChild(panel);
        _switch = panel.AddComponent<Switch>();
        var body = new CharacterBody3D { Position = Vector3.Up * 0.05f };
        body.AddChild(new CollisionShape3D
        {
            Position = Vector3.Up * 0.9f, Shape = new CapsuleShape3D { Radius = 0.3f, Height = 1.8f }
        });
        _camera = new Camera3D();
        body.AddChild(_camera);
        AddChild(body);
        _camera.MakeCurrent();
        _player = body.AddComponent<PlayerController>();
        _player.Automatic = _player.UseInputControls = _player.UseLookControls = false;
        _player.Camera = _camera;
        _player.ThirdPerson = false;
        _player.UseCapsuleEye = true;
        _player.EyeDistanceFromTop = 0.2f;
        _player.DuckedEyeDistanceFromTop = 0.1f;
        _player.DuckedHeight = 1;
        _player.LookSensitivity = 2;
        _player.PitchClamp = 45;
        _root = body.AddComponent<Filter>();
        _root.Gain = 0.5f;
        _child = _camera.AddComponent<Filter>();
    }

    public override void _PhysicsProcess(double delta)
    {
        try
        {
            switch (++_tick)
            {
                case 18:
                    Check(_player.IsOnGround && Mathf.Abs(_camera.GlobalPosition.Y - 1.6f) < 0.02f, "Capsule eye drives camera");
                    _player.UpdateLookAt(true);
                    Check(_switch.LastRay is { } ray && ray.Position.IsEqualApprox(_player.EyePosition) &&
                        ray.Forward.IsEqualApprox(Vector3.Forward), "Use ray starts at the same eye");
                    _player.UpdateLookAt(false);
                    _player.ApplyLookInput(new Vector2(60, 20));
                    Check(_root.Seen == new Vector2(120, 40) && _child.Seen == new Vector2(60, 20), "Sensitivity and listener order");
                    Check(_player.EyeAngles.IsEqualApprox(new Vector2(45, 20)), "Clamp after modifiers");
                    Check(_player.Body.GlobalBasis.Y.IsEqualApprox(Vector3.Up) && _player.EyeTransform.Basis.Z.Y > 0.7f,
                        "Pitch leaves capsule upright");
                    _child.Gain = 0;
                    _player.ApplyLookInput(new Vector2(-12, 16));
                    Check(_player.EyeAngles.IsEqualApprox(new Vector2(45, 20)), "Child cancels the look delta");
                    break;
                case 22:
                    Check(_camera.GlobalBasis.IsEqualApprox(_player.EyeTransform.Basis), "Camera follows pivotless pitch");
                    _child.Enabled = false;
                    _player.ApplyLookInput(new Vector2(-45, -20));
                    Check(_child.Calls == 2 && _player.EyeAngles.Length() < 0.001f, "Disabled filter skipped");
                    _player.UpdateDucking(true);
                    Check(Mathf.Abs(_player.EyePosition.Y - 0.9f) < 0.02f, "Crouched eye distance");
                    _player.UpdateDucking(false);
                    var pivot = new Node3D { Position = Vector3.Up * 1.3f };
                    _player.Body.AddChild(pivot);
                    _player.Eye = pivot;
                    _player.EyeAngles = new Vector2(-15, 30);
                    Check(Mathf.Abs(_player.EyePosition.Y - 1.3f) < 0.02f &&
                        Mathf.IsEqualApprox(pivot.RotationDegrees.X, 15), "Explicit pivot takes precedence");
                    _player.UseLookControls = true;
                    GameInput.SetAction("look_right", true);
                    break;
                case 26:
                    GameInput.ReleaseActions();
                    Check(_root.Calls > 3 && _player.EyeAngles.Y < 30, "Automatic controls dispatch the same event");
                    GD.Print("IRON_GAMEPLAY_AIM_PASS");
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
