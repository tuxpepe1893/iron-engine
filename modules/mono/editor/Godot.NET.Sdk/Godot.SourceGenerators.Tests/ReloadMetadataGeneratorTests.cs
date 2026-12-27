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
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new ReloadMetadataGenerator().AsSourceGenerator());
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        var generated = output.SyntaxTrees.Where(t => t.FilePath.EndsWith("IronReloadDefaults.g.cs")).Select(t => t.ToString()).SingleOrDefault() ?? "";
        return (output, generated, user);
    }

    [Fact]
    public void ImplicitOperatorsDoNotProduceAttributeArguments()
    {
        var (output, generated, _) = Run("public class Path { public static implicit operator Path(string value) => new Path(); } public class C { Path p = \"test\"; int n = 4; }");
        Assert.DoesNotContain("\"p\",", generated);
        Assert.Contains("\"n\", (int)4", generated);
        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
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

    [Fact]
    public void NullableInitializersUseBoxedUnderlyingConstants()
    {
        var (output, _, _) = Run("""
            public class C
            {
                public int? Optional { get; set; } = 8;
                public byte? B = 42;
                public float? F = 2;
                public bool? Flag = false;
                public int? Empty = null;
                public decimal? Unsupported = 10;
            }
            """);
        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        var defaults = output.Assembly.GetAttributes()
            .Where(a => a.AttributeClass?.Name == "ReloadFieldDefaultAttribute")
            .ToDictionary(a => (string)a.ConstructorArguments[1].Value!, a => a.ConstructorArguments[2].Value);
        Assert.Equal(8, defaults["<Optional>k__BackingField"]);
        Assert.Equal((byte)42, defaults["B"]);
        Assert.Equal(2f, defaults["F"]);
        Assert.Equal(false, defaults["Flag"]);
        Assert.Null(defaults["Empty"]);
        Assert.DoesNotContain("Unsupported", defaults.Keys);
    }

    [Fact]
    public void FloatingPointDefaultsKeepTheirValuesAndTypes()
    {
        var (output, _, _) = Run("""
            public class C
            {
                public float A = float.PositiveInfinity;
                public double B = double.NegativeInfinity;
                public float C1 = float.NaN;
                public double D { get; set; } = double.NaN;
                public double E = float.NegativeInfinity;
                public double F = double.PositiveInfinity;
                public float G = 1.25f;
                public double H = 0.1f;
            }
            """);
        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        var defaults = output.Assembly.GetAttributes()
            .Where(a => a.AttributeClass?.Name == "ReloadFieldDefaultAttribute")
            .ToDictionary(a => (string)a.ConstructorArguments[1].Value!, a => a.ConstructorArguments[2].Value);
        Assert.Equal(float.PositiveInfinity, defaults["A"]);
        Assert.Equal(double.NegativeInfinity, defaults["B"]);
        Assert.Equal(float.NaN, defaults["C1"]);
        Assert.Equal(double.NaN, defaults["<D>k__BackingField"]);
        Assert.Equal(double.NegativeInfinity, defaults["E"]);
        Assert.Equal(double.PositiveInfinity, defaults["F"]);
        Assert.Equal(1.25f, defaults["G"]);
        Assert.Equal((double)0.1f, defaults["H"]);
    }

    [Fact]
    public void PositionalRecordParametersGetDescriptors()
    {
        // Ported from s&box's AddedRecordParameterDefault, AddedRecordStructParameterDefault and AddedRecordParameterWithoutDefault.
        var (output, generated, _) = Run("""
            public record Inner(int A, int B = 2, string C = "c");
            public record struct Pair(int A, int B = 3);
            public record Derived(int A, int D = 4) : Inner(A);
            public record Explicit(int X) { public int X { get; init; } = 9; }
            """);
        Assert.Contains("\"Inner\", \"<B>k__BackingField\", (int)2", generated);
        Assert.Contains("\"Inner\", \"<C>k__BackingField\", (string)\"c\"", generated);
        Assert.Contains("\"Inner\", \"<A>k__BackingField\", null", generated);
        Assert.Contains("\"Pair\", \"<B>k__BackingField\", (int)3", generated);
        Assert.Contains("\"Derived\", \"<D>k__BackingField\", (int)4", generated);
        // A parameter that only forwards to an inherited property, or whose property the record declares itself, adds no field.
        Assert.DoesNotContain("\"Derived\", \"<A>k__BackingField\"", generated);
        Assert.Contains("\"Explicit\", \"<X>k__BackingField\", (int)9", generated);
        Assert.DoesNotContain("\"Explicit\", \"<X>k__BackingField\", null", generated);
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
