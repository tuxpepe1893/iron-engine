using System.Diagnostics;
using System.Reflection.Metadata;
using Iron.HotReload.Compiler.Tests;

// Edit and Continue deltas are only accepted by a runtime started with DOTNET_MODIFIABLE_ASSEMBLIES=debug, so the suite re-launches itself.
if (Environment.GetEnvironmentVariable("DOTNET_MODIFIABLE_ASSEMBLIES") != "debug")
{
    var start = new ProcessStartInfo("dotnet") { UseShellExecute = false };
    start.ArgumentList.Add(typeof(Program).Assembly.Location);
    foreach (var argument in args) start.ArgumentList.Add(argument);
    start.Environment["DOTNET_MODIFIABLE_ASSEMBLIES"] = "debug";
    using var child = Process.Start(start)!;
    child.WaitForExit();
    return child.ExitCode;
}

var filter = args.FirstOrDefault(a => !a.StartsWith("--"));
var tests = new (string Name, Func<Task> Run)[]
{
    ("DeltaChain", Tests.DeltaChain),
    ("LambdaEdits", Tests.LambdaEdits),
    ("DeltaAddsAreRefused", Tests.DeltaAddsAreRefused),
    ("DeltaRandomEdits", Tests.DeltaRandomEdits),
    ("UnloadProbe", Tests.UnloadProbe),
    ("StructuralChanges", Tests.StructuralChanges),
    ("Errors", Tests.Errors),
    ("ClassificationFastPath", Tests.FastPathCorpus),
    ("ClassifierEdgeCases", Tests.ClassifierEdgeCases),
    ("Watcher", Tests.Watcher),
    ("MSBuildEvaluation", Tests.MSBuildEvaluation),
    ("Cancellation", Tests.Cancellation),
    ("GeneratorReuse", Tests.GeneratorReuse),
    ("GeneratedMetadataAfterDelta", Tests.GeneratedMetadataAfterDelta),
    ("StructuralOnNextChange", Tests.StructuralOnNextChange),
    ("AnalyzersMoved", Tests.AnalyzersMoved),
    ("AnalyzersMovedIsNotStructural", Tests.AnalyzersMovedIsNotStructural),
    ("AnalyzerLoadFailures", Tests.AnalyzerLoadFailures),
    ("MissingAnalyzersLoadNoGenerator", Tests.MissingAnalyzersLoadNoGenerator),
    ("FailedFilesStayPending", Tests.FailedFilesStayPending),
    ("UnreadableSourceFailsTheCompile", Tests.UnreadableSourceFailsTheCompile),
    ("EmbeddedResources", Tests.EmbeddedResources),
    ("EmbeddedResourcesMatchDotnetBuild", Tests.EmbeddedResourcesMatchDotnetBuild),
    ("CompileCache", Tests.CompileCache),
    ("CompileCacheIsBounded", Tests.CompileCacheIsBounded),
    ("CompileCacheSkipsFailedGenerators", Tests.CompileCacheSkipsFailedGenerators),
    ("GroupCompilesProjectReferences", Tests.GroupCompilesProjectReferences),
    ("GroupDeltasAreFoldedIntoSwaps", Tests.GroupDeltasAreFoldedIntoSwaps),
    ("GroupStructuralOnNextChange", Tests.GroupStructuralOnNextChange),
    ("GroupFailures", Tests.GroupFailures),
    ("GroupOnlyConsumedProjects", Tests.GroupOnlyConsumedProjects),
    ("GroupCompileCache", Tests.GroupCompileCache),
    ("GroupMSBuild", Tests.GroupMSBuild),
    ("GroupWatcher", Tests.GroupWatcher),
};
Console.WriteLine($"MetadataUpdater.IsSupported={MetadataUpdater.IsSupported}");
var failed = 0;
foreach (var (name, run) in tests)
{
    if (filter is not null && !name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
    Console.WriteLine($"[{name}]");
    var watch = Stopwatch.StartNew();
    try { await run(); Console.WriteLine($"  ok ({watch.ElapsedMilliseconds} ms)"); }
    catch (Exception e) { failed++; Console.WriteLine("  " + e); }
}
if (failed > 0) { Console.WriteLine($"IRON_COMPILER_FAIL: {failed} failed"); return 1; }
Console.WriteLine($"IRON_COMPILER_PASS: {T.Checks} checks");
return 0;
