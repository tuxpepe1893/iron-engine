using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Iron.HotReload.Compiler;

namespace Iron.HotReload.Compiler.Tests;

internal static partial class Tests
{
    private static CompilerOptions WithCache(CompilerOptions o, string? cache, long limit = 64L * 1024 * 1024, params Microsoft.CodeAnalysis.ISourceGenerator[] generators) => new()
    {
        ProjectPath = o.ProjectPath,
        Evaluator = o.Evaluator,
        AdditionalGenerators = generators.Length > 0 ? generators : o.AdditionalGenerators,
        IsGeneratorBodyInsensitive = o.IsGeneratorBodyInsensitive,
        CacheDirectory = cache,
        CacheLimitBytes = limit,
    };

    // ----- embedded resources ------------------------------------------------------------------------------------------------------------

    public static async Task EmbeddedResources()
    {
        using var project = new TempProject(CoreFiles());
        project.Write("data.bin", "first");
        project.Resources["Fixture.data.bin"] = "data.bin";
        var cold = await project.Service.InitializeAsync();
        T.Check(cold.Succeeded, "compiles with a resource: " + cold);
        var image = new LoadedImage(cold.Image!);
        T.Check(image.Resource("Fixture.data.bin") is { } bytes && System.Text.Encoding.UTF8.GetString(bytes) == "first", "the resource is embedded under its manifest name");
        T.Check(image.Assembly.GetManifestResourceNames().Length == 1, "and nothing else is");

        // a body edit is a delta and never touches the resource
        project.Write("C.cs", Value(3));
        var delta = await project.Compile("C.cs");
        T.Equal(CompileKind.Delta, delta.Kind, "a body edit is still a delta with resources present: " + delta.Reason);

        // changing the resource builds a complete assembly that carries the new bytes
        project.Write("data.bin", "second");
        var changed = await project.Compile(project.Abs("data.bin"));
        T.Equal(CompileKind.Structural, changed.Kind, "a changed resource is structural: " + changed.Reason);
        T.Equal("embedded resources changed", changed.Reason, "and says why");
        T.Equal("second", System.Text.Encoding.UTF8.GetString(new LoadedImage(changed.Image!).Resource("Fixture.data.bin")!), "the new image has the new bytes");

        // a resource added to the project (project file changed) is embedded as well
        project.Write("more.txt", "extra");
        project.Resources["Fixture.more.txt"] = "more.txt";
        File.WriteAllText(project.ProjectPath, "<Project><!-- resource added --></Project>");
        var added = await project.Compile(project.ProjectPath);
        T.Equal(CompileKind.Structural, added.Kind, "an added resource is structural: " + added.Reason);
        T.Equal(2, new LoadedImage(added.Image!).Assembly.GetManifestResourceNames().Length, "both resources are embedded");

        // a resource file that is gone is an error, and the last good image stays
        project.Delete("more.txt");
        var missing = await project.Compile(project.Abs("more.txt"), project.ProjectPath);
        T.Equal(CompileKind.Failed, missing.Kind, "a missing resource file fails the compile");
        T.Check(missing.Diagnostics.Any(d => d.Id == "ZHR0003" && d.IsError), "with an error that names the file");
    }

    /// <summary>The in-process image must carry the same manifest resources, with the same bytes, as the image `dotnet build` makes of the same project.</summary>
    public static async Task EmbeddedResourcesMatchDotnetBuild()
    {
        if (Environment.GetEnvironmentVariable("IRON_COMPILER_TEST_NO_MSBUILD") == "1") { T.Log("skipped (IRON_COMPILER_TEST_NO_MSBUILD=1)"); return; }
        var dir = TempProject.PathCanonical(Path.Combine(Path.GetTempPath(), "iron-compiler-resources-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(dir);
        try
        {
            var csproj = Path.Combine(dir, "Res.csproj");
            File.WriteAllText(csproj, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <TargetFramework>net$(BundledNETCoreAppTargetFrameworkVersion)</TargetFramework>
    <OutputType>Library</OutputType>
    <RootNamespace>Res.Root</RootNamespace>
  </PropertyGroup>
  <ItemGroup>
    <EmbeddedResource Include=""data/level.json"" />
    <EmbeddedResource Include=""data/named.txt"" LogicalName=""custom.name.txt"" />
  </ItemGroup>
</Project>");
            File.WriteAllText(Path.Combine(dir, "Strings.resx"), @"<?xml version=""1.0"" encoding=""utf-8""?>
<root>
  <resheader name=""resmimetype""><value>text/microsoft-resx</value></resheader>
  <resheader name=""version""><value>2.0</value></resheader>
  <resheader name=""reader""><value>System.Resources.ResXResourceReader, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value></resheader>
  <resheader name=""writer""><value>System.Resources.ResXResourceWriter, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value></resheader>
  <data name=""Hello"" xml:space=""preserve""><value>World</value></data>
</root>");
            Directory.CreateDirectory(Path.Combine(dir, "data"));
            File.WriteAllText(Path.Combine(dir, "data", "level.json"), "{\"level\":1}");
            File.WriteAllText(Path.Combine(dir, "data", "named.txt"), "named");
            File.WriteAllText(Path.Combine(dir, "R.cs"), "namespace Res.Root { public static class R { public static int V() => 1; } }");

            var build = Process.Start(new ProcessStartInfo("dotnet", $"build \"{csproj}\" -nologo -v:q -p:UseSharedCompilation=false") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
            var buildOutput = await build.StandardOutput.ReadToEndAsync() + await build.StandardError.ReadToEndAsync();
            await build.WaitForExitAsync();
            T.Equal(0, build.ExitCode, "dotnet build of the fixture: " + buildOutput);
            var built = new LoadedImage(ImageOf(Directory.EnumerateFiles(Path.Combine(dir, "bin"), "Res.dll", SearchOption.AllDirectories).Single()));

            using var service = new CompilerService(new CompilerOptions { ProjectPath = csproj, Evaluator = new MSBuildProjectEvaluator() });
            var first = await service.InitializeAsync();
            T.Check(first.Succeeded, "in-process compile: " + first);
            var inProcess = new LoadedImage(first.Image!);
            var names = built.Assembly.GetManifestResourceNames().OrderBy(n => n, StringComparer.Ordinal).ToArray();
            T.Check(names.Length == 3 && names.Contains("custom.name.txt") && names.Contains("Res.Root.Strings.resources"), "the real build embeds the expected names: " + string.Join(", ", names));
            T.Equal(string.Join("|", names), string.Join("|", inProcess.Assembly.GetManifestResourceNames().OrderBy(n => n, StringComparer.Ordinal)), "same resource names as dotnet build");
            foreach (var name in names)
                T.Check(built.Resource(name)!.SequenceEqual(inProcess.Resource(name)!), "same bytes for " + name);
            var resources = new System.Resources.ResourceManager("Res.Root.Strings", inProcess.Assembly);
            T.Equal("World", resources.GetString("Hello"), "the compiled .resx is readable through ResourceManager");

            // editing the resx regenerates the .resources: one re-evaluation, then a complete image with the new string
            File.WriteAllText(Path.Combine(dir, "Strings.resx"), File.ReadAllText(Path.Combine(dir, "Strings.resx")).Replace("World", "Iron"));
            var edit = await service.CompileAsync(new[] { Path.Combine(dir, "Strings.resx") });
            T.Equal(CompileKind.Structural, edit.Kind, "an edited resx is structural: " + edit.Reason);
            T.Equal("Iron", new System.Resources.ResourceManager("Res.Root.Strings", new LoadedImage(edit.Image!).Assembly).GetString("Hello"), "the new image has the new string");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    private static AssemblyImage ImageOf(string path)
    {
        var bytes = File.ReadAllBytes(path);
        using var reader = new PEReader(new MemoryStream(bytes));
        var metadata = reader.GetMetadataReader();
        return new AssemblyImage { AssemblyName = Path.GetFileNameWithoutExtension(path), Assembly = bytes, Pdb = Array.Empty<byte>(), Mvid = metadata.GetGuid(metadata.GetModuleDefinition().Mvid) };
    }

    // ----- compile cache -----------------------------------------------------------------------------------------------------------------

    public static async Task CompileCache()
    {
        var cache = Path.Combine(Path.GetTempPath(), "iron-compile-cache-" + Guid.NewGuid().ToString("N"));
        var scratch = Path.Combine(Path.GetTempPath(), "iron-compile-refs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            using var project = new TempProject(CoreFiles(), o => WithCache(o, cache), new DeclOnlyGenerator(), new BodyReadingGenerator());
            int Entries() => Directory.Exists(cache) ? Directory.EnumerateFiles(cache, "*.ircc").Count() : 0;
            async Task<CompileResult> Start(CompilerOptions? options = null)
            {
                using var service = new CompilerService(options ?? project.Options);
                return await service.InitializeAsync();
            }
            bool Hit(CompileResult r) => r.Reason == "restored from the compile cache";

            var runs = BodyReadingGenerator.Runs;
            var cold = await project.Service.InitializeAsync();
            T.Check(cold.Succeeded && !Hit(cold), "the first start compiles: " + cold);
            T.Equal(runs + 1, BodyReadingGenerator.Runs, "and runs the generators");
            T.Equal(1, Entries(), "and stores its image");

            // An unchanged project starts from the cache: no generator, no emit, the very same image.
            runs = BodyReadingGenerator.Runs;
            using var warm = new CompilerService(project.Options);
            var hit = await warm.InitializeAsync();
            T.Check(Hit(hit), "an unchanged project is restored from the cache: " + hit);
            T.Equal(runs, BodyReadingGenerator.Runs, "no generator ran");
            T.Check(hit.Image!.Assembly.SequenceEqual(cold.Image!.Assembly) && hit.Image.Mvid == cold.Image.Mvid, "the image is the one compiled before");
            T.Check(hit.Stage("emit") == 0 && hit.Stage("generators") == 0, "neither generators nor the emitter ran");
            T.Log($"cold {cold.TotalMilliseconds:0} ms, from the cache {hit.TotalMilliseconds:0} ms");
            T.Check(hit.TotalMilliseconds + 150 < cold.TotalMilliseconds, "restoring is faster than compiling (the fixture's slow generator alone is 250 ms)");

            // The restored state is a real baseline: deltas apply to the cached image, and a later structural compile regenerates.
            var image = new LoadedImage(hit.Image!);
            project.Write("C.cs", Value(7));
            var delta = await warm.CompileAsync(new[] { project.Abs("C.cs") });
            T.Equal(CompileKind.Delta, delta.Kind, "a body edit after a cache start is a delta: " + delta.Reason);
            image.Apply(delta.Delta!);
            T.Equal(7, image.Call("N.C", "Value"), "applied to the cached image");
            var structural = await warm.RequestStructuralAsync();
            T.Equal(CompileKind.Structural, structural.Kind, "forced structural after a cache start: " + structural.Reason);
            T.Equal(runs + 1, BodyReadingGenerator.Runs, "generators run when a structural compile needs them");
            T.Equal(7, new LoadedImage(structural.Image!).Call("N.C", "Value"), "and the new image has every edit");
            T.Equal(2, Entries(), "the new image is stored too");

            // Every kind of input change is a miss (the text on disk is Value(7) now).
            var edited = await Start();
            T.Check(Hit(edited) && edited.Image!.Mvid == structural.Image!.Mvid, "the edited sources hit the entry the structural compile stored, not the old image");
            project.Write("C.cs", Value(8));
            T.Check(!Hit(await Start()), "a changed source is a miss");
            project.Write("C.cs", Core);
            T.Check(Hit(await Start()), "the original sources hit the original entry again");
            project.Defines.Add("CACHE_TEST_DEFINE");
            T.Check(!Hit(await Start()), "a changed define is a miss");
            project.Defines.Remove("CACHE_TEST_DEFINE");
            project.Write("data.bin", "one");
            project.Resources["Fixture.data.bin"] = "data.bin";
            T.Check(!Hit(await Start()), "an added resource is a miss");
            project.Write("data.bin", "two");
            var resourceTwo = await Start();
            T.Check(!Hit(resourceTwo), "a changed resource is a miss");
            T.Equal("two", System.Text.Encoding.UTF8.GetString(new LoadedImage(resourceTwo.Image!).Resource("Fixture.data.bin")!), "and the image has the changed resource");
            project.Resources.Clear();
            T.Check(!Hit(await Start(WithCache(project.Options, cache, 64L * 1024 * 1024, new BodyReadingGenerator()))), "a different generator set is a miss");
            project.ExtraReferences.Add(typeof(Microsoft.CodeAnalysis.Compilation).Assembly.Location);
            T.Check(!Hit(await Start()), "another reference is a miss");
            project.ExtraReferences.Clear();
            T.Check(Hit(await Start()), "with the original inputs back, the original entry hits");

            // A reference file replaced in place (same path) changes the key: the content is hashed, not the name or the date.
            var reference = Path.Combine(scratch, "Ref.dll");
            var framework = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
            File.Copy(Path.Combine(framework, "System.Collections.dll"), reference);
            project.ExtraReferences.Add(reference);
            T.Check(!Hit(await Start()), "first compile against the reference file");
            T.Check(Hit(await Start()), "unchanged reference file hits");
            File.Copy(Path.Combine(framework, "System.Linq.dll"), reference, overwrite: true);
            File.SetLastWriteTimeUtc(reference, File.GetLastWriteTimeUtc(Path.Combine(framework, "System.Collections.dll")));
            T.Check(!Hit(await Start()), "a reference replaced with different content (same name, same date) is a miss");

            // A damaged entry is never served: every entry is corrupted, the project still starts, and rewrites a good entry.
            foreach (var file in Directory.EnumerateFiles(cache, "*.ircc"))
            {
                var bytes = File.ReadAllBytes(file);
                bytes[bytes.Length / 2] ^= 0xFF;
                File.WriteAllBytes(file, bytes);
            }
            project.ExtraReferences.Clear();
            var recovered = await Start();
            T.Check(recovered.Succeeded && !Hit(recovered), "a corrupted entry is a miss, not an error: " + recovered);
            T.Check(Hit(await Start()), "and the recompile replaced it with a good one");
            foreach (var file in Directory.EnumerateFiles(cache, "*.ircc")) File.WriteAllBytes(file, new byte[] { 1, 2, 3 });
            T.Check(!Hit(await Start()), "a truncated entry is a miss");
        }
        finally
        {
            try { Directory.Delete(cache, true); } catch (IOException) { }
            try { Directory.Delete(scratch, true); } catch (IOException) { }
        }
    }

    private sealed class ThrowingGenerator : Microsoft.CodeAnalysis.ISourceGenerator
    {
        public void Initialize(Microsoft.CodeAnalysis.GeneratorInitializationContext context) { }
        public void Execute(Microsoft.CodeAnalysis.GeneratorExecutionContext context) => throw new InvalidOperationException("generator failure for the test");
    }

    /// <summary>A compile in which a generator failed produced an incomplete assembly: it is used for this run but never kept for the next start.</summary>
    public static async Task CompileCacheSkipsFailedGenerators()
    {
        var cache = Path.Combine(Path.GetTempPath(), "iron-compile-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var project = new TempProject(CoreFiles(), o => WithCache(o, cache), new ThrowingGenerator());
            var first = await project.Service.InitializeAsync();
            T.Check(first.Succeeded, "the compile still succeeds: " + first);
            T.Check(first.Diagnostics.Any(d => d.Id == "ZHR0002"), "and reports the generator failure");
            T.Equal(0, Directory.Exists(cache) ? Directory.EnumerateFiles(cache, "*.ircc").Count() : 0, "an image built with a failed generator is not cached");
        }
        finally { try { Directory.Delete(cache, true); } catch (IOException) { } }
    }

    public static async Task CompileCacheIsBounded()
    {
        var cache = Path.Combine(Path.GetTempPath(), "iron-compile-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var project = new TempProject(CoreFiles(), o => WithCache(o, cache));
            async Task<CompileResult> Start(int version, long limit)
            {
                project.Write("C.cs", Value(version));
                using var service = new CompilerService(WithCache(project.Options, cache, limit));
                return await service.InitializeAsync();
            }
            long Size() => Directory.EnumerateFiles(cache, "*.ircc").Sum(f => new FileInfo(f).Length);
            await Start(1, long.MaxValue);
            var entry = Size();
            var limit = entry * 5 / 2; // room for two entries
            for (var version = 2; version <= 6; version++)
            {
                await Start(version, limit);
                File.SetLastWriteTimeUtc(Directory.EnumerateFiles(cache, "*.ircc").OrderBy(File.GetLastWriteTimeUtc).Last(), DateTime.UtcNow.AddMinutes(version)); // distinct ages on coarse clocks
                T.Check(Size() <= limit, $"the cache stays within its limit after version {version}: {Size()} <= {limit}");
            }
            T.Check(Directory.EnumerateFiles(cache, "*.ircc").Count() == 2, "the two newest entries are kept");
            project.Write("C.cs", Value(6));
            using (var service = new CompilerService(WithCache(project.Options, cache, limit)))
                T.Equal("restored from the compile cache", (await service.InitializeAsync()).Reason, "the newest entry survived the trim");
            project.Write("C.cs", Value(1));
            using (var service = new CompilerService(WithCache(project.Options, cache, limit)))
                T.Check((await service.InitializeAsync()).Reason != "restored from the compile cache", "the oldest entry was evicted");
        }
        finally { try { Directory.Delete(cache, true); } catch (IOException) { } }
    }
}
