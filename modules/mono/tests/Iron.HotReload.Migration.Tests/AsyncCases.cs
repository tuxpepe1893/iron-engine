using System.Reflection;
using System.Threading;
using Native;
using Iron.HotReload;
using static H;

internal static partial class Cases
{
    // Applies what the reload transaction would: the writes into persistent objects that were staged while migrating.
    private static void Commit(Fx fx)
    {
        foreach (var (root, value) in fx.Ctx.DeferredWrites) root.Write(value);
    }

    private static void Async()
    {
        const string worker = "public class W { public static TaskCompletionSource Gate = new(); public Task Pending; public int Result; public int Phase; public int Plain; public void Start() { Pending = Run(); } public async Task Run() { Phase = 1; await Gate.Task; Result = Compute(); Phase = 2; } int Compute() => 1; }";

        Add("Async method suspended on a TaskCompletionSource resumes in the new assembly", async () =>
        {
            using var fx = Build(worker, worker.Replace("int Compute() => 1;", "int Compute() => 2;"));
            var w = fx.Create("W"); Fx.Call(w, "Start");
            var oldTask = (Task)Fx.Get(w, "Pending")!;
            var moved = fx.Mig(w)!; fx.MigrateStatics("W"); Commit(fx);
            var pending = (Task)Fx.Get(moved, "Pending")!;
            Check(!ReferenceEquals(pending, oldTask) && pending.GetType() != oldTask.GetType(), "pending task was not replaced by a task of the new state machine");
            Check(!pending.IsCompleted && (int)Fx.Get(moved, "Phase")! == 1, "state lost while suspended");
            ((TaskCompletionSource)Fx.GetStatic(fx.NewType("W"), "Gate")!).SetResult();
            await pending.WaitAsync(TimeSpan.FromSeconds(10));
            Check((int)Fx.Get(moved, "Result")! == 2 && (int)Fx.Get(moved, "Phase")! == 2, "continuation did not run the new code on the new instance");
            Check((int)Fx.Get(w, "Result")! == 0 && (int)Fx.Get(w, "Phase")! == 1, "continuation touched the old instance");
        });

        Add("Async continuation through a synchronization context", async () =>
        {
            using var fx = Build(worker, worker.Replace("int Compute() => 1;", "int Compute() => 5;"));
            var context = new InlineContext(); var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                var w = fx.Create("W"); Fx.Call(w, "Start");
                var moved = fx.Mig(w)!; fx.MigrateStatics("W"); Commit(fx);
                // Completed from another thread, the runtime posts the continuation to the captured context.
                var gate = (TaskCompletionSource)Fx.GetStatic(fx.NewType("W"), "Gate")!;
                await Task.Run(() => gate.SetResult());
                await ((Task)Fx.Get(moved, "Pending")!).WaitAsync(TimeSpan.FromSeconds(10));
                Check((int)Fx.Get(moved, "Result")! == 5, "continuation posted through the captured context ran old code");
                Check(context.Posts >= 1, "continuation did not use the captured synchronization context");
            }
            finally { SynchronizationContext.SetSynchronizationContext(previous); }
        });

        Add("Async method awaiting a host signal awaiter (ToSignal style)", async () =>
        {
            const string src = "public class W { public Native.NativeSignal Signal = new(); public int Result; public int Count; public async void Go() { Count++; await Signal; Result = Compute(); } int Compute() => 1; }";
            using var fx = Build(src, src.Replace("Compute() => 1", "Compute() => 7"), null, new NativeSignalAdapter());
            var w = fx.Create("W"); Fx.Call(w, "Go");
            var signal = (NativeSignal)Fx.Get(w, "Signal")!;
            Check(signal.HasContinuation, "setup: the async method should be suspended on the signal");
            var moved = fx.Mig(w)!; Commit(fx);
            Check(ReferenceEquals(Fx.Get(moved, "Signal"), signal), "host awaiter must be shared, not copied");
            signal.Fire();
            Check((int)Fx.Get(moved, "Result")! == 7 && (int)Fx.Get(moved, "Count")! == 1, "continuation did not resume in the new state machine");
            Check((int)Fx.Get(w, "Result")! == 0, "continuation ran against the old instance");
            await Task.CompletedTask;
        });

        Add("Async method awaiting Task.Delay (timer-held continuation)", async () =>
        {
            const string src = "public class W { public Task Pending; public int Result; public void Start() { Pending = Run(); } public async Task Run() { await Task.Delay(300); Result = Compute(); } int Compute() => 1; }";
            using var fx = Build(src, src.Replace("Compute() => 1", "Compute() => 9"));
            var w = fx.Create("W"); Fx.Call(w, "Start");
            var moved = fx.Mig(w)!; Commit(fx);
            await ((Task)Fx.Get(moved, "Pending")!).WaitAsync(TimeSpan.FromSeconds(10));
            Check((int)Fx.Get(moved, "Result")! == 9 && (int)Fx.Get(w, "Result")! == 0, "Task.Delay continuation ran in the old assembly");
        });

        Add("Nested async methods and results", async () =>
        {
            const string src = "public class W { public static TaskCompletionSource<int> Gate = new(); public Task<int> Pending; public int Seen; public void Start() { Pending = Outer(); } async Task<int> Inner() { var v = await Gate.Task; return v * Factor(); } public async Task<int> Outer() { var a = await Inner(); Seen = a; return a + 1; } int Factor() => 2; }";
            using var fx = Build(src, src.Replace("Factor() => 2", "Factor() => 3"));
            var w = fx.Create("W"); Fx.Call(w, "Start");
            var moved = fx.Mig(w)!; fx.MigrateStatics("W"); Commit(fx);
            var gate = Fx.GetStatic(fx.NewType("W"), "Gate")!;
            gate.GetType().GetMethod("SetResult")!.Invoke(gate, new object[] { 10 });
            var result = await ((Task<int>)Fx.Get(moved, "Pending")!).WaitAsync(TimeSpan.FromSeconds(10));
            Check(result == 31 && (int)Fx.Get(moved, "Seen")! == 30, $"nested async chain returned {result}, Seen {Fx.Get(moved, "Seen")}");
        });

        Add("Suspended async method that changed its locals cannot resume", () =>
        {
            const string src = "public class W { public static TaskCompletionSource Gate = new(); public Task Pending; public void Start() { Pending = Run(); } public async Task Run() { int a = 1; await Gate.Task; a++; } }";
            using var fx = Build(src, src.Replace("int a = 1;", "int a = 1; int b = a + 1; await Task.Yield(); b++;").Replace("a++; }", "a += b; }"));
            var w = fx.Create("W"); Fx.Call(w, "Start");
            Throws<ReloadRejectedException>(() => fx.Mig(w), "a suspended method with a different layout was accepted", "changed its locals or awaits");
            Fx.SetStatic(fx.OldType("W"), "Gate", null);
        });

        Add("Async methods that are not suspended are plain code", () =>
        {
            const string src = "public class W { public int V; public async Task Run() { await Task.CompletedTask; V = Compute(); } int Compute() => 1; }";
            using var fx = Build(src, src.Replace("Compute() => 1", "Compute() => 3").Replace("await Task.CompletedTask;", "await Task.CompletedTask; await Task.Yield();"));
            var w = fx.Create("W");
            var moved = fx.Mig(w)!;
            ((Task)Fx.Call(moved, "Run")!).Wait(TimeSpan.FromSeconds(10));
            Check((int)Fx.Get(moved, "V")! == 3, "new async method body not used");
        });

        Add("Reload of an assembly with async void, ToSignal-style awaiters, lambdas and threads is not rejected", () =>
        {
            // async void, async Task, ToSignal-style awaiters, lambdas, Thread and Task.Run references: all of it used to be refused.
            const string src = "public class Level { public int Score; public async void _Ready() { await Task.Delay(1); Score++; } public async Task Spawn() { await Task.Yield(); } public void Fire() { Task.Run(() => Score++); var t = new Thread(() => { }); } public Func<int> Cb() => () => Score; }";
            using var fx = Build(src, src.Replace("Score++; }", "Score += 2; }"));
            var warnings = fx.New.ValidateCooperativeExecution();
            Check(warnings.Any(x => x.Contains("Task.Run")) && warnings.Any(x => x.Contains("Thread")), "risky constructs should be reported");
            Throws<ReloadRejectedException>(() => fx.New.ValidateCooperativeExecution(MigrationOptions.StrictOptions), "strict mode must keep rejecting async methods that bypass ReloadTask", "ReloadTask");
            // The answer is worked out once per generation; a rejection is not remembered as a pass.
            Check(ReferenceEquals(warnings, fx.New.ValidateCooperativeExecution()), "the lenient validation of a generation is cached");
            Throws<ReloadRejectedException>(() => fx.New.ValidateCooperativeExecution(MigrationOptions.StrictOptions), "strict mode must reject again", "ReloadTask");
            var level = fx.Create("Level"); Fx.Set(level, "Score", 4);
            var moved = fx.Mig(level)!;
            Check((int)Fx.Get(moved, "Score")! == 4, "state lost");
        });
    }
}
