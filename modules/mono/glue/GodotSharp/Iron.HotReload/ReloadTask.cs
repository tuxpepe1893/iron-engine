using System.Runtime.CompilerServices;

namespace Iron.HotReload;

[AsyncMethodBuilder(typeof(ReloadTaskMethodBuilder))]
public readonly struct ReloadTask
{
    private readonly ReloadCompletion? _completion;
    internal ReloadTask(ReloadCompletion completion) => _completion = completion;
    public ReloadTaskAwaiter GetAwaiter() => new(_completion);
    public static ReloadTask Delay(TimeSpan delay, CancellationToken cancellation = default)
    {
        var completion = new ReloadCompletion();
        var task = Task.Delay(delay, cancellation);
        task.ConfigureAwait(false).GetAwaiter().OnCompleted(() =>
        {
            try { task.GetAwaiter().GetResult(); completion.Complete(null); }
            catch (Exception error) { completion.Complete(error); }
        });
        return new(completion);
    }
}

public readonly struct ReloadTaskAwaiter : ICriticalNotifyCompletion
{
    private readonly ReloadCompletion? _completion;
    internal ReloadTaskAwaiter(ReloadCompletion? completion) => _completion = completion;
    public bool IsCompleted => _completion?.IsCompleted ?? true;
    public void GetResult() => _completion?.GetResult();
    public void OnCompleted(Action continuation)
    {
        if (_completion == null) continuation();
        else _completion.OnCompleted(continuation);
    }
    public void UnsafeOnCompleted(Action continuation) => OnCompleted(continuation);
}

// Task's await machinery may dispatch to the pool even with ConfigureAwait(false)
// when a native callback has a custom SynchronizationContext. The slot, rather
// than Task, owns dispatch so nested awaits retain their native signal phase.
internal sealed class ReloadCompletion
{
    private readonly object _sync = new();
    private bool _completed;
    private Exception? _error;
    private Action? _continuations;
    internal bool IsCompleted { get { lock (_sync) return _completed; } }
    internal void GetResult()
    {
        Exception? error;
        lock (_sync)
        {
            if (!_completed) throw new InvalidOperationException("Reload task has not completed.");
            error = _error;
        }
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
    internal void OnCompleted(Action continuation)
    {
        lock (_sync)
        {
            if (!_completed) { _continuations += continuation; return; }
        }
        continuation();
    }
    internal void Complete(Exception? error)
    {
        Action? continuations;
        lock (_sync)
        {
            if (_completed) return;
            _completed = true;
            _error = error;
            continuations = _continuations;
            _continuations = null;
        }
        continuations?.Invoke();
    }
}

public struct ReloadTaskMethodBuilder
{
    private ReloadStateMachineSlot _slot;
    public static ReloadTaskMethodBuilder Create() => new() { _slot = new ReloadStateMachineSlot(SynchronizationContext.Current) };
    public ReloadTask Task => new(_slot.Completion);
    public void SetResult() => _slot.Complete(null);
    public void SetException(Exception exception) => _slot.Complete(exception);
    public void SetStateMachine(IAsyncStateMachine stateMachine) { }
    public void Start<TStateMachine>(ref TStateMachine stateMachine) where TStateMachine : IAsyncStateMachine
    {
        _slot.State = stateMachine;
        _slot.Start();
    }
    public void AwaitOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
        where TAwaiter : INotifyCompletion where TStateMachine : IAsyncStateMachine
        => awaiter.OnCompleted(_slot.Resume);
    public void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
        where TAwaiter : ICriticalNotifyCompletion where TStateMachine : IAsyncStateMachine
        => awaiter.UnsafeOnCompleted(_slot.Resume);
}

internal sealed class ReloadStateMachineSlot : IReloadRoot
{
    private static readonly HashSet<ReloadStateMachineSlot> Slots = new();
    internal static readonly CooperativeReloadGate Gate = new();
    private readonly SynchronizationContext? _context;
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private int _scheduled;
    internal readonly ReloadCompletion Completion = new();
    internal IAsyncStateMachine? State;
    internal ReloadStateMachineSlot(SynchronizationContext? context) => _context = context;
    public string Name => "cooperative async state machine";
    public object? Read() => State;
    public void Write(object? value) => State = (IAsyncStateMachine?)value;
    internal static IReloadRoot[] Roots() { lock (Slots) return Slots.Cast<IReloadRoot>().ToArray(); }

    internal void Start()
    {
        lock (Slots) Slots.Add(this);
        MoveNext();
    }

    internal void Resume()
    {
        if (Interlocked.Exchange(ref _scheduled, 1) != 0) return;
        // Native physics signals resume on the captured engine context. Preserve that
        // phase: posting them to the next render frame changes MoveAndSlide's delta.
        if (Environment.CurrentManagedThreadId == _ownerThread) RunScheduled();
        else if (_context != null) _context.Post(static state => ((ReloadStateMachineSlot)state!).RunScheduled(), this);
        else ThreadPool.QueueUserWorkItem(static state => ((ReloadStateMachineSlot)state!).RunScheduled(), this);
    }

    private void RunScheduled()
    {
        Interlocked.Exchange(ref _scheduled, 0);
        MoveNext();
    }

    private void MoveNext()
    {
        if (!Gate.TryEnter(out var work))
        {
            // Keep queued work outside the reloadable generation while the host
            // owns the pause lease. The continuation itself is persistent code.
            _ = System.Threading.Tasks.Task.Delay(1).ContinueWith(static (_, state) => ((ReloadStateMachineSlot)state!).Resume(), this,
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return;
        }
        using (work)
        {
            try { State?.MoveNext(); }
            catch (Exception exception) { Complete(exception); }
        }
    }

    internal void Complete(Exception? exception)
    {
        State = null;
        lock (Slots) Slots.Remove(this);
        Completion.Complete(exception);
    }
}
