// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Scene/Scene/Scene.Network.cs (SendClientTick: one user command to the host per network tick)
//   engine/Sandbox.Engine/Systems/Networking/System/NetworkSystem.Message.cs (OnReceiveClientTick: only the host
//   applies user commands)
// Adapted to Iron Engine: there are no visibility origins in the tick message; each packet repeats the last few
// commands so a lost unreliable packet loses no press or release, and actions tapped between two network ticks are
// still reported as held in the next command.

namespace Iron.Networking;

internal sealed partial class NetworkSystem
{
    /// <summary>How many of the latest commands each input packet carries.</summary>
    internal const int CommandRedundancy = 3;

    private uint _commandNumber;
    private readonly UserCommand[] _recentCommands = new UserCommand[CommandRedundancy];
    private int _recentCommandCount;
    private ulong _heldSinceCommand;
    private IReadOnlyList<string>? _actionsSource;
    private bool _defaultActionsResolved;
    private Dictionary<string, int> _actionIndex = new(StringComparer.Ordinal);
    private string[] _actions = Array.Empty<string>();

    /// <summary>The replicated actions: <see cref="Networking.InputActions"/>, or the engine's default list.</summary>
    internal IReadOnlyList<string> InputActions
    {
        get
        {
            var source = Networking.InputActions;
            if (source == null)
            {
                // The engine default is resolved once per session; every machine runs the same project.
                if (!_defaultActionsResolved || _actionsSource != null)
                {
                    _defaultActionsResolved = true;
                    SetActions(NetworkBackend.DefaultInputActions?.Invoke().Take(64).ToArray() ?? Array.Empty<string>(), null);
                }
                return _actions;
            }
            if (!ReferenceEquals(source, _actionsSource) || !source.SequenceEqual(_actions))
                SetActions(source.ToArray(), source);
            return _actions;
        }
    }

    private void SetActions(string[] actions, IReadOnlyList<string>? source)
    {
        _actions = actions.Length > 64 ? actions[..64] : actions;
        _actionsSource = source;
        _actionIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < actions.Length; i++)
            _actionIndex.TryAdd(actions[i], i);
    }

    internal int ActionIndex(string action)
    {
        _ = InputActions;
        return _actionIndex.TryGetValue(action, out var index) ? index : -1;
    }

    private ulong SampleLocalActions()
    {
        if (NetworkBackend.Input is not { } input)
            return 0;
        var actions = InputActions;
        ulong bits = 0;
        for (int i = 0; i < actions.Count; i++)
            if (input.IsDown(actions[i]))
                bits |= 1UL << i;
        return bits;
    }

    /// <summary>Start a frame of the update or fixed context: edges that arrived since the last one become visible.</summary>
    internal void BeginInputFrame(bool fixedStep)
    {
        using var scope = Push();
        foreach (var connection in _connectionList)
            connection.Input.BeginFrame(fixedStep);
        if (!fixedStep && !IsHost && Phase == ClientPhase.Active)
            _heldSinceCommand |= SampleLocalActions();
    }

    /// <summary>Client: send this tick's command, with the previous ones in case a packet was lost.</summary>
    private void SendUserCommand()
    {
        if (HostConnection == null || _migration != MigrationPhase.None || NetworkBackend.Input == null || InputActions.Count == 0)
            return;
        var input = NetworkBackend.Input!;
        var command = new UserCommand(++_commandNumber, SampleLocalActions() | _heldSinceCommand)
        {
            AimAngles = input.AimAngles,
            MouseDelta = input.TakeMouseDelta(),
            MouseWheel = input.TakeMouseWheel(),
        };
        _heldSinceCommand = 0;
        Array.Copy(_recentCommands, 0, _recentCommands, 1, CommandRedundancy - 1);
        _recentCommands[0] = command;
        _recentCommandCount = Math.Min(_recentCommandCount + 1, CommandRedundancy);
        var w = Begin(MsgType.UserCommand);
        w.WriteByte((byte)_recentCommandCount);
        // Oldest first, so the host applies them in order.
        for (int i = _recentCommandCount - 1; i >= 0; i--)
            _recentCommands[i].Write(w);
        SendToHost(w, NetFlags.UnreliableNoDelay);
    }

    /// <summary>Host: apply a client's commands.</summary>
    private void OnUserCommand(NetReader r, Connection source)
    {
        int count = r.ReadByte();
        if (count > 16)
            throw new NetReadException("too many user commands");
        for (int i = 0; i < count; i++)
            source.Input.Apply(UserCommand.Read(r));
    }
}
