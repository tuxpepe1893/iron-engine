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
    /// <summary>True when the delta adds methods, fields, types, properties or events (for example a new lambda). Needs the runtime capabilities listed in <see cref="RequiredCapabilities"/>.</summary>
    public bool AddsMembers { get; init; }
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
    // Rows the baseline has: the module's own, plus what the deltas applied so far added (a later delta that edits an added method adds nothing).
    private int _typeCount, _methodCount, _fieldCount;
    private readonly int _moduleTypes, _moduleMethods;
    private (int Types, int Methods, int Fields) _afterDelta;
    // The runtime crashes (AccessViolation on the next call) when a delta adds members while updating a method that an earlier delta updated
    // without adding any (an edited body, a removed lambda that is added back), so such a save is a structural build. Keyed by type and member name.
    // The same crash comes when a lambda an earlier delta removed from a method is added back (it reuses the deleted slot and adds no rows).
    private HashSet<string> _plainUpdated = new(), _plainUpdatedAfterDelta = new(), _removedFrom = new(), _removedFromAfterDelta = new();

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
        _typeCount = _moduleTypes = _peMetadata.GetTableRowCount(TableIndex.TypeDef);
        _methodCount = _moduleMethods = _peMetadata.GetTableRowCount(TableIndex.MethodDef);
        _fieldCount = _peMetadata.GetTableRowCount(TableIndex.Field);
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
        var removedNow = new HashSet<string>();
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
                var key = edit.ContainingType + "." + edit.MemberName;
                var kept = Functions(edit.NewOwner).Select(map.Map).ToList();
                if (_removedFrom.Contains(key) && kept.Contains(null))
                    return Fail(DeltaStatus.NeedsStructural, $"{key} gets a lambda after an earlier delta removed one from it, which the runtime cannot take");
                if (Functions(edit.OldOwner).Any(f => !kept.Contains(f))) removedNow.Add(key);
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
        var (additions, needed) = DescribeAdditions(metadataBytes);
        var keys = described.Select(e => e.ContainingType + "." + e.Name).ToArray();
        if (needed.Count > 0 && keys.Any(_plainUpdated.Contains))
            return new DeltaAttempt(DeltaStatus.NeedsStructural, $"the delta adds {additions} to a member an earlier delta updated without adding, which the runtime cannot take", result.Diagnostics, null, null);
        _removedFromAfterDelta = new HashSet<string>(_removedFrom);
        _removedFromAfterDelta.UnionWith(removedNow);
        _plainUpdatedAfterDelta = new HashSet<string>(_plainUpdated);
        if (needed.Count > 0) _plainUpdatedAfterDelta.ExceptWith(keys); else _plainUpdatedAfterDelta.UnionWith(keys);
        if (generic) needed.Add("GenericUpdateMethod");
        var missing = needed.Where(c => !runtimeCapabilities.Contains(c)).ToArray();
        if (missing.Length > 0)
            return new DeltaAttempt(DeltaStatus.NeedsStructural, $"the delta adds {additions}, which needs the runtime capabilities {string.Join(", ", missing)}", result.Diagnostics, null, null);

        var capabilities = new List<string> { "Baseline" };
        capabilities.AddRange(needed);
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
            AddsMembers = additions is not null,
            RequiredCapabilities = capabilities,
        };
        return new DeltaAttempt(DeltaStatus.Ok, null, result.Diagnostics, delta, result.Baseline);

        static DeltaAttempt Fail(DeltaStatus status, string reason) => new(status, reason, ImmutableArray<Diagnostic>.Empty, null, null);
    }

    /// <summary>Makes a successful delta the new baseline. Called only when the service commits the compile.</summary>
    public void Advance(EmitBaseline baseline)
    {
        Baseline = baseline;
        (_typeCount, _methodCount, _fieldCount) = _afterDelta;
        _plainUpdated = _plainUpdatedAfterDelta;
        _removedFrom = _removedFromAfterDelta;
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

    /// <summary>
    /// What the delta adds to the module, in words (null when it adds nothing), and the runtime capabilities that needs. A method, property or
    /// event added to a type the module has needs AddMethodToExistingType, a field AddStaticFieldToExistingType or AddInstanceFieldToExistingType
    /// (the Generic variants when the type is generic), a new type NewTypeDefinition.
    /// </summary>
    private (string? Description, SortedSet<string> Capabilities) DescribeAdditions(byte[] metadataDelta)
    {
        using var provider = MetadataReaderProvider.FromMetadataImage(ImmutableArray.Create(metadataDelta));
        var reader = provider.GetMetadataReader();
        var log = reader.GetEditAndContinueLogEntries().ToList();
        var parts = new SortedSet<string>(StringComparer.Ordinal);
        var capabilities = new SortedSet<string>(StringComparer.Ordinal);
        var counts = (Types: _typeCount, Methods: _methodCount, Fields: _fieldCount);
        for (var i = 0; i < log.Count; i++)
        {
            var handle = log[i].Handle;
            var operation = log[i].Operation;
            var table = MetadataTokens.TryGetTableIndex(handle.Kind, out var t) ? t : TableIndex.Module;
            var row = MetadataTokens.GetRowNumber(handle);
            if (operation != EditAndContinueOperation.Default)
            {
                parts.Add(operation.ToString());
                // The log names the owner (a type row) and then the added row.
                if (table != TableIndex.TypeDef || row > _typeCount || i + 1 >= log.Count) continue;
                var generic = IsGeneric(MetadataTokens.TypeDefinitionHandle(row));
                switch (operation)
                {
                    case EditAndContinueOperation.AddMethod or EditAndContinueOperation.AddProperty or EditAndContinueOperation.AddEvent:
                        capabilities.Add(generic ? "GenericAddMethodToExistingType" : "AddMethodToExistingType");
                        break;
                    case EditAndContinueOperation.AddField:
                        var isStatic = (reader.GetFieldDefinition((FieldDefinitionHandle)MapRow(reader, log[i + 1].Handle)).Attributes & FieldAttributes.Static) != 0;
                        capabilities.Add(generic ? "GenericAddFieldToExistingType" : isStatic ? "AddStaticFieldToExistingType" : "AddInstanceFieldToExistingType");
                        break;
                }
            }
            else if (table == TableIndex.TypeDef && row > _typeCount) { parts.Add("types"); capabilities.Add("NewTypeDefinition"); counts.Types = Math.Max(counts.Types, row); }
            else if (table == TableIndex.MethodDef && row > _methodCount) { parts.Add("methods"); counts.Methods = Math.Max(counts.Methods, row); }
            else if (table == TableIndex.Field && row > _fieldCount) { parts.Add("fields"); counts.Fields = Math.Max(counts.Fields, row); }
        }
        _afterDelta = counts;
        return (parts.Count == 0 ? null : string.Join(", ", parts), capabilities);
    }

    private bool IsGeneric(TypeDefinitionHandle handle)
    {
        // A type an earlier delta added is not in the image: assume the worst (closures of a generic method are generic).
        if (MetadataTokens.GetRowNumber(handle) > _moduleTypes) return true;
        for (; !handle.IsNil; handle = _peMetadata.GetTypeDefinition(handle).GetDeclaringType())
            if (_peMetadata.GetTypeDefinition(handle).GetGenericParameters().Count > 0) return true;
        return false;
    }

    /// <summary>Delta tables hold only the changed rows in token order, so the n-th row of a table is the n-th map entry of it.</summary>
    private static EntityHandle MapRow(MetadataReader delta, EntityHandle logHandle)
    {
        var token = MetadataTokens.GetToken(logHandle);
        var row = 0;
        foreach (var entry in delta.GetEditAndContinueMapEntries())
        {
            var t = MetadataTokens.GetToken(entry);
            if (t >> 24 != token >> 24) continue;
            row++;
            if (t == token) return MetadataTokens.EntityHandle((TableIndex)(token >> 24), row);
        }
        throw new BadImageFormatException("The delta log names a row its map does not contain.");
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
