using System.Globalization;

namespace Iron.HotReload;

/// <summary>
/// Sharing one reload source between the editor and the debug games it launches (issue #197). The editor owns the compiler: its source is
/// wrapped in a <see cref="ReloadHub"/> that forwards every update it hands out to the games over the debugger channel, and each game runs a
/// <see cref="FollowerReloadSource"/> that only applies what it receives and never compiles. A game that is not under an editor (or whose editor
/// does not answer) keeps an independent source. The messages travel as `iron_hotreload:{message}` with <c>object?[]</c> payloads (strings, doubles
/// and byte arrays); the engine side turns them into debugger variants.
/// </summary>
public static class SharedReloadMessage
{
    public const string Capture = "iron_hotreload";
    public const int Version = 1;

    // Game to editor.
    /// <summary>The game is under an editor and asks to follow its compiler. Fields: protocol version.</summary>
    public const string Hello = "hello";
    /// <summary>The game missed an update: replay the current generation and the deltas since.</summary>
    public const string Resync = "resync";
    /// <summary>The game could not apply a delta: the editor's compiler must produce a complete assembly for everyone.</summary>
    public const string RequireSwap = "require-swap";
    /// <summary>A manual rebuild asked for in the game.</summary>
    public const string Request = "request";
    /// <summary>The game compiles by itself from now on (or is gone).</summary>
    public const string Detach = "detach";

    // Editor to game.
    /// <summary>The editor owns the compiler for this game. Fields: protocol version, source name.</summary>
    public const string Attach = "attach";
    /// <summary>The editor cannot serve this game (no hot reload there): build independently.</summary>
    public const string Decline = "decline";
    public const string Swap = "swap";
    public const string Delta = "delta";
    public const string Failed = "failed";

    /// <summary>Encodes an update for the wire. <paramref name="number"/> orders swaps and deltas (a swap starts a chain, each delta is the next number); failures carry 0.</summary>
    public static object?[] EncodeUpdate(long number, ReloadUpdate update)
    {
        var common = new object?[]
        {
            (double)number, update.Reason ?? "", update.ChangedAtUtc.Ticks.ToString(CultureInfo.InvariantCulture),
            ReloadStatusMessage.EncodeStages(update.Stages), ReloadStatusMessage.EncodeDiagnostics(update.Diagnostics),
        };
        switch (update.Kind)
        {
            case ReloadUpdateKind.Swap:
                return common.Append(update.GenerationDirectory ?? "").ToArray();
            case ReloadUpdateKind.Delta:
                var delta = (ReloadDelta)(update.Delta ?? throw new ArgumentException("A delta update carries no delta."));
                return common.Concat(new object?[]
                {
                    delta.ModuleName, delta.ModuleVersionId.ToString("N"), delta.Metadata, delta.IL, delta.Pdb,
                    string.Join(',', delta.UpdatedMethods), string.Join(',', delta.UpdatedTypes),
                    string.Join('\n', delta.Edits.Select(e => (int)e.Kind + "|" + e.Member)), (double)delta.Sequence,
                    string.Join(' ', delta.RequiredCapabilities ?? Array.Empty<string>()),
                }).ToArray();
            default:
                return common;
        }
    }

    public static string KindName(ReloadUpdateKind kind) => kind switch { ReloadUpdateKind.Swap => Swap, ReloadUpdateKind.Delta => Delta, _ => Failed };

    /// <summary>Decodes a swap, delta or failed message. Returns null when the payload is not understood.</summary>
    public static (long Number, ReloadUpdate Update)? DecodeUpdate(string message, IReadOnlyList<object?> data)
    {
        try
        {
            if (data.Count < 5) return null;
            var number = (long)Number(data, 0);
            var reason = Text(data, 1);
            long.TryParse(Text(data, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ticks);
            var common = (ReloadStages: ReloadStatusMessage.DecodeStages(Text(data, 3)), Diagnostics: ReloadStatusMessage.DecodeDiagnostics(Text(data, 4)));
            var changed = ticks > 0 ? new DateTime(ticks, DateTimeKind.Utc) : default;
            switch (message)
            {
                case Swap:
                    if (data.Count < 6) return null;
                    return (number, new ReloadUpdate(0, ReloadUpdateKind.Swap)
                    {
                        GenerationDirectory = Text(data, 5), Reason = reason, ChangedAtUtc = changed, Stages = common.ReloadStages, Diagnostics = common.Diagnostics,
                    });
                case Delta:
                    if (data.Count < 15 || data[7] is not byte[] metadata || data[8] is not byte[] il || data[9] is not byte[] pdb) return null;
                    var edits = Text(data, 12).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line =>
                    {
                        var parts = line.Split('|', 2);
                        return new DeltaEdit((DeltaEditKind)int.Parse(parts[0], CultureInfo.InvariantCulture), parts.Length > 1 ? parts[1] : "");
                    }).ToArray();
                    var delta = new ReloadDelta(Text(data, 5), Guid.Parse(Text(data, 6)), metadata, il, pdb, Ints(Text(data, 10)), Ints(Text(data, 11)), edits, (int)Number(data, 13),
                        Text(data, 14).Split(' ', StringSplitOptions.RemoveEmptyEntries));
                    return (number, new ReloadUpdate(0, ReloadUpdateKind.Delta)
                    {
                        Delta = delta, Reason = reason, ChangedAtUtc = changed, Stages = common.ReloadStages, Diagnostics = common.Diagnostics,
                    });
                case Failed:
                    return (number, new ReloadUpdate(0, ReloadUpdateKind.Failed)
                    {
                        Reason = reason, ChangedAtUtc = changed, Stages = common.ReloadStages, Diagnostics = common.Diagnostics,
                    });
                default:
                    return null;
            }
        }
        catch (Exception exception) when (exception is FormatException or OverflowException or InvalidCastException or ArgumentException)
        {
            return null;
        }
    }

    private static int[] Ints(string text) => text.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(t => int.Parse(t, CultureInfo.InvariantCulture)).ToArray();
    private static string Text(IReadOnlyList<object?> data, int index) => Convert.ToString(data[index], CultureInfo.InvariantCulture) ?? "";
    private static double Number(IReadOnlyList<object?> data, int index) => data[index] is IConvertible value ? value.ToDouble(CultureInfo.InvariantCulture) : 0;
}

/// <summary>The editor's side of the debugger channel to one running game.</summary>
public interface IReloadPeer
{
    public void Send(string message, object?[] fields);
}

/// <summary>
/// The editor's reload source for a project that games run from: it wraps the editor's own source (the one compiler of the project), passes everything
/// through, and sends each update it hands to the editor's host to every attached game. It remembers the chain a game needs to catch up: the newest
/// complete generation and the deltas that were made against it. Failures are forwarded too, so a game knows its last good code is still running.
/// </summary>
public sealed class ReloadHub : IReloadSource
{
    private readonly IReloadSource _inner;
    private readonly Action<string>? _log;
    private readonly int _maxChain;
    private readonly object _lock = new();
    private readonly Dictionary<int, IReloadPeer> _players = new();
    private readonly List<(long Number, ReloadUpdate Update)> _deltas = new();
    private (long Number, ReloadUpdate Update)? _base;
    private long _number;
    private bool _swapRequested;

    public ReloadHub(IReloadSource inner, Action<string>? log = null, int maxChain = 256)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _log = log;
        _maxChain = maxChain;
    }

    public string Name => _inner.Name;
    public bool SupportsDelta => _inner.SupportsDelta;
    public long Revision => _inner.Revision;
    public int PlayerCount { get { lock (_lock) return _players.Count; } }
    /// <summary>Deltas that a game joining now has to apply after the current generation.</summary>
    public int ChainLength { get { lock (_lock) return _deltas.Count; } }

    public void Start() => _inner.Start();
    public void RequestBuild() => _inner.RequestBuild();

    public void RequireSwap(string reason)
    {
        lock (_lock) _swapRequested = true;
        _inner.RequireSwap(reason);
    }

    public ReloadUpdate? TakeLatest()
    {
        var update = _inner.TakeLatest();
        if (update != null) Broadcast(update);
        return update;
    }

    public void Dispose()
    {
        lock (_lock) _players.Clear();
        _inner.Dispose();
    }

    /// <summary>A game said hello: it follows this compiler from now on. Sends what it needs to catch up with the editor.</summary>
    public void Attach(int player, IReloadPeer peer)
    {
        lock (_lock)
        {
            _players[player] = peer;
            if (!Send(player, peer, SharedReloadMessage.Attach, new object?[] { (double)SharedReloadMessage.Version, _inner.Name })) return;
            Replay(player, peer);
        }
        _log?.Invoke($"C# hot reload: game {player} follows this editor's compiler ({_inner.Name})");
    }

    public void Detach(int player)
    {
        lock (_lock) _players.Remove(player);
    }

    /// <summary>Handles a message from a game. Returns false for a message this hub does not know.</summary>
    public bool Handle(int player, string message, IReadOnlyList<object?> data)
    {
        switch (message)
        {
            case SharedReloadMessage.Resync:
                bool needSwap = false;
                lock (_lock)
                {
                    if (_players.TryGetValue(player, out var peer)) Replay(player, peer);
                    // Without a complete assembly to replay, only a new one can bring a game that lost track back in line.
                    if (_base == null && !_swapRequested) { needSwap = true; _swapRequested = true; }
                }
                if (needSwap) _inner.RequireSwap("a game lost track of the deltas");
                return true;
            case SharedReloadMessage.RequireSwap:
                bool ask;
                lock (_lock) { ask = !_swapRequested; _swapRequested = true; }
                // One compilation answers every game that could not apply the delta.
                if (ask) _inner.RequireSwap(data.Count > 0 ? Convert.ToString(data[0], CultureInfo.InvariantCulture) ?? "a game refused a delta" : "a game refused a delta");
                return true;
            case SharedReloadMessage.Request:
                _inner.RequestBuild();
                return true;
            case SharedReloadMessage.Detach:
                Detach(player);
                return true;
            default:
                return false;
        }
    }

    private void Replay(int player, IReloadPeer peer)
    {
        // Before the first complete generation the deltas are numbered from 1 and apply to the assembly the game started with.
        if (_base is { } baseline && !Send(player, peer, SharedReloadMessage.Swap, SharedReloadMessage.EncodeUpdate(baseline.Number, baseline.Update))) return;
        foreach (var (number, delta) in _deltas)
            if (!Send(player, peer, SharedReloadMessage.Delta, SharedReloadMessage.EncodeUpdate(number, delta))) return;
    }

    private void Broadcast(ReloadUpdate update)
    {
        lock (_lock)
        {
            long number = 0;
            switch (update.Kind)
            {
                case ReloadUpdateKind.Swap:
                    number = ++_number;
                    _base = (number, update);
                    _deltas.Clear();
                    _swapRequested = false;
                    break;
                case ReloadUpdateKind.Delta:
                    number = ++_number;
                    _deltas.Add((number, update));
                    break;
            }
            var fields = SharedReloadMessage.EncodeUpdate(number, update);
            var message = SharedReloadMessage.KindName(update.Kind);
            foreach (var (player, peer) in _players.ToArray()) Send(player, peer, message, fields);
            // A game that joins late would replay a long chain: ask the compiler for one complete assembly instead.
            if (_deltas.Count > _maxChain && !_swapRequested)
            {
                _swapRequested = true;
                _log?.Invoke($"C# hot reload: {_deltas.Count} deltas since the last assembly, asking for a complete one");
                _inner.RequireSwap("the delta chain is long");
            }
        }
    }

    // A game that cannot be reached any more is dropped.
    private bool Send(int player, IReloadPeer peer, string message, object?[] fields)
    {
        try
        {
            peer.Send(message, fields);
            return true;
        }
        catch (Exception exception)
        {
            _players.Remove(player);
            _log?.Invoke($"C# hot reload: dropped game {player}: {exception.Message}");
            return false;
        }
    }
}

/// <summary>The game's side of the debugger channel to its editor.</summary>
public interface IReloadUplink
{
    /// <summary>Messages can be sent and received now (the debugger is connected and the engine side is listening).</summary>
    public bool Ready { get; }
    /// <summary>The editor is still on the other end. False once the debugger session is gone.</summary>
    public bool Connected { get; }
    public void Send(string message, object?[] fields);
}

/// <summary>
/// The reload source of a game that runs under an editor: it never compiles. It asks the editor's <see cref="ReloadHub"/> to serve it, queues what the editor
/// sends (a complete generation, deltas in order, failures) and hands it to the pump. If the editor does not answer, declines, or goes away, the game builds
/// by itself with the source <paramref name="standalone"/> creates; that is also what a game without an editor gets.
/// </summary>
public sealed class FollowerReloadSource : IReloadSource
{
    private enum State { Negotiating, Following, Standalone }

    private readonly IReloadUplink _uplink;
    private readonly Func<string> _activeGeneration;
    private readonly Func<IReloadSource> _standalone;
    private readonly Action<string>? _log;
    private readonly TimeSpan _negotiation;
    private readonly TimeSpan _swapGate;
    private readonly Func<string, bool> _generationVisible;
    private readonly object _lock = new();
    private readonly Queue<ReloadUpdate> _queue = new();
    private IReloadSource? _own;
    private State _state = State.Negotiating;
    private long _revision;
    private long _started;
    private bool _helloSent;
    private string? _declined;
    private string _remote = "editor";
    private long _last;
    private bool _awaitingBase;
    private string? _gateGeneration;
    private long _gateSince;
    private bool _disposed;

    public FollowerReloadSource(IReloadUplink uplink, Func<string> activeGeneration, Func<IReloadSource> standalone, Action<string>? log = null,
        TimeSpan? negotiation = null, TimeSpan? swapGate = null, Func<string, bool>? generationVisible = null)
    {
        _generationVisible = generationVisible ?? Directory.Exists;
        _uplink = uplink ?? throw new ArgumentNullException(nameof(uplink));
        _activeGeneration = activeGeneration ?? throw new ArgumentNullException(nameof(activeGeneration));
        _standalone = standalone ?? throw new ArgumentNullException(nameof(standalone));
        _log = log;
        _negotiation = negotiation ?? TimeSpan.FromSeconds(10);
        _swapGate = swapGate ?? TimeSpan.FromSeconds(10);
    }

    /// <summary>True while this source follows an editor (it never compiles); false when it is, or has become, independent.</summary>
    public bool Following { get { lock (_lock) return _state == State.Following; } }
    public bool Standalone { get { lock (_lock) return _state == State.Standalone; } }

    public string Name => _own?.Name ?? _remote;
    public bool SupportsDelta => _own?.SupportsDelta ?? true;
    public long Revision => _own?.Revision ?? Interlocked.Read(ref _revision);

    public void Start() => _started = System.Diagnostics.Stopwatch.GetTimestamp();

    public void RequestBuild()
    {
        if (_own != null) { _own.RequestBuild(); return; }
        Interlocked.Increment(ref _revision);
        if (_helloSent && _uplink.Connected) _uplink.Send(SharedReloadMessage.Request, Array.Empty<object?>());
    }

    public void RequireSwap(string reason)
    {
        if (_own != null) { _own.RequireSwap(reason); return; }
        lock (_lock)
        {
            // The queued deltas were made against the assembly that refused one: only a complete assembly helps.
            var failures = _queue.Where(u => u.Kind == ReloadUpdateKind.Failed).ToArray();
            _queue.Clear();
            foreach (var failure in failures) _queue.Enqueue(failure);
            _awaitingBase = true;
        }
        if (_helloSent && _uplink.Connected) _uplink.Send(SharedReloadMessage.RequireSwap, new object?[] { reason });
    }

    /// <summary>A message from the editor (`attach`, `decline`, `swap`, `delta`, `failed`). Call on the engine thread.</summary>
    public bool Receive(string message, IReadOnlyList<object?> data)
    {
        switch (message)
        {
            case SharedReloadMessage.Attach:
                lock (_lock)
                {
                    if (_state != State.Negotiating) return true;
                    _state = State.Following;
                    if (data.Count > 1 && data[1] is string name && name.Length > 0) _remote = "editor:" + name;
                }
                Interlocked.Increment(ref _revision);
                _log?.Invoke($"C# hot reload: following the editor's compiler ({_remote}); this process does not compile [pid {System.Environment.ProcessId}]");
                return true;
            case SharedReloadMessage.Decline:
                lock (_lock) _declined = "the editor has no hot reload source for this project";
                return true;
            case SharedReloadMessage.Swap:
            case SharedReloadMessage.Delta:
            case SharedReloadMessage.Failed:
                Accept(message, data);
                return true;
            default:
                return false;
        }
    }

    private void Accept(string message, IReadOnlyList<object?> data)
    {
        var decoded = SharedReloadMessage.DecodeUpdate(message, data);
        bool resync = false;
        string? unreachable = null;
        lock (_lock)
        {
            if (_state != State.Following) return;
            if (decoded is not { } item)
            {
                // A message this version cannot read: ask for the chain again rather than guessing.
                resync = !_awaitingBase;
                _awaitingBase = true;
            }
            else
            {
                var (number, update) = item;
                switch (update.Kind)
                {
                    case ReloadUpdateKind.Swap:
                        if (update.GenerationDirectory is { Length: > 0 } directory && !_generationVisible(directory))
                        {
                            // The editor is on another machine (or in another file system): its generation cannot be loaded here.
                            unreachable = directory;
                            break;
                        }
                        // A complete assembly contains every edit before it.
                        _queue.Clear();
                        _queue.Enqueue(update);
                        _last = number;
                        _awaitingBase = false;
                        break;
                    case ReloadUpdateKind.Delta:
                        if (_awaitingBase) return; // the replacement assembly is on its way
                        if (number != _last + 1)
                        {
                            // An update went missing: the delta chain has a hole and cannot be applied.
                            _queue.Clear();
                            _awaitingBase = true;
                            resync = true;
                            break;
                        }
                        _last = number;
                        _queue.Enqueue(update);
                        break;
                    default:
                        _queue.Enqueue(update);
                        break;
                }
            }
            Interlocked.Increment(ref _revision);
        }
        if (unreachable != null)
        {
            GoStandalone($"the editor's generation '{unreachable}' is not visible to this process");
            return;
        }
        if (resync && _uplink.Connected) _uplink.Send(SharedReloadMessage.Resync, Array.Empty<object?>());
    }

    public ReloadUpdate? TakeLatest()
    {
        if (_own != null) return _own.TakeLatest();
        Negotiate();
        if (_own != null) return _own.TakeLatest();
        bool giveUp = false;
        lock (_lock)
        {
            if (_gateGeneration != null)
            {
                // Deltas after a swap were made against the swapped-in assembly: wait until it is loaded (or the swap was given up).
                if (_activeGeneration() != _gateGeneration)
                {
                    if (System.Diagnostics.Stopwatch.GetElapsedTime(_gateSince) < _swapGate) return null;
                    // The swap was refused or failed: the queued deltas do not fit the assembly that is running. Only a complete one helps.
                    var failures = _queue.Where(u => u.Kind == ReloadUpdateKind.Failed).ToArray();
                    _queue.Clear();
                    foreach (var failure in failures) _queue.Enqueue(failure);
                    _awaitingBase = true;
                    giveUp = true;
                }
                _gateGeneration = null;
            }
        }
        if (giveUp)
        {
            if (_helloSent && _uplink.Connected) _uplink.Send(SharedReloadMessage.RequireSwap, new object?[] { "the game did not load the editor's generation" });
            return null;
        }
        lock (_lock)
        {
            if (!_queue.TryDequeue(out var update)) return null;
            if (update.Kind == ReloadUpdateKind.Swap && update.GenerationDirectory != null)
            {
                _gateGeneration = Path.GetFileName(update.GenerationDirectory.TrimEnd('/', '\\'));
                _gateSince = System.Diagnostics.Stopwatch.GetTimestamp();
            }
            return update with { Revision = Interlocked.Read(ref _revision) };
        }
    }

    // Says hello once the channel works, and gives up on the editor when it does not answer or goes away.
    private void Negotiate()
    {
        string? reason = null;
        bool hello = false;
        lock (_lock)
        {
            if (_state == State.Standalone || _disposed) return;
            if (_declined != null) reason = _declined;
            else if (_state == State.Following && !_uplink.Connected) reason = "the editor's debugger connection closed";
            else if (_state == State.Negotiating)
            {
                if (!_helloSent && _uplink.Ready) { _helloSent = true; hello = true; }
                else if (_started != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(_started) > _negotiation) reason = "the editor did not answer";
            }
        }
        if (hello) _uplink.Send(SharedReloadMessage.Hello, new object?[] { (double)SharedReloadMessage.Version });
        if (reason != null) GoStandalone(reason);
    }

    private void GoStandalone(string reason)
    {
        IReloadSource? own = null;
        try
        {
            if (_helloSent && _uplink.Connected) _uplink.Send(SharedReloadMessage.Detach, Array.Empty<object?>());
            own = _standalone();
            lock (_lock)
            {
                if (_disposed) { own.Dispose(); return; }
                _own = own;
                _state = State.Standalone;
                _queue.Clear();
            }
            _log?.Invoke($"C# hot reload: {reason}; this process compiles by itself [pid {System.Environment.ProcessId}]");
            own.Start();
        }
        catch
        {
            own?.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        lock (_lock) _disposed = true;
        if (_helloSent && _uplink.Connected && _own == null)
        {
            try { _uplink.Send(SharedReloadMessage.Detach, Array.Empty<object?>()); } catch (Exception) { }
        }
        _own?.Dispose();
    }
}
