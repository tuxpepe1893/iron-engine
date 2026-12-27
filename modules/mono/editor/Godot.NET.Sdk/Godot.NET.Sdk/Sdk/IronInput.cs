// Adapted from Facepunch s&box 41ce7bed, MIT, Copyright (c) 2025 Facepunch Studios Ltd.
// Sandbox.Engine/Systems/Input/{Input,Input.Actions,Input.Common}.cs
#nullable enable
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Iron.Gameplay;

/// <summary>
/// Action queries backed by Godot's InputMap. Call InstallDefaultActions once at startup for
/// the common keyboard, mouse and gamepad bindings. Forward _Input to ProcessEvent on one node
/// for mouse delta, scrolling and last-device tracking. All methods run on the scene thread.
/// </summary>
public static class GameInput
{
    private static readonly HashSet<string> Missing = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Cleared = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, bool> Previous = new(StringComparer.Ordinal);
    private static ulong _frame;
    private static Vector2 _mouseDelta;
    private static Vector2 _wheel;

    // Input events arrive before the process callback. Keep the same snapshot through all
    // physics ticks of that frame, but use Godot's native tick-specific button edges.
    private static void UpdateFrame()
    {
        ulong frame = Engine.GetProcessFrames();
        if (frame == _frame) return;
        _frame = frame;
        Cleared.Clear();
        Previous.Clear();
        _mouseDelta = default;
        _wheel = default;
    }

    public static IEnumerable<string> ActionNames => InputMap.GetActions().Select(name => name.ToString());

    // Prefer an exact name if a project intentionally defines two case variants.
    private static StringName? Resolve(string action, bool warn = false)
    {
        if (string.IsNullOrWhiteSpace(action)) return null;
        var exact = new StringName(action);
        if (InputMap.HasAction(exact)) return exact;
        exact.Dispose();
        foreach (var name in InputMap.GetActions())
        {
            if (string.Equals(name.ToString(), action, StringComparison.OrdinalIgnoreCase))
                return name;
        }
        if (warn && Missing.Add(action))
            GD.PushWarning($"Unknown input action '{action}'. Define it in Input Map or call GameInput.InstallDefaultActions().");
        return null;
    }

    public static bool HasAction(string action)
    {
        using var name = Resolve(action);
        return name != null;
    }

    private static bool Hidden(StringName name)
    {
        UpdateFrame();
        return Cleared.Contains(name.ToString());
    }

    public static bool Down(string action, bool complainOnMissing = true)
    {
        using var name = Resolve(action, complainOnMissing);
        return name != null && !Hidden(name) && Input.IsActionPressed(name);
    }

    public static bool Pressed(string action)
    {
        using var name = Resolve(action, true);
        if (name == null || Hidden(name)) return false;
        return Previous.TryGetValue(name.ToString(), out bool wasDown)
            ? !wasDown && Input.IsActionPressed(name) : Input.IsActionJustPressed(name);
    }

    public static bool Released(string action)
    {
        using var name = Resolve(action, true);
        if (name == null || Hidden(name)) return false;
        return Previous.TryGetValue(name.ToString(), out bool wasDown)
            ? wasDown && !Input.IsActionPressed(name) : Input.IsActionJustReleased(name);
    }

    public static bool EscapePressed => Pressed("ui_cancel");

    /// <summary>Deadzone-adjusted action strength between zero and one.</summary>
    public static float Strength(string action)
    {
        using var name = Resolve(action);
        return name == null || Hidden(name) ? 0 : Input.GetActionStrength(name);
    }

    /// <summary>Movement in Godot local space, with forward along negative Z. Diagonals are unnormalized.</summary>
    public static Vector3 AnalogMove => new(Strength("right") - Strength("left"), 0,
        Strength("backward") - Strength("forward"));

    public static void SetAction(string action, bool down) => SetAction(action, down ? 1f : 0f);

    /// <summary>Simulate a held action until released. Zero releases it.</summary>
    public static void SetAction(string action, float strength)
    {
        if (!float.IsFinite(strength) || strength < 0 || strength > 1)
            throw new ArgumentOutOfRangeException(nameof(strength));
        using var name = Resolve(action, true);
        if (name == null) return;
        UpdateFrame();
        Cleared.Remove(name.ToString());
        if (strength > 0) Input.ActionPress(name, strength);
        else if (Input.IsActionPressed(name)) Input.ActionRelease(name);
    }

    /// <summary>Override the prior state used by Pressed and Released for this process frame.</summary>
    public static void SetLastAction(string action, bool down)
    {
        using var name = Resolve(action, true);
        if (name == null) return;
        UpdateFrame();
        Previous[name.ToString()] = down;
    }

    /// <summary>Hide a held action for this frame without releasing its native binding.</summary>
    public static void Clear(string action)
    {
        using var name = Resolve(action, true);
        if (name == null) return;
        UpdateFrame();
        Cleared.Add(name.ToString());
    }

    public static void ClearActions()
    {
        UpdateFrame();
        Cleared.UnionWith(ActionNames);
    }

    public static void ReleaseAction(string action) => SetAction(action, false);

    public static void ReleaseActions()
    {
        foreach (var name in InputMap.GetActions())
            if (Input.IsActionPressed(name))
                Input.ActionRelease(name);
    }

    public static bool UsingController { get; private set; }
    public static bool MouseCursorVisible => Input.MouseMode is Input.MouseModeEnum.Visible or Input.MouseModeEnum.Confined;
    public static Vector2 MouseDelta { get { UpdateFrame(); return _mouseDelta; } }
    public static Vector2 MouseWheel { get { UpdateFrame(); return _wheel; } }
    public static float Sensitivity { get; set; } = 1;
    public static bool InvertMousePitch { get; set; }
    public static bool InvertMouseYaw { get; set; }
    public static float StickDegreesPerSecond { get; set; } = 180;

    /// <summary>Pitch and yaw changes in degrees. Read once per process frame.</summary>
    public static Vector2 AnalogLook
    {
        get
        {
            Vector2 look = default;
            if (Engine.GetMainLoop() is SceneTree tree)
            {
                float scale = (float)tree.Root.GetProcessDeltaTime() * StickDegreesPerSecond;
                look = new Vector2(Strength("look_down") - Strength("look_up"), Strength("look_left") - Strength("look_right")) * scale;
                if (!MouseCursorVisible)
                {
                    Vector2 size = tree.Root.GetVisibleRect().Size;
                    float half = Math.Max(1f, (float)Math.Max(size.X, size.Y) * 0.5f);
                    var delta = MouseDelta;
                    look += new Vector2(InvertMousePitch ? -delta.Y : delta.Y, InvertMouseYaw ? delta.X : -delta.X)
                        * (Sensitivity * 10f / half);
                }
            }
            return look;
        }
    }

    /// <summary>Forward events from one _Input handler. Does not consume the event or inject it again.</summary>
    public static void ProcessEvent(InputEvent input)
    {
        UpdateFrame();
        switch (input)
        {
            case InputEventMouseMotion motion:
                _mouseDelta += motion.ScreenRelative;
                UsingController = false;
                break;
            case InputEventMouseButton { Pressed: true } button:
                UsingController = false;
                float factor = button.Factor == 0 ? 1 : button.Factor;
                _wheel += button.ButtonIndex switch
                {
                    MouseButton.WheelUp => Vector2.Down * factor,
                    MouseButton.WheelDown => Vector2.Up * factor,
                    MouseButton.WheelRight => Vector2.Right * factor,
                    MouseButton.WheelLeft => Vector2.Left * factor,
                    _ => default
                };
                break;
            case InputEventKey { Pressed: true }:
                UsingController = false;
                break;
            case InputEventJoypadButton { Pressed: true }:
            case InputEventJoypadMotion axis when Math.Abs(axis.AxisValue) > 0.2f:
                UsingController = true;
                break;
        }
    }

    /// <summary>The first matching binding label for a prompt, preferring the last active device.</summary>
    public static string? GetButtonOrigin(string action, bool ignoreController = false)
    {
        using var name = Resolve(action);
        if (name == null) return null;
        bool controller = UsingController && !ignoreController;
        string? fallback = null;
        foreach (var binding in InputMap.ActionGetEvents(name))
        {
            bool gamepad = binding is InputEventJoypadButton or InputEventJoypadMotion;
            if (gamepad && ignoreController) continue;
            if (gamepad == controller) return binding.AsText();
            fallback ??= binding.AsText();
        }
        return fallback;
    }

    /// <summary>Add missing common actions for this session. Existing bindings and deadzones are preserved.</summary>
    public static void InstallDefaultActions()
    {
        static InputEventKey KeyBind(Key key) => new() { PhysicalKeycode = key, Device = -1 };
        static InputEventMouseButton Mouse(MouseButton button) => new() { ButtonIndex = button, Device = -1 };
        static InputEventJoypadButton Pad(JoyButton button) => new() { ButtonIndex = button, Device = -1 };
        static InputEventJoypadMotion Axis(JoyAxis axis, float sign) => new() { Axis = axis, AxisValue = sign, Device = -1 };
        static void Bind(string action, params InputEvent[] bindings)
        {
            if (HasAction(action)) return;
            using var name = new StringName(action);
            InputMap.AddAction(name);
            foreach (var binding in bindings) InputMap.ActionAddEvent(name, binding);
        }

        Bind("forward", KeyBind(Key.W), Axis(JoyAxis.LeftY, -1));
        Bind("backward", KeyBind(Key.S), Axis(JoyAxis.LeftY, 1));
        Bind("left", KeyBind(Key.A), Axis(JoyAxis.LeftX, -1));
        Bind("right", KeyBind(Key.D), Axis(JoyAxis.LeftX, 1));
        Bind("look_left", Axis(JoyAxis.RightX, -1));
        Bind("look_right", Axis(JoyAxis.RightX, 1));
        Bind("look_up", Axis(JoyAxis.RightY, -1));
        Bind("look_down", Axis(JoyAxis.RightY, 1));
        Bind("jump", KeyBind(Key.Space), Pad(JoyButton.A));
        Bind("run", KeyBind(Key.Shift), Pad(JoyButton.LeftStick));
        Bind("walk", KeyBind(Key.Alt));
        Bind("duck", KeyBind(Key.Ctrl), Pad(JoyButton.B));
        Bind("attack1", Mouse(MouseButton.Left), Axis(JoyAxis.TriggerRight, 1));
        Bind("attack2", Mouse(MouseButton.Right), Axis(JoyAxis.TriggerLeft, 1));
        Bind("reload", KeyBind(Key.R), Pad(JoyButton.X));
        Bind("use", KeyBind(Key.E), Pad(JoyButton.Y));
        Bind("slot1", KeyBind(Key.Key1), Pad(JoyButton.DpadLeft));
        Bind("slot2", KeyBind(Key.Key2), Pad(JoyButton.DpadRight));
        Bind("slot3", KeyBind(Key.Key3), Pad(JoyButton.DpadDown));
        for (int i = 4; i <= 9; i++) Bind($"slot{i}", KeyBind(Key.Key0 + i));
        Bind("slot0", KeyBind(Key.Key0));
        Bind("slotprev", Mouse(MouseButton.Xbutton1), Pad(JoyButton.LeftShoulder));
        Bind("slotnext", Mouse(MouseButton.Xbutton2), Pad(JoyButton.RightShoulder));
        Bind("view", KeyBind(Key.C), Pad(JoyButton.RightStick));
        Bind("voice", KeyBind(Key.V));
        Bind("drop", KeyBind(Key.G));
        Bind("flashlight", KeyBind(Key.F), Pad(JoyButton.DpadUp));
        Bind("score", KeyBind(Key.Tab), Pad(JoyButton.Back));
        Bind("menu", KeyBind(Key.Q), Pad(JoyButton.Start));
        Bind("chat", KeyBind(Key.Enter));
    }
}
