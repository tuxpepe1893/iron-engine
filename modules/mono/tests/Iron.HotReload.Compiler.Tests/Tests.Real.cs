using System.Diagnostics;
using Iron.HotReload.Compiler;

namespace Iron.HotReload.Compiler.Tests;

static partial class Tests
{
    /// <summary>
    /// Env-gated: compiles a real project (an Erik Fury copy prepared with zef-prepare) with real MSBuild evaluation and the project's
    /// own source generators, then replays the benchmark edits: body edit, added field, added type, changed signature.
    /// IRON_COMPILER_TEST_PROJECT=&lt;csproj&gt; enables it; the project must already be restored.
    /// IRON_COMPILER_TEST_EDIT=&lt;file relative to the project&gt; (default src/Game/Main.cs) is edited and restored afterwards.
    /// </summary>
    public static async Task RealProject()
    {
        var projectPath = Environment.GetEnvironmentVariable("IRON_COMPILER_TEST_PROJECT");
        if (string.IsNullOrEmpty(projectPath)) { T.Log("skipped (set IRON_COMPILER_TEST_PROJECT to a restored csproj)"); return; }
        projectPath = Path.GetFullPath(projectPath);
        var editRelative = Environment.GetEnvironmentVariable("IRON_COMPILER_TEST_EDIT") ?? "src/Game/Main.cs";
        var edit = Path.Combine(Path.GetDirectoryName(projectPath)!, editRelative);
        var original = File.ReadAllText(edit);
        var table = new Table();
        var evaluator = new MSBuildProjectEvaluator();
        using var service = new CompilerService(new CompilerOptions { ProjectPath = projectPath, Evaluator = evaluator });
        try
        {
            var watch = Stopwatch.StartNew();
            var cold = await service.InitializeAsync();
            T.Check(cold.Succeeded, "project compiles: " + string.Join("; ", cold.Diagnostics.Where(d => d.IsError).Take(5)));
            var references = service.Project!.References;
            table.Add($"cold load of {service.Project.SourceFiles.Length} files ({watch.ElapsedMilliseconds} ms wall)", cold.FormatTimings());
            table.Add("generators (cold)", string.Join(", ", cold.Generators.Where(g => g.Ran).OrderByDescending(g => g.Milliseconds).Take(4).Select(g => $"{g.Name} {g.Milliseconds:0} ms")));
            var image = new LoadedImage(cold.Image!, references);

            async Task<CompileResult> Save(string text)
            {
                File.WriteAllText(edit, text);
                return await service.CompileAsync(new[] { edit });
            }

            var marker = Environment.GetEnvironmentVariable("IRON_COMPILER_TEST_BODY") ?? "Erik Fury on";
            T.Check(original.Contains(marker), "the edit file contains the body marker '" + marker + "'");
            string Body(string text, int i) => text.Replace(marker, marker.Replace(" on", $" v{i} on"));

            // ---- 1. method body edit
            var times = new List<double>();
            CompileResult? lastDelta = null;
            for (var i = 1; i <= 8; i++)
            {
                var result = await Save(Body(original, i));
                T.Equal(CompileKind.Delta, result.Kind, $"body edit {i} is a delta: {result.Reason} {string.Join("; ", result.Diagnostics.Where(d => d.IsError).Take(3))}");
                T.Equal(0, result.Generators.Count(g => g.Ran), "no generator re-run for a body edit");
                T.Check(result.Delta!.Metadata.Length > 0 && result.Delta.IL.Length > 0, "delta payload");
                image.Apply(result.Delta); // the real runtime accepts the real project's delta
                if (i > 1) times.Add(result.TotalMilliseconds);
                lastDelta = result;
            }
            table.Add("1. body edit -> delta ready (median of 7, whole CompileAsync)", $"{Median(times):0.0} ms  max {times.Max():0.0} ms; ApplyUpdate accepted 8/8");
            table.Add("   last delta stages", lastDelta!.FormatTimings());
            table.Add("   updated methods", string.Join(", ", lastDelta.Delta!.UpdatedMethods.Select(m => m.Name)));
            T.Check(Median(times) <= 500, $"delta median {Median(times):0.0} ms must be <= 500 ms on a real project");
            T.Equal(1, evaluator.EvaluationCount, "body edits did not run MSBuild again");

            // ---- 2. added field
            var withField = original.Replace("public override void _Ready()", "private int _hrField;\n    public override void _Ready()");
            T.Check(withField != original, "found _Ready to add a field before");
            var field = await Save(withField);
            T.Equal(CompileKind.Structural, field.Kind, "added field is structural: " + string.Join("; ", field.Diagnostics.Where(d => d.IsError).Take(3)));
            table.Add("2. added field -> structural image", $"{field.FormatTimings()}   reason: {field.Reason}");
            table.Add("   generators", string.Join(", ", field.Generators.OrderByDescending(g => g.Milliseconds).Take(5).Select(g => $"{g.Name} {(g.Ran ? g.Milliseconds.ToString("0") + " ms" : "replayed")}")));
            image = new LoadedImage(field.Image!, references);

            // ---- 3. body edit on the new baseline
            var afterField = await Save(Body(withField, 9));
            T.Equal(CompileKind.Delta, afterField.Kind, "after a structural build body edits are deltas again: " + afterField.Reason);
            image.Apply(afterField.Delta!);
            table.Add("3. body edit after the structural build", afterField.FormatTimings());

            // ---- 4. added type
            var withType = withField + "\npublic class HrBenchNewType { public int V() => 1; }\n";
            var type = await Save(withType);
            T.Equal(CompileKind.Structural, type.Kind, "added type is structural: " + string.Join("; ", type.Diagnostics.Where(d => d.IsError).Take(3)));
            table.Add("4. added type -> structural image", $"{type.FormatTimings()}   reason: {type.Reason}");

            // ---- 5. changed signature (add a method, then change its signature)
            var withMethod = original.Replace("public override void _Ready()", "private int HrProbe(int a) => a;\n    public override void _Ready()");
            var added = await Save(withMethod);
            T.Equal(CompileKind.Structural, added.Kind, "added method is structural");
            var changed = await Save(withMethod.Replace("HrProbe(int a) => a;", "HrProbe(int a, int b) => a + b;"));
            T.Equal(CompileKind.Structural, changed.Kind, "changed signature is structural: " + string.Join("; ", changed.Diagnostics.Where(d => d.IsError).Take(3)));
            table.Add("5. added method -> structural image", added.FormatTimings());
            table.Add("   changed signature -> structural image", $"{changed.FormatTimings()}   reason: {changed.Reason}");

            // ---- 6. back to the original text
            var back = await Save(original);
            T.Equal(CompileKind.Structural, back.Kind, "restoring the original declarations is structural");
            var again = await Save(Body(original, 10));
            T.Equal(CompileKind.Delta, again.Kind, "and deltas work again: " + again.Reason);
            table.Add("6. body edit after restoring", again.FormatTimings());
        }
        finally
        {
            File.WriteAllText(edit, original);
            table.Print();
        }
    }
}
