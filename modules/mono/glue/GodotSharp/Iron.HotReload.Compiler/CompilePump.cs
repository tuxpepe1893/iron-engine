// Iron Engine, MIT License.

namespace Iron.HotReload.Compiler;

/// <summary>
/// Coalesces compile requests: a compile in flight is cancelled when newer changes arrive and the work restarts once with the union of all changed
/// files. Every request completes with the result of the compile that covered it.
/// </summary>
internal sealed class CompilePump<TResult> where TResult : class
{
    private readonly Func<IReadOnlyCollection<string>?, CancellationToken, Task<TResult>> _compile;
    private readonly Action<TResult> _completed;
    private readonly CancellationToken _disposed;
    private readonly object _lock = new();
    private HashSet<string> _pending = new(StringComparer.Ordinal);
    private bool _pendingAll;
    private List<TaskCompletionSource<TResult>> _waiters = new();
    private CancellationTokenSource? _inflight;
    private Task? _pump;

    /// <param name="compile">Compiles the given changed files (null: check everything); throws <see cref="OperationCanceledException"/> when cancelled.</param>
    /// <param name="completed">Called, from a thread-pool thread, with every result that finished (not for superseded compiles).</param>
    public CompilePump(Func<IReadOnlyCollection<string>?, CancellationToken, Task<TResult>> compile, Action<TResult> completed, CancellationToken disposed)
    {
        _compile = compile;
        _completed = completed;
        _disposed = disposed;
    }

    public Task<TResult> Request(IEnumerable<string>? paths)
    {
        var waiter = new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            if (paths is null || _pendingAll) _pendingAll = true;
            else foreach (var path in paths) _pending.Add(Path.GetFullPath(path));
            if (paths is not null && !paths.Any()) _pendingAll = true;
            _waiters.Add(waiter);
            try { _inflight?.Cancel(); } catch (ObjectDisposedException) { }
            _pump ??= Task.Run(PumpAsync);
        }
        return waiter.Task;
    }

    private async Task PumpAsync()
    {
        while (true)
        {
            HashSet<string> batch;
            bool all;
            List<TaskCompletionSource<TResult>> waiters;
            CancellationTokenSource source;
            lock (_lock)
            {
                if (_pending.Count == 0 && !_pendingAll)
                {
                    _pump = null;
                    return;
                }
                batch = _pending;
                _pending = new HashSet<string>(StringComparer.Ordinal);
                all = _pendingAll;
                _pendingAll = false;
                waiters = _waiters;
                _waiters = new List<TaskCompletionSource<TResult>>();
                source = _inflight = new CancellationTokenSource();
            }
            TResult? result = null;
            Exception? failure = null;
            try
            {
                result = await _compile(all ? null : batch, source.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!_disposed.IsCancellationRequested)
            {
                // Superseded by newer changes: do the work again with everything accumulated.
                lock (_lock)
                {
                    _pending.UnionWith(batch);
                    if (all) _pendingAll = true;
                    _waiters.InsertRange(0, waiters);
                    if (ReferenceEquals(_inflight, source)) _inflight = null;
                }
                source.Dispose();
                continue;
            }
            catch (Exception e)
            {
                failure = e;
            }
            lock (_lock)
                if (ReferenceEquals(_inflight, source)) _inflight = null;
            source.Dispose();
            if (result is not null)
            {
                try { _completed(result); } catch { /* subscriber bugs must not stop the pump */ }
                foreach (var waiter in waiters) waiter.TrySetResult(result);
            }
            else
            {
                foreach (var waiter in waiters) waiter.TrySetException(failure!);
                if (_disposed.IsCancellationRequested)
                {
                    lock (_lock) _pump = null;
                    return;
                }
            }
        }
    }
}
