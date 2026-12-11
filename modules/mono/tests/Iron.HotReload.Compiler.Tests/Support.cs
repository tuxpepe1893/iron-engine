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
    /// <summary>Embedded resources: manifest name to a file path relative to the project.</summary>
    public Dictionary<string, string> Resources { get; } = new();
    /// <summary>Reference assemblies in addition to the framework ones.</summary>
    public List<string> ExtraReferences { get; } = new();
    public CompilerOptions Options { get; }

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
        Options = configure?.Invoke(options) ?? options;
        Service = new CompilerService(Options);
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
        return ProjectModel.Create(ProjectPath, "Fixture", sources, References.Concat(ExtraReferences), new Dictionary<string, string> { ["Nullable"] = "disable", ["AllowUnsafeBlocks"] = "true" },
            inputFiles: new[] { ProjectPath }.Concat(Resources.Values.Select(Abs)), defines: Defines, analyzers: Analyzers,
            resources: Resources.Select(r => new ProjectResource(r.Key, Abs(r.Value))));
    }

    public string Abs(string relative) => Path.GetFullPath(Path.Combine(Dir, relative));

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
        GC.Collect();
        GC.WaitForPendingFinalizers();
        try { Directory.Delete(Dir, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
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
        Image = image;
    }

    public byte[]? Resource(string name)
    {
        using var stream = Assembly.GetManifestResourceStream(name);
        if (stream is null) return null;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    public AssemblyImage Image { get; }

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

/// <summary>A throw-away set of projects that reference each other with ProjectReference, compiled through a <see cref="CompileGroup"/> with an MSBuild-free evaluator.</summary>
internal sealed class TempGroup : IDisposable
{
    private sealed class MapEvaluator : IProjectEvaluator
    {
        public Func<string, ProjectModel> Model = null!;
        public int Count;
        public Task<ProjectModel> EvaluateAsync(string projectPath, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Count);
            return Task.FromResult(Model(projectPath));
        }
    }

    private static readonly string[] Framework = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator)
        .Where(p => Path.GetFileName(p) is var n && (n.StartsWith("System.") || n is "netstandard.dll" or "mscorlib.dll" or "Microsoft.CSharp.dll"))
        .ToArray();

    private readonly MapEvaluator _evaluator = new();
    private readonly Dictionary<string, string[]> _references;
    private readonly Dictionary<string, string> _unused = new();
    private readonly string? _cache;
    public string Dir { get; }
    public CompileGroup Group { get; }
    public int EvaluationCount => _evaluator.Count;
    /// <summary>The project that is compiled last (the game).</summary>
    public string Root { get; }

    /// <param name="projects">Name and ProjectReference names of every project; the last one is the root.</param>
    public TempGroup(IReadOnlyDictionary<string, string> files, params (string Name, string[] References)[] projects) : this(files, null, projects) { }

    /// <param name="cache">The compile cache directory of the groups this creates.</param>
    public TempGroup(IReadOnlyDictionary<string, string> files, string? cache, params (string Name, string[] References)[] projects)
    {
        _cache = cache;
        Dir = TempProject.PathCanonical(Path.Combine(Path.GetTempPath(), "iron-group-" + Guid.NewGuid().ToString("N")));
        _references = projects.ToDictionary(p => p.Name, p => p.References);
        Root = projects[^1].Name;
        foreach (var (name, _) in projects)
        {
            Directory.CreateDirectory(Path.Combine(Dir, name));
            File.WriteAllText(Project(name), "<Project />");
        }
        foreach (var (path, text) in files) Write(path, text);
        _evaluator.Model = path => Model(Path.GetFileNameWithoutExtension(path));
        Group = CreateGroup();
    }

    /// <summary>Another group over the same projects (a later start of the same game).</summary>
    public CompileGroup CreateGroup() =>
        new(new CompilerOptions { ProjectPath = Project(Root), Evaluator = _evaluator, DebounceMilliseconds = 30, CacheDirectory = _cache });

    /// <summary>Makes <paramref name="name"/> reference <paramref name="project"/> without consuming its assembly (an analyzer project reference, for example).</summary>
    public void ReferenceWithoutAssembly(string name, string project) => _unused[name] = project;

    public void SetReferences(string name, params string[] references) => _references[name] = references;

    public string Project(string name) => Path.Combine(Dir, name, name + ".csproj");
    public string Output(string name) => Path.Combine(Dir, name, "bin", name + ".dll");
    public string Abs(string relative) => Path.GetFullPath(Path.Combine(Dir, relative));

    private IEnumerable<string> Transitive(string name) =>
        _references[name].SelectMany(r => new[] { r }.Concat(Transitive(r))).Distinct();

    private ProjectModel Model(string name)
    {
        var sources = Directory.EnumerateFiles(Path.Combine(Dir, name), "*.cs", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal);
        return ProjectModel.Create(Project(name), name, sources, Framework.Concat(Transitive(name).Select(Output)),
            new Dictionary<string, string> { ["Nullable"] = "disable", ["TargetPath"] = Output(name) },
            inputFiles: new[] { Project(name) }, defines: new[] { "TRACE", "DEBUG" }, projectReferences: _references[name].Concat(_unused.TryGetValue(name, out var tool) ? new[] { tool } : Array.Empty<string>()).Select(Project));
    }

    public string Write(string relative, string text)
    {
        var path = Abs(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    public Task<GroupResult> Compile(params string[] relative) => Group.CompileAsync(relative.Length == 0 ? null : relative.Select(Abs).ToArray());

    public void Dispose()
    {
        Group.Dispose();
        try { Directory.Delete(Dir, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>The assemblies of a group result set loaded together into one collectible context, as the host's generation is; deltas apply to the matching module.</summary>
internal sealed class LoadedSet
{
    private readonly Dictionary<string, AssemblyImage> _images;
    public AssemblyLoadContext Context { get; } = new("fixture-set", isCollectible: true);
    public Dictionary<string, Assembly> Assemblies { get; } = new();

    public LoadedSet(IEnumerable<AssemblyImage> images)
    {
        _images = images.ToDictionary(i => i.AssemblyName);
        Context.Resolving += (context, name) => name.Name is not null && _images.TryGetValue(name.Name, out var image) ? Load(image) : null;
        foreach (var image in _images.Values) Load(image);
    }

    private Assembly Load(AssemblyImage image)
    {
        if (Assemblies.TryGetValue(image.AssemblyName, out var loaded)) return loaded;
        return Assemblies[image.AssemblyName] = Context.LoadFromStream(new MemoryStream(image.Assembly), new MemoryStream(image.Pdb));
    }

    public void Apply(DeltaResult delta) =>
        MetadataUpdater.ApplyUpdate(Assemblies[delta.AssemblyName], delta.Metadata, delta.IL, delta.Pdb);

    public object? Call(string assembly, string type, string method)
    {
        var t = Assemblies[assembly].GetType(type) ?? throw new Exception("no type " + type);
        return t.GetMethod(method, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null);
    }
}
