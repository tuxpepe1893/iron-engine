using System.Globalization;
using System.Text.Json;

namespace Iron.HotReload;

/// <summary>What the host did with one update, with the per-stage costs and the delta-or-swap decision.</summary>
public sealed record ReloadReport(
    ReloadResult Result,
    string Kind,
    string? Reason,
    ReloadStages Stages,
    TimeSpan SaveToApplied,
    IReadOnlyList<ReloadDiagnostic> Diagnostics,
    string Source)
{
    /// <summary>
    /// True when this process runs code that Edit and Continue deltas changed. Metadata that generators computed from method bodies
    /// (<c>Iron.NativeDependencies.*</c>, the reload fingerprints) describes the last full build, not the running code, so editor and export tooling must not
    /// read it out of the debug player as complete. See <see cref="GeneratedMetadata"/>.
    /// </summary>
    public bool GeneratedMetadataStale { get; init; }

    public const string KindDelta = "delta";
    public const string KindSwap = "swap";
    public const string KindNone = "none";

    /// <summary>The newest report published by this process.</summary>
    public static ReloadReport? Last { get; set; }

    public static string FormatDuration(double milliseconds) =>
        milliseconds < 1000
            ? milliseconds.ToString("F0", CultureInfo.InvariantCulture) + " ms"
            : (milliseconds / 1000).ToString("F1", CultureInfo.InvariantCulture) + " s";

    /// <summary>One-line summary: "Hot reloaded (delta) 140 ms", "Reloaded (swap) 1.2 s", "Reload failed: 2 errors".</summary>
    public string Headline
    {
        get
        {
            var time = FormatDuration((SaveToApplied > TimeSpan.Zero ? SaveToApplied : Stages.Total).TotalMilliseconds);
            return Result.Status switch
            {
                ReloadStatus.Applied when Kind == KindDelta => $"Hot reloaded (delta) {time}",
                ReloadStatus.Applied => $"Reloaded (swap) {time}",
                ReloadStatus.Rejected or ReloadStatus.Faulted => FailureHeadline(),
                _ => Result.Status.ToString(),
            };
        }
    }

    private string FailureHeadline()
    {
        var errors = Diagnostics.Count(d => d.IsError);
        if (Result.Status == ReloadStatus.Faulted) return "Reload faulted: restart required";
        return errors > 0 ? $"Reload failed: {errors} error{(errors == 1 ? "" : "s")}" : "Reload rejected";
    }

    /// <summary>The log line the engine prints. It starts with "C# hot reload {Status}:" so scripts can match on it.</summary>
    public string LogLine()
    {
        // A rejection explains itself; an applied reload says why it was a swap rather than a delta.
        var text = Result.Status is ReloadStatus.Rejected or ReloadStatus.Faulted ? Result.Diagnostic ?? Reason : Reason ?? Result.Diagnostic;
        return $"C# hot reload {Result.Status}: {Result.Generation} [{Kind}] (save-to-applied {SaveToApplied.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture)} ms; {Stages}) {text}".TrimEnd();
    }
}

/// <summary>
/// The `iron_hotreload:status` debugger message. The first five fields are the original payload and never change;
/// everything after them is additive, so an older editor still reads a newer game.
/// </summary>
public static class ReloadStatusMessage
{
    public const int LegacyFields = 5;
    public const string Capture = "iron_hotreload";
    public const string Message = "iron_hotreload:status";

    public static object?[] Encode(ReloadReport report)
    {
        var result = report.Result;
        return new object?[]
        {
            result.Status.ToString(), result.Generation, result.Pause.TotalMilliseconds, result.Diagnostic ?? "", result.BuildTime.TotalMilliseconds,
            report.Kind, report.Reason ?? "", report.SaveToApplied.TotalMilliseconds,
            EncodeStages(report.Stages),
            EncodeDiagnostics(report.Diagnostics),
            report.Source,
            report.GeneratedMetadataStale ? "1" : "0",
        };
    }

    /// <summary>Decodes a payload from any game version. Returns null when it is not a status message.</summary>
    public static ReloadReport? Decode(IReadOnlyList<object?> data)
    {
        if (data.Count < LegacyFields) return null;
        if (!Enum.TryParse<ReloadStatus>(Text(data, 0), out var status)) status = ReloadStatus.Faulted;
        var diagnostic = Text(data, 3);
        var result = new ReloadResult(status, Text(data, 1), diagnostic.Length == 0 ? null : diagnostic,
            TimeSpan.FromMilliseconds(Number(data, 2)), TimeSpan.FromMilliseconds(Number(data, 4)));
        if (data.Count < 11)
            return new ReloadReport(result, ReloadReport.KindSwap, null, new ReloadStages { Compile = result.BuildTime, Pause = result.Pause }, result.BuildTime + result.Pause, Array.Empty<ReloadDiagnostic>(), "");
        var stages = DecodeStages(Text(data, 8));
        var diagnostics = DecodeDiagnostics(Text(data, 9));
        var reason = Text(data, 6);
        return new ReloadReport(result, Text(data, 5), reason.Length == 0 ? null : reason, stages, TimeSpan.FromMilliseconds(Number(data, 7)), diagnostics, Text(data, 10))
        {
            GeneratedMetadataStale = data.Count > 11 && Text(data, 11) == "1",
        };
    }


    public static string EncodeStages(ReloadStages stages) => string.Join(';', new[]
    {
        "watch=" + Value(stages.Watch), "compile=" + Value(stages.Compile), "emit=" + Value(stages.Emit),
        "apply=" + Value(stages.Apply), "pause=" + Value(stages.Pause),
    });

    public static ReloadStages DecodeStages(string text)
    {
        var stages = new ReloadStages();
        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            if (pair.Length != 2 || !double.TryParse(pair[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms)) continue;
            var span = TimeSpan.FromMilliseconds(ms);
            stages = pair[0] switch
            {
                "watch" => stages with { Watch = span },
                "compile" => stages with { Compile = span },
                "emit" => stages with { Emit = span },
                "apply" => stages with { Apply = span },
                "pause" => stages with { Pause = span },
                _ => stages,
            };
        }
        return stages;
    }

    public static string EncodeDiagnostics(IEnumerable<ReloadDiagnostic> diagnostics) =>
        JsonSerializer.Serialize(diagnostics.Select(d => new[] { d.Severity, d.Id, d.Message, d.File ?? "", d.Line.ToString(CultureInfo.InvariantCulture), d.Column.ToString(CultureInfo.InvariantCulture) }));

    public static List<ReloadDiagnostic> DecodeDiagnostics(string json)
    {
        var diagnostics = new List<ReloadDiagnostic>();
        try
        {
            foreach (var row in JsonSerializer.Deserialize<string[][]>(json) ?? Array.Empty<string[]>())
            {
                if (row.Length < 6) continue;
                _ = int.TryParse(row[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var line);
                _ = int.TryParse(row[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out var column);
                diagnostics.Add(new ReloadDiagnostic(row[0], row[1], row[2], row[3].Length == 0 ? null : row[3], line, column));
            }
        }
        catch (JsonException) { }
        return diagnostics;
    }

    private static string Value(TimeSpan span) => span.TotalMilliseconds.ToString("F1", CultureInfo.InvariantCulture);
    private static string Text(IReadOnlyList<object?> data, int index) => Convert.ToString(data[index], CultureInfo.InvariantCulture) ?? "";
    private static double Number(IReadOnlyList<object?> data, int index) => data[index] is IConvertible value ? value.ToDouble(CultureInfo.InvariantCulture) : 0;
}
