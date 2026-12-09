using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Godot.NativeInterop;

#nullable enable

namespace Godot
{
    internal static class DisposablesTracker
    {
        [UnmanagedCallersOnly]
        internal static void OnGodotShuttingDown()
        {
            try
            {
                OnGodotShuttingDownImpl();
            }
            catch (Exception e)
            {
                ExceptionUtils.LogException(e);
            }
        }

        private static void OnGodotShuttingDownImpl()
        {
            Bridge.HotReloadBridge.ShutdownAction?.Invoke();
            bool isStdoutVerbose;

            try
            {
                isStdoutVerbose = OS.IsStdOutVerbose();
            }
            catch (ObjectDisposedException)
            {
                // OS singleton already disposed. Maybe OnUnloading was called twice.
                isStdoutVerbose = false;
            }

            if (isStdoutVerbose)
                GD.Print("Unloading: Disposing tracked instances...");

            // Dispose Godot Objects first, and only then dispose other disposables
            // like StringName, NodePath, Godot.Collections.Array/Dictionary, etc.
            // The Godot Object Dispose() method may need any of the later instances.

            // Wrappers that became unreachable since the last collection have a cleared weak reference but
            // may still wait for their finalizer, which releases the unsafe reference they hold on the native
            // object. Left alone, the finalizer thread runs concurrently with the native shutdown (leaked
            // unsafe references, crashes or hangs). Let the pending finalizers finish while the engine is
            // still intact, then dispose the survivors; holding them strongly keeps the finalizer thread
            // away from them while they are disposed.
            //
            // Disposing can itself create wrappers (native callbacks that hand objects to managed code) or make
            // others unreachable, so repeat until a pass finds nothing left. One object whose Dispose throws must
            // not strand the rest: they would be finalized on the finalizer thread during native teardown.
            // An instance whose Dispose threw is logged once and not retried: it would just throw again.
            var failed = new HashSet<object>(ReferenceEqualityComparer.Instance);

            for (int pass = 0; pass < MaxShutdownPasses; pass++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();

                var godotObjects = new List<GodotObject>();

                foreach (WeakReference<GodotObject> item in GodotObjectInstances.Keys)
                {
                    if (item.TryGetTarget(out GodotObject? self) && !failed.Contains(self))
                        godotObjects.Add(self);
                }

                var otherDisposables = new List<IDisposable>();

                foreach (WeakReference<IDisposable> item in OtherInstances.Keys)
                {
                    if (item.TryGetTarget(out IDisposable? self) && !failed.Contains(self))
                        otherDisposables.Add(self);
                }

                if (godotObjects.Count == 0 && otherDisposables.Count == 0)
                    break;

                foreach (GodotObject self in godotObjects)
                {
                    if (!DisposeDuringShutdown(self))
                        failed.Add(self);
                }

                foreach (IDisposable self in otherDisposables)
                {
                    if (!DisposeDuringShutdown(self))
                        failed.Add(self);
                }
            }

            // Whatever the disposals released is finalized now, while the engine is intact.
            GC.Collect();
            GC.WaitForPendingFinalizers();

            if (isStdoutVerbose)
                GD.Print("Unloading: Finished disposing tracked instances.");
        }

        private const int MaxShutdownPasses = 4;

        private static bool DisposeDuringShutdown(IDisposable instance)
        {
            try
            {
                instance.Dispose();
                return true;
            }
            catch (Exception e)
            {
                ExceptionUtils.LogException(e);
                return false;
            }
        }

        private static ConcurrentDictionary<WeakReference<GodotObject>, byte> GodotObjectInstances { get; } =
            new();

        private static ConcurrentDictionary<WeakReference<IDisposable>, byte> OtherInstances { get; } =
            new();

        public static WeakReference<GodotObject> RegisterGodotObject(GodotObject godotObject)
        {
            var weakReferenceToSelf = new WeakReference<GodotObject>(godotObject);
            GodotObjectInstances.TryAdd(weakReferenceToSelf, 0);
            return weakReferenceToSelf;
        }

        public static WeakReference<IDisposable> RegisterDisposable(IDisposable disposable)
        {
            var weakReferenceToSelf = new WeakReference<IDisposable>(disposable);
            OtherInstances.TryAdd(weakReferenceToSelf, 0);
            return weakReferenceToSelf;
        }

        public static void UnregisterGodotObject(GodotObject godotObject, WeakReference<GodotObject> weakReferenceToSelf)
        {
            if (!GodotObjectInstances.TryRemove(weakReferenceToSelf, out _))
                throw new ArgumentException("Engine object not registered.", nameof(weakReferenceToSelf));
        }

        public static void UnregisterDisposable(WeakReference<IDisposable> weakReference)
        {
            if (!OtherInstances.TryRemove(weakReference, out _))
                throw new ArgumentException("Disposable not registered.", nameof(weakReference));
        }
    }
}
