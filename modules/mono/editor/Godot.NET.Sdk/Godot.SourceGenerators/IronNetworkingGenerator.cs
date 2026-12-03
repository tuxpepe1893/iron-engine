// Iron Engine networking source generator.
// Generates, at compile time, the plumbing that Facepunch s&box's code generator / IL weaver produces for [Sync]
// members and [Rpc.*] methods (s&box: engine/Sandbox.Engine/Scene/Networking/Rpc.*.cs and the CodeGen attributes on
// SyncAttribute/RpcAttribute; MIT, Copyright (c) 2025 Facepunch Studios Ltd). The approach differs: instead of
// rewriting method bodies, calls to RPC methods are redirected with C# interceptors, and members are accessed with
// UnsafeAccessor so no per-call runtime reflection is needed. Generic RPCs send their generic arguments with the call
// (s&box: Rpc.Wire.cs) and are closed on the receiver over a generated generic invoker (s&box: Rpc.Invoker.cs).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

// RS1024 misfires on dictionaries keyed by symbol subtypes that do use SymbolEqualityComparer.
#pragma warning disable RS1024

namespace Godot.SourceGenerators;

/// <summary>
/// Registers <c>[Sync]</c> members and <c>[Rpc.Broadcast]</c>/<c>[Rpc.Owner]</c>/<c>[Rpc.Host]</c> methods with the
/// Iron networking runtime and intercepts every call to an RPC method so it is sent over the network.
/// </summary>
[Generator]
public sealed class IronNetworkingGenerator : ISourceGenerator
{
    internal const string GeneratorName = "IronNetworking";
    private const string Ns = "global::Iron.Networking.";

    private static readonly DiagnosticDescriptor RpcSignatureRule = new(
        "ZN0001", "Unsupported RPC signature",
        "RPC method '{0}' {1}",
        "Iron.Networking", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor SyncMemberRule = new(
        "ZN0002", "Unsupported [Sync] member",
        "[Sync] member '{0}' {1}",
        "Iron.Networking", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor RpcNotInterceptedRule = new(
        "ZN0003", "RPC call is not networked",
        "This use of RPC method '{0}' is not a direct call, so it runs locally without being sent over the network; call it from a lambda (for example '() => {0}()') or through Rpc.Call instead",
        "Iron.Networking", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .WithMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.UseSpecialTypes |
                                  SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers |
                                  SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private static readonly SymbolDisplayFormat IdFormat = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    /// <inheritdoc />
    public void Initialize(GeneratorInitializationContext context) =>
        context.RegisterForSyntaxNotifications(() => new Receiver());

    private sealed class Receiver : ISyntaxReceiver
    {
        public readonly List<MemberDeclarationSyntax> Members = new();
        public readonly List<InvocationExpressionSyntax> Invocations = new();
        public readonly List<IdentifierNameSyntax> MethodGroups = new();
        public readonly List<ClassDeclarationSyntax> Classes = new();

        public void OnVisitSyntaxNode(SyntaxNode node)
        {
            switch (node)
            {
                case MethodDeclarationSyntax { AttributeLists.Count: > 0 } method:
                    Members.Add(method);
                    break;
                case PropertyDeclarationSyntax { AttributeLists.Count: > 0 } property:
                    Members.Add(property);
                    break;
                case FieldDeclarationSyntax { AttributeLists.Count: > 0 } field:
                    Members.Add(field);
                    break;
                case InvocationExpressionSyntax invocation:
                    Invocations.Add(invocation);
                    break;
                // Candidates for plain spawnable nodes; the semantic checks run in Execute.
                case ClassDeclarationSyntax { TypeParameterList: null } declaration when !declaration.Modifiers.Any(SyntaxKind.AbstractKeyword) &&
                                                                                     !declaration.Modifiers.Any(SyntaxKind.StaticKeyword):
                    Classes.Add(declaration);
                    break;
                case IdentifierNameSyntax identifier when !IsInvokedName(identifier):
                    MethodGroups.Add(identifier);
                    break;
            }
        }

        private static bool IsInvokedName(IdentifierNameSyntax identifier)
        {
            SyntaxNode expression = identifier.Parent switch
            {
                MemberAccessExpressionSyntax access when access.Name == identifier => access,
                MemberBindingExpressionSyntax binding when binding.Name == identifier => binding,
                _ => identifier,
            };
            return expression.Parent is InvocationExpressionSyntax invocation && invocation.Expression == expression;
        }
    }

    private sealed class SyncInfo
    {
        public ISymbol Member = null!;
        public ITypeSymbol ValueType = null!;
        public int Flags;
        public bool IsField;
        public bool HasSetter;
    }

    private sealed class RpcInfo
    {
        public IMethodSymbol Method = null!;
        public int Mode;
        public int Flags;
        public int Id;
    }

    private sealed class TypeInfo
    {
        public INamedTypeSymbol Type = null!;
        public readonly List<SyncInfo> Syncs = new();
        public readonly List<RpcInfo> Rpcs = new();
        /// <summary>A node type without [Sync] members or RPCs: only its factory is registered, so it can be spawned from code.</summary>
        public bool FactoryOnly;
    }

    /// <inheritdoc />
    public void Execute(GeneratorExecutionContext context)
    {
        if (context.IsGodotSourceGeneratorDisabled(GeneratorName) || context.SyntaxReceiver is not Receiver receiver)
            return;
        var compilation = context.Compilation;
        var syncAttribute = compilation.GetTypeByMetadataName("Iron.Networking.SyncAttribute");
        var rpcAttribute = compilation.GetTypeByMetadataName("Iron.Networking.NetworkRpcAttribute");
        if (syncAttribute == null || rpcAttribute == null)
            return;

        var types = new Dictionary<INamedTypeSymbol, TypeInfo>(SymbolEqualityComparer.Default);
        TypeInfo InfoFor(INamedTypeSymbol type)
        {
            if (!types.TryGetValue(type, out var info))
                types[type] = info = new TypeInfo { Type = type };
            return info;
        }

        // Declarations.
        foreach (var declaration in receiver.Members)
        {
            var model = compilation.GetSemanticModel(declaration.SyntaxTree);
            IEnumerable<ISymbol> symbols = declaration is FieldDeclarationSyntax field
                ? field.Declaration.Variables.Select(v => model.GetDeclaredSymbol(v, context.CancellationToken)).OfType<ISymbol>()
                : new[] { model.GetDeclaredSymbol(declaration, context.CancellationToken) }.OfType<ISymbol>();
            foreach (var symbol in symbols)
            {
                if (symbol is IMethodSymbol method && FindRpcAttribute(method, rpcAttribute) is { } rpcData)
                {
                    if (!ValidateRpc(context, method, declaration))
                        continue;
                    InfoFor(method.ContainingType).Rpcs.Add(new RpcInfo
                    {
                        Method = method,
                        Mode = RpcMode(rpcData),
                        Flags = RpcFlags(rpcData),
                        Id = StableHash(RpcIdentity(method)),
                    });
                }
                else if (symbol is IFieldSymbol or IPropertySymbol && FindAttribute(symbol, syncAttribute) is { } syncData)
                {
                    var sync = ValidateSync(context, symbol, syncData, declaration);
                    if (sync != null)
                        InfoFor(symbol.ContainingType).Syncs.Add(sync);
                }
            }
        }

        // Plain node types: a type needs no [Sync] member or RPC to be spawned from code, only a way to create it.
        if (compilation.GetTypeByMetadataName("Godot.Node") is { } nodeType)
        {
            foreach (var declaration in receiver.Classes)
            {
                var model = compilation.GetSemanticModel(declaration.SyntaxTree);
                if (model.GetDeclaredSymbol(declaration, context.CancellationToken) is not INamedTypeSymbol type ||
                    types.ContainsKey(type) || !CanCreateWithFactory(type, nodeType))
                    continue;
                types[type] = new TypeInfo { Type = type, FactoryOnly = true };
            }
        }

        // Call sites.
        var interceptors = new Dictionary<IMethodSymbol, List<string>>(SymbolEqualityComparer.Default);
        foreach (var invocation in receiver.Invocations)
        {
            var model = compilation.GetSemanticModel(invocation.SyntaxTree);
            if (model.GetSymbolInfo(invocation, context.CancellationToken).Symbol is not IMethodSymbol target ||
                FindRpcAttribute(target, rpcAttribute) == null || !CanIntercept(target))
                continue;
            var location = InterceptsLocation(model, invocation, context.CancellationToken);
            if (location == null)
                continue;
            if (!interceptors.TryGetValue(target.OriginalDefinition, out var list))
                interceptors[target.OriginalDefinition] = list = new List<string>();
            list.Add(location);
        }

        // RPC methods used as delegates are not networked; warn (only for RPCs declared in this compilation).
        var rpcNames = new HashSet<string>(types.Values.SelectMany(t => t.Rpcs).Select(r => r.Method.Name));
        foreach (var name in receiver.MethodGroups)
        {
            if (!rpcNames.Contains(name.Identifier.ValueText) || IsNameOf(name))
                continue;
            var model = compilation.GetSemanticModel(name.SyntaxTree);
            var symbol = model.GetSymbolInfo(name, context.CancellationToken);
            var method = symbol.Symbol as IMethodSymbol ?? symbol.CandidateSymbols.OfType<IMethodSymbol>().FirstOrDefault();
            if (method != null && FindRpcAttribute(method, rpcAttribute) != null)
                context.ReportDiagnostic(Diagnostic.Create(RpcNotInterceptedRule, name.GetLocation(), method.Name));
        }

        if (types.Count == 0 && interceptors.Count == 0)
            return;
        context.AddSource("IronNetworking.generated.cs", SourceText.From(Emit(compilation, types.Values, interceptors, rpcAttribute), Encoding.UTF8));
    }

    /// <summary>Whether generated code in this assembly can write <c>new T()</c> for a node type.</summary>
    private static bool CanCreateWithFactory(INamedTypeSymbol type, INamedTypeSymbol nodeType)
    {
        if (type.TypeKind != TypeKind.Class || type.IsAbstract || type.IsStatic || type.IsGenericType || !InheritsFrom(type.BaseType, nodeType))
            return false;
        for (var current = type; current != null; current = current.ContainingType)
            if (current.IsGenericType || current.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal))
                return false;
        return HasFactoryConstructor(type);
    }

    private static bool HasFactoryConstructor(INamedTypeSymbol type) => type.InstanceConstructors.Any(c => c.Parameters.Length == 0 &&
        c.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal);

    private static bool IsNameOf(SyntaxNode node) =>
        node.Ancestors().OfType<InvocationExpressionSyntax>().Any(i => i.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" });

    private static AttributeData? FindAttribute(ISymbol symbol, INamedTypeSymbol baseType) =>
        symbol.GetAttributes().FirstOrDefault(a => InheritsFrom(a.AttributeClass, baseType));

    private static AttributeData? FindRpcAttribute(IMethodSymbol method, INamedTypeSymbol rpcAttribute) =>
        FindAttribute(method.OriginalDefinition, rpcAttribute) ?? (method.ReducedFrom != null ? FindAttribute(method.ReducedFrom, rpcAttribute) : null);

    private static bool InheritsFrom(INamedTypeSymbol? type, INamedTypeSymbol baseType)
    {
        for (var current = type; current != null; current = current.BaseType)
            if (SymbolEqualityComparer.Default.Equals(current, baseType))
                return true;
        return false;
    }

    private static int RpcMode(AttributeData data) => data.AttributeClass?.Name switch
    {
        "OwnerAttribute" => 1,
        "HostAttribute" => 2,
        _ => 0,
    };

    private static int RpcFlags(AttributeData data)
    {
        int flags = 2; // NetFlags.Reliable
        if (data.ConstructorArguments.Length > 0 && AsInt(data.ConstructorArguments[0].Value) is { } ctorFlags)
            flags = ctorFlags;
        foreach (var named in data.NamedArguments)
            if (named.Key == "Flags" && AsInt(named.Value.Value) is { } namedFlags)
                flags = namedFlags;
        return flags;
    }

    private static int? AsInt(object? value) => value switch
    {
        int i => i,
        uint u => unchecked((int)u),
        byte b => b,
        sbyte sb => sb,
        short s => s,
        ushort us => us,
        long l => unchecked((int)l),
        ulong ul => unchecked((int)ul),
        _ => null,
    };

    private static int SyncFlags(AttributeData data)
    {
        int flags = data.AttributeClass?.Name == "HostSyncAttribute" ? 1 : 0;
        if (data.ConstructorArguments.Length > 0 && AsInt(data.ConstructorArguments[0].Value) is { } ctorFlags)
            flags |= ctorFlags;
        foreach (var named in data.NamedArguments)
            if (named.Key == "Flags" && AsInt(named.Value.Value) is { } namedFlags)
                flags = namedFlags | (data.AttributeClass?.Name == "HostSyncAttribute" ? 1 : 0);
        return flags;
    }

    /// <summary>The identity hashed into an RPC id. Must be identical in every assembly that calls the method.</summary>
    internal static string RpcIdentity(IMethodSymbol method) =>
        method.ContainingType.ToDisplayString(IdFormat) + "." + method.Name +
        (method.Arity > 0 ? "`" + method.Arity : "") + "(" +
        string.Join(",", method.Parameters.Select(p => p.Type.ToDisplayString(IdFormat))) + ")";

    /// <summary>The network id of an RPC method; Godot method trampolines use it to make networked calls.</summary>
    internal static int RpcId(IMethodSymbol method) => StableHash(RpcIdentity(method.OriginalDefinition));

    /// <summary>Whether <paramref name="method"/> carries an <c>[Rpc.*]</c> attribute.</summary>
    internal static bool IsRpc(IMethodSymbol method)
    {
        foreach (var attribute in method.GetAttributes())
            for (var type = attribute.AttributeClass; type != null; type = type.BaseType)
                if (type.Name == "NetworkRpcAttribute" && type.ContainingNamespace?.ToDisplayString() == "Iron.Networking")
                    return true;
        return false;
    }

    private static string MemberIdentity(ISymbol member) => member.ContainingType.ToDisplayString(IdFormat) + "." + member.Name;

    /// <summary>FNV-1a over UTF-16 code units; must match <c>Iron.Networking.NetworkTypeRegistry.StableHash</c>.</summary>
    internal static int StableHash(string text)
    {
        uint hash = 2166136261;
        foreach (char c in text)
        {
            hash ^= c;
            hash *= 16777619;
        }
        return unchecked((int)hash);
    }

    private static bool IsAccessibleFromAssembly(ITypeSymbol type)
    {
        switch (type)
        {
            case IArrayTypeSymbol array:
                return IsAccessibleFromAssembly(array.ElementType);
            case IPointerTypeSymbol:
            case IFunctionPointerTypeSymbol:
            case IDynamicTypeSymbol:
                return false;
            case ITypeParameterSymbol:
                // Generated code for generic members is generic itself, with the same type parameter names.
                return true;
            case INamedTypeSymbol named:
                for (ISymbol? current = named; current is INamedTypeSymbol t; current = current.ContainingType)
                {
                    if (t.DeclaredAccessibility is Accessibility.Private or Accessibility.Protected or Accessibility.ProtectedAndInternal)
                        return false;
                    if (t.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedOrInternal or Accessibility.NotApplicable)
                    {
                        // Internal types are only nameable from their own assembly (or friends); generated code for
                        // another assembly's call sites is skipped.
                    }
                }
                return named.TypeArguments.All(IsAccessibleFromAssembly);
            default:
                return true;
        }
    }

    private static bool IsSameAssemblyOrPublic(ITypeSymbol type, IAssemblySymbol assembly)
    {
        if (type is IArrayTypeSymbol array)
            return IsSameAssemblyOrPublic(array.ElementType, assembly);
        if (type is not INamedTypeSymbol named)
            return true;
        if (!SymbolEqualityComparer.Default.Equals(named.ContainingAssembly, assembly))
        {
            for (INamedTypeSymbol? current = named; current != null; current = current.ContainingType)
                if (current.DeclaredAccessibility != Accessibility.Public)
                    return false;
        }
        return named.TypeArguments.All(t => IsSameAssemblyOrPublic(t, assembly));
    }

    /// <summary>The type parameters of <paramref name="type"/> and its containing types, outermost first.</summary>
    private static List<ITypeParameterSymbol> TypeParameters(INamedTypeSymbol type)
    {
        var chain = new List<INamedTypeSymbol>();
        for (INamedTypeSymbol? current = type.OriginalDefinition; current != null; current = current.ContainingType)
            chain.Add(current);
        chain.Reverse();
        return chain.SelectMany(t => t.TypeParameters).ToList();
    }

    /// <summary>Every type parameter in scope of <paramref name="method"/>: its types' first, then its own.</summary>
    private static List<ITypeParameterSymbol> TypeParameters(IMethodSymbol method)
    {
        var result = TypeParameters(method.ContainingType);
        result.AddRange(method.OriginalDefinition.TypeParameters);
        return result;
    }

    private static bool HasDuplicateNames(List<ITypeParameterSymbol> parameters) =>
        parameters.Select(p => p.Name).Distinct().Count() != parameters.Count;

    // RefKind.RefReadOnlyParameter (C# 12 'ref readonly' parameters) is newer than the Roslyn this builds against.
    private const int RefReadOnlyParameter = 4;

    /// <summary>Parameters passed by value or by readonly reference (in, ref readonly) can be sent.</summary>
    private static bool IsSendable(IParameterSymbol parameter) =>
        parameter.RefKind is RefKind.None or RefKind.In || (int)parameter.RefKind == RefReadOnlyParameter;

    private static string RefPrefix(IParameterSymbol parameter) =>
        parameter.RefKind == RefKind.In ? "in " : (int)parameter.RefKind == RefReadOnlyParameter ? "ref readonly " : "";

    private static string ArgumentPrefix(IParameterSymbol parameter) => parameter.RefKind == RefKind.None ? "" : "in ";

    private static bool ValidateRpc(GeneratorExecutionContext context, IMethodSymbol method, SyntaxNode declaration)
    {
        string? problem = null;
        if (!method.ReturnsVoid)
            problem = "must return void";
        else if (method.Parameters.Any(p => !IsSendable(p)))
            problem = "cannot have ref or out parameters";
        else if (HasDuplicateNames(TypeParameters(method)))
            problem = "cannot reuse a type parameter name of a containing type";
        else if (method.IsAbstract || method.IsExtern || method.MethodKind != MethodKind.Ordinary)
            problem = "must be an ordinary method with a body";
        else if (method.ContainingType.TypeKind != TypeKind.Class)
            problem = "must be declared in a class";
        else if (!IsAccessibleFromAssembly(method.ContainingType))
            problem = "must be declared in a type that is not private or protected";
        else if (method.Parameters.FirstOrDefault(p => !IsAccessibleFromAssembly(p.Type)) is { } badParameter)
            problem = $"has parameter '{badParameter.Name}' of a type generated code cannot name";
        if (problem == null)
            return true;
        context.ReportDiagnostic(Diagnostic.Create(RpcSignatureRule, declaration.GetLocation(), method.Name, problem));
        return false;
    }

    private static SyncInfo? ValidateSync(GeneratorExecutionContext context, ISymbol symbol, AttributeData data, SyntaxNode declaration)
    {
        string? problem = null;
        var info = new SyncInfo { Member = symbol, Flags = SyncFlags(data) };
        switch (symbol)
        {
            case IFieldSymbol field:
                info.ValueType = field.Type;
                info.IsField = true;
                info.HasSetter = !field.IsReadOnly && !field.IsConst;
                if (field.IsConst) problem = "cannot be const";
                break;
            case IPropertySymbol property:
                info.ValueType = property.Type;
                info.HasSetter = property.SetMethod != null && !property.SetMethod.IsInitOnly;
                if (property.GetMethod == null) problem = "needs a getter";
                else if (property.IsIndexer) problem = "cannot be an indexer";
                else if (property.ExplicitInterfaceImplementations.Length > 0) problem = "cannot be an explicit interface implementation";
                break;
        }
        if (problem == null)
        {
            if (symbol.IsStatic)
                problem = "must be an instance member";
            else if (symbol.ContainingType.TypeKind != TypeKind.Class)
                problem = "must be declared in a class";
            else if (HasDuplicateNames(TypeParameters(symbol.ContainingType)))
                problem = "cannot be declared in a generic type that reuses a type parameter name of a containing type";
            else if (!IsAccessibleFromAssembly(symbol.ContainingType))
                problem = "must be declared in a type that is not private or protected";
            else if (!IsAccessibleFromAssembly(info.ValueType))
                problem = "has a type generated code cannot name";
            else if (info.ValueType.IsRefLikeType)
                problem = "cannot be a ref struct";
        }
        if (problem == null)
            return info;
        context.ReportDiagnostic(Diagnostic.Create(SyncMemberRule, declaration.GetLocation(), symbol.Name, problem));
        return null;
    }

    private static bool CanIntercept(IMethodSymbol method)
    {
        var definition = method.OriginalDefinition;
        return definition.ReturnsVoid && definition.MethodKind == MethodKind.Ordinary &&
               !HasDuplicateNames(TypeParameters(definition)) && definition.Parameters.All(IsSendable) &&
               definition.ContainingType.TypeKind == TypeKind.Class && IsAccessibleFromAssembly(definition.ContainingType) &&
               definition.Parameters.All(p => IsAccessibleFromAssembly(p.Type));
    }

    private static System.Reflection.MethodInfo? _getInterceptableLocation;
    private static bool _probedInterceptableLocation;

    /// <summary>
    /// The [InterceptsLocation] attribute text for a call. Uses the opaque, path-independent location format when the
    /// running compiler provides it (Roslyn 4.12+), and the older file/line/column form otherwise.
    /// </summary>
    private static string? InterceptsLocation(SemanticModel model, InvocationExpressionSyntax invocation, CancellationToken token)
    {
        if (!_probedInterceptableLocation)
        {
            _getInterceptableLocation = typeof(Microsoft.CodeAnalysis.CSharp.CSharpExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == "GetInterceptableLocation" && m.GetParameters().Length == 3 &&
                                     m.GetParameters()[1].ParameterType == typeof(InvocationExpressionSyntax));
            _probedInterceptableLocation = true;
        }
        if (_getInterceptableLocation is { } getLocation)
        {
            try
            {
                var location = getLocation.Invoke(null, new object[] { model, invocation, token });
                if (location != null &&
                    location.GetType().GetProperty("Version")?.GetValue(location) is int version &&
                    location.GetType().GetProperty("Data")?.GetValue(location) is string data)
                {
                    return "global::System.Runtime.CompilerServices.InterceptsLocationAttribute(" + version + ", " +
                           SymbolDisplay.FormatLiteral(data, true) + ")";
                }
            }
            catch (TargetInvocationException)
            {
            }
        }

        SyntaxToken nameToken = invocation.Expression switch
        {
            MemberAccessExpressionSyntax access => access.Name.Identifier,
            MemberBindingExpressionSyntax binding => binding.Name.Identifier,
            SimpleNameSyntax name => name.Identifier,
            _ => default,
        };
        if (nameToken == default)
            return null;
        var span = nameToken.GetLocation().GetLineSpan();
        return "global::System.Runtime.CompilerServices.InterceptsLocationAttribute(" +
               SymbolDisplay.FormatLiteral(invocation.SyntaxTree.FilePath, true) + ", " +
               (span.StartLinePosition.Line + 1) + ", " + (span.StartLinePosition.Character + 1) + ")";
    }

    private static string T(ITypeSymbol type) => type.ToDisplayString(TypeFormat);

    // typeof() cannot name nullable reference types.
    private static readonly SymbolDisplayFormat TypeofFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .WithMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.UseSpecialTypes |
                                  SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

    private static string Typeof(ITypeSymbol type) => "typeof(" + type.ToDisplayString(TypeofFormat) + ")";

    private static string TypeParameterList(IReadOnlyCollection<ITypeParameterSymbol> parameters) =>
        parameters.Count == 0 ? "" : "<" + string.Join(", ", parameters.Select(p => T(p))) + ">";

    /// <summary>The <c>where</c> clauses that repeat the constraints of <paramref name="parameters"/>.</summary>
    private static string Constraints(IEnumerable<ITypeParameterSymbol> parameters)
    {
        var sb = new StringBuilder();
        foreach (var p in parameters)
        {
            var clauses = new List<string>();
            if (p.HasUnmanagedTypeConstraint)
                clauses.Add("unmanaged");
            else if (p.HasValueTypeConstraint)
                clauses.Add("struct");
            else if (p.HasReferenceTypeConstraint)
                clauses.Add(p.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.Annotated ? "class?" : "class");
            else if (p.HasNotNullConstraint)
                clauses.Add("notnull");
            clauses.AddRange(p.ConstraintTypes.Select(T));
            if (p.HasConstructorConstraint && !p.HasValueTypeConstraint)
                clauses.Add("new()");
            if (clauses.Count > 0)
                sb.Append(" where ").Append(T(p)).Append(" : ").Append(string.Join(", ", clauses));
        }
        return sb.ToString();
    }

    private static string Escape(string name) => SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    /// <summary>The unbound generic name of <paramref name="type"/> for <c>typeof</c>, e.g. <c>global::N.Outer&lt;&gt;.Inner&lt;,&gt;</c>.</summary>
    private static string Unbound(INamedTypeSymbol type)
    {
        var chain = new List<INamedTypeSymbol>();
        for (INamedTypeSymbol? current = type.OriginalDefinition; current != null; current = current.ContainingType)
            chain.Add(current);
        chain.Reverse();
        var ns = chain[0].ContainingNamespace;
        var prefix = ns == null || ns.IsGlobalNamespace ? "global::" : ns.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ".";
        return prefix + string.Join(".", chain.Select(t =>
            Escape(t.Name) + (t.TypeParameters.Length > 0 ? "<" + new string(',', t.TypeParameters.Length - 1) + ">" : "")));
    }

    private static string UnboundOf(string name, int arity) => name + (arity > 0 ? "<" + new string(',', arity - 1) + ">" : "");

    private static string SafeName(string name) => new string(name.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());

    /// <summary>A class of UnsafeAccessor declarations for the members of one type (one shared class for non-generic types).</summary>
    private sealed class AccessorClass
    {
        public string Name = "";
        public List<ITypeParameterSymbol> TypeParameters = new();
        public readonly StringBuilder Body = new();
        public string Reference => Name + TypeParameterList(TypeParameters);
    }

    private const string UnsafeAccessor = "global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.";

    private static string Emit(Compilation compilation, IEnumerable<TypeInfo> types, Dictionary<IMethodSymbol, List<string>> interceptors, INamedTypeSymbol rpcAttribute)
    {
        var typeList = types.OrderBy(t => t.Type.ToDisplayString(IdFormat), StringComparer.Ordinal).ToList();

        // Accessors for every method we invoke without interception (local RPC bodies) and every synced member.
        var shared = new AccessorClass { Name = "Accessors" };
        var accessorClasses = new List<AccessorClass> { shared };
        var accessorClassOf = new Dictionary<INamedTypeSymbol, AccessorClass>(SymbolEqualityComparer.Default);
        int accessorIndex = 0;
        AccessorClass AccessorsFor(INamedTypeSymbol owner)
        {
            owner = owner.OriginalDefinition;
            var parameters = TypeParameters(owner);
            if (parameters.Count == 0)
                return shared;
            if (!accessorClassOf.TryGetValue(owner, out var accessorClass))
            {
                accessorClass = new AccessorClass { Name = "GA" + accessorClasses.Count + "_" + SafeName(owner.Name), TypeParameters = parameters };
                accessorClasses.Add(accessorClass);
                accessorClassOf[owner] = accessorClass;
            }
            return accessorClass;
        }

        var methodAccessors = new Dictionary<IMethodSymbol, string>(SymbolEqualityComparer.Default);
        string MethodAccessor(IMethodSymbol method)
        {
            method = method.OriginalDefinition;
            if (methodAccessors.TryGetValue(method, out var existing))
                return existing;
            var accessorClass = AccessorsFor(method.ContainingType);
            var name = "M" + accessorIndex++ + "_" + method.Name;
            var own = method.TypeParameters.ToList();
            var kind = method.IsStatic ? "StaticMethod" : "Method";
            accessorClass.Body.Append("        [").Append(UnsafeAccessor).Append(kind).Append(", Name = ")
                .Append(SymbolDisplay.FormatLiteral(method.MetadataName, true)).AppendLine(")]");
            accessorClass.Body.Append("        internal static extern void ").Append(name).Append(TypeParameterList(own))
                .Append('(').Append(T(method.ContainingType)).Append(" target");
            foreach (var p in method.Parameters)
                accessorClass.Body.Append(", ").Append(RefPrefix(p)).Append(T(p.Type)).Append(" a").Append(p.Ordinal);
            accessorClass.Body.Append(')').Append(Constraints(own)).AppendLine(";");
            var reference = accessorClass.Reference + "." + name + TypeParameterList(own);
            methodAccessors[method] = reference;
            return reference;
        }

        string CallAccessor(IMethodSymbol method, string target)
        {
            var call = new StringBuilder(MethodAccessor(method)).Append('(').Append(target);
            foreach (var p in method.Parameters)
                call.Append(", ").Append(ArgumentPrefix(p)).Append('a').Append(p.Ordinal);
            return call.Append(')').ToString();
        }

        // Networked entry points: one per RPC declared here or called here. Call sites are redirected to them
        // (interceptors), and Rpc.Call / Godot trampolines reach them through the registered RpcMethodInfo.Call.
        var rpcMethods = new List<IMethodSymbol>();
        var seen = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        foreach (var rpc in typeList.SelectMany(t => t.Rpcs))
            if (seen.Add(rpc.Method.OriginalDefinition))
                rpcMethods.Add(rpc.Method.OriginalDefinition);
        foreach (var method in interceptors.Keys.OrderBy(m => RpcIdentity(m), StringComparer.Ordinal))
            if (seen.Add(method))
                rpcMethods.Add(method);

        var entryNames = new Dictionary<IMethodSymbol, string>(SymbolEqualityComparer.Default);
        var entries = new StringBuilder();
        int entryIndex = 0;
        foreach (var method in rpcMethods)
        {
            var data = FindAttribute(method, rpcAttribute)!;
            int mode = RpcMode(data);
            int flags = RpcFlags(data);
            int id = StableHash(RpcIdentity(method));
            var owner = T(method.ContainingType);
            var typeParameters = TypeParameters(method);
            var name = "N" + entryIndex++ + "_" + method.Name;
            entryNames[method] = name;
            if (interceptors.TryGetValue(method, out var locations))
                foreach (var location in locations)
                    entries.Append("        [").Append(location).AppendLine("]");
            entries.Append("        internal static void ").Append(name).Append(TypeParameterList(typeParameters)).Append('(');
            var parameters = new List<string>();
            if (!method.IsStatic)
                parameters.Add("this " + owner + " self");
            foreach (var p in method.Parameters)
                parameters.Add((p.IsParams ? "params " : "") + RefPrefix(p) + T(p.Type) + " a" + p.Ordinal);
            entries.Append(string.Join(", ", parameters)).Append(')').AppendLine(Constraints(typeParameters));
            entries.AppendLine("        {");
            var target = method.IsStatic ? "null" : "self";
            var modeText = "(" + Ns + "RpcMode)" + mode;
            var flagsText = "(" + Ns + "NetFlags)" + flags;
            entries.Append("            var call = ").Append(Ns).Append("RpcRuntime.")
                .Append(method.IsStatic ? $"BeginStatic({id}, {modeText}, {flagsText});" : $"BeginInstance(self, {id}, {modeText}, {flagsText});").AppendLine();
            entries.AppendLine("            if (call.Writer is { } writer)");
            entries.AppendLine("            {");
            foreach (var tp in typeParameters)
                entries.Append("                ").Append(Ns).Append("NetTypes.Write(writer, typeof(").Append(T(tp)).AppendLine("));");
            foreach (var p in method.Parameters)
                entries.Append("                ").Append(Ns).Append("NetSerializer<").Append(T(p.Type)).Append(">.Write(writer, a").Append(p.Ordinal).AppendLine(");");
            entries.Append("                ").Append(Ns).AppendLine("RpcRuntime.Send(in call);");
            entries.AppendLine("            }");
            entries.Append("            if (").Append(Ns).Append("RpcRuntime.ShouldInvokeLocally(").Append(target).Append(", ").Append(modeText).Append(", ").Append(flagsText).AppendLine("))");
            entries.AppendLine("            {");
            entries.Append("                using var scope = ").Append(Ns).AppendLine("RpcRuntime.EnterLocal();");
            entries.Append("                ").Append(CallAccessor(method, method.IsStatic ? "null!" : "self")).AppendLine(";");
            entries.AppendLine("            }");
            entries.AppendLine("        }");
        }

        // Registration, plus generic receive invokers and generic member tables.
        var registration = new StringBuilder();
        var generic = new StringBuilder();
        int genericIndex = 0;
        foreach (var type in typeList)
        {
            var owner = T(type.Type);
            if (type.FactoryOnly)
            {
                registration.Append("            ").Append(Ns).Append("NetworkTypeRegistry.RegisterFactory(typeof(").Append(owner).Append("), static () => new ").Append(owner).AppendLine("());");
                continue;
            }
            var ownerParameters = TypeParameters(type.Type);
            var accessorClass = AccessorsFor(type.Type);
            var members = new StringBuilder();
            foreach (var sync in type.Syncs)
            {
                var value = T(sync.ValueType);
                string getter, setter;
                if (sync.IsField)
                {
                    var name = "F" + accessorIndex++ + "_" + sync.Member.Name;
                    accessorClass.Body.Append("        [").Append(UnsafeAccessor).Append("Field, Name = ")
                        .Append(SymbolDisplay.FormatLiteral(sync.Member.MetadataName, true)).AppendLine(")]");
                    accessorClass.Body.Append("        internal static extern ref ").Append(value).Append(' ').Append(name).Append('(').Append(owner).AppendLine(" target);");
                    getter = $"static o => {accessorClass.Reference}.{name}(o)";
                    setter = sync.HasSetter ? $"static (o, v) => {accessorClass.Reference}.{name}(o) = v" : "static (o, v) => { }";
                }
                else
                {
                    var property = (IPropertySymbol)sync.Member;
                    var get = "G" + accessorIndex++ + "_" + property.Name;
                    accessorClass.Body.Append("        [").Append(UnsafeAccessor).Append("Method, Name = ")
                        .Append(SymbolDisplay.FormatLiteral(property.GetMethod!.MetadataName, true)).AppendLine(")]");
                    accessorClass.Body.Append("        internal static extern ").Append(value).Append(' ').Append(get).Append('(').Append(owner).AppendLine(" target);");
                    getter = $"static o => {accessorClass.Reference}.{get}(o)";
                    if (sync.HasSetter)
                    {
                        var set = "S" + accessorIndex++ + "_" + property.Name;
                        accessorClass.Body.Append("        [").Append(UnsafeAccessor).Append("Method, Name = ")
                            .Append(SymbolDisplay.FormatLiteral(property.SetMethod!.MetadataName, true)).AppendLine(")]");
                        accessorClass.Body.Append("        internal static extern void ").Append(set).Append('(').Append(owner).Append(" target, ").Append(value).AppendLine(" value);");
                        setter = $"static (o, v) => {accessorClass.Reference}.{set}(o, v)";
                    }
                    else
                    {
                        setter = "static (o, v) => { }";
                    }
                }
                members.Append("                new ").Append(Ns).Append("SyncMember<").Append(owner).Append(", ").Append(value).Append(">(")
                    .Append(SymbolDisplay.FormatLiteral(sync.Member.Name, true)).Append(", ")
                    .Append(StableHash(MemberIdentity(sync.Member))).Append(", (").Append(Ns).Append("SyncFlags)").Append(sync.Flags).Append(", ")
                    .Append(getter).Append(", ").Append(setter).AppendLine("),");
            }

            if (ownerParameters.Count == 0)
            {
                registration.Append("            ").Append(Ns).Append("NetworkTypeRegistry.RegisterType(typeof(").Append(owner).Append("), new ").Append(Ns).AppendLine("SyncMemberInfo[]");
                registration.AppendLine("            {");
                registration.Append(members);
                registration.Append("            }");
                if (!type.Type.IsAbstract && HasFactoryConstructor(type.Type) && SymbolEqualityComparer.Default.Equals(type.Type.ContainingAssembly, compilation.Assembly))
                    registration.Append(", static () => new ").Append(owner).Append("()");
                registration.AppendLine(");");
            }
            else
            {
                string holder = "null";
                if (type.Syncs.Count > 0)
                {
                    var holderName = "S" + genericIndex++ + "_" + SafeName(type.Type.Name);
                    generic.Append("    internal static class ").Append(holderName).Append(TypeParameterList(ownerParameters)).AppendLine(Constraints(ownerParameters));
                    generic.AppendLine("    {");
                    generic.Append("        public static readonly ").Append(Ns).Append("SyncMemberInfo[] Members = new ").Append(Ns).AppendLine("SyncMemberInfo[]");
                    generic.AppendLine("        {");
                    generic.Append(members.ToString().Replace("                new ", "            new "));
                    generic.AppendLine("        };");
                    generic.AppendLine("    }");
                    generic.AppendLine();
                    holder = "typeof(" + UnboundOf(holderName, ownerParameters.Count) + ")";
                }
                registration.Append("            ").Append(Ns).Append("NetworkTypeRegistry.RegisterGenericType(typeof(").Append(Unbound(type.Type))
                    .Append("), ").Append(holder).AppendLine(");");
            }

            foreach (var rpc in type.Rpcs)
            {
                var method = rpc.Method.OriginalDefinition;
                var typeParameters = TypeParameters(method);
                var declaring = ownerParameters.Count > 0 ? Unbound(type.Type) : owner;
                registration.Append("            ").Append(Ns).Append("NetworkTypeRegistry.RegisterRpc(new ").Append(Ns).Append("RpcMethodInfo(")
                    .Append(rpc.Id).Append(", typeof(").Append(declaring).Append("), ").Append(SymbolDisplay.FormatLiteral(method.Name, true))
                    .Append(", (").Append(Ns).Append("RpcMode)").Append(rpc.Mode).Append(", (").Append(Ns).Append("NetFlags)").Append(rpc.Flags)
                    .Append(", ").Append(method.IsStatic ? "true" : "false").AppendLine(",");
                var target = method.IsStatic ? "null!" : "(" + owner + ")target!";
                if (typeParameters.Count == 0)
                {
                    registration.AppendLine("                static (target, reader) =>");
                    registration.AppendLine("                {");
                    foreach (var p in method.Parameters)
                        registration.Append("                    var a").Append(p.Ordinal).Append(" = ").Append(Ns).Append("NetSerializer<").Append(T(p.Type)).AppendLine(">.Read(reader);");
                    registration.Append("                    ").Append(CallAccessor(method, target)).AppendLine(";");
                    registration.AppendLine("                },");
                    registration.AppendLine("                static (target, args) =>");
                    registration.AppendLine("                {");
                    var callArguments = new List<string>();
                    if (!method.IsStatic)
                        callArguments.Add("(" + owner + ")target!");
                    foreach (var p in method.Parameters)
                    {
                        registration.Append("                    var a").Append(p.Ordinal).Append(" = (").Append(T(p.Type)).Append(")args[").Append(p.Ordinal).AppendLine("]!;");
                        callArguments.Add(ArgumentPrefix(p) + "a" + p.Ordinal);
                    }
                    registration.Append("                    Interceptors.").Append(entryNames[method]).Append('(').Append(string.Join(", ", callArguments)).AppendLine(");");
                    registration.AppendLine("                },");
                    registration.Append("                new global::System.Type[] { ").Append(string.Join(", ", method.Parameters.Select(p => Typeof(p.Type))))
                        .AppendLine(" }, 0));");
                }
                else
                {
                    // Generic: the message carries the generic arguments; the receiver closes this invoker over them.
                    var invoker = "R" + genericIndex++ + "_" + method.Name;
                    generic.Append("    internal static class ").Append(invoker).Append(TypeParameterList(typeParameters)).AppendLine(Constraints(typeParameters));
                    generic.AppendLine("    {");
                    generic.Append("        public static void Invoke(object? target, ").Append(Ns).AppendLine("NetReader reader)");
                    generic.AppendLine("        {");
                    foreach (var p in method.Parameters)
                        generic.Append("            var a").Append(p.Ordinal).Append(" = ").Append(Ns).Append("NetSerializer<").Append(T(p.Type)).AppendLine(">.Read(reader);");
                    generic.Append("            ").Append(CallAccessor(method, target)).AppendLine(";");
                    generic.AppendLine("        }");
                    generic.AppendLine("    }");
                    generic.AppendLine();
                    registration.Append("                ").Append(Ns).Append("GenericRpc.Dispatcher(typeof(").Append(UnboundOf(invoker, typeParameters.Count))
                        .Append(")), null, null, ").Append(method.Arity).AppendLine("));");
                }
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable annotations");
        sb.AppendLine("#nullable disable warnings");
        sb.AppendLine("#pragma warning disable CS9270, CS1591, CS0618, CS8669");
        sb.AppendLine();
        sb.AppendLine("[assembly: " + Ns + "NetworkRegistration(typeof(global::Iron.Networking.Generated.NetworkRegistration))]");
        sb.AppendLine();
        sb.AppendLine("namespace System.Runtime.CompilerServices");
        sb.AppendLine("{");
        sb.AppendLine("    [global::System.AttributeUsage(global::System.AttributeTargets.Method, AllowMultiple = true)]");
        sb.AppendLine("    file sealed class InterceptsLocationAttribute : global::System.Attribute");
        sb.AppendLine("    {");
        sb.AppendLine("        public InterceptsLocationAttribute(string filePath, int line, int character) { }");
        sb.AppendLine("        public InterceptsLocationAttribute(int version, string data) { }");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("namespace Iron.Networking.Generated");
        sb.AppendLine("{");
        // Registration is found through an assembly attribute rather than a module initializer: Iron hot reload refuses
        // to stage assemblies with module initializers.
        sb.AppendLine("    internal sealed class NetworkRegistration : " + Ns + "INetworkRegistration");
        sb.AppendLine("    {");
        sb.AppendLine("        public void Register()");
        sb.AppendLine("        {");
        sb.Append(registration);
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    internal static class Interceptors");
        sb.AppendLine("    {");
        sb.Append(entries);
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.Append(generic);
        foreach (var accessorClass in accessorClasses)
        {
            sb.Append("    file static class ").Append(accessorClass.Reference).AppendLine(Constraints(accessorClass.TypeParameters));
            sb.AppendLine("    {");
            sb.Append(accessorClass.Body);
            sb.AppendLine("    }");
        }
        sb.AppendLine("}");
        return sb.ToString();
    }
}
