using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;
using Iron.HotReload;

namespace Iron.HotReload.Delta.Tests;

/// <summary>
/// Compiles a small project with Roslyn the way the persistent compiler service does (Debug codegen, portable
/// PDB, Edit and Continue baseline) and produces <see cref="ReloadDelta"/>s for source edits. It generates its
/// own deltas so this suite does not depend on the compiler service.
/// </summary>
internal sealed class DeltaFactory
{
    private static readonly string[] ReferenceNames =
    {
        "System.Private.CoreLib", "System.Runtime", "System.Collections", "System.Linq", "System.Threading",
        "System.Threading.Tasks", "System.Console", "System.Runtime.Extensions", "netstandard",
    };

    private static readonly List<MetadataReference> References = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator)
        .Where(p => ReferenceNames.Contains(Path.GetFileNameWithoutExtension(p)))
        .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
        .Append(MetadataReference.CreateFromFile(typeof(ReloadLambdaOwnerAttribute).Assembly.Location)).ToList();

    private CSharpCompilation _compilation;
    private EmitBaseline _baseline;
    private int _sequence;

    public string Name { get; }
    public byte[] Dll { get; }
    public byte[] Pdb { get; }
    public Guid Mvid { get; }
    public TimeSpan LastProduceTime { get; private set; }

    public DeltaFactory(string name, string source, bool optimize = false)
    {
        Name = name;
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
            optimizationLevel: optimize ? OptimizationLevel.Release : OptimizationLevel.Debug, allowUnsafe: true,
            nullableContextOptions: NullableContextOptions.Disable);
        _compilation = CSharpCompilation.Create(name, new[] { Parse(source) }, References, options);
        using var pe = new MemoryStream();
        using var pdb = new MemoryStream();
        var result = _compilation.Emit(pe, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
        if (!result.Success) throw new Exception("Baseline compile failed:\n" + string.Join("\n", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        Dll = pe.ToArray();
        Pdb = pdb.ToArray();
        var reader = new PEReader(ImmutableArray.Create(Dll));
        var metadata = reader.GetMetadataReader();
        Mvid = metadata.GetGuid(metadata.GetModuleDefinition().Mvid);
        var pdbReader = MetadataReaderProvider.FromPortablePdbImage(ImmutableArray.Create(Pdb)).GetMetadataReader();
        EditAndContinueMethodDebugInformation DebugInfo(MethodDefinitionHandle h)
        {
            ImmutableArray<byte> slot = default, lambda = default, state = default;
            foreach (var ch in pdbReader.GetCustomDebugInformation(h.ToDebugInformationHandle()))
            {
                var c = pdbReader.GetCustomDebugInformation(ch);
                var g = pdbReader.GetGuid(c.Kind);
                var blob = pdbReader.GetBlobContent(c.Value);
                if (g == new Guid("755F52A8-91C5-45BE-B4B8-209571E552BD")) slot = blob;
                else if (g == new Guid("A643004C-0240-496F-A783-30D64F4979DE")) lambda = blob;
                else if (g == new Guid("8B78CD68-2EDE-420B-980B-E15884B8AAA3")) state = blob;
            }
            return EditAndContinueMethodDebugInformation.Create(slot.IsDefault ? ImmutableArray<byte>.Empty : slot,
                lambda.IsDefault ? ImmutableArray<byte>.Empty : lambda, state.IsDefault ? ImmutableArray<byte>.Empty : state);
        }
        StandaloneSignatureHandle LocalSig(MethodDefinitionHandle h)
        {
            var def = metadata.GetMethodDefinition(h);
            return def.RelativeVirtualAddress == 0 ? default : reader.GetMethodBody(def.RelativeVirtualAddress).LocalSignature;
        }
        _baseline = EmitBaseline.CreateInitialBaseline(_compilation, ModuleMetadata.CreateFromImage(Dll), DebugInfo, LocalSig, true);
    }

    private static SyntaxTree Parse(string source) => CSharpSyntaxTree.ParseText(SourceText.From(source, System.Text.Encoding.UTF8), path: "Source.cs");

    /// <summary>Loads the baseline as a generation (collectible load context) from a published artifact directory.</summary>
    public Generation Load(string workDirectory) => Generation.Load(Publish(workDirectory));

    /// <summary>Publishes the baseline as a generation artifact directory (what a reload takes) and returns its path.</summary>
    public string Publish(string workDirectory)
    {
        var build = Path.Combine(workDirectory, Name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(build);
        File.WriteAllBytes(Path.Combine(build, Name + ".dll"), Dll);
        File.WriteAllBytes(Path.Combine(build, Name + ".pdb"), Pdb);
        return GenerationArtifact.Publish(build, Path.Combine(workDirectory, "generations"), Name + ".dll");
    }

    /// <summary>Compiles <paramref name="newSource"/> and returns the delta from the current baseline.</summary>
    public ReloadDelta Edit(string newSource, bool advance = true)
    {
        var timer = Stopwatch.StartNew();
        var oldTree = _compilation.SyntaxTrees.Single();
        var newCompilation = _compilation.ReplaceSyntaxTree(oldTree, Parse(newSource));
        var errors = newCompilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        if (errors.Length > 0) throw new Exception("Edited source does not compile:\n" + string.Join("\n", errors.Select(e => e.ToString())));

        var before = Members(_compilation);
        var after = Members(newCompilation);
        var edits = new List<SemanticEdit>();
        var added = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var declared = new List<DeltaEdit>();
        foreach (var (key, member) in after)
        {
            if (before.TryGetValue(key, out var old))
            {
                if (old.Text == member.Text) continue;
                var isCode = member.Symbol is IMethodSymbol;
                edits.Add(isCode
                    ? new SemanticEdit(SemanticEditKind.Update, old.Symbol, member.Symbol, node => MapToOld(oldTree.GetRoot(), newCompilation.SyntaxTrees.Single().GetRoot(), node), runtimeRudeEdit: null)
                    : new SemanticEdit(SemanticEditKind.Update, old.Symbol, member.Symbol));
                declared.Add(new DeltaEdit(member.Kind switch { DeltaEditKind.AddField => DeltaEditKind.ChangeAttributes, DeltaEditKind.AddType => DeltaEditKind.ChangeAttributes, var k => k }, key));
            }
            else
            {
                edits.Add(new SemanticEdit(SemanticEditKind.Insert, null, member.Symbol));
                added.Add(member.Symbol);
                declared.Add(new DeltaEdit(member.Kind switch
                {
                    DeltaEditKind.AddType => DeltaEditKind.AddType,
                    DeltaEditKind.AddField => DeltaEditKind.AddField,
                    _ => DeltaEditKind.AddMethod,
                }, key));
            }
        }
        using var metadata = new MemoryStream();
        using var il = new MemoryStream();
        using var pdb = new MemoryStream();
        bool IsAdded(ISymbol symbol)
        {
            for (var s = symbol; s != null; s = s.ContainingSymbol)
                if (added.Contains(s)) return true;
            return false;
        }
        var result = newCompilation.EmitDifference(_baseline, edits, IsAdded, metadata, il, pdb);
        if (!result.Success)
            throw new Exception("EmitDifference failed:\n" + string.Join("\n", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        if (advance)
        {
            _baseline = result.Baseline!;
            _compilation = newCompilation;
            _sequence++;
        }
        LastProduceTime = timer.Elapsed;
        return new ReloadDelta(Name + ".dll", Mvid, metadata.ToArray(), il.ToArray(), pdb.ToArray(),
            result.UpdatedMethods.Select(h => MetadataTokens.GetToken(h)).ToArray(),
            result.ChangedTypes.Select(h => MetadataTokens.GetToken(h)).ToArray(), declared, advance ? _sequence : _sequence + 1);
    }

    /// <summary>
    /// Maps a node of the new tree to the node at the same position of the old one (what the IDE's syntax matcher
    /// does in the general case). It lets Roslyn reuse lambdas, locals and state machine fields of an edited method.
    /// </summary>
    private static SyntaxNode? MapToOld(SyntaxNode oldRoot, SyntaxNode newRoot, SyntaxNode node)
    {
        var path = new Stack<int>();
        for (var n = node; n != newRoot; n = n.Parent!)
            path.Push(n.Parent!.ChildNodes().ToList().IndexOf(n));
        var current = oldRoot;
        while (path.Count > 0)
        {
            var children = current.ChildNodes().ToList();
            var index = path.Pop();
            if (index >= children.Count) return null;
            current = children[index];
        }
        return current.RawKind == node.RawKind ? current : null;
    }

    private readonly record struct Member(ISymbol Symbol, string Text, DeltaEditKind Kind);

    private static Dictionary<string, Member> Members(CSharpCompilation compilation)
    {
        var result = new Dictionary<string, Member>();
        var tree = compilation.SyntaxTrees.Single();
        var model = compilation.GetSemanticModel(tree);
        foreach (var node in tree.GetRoot().DescendantNodes())
        {
            ISymbol? symbol = null;
            var text = node.ToString();
            var kind = DeltaEditKind.MethodBody;
            switch (node)
            {
                case MethodDeclarationSyntax m: symbol = model.GetDeclaredSymbol(m); break;
                case ConstructorDeclarationSyntax c: symbol = model.GetDeclaredSymbol(c); kind = DeltaEditKind.ConstructorBody; break;
                case AccessorDeclarationSyntax a: symbol = model.GetDeclaredSymbol(a); kind = DeltaEditKind.AccessorBody; break;
                case PropertyDeclarationSyntax { ExpressionBody: { } body } p:
                    symbol = (model.GetDeclaredSymbol(p) as IPropertySymbol)?.GetMethod; text = body.ToString(); kind = DeltaEditKind.AccessorBody; break;
                case VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Parent: FieldDeclarationSyntax f } } v:
                    symbol = model.GetDeclaredSymbol(v); text = f.ToString(); kind = DeltaEditKind.AddField; break;
                case BaseTypeDeclarationSyntax t: symbol = model.GetDeclaredSymbol(t); text = t.Identifier.Text; kind = DeltaEditKind.AddType; break;
            }
            if (symbol == null) continue;
            result[symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.WithMemberOptions(SymbolDisplayMemberOptions.IncludeParameters | SymbolDisplayMemberOptions.IncludeContainingType | SymbolDisplayMemberOptions.IncludeType)) + "#" + (symbol is IMethodSymbol ms ? ms.TypeParameters.Length : 0)] = new Member(symbol, text, kind);
        }
        return result;
    }
}
