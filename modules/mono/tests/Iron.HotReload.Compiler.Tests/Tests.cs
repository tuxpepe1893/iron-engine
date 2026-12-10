using System.Diagnostics;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Iron.HotReload.Compiler;

namespace Iron.HotReload.Compiler.Tests;

internal static partial class Tests
{
    // ----- fixtures -------------------------------------------------------------------------------------------------------------------

    private const string Core = @"namespace N
{
    public class C
    {
        public int F = 5;
        public static int Value() => 1;
        public int Inst() { return F + Value(); }
        public int Sum(int n) { var total = 0; for (var i = 0; i < n; i++) total += i; return total; }
    }
}
";

    private static string Value(int v) => Core.Replace("Value() => 1", $"Value() => {v}");

    private const string Other = @"using System;
using System.Threading.Tasks;
namespace N
{
    public static class Util
    {
        public static int Twice(int x) { return x * 2; }
        public static async Task<int> Later(int x) { await Task.Yield(); return x + 1; }
    }
}
";

    private static Dictionary<string, string> CoreFiles() => new() { ["C.cs"] = Core, ["Util.cs"] = Other };

    private static double Median(List<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        return sorted[sorted.Count / 2];
    }

    // ----- (1) body edits are deltas, chains keep working ------------------------------------------------------------------------------

    public static Task DeltaChain()
    {
        var box = new WeakReference?[1];
        DeltaChainCore(box);
        T.Check(Collected(box[0]!), "the load context of a delta-updated assembly still unloads");
        return Task.CompletedTask;
    }

    // Synchronous on purpose: an async state machine would keep the loaded assembly reachable and defeat the unload check.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void DeltaChainCore(WeakReference?[] box)
    {
        using var project = new TempProject(CoreFiles());
        var table = new Table();
        var first = project.Service.InitializeAsync().GetAwaiter().GetResult();
        T.Equal(CompileKind.Structural, first.Kind, "first compile is a full build");
        T.Check(first.Image is { Assembly.Length: > 0, Pdb.Length: > 0 }, "first compile produced dll and pdb");
        table.Add("cold structural (evaluate+parse+generate+emit+baseline)", first.FormatTimings());
        T.Equal(1, project.Evaluator.EvaluationCount, "one evaluation for the cold load");
        var image = new LoadedImage(first.Image!);
        T.Equal(1, image.Call("N.C", "Value"), "initial Value");
        var instance = Activator.CreateInstance(image.Assembly.GetType("N.C")!)!;
        var inst = image.Assembly.GetType("N.C")!.GetMethod("Inst")!;
        T.Equal(6, inst.Invoke(instance, null), "instance before edits");

        var times = new List<double>();
        CompileResult? last = null;
        for (var i = 2; i <= 51; i++)
        {
            project.Write("C.cs", Value(i));
            var result = project.Compile("C.cs").GetAwaiter().GetResult();
            T.Equal(CompileKind.Delta, result.Kind, $"edit {i} is a delta ({result.Reason})");
            T.Check(result.Image is null, "a delta carries no image");
            var delta = result.Delta!;
            T.Check(delta.Metadata.Length > 0 && delta.IL.Length > 0 && delta.Pdb.Length > 0, "delta payloads are non-empty");
            T.Equal(i - 1, delta.Generation, "baseline advanced for every delta");
            T.Check(delta.UpdatedMethods.Any(m => m.Name == "N.C.Value"), "Value is in the updated method list: " + string.Join(",", delta.UpdatedMethods.Select(m => m.Name)));
            T.Equal(1, delta.UpdatedMethods.Count, "only the edited method is updated");
            T.Equal("Value", delta.Edits.Single().Name, "edited member");
            T.Equal(image.Mvid, delta.ModuleMvid, "mvid matches the baseline image");
            T.Equal(0, result.Generators.Count(g => g.Ran), "generators are not re-run for a body edit");
            image.Apply(delta);
            T.Equal(i, image.Call("N.C", "Value"), $"Value after delta {i}");
            T.Equal(5 + i, inst.Invoke(instance, null), "existing instance sees the new body with its fields intact");
            if (i > 4) times.Add(result.TotalMilliseconds);
            last = result;
        }
        T.Equal(1, project.Evaluator.EvaluationCount, "50 deltas ran no project evaluation");
        table.Add("delta (warm, median of 47)", $"{Median(times):0.0} ms   max {times.Max():0.0} ms");
        table.Add("last delta stages", last!.FormatTimings());
        T.Check(Median(times) <= 150, $"warm delta median {Median(times):0.0} ms must be <= 150 ms");

        // a more demanding body edit: locals and a loop; and an async method body
        const string twice = "return x * 2;";
        const string looped = "var y = x; for (var k = 0; k < 3; k++) y += x; return y;";
        project.Write("Util.cs", Other.Replace(twice, looped));
        var util = project.Compile("Util.cs").GetAwaiter().GetResult();
        T.Equal(CompileKind.Delta, util.Kind, "multi-statement body edit is a delta: " + util.Reason);
        image.Apply(util.Delta!);
        T.Equal(8, image.Call("N.Util", "Twice", 2), "new body with locals runs");
        project.Write("Util.cs", Other.Replace(twice, looped).Replace("return x + 1;", "return x + 100;"));
        var asyncEdit = project.Compile("Util.cs").GetAwaiter().GetResult();
        T.Equal(CompileKind.Delta, asyncEdit.Kind, "async body edit is a delta: " + asyncEdit.Reason);
        image.Apply(asyncEdit.Delta!);
        T.Equal(105, WaitInt(image.Call("N.Util", "Later", 5)!), "async state machine runs the new body");
        table.Add("async method body delta", asyncEdit.FormatTimings());
        table.Print();
        instance = null!;
        inst = null!;
        box[0] = image.Unload();
        image = null!;
    }

    // ----- lambdas, closures, local functions, iterators: bodies that Roslyn lowers into generated members ------------------------------

    private const string Lowered = @"using System;
using System.Collections.Generic;
using System.Linq;
namespace L
{
    public class K
    {
        public int Field = 10;
        public int StaticLambda() { Func<int, int> f = x => x + 1; return f(1); }
        public int Capturing(int a) { var local = a; Func<int, int> f = x => x + local; return f(1); }
        public int ThisCapturing() { Func<int> f = () => Field + 1; return f(); }
        public int LocalFunction(int a) { int Twice(int v) => v * 2; return Twice(a); }
        public IEnumerable<int> Iterator(int n) { for (var i = 0; i < n; i++) yield return i + 1; }
        public int Query() { return new[] { 1, 2, 3 }.Where(x => x > 1).Sum(); }
    }
}
";

    public static async Task LambdaEdits()
    {
        using var project = new TempProject(new Dictionary<string, string> { ["K.cs"] = Lowered });
        var first = await project.Service.InitializeAsync();
        var image = new LoadedImage(first.Image!);
        var current = Lowered;
        async Task Edit(string what, string from, string to, Action check)
        {
            current = current.Replace(from, to);
            project.Write("K.cs", current);
            var result = await project.Compile("K.cs");
            T.Equal(CompileKind.Delta, result.Kind, $"{what} is a delta ({result.Reason}; {string.Join("; ", result.Diagnostics.Where(d => d.IsError))})");
            image.Apply(result.Delta!);
            check();
            T.Log($"{what}: {result.Delta!.UpdatedMethods.Count} updated ({string.Join(", ", result.Delta.UpdatedMethods.Select(m => m.Name.Split('.').Last()))}), {result.TotalMilliseconds:0.0} ms");
        }
        T.Equal(2, image.Call("L.K", "StaticLambda"), "baseline static lambda");
        await Edit("static lambda body", "x => x + 1", "x => x + 5", () => T.Equal(6, image.Call("L.K", "StaticLambda"), "static lambda updated"));
        await Edit("capturing lambda body", "x => x + local", "x => x * 10 + local", () => T.Equal(13, image.Call("L.K", "Capturing", 3), "capturing lambda updated"));
        await Edit("this-capturing lambda body", "() => Field + 1", "() => Field + 100", () => T.Equal(110, image.Call("L.K", "ThisCapturing"), "this-capturing lambda updated"));
        await Edit("local function body", "v * 2", "v * 7", () => T.Equal(21, image.Call("L.K", "LocalFunction", 3), "local function updated"));
        await Edit("iterator body", "yield return i + 1", "yield return i + 10", () => T.Equal(10, ((IEnumerable<int>)image.Call("L.K", "Iterator", 2)!).First(), "iterator updated"));
        await Edit("query lambda", "x > 1", "x > 2", () => T.Equal(3, image.Call("L.K", "Query"), "query lambda updated"));
        await Edit("statement before a lambda", "var local = a; Func", "var local = a + 1; Func", () => T.Equal(14, image.Call("L.K", "Capturing", 3), "edit above the lambda keeps the closure"));
    }

    private static CompilerOptions DeltaCapabilities(CompilerOptions o) => new()
    {
        ProjectPath = o.ProjectPath, Evaluator = o.Evaluator, AdditionalGenerators = o.AdditionalGenerators, IsGeneratorBodyInsensitive = o.IsGeneratorBodyInsensitive,
        RuntimeCapabilities = "Baseline AddMethodToExistingType AddStaticFieldToExistingType AddInstanceFieldToExistingType NewTypeDefinition GenericUpdateMethod",
    };

    // CoreCLR on .NET 11 crashes (AccessViolation) once code that a delta changed has run and a delta adds members: every lambda that is new, replaced or added
    // back, after an earlier delta or on code that only ran, which random sequences found (issue 278). Each save here that adds something must be a structural
    // build, and each one that only changes bodies a delta; every sequence runs what it changed. Before the guard each of the structural ones aborted the process.
    public static async Task DeltaAddsAreRefused()
    {
        async Task Sequence(string what, bool runBefore, params (string From, string To, CompileKind Expected)[] saves)
        {
            using var project = new TempProject(new Dictionary<string, string> { ["K.cs"] = Lowered }, DeltaCapabilities);
            var image = new LoadedImage((await project.Service.InitializeAsync()).Image!);
            void Run()
            {
                foreach (var method in new[] { "StaticLambda", "ThisCapturing", "Query" }) image.Call("L.K", method);
                foreach (var method in new[] { "Capturing", "LocalFunction" }) image.Call("L.K", method, 3);
            }
            if (runBefore) Run();
            foreach (var (from, to, expected) in saves)
            {
                project.Write("K.cs", File.ReadAllText(Path.Combine(project.Dir, "K.cs")).Replace(from, to));
                var result = await project.Compile("K.cs");
                T.Equal(expected, result.Kind, $"{what}: {to} ({result.Reason})");
                if (result.Kind == CompileKind.Delta) image.Apply(result.Delta!);
                else
                {
                    T.Check(result.Reason!.Contains("adds"), $"{what}: the reason says what was added: {result.Reason}");
                    image = new LoadedImage(result.Image!);
                }
                Run();
            }
        }
        const string staticLambda = "x => x + 1", query = ".Where(x => x > 1).Sum()", queryPlus = ".Where(x => x > 1).Select(x => x * 2).Sum()";
        const string twice = "v * 2; return Twice(a); }", twiceLambda = "v * 2; Func<int, int> g = x => x * 3; return Twice(a) + g(1); }";
        const string staticBody = "Func<int, int> f = x => x + 1; return f(1); }", replaced = "Func<int, int> g = y => y * 3; return g(1); }";
        // A static lambda added to code that has only run, and one capturing this, inserted before an existing lambda.
        await Sequence("a new static lambda", true, (query, queryPlus, CompileKind.Structural));
        await Sequence("a new lambda capturing this", true, ("Func<int> f = () => Field + 1; return f(); }", "Func<int> f = () => Field + 1; Func<int> g = () => Field + 2; return f() + g(); }", CompileKind.Structural));
        // A lambda body of one member, then a new lambda in another: both live in the <>c class that all static lambdas of the type share.
        await Sequence("a closure class shared across methods", true, (staticLambda, "x => x + 5", CompileKind.Delta), (query, queryPlus, CompileKind.Structural));
        await Sequence("a lambda in two members", true, ("v * 2", "v * 3", CompileKind.Delta), (query, queryPlus, CompileKind.Structural));
        // One lambda removed and another added in the same member: the number of lambdas stays equal.
        await Sequence("a lambda replaced in the same member", true, (staticBody, replaced, CompileKind.Structural));
        await Sequence("a lambda replaced after an edit", true, ("v * 2", "v * 3", CompileKind.Delta), (staticBody, replaced, CompileKind.Structural));
        // A lambda added to the member an earlier delta updated, and one removed and then added back (a removed lambda's slot is reused and adds no rows).
        await Sequence("a lambda after an edit of the same member", true, ("v * 2", "v * 3", CompileKind.Delta), (twice.Replace("v * 2", "v * 3"), twiceLambda.Replace("v * 2", "v * 3"), CompileKind.Structural));
        await Sequence("a removed lambda added back", true, (staticBody, "return 7; }", CompileKind.Structural), ("return 7; }", staticBody, CompileKind.Structural));
        // Edits that only change bodies stay deltas however often they come.
        await Sequence("body edits", true, ("v * 2", "v * 3", CompileKind.Delta), (staticLambda, "x => x + 5", CompileKind.Delta), ("x + 5", "x + 6", CompileKind.Delta), (".Where(x => x > 1)", ".Where(x => x > 2)", CompileKind.Delta));
    }

    // Random edit sequences over three members with static, local-capturing and this-capturing lambdas, running every member after every save: most seeds
    // crashed the runtime before saves that add were refused, and the results must be right after each save, delta or new assembly.
    public static async Task DeltaRandomEdits()
    {
        foreach (var seed in new[] { 1, 2, 3, 4, 5, 6, 7, 8 })
        {
            var random = new Random(seed);
            var members = new List<(int Kind, int Constant)>[] { new() { (0, 1) }, new() { (1, 2) }, new() { (0, 3), (2, 4) } };
            string Source()
            {
                var source = new System.Text.StringBuilder("using System;\nnamespace L { public class K { public int Field = 10;\n");
                for (var m = 0; m < members.Length; m++)
                {
                    source.Append($"public int M{m}(int a) {{ var local = a; var total = 0;\n");
                    for (var i = 0; i < members[m].Count; i++)
                    {
                        var (kind, c) = members[m][i];
                        source.Append($"Func<int, int> l{i} = x => x + {c}{(kind == 1 ? " + local" : kind == 2 ? " + Field" : "")}; total += l{i}(1);\n");
                    }
                    source.Append("return total; }\n");
                }
                return source.Append("} }\n").ToString();
            }
            int Expected(int m) => members[m].Sum(l => 1 + l.Constant + (l.Kind == 1 ? 3 : l.Kind == 2 ? 10 : 0));
            using var project = new TempProject(new Dictionary<string, string> { ["K.cs"] = Source() }, DeltaCapabilities);
            var image = new LoadedImage((await project.Service.InitializeAsync()).Image!);
            for (var m = 0; m < members.Length; m++) image.Call("L.K", $"M{m}", 3);
            for (var step = 0; step < 8; step++)
            {
                var list = members[random.Next(members.Length)];
                var at = list.Count == 0 ? 0 : random.Next(list.Count);
                switch (list.Count == 0 ? 1 : random.Next(4))
                {
                    case 0: list[at] = (list[at].Kind, random.Next(2, 90)); break;
                    case 1: list.Insert(random.Next(list.Count + 1), (random.Next(3), random.Next(2, 90))); break;
                    case 2 when list.Count > 1: list.RemoveAt(at); break;
                    default: list.RemoveAt(at); list.Insert(random.Next(list.Count + 1), (random.Next(3), random.Next(2, 90))); break;
                }
                project.Write("K.cs", Source());
                var result = await project.Compile("K.cs");
                T.Check(result.Kind is CompileKind.Delta or CompileKind.Structural, $"seed {seed} step {step} compiles: {result}");
                if (result.Kind == CompileKind.Delta) image.Apply(result.Delta!);
                else image = new LoadedImage(result.Image!);
                for (var m = 0; m < members.Length; m++)
                    T.Equal(Expected(m), image.Call("L.K", $"M{m}", 3), $"seed {seed} step {step}: M{m}");
            }
        }
    }

    // Does an assembly that received deltas stay collectible? (Harness check first, so a leak in the test cannot be blamed on the runtime.)
    public static async Task UnloadProbe()
    {
        using var project = new TempProject(CoreFiles());
        var first = await project.Service.InitializeAsync();
        var plain = new WeakReference?[1];
        Probe(first.Image!, null, false, false, plain);
        T.Check(Collected(plain[0]!), "an assembly loaded from bytes unloads (harness is leak-free)");
        project.Write("C.cs", Value(2));
        var delta = await project.Compile("C.cs");
        foreach (var (instance, async) in new[] { (false, false), (true, false), (false, true) })
        {
            var box = new WeakReference?[1];
            Probe(first.Image!, delta.Delta!, instance, async, box);
            var collected = Collected(box[0]!);
            T.Log($"collectible after ApplyUpdate (instance used: {instance}, async method run: {async}): {collected}");
            T.Check(collected || instance || async, "an assembly that only received a delta unloads");
        }
    }

    public static async Task UnloadChainProbe()
    {
        foreach (var count in new[] { 1, 5, 50 })
        {
            using var project = new TempProject(CoreFiles());
            var first = await project.Service.InitializeAsync();
            var deltas = new List<DeltaResult>();
            for (var i = 2; i < 2 + count; i++)
            {
                project.Write("C.cs", Value(i));
                deltas.Add((await project.Compile("C.cs")).Delta!);
            }
            var box = new WeakReference?[1];
            ApplyAll(first.Image!, deltas, box);
            T.Check(Collected(box[0]!), $"{count} deltas applied in a synchronous helper: assembly unloads");
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void ApplyAll(AssemblyImage image, List<DeltaResult> deltas, WeakReference?[] box)
    {
        var loaded = new LoadedImage(image);
        foreach (var delta in deltas) { loaded.Apply(delta); loaded.Call("N.C", "Value"); }
        box[0] = loaded.Unload();
    }

    private static bool Collected(WeakReference weak)
    {
        for (var i = 0; i < 20 && weak.IsAlive; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); Thread.Sleep(10); }
        return !weak.IsAlive;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void Probe(AssemblyImage image, DeltaResult? delta, bool instance, bool async, WeakReference?[] box)
    {
        var loaded = new LoadedImage(image);
        if (delta is not null) loaded.Apply(delta);
        loaded.Call("N.C", "Value");
        if (instance) loaded.Call("N.C", "Inst");
        if (async) WaitInt(loaded.Call("N.Util", "Later", 1)!);
        box[0] = loaded.Unload();
    }

    // Blocks on a task created by the loaded assembly without hoisting it (and so its collectible box type) into an async state machine.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static int WaitInt(object task) => ((Task<int>)task).GetAwaiter().GetResult();

    // ----- (2) everything else is structural ------------------------------------------------------------------------------------------

    public static async Task StructuralChanges()
    {
        using var project = new TempProject(CoreFiles());
        await project.Service.InitializeAsync();
        var current = Core;

        async Task Structural(string what, Action change, Action<Assembly> verify)
        {
            change();
            var all = project.Service.Project!.SourceFiles.Select(f => Path.GetRelativePath(project.Dir, f)).Concat(Directory.EnumerateFiles(project.Dir, "*.cs").Select(f => Path.GetRelativePath(project.Dir, f))).Distinct().ToArray();
            var result = await project.Compile(all);
            T.Equal(CompileKind.Structural, result.Kind, what + " is structural");
            T.Check(!string.IsNullOrEmpty(result.Reason), what + " names a reason");
            T.Check(result.Image is { Assembly.Length: > 0, Pdb.Length: > 0 }, what + " carries a complete image");
            var image = new LoadedImage(result.Image!);
            verify(image.Assembly);
            T.Log($"{what}: {result.Reason} -> {result.TotalMilliseconds:0} ms ({result.FormatTimings()})");
            // the baseline was reset: a following body edit is a delta against the new image
            var bodyEdit = project.Abs("Util.cs");
            var original = File.ReadAllText(bodyEdit);
            File.WriteAllText(bodyEdit, original.Replace("x * 2", "x * 3"));
            var delta = await project.Service.CompileAsync(new[] { bodyEdit });
            T.Equal(CompileKind.Delta, delta.Kind, what + ": next body edit is a delta again (" + delta.Reason + ")");
            T.Equal(result.Image!.Mvid, delta.Delta!.ModuleMvid, what + ": delta targets the new image");
            image.Apply(delta.Delta);
            T.Equal(9, image.Call("N.Util", "Twice", 3), what + ": the delta applies to the new image");
            File.WriteAllText(bodyEdit, original);
            var back = await project.Service.CompileAsync(new[] { bodyEdit });
            T.Equal(CompileKind.Delta, back.Kind, what + ": reverting is a delta too");
        }

        await Structural("added field", () => project.Write("C.cs", current = current.Replace("public int F = 5;", "public int F = 5; public int Extra = 7;")),
            a => T.Check(a.GetType("N.C")!.GetField("Extra") is not null, "field Extra exists"));
        await Structural("added method", () => project.Write("C.cs", current = current.Replace("public static int Value()", "public static int Added() => 9; public static int Value()")),
            a => T.Equal(9, a.GetType("N.C")!.GetMethod("Added")!.Invoke(null, null), "Added() works"));
        await Structural("added type", () => project.Write("C.cs", current += "namespace N { public class Brand { public string Name => \"new\"; } }"),
            a => T.Check(a.GetType("N.Brand") is not null, "type Brand exists"));
        await Structural("added attribute", () => project.Write("C.cs", current = current.Replace("public int Inst()", "[System.Obsolete(\"x\")] public int Inst()")),
            a => T.Check(a.GetType("N.C")!.GetMethod("Inst")!.GetCustomAttribute<ObsoleteAttribute>() is not null, "attribute present"));
        await Structural("changed signature", () => project.Write("C.cs", current = current.Replace("public int Sum(int n)", "public long Sum(int n)").Replace("var total = 0;", "long total = 0;")),
            a => T.Equal(typeof(long), a.GetType("N.C")!.GetMethod("Sum")!.ReturnType, "Sum returns long"));
        await Structural("changed field initializer", () => project.Write("C.cs", current = current.Replace("public int F = 5;", "public int F = 6;")),
            a => T.Equal(7, a.GetType("N.C")!.GetMethod("Inst")!.Invoke(Activator.CreateInstance(a.GetType("N.C")!), null), "initializer applied"));
        await Structural("added using directive", () => project.Write("C.cs", current = "using System.Text;\n" + current),
            a => T.Check(a.GetType("N.C") is not null, "still loads"));

        var evaluationsBefore = project.Evaluator.EvaluationCount;
        await Structural("added file", () => project.Write("Added.cs", "namespace N { public class FromNewFile { public int V() => 3; } }"),
            a => T.Check(a.GetType("N.FromNewFile") is not null, "type from the new file exists"));
        T.Check(project.Evaluator.EvaluationCount > evaluationsBefore, "adding a file re-evaluated the project");
        await Structural("removed file", () => project.Delete("Added.cs"),
            a => T.Check(a.GetType("N.FromNewFile") is null, "type from the removed file is gone"));
    }

    // ----- (3) errors keep the last good state ------------------------------------------------------------------------------------------

    public static async Task Errors()
    {
        using var project = new TempProject(CoreFiles());
        var first = await project.Service.InitializeAsync();
        var image = new LoadedImage(first.Image!);

        project.Write("C.cs", Value(2).Replace("public int F = 5;", "public int F = 5\n"));
        var syntax = await project.Compile("C.cs");
        T.Equal(CompileKind.Failed, syntax.Kind, "syntax error fails");
        var error = syntax.Diagnostics.First(d => d.IsError);
        T.Equal("CS1002", error.Id, "syntax error id");
        T.Check(error.FilePath == project.Abs("C.cs") && error.Line == 5, $"syntax error location {error.FilePath}:{error.Line}");
        T.Check(error.Column > 0, "syntax error has a column");
        T.Log("syntax error: " + error + $" ({syntax.TotalMilliseconds:0.0} ms)");

        project.Write("C.cs", Value(2));
        var fixedUp = await project.Compile("C.cs");
        T.Equal(CompileKind.Delta, fixedUp.Kind, "the fix applies as a delta against the last good state (" + fixedUp.Reason + ")");
        image.Apply(fixedUp.Delta!);
        T.Equal(2, image.Call("N.C", "Value"), "fixed edit runs");

        project.Write("C.cs", Value(3).Replace("=> 3;", "=> \"text\";"));
        var semantic = await project.Compile("C.cs");
        T.Equal(CompileKind.Failed, semantic.Kind, "type error in a body fails");
        T.Check(semantic.Diagnostics.Any(d => d.Id == "CS0029" && d.FilePath == project.Abs("C.cs") && d.Line > 0), "CS0029 reported with file and line: " + string.Join("; ", semantic.Diagnostics));
        T.Log($"type error reported in {semantic.TotalMilliseconds:0.0} ms (no full compile)");
        T.Check(semantic.TotalMilliseconds < 1000, "body type errors are reported without a full compile");

        project.Write("C.cs", Value(2));
        var reverted = await project.Compile("C.cs");
        T.Equal(CompileKind.NoChange, reverted.Kind, "going back to the committed text is no change");

        project.Write("C.cs", Value(4));
        var again = await project.Compile("C.cs");
        T.Equal(CompileKind.Delta, again.Kind, "next fixed edit is a delta");
        image.Apply(again.Delta!);
        T.Equal(4, image.Call("N.C", "Value"), "state is consistent after the error episode");

        // an error in a structural edit is reported by the full compile and also leaves the state alone
        project.Write("C.cs", Value(4).Replace("public int F = 5;", "public int F = 5; public Missing M;"));
        var structuralError = await project.Compile("C.cs");
        T.Equal(CompileKind.Failed, structuralError.Kind, "declaration error fails");
        T.Check(structuralError.Diagnostics.Any(d => d.Id == "CS0246"), "CS0246 reported");
        project.Write("C.cs", Value(5));
        var recovered = await project.Compile("C.cs");
        T.Equal(CompileKind.Delta, recovered.Kind, "recovers with a delta after a failed structural attempt");
    }

    // ----- (6) the s&box FastPathTest corpus, classification level ---------------------------------------------------------------------

    private const string Harness = @"namespace CompilingTests { public interface IProgram { int Main(System.IO.StringWriter output); } }
namespace Sandbox.Internal { [System.AttributeUsage(System.AttributeTargets.All, AllowMultiple = true)] public sealed class SourceLocationAttribute : System.Attribute { public SourceLocationAttribute(string file, int line) { } } }
";

    private static string FixtureDir()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "Fixtures", "sbox-fastpath"))) dir = Path.GetDirectoryName(dir);
        return dir is null ? throw new DirectoryNotFoundException("Fixtures/sbox-fastpath") : Path.Combine(dir, "Fixtures", "sbox-fastpath");
    }

    private static string FastPath(string name, int version)
    {
        for (var v = version; v >= 1; v--)
        {
            var file = Path.Combine(FixtureDir(), $"{name}.{v}.cs");
            if (File.Exists(file)) return File.ReadAllText(file);
        }
        throw new FileNotFoundException(name + "." + version);
    }

    // (case, files, version steps, expected outcome of each step after the first, note). Delta:n = n edited members.
    // The note documents entries where Iron deliberately differs from what ILHotload does.
    private static readonly (string Case, string[] Files, int[] Versions, string[] Expect, string Note)[] Corpus =
    {
        ("AddedField", new[] { "AddedField" }, new[] { 1, 2, 3 }, new[] { "Structural", "Delta:1" }, "a new field is structural; a body edit right after it is a delta again"),
        ("StatementAdded", new[] { "HelloWorld" }, new[] { 1, 2 }, new[] { "Delta:1" }, ""),
        ("StatementRemoved", new[] { "HelloWorld" }, new[] { 2, 1 }, new[] { "Delta:1" }, ""),
        ("StatementAddedRemoved", new[] { "HelloWorld" }, new[] { 1, 2, 1 }, new[] { "Delta:1", "Delta:1" }, ""),
        ("MultipleChanges.Sequential", new[] { "MultipleChanges" }, new[] { 1, 2, 3 }, new[] { "Delta:1", "Delta:1" }, ""),
        ("MultipleChanges.Simultaneous", new[] { "MultipleChanges" }, new[] { 1, 3 }, new[] { "Delta:2" }, ""),
        ("MultipleFileChanges.Sequential", new[] { "MultipleFilesA", "MultipleFilesB" }, new[] { 1, 2, 3 }, new[] { "Delta:1", "Delta:1" }, ""),
        ("MultipleFileChanges.Simultaneous", new[] { "MultipleFilesA", "MultipleFilesB" }, new[] { 1, 3 }, new[] { "Delta:2" }, ""),
        ("MetadataChange", new[] { "HelloWorld" }, new[] { 2, 3 }, new[] { "Delta:1" }, "string literal only"),
        ("OverloadMethod", new[] { "Overloads" }, new[] { 1, 2, 3 }, new[] { "Delta:1", "Delta:2" }, ""),
        ("MethodSignatureChange", new[] { "MethodSignatureChange" }, new[] { 1, 2 }, new[] { "Structural" }, ""),
        ("PropertyGetterBlock", new[] { "PropertyGetter1" }, new[] { 1, 2 }, new[] { "Delta:1" }, ""),
        ("PropertyGetterExpression", new[] { "PropertyGetter2" }, new[] { 1, 2 }, new[] { "Delta:1" }, ""),
        ("PropertySetterBlock", new[] { "PropertySetter1" }, new[] { 1, 2 }, new[] { "Delta:1" }, ""),
        ("PropertySetterExpression", new[] { "PropertySetter2" }, new[] { 1, 2 }, new[] { "Delta:1" }, "ILHotload pins this as unsupported; Iron takes accessor expression bodies"),
        ("NestedBlock", new[] { "NestedBlocks" }, new[] { 1, 2 }, new[] { "Delta:1" }, ""),
        ("Reflection", new[] { "Reflection" }, new[] { 1, 2 }, new[] { "Delta:1" }, ""),
        ("StaticReference", new[] { "StaticReference" }, new[] { 2, 3 }, new[] { "Delta:1" }, ""),
        ("SignatureTypes", new[] { "SignatureTypes" }, new[] { 1, 2 }, new[] { "Delta:1" }, ""),
        ("ExecutingAssembly", new[] { "ExecutingAssembly" }, new[] { 1, 2 }, new[] { "Delta:1" }, ""),
        ("GenericReference.1", new[] { "GenericReference" }, new[] { 1, 2 }, new[] { "Delta:1" }, ""),
        ("GenericReference.2", new[] { "GenericReference" }, new[] { 3, 4, 3 }, new[] { "Delta:1", "Delta:1" }, ""),
        ("MixedGenericMethod", new[] { "MixedGenericMethod" }, new[] { 1, 2 }, new[] { "Delta:1" }, ""),
        ("ResolveGeneric", new[] { "ResolveGeneric" }, new[] { 1, 2 }, new[] { "Delta:1" }, ""),
        ("CommentOutLine", new[] { "CommentLine" }, new[] { 1, 2 }, new[] { "Delta:1" }, ""),
        ("GenericReadonlyStruct", new[] { "GenericReadonlyStruct" }, new[] { 1, 2 }, new[] { "Structural" }, "ILHotload refuses generics; without GenericUpdateMethod in the runtime capabilities the compile refuses it"),
        ("ResolveLambdaMethod", new[] { "ResolveLambdaMethod" }, new[] { 1, 2 }, new[] { "Structural" }, "ILHotload refuses; here the edit adds a lambda"),
        ("CompilerGenerated.1", new[] { "CompilerGenerated" }, new[] { 1, 2 }, new[] { "Structural" }, "ILHotload refuses; the edit adds compiler-generated members"),
        ("CompilerGenerated.2", new[] { "CompilerGenerated" }, new[] { 2, 3 }, new[] { "Delta:1" }, "lambda body edit"),
        ("CompilerGenerated.3", new[] { "CompilerGenerated" }, new[] { 4, 5 }, new[] { "Delta:1" }, "async method string edit"),
    };

    public static async Task FastPathCorpus()
    {
        foreach (var (name, files, versions, expectations, _) in Corpus)
        {
            var initial = files.ToDictionary(f => f + ".cs", f => FastPath(f, versions[0]));
            initial["Harness.cs"] = Harness;
            using var project = new TempProject(initial);
            var first = await project.Service.InitializeAsync();
            T.Check(first.Succeeded, $"{name}: initial compile ok: " + string.Join("; ", first.Diagnostics.Where(d => d.IsError)));
            for (var step = 1; step < versions.Length; step++)
            {
                var changed = new List<string>();
                foreach (var f in files)
                {
                    var text = FastPath(f, versions[step]);
                    if (text != File.ReadAllText(project.Abs(f + ".cs"))) { project.Write(f + ".cs", text); changed.Add(f + ".cs"); }
                }
                var result = await project.Compile(changed.ToArray());
                var expected = expectations[step - 1];
                var actual = result.Kind == CompileKind.Delta ? $"Delta:{result.Delta!.Edits.Count}" : result.Kind.ToString();
                T.Equal(expected, actual, $"{name} step {step} (v{versions[step - 1]} -> v{versions[step]}; {result.Reason}; {string.Join("; ", result.Diagnostics.Where(d => d.IsError))})");
            }
        }
        // the preprocessor-symbol case needs a project re-evaluation
        using var define = new TempProject(new Dictionary<string, string> { ["HelloWorld.cs"] = FastPath("HelloWorld", 1), ["Harness.cs"] = Harness });
        await define.Service.InitializeAsync();
        define.Defines.Add("TEST_DEFINE");
        File.WriteAllText(define.ProjectPath, "<Project><!-- defines changed --></Project>");
        define.Write("HelloWorld.cs", FastPath("HelloWorld", 2));
        var result2 = await define.Service.CompileAsync(new[] { define.ProjectPath, define.Abs("HelloWorld.cs") });
        T.Equal(CompileKind.Structural, result2.Kind, "PreProcessorSymbolChange is structural: " + result2.Reason);
        T.Check(result2.ProjectReevaluated && define.Evaluator.EvaluationCount == 2, "the project input change re-evaluated the project once");
    }

    // ----- classifier unit cases beyond the corpus -------------------------------------------------------------------------------------

    private static (ChangeKind Kind, int Edits, string? Reason) Classify(string before, string after)
    {
        var parse = Microsoft.CodeAnalysis.CSharp.CSharpParseOptions.Default;
        var change = ChangeClassifier.Classify(
            Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(before, parse, "a.cs"), Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(after, parse, "a.cs"));
        return (change.Kind, change.Edits.Count, change.Reason);
    }

    public static Task ClassifierEdgeCases()
    {
        const string cls = "class A { int f; int M() { return 1; } A() { f = 1; } ~A() { } int P { get { return 1; } set { f = value; } } int Q => 2; int this[int i] => i; public static A operator +(A a, A b) => a; }";
        T.Equal(ChangeKind.Unchanged, Classify(cls, cls).Kind, "identical");
        T.Equal(ChangeKind.Unchanged, Classify(cls, cls.Replace("return 1;", "return 1; /* comment */")).Kind, "comment edit");
        T.Equal(ChangeKind.Unchanged, Classify(cls, cls.Replace("class A {", "class A {\n\n    ")).Kind, "whitespace edit");
        var method = Classify(cls, cls.Replace("int M() { return 1; }", "int M() { return 3; }"));
        T.Equal((ChangeKind.BodiesOnly, 1), (method.Kind, method.Edits), "method body");
        T.Equal(ChangeKind.BodiesOnly, Classify(cls, cls.Replace("{ f = 1; }", "{ f = 2; }")).Kind, "constructor body");
        T.Equal(ChangeKind.BodiesOnly, Classify(cls, cls.Replace("~A() { }", "~A() { var x = 1; }")).Kind, "destructor body");
        T.Equal(ChangeKind.BodiesOnly, Classify(cls, cls.Replace("set { f = value; }", "set { f = value + 1; }")).Kind, "setter body");
        T.Equal(ChangeKind.BodiesOnly, Classify(cls, cls.Replace("int Q => 2;", "int Q => 3;")).Kind, "expression-bodied property");
        T.Equal(ChangeKind.BodiesOnly, Classify(cls, cls.Replace("int this[int i] => i;", "int this[int i] => i + 1;")).Kind, "expression-bodied indexer");
        T.Equal(ChangeKind.BodiesOnly, Classify(cls, cls.Replace("operator +(A a, A b) => a;", "operator +(A a, A b) => b;")).Kind, "operator body");
        T.Equal(ChangeKind.Structural, Classify(cls, cls.Replace("int f;", "int f = 4;")).Kind, "field initializer");
        T.Equal(ChangeKind.Structural, Classify(cls, cls.Replace("int f;", "int f; int g;")).Kind, "new field");
        T.Equal(ChangeKind.Structural, Classify(cls, cls.Replace("int M()", "int M(int x)")).Kind, "parameter added");
        T.Equal(ChangeKind.Structural, Classify(cls, "using System; " + cls).Kind, "using added");
        T.Equal(ChangeKind.Structural, Classify(cls, "#nullable enable\n" + cls).Kind, "directive added");
        T.Equal(ChangeKind.Structural, Classify(cls, cls.Replace("int M()", "[System.Obsolete] int M()")).Kind, "attribute added");
        T.Equal(ChangeKind.Structural, Classify(cls, cls.Replace("int Q => 2;", "int Q { get { return 2; } }")).Kind, "expression body converted to accessor");
        T.Equal(ChangeKind.Structural, Classify(cls, cls.Replace("A() { f = 1; }", "A() : this(1) { f = 1; } A(int x) { }")).Kind, "constructor added");
        var multi = Classify(cls, cls.Replace("int M() { return 1; }", "int M() { return 5; }").Replace("f = value;", "f = value * 2;").Replace("int Q => 2;", "int Q => 9;"));
        T.Equal((ChangeKind.BodiesOnly, 3), (multi.Kind, multi.Edits), "three bodies at once");
        var reason = Classify(cls, cls.Replace("int f;", "int f; int g;")).Reason;
        T.Check(reason is not null && reason.Contains("a.cs:1"), "structural reason points at the declaration: " + reason);
        return Task.CompletedTask;
    }
}
