// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Systems/Networking/UserCommand.cs (command number + held action bits)
//   engine/Sandbox.Engine/Systems/Networking/System/Channel/Connection.Input.cs (InputState: wrap-aware ordering,
//   pressed/released edges per update and fixed-update context)
// Adapted to Iron Engine: actions are the names in Networking.InputActions instead of s&box's input action list, local
// input comes from an INetworkInput the engine installs (Godot's Input singleton), and pressed/released edges become
// visible at the next frame of each context instead of being cleared at the end of it, so a frame that consumes an
// edge never races the packet that brought it.

namespace Iron.Networking;

/// <summary>
/// One sample of a client's input, sent to the host every network tick. <see cref="Actions"/> has bit <c>i</c> set
/// while the action <c>Networking.InputActions[i]</c> is held.
/// </summary>
/// <param name="CommandNumber">Increasing per client (wraps around); the host ignores old or repeated commands.</param>
/// <param name="Actions">Held actions, one bit per entry of <see cref="Networking.InputActions"/>.</param>
public readonly record struct UserCommand(uint CommandNumber, ulong Actions)
{
    internal void Write(NetWriter w)
    {
        w.WriteUInt32(CommandNumber);
        w.WriteUInt64(Actions);
    }

    internal static UserCommand Read(NetReader r) => new(r.ReadUInt32(), r.ReadUInt64());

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
        _any = false;
    }
}
