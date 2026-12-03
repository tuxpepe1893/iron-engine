using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Godot.SourceGenerators.Tests;

public class ReloadMetadataGeneratorTests
{
    // The attribute types the generated code refers to (the real ones live in Iron.HotReload).
    private const string Attributes = """
        namespace Iron.HotReload
        {
            [System.AttributeUsage(System.AttributeTargets.Assembly, AllowMultiple = true)]
            public sealed class ReloadFieldDefaultAttribute(string declaringType, string field, object value) : System.Attribute { }
            [System.AttributeUsage(System.AttributeTargets.Assembly, AllowMultiple = true)]
            public sealed class ReloadSafeTypeInitializerAttribute(string type) : System.Attribute { }
            [System.AttributeUsage(System.AttributeTargets.Assembly, AllowMultiple = true)]
            public sealed class ReloadLambdaOwnerAttribute(string type, string method, string hash) : System.Attribute { }
            [System.AttributeUsage(System.AttributeTargets.Assembly, AllowMultiple = true)]
            public sealed class ReloadStateMachineLayoutAttribute(string type, string method, string hash) : System.Attribute { }
        }
        """;

    private static (Compilation Output, string Generated, SyntaxTree User) Run(string source)
    {
        var user = CSharpSyntaxTree.ParseText(source, path: "scripts/Broken.cs");
        var compilation = CSharpCompilation.Create("Test",
            new[] { user, CSharpSyntaxTree.ParseText(Attributes, path: "Attributes.cs") },
            new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new ReloadMetadataGenerator());
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        var generated = output.SyntaxTrees.Where(t => t.FilePath.EndsWith("IronReloadDefaults.g.cs")).Select(t => t.ToString()).SingleOrDefault() ?? "";
        return (output, generated, user);
    }

    [Fact]
    public void ValidInitializersGetDescriptors()
    {
        var (output, generated, _) = Run("public class C { int x = 5; byte b = 7; string s = \"a\"; float f = 1; }");
        Assert.Contains("\"x\", (int)5", generated);
        Assert.Contains("\"b\", (byte)7", generated);
        Assert.Contains("\"s\", (string)\"a\"", generated);
        Assert.Contains("\"f\", (float)1", generated);
        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("public class Broken { int x = \"s\"; }")]
    [InlineData("public class Broken { string s = 5; }")]
    [InlineData("public class Broken { int P { get; set; } = \"s\"; }")]
    [InlineData("public class Broken { Missing m = 5; }")]
    public void ErrorsInInitializersAreReportedInTheUsersFile(string source)
    {
        var (output, generated, user) = Run(source);
        var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.NotEmpty(errors);
        Assert.All(errors, error => Assert.Same(user, error.Location.SourceTree));
        Assert.DoesNotContain("ReloadFieldDefaultAttribute(", generated);
    }
}
