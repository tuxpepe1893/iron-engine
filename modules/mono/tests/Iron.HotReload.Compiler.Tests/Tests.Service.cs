using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Iron.HotReload.Compiler;

namespace Iron.HotReload.Compiler.Tests;

/// <summary>Reads declarations only; slow so that replaying it is measurable.</summary>
internal sealed class DeclOnlyGenerator : ISourceGenerator
{
    public static int Runs;
    public void Initialize(GeneratorInitializationContext context) { }
    public void Execute(GeneratorExecutionContext context)
    {
        Interlocked.Increment(ref Runs);
        Thread.Sleep(250);
        var types = context.Compilation.SyntaxTrees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>()).Count();
        context.AddSource("DeclInfo.g.cs", SourceText.From($"namespace GenOut {{ public static class DeclInfo {{ public const int Types = {types}; }} }}", System.Text.Encoding.UTF8));
    }
}

/// <summary>Reads method bodies, so it must be re-run whenever any text changes.</summary>
internal sealed class BodyReadingGenerator : ISourceGenerator
{
    public static int Runs;
    public void Initialize(GeneratorInitializationContext context) { }
    public void Execute(GeneratorExecutionContext context)
    {
        Interlocked.Increment(ref Runs);
        var returns = context.Compilation.SyntaxTrees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<ReturnStatementSyntax>()).Count();
        context.AddSource("BodyInfo.g.cs", SourceText.From($"namespace GenOut {{ public static class BodyInfo {{ public const int Returns = {returns}; }} }}", System.Text.Encoding.UTF8));
    }
}

/// <summary>Cooperatively cancellable slow generator.</summary>
internal sealed class SlowGenerator : ISourceGenerator
{
    public static int Runs;
    public static int Completed;
    public void Initialize(GeneratorInitializationContext context) { }
    public void Execute(GeneratorExecutionContext context)
    {
        Interlocked.Increment(ref Runs);
        for (var i = 0; i < 30; i++)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            Thread.Sleep(20);
        }
        Interlocked.Increment(ref Completed);
        context.AddSource("Slow.g.cs", SourceText.From("namespace GenOut { public static class Slow { } }", System.Text.Encoding.UTF8));
    }
}

/// <summary>Stands in for Godot's metadata-only generator: skipped by default, so executing it fails the test.</summary>
internal sealed class NativeDependenciesGenerator : ISourceGenerator
{
    public void Initialize(GeneratorInitializationContext context) { }
    public void Execute(GeneratorExecutionContext context) => throw new InvalidOperationException("a skipped generator must not run");
}

internal static partial class Tests
{
    private static async Task WaitFor(Func<bool> condition, int timeoutMs, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("timed out waiting for " + what);
            await Task.Delay(5);
        }
    }

    // ----- (4) the watcher -------------------------------------------------------------------------------------------------------------

    public static async Task Watcher()
    {
        using var project = new TempProject(CoreFiles());
        var results = new ConcurrentQueue<CompileResult>();
        await project.Service.InitializeAsync();
        project.Service.CompileCompleted += results.Enqueue;
        project.Service.StartWatching();
        await Task.Delay(300); // let FSEvents settle after the files were created

        // two rapid writes (an editor saving twice) -> exactly one compile, of the final content
        var saved = Stopwatch.StartNew();
        project.Write("C.cs", Value(2));
        project.Write("C.cs", Value(3));
        await WaitFor(() => !results.IsEmpty, 5000, "the compile after two rapid writes");
        var latency = saved.Elapsed.TotalMilliseconds;
        await Task.Delay(600);
        T.Equal(1, results.Count, "two rapid writes produce exactly one compile");
        results.TryPeek(out var first);
        T.Equal(CompileKind.Delta, first!.Kind, "the compile is a delta: " + first.Reason);
        T.Check(first.ChangedFiles.Contains(project.Abs("C.cs")), "changed file reported");
        T.Log($"save-to-delta-ready (watcher debounce + hash + compile): {latency:0} ms; compile alone {first.TotalMilliseconds:0.0} ms");

        // re-saving identical content (touch / editor no-op save) -> no compile at all
        project.Write("C.cs", Value(3));
        File.SetLastWriteTimeUtc(project.Abs("C.cs"), DateTime.UtcNow);
        await Task.Delay(700);
        T.Equal(1, results.Count, "a no-op re-save compiles nothing");

        // generated / build-output directories are ignored
        project.Write("obj/Debug/Generated.cs", "namespace N { public class FromObj { } }");
        project.Write("bin/Release/Other.cs", "namespace N { public class FromBin { } }");
        project.Write(".iron/mono/temp/Temp.cs", "namespace N { public class FromIron { } }");
        project.Write(".godot/Cache.cs", "namespace N { public class FromGodot { } }");
        await Task.Delay(700);
        T.Equal(1, results.Count, "edits under obj, bin, .iron and .godot are ignored");

        // no process was launched for any of that
        T.Equal(1, project.Evaluator.EvaluationCount, "only the cold load evaluated the project (no MSBuild per edit)");
        T.Equal(1, project.Service.EvaluationCount, "service evaluation counter agrees");

        // a new source file changes the Compile glob: exactly one more evaluation, a structural compile
        project.Write("Added.cs", "namespace N { public class AddedLater { } }");
        await WaitFor(() => results.Count >= 2, 5000, "the compile after adding a file");
        await Task.Delay(400);
        T.Equal(2, results.Count, "adding a file compiles once");
        results.TryDequeue(out _);
        results.TryDequeue(out var added);
        T.Equal(CompileKind.Structural, added!.Kind, "added file: " + added.Reason);
        T.Check(added.ProjectReevaluated, "added file re-evaluated the project");
        T.Equal(2, project.Evaluator.EvaluationCount, "exactly one more evaluation");

        // many writes across files inside one debounce window -> still one batch
        var batches = project.Service.WatcherBatchCount;
        project.Write("C.cs", Value(4));
        project.Write("Util.cs", Other.Replace("x * 2", "x * 4"));
        await WaitFor(() => !results.IsEmpty, 5000, "the batch");
        await Task.Delay(500);
        T.Equal(1, results.Count, "writes to two files in one window are one compile");
        T.Equal(batches + 1, project.Service.WatcherBatchCount, "one watcher batch");
        results.TryPeek(out var both);
        T.Equal(2, both!.ChangedFiles.Count, "both files in the batch");
        T.Equal(CompileKind.Delta, both.Kind, "two edited files are one delta: " + both.Reason);
    }

    // ----- real MSBuild evaluation, once --------------------------------------------------------------------------------------------

    public static async Task MSBuildEvaluation()
    {
        if (Environment.GetEnvironmentVariable("IRON_COMPILER_TEST_NO_MSBUILD") == "1") { T.Log("skipped (IRON_COMPILER_TEST_NO_MSBUILD=1)"); return; }
        var dir = TempProject.PathCanonical(Path.Combine(Path.GetTempPath(), "iron-compiler-msbuild-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(dir);
        try
        {
            var csproj = Path.Combine(dir, "RealFixture.csproj");
            File.WriteAllText(csproj, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <TargetFramework>net$(BundledNETCoreAppTargetFrameworkVersion)</TargetFramework>
    <OutputType>Library</OutputType>
    <Nullable>disable</Nullable>
    <AssemblyName>RealFixture</AssemblyName>
    <DefineConstants>$(DefineConstants);FIXTURE_DEFINE</DefineConstants>
  </PropertyGroup>
</Project>");
            File.WriteAllText(Path.Combine(dir, "A.cs"), "namespace R { public class A { public static int V() { return 1; } } }");
            // Collection expression arguments are C# 15, the SDK's default language version for net11.0.
            File.WriteAllText(Path.Combine(dir, "Latest.cs"), "namespace R { public static class Latest { public static int Capacity() { System.Collections.Generic.List<int> list = [with(capacity: 8), 1]; return list.Capacity; } } }");
            var evaluator = new MSBuildProjectEvaluator();
            using var service = new CompilerService(new CompilerOptions { ProjectPath = csproj, Evaluator = evaluator });
            var watch = Stopwatch.StartNew();
            var first = await service.InitializeAsync();
            T.Check(first.Succeeded, "real project compiles: " + string.Join("; ", first.Diagnostics.Where(d => d.IsError)));
            T.Log($"cold load with one dotnet msbuild evaluation: {watch.ElapsedMilliseconds} ms ({first.FormatTimings()})");
            T.Equal(1, evaluator.EvaluationCount, "one evaluation");
            var model = service.Project!;
            T.Check(model.ParseOptions.PreprocessorSymbolNames.Contains("FIXTURE_DEFINE"), "DefineConstants flow into parse options");
            T.Check(model.References.Any(r => Path.GetFileName(r) == "System.Runtime.dll"), "reference assemblies resolved");
            T.Equal("RealFixture", model.AssemblyName, "assembly name");
            var sdkLanguage = model.Properties.GetValueOrDefault("LangVersion", "");
            T.Check(Microsoft.CodeAnalysis.CSharp.LanguageVersionFacts.TryParse(sdkLanguage, out var language) && model.ParseOptions.LanguageVersion == language,
                $"the SDK's LangVersion '{sdkLanguage}' is the compiler's, got {model.ParseOptions.LanguageVersion}");
            var image = new LoadedImage(first.Image!);
            T.Equal(1, image.Call("R.A", "V"), "image runs");
            T.Equal(8, image.Call("R.Latest", "Capacity"), "the latest C# compiles in process");

            for (var i = 2; i <= 6; i++)
            {
                File.WriteAllText(Path.Combine(dir, "A.cs"), $"namespace R {{ public class A {{ public static int V() {{ return {i}; }} }} }}");
                var edit = await service.CompileAsync(new[] { Path.Combine(dir, "A.cs") });
                T.Equal(CompileKind.Delta, edit.Kind, "msbuild-evaluated project: body edit is a delta: " + edit.Reason);
                image.Apply(edit.Delta!);
                T.Equal(i, image.Call("R.A", "V"), "delta applied");
            }
            T.Equal(1, evaluator.EvaluationCount, "edits never evaluate the project again");

            File.WriteAllText(Path.Combine(dir, "B.cs"), "namespace R { public class B { } }");
            var added = await service.CompileAsync(new[] { Path.Combine(dir, "B.cs") });
            T.Equal(CompileKind.Structural, added.Kind, "adding a file is structural");
            T.Equal(2, evaluator.EvaluationCount, "adding a file re-evaluates once");
            T.Check(added.Image is not null && new LoadedImage(added.Image).Assembly.GetType("R.B") is not null, "new type is in the image");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    // ----- (5) cancellation / coalescing ---------------------------------------------------------------------------------------------

    public static async Task Cancellation()
    {
        using var project = new TempProject(CoreFiles(), null, new SlowGenerator());
        var first = await project.Service.InitializeAsync();
        var image = new LoadedImage(first.Image!);
        var completedBefore = SlowGenerator.Completed;

        // cancel a structural compile while the generator runs
        project.Write("C.cs", Core.Replace("public int F = 5;", "public int F = 5; public int Cancelled;"));
        using (var source = new CancellationTokenSource())
        {
            source.CancelAfter(120);
            var cancelled = false;
            try { await project.Service.CompileAsync(new[] { project.Abs("C.cs") }, source.Token); }
            catch (OperationCanceledException) { cancelled = true; }
            T.Check(cancelled, "the compile observed the cancellation");
        }
        T.Equal(completedBefore, SlowGenerator.Completed, "the cancelled generator did not finish");
        T.Equal(first.Image!.Mvid, project.Service.LastResult!.Image!.Mvid, "last good result untouched");

        // state is consistent: reverting is 'no change', and a body edit is still a delta on the original baseline
        project.Write("C.cs", Core);
        var reverted = await project.Compile("C.cs");
        T.Equal(CompileKind.NoChange, reverted.Kind, "after the cancelled attempt the committed text is still the original");
        project.Write("C.cs", Value(7));
        var delta = await project.Compile("C.cs");
        T.Equal(CompileKind.Delta, delta.Kind, "baseline survived: " + delta.Reason);
        image.Apply(delta.Delta!);
        T.Equal(7, image.Call("N.C", "Value"), "delta from the surviving baseline applies to the first image");

        // superseded requests: the second request cancels the first and one compile covers both
        var runsBefore = SlowGenerator.Runs;
        project.Write("C.cs", Value(7).Replace("public int F = 5;", "public int F = 5; public int A;"));
        var one = project.Service.RequestCompileAsync(new[] { project.Abs("C.cs") });
        await Task.Delay(100);
        project.Write("C.cs", Value(7).Replace("public int F = 5;", "public int F = 5; public int A; public int B;"));
        var two = project.Service.RequestCompileAsync(new[] { project.Abs("C.cs") });
        var results = await Task.WhenAll(one, two);
        T.Check(ReferenceEquals(results[0], results[1]), "both requests are answered by the same compile");
        T.Equal(CompileKind.Structural, results[0].Kind, "the covering compile: " + results[0].Reason);
        var loaded = new LoadedImage(results[0].Image!);
        T.Check(loaded.Assembly.GetType("N.C")!.GetField("A") is not null && loaded.Assembly.GetType("N.C")!.GetField("B") is not null, "the final text was compiled");
        T.Check(SlowGenerator.Runs - runsBefore >= 1, "the generator ran for the covering compile (" + (SlowGenerator.Runs - runsBefore) + " runs, the superseded one was abandoned if it got that far)");
    }

    // ----- optional gate: generator reuse ----------------------------------------------------------------------------------------------

    public static async Task GeneratorReuse()
    {
        using (var skipped = new TempProject(CoreFiles(), null, new NativeDependenciesGenerator(), new BodyReadingGenerator()))
        {
            var cold = await skipped.Service.InitializeAsync();
            T.Check(cold.Succeeded, "compiles with a skipped generator present");
            T.Check(cold.Generators.All(g => g.Name != nameof(NativeDependenciesGenerator)), "the metadata-only generator is not run by default");
            T.Check(cold.Generators.Any(g => g.Name == nameof(BodyReadingGenerator)), "other generators are");
        }

        // A body edit that adds a lambda is classified as bodies-only but the delta would add a closure class, so it is built
        // structurally while every declaration is unchanged: the declaration-only generator must be replayed, not re-run.
        var lambda = Core.Replace("public int Inst() { return F + Value(); }", "public int Inst() { System.Func<int, int> f = x => x + F; return f(1); }");
        async Task<(CompileResult Declaration, CompileResult Lambda, double Naive)> Run(GeneratorReusePolicy policy)
        {
            using var project = new TempProject(CoreFiles(), o => new CompilerOptions
            {
                ProjectPath = o.ProjectPath,
                Evaluator = o.Evaluator,
                AdditionalGenerators = o.AdditionalGenerators,
                IsGeneratorBodyInsensitive = o.IsGeneratorBodyInsensitive,
                GeneratorPolicy = policy,
            }, new DeclOnlyGenerator(), new BodyReadingGenerator());
            await project.Service.InitializeAsync();
            project.Write("C.cs", lambda);
            var lambdaResult = await project.Compile("C.cs");
            project.Write("C.cs", lambda.Replace("public int F = 5;", "public int F = 5; public int More;"));
            var declaration = await project.Compile("C.cs");
            return (declaration, lambdaResult, lambdaResult.TotalMilliseconds);
        }

        var replay = await Run(GeneratorReusePolicy.ReplayWhenInputsUnchanged);
        var always = await Run(GeneratorReusePolicy.AlwaysRun);
        T.Equal(CompileKind.Structural, replay.Lambda.Kind, "lambda-adding edit builds structurally: " + replay.Lambda.Reason);
        T.Check(replay.Lambda.Reason!.Contains("adds"), "reason says the delta would add members: " + replay.Lambda.Reason);
        var declOnlyReplay = replay.Lambda.Generators.Single(g => g.Name == nameof(DeclOnlyGenerator));
        var declOnlyAlways = always.Lambda.Generators.Single(g => g.Name == nameof(DeclOnlyGenerator));
        T.Equal(false, declOnlyReplay.Ran, "declaration-only generator is replayed when declarations are unchanged");
        T.Equal(true, replay.Lambda.Generators.Single(g => g.Name == nameof(BodyReadingGenerator)).Ran, "a generator that reads bodies is re-run");
        T.Equal(true, declOnlyAlways.Ran, "naive policy re-runs everything");
        T.Equal(true, replay.Declaration.Generators.Single(g => g.Name == nameof(DeclOnlyGenerator)).Ran, "a declaration change re-runs the declaration-only generator");
        T.Log($"structural, declaration-neutral: replay {replay.Lambda.TotalMilliseconds:0} ms (generators {replay.Lambda.Stage("generators"):0}) vs naive {always.Lambda.TotalMilliseconds:0} ms (generators {always.Lambda.Stage("generators"):0})");
        T.Check(always.Lambda.Stage("generators") - replay.Lambda.Stage("generators") > 150, "replaying saves the declaration-only generator's time");
        T.Check(replay.Lambda.Generators.Sum(g => g.GeneratedFiles) == always.Lambda.Generators.Sum(g => g.GeneratedFiles), "replay produces the same generated files");
    }

    // A host that runs another build than the compiler's first image adopts it at the first real edit (a game nobody edits is never swapped).
    public static async Task StructuralOnNextChange()
    {
        using var project = new TempProject(CoreFiles());
        var cold = await project.Service.InitializeAsync();
        T.Equal(CompileKind.Structural, cold.Kind, "the first build is complete");
        project.Service.StructuralOnNextChange();
        var idle = await project.Service.CompileAsync(null);
        T.Equal(CompileKind.NoChange, idle.Kind, "the flag alone starts no build: " + idle.Reason);
        project.Write("C.cs", Core.Replace("public int Inst() { return F + Value(); }", "public int Inst() { return Missing; }"));
        var broken = await project.Compile("C.cs");
        T.Equal(CompileKind.Failed, broken.Kind, "a compile error delivers nothing: " + broken.Reason);
        project.Write("C.cs", Core.Replace("public int Inst() { return F + Value(); }", "public int Inst() { if (F > 9) return 0; return F + Value(); }"));
        var first = await project.Compile("C.cs");
        T.Equal(CompileKind.Structural, first.Kind, "a body edit is the complete assembly that adopts the image: " + first.Reason);
        T.Check((first.Reason ?? "").Contains("first change"), "the reason names the adoption: " + first.Reason);
        project.Write("C.cs", Core.Replace("public int Inst() { return F + Value(); }", "public int Inst() { if (F > 7) return 0; return F + Value(); }"));
        var next = await project.Compile("C.cs");
        T.Equal(CompileKind.Delta, next.Kind, "deltas follow the adopted image: " + next.Reason);
    }

    // A delta skips the generators, so what BodyReadingGenerator derived from method bodies is out of date until a structural compile runs it again.
    public static async Task GeneratedMetadataAfterDelta()
    {
        using var project = new TempProject(CoreFiles(), null, new BodyReadingGenerator());
        var cold = await project.Service.InitializeAsync();
        T.Check(!cold.GeneratedMetadataStale, "a structural compile runs the generators: nothing is stale");
        int Returns(CompileResult structural) => (int)new LoadedImage(structural.Image!).Assembly.GetType("GenOut.BodyInfo")!.GetField("Returns")!.GetRawConstantValue()!;
        var before = Returns(cold);

        // an edit that adds a return statement is bodies-only: a delta, and the generated constant keeps describing the old text
        project.Write("C.cs", Core.Replace("public int Inst() { return F + Value(); }", "public int Inst() { if (F > 9) return 0; return F + Value(); }"));
        var delta = await project.Compile("C.cs");
        T.Equal(CompileKind.Delta, delta.Kind, "body-only edit: " + delta.Reason);
        T.Check(delta.GeneratedMetadataStale, "a delta marks the generated metadata possibly stale");
        T.Check(!delta.Generators.Any(g => g.Ran), "no generator ran for the delta");

        // the first structural compile after deltas regenerates the body-dependent output from the text that is now compiled
        var structural = await project.Service.RequestStructuralAsync();
        T.Equal(CompileKind.Structural, structural.Kind, "forced structural compile: " + structural.Reason);
        T.Check(!structural.GeneratedMetadataStale, "the structural compile clears the mark");
        T.Check(structural.Generators.Single(g => g.Name == nameof(BodyReadingGenerator)).Ran, "the body-reading generator ran again after the delta");
        T.Equal(before + 1, Returns(structural), "the regenerated metadata describes the edited body");
    }

    // ----- generators survive their analyzer assemblies moving ---------------------------------------------------------------------------

    /// <summary>
    /// An editor build restores the packages into its own cache, so the next evaluation finds the very same analyzers somewhere else. The compile that
    /// follows must still run them (once it ran none and emitted an assembly without any generated code).
    /// </summary>
    public static async Task AnalyzersMoved()
    {
        var source = Directory.EnumerateFiles(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "System.Text.RegularExpressions.Generator.dll", SearchOption.AllDirectories).FirstOrDefault()
            ?? Directory.EnumerateFiles(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", "..")), "System.Text.RegularExpressions.Generator.dll", SearchOption.AllDirectories).FirstOrDefault();
        if (source is null) { T.Log("no regex source generator on this machine: skipped"); return; }
        using var project = new TempProject(CoreFiles());
        string Copy(string name)
        {
            var directory = project.Abs(name);
            Directory.CreateDirectory(directory);
            var target = Path.Combine(directory, Path.GetFileName(source));
            File.Copy(source, target);
            return target;
        }
        var first = Copy("analyzers-a");
        var second = Copy("analyzers-b");
        project.Analyzers.Add(first);
        string Rx(int count) => "public static partial class Rx {\n" + string.Concat(Enumerable.Range(0, count).Select(n =>
            $"    [System.Text.RegularExpressions.GeneratedRegex(\"a{n}+\")] public static partial System.Text.RegularExpressions.Regex R{n}();\n")) + "}\n";
        project.Write("Rx.cs", Rx(1));
        var cold = await project.Service.InitializeAsync();
        T.Check(cold.Succeeded, "compiles with the regex generator: " + string.Join("; ", cold.Diagnostics.Select(d => d.Message)));
        var generated = cold.Generators.Where(g => g.GeneratedFiles > 0).Sum(g => g.GeneratedFiles);
        T.Check(generated > 0, "the generator produced code");

        project.Analyzers[0] = second;
        project.Write("Rx.cs", Rx(2));
        File.WriteAllText(project.ProjectPath, "<Project><!-- evaluated again --></Project>");
        var moved = await project.Compile("Rx.cs", project.ProjectPath);
        T.Check(moved.Succeeded, "compiles after the analyzers moved: " + string.Join("; ", moved.Diagnostics.Select(d => d.Message)));
        T.Equal(CompileKind.Structural, moved.Kind, "a moved analyzer set builds a complete assembly");
        T.Check(moved.Generators.Count > 0, "generators still loaded after the analyzers moved");
        T.Equal(generated, moved.Generators.Sum(g => g.GeneratedFiles), "and they still generate their code");
        T.Check(moved.Image!.Assembly.Length > cold.Image!.Assembly.Length, "which is in the new assembly");

        // Analyzers that cannot be loaded at all must not turn into an assembly without generated code: the working generators are kept.
        project.Analyzers[0] = project.Abs("analyzers-gone/" + Path.GetFileName(source));
        project.Write("Rx.cs", Rx(3));
        File.WriteAllText(project.ProjectPath, "<Project><!-- evaluated a third time --></Project>");
        var gone = await project.Compile("Rx.cs", project.ProjectPath);
        T.Check(gone.Succeeded, "compiles when the analyzers vanished: " + string.Join("; ", gone.Diagnostics.Select(d => d.Message)));
        T.Equal(generated, gone.Generators.Sum(g => g.GeneratedFiles), "the generators that were loaded keep running");
        T.Check(gone.Image!.Assembly.Length > cold.Image!.Assembly.Length, "and their code is in the assembly");
        T.Check(gone.Diagnostics.Any(d => d.Id == "ZHR0002" && d.Level == DiagnosticLevel.Warning && d.Message.Contains("not found")),
            "the vanished analyzer is reported: " + string.Join("; ", gone.Diagnostics.Select(d => d.Message)));
    }

    /// <summary>The same analyzers restored into another package root (path-only change) must not turn a body edit into a structural compile.</summary>
    public static async Task AnalyzersMovedIsNotStructural()
    {
        var source = Directory.EnumerateFiles(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "System.Text.RegularExpressions.Generator.dll", SearchOption.AllDirectories).FirstOrDefault()
            ?? Directory.EnumerateFiles(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", "..")), "System.Text.RegularExpressions.Generator.dll", SearchOption.AllDirectories).FirstOrDefault();
        if (source is null) { T.Log("no regex source generator on this machine: skipped"); return; }
        using var project = new TempProject(CoreFiles());
        foreach (var name in new[] { "root-a", "root-b" })
        {
            Directory.CreateDirectory(project.Abs(name));
            File.Copy(source, Path.Combine(project.Abs(name), Path.GetFileName(source)));
        }
        project.Analyzers.Add(Path.Combine(project.Abs("root-a"), Path.GetFileName(source)));
        var cold = await project.Service.InitializeAsync();
        T.Check(cold.Succeeded, "cold compile: " + string.Join("; ", cold.Diagnostics.Select(d => d.Message)));
        project.Analyzers[0] = Path.Combine(project.Abs("root-b"), Path.GetFileName(source));
        File.WriteAllText(project.ProjectPath, "<Project><!-- restored elsewhere --></Project>");
        var moved = await project.Compile(project.ProjectPath);
        T.Equal(CompileKind.NoChange, moved.Kind, "identical analyzers at another path change nothing");
        T.Check(moved.ProjectReevaluated, "the project was evaluated again");
    }

    /// <summary>Analyzers that cannot be loaded (missing file, bad image, a generator that throws on construction) are reported, not silently dropped.</summary>
    public static async Task AnalyzerLoadFailures()
    {
        using var project = new TempProject(CoreFiles());
        var missing = project.Abs("nowhere/Missing.Generator.dll");
        var bad = project.Write("analyzers/Bad.Generator.dll", "this is not an assembly");
        var throwing = project.Abs("analyzers/Throwing.Generator.dll");
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(Microsoft.CodeAnalysis.Compilation).Assembly.Location)
            .Select(p => Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(p));
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Throwing.Generator",
            new[] { Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(
                "using Microsoft.CodeAnalysis; [Generator] public class Boom : ISourceGenerator { public Boom() { throw new System.InvalidOperationException(\"ctor boom\"); } public void Initialize(GeneratorInitializationContext c) { } public void Execute(GeneratorExecutionContext c) { } }") },
            references, new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Directory.CreateDirectory(Path.GetDirectoryName(throwing)!);
        var emitted = compilation.Emit(throwing);
        T.Check(emitted.Success, "throwing generator fixture compiles: " + string.Join("; ", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        // A valid assembly without any generator (a support dll in the analyzer list) is not a load failure.
        var support = project.Abs("analyzers/Support.dll");
        var supportEmit = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Support",
            new[] { Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("public class Helper { }") },
            ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(p => Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(p)),
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)).Emit(support);
        T.Check(supportEmit.Success, "support assembly fixture compiles");
        project.Analyzers.AddRange(new[] { missing, bad, throwing, support });

        var result = await project.Service.InitializeAsync();
        T.Check(result.Succeeded, "a failed analyzer load does not fail the compile: " + string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        var warnings = result.Diagnostics.Where(d => d.Id is "ZHR0001" or "ZHR0002").ToArray();
        T.Check(warnings.All(w => w.Level == DiagnosticLevel.Warning), "load failures are warnings");
        T.Check(warnings.Any(w => w.FilePath == missing && w.Id == "ZHR0002"), "missing analyzer reported as not loaded (not a load failure): " + string.Join("; ", warnings.Select(w => w.Message)));
        T.Check(warnings.Where(w => w.Id == "ZHR0001").All(w => w.FilePath != support && w.FilePath != missing), "only real load failures use ZHR0001 (the id the editor falls back on)");
        T.Check(warnings.Any(w => w.FilePath == bad && w.Id == "ZHR0001"), "bad image reported: " + string.Join("; ", warnings.Select(w => w.Message)));
        T.Check(warnings.Any(w => w.FilePath == throwing && w.Id == "ZHR0001"), "throwing generator reported: " + string.Join("; ", warnings.Select(w => w.Message)));
        T.Check(warnings.Any(w => w.FilePath == throwing && w.Message.Contains("ctor boom")), "the reason of the construction failure is included: " + string.Join("; ", warnings.Select(w => w.Message)));
    }

    /// <summary>A project whose analyzer files are gone loads no generator, so its assembly would lack the generated code: reported like a failed load (the editor builds with dotnet build then).</summary>
    public static async Task MissingAnalyzersLoadNoGenerator()
    {
        using var project = new TempProject(CoreFiles());
        project.Analyzers.Add(project.Abs("nowhere/Missing.Generator.dll"));
        var result = await project.Service.InitializeAsync();
        T.Check(result.Succeeded, "the compile itself succeeds: " + result);
        T.Check(result.Diagnostics.Any(d => d.Id == "ZHR0001"), "no generator from missing analyzer files is ZHR0001: " + string.Join("; ", result.Diagnostics.Select(d => d.Id + " " + d.Message)));

        // No analyzers at all, or only analyzers that exist but hold no generator, is a normal project.
        using var plain = new TempProject(CoreFiles());
        T.Check(!(await plain.Service.InitializeAsync()).Diagnostics.Any(d => d.Id == "ZHR0001"), "a project without analyzers reports nothing");
    }

    /// <summary>A failed compile leaves the committed state alone: the next compile, asked about other files only, still has to read the file that is in error.</summary>
    public static async Task FailedFilesStayPending()
    {
        using var project = new TempProject(CoreFiles());
        await project.Service.InitializeAsync();
        project.Write("C.cs", Value(2).Replace("Value() => 2;", "Value() => 2"));
        T.Equal(CompileKind.Failed, (await project.Compile("C.cs")).Kind, "a syntax error fails the compile");
        project.Write("Util.cs", Other + "// edited\n");
        var next = await project.Compile("Util.cs");
        T.Equal(CompileKind.Failed, next.Kind, "a save of another file does not hide the file in error: " + next.Reason);
        project.Write("C.cs", Value(3));
        var fixedUp = await project.Compile("C.cs");
        T.Check(fixedUp.Kind != CompileKind.Failed, "fixing the file compiles: " + fixedUp);
        project.Write("Util.cs", Other + "// edited again\n");
        T.Check((await project.Compile("Util.cs")).Kind != CompileKind.Failed, "and the pending files are forgotten once a compile succeeded");
    }

    /// <summary>A source file that exists but cannot be read fails the compile with a diagnostic instead of building without it (s&amp;box 81484367).</summary>
    public static async Task UnreadableSourceFailsTheCompile()
    {
        if (!OperatingSystem.IsLinux()) return; // the fixture is a file whose reads fail
        using var project = new TempProject(CoreFiles());
        File.CreateSymbolicLink(project.Abs("Unreadable.cs"), "/proc/self/mem");
        var result = await project.Service.InitializeAsync();
        T.Equal(CompileKind.Failed, result.Kind, "an unreadable source fails the first compile: " + result);
        T.Check(result.Diagnostics.Any(d => d.Id == "ZHR0005" && d.FilePath!.EndsWith("Unreadable.cs")), "and names the file: " + string.Join("; ", result.Diagnostics.Select(d => d.Id + " " + d.Message)));
    }
}
