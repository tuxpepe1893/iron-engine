// Portions Copyright (c) 2025 Facepunch Studios Ltd. MIT License.
// Derived from Facepunch/sbox-public engine/Sandbox.Hotload/Hotload.cs and UpdateReferences.cs @ d8a8c6ce.
// Adapted for Iron Engine: the engine never mutates the outgoing object graph. Every reachable instance is
// copied into a detached candidate graph (so a failed reload leaves the running game untouched), reload
// problems either reject the transaction (strict) or are reported and discarded (lenient), and the
// Sentry, Mono.Cecil and MonoMod dependencies are replaced by System.Reflection.Metadata.

using System.Diagnostics;
using System.Reflection;

namespace Iron.HotReload;

/// <summary>
/// Tuning knobs for one object-graph migration.
/// </summary>
public sealed class MigrationOptions
{
    /// <summary>
    /// Strict migrations reject the whole reload whenever live state would be lost or guessed: a removed live
    /// type, a removed or retyped field, a field without a generated initializer, a lambda whose owner changed.
    /// Lenient migrations behave like s&amp;box hotload: the loss is reported as a warning and execution continues.
    /// </summary>
    public bool Strict { get; init; }

    /// <summary>Record the number and cost of instances per type.</summary>
    public bool IncludeTypeTimings { get; init; } = true;

    /// <summary>Record the number and cost of instances per upgrader.</summary>
    public bool IncludeProcessorTimings { get; init; }

    /// <summary>A type whose instances took longer than this in total is flagged in the report.</summary>
    public double SlowTypeMilliseconds { get; init; } = 50;

    /// <summary>A type with at least this many live instances is flagged in the report.</summary>
    public int LargeTypeInstances { get; init; } = 100_000;

    /// <summary>Additional persistent types whose instances never reference swapped types.</summary>
    public IReadOnlyList<Type> SkippedTypes { get; init; } = Array.Empty<Type>();

    /// <summary>Additional assemblies whose types are never migrated and whose statics are never visited.</summary>
    public IReadOnlyList<Assembly> IgnoredAssemblies { get; init; } = Array.Empty<Assembly>();

    public static MigrationOptions Default { get; } = new();
    public static MigrationOptions StrictOptions { get; } = new() { Strict = true };
}

/// <summary>
/// Provides the object-graph migration used when one set of assemblies is replaced by another.
/// </summary>
public sealed partial class Hotload
{
    internal readonly Dictionary<Assembly, Assembly> Swaps = new();
    private readonly HashSet<Assembly> IgnoredAssemblies = new();
    private readonly Dictionary<Type, IInstanceUpgrader> AllUpgraders = new();
    private readonly RootUpgraderGroup RootUpgraderGroup = new();
    private readonly Dictionary<Type, Type?> SubstituteTypeCache = new();
    private readonly Dictionary<Type, InstanceTimingEntry> TypeTimings = new();
    private readonly Dictionary<IInstanceProcessor, InstanceTimingEntry> ProcessorTimings = new();
    private readonly Queue<InstanceTask> DefaultInstanceTaskQueue = new();
    private readonly Queue<InstanceTask> LateInstanceTaskQueue = new();
    private readonly Dictionary<string, ReferencePath> _namedRoots = new();
    private readonly Dictionary<MemberInfo, ReferencePath> _memberRoots = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private bool _started;
    private bool _ready;
    private int _depth;

    internal ReferencePath? CurrentPath;
    internal FieldInfo? CurrentSrcField;
    internal FieldInfo? CurrentDstField;

    /// <summary>Options this migration runs with.</summary>
    public MigrationOptions Options { get; }

    /// <summary>Warnings, errors and timings of the migration so far.</summary>
    public HotloadResult Result { get; } = new();

    /// <summary>Record the path to each instance in diagnostics.</summary>
    public bool TracePaths { get; set; } = true;

    /// <summary>Remember the static field or root that each instance was found under.</summary>
    public bool TraceRoots { get; set; } = true;

    public bool IncludeTypeTimings => Options.IncludeTypeTimings;
    public bool IncludeProcessorTimings => Options.IncludeProcessorTimings;

    /// <summary>Optional formatter when pretty-printing assembly names in logs.</summary>
    public static Func<AssemblyName, string>? AssemblyNameFormatter { get; set; }

    internal Hotload(IReadOnlyDictionary<Assembly, Assembly> assemblies, MigrationOptions? options, IReadOnlyList<IReloadAdapter> adapters)
    {
        Options = options ?? MigrationOptions.Default;
        foreach (var pair in assemblies)
            Swaps[pair.Key] = pair.Value;
        IgnoredAssemblies.Add(typeof(Hotload).Assembly);
        foreach (var assembly in Options.IgnoredAssemblies)
            IgnoredAssemblies.Add(assembly);
        Adapters = adapters;

        AllUpgraders.Add(typeof(RootUpgraderGroup), RootUpgraderGroup);
        AddUpgraders(typeof(Hotload).Assembly);
        var skip = GetUpgrader<SkipUpgrader>();
        foreach (var type in Options.SkippedTypes)
            skip.AddSkippedType(type);
        foreach (var upgrader in AllUpgraders.Values)
            if (!upgrader.IsInitialized)
                upgrader.Initialize(this);
        _ready = true;
    }

    internal IReadOnlyList<IReloadAdapter> Adapters { get; }

    /// <summary>The public facade of this migration; handed to host adapters.</summary>
    internal MigrationContext? Owner { get; set; }

    private readonly List<(IReloadRoot Root, object? Value)> _deferredWrites = new();

    /// <summary>
    /// Queues a write to a persistent (not copied) object. It is applied by the reload transaction when it
    /// commits and undone if the commit fails.
    /// </summary>
    internal void StageWrite(IReloadRoot root, object? value) => _deferredWrites.Add((root, value));

    internal IReadOnlyList<(IReloadRoot Root, object? Value)> DeferredWrites => _deferredWrites;

    /// <summary>
    /// Any fields declared on types defined in the given assembly are skipped by the migration.
    /// </summary>
    public void IgnoreAssembly(Assembly toIgnore)
    {
        ArgumentNullException.ThrowIfNull(toIgnore);
        IgnoredAssemblies.Add(toIgnore);
    }

    public bool IsAssemblyIgnored(Assembly asm) => IgnoredAssemblies.Contains(asm);

    public IReadOnlyDictionary<Assembly, Assembly> GetQueuedAssemblyReplacements() => Swaps;

    public void AddUpgrader(IInstanceUpgrader upgrader)
    {
        var upgraderType = upgrader.GetType();
        if (AllUpgraders.ContainsKey(upgraderType))
            throw new Exception($"There is already an upgrader of type {upgraderType.FullName} added to this instance.");
        AllUpgraders.Add(upgraderType, upgrader);
        RootUpgraderGroup.AddUpgrader(upgrader);
        if (_ready && !upgrader.IsInitialized)
            upgrader.Initialize(this);
    }

    public void AddUpgrader<TUpgrader>() where TUpgrader : IInstanceUpgrader, new() => AddUpgrader(new TUpgrader());

    public IInstanceUpgrader GetUpgrader(Type upgraderType)
    {
        if (AllUpgraders.TryGetValue(upgraderType, out var upgrader))
            return upgrader;
        throw new Exception($"Upgrader of type {upgraderType} not yet added.");
    }

    public TUpgrader GetUpgrader<TUpgrader>() where TUpgrader : IInstanceUpgrader => (TUpgrader)GetUpgrader(typeof(TUpgrader));

    public bool TryGetUpgrader(Type upgraderType, out IInstanceUpgrader upgrader)
        => AllUpgraders.TryGetValue(upgraderType, out upgrader!);

    public bool TryGetUpgrader<TUpgrader>(out TUpgrader? upgrader) where TUpgrader : class, IInstanceUpgrader
    {
        if (TryGetUpgrader(typeof(TUpgrader), out var value)) { upgrader = (TUpgrader)value; return true; }
        upgrader = null;
        return false;
    }

    private struct UpgraderInfo
    {
        public readonly IInstanceUpgrader Upgrader;
        public readonly Type? GroupType;
        public UpgraderInfo(IInstanceUpgrader upgrader, Type type)
        {
            Upgrader = upgrader;
            GroupType = UpgraderGroup.GetUpgraderGroupType(type);
        }
    }

    /// <summary>
    /// Creates and adds every upgrader declared in an assembly, parents before children.
    /// </summary>
    public void AddUpgraders(Assembly asm)
    {
        List<Exception>? exceptions = null;
        var toAdd = new List<UpgraderInfo>();
        var addedGroupTypes = new HashSet<Type> { typeof(RootUpgraderGroup) };
        foreach (var type in asm.GetTypes())
        {
            if (type.IsAbstract || type.IsGenericTypeDefinition) continue;
            if (!typeof(IInstanceUpgrader).IsAssignableFrom(type)) continue;
            if (type.GetCustomAttribute<DisableAutoCreationAttribute>() != null) continue;
            var ctor = type.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
            if (ctor == null)
            {
                (exceptions ??= new()).Add(new Exception($"Type {type.FullName} implements {nameof(IInstanceUpgrader)} without a {nameof(DisableAutoCreationAttribute)}, but doesn't have a parameterless constructor."));
                continue;
            }
            try { toAdd.Add(new UpgraderInfo((IInstanceUpgrader)ctor.Invoke(Array.Empty<object>()), type)); }
            catch (Exception e) { (exceptions ??= new()).Add(e); }
        }
        while (toAdd.Count > 0)
        {
            var nextIndex = Math.Max(toAdd.FindIndex(x => x.GroupType == null || addedGroupTypes.Contains(x.GroupType)), 0);
            var next = toAdd[nextIndex];
            toAdd.RemoveAt(nextIndex);
            try
            {
                AddUpgrader(next.Upgrader);
                if (next.Upgrader is UpgraderGroup) addedGroupTypes.Add(next.Upgrader.GetType());
            }
            catch (Exception e) { (exceptions ??= new()).Add(e); }
        }
        if (exceptions == null) return;
        if (exceptions.Count == 1) throw exceptions[0];
        throw new AggregateException($"Exceptions thrown while attempting to add {nameof(IInstanceUpgrader)}s from assembly {asm.FullName}.", exceptions);
    }

    internal static string FormatAssemblyName(AssemblyName name) => AssemblyNameFormatter?.Invoke(name) ?? name.ToString();
    internal static string FormatAssemblyName(Assembly? asm) => asm is null ? string.Empty : FormatAssemblyName(asm.GetName());

    // ---- paths -------------------------------------------------------------------------------------------------

    internal ReferencePath NamedRoot(string name)
    {
        if (!_namedRoots.TryGetValue(name, out var root))
            _namedRoots.Add(name, root = ReferencePath.CreateRoot(name, null));
        return root;
    }

    internal ReferencePath MemberRoot(MemberInfo member)
    {
        if (!_memberRoots.TryGetValue(member, out var root))
            _memberRoots.Add(member, root = ReferencePath.CreateRoot(null, member));
        return root;
    }

    // ---- results and errors -------------------------------------------------------------------------------------

    internal void Log(HotloadEntryType type, FormattableString message, MemberInfo? member = null)
        => Result.AddEntry(new HotloadResultEntry(type, message, member, TracePaths ? CurrentPath : null));

    internal void Log(Exception exception, FormattableString? message = null, MemberInfo? member = null)
        => Result.AddEntry(new HotloadResultEntry(exception, message, member, TracePaths ? CurrentPath : null));

    /// <summary>The exception that aborts the transaction; carries the path to the offending instance.</summary>
    internal ReloadRejectedException Reject(string reason, string? pathOverride = null)
        => new(pathOverride ?? CurrentPath?.ToString() ?? "root", reason);

    /// <summary>
    /// Reports that live state cannot be carried over. Strict migrations reject the reload; lenient migrations
    /// record a warning and the caller continues with a default value.
    /// </summary>
    internal void Discard(string reason, MemberInfo? member = null)
    {
        if (Options.Strict) throw Reject(reason);
        Log(HotloadEntryType.Warning, $"{reason}", member);
    }

    // ---- type mapping ------------------------------------------------------------------------------------------

    private Type? GetNewTypeUncached(Type oldType)
    {
        if (IsSwappedType(oldType))
        {
            if (oldType.IsArray) return GetNewArrayType(oldType);
            if (oldType.IsByRef) return GetNewElementType(oldType, static (e) => e.MakeByRefType());
            if (oldType.IsPointer) return GetNewElementType(oldType, static (e) => e.MakePointerType());
            if (oldType.IsConstructedGenericType) return GetNewGenericType(oldType);
            return Swaps.TryGetValue(oldType.Assembly, out var swapAssembly) ? GetSubstituteType(swapAssembly, oldType) : oldType;
        }
        return ValidateNewType(oldType) ? oldType : null;
    }

    /// <summary>
    /// In a swapped assembly find a replacement type for this type. Returns null if the type was removed.
    /// </summary>
    internal Type? GetNewType(Type oldType)
    {
        if (SubstituteTypeCache.TryGetValue(oldType, out var newType)) return newType;
        newType = GetNewTypeUncached(oldType);
        SubstituteTypeCache[oldType] = newType;
        return newType;
    }

    private Type? GetNewArrayType(Type oldType)
    {
        var oldElem = oldType.GetElementType()!;
        var newElem = GetNewType(oldElem);
        if (newElem == null) return null;
        if (newElem == oldElem) return oldType;
        return oldType.IsSZArray ? newElem.MakeArrayType() : newElem.MakeArrayType(oldType.GetArrayRank());
    }

    private Type? GetNewElementType(Type oldType, Func<Type, Type> make)
    {
        var oldElem = oldType.GetElementType()!;
        var newElem = GetNewType(oldElem);
        if (newElem == null) return null;
        return newElem == oldElem ? oldType : make(newElem);
    }

    private Type? GetNewGenericType(Type oldType)
    {
        var oldDef = oldType.GetGenericTypeDefinition();
        var newDef = GetNewType(oldDef);
        if (newDef == null) return null;
        var madeSubstitution = newDef != oldDef;
        var args = oldType.GetGenericArguments();
        for (var i = 0; i < args.Length; ++i)
        {
            var arg = GetNewType(args[i]);
            if (arg == null) return null;
            madeSubstitution |= arg != args[i];
            args[i] = arg;
        }
        if (!madeSubstitution) return oldType;
        try
        {
            return newDef.MakeGenericType(args);
        }
        catch (ArgumentException)
        {
            // A tighter constraint can remove this constructed type while its definition survives.
            return null;
        }
    }

    private void ReportSwappedOutAssemblyReference(Type type, Assembly oldAsm)
        => Log(HotloadEntryType.Warning, $"Unable to find a type substitution without referencing a swapped-out assembly ({FormatAssemblyName(oldAsm)}).", type);

    /// <summary>Make sure a candidate substitution is not defined in terms of a swapped-out assembly.</summary>
    private bool ValidateNewType(Type newType)
    {
        foreach (var interfaceType in newType.GetInterfaces())
        {
            if (Swaps.ContainsKey(interfaceType.Assembly))
            {
                ReportSwappedOutAssemblyReference(newType, interfaceType.Assembly);
                return false;
            }
        }
        for (var baseType = newType; baseType != null; baseType = baseType.BaseType)
        {
            if (Swaps.ContainsKey(baseType.Assembly))
            {
                ReportSwappedOutAssemblyReference(newType, baseType.Assembly);
                return false;
            }
        }
        return true;
    }

    private readonly Dictionary<Assembly, Dictionary<string, Type>> _formerNames = new();

    private Type? FindByFormerName(Assembly asm, string fullName)
    {
        if (!_formerNames.TryGetValue(asm, out var map))
        {
            map = new(StringComparer.Ordinal);
            foreach (var type in asm.GetTypes())
                foreach (var attribute in type.GetCustomAttributes<ReloadFormerNameAttribute>(false))
                    map.TryAdd(attribute.Name, type);
            _formerNames.Add(asm, map);
        }
        return map.GetValueOrDefault(fullName);
    }

    private Type? GetSubstituteType(Assembly? asm, Type oldType)
    {
        if (asm == null) return null; // The assembly was unloaded by this swap.

        if (GeneratedName.TryParse(oldType.Name, out var name))
        {
            switch (name.Kind)
            {
                case GeneratedNameKind.LambdaDisplayClass:
                case GeneratedNameKind.StateMachineType:
                    return GetNewNestedGeneratedType(oldType, name);
                case GeneratedNameKind.ReadOnlyListType:
                    return GetNewReadOnlyListType(oldType);
                case GeneratedNameKind.AnonymousType:
                    return GetNewAnonymousType(oldType);
                default:
                    // Delegate caches, dynamic call sites and similar: matched by name below their declaring type.
                    if (oldType.DeclaringType != null)
                        return GetNewType(oldType.DeclaringType)?.GetNestedType(oldType.Name, BindingFlags.Public | BindingFlags.NonPublic);
                    Log(HotloadEntryType.Error, $"Unhandled compiler-generated type", oldType);
                    return null;
            }
        }

        if (oldType.FullName == null)
        {
            if (oldType.DeclaringType == null) return null;
            var newDeclaringType = GetNewType(oldType.DeclaringType);
            if (oldType.IsGenericTypeParameter)
                return newDeclaringType?.GetGenericArguments()[oldType.GenericParameterPosition];
            if (oldType.IsGenericMethodParameter)
            {
                var newMethod = GetNewInstance(oldType.DeclaringMethod) as MethodBase;
                return newMethod?.GetGenericArguments()[oldType.GenericParameterPosition];
            }
            return newDeclaringType?.GetNestedType(oldType.Name, BindingFlags.Public | BindingFlags.NonPublic);
        }

        var substitute = asm.GetType(oldType.FullName) ?? FindByFormerName(asm, oldType.FullName);
        if (substitute != null && !ValidateNewType(substitute)) return null;
        return substitute;
    }

    internal bool IsSwappedType(Type? type)
    {
        if (type == null) return false;
        if (type.IsArray || type.IsByRef || type.IsPointer) return IsSwappedType(type.GetElementType());
        if (type.IsConstructedGenericType)
            return IsSwappedType(type.GetGenericTypeDefinition()) || type.GetGenericArguments().Any(IsSwappedType);
        return Swaps.ContainsKey(type.Assembly);
    }

    internal bool AreEqualTypes(Type? a, Type? b)
    {
        if (a == b) return true;
        if (a == null || b == null) return false;
        if (a.IsArray && b.IsArray)
            return a.GetArrayRank() == b.GetArrayRank() && AreEqualTypes(a.GetElementType(), b.GetElementType());
        if (a.IsByRef && b.IsByRef) return AreEqualTypes(a.GetElementType(), b.GetElementType());
        if (a.IsGenericType && b.IsGenericType)
        {
            if (!AreEqualTypes(a.GetGenericTypeDefinition(), b.GetGenericTypeDefinition())) return false;
            var aArgs = a.GetGenericArguments();
            var bArgs = b.GetGenericArguments();
            if (aArgs.Length != bArgs.Length) return false;
            for (var i = 0; i < aArgs.Length; ++i)
                if (!AreEqualTypes(aArgs[i], bArgs[i])) return false;
            return true;
        }
        return false;
    }

    internal bool AreEquivalentTypes(Type? oldType, Type? newType)
    {
        if (oldType == newType) return true;
        if (oldType == null || newType == null) return false;
        if (oldType.IsArray != newType.IsArray) return false;
        if (oldType.IsArray)
            return oldType.GetArrayRank() == newType.GetArrayRank() && AreEquivalentTypes(oldType.GetElementType(), newType.GetElementType());
        if (oldType.IsByRef != newType.IsByRef) return false;
        if (oldType.IsByRef) return AreEquivalentTypes(oldType.GetElementType(), newType.GetElementType());
        if (oldType.IsConstructedGenericType != newType.IsConstructedGenericType) return false;
        if (oldType.IsConstructedGenericType)
        {
            if (!AreEquivalentTypes(oldType.GetGenericTypeDefinition(), newType.GetGenericTypeDefinition())) return false;
            var aArgs = oldType.GetGenericArguments();
            var bArgs = newType.GetGenericArguments();
            if (aArgs.Length != bArgs.Length) return false;
            for (var i = 0; i < aArgs.Length; ++i)
                if (!AreEquivalentTypes(aArgs[i], bArgs[i])) return false;
            return true;
        }
        if (oldType.IsGenericMethodParameter != newType.IsGenericMethodParameter) return false;
        if (oldType.IsGenericMethodParameter) return oldType.GenericParameterPosition == newType.GenericParameterPosition;
        if (oldType.IsGenericTypeParameter != newType.IsGenericTypeParameter) return false;
        if (oldType.IsGenericTypeParameter) return oldType.GenericParameterPosition == newType.GenericParameterPosition;
        var subType = GetNewType(oldType);
        return subType != oldType && AreEqualTypes(subType, newType);
    }

    // ---- instance upgrading ------------------------------------------------------------------------------------

    /// <summary>
    /// Returns the candidate that replaces <paramref name="oldInstance"/>. The candidate is registered immediately;
    /// its fields are populated by the instance queue before the outermost call returns.
    /// </summary>
    internal object? GetNewInstance(object? oldInstance)
    {
        if (oldInstance == null) return null;
        if (RootUpgraderGroup.TryCreateNewInstance(oldInstance, out var newInstance)) return newInstance;
        throw new NotImplementedException();
    }

    /// <summary>Upgrades the state of <paramref name="oldInstance"/> into an instance that already exists.</summary>
    internal bool TryUpgradeInstance(object oldInstance, object newInstance) => RootUpgraderGroup.TryUpgradeInstance(oldInstance, newInstance);

    internal void ScheduleInstanceTask(IInstanceProcessor handler, object oldInstance, object newInstance)
        => DefaultInstanceTaskQueue.Enqueue(new InstanceTask(handler, oldInstance, newInstance, CurrentSrcField, CurrentDstField, CurrentPath));

    internal void ScheduleLateInstanceTask(IInstanceProcessor handler, object oldInstance, object newInstance)
        => LateInstanceTaskQueue.Enqueue(new InstanceTask(handler, oldInstance, newInstance, CurrentSrcField, CurrentDstField, CurrentPath));

    private void EnsureStarted()
    {
        if (_started) return;
        _started = true;
        RootUpgraderGroup.HotloadStart();
    }

    /// <summary>
    /// Migrates one root. Nested calls (made by adapters and upgraders while an instance is being processed)
    /// only enqueue work; the outermost call drains the queue so that the returned graph is complete.
    /// </summary>
    internal object? MigrateRoot(object? source, string name)
    {
        if (source == null) return null;
        EnsureStarted();
        var outer = CurrentPath;
        var outerSrc = CurrentSrcField;
        var outerDst = CurrentDstField;
        CurrentPath = NamedRoot(name);
        _depth++;
        try
        {
            var result = GetNewInstance(source);
            if (_depth == 1) ProcessInstanceQueue();
            return result;
        }
        catch when (_depth == 1)
        {
            DefaultInstanceTaskQueue.Clear();
            LateInstanceTaskQueue.Clear();
            throw;
        }
        finally
        {
            _depth--;
            CurrentPath = outer;
            CurrentSrcField = outerSrc;
            CurrentDstField = outerDst;
        }
    }

    /// <summary>Migrates the value of one static field and returns the value the new static must receive.</summary>
    internal (FieldInfo Field, object? Value)? MigrateStatic(FieldInfo staticField, string typeLabel)
    {
        var subType = GetNewType(staticField.DeclaringType!);
        if (subType == null)
        {
            Log(HotloadEntryType.Information, $"Static field of a removed type was dropped", staticField);
            return null;
        }
        var newField = subType != staticField.DeclaringType
            ? FindMappedField(subType, staticField, isStatic: true)
            : staticField;
        if (newField == null || newField.IsLiteral || newField.HasAttribute<SkipHotloadAttribute>()) return null;
        object? current;
        try { current = staticField.GetValue(null); }
        catch (TargetInvocationException e) when (e.InnerException is TypeInitializationException)
        {
            Log(HotloadEntryType.Warning, $"{e.InnerException}", staticField.DeclaringType);
            return null;
        }
        // A static that was cleared at runtime stays cleared: the new initializer must not bring the object back.
        if (current == null) return newField.IsInitOnly ? null : (newField, null);
        if (UpgraderGroup.IsRuntimeContinuation(current)) return null;

        EnsureStarted();
        var outer = CurrentPath;
        CurrentPath = staticField.TryGetBackedProperty(out var property) ? MemberRoot(property!) : MemberRoot(staticField);
        CurrentSrcField = staticField;
        CurrentDstField = newField;
        _depth++;
        try
        {
            if (newField.IsInitOnly)
            {
                // The field cannot be reassigned: carry the state into the instance the new type created.
                if (Options.Strict) throw Reject("readonly statics require generated reload metadata", $"static {typeLabel}.{staticField.Name}");
                var created = newField.GetValue(null);
                // Only state of replaced types is worth carrying over. A readonly static of the framework or the engine
                // (a StringName, a Regex) is simply created again by the new assembly.
                if (created == null || !IsSwappedType(current.GetType())) return null;
                if (!TryUpgradeInstance(current, created))
                    Log(HotloadEntryType.Warning, $"Readonly static keeps the value created by the new assembly", newField);
                if (_depth == 1) ProcessInstanceQueue();
                return null;
            }
            var value = GetNewInstance(current);
            if (_depth == 1) ProcessInstanceQueue();
            return (newField, value);
        }
        catch when (_depth == 1)
        {
            DefaultInstanceTaskQueue.Clear();
            LateInstanceTaskQueue.Clear();
            throw;
        }
        finally
        {
            _depth--;
            CurrentPath = outer;
            CurrentSrcField = null;
            CurrentDstField = null;
        }
    }

    private const BindingFlags AllDeclared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    /// <summary>Finds the field a live field maps to on the replacement type, honoring ReloadFormerName.</summary>
    internal static FieldInfo? FindMappedField(Type newType, FieldInfo oldField, bool isStatic)
    {
        var flags = AllDeclared | (isStatic ? BindingFlags.Static : BindingFlags.Instance);
        var exact = newType.GetField(oldField.Name, flags);
        if (exact != null) return exact;
        foreach (var candidate in newType.GetFields(flags))
            if (candidate.GetCustomAttributes<ReloadFormerNameAttribute>(false).Any(a => a.Name == oldField.Name))
                return candidate;
        return null;
    }

    private void ProcessInstanceQueue()
    {
        var queueStart = _clock.Elapsed;
        while (DefaultInstanceTaskQueue.TryDequeue(out var task) || LateInstanceTaskQueue.TryDequeue(out task))
            ProcessTask(task);
        Result.InstanceQueueTime += (_clock.Elapsed - queueStart).TotalMilliseconds;
    }

    /// <summary>
    /// Fully populates every candidate created so far (but not the late tasks). Containers that hash their
    /// elements call this before inserting them, so a key is never hashed while it is still half-initialised.
    /// </summary>
    internal void CompleteCandidates()
    {
        var path = CurrentPath;
        var src = CurrentSrcField;
        var dst = CurrentDstField;
        while (DefaultInstanceTaskQueue.TryDequeue(out var task))
            ProcessTask(task);
        CurrentPath = path;
        CurrentSrcField = src;
        CurrentDstField = dst;
    }

    private void ProcessTask(InstanceTask task)
    {
        var sw = Stopwatch.StartNew();
        CurrentPath = task.Path;
        CurrentSrcField = task.SrcField;
        CurrentDstField = task.DstField;

        var instanceCount = task.Handler.ProcessInstance(task.OldInstance, task.NewInstance);
        var instanceType = task.OldInstance.GetType();

        CurrentPath = null;
        CurrentSrcField = null;
        CurrentDstField = null;
        var elapsed = sw.Elapsed;

        Result.InstancesProcessed += instanceCount;
        string? rootString = null;
        if (IncludeTypeTimings)
        {
            if (!TypeTimings.TryGetValue(instanceType, out var tt))
            {
                var typeName = instanceType.ToSimpleString();
                if (!Result.TypeTimings.TryGetValue(typeName, out tt))
                    Result.TypeTimings.Add(typeName, tt = new InstanceTimingEntry(TraceRoots));
                TypeTimings.Add(instanceType, tt);
            }
            AddTiming(tt, instanceCount, elapsed, task.Path, ref rootString);
        }
        if (IncludeProcessorTimings)
        {
            if (!ProcessorTimings.TryGetValue(task.Handler, out var pt))
            {
                var typeName = task.Handler.GetType().ToSimpleString();
                if (!Result.ProcessorTimings.TryGetValue(typeName, out pt))
                    Result.ProcessorTimings.Add(typeName, pt = new InstanceTimingEntry(TraceRoots));
                ProcessorTimings.Add(task.Handler, pt);
            }
            AddTiming(pt, instanceCount, elapsed, task.Path, ref rootString);
        }
    }

    private void AddTiming(InstanceTimingEntry entry, int instanceCount, TimeSpan elapsed, ReferencePath? path, ref string? rootString)
    {
        entry.Instances += instanceCount;
        entry.Milliseconds += elapsed.TotalMilliseconds;
        if (TraceRoots && path != null && entry.Roots != null)
        {
            rootString ??= path.Root.ToString();
            if (entry.Roots.TryGetValue(rootString, out var rootTiming))
            {
                rootTiming.Instances += instanceCount;
                rootTiming.Milliseconds += elapsed.TotalMilliseconds;
            }
            else
                entry.Roots.Add(rootString, new TimingEntry(instanceCount, elapsed));
        }
    }

    /// <summary>
    /// Called after the transaction committed: lets IHotloadManaged objects observe the new graph and reports
    /// timings. Nothing here may fail the reload, so every callback is isolated.
    /// </summary>
    internal HotloadResult Complete()
    {
        if (_started) RootUpgraderGroup.HotloadComplete();
        if (TryGetUpgrader<AutoSkipUpgrader>(out var autoSkip) && autoSkip != null)
            Result.AutoSkippedTypes.AddRange(autoSkip.SkippedTypes.Select(x => x.ToSimpleString()));
        Result.ProcessingTime = _clock.Elapsed.TotalMilliseconds;
        Result.FlagPathologicalTypes(Options);
        RootUpgraderGroup.ClearCache();
        return Result;
    }

    /// <summary>Called when the transaction was rejected or rolled back: no callbacks may observe the candidate.</summary>
    internal void Abandon()
    {
        DefaultInstanceTaskQueue.Clear();
        LateInstanceTaskQueue.Clear();
        RootUpgraderGroup.ClearCache();
    }
}
