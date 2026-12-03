using System.Collections;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Iron.HotReload;

// Test fixtures are compiled in memory: a "before" and an "after" assembly with the same identity, loaded into
// collectible generation contexts exactly as the reload coordinator does, so every case exercises the real swap.
internal sealed class Fx : IDisposable
{
    public Generation Old = null!;
    public Generation New = null!;
    public MigrationContext Ctx = null!;
    public string Directory = "";

    public Type OldType(string name) => Old.Entry.GetType(name) ?? throw new Exception($"old type {name} not found");
    public Type NewType(string name) => New.Entry.GetType(name) ?? throw new Exception($"new type {name} not found");
    public object Create(string type, params object?[] args) => Activator.CreateInstance(OldType(type), args)!;
    public object CreateNew(string type, params object?[] args) => Activator.CreateInstance(NewType(type), args)!;

    public object? Mig(object? value, string path = "root") => Ctx.Migrate(value, path);
    public T Mig<T>(object? value, string path = "root") => (T)Ctx.Migrate(value, path)!;

    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;
    public static object? Get(object o, string field)
    {
        for (var t = o.GetType(); t != null; t = t.BaseType)
            if (t.GetField(field, All | BindingFlags.DeclaredOnly) is { } f) return f.GetValue(o);
        throw new Exception($"no field {field} on {o.GetType()}");
    }
    public static void Set(object o, string field, object? value)
    {
        for (var t = o.GetType(); t != null; t = t.BaseType)
            if (t.GetField(field, All | BindingFlags.DeclaredOnly) is { } f) { f.SetValue(o, value); return; }
        throw new Exception($"no field {field} on {o.GetType()}");
    }
    public static object? Call(object o, string method, params object?[] args)
    {
        for (var t = o.GetType(); t != null; t = t.BaseType)
            if (t.GetMethod(method, All | BindingFlags.DeclaredOnly) is { } m) return m.Invoke(m.IsStatic ? null : o, args);
        throw new Exception($"no method {method} on {o.GetType()}");
    }
    public static object? CallStatic(Type type, string method, params object?[] args) => type.GetMethod(method, All)!.Invoke(null, args);
    public static object? GetStatic(Type type, string field) => type.GetField(field, All)!.GetValue(null);
    public static void SetStatic(Type type, string field, object? value) => type.GetField(field, All)!.SetValue(null, value);

    /// <summary>Migrates the statistics of the named old types and writes them into the new assembly, as the coordinator does.</summary>
    public void MigrateStatics(params string[] types)
    {
        foreach (var (field, value) in Ctx.PrepareStatics(types.Select(OldType).ToArray()))
            field.SetValue(null, value);
    }

    public void Dispose() { }
}

internal static class H
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "iron-hotreload-migration-" + Guid.NewGuid().ToString("N"));
    private static readonly List<MetadataReference> References = BuildReferences();

    private static List<MetadataReference> BuildReferences()
    {
        var trusted = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
        var list = trusted.Where(p => !Path.GetFileName(p).StartsWith("Microsoft.CodeAnalysis") || false)
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToList();
        return list;
    }

    public static void Cleanup() { try { Directory.Delete(Root, true); } catch { } }

    public static Generation Compile(string name, string source) => Compile(name, source, out _);

    public static Generation Compile(string name, string source, out string directory)
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = CSharpCompilation.Create("Fx", new[] { tree }, References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Debug,
                allowUnsafe: true, nullableContextOptions: NullableContextOptions.Disable));
        var build = Path.Combine(Root, name + "-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(build);
        EmitResult emitted;
        using (var stream = File.Create(Path.Combine(build, "Fx.dll")))
            emitted = compilation.Emit(stream);
        if (!emitted.Success)
            throw new Exception("fixture does not compile:\n" + string.Join("\n", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        // The generation loader only shares persistent assemblies; the fixture references Iron.HotReload by name.
        var published = GenerationArtifact.Publish(build, Path.Combine(Root, "generations"), "Fx.dll");
        directory = published;
        return Generation.Load(published, typeof(Native.NativeSignal).Assembly);
    }

    public static Fx Build(string before, string after, MigrationOptions? options = null, params IReloadAdapter[] adapters)
    {
        var fx = new Fx { Old = Compile("before", Prelude + before), New = Compile("after", Prelude + after) };
        fx.Ctx = new MigrationContext(fx.New.ReplacementsFor(fx.Old), options, adapters);
        return fx;
    }

    // Shared using directives so each fixture only states what it tests. Line count is kept at one line.
    public const string Prelude = "using System; using System.Collections; using System.Collections.Generic; using System.Collections.Concurrent; using System.Linq; using System.Runtime.CompilerServices; using System.Threading; using System.Threading.Tasks; using Iron.HotReload; ";

    public static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static void Throws<T>(Action action, string message, string? contains = null) where T : Exception
    {
        try { action(); }
        catch (T e) { if (contains != null && !e.Message.Contains(contains)) throw new Exception($"{message}: wrong reason '{e.Message}'"); return; }
        throw new Exception(message + ": expected " + typeof(T).Name);
    }
}
