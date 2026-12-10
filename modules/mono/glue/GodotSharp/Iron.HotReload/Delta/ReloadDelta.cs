namespace Iron.HotReload;

/// <summary>What an edit did to the program, as far as the delta applier needs to know.</summary>
public enum DeltaEditKind
{
    /// <summary>A method body changed. This covers lambdas, local functions, async and iterator bodies of that method.</summary>
    MethodBody,
    ConstructorBody,
    /// <summary>A property, indexer or event accessor body changed.</summary>
    AccessorBody,
    LambdaBody,
    AsyncMethodBody,
    IteratorBody,
    LocalFunctionBody,
    /// <summary>A method was added (this includes a signature change, which is a delete plus an add).</summary>
    AddMethod,
    AddField,
    AddType,
    ChangeSignature,
    /// <summary>An attribute was added, removed or changed. Godot exports, signals and tool flags are attributes.</summary>
    ChangeAttributes,
    /// <summary>A generic method or a member of a generic type changed.</summary>
    ChangeGeneric,
    Other,
}

public sealed record DeltaEdit(DeltaEditKind Kind, string Member)
{
    /// <summary>True for the edits that cannot change anything Godot or user code can observe except behavior.</summary>
    public bool IsBodyOnly => Kind is DeltaEditKind.MethodBody or DeltaEditKind.ConstructorBody or DeltaEditKind.AccessorBody
        or DeltaEditKind.LambdaBody or DeltaEditKind.AsyncMethodBody or DeltaEditKind.IteratorBody or DeltaEditKind.LocalFunctionBody;
}

/// <summary>
/// One Edit and Continue delta produced by the compiler for the module that is currently loaded: the three
/// streams <c>MetadataUpdater.ApplyUpdate</c> takes plus what the compiler says the delta contains.
/// </summary>
/// <param name="ModuleName">File name of the module the delta was produced for, for diagnostics.</param>
/// <param name="ModuleVersionId">MVID of the baseline module. A delta only applies to the assembly with this MVID.</param>
/// <param name="Metadata">Metadata delta (EnC .dmeta).</param>
/// <param name="IL">IL delta (.dil).</param>
/// <param name="Pdb">Portable PDB delta (.dpdb). May be empty.</param>
/// <param name="UpdatedMethods">MethodDef tokens whose bodies were replaced.</param>
/// <param name="UpdatedTypes">TypeDef tokens of the types that changed.</param>
/// <param name="Edits">What the compiler classified each edit as. The applier also inspects the metadata and never trusts this alone.</param>
/// <param name="Sequence">
/// 1-based position in the delta chain of this module (1 is the first delta after the baseline was loaded). The
/// applier refuses a delta whose position is not the next one, because deltas must be applied in order and
/// exactly once. Zero means the producer does not number its deltas. A delta the applier refused is not part of the
/// chain: after any <see cref="DeltaStatus.NeedsSwap"/> the producer must start a new chain from the assembly the swap loads.
/// </param>
/// <param name="RequiredCapabilities">
/// The Edit and Continue capabilities the runtime must report to take this delta (GenericUpdateMethod for an edited generic method, for example).
/// The applier refuses with <see cref="DeltaRefusal.MissingCapability"/> when its runtime lacks one. Null when the producer does not say.
/// </param>
public sealed record ReloadDelta(
    string ModuleName,
    Guid ModuleVersionId,
    byte[] Metadata,
    byte[] IL,
    byte[] Pdb,
    IReadOnlyList<int> UpdatedMethods,
    IReadOnlyList<int> UpdatedTypes,
    IReadOnlyList<DeltaEdit> Edits,
    int Sequence = 0,
    IReadOnlyList<string>? RequiredCapabilities = null);

public enum DeltaStatus
{
    /// <summary>The delta is live: the next call of an edited method runs the new body.</summary>
    Applied,
    /// <summary>Nothing was applied (or the module is no longer trustworthy): load a new assembly generation instead.</summary>
    NeedsSwap,
    /// <summary>A swap or another delta is in progress. Nothing was applied; ask again on a later frame.</summary>
    Busy,
}

public enum DeltaRefusal
{
    None,
    /// <summary>Disabled by setting.</summary>
    Disabled,
    /// <summary>The runtime cannot take deltas (DOTNET_MODIFIABLE_ASSEMBLIES was not set before it started).</summary>
    RuntimeUnsupported,
    DebuggerAttached,
    /// <summary>The module was not built with Debug codegen, so the runtime treats it as not editable.</summary>
    NotEditable,
    /// <summary>No loaded assembly has the delta's MVID.</summary>
    ModuleMismatch,
    /// <summary>The delta is not the next one of its chain.</summary>
    OutOfSequence,
    /// <summary>An earlier apply failed part way, so the live code may be half updated until a swap replaces it.</summary>
    Tainted,
    /// <summary>The edit adds or changes something that needs a new assembly: field, type, method, signature.</summary>
    RudeEdit,
    /// <summary>The edit changes attributes, which is how Godot sees exports, signals and tool scripts.</summary>
    ScriptVisible,
    /// <summary>Generic methods and members of generic types are never patched in place.</summary>
    Generic,
    /// <summary>The delta cannot be parsed or names things that are not in the loaded module.</summary>
    MalformedDelta,
    MissingCapability,
    /// <summary>The runtime rejected the delta or threw while applying it.</summary>
    ApplyFailed,
}

public sealed record DeltaResult(
    DeltaStatus Status,
    DeltaRefusal Refusal,
    string? Reason,
    TimeSpan InspectTime,
    TimeSpan ApplyTime,
    TimeSpan HandlerTime,
    IReadOnlyList<string> Methods,
    bool AssemblyUnchanged,
    IReadOnlyList<string> Warnings)
{
    public bool Applied => Status == DeltaStatus.Applied;
    public TimeSpan Total => InspectTime + ApplyTime + HandlerTime;

    internal static DeltaResult Swap(DeltaRefusal refusal, string reason, TimeSpan inspect = default, bool unchanged = true)
        => new(DeltaStatus.NeedsSwap, refusal, reason, inspect, default, default, Array.Empty<string>(), unchanged, Array.Empty<string>());
}
