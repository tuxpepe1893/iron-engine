// Iron Engine, MIT License.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Iron.HotReload.Compiler;

/// <summary>An EmbeddedResource as the compiler sees it: the manifest resource name and the file whose bytes are embedded (a .resx is the .resources file generated from it).</summary>
public readonly record struct ProjectResource(string Name, string Path);

/// <summary>
/// Everything the compiler needs to know about a project, produced by one MSBuild evaluation (or built by hand).
/// Re-evaluated only when a project input changes or the Compile glob gains or loses a file.
/// </summary>
public sealed class ProjectModel
{
    public required string ProjectPath { get; init; }
    public string ProjectDirectory => Path.GetDirectoryName(ProjectPath) ?? "";
    public required string AssemblyName { get; init; }
    /// <summary>Full paths of the Compile items, in MSBuild order.</summary>
    public required ImmutableArray<string> SourceFiles { get; init; }
    public required ImmutableArray<string> References { get; init; }
    public ImmutableArray<string> Analyzers { get; init; } = ImmutableArray<string>.Empty;
    public ImmutableArray<string> AdditionalFiles { get; init; } = ImmutableArray<string>.Empty;
    public ImmutableArray<string> EditorConfigFiles { get; init; } = ImmutableArray<string>.Empty;
    /// <summary>Full paths of the projects this one references (ProjectReference items that contribute an assembly).</summary>
    public ImmutableArray<string> ProjectReferences { get; init; } = ImmutableArray<string>.Empty;
    public ImmutableArray<ProjectResource> Resources { get; init; } = ImmutableArray<ProjectResource>.Empty;
    /// <summary>The assembly this project builds (MSBuild TargetPath); another project's references name it when it ProjectReferences this one.</summary>
    public string OutputPath => Properties.TryGetValue("TargetPath", out var path) && path.Length > 0 ? path : "";
    /// <summary>Files whose change invalidates this model (project, props/targets, global.json, assets file...).</summary>
    public ImmutableArray<string> InputFiles { get; init; } = ImmutableArray<string>.Empty;
    public ImmutableDictionary<string, string> Properties { get; init; } = ImmutableDictionary<string, string>.Empty;
    public required CSharpParseOptions ParseOptions { get; init; }
    public required CSharpCompilationOptions CompilationOptions { get; init; }

    /// <summary>Changes whenever parse options (defines, language version) change, which forces every tree to be re-parsed.</summary>
    public string ParseKey => _parseKey ??= string.Join('|', ParseOptions.LanguageVersion, ParseOptions.DocumentationMode,
        string.Join(';', ParseOptions.PreprocessorSymbolNames.OrderBy(s => s, StringComparer.Ordinal)),
        string.Join(';', ParseOptions.Features.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => f.Key + "=" + f.Value)));
    private string? _parseKey;

    /// <summary>Changes whenever compilation options change (these cannot be applied as a delta).</summary>
    public string OptionsKey => _optionsKey ??= ParseKey + "|" + string.Join('|',
        CompilationOptions.OutputKind, CompilationOptions.AllowUnsafe, CompilationOptions.NullableContextOptions,
        CompilationOptions.CheckOverflow, CompilationOptions.WarningLevel, CompilationOptions.GeneralDiagnosticOption,
        string.Join(';', CompilationOptions.SpecificDiagnosticOptions.OrderBy(o => o.Key, StringComparer.Ordinal).Select(o => o.Key + "=" + o.Value)),
        AssemblyName);
    private string? _optionsKey;

    public static ProjectModel Create(
        string projectPath,
        string assemblyName,
        IEnumerable<string> sourceFiles,
        IEnumerable<string> references,
        IReadOnlyDictionary<string, string>? properties = null,
        IEnumerable<string>? analyzers = null,
        IEnumerable<string>? additionalFiles = null,
        IEnumerable<string>? editorConfigFiles = null,
        IEnumerable<string>? inputFiles = null,
        IEnumerable<string>? defines = null,
        IEnumerable<string>? projectReferences = null,
        IEnumerable<ProjectResource>? resources = null)
    {
        var props = (properties ?? new Dictionary<string, string>()).ToImmutableDictionary(StringComparer.OrdinalIgnoreCase);
        if (defines is not null)
            props = props.SetItem("DefineConstants", string.Join(';', defines));
        var (parse, options) = ProjectOptions.Build(assemblyName, props);
        return new ProjectModel
        {
            ProjectPath = Path.GetFullPath(projectPath),
            AssemblyName = assemblyName,
            SourceFiles = sourceFiles.Select(Path.GetFullPath).ToImmutableArray(),
            References = references.Select(Path.GetFullPath).ToImmutableArray(),
            Analyzers = (analyzers ?? Array.Empty<string>()).Select(Path.GetFullPath).ToImmutableArray(),
            AdditionalFiles = (additionalFiles ?? Array.Empty<string>()).Select(Path.GetFullPath).ToImmutableArray(),
            EditorConfigFiles = (editorConfigFiles ?? Array.Empty<string>()).Select(Path.GetFullPath).ToImmutableArray(),
            InputFiles = (inputFiles ?? Array.Empty<string>()).Select(Path.GetFullPath).ToImmutableArray(),
            ProjectReferences = (projectReferences ?? Array.Empty<string>()).Select(Path.GetFullPath).ToImmutableArray(),
            Resources = (resources ?? Array.Empty<ProjectResource>()).ToImmutableArray(),
            Properties = props,
            ParseOptions = parse,
            CompilationOptions = options,
        };
    }
}

/// <summary>Maps MSBuild properties onto Roslyn parse/compilation options (the subset that matters for Godot projects).</summary>
internal static class ProjectOptions
{
    public static (CSharpParseOptions, CSharpCompilationOptions) Build(string assemblyName, IReadOnlyDictionary<string, string> p)
    {
        string Get(string key) => p.TryGetValue(key, out var v) ? v.Trim() : "";
        bool Flag(string key) => string.Equals(Get(key), "true", StringComparison.OrdinalIgnoreCase);

        var version = LanguageVersion.Default;
        var requested = Get("LangVersion");
        if (requested.Length > 0 && !LanguageVersionFacts.TryParse(requested, out version))
            version = LanguageVersion.Default;
        if (version == LanguageVersion.Default) version = LanguageVersion.Latest;

        var defines = Get("DefineConstants").Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var documentation = Flag("GenerateDocumentationFile") ? DocumentationMode.Diagnose : DocumentationMode.None;
        var parse = new CSharpParseOptions(version, documentation, SourceCodeKind.Regular, defines);

        var kind = Get("OutputType").ToLowerInvariant() switch
        {
            "exe" => OutputKind.ConsoleApplication,
            "winexe" => OutputKind.WindowsApplication,
            _ => OutputKind.DynamicallyLinkedLibrary,
        };
        var nullable = Get("Nullable").ToLowerInvariant() switch
        {
            "enable" => NullableContextOptions.Enable,
            "warnings" => NullableContextOptions.Warnings,
            "annotations" => NullableContextOptions.Annotations,
            _ => NullableContextOptions.Disable,
        };
        var specific = new Dictionary<string, ReportDiagnostic>();
        foreach (var id in Get("NoWarn").Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            specific[id.StartsWith("CS", StringComparison.OrdinalIgnoreCase) || !id.All(char.IsDigit) ? id : "CS" + id.PadLeft(4, '0')] = ReportDiagnostic.Suppress;
        foreach (var id in Get("WarningsAsErrors").Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            specific[id] = ReportDiagnostic.Error;
        int warningLevel = int.TryParse(Get("WarningLevel"), out var level) ? level : 4;

        // Edit and Continue deltas need Debug codegen, so the optimization level is fixed regardless of the project's.
        var options = new CSharpCompilationOptions(kind, optimizationLevel: OptimizationLevel.Debug, allowUnsafe: Flag("AllowUnsafeBlocks"),
                nullableContextOptions: nullable, checkOverflow: Flag("CheckForOverflowUnderflow"), deterministic: true,
                warningLevel: warningLevel, platform: Platform.AnyCpu,
                generalDiagnosticOption: Flag("TreatWarningsAsErrors") ? ReportDiagnostic.Error : ReportDiagnostic.Default,
                specificDiagnosticOptions: specific, moduleName: assemblyName)
            .WithConcurrentBuild(true);
        return (parse, options);
    }
}
