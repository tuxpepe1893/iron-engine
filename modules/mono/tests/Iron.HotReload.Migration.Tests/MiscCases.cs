using System.Collections;
using Native;
using Iron.HotReload;
using static H;

internal static partial class Cases
{
    private static void Misc()
    {
        Add("Generic static discovery reads the assembly image and agrees with a reflection walk", () =>
        {
            // The statics of closed generic types are found in IL (ldsfld, ldtoken, newobj of a nested generic), so the walk must
            // resolve every operand that can name one and nothing else.
            const string src = @"
public class Holder<T> { public static T Value; public static int Count; public class Inner { public static int Count; } }
public class OnlyConst<T> { public const int Zero = 0; }
public class Plain { public static int Counter; public static List<string> Names = new(); }
public class Users
{
    public int A() => Holder<int>.Count;
    public object B() => typeof(Holder<string>);
    public int C() { Holder<Plain>.Value = new Plain(); return Plain.Counter + Holder<int>.Inner.Count; }
    public object D() => new Holder<double[]>.Inner();
    public int E() => OnlyConst<int>.Zero + Dictionary<int, int>.Equals(1, 2).GetHashCode() + new List<Holder<long>>().Count;
    public Action F() => () => Holder<byte>.Value = 1;
}
";
            using var fx = Build(src, src);
            var found = fx.New.ReferencedGenericStatics().Select(t => t.ToString()).Order().ToArray();
            var expected = ReflectionGenericStatics(fx.New).Select(t => t.ToString()).Order().ToArray();
            Check(expected.Length > 3, "the fixture should reach several closed generic types: " + string.Join(", ", expected));
            Check(found.SequenceEqual(expected), "found " + string.Join(", ", found) + " but a reflection walk finds " + string.Join(", ", expected));
            Check(found.Any(t => t.Contains("Holder`1[System.Int32]")) && found.Any(t => t.Contains("Inner")) && !found.Any(t => t.Contains("OnlyConst")),
                "unexpected set: " + string.Join(", ", found));
        });

        Add("An open generic static access is still rejected", () =>
        {
            const string src = "public class Holder<T> { public static T Value; public int Read() => Holder<T>.Value == null ? 0 : 1; public object Open() => typeof(Holder<>); }";
            using var fx = Build(src, src);
            Throws<ReloadRejectedException>(() => fx.New.ReferencedGenericStatics(), "open generic access", "open generic static access");
            Throws<ReloadRejectedException>(() => ReflectionGenericStatics(fx.New), "the reflection walk agrees", "open generic static access");
        });

        Add("Native entry points are found without walking the types", () =>
        {
            const string src = "public class Native { [System.Runtime.InteropServices.DllImport(\"libc\")] public static extern int getpid(); }";
            using var fx = Build(src, src);
            Throws<ReloadRejectedException>(() => fx.New.ValidateCooperativeExecution(), "native entry point", "Native.getpid");
            Throws<ReloadRejectedException>(() => fx.New.ValidateCooperativeExecution(), "and again, a rejection is never cached", "native entry points");
        });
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

        Add("IHotloadManaged works for adapter-owned objects", () =>
        {
            const string node = "public class Script : Native.HostNode, IHotloadManaged { public int Hidden = 5; public int Restored; public static int Fails; ";
            using var fx = Build(
                node + "public void Destroyed(Dictionary<string,object> s) { s[\"hidden\"] = Hidden; } } public class C { public Script S = new(); public Native.ManagedHostNode Keep; public Native.ManagedHostNode Again; }",
                node + "public void Created(Dictionary<string,object> s) { Restored = (int)s[\"hidden\"] * 2; } } public class C { public Script S = new(); public Native.ManagedHostNode Keep; public Native.ManagedHostNode Again; }",
                null, new HostNodeAdapter());
            var c = fx.Create("C"); var kept = new ManagedHostNode();
            Fx.Set(c, "Keep", kept); Fx.Set(c, "Again", kept);
            var moved = fx.Mig(c)!;
            var script = Fx.Get(moved, "S")!;
            Check((int)Fx.Get(script, "Restored")! == 0 && kept.Persists == 0, "callbacks ran before the reload committed");
            fx.Ctx.Complete();
            Check((int)Fx.Get(script, "Restored")! == 10, "Created did not get the state of Destroyed");
            Check(kept.Persists == 1, "Persisted must run once for a node that stays: " + kept.Persists);
        });

        Add("IHotloadManaged.Failed runs for adapter-owned objects of a removed type", () =>
        {
            using var fx = Build(
                "public class Script : Native.HostNode, IHotloadManaged { public static int Fails; public void Failed() { Fails++; } } public class C { public object S = new Script(); }",
                "public class C { public object S; }", null, new HostNodeAdapter());
            var moved = fx.Mig(fx.Create("C"))!;
            Check(Fx.Get(moved, "S") == null, "removed script survived");
            fx.Ctx.Complete();
            Check((int)Fx.GetStatic(fx.OldType("Script"), "Fails")! == 1, "Failed was not called once");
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

    // The straightforward reflection walk that Generation.ReferencedGenericStatics replaced, as the reference for it.
    private static HashSet<Type> ReflectionGenericStatics(Generation generation)
    {
        var assemblies = generation.Assemblies.ToHashSet();
        var codes = typeof(System.Reflection.Emit.OpCodes).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.FieldType == typeof(System.Reflection.Emit.OpCode)).Select(f => (System.Reflection.Emit.OpCode)f.GetValue(null)!)
            .ToDictionary(c => unchecked((ushort)c.Value));
        const System.Reflection.BindingFlags All = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance;
        var result = new HashSet<Type>();
        foreach (var assembly in assemblies)
            foreach (var owner in assembly.GetTypes())
                foreach (var method in owner.GetMethods(All | System.Reflection.BindingFlags.DeclaredOnly).Cast<System.Reflection.MethodBase>().Concat(owner.GetConstructors(All)))
                {
                    var il = method.GetMethodBody()?.GetILAsByteArray();
                    if (il == null) continue;
                    for (var offset = 0; offset < il.Length;)
                    {
                        ushort code = il[offset++];
                        if (code == 0xfe) code = (ushort)(0xfe00 | il[offset++]);
                        var operand = codes[code].OperandType;
                        if (operand is System.Reflection.Emit.OperandType.InlineField or System.Reflection.Emit.OperandType.InlineTok or System.Reflection.Emit.OperandType.InlineType)
                        {
                            var member = method.Module.ResolveMember(BitConverter.ToInt32(il, offset), owner.GetGenericArguments(), method.IsGenericMethod ? method.GetGenericArguments() : null);
                            Type? type = member is System.Reflection.FieldInfo { IsStatic: true } field ? field.DeclaringType : member as Type;
                            if (type != null && type.IsGenericType && assemblies.Contains(type.Assembly) &&
                                type.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).Any(f => !f.IsLiteral))
                            {
                                if (type.ContainsGenericParameters)
                                    throw new ReloadRejectedException($"{owner}.{method.Name}", "open generic static access requires development instrumentation");
                                result.Add(type);
                            }
                        }
                        offset += operand switch
                        {
                            System.Reflection.Emit.OperandType.InlineNone => 0,
                            System.Reflection.Emit.OperandType.ShortInlineBrTarget or System.Reflection.Emit.OperandType.ShortInlineI or System.Reflection.Emit.OperandType.ShortInlineVar => 1,
                            System.Reflection.Emit.OperandType.InlineVar => 2,
                            System.Reflection.Emit.OperandType.InlineI8 or System.Reflection.Emit.OperandType.InlineR => 8,
                            System.Reflection.Emit.OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, offset),
                            _ => 4,
                        };
                    }
                }
        return result;
    }
}
