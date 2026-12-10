// Iron Engine. Bridges the host's IReloadAdapter contract into the upgrader pipeline.

using System.Reflection;

namespace Iron.HotReload;

/// <summary>
/// Gives host adapters (native wrappers, Godot variants, networking) first refusal on the types they claim. The
/// adapter allocates a detached candidate and registers it before it traverses children.
/// </summary>
[UpgraderGroup(typeof(RootUpgraderGroup), GroupOrder.First), AttemptAfter(typeof(PrimitiveUpgrader), typeof(UnmigratableUpgrader), typeof(PersistentHandleUpgrader))]
internal sealed class AdapterUpgrader : Hotload.InstanceUpgrader
{
    private readonly Dictionary<Type, IReloadAdapter?> _claims = new();

    protected override void OnClearCache() => _claims.Clear();

    private IReloadAdapter? Find(Type type)
    {
        if (_claims.TryGetValue(type, out var found)) return found;
        found = null;
        // Reflection objects and delegates are migrated structurally, whatever the host claims.
        if (!type.IsArray && !type.IsEnum && !typeof(Delegate).IsAssignableFrom(type) && !typeof(MemberInfo).IsAssignableFrom(type) &&
            !typeof(Assembly).IsAssignableFrom(type) && !typeof(ParameterInfo).IsAssignableFrom(type))
        {
            // Host services that are plainly shared (synchronization contexts, schedulers) are never handed to an adapter.
            if (!GetUpgrader<SkipUpgrader>().ShouldProcessType(type))
                foreach (var adapter in Hotload.Adapters)
                    if (adapter.CanMigrate(type)) { found = adapter; break; }
        }
        _claims.Add(type, found);
        return found;
    }

    public override bool ShouldProcessType(Type type) => Hotload.Adapters.Count > 0 && Find(type) != null;

    protected override bool OnTryCreateNewInstance(object oldInstance, out object? newInstance)
    {
        var oldType = oldInstance.GetType();
        var adapter = Find(oldType);
        newInstance = null;
        if (adapter == null) return false;
        if (!oldType.IsValueType && CachedUpgrader.TryGetCachedInstance(oldInstance, out newInstance)) return true;

        var newType = GetNewType(oldType);
        if (newType == null)
        {
            Discard($"live type {oldType.ToSimpleString()} was removed");
            GetUpgrader<DefaultUpgrader>().NotifyRemoved(oldInstance);
            newInstance = null;
            return true;
        }
        var owner = Hotload.Owner ?? throw new InvalidOperationException("Adapters require a migration context.");
        newInstance = adapter.Migrate(oldInstance, newType, owner, CurrentPath?.ToString() ?? "root");
        if (!oldType.IsValueType && newInstance != null)
        {
            AddCachedInstance(oldInstance, newInstance);
            if (ReferenceEquals(oldInstance, newInstance)) GetUpgrader<DefaultUpgrader>().NotifyPersisted(oldInstance);
        }
        return true;
    }

    protected override bool OnTryUpgradeInstance(object oldInstance, object newInstance, bool createdElsewhere) => false;
}

/// <summary>Registered roots and reload primitives of the persistent host are never copied.</summary>
[UpgraderGroup(typeof(RootUpgraderGroup), GroupOrder.First), AttemptBefore(typeof(PrimitiveUpgrader))]
internal sealed class PersistentHandleUpgrader : Hotload.InstanceUpgrader
{
    public override bool ShouldProcessType(Type type)
        => !type.IsPrimitive && (type.IsGenericType ? type.GetGenericTypeDefinition() == typeof(System.Runtime.CompilerServices.StrongBox<>) : type.Assembly == typeof(Hotload).Assembly);

    protected override bool OnTryCreateNewInstance(object oldInstance, out object? newInstance)
    {
        newInstance = oldInstance;
        return HotReload.IsPersistentHandle(oldInstance);
    }

    protected override bool OnTryUpgradeInstance(object oldInstance, object newInstance, bool createdElsewhere) => false;
}

/// <summary>
/// State that cannot be reconstructed: running work, threads, native handles. Everything else that holds such
/// state has to go through a host adapter instead.
/// </summary>
[UpgraderGroup(typeof(RootUpgraderGroup), GroupOrder.First), AttemptBefore(typeof(PrimitiveUpgrader))]
internal sealed class UnmigratableUpgrader : Hotload.InstanceUpgrader
{
    public override bool ShouldProcessType(Type type)
        => type == typeof(IntPtr) || type == typeof(UIntPtr) || type == typeof(System.Runtime.InteropServices.GCHandle) || type.IsPointer ||
           typeof(Thread).IsAssignableFrom(type) || typeof(WaitHandle).IsAssignableFrom(type) ||
           typeof(System.Runtime.InteropServices.SafeHandle).IsAssignableFrom(type) || type.IsByRefLike;

    protected override bool OnTryCreateNewInstance(object oldInstance, out object? newInstance)
    {
        newInstance = oldInstance;
        switch (oldInstance)
        {
            case IntPtr pointer:
                if (pointer == IntPtr.Zero || !Strict) return true;
                throw Reject("native pointer or GC handle requires an ownership adapter");
            case UIntPtr pointer:
                if (pointer == UIntPtr.Zero || !Strict) return true;
                throw Reject("native pointer or GC handle requires an ownership adapter");
            case System.Runtime.InteropServices.GCHandle:
                throw Reject("native pointer or GC handle requires an ownership adapter");
        }
        throw Reject("active work or external resource requires a cooperative host adapter");
    }

    protected override bool OnTryUpgradeInstance(object oldInstance, object newInstance, bool createdElsewhere) => false;
}

/// <summary>Enums of replaced assemblies keep their value and take the replacement enum type.</summary>
[UpgraderGroup(typeof(RootUpgraderGroup))]
internal sealed class EnumUpgrader : Hotload.InstanceUpgrader
{
    public override bool ShouldProcessType(Type type) => type.IsEnum;

    protected override bool OnTryCreateNewInstance(object oldInstance, out object? newInstance)
    {
        var oldType = oldInstance.GetType();
        var newType = GetNewType(oldType);
        if (newType == oldType) { newInstance = oldInstance; return true; }
        if (newType == null)
        {
            Discard($"enum {oldType.ToSimpleString()} was removed");
            newInstance = null;
            return true;
        }
        newInstance = Enum.ToObject(newType, Convert.ChangeType(oldInstance, Enum.GetUnderlyingType(oldType))!);
        return true;
    }

    protected override bool OnTryUpgradeInstance(object oldInstance, object newInstance, bool createdElsewhere) => false;
}
