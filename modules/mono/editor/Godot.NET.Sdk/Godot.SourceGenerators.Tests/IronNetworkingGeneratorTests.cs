using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Godot.SourceGenerators.Tests;

public class IronNetworkingGeneratorTests
{
    private static (Compilation Output, string Generated) Run(string source)
    {
        var platform = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(System.IO.Path.PathSeparator)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path));
        var references = platform
            .Append(MetadataReference.CreateFromFile(Constants.GodotSharpAssembly.Location))
            .Append(MetadataReference.CreateFromFile(typeof(Iron.Networking.SyncAttribute).Assembly.Location));
        var compilation = CSharpCompilation.Create("Test", new[] { CSharpSyntaxTree.ParseText(source, path: "Game.cs") }, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new IronNetworkingGenerator().AsSourceGenerator());
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        var generated = output.SyntaxTrees.Where(t => t.FilePath.EndsWith("IronNetworking.generated.cs")).Select(t => t.ToString()).SingleOrDefault() ?? "";
        return (output, generated);
    }

    private static void AssertBuilds(Compilation output) =>
        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);

    [Fact]
    public void PlainNodesGetAFactory()
    {
        var (output, generated) = Run("""
            using Godot;
            public partial class Talker : Node3D { }
            public partial class Plain2D : Node2D { public Plain2D() { } }
            internal partial class Hidden : Node { }
            public static class Holder { public partial class Nested : Control { } }
            """);
        Assert.Contains("NetworkTypeRegistry.RegisterFactory(typeof(global::Talker), static () => new global::Talker());", generated);
        Assert.Contains("RegisterFactory(typeof(global::Plain2D), static () => new global::Plain2D());", generated);
        Assert.Contains("RegisterFactory(typeof(global::Hidden), static () => new global::Hidden());", generated);
        Assert.Contains("RegisterFactory(typeof(global::Holder.Nested), static () => new global::Holder.Nested());", generated);
        // A plain node is not a network type: it declares no synchronized members.
        Assert.DoesNotContain("RegisterType(typeof(global::Talker)", generated);
        AssertBuilds(output);
    }

    [Fact]
    public void TypesThatCannotBeCreatedAreSkipped()
    {
        var (output, generated) = Run("""
            using Godot;
            public abstract partial class Base : Node { }
            public partial class Generic<T> : Node { }
            public partial class NeedsArgument : Node { public NeedsArgument(int value) { } }
            public partial class PrivateConstructor : Node { private PrivateConstructor() { } }
            public partial class NotANode { }
            public partial class Holder { private partial class PrivateNested : Node { } }
            """);
        Assert.DoesNotContain("RegisterFactory", generated);
        AssertBuilds(output);
    }

    [Fact]
    public void NodesWithSyncMembersAreStillRegisteredWithTheirMembers()
    {
        var (output, generated) = Run("""
            using Godot;
            using Iron.Networking;
            public partial class Ball : Node3D { [Sync] public int Score { get; set; } }
            public partial class Child : Ball { }
            """);
        Assert.Contains("RegisterType(typeof(global::Ball)", generated);
        Assert.Contains("static () => new global::Ball()", generated);
        Assert.Contains("RegisterFactory(typeof(global::Child), static () => new global::Child());", generated);
        Assert.DoesNotContain("RegisterFactory(typeof(global::Ball)", generated);
        AssertBuilds(output);
    }
}
