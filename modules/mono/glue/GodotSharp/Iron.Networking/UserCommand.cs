// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Systems/Networking/UserCommand.cs (command number, field flags, held action bits, aim
//   angles, mouse movement and wheel)
//   engine/Sandbox.Engine/Systems/Networking/System/Channel/Connection.Input.cs (InputState: wrap-aware ordering,
//   pressed/released edges per update and fixed-update context)
// Adapted to Iron Engine: actions are the names in Networking.InputActions instead of s&box's input action list, local
// input comes from an INetworkInput the engine installs (Godot's Input singleton), and pressed/released edges become
// visible at the next frame of each context instead of being cleared at the end of it, so a frame that consumes an
// edge never races the packet that brought it.
// Synced with s&box 342a97b8: field flags, aim angles and mouse movement (s&box 6a65acc9, c55d1b20).

using System.Numerics;

namespace Iron.Networking;

/// <summary>
/// One sample of a client's input, sent to the host every network tick. <see cref="Actions"/> has bit <c>i</c> set
/// while the action <c>Networking.InputActions[i]</c> is held.
/// </summary>
/// <param name="CommandNumber">Increasing per client (wraps around); the host ignores old or repeated commands.</param>
/// <param name="Actions">Held actions, one bit per entry of <see cref="Networking.InputActions"/>.</param>
public readonly record struct UserCommand(uint CommandNumber, ulong Actions)
{
    /// <summary>The input fields present after the command number; each is written only when it has a value.</summary>
    [Flags]
    private enum Fields : byte
    {
        Actions = 1 << 0,
        MouseDelta = 1 << 1,
        MouseWheel = 1 << 2,
        AimAngles = 1 << 3,
    }

    /// <summary>
    /// The view direction of the local player as Euler angles in degrees (x pitch, y yaw, z roll), or <c>null</c>
    /// when the client has none. Always finite and within -180 to 180 on the host.
    /// </summary>
    public Vector3? AimAngles { get; init; }

    /// <summary>Mouse movement accumulated since the previous command.</summary>
    public Vector2 MouseDelta { get; init; }

    /// <summary>Mouse wheel movement accumulated since the previous command.</summary>
    public Vector2 MouseWheel { get; init; }

    internal void Write(NetWriter w)
    {
        Fields fields = 0;
        if (Actions != 0) fields |= Fields.Actions;
        if (MouseDelta != Vector2.Zero) fields |= Fields.MouseDelta;
        if (MouseWheel != Vector2.Zero) fields |= Fields.MouseWheel;
        if (AimAngles.HasValue) fields |= Fields.AimAngles;
        w.WriteUInt32(CommandNumber);
        w.WriteByte((byte)fields);
        if ((fields & Fields.Actions) != 0) w.WriteUInt64(Actions);
        if ((fields & Fields.MouseDelta) != 0) WriteVector2(w, MouseDelta);
        if ((fields & Fields.MouseWheel) != 0) WriteVector2(w, MouseWheel);
        if ((fields & Fields.AimAngles) != 0)
        {
            var aim = AimAngles!.Value;
            w.WriteSingle(aim.X);
            w.WriteSingle(aim.Y);
            w.WriteSingle(aim.Z);
        }
    }

    internal static UserCommand Read(NetReader r)
    {
        uint number = r.ReadUInt32();
        var fields = (Fields)r.ReadByte();
        if ((fields & ~(Fields.Actions | Fields.MouseDelta | Fields.MouseWheel | Fields.AimAngles)) != 0)
            throw new NetReadException("unknown user command fields");
        ulong actions = (fields & Fields.Actions) != 0 ? r.ReadUInt64() : 0;
        var delta = (fields & Fields.MouseDelta) != 0 ? ReadVector2(r) : default;
        var wheel = (fields & Fields.MouseWheel) != 0 ? ReadVector2(r) : default;
        Vector3? aim = null;
        if ((fields & Fields.AimAngles) != 0)
        {
            var angles = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            // A client can send anything: only finite angles are kept, wrapped into -180 to 180.
            if (float.IsFinite(angles.X) && float.IsFinite(angles.Y) && float.IsFinite(angles.Z))
                aim = new Vector3(Wrap(angles.X), Wrap(angles.Y), Wrap(angles.Z));
        }
        return new UserCommand(number, actions) { MouseDelta = delta, MouseWheel = wheel, AimAngles = aim };
    }

    private static void WriteVector2(NetWriter w, Vector2 value)
    {
        w.WriteSingle(value.X);
        w.WriteSingle(value.Y);
    }

    private static Vector2 ReadVector2(NetReader r)
    {
        var value = new Vector2(r.ReadSingle(), r.ReadSingle());
        return float.IsFinite(value.X) && float.IsFinite(value.Y) ? value : default;
    }

    private static float Wrap(float degrees)
    {
        float wrapped = degrees % 360f;
        if (wrapped > 180f) wrapped -= 360f;
        else if (wrapped <= -180f) wrapped += 360f;
        return wrapped;
    }

    /// <summary>Whether <paramref name="next"/> comes after <paramref name="previous"/>, allowing for wrap-around.</summary>
    internal static bool IsNewer(uint next, uint previous)
    {
        uint delta = next - previous;
        return delta != 0 && delta <= 0x7FFFFFFF;
    }
}

/// <summary>
/// Local input as the engine reports it. GodotSharp installs one backed by Godot's <c>Input</c> singleton; set
/// <see cref="NetworkBackend.Input"/> to replace it.
/// </summary>
public interface INetworkInput
{
    /// <summary>Whether <paramref name="action"/> is held.</summary>
    public bool IsDown(string action);

    /// <summary>Whether <paramref name="action"/> was pressed this frame (of the current update or fixed context).</summary>
    public bool IsPressed(string action);

    /// <summary>Whether <paramref name="action"/> was released this frame (of the current update or fixed context).</summary>
    public bool IsReleased(string action);

    /// <summary>The view direction as Euler angles in degrees (x pitch, y yaw, z roll), or <c>null</c> when there is none.</summary>
    public Vector3? AimAngles => null;

    /// <summary>Mouse movement accumulated since the previous call, which resets it.</summary>
    public Vector2 TakeMouseDelta() => default;

    /// <summary>Mouse wheel movement accumulated since the previous call, which resets it.</summary>
    public Vector2 TakeMouseWheel() => default;
}

/// <summary>Input of a remote connection, rebuilt on the host from its <see cref="UserCommand"/>s.</summary>
internal sealed class InputState
{
    private struct Context
    {
        public ulong PendingPressed;
        public ulong PendingReleased;
        public ulong Pressed;
        public ulong Released;

        public void Add(ulong pressed, ulong released)
        {
            PendingPressed |= pressed;
            PendingReleased |= released;
        }

        public void Begin()
        {
            Pressed = PendingPressed;
            Released = PendingReleased;
            PendingPressed = 0;
            PendingReleased = 0;
        }
    }

    private Context _update;
    private Context _fixed;
    private bool _any;

    public ulong Actions { get; private set; }

    public UserCommand Last { get; private set; }

    public void Apply(in UserCommand command)
    {
        if (_any && !UserCommand.IsNewer(command.CommandNumber, Last.CommandNumber))
            return;
        ulong pressed = ~Actions & command.Actions;
        ulong released = Actions & ~command.Actions;
        _update.Add(pressed, released);
        _fixed.Add(pressed, released);
        Actions = command.Actions;
        Last = command;
        _any = true;
        // Mouse movement is accumulated per command, so keep what the host has not read yet instead of only the latest.
        PendingMouseDelta += command.MouseDelta;
        PendingMouseWheel += command.MouseWheel;
    }

    /// <summary>Mouse movement from accepted commands that has not been taken yet.</summary>
    public Vector2 PendingMouseDelta { get; private set; }

    /// <summary>Mouse wheel movement from accepted commands that has not been taken yet.</summary>
    public Vector2 PendingMouseWheel { get; private set; }

    public Vector2 TakeMouseDelta()
    {
        var value = PendingMouseDelta;
        PendingMouseDelta = default;
        return value;
    }

    public Vector2 TakeMouseWheel()
    {
        var value = PendingMouseWheel;
        PendingMouseWheel = default;
        return value;
    }

    public void BeginFrame(bool fixedStep)
    {
        if (fixedStep)
            _fixed.Begin();
        else
            _update.Begin();
    }

    public ulong Pressed(bool fixedStep) => fixedStep ? _fixed.Pressed : _update.Pressed;

    public ulong Released(bool fixedStep) => fixedStep ? _fixed.Released : _update.Released;

    public void Clear()
    {
        _update = default;
        _fixed = default;
        Actions = 0;
        Last = default;
        PendingMouseDelta = default;
        PendingMouseWheel = default;
        _any = false;
    }
}
