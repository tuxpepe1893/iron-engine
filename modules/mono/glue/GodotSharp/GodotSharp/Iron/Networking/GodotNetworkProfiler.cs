#nullable enable

using System.Collections.Generic;
using Godot;

namespace Iron.Networking;

/// <summary>
/// Shows Iron network traffic in the editor's Network Profiler. While the profiler is running, the bytes and message
/// counts of each protocol message type (<see cref="Networking.MessageStatistics"/>) are sent to it five times a
/// second as extra rows of its RPC table, named <c>Iron/Delta</c>, <c>Iron/Rpc</c> and so on. The bandwidth totals
/// above the table already include Iron's traffic, because it travels through the scene multiplayer.
/// </summary>
internal static class GodotNetworkProfiler
{
    /// <summary>The profiler (and debugger message) the editor's Network Profiler feeds its RPC table from.</summary>
    internal const string Channel = "multiplayer:rpc";

    // Row ids the profiler keys its table by: far above the object ids of real nodes.
    private const long FirstRowId = 0x4952_4F4E_0000_0000L;
    private const ulong IntervalMsec = 200;

    private static readonly Dictionary<string, MessageTypeStats> Reported = new();
    private static readonly Dictionary<string, long> RowIds = new();
    private static bool _active;
    private static ulong _lastFrame;

    /// <summary>Called every frame: sends a frame to the profiler when it is running.</summary>
    internal static void Pump()
    {
        if (!EngineDebugger.IsActive() || !EngineDebugger.IsProfiling(Channel))
        {
            _active = false;
            return;
        }
        ulong now = Time.GetTicksMsec();
        if (_active && now - _lastFrame < IntervalMsec)
            return;
        _lastFrame = now;
        var statistics = Networking.MessageStatistics;
        if (!_active)
        {
            // Start counting from what the session has already sent.
            _active = true;
            Reported.Clear();
            foreach (var entry in statistics)
                Reported[entry.Type] = entry;
            return;
        }
        var frame = BuildFrame(statistics);
        if (frame.Count > 1)
            EngineDebugger.SendMessage(Channel, frame);
    }

    /// <summary>
    /// The profiler frame for the traffic since the previous frame: the number of values that follow, then per message
    /// type its row id, name, messages and bytes received and messages and bytes sent.
    /// </summary>
    internal static Godot.Collections.Array BuildFrame(IReadOnlyList<MessageTypeStats> statistics)
    {
        var rows = new Godot.Collections.Array();
        foreach (var entry in statistics)
        {
            // A new session starts counting from zero again.
            Reported.TryGetValue(entry.Type, out var before);
            if (entry.InMessages < before.InMessages || entry.OutMessages < before.OutMessages)
                before = default;
            Reported[entry.Type] = entry;
            long inMessages = entry.InMessages - before.InMessages, outMessages = entry.OutMessages - before.OutMessages;
            if (inMessages + outMessages == 0)
                continue;
            if (!RowIds.TryGetValue(entry.Type, out long id))
                RowIds[entry.Type] = id = FirstRowId + RowIds.Count;
            rows.Add(id);
            rows.Add("Iron/" + entry.Type);
            rows.Add(inMessages);
            rows.Add(entry.InBytes - before.InBytes);
            rows.Add(outMessages);
            rows.Add(entry.OutBytes - before.OutBytes);
        }
        var frame = new Godot.Collections.Array { rows.Count };
        frame.AddRange(rows);
        return frame;
    }
}
