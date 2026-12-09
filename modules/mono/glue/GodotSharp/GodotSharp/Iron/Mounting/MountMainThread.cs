#nullable enable

using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Godot;

namespace Iron.Mounting;

/// <summary>
/// Runs engine work on the main thread for code that runs on the thread pool, such as a mount's loader. Many engine
/// calls (packing a scene that holds a primitive mesh, for one) wait for the main thread, which is blocked while it waits
/// for the loader, so <see cref="Mounts.Load(string, out Error)"/> waits with <see cref="Wait{T}"/>, which runs what the
/// loader asks for.
/// </summary>
internal static class MountMainThread
{
    private static readonly ConcurrentQueue<Action> Queue = new();
    private static readonly AutoResetEvent Signal = new(false);

    public static bool IsMain => OS.GetThreadCallerId() == OS.GetMainThreadId();

    /// <summary>Run <paramref name="work"/> on the main thread and wait for it; runs it here when this is the main thread.</summary>
    public static T Run<T>(Func<T> work)
    {
        if (IsMain)
            return work();

        T result = default!;
        Exception? error = null;
        using var done = new ManualResetEventSlim();
        Queue.Enqueue(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception e)
            {
                error = e;
            }
            finally
            {
                done.Set();
            }
        });
        Signal.Set();
        // The main thread is either in Wait, which wakes up, or free to run this on its next frame.
        Callable.From(Drain).CallDeferred();
        done.Wait();
        if (error is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        return result;
    }

    /// <summary>Block until <paramref name="task"/> completes, running the main-thread work its code asks for. Only blocks, without running anything, off the main thread.</summary>
    public static T Wait<T>(Task<T> task)
    {
        if (IsMain)
        {
            var handles = new[] { ((IAsyncResult)task).AsyncWaitHandle, Signal };
            while (!task.IsCompleted)
            {
                Drain();
                WaitHandle.WaitAny(handles, 20);
            }
            Drain();
        }
        return task.GetAwaiter().GetResult();
    }

    private static void Drain()
    {
        while (Queue.TryDequeue(out var work))
            work();
    }
}
