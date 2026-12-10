using System.Runtime.CompilerServices;
using Iron.HotReload;

namespace Native;

/// <summary>An awaiter owned by the persistent host, like Godot's SignalAwaiter: the host fires it from native code.</summary>
public sealed class NativeSignal : INotifyCompletion
{
    private bool _completed;
    private Action? _continuation;
    public NativeSignal GetAwaiter() => this;
    public bool IsCompleted => _completed;
    public void GetResult() { }
    public void OnCompleted(Action continuation) => _continuation = continuation;
    public bool HasContinuation => _continuation != null;
    public void Fire() { _completed = true; _continuation?.Invoke(); }
    internal static readonly System.Reflection.FieldInfo ContinuationField = typeof(NativeSignal).GetField("_continuation", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
}

/// <summary>What HotReloadBridge does for SignalAwaiter: keep the awaiter, re-point its continuation when the reload commits.</summary>
public sealed class NativeSignalAdapter : IReloadAdapter
{
    public bool CanMigrate(Type type) => type == typeof(NativeSignal);

    public object Migrate(object source, Type destination, MigrationContext context, string path)
    {
        var signal = (NativeSignal)source;
        context.Register(source, source);
        if (NativeSignal.ContinuationField.GetValue(signal) is { } continuation)
            context.StageWrite(new FieldRoot(signal, NativeSignal.ContinuationField), context.Migrate(continuation, path + ".continuation"));
        return source;
    }
}

public sealed class InlineContext : SynchronizationContext
{
    public int Posts;
    public override void Post(SendOrPostCallback callback, object? state) { Posts++; callback(state); }
}

/// <summary>A persistent host object that holds reloaded state, claimed by an adapter like Godot's wrappers.</summary>
public sealed class HostBox
{
    public object? Content;
    public string Label = "";
}

public sealed class HostBoxAdapter : IReloadAdapter
{
    public List<string> Paths = new();
    public bool CanMigrate(Type type) => type == typeof(HostBox);

    public object Migrate(object source, Type destination, MigrationContext context, string path)
    {
        Paths.Add(path);
        var box = (HostBox)source;
        var copy = new HostBox { Label = box.Label };
        context.Register(source, copy);
        copy.Content = context.Migrate(box.Content, path + ".Content");
        return copy;
    }
}

/// <summary>A persistent host object that scripts subclass, like a GodotObject.</summary>
public class HostNode { public int Id; }

/// <summary>A persistent host object that takes part in reloads itself.</summary>
public sealed class ManagedHostNode : HostNode, IHotloadManaged
{
    public int Persists;
    public void Persisted() => Persists++;
}

/// <summary>What HotReloadBridge does for GodotObject: keep a node of an unchanged type, copy a script node into a detached candidate.</summary>
public sealed class HostNodeAdapter : IReloadAdapter
{
    public bool CanMigrate(Type type) => typeof(HostNode).IsAssignableFrom(type);

    public object Migrate(object source, Type destination, MigrationContext context, string path)
    {
        if (source.GetType() == destination) return source;
        var candidate = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(destination);
        context.Register(source, candidate);
        context.MigrateFields(source, candidate, path, typeof(HostNode));
        return candidate;
    }
}

public class Root(object? value) : IReloadRoot
{
    public object? Value = value;
    public bool FailNextWrite;
    public string Name => "test root";
    public object? Read() => Value;
    public void Write(object? value)
    {
        Value = value;
        if (FailNextWrite) { FailNextWrite = false; throw new IOException("injected commit failure"); }
    }
}

/// <summary>Opted out of migration: shared by reference even though it has an untyped field.</summary>
[SkipHotload]
public sealed class SkippedThing
{
    public object? Anything;
}
