using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Godot.SourceGenerators
{
    // Assembly metadata is consumed by the editor without loading or running game code.
    //
    // Binding every expression of the compilation is what makes this generator expensive, and Roslyn re-runs the
    // transform of a syntax provider for every node on every change, so the pipeline alone cannot save that work.
    // What is cached is the result of binding one syntax tree: it is reused for as long as the tree itself is the
    // same object and nothing else that its binding could depend on changed, that is no declaration of any tree
    // (everything outside method bodies and expression bodies), no referenced assembly and no compilation option.
    // An edit inside a method body therefore re-binds one file, a declaration edit re-binds all of them. Trees
    // that do have to be bound are bound in parallel. The pipeline output is compared by value, so an edit that
    // leaves the metadata unchanged does not regenerate the source either.
    [Generator]
    public sealed class NativeDependenciesGenerator : IIncrementalGenerator
    {
        public const string VersionKey = "Iron.NativeDependencies.Version";
        public const string ClassKey = "Iron.NativeDependencies.Class";
        public const string ResourceKey = "Iron.NativeDependencies.Resource";
        public const string UnresolvedKey = "Iron.NativeDependencies.Unresolved";

        /// <summary>How many syntax trees were bound since the process started. Lets tests see which edits are cached.</summary>
        internal static long TreesBound => Interlocked.Read(ref _treesBound);

        private static long _treesBound;
        private static long _unidentifiedReferences;

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var isToolsProject = context.AnalyzerConfigOptionsProvider.Select(static (options, _) =>
                options.GlobalOptions.TryGetValue("build_property.IsGodotToolsProject", out var tools)
                && string.Equals(tools, "true", StringComparison.OrdinalIgnoreCase));
            var facts = context.CompilationProvider.Select(static (compilation, token) => Scan(compilation, token));
            context.RegisterSourceOutput(facts.Combine(isToolsProject), static (output, source) =>
            {
                if (source.Right) return;
                Emit(output, source.Left);
            });
        }

        private sealed class TreeMemo
        {
            public ulong DeclarationHash;
            public bool HasDeclarationHash;
            public Facts? Facts;
            public ulong Environment;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SyntaxTree, TreeMemo> Memos = new();

        private static Facts Scan(Compilation compilation, CancellationToken cancellationToken)
        {
            var trees = compilation.SyntaxTrees.ToArray();
            var memos = trees.Select(tree => Memos.GetValue(tree, static _ => new TreeMemo())).ToArray();
            var environment = Environment(compilation, trees, memos, cancellationToken);
            var scanned = new Facts[trees.Length];
            var stale = new List<int>();
            for (int i = 0; i < trees.Length; i++)
            {
                lock (memos[i])
                {
                    if (memos[i].Facts is { } cached && memos[i].Environment == environment) scanned[i] = cached;
                    else stale.Add(i);
                }
            }
            System.Threading.Tasks.Parallel.ForEach(stale, new System.Threading.Tasks.ParallelOptions { CancellationToken = cancellationToken }, i =>
            {
                var facts = ScanTree(compilation.GetSemanticModel(trees[i]), trees[i].GetRoot(cancellationToken), cancellationToken);
                Interlocked.Increment(ref _treesBound);
                lock (memos[i])
                {
                    memos[i].Facts = facts;
                    memos[i].Environment = environment;
                }
                scanned[i] = facts;
            });
            var classes = new SortedSet<string>(StringComparer.Ordinal);
            var resources = new SortedSet<string>(StringComparer.Ordinal);
            var unresolved = new SortedSet<string>(StringComparer.Ordinal);
            var references = ScanReferences(compilation, cancellationToken);
            foreach (var facts in scanned.Append(references))
            {
                classes.UnionWith(facts.Classes);
                resources.UnionWith(facts.Resources);
                unresolved.UnionWith(facts.Unresolved);
            }
            return new Facts(classes, resources, unresolved);
        }

        /// <summary>Everything besides the tree itself that the binding of a tree can depend on.</summary>
        private static ulong Environment(Compilation compilation, SyntaxTree[] trees, TreeMemo[] memos, CancellationToken cancellationToken)
        {
            ulong hash = 14695981039346656037UL;
            void Add(ulong value) => hash = (hash ^ value) * 1099511628211UL;
            // The options that can change what a name binds to; the rest (resolvers, signing, ...) cannot.
            var options = (CSharpCompilationOptions)compilation.Options;
            Add((ulong)options.OutputKind);
            Add((ulong)options.NullableContextOptions);
            Add((ulong)options.Platform);
            Add(options.AllowUnsafe ? 1UL : 0UL);
            Add(options.CheckOverflow ? 1UL : 0UL);
            Add((ulong)trees.Length);
            for (int i = 0; i < trees.Length; i++)
            {
                lock (memos[i])
                {
                    if (!memos[i].HasDeclarationHash)
                    {
                        memos[i].DeclarationHash = DeclarationHash(trees[i], cancellationToken);
                        memos[i].HasDeclarationHash = true;
                    }
                    Add(memos[i].DeclarationHash);
                }
            }
            foreach (var reference in compilation.References)
            {
                if (reference is PortableExecutableReference { } image && image.GetMetadata() is { } metadata)
                {
                    foreach (var module in metadata is AssemblyMetadata assembly ? assembly.GetModules() : System.Collections.Immutable.ImmutableArray.Create((ModuleMetadata)metadata))
                    {
                        var mvid = module.GetMetadataReader().GetGuid(module.GetMetadataReader().GetModuleDefinition().Mvid).ToByteArray();
                        Add(BitConverter.ToUInt64(mvid, 0));
                        Add(BitConverter.ToUInt64(mvid, 8));
                    }
                }
                else
                {
                    // A reference to another compilation has no image to identify: never reuse anything.
                    Add((ulong)Interlocked.Increment(ref _unidentifiedReferences));
                }
            }
            return hash;
        }

        /// <summary>
        /// A hash of a tree without method bodies and expression bodies: what other trees can learn about it when they
        /// bind. Field and property initializers stay in, because constants are evaluated through them.
        /// </summary>
        private static ulong DeclarationHash(SyntaxTree tree, CancellationToken cancellationToken)
        {
            ulong hash = 14695981039346656037UL;
            foreach (var token in tree.GetRoot(cancellationToken).DescendantTokens(static node => node is not (BlockSyntax or ArrowExpressionClauseSyntax)))
            {
                hash = (hash ^ (ulong)token.RawKind) * 1099511628211UL;
                foreach (char c in token.Text) hash = (hash ^ c) * 1099511628211UL;
            }
            return hash;
        }

        /// <summary>What one input contributes to the generated metadata. Compared by value so unchanged inputs stop the pipeline.</summary>
        internal sealed class Facts : IEquatable<Facts>
        {
            public readonly ImmutableArray<string> Classes;
            public readonly ImmutableArray<string> Resources;
            public readonly ImmutableArray<string> Unresolved;

            public Facts(SortedSet<string> classes, SortedSet<string> resources, SortedSet<string> unresolved)
            {
                Classes = classes.ToImmutableArray();
                Resources = resources.ToImmutableArray();
                Unresolved = unresolved.ToImmutableArray();
            }

            public bool Equals(Facts? other) => other is not null && Classes.SequenceEqual(other.Classes)
                && Resources.SequenceEqual(other.Resources) && Unresolved.SequenceEqual(other.Unresolved);

            public override bool Equals(object? obj) => Equals(obj as Facts);

            public override int GetHashCode()
            {
                int hash = 17;
                foreach (var value in Classes) hash = hash * 31 + value.GetHashCode();
                foreach (var value in Resources) hash = hash * 31 + value.GetHashCode();
                foreach (var value in Unresolved) hash = hash * 31 + value.GetHashCode();
                return hash;
            }
        }

        private sealed class Collector
        {
            public readonly SortedSet<string> Classes = new(StringComparer.Ordinal);
            public readonly SortedSet<string> Resources = new(StringComparer.Ordinal);
            public readonly SortedSet<string> Unresolved = new(StringComparer.Ordinal);
            private readonly System.Collections.Immutable.ImmutableHashSet<ITypeSymbol>.Builder _seenTypes =
                System.Collections.Immutable.ImmutableHashSet.CreateBuilder<ITypeSymbol>(SymbolEqualityComparer.Default);

            public Facts ToFacts() => new(Classes, Resources, Unresolved);

            public void AddType(ITypeSymbol? type)
            {
                if (type is null || !_seenTypes.Add(type)) return;
                if (type.TypeKind == TypeKind.Dynamic)
                    Unresolved.Add("Dynamic dispatch requires native-class preservation");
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
                Classes.Add(nativeName);
            }

            public void AddSymbol(ISymbol? symbol)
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
        }

        private static Facts ScanReferences(Compilation compilation, CancellationToken cancellationToken)
        {
            var facts = new Collector();
            foreach (var reference in compilation.References)
            {
                if (compilation.GetAssemblyOrModuleSymbol(reference) is not IAssemblySymbol assembly) continue;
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
                    else if (key == ClassKey) facts.Classes.Add(value);
                    else if (key == ResourceKey) facts.Resources.Add(value);
                    else if (key == UnresolvedKey) facts.Unresolved.Add(assembly.Name + ": " + value);
                }
                if (!hasManifest) facts.Unresolved.Add("No native dependency manifest: " + assembly.Identity);
            }

            return facts.ToFacts();
        }

        private static Facts ScanTree(SemanticModel model, SyntaxNode root, CancellationToken cancellationToken)
        {
            var facts = new Collector();
            foreach (var node in root.DescendantNodesAndSelf())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (node is ExpressionSyntax || node is AttributeSyntax)
                {
                    var info = model.GetTypeInfo(node, cancellationToken);
                    if (node is AttributeSyntax && (info.Type?.ToDisplayString() == "System.Runtime.InteropServices.DllImportAttribute"
                        || info.Type?.ToDisplayString() == "System.Runtime.InteropServices.LibraryImportAttribute"))
                        facts.Unresolved.Add("Native import requires native-class preservation");
                    facts.AddType(info.Type);
                    facts.AddType(info.ConvertedType);
                    var symbols = model.GetSymbolInfo(node, cancellationToken);
                    facts.AddSymbol(symbols.Symbol);
                    foreach (var candidate in symbols.CandidateSymbols) facts.AddSymbol(candidate);
                }
                if (node is not InvocationExpressionSyntax invocation) continue;
                if (model.GetTypeInfo(invocation.Expression, cancellationToken).Type is IFunctionPointerTypeSymbol)
                    facts.Unresolved.Add("Indirect function-pointer invocation requires native-class preservation");
                if (model.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol method) continue;
                string owner = method.ContainingType.ToDisplayString();
                if (owner == "System.Runtime.InteropServices.NativeLibrary" && method.Name != "SetDllImportResolver")
                    facts.Unresolved.Add("Native library invocation: " + method.Name);
                if (owner.StartsWith("System.Reflection.", StringComparison.Ordinal)
                    || owner == "System.Activator" || owner == "System.Type"
                    || owner.StartsWith("System.Linq.Expressions.", StringComparison.Ordinal))
                    facts.Unresolved.Add("Reflection or runtime code generation: " + owner + "." + method.Name);
                if (owner == "Godot.ClassDB" && method.Name == "Instantiate")
                {
                    if (invocation.ArgumentList.Arguments.Count > 0
                        && model.GetConstantValue(invocation.ArgumentList.Arguments[0].Expression) is var constant
                        && constant.HasValue && constant.Value is string className)
                        facts.Classes.Add(className);
                    else facts.Unresolved.Add("Dynamic ClassDB.Instantiate class name");
                }
                if ((owner == "Godot.ResourceLoader" && (method.Name == "Load" || method.Name == "LoadThreadedRequest"))
                    || (owner == "Godot.ResourceResidencyGroup" && method.Name == "LoadAsync")
                    || (owner == "Godot.GD" && method.Name == "Load")
                    || (owner == "Godot.SceneTree" && method.Name == "ChangeSceneToFile"))
                {
                    if (invocation.ArgumentList.Arguments.Count > 0
                        && model.GetConstantValue(invocation.ArgumentList.Arguments[0].Expression) is var constant
                        && constant.HasValue && constant.Value is string path && path.StartsWith("res://", StringComparison.Ordinal))
                        facts.Resources.Add(path);
                    else facts.Unresolved.Add("Dynamic resource path: " + owner + "." + method.Name);
                }
            }
            return facts.ToFacts();
        }

        private static void Emit(SourceProductionContext context, Facts facts)
        {
            var output = new StringBuilder();
            void Attribute(string key, string value) => output.Append("[assembly:global::System.Reflection.AssemblyMetadataAttribute(")
                .Append(SymbolDisplay.FormatLiteral(key, true)).Append(", ").Append(SymbolDisplay.FormatLiteral(value, true)).Append(")]\n");
            Attribute(VersionKey, "1");
            foreach (string name in facts.Classes) Attribute(ClassKey, name);
            foreach (string path in facts.Resources) Attribute(ResourceKey, path);
            foreach (string reason in facts.Unresolved) Attribute(UnresolvedKey, reason);
            context.AddSource("IronNativeDependencies.generated", SourceText.From(output.ToString(), Encoding.UTF8));
        }
    }
}
