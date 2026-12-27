using Godot;
using Iron.Gameplay;
using System;
using System.Linq;
using Pressable = Iron.Gameplay.Component.IPressable;

public partial class PressingTest : Node
{
    private partial class Switch : Component, Pressable
    {
        public int Hovers, Looks, Blurs, Starts, Holds, Releases;
        public bool Allowed = true, Accept = true, Continue = true;
        public Pressable.Event Last;
        public bool CanPress(Pressable.Event e) => Allowed;
        public Pressable.Tooltip? GetTooltip(Pressable.Event e) => new("Open", "key", "Open the hatch");
        public void Hover(Pressable.Event e) => Hovers++;
        public void Look(Pressable.Event e) => Looks++;
        public void Blur(Pressable.Event e) => Blurs++;
        public bool Press(Pressable.Event e)
        {
            Last = e;
            Starts++;
            return Accept;
        }
        public bool Pressing(Pressable.Event e)
        {
            Holds++;
            return Continue;
        }
        public void Release(Pressable.Event e) => Releases++;
    }

    private int _tick;
    private readonly Node3D _panel = new() { Position = Vector3.Forward * 1.5f };
    private readonly StaticBody3D _wall = new() { Position = Vector3.Forward };
    private PressController _controller;
    private Switch _button;

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    public override void _Ready()
    {
        GameInput.InstallDefaultActions();
        var player = new StaticBody3D();
        player.AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = 0.2f } });
        AddChild(player);
        _controller = player.AddComponent<PressController>();
        _controller.Automatic = false;
        var area = new Area3D { Position = Vector3.Forward * 0.5f };
        area.AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = 0.1f } });
        AddChild(area);
        _wall.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(2, 2, 0.05f) } });
        AddChild(_wall);
        _button = _panel.AddComponent<Switch>();
        var hitbox = new StaticBody3D();
        hitbox.AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = 0.05f } });
        _panel.AddChild(hitbox);
        AddChild(_panel);
    }

    public override void _PhysicsProcess(double delta)
    {
        try
        {
            switch (++_tick)
            {
                case 4:
                    _controller.UpdateLookAt(false);
                    Check(_controller.Hovered == null && _controller.Tooltips.Count == 0, "Wall blocks interaction");
                    _wall.Position = Vector3.Right * 5;
                    break;
                case 7:
                    _button.Allowed = false;
                    _controller.UpdateLookAt(true);
                    var tip = _controller.Tooltips.Single();
                    Check(!tip.Enabled && tip.Pressable == _button && _button.Starts == 0, "Unavailable tooltip");
                    _button.Allowed = true;
                    _controller.UpdateLookAt(false);
                    _controller.UpdateLookAt(false);
                    Check(_controller.Hovered == _button && _button.Hovers == 1 && _button.Looks == 2,
                        "Ignore own body and transparent area, find ancestor");
                    _button.Accept = false;
                    _controller.UpdateLookAt(true);
                    _controller.UpdateLookAt(false);
                    Check(_controller.Pressed == null && _button.Starts == 1 && _button.Releases == 0, "Rejected press");
                    _button.Accept = true;
                    GameInput.SetAction("use", true);
                    _controller.UpdateLookAt();
                    _controller.UpdateLookAt();
                    Check(_controller.Pressed == _button && _button.Holds == 1 && _button.Last.Source == _controller &&
                        _button.Last.Ray?.Forward == Vector3.Forward, "Source, aim and held input");
                    _button.Continue = false;
                    _controller.UpdateLookAt();
                    _controller.UpdateLookAt();
                    Check(_controller.Pressed == null && _button.Starts == 2 && _button.Releases == 1,
                        "Cancelled hold must not restart until released");
                    GameInput.ReleaseAction("use");
                    _controller.UpdateLookAt();
                    _button.Continue = true;
                    _controller.UpdateLookAt(true);
                    _panel.Position = Vector3.Forward * 4;
                    break;
                case 10:
                    _controller.UpdateLookAt(true);
                    _controller.UpdateLookAt(false);
                    Check(_controller.Pressed == null && _button.Releases == 2 && _button.Blurs == 1,
                        "Moving beyond reach releases and blurs");
                    _panel.Position = new Vector3(0.12f, 0, -1.5f);
                    break;
                case 13:
                    _controller.AimRadius = 0;
                    _controller.UpdateLookAt(false);
                    Check(_controller.Hovered == null, "Ray misses offset target");
                    _controller.AimRadius = 0.1f;
                    _controller.UpdateLookAt(true);
                    Check(_controller.Pressed == _button, "Sphere assist acquires offset target");
                    _controller.Enabled = false;
                    Check(_button.Releases == 3 && _button.Blurs == 2 && _controller.Tooltips.Count == 0,
                        "Disable clears interaction");
                    _controller.Enabled = true;
                    _controller.UpdateLookAt(true);
                    _panel.QueueFree();
                    break;
                case 16:
                    Check(_controller.Pressed == null && _controller.Hovered == null && _button.Releases == 4,
                        "Removed target released once");
                    var oldOwner = new StaticBody3D { Position = Vector3.Forward };
                    oldOwner.AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = 0.25f } });
                    oldOwner.AddComponent<Switch>();
                    oldOwner.Name = "OldTarget";
                    AddChild(oldOwner);
                    break;
                case 19:
                    _controller.UpdateLookAt(false);
                    var old = GetNode<Node3D>("OldTarget");
                    Check(_controller.Hovered == old.GetComponent<Switch>(), "Initial hover for direct switch");
                    var replacement = new Node3D { Position = Vector3.Left };
                    AddChild(replacement);
                    var direct = replacement.AddComponent<Switch>();
                    Check(_controller.StartPressing(direct), "Direct use");
                    old.Free();
                    Check(_controller.Pressed == direct && _controller.Hovered == null, "Detach former hover listener");
                    _controller.StopPressing();
                    Check(direct.Releases == 1, "Direct release");
                    GD.Print("IRON_GAMEPLAY_PRESSING_PASS");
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
