// Iron Engine, MIT License.

using Microsoft.CodeAnalysis;

namespace Iron.HotReload.Compiler;

public enum DiagnosticLevel
{
    Info,
    Warning,
    Error,
}

/// <summary>A compiler diagnostic in a form that does not depend on Roslyn types (ids, 1-based positions).</summary>
public sealed record DiagnosticInfo(
    string Id,
    DiagnosticLevel Level,
    string Message,
    string? FilePath,
    int Line,
    int Column,
    int EndLine,
    int EndColumn)
{
    public bool IsError => Level == DiagnosticLevel.Error;

    public override string ToString()
    {
        var location = FilePath is null ? "" : $"{FilePath}({Line},{Column}): ";
        return $"{location}{Level.ToString().ToLowerInvariant()} {Id}: {Message}";
    }

    internal static DiagnosticInfo From(Diagnostic diagnostic)
    {
        var level = diagnostic.Severity switch
        {
            DiagnosticSeverity.Error => DiagnosticLevel.Error,
            DiagnosticSeverity.Warning => DiagnosticLevel.Warning,
            _ => DiagnosticLevel.Info,
        };
        var span = diagnostic.Location.GetMappedLineSpan();
        if (!span.IsValid)
            return new DiagnosticInfo(diagnostic.Id, level, diagnostic.GetMessage(), null, 0, 0, 0, 0);
        var path = diagnostic.Location.SourceTree?.FilePath;
        if (string.IsNullOrEmpty(path)) path = span.Path;
        return new DiagnosticInfo(
            diagnostic.Id, level, diagnostic.GetMessage(),
            string.IsNullOrEmpty(path) ? null : path,
            span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1,
            span.EndLinePosition.Line + 1, span.EndLinePosition.Character + 1);
    }

    internal static IReadOnlyList<DiagnosticInfo> From(IEnumerable<Diagnostic> diagnostics)
        => diagnostics.Where(d => d.Severity != DiagnosticSeverity.Hidden && !d.IsSuppressed).Select(From).ToArray();
}
