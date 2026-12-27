using System;
using System.Linq;
using Godot;
using Iron.Gameplay;

public partial class InputTest : Node
{
    private int _step;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public override void _Process(double delta)
    {
        try
        {
            switch (_step++)
            {
                case 0:
                    InputMap.AddAction("Jump", 0.35f);
                    InputMap.ActionAddEvent("Jump", new InputEventKey { PhysicalKeycode = Key.J });
                    GameInput.InstallDefaultActions();
                    GameInput.InstallDefaultActions();
                    Check(GameInput.HasAction("jump") && !InputMap.HasAction("jump"), "preserve existing case");
                    Check(InputMap.ActionGetEvents("Jump").Count == 1 && InputMap.ActionGetDeadzone("Jump") == 0.35f,
                        "preserve custom binding and deadzone");
                    Check(InputMap.ActionGetEvents("forward").Count == 2 && GameInput.ActionNames.Contains("slot9"),
                        "default actions must be idempotent");
                    Check(!GameInput.Down("missing", false) && !GameInput.HasAction("  "), "missing actions");
                    GameInput.SetAction("JUMP", true);
                    Check(Input.IsActionPressed("Jump") && GameInput.Down("Jump") && GameInput.Pressed("jump"),
                        "press edge and native state");
                    GameInput.SetLastAction("jump", true);
                    Check(!GameInput.Pressed("jump") && !GameInput.Released("jump"), "previous state override");
                    GameInput.SetAction("Forward", 0.7f);
                    GameInput.SetAction("right", 0.25f);
                    Check(GameInput.AnalogMove.IsEqualApprox(new Vector3(0.25f, 0, -0.7f)), "analog XZ movement");
                    GameInput.Clear("forward");
                    Check(!GameInput.Down("forward") && Input.IsActionPressed("forward"), "one-frame action mask");
                    GameInput.ClearActions();
                    Check(GameInput.AnalogMove == Vector3.Zero && !GameInput.Down("jump"), "mask all actions");
                    GameInput.SetAction("right", true);
                    Check(GameInput.Down("right") && !GameInput.Down("forward"), "reenable one masked action");
                    CheckMouseAndController();
                    break;
                case 1:
                    Check(GameInput.Down("JUMP") && !GameInput.Pressed("jump"), "held across frames");
                    Check(GameInput.Down("forward") && GameInput.MouseDelta == default && GameInput.MouseWheel == default,
                        "frame reset");
                    GameInput.ReleaseAction("jump");
                    Check(GameInput.Released("Jump") && !GameInput.Down("jump"), "release edge");
                    GameInput.ReleaseActions();
                    Check(GameInput.AnalogMove == default && !Input.IsActionPressed("forward"), "release all");
                    break;
                case 2:
                    Check(!GameInput.Released("jump") && !GameInput.Down("jump"), "release lasts one tick");
                    GameInput.SetAction("jump", false);
                    Check(!GameInput.Released("jump"), "do not emit repeated releases");
                    GameInput.SetAction("look_right", 0.5f);
                    Check(GameInput.AnalogLook.Y < 0 && GameInput.AnalogLook.X == 0, "right stick turns right");
                    GameInput.ReleaseAction("look_right");
                    using (var nativeKey = new InputEventKey { PhysicalKeycode = Key.W, Pressed = true })
                    {
                        Input.ParseInputEvent(nativeKey);
                        Input.FlushBufferedEvents();
                        Check(GameInput.Down("Forward") && GameInput.AnalogMove == Vector3.Forward, "native W binding");
                        using var keyUp = new InputEventKey { PhysicalKeycode = Key.W, Pressed = false };
                        Input.ParseInputEvent(keyUp);
                        Input.FlushBufferedEvents();
                        Check(!GameInput.Down("forward"), "native key up");
                    }
                    GD.Print("IRON_GAMEPLAY_INPUT_PASS");
                    GetTree().Quit();
                    break;
            }
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private static void CheckMouseAndController()
    {
        using var motion = new InputEventMouseMotion { ScreenRelative = new Vector2(3, -5) };
        GameInput.ProcessEvent(motion);
        GameInput.ProcessEvent(motion);
        Check(GameInput.MouseDelta == new Vector2(6, -10), "accumulated motion");
        using var wheel = new InputEventMouseButton { ButtonIndex = MouseButton.WheelUp, Factor = 0.5f, Pressed = true };
        GameInput.ProcessEvent(wheel);
        Check(GameInput.MouseWheel == new Vector2(0, 0.5f), "high-resolution mouse wheel");
        string keyboard = GameInput.GetButtonOrigin("use");
        using var pad = new InputEventJoypadButton { ButtonIndex = JoyButton.Y, Pressed = true };
        GameInput.ProcessEvent(pad);
        Check(GameInput.UsingController && !string.IsNullOrEmpty(keyboard)
            && GameInput.GetButtonOrigin("use") != keyboard && GameInput.GetButtonOrigin("use", true) == keyboard,
            "binding label follows device");
        using var key = new InputEventKey { Keycode = Key.E, Pressed = true };
        GameInput.ProcessEvent(key);
        Check(!GameInput.UsingController, "switch back to keyboard");
    }
}
