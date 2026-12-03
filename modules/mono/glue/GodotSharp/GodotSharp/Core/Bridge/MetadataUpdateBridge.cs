#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection.Metadata;
using System.Threading;
using Godot;
using Godot.Bridge;
using Godot.NativeInterop;

[assembly: MetadataUpdateHandler(typeof(MetadataUpdateBridge))]

namespace Godot
{
    public partial class GodotObject
    {
        /// <summary>Forgets the native base class names cached for the given types, or all of them for <c>null</c>.</summary>
        internal static void ClearNativeNameCache(Type[]? types)
        {
            if (types == null)
            {
                _nativeNames.Clear();
                return;
            }

            foreach (var type in types)
                _nativeNames.Remove(type);
        }
    }
}

namespace Godot.Bridge
{
    /// <summary>
    /// The engine's side of C# hot reload by Edit and Continue. When a method body is replaced in place
    /// (<c>MetadataUpdater.ApplyUpdate</c>), the runtime and the host call every <c>MetadataUpdateHandler</c> of the
    /// loaded assemblies: <c>ClearCache</c> first, then <c>UpdateApplication</c>. This is Godot's handler. It drops
    /// the reflection caches GodotSharp keeps and tells libraries that cache their own per-type data.
    /// <para>
    /// A body edit changes no member the engine knows about (exports, signals, method lists and signatures only
    /// change in an assembly swap), so the script registry and the method trampolines stay valid and are not touched.
    /// </para>
    /// </summary>
    public static class MetadataUpdateBridge
    {
        private static readonly List<Action<Type[]?>> CacheClearers = new();
        private static readonly List<Action<Type[]?>> Listeners = new();
        private static long _revision;

        /// <summary>Counts applied deltas, so code can tell whether something it cached before is current.</summary>
        public static long Revision => Interlocked.Read(ref _revision);

        /// <summary>
        /// Registers a callback that discards cached per-type data. It receives the types that changed, or
        /// <c>null</c> when everything may have. It must belong to a persistent assembly (not to hot reloaded
        /// game code), because the registry would keep a reloaded generation alive.
        /// </summary>
        public static IDisposable RegisterCacheClearer(Action<Type[]?> clear) => Register(CacheClearers, clear);

        /// <summary>Registers a callback that runs after a delta was applied and the caches were cleared.</summary>
        public static IDisposable RegisterListener(Action<Type[]?> listener) => Register(Listeners, listener);

        private static Registration Register(List<Action<Type[]?>> list, Action<Type[]?> callback)
        {
            ArgumentNullException.ThrowIfNull(callback);
            if (callback.Method.DeclaringType?.IsCollectible == true || callback.Target?.GetType().IsCollectible == true)
                throw new ArgumentException("Callbacks must be owned by a persistent assembly; a callback from reloadable code would pin its generation.", nameof(callback));
            lock (list) list.Add(callback);
            return new Registration(() => { lock (list) list.Remove(callback); });
        }

        // The runtime's contract for a MetadataUpdateHandler: static methods with these names and this signature.
        internal static void ClearCache(Type[]? updatedTypes)
        {
            GodotObject.ClearNativeNameCache(updatedTypes);
            Invoke(CacheClearers, updatedTypes);
        }

        internal static void UpdateApplication(Type[]? updatedTypes)
        {
            Interlocked.Increment(ref _revision);
            Invoke(Listeners, updatedTypes);
        }

        private static void Invoke(List<Action<Type[]?>> list, Type[]? types)
        {
            Action<Type[]?>[] snapshot;
            lock (list) snapshot = list.ToArray();
            foreach (var callback in snapshot)
            {
                try { callback(types); }
                catch (Exception exception) { ExceptionUtils.LogException(exception); }
            }
        }

        private sealed class Registration(Action remove) : IDisposable
        {
            private Action? _remove = remove;
            public void Dispose() => Interlocked.Exchange(ref _remove, null)?.Invoke();
        }
    }
}
