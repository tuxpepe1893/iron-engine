using System.Diagnostics;
using Iron.HotReload;

// Checks the reload source abstraction, the pump that turns updates into reloads, the debugger status payload, and
// the build watcher's fast path (one `dotnet build` per save, no project re-evaluation, content-hash dedupe).
var root = Path.Combine(Path.GetTempPath(), "iron-hotreload-source-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    Tests.Diagnostics();
    Tests.StatusMessage();
    Tests.Selection();
    Tests.PumpSwap();
    Tests.PumpDelta();
    Tests.PumpDeltaRefused();
    Tests.PumpMetadataStale();
    Tests.PumpDeltaUnavailable();
    Tests.PumpFailureRecovery();
    Tests.PumpStaleAndSafePoint();
    Tests.MigrationNotes();
    Tests.SharedProtocol();
    Tests.SharedLateAndMissed();
    Tests.SharedStandalone();
    Tests.SharedNoBaseAndGate();
    Tests.Artifacts(root);
    await Tests.Watcher(root);
    await Tests.WatcherStderrNoise(root);
    Console.WriteLine("ALL PASS");
}
finally
{
    ReloadSources.DeltaApplier = null;
    try { Directory.Delete(root, recursive: true); } catch (IOException) { }
}

internal static class Tests
{
    public static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("FAIL: " + message);
    }

    public static void Diagnostics()
    {
        const string output = """
            /work/Game/Level.cs(12,34): error CS1002: ; expected [/work/Game/Game.csproj]
            /work/Game/Level.cs(12,34): error CS1002: ; expected [/work/Game/Game.csproj]
            /work/Game/Hud.cs(7,9,7,15): warning CS0168: The variable 'x' is declared but never used [/work/Game/Game.csproj]
            MSBUILD : error MSB1009: Project file does not exist.
            /work/Game/Game.csproj : error NU1101: Unable to find package Foo. No packages exist with this id
            This line is not a diagnostic.
            """;
        var list = DotNetBuildReloadSource.ParseDiagnostics(output);
        Check(list.Count == 4, $"expected 4 distinct diagnostics, got {list.Count}");
        Check(list[0] == new ReloadDiagnostic("error", "CS1002", "; expected", "/work/Game/Level.cs", 12, 34), "first diagnostic fields");
        Check(!list[1].IsError && list[1].Id == "CS0168" && list[1].Line == 7 && list[1].Column == 9, "span ranges keep the start position");
        Check(list[2].Id == "MSB1009" && list[2].File == null, "origin-only diagnostics have no file");
        Check(list[3].Id == "NU1101", "project-file diagnostics");
        Check(DotNetBuildReloadSource.Summarize(list, output).Split('\n').Length == 3, "summary lists the errors only");
        Check(list[0].ToString() == "/work/Game/Level.cs(12,34): error CS1002: ; expected", "diagnostic formatting");
        Check(DotNetBuildReloadSource.ParseDiagnostics(null).Count == 0, "null output");
        Console.WriteLine("PASS MSBuild diagnostics are structured and deduplicated");
    }

    public static void StatusMessage()
    {
        var stages = new ReloadStages { Watch = Ms(52), Compile = Ms(1500), Emit = Ms(30), Apply = Ms(25), Pause = Ms(20) };
        var diagnostics = new[] { new ReloadDiagnostic("error", "CS1002", "; expected", "res://Level.cs", 12, 34) };
        var report = new ReloadReport(new ReloadResult(ReloadStatus.Applied, "abc", null, Ms(20), Ms(1582)), ReloadReport.KindSwap, "rude edit: new field", stages, Ms(1627), diagnostics, "dotnet");
        var data = ReloadStatusMessage.Encode(report);
        Check(data.Length == 13, "payload size");
        Check((string)data[0]! == "Applied" && (string)data[1]! == "abc" && (double)data[2]! == 20 && (string)data[3]! == "" && (double)data[4]! == 1582, "the first five fields keep their original meaning");
        var decoded = ReloadStatusMessage.Decode(data)!;
        Check(decoded.Kind == "swap" && decoded.Reason == "rude edit: new field" && decoded.Source == "dotnet", "kind, reason and source survive");
        Check(decoded.SaveToApplied == Ms(1627) && decoded.Stages == stages, "timings survive");
        Check(decoded.Diagnostics.Count == 1 && decoded.Diagnostics[0] == diagnostics[0], "diagnostics survive with file and position");
        Check(decoded.Headline == "Reloaded (swap) 1.6 s", "swap headline: " + decoded.Headline);
        var delta = decoded with { Kind = ReloadReport.KindDelta, SaveToApplied = Ms(140) };
        Check(delta.Headline == "Hot reloaded (delta) 140 ms", "delta headline: " + delta.Headline);
        var failed = new ReloadReport(new ReloadResult(ReloadStatus.Rejected, "", "boom", TimeSpan.Zero), ReloadReport.KindNone, null, new ReloadStages(), TimeSpan.Zero, diagnostics.Concat(diagnostics.Select(d => d with { Line = 13 })).ToArray(), "dotnet");
        Check(failed.Headline == "Reload failed: 2 errors", "failure headline: " + failed.Headline);
        Check(failed.LogLine().StartsWith("C# hot reload Rejected: ") && failed.LogLine().EndsWith(" boom"), "log line keeps the status prefix scripts match on and says why: " + failed.LogLine());
        Check(report.LogLine().Contains("[swap]") && report.LogLine().Contains("save-to-applied 1627 ms") && report.LogLine().Contains("compile 1500 ms"), "log line: " + report.LogLine());

        // An older game sends exactly the five original fields.
        var legacy = ReloadStatusMessage.Decode(new object?[] { "Rejected", "", 0.0, "build failed", 12.5 })!;
        Check(legacy.Result.Status == ReloadStatus.Rejected && legacy.Result.Diagnostic == "build failed" && legacy.Kind == "swap", "legacy payload decodes");
        Check(ReloadStatusMessage.Decode(new object?[] { "x" }) == null, "short payload is not a status message");
        // A newer game may append fields; unknown ones are ignored.
        Check(!decoded.GeneratedMetadataStale && ReloadStatusMessage.Decode(ReloadStatusMessage.Encode(report with { GeneratedMetadataStale = true }))!.GeneratedMetadataStale, "the stale-metadata flag round-trips");
        Check(!ReloadStatusMessage.Decode(data.Take(11).ToArray())!.GeneratedMetadataStale, "a game from before the flag decodes as not stale");
        Check(ReloadStatusMessage.Decode(data.Append("future").ToArray())!.Kind == "swap", "extra fields are ignored");
        Console.WriteLine("PASS debugger status payload is additive and round-trips");
    }

    public static void MigrationNotes()
    {
        var migration = new HotloadResult { InstancesProcessed = 42, ProcessingTime = 12.5 };
        migration.Entries.Add(new HotloadResultEntry { Type = HotloadEntryType.Warning, Message = $"Field Player.Health was removed" });
        migration.Entries.Add(new HotloadResultEntry { Type = HotloadEntryType.Error, Message = $"Could not migrate Player.Pos" });
        migration.Entries.Add(new HotloadResultEntry { Type = HotloadEntryType.Information, Message = $"Skipped a type" });
        migration.FlaggedTypes.Add("Game.Big: 900 ms for 3 instances (slow)");

        Check(MigrationLog.From(migration, HotloadLogLevel.Off).Count == 0, "off notes nothing");
        var warnings = MigrationLog.From(migration, HotloadLogLevel.Warnings);
        Check(warnings.Select(n => n.Severity).SequenceEqual(new[] { "warning", "error", "warning" }), "warnings level: warnings, errors and slow types only");
        Check(warnings[0].Message == "Field Player.Health was removed" && warnings[2].Id == MigrationLog.SlowTypeId && warnings[2].Message.Contains("Game.Big") && warnings[2].Message.Contains("[SkipHotload]"), "messages: " + warnings[2].Message);
        var verbose = MigrationLog.From(migration, HotloadLogLevel.Verbose);
        Check(verbose.Count == 5 && verbose.Any(n => n.Severity == "info" && n.Message == "Skipped a type") && verbose[^1].Message == "Migrated 42 instances in 12.5 ms.", "verbose adds info entries and a summary");
        Check(MigrationLog.From(null, HotloadLogLevel.Verbose).Count == 0, "a delta has no migration");

        // The pump puts the notes of a swap into its report, and they reach the editor through the status payload.
        ReloadSources.DeltaApplier = null;
        var source = new FakeSource();
        var host = new FakeHost { NextReload = new ReloadResult(ReloadStatus.Applied, "gen-new", null, Ms(7)) { Migration = migration } };
        var pump = new ReloadPump(source, host);
        source.Push(new ReloadUpdate(0, ReloadUpdateKind.Swap) { GenerationDirectory = "/gen/1" });
        pump.Tick();
        var report = host.Reports.Single();
        Check(report.MigrationNotes.Count == 3, "the report carries the notes");
        var decoded = ReloadStatusMessage.Decode(ReloadStatusMessage.Encode(report))!;
        Check(decoded.MigrationNotes.SequenceEqual(report.MigrationNotes), "the notes survive the debugger message");
        Check(ReloadStatusMessage.Decode(ReloadStatusMessage.Encode(report).Take(12).ToArray())!.MigrationNotes.Count == 0, "a game from before the notes decodes with none");

        host = new FakeHost { NextReload = new ReloadResult(ReloadStatus.Applied, "gen-new", null, Ms(7)) { Migration = migration } };
        source = new FakeSource();
        pump = new ReloadPump(source, host) { LogLevel = HotloadLogLevel.Off };
        source.Push(new ReloadUpdate(0, ReloadUpdateKind.Swap) { GenerationDirectory = "/gen/2" });
        pump.Tick();
        Check(host.Reports.Single().MigrationNotes.Count == 0, "log level off leaves the report without notes");

        var variable = Environment.GetEnvironmentVariable(MigrationLog.EnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(MigrationLog.EnvironmentVariable, null);
            Check(MigrationLog.LevelFromEnvironment() == HotloadLogLevel.Warnings, "default level is warnings");
            Environment.SetEnvironmentVariable(MigrationLog.EnvironmentVariable, "verbose");
            Check(MigrationLog.LevelFromEnvironment() == HotloadLogLevel.Verbose, "verbose from the environment");
            Environment.SetEnvironmentVariable(MigrationLog.EnvironmentVariable, "off");
            Check(MigrationLog.LevelFromEnvironment() == HotloadLogLevel.Off, "off from the environment");
        }
        finally { Environment.SetEnvironmentVariable(MigrationLog.EnvironmentVariable, variable); }
        Console.WriteLine("PASS migration warnings, errors and slow types reach the report at the chosen log level");
    }

    public static void Selection()
    {
        var context = new ReloadSourceContext("/p/Game.csproj", "/p/.iron/gen", "Debug", null);
        Check(ReloadSources.Preference(null) == "auto" && ReloadSources.Preference("DOTNET") == "dotnet" && ReloadSources.Preference("service") == "service" && ReloadSources.Preference("junk") == "auto", "preference parsing");
        Check(ReloadSources.DeltaEnabled("0") == false && ReloadSources.DeltaEnabled("1") && ReloadSources.DeltaEnabled(null), "delta toggle");
        ReloadSources.Unregister(ReloadSources.Service);
        using (var source = ReloadSources.Create(context, out var note, "auto")) Check(source is DotNetBuildReloadSource && note == null, "auto without a compiler uses dotnet silently");
        using (var source = ReloadSources.Create(context, out var note, "service")) Check(source is DotNetBuildReloadSource && note != null, "asking for the compiler without one says so");
        var fake = new FakeSource();
        ReloadSources.Register(ReloadSources.Service, _ => fake);
        Check(ReferenceEquals(ReloadSources.Create(context, out var none, "auto"), fake) && none == null, "auto prefers the compiler");
        Check(ReferenceEquals(ReloadSources.Create(context, out _, "service"), fake), "service uses the compiler");
        using (var source = ReloadSources.Create(context, out _, "dotnet")) Check(source is DotNetBuildReloadSource, "dotnet forces the fallback");
        ReloadSources.Register(ReloadSources.Service, _ => null);
        using (var source = ReloadSources.Create(context, out var note, "service")) Check(source is DotNetBuildReloadSource && note != null, "a factory that declines falls back");
        ReloadSources.Register(ReloadSources.Service, _ => throw new InvalidOperationException("no roslyn"));
        using (var source = ReloadSources.Create(context, out var note, "auto")) Check(source is DotNetBuildReloadSource && note!.Contains("no roslyn"), "a factory that throws falls back with its reason");
        ReloadSources.Unregister(ReloadSources.Service);
        Console.WriteLine("PASS source selection and fallback");
    }

    public static void PumpSwap()
    {
        ReloadSources.DeltaApplier = null;
        var source = new FakeSource();
        var host = new FakeHost();
        var pump = new ReloadPump(source, host);
        var changed = DateTime.UtcNow - TimeSpan.FromMilliseconds(400);
        source.Push(new ReloadUpdate(0, ReloadUpdateKind.Swap) { GenerationDirectory = "/gen/1", ChangedAtUtc = changed, Stages = new ReloadStages { Watch = Ms(50), Compile = Ms(200), Emit = Ms(10) } });
        pump.Tick();
        Check(host.Reloads.SequenceEqual(new[] { "/gen/1" }), "the generation is swapped");
        var report = host.Reports.Single();
        Check(report.Kind == "swap" && report.Result.Status == ReloadStatus.Applied, "swap report");
        Check(report.SaveToApplied >= Ms(400) && report.SaveToApplied < Ms(5000), "save-to-applied counts from the first change");
        Check(report.Stages.Compile == Ms(200) && report.Stages.Pause == Ms(7) && report.Result.BuildTime == Ms(260), "stages: " + report.Stages);
        pump.Tick();
        Check(host.Reports.Count == 1, "an update is applied once");
        Console.WriteLine("PASS swap update is applied with per-stage statistics");
    }

    public static void PumpDelta()
    {
        var applier = new FakeApplier();
        ReloadSources.DeltaApplier = applier;
        var source = new FakeSource();
        var host = new FakeHost();
        var pump = new ReloadPump(source, host);
        source.Push(new ReloadUpdate(0, ReloadUpdateKind.Delta) { Delta = Delta(), ChangedAtUtc = DateTime.UtcNow, Stages = new ReloadStages { Watch = Ms(50), Compile = Ms(90), Emit = Ms(30) } });
        pump.Tick();
        Check(applier.Applied == 1 && host.Reloads.Count == 0, "a delta never reaches the coordinator");
        var report = host.Reports.Single();
        Check(report.Kind == "delta" && report.Result.Status == ReloadStatus.Applied && report.Result.Generation == "gen-active", "delta report");
        Check(report.Stages.Pause == TimeSpan.Zero && report.Headline.StartsWith("Hot reloaded (delta)"), "a delta pauses nothing: " + report.Headline);
        ReloadSources.DeltaApplier = null;
        Console.WriteLine("PASS delta update bypasses the swap");
    }

    public static void PumpMetadataStale()
    {
        var applier = new FakeApplier();
        ReloadSources.DeltaApplier = applier;
        var source = new FakeSource();
        var host = new FakeHost();
        var pump = new ReloadPump(source, host);
        source.Push(new ReloadUpdate(0, ReloadUpdateKind.Swap) { GenerationDirectory = "/gen/1" });
        pump.Tick();
        Check(!host.Reports.Last().GeneratedMetadataStale, "a swap alone leaves the generated metadata fresh");
        source.Push(new ReloadUpdate(0, ReloadUpdateKind.Delta) { Delta = Delta(), ChangedAtUtc = DateTime.UtcNow });
        pump.Tick();
        Check(host.Reports.Last().Kind == "delta" && host.Reports.Last().GeneratedMetadataStale, "a delta marks the generated metadata possibly stale");
        source.Push(new ReloadUpdate(0, ReloadUpdateKind.Delta) { Delta = Delta(), ChangedAtUtc = DateTime.UtcNow });
        pump.Tick();
        Check(host.Reports.Last().GeneratedMetadataStale, "it stays stale across further deltas");
        host.NextReload = new ReloadResult(ReloadStatus.Rejected, "", "refused", Ms(1));
        source.Push(new ReloadUpdate(0, ReloadUpdateKind.Swap) { GenerationDirectory = "/gen/2" });
        pump.Tick();
        Check(host.Reports.Last().GeneratedMetadataStale, "a rejected swap does not regenerate anything");
        source.Push(new ReloadUpdate(0, ReloadUpdateKind.Swap) { GenerationDirectory = "/gen/3" });
        pump.Tick();
        Check(host.Reports.Last().Result.Status == ReloadStatus.Applied && !host.Reports.Last().GeneratedMetadataStale, "an applied structural swap clears the mark");
        ReloadSources.DeltaApplier = null;
        Console.WriteLine("PASS generated metadata staleness follows deltas and swaps");
    }

    public static void PumpDeltaRefused()
    {
        var applier = new FakeApplier { Refuse = "rude edit: field added" };
        ReloadSources.DeltaApplier = applier;
        var source = new FakeSource();
        var host = new FakeHost();
        var pump = new ReloadPump(source, host);
        var changed = DateTime.UtcNow - TimeSpan.FromMilliseconds(300);
        source.Push(new ReloadUpdate(0, ReloadUpdateKind.Delta) { Delta = Delta(), ChangedAtUtc = changed, Stages = new ReloadStages { Watch = Ms(50), Compile = Ms(90), Emit = Ms(30) } });
        pump.Tick();
        Check(source.SwapRequests.SequenceEqual(new[] { "rude edit: field added" }), "the source is asked for a swap with the reason");
        Check(host.Reports.Count == 0 && host.Statuses.Last() == ReloadStatus.Building, "nothing is reported until the swap lands");
        // The source answers with a swap that contains every edit so far; its own clock restarted at the request.
        source.Push(new ReloadUpdate(0, ReloadUpdateKind.Swap) { GenerationDirectory = "/gen/2", ChangedAtUtc = DateTime.UtcNow, Stages = new ReloadStages { Compile = Ms(500), Emit = Ms(20) } });
        pump.Tick();
        var report = host.Reports.Single();
        Check(report.Kind == "swap" && report.Reason == "rude edit: field added", "the swap report says why it was not a delta");
        Check(report.Stages.Compile == Ms(590) && report.Stages.Watch == Ms(50), "the refused delta's cost is carried: " + report.Stages);
        Check(report.SaveToApplied >= Ms(300), "save-to-applied counts from the original save");
        applier.Refuse = null;
        source.Push(new ReloadUpdate(0, ReloadUpdateKind.Delta) { Delta = Delta(), ChangedAtUtc = DateTime.UtcNow });
        pump.Tick();
        Check(host.Reports.Last().Kind == "delta" && host.Reports.Last().Reason == null, "the carried reason does not leak into the next save");
        applier.Throw = true;
        source.Push(new ReloadUpdate(0, ReloadUpdateKind.Delta) { Delta = Delta(), ChangedAtUtc = DateTime.UtcNow });
        pump.Tick();
        Check(host.Errors.Count == 1 && source.SwapRequests.Count == 2 && source.SwapRequests[1].Contains("threw"), "an applier that throws forces a swap");
        ReloadSources.DeltaApplier = null;
        Console.WriteLine("PASS refused delta falls back to a swap and keeps the accounting");
    }

    public static void PumpDeltaUnavailable()
    {
        ReloadSources.DeltaApplier = null;
        var source = new FakeSource();
        var pump = new ReloadPump(source, new FakeHost());
        source.Push(new ReloadUpdate(0, ReloadUpdateKind.Delta) { Delta = Delta() });
        pump.Tick();
        Check(source.SwapRequests.Count == 1 && source.SwapRequests[0].Contains("not available"), "no applier means swap");
        ReloadSources.DeltaApplier = new FakeApplier();
        Environment.SetEnvironmentVariable(ReloadSources.DeltaVariable, "0");
        try
        {
            source.Push(new ReloadUpdate(0, ReloadUpdateKind.Delta) { Delta = Delta() });
            pump.Tick();
            Check(source.SwapRequests.Count == 2 && source.SwapRequests[1].Contains("turned off"), "the delta toggle forces swaps");
        }
        finally { Environment.SetEnvironmentVariable(ReloadSources.DeltaVariable, null); ReloadSources.DeltaApplier = null; }
        Console.WriteLine("PASS deltas become swaps without an applier or when turned off");
    }

    public static void PumpFailureRecovery()
    {
        ReloadSources.DeltaApplier = null;
        var source = new FakeSource();
        var host = new FakeHost();
        var pump = new ReloadPump(source, host);
        var errors = new[] { new ReloadDiagnostic("error", "CS1002", "; expected", "/p/Level.cs", 12, 34) };
        source.Push(new ReloadUpdate(0, ReloadUpdateKind.Failed) { Diagnostics = errors, Reason = "ignored when diagnostics exist", Stages = new ReloadStages { Compile = Ms(800) } });
        pump.Tick();
        var failed = host.Reports.Single();
        Check(failed.Result.Status == ReloadStatus.Rejected && failed.Kind == "none" && failed.Diagnostics.SequenceEqual(errors), "compile error is reported with file and position");
        Check(failed.Result.Diagnostic == errors[0].ToString() && host.Reloads.Count == 0, "the game is not touched");
        source.Push(new ReloadUpdate(0, ReloadUpdateKind.Swap) { GenerationDirectory = "/gen/3", Stages = new ReloadStages { Compile = Ms(100) } });
        pump.Tick();
        Check(host.Reports.Last().Result.Status == ReloadStatus.Applied && host.Reloads.Single() == "/gen/3", "the next fix applies");
        Check(host.Reports.Last().Diagnostics.Count == 0 && host.Reports.Last().Stages.Compile == Ms(100), "the failure's cost does not leak into the next save");
        // A coordinator rejection (for example validation) still yields a diagnostic the editor can show.
        host.NextReload = new ReloadResult(ReloadStatus.Rejected, "", "async work must use ReloadTask", Ms(3));
        source.Push(new ReloadUpdate(0, ReloadUpdateKind.Swap) { GenerationDirectory = "/gen/4" });
        pump.Tick();
        Check(host.Reports.Last().Diagnostics.Single().Message == "async work must use ReloadTask", "rejections become diagnostics");
        Console.WriteLine("PASS compile errors are structured and the next fix applies");
    }

    public static void PumpStaleAndSafePoint()
    {
        ReloadSources.DeltaApplier = null;
        var source = new FakeSource();
        var host = new FakeHost();
        var pump = new ReloadPump(source, host) { SafePointTimeout = Ms(50) };
        source.Push(new ReloadUpdate(0, ReloadUpdateKind.Swap) { GenerationDirectory = "/gen/old" }, revision: 0);
        source.Revision = 5; // the files changed again while the build ran
        pump.Tick();
        Check(host.Reloads.Count == 0 && host.Reports.Count == 0, "a stale update is dropped");
        host.NextReload = new ReloadResult(ReloadStatus.WaitingForSafePoint, "", "busy", TimeSpan.Zero);
        host.Sticky = true;
        source.Push(new ReloadUpdate(5, ReloadUpdateKind.Swap) { GenerationDirectory = "/gen/new" }, revision: 5);
        pump.Tick();
        Check(host.Reports.Count == 0 && host.Statuses.Last() == ReloadStatus.WaitingForSafePoint, "waiting for a safe point is retried");
        Thread.Sleep(80);
        pump.Tick();
        Check(host.Reports.Single().Result.Status == ReloadStatus.Rejected && host.Reports.Single().Result.Diagnostic!.Contains("safe point"), "gives up after the timeout");
        Check(host.Ended > 0, "network drain is cancelled when the attempt ends");
        Console.WriteLine("PASS stale updates are dropped and safe-point waits time out");
    }

    public static void SharedProtocol()
    {
        var inner = new FakeSource();
        var hub = new ReloadHub(inner);
        var wire = new Loopback();
        var followerHost = new FollowerRig(wire, hub, 1);
        var other = new FollowerRig(new Loopback(), hub, 2);
        wire.Pump(); other.Wire.Pump();
        Check(followerHost.Source.Following && hub.PlayerCount == 2, "both games attach");
        inner.Push(new ReloadUpdate(0, ReloadUpdateKind.Swap) { GenerationDirectory = "/gens/aaa", Reason = "baseline", ChangedAtUtc = DateTime.UtcNow, Stages = Stage() });
        Check(hub.TakeLatest() != null, "the editor still gets its update");
        inner.Revision++;
        followerHost.Wire.Pump(); other.Wire.Pump();
        var swap = followerHost.Source.TakeLatest();
        Check(swap is { Kind: ReloadUpdateKind.Swap, GenerationDirectory: "/gens/aaa" } && swap.Reason == "baseline" && swap.Stages.Compile == Ms(20), "the swap arrives with its details");
        inner.Push(new ReloadUpdate(0, ReloadUpdateKind.Delta) { Delta = RealDelta(), Reason = "method bodies only" });
        hub.TakeLatest();
        followerHost.Wire.Pump();
        // The delta waits until the swapped-in generation is the active one.
        Check(followerHost.Source.TakeLatest() == null, "a delta waits for its swap to load");
        followerHost.Active = "aaa";
        var delta = followerHost.Source.TakeLatest();
        Check(delta is { Kind: ReloadUpdateKind.Delta, Delta: ReloadDelta { Sequence: 1, Metadata.Length: 3 } } && ((ReloadDelta)delta.Delta!).Edits.Count == 1, "the delta arrives with its streams");
        inner.Push(new ReloadUpdate(0, ReloadUpdateKind.Failed) { Reason = "CS1002", Diagnostics = new[] { new ReloadDiagnostic("error", "CS1002", "; expected", "a.cs", 3, 4) } });
        hub.TakeLatest();
        followerHost.Wire.Pump();
        var failed = followerHost.Source.TakeLatest();
        Check(failed is { Kind: ReloadUpdateKind.Failed } && failed.Diagnostics.Single().Line == 3, "a failure is forwarded");
        // Refusing a delta asks the one compiler for a swap, once for any number of games.
        followerHost.Source.RequireSwap("rude"); other.Source.RequireSwap("rude");
        followerHost.Wire.Pump(); other.Wire.Pump();
        Check(inner.SwapRequests.Count == 1, "one compilation answers every refusal: " + inner.SwapRequests.Count);
        followerHost.Source.RequestBuild();
        followerHost.Wire.Pump();
        Console.WriteLine("PASS the editor's source feeds games over the channel (swap, delta, failure, one swap request)");
    }

    public static void SharedLateAndMissed()
    {
        var inner = new FakeSource();
        var hub = new ReloadHub(inner);
        inner.Push(new ReloadUpdate(0, ReloadUpdateKind.Swap) { GenerationDirectory = "/gens/bbb" }); hub.TakeLatest();
        inner.Push(new ReloadUpdate(0, ReloadUpdateKind.Delta) { Delta = RealDelta() }); hub.TakeLatest();
        inner.Push(new ReloadUpdate(0, ReloadUpdateKind.Delta) { Delta = RealDelta(2) }); hub.TakeLatest();
        Check(hub.ChainLength == 2, "the hub keeps the chain");
        // A game that connects after the editor compiled gets the generation and the deltas since.
        var late = new FollowerRig(new Loopback(), hub, 7);
        late.Wire.Pump();
        late.Active = "bbb";
        var got = new List<ReloadUpdateKind>();
        for (int i = 0; i < 4; i++) { var u = late.Source.TakeLatest(); if (u != null) got.Add(u.Kind); }
        Check(got.SequenceEqual(new[] { ReloadUpdateKind.Swap, ReloadUpdateKind.Delta, ReloadUpdateKind.Delta }), "late game catches up: " + string.Join(",", got));
        // The capabilities a delta needs travel with it, so the game (which applies it) can refuse what its runtime cannot do.
        var needs = RealDelta() with { RequiredCapabilities = new[] { "AddMethodToExistingType", "NewTypeDefinition" } };
        var decoded = SharedReloadMessage.DecodeUpdate(SharedReloadMessage.Delta, SharedReloadMessage.EncodeUpdate(5, new ReloadUpdate(0, ReloadUpdateKind.Delta) { Delta = needs }));
        Check(((ReloadDelta)decoded!.Value.Update.Delta!).RequiredCapabilities!.SequenceEqual(needs.RequiredCapabilities!), "required capabilities round-trip over the wire");
        // A delta that skips a number means the game missed one: it asks again instead of applying out of order.
        var rig = new FollowerRig(new Loopback(), hub, 8);
        rig.Wire.Pump();
        rig.Active = "bbb";
        rig.Source.Receive(SharedReloadMessage.Swap, SharedReloadMessage.EncodeUpdate(10, new ReloadUpdate(0, ReloadUpdateKind.Swap) { GenerationDirectory = "/gens/ccc" }));
        rig.Source.Receive(SharedReloadMessage.Delta, SharedReloadMessage.EncodeUpdate(12, new ReloadUpdate(0, ReloadUpdateKind.Delta) { Delta = RealDelta() }));
        Check(rig.Wire.ToEditor.Any(m => m.Message == SharedReloadMessage.Resync), "a gap asks for a resync");
        Check(rig.Source.TakeLatest() == null, "nothing after a gap is applied");
        rig.Wire.Pump(); // the hub replays its chain
        rig.Active = "bbb";
        var replay = new List<ReloadUpdateKind>();
        for (int i = 0; i < 4; i++) { var u = rig.Source.TakeLatest(); if (u != null) replay.Add(u.Kind); }
        Check(replay.SequenceEqual(new[] { ReloadUpdateKind.Swap, ReloadUpdateKind.Delta, ReloadUpdateKind.Delta }), "the resync replays the chain: " + string.Join(",", replay));
        // Compaction of a long chain.
        var small = new FakeSource();
        var compact = new ReloadHub(small, maxChain: 2);
        small.Push(new ReloadUpdate(0, ReloadUpdateKind.Swap) { GenerationDirectory = "/g/1" }); compact.TakeLatest();
        for (int i = 0; i < 3; i++) { small.Push(new ReloadUpdate(0, ReloadUpdateKind.Delta) { Delta = RealDelta(i + 1) }); compact.TakeLatest(); }
        Check(small.SwapRequests.Count == 1, "a long chain asks for one complete assembly");
        Console.WriteLine("PASS late games catch up, gaps resync, long chains compact");
    }

    public static void SharedNoBaseAndGate()
    {
        // Deltas before any complete generation: a game that attaches later applies them from number 1.
        var inner = new FakeSource();
        var hub = new ReloadHub(inner);
        inner.Push(new ReloadUpdate(0, ReloadUpdateKind.Delta) { Delta = RealDelta(1) }); hub.TakeLatest();
        inner.Push(new ReloadUpdate(0, ReloadUpdateKind.Delta) { Delta = RealDelta(2) }); hub.TakeLatest();
        var late = new FollowerRig(new Loopback(), hub, 3);
        late.Wire.Pump();
        var got = new List<long>();
        for (int i = 0; i < 4; i++) { var u = late.Source.TakeLatest(); if (u?.Delta is ReloadDelta d) got.Add(d.Sequence); }
        Check(got.SequenceEqual(new long[] { 1, 2 }) && !late.Wire.ToEditor.Any(m => m.Message == SharedReloadMessage.Resync), "a game joining before any swap gets the deltas: " + string.Join(",", got));
        inner.Push(new ReloadUpdate(0, ReloadUpdateKind.Delta) { Delta = RealDelta(3) }); hub.TakeLatest();
        late.Wire.Pump();
        Check(late.Source.TakeLatest()?.Delta is ReloadDelta { Sequence: 3 }, "and the next delta follows");
        // Resync with nothing complete to replay asks the compiler for an assembly (once).
        hub.Handle(3, SharedReloadMessage.Resync, Array.Empty<object?>()); hub.Handle(3, SharedReloadMessage.Resync, Array.Empty<object?>());
        Check(inner.SwapRequests.Count == 1, "a resync without a base asks for one complete assembly: " + inner.SwapRequests.Count);

        // A swap that is never loaded: the queued deltas are dropped and a complete assembly is requested.
        var wire = new Loopback();
        var follower = new FollowerReloadSource(wire, () => "other", () => new FakeSource(), swapGate: TimeSpan.FromMilliseconds(30), generationVisible: _ => true);
        follower.Start(); follower.TakeLatest();
        follower.Receive(SharedReloadMessage.Attach, new object?[] { 1.0, "service" });
        follower.Receive(SharedReloadMessage.Swap, SharedReloadMessage.EncodeUpdate(1, new ReloadUpdate(0, ReloadUpdateKind.Swap) { GenerationDirectory = "/gens/zzz" }));
        follower.Receive(SharedReloadMessage.Delta, SharedReloadMessage.EncodeUpdate(2, new ReloadUpdate(0, ReloadUpdateKind.Delta) { Delta = RealDelta() }));
        Check(follower.TakeLatest()?.Kind == ReloadUpdateKind.Swap, "the swap is handed out");
        Check(follower.TakeLatest() == null, "the delta waits");
        Thread.Sleep(80);
        Check(follower.TakeLatest() == null, "after the gate the delta is not applied to the old assembly");
        Check(wire.ToEditor.Any(m => m.Message == SharedReloadMessage.RequireSwap), "a complete assembly is requested");

        // A generation the game cannot see (another machine): the game compiles by itself.
        var remote = new FollowerReloadSource(new Loopback(), () => "", () => new FakeSource());
        remote.Start(); remote.TakeLatest();
        remote.Receive(SharedReloadMessage.Attach, new object?[] { 1.0, "service" });
        remote.Receive(SharedReloadMessage.Swap, SharedReloadMessage.EncodeUpdate(1, new ReloadUpdate(0, ReloadUpdateKind.Swap) { GenerationDirectory = "/nonexistent/iron/gen" }));
        Check(remote.Standalone, "a generation that is not on this machine leaves the game with its own source");
        Console.WriteLine("PASS joining before a swap, an unloaded swap, an unreachable generation");
    }

    public static void SharedStandalone()
    {
        // No editor answers: the game compiles by itself after the negotiation time.
        var own = new FakeSource();
        var wire = new Loopback();
        var follower = new FollowerReloadSource(wire, () => "", () => own, negotiation: TimeSpan.FromMilliseconds(30));
        follower.Start();
        Check(follower.TakeLatest() == null && !follower.Standalone, "waiting for the editor");
        Thread.Sleep(80);
        follower.TakeLatest();
        Check(follower.Standalone && follower.Name == "fake", "an editor that does not answer leaves the game with its own source");
        Check(wire.ToEditor.Select(m => m.Message).SequenceEqual(new[] { SharedReloadMessage.Hello, SharedReloadMessage.Detach }), "it says hello and then detaches");
        own.Push(new ReloadUpdate(0, ReloadUpdateKind.Swap) { GenerationDirectory = "/own" }, follower.Revision);
        Check(follower.TakeLatest()?.GenerationDirectory == "/own", "updates now come from its own source");
        // Declined, and a connection that goes away.
        var declined = new FollowerReloadSource(new Loopback(), () => "", () => new FakeSource());
        declined.Start(); declined.TakeLatest();
        declined.Receive(SharedReloadMessage.Decline, Array.Empty<object?>()); declined.TakeLatest();
        Check(declined.Standalone, "a declined game builds by itself");
        var lost = new Loopback();
        var gone = new FollowerReloadSource(lost, () => "", () => new FakeSource());
        gone.Start(); gone.TakeLatest(); gone.Receive(SharedReloadMessage.Attach, new object?[] { 1.0, "service" });
        Check(gone.Following, "attached");
        lost.Connected = false;
        gone.TakeLatest();
        Check(gone.Standalone, "the game takes over when the editor goes away");
        // Without a hub the editor-side hub rejects unknown messages.
        Check(!new ReloadHub(new FakeSource()).Handle(1, "nonsense", Array.Empty<object?>()), "unknown messages are not handled");
        Console.WriteLine("PASS a game without an answering editor keeps its own source");
    }

    private static ReloadStages Stage() => new() { Watch = Ms(5), Compile = Ms(20), Emit = Ms(3) };

    private static ReloadDelta RealDelta(int sequence = 1) => new("Game.dll", Guid.NewGuid(), new byte[] { 1, 2, 3 }, new byte[] { 4 }, Array.Empty<byte>(), new[] { 0x06000001 }, new[] { 0x02000002 },
        new[] { new DeltaEdit(DeltaEditKind.MethodBody, "Game.Run") }, sequence);

    public static void Artifacts(string root)
    {
        var build = Path.Combine(root, "build");
        Directory.CreateDirectory(build);
        File.WriteAllBytes(Path.Combine(build, "A.dll"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(build, "Dep.dll"), new byte[] { 9, 9 });
        var first = GenerationArtifact.Publish(build, Path.Combine(root, "gens"), "A.dll", move: true);
        Check(!File.Exists(Path.Combine(build, "A.dll")) && File.Exists(Path.Combine(first, "A.dll")), "move publishes without copying");
        var second = GenerationArtifact.PublishFiles(Path.Combine(root, "gens"), "A.dll", new Dictionary<string, byte[]> { ["A.dll"] = new byte[] { 4, 5 }, ["A.pdb"] = new byte[] { 6 } }, first);
        var (manifest, files) = GenerationArtifact.Read(second);
        Check(files["A.dll"].SequenceEqual(new byte[] { 4, 5 }) && files["A.pdb"].SequenceEqual(new byte[] { 6 }) && files["Dep.dll"].SequenceEqual(new byte[] { 9, 9 }), "replaced files, new files and carried-over files");
        Check(manifest.Id != GenerationArtifact.Read(first).Manifest.Id, "a new generation id");
        try { GenerationArtifact.PublishFiles(Path.Combine(root, "gens"), "Missing.dll", new Dictionary<string, byte[]> { ["A.dll"] = new byte[] { 1 } }); Check(false, "entry assembly must be provided"); }
        catch (ArgumentException) { }
        var nestedBuild = Path.Combine(root, "nested-build");
        Directory.CreateDirectory(nestedBuild);
        File.WriteAllBytes(Path.Combine(nestedBuild, "A.dll"), new byte[] { 1 });
        foreach (var nested in new[] { Path.Combine(nestedBuild, "generations"), nestedBuild, Path.Combine(nestedBuild, "x", "..", "generations") + Path.DirectorySeparatorChar })
        {
            try { GenerationArtifact.Publish(nestedBuild, nested, "A.dll"); Check(false, "a generation directory inside the build directory is rejected: " + nested); }
            catch (ArgumentException) { }
        }
        Check(!Directory.Exists(Path.Combine(nestedBuild, "generations")), "a rejected publish leaves no staging directory behind");
        var sibling = GenerationArtifact.Publish(nestedBuild, nestedBuild + "-generations", "A.dll");
        Check(GenerationArtifact.Read(sibling).Manifest.Files.Count == 1, "a sibling generation directory still publishes");
        Console.WriteLine("PASS generation artifacts from memory and by move");
    }

    public static async Task Watcher(string root)
    {
        var project = Path.Combine(root, "watched");
        Directory.CreateDirectory(project);
        var csproj = Path.Combine(project, "Watched.csproj");
        await File.WriteAllTextAsync(csproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>");
        var file = Path.Combine(project, "State.cs");
        await File.WriteAllTextAsync(file, "public class State { public int Value() => 1; }");
        var sentinel = Path.Combine(project, "Sentinel.cs");
        await File.WriteAllTextAsync(sentinel, "public class Sentinel { public int Value() => 1; }");
        var context = new ReloadSourceContext(csproj, Path.Combine(root, "watch-generations"), "Debug", Path.Combine(root, "sdk-cache"));
        using var source = new DotNetBuildReloadSource(context);
        source.Start();
        source.RequestBuild();
        var first = await Await(source);
        Check(first.Kind == ReloadUpdateKind.Swap && first.GenerationDirectory != null, first.Reason ?? "first build");

        Check(source.ProcessLaunches == (1, 1), $"start: one evaluation and one build, got {source.ProcessLaunches}");
        // A save that leaves the text unchanged is not a change, and an editor's double write is one build. An editor that truncates and
        // rewrites the file raises an event for the empty file too: the save is a no-op however long the gap between the two is.
        var revision = source.Revision;
        using (var truncated = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
        {
            await Task.Delay(100);
            truncated.Write("public class State { public int Value() => 1; }"u8);
        }
        File.WriteAllText(file, "public class State { public int Value() => 1; }");
        // No fixed wait for the watcher: a real edit of another file comes after the re-save, and its build proves the watcher has seen the
        // re-save (it needs a dotnet build, which takes longer than the watcher needs to settle). It adds exactly one request.
        File.WriteAllText(sentinel, "public class Sentinel { public int Value() => 2; }");
        var sentinelBuild = await Await(source);
        Check(sentinelBuild.Kind == ReloadUpdateKind.Swap && sentinelBuild.GenerationDirectory != null, sentinelBuild.Reason ?? "sentinel build");
        Check(source.Revision == revision + 1, $"re-saving identical text must not start a build (revision {revision} -> {source.Revision})");
        Check(source.ProcessLaunches == (1, 2), $"only the sentinel edit builds, got {source.ProcessLaunches}");
        var saved = DateTime.UtcNow;
        File.WriteAllText(file, "public class State { public int Value() => 2; }");
        File.WriteAllText(file, "public class State { public int Value() => 2; } // again");
        var second = await Await(source);
        Check(second.Kind == ReloadUpdateKind.Swap && second.GenerationDirectory != null, second.Reason ?? "second build");
        Check(second.ChangedAtUtc >= saved - TimeSpan.FromMilliseconds(50) && second.ChangedAtUtc <= DateTime.UtcNow, "the first change time is recorded");
        Check(second.Stages.Watch >= TimeSpan.Zero && second.Stages.Watch < TimeSpan.FromSeconds(30) && second.Stages.Compile > TimeSpan.Zero, "stage timings are filled");
        Check(source.Revision == revision + 2, $"two quick writes make one request (revision {revision} -> {source.Revision})");
        Check(source.TakeLatest() == null, "two quick writes make one update");
        Check(source.ProcessLaunches == (1, 3), $"a save costs exactly one dotnet build and no project evaluation, got {source.ProcessLaunches}");
        using (var generation = Generation.Load(second.GenerationDirectory!))
        {
            var type = generation.Entry.GetType("State")!;
            Check((int)type.GetMethod("Value")!.Invoke(Activator.CreateInstance(type), null)! == 2, "the update holds the new code");
        }
        Console.WriteLine($"INFO fallback save-to-applied (build only): watch {second.Stages.Watch.TotalMilliseconds:F0} ms, compile {second.Stages.Compile.TotalMilliseconds:F0} ms, publish {second.Stages.Emit.TotalMilliseconds:F0} ms");

        // A compile error gives file, line and id, and the next fix recovers.
        await File.WriteAllTextAsync(file, "public class State { public int Value() => ; }");
        var failed = await Await(source);
        Check(failed.Kind == ReloadUpdateKind.Failed && failed.GenerationDirectory == null, "a compile error publishes nothing");
        var error = failed.Diagnostics.FirstOrDefault(d => d.IsError);
        Check(error != null && error.Id.StartsWith("CS") && error.File != null && error.File.EndsWith("State.cs") && error.Line == 1 && error.Column > 0, "structured error: " + string.Join("; ", failed.Diagnostics));
        await File.WriteAllTextAsync(file, "public class State { public int Value() => 3; }");
        var fixedBuild = await Await(source);
        Check(fixedBuild.Kind == ReloadUpdateKind.Swap, "the fix builds: " + fixedBuild.Reason);
        Check(source.ProcessLaunches == (1, 5), $"errors and fixes need no re-evaluation, got {source.ProcessLaunches}");

        // Changing the project re-evaluates it once and keeps working.
        await File.WriteAllTextAsync(csproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework><AssemblyName>Renamed</AssemblyName></PropertyGroup></Project>");
        var renamed = await Await(source);
        Check(renamed.Kind == ReloadUpdateKind.Swap && GenerationArtifact.Read(renamed.GenerationDirectory!).Manifest.EntryAssembly == "Renamed.dll", "the project file change is picked up: " + renamed.Reason);
        Check(source.ProcessLaunches == (2, 6), $"a project change evaluates the project once, got {source.ProcessLaunches}");
        Console.WriteLine("PASS fallback source: dedupe, coalescing, structured errors, recovery, project change");
    }

    /// <summary>
    /// A `dotnet` that writes a line to stderr (the .NET 11 CLI does this when its MSBuild server is unavailable) must not break the
    /// evaluation, which parses stdout as JSON, and the evaluation must not ask for a build server. Needs a POSIX shell for the fake.
    /// </summary>
    public static async Task WatcherStderrNoise(string root)
    {
        if (OperatingSystem.IsWindows()) { Console.WriteLine("SKIP stderr noise from dotnet (needs a POSIX shell)"); return; }
        var real = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory, "dotnet")).FirstOrDefault(File.Exists);
        Check(real != null, "dotnet is on PATH");
        var fake = Path.Combine(root, "fake-dotnet");
        Directory.CreateDirectory(fake);
        var log = Path.Combine(fake, "calls.log");
        var script = Path.Combine(fake, "dotnet");
        await File.WriteAllTextAsync(script, $$"""
            #!/bin/sh
            echo "$1 server=${DOTNET_CLI_USE_MSBUILD_SERVER-unset}" >> '{{log}}'
            if [ "$1" = msbuild ]; then
              echo "MSBuild server unavailable: could not connect to the server within the timeout window; Falling back to an in-process build." >&2
            fi
            exec '{{real}}' "$@"
            """);
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var project = Path.Combine(root, "noisy");
        Directory.CreateDirectory(project);
        var csproj = Path.Combine(project, "Noisy.csproj");
        await File.WriteAllTextAsync(csproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>");
        await File.WriteAllTextAsync(Path.Combine(project, "State.cs"), "public class State { public int Value() => 1; }");

        var path = Environment.GetEnvironmentVariable("PATH");
        Environment.SetEnvironmentVariable("PATH", fake + Path.PathSeparator + path);
        try
        {
            using var source = new DotNetBuildReloadSource(new ReloadSourceContext(csproj, Path.Combine(root, "noisy-generations"), "Debug", Path.Combine(root, "sdk-cache")));
            source.Start();
            source.RequestBuild();
            var update = await Await(source);
            Check(update.Kind == ReloadUpdateKind.Swap && update.GenerationDirectory != null, "stderr noise must not fail the evaluation: " + update.Reason);
        }
        finally { Environment.SetEnvironmentVariable("PATH", path); }
        var calls = await File.ReadAllLinesAsync(log);
        Check(calls.Contains("msbuild server=0"), "the evaluation runs without a build server: " + string.Join("; ", calls));
        Check(calls.Any(call => call.StartsWith("build ")), "the build ran through the fake dotnet: " + string.Join("; ", calls));
        Console.WriteLine("PASS evaluation ignores stderr output of dotnet and does not use the MSBuild server");
    }

    private static async Task<ReloadUpdate> Await(IReloadSource source)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(90))
        {
            var update = source.TakeLatest();
            if (update != null && update.Revision == source.Revision) return update;
            await Task.Delay(25);
        }
        throw new TimeoutException("the source published nothing");
    }

    public static TimeSpan Ms(double value) => TimeSpan.FromMilliseconds(value);
    public static object Delta() => new object();
}

internal sealed class FakeSource : IReloadSource
{
    private ReloadUpdate? _next;
    public string Name => "fake";
    public bool SupportsDelta => true;
    public long Revision { get; set; }
    public List<string> SwapRequests { get; } = new();
    public void Start() { }
    public void RequestBuild() => Revision++;
    public void RequireSwap(string reason) { SwapRequests.Add(reason); Revision++; }
    public void Push(ReloadUpdate update, long? revision = null) => _next = update with { Revision = revision ?? Revision };
    public ReloadUpdate? TakeLatest()
    {
        var update = _next;
        _next = null;
        return update;
    }
    public void Dispose() { }
}

internal sealed class FakeApplier : IReloadDeltaApplier
{
    public int Applied;
    public string? Refuse;
    public bool Throw;
    public ReloadDeltaOutcome Apply(object delta)
    {
        if (Throw) throw new InvalidOperationException("apply exploded");
        if (Refuse != null) return ReloadDeltaOutcome.NeedsSwap(Refuse);
        Applied++;
        return ReloadDeltaOutcome.Done;
    }
}

internal sealed class FakeHost : IReloadPumpHost
{
    public List<string> Reloads { get; } = new();
    public List<ReloadReport> Reports { get; } = new();
    public List<ReloadStatus> Statuses { get; } = new();
    public List<Exception> Errors { get; } = new();
    public ReloadResult? NextReload;
    public bool Sticky;
    public int Ended;
    public string ActiveGeneration => "gen-active";
    public ReloadResult Reload(string generationDirectory)
    {
        Reloads.Add(generationDirectory);
        var result = NextReload ?? new ReloadResult(ReloadStatus.Applied, "gen-new", null, Tests.Ms(7));
        if (!Sticky) NextReload = null;
        return result;
    }
    public void SetStatus(ReloadStatus status) => Statuses.Add(status);
    public void Publish(ReloadReport report) => Reports.Add(report);
    public void ReportError(Exception exception) => Errors.Add(exception);
    public void Log(string message) { }
    public void ReloadEnded() => Ended++;
}

internal sealed class Loopback : IReloadUplink, IReloadPeer
{
    public bool Connected { get; set; } = true;
    public bool Ready => Connected;
    public List<(string Message, object?[] Fields)> ToEditor { get; } = new();
    public List<(string Message, object?[] Fields)> ToGame { get; } = new();
    public Action<string, object?[]>? OnEditor;
    public Action<string, object?[]>? OnGame;
    // The game talks to the editor with this.
    void IReloadUplink.Send(string message, object?[] fields) { ToEditor.Add((message, fields)); }
    // The editor talks to the game with this.
    void IReloadPeer.Send(string message, object?[] fields) { ToGame.Add((message, fields)); }
    public void Pump()
    {
        // Deliver in both directions until quiet, like the debugger would between frames.
        for (int round = 0; round < 10 && (ToEditor.Count > 0 || ToGame.Count > 0); round++)
        {
            var up = ToEditor.ToArray(); ToEditor.Clear();
            foreach (var (m, f) in up) OnEditor?.Invoke(m, f);
            var down = ToGame.ToArray(); ToGame.Clear();
            foreach (var (m, f) in down) OnGame?.Invoke(m, f);
        }
    }
}

internal sealed class FollowerRig
{
    public Loopback Wire { get; }
    public FollowerReloadSource Source { get; }
    public string Active = "";

    public FollowerRig(Loopback wire, ReloadHub hub, int id)
    {
        Wire = wire;
        Source = new FollowerReloadSource(wire, () => Active, () => new FakeSource(), generationVisible: _ => true);
        wire.OnEditor = (m, f) => { if (m == SharedReloadMessage.Hello) hub.Attach(id, wire); else hub.Handle(id, m, f); };
        wire.OnGame = (m, f) => Source.Receive(m, f);
        Source.Start();
        Source.TakeLatest(); // says hello
    }
}
