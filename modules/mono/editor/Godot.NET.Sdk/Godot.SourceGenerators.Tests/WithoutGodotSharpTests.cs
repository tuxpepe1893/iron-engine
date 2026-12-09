using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Godot.SourceGenerators.Tests;

/// <summary>
/// A project can use the Godot.SourceGenerators package without referencing GodotSharp (the networking library does).
/// Every analyzer and generator must then do nothing, without an analyzer exception (AD0001) and without generated code
/// that needs GodotSharp (GitHub issue #215).
/// </summary>
// NativeDependenciesGenerator.TreesBound is a process-wide counter: tests that run that generator must not run in parallel.
[Collection("NativeDependenciesGenerator")]
public class WithoutGodotSharpTests
{
    private const string Source = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;

        namespace NoGodot;

        // Names that the Godot generators look for: none of these derive from Godot.GodotObject.
        [AttributeUsage(AttributeTargets.All)]
        public sealed class ExportAttribute : Attribute { }

        public partial class Node3D { }

        public class Player : Node3D
        {
            [Export] public int Health { get; set; }

            public List<int> Scores { get; } = new();

            public static async Task<int> RunAsync() => await Task.FromResult(1);

            public Dictionary<string, List<int>> Index() => new() { ["a"] = new List<int> { 1 } };
        }

        public class Outer
        {
            public class Inner<T> { public T? Value; }
        }
        """;

    private static readonly Lazy<MetadataReference[]> References = new(() =>
        ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "").Split(Path.PathSeparator)
            .Where(path => Path.GetFileName(path) is { } name && name.StartsWith("System.", StringComparison.Ordinal) ||
                           Path.GetFileName(path) is "mscorlib.dll" or "netstandard.dll")
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToArray());

    private sealed class GlobalOptions(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) => values.TryGetValue(key, out value);
    }

    private sealed class OptionsProvider(Dictionary<string, string> values) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new GlobalOptions(values);
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new GlobalOptions(new());
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => new GlobalOptions(new());
    }

    private static CSharpCompilation CreateCompilation() =>
        CSharpCompilation.Create("NoGodotTest",
            new[] { CSharpSyntaxTree.ParseText(Source, new CSharpParseOptions(LanguageVersion.Preview)) },
            References.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    private static IEnumerable<Type> ShippedTypes() => typeof(MustBeVariantAnalyzer).Assembly.GetTypes().Where(t => !t.IsAbstract);

    private static ImmutableArray<ISourceGenerator> CreateGenerators()
    {
        var generators = new List<ISourceGenerator>();
        foreach (var type in ShippedTypes().Where(t => t.GetCustomAttributes(typeof(GeneratorAttribute), false).Length > 0))
        {
            var instance = Activator.CreateInstance(type);
            generators.Add(instance switch
            {
                ISourceGenerator generator => generator,
                IIncrementalGenerator incremental => incremental.AsSourceGenerator(),
                _ => throw new InvalidOperationException(type.FullName + " is not a generator."),
            });
        }
        return generators.ToImmutableArray();
    }

    private static ImmutableArray<DiagnosticAnalyzer> CreateAnalyzers() =>
        ShippedTypes().Where(t => typeof(DiagnosticAnalyzer).IsAssignableFrom(t) && t.GetCustomAttributes(typeof(DiagnosticAnalyzerAttribute), false).Length > 0)
            .Select(t => (DiagnosticAnalyzer)Activator.CreateInstance(t)!)
            .ToImmutableArray();

    private static string Describe(IEnumerable<Diagnostic> diagnostics) => string.Join(System.Environment.NewLine, diagnostics.Select(d => d.ToString()));

    [Fact]
    public void TheCompilationHasNoGodotTypes()
    {
        var compilation = CreateCompilation();
        Assert.Null(compilation.GetTypeByMetadataName("Godot.GodotObject"));
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        // The checks below must cover every shipped analyzer and generator, not a hand-written list.
        Assert.True(CreateGenerators().Length >= 8);
        Assert.True(CreateAnalyzers().Length >= 3);
    }

    [Fact]
    public async Task AnalyzersDoNothing()
    {
        var analyzers = CreateAnalyzers();
        var withAnalyzers = CreateCompilation().WithAnalyzers(analyzers, new AnalyzerOptions(default));
        var diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync();
        Assert.True(diagnostics.IsEmpty, "Unexpected analyzer diagnostics (AD0001 is an analyzer exception):" + System.Environment.NewLine + Describe(diagnostics));
    }

    [Fact]
    public void GeneratorsGenerateNothingThatNeedsGodotSharp()
    {
        // No GodotProjectDir either: ScriptPathAttributeGenerator throws (CS8785) when it runs without one.
        var options = new OptionsProvider(new() { ["build_property.GodotSourceGenerators"] = "" });
        GeneratorDriver driver = CSharpGeneratorDriver.Create(CreateGenerators(), optionsProvider: options,
            parseOptions: new CSharpParseOptions(LanguageVersion.Preview));
        driver = driver.RunGeneratorsAndUpdateCompilation(CreateCompilation(), out var output, out var generatorDiagnostics);

        Assert.True(generatorDiagnostics.IsEmpty, "Generator diagnostics:" + System.Environment.NewLine + Describe(generatorDiagnostics));
        var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "Compile errors after generation:" + System.Environment.NewLine + Describe(errors));

        var generated = driver.GetRunResult().GeneratedTrees.Select(t => Path.GetFileName(t.FilePath)).ToList();
        Assert.DoesNotContain(generated, name => name.StartsWith("GodotPlugins.Game", StringComparison.Ordinal));
        Assert.DoesNotContain(generated, name => name.Contains("_Script", StringComparison.Ordinal) || name.Contains("_TrampolineCollectorDispatch", StringComparison.Ordinal));
        Assert.DoesNotContain(driver.GetRunResult().GeneratedTrees, tree => tree.GetText().ToString().Contains("Godot.", StringComparison.Ordinal));
    }
}
