#nullable enable
using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Iron.HotReload;

namespace Godot.Bridge;

public sealed class HotReloadBridge : IReloadHost, IReloadAdapter, IReloadParticipant
{
    public static bool Enabled { get; private set; }
    public static Action? FrameAction { get; set; }
    public static Action? ShutdownAction { get; set; }
    public static void Enable() => Enabled = true;

    public bool TryPause(out IDisposable? lease)
    {
        // Tasks owned by external schedulers cannot be safely reconstructed here.
        var scheduler = Dispatcher.DefaultGodotTaskScheduler;
        if (scheduler != null) return scheduler.TryPauseForReload(out lease);
        lease = new EmptyLease();
        return true;
    }

    public bool OwnsStaticType(Type type)
    {
        // Generated native-name caches contain only immutable native names, and are
        // regenerated lazily. They must never be treated as user gameplay state.
        return typeof(GodotObject.PropertyName).IsAssignableFrom(type) ||
            typeof(GodotObject.MethodName).IsAssignableFrom(type) ||
            typeof(GodotObject.SignalName).IsAssignableFrom(type);
    }

    public void Prepare(Generation outgoing, Generation candidate, MigrationContext context, ReloadTransaction transaction)
    {
        var roots = CustomGCHandle.GetReloadHandles().Select(h => new HandleRoot(h)).ToArray();
        foreach (var root in roots)
        {
            var value = root.Read();
            if (value == null) continue;
            // Signal awaiters are owned by the engine (the native signal holds their handle) and stay in place, but
            // the continuation they retain belongs to project code. It is migrated and re-pointed at commit.
            if (value is SignalAwaiter awaiter)
            {
                MigrateSignalAwaiter(awaiter, context, root.Name);
                continue;
            }
            if (value is GodotObject && value.GetType() == context.MapType(value.GetType()))
            {
                context.Persist(value);
                continue;
            }
            if (value is Delegate callback && !DelegateUtils.IsDelegateCollectible(callback)) continue;
            if (value is not Delegate && !outgoing.Assemblies.Contains(value.GetType().Assembly)) continue;
            var replacement = context.Migrate(value, root.Name);
            transaction.Stage(root, replacement);
        }
        // Ownership roots are appended after handle roots. All pointers remain
        // unchanged while detached candidates are prepared, and rollback restores
        // ownership before restoring the old handle targets.
        foreach (var pair in context.Replacements)
            if (pair.Key is GodotObject before && pair.Value is GodotObject after && !ReferenceEquals(before, after))
                transaction.Stage(new OwnershipRoot(before), after);
        ScriptManagerBridge.PrepareReloadRegistries(candidate, context, transaction);
    }

    public void Committed(MigrationContext context)
    {
        ScriptManagerBridge.RefreshReloadedScripts();
        // The network session survives a reload (Iron.Networking is shared): follow its objects to the new wrappers.
        Iron.Networking.NetworkBackend.NotifyReloadCommitted(old => context.Replacements.TryGetValue(old, out var replacement) ? replacement : null);
    }

    public bool CanMigrate(Type type) => typeof(GodotObject).IsAssignableFrom(type) || type.Assembly == typeof(GodotObject).Assembly;

    private static readonly FieldInfo? SignalContinuationField =
        typeof(SignalAwaiter).GetField("_continuation", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);

    // await ToSignal(...): the SignalAwaiter is a persistent object that native code calls into. Its continuation is
    // the async state machine box of the awaiting method, which resumes in the replacement assembly once the field
    // is re-pointed. The write is part of the reload transaction, so a failed reload restores the old continuation.
    private static void MigrateSignalAwaiter(SignalAwaiter awaiter, MigrationContext context, string path)
    {
        if (SignalContinuationField == null)
            throw new ReloadRejectedException(path, "signal awaiter layout is not supported");
        context.Register(awaiter, awaiter);
        if (SignalContinuationField.GetValue(awaiter) is not Delegate continuation) return;
        // A continuation of persistent code (an engine-side await) stays as it is.
        var owner = continuation.Target?.GetType() ?? continuation.Method.DeclaringType;
        if (owner == null || context.TryMapType(owner) == owner) return;
        var migrated = context.Migrate(continuation, path + ".continuation");
        if (!ReferenceEquals(migrated, continuation))
            context.StageWrite(new FieldRoot(awaiter, SignalContinuationField), migrated);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA1816", Justification = "Detached reload candidates acquire native ownership only when committed.")]
    public object Migrate(object source, Type destination, MigrationContext context, string path)
    {
        if (source is SignalAwaiter signalAwaiter)
        {
            MigrateSignalAwaiter(signalAwaiter, context, path);
            return source;
        }
        if (source is GodotObject native)
        {
            if (native.GetType() == destination) return native;
            static Type NativeBase(Type type)
            {
                while (type.Assembly != typeof(GodotObject).Assembly) type = type.BaseType!;
                return type;
            }
            if (NativeBase(native.GetType()) != NativeBase(destination))
                throw new ReloadRejectedException(path, "native base class changed");
            for (var current = destination; current.Assembly != typeof(GodotObject).Assembly; current = current.BaseType!)
                // A lenient reload lets the new type's static constructor run while the candidate is allocated; its
                // statics are then overwritten by the migrated values of the old ones.
                if (context.Options.Strict && !MigrationContext.HasSafeInitializer(current))
                    throw new ReloadRejectedException(path, $"script initializer on {current} requires an explicit adapter");
            if (destination.GetMethod("Finalize", BindingFlags.NonPublic | BindingFlags.Instance)?.DeclaringType != typeof(GodotObject))
                throw new ReloadRejectedException(path, "script initializer or finalizer requires an explicit adapter");
            var candidate = (GodotObject)RuntimeHelpers.GetUninitializedObject(destination);
            GC.SuppressFinalize(candidate);
            context.Register(source, candidate);
            context.MigrateFields(source, candidate, path, typeof(GodotObject));
            return candidate;
        }
        if (source is Variant variant)
        {
            object replacement = variant;
            context.Register(source, replacement);
            Unsafe.Unbox<Variant>(replacement) = variant.MigrateForReload(context, path);
            return replacement;
        }
        // Native containers store ObjectIDs and callable handles, whose managed
        // targets are staged separately. Keep their native identity and ownership.
        if (source is Collections.Array or Collections.Dictionary) return source;
        if (source is Collections.IGenericGodotArray array)
        {
            var replacement = Activator.CreateInstance(destination, array.UnderlyingArray)!;
            context.Register(source, replacement);
            return replacement;
        }
        if (source is Collections.IGenericGodotDictionary dictionary)
        {
            var replacement = Activator.CreateInstance(destination, dictionary.UnderlyingDictionary)!;
            context.Register(source, replacement);
            return replacement;
        }
        if (source is StringName or NodePath or Rid || source is Vector2 or Vector2I or Vector3 or Vector3I or Vector4 or Vector4I
            or Rect2 or Rect2I or Transform2D or Transform3D or Basis or Quaternion or Plane or Aabb or Color or Projection)
            return source;
        if (source is Signal signal)
            return new Signal((GodotObject)context.Migrate(signal.Owner, path + ".Owner")!, signal.Name);
        if (source is Callable callable)
        {
            if (callable.Delegate == null)
                return new Callable((GodotObject)context.Migrate(callable.Target, path + ".Target")!, callable.Method);
            unsafe
            {
                return Callable.CreateWithUnsafeTrampoline((Delegate)context.Migrate(callable.Delegate, path + ".Delegate")!, null);
            }
        }
        throw new ReloadRejectedException(path, $"native value {source.GetType()} requires a migration adapter");
    }

    private sealed class HandleRoot(GCHandle handle) : IReloadRoot
    {
        public string Name => $"native handle {GCHandle.ToIntPtr(handle)}";
        public object? Read() => handle.Target;
        public void Write(object? value) => CustomGCHandle.ReplaceReloadTarget(handle, value!);
    }

    private sealed class OwnershipRoot(GodotObject before) : IReloadRoot
    {
        private GodotObject _owner = before;
        public string Name => "native object ownership";
        public object Read() => _owner;
        public void Write(object? value)
        {
            var target = (GodotObject)value!;
            if (ReferenceEquals(_owner, target)) return;
            _owner.TransferReloadOwnershipTo(target);
            _owner = target;
        }
    }

    private sealed class EmptyLease : IDisposable { public void Dispose() { } }
}
