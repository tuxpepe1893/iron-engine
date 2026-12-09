// Portions Copyright (c) 2025 Facepunch Studios Ltd. MIT License.
// Derived from Facepunch/sbox-public engine/Sandbox.Hotload/Upgraders/DefaultUpgrader.cs @ d8a8c6ce.
// Adapted for Iron Engine: candidates are always detached copies (never the old instance), IHotloadManaged
// callbacks are deferred until the reload committed, strict mode rejects data loss, and newly added fields get
// their values from the generated ReloadFieldDefault metadata or the constructor initializer.

using System.Reflection;
using System.Runtime.CompilerServices;

namespace Iron.HotReload;

/// <summary>
/// Uses reflection to go through each field of a new instance and fill it with the equivalent value of the old
/// instance. Fields that only exist in the new type receive the value of their initializer.
/// </summary>
[UpgraderGroup(typeof(RootUpgraderGroup), GroupOrder.Last)]
public class DefaultUpgrader : Hotload.InstanceUpgrader
{
    private record struct CompletionTask(IHotloadManaged? OldInstance, IHotloadManaged? NewInstance, Dictionary<string, object?>? State);

    private readonly Stack<CompletionTask> _completionTasks = new();
    private readonly Dictionary<(Type? OldType, Type NewType, bool CanSkip), (FieldInfo? SrcField, FieldInfo DstField)[]> _fieldCache = new();
    private SkipUpgrader _skip = null!;
    private AutoSkipUpgrader? _autoSkip;

    protected override void OnInitialize()
    {
        _skip = GetUpgrader<SkipUpgrader>();
        _autoSkip = GetUpgraderOrDefault<AutoSkipUpgrader>();
    }

    protected override void OnClearCache() => _fieldCache.Clear();

    public override bool ShouldProcessType(Type type) => true;

    protected override void OnHotloadComplete()
    {
        // The reload committed: tell everything that changed. A callback must never undo the reload.
        var tasks = _completionTasks.ToArray();
        _completionTasks.Clear();
        for (var i = tasks.Length - 1; i >= 0; i--)
        {
            var task = tasks[i];
            try
            {
                if (task.NewInstance != null && ReferenceEquals(task.OldInstance, task.NewInstance)) task.NewInstance.Persisted();
                else if (task.NewInstance != null) task.NewInstance.Created(task.State ?? new Dictionary<string, object?>());
                else task.OldInstance?.Failed();
            }
            catch (Exception e) { Log(e); }
        }
    }

    protected override bool OnTryCreateNewInstance(object oldInstance, out object? newInstance)
    {
        var oldType = oldInstance.GetType();
        var newType = GetNewType(oldType);

        if (newType == null)
        {
            if (Strict)
                throw Reject($"live type {oldType.ToSimpleString()} was removed or its replacement is ambiguous");
            Log(HotloadEntryType.Warning, $"Type was removed, so its instances are replaced with null", oldType);
            NotifyRemoved(oldInstance);
            newInstance = null;
            return true;
        }

        if (newType == oldType && oldType.IsValueType && !oldType.IsByRefLike && !oldType.IsPrimitive && !oldType.IsEnum)
        {
            // A struct of a persistent assembly (a tuple, a Variant-like value) that holds references to replaced objects is
            // copied by value, field by field; boxed copies are never shared.
            newInstance = RuntimeHelpers.GetUninitializedObject(newType);
            PostCreateInstance(oldInstance, newInstance);
            return true;
        }

        if (newType == oldType)
        {
            // Nothing recognized this persistent type (skip lists, adapters, collections), and it cannot be shown to be
            // free of references to replaced types. Copying it blindly could duplicate native ownership.
            throw Reject($"unregistered persistent type {oldType.ToSimpleString()} requires an adapter or root provider");
        }

        if (oldType.IsByRefLike)
            throw Reject("by-ref-like value requires a host adapter");
        if (!oldType.IsValueType && newType.GetMethod("Finalize", BindingFlags.NonPublic | BindingFlags.Instance)?.DeclaringType != typeof(object))
            throw Reject("finalizable objects require an ownership adapter");
        if (Strict && Hierarchy(newType).Any(t => !MigrationContext.HasSafeInitializer(t)))
            throw Reject("type initializer requires generated reload initialization metadata");
        if (Strict)
        {
            if (typeof(System.Runtime.CompilerServices.IAsyncStateMachine).IsAssignableFrom(oldType)) ValidateReloadTaskLayout(oldType, newType);
            else if (oldInstance is System.Collections.IEnumerator) throw Reject("state machine requires compatible scheduler metadata");
        }

        newInstance = RuntimeHelpers.GetUninitializedObject(newType);
        PostCreateInstance(oldInstance, newInstance);
        return true;
    }

    protected override bool OnTryUpgradeInstance(object oldInstance, object newInstance, bool createdElsewhere)
    {
        if (oldInstance is Delegate || newInstance is Delegate) return false;
        if (createdElsewhere) PostCreateInstance(oldInstance, newInstance);
        return true;
    }

    private void PostCreateInstance(object oldInstance, object newInstance)
    {
        if (oldInstance.GetType().IsValueType)
        {
            // Value types are not shared, so they are populated immediately.
            ProcessInstance(oldInstance, newInstance);
            return;
        }
        AddCachedInstance(oldInstance, newInstance);
        ScheduleProcessInstance(oldInstance, newInstance);
    }

    protected override int OnProcessInstance(object oldInstance, object newInstance)
    {
        ProcessObjectFields(oldInstance, newInstance);
        ValidateSuspendedStateMachine(oldInstance, newInstance);
        ProcessManaged(oldInstance, newInstance);
        return 1;
    }

    /// <summary>
    /// Runs Destroyed on a replaced instance and queues Created for its replacement. Adapters that populate their own
    /// candidates (see <see cref="MigrationContext.MigrateFields"/>) reach this too, so Godot objects behave like plain ones.
    /// </summary>
    internal void ProcessManaged(object oldInstance, object newInstance)
    {
        Dictionary<string, object?>? state = null;
        if (oldInstance is IHotloadManaged oldManaged)
        {
            state = new Dictionary<string, object?>();
            oldManaged.Destroyed(state);
        }
        if (newInstance is IHotloadManaged newManaged)
        {
            ProcessStateObject(state);
            _completionTasks.Push(new CompletionTask(oldInstance as IHotloadManaged, newManaged, state ?? new Dictionary<string, object?>()));
        }
    }

    /// <summary>An adapter kept a live instance as it is: Persisted runs once the reload committed.</summary>
    internal void NotifyPersisted(object instance)
    {
        if (instance is IHotloadManaged managed)
            _completionTasks.Push(new CompletionTask(managed, managed, null));
    }

    /// <summary>An adapter dropped an instance whose type was removed: Failed runs once the reload committed.</summary>
    internal void NotifyRemoved(object instance)
    {
        if (instance is IHotloadManaged managed)
            _completionTasks.Push(new CompletionTask(managed, null, null));
    }

    private void ProcessStateObject(Dictionary<string, object?>? state)
    {
        if (state == null) return;
        foreach (var key in state.Keys.ToArray())
        {
            var value = state[key];
            if (value == null || value.GetType().IsPrimitive) continue;
            state[key] = GetNewInstance(value);
        }
    }

    // A suspended compiler state machine resumes at the await it stopped on. That is only meaningful if the
    // replacement keeps exactly the same hoisted locals and awaiters, so any difference is unrecoverable.
    private void ValidateSuspendedStateMachine(object oldInstance, object newInstance)
    {
        var oldType = oldInstance.GetType();
        if (!oldType.IsDefined(typeof(CompilerGeneratedAttribute), false)) return;
        var stateField = oldType.GetField("<>1__state", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (stateField == null || stateField.FieldType != typeof(int)) return;
        if ((int)stateField.GetValue(oldInstance)! < 0) return; // Not started, running or finished: nothing to resume.

        var newType = newInstance.GetType();
        static IEnumerable<(string, Type)> Layout(Type t, Func<Type, Type?> map)
            => t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Select(f => (f.Name, map(f.FieldType)!)).OrderBy(x => x.Item1, StringComparer.Ordinal);
        var before = Layout(oldType, GetNewType).ToArray();
        var after = Layout(newType, t => t).ToArray();
        if (!before.SequenceEqual(after))
            throw Reject($"suspended method {oldType.DeclaringType?.ToSimpleString()}.{oldType.Name} changed its locals or awaits and cannot resume at its await point");
    }

    // Strict reloads only resume a ReloadTask method whose generated layout fingerprint is identical.
    private void ValidateReloadTaskLayout(Type source, Type destination)
    {
        static string? Layout(Type state)
        {
            var owner = state.DeclaringType;
            var methods = owner?.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance)
                .Where(m => m.GetCustomAttribute<System.Runtime.CompilerServices.AsyncStateMachineAttribute>()?.StateMachineType == state).ToArray();
            if (methods?.Length != 1 || methods[0].ReturnType != typeof(ReloadTask)) return null;
            if (DeltaPatches.IsPatched(owner!, methods[0].Name)) return null; // a delta replaced the body the fingerprint was generated from
            var entries = state.Assembly.GetCustomAttributes<ReloadStateMachineLayoutAttribute>()
                .Where(a => a.DeclaringType == owner!.FullName && a.Method == methods[0].Name).ToArray();
            return entries.Length == 1 ? entries[0].Fingerprint : null;
        }
        var before = Layout(source);
        if (before == null || before != Layout(destination))
            throw Reject("suspended method lacks identical cooperative state-machine metadata");
    }

    private static IEnumerable<Type> Hierarchy(Type? type)
    {
        for (; type != null; type = type.BaseType) yield return type;
    }

    internal (FieldInfo? SrcField, FieldInfo DstField)[] GetFieldsToProcess(Type? oldType, Type newType, bool canSkip)
    {
        var key = (oldType, newType, canSkip);
        if (_fieldCache.TryGetValue(key, out var cached)) return cached;
        cached = GetFieldsToProcessUncached(oldType, newType, canSkip).ToArray();
        _fieldCache.Add(key, cached);
        return cached;
    }

    /// <summary>
    /// For each type in <paramref name="newType"/>'s hierarchy, tries to find a matching type in the old hierarchy.
    /// Yields <c>(null, dstType)</c> when none exists. Most derived type first.
    /// </summary>
    private IEnumerable<(Type? SrcType, Type DstType)> MatchTypeHierarchies(Type? oldType, Type newType)
    {
        var oldBase = oldType;
        for (var newBase = newType; newBase is not null; newBase = newBase.BaseType)
        {
            if (FindMatchingOldTypeInHierarchy(oldBase, newBase) is { } match)
            {
                yield return (match, newBase);
                oldBase = match.BaseType;
            }
            else
                yield return (null, newBase);
        }
    }

    private Type? FindMatchingOldTypeInHierarchy(Type? oldType, Type newType)
    {
        for (; oldType is not null; oldType = oldType.BaseType)
        {
            if (GetNewType(oldType) is { } mapped)
            {
                if (mapped == newType) return oldType;
                // Allow Example<T1> as a match for Example<T2>.
                if (mapped.IsGenericType && newType.IsGenericType && mapped.GetGenericTypeDefinition() == newType.GetGenericTypeDefinition())
                    return oldType;
            }
        }
        return null;
    }

    private IEnumerable<(FieldInfo? SrcField, FieldInfo DstField)> GetFieldsToProcessUncached(Type? oldType, Type newType, bool canSkip)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var consumed = new HashSet<FieldInfo>();

        foreach (var (oldBase, newBase) in MatchTypeHierarchies(oldType, newType).Reverse())
        {
            foreach (var dstField in newBase.GetFields(flags))
            {
                if (dstField.DeclaringType != newBase) continue;
                if (dstField.FieldType.IsPointer) continue;
                if (dstField.HasAttribute<SkipHotloadAttribute>()) continue;

                if (canSkip && oldBase != null)
                {
                    if (dstField.FieldType.IsPrimitive) continue;
                    if (dstField.FieldType.IsValueType || dstField.FieldType.IsSealed)
                    {
                        if (_skip.ShouldProcessType(dstField.FieldType)) continue;
                        if (_autoSkip?.ShouldProcessType(dstField.FieldType) ?? false) continue;
                    }
                }

                var srcField = oldBase == null ? null : FindSource(oldBase, dstField, flags);
                if (srcField != null)
                {
                    var newSrcType = GetNewType(srcField.FieldType);
                    if (newSrcType == null || !dstField.FieldType.IsAssignableFrom(newSrcType))
                    {
                        // The field changed type completely: its old value cannot be kept.
                        Discard($"field {dstField.Name} changed type from {srcField.FieldType.ToSimpleString()} to {dstField.FieldType.ToSimpleString()}; the old value is discarded", dstField);
                        consumed.Add(srcField);
                        srcField = null;
                    }
                    else
                        consumed.Add(srcField);
                }
                yield return (srcField, dstField);
            }

            if (Strict && oldBase != null)
            {
                foreach (var removed in oldBase.GetFields(flags))
                    if (removed.DeclaringType == oldBase && !consumed.Contains(removed) && !removed.HasAttribute<SkipHotloadAttribute>() && !removed.FieldType.IsPointer)
                        throw Reject($"field {removed.Name} was removed; field removal or ambiguous rename requires an explicit migration");
            }
        }
    }

    private static FieldInfo? FindSource(Type oldBase, FieldInfo dstField, BindingFlags flags)
    {
        var exact = oldBase.GetField(dstField.Name, flags);
        if (exact != null) return exact;
        foreach (var former in dstField.GetCustomAttributes<ReloadFormerNameAttribute>(false))
            if (oldBase.GetField(former.Name, flags) is { } renamed)
                return renamed;
        return null;
    }

    /// <summary>Copies every field of an instance whose type does not change (used for the host's native wrappers).</summary>
    public void ProcessObjectFields(object oldInst, object newInst, Type? stopBefore = null)
    {
        var oldType = oldInst.GetType();
        var newType = newInst.GetType();
        var oldPath = CurrentPath;
        try
        {
            foreach (var (srcField, dstField) in GetFieldsToProcess(oldType, newType, ReferenceEquals(oldInst, newInst)))
            {
                if (stopBefore != null && dstField.DeclaringType!.IsAssignableFrom(stopBefore)) continue;
                if (TracePaths && oldPath != null) CurrentPath = oldPath[dstField];
                CurrentSrcField = srcField;
                CurrentDstField = dstField;

                object? newValue;
                if (srcField == null)
                {
                    // An existing instance already has a value for this field. Only initialize fields on a new instance.
                    if (ReferenceEquals(oldInst, newInst)) continue;

                    if (dstField.GetCustomAttribute<InitializedByAttribute>() is { } initializedBy)
                    {
                        if (initializedBy.MethodName is null) continue;
                        var initMethod = dstField.DeclaringType!.GetMethod(initializedBy.MethodName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        if (initMethod is null)
                        {
                            Log(HotloadEntryType.Error, $"Invalid InitializedByAttribute, method not found.", dstField);
                            continue;
                        }
                        initMethod.Invoke(newInst, null);
                        continue;
                    }
                    if (!TryGetDefaultValue(dstField, out newValue)) continue;
                }
                else
                    newValue = GetNewInstance(srcField.GetValue(oldInst));

                dstField.SetValue(newInst, newValue);
            }
        }
        finally
        {
            CurrentPath = oldPath;
            CurrentSrcField = null;
            CurrentDstField = null;
        }
    }
}
