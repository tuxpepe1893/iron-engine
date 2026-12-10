using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.CompilerServices;

namespace Iron.HotReload;

public sealed record DeltaFinding(DeltaRefusal Refusal, string Description);

/// <summary>What a metadata delta will do to the loaded module, derived from its EnC log.</summary>
public sealed class DeltaInspection
{
    internal DeltaInspection(IReadOnlyList<int> updatedMethods, IReadOnlyList<int> updatedTypes, IReadOnlyList<DeltaFinding> findings)
    {
        UpdatedMethods = updatedMethods;
        UpdatedTypes = updatedTypes;
        Findings = findings;
    }

    /// <summary>MethodDef tokens of existing methods whose body the delta replaces.</summary>
    public IReadOnlyList<int> UpdatedMethods { get; }

    /// <summary>TypeDef tokens of the types that own those methods.</summary>
    public IReadOnlyList<int> UpdatedTypes { get; }

    /// <summary>Everything in the delta that is more than replacing method bodies. Empty means body-only.</summary>
    public IReadOnlyList<DeltaFinding> Findings { get; }

    public bool IsBodyOnly => Findings.Count == 0;
}

/// <summary>
/// Reads the EnC log of a metadata delta. The compiler's classification of its edits is advisory: the log is what
/// the runtime will actually do to the module, so the policy decides from the log.
/// <para>
/// A delta replaces the bodies of methods that exist. Anything it adds (a type, method or field, whoever wrote it:
/// the closure of a new lambda and the state machine of a new async method count too), any other EnC operation,
/// a changed field or signature, and any attribute change on a member the user wrote is a finding.
/// The rule for additions is <see cref="DeltaAdditions"/>, the same one the compiler applies when it produces deltas.
/// </para>
/// </summary>
public static class DeltaInspector
{
    public static DeltaInspection Inspect(byte[] metadataDelta, Module module)
    {
        ArgumentNullException.ThrowIfNull(metadataDelta);
        ArgumentNullException.ThrowIfNull(module);
        MetadataReaderProvider provider;
        List<EditAndContinueLogEntry> log;
        try
        {
            provider = MetadataReaderProvider.FromMetadataImage(ImmutableArray.Create(metadataDelta));
            log = provider.GetMetadataReader().GetEditAndContinueLogEntries().ToList();
        }
        catch (Exception exception) when (exception is BadImageFormatException or InvalidOperationException or ArgumentException)
        {
            return new DeltaInspection(Array.Empty<int>(), Array.Empty<int>(),
                new[] { new DeltaFinding(DeltaRefusal.MalformedDelta, "the metadata delta cannot be read: " + exception.Message) });
        }
        using (provider)
        {
            var reader = provider.GetMetadataReader();
            var findings = new List<DeltaFinding>();
            var methods = new List<int>();
            var types = new List<int>();

            // What the compiler refuses to produce (DeltaAdditions, the one shared definition): a delta only replaces bodies of methods that exist.
            if (DeltaAdditions.Find(log, (table, row) => !RowExists(module, MetadataTokens.GetToken(MetadataTokens.EntityHandle(table, row)))) is { } additions)
                return new DeltaInspection(methods, types, new[] { new DeltaFinding(DeltaRefusal.RudeEdit, $"adds {additions}") });

            foreach (var entry in log)
            {
                var token = MetadataTokens.GetToken(entry.Handle);
                switch (entry.Handle.Kind)
                {
                    case HandleKind.MethodDefinition:
                    {
                        methods.Add(token);
                        var method = module.ResolveMethod(token)!;
                        if (method.IsGenericMethod || method.DeclaringType is { IsGenericType: true })
                            findings.Add(new DeltaFinding(DeltaRefusal.Generic, $"changes generic code {method.DeclaringType}.{method.Name}"));
                        else if (method.DeclaringType != null && !types.Contains(method.DeclaringType.MetadataToken))
                            types.Add(method.DeclaringType.MetadataToken);
                        break;
                    }
                    case HandleKind.TypeDefinition:
                        findings.Add(new DeltaFinding(DeltaRefusal.RudeEdit, $"changes the definition of type 0x{token:X8}"));
                        break;
                    case HandleKind.FieldDefinition:
                        // Closure and state machine fields are re-emitted when the compiler regenerates them.
                        if (!FieldIsGenerated(module, token))
                            findings.Add(new DeltaFinding(DeltaRefusal.ScriptVisible, $"changes field 0x{token:X8}"));
                        break;
                    case HandleKind.CustomAttribute:
                    {
                        var attribute = reader.GetCustomAttribute((CustomAttributeHandle)MapRow(reader, log, entry.Handle));
                        var parent = MetadataTokens.GetToken(attribute.Parent);
                        var constructor = ResolveConstructor(module, MetadataTokens.GetToken(attribute.Constructor));
                        if (constructor != null)
                        {
                            // Known attribute type: only the ones the compiler emits for its own members are body edits.
                            if (IsCompilerAttribute(constructor.DeclaringType!)) break;
                            findings.Add(new DeltaFinding(DeltaRefusal.ScriptVisible, $"adds attribute {constructor.DeclaringType!.Name} to 0x{parent:X8}"));
                            break;
                        }
                        // The attribute type is first used by this delta. Fine on a parameter or the like, and on what the compiler synthesized.
                        if (!MethodExists(module, parent) && !TypeExists(module, parent)) break;
                        if (MethodExists(module, parent) && (MethodGenerated(module, parent) || IsStateMachineStub(module.ResolveMethod(parent)!))) break; // MoveNext of a state machine class, or an async method re-pointed at it
                        findings.Add(new DeltaFinding(DeltaRefusal.ScriptVisible, $"changes attributes of 0x{parent:X8}"));
                        break;
                    }
                    case HandleKind.Constant:
                    {
                        // The compiler re-emits the default values of the parameters of a method it updates (an async method with an
                        // optional parameter, for example). A body edit cannot change them: the classification of the edit and the
                        // signature of the updated method guarantee that. A constant of a field is a different matter.
                        var constant = reader.GetConstant((ConstantHandle)MapRow(reader, log, entry.Handle));
                        if (constant.Parent.Kind != HandleKind.Parameter)
                            findings.Add(new DeltaFinding(DeltaRefusal.RudeEdit, $"{entry.Handle.Kind} 0x{token:X8}"));
                        break;
                    }
                    case HandleKind.Parameter:
                    case HandleKind.ModuleDefinition:
                    case HandleKind.AssemblyReference:
                    case HandleKind.TypeReference:
                    case HandleKind.MemberReference:
                    case HandleKind.TypeSpecification:
                    case HandleKind.MethodSpecification:
                    case HandleKind.StandaloneSignature:
                    case HandleKind.DeclarativeSecurityAttribute:
                    case HandleKind.MethodImplementation:
                    case HandleKind.InterfaceImplementation:
                        break;
                    default:
                        // Properties, events, nested class rows etc. only change when a member or type is added or changed.
                        findings.Add(new DeltaFinding(DeltaRefusal.RudeEdit, $"{entry.Handle.Kind} 0x{token:X8}"));
                        break;
                }
            }
            return new DeltaInspection(methods, types, findings);
        }
    }

    private static EntityHandle MapRow(MetadataReader reader, List<EditAndContinueLogEntry> log, EntityHandle logHandle)
    {
        // Delta tables hold only the changed rows in token order, so the n-th row of a table is the n-th log entry of it.
        var token = MetadataTokens.GetToken(logHandle);
        var row = 0;
        foreach (var h in reader.GetEditAndContinueMapEntries())
        {
            var t = MetadataTokens.GetToken(h);
            if (t >> 24 != token >> 24) continue;
            row++;
            if (t == token) return MetadataTokens.EntityHandle((TableIndex)(token >> 24), row);
        }
        throw new BadImageFormatException("The delta log names a row its map does not contain.");
    }

    private static bool RowExists(Module module, int token) => (token >> 24) switch
    {
        0x02 => TypeExists(module, token),
        0x06 => MethodExists(module, token),
        _ => FieldExists(module, token),
    };

    private static bool FieldExists(Module module, int token)
    {
        try { return module.ResolveField(token) != null; } catch (ArgumentException) { return false; }
    }

    private static bool TypeExists(Module module, int token)
    {
        try { return module.ResolveType(token) != null; } catch (ArgumentException) { return false; }
    }

    private static bool MethodExists(Module module, int token)
    {
        try { return module.ResolveMethod(token) != null; } catch (ArgumentException) { return false; }
    }

    private static bool IsGeneratedType(Module module, int token)
    {
        var type = module.ResolveType(token);
        for (var t = type; t != null; t = t.DeclaringType)
            if (t.Name.StartsWith('<') || t.IsDefined(typeof(CompilerGeneratedAttribute), false)) return true;
        return false;
    }

    private static bool MethodGenerated(Module module, int token)
        => MethodExists(module, token) && module.ResolveMethod(token) is { } m && (m.Name.StartsWith('<') || m.IsDefined(typeof(CompilerGeneratedAttribute), false) || (m.DeclaringType != null && IsGeneratedType(module, m.DeclaringType.MetadataToken)));

    private static bool FieldIsGenerated(Module module, int token)
    {
        try { return module.ResolveField(token) is { DeclaringType: { } owner } && IsGeneratedType(module, owner.MetadataToken); }
        catch (ArgumentException) { return false; }
    }

    private static bool IsStateMachineStub(MethodBase method)
        => method.IsDefined(typeof(AsyncStateMachineAttribute), false) || method.IsDefined(typeof(IteratorStateMachineAttribute), false) ||
           method.IsDefined(typeof(AsyncIteratorStateMachineAttribute), false);

    private static MethodBase? ResolveConstructor(Module module, int token)
    {
        try { return module.ResolveMethod(token); } catch (ArgumentException) { return null; }
    }

    private static readonly HashSet<string> CompilerAttributes = new(StringComparer.Ordinal)
    {
        "CompilerGeneratedAttribute", "DebuggerHiddenAttribute", "DebuggerStepThroughAttribute", "DebuggerNonUserCodeAttribute",
        "AsyncStateMachineAttribute", "IteratorStateMachineAttribute", "AsyncIteratorStateMachineAttribute", "AsyncMethodBuilderAttribute",
        "NullableAttribute", "NullableContextAttribute", "IsReadOnlyAttribute", "IsByRefLikeAttribute", "DebuggerBrowsableAttribute",
    };

    private static bool IsCompilerAttribute(Type attribute)
        => CompilerAttributes.Contains(attribute.Name) &&
           (attribute.Namespace is "System.Runtime.CompilerServices" or "System.Diagnostics" or "Microsoft.CodeAnalysis" or "System.Runtime.CompilerServices.Internal" or "");
}
