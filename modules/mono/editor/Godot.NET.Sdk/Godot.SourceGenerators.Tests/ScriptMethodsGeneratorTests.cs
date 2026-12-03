using System.Threading.Tasks;
using Xunit;

namespace Godot.SourceGenerators.Tests;

public class ScriptMethodsGeneratorTests
{
    [Fact]
    public async Task Methods()
    {
        await CSharpSourceGeneratorVerifier<ScriptMethodsGenerator>.Verify(
            "Methods.cs",
            "Methods_ScriptMethods.generated.cs"
        );
    }

    [Fact]
    public async Task ScriptBoilerplate()
    {
        await CSharpSourceGeneratorVerifier<ScriptMethodsGenerator>.Verify(
            "ScriptBoilerplate.cs",
            "ScriptBoilerplate_ScriptMethods.generated.cs", "OuterClass.NestedClass_ScriptMethods.generated.cs"
        );
    }

    [Fact]
    public async Task RpcMethods()
    {
        // Godot calls (Callable, signals, Call()) of Iron networking RPCs go through RpcRuntime.TryCall.
        await CSharpSourceGeneratorVerifier<ScriptMethodsGenerator>.Verify(
            "RpcMethods.cs",
            "RpcMethods_ScriptMethods.generated.cs"
        );
    }
}
