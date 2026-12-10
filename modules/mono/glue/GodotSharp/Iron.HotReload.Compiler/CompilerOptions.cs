// Iron Engine, MIT License.

using Microsoft.CodeAnalysis;

namespace Iron.HotReload.Compiler;

public sealed class CompilerOptions
{
    /// <summary>The project (csproj) to compile. Also the key used by the evaluator.</summary>
    public required string ProjectPath { get; init; }

    /// <summary>Evaluates the project. Defaults to <see cref="MSBuildProjectEvaluator"/>.</summary>
    public IProjectEvaluator? Evaluator { get; init; }

    /// <summary>When false every change is compiled structurally (useful as an escape hatch).</summary>
    public bool EnableDeltas { get; init; } = true;

    /// <summary>
    /// The Edit and Continue capabilities the runtime that applies the deltas reports (<c>MetadataUpdater.GetCapabilities()</c>, space separated).
    /// A body edit that makes Roslyn add members or types (a new lambda or closure, a state machine) is a delta only if the runtime reports what it
    /// needs (AddMethodToExistingType, AddStaticFieldToExistingType, AddInstanceFieldToExistingType, NewTypeDefinition, the Generic* variants);
    /// otherwise, and by default (empty), such an edit falls back to a structural build.
    /// </summary>
    public string RuntimeCapabilities { get; init; } = "";

    public GeneratorReusePolicy GeneratorPolicy { get; init; } = GeneratorReusePolicy.ReplayWhenInputsUnchanged;

    /// <summary>Generators that only read declarations (not method bodies). Their output is replayed while declarations are unchanged.</summary>
    public Func<Type, bool> IsGeneratorBodyInsensitive { get; init; } = DefaultBodyInsensitive;

    /// <summary>Extra in-process generators, in addition to the analyzers the project references.</summary>
    public IReadOnlyList<ISourceGenerator> AdditionalGenerators { get; init; } = Array.Empty<ISourceGenerator>();

    /// <summary>
    /// Generators that are not run at all. Their output is metadata for editor and export tooling (Godot's NativeDependenciesGenerator walks the
    /// semantic model of every syntax node, 4 to 7 s on a 179-file project) and nothing in a running, hot-reloaded game reads it. The default
    /// skips only that one; the image produced by a structural compile therefore lacks the <c>Iron.NativeDependencies.*</c> assembly metadata.
    /// </summary>
    public Func<Type, bool> IsGeneratorSkipped { get; init; } = DefaultSkipped;

    /// <summary>
    /// Where structural compiles are kept between runs (null: no cache). An entry is looked up by a hash of every compile input (sources, the metadata of
    /// every reference, options, analyzers, embedded resources), so an unchanged project starts without running generators or the emitter.
    /// </summary>
    public string? CacheDirectory { get; init; }

    /// <summary>The cache is trimmed, least recently used first, to this many bytes.</summary>
    public long CacheLimitBytes { get; init; } = 256L * 1024 * 1024;

    /// <summary>Trailing-edge debounce of the file watcher.</summary>
    public int DebounceMilliseconds { get; init; } = 30;

    public IReadOnlyList<string> IgnoredDirectories { get; init; } = SourceWatcher.DefaultIgnoredDirectories;

    /// <summary>The options of another project of a <see cref="CompileGroup"/>: everything but the project and how it is evaluated.</summary>
    internal CompilerOptions ForProject(string projectPath, IProjectEvaluator evaluator) => new()
    {
        ProjectPath = projectPath,
        Evaluator = evaluator,
        EnableDeltas = EnableDeltas,
        RuntimeCapabilities = RuntimeCapabilities,
        GeneratorPolicy = GeneratorPolicy,
        IsGeneratorBodyInsensitive = IsGeneratorBodyInsensitive,
        AdditionalGenerators = AdditionalGenerators,
        IsGeneratorSkipped = IsGeneratorSkipped,
        CacheDirectory = CacheDirectory,
        CacheLimitBytes = CacheLimitBytes,
        DebounceMilliseconds = DebounceMilliseconds,
        IgnoredDirectories = IgnoredDirectories,
    };

    public static bool DefaultSkipped(Type generator) => generator.Name == "NativeDependenciesGenerator";

    /// <summary>Godot.SourceGenerators members that only read declaration-level syntax.</summary>
    public static bool DefaultBodyInsensitive(Type generator) => generator.Name is
        "ScriptPropertiesGenerator" or "ScriptMethodsGenerator" or "ScriptSignalsGenerator" or "ScriptPathAttributeGenerator" or
        "ScriptSerializationGenerator" or "ScriptRegistrarGenerator" or "GodotPluginsInitializerGenerator";
}
