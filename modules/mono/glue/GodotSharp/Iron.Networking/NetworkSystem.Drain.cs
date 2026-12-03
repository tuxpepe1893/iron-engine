// Iron Engine: lets C# hot reload swap code at a quiet point of a live session (see NetworkQuiesceParticipant).

namespace Iron.Networking;

internal sealed partial class NetworkSystem : INetworkDrain
{
    /// <summary>Longest wait for outstanding acknowledgements; well inside the reload's one-second safe-point budget.</summary>
    internal const double DrainTimeout = 0.5;

    /// <summary>A drain not polled for this long is considered abandoned and ends.</summary>
    internal const double DrainAbandonTime = 2.0;

    private int _drainDepth;
    private int _drainGeneration;
    private double _drainStarted;
    private double _drainPolled;

    /// <summary>Whether replication sending is paused for a hot reload.</summary>
    internal bool IsDraining => _drainDepth > 0;

    IDisposable INetworkDrain.BeginDrain()
    {
        double now = World.Now;
        if (_drainDepth++ == 0)
            _drainStarted = now;
        _drainPolled = now;
        return new DrainScope(this, _drainGeneration);
    }

    bool INetworkDrain.IsDrained
    {
        get
        {
            if (!IsDraining)
                return false;
            double now = World.Now;
            _drainPolled = now;
            if (now - _drainStarted >= DrainTimeout)
                return true;
            foreach (var outstanding in _sentPackets.Values)
                if (outstanding.Count > 0)
                    return false;
            return true;
        }
    }

    private void ExpireDrain(double now)
    {
        if (_drainDepth == 0 || now - _drainPolled <= DrainAbandonTime)
            return;
        World.Log("A hot-reload drain was abandoned; resuming replication", true);
        _drainDepth = 0;
        _drainGeneration++;
    }

    private sealed class DrainScope(NetworkSystem system, int generation) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            if (generation == system._drainGeneration && system._drainDepth > 0)
                system._drainDepth--;
        }
    }
}
