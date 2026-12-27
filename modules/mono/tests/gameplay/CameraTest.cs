using Godot;
using Iron.Gameplay;
using System;

public partial class CameraTest : Node
{
    private partial class Lens : Component, ICameraModifier
    {
        public int CameraOrder { get; set; }
        public int Calls;
        public float Observed;

        public void ModifyCamera(Camera3D camera, ref CameraView view)
        {
            Calls++;
            view.FieldOfView = CameraOrder == 10 ? view.FieldOfView - 10 : view.FieldOfView / 2;
            view.ZNear = 0.15f;
        }

        public void PostCameraSetup(Camera3D camera, in CameraView view) => Observed = view.FieldOfView;
    }

    private int _tick;
    private Camera3D _camera;
    private PlayerController _player;
    private StaticBody3D _wall;
    private Lens _early, _late;

    private static void Check(bool value, string reason)
    {
        if (!value) throw new Exception(reason);
    }

    public override void _Ready()
    {
        GameInput.InstallDefaultActions();
        _wall = new StaticBody3D { Position = new Vector3(0, 0, 2), CollisionLayer = 2 };
        _wall.Tags.Add("screen");
        _wall.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(4, 20, 0.2f) } });
        AddChild(_wall);
        var body = new CharacterBody3D();
        body.AddChild(new CollisionShape3D { Shape = new CapsuleShape3D { Radius = 0.3f, Height = 1.8f } });
        var eye = new Node3D { Position = Vector3.Up * 0.5f };
        body.AddChild(eye);
        _camera = new Camera3D { Position = Vector3.Left, Fov = 80, Near = 0.05f };
        eye.AddChild(_camera);
        AddChild(body);
        _camera.MakeCurrent();
        _player = body.AddComponent<PlayerController>();
        _player.Eye = eye;
        _player.Camera = _camera;
        _player.CameraOffset = Vector3.Back * 4;
        _player.UseInputControls = false;
        _player.UseLookControls = false;
        _late = body.AddComponent<Lens>();
        _late.CameraOrder = 20;
        _early = eye.AddComponent<Lens>();
        _early.CameraOrder = 10;
    }

    public override void _Process(double delta)
    {
        try
        {
            float distance = _camera.GlobalPosition.DistanceTo(_player.EyePosition);
            switch (++_tick)
            {
                case 6:
                    Check(distance is > 1.55f and < 1.8f, $"Sphere sweep against wall, distance {distance}");
                    Check(_early.Calls > 1 && _early.Calls == _late.Calls && _early.Observed == 35 &&
                        _late.Observed == 35 && _camera.Fov == 35, "Ordered modifiers see final view without lens drift");
                    Check(_player.View?.ForwardRay.Forward == Vector3.Forward && _player.Eye.Position.Z == 0, "Independent aim pivot");
                    _player.CameraCollisionIgnore.Add("screen");
                    break;
                case 10:
                    Check(distance is > 1.8f and < 4, "Smooth return after ignoring tagged wall");
                    _player.CameraReturnSpeed = 0;
                    _late.Enabled = false;
                    break;
                case 13:
                    Check(Mathf.IsEqualApprox(distance, 4) && _camera.Fov == 70, "Clearance and disabled modifier");
                    _player.CameraCollisionIgnore.Remove("screen");
                    _player.CameraCollisionMask = 1;
                    break;
                case 16:
                    Check(Mathf.IsEqualApprox(distance, 4), "Collision layer mask");
                    _player.CameraCollisionMask = 3;
                    break;
                case 18:
                    Check(distance < 1.8f, "Immediate retraction");
                    GameInput.SetAction("view", true);
                    break;
                case 22:
                    Check(!_player.ThirdPerson && distance < 0.001f, "Holding view toggles once to first person");
                    GameInput.ReleaseActions();
                    break;
                case 24:
                    GameInput.SetAction("view", true);
                    break;
                case 27:
                    Check(_player.ThirdPerson && distance > 1.55f, "Return to third person");
                    GameInput.ReleaseActions();
                    _player.UseCameraControls = false;
                    break;
                case 30:
                    Check(_camera.Position == Vector3.Left && _camera.Fov == 80 && Mathf.IsEqualApprox(_camera.Near, 0.05f) &&
                        _player.View == null, "Release authored camera pose and lens");
                    _player.UseCameraControls = true;
                    _player.Body.RotationDegrees = Vector3.Up * 90;
                    break;
                case 34:
                    Check(_camera.GlobalPosition.X > 3.9f && _player.View.Value.ForwardRay.Forward.X < -0.99f, "Eye-relative boom");
                    _player.Enabled = false;
                    Check(_player.View == null && _camera.Fov == 80, "Release when disabled");
                    GD.Print("IRON_GAMEPLAY_CAMERA_PASS");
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
