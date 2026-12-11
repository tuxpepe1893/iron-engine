using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.CompilerServices;
using Iron.HotReload;

[assembly: MetadataUpdateHandler(typeof(Iron.HotReload.Delta.Tests.TestHandler))]

namespace Iron.HotReload.Delta.Tests;

public static class TestHandler
{
    public static readonly List<string> Calls = new();
    // Names, not types: a handler that kept the Type objects would pin the generation's load context.
    public static string[] LastTypes = Array.Empty<string>();
    public static void ClearCache(Type[]? types) { Calls.Add("ClearCache"); LastTypes = types?.Select(t => t.FullName!).ToArray() ?? Array.Empty<string>(); }
    public static void UpdateApplication(Type[]? types) { Calls.Add("UpdateApplication"); LastTypes = types?.Select(t => t.FullName!).ToArray() ?? Array.Empty<string>(); }
}

internal sealed class Scenario : IDisposable
{
    private static int _counter;
    public readonly string Work = Path.Combine(Path.GetTempPath(), "iron-delta-tests-" + Guid.NewGuid().ToString("N"));
    public DeltaFactory Factory { get; }
    public Generation? Generation { get; private set; }
    public DeltaApplier Applier { get; }
    public string Source { get; set; }
    public Assembly Assembly => Generation!.Entry;
    public Type Type(string name) => Assembly.GetType(name) ?? throw new Exception("missing type " + name);

    public Scenario(string source, bool optimize = false, IMetadataUpdateBackend? backend = null, DeltaPolicyOptions? options = null)
    {
        Directory.CreateDirectory(Work);
        Source = source;
        Factory = new DeltaFactory("Delta" + Interlocked.Increment(ref _counter), source, optimize);
        Generation = Factory.Load(Work);
        Applier = new DeltaApplier(Generation, options ?? new DeltaPolicyOptions(), backend: backend);
        Applier.Warm();
    }

    public ReloadDelta Edit(string from, string to, bool advance = true)
    {
        if (!Source.Contains(from)) throw new Exception("test bug: '" + from + "' not in the source");
        var next = Source.Replace(from, to);
        var delta = Factory.Edit(next, advance);
        if (advance) Source = next;
        return delta;
    }

    /// <summary>A delta the compiler never makes (see <see cref="DeltaFactory.Raw"/>): for testing what the applier refuses.</summary>
    public ReloadDelta Raw(string from, string to)
    {
        if (!Source.Contains(from)) throw new Exception("test bug: '" + from + "' not in the source");
        return Factory.Raw(Source.Replace(from, to));
    }

    public DeltaResult Apply(string from, string to)
    {
        var delta = Edit(from, to);
        return Applier.Apply(delta);
    }

    public WeakReference Unload()
    {
        var lifetime = Generation!.Lifetime;
        Generation.Dispose();
        Generation = null;
        return lifetime;
    }

    public void Dispose()
    {
        Generation?.Dispose();
        try { Directory.Delete(Work, recursive: true); } catch (IOException) { }
    }
}

internal static class T
{
    public static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static void Equal<TValue>(TValue expected, TValue actual, string message)
    {
        if (!EqualityComparer<TValue>.Default.Equals(expected, actual)) throw new Exception($"{message}: expected {expected}, got {actual}");
    }

    public static void Applied(DeltaResult result, string what)
        => Check(result.Applied, $"{what}: expected Applied, got {result.Status}/{result.Refusal}: {result.Reason}");

    public static void Refused(DeltaResult result, DeltaRefusal refusal, string what)
    {
        Check(result.Status == DeltaStatus.NeedsSwap, $"{what}: expected NeedsSwap, got {result.Status}");
        Check(result.Refusal == refusal, $"{what}: expected {refusal}, got {result.Refusal} ({result.Reason})");
        Check(!string.IsNullOrEmpty(result.Reason), $"{what}: a refusal needs a reason");
    }

    public static object New(Type type) => Activator.CreateInstance(type)!;
    public static object? Call(object target, string method, params object[] args) => target.GetType().GetMethod(method)!.Invoke(target, args);
    public static object? CallStatic(Type type, string method, params object[] args) => type.GetMethod(method)!.Invoke(null, args);
    public static object? Get(object target, string field) => target.GetType().GetField(field)!.GetValue(target);
    public static void Set(object target, string field, object value) => target.GetType().GetField(field)!.SetValue(target, value);
}
