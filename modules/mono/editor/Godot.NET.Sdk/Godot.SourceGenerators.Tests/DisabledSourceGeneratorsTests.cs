using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Godot.SourceGenerators.Tests;

public class DisabledSourceGeneratorsTests
{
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

    /// <summary>
    /// Run ScriptPathAttributeGenerator without a GodotProjectDir: it throws (CS8785) unless the build properties
    /// disable it.
    /// </summary>
    private static ImmutableArray<Diagnostic> RunScriptPathGenerator(Dictionary<string, string> properties)
    {
        var compilation = CSharpCompilation.Create("Test",
            new[] { CSharpSyntaxTree.ParseText("public partial class Node3D : Godot.Node3D { }") },
            new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location), MetadataReference.CreateFromFile(Constants.GodotSharpAssembly.Location) },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var options = new OptionsProvider(properties.ToDictionary(p => "build_property." + p.Key, p => p.Value));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new[] { new ScriptPathAttributeGenerator().AsSourceGenerator() }, optionsProvider: options);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);
        return diagnostics;
    }

    [Fact]
    public void RunsWhenNotListed()
    {
        var diagnostics = RunScriptPathGenerator(new() { ["GodotDisabledSourceGenerators"] = "ScriptMethods" });
        Assert.Contains(diagnostics, d => d.Id == "CS8785");
    }

    [Theory]
    // What the .editorconfig delivers for "ScriptMethods;ScriptPathAttribute": everything after ';' is a comment.
    [InlineData("ScriptMethods", "ScriptMethods,ScriptPathAttribute")]
    [InlineData("ScriptPathAttribute", "")]
    [InlineData("ScriptMethods;ScriptPathAttribute", "")]
    [InlineData("ScriptMethods, ScriptPathAttribute", "")]
    [InlineData("ScriptMethods ScriptPathAttribute", "")]
    [InlineData("", " ScriptSignals , ScriptPathAttribute ")]
    public void EveryListedGeneratorIsDisabled(string disabled, string disabledList)
    {
        var diagnostics = RunScriptPathGenerator(new()
        {
            ["GodotDisabledSourceGenerators"] = disabled,
            ["GodotDisabledSourceGeneratorsList"] = disabledList,
        });
        Assert.DoesNotContain(diagnostics, d => d.Id == "CS8785");
    }

    [Fact]
    public void NamesMatchExactly()
    {
        var diagnostics = RunScriptPathGenerator(new() { ["GodotDisabledSourceGeneratorsList"] = "ScriptPath,ScriptPathAttributes" });
        Assert.Contains(diagnostics, d => d.Id == "CS8785");
    }
}
