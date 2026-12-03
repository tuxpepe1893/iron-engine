namespace Iron.HotReload;

public sealed class CooperativeReloadGate : IReloadParticipant
{
    private readonly object _sync = new();
    private int _active;
    private bool _paused;

    public bool TryEnter(out IDisposable? work)
    {
        lock (_sync)
        {
            work = null;
            if (_paused) return false;
            _active++;
            work = new Lease(() => { lock (_sync) _active--; });
            return true;
        }
    }

    public bool TryPause(out IDisposable? lease)
    {
        lock (_sync)
        {
            lease = null;
            if (_paused || _active != 0) return false;
            _paused = true;
            lease = new Lease(() => { lock (_sync) _paused = false; });
            return true;
        }
    }

    private sealed class Lease(Action release) : IDisposable
    {
        private Action? _release = release;
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}
