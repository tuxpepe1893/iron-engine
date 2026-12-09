// Iron Engine, MIT License.

namespace Iron.HotReload.Compiler;

public enum CompileKind
{
    /// <summary>No source change that affects the compiled output (identical content, or only comments and whitespace).</summary>
    NoChange,
    /// <summary>Only member bodies changed: apply <see cref="CompileResult.Delta"/> with MetadataUpdater, no assembly swap and no instance migration.</summary>
    Delta,
    /// <summary>Declarations changed (or a delta was impossible): a complete new assembly is in <see cref="CompileResult.Image"/>.</summary>
    Structural,
    /// <summary>The sources do not compile. The service keeps its last good state; see <see cref="CompileResult.Diagnostics"/>.</summary>
    Failed,
}

/// <summary>A complete assembly and portable pdb emitted to memory.</summary>
public sealed class AssemblyImage
{
    public required string AssemblyName { get; init; }
    public required byte[] Assembly { get; init; }
    public required byte[] Pdb { get; init; }
    public required Guid Mvid { get; init; }
}

public sealed record StageTiming(string Stage, double Milliseconds);

public sealed class CompileResult
{
    public required CompileKind Kind { get; init; }
    /// <summary>For <see cref="CompileKind.Structural"/>: why a delta was not possible. For <see cref="CompileKind.Failed"/>: a short summary.</summary>
    public string? Reason { get; init; }
    public IReadOnlyList<DiagnosticInfo> Diagnostics { get; init; } = Array.Empty<DiagnosticInfo>();
    public DeltaResult? Delta { get; init; }
    public AssemblyImage? Image { get; init; }
    public IReadOnlyList<string> ChangedFiles { get; init; } = Array.Empty<string>();
    public IReadOnlyList<StageTiming> Timings { get; init; } = Array.Empty<StageTiming>();
    public IReadOnlyList<GeneratorRunInfo> Generators { get; init; } = Array.Empty<GeneratorRunInfo>();
    public double TotalMilliseconds { get; init; }
    /// <summary>Increases with every committed compile (Delta or Structural).</summary>
    public long Sequence { get; init; }
    /// <summary>True when this compile had to run MSBuild again (project input changed or a source file was added or removed).</summary>
    public bool ProjectReevaluated { get; init; }

    /// <summary>
    /// True while the generated output that reads method bodies (<c>Iron.NativeDependencies.*</c>, the reload fingerprints) may be out of date:
    /// a delta was committed and no structural compile has run the generators since. A delta result is always stale; a structural result never is
    /// (body-reading generators re-run whenever any text changed). A consumer of an image or of the loaded assembly must not trust that metadata
    /// while this is set; see <c>Iron.HotReload.GeneratedMetadata</c> for the runtime side.
    /// </summary>
    public bool GeneratedMetadataStale { get; init; }

    public bool Succeeded => Kind != CompileKind.Failed;

    public double Stage(string name) => Timings.Where(t => t.Stage == name).Sum(t => t.Milliseconds);

    public string FormatTimings() => string.Join(", ", Timings.Select(t => $"{t.Stage} {t.Milliseconds:0.#} ms")) + $" (total {TotalMilliseconds:0.#} ms)";

    public override string ToString() =>
        $"{Kind}{(Reason is null ? "" : " (" + Reason + ")")}: {FormatTimings()}";
}
