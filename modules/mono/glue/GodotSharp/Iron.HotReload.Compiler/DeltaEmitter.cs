// Iron Engine, MIT License.

using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;

namespace Iron.HotReload.Compiler;

/// <summary>A method updated by a delta (metadata token in the original module, and a readable name).</summary>
public sealed record UpdatedMethod(int Token, string Name);

/// <summary>A member whose body was edited (resolved from source, so it names what the user touched, not compiler-generated helpers).</summary>
public sealed record EditedMember(string Kind, string ContainingType, string Name, string FilePath, int Line, bool IsGeneric);

/// <summary>An Edit and Continue delta ready for <c>System.Reflection.Metadata.MetadataUpdater.ApplyUpdate</c>.</summary>
public sealed class DeltaResult
{
    public required Guid ModuleMvid { get; init; }
    public required string AssemblyName { get; init; }
    public required byte[] Metadata { get; init; }
    public required byte[] IL { get; init; }
    public required byte[] Pdb { get; init; }
    /// <summary>1 for the first delta on a baseline, incremented for every delta applied on top of it.</summary>
    public required int Generation { get; init; }
    public required IReadOnlyList<UpdatedMethod> UpdatedMethods { get; init; }
    public required IReadOnlyList<int> ChangedTypeTokens { get; init; }
    public required IReadOnlyList<EditedMember> Edits { get; init; }
    /// <summary>MetadataUpdater capability names the runtime must report for this delta to be applicable.</summary>
    public required IReadOnlyList<string> RequiredCapabilities { get; init; }
}

internal enum DeltaStatus
{
    Ok,
    /// <summary>The changed bodies do not compile.</summary>
    CompileErrors,
    /// <summary>The edit cannot be expressed as a delta; a full rebuild is required.</summary>
    NeedsStructural,
}

internal sealed record DeltaAttempt(DeltaStatus Status, string? Reason, ImmutableArray<Diagnostic> Diagnostics, DeltaResult? Delta, EmitBaseline? Baseline);

/// <summary>
/// The emitted image of one structural build (assembly + portable pdb) together with the Edit and Continue baseline that deltas chain from.
/// </summary>
internal sealed class ModuleState : IDisposable
{
    private static readonly Guid EncLocalSlotMapId = new("755F52A8-91C5-45BE-B4B8-209571E552BD");
    private static readonly Guid EncLambdaAndClosureMapId = new("A643004C-0240-496F-A783-30D64F4979DE");
    private static readonly Guid EncStateMachineStateMapId = new("8B78CD68-2EDE-420B-980B-E15884B8AAA3");

    private readonly PEReader _peReader;
    private readonly MetadataReader _peMetadata;
    private readonly MetadataReaderProvider _pdbProvider;
    private readonly MetadataReader _pdbReader;
    private readonly ModuleMetadata _module;
    // Rows the module has. Deltas never add any (see below), so a row beyond these is an addition.
    private readonly int _moduleTypes, _moduleMethods, _moduleFields;
    // CoreCLR (.NET 11) crashes with an AccessViolation once code that a delta added to or changed has run and a delta adds members (a lambda: a method
    // and, for a static one, a field of the shared <>c class). Random edit sequences found it for a lambda added after any earlier delta, after an edit of
    // another member or of a lambda in the shared <>c class, replacing one lambda by another in the same member, adding a removed one back, and for a
    // static lambda added to code that had only run (Iron.HotReload.Compiler.Tests DeltaAddsAreRefused). Editing, removing and renaming bodies never
    // crashed, so a save that adds anything, or removes or replaces a lambda (which can reuse a freed slot and add no rows), is a structural build.

    public byte[] PeBytes { get; }
    public byte[] PdbBytes { get; }
    public Guid Mvid { get; }
    public EmitBaseline Baseline { get; private set; }
    public int Generation { get; private set; }

    private ModuleState(CSharpCompilation compilation, byte[] pe, byte[] pdb)
    {
        PeBytes = pe;
        PdbBytes = pdb;
        _peReader = new PEReader(ImmutableArray.Create(pe));
        _peMetadata = _peReader.GetMetadataReader();
        _pdbProvider = MetadataReaderProvider.FromPortablePdbImage(ImmutableArray.Create(pdb));
        _pdbReader = _pdbProvider.GetMetadataReader();
        _module = ModuleMetadata.CreateFromImage(ImmutableArray.Create(pe));
        Mvid = _peMetadata.GetGuid(_peMetadata.GetModuleDefinition().Mvid);
        _moduleTypes = _peMetadata.GetTableRowCount(TableIndex.TypeDef);
        _moduleMethods = _peMetadata.GetTableRowCount(TableIndex.MethodDef);
        _moduleFields = _peMetadata.GetTableRowCount(TableIndex.Field);
        Baseline = EmitBaseline.CreateInitialBaseline(compilation, _module, DebugInformation, LocalSignature, hasPortableDebugInformation: true);
    }

    public static ModuleState Create(CSharpCompilation compilation, byte[] pe, byte[] pdb) => new(compilation, pe, pdb);

    private EditAndContinueMethodDebugInformation DebugInformation(MethodDefinitionHandle handle)
    {
        var slots = ImmutableArray<byte>.Empty;
        var lambdas = ImmutableArray<byte>.Empty;
        var states = ImmutableArray<byte>.Empty;
        foreach (var entry in _pdbReader.GetCustomDebugInformation(handle)) // the parent of the EnC records is the MethodDef row
        {
            var information = _pdbReader.GetCustomDebugInformation(entry);
            var kind = _pdbReader.GetGuid(information.Kind);
            var blob = _pdbReader.GetBlobContent(information.Value);
            if (kind == EncLocalSlotMapId) slots = blob;
            else if (kind == EncLambdaAndClosureMapId) lambdas = blob;
            else if (kind == EncStateMachineStateMapId) states = blob;
        }
        return EditAndContinueMethodDebugInformation.Create(slots, lambdas, states);
    }

    private StandaloneSignatureHandle LocalSignature(MethodDefinitionHandle handle)
    {
        var definition = _peMetadata.GetMethodDefinition(handle);
        return definition.RelativeVirtualAddress == 0 ? default : _peReader.GetMethodBody(definition.RelativeVirtualAddress).LocalSignature;
    }

    /// <summary>Emits a delta for the given body edits. <paramref name="previous"/> must be the compilation the current baseline describes.</summary>
    public DeltaAttempt EmitDelta(
        CSharpCompilation previous, CSharpCompilation next, IReadOnlyList<(SyntaxTree Old, SyntaxTree New, TreeChange Change)> changes,
        IReadOnlySet<string> runtimeCapabilities, CancellationToken cancellationToken)
    {
        var edits = new List<SemanticEdit>();
        var described = new List<EditedMember>();
        var generic = false;
        var diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();

        // Bind only the edited members first: type errors in a changed body are reported here, in a few milliseconds,
        // instead of costing a whole-program compile.
        foreach (var (oldTree, newTree, change) in changes)
        {
            var oldModel = previous.GetSemanticModel(oldTree);
            var newModel = next.GetSemanticModel(newTree);
            var textChanges = newTree.GetChanges(oldTree);
            foreach (var edit in change.Edits)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var errors = newModel.GetDiagnostics(edit.NewOwner.FullSpan, cancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
                if (errors.Length > 0)
                {
                    diagnostics.AddRange(errors);
                    continue;
                }
                var oldSymbol = Resolve(oldModel, edit.OldOwner, cancellationToken);
                var newSymbol = Resolve(newModel, edit.NewOwner, cancellationToken);
                if (oldSymbol is null || newSymbol is null)
                    return Fail(DeltaStatus.NeedsStructural, $"cannot resolve the edited member {edit.ContainingType}.{edit.MemberName}");
                generic |= newSymbol.IsGenericMethod || newSymbol.ContainingType.IsGenericType;
                var map = new SyntaxMap(edit.OldOwner, edit.NewOwner, textChanges);
                // A lambda that is new, gone or replaced by another one in the same member (the count stays equal) may reuse a freed slot and add no rows at all.
                var kept = Functions(edit.NewOwner).Select(map.Map).ToList();
                if (kept.Contains(null) || Functions(edit.OldOwner).Any(f => !kept.Contains(f)))
                    return Fail(DeltaStatus.NeedsStructural, $"{edit.ContainingType}.{edit.MemberName} adds, removes or replaces a lambda, which the runtime cannot take safely");
                edits.Add(new SemanticEdit(SemanticEditKind.Update, oldSymbol, newSymbol, map.Map));
                described.Add(new EditedMember(edit.MemberKind, edit.ContainingType, edit.MemberName, newTree.FilePath, edit.Line, newSymbol.IsGenericMethod || newSymbol.ContainingType.IsGenericType));
            }
        }
        if (diagnostics.Count > 0)
            return new DeltaAttempt(DeltaStatus.CompileErrors, "the edited members do not compile", diagnostics.ToImmutable(), null, null);
        if (edits.Count == 0)
            return Fail(DeltaStatus.NeedsStructural, "no semantic edits were produced");

        using var metadata = new MemoryStream();
        using var il = new MemoryStream();
        using var pdb = new MemoryStream();
        EmitDifferenceResult result;
        try
        {
            result = next.EmitDifference(Baseline, edits, _ => false, metadata, il, pdb, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return Fail(DeltaStatus.NeedsStructural, "EmitDifference threw " + e.GetType().Name + ": " + e.Message);
        }
        if (!result.Success)
        {
            var error = result.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
            return new DeltaAttempt(DeltaStatus.NeedsStructural, "EmitDifference refused the edit: " + (error is null ? "unknown error" : $"{error.Id} {error.GetMessage()}"),
                result.Diagnostics, null, null);
        }

        var metadataBytes = metadata.ToArray();
        if (AddedRows(metadataBytes) is { } additions)
            return new DeltaAttempt(DeltaStatus.NeedsStructural, $"the delta adds {additions}, which the runtime cannot take safely", result.Diagnostics, null, null);
        if (generic && !runtimeCapabilities.Contains("GenericUpdateMethod"))
            return new DeltaAttempt(DeltaStatus.NeedsStructural, "the delta updates a generic method, which needs the runtime capability GenericUpdateMethod", result.Diagnostics, null, null);

        var delta = new DeltaResult
        {
            ModuleMvid = Mvid,
            AssemblyName = next.AssemblyName ?? "",
            Metadata = metadataBytes,
            IL = il.ToArray(),
            Pdb = pdb.ToArray(),
            Generation = Generation + 1,
            UpdatedMethods = result.UpdatedMethods.Select(h => new UpdatedMethod(MetadataTokens.GetToken(h), MethodName(h))).ToArray(),
            ChangedTypeTokens = result.ChangedTypes.Select(h => MetadataTokens.GetToken(h)).ToArray(),
            Edits = described,
            RequiredCapabilities = generic ? ["Baseline", "GenericUpdateMethod"] : ["Baseline"],
        };
        return new DeltaAttempt(DeltaStatus.Ok, null, result.Diagnostics, delta, result.Baseline);

        static DeltaAttempt Fail(DeltaStatus status, string reason) => new(status, reason, ImmutableArray<Diagnostic>.Empty, null, null);
    }

    /// <summary>Makes a successful delta the new baseline. Called only when the service commits the compile.</summary>
    public void Advance(EmitBaseline baseline)
    {
        Baseline = baseline;
        Generation++;
    }

    /// <summary>Lambdas, anonymous methods, local functions and query clauses of a member: what the compiler lowers to methods of its own.</summary>
    private static IEnumerable<SyntaxNode> Functions(SyntaxNode member)
        => member.DescendantNodes().Where(n => n is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or QueryClauseSyntax or SelectOrGroupClauseSyntax);

    private static IMethodSymbol? Resolve(SemanticModel model, SyntaxNode owner, CancellationToken cancellationToken)
    {
        var symbol = owner switch
        {
            PropertyDeclarationSyntax p => (model.GetDeclaredSymbol(p, cancellationToken) as IPropertySymbol)?.GetMethod,
            IndexerDeclarationSyntax i => (model.GetDeclaredSymbol(i, cancellationToken) as IPropertySymbol)?.GetMethod,
            _ => model.GetDeclaredSymbol(owner, cancellationToken) as IMethodSymbol,
        };
        return symbol?.PartialImplementationPart ?? symbol;
    }

    /// <summary>What the delta adds to the module, in words, or null when it only changes method bodies.</summary>
    private string? AddedRows(byte[] metadataDelta)
    {
        using var provider = MetadataReaderProvider.FromMetadataImage(ImmutableArray.Create(metadataDelta));
        var parts = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var entry in provider.GetMetadataReader().GetEditAndContinueLogEntries())
        {
            if (entry.Operation != EditAndContinueOperation.Default)
            {
                parts.Add(entry.Operation.ToString());
                continue;
            }
            var row = MetadataTokens.GetRowNumber(entry.Handle);
            if (!MetadataTokens.TryGetTableIndex(entry.Handle.Kind, out var table)) continue;
            if (table == TableIndex.TypeDef && row > _moduleTypes) parts.Add("types");
            else if (table == TableIndex.MethodDef && row > _moduleMethods) parts.Add("methods");
            else if (table == TableIndex.Field && row > _moduleFields) parts.Add("fields");
        }
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    private string MethodName(MethodDefinitionHandle handle)
    {
        if (MetadataTokens.GetRowNumber(handle) > _moduleMethods) return "<added method " + MetadataTokens.GetRowNumber(handle) + ">";
        var method = _peMetadata.GetMethodDefinition(handle);
        var type = _peMetadata.GetTypeDefinition(method.GetDeclaringType());
        var names = new List<string> { _peMetadata.GetString(method.Name) };
        while (true)
        {
            names.Add(_peMetadata.GetString(type.Name));
            if (!type.GetDeclaringType().IsNil) { type = _peMetadata.GetTypeDefinition(type.GetDeclaringType()); continue; }
            var ns = _peMetadata.GetString(type.Namespace);
            if (ns.Length > 0) names.Add(ns);
            break;
        }
        names.Reverse();
        return string.Join('.', names);
    }

    public void Dispose()
    {
        _module.Dispose();
        _pdbProvider.Dispose();
        _peReader.Dispose();
    }

    /// <summary>
    /// Maps nodes of the edited member in the new tree to their counterparts in the old one, by translating positions through the text
    /// changes. Nodes that begin inside an edited region have no counterpart; nodes before or after an edit map exactly, and nodes that
    /// merely contain an edit (a lambda whose body changed) map by their unchanged start.
    /// </summary>
    private sealed class SyntaxMap
    {
        private readonly SyntaxNode _oldOwner;
        private readonly SyntaxNode _newOwner;
        private readonly List<(int NewStart, int NewEnd, int Shift)> _regions = new();
        private readonly Dictionary<(int Start, int Kind), List<SyntaxNode>> _oldNodes = new();

        public SyntaxMap(SyntaxNode oldOwner, SyntaxNode newOwner, IList<TextChange> changes)
        {
            _oldOwner = oldOwner;
            _newOwner = newOwner;
            var delta = 0;
            foreach (var change in changes.OrderBy(c => c.Span.Start))
            {
                var newStart = change.Span.Start + delta;
                var newLength = change.NewText?.Length ?? 0;
                delta += newLength - change.Span.Length;
                _regions.Add((newStart, newStart + newLength, delta));
            }
            foreach (var node in oldOwner.DescendantNodesAndSelf())
            {
                var key = (node.SpanStart, node.RawKind);
                if (!_oldNodes.TryGetValue(key, out var list)) _oldNodes[key] = list = new List<SyntaxNode>(1);
                list.Add(node);
            }
        }

        public SyntaxNode? Map(SyntaxNode node)
        {
            var position = node.SpanStart;
            var shift = 0;
            foreach (var (newStart, newEnd, afterShift) in _regions)
            {
                if (position < newStart) break;
                if (position < newEnd) return null; // starts inside replaced text
                shift = afterShift;
            }
            if (!_oldNodes.TryGetValue((position - shift, node.RawKind), out var candidates)) return null;
            var index = 0;
            for (var ancestor = node.Parent; ancestor is not null && ancestor != _newOwner.Parent; ancestor = ancestor.Parent)
                if (ancestor.SpanStart == node.SpanStart && ancestor.RawKind == node.RawKind) index++;
            return index < candidates.Count ? candidates[index] : null;
        }
    }
}
