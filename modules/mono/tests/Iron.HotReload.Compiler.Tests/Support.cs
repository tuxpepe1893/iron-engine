using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Iron.HotReload.Compiler;

namespace Iron.HotReload.Compiler.Tests;

internal static class T
{
    public static int Checks;
    public static void Check(bool condition, string message)
    {
        Checks++;
        if (!condition) throw new Exception("FAILED: " + message);
    }

    public static void Equal<TValue>(TValue expected, TValue actual, string message) =>
        Check(EqualityComparer<TValue>.Default.Equals(expected, actual), $"{message} (expected {expected}, got {actual})");

    public static void Log(string line) => Console.WriteLine("    " + line);
}

/// <summary>A throw-away project directory that the service compiles with a static (MSBuild-free) evaluator.</summary>
internal sealed class TempProject : IDisposable
{
    public string Dir { get; }
    public string ProjectPath => Path.Combine(Dir, "Fixture.csproj");
    public StaticProjectEvaluator Evaluator { get; }
    public CompilerService Service { get; }
    public List<string> Defines { get; } = new() { "TRACE", "DEBUG" };
    public List<string> Analyzers { get; } = new();

    private static readonly string[] References = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator)
        .Where(p => Path.GetFileName(p) is var n && (n.StartsWith("System.") || n is "netstandard.dll" or "mscorlib.dll" or "Microsoft.CSharp.dll"))
        .ToArray();

    public TempProject(IReadOnlyDictionary<string, string> files, Func<CompilerOptions, CompilerOptions>? configure = null, params ISourceGenerator[] generators)
    {
        Dir = PathCanonical(Path.Combine(Path.GetTempPath(), "iron-compiler-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(Dir);
        File.WriteAllText(ProjectPath, "<Project />");
        foreach (var (path, text) in files) Write(path, text);
        Evaluator = new StaticProjectEvaluator(() => Model());
        var options = new CompilerOptions
        {
            ProjectPath = ProjectPath,
            Evaluator = Evaluator,
            AdditionalGenerators = generators,
            IsGeneratorBodyInsensitive = t => t.Name.StartsWith("DeclOnly"),
        };
        Service = new CompilerService(configure?.Invoke(options) ?? options);
    }

    public static string PathCanonical(string path)
    {
        // macOS: /var is a symlink to /private/var and FSEvents reports the real path.
        return OperatingSystem.IsMacOS() && path.StartsWith("/var/") ? "/private" + path : path;
    }

    public ProjectModel Model()
    {
        var sources = Directory.EnumerateFiles(Dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .OrderBy(f => f, StringComparer.Ordinal);
        return ProjectModel.Create(ProjectPath, "Fixture", sources, References, new Dictionary<string, string> { ["Nullable"] = "disable", ["AllowUnsafeBlocks"] = "true" },
            inputFiles: new[] { ProjectPath }, defines: Defines, analyzers: Analyzers);
    }

    public string Abs(string relative) => Path.Combine(Dir, relative);

    public string Write(string relative, string text)
    {
        var path = Abs(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    public void Delete(string relative) => File.Delete(Abs(relative));

    public Task<CompileResult> Compile(params string[] relative) =>
        Service.CompileAsync(relative.Length == 0 ? null : relative.Select(Abs).ToArray());

    public void Dispose()
    {
        Service.Dispose();
        try { Directory.Delete(Dir, recursive: true); } catch (IOException) { }
    }
}

/// <summary>An assembly loaded from a compiled image into a collectible context, with MetadataUpdater delta application.</summary>
internal sealed class LoadedImage
{
    public AssemblyLoadContext Context { get; }
    public Assembly Assembly { get; }
    public Guid Mvid { get; }

    public LoadedImage(AssemblyImage image, IEnumerable<string>? probePaths = null)
    {
        Context = new AssemblyLoadContext("fixture", isCollectible: true);
        if (probePaths is not null)
        {
            var byName = probePaths.GroupBy(p => Path.GetFileNameWithoutExtension(p), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            Context.Resolving += (context, name) => name.Name is not null && byName.TryGetValue(name.Name, out var path) ? context.LoadFromAssemblyPath(path) : null;
        }
        Assembly = Context.LoadFromStream(new MemoryStream(image.Assembly), new MemoryStream(image.Pdb));
        Mvid = image.Mvid;
    }

    public static bool UpdatesSupported => MetadataUpdater.IsSupported;

    public void Apply(DeltaResult delta)
    {
        T.Equal(Mvid, delta.ModuleMvid, "delta targets the loaded module");
        MetadataUpdater.ApplyUpdate(Assembly, delta.Metadata, delta.IL, delta.Pdb);
    }

    public object? Call(string type, string method, params object?[] args)
    {
        var t = Assembly.GetType(type) ?? throw new Exception("no type " + type);
        var m = t.GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance) ?? throw new Exception("no method " + method);
        return m.Invoke(m.IsStatic ? null : Activator.CreateInstance(t), args);
    }

    public WeakReference Unload()
    {
        var weak = new WeakReference(Context);
        Context.Unload();
        return weak;
    }
}

internal sealed class Table
{
    private readonly List<(string, string)> _rows = new();
    public void Add(string name, string value) => _rows.Add((name, value));
    public void Print()
    {
        Console.WriteLine("  timings:");
        foreach (var (n, v) in _rows) Console.WriteLine($"    {n,-58} {v}");
    }
}
