// Written for Iron Engine. s&box unloads what a mount loaded when the mount is disabled (the mounted resources are
// destroyed in ResourceLoader.Shutdown); Godot's ResourceLoader keeps a resource by path for as long as someone holds
// it, so this is the equivalent: a disabled or refreshed mount's resources are taken out of that cache.

#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;

namespace Iron.Mounting;

/// <summary>
/// Keeps track of the Godot resources made from mount resources and removes them from <c>ResourceLoader</c>'s cache
/// when their loader is shut down, which is what disabling or refreshing a mount does. A resource that is taken out of
/// the cache keeps working for whoever holds it (it is reference counted); loading its <c>mount://</c> path again
/// builds a new resource if the mount is enabled and fails if it is not.
/// </summary>
internal static class MountResourceCache
{
    private sealed class Tracked
    {
        public readonly HashSet<ulong> Ids = new();
    }

    private static readonly ConditionalWeakTable<MountResourceLoader, Tracked> Loaders = new();

    /// <summary>Remember a resource made from <paramref name="loader"/> so it can be evicted when the loader is shut down.</summary>
    public static void Track(MountResourceLoader loader, Resource resource)
    {
        if (loader.IsShutdown || !GodotObject.IsInstanceValid(resource))
            return;

        var id = resource.GetInstanceId();
        Tracked tracked;
        lock (Loaders)
        {
            if (!Loaders.TryGetValue(loader, out tracked!))
            {
                tracked = new Tracked();
                Loaders.Add(loader, tracked);
                var ids = tracked.Ids;
                loader.ShutdownActions += () => EvictAll(ids);
            }
        }

        lock (tracked.Ids)
            tracked.Ids.Add(id);

        // The loader may have shut down while this was being added.
        if (loader.IsShutdown)
            EvictAll(tracked.Ids);
    }

    /// <summary>Take a resource out of <c>ResourceLoader</c>'s cache if it was loaded from a <c>mount://</c> path.</summary>
    public static void Evict(Resource? resource)
    {
        if (resource is null || !GodotObject.IsInstanceValid(resource))
            return;
        EvictIds([resource.GetInstanceId()]);
    }

    private static void EvictAll(HashSet<ulong> ids)
    {
        ulong[] snapshot;
        lock (ids)
        {
            snapshot = new ulong[ids.Count];
            ids.CopyTo(snapshot);
            ids.Clear();
        }
        EvictIds(snapshot);
    }

    private static void EvictIds(ulong[] ids)
    {
        if (ids.Length == 0)
            return;

        // The resource cache is the main thread's: a mount can be disabled from any thread.
        if (OS.GetThreadCallerId() != OS.GetMainThreadId())
        {
            Callable.From(() => EvictIds(ids)).CallDeferred();
            return;
        }

        foreach (var id in ids)
        {
            if (GodotObject.InstanceFromId(id) is Resource resource && MountPaths.IsMountPath(resource.ResourcePath))
                resource.ResourcePath = "";
        }
    }
}
