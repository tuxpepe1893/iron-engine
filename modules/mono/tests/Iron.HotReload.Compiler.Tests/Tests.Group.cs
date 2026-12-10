using System.Diagnostics;
using System.Collections.Immutable;
using Iron.HotReload.Compiler;

namespace Iron.HotReload.Compiler.Tests;

internal static partial class Tests
{
    private static Dictionary<string, string> GroupFiles() => new()
    {
        ["Base/Base.cs"] = "namespace B { public static class Base { public static int N() => 1; } }",
        ["Lib/Lib.cs"] = "namespace L { public static class Lib { public static int V() => B.Base.N() + 1; } }",
        ["Game/Game.cs"] = "namespace G { public static class Game { public static int Run() => L.Lib.V() * 10 + B.Base.N(); } }",
    };

    private static TempGroup NewGroup(Dictionary<string, string>? files = null) =>
        new(files ?? GroupFiles(), ("Base", Array.Empty<string>()), ("Lib", new[] { "Base" }), ("Game", new[] { "Lib" }));

    /// <summary>Keeps the newest complete image of every project, like the host does, so a set can be loaded after any result.</summary>
    private sealed class Images
    {
        public readonly Dictionary<string, AssemblyImage> Current = new();
        public void Take(GroupResult result)
        {
            if (result.Kind == CompileKind.Structural)
                foreach (var r in result.Results) Current[r.Image!.AssemblyName] = r.Image;
        }
        public LoadedSet Load() => new(Current.Values);
    }

    public static async Task GroupCompilesProjectReferences()
    {
        using var group = NewGroup();
        var images = new Images();
        var first = await group.Group.InitializeAsync();
        T.Check(first.Succeeded && first.Kind == CompileKind.Structural, "the group compiles: " + first);
        T.Equal("Base,Lib,Game", string.Join(",", first.Results.Select(r => r.Image!.AssemblyName)), "dependencies are compiled before their dependents, the root last");
        T.Equal(3, group.EvaluationCount, "the reference graph is evaluated once per project");
        T.Equal("Base,Lib,Game", string.Join(",", group.Group.Projects.Select(p => p.AssemblyName)), "the projects of the group");
        images.Take(first);
        var set = images.Load();
        T.Equal(21, set.Call("Game", "G.Game", "Run"), "the images link against each other (Lib.V()=2, Run=2*10+1)");

        // A body edit in a library is a delta for the library only: no other project is rebuilt.
        group.Write("Lib/Lib.cs", "namespace L { public static class Lib { public static int V() => B.Base.N() + 5; } }");
        var body = await group.Compile("Lib/Lib.cs");
        T.Equal(CompileKind.Delta, body.Kind, "a body edit in a library is a delta: " + body.Reason);
        T.Equal("Lib", string.Join(",", body.Results.Select(r => r.Delta!.AssemblyName)), "for the library alone");
        set.Apply(body.Results[0].Delta!);
        T.Equal(61, set.Call("Game", "G.Game", "Run"), "the delta reaches the game through the library (6*10+1)");
        T.Equal(3, group.EvaluationCount, "edits never evaluate a project again");

        // A new member in the library changes the assembly the game compiles against: both are rebuilt and delivered together.
        group.Write("Lib/Lib.cs", "namespace L { public static class Lib { public static int V() => B.Base.N() + 5; public static int W() => 7; } }");
        var added = await group.Compile("Lib/Lib.cs");
        T.Equal(CompileKind.Structural, added.Kind, "a new member is structural: " + added.Reason);
        T.Equal("Lib,Game", string.Join(",", added.Results.Select(r => r.Image!.AssemblyName)), "the library and the game that references it are rebuilt together");
        images.Take(added);
        set = images.Load();
        T.Equal(61, set.Call("Game", "G.Game", "Run"), "and the new set still has the delta'd body (the library image holds every edit)");

        // The game starts using the new member: that is only possible because the game compiled against the library's new image.
        group.Write("Game/Game.cs", "namespace G { public static class Game { public static int Run() => L.Lib.V() * 10 + B.Base.N() + L.Lib.W(); } }");
        var useNew = await group.Compile("Game/Game.cs");
        T.Equal(CompileKind.Delta, useNew.Kind, "a body edit in the game that uses the library's new member is a delta: " + useNew.Reason);
        set.Apply(useNew.Results[0].Delta!);
        T.Equal(68, set.Call("Game", "G.Game", "Run"), "applied");
        T.Equal(1, useNew.Results.Count, "only the game was compiled");

        // A change in the bottom of the chain reaches every project above it.
        group.Write("Base/Base.cs", "namespace B { public static class Base { public static int N() => 1; public static int M() => 2; } }");
        var bottom = await group.Compile("Base/Base.cs");
        T.Equal(CompileKind.Structural, bottom.Kind, "a new member in the base project: " + bottom.Reason);
        T.Equal("Base,Lib,Game", string.Join(",", bottom.Results.Select(r => r.Image!.AssemblyName)), "all three are delivered");
        images.Take(bottom);
        T.Equal(68, images.Load().Call("Game", "G.Game", "Run"), "with the game's earlier delta in its image");
    }

    public static async Task GroupDeltasAreFoldedIntoSwaps()
    {
        using var group = NewGroup();
        var images = new Images();
        images.Take(await group.Group.InitializeAsync());

        // Lib gets a delta that only the running process has; then the game changes structurally. The swap replaces every assembly, so it must
        // carry the library's complete current image or the edit would silently disappear.
        group.Write("Lib/Lib.cs", "namespace L { public static class Lib { public static int V() => B.Base.N() + 8; } }");
        var delta = await group.Compile("Lib/Lib.cs");
        T.Equal(CompileKind.Delta, delta.Kind, "library body edit: " + delta.Reason);
        group.Write("Game/Game.cs", "namespace G { public static class Game { public static int Run() => L.Lib.V() * 10 + B.Base.N(); public static int Extra() => 3; } }");
        var swap = await group.Compile("Game/Game.cs");
        T.Equal(CompileKind.Structural, swap.Kind, "the game's new member is structural: " + swap.Reason);
        T.Equal("Lib,Game", string.Join(",", swap.Results.Select(r => r.Image!.AssemblyName)), "the library is emitted again next to the game");
        T.Check(swap.Results.All(r => r.Delta is null), "a swap carries images, never deltas");
        images.Take(swap);
        T.Equal(91, images.Load().Call("Game", "G.Game", "Run"), "the swapped-in library has the body edit (9*10+1)");

        // The same when the structural change came first and was never delivered (a failed pass in between).
        group.Write("Lib/Lib.cs", "namespace L { public static class Lib { public static int V() => B.Base.N() + 9; } }");
        var again = await group.Compile("Lib/Lib.cs");
        T.Equal(CompileKind.Delta, again.Kind, "another library body edit: " + again.Reason);
        var forced = await group.Group.CompileAsync(Array.Empty<string>());
        T.Equal(CompileKind.NoChange, forced.Kind, "nothing else changed");
        var full = await group.Group.RequestStructuralAsync();
        T.Equal(CompileKind.Structural, full.Kind, "an explicit request builds complete assemblies");
        T.Equal("Base,Lib,Game", string.Join(",", full.Results.Select(r => r.Image!.AssemblyName)), "of every project");
        images.Take(full);
        T.Equal(101, images.Load().Call("Game", "G.Game", "Run"), "with every edit so far");
    }

    // The first change after StructuralOnNextChange is a complete assembly of the changed project; nothing is built before it.
    public static async Task GroupStructuralOnNextChange()
    {
        using var group = NewGroup();
        var images = new Images();
        images.Take(await group.Group.InitializeAsync());
        group.Group.StructuralOnNextChange();
        T.Equal(CompileKind.NoChange, (await group.Group.CompileAsync(null)).Kind, "the flag alone builds nothing");
        group.Write("Lib/Lib.cs", "namespace L { public static class Lib { public static int V() => B.Base.N() + 8; } }");
        var first = await group.Compile("Lib/Lib.cs");
        T.Equal(CompileKind.Structural, first.Kind, "the first edit adopts the compiler's image: " + first.Reason);
        images.Take(first);
        group.Write("Lib/Lib.cs", "namespace L { public static class Lib { public static int V() => B.Base.N() + 9; } }");
        var next = await group.Compile("Lib/Lib.cs");
        T.Equal(CompileKind.Delta, next.Kind, "deltas follow: " + next.Reason);
        // The swap carried the compiler's image of the other project too: its first edit is a delta as well.
        group.Write("Game/Game.cs", "namespace G { public static class Game { public static int Run() => L.Lib.V() * 10 + B.Base.N() + 1; } }");
        var other = await group.Compile("Game/Game.cs");
        T.Equal(CompileKind.Delta, other.Kind, "the project that was not edited first is not swapped later: " + other.Reason);
    }

    public static async Task GroupFailures()
    {
        using var group = NewGroup();
        var images = new Images();
        images.Take(await group.Group.InitializeAsync());

        // The library drops a method the game calls: the library compiles, the game does not, and nothing is delivered.
        group.Write("Lib/Lib.cs", "namespace L { public static class Lib { public static int Q() => 3; } }");
        var broken = await group.Compile("Lib/Lib.cs");
        T.Equal(CompileKind.Failed, broken.Kind, "the game no longer compiles against the library: " + broken);
        T.Check(broken.Diagnostics.Any(d => d.IsError && d.FilePath!.EndsWith("Game.cs")), "the error is reported in the game's file");
        T.Equal(0, broken.Results.Count(r => r.Image is not null), "no image is delivered by a failed pass");

        // Fixing the game delivers the library's image from the failed pass together with the game's.
        group.Write("Game/Game.cs", "namespace G { public static class Game { public static int Run() => L.Lib.Q() * 10; } }");
        var fixedGame = await group.Compile("Game/Game.cs");
        T.Equal(CompileKind.Structural, fixedGame.Kind, "the game compiles again: " + fixedGame);
        T.Equal("Lib,Game", string.Join(",", fixedGame.Results.Select(r => r.Image!.AssemblyName)), "the library compiled during the failed pass is delivered now");
        images.Take(fixedGame);
        T.Equal(30, images.Load().Call("Game", "G.Game", "Run"), "and the set works");

        // A syntax error in a library blocks the pass; the next save of the same file recovers.
        group.Write("Lib/Lib.cs", "namespace L { public static class Lib { public static int Q() => ; } }");
        var syntax = await group.Compile("Lib/Lib.cs");
        T.Equal(CompileKind.Failed, syntax.Kind, "syntax error in the library");
        group.Write("Lib/Lib.cs", "namespace L { public static class Lib { public static int Q() => 4; } }");
        var recovered = await group.Compile("Lib/Lib.cs");
        T.Equal(CompileKind.Delta, recovered.Kind, "the next save recovers: " + recovered);

        // A project that changes which projects it references cannot be followed: it is reported, not silently ignored.
        group.SetReferences("Game", "Lib", "Base");
        File.WriteAllText(group.Project("Game"), "<Project><!-- references changed --></Project>");
        var graph = await group.Compile(group.Project("Game").Substring(group.Dir.Length + 1));
        T.Equal(CompileKind.Failed, graph.Kind, "a changed reference graph is a failure");
        T.Check(graph.Diagnostics.Any(d => d.Id == "ZHR0004" && d.Message.Contains("restart")), "that says to restart: " + graph);

        // The service's baseline is ahead of what the host loaded, so later saves keep failing instead of delivering deltas on top of it.
        group.Write("Game/Game.cs", "namespace G { public static class Game { public static int Run() => L.Lib.Q() * 11; } }");
        var later = await group.Compile("Game/Game.cs");
        T.Equal(CompileKind.Failed, later.Kind, "the failure stays until the game restarts: " + later);
        T.Check(later.Diagnostics.Any(d => d.Id == "ZHR0004"), "and keeps saying why");
    }

    public static async Task GroupOnlyConsumedProjects()
    {
        var files = GroupFiles();
        files["Tool/Tool.cs"] = "namespace Tool { public static class T { public static int V() => 1; } }";
        using var group = new TempGroup(files, ("Base", Array.Empty<string>()), ("Lib", new[] { "Base" }), ("Tool", Array.Empty<string>()), ("Game", new[] { "Lib" }));
        // a project that is referenced but whose assembly the game does not consume (an analyzer project, for example) is not compiled by the group
        group.ReferenceWithoutAssembly("Game", "Tool");
        var result = await group.Group.InitializeAsync();
        T.Check(result.Succeeded, "compiles: " + result);
        T.Equal("Base,Lib,Game", string.Join(",", group.Group.Projects.Select(p => p.AssemblyName)), "only the projects whose assemblies the game consumes");
        T.Equal(4, group.EvaluationCount, "the unconsumed project was looked at once, to decide that");
        group.Write("Tool/Tool.cs", "namespace Tool { public static class T { public static int V() => 2; } }");
        T.Equal(CompileKind.NoChange, (await group.Compile("Tool/Tool.cs")).Kind, "its sources are not compiled");
    }

    public static async Task GroupCompileCache()
    {
        var cache = Path.Combine(Path.GetTempPath(), "iron-group-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var group = new TempGroup(GroupFiles(), cache, ("Base", Array.Empty<string>()), ("Lib", new[] { "Base" }), ("Game", new[] { "Lib" }));
            var cold = await group.Group.InitializeAsync();
            T.Check(cold.Results.All(r => r.Reason != "restored from the compile cache"), "the first start compiles every project");
            T.Equal(3, Directory.EnumerateFiles(cache, "*.ircc").Count(), "and stores each project");

            // The game's key includes the library image it compiled against, so unchanged projects restore one by one.
            using var second = group.CreateGroup();
            var warm = await second.InitializeAsync();
            T.Equal(3, warm.Results.Count(r => r.Reason == "restored from the compile cache"), "an unchanged solution restores every project: " + warm);
            T.Check(warm.Results.Select(r => r.Image!.Mvid).SequenceEqual(cold.Results.Select(r => r.Image!.Mvid)), "with the images compiled before");
            var set = new Images();
            set.Take(warm);
            T.Equal(21, set.Load().Call("Game", "G.Game", "Run"), "that run");

            // A library change is a miss for the library and for everything compiled against it; the project below it still hits.
            group.Write("Lib/Lib.cs", "namespace L { public static class Lib { public static int V() => B.Base.N() + 2; } }");
            using var third = group.CreateGroup();
            var changed = await third.InitializeAsync();
            T.Equal("Base", string.Join(",", changed.Results.Where(r => r.Reason == "restored from the compile cache").Select(r => r.Image!.AssemblyName)), "only the untouched base project is restored");
            set.Take(changed);
            T.Equal(31, set.Load().Call("Game", "G.Game", "Run"), "and the changed library is what runs (3*10+1)");
        }
        finally { try { Directory.Delete(cache, true); } catch (IOException) { } }
    }

    /// <summary>The reference graph, output paths and resources as `dotnet msbuild` reports them for two real projects.</summary>
    public static async Task GroupMSBuild()
    {
        if (Environment.GetEnvironmentVariable("IRON_COMPILER_TEST_NO_MSBUILD") == "1") { T.Log("skipped (IRON_COMPILER_TEST_NO_MSBUILD=1)"); return; }
        var dir = TempProject.PathCanonical(Path.Combine(Path.GetTempPath(), "iron-group-msbuild-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(Path.Combine(dir, "Lib"));
        Directory.CreateDirectory(Path.Combine(dir, "Game"));
        try
        {
            const string props = "<TargetFramework>net$(BundledNETCoreAppTargetFrameworkVersion)</TargetFramework><OutputType>Library</OutputType><Nullable>disable</Nullable>";
            File.WriteAllText(Path.Combine(dir, "Lib", "Lib.csproj"), $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup>{props}<AssemblyName>Lib.Core</AssemblyName></PropertyGroup></Project>");
            File.WriteAllText(Path.Combine(dir, "Game", "Game.csproj"),
                $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup>{props}</PropertyGroup><ItemGroup><ProjectReference Include=\"../Lib/Lib.csproj\" /><EmbeddedResource Include=\"level.txt\" /></ItemGroup></Project>");
            File.WriteAllText(Path.Combine(dir, "Lib", "Lib.cs"), "namespace L { public static class Lib { public static int V() => 1; } }");
            File.WriteAllText(Path.Combine(dir, "Game", "Game.cs"), "namespace G { public static class Game { public static int Run() => L.Lib.V() * 10; } }");
            File.WriteAllText(Path.Combine(dir, "Game", "level.txt"), "level");
            // the editor builds the project (and so its references) before the game starts: the evaluation then finds the referenced assembly
            var build = Process.Start(new ProcessStartInfo("dotnet", $"build \"{Path.Combine(dir, "Game", "Game.csproj")}\" -nologo -v:q") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
            var output = await build.StandardOutput.ReadToEndAsync() + await build.StandardError.ReadToEndAsync();
            await build.WaitForExitAsync();
            T.Equal(0, build.ExitCode, "dotnet build of the two projects: " + output);

            var evaluator = new MSBuildProjectEvaluator();
            using var group = new CompileGroup(new CompilerOptions { ProjectPath = Path.Combine(dir, "Game", "Game.csproj"), Evaluator = evaluator });
            var first = await group.InitializeAsync();
            T.Check(first.Succeeded, "compiles: " + first);
            T.Equal("Lib.Core,Game", string.Join(",", first.Results.Select(r => r.Image!.AssemblyName)), "the referenced project is part of the group, under its assembly name");
            T.Equal(2, evaluator.EvaluationCount, "one evaluation per project");
            var images = new Images();
            images.Take(first);
            var set = images.Load();
            T.Equal(10, set.Call("Game", "G.Game", "Run"), "the images work together");
            T.Check(new LoadedImage(first.Results[1].Image!).Resource("Game.level.txt") is not null, "the game's embedded resource is in its image");

            File.WriteAllText(Path.Combine(dir, "Lib", "Lib.cs"), "namespace L { public static class Lib { public static int V() => 2; } }");
            var edit = await group.CompileAsync(new[] { Path.Combine(dir, "Lib", "Lib.cs") });
            T.Equal(CompileKind.Delta, edit.Kind, "a body edit in the referenced project is a delta: " + edit.Reason);
            set.Apply(edit.Results.Single().Delta!);
            T.Equal(20, set.Call("Game", "G.Game", "Run"), "applied to the library module");
            File.WriteAllText(Path.Combine(dir, "Lib", "Lib.cs"), "namespace L { public static class Lib { public static int V() => 2; public static int W() => 3; } }");
            var added = await group.CompileAsync(new[] { Path.Combine(dir, "Lib", "Lib.cs") });
            T.Equal("Lib.Core,Game", string.Join(",", added.Results.Select(r => r.Image?.AssemblyName)), "a new member rebuilds the library and the game together: " + added);
            T.Equal(2, evaluator.EvaluationCount, "and never evaluates again");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    public static async Task GroupWatcher()
    {
        using var group = NewGroup();
        var first = await group.Group.InitializeAsync();
        T.Check(first.Succeeded, "compiles");
        var seen = new System.Collections.Concurrent.ConcurrentQueue<GroupResult>();
        group.Group.CompileCompleted += seen.Enqueue;
        group.Group.StartWatching();
        await Task.Delay(100);
        group.Write("Lib/Lib.cs", "namespace L { public static class Lib { public static int V() => B.Base.N() + 3; } }");
        await WaitFor(() => seen.Any(r => r.Kind == CompileKind.Delta), 10000, "the watcher compiles a save in a referenced project");
        var delta = seen.First(r => r.Kind == CompileKind.Delta);
        T.Equal("Lib", delta.Results.Single().Delta!.AssemblyName, "the library's delta");
        group.Write("Base/Base.cs", "namespace B { public static class Base { public static int N() => 1; public static int K() => 4; } }");
        await WaitFor(() => seen.Any(r => r.Kind == CompileKind.Structural), 10000, "the watcher compiles a save in the base project");
        T.Equal("Base,Lib,Game", string.Join(",", seen.First(r => r.Kind == CompileKind.Structural).Results.Select(r => r.Image!.AssemblyName)), "and everything above it");
        T.Equal(3, group.EvaluationCount, "watching never evaluates again");
    }
}
