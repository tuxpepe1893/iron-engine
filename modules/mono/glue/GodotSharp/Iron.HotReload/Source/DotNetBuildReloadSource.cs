using System.Text.RegularExpressions;

namespace Iron.HotReload;

/// <summary>
/// The fallback source: a project watcher that runs `dotnet build` and publishes the output as a generation.
/// Every update is a Swap. The project is evaluated once (again only after the project files change), so a save
/// costs one `dotnet build` and nothing else.
/// </summary>
public sealed partial class DotNetBuildReloadSource : IReloadSource
{
    private readonly BuildWatcher _watcher;

    public DotNetBuildReloadSource(ReloadSourceContext context, TimeSpan? debounce = null)
    {
        _watcher = new BuildWatcher(context.Project, context.ArtifactDirectory, context.Configuration, context.PackageCache, debounce);
    }

    /// <summary>Project evaluations (`dotnet msbuild`) and builds (`dotnet build`) started so far.</summary>
    public (int Evaluations, int Builds) ProcessLaunches => (_watcher.Evaluations, _watcher.Builds);

    public string Name => ReloadSources.DotNet;
    public bool SupportsDelta => false;
    public long Revision => _watcher.Revision;
    public void Start() => _watcher.Start();
    public void RequestBuild() => _watcher.RequestBuild();
    // This source never produces deltas, so a refused delta cannot happen; a plain rebuild is the right answer anyway.
    public void RequireSwap(string reason) => _watcher.RequestBuild();
    public void Dispose() => _watcher.Dispose();

    public ReloadUpdate? TakeLatest()
    {
        var build = _watcher.TakeLatest();
        if (build == null) return null;
        var stages = new ReloadStages { Watch = build.WatchTime, Compile = build.BuildTime - build.PublishTime, Emit = build.PublishTime };
        if (build.GenerationDirectory != null)
            return new ReloadUpdate(build.Revision, ReloadUpdateKind.Swap)
            {
                GenerationDirectory = build.GenerationDirectory,
                Stages = stages,
                ChangedAtUtc = build.ChangedAtUtc,
                Reason = "dotnet build produces whole assemblies",
            };
        var diagnostics = ParseDiagnostics(build.Diagnostic);
        return new ReloadUpdate(build.Revision, ReloadUpdateKind.Failed)
        {
            Diagnostics = diagnostics,
            Stages = stages,
            ChangedAtUtc = build.ChangedAtUtc,
            Reason = Summarize(diagnostics, build.Diagnostic),
        };
    }

    public static string Summarize(IReadOnlyList<ReloadDiagnostic> diagnostics, string? raw)
    {
        var errors = diagnostics.Where(d => d.IsError).Take(5).Select(d => d.ToString()).ToArray();
        return errors.Length > 0 ? string.Join('\n', errors) : raw?.Trim() ?? "The build failed.";
    }

    // path(12,34): error CS1002: ; expected [/path/Project.csproj]
    // path(12,34,12,40): warning CS0168: ...   and   MSBUILD : error MSB1009: ...
    [GeneratedRegex(@"^(?:(?<file>.+?)\((?<line>\d+)(?:,(?<column>\d+))?(?:,\d+,\d+)?\)|(?<origin>[^:\r\n]+?)) ?: (?<severity>error|warning) (?<id>[A-Za-z]+\d+): (?<message>.*?)(?: \[[^\]]+\])?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex DiagnosticLine();

    /// <summary>Parses MSBuild console output into structured diagnostics. Duplicates (one per target framework or project) are removed.</summary>
    public static IReadOnlyList<ReloadDiagnostic> ParseDiagnostics(string? output)
    {
        if (string.IsNullOrEmpty(output)) return Array.Empty<ReloadDiagnostic>();
        var result = new List<ReloadDiagnostic>();
        var seen = new HashSet<ReloadDiagnostic>();
        foreach (var line in output.Split('\n'))
        {
            var match = DiagnosticLine().Match(line.TrimEnd('\r'));
            if (!match.Success) continue;
            var file = match.Groups["file"].Success ? match.Groups["file"].Value.Trim() : null;
            _ = int.TryParse(match.Groups["line"].Value, out var lineNumber);
            _ = int.TryParse(match.Groups["column"].Value, out var column);
            var diagnostic = new ReloadDiagnostic(match.Groups["severity"].Value, match.Groups["id"].Value, match.Groups["message"].Value.Trim(), file, lineNumber, column);
            if (seen.Add(diagnostic)) result.Add(diagnostic);
        }
        return result;
    }
}
