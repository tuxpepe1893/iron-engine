using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Godot.SourceGenerators.Tests;

/// <summary>
/// User code that uses C# 14/15 syntax (the <c>field</c> keyword, extension blocks, partial properties, null-conditional
/// assignment) must compile with the generators and analyzers that are built against Roslyn 3.11.
/// </summary>
public class ModernCSharpSyntaxTests
{
    private static readonly Lazy<MetadataReference[]> References = new(() =>
    {
        var trusted = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "").Split(Path.PathSeparator)
            .Where(path => Path.GetFileName(path) is { } name && name.StartsWith("System.", StringComparison.Ordinal) ||
                           Path.GetFileName(path) is "mscorlib.dll" or "netstandard.dll")
            .Select(path => MetadataReference.CreateFromFile(path));
        return trusted.Concat(new[]
        {
            Constants.GodotSharpAssembly.CreateMetadataReference(),
            MetadataReference.CreateFromFile(Path.Combine(Constants.ExecutingAssemblyPath, "Iron.Networking.dll")),
        }).ToArray();
    });

    // Godot.NET.Sdk's Sdk.targets enables interceptors for the namespace the networking generator emits into.
    private static readonly CSharpParseOptions ParseOptions = new CSharpParseOptions(LanguageVersion.Preview)
        .WithFeatures(new[] { new KeyValuePair<string, string>("InterceptorsNamespaces", "Iron.Networking.Generated") });

    private static CSharpCompilation CreateCompilation(string sourceFile)
    {
        var text = File.ReadAllText(Path.Combine(Constants.SourceFolderPath, sourceFile));
        var tree = CSharpSyntaxTree.ParseText(text, ParseOptions, sourceFile);
        return CSharpCompilation.Create("ModernSyntaxTest", new[] { tree }, References.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    }

    private static readonly Dictionary<string, string> BuildProperties = new()
    {
        ["build_property.GodotProjectDir"] = Constants.ExecutingAssemblyPath,
        ["build_property.GodotSourceGenerators"] = "",
    };

    private sealed class GlobalOptions(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value) => values.TryGetValue(key, out value);
    }

    private sealed class OptionsProvider(Dictionary<string, string> values) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new GlobalOptions(values);
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new GlobalOptions(new());
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => new GlobalOptions(new());
    }

    private static readonly ISourceGenerator[] ScriptGenerators =
    {
        new ScriptPathAttributeGenerator().AsSourceGenerator(),
        new ScriptPropertiesGenerator().AsSourceGenerator(),
        new ScriptPropertyDefValGenerator().AsSourceGenerator(),
        new ScriptMethodsGenerator().AsSourceGenerator(),
        new ScriptSignalsGenerator().AsSourceGenerator(),
        new ScriptSerializationGenerator().AsSourceGenerator(),
        new IronNetworkingGenerator().AsSourceGenerator(),
    };

    private static (Compilation Output, IReadOnlyList<Diagnostic> GeneratorDiagnostics, Dictionary<string, string> Sources) Generate(
        string sourceFile, params ISourceGenerator[] generators)
    {
        var compilation = CreateCompilation(sourceFile);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(generators,
            parseOptions: (CSharpParseOptions)compilation.SyntaxTrees.First().Options,
            optionsProvider: new OptionsProvider(BuildProperties));
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        var sources = driver.GetRunResult().Results.SelectMany(r => r.GeneratedSources)
            .ToDictionary(s => s.HintName, s => s.SourceText.ToString());
        return (output, diagnostics, sources);
    }

    private static string Describe(IEnumerable<Diagnostic> diagnostics) =>
        string.Join(System.Environment.NewLine, diagnostics.Select(d => d.ToString()));

    [Fact]
    public void SourceCompilesWithoutGenerators()
    {
        // Guards the test itself: the file must be valid C# for the compiler the tests run on.
        var diagnostics = CreateCompilation("ModernSyntax.cs").GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        // Only the members the generators supply (the Godot script boilerplate) may be missing.
        Assert.DoesNotContain(diagnostics, d => d.Id is "CS1002" or "CS1513" or "CS1519" or "CS8652" or "CS9260");
    }

    [Fact]
    public void ScriptGeneratorsRunWithoutErrors()
    {
        var (output, generatorDiagnostics, sources) = Generate("ModernSyntax.cs", ScriptGenerators);
        Assert.True(generatorDiagnostics.All(d => d.Severity != DiagnosticSeverity.Error),
            "Generator diagnostics:" + System.Environment.NewLine + Describe(generatorDiagnostics));
        var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "Compile errors after generation:" + System.Environment.NewLine + Describe(errors));

        Assert.Contains("ModernSyntax.ModernNode_ScriptProperties.generated.cs", sources.Keys);
        var properties = sources["ModernSyntax.ModernNode_ScriptProperties.generated.cs"];
        foreach (var exported in new[] { "Health", "Title", "Label", "Target" })
            Assert.Contains($"@{exported} = \"{exported}\";", properties);

        var methods = sources["ModernSyntax.ModernNode_ScriptMethods.generated.cs"];
        Assert.Contains("@Describe = \"Describe\";", methods);
        Assert.Contains("ModernSyntax.ModernNode_ScriptSignals.generated.cs", sources.Keys);
    }

    [Fact]
    public void NetworkingGeneratorHandlesModernSyntax()
    {
        var (output, generatorDiagnostics, sources) = Generate("ModernSyntax.cs", ScriptGenerators);
        Assert.True(generatorDiagnostics.All(d => d.Severity != DiagnosticSeverity.Error),
            "Generator diagnostics:" + System.Environment.NewLine + Describe(generatorDiagnostics));
        Assert.Contains("IronNetworking.generated.cs", sources.Keys);
        var generated = sources["IronNetworking.generated.cs"];
        // Both [Sync] members (one with the field keyword, one a partial property) and both RPCs are registered. All the script
        // generators run (the user code uses the signal names they emit) and the output must compile without any error.
        Assert.Contains("SyncMember<global::ModernSyntax.ModernNetwork, int>(\"Score\"", generated);
        Assert.Contains("SyncMember<global::ModernSyntax.ModernNetwork, float>(\"Speed\"", generated);
        Assert.Contains("typeof(global::ModernSyntax.ModernNetwork), \"Announce\"", generated);
        Assert.Contains("typeof(global::ModernSyntax.ModernNetwork), \"Report\"", generated);
        var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "Compile errors after generation:" + System.Environment.NewLine + Describe(errors));
    }

    [Fact]
    public async Task AnalyzersDoNotThrowOnModernSyntax()
    {
        var (output, _, _) = Generate("ModernSyntax.cs", ScriptGenerators);
        var analyzers = ImmutableArrayOf(new DiagnosticAnalyzer[]
        {
            new MustBeVariantAnalyzer(),
            new GlobalClassAnalyzer(),
            new ClassPartialModifierAnalyzer(),
        });
        var withAnalyzers = output.WithAnalyzers(analyzers, new AnalyzerOptions(default));
        var diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync();
        // AD0001 is an analyzer exception; GD* are the engine's own rules and must not fire on valid code.
        Assert.True(diagnostics.All(d => d.Id != "AD0001"), "Analyzer exceptions:" + System.Environment.NewLine + Describe(diagnostics.Where(d => d.Id == "AD0001")));
        Assert.True(diagnostics.All(d => !d.Id.StartsWith("GD", StringComparison.Ordinal) || d.Severity < DiagnosticSeverity.Error),
            Describe(diagnostics));
    }

    private static System.Collections.Immutable.ImmutableArray<DiagnosticAnalyzer> ImmutableArrayOf(DiagnosticAnalyzer[] analyzers) =>
        System.Collections.Immutable.ImmutableArray.Create(analyzers);
}
