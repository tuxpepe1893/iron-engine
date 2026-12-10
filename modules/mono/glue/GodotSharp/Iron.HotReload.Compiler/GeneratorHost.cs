// Iron Engine, MIT License.

using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Iron.HotReload.Compiler;

public enum GeneratorReusePolicy
{
    /// <summary>Re-run every generator on every structural compile (what <c>dotnet build</c> does).</summary>
    AlwaysRun,
    /// <summary>
    /// Replay a generator's previous output (the very same generated syntax trees) unless its inputs changed: generators that only read
    /// declarations are re-run only when a declaration, attribute, using or field initializer changed; all other generators only when any text changed.
    /// </summary>
    ReplayWhenInputsUnchanged,
}

/// <summary>What one generator did during a compile.</summary>
public sealed record GeneratorRunInfo(string Name, bool Ran, double Milliseconds, int GeneratedFiles);

internal sealed class GeneratorHost : IDisposable
{
    internal sealed record SlotState(GeneratorDriver Driver, ImmutableArray<SyntaxTree> Trees, ImmutableArray<Diagnostic> Diagnostics, ulong DeclKey, ulong TextKey, ulong EnvKey);

    private sealed class Slot
    {
        public required ISourceGenerator Generator;
        public required string Name;
        public required bool BodyInsensitive;
        public SlotState? State;
    }

    internal sealed class Run
    {
        internal required SlotState?[] States;
        public ImmutableArray<SyntaxTree> Trees { get; init; }
        public ImmutableArray<Diagnostic> Diagnostics { get; init; }
        public IReadOnlyList<GeneratorRunInfo> Infos { get; init; } = Array.Empty<GeneratorRunInfo>();
    }

    private readonly List<Slot> _slots = new();
    private readonly AnalyzerLoader _loader = new();
    /// <summary>An analyzer that exists but failed to load (bad image, load or construction exception). Its generators are missing, so callers may want to give up on the in-process compiler.</summary>
    public const string LoadFailedId = "ZHR0001";
    /// <summary>An analyzer that is absent or holds no generators (a support dll, a restore race). Reported, but harmless on its own.</summary>
    public const string NotLoadedId = "ZHR0002";
    public List<DiagnosticInfo> LoadDiagnostics { get; } = new();

    public GeneratorHost(IEnumerable<string> analyzerPaths, IEnumerable<ISourceGenerator> extra, Func<Type, bool> isBodyInsensitive, Func<Type, bool> isSkipped)
    {
        foreach (var path in analyzerPaths)
        {
            try
            {
                if (!File.Exists(path))
                {
                    LoadDiagnostics.Add(new DiagnosticInfo(NotLoadedId, DiagnosticLevel.Warning, $"analyzer {Path.GetFileName(path)} not found, its source generators are not run: {path}", path, 0, 0, 0, 0));
                    continue;
                }
                var reference = new AnalyzerFileReference(path, _loader);
                reference.AnalyzerLoadFailed += (_, e) =>
                {
                    LoadDiagnostics.Add(new DiagnosticInfo(e.ErrorCode == AnalyzerLoadFailureEventArgs.FailureErrorCode.NoAnalyzers ? NotLoadedId : LoadFailedId, DiagnosticLevel.Warning,
                        $"analyzer {Path.GetFileName(path)} ({e.ErrorCode}): {e.Message}{(e.TypeName is { Length: > 0 } type ? " [" + type + "]" : "")}{(e.Exception is { } reason ? " (" + Describe(reason) + ")" : "")}",
                        path, 0, 0, 0, 0));
                };
                foreach (var generator in reference.GetGenerators(LanguageNames.CSharp))
                    AddSlot(generator, isBodyInsensitive, isSkipped);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LoadDiagnostics.Add(new DiagnosticInfo(LoadFailedId, DiagnosticLevel.Warning, $"could not load analyzer {path}: {e.Message}", path, 0, 0, 0, 0));
            }
        }
        foreach (var generator in extra) AddSlot(generator, isBodyInsensitive, isSkipped);
    }

    private static string Describe(Exception exception)
    {
        while (exception is TargetInvocationException or TypeInitializationException && exception.InnerException is { } inner) exception = inner;
        return exception.GetType().Name + ": " + exception.Message;
    }

    private void AddSlot(ISourceGenerator generator, Func<Type, bool> isBodyInsensitive, Func<Type, bool> isSkipped)
    {
        var type = generator.GetGeneratorType();
        if (isSkipped(type)) return;
        _slots.Add(new Slot { Generator = generator, Name = type.Name, BodyInsensitive = isBodyInsensitive(type) });
    }

    public int Count => _slots.Count;

    /// <summary>Names the loaded generators and the exact build of each; part of the compile cache key.</summary>
    public IEnumerable<string> Identities => _slots.Select(s => s.Generator.GetGeneratorType() is var type ? type.FullName + "@" + type.Module.ModuleVersionId : "");

    public Run Execute(
        Compilation input, CSharpParseOptions parseOptions, AnalyzerConfigOptionsProvider options, ImmutableArray<AdditionalText> additionalTexts,
        ulong declKey, ulong textKey, ulong envKey, GeneratorReusePolicy policy, CancellationToken cancellationToken)
    {
        var states = new SlotState?[_slots.Count];
        var infos = new GeneratorRunInfo[_slots.Count];
        Parallel.For(0, _slots.Count, new ParallelOptions { CancellationToken = cancellationToken }, i =>
        {
            var slot = _slots[i];
            var previous = slot.State;
            var replay = policy == GeneratorReusePolicy.ReplayWhenInputsUnchanged && previous is not null && previous.EnvKey == envKey &&
                (slot.BodyInsensitive ? previous.DeclKey == declKey : previous.TextKey == textKey);
            if (replay)
            {
                states[i] = previous;
                infos[i] = new GeneratorRunInfo(slot.Name, false, 0, previous!.Trees.Length);
                return;
            }
            var watch = Stopwatch.StartNew();
            var driver = previous?.Driver ?? CSharpGeneratorDriver.Create(ImmutableArray.Create(slot.Generator), additionalTexts, parseOptions, options);
            driver = driver.RunGenerators(input, cancellationToken);
            var result = driver.GetRunResult().Results[0];
            var diagnostics = result.Diagnostics;
            if (result.Exception is not null)
                diagnostics = diagnostics.Add(Diagnostic.Create(new DiagnosticDescriptor("ZHR0002", "Generator failed", $"Generator {slot.Name} threw {result.Exception.GetType().Name}: {result.Exception.Message}",
                    "IronHotReload", DiagnosticSeverity.Warning, true), Location.None));
            var trees = result.GeneratedSources.Select(s => s.SyntaxTree).ToImmutableArray();
            states[i] = new SlotState(driver, trees, diagnostics, declKey, textKey, envKey);
            infos[i] = new GeneratorRunInfo(slot.Name, true, watch.Elapsed.TotalMilliseconds, trees.Length);
        });
        return new Run
        {
            States = states,
            Trees = states.SelectMany(s => s!.Trees).ToImmutableArray(),
            Diagnostics = states.SelectMany(s => s!.Diagnostics).ToImmutableArray(),
            Infos = infos,
        };
    }

    public void Commit(Run run)
    {
        for (var i = 0; i < _slots.Count; i++) _slots[i].State = run.States[i];
    }

    public void Reset()
    {
        foreach (var slot in _slots) slot.State = null;
    }

    public void Dispose() => _loader.Dispose();

    // ----- analyzer plumbing -------------------------------------------------------------------------------------------------

    /// <summary>
    /// Roslyn itself (and the types it exchanges with generators) must come from the host so generators and the compiler agree on them. The host
    /// is not necessarily the default load context (the engine loads this assembly into its own plugin context), and the default context may
    /// by now hold another copy of Roslyn that the editor loaded for itself: a generator that first runs late (a compile restored from the cache
    /// runs none) would bind to that one and fail with MissingMethodException. Asking the host before the default context is probed fixes the binding.
    /// </summary>
    private sealed class AnalyzerContext : AssemblyLoadContext
    {
        public AnalyzerContext() : base("Iron.HotReload.Compiler.Analyzers", isCollectible: true) { }

        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name is null || !(name.Name.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal) || name.Name is "System.Collections.Immutable" or "System.Reflection.Metadata")) return null;
            var host = GetLoadContext(typeof(Microsoft.CodeAnalysis.Compilation).Assembly);
            if (host is not null && !ReferenceEquals(host, this))
                foreach (var loaded in host.Assemblies)
                    if (string.Equals(loaded.GetName().Name, name.Name, StringComparison.Ordinal)) return loaded;
            return null;
        }
    }

    private sealed class AnalyzerLoader : IAnalyzerAssemblyLoader, IDisposable
    {
        private readonly AssemblyLoadContext _context = new AnalyzerContext();
        private readonly List<string> _directories = new();
        private readonly Dictionary<string, Assembly> _loaded = new(StringComparer.Ordinal);

        public AnalyzerLoader() => _context.Resolving += Resolve;

        private Assembly? Resolve(AssemblyLoadContext context, AssemblyName name)
        {
            lock (_directories)
                foreach (var directory in _directories)
                {
                    var candidate = Path.Combine(directory, name.Name + ".dll");
                    if (File.Exists(candidate)) return context.LoadFromAssemblyPath(candidate);
                }
            return null;
        }

        public Assembly LoadFromPath(string fullPath)
        {
            fullPath = Path.GetFullPath(fullPath);
            lock (_loaded)
            {
                if (_loaded.TryGetValue(fullPath, out var existing)) return existing;
                AddDependencyLocation(fullPath);
                return _loaded[fullPath] = _context.LoadFromAssemblyPath(fullPath);
            }
        }

        public void AddDependencyLocation(string fullPath)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(fullPath));
            if (directory is null) return;
            lock (_directories)
                if (!_directories.Contains(directory)) _directories.Add(directory);
        }

        public void Dispose()
        {
            _context.Resolving -= Resolve;
            try { _context.Unload(); } catch (InvalidOperationException) { }
        }
    }

    internal static AnalyzerConfigOptionsProvider CreateOptionsProvider(IEnumerable<string> editorConfigFiles, out ulong hash)
    {
        var configs = new List<AnalyzerConfig>();
        var seed = 0UL;
        foreach (var file in editorConfigFiles)
        {
            var text = SourceCache.TryReadText(file, out _);
            if (text is null) continue;
            seed = ContentHash.Combine(seed, ContentHash.OfText(text));
            configs.Add(AnalyzerConfig.Parse(text, file));
        }
        hash = seed;
        return new ConfigProvider(AnalyzerConfigSet.Create(configs));
    }

    private sealed class ConfigProvider : AnalyzerConfigOptionsProvider
    {
        private readonly AnalyzerConfigSet _set;
        public ConfigProvider(AnalyzerConfigSet set) { _set = set; GlobalOptions = new Options(set.GlobalConfigOptions.AnalyzerOptions); }
        public override AnalyzerConfigOptions GlobalOptions { get; }
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new Options(_set.GetOptionsForSourcePath(tree.FilePath).AnalyzerOptions);
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => new Options(_set.GetOptionsForSourcePath(textFile.Path).AnalyzerOptions);
    }

    private sealed class Options : AnalyzerConfigOptions
    {
        private readonly ImmutableDictionary<string, string> _values;
        public Options(ImmutableDictionary<string, string> values) => _values = values;
        public override bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value) => _values.TryGetValue(key, out value);
        public override IEnumerable<string> Keys => _values.Keys;
    }

    internal sealed class FileText : AdditionalText
    {
        private readonly SourceText _text;
        public FileText(string path, SourceText text) { Path = path; _text = text; }
        public override string Path { get; }
        public override SourceText GetText(CancellationToken cancellationToken = default) => _text;
    }
}
