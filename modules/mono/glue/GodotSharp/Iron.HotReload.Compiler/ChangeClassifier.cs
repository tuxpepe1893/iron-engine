// Portions Copyright (c) 2025 Facepunch Studios Ltd, MIT License.
// Behaviour ported from Facepunch/sbox-public engine/Sandbox.Generator/Processors/ILHotload.cs (ILHotloadProcessor.HaveOnlyBlocksChanged:
// "did only statement blocks of methods and property accessors change?") @ 28ee8249131622d4dfd60be0ffe606ccbed57f14.
// The syntax-diff walk was re-implemented as a skeleton/body token comparison and extended to constructors, destructors, operators,
// expression-bodied properties and indexers, and accessor expression bodies (which the original did not take).
// Iron Engine additions Copyright (c) Iron Engine contributors, MIT License.

using System.Collections.Immutable;
using System.IO.Hashing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Iron.HotReload.Compiler;

public enum ChangeKind
{
    /// <summary>Nothing that affects the compiled output changed (identical, or only comments/whitespace).</summary>
    Unchanged,
    /// <summary>Only the bodies of existing methods, constructors, operators or accessors changed.</summary>
    BodiesOnly,
    /// <summary>Anything else: new/removed/changed declarations, attributes, usings, field initializers, directives.</summary>
    Structural,
}

/// <summary>One member whose body changed between two versions of a file.</summary>
public sealed record BodyEdit(
    SyntaxNode OldOwner,
    SyntaxNode NewOwner,
    string MemberKind,
    string ContainingType,
    string MemberName,
    int Line);

public sealed record TreeChange(ChangeKind Kind, string? Reason, IReadOnlyList<BodyEdit> Edits)
{
    public static readonly TreeChange Same = new(ChangeKind.Unchanged, null, Array.Empty<BodyEdit>());
    public static TreeChange Structural(string reason) => new(ChangeKind.Structural, reason, Array.Empty<BodyEdit>());
}

/// <summary>
/// Decides whether a source edit touched only member bodies (and so can be applied as a metadata delta) or declarations.
/// </summary>
public static class ChangeClassifier
{
    private sealed class TreeShape
    {
        public ulong Skeleton;
        public readonly List<(SyntaxNode Owner, SyntaxNode Body, ulong Hash)> Bodies = new();
    }

    private static readonly ConditionalWeakTable<SyntaxTree, TreeShape> Shapes = new();

    /// <summary>Hash of everything in the file except member bodies. Source generators that only read declarations can be replayed while this is stable.</summary>
    public static ulong DeclarationFingerprint(SyntaxTree tree) => ShapeOf(tree).Skeleton;

    public static TreeChange Classify(SyntaxTree? oldTree, SyntaxTree? newTree)
    {
        if (oldTree is null || newTree is null)
            return TreeChange.Structural(oldTree is null ? "file added" : "file removed");
        if (ReferenceEquals(oldTree, newTree)) return TreeChange.Same;
        if (!oldTree.Options.PreprocessorSymbolNames.ToHashSet().SetEquals(newTree.Options.PreprocessorSymbolNames))
            return TreeChange.Structural("preprocessor symbols changed");
        if (((CSharpParseOptions)oldTree.Options).LanguageVersion != ((CSharpParseOptions)newTree.Options).LanguageVersion)
            return TreeChange.Structural("language version changed");

        var oldShape = ShapeOf(oldTree);
        var newShape = ShapeOf(newTree);
        if (oldShape.Skeleton != newShape.Skeleton || oldShape.Bodies.Count != newShape.Bodies.Count)
            return TreeChange.Structural(DescribeFirstDifference(oldTree, newTree) ?? "declarations changed");

        List<BodyEdit>? edits = null;
        for (var i = 0; i < oldShape.Bodies.Count; i++)
        {
            var (oldOwner, _, oldHash) = oldShape.Bodies[i];
            var (newOwner, _, newHash) = newShape.Bodies[i];
            if (oldHash == newHash) continue;
            var (kind, container, name) = Describe(newOwner);
            edits ??= new List<BodyEdit>();
            edits.Add(new BodyEdit(oldOwner, newOwner, kind, container, name, newTree.GetLineSpan(newOwner.Span).StartLinePosition.Line + 1));
        }
        return edits is null ? TreeChange.Same : new TreeChange(ChangeKind.BodiesOnly, null, edits);
    }

    // ----- shape computation -------------------------------------------------------------------------------------------------

    private static TreeShape ShapeOf(SyntaxTree tree) => Shapes.GetValue(tree, static t =>
    {
        var shape = new TreeShape();
        var skeleton = new XxHash3();
        Walk(t.GetRoot(), shape, skeleton, null);
        shape.Skeleton = skeleton.GetCurrentHashAsUInt64();
        return shape;
    });

    private static void Walk(SyntaxNode node, TreeShape shape, XxHash3 skeleton, List<SyntaxToken>? skeletonTokens)
    {
        foreach (var child in node.ChildNodesAndTokens())
        {
            if (child.IsToken)
            {
                var token = child.AsToken();
                // The ';' after an expression body belongs to the body, so `M() => x;` and `M() { return x; }` have the same skeleton.
                if (token.IsKind(SyntaxKind.SemicolonToken) && HasExpressionBody(node)) continue;
                AppendToken(skeleton, token);
                skeletonTokens?.Add(token);
            }
            else
            {
                var childNode = child.AsNode()!;
                if (IsBody(node, childNode))
                {
                    var hash = new XxHash3();
                    foreach (var token in childNode.DescendantTokens()) AppendToken(hash, token);
                    shape.Bodies.Add((node, childNode, hash.GetCurrentHashAsUInt64()));
                    skeleton.Append(BodyMarker);
                }
                else
                {
                    Walk(childNode, shape, skeleton, skeletonTokens);
                }
            }
        }
    }

    private static readonly byte[] BodyMarker = { 0xB0, 0xD1, 0xE5, 0x01 };

    private static void AppendToken(XxHash3 hash, SyntaxToken token)
    {
        Span<int> kind = stackalloc int[1];
        kind[0] = token.RawKind;
        hash.Append(MemoryMarshal.AsBytes(kind));
        hash.Append(MemoryMarshal.AsBytes(token.Text.AsSpan()));
        AppendDirectives(hash, token.LeadingTrivia);
        AppendDirectives(hash, token.TrailingTrivia);
    }

    private static void AppendDirectives(XxHash3 hash, SyntaxTriviaList trivia)
    {
        foreach (var t in trivia)
        {
            if (!t.IsDirective) continue;
            var kind = t.Kind();
            if (kind is SyntaxKind.RegionDirectiveTrivia or SyntaxKind.EndRegionDirectiveTrivia) continue;
            hash.Append(MemoryMarshal.AsBytes(t.ToString().AsSpan()));
        }
    }

    private static bool HasExpressionBody(SyntaxNode node) => node switch
    {
        BaseMethodDeclarationSyntax method => method.ExpressionBody is not null,
        AccessorDeclarationSyntax accessor => accessor.ExpressionBody is not null,
        PropertyDeclarationSyntax property => property.ExpressionBody is not null,
        IndexerDeclarationSyntax indexer => indexer.ExpressionBody is not null,
        _ => false,
    };

    private static bool IsBody(SyntaxNode parent, SyntaxNode child)
    {
        switch (parent)
        {
            case BaseMethodDeclarationSyntax method: // methods, constructors, destructors, operators, conversion operators
                return child == method.Body || child == method.ExpressionBody;
            case AccessorDeclarationSyntax accessor:
                return child == accessor.Body || child == accessor.ExpressionBody;
            case PropertyDeclarationSyntax property:
                return child == property.ExpressionBody;
            case IndexerDeclarationSyntax indexer:
                return child == indexer.ExpressionBody;
            default:
                return false;
        }
    }

    private static string? DescribeFirstDifference(SyntaxTree oldTree, SyntaxTree newTree)
    {
        var oldTokens = new List<SyntaxToken>();
        var newTokens = new List<SyntaxToken>();
        Walk(oldTree.GetRoot(), new TreeShape(), new XxHash3(), oldTokens);
        Walk(newTree.GetRoot(), new TreeShape(), new XxHash3(), newTokens);
        var count = Math.Min(oldTokens.Count, newTokens.Count);
        var i = 0;
        while (i < count && oldTokens[i].RawKind == newTokens[i].RawKind && oldTokens[i].Text == newTokens[i].Text) i++;
        SyntaxToken at;
        string was;
        if (i < newTokens.Count) { at = newTokens[i]; was = i < oldTokens.Count ? oldTokens[i].Text : "<end>"; }
        else if (i > 0) { at = newTokens[i - 1]; was = i < oldTokens.Count ? oldTokens[i].Text : "<end>"; }
        else return null;
        var line = newTree.GetLineSpan(at.Span).StartLinePosition.Line + 1;
        var path = Path.GetFileName(newTree.FilePath);
        return i < newTokens.Count
            ? $"declaration changed at {path}:{line} ('{was}' -> '{at.Text}')"
            : $"declaration removed at {path}:{line}";
    }

    private static (string Kind, string Container, string Name) Describe(SyntaxNode owner)
    {
        string kind;
        string name;
        SyntaxNode? member = owner;
        switch (owner)
        {
            case MethodDeclarationSyntax m: kind = "method"; name = m.Identifier.ValueText; break;
            case ConstructorDeclarationSyntax c: kind = c.Modifiers.Any(SyntaxKind.StaticKeyword) ? "static constructor" : "constructor"; name = c.Identifier.ValueText; break;
            case DestructorDeclarationSyntax d: kind = "destructor"; name = "~" + d.Identifier.ValueText; break;
            case OperatorDeclarationSyntax o: kind = "operator"; name = "operator " + o.OperatorToken.Text; break;
            case ConversionOperatorDeclarationSyntax conv: kind = "conversion"; name = "operator " + conv.Type; break;
            case AccessorDeclarationSyntax a:
                kind = "accessor";
                member = a.Parent?.Parent;
                name = (member is PropertyDeclarationSyntax p ? p.Identifier.ValueText : member is IndexerDeclarationSyntax ? "this[]" : member is EventDeclarationSyntax e ? e.Identifier.ValueText : "?") + "." + a.Keyword.ValueText;
                break;
            case PropertyDeclarationSyntax pe: kind = "accessor"; name = pe.Identifier.ValueText + ".get"; break;
            case IndexerDeclarationSyntax: kind = "accessor"; name = "this[].get"; break;
            default: kind = owner.Kind().ToString(); name = "?"; break;
        }
        var types = new List<string>();
        for (var ancestor = (member ?? owner).Parent; ancestor is not null; ancestor = ancestor.Parent)
            if (ancestor is BaseTypeDeclarationSyntax t) types.Add(t.Identifier.ValueText);
            else if (ancestor is BaseNamespaceDeclarationSyntax ns) types.Add(ns.Name.ToString());
        types.Reverse();
        return (kind, string.Join('.', types), name);
    }
}
