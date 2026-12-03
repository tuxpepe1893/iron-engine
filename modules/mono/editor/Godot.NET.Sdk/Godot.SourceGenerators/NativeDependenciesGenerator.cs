using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Godot.SourceGenerators
{
    // Assembly metadata is consumed by the editor without loading or running game code.
    [Generator]
    public sealed class NativeDependenciesGenerator : ISourceGenerator
    {
        public const string VersionKey = "Iron.NativeDependencies.Version";
        public const string ClassKey = "Iron.NativeDependencies.Class";
        public const string ResourceKey = "Iron.NativeDependencies.Resource";
        public const string UnresolvedKey = "Iron.NativeDependencies.Unresolved";

        public void Initialize(GeneratorInitializationContext context) { }

        public void Execute(GeneratorExecutionContext context)
        {
            if (context.AnalyzerConfigOptions.GlobalOptions.TryGetValue("build_property.IsGodotToolsProject", out var tools)
                && string.Equals(tools, "true", StringComparison.OrdinalIgnoreCase))
                return;
            var classes = new SortedSet<string>(StringComparer.Ordinal);
            var resources = new SortedSet<string>(StringComparer.Ordinal);
            var unresolved = new SortedSet<string>(StringComparer.Ordinal);
            var seenTypes = System.Collections.Immutable.ImmutableHashSet.CreateBuilder<ITypeSymbol>(SymbolEqualityComparer.Default);

            void AddType(ITypeSymbol? type)
            {
                if (type is null || !seenTypes.Add(type)) return;
                if (type.TypeKind == TypeKind.Dynamic)
                    unresolved.Add("Dynamic dispatch requires native-class preservation");
                if (type is IArrayTypeSymbol array) AddType(array.ElementType);
                if (type is IPointerTypeSymbol pointer) AddType(pointer.PointedAtType);
                if (type is ITypeParameterSymbol parameter)
                    foreach (var constraint in parameter.ConstraintTypes) AddType(constraint);
                if (type is not INamedTypeSymbol named) return;
                foreach (var argument in named.TypeArguments) AddType(argument);
                AddType(named.BaseType);
                if (named.TypeKind != TypeKind.Class || named.ContainingAssembly?.Name != "GodotSharp"
                    || named.ContainingNamespace.ToDisplayString() != "Godot") return;
                // Godot's namespace also contains managed helpers. Singleton
                // facades expose their native wrapper through Singleton. Use
                // that public contract: referenced private fields may be absent
                // from Roslyn's imported metadata.
                if (named.IsStatic)
                {
                    foreach (var singleton in named.GetMembers("Singleton").OfType<IPropertySymbol>()) AddType(singleton.Type);
                    return;
                }
                bool nativeWrapper = named.Name == "GodotObject" || named.InheritsFrom("GodotSharp", GodotClasses.GodotObject);
                if (!nativeWrapper) return;
                string nativeName = named.Name;
                foreach (var attribute in named.GetAttributes())
                {
                    if (attribute.AttributeClass?.ToDisplayString() == "Godot.GodotClassNameAttribute"
                        && attribute.ConstructorArguments.Length == 1
                        && attribute.ConstructorArguments[0].Value is string name)
                        nativeName = name;
                }
                classes.Add(nativeName);
            }

            void AddSymbol(ISymbol? symbol)
            {
                if (symbol is null) return;
                AddType(symbol.ContainingType);
                switch (symbol)
                {
                    case ITypeSymbol type: AddType(type); break;
                    case IAliasSymbol alias: AddSymbol(alias.Target); break;
                    case IMethodSymbol method:
                        AddType(method.ReturnType);
                        foreach (var argument in method.TypeArguments) AddType(argument);
                        foreach (var parameter in method.Parameters) AddType(parameter.Type);
                        break;
                    case IPropertySymbol property: AddType(property.Type); break;
                    case IFieldSymbol field: AddType(field.Type); break;
                    case IEventSymbol signal: AddType(signal.Type); break;
                    case ILocalSymbol local: AddType(local.Type); break;
                    case IParameterSymbol parameter: AddType(parameter.Type); break;
                }
            }

            foreach (var reference in context.Compilation.References)
            {
                if (context.Compilation.GetAssemblyOrModuleSymbol(reference) is not IAssemblySymbol assembly) continue;
                if (assembly.Name == "GodotSharp" || assembly.Name == "GodotSharpEditor") continue;
                // Recognize framework assemblies by signed identity, not just their names.
                string token = string.Concat(assembly.Identity.PublicKeyToken.Select(b => b.ToString("x2")));
                bool framework = (assembly.Name == "netstandard" || assembly.Name == "mscorlib"
                                  || assembly.Name == "System" || assembly.Name.StartsWith("System.", StringComparison.Ordinal)
                                  || assembly.Name == "Microsoft.CSharp" || assembly.Name == "WindowsBase"
                                  || assembly.Name.StartsWith("Microsoft.Win32.", StringComparison.Ordinal)
                                  || assembly.Name.StartsWith("Microsoft.VisualBasic", StringComparison.Ordinal))
                                 && (token == "b03f5f7f11d50a3a" || token == "b77a5c561934e089" || token == "7cec85d7bea7798e" || token == "cc7b13ffcd2ddd51" || token == "31bf3856ad364e35");
                // The .NET 11 shared framework ships the Microsoft.Extensions abstractions (Caching, Configuration,
                // DependencyInjection, Diagnostics, FileProviders, Hosting, Logging, Options, Primitives), signed with
                // the .NET libraries key. They cannot reference GodotSharp, like the System.* assemblies. Copies the
                // game ships itself (NuGet packages) carry the same name and key, so they only count when they come
                // from a Microsoft.NETCore.App reference pack, shared framework or runtime pack.
                framework |= assembly.Name.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal) && token == "adb9793829ddae60"
                             && (reference as PortableExecutableReference)?.FilePath?.IndexOf("Microsoft.NETCore.App", StringComparison.OrdinalIgnoreCase) >= 0;
                if (framework) continue;
                bool hasManifest = false;
                foreach (var attribute in assembly.GetAttributes())
                {
                    if (attribute.AttributeClass?.ToDisplayString() != "System.Reflection.AssemblyMetadataAttribute"
                        || attribute.ConstructorArguments.Length != 2) continue;
                    string? key = attribute.ConstructorArguments[0].Value as string;
                    string? value = attribute.ConstructorArguments[1].Value as string;
                    if (value == null) continue;
                    if (key == VersionKey && value == "1") hasManifest = true;
                    else if (key == ClassKey) classes.Add(value);
                    else if (key == ResourceKey) resources.Add(value);
                    else if (key == UnresolvedKey) unresolved.Add(assembly.Name + ": " + value);
                }
                if (!hasManifest) unresolved.Add("No native dependency manifest: " + assembly.Identity);
            }

            foreach (var tree in context.Compilation.SyntaxTrees)
            {
                var model = context.Compilation.GetSemanticModel(tree);
                foreach (var node in tree.GetRoot(context.CancellationToken).DescendantNodesAndSelf())
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    if (node is ExpressionSyntax || node is AttributeSyntax)
                    {
                        var info = model.GetTypeInfo(node, context.CancellationToken);
                        if (node is AttributeSyntax && (info.Type?.ToDisplayString() == "System.Runtime.InteropServices.DllImportAttribute"
                            || info.Type?.ToDisplayString() == "System.Runtime.InteropServices.LibraryImportAttribute"))
                            unresolved.Add("Native import requires native-class preservation");
                        AddType(info.Type);
                        AddType(info.ConvertedType);
                        var symbols = model.GetSymbolInfo(node, context.CancellationToken);
                        AddSymbol(symbols.Symbol);
                        foreach (var candidate in symbols.CandidateSymbols) AddSymbol(candidate);
                    }
                    if (node is not InvocationExpressionSyntax invocation) continue;
                    if (model.GetTypeInfo(invocation.Expression, context.CancellationToken).Type is IFunctionPointerTypeSymbol)
                        unresolved.Add("Indirect function-pointer invocation requires native-class preservation");
                    if (model.GetSymbolInfo(invocation, context.CancellationToken).Symbol is not IMethodSymbol method) continue;
                    string owner = method.ContainingType.ToDisplayString();
                    if (owner == "System.Runtime.InteropServices.NativeLibrary" && method.Name != "SetDllImportResolver")
                        unresolved.Add("Native library invocation: " + method.Name);
                    if (owner.StartsWith("System.Reflection.", StringComparison.Ordinal)
                        || owner == "System.Activator" || owner == "System.Type"
                        || owner.StartsWith("System.Linq.Expressions.", StringComparison.Ordinal))
                        unresolved.Add("Reflection or runtime code generation: " + owner + "." + method.Name);
                    if (owner == "Godot.ClassDB" && method.Name == "Instantiate")
                    {
                        if (invocation.ArgumentList.Arguments.Count > 0
                            && model.GetConstantValue(invocation.ArgumentList.Arguments[0].Expression) is var constant
                            && constant.HasValue && constant.Value is string className)
                            classes.Add(className);
                        else unresolved.Add("Dynamic ClassDB.Instantiate class name");
                    }
                    if ((owner == "Godot.ResourceLoader" && (method.Name == "Load" || method.Name == "LoadThreadedRequest"))
                        || (owner == "Godot.ResourceResidencyGroup" && method.Name == "LoadAsync")
                        || (owner == "Godot.GD" && method.Name == "Load")
                        || (owner == "Godot.SceneTree" && method.Name == "ChangeSceneToFile"))
                    {
                        if (invocation.ArgumentList.Arguments.Count > 0
                            && model.GetConstantValue(invocation.ArgumentList.Arguments[0].Expression) is var constant
                            && constant.HasValue && constant.Value is string path && path.StartsWith("res://", StringComparison.Ordinal))
                            resources.Add(path);
                        else unresolved.Add("Dynamic resource path: " + owner + "." + method.Name);
                    }
                }
            }

            var output = new StringBuilder();
            void Attribute(string key, string value) => output.Append("[assembly:global::System.Reflection.AssemblyMetadataAttribute(")
                .Append(SymbolDisplay.FormatLiteral(key, true)).Append(", ").Append(SymbolDisplay.FormatLiteral(value, true)).Append(")]\n");
            Attribute(VersionKey, "1");
            foreach (string name in classes) Attribute(ClassKey, name);
            foreach (string path in resources) Attribute(ResourceKey, path);
            foreach (string reason in unresolved) Attribute(UnresolvedKey, reason);
            context.AddSource("IronNativeDependencies.generated", SourceText.From(output.ToString(), Encoding.UTF8));
        }
    }
}
