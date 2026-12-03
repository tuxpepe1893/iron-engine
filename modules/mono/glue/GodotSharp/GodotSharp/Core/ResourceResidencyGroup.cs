using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Godot
{
    // A main-thread owner for a bounded set of shared resources. Disposing a group
    // releases its references, never the native objects held by other consumers.
    public sealed class ResourceResidencyGroup : IDisposable
    {
        private sealed class Request
        {
            internal readonly string Path;
            internal readonly string Hint;
            internal readonly TaskCompletionSource<Resource> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

            internal Request(string path, string hint) { Path = path; Hint = hint; }
        }

        private readonly SceneTree _tree;
        private readonly int _threadId = System.Environment.CurrentManagedThreadId;
        private readonly int _capacity;
        private readonly int _concurrency;
        private readonly Dictionary<string, Request> _requests = new(StringComparer.Ordinal);
        private readonly Queue<Request> _pending = new();
        private readonly List<Request> _active;
        private bool _subscribed;
        private bool _disposed;

        public ResourceResidencyGroup(SceneTree tree, int capacity = 64, int concurrentLoads = 2)
        {
            ArgumentNullException.ThrowIfNull(tree);
            ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
            ArgumentOutOfRangeException.ThrowIfLessThan(concurrentLoads, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(concurrentLoads, capacity);
            if (OS.GetThreadCallerId() != OS.GetMainThreadId())
                throw new InvalidOperationException("Resource groups must be created on the engine's main thread.");
            _tree = tree;
            _capacity = capacity;
            _concurrency = concurrentLoads;
            _active = new List<Request>(concurrentLoads);
        }

        public int Count { get { CheckThread(); return _requests.Count; } }

        public Task<Resource> LoadAsync(string path, string typeHint = "")
        {
            CheckThread();
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentException.ThrowIfNullOrEmpty(path);
            path = path.SimplifyPath();
            if (!path.StartsWith("res://", StringComparison.Ordinal) || path.Contains("/../", StringComparison.Ordinal))
                throw new ArgumentException("Resource groups require a project resource path.", nameof(path));
            typeHint ??= "";
            if (_requests.TryGetValue(path, out var existing))
            {
                if (existing.Hint != typeHint)
                    throw new ArgumentException("A resource already requested by this group has a different type hint.", nameof(typeHint));
                return existing.Completion.Task;
            }
            if (_requests.Count >= _capacity)
                throw new InvalidOperationException("Resource group capacity reached; release resources before requesting more.");
            var request = new Request(path, typeHint);
            _requests.Add(path, request);
            _pending.Enqueue(request);
            if (!_subscribed)
            {
                _tree.ProcessFrame += Pump;
                _tree.Root.TreeExiting += DrainOnExit;
                _subscribed = true;
            }
            Pump();
            return request.Completion.Task;
        }

        public async Task<T> LoadAsync<T>(string path, string typeHint = "") where T : Resource
        {
            return (T)await LoadAsync(path, typeHint);
        }

        // Only completed requests can be released. In-flight requests are drained
        // during Dispose, because every successful native request owns a token.
        public bool Release(string path)
        {
            CheckThread();
            ArgumentException.ThrowIfNullOrEmpty(path);
            path = path.SimplifyPath();
            return _requests.TryGetValue(path, out var request) && request.Completion.Task.IsCompleted && _requests.Remove(path);
        }

        public void Dispose()
        {
            CheckThread();
            if (_disposed) return;
            _disposed = true;
            while (_pending.TryDequeue(out var pending)) pending.Completion.TrySetCanceled();
            foreach (var active in _active) active.Completion.TrySetCanceled();
            _requests.Clear();
            // Keep polling only until native tokens are consumed. Never block a
            // running frame or call Resource.Dispose on a shared wrapper.
            Pump();
        }

        private void Pump()
        {
            for (int index = _active.Count - 1; index >= 0; index--)
            {
                var request = _active[index];
                var status = ResourceLoader.LoadThreadedGetStatus(request.Path);
                if (status == ResourceLoader.ThreadLoadStatus.InProgress) continue;
                Resource resource = ResourceLoader.LoadThreadedGet(request.Path);
                _active.RemoveAt(index);
                if (_disposed) continue;
                if (status == ResourceLoader.ThreadLoadStatus.Loaded && resource != null)
                    request.Completion.TrySetResult(resource);
                else
                {
                    _requests.Remove(request.Path);
                    request.Completion.TrySetException(new InvalidOperationException("Could not load resource: " + request.Path));
                }
            }
            while (!_disposed && _active.Count < _concurrency && _pending.TryDequeue(out var request))
            {
                var error = ResourceLoader.LoadThreadedRequest(request.Path, request.Hint, false, ResourceLoader.CacheMode.Reuse);
                if (error == Error.Ok) _active.Add(request);
                else
                {
                    _requests.Remove(request.Path);
                    request.Completion.TrySetException(new InvalidOperationException("Could not request resource: " + request.Path + " (" + error + ")"));
                }
            }
            if (_active.Count == 0 && _pending.Count == 0) Unsubscribe();
        }

        private void DrainOnExit()
        {
            Dispose();
            // Frames stop at tree shutdown. Consume any remaining requests now,
            // before the resource loader and managed runtime are torn down.
            foreach (var request in _active) ResourceLoader.LoadThreadedGet(request.Path);
            _active.Clear();
            Unsubscribe();
        }

        private void Unsubscribe()
        {
            if (!_subscribed) return;
            _tree.ProcessFrame -= Pump;
            _tree.Root.TreeExiting -= DrainOnExit;
            _subscribed = false;
        }

        private void CheckThread()
        {
            if (System.Environment.CurrentManagedThreadId != _threadId)
                throw new InvalidOperationException("Resource groups must be used on the thread that created them.");
        }
    }
}
