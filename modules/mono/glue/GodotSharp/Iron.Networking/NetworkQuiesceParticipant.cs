using Iron.HotReload;

namespace Iron.Networking;

/// <summary>
/// Cooperative network quiesce participant for reload generations. A reload must not interleave with replication,
/// so the participant only lets it through at a quiet point:
/// <list type="bullet">
/// <item>idle sessions (no peer, or a peer with no remotes and no traffic) pause immediately;</item>
/// <item>a held <see cref="Quiesce"/> latch pauses immediately;</item>
/// <item>a live session that supports <see cref="INetworkDrain"/> is drained first: the first attempt stops the
/// network tick from sending replication and defers, and later attempts pause once what was already sent is
/// acknowledged. The pause lease ends the drain, and so does <see cref="CancelDrain"/> when the reload is given up;</item>
/// <item>any other live session defers (the coordinator reports WaitingForSafePoint).</item>
/// </list>
/// </summary>
public sealed class NetworkQuiesceParticipant : IReloadParticipant
{
    private readonly Func<INetworkSessionState> _session;
    private int _quiesceDepth;
    private INetworkDrain? _draining;
    private IDisposable? _drainScope;

    /// <summary>Gate reloads on a fixed session state.</summary>
    /// <param name="session">The session whose traffic gates pausing.</param>
    public NetworkQuiesceParticipant(INetworkSessionState session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = () => session;
    }

    /// <summary>Gate reloads on whatever session is active when a reload is attempted (<see cref="Networking.SessionState"/>).</summary>
    public NetworkQuiesceParticipant() => _session = () => Networking.SessionState;

    /// <summary>Suspend emission until the returned scope is disposed.</summary>
    public IDisposable Quiesce()
    {
        Interlocked.Increment(ref _quiesceDepth);
        return new QuiesceScope(this);
    }

    /// <summary>
    /// Whether emission is suspended: a quiesce latch is held or a reload drain is in progress, so emission-side code
    /// (IronNetworkObject) stops producing deltas instead of racing a reload generation.
    /// </summary>
    public bool IsQuiesced => Volatile.Read(ref _quiesceDepth) > 0 || _drainScope != null;

    /// <summary>Whether a drain started by <see cref="TryPause"/> is in progress.</summary>
    public bool IsDraining => _drainScope != null;

    /// <inheritdoc />
    public bool TryPause(out IDisposable? lease)
    {
        lease = null;
        if (Volatile.Read(ref _quiesceDepth) > 0)
        {
            lease = ResumeLease.Instance;
            return true;
        }
        var state = _session();
        if (!state.HasPeer || (state.RemotePeerCount == 0 && !state.ReplicationInFlight))
        {
            CancelDrain();
            lease = ResumeLease.Instance;
            return true;
        }
        if (state is not INetworkDrain drain)
            return false;
        if (_drainScope == null || !ReferenceEquals(_draining, drain))
        {
            CancelDrain();
            _draining = drain;
            _drainScope = drain.BeginDrain();
            return false;
        }
        if (!drain.IsDrained)
            return false;
        lease = new DrainLease(this);
        return true;
    }

    /// <summary>End a drain started by <see cref="TryPause"/>, for example when the reload was given up.</summary>
    public void CancelDrain()
    {
        var scope = _drainScope;
        _drainScope = null;
        _draining = null;
        scope?.Dispose();
    }

    private sealed class ResumeLease : IDisposable
    {
        public static readonly ResumeLease Instance = new();
        public void Dispose() { }
    }

    private sealed class DrainLease(NetworkQuiesceParticipant owner) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            owner.CancelDrain();
        }
    }

    private sealed class QuiesceScope(NetworkQuiesceParticipant owner) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Interlocked.Decrement(ref owner._quiesceDepth);
        }
    }
}
