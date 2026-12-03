using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;
using Iron.HotReload;

namespace Iron.HotReload.Delta.Tests;

/// <summary>
/// Optional benchmark on a real game (set IRON_DELTA_BENCH_ITEMS and IRON_DELTA_BENCH_GENERATOR, see Usage): compiles the
/// whole project with the Godot source generators, loads it as a generation and times a one-method body edit:
/// delta production (Roslyn EmitDifference) and delta application (inspect, ApplyUpdate, handlers).
/// <code>
/// dotnet msbuild Game.csproj -getItem:Compile -getItem:ReferencePath -getProperty:DefineConstants -getProperty:AssemblyName > items.json
/// IRON_DELTA_BENCH_ITEMS=items.json IRON_DELTA_BENCH_GENERATOR=Godot.SourceGenerators.dll \
///   IRON_DELTA_BENCH_FILE=Main.cs IRON_DELTA_BENCH_TYPE=ErikFury.Game.Main IRON_DELTA_BENCH_METHOD=_Ready IRON_DELTA_BENCH_MARKER="Erik Fury on" \
///   dotnet run --project modules/mono/tests/Iron.HotReload.Delta.Tests -- --bench
/// </code>
/// </summary>
internal static class ErikFuryBench
{
    private sealed class Loader : IAnalyzerAssemblyLoader
    {
        public Assembly LoadFromPath(string path) => Assembly.LoadFrom(path);
        public void AddDependencyLocation(string fullPath) { }
    }

    public static int Run()
    {
        string Env(string name, string? fallback = null) => Environment.GetEnvironmentVariable(name) ?? fallback ?? throw new InvalidOperationException(name + " is required");
        var root = JsonDocument.Parse(File.ReadAllText(Env("IRON_DELTA_BENCH_ITEMS"))).RootElement;
        var items = root.GetProperty("Items");
        var props = root.GetProperty("Properties");
        var defines = props.GetProperty("DefineConstants").GetString()!.Split(';');
        var parse = new CSharpParseOptions(LanguageVersion.Latest, preprocessorSymbols: defines);
        var files = items.GetProperty("Compile").EnumerateArray().Select(i => i.GetProperty("FullPath").GetString()!).ToList();
        var references = items.GetProperty("ReferencePath").EnumerateArray().Select(i => i.GetProperty("FullPath").GetString()!).ToList();
        var name = props.GetProperty("AssemblyName").GetString()!;
        var trees = files.Select(f => CSharpSyntaxTree.ParseText(SourceText.From(File.ReadAllText(f), System.Text.Encoding.UTF8), parse, f)).ToList();
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Debug, allowUnsafe: true, nullableContextOptions: NullableContextOptions.Disable).WithConcurrentBuild(true);
        var compilation = CSharpCompilation.Create(name, trees, references.Select(r => (MetadataReference)MetadataReference.CreateFromFile(r)), options);
        var generators = new AnalyzerFileReference(Env("IRON_DELTA_BENCH_GENERATOR"), new Loader()).GetGeneratorsForAllLanguages();
        var timer = Stopwatch.StartNew();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(generators, parseOptions: parse);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var generated, out _);
        using var pe = new MemoryStream();
        using var pdb = new MemoryStream();
        var emitted = generated.Emit(pe, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
        Console.WriteLine($"cold compile + generators + emit: {timer.ElapsedMilliseconds} ms, success={emitted.Success}, {files.Count} files, dll {pe.Length / 1024} KB");
        if (!emitted.Success) { Console.WriteLine(string.Join("\n", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(5))); return 1; }
        var dll = pe.ToArray();
        var pdbBytes = pdb.ToArray();
        var peReader = new PEReader(ImmutableArray.Create(dll));
        var peMetadata = peReader.GetMetadataReader();
        var mvid = peMetadata.GetGuid(peMetadata.GetModuleDefinition().Mvid);
        var pdbReader = MetadataReaderProvider.FromPortablePdbImage(ImmutableArray.Create(pdbBytes)).GetMetadataReader();
        EditAndContinueMethodDebugInformation DebugInfo(MethodDefinitionHandle h)
        {
            ImmutableArray<byte> slot = default, lambda = default, state = default;
            foreach (var ch in pdbReader.GetCustomDebugInformation(h.ToDebugInformationHandle()))
            {
                var c = pdbReader.GetCustomDebugInformation(ch);
                var g = pdbReader.GetGuid(c.Kind);
                var blob = pdbReader.GetBlobContent(c.Value);
                if (g == new Guid("755F52A8-91C5-45BE-B4B8-209571E552BD")) slot = blob;
                else if (g == new Guid("A643004C-0240-496F-A783-30D64F4979DE")) lambda = blob;
                else if (g == new Guid("8B78CD68-2EDE-420B-980B-E15884B8AAA3")) state = blob;
            }
            return EditAndContinueMethodDebugInformation.Create(slot.IsDefault ? ImmutableArray<byte>.Empty : slot,
                lambda.IsDefault ? ImmutableArray<byte>.Empty : lambda, state.IsDefault ? ImmutableArray<byte>.Empty : state);
        }
        StandaloneSignatureHandle LocalSig(MethodDefinitionHandle h)
        {
            var d = peMetadata.GetMethodDefinition(h);
            return d.RelativeVirtualAddress == 0 ? default : peReader.GetMethodBody(d.RelativeVirtualAddress).LocalSignature;
        }
        var baseline = EmitBaseline.CreateInitialBaseline(generated, ModuleMetadata.CreateFromImage(dll), DebugInfo, LocalSig, true);

        // Load the baseline like the engine does: a collectible generation that shares the engine assemblies.
        var work = Path.Combine(Path.GetTempPath(), "iron-delta-bench-" + Guid.NewGuid().ToString("N"));
        var build = Path.Combine(work, "build");
        Directory.CreateDirectory(build);
        File.WriteAllBytes(Path.Combine(build, name + ".dll"), dll);
        File.WriteAllBytes(Path.Combine(build, name + ".pdb"), pdbBytes);
        var shared = references.Where(r => Path.GetFileNameWithoutExtension(r) is "GodotSharp" or "GodotSharpEditor")
            .Select(Assembly.LoadFrom).ToArray();
        using var generation = Generation.Load(GenerationArtifact.Publish(build, Path.Combine(work, "generations"), name + ".dll"), shared);
        var applier = new DeltaApplier(generation);
        applier.Warm();

        var editFile = Env("IRON_DELTA_BENCH_FILE");
        var typeName = Env("IRON_DELTA_BENCH_TYPE");
        var methodName = Env("IRON_DELTA_BENCH_METHOD");
        var marker = Env("IRON_DELTA_BENCH_MARKER");
        var tree = generated.SyntaxTrees.First(t => t.FilePath.EndsWith(editFile, StringComparison.Ordinal));
        var text = File.ReadAllText(tree.FilePath);
        var current = generated;
        var currentTree = tree;
        var produceTimes = new List<double>();
        var applyTimes = new List<double>();
        for (var i = 1; i <= 8; i++)
        {
            var produce = Stopwatch.StartNew();
            var newTree = currentTree.WithChangedText(SourceText.From(text.Replace(marker, marker.Replace(" on", $" v{i} on")), System.Text.Encoding.UTF8));
            var next = current.ReplaceSyntaxTree(currentTree, newTree);
            var oldMethod = current.GetTypeByMetadataName(typeName)!.GetMembers(methodName).OfType<IMethodSymbol>().Single();
            var newMethod = next.GetTypeByMetadataName(typeName)!.GetMembers(methodName).OfType<IMethodSymbol>().Single();
            using var md = new MemoryStream();
            using var il = new MemoryStream();
            using var pd = new MemoryStream();
            var diff = next.EmitDifference(baseline, new[] { new SemanticEdit(SemanticEditKind.Update, oldMethod, newMethod) }, _ => false, md, il, pd);
            produce.Stop();
            if (!diff.Success) { Console.WriteLine("EmitDifference failed: " + string.Join("\n", diff.Diagnostics.Take(3))); return 1; }
            baseline = diff.Baseline!;
            var delta = new ReloadDelta(name + ".dll", mvid, md.ToArray(), il.ToArray(), pd.ToArray(),
                diff.UpdatedMethods.Select(h => MetadataTokens.GetToken(h)).ToArray(), diff.ChangedTypes.Select(h => MetadataTokens.GetToken(h)).ToArray(),
                new[] { new DeltaEdit(DeltaEditKind.MethodBody, typeName + "." + methodName) }, i);
            var result = applier.Apply(delta);
            Console.WriteLine($"edit {i}: produce {produce.Elapsed.TotalMilliseconds:F1} ms ({delta.Metadata.Length} B metadata, {delta.IL.Length} B IL) -> {result.Status}/{result.Refusal} inspect {result.InspectTime.TotalMilliseconds:F2} ms, ApplyUpdate {result.ApplyTime.TotalMilliseconds:F2} ms, handlers {result.HandlerTime.TotalMilliseconds:F2} ms {result.Reason}");
            if (!result.Applied) return 1;
            produceTimes.Add(produce.Elapsed.TotalMilliseconds);
            applyTimes.Add(result.Total.TotalMilliseconds);
            current = next;
            currentTree = newTree;
        }
        Console.WriteLine($"median produce {produceTimes.Skip(1).OrderBy(v => v).ElementAt(produceTimes.Count / 2):F1} ms, median apply (inspect + ApplyUpdate + handlers) {applyTimes.Skip(1).OrderBy(v => v).ElementAt(applyTimes.Count / 2):F2} ms (first edit excluded)");

        // The edits that need a swap. Roslyn can still make a delta for each of them; the policy has to refuse it.
        var ns = typeName[..typeName.LastIndexOf('.')];
        var anchor = "public override void " + methodName + "()";
        var rude = new (string Name, string Edit, Func<Compilation, IEnumerable<ISymbol>> Added)[]
        {
            ("add a field", anchor.Insert(0, "private int _ironBenchField = 1;\n    "), c => c.GetTypeByMetadataName(typeName)!.GetMembers("_ironBenchField")),
            ("add a method (what a signature change does)", anchor.Insert(0, "private int IronBenchSignature(int a) => a;\n    "), c => c.GetTypeByMetadataName(typeName)!.GetMembers("IronBenchSignature")),
        };
        foreach (var (title, replacement, addedOf) in rude)
        {
            var timer2 = Stopwatch.StartNew();
            var source = currentTree.GetText().ToString().Replace(anchor, replacement);
            var tree2 = currentTree.WithChangedText(SourceText.From(source, System.Text.Encoding.UTF8));
            var next = current.ReplaceSyntaxTree(currentTree, tree2);
            var added = addedOf(next).ToList();
            var edits = added.Select(a => new SemanticEdit(SemanticEditKind.Insert, null, a)).ToList();
            using var md = new MemoryStream();
            using var il = new MemoryStream();
            using var pd = new MemoryStream();
            var diff = next.EmitDifference(baseline, edits, symbol => { for (var x = symbol; x != null; x = x.ContainingSymbol) if (added.Contains(x, SymbolEqualityComparer.Default)) return true; return false; }, md, il, pd);
            if (!diff.Success) { Console.WriteLine($"{title}: Roslyn refused: {string.Join("; ", diff.Diagnostics.Take(2))}"); continue; }
            var delta = new ReloadDelta(name + ".dll", mvid, md.ToArray(), il.ToArray(), pd.ToArray(), diff.UpdatedMethods.Select(h => MetadataTokens.GetToken(h)).ToArray(),
                diff.ChangedTypes.Select(h => MetadataTokens.GetToken(h)).ToArray(), new[] { new DeltaEdit(DeltaEditKind.MethodBody, "lies") }, 0);
            var result = applier.Apply(delta);
            Console.WriteLine($"{title}: delta produced in {timer2.Elapsed.TotalMilliseconds:F1} ms -> {result.Status}/{result.Refusal} after {result.Total.TotalMilliseconds:F2} ms: {result.Reason}");
            if (result.Applied) return 1;
        }
        Directory.Delete(work, recursive: true);
        return 0;
    }
}
