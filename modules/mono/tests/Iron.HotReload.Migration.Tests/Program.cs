using System.Diagnostics;

// Object-graph migration cases ported from the behaviors covered by s&box's Sandbox.Test.Unit/Hotload
// (Replace.cs, Delegates.cs, MemberEquality.cs; MIT, Facepunch/sbox-public d8a8c6ce), adapted to compile each
// before/after fixture in memory and to assert Iron's transactional (copy, never mutate) semantics.
var filter = args.FirstOrDefault(a => !a.StartsWith("--"));
var failures = new List<string>();
var passed = 0;
var total = Stopwatch.StartNew();
foreach (var (name, run) in Cases.All)
{
    if (filter != null && !name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
    var timer = Stopwatch.StartNew();
    try
    {
        await run();
        passed++;
        if (args.Contains("--verbose")) Console.WriteLine($"PASS {name} ({timer.ElapsedMilliseconds} ms)");
    }
    catch (Exception e)
    {
        failures.Add($"{name}: {e.Message}");
        Console.WriteLine($"FAIL {name}: {e}");
    }
}
H.Cleanup();
Console.WriteLine($"{passed} passed, {failures.Count} failed in {total.Elapsed.TotalSeconds:0.0}s");
if (failures.Count > 0) return 1;
Console.WriteLine("IRON_MIGRATION_PASS");
return 0;

internal static partial class Cases
{
    public static readonly List<(string Name, Func<Task> Run)> All = new();
    public static void Add(string name, Action run) => All.Add((name, () => { run(); return Task.CompletedTask; }));
    public static void Add(string name, Func<Task> run) => All.Add((name, run));

    static Cases()
    {
        Replace();
        Delegates();
        Containers();
        Async();
        Misc();
        Hardening();
    }
}
