using System.Collections;
using Native;
using Iron.HotReload;
using static H;

internal static partial class Cases
{
    private static void Misc()
    {
        Add("Shared references keep their identity across roots", () =>
        {
            const string src = "public class N { public N Next; public N Self; public List<N> All = new(); }";
            using var fx = Build(src, src);
            var a = fx.Create("N"); var b = fx.Create("N");
            Fx.Set(a, "Next", b); Fx.Set(b, "Self", b); ((IList)Fx.Get(a, "All")!).Add(b); ((IList)Fx.Get(a, "All")!).Add(a);
            var movedB = fx.Mig(b, "static B.Instance"); var movedA = fx.Mig(a, "static A.Instance")!;
            Check(ReferenceEquals(Fx.Get(movedA, "Next"), movedB) && ReferenceEquals(Fx.Get(movedB!, "Self"), movedB), "aliasing across roots");
            Check(ReferenceEquals(((IList)Fx.Get(movedA, "All")!)[1], movedA), "cycle through a list");
            Check(ReferenceEquals(fx.Ctx.Replacements[a], movedA), "Replacements does not expose the candidate");
        });

        Add("Type timing report flags pathological types", () =>
        {
            const string src = "public class Big { public int V; } public class C { public List<Big> Items = new(); }";
            using var fx = Build(src, src, new MigrationOptions { LargeTypeInstances = 1000, SlowTypeMilliseconds = 100000 });
            var c = fx.Create("C"); var items = (IList)Fx.Get(c, "Items")!;
            for (var i = 0; i < 5000; i++) items.Add(fx.Create("Big"));
            fx.Mig(c, "static C.Current");
            var result = fx.Ctx.Complete();
            Check(result.TypeTimings.TryGetValue("Big", out var timing) && timing.Instances == 5000, "per-type instance count missing");
            Check(timing!.Roots != null && timing.Roots.ContainsKey("static C.Current"), "timing is not attributed to its root");
            Check(result.FlaggedTypes.Any(t => t.StartsWith("Big") && t.Contains("large")), "a type with thousands of instances was not flagged");
            Check(result.InstancesProcessed >= 5001 && result.ProcessingTime >= 0, "totals missing");
            using var slow = Build(src, src, new MigrationOptions { SlowTypeMilliseconds = 0 });
            var c2 = slow.Create("C"); ((IList)Fx.Get(c2, "Items")!).Add(slow.Create("Big"));
            slow.Mig(c2);
            Check(slow.Ctx.Complete().FlaggedTypes.Any(t => t.Contains("slow")), "a slow type was not flagged");
        });

        Add("SkipHotload keeps persistent types and fields out of the migration", () =>
        {
            const string src = "public class C { public Native.SkippedThing Shared = new(); [SkipHotload] public int Keep = 5; public int Moved = 6; }";
            using var fx = Build(src, src.Replace("public int Keep = 5;", "public int Keep = 50;"));
            var c = fx.Create("C"); var cache = Fx.Get(c, "Shared")!; Fx.Set(c, "Keep", 1); Fx.Set(c, "Moved", 2);
            var moved = fx.Mig(c)!;
            Check(ReferenceEquals(Fx.Get(moved, "Shared"), cache), "a SkipHotload type of a persistent assembly is shared");
            Check((int)Fx.Get(moved, "Moved")! == 2 && (int)Fx.Get(moved, "Keep")! != 1, "SkipHotload field was migrated");
        });

        Add("Host adapters see paths and migrate their children", () =>
        {
            const string src = "public class Thing { public int V; } public class C { public Native.HostBox Box = new(); }";
            var adapter = new HostBoxAdapter();
            using var fx = Build(src, src, null, adapter);
            var c = fx.Create("C"); var thing = fx.Create("Thing"); Fx.Set(thing, "V", 3);
            var box = (HostBox)Fx.Get(c, "Box")!; box.Content = thing; box.Label = "label";
            var moved = fx.Mig(c)!;
            var newBox = (HostBox)Fx.Get(moved, "Box")!;
            Check(!ReferenceEquals(newBox, box) && newBox.Label == "label" && newBox.Content!.GetType() == fx.NewType("Thing") && (int)Fx.Get(newBox.Content, "V")! == 3, "adapter did not migrate its child");
            Check(adapter.Paths.Single() == "root.Box", "adapter path: " + string.Join(",", adapter.Paths));
        });

        Add("Custom upgraders extend the pipeline", () =>
        {
            const string src = "public class Special { public int V = 1; } public class C { public Special S = new(); }";
            using var fx = Build(src, src);
            fx.Ctx.AddUpgrader(new SpecialUpgrader());
            var moved = fx.Mig(fx.Create("C"))!;
            Check((int)Fx.Get(Fx.Get(moved, "S")!, "V")! == 77, "custom upgrader not consulted before the default one");
        });

        Add("Failed commit restores the old continuations", async () =>
        {
            const string src = "public class W { public static TaskCompletionSource Gate = new(); public Task Pending; public int Result; public void Start() { Pending = Run(); } public async Task Run() { await Gate.Task; Result = Compute(); } int Compute() => 1; }";
            using var fx = Build(src, src.Replace("Compute() => 1", "Compute() => 2"));
            var w = fx.Create("W"); Fx.Call(w, "Start");
            var root = new Root(w) { FailNextWrite = true };
            using (var transaction = new ReloadTransaction())
            {
                transaction.Prepare(new[] { root }, fx.Ctx);
                foreach (var (field, value) in fx.Ctx.PrepareStatics(new[] { fx.OldType("W") })) transaction.Stage(new StaticField(field), value);
                foreach (var (target, value) in fx.Ctx.DeferredWrites) transaction.Stage(target, value);
                H.Throws<IOException>(() => transaction.Commit(), "failure injection");
            }
            Check(ReferenceEquals(root.Value, w), "root not restored");
            // Rolled back: the old state machine is still the continuation of the gate.
            ((TaskCompletionSource)Fx.GetStatic(fx.OldType("W"), "Gate")!).SetResult();
            await ((Task)Fx.Get(w, "Pending")!).WaitAsync(TimeSpan.FromSeconds(10));
            Check((int)Fx.Get(w, "Result")! == 1, "rollback did not restore the old continuation");
        });

        Add("Coordinator applies a reload with suspended async work", async () =>
        {
            const string src = "public class W { public static TaskCompletionSource Gate = new(); public Task Pending; public int Result; public static W Current; public void Start() { Current = this; Pending = Run(); } public async Task Run() { await Gate.Task; Result = Compute(); } int Compute() => 1; public void Risky() { Task.Run(() => { }); } }";
            var before = Compile("before", Prelude + src);
            Compile("after", Prelude + src.Replace("Compute() => 1", "Compute() => 2"), out var afterDirectory);
            var w = Activator.CreateInstance(before.Entry.GetType("W")!)!; Fx.Call(w, "Start");
            using var coordinator = new ReloadCoordinator(before, e => throw e, typeof(Native.NativeSignal).Assembly);
            var root = new Root(w); coordinator.AddRoot(root);
            var result = coordinator.Reload(afterDirectory);
            Check(result.Status == ReloadStatus.Applied, result.Diagnostic ?? "reload failed");
            Check(result.Migration != null && result.Migration.Warnings.Any(x => x.ToString().Contains("Task.Run")) && result.Migration.InstancesProcessed > 0, "migration report missing");
            var moved = root.Value!;
            var gate = (TaskCompletionSource)Fx.GetStatic(moved.GetType(), "Gate")!;
            gate.SetResult();
            await ((Task)Fx.Get(moved, "Pending")!).WaitAsync(TimeSpan.FromSeconds(10));
            Check((int)Fx.Get(moved, "Result")! == 2, "suspended async work did not resume in the new assembly");
            // A second reload while the first generation is still being released must not wedge the coordinator.
            GC.KeepAlive(w);
        });
    }

    private sealed class StaticField(System.Reflection.FieldInfo member) : IReloadRoot
    {
        public string Name => member.Name;
        public object? Read() => member.GetValue(null);
        public void Write(object? value) => member.SetValue(null, value);
    }

    private sealed class SpecialUpgrader : Hotload.InstanceUpgrader
    {
        public override bool ShouldProcessType(Type type) => type.Name == "Special";
        protected override bool OnTryCreateNewInstance(object oldInstance, out object? newInstance)
        {
            if (CachedUpgrader.TryGetCachedInstance(oldInstance, out newInstance)) return true;
            newInstance = Activator.CreateInstance(GetNewType(oldInstance.GetType())!);
            newInstance!.GetType().GetField("V")!.SetValue(newInstance, 77);
            AddCachedInstance(oldInstance, newInstance);
            return true;
        }
        protected override bool OnTryUpgradeInstance(object oldInstance, object newInstance, bool createdElsewhere) => false;
    }
}
