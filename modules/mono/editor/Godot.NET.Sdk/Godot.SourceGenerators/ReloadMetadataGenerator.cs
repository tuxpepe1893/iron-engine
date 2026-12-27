using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Godot.SourceGenerators;

[Generator]
public sealed class ReloadMetadataGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context) =>
        GeneratorContext.Register(context, Execute);

    private static void Execute(GeneratorContext context)
    {
        if (context.Compilation.GetTypeByMetadataName("Iron.HotReload.ReloadFieldDefaultAttribute") == null)
            return;
        var output = new StringBuilder();
        var seen = new HashSet<string>();
        var types = new Dictionary<string, INamedTypeSymbol>();
        foreach (var tree in context.Compilation.SyntaxTrees)
        {
            var model = context.Compilation.GetSemanticModel(tree);
            foreach (var declaration in tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
                if (model.GetDeclaredSymbol(declaration) is INamedTypeSymbol declaredType) types[MetadataName(declaredType)] = declaredType;
            foreach (var method in tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>())
            {
                if (!method.Modifiers.Any(SyntaxKind.AsyncKeyword) || model.GetDeclaredSymbol(method) is not IMethodSymbol symbol ||
                    symbol.ReturnType.ToDisplayString() != "Iron.HotReload.ReloadTask") continue;
                using var sha = SHA256.Create();
                var activeTokens = string.Join(" ", method.DescendantTokens().Select(token => token.RawKind + ":" + token.Text));
                var hash = System.BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(activeTokens))).Replace("-", "");
                output.Append("[assembly: global::Iron.HotReload.ReloadStateMachineLayoutAttribute(")
                    .Append(SymbolDisplay.FormatLiteral(MetadataName(symbol.ContainingType), true)).Append(", ")
                    .Append(SymbolDisplay.FormatLiteral(symbol.Name, true)).Append(", ")
                    .Append(SymbolDisplay.FormatLiteral(hash, true)).AppendLine(")]");
            }
            foreach (var owner in tree.GetRoot().DescendantNodes().OfType<BaseMethodDeclarationSyntax>())
            {
                if (!owner.DescendantNodes().Any(n => n is AnonymousFunctionExpressionSyntax || n is LocalFunctionStatementSyntax) ||
                    model.GetDeclaredSymbol(owner) is not IMethodSymbol symbol) continue;
                using var sha = SHA256.Create();
                var tokens = string.Join(" ", owner.DescendantTokens().Select(t => t.RawKind + ":" + t.Text));
                var hash = System.BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(tokens))).Replace("-", "");
                output.Append("[assembly: global::Iron.HotReload.ReloadLambdaOwnerAttribute(")
                    .Append(SymbolDisplay.FormatLiteral(MetadataName(symbol.ContainingType), true)).Append(", ")
                    .Append(SymbolDisplay.FormatLiteral(symbol.MetadataName, true)).Append(", ")
                    .Append(SymbolDisplay.FormatLiteral(hash, true)).AppendLine(")]");
            }
            foreach (var field in tree.GetRoot().DescendantNodes().OfType<VariableDeclaratorSyntax>())
            {
                if (model.GetDeclaredSymbol(field) is not IFieldSymbol symbol || symbol.IsStatic || symbol.IsConst)
                    continue;
                Add(symbol.ContainingType, symbol.Name, symbol.Type, field.Initializer?.Value, model, output, seen);
            }
            foreach (var property in tree.GetRoot().DescendantNodes().OfType<PropertyDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(property) is not IPropertySymbol symbol || symbol.IsStatic ||
                    property.ExpressionBody != null || property.AccessorList == null ||
                    property.AccessorList.Accessors.Any(a => a.Body != null || a.ExpressionBody != null))
                    continue;
                Add(symbol.ContainingType, "<" + symbol.Name + ">k__BackingField", symbol.Type, property.Initializer?.Value, model, output, seen);
            }
            // A positional record property is initialized from its primary constructor parameter. Without a default
            // value the parameter is always passed in, so an instance that predates it starts with default(T), like
            // a field assigned in a constructor. A default value is the property's initializer.
            foreach (var parameter in tree.GetRoot().DescendantNodes().OfType<ParameterSyntax>())
            {
                if (parameter.Parent?.Parent is not RecordDeclarationSyntax record || record.ParameterList != parameter.Parent ||
                    model.GetDeclaredSymbol(record) is not INamedTypeSymbol recordType) continue;
                // A positional parameter only creates a property when the record doesn't inherit or declare one by that name.
                var property = recordType.GetMembers(parameter.Identifier.Text).OfType<IPropertySymbol>()
                    .FirstOrDefault(p => !p.IsStatic && p.DeclaringSyntaxReferences.Any(r => r.GetSyntax() == parameter));
                if (property == null) continue;
                Add(recordType, "<" + property.Name + ">k__BackingField", property.Type, parameter.Default?.Value, model, output, seen);
            }
        }
        foreach (var type in types.Values)
        {
            if (type.StaticConstructors.Any(c => !c.IsImplicitlyDeclared)) continue;
            // Event initializers can execute arbitrary code and are not represented
            // by source field symbols. Require an explicit adapter for these types.
            bool safe = !type.GetMembers().OfType<IEventSymbol>().Any(e => e.IsStatic);
            foreach (var field in type.GetMembers().OfType<IFieldSymbol>().Where(f => f.IsStatic && !f.IsConst))
            {
                foreach (var syntax in field.DeclaringSyntaxReferences)
                {
                    var declaration = syntax.GetSyntax();
                    var initializer = declaration is VariableDeclaratorSyntax variable ? variable.Initializer?.Value :
                        declaration is PropertyDeclarationSyntax property ? property.Initializer?.Value : null;
                    if (initializer != null && !context.Compilation.GetSemanticModel(syntax.SyntaxTree).GetConstantValue(initializer).HasValue)
                        safe = false;
                }
                // Auto-property backing fields may have no source reference.
                if (field.IsImplicitlyDeclared && field.AssociatedSymbol is IPropertySymbol associated)
                    foreach (var syntax in associated.DeclaringSyntaxReferences)
                        if (syntax.GetSyntax() is PropertyDeclarationSyntax property && property.Initializer != null &&
                            !context.Compilation.GetSemanticModel(syntax.SyntaxTree).GetConstantValue(property.Initializer.Value).HasValue) safe = false;
            }
            if (safe) output.Append("[assembly: global::Iron.HotReload.ReloadSafeTypeInitializerAttribute(")
                .Append(SymbolDisplay.FormatLiteral(MetadataName(type), true)).AppendLine(")]");
        }
        context.AddSource("IronReloadDefaults.g.cs", SourceText.From(output.ToString(), Encoding.UTF8));
    }

    private static void Add(INamedTypeSymbol type, string field, ITypeSymbol fieldType, ExpressionSyntax? initializer,
        SemanticModel model, StringBuilder output, HashSet<string> seen)
    {
        // Constants are side-effect-free and can be represented in assembly metadata.
        // Nonconstant initializers intentionally have no descriptor, so the runtime
        // rejects their introduction until an explicit adapter is supplied.
        string expression = "null";
        if (initializer != null)
        {
            var constant = model.GetConstantValue(initializer);
            if (!constant.HasValue) return;
            // The descriptor repeats the initializer inside generated code. When the user's code does not
            // convert to the field type, the copy would report its own error against the generated file
            // instead of the user's, so leave it out and let the compiler report the original.
            if (fieldType.TypeKind == TypeKind.Error) return;
            var conversion = model.ClassifyConversion(initializer, fieldType);
            // Implicit operators such as string -> NodePath execute code and cannot
            // be repeated as compile-time attribute arguments.
            if (conversion.IsUserDefined || !conversion.Exists || !(conversion.IsIdentity || conversion.IsImplicit)) return;
            if (constant.Value != null)
            {
                // A non-null Nullable<T> boxes as T. The nullable cast itself
                // cannot appear in an attribute constant (CS0182).
                if (fieldType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
                    fieldType = nullable.TypeArguments[0];
                if (fieldType.SpecialType == SpecialType.System_Decimal) return;
                string? literal = FormatConstant(constant.Value);
                if (literal == null) return;
                expression = "(" + fieldType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")" + literal;
            }
        }
        var name = MetadataName(type);
        if (!seen.Add(name + ":" + field)) return;
        output.Append("[assembly: global::Iron.HotReload.ReloadFieldDefaultAttribute(")
            .Append(SymbolDisplay.FormatLiteral(name, true)).Append(", ")
            .Append(SymbolDisplay.FormatLiteral(field, true)).Append(", ")
            .Append(expression).AppendLine(")]");
    }

    // FormatPrimitive spells non-finite values as bare identifiers. Attribute arguments need
    // C# constants. Keep the source type for boxed and widened floating-point initializers.
    private static string? FormatConstant(object value)
    {
        if (value is float f)
        {
            if (float.IsPositiveInfinity(f)) return "float.PositiveInfinity";
            if (float.IsNegativeInfinity(f)) return "float.NegativeInfinity";
            if (float.IsNaN(f)) return "float.NaN";
        }
        if (value is double d)
        {
            if (double.IsPositiveInfinity(d)) return "double.PositiveInfinity";
            if (double.IsNegativeInfinity(d)) return "double.NegativeInfinity";
            if (double.IsNaN(d)) return "double.NaN";
        }
        string? literal = SymbolDisplay.FormatPrimitive(value, quoteStrings: true, useHexadecimalNumbers: false);
        if (literal == null) return null;
        return value is float ? literal + "F" : value is double ? literal + "D" : literal;
    }

    private static string MetadataName(INamedTypeSymbol type)
    {
        if (type.ContainingType != null) return MetadataName(type.ContainingType) + "+" + type.MetadataName;
        var ns = type.ContainingNamespace.ToDisplayString();
        return type.ContainingNamespace.IsGlobalNamespace ? type.MetadataName : ns + "." + type.MetadataName;
    }
}
