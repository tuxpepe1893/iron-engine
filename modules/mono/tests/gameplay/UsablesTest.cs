using Godot;
using Iron.Gameplay;
using System;
using Pressable = Iron.Gameplay.Component.IPressable;

public partial class UsablesTest : Node
{
    private partial class Tool : Component { }

    private partial class Button : Component, Pressable
    {
        public int Uses, Releases;
        public bool Accept = true;
        public Component Source;
        public Pressable.Tooltip? GetTooltip(Pressable.Event e) => new("Use", "switch", "Control panel");
        public bool Press(Pressable.Event e)
        {
            Source = e.Source;
            Uses++;
            return Accept;
        }
        public void Release(Pressable.Event e) => Releases++;
    }

    private partial class Router : Component, PlayerController.IEvents
    {
        public Node Panel;
        public Component Override, Last;
        public int Starts, Stops, Misses;
        public Component GetUsableComponent(Node hit) => hit == Panel ? Override : null;
        public void StartPressing(Component target) { Last = target; Starts++; }
        public void StopPressing(Component target) { Last = target; Stops++; }
        public void FailPressing() => Misses++;
    }

    private int _tick;
    private PlayerController _player;
    private Router _router;
    private Button _button;
    private Tool _tool;

    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new Exception(reason);
    }

    public override void _Ready()
    {
        GameInput.InstallDefaultActions();
        var body = new CharacterBody3D();
        var eye = new Node3D { Position = Vector3.Up };
        body.AddChild(eye);
        AddChild(body);
        _player = body.AddComponent<PlayerController>();
        _player.Eye = eye;
        _player.Automatic = false;
        var panel = new StaticBody3D { Position = new Vector3(0, 1, -1.5f) };
        panel.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(1, 3, 0.1f) } });
        AddChild(panel);
        _button = panel.AddComponent<Button>();
        _router = eye.AddComponent<Router>();
        _router.Panel = panel;
        _tool = eye.AddComponent<Tool>();
    }

    public override void _PhysicsProcess(double delta)
    {
        try
        {
            switch (++_tick)
            {
                case 4:
                    _player.ReachLength = 1;
                    _player.UpdateLookAt(true);
                    _player.UpdateLookAt(true);
                    Check(_router.Misses == 1 && _player.Pressed == null, "One failure per use edge on empty space");
                    _player.ReachLength = 2;
                    _player.UpdateLookAt(false);
                    _button.Accept = false;
                    _player.UpdateLookAt(true);
                    Check(_router.Misses == 2 && _router.Starts == 0 && _button.Releases == 0, "Rejected press");
                    _button.Accept = true;
                    _player.UpdateLookAt(false);
                    _player.UpdateLookAt(true);
                    Check(_player.Pressed == _button && _button.Source == _player && _player.Tooltips.Count == 1 &&
                        _router.Starts == 1 && _router.Last == _button, "Player source, prompt and start event");
                    _player.UpdateLookAt(false);
                    Check(_router.Stops == 1 && _button.Releases == 1, "Use release");
                    _router.Override = _tool;
                    _player.UpdateLookAt(true);
                    _player.UpdateLookAt(true);
                    Check(_player.Pressed == _tool && _router.Starts == 2 && _router.Last == _tool &&
                        _player.Tooltips.Count == 0 && _button.Uses == 2, "Route panel to an event-only tool");
                    _tool.QueueFree();
                    break;
                case 7:
                    Check(_player.Pressed == null && _player.Hovered == null && _router.Stops == 2, "Removed tool ends use once");
                    _router.Override = null;
                    _player.Automatic = true;
                    break;
                case 9:
                    GameInput.SetAction("use", true);
                    break;
                case 11:
                    Check(_router.Starts == 3 && _player.Pressed == _button, "Player input starts use");
                    _player.Enabled = false;
                    Check(_router.Stops == 3 && _button.Releases == 2 && _player.Tooltips.Count == 0, "Disabled player cleanup");
                    GameInput.ReleaseActions();
                    _player.Enabled = true;
                    _player.Body.AddComponent<PressController>();
                    break;
                case 14:
                    GameInput.SetAction("use", true);
                    break;
                case 16:
                    Check(_button.Uses == 4 && _button.Source is PressController && _player.Pressed == null,
                        "Standalone controller takes precedence without duplicate use");
                    GameInput.ReleaseActions();
                    GD.Print("IRON_GAMEPLAY_USABLES_PASS");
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
