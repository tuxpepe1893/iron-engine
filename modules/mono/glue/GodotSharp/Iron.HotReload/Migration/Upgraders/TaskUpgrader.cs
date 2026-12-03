// Iron Engine. Async continuations across a reload.
//
// Roslyn compiles an async method into a state machine struct, which the runtime boxes into an
// AsyncStateMachineBox<TStateMachine> (itself a Task) when the method first suspends. The box is registered as
// the continuation of whatever the method awaits. To resume in the replacement assembly, the box is copied into a
// box of the replacement state machine (the state machine types map by generated-name ordinals) and every
// pending task that held the old box as a continuation is re-pointed at the copy when the reload commits.

using System.Reflection;
using System.Runtime.CompilerServices;

namespace Iron.HotReload;

/// <summary>Persistent services that may be referenced by migrated runtime objects but never reference reloaded code.</summary>
internal static class RuntimeAsync
{
    private static readonly FieldInfo? ContinuationField = typeof(Task).GetField("m_continuationObject", BindingFlags.Instance | BindingFlags.NonPublic);

    public static bool Supported => ContinuationField != null;
    public static FieldInfo ContinuationObject => ContinuationField ?? throw new ReloadRejectedException("System.Threading.Tasks.Task", "this runtime has an unsupported Task layout");

    public static bool IsStateMachineBox(Type type)
        => type.IsGenericType && type.GetInterfaces().Any(i => i.Name == "IAsyncStateMachineBox") && typeof(Task).IsAssignableFrom(type);

    public static bool IsContinuationObject(Type type)
    {
        if (type.Assembly != typeof(object).Assembly) return false;
        for (var current = type; current != null; current = current.BaseType)
            if (current.FullName == "System.Threading.Tasks.TaskContinuation") return true;
        return false;
    }

    public static bool IsAwaiterOrBuilderStruct(Type type)
        => type.IsValueType && !type.IsPrimitive && !type.IsEnum && type.Assembly == typeof(object).Assembly &&
           (type.Namespace == "System.Runtime.CompilerServices" || type.Namespace == "System.Threading.Tasks");
}

/// <summary>Writes one field of a persistent object when the reload commits, and restores it on rollback.</summary>
public sealed class FieldRoot(object target, FieldInfo member) : IReloadRoot
{
    public string Name => $"{target.GetType().Name}.{member.Name}";
    public object? Read() => member.GetValue(target);
    public void Write(object? value) => member.SetValue(target, value);
}

[UpgraderGroup(typeof(RootUpgraderGroup), GroupOrder.First), AttemptBefore(typeof(PrimitiveUpgrader)), AttemptAfter(typeof(PersistentHandleUpgrader))]
internal sealed class TaskUpgrader : Hotload.InstanceUpgrader
{
    private readonly HashSet<object> _retargeted = new(ReferenceEqualityComparer.Instance);

    protected override void OnClearCache() => _retargeted.Clear();

    public override bool ShouldProcessType(Type type) => typeof(Task).IsAssignableFrom(type);

    protected override bool OnTryCreateNewInstance(object oldInstance, out object? newInstance)
    {
        var task = (Task)oldInstance;
        var type = oldInstance.GetType();
        var swapped = IsSwappedType(type);
        if (CachedUpgrader.TryGetCachedInstance(oldInstance, out newInstance)) return true;

        if (task.IsCompleted)
        {
            if (!swapped) { newInstance = oldInstance; return true; }
            return DefaultUpgrader.TryCreateNewInstance(oldInstance, out newInstance);
        }

        if (RuntimeAsync.IsStateMachineBox(type))
        {
            if (!swapped)
                throw Reject("a suspended async method of a persistent assembly awaits reloaded code; it cannot be resumed in the replacement");
            if (!RuntimeAsync.Supported) throw Reject("this runtime has an unsupported Task layout");
            return DefaultUpgrader.TryCreateNewInstance(oldInstance, out newInstance);
        }

        if (swapped)
            throw Reject("a pending task of a replaced type cannot be migrated");

        // A pending task owned by the runtime or the host (Task.Delay, TaskCompletionSource, WhenAll...). It stays,
        // and the continuations it holds that belong to reloaded code are re-pointed at their replacements.
        newInstance = oldInstance;
        if (_retargeted.Add(oldInstance))
            ScheduleLateProcessInstance(oldInstance, oldInstance);
        return true;
    }

    protected override bool OnTryUpgradeInstance(object oldInstance, object newInstance, bool createdElsewhere) => false;

    protected override int OnProcessInstance(object oldInstance, object newInstance)
    {
        if (!RuntimeAsync.Supported) throw Reject("this runtime has an unsupported Task layout");
        var field = RuntimeAsync.ContinuationObject;
        var continuation = field.GetValue(oldInstance);
        if (continuation == null) return 1;
        var path = CurrentPath;
        var migrated = GetNewInstance(continuation);
        if (!ReferenceEquals(migrated, continuation))
            Hotload.StageWrite(new FieldRoot(oldInstance, field), migrated);
        return 1;
    }
}

/// <summary>Continuation objects the runtime wraps around awaiting code (synchronization-context and scheduler posts).</summary>
[UpgraderGroup(typeof(RootUpgraderGroup), GroupOrder.First), AttemptBefore(typeof(PrimitiveUpgrader)), AttemptAfter(typeof(PersistentHandleUpgrader))]
internal sealed class RuntimeContinuationUpgrader : Hotload.InstanceUpgrader
{
    public override bool ShouldProcessType(Type type) => RuntimeAsync.IsContinuationObject(type) || RuntimeAsync.IsAwaiterOrBuilderStruct(type);

    protected override bool OnTryCreateNewInstance(object oldInstance, out object? newInstance)
    {
        var type = oldInstance.GetType();
        if (!type.IsValueType && CachedUpgrader.TryGetCachedInstance(oldInstance, out newInstance)) return true;
        newInstance = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
        if (type.IsValueType)
        {
            // Struct builders and awaiters hold task references; they are populated in place on the fresh box.
            DefaultUpgrader.ProcessObjectFields(oldInstance, newInstance);
        }
        else
        {
            AddCachedInstance(oldInstance, newInstance);
            ScheduleProcessInstance(oldInstance, newInstance);
        }
        return true;
    }

    protected override bool OnTryUpgradeInstance(object oldInstance, object newInstance, bool createdElsewhere) => false;

    protected override int OnProcessInstance(object oldInstance, object newInstance)
    {
        DefaultUpgrader.ProcessObjectFields(oldInstance, newInstance);
        return 1;
    }
}

/// <summary>
/// A TaskCompletionSource is owned by whoever completes it; it stays, and the continuations its task holds that
/// belong to reloaded code are re-pointed at their replacements.
/// </summary>
[UpgraderGroup(typeof(RootUpgraderGroup), GroupOrder.First), AttemptBefore(typeof(PrimitiveUpgrader)), AttemptAfter(typeof(PersistentHandleUpgrader))]
internal sealed class TaskCompletionSourceUpgrader : Hotload.InstanceUpgrader
{
    public override bool ShouldProcessType(Type type)
        => type == typeof(TaskCompletionSource) || (type.IsConstructedGenericType && type.GetGenericTypeDefinition() == typeof(TaskCompletionSource<>));

    protected override bool OnTryCreateNewInstance(object oldInstance, out object? newInstance)
    {
        if (IsSwappedType(oldInstance.GetType()))
            throw Reject("a task completion source of a replaced type cannot be migrated");
        newInstance = oldInstance;
        if (!CachedUpgrader.TryGetCachedInstance(oldInstance, out _))
        {
            AddCachedInstance(oldInstance, oldInstance);
            ScheduleProcessInstance(oldInstance, oldInstance);
        }
        return true;
    }

    protected override bool OnTryUpgradeInstance(object oldInstance, object newInstance, bool createdElsewhere) => false;

    protected override int OnProcessInstance(object oldInstance, object newInstance)
    {
        var task = oldInstance.GetType().GetProperty("Task")!.GetValue(oldInstance);
        GetNewInstance(task);
        return 1;
    }
}
