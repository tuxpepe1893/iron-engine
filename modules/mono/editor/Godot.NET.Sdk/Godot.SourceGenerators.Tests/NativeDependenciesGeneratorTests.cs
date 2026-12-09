using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Godot.SourceGenerators.Tests;

// NativeDependenciesGenerator.TreesBound is a process-wide counter: tests that run that generator must not run in parallel.
[Collection("NativeDependenciesGenerator")]
public class NativeDependenciesGeneratorTests
{
    private const string Player = """
        using Godot;
        public partial class Player : Node3D
        {
            public override void _Ready()
            {
                var sprite = GetNode<Sprite2D>("Sprite");
                var scene = ResourceLoader.Load("res://levels/one.tscn");
            }
        }
        """;

    private const string Other = """
        using Godot;
        public class Spawner
        {
            public object Make() => ClassDB.Instantiate("Timer");
            public object Make(string name) => ClassDB.Instantiate(name);
        }
        """;

    private sealed class Options(Dictionary<string, string> values) : AnalyzerConfigOptionsProvider
    {
        private sealed class Set(Dictionary<string, string> values) : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, out string value) => values.TryGetValue(key, out value!);
        }

        public override AnalyzerConfigOptions GlobalOptions { get; } = new Set(values);
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new Set(new());
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => new Set(new());
    }

    private static CSharpCompilation Compile(params string[] sources) => CSharpCompilation.Create("Test",
        sources.Select((text, i) => CSharpSyntaxTree.ParseText(text, path: $"File{i}.cs")),
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal)) // the framework only: other assemblies need a native dependency manifest
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .Append(MetadataReference.CreateFromFile(Constants.GodotSharpAssembly.Location)),
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    private static GeneratorDriver CreateDriver(Dictionary<string, string>? properties = null) => CSharpGeneratorDriver.Create(
        new[] { new NativeDependenciesGenerator().AsSourceGenerator() }, optionsProvider: new Options(properties ?? new()),
        driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));

    private static string[] Metadata(GeneratorDriver driver) => driver.GetRunResult().GeneratedTrees.Single().ToString()
        .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).ToArray();

    [Fact]
    public void ReportsNativeClassesAndResources()
    {
        var driver = CreateDriver().RunGenerators(Compile(Player, Other));
        var metadata = Metadata(driver);
        Assert.Contains("[assembly:global::System.Reflection.AssemblyMetadataAttribute(\"Iron.NativeDependencies.Version\", \"1\")]", metadata);
        foreach (var native in new[] { "Node3D", "Sprite2D", "Timer", "Node", "Object", "ResourceLoader" })
            Assert.Contains($"[assembly:global::System.Reflection.AssemblyMetadataAttribute(\"Iron.NativeDependencies.Class\", \"{native}\")]", metadata);
        Assert.Contains("[assembly:global::System.Reflection.AssemblyMetadataAttribute(\"Iron.NativeDependencies.Resource\", \"res://levels/one.tscn\")]", metadata);
        Assert.Contains("[assembly:global::System.Reflection.AssemblyMetadataAttribute(\"Iron.NativeDependencies.Unresolved\", \"Dynamic ClassDB.Instantiate class name\")]", metadata);
        Assert.Single(metadata, line => line.Contains("Iron.NativeDependencies.Unresolved"));
    }

    [Fact]
    public void ToolsProjectsGenerateNothing()
    {
        var driver = CreateDriver(new() { ["build_property.IsGodotToolsProject"] = "true" }).RunGenerators(Compile(Player));
        Assert.Empty(driver.GetRunResult().GeneratedTrees);
    }

    private static string[] Fresh(Compilation compilation) => Metadata(CreateDriver().RunGenerators(compilation));

    private static Compilation Replace(Compilation compilation, int index, string text) =>
        compilation.ReplaceSyntaxTree(compilation.SyntaxTrees.ElementAt(index), CSharpSyntaxTree.ParseText(text, path: $"File{index}.cs"));

    [Fact]
    public void ABodyEditBindsOnlyTheEditedTree()
    {
        var compilation = Compile(Player, Other);
        var bound = NativeDependenciesGenerator.TreesBound;
        var driver = CreateDriver().RunGenerators(compilation);
        Assert.Equal(2, NativeDependenciesGenerator.TreesBound - bound);

        bound = NativeDependenciesGenerator.TreesBound;
        driver = driver.RunGenerators(compilation);
        Assert.Equal(0, NativeDependenciesGenerator.TreesBound - bound);

        // A body edit that starts to use another native class.
        var edited = Replace(compilation, 0, Player.Replace("GetNode<Sprite2D>", "GetNode<AudioStreamPlayer>"));
        driver = driver.RunGenerators(edited);
        Assert.Equal(1, NativeDependenciesGenerator.TreesBound - bound);
        var metadata = Metadata(driver);
        Assert.Contains(metadata, line => line.Contains("\"AudioStreamPlayer\""));
        Assert.DoesNotContain(metadata, line => line.Contains("\"Sprite2D\""));
        Assert.Contains(metadata, line => line.Contains("\"Timer\""));
        Assert.Equal(Fresh(edited), metadata);
    }

    [Fact]
    public void AnEditThatChangesNothingKeepsTheOutput()
    {
        var compilation = Compile(Player, Other);
        var driver = CreateDriver().RunGenerators(compilation);
        var before = Metadata(driver);
        driver = driver.RunGenerators(Replace(compilation, 1, Other + "\n// a comment"));
        Assert.Equal(before, Metadata(driver));
        // The pipeline sees equal facts, so the source output does not run again.
        var reasons = driver.GetRunResult().Results.Single().TrackedOutputSteps.Values.SelectMany(steps => steps).SelectMany(step => step.Outputs).Select(output => output.Reason);
        Assert.All(reasons, reason => Assert.True(reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged, reason.ToString()));
    }

    [Fact]
    public void ADeclarationEditBindsEveryTreeAgain()
    {
        // Spawner's result depends on what Level derives from, which is declared in another file.
        const string user = "public class Spawner { public object Make() => new Level(); }";
        const string level = "using Godot; public class Level : Node3D { }";
        var compilation = Compile(user, level);
        var driver = CreateDriver().RunGenerators(compilation);
        Assert.Contains(Metadata(driver), line => line.Contains("\"Node3D\""));

        var bound = NativeDependenciesGenerator.TreesBound;
        var edited = Replace(compilation, 1, level.Replace("Node3D", "Sprite2D"));
        driver = driver.RunGenerators(edited);
        Assert.Equal(2, NativeDependenciesGenerator.TreesBound - bound);
        var metadata = Metadata(driver);
        Assert.Contains(metadata, line => line.Contains("\"Sprite2D\""));
        Assert.DoesNotContain(metadata, line => line.Contains("\"Node3D\""));
        Assert.Equal(Fresh(edited), metadata);
    }

    [Fact]
    public void ARemovedAndAnAddedTreeAreHandled()
    {
        var compilation = Compile(Player, Other);
        var driver = CreateDriver().RunGenerators(compilation);
        var added = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("using Godot; class Extra { Camera3D Camera; }", path: "Extra.cs"));
        driver = driver.RunGenerators(added);
        Assert.Contains(Metadata(driver), line => line.Contains("\"Camera3D\""));
        Assert.Equal(Fresh(added), Metadata(driver));
        var removed = added.RemoveSyntaxTrees(added.SyntaxTrees.ElementAt(1));
        driver = driver.RunGenerators(removed);
        Assert.DoesNotContain(Metadata(driver), line => line.Contains("\"Timer\""));
        Assert.Equal(Fresh(removed), Metadata(driver));
    }
}
