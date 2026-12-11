namespace Iron.HotReload;

public enum ReloadStatus { Disabled, Idle, Building, WaitingForSafePoint, Reloading, Applied, Rejected, Faulted }

public sealed record ReloadResult(ReloadStatus Status, string Generation, string? Diagnostic, TimeSpan Pause, TimeSpan BuildTime = default)
{
    /// <summary>Warnings, timings and flagged types of the object-graph migration (applied reloads only).</summary>
    public HotloadResult? Migration { get; init; }
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Field, AllowMultiple = true)]
public sealed class ReloadFormerNameAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class ReloadFieldDefaultAttribute(string declaringType, string field, object? value) : Attribute
{
    public string DeclaringType { get; } = declaringType;
    public string Field { get; } = field;
    public object? Value { get; } = value;
}

[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class ReloadStateMachineLayoutAttribute(string declaringType, string method, string fingerprint) : Attribute
{
    public string DeclaringType { get; } = declaringType;
    public string Method { get; } = method;
    public string Fingerprint { get; } = fingerprint;
}

[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class ReloadLambdaOwnerAttribute(string declaringType, string method, string fingerprint) : Attribute
{
    public string DeclaringType { get; } = declaringType;
    public string Method { get; } = method;
    public string Fingerprint { get; } = fingerprint;
}

[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class ReloadSafeTypeInitializerAttribute(string typeName) : Attribute
{
    public string TypeName { get; } = typeName;
}

/// <summary>
/// Marks a static, parameterless method of the reloadable game assembly that runs on the engine thread right before
/// a reload swaps assemblies (stop worker threads, flush state). The outgoing generation is searched for it on every
/// reload and nothing is kept, so it never holds the generation alive. Every call is followed by either a completed
/// swap or by the <see cref="ReloadFailedAttribute"/> methods. A reload that waits for a safe point is retried, so
/// the before/failed pair can run several times: both must be safe to repeat.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class BeforeReloadAttribute : Attribute { }

/// <summary>
/// Marks a static, parameterless method that runs after a reload that already ran the <see cref="BeforeReloadAttribute"/>
/// methods did not swap (a safe point was not reached, the migration was rejected and rolled back): restart what the
/// before hook stopped. Not called when the reload faulted and the process must restart.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ReloadFailedAttribute : Attribute { }

public class ReloadRejectedException(string path, string reason) : Exception($"{path}: {reason}")
{
    public string ReferencePath { get; } = path;
}

/// <summary>
/// An assembly of a generation has a module initializer (<c>&lt;Module&gt;..cctor</c>: a <c>[ModuleInitializer]</c> method of the game, of a source
/// generator or of a package). It would run while the generation is only being staged and could touch live state, so the generation is not loaded.
/// The first load of a game falls back to loading it without hot reload; a later reload keeps the running generation.
/// </summary>
public sealed class ModuleInitializerException(string assembly)
    : ReloadRejectedException(assembly, "has a module initializer (a [ModuleInitializer] method of the game, a source generator or a package), which C# hot reload " +
        "cannot run while it stages a generation. Remove the initializer, or turn dotnet/hot_reload/enabled off")
{
}

// Implementations belong to the persistent host, not to a reloadable assembly.
// Write must be reversible and must not dispatch user code.
public interface IReloadRoot
{
    public string Name { get; }
    public object? Read();
    public void Write(object? value);
}

public interface IReloadParticipant
{
    public bool TryPause(out IDisposable? lease);
}

public interface IReloadHost
{
    public void Prepare(Generation outgoing, Generation candidate, MigrationContext context, ReloadTransaction transaction);
    public bool OwnsStaticType(Type type);
    public void Committed(MigrationContext context);
}

public interface IReloadNotification
{
    public void OnReloaded();
}

// Adapters must allocate detached candidates and register them before traversing
// children. Ownership transfer is performed by the host transaction, never here.
public interface IReloadAdapter
{
    public bool CanMigrate(Type type);
    public object Migrate(object source, Type destination, MigrationContext context, string path);
}

public static class HotReload
{
    private static readonly List<IReloadRoot> RegisteredRoots = new();
    private static readonly List<IReloadParticipant> Participants = new();
    private static readonly List<IReloadAdapter> Adapters = new();
    private static Action? _request;
    public static ReloadStatus Status { get; private set; } = ReloadStatus.Disabled;
    public static ReloadResult? LastResult { get; private set; }
    public static event Action<ReloadResult>? Completed;

    // Synchronous worker dispatch for bounded operations. The persistent host
    // keeps the generation pinned until the callback has returned, and the
    // completion has no executable task that can inline onto the caller.
    public static T RunWorkerAndWait<T>(Func<T> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (!ReloadStateMachineSlot.Gate.TryEnter(out var lease))
            throw new InvalidOperationException("Worker dispatch is paused for hot reload.");
        using (lease)
        using (var complete = new ManualResetEventSlim())
        {
            T result = default!;
            System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { result = callback(); }
                catch (Exception error) { failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error); }
                finally { complete.Set(); }
            });
            complete.Wait();
            failure?.Throw();
            return result;
        }
    }

    public static IDisposable RegisterRoot(string name, System.Runtime.CompilerServices.StrongBox<object?> holder)
    {
        ArgumentNullException.ThrowIfNull(holder);
        var root = new BoxRoot(name, holder);
        lock (RegisteredRoots) RegisteredRoots.Add(root);
        return new Registration(() => { lock (RegisteredRoots) RegisteredRoots.Remove(root); });
    }

    public static IDisposable RegisterRoot(IReloadRoot root)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (root.GetType().IsCollectible)
            throw new ArgumentException("Root providers must be owned by a persistent host assembly.", nameof(root));
        lock (RegisteredRoots) RegisteredRoots.Add(root);
        return new Registration(() => { lock (RegisteredRoots) RegisteredRoots.Remove(root); });
    }

    public static IDisposable RegisterAdapter(IReloadAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        if (adapter.GetType().IsCollectible)
            throw new ArgumentException("Adapters must be owned by a persistent host assembly.", nameof(adapter));
        lock (Adapters) Adapters.Add(adapter);
        return new Registration(() => { lock (Adapters) Adapters.Remove(adapter); });
    }

    internal static IReloadAdapter[] GetAdapters() { lock (Adapters) return Adapters.ToArray(); }

    public static IDisposable RegisterParticipant(IReloadParticipant participant)
    {
        ArgumentNullException.ThrowIfNull(participant);
        if (participant.GetType().IsCollectible)
            throw new ArgumentException("Reload participants must be owned by a persistent host assembly.", nameof(participant));
        lock (Participants) Participants.Add(participant);
        return new Registration(() => { lock (Participants) Participants.Remove(participant); });
    }

    internal static IReloadParticipant[] GetParticipants() { lock (Participants) return Participants.Append<IReloadParticipant>(ReloadStateMachineSlot.Gate).ToArray(); }
    internal static IReloadRoot[] GetRoots()
    {
        lock (RegisteredRoots) return RegisteredRoots.Cast<IReloadRoot>().Append(new CompletionRoot()).Concat(ReloadStateMachineSlot.Roots()).ToArray();
    }

    internal static bool IsPersistentHandle(object value)
    {
        if (value is Registration or CooperativeReloadGate or ReloadTask or ReloadTaskAwaiter or ReloadTaskMethodBuilder) return true;
        lock (RegisteredRoots) return RegisteredRoots.OfType<BoxRoot>().Any(r => ReferenceEquals(r.Holder, value));
    }

    private sealed class BoxRoot(string name, System.Runtime.CompilerServices.StrongBox<object?> holder) : IReloadRoot
    {
        internal readonly System.Runtime.CompilerServices.StrongBox<object?> Holder = holder;
        public string Name => name;
        public object? Read() => Holder.Value;
        public void Write(object? value) => Holder.Value = value;
    }

    private sealed class CompletionRoot : IReloadRoot
    {
        public string Name => "HotReload.Completed subscribers";
        public object? Read() => Completed;
        public void Write(object? value) => Completed = (Action<ReloadResult>?)value;
    }

    private sealed class Registration(Action remove) : IDisposable
    {
        private Action? _remove = remove;
        public void Dispose() => Interlocked.Exchange(ref _remove, null)?.Invoke();
    }

    public static void RequestReload()
    {
        var request = Volatile.Read(ref _request);
        if (request == null)
            throw new InvalidOperationException("C# hot reload is not enabled for this process.");
        request();
    }

    public static void Configure(Action? request)
    {
        Volatile.Write(ref _request, request);
        Status = request == null ? ReloadStatus.Disabled : ReloadStatus.Idle;
    }

    public static void SetStatus(ReloadStatus status) => Status = status;

    public static void Publish(ReloadResult result, Action<Exception> reportError)
    {
        LastResult = result;
        Status = result.Status;
        if (Completed == null)
            return;
        foreach (Action<ReloadResult> handler in Completed.GetInvocationList())
        {
            try { handler(result); }
            catch (Exception exception) { reportError(exception); }
        }
    }
}
