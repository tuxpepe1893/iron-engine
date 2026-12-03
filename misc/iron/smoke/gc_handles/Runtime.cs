using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

// A RefCounted that only its C# wrapper references holds a weak GC handle. When the wrapper has been collected but
// not finalized yet and native code references the object again, the weak -> strong swap finds no target and frees
// the handle. The binding must not try to swap or dereference that handle again (issue: "Handle is not initialized"
// from ScriptManagerBridge.SwapGCHandleForType / SetGodotObjectPtr, or a FATAL "gchandle.is_released()" for a
// resource with a C# script). A C# script instance gets a new managed instance right away, so native code never calls
// C# with the released handle; its state is lost. The finalizer thread is parked so the window is deterministic.
public partial class Runtime : Node
{
    static readonly ManualResetEventSlim Gate = new(false);
    static readonly ManualResetEventSlim Blocked = new(false);
    static readonly List<Resource> Kept = new();

    sealed class FinalizerBlocker
    {
        ~FinalizerBlocker() { Blocked.Set(); Gate.Wait(); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void MakeBlocker() => _ = new FinalizerBlocker();

    // Loads keep the wrapper reachable for now; once the returned native reference is released, only the wrapper
    // references the cached resource, so its GC handle is weak.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static ulong Touch(string path)
    {
        var res = GD.Load<Resource>(path);
        Kept.Add(res);
        return res.GetInstanceId();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void ReferenceThenRelease()
    {
        // A native reference while the wrapper is collected but not finalized, then every native reference goes
        // away: the pending finalizer frees the resource.
        var scene = GD.Load<PackedScene>("res://holder_freed.tscn");
        scene.Dispose();
    }

    public override void _Ready()
    {
        ulong shared = Touch("res://shared.tres");
        ulong scripted = Touch("res://shared_script.tres");
        ulong freed = Touch("res://shared_freed.tres");
        ulong rebound = Touch("res://shared_rebound.tres");

        // Park the finalizer thread while the wrappers are still reachable, then let the GC collect them:
        // their weak handles are cleared, but they cannot be finalized yet.
        MakeBlocker();
        GC.Collect();
        if (!Blocked.Wait(5000))
        {
            GD.PrintErr("IRON_GC_HANDLES_FAIL: the finalizer thread did not park");
            GetTree().Quit(1);
            return;
        }
        Kept.Clear();
        GC.Collect();

        // Native code references the cached resources again (ext_resources): the swaps find no target.
        var holder = GD.Load<PackedScene>("res://holder.tscn");
        ReferenceThenRelease();

        // Still before the collected wrappers are finalized: C# and native code use the resources.
        bool ok = true;
        var node = holder.Instantiate();
        var windowData = node.GetMeta("shared_script").As<SharedData>();
        ok &= Check(windowData != null, "the scripted resource came back null from C#");
        // Native -> C# (CSharpInstance::get). The collected instance's state (Value = 9 from the .tres) is gone: the
        // replacement is a new instance with the script's defaults.
        ok &= Check(windowData != null && (int)windowData.Get("Value") == 7, "the scripted resource has no new managed instance");
        node.Free();
        // A new wrapper for a plain resource whose only native reference goes away before the collected wrapper is
        // finalized: that finalizer must not detach the new wrapper.
        Rebound = GD.Load<Gradient>("res://shared_rebound.tres");

        Gate.Set();
        GC.WaitForPendingFinalizers();

        // Every instance references the resources again from native code.
        for (int i = 0; i < 3; i++)
            holder.Instantiate().Free();

        ok &= Check(InstanceFromId(shared) is Resource again && again.GetInstanceId() == shared, "the shared resource is unreachable");
        ok &= Check(InstanceFromId(scripted) is SharedData data && ReferenceEquals(data, windowData) && data.Value == 7,
            "the scripted resource lost its replacement managed instance");
        ok &= Check(ReferenceEquals(InstanceFromId(rebound), Rebound), "the rebound resource lost its new wrapper");
        ok &= Check(InstanceFromId(freed) == null, "the released resource leaked");
        if (ok)
            GD.Print("IRON_GC_HANDLES_PASS");
        GetTree().Quit(ok ? 0 : 1);
    }

    static Gradient Rebound;

    static bool Check(bool condition, string message)
    {
        if (!condition)
            GD.PrintErr("IRON_GC_HANDLES_FAIL: " + message);
        return condition;
    }
}
