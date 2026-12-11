using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.CompilerServices;
using Iron.HotReload;

namespace Iron.HotReload.Delta.Tests;

internal sealed class FakeBackend : IMetadataUpdateBackend
{
    public bool IsSupported { get; set; } = true;
    public string Capabilities { get; set; } = "Baseline AddMethodToExistingType AddStaticFieldToExistingType AddInstanceFieldToExistingType NewTypeDefinition";
    public bool DebuggerAttached { get; set; }
    public Exception? Throw { get; set; }
    public int Calls;
    public void Apply(Assembly assembly, byte[] metadata, byte[] il, byte[] pdb)
    {
        Calls++;
        if (Throw != null) throw Throw;
        MetadataUpdater.ApplyUpdate(assembly, metadata, il, pdb);
    }
}

internal static class Suites
{
    private static readonly List<(string Name, double Apply, double Produce, double Inspect, double Handlers)> Timings = new();

    private static int Run(string title, IEnumerable<(string Name, Action Body)> tests)
    {
        var failed = 0;
        foreach (var (name, body) in tests)
        {
            try { body(); Console.WriteLine("  ok    " + name); }
            catch (Exception exception) { failed++; Console.WriteLine("  FAIL  " + name + "\n        " + exception.Message.Replace("\n", "\n        ") + "\n" + exception.StackTrace); }
        }
        Console.WriteLine($"{title}: {(failed == 0 ? "passed" : failed + " failed")}");
        return failed == 0 ? 0 : 1;
    }

    public static int Unsupported()
    {
        Console.WriteLine($"suite 'unsupported': MetadataUpdater.IsSupported={MetadataUpdater.IsSupported}");
        return Run("unsupported", new (string, Action)[]
        {
            ("the runtime without DOTNET_MODIFIABLE_ASSEMBLIES answers NeedsSwap and applies nothing", () =>
            {
                T.Check(!MetadataUpdater.IsSupported && !DeltaApplier.IsSupported, "this suite must run without DOTNET_MODIFIABLE_ASSEMBLIES");
                using var s = new Scenario(Sources.Counter);
                var delta = s.Edit("public static int Static() => 1;", "public static int Static() => 2;");
                var result = s.Applier.Apply(delta);
                T.Refused(result, DeltaRefusal.RuntimeUnsupported, "unsupported runtime");
                T.Check(result.AssemblyUnchanged, "nothing may have been applied");
                T.Equal(1, T.CallStatic(s.Type("T.Counter"), "Static"), "Static() is still the old body");
                T.Equal(0, s.Applier.AppliedCount(s.Factory.Mvid), "nothing counted as applied");
                T.Check(!s.Applier.IsTainted(s.Factory.Mvid), "an unsupported runtime is a refusal, not a failure");
            }),
        });
    }

    public static int Supported()
    {
        Console.WriteLine($"suite 'supported': MetadataUpdater.IsSupported={MetadataUpdater.IsSupported}");
        T.Check(MetadataUpdater.IsSupported, "DOTNET_MODIFIABLE_ASSEMBLIES=debug is not in effect");
        var result = Run("supported", new (string, Action)[]
        {
            ("static method body", StaticBody),
            ("instance method body keeps instances, fields and identity", InstanceBody),
            ("property accessors", Accessors),
            ("constructor body", ConstructorBody),
            ("lambda body", LambdaBody),
            ("a delta that adds anything is refused, as the compiler refuses to make one", AdditionsAreRefused),
            ("a generic body edit is applied when the runtime reports GenericUpdateMethod", GenericWithCapability),
            ("async method body, with a state machine in flight", AsyncBody),
            ("async method with optional parameters (the compiler re-emits their default values)", AsyncOptionalParameters),
            ("two methods in one delta", TwoMethods),
            ("MetadataUpdateHandlers run after the delta", Handlers),
            ("patched methods are remembered so generated fingerprints are not trusted", PatchedMethods),
            ("a delta that starts using a native class makes the native dependency list a lower bound", NativeDependenciesAfterDelta),
            ("a strict reload refuses a live lambda whose owner a delta patched", StrictReloadAfterDelta),
            ("generation caches follow deltas: a generic static reached by a patched body is found", CachesAfterDelta),
            ("a chain of 50 deltas", Chain),
            ("a chain mixing lambda, async, accessor and constructor edits", MixedChain),
            ("the generation stays collectible after deltas", Collectible),
            ("wrong MVID is refused", WrongMvid),
            ("out of order and replayed deltas are refused", OutOfOrder),
            ("rude edits need a swap and apply nothing", RudeEdits),
            ("the log is checked even when the compiler's classification says body-only", MislabelledDelta),
            ("garbage and empty deltas are refused before the runtime sees them", Garbage),
            ("optimized assemblies are not editable", NotEditable),
            ("setting, capability, debugger policy", Policies),
            ("a failed apply taints the module until a swap", Taint),
            ("busy and thread rules", Busy),
        });
        Console.WriteLine("timings (ms):");
        foreach (var group in Timings.GroupBy(t => t.Name))
            Console.WriteLine($"  {group.Key,-30} n={group.Count(),-3} ApplyUpdate {Median(group.Select(g => g.Apply)):F2} | inspect {Median(group.Select(g => g.Inspect)):F2} | handlers {Median(group.Select(g => g.Handlers)):F2} (max {group.Max(g => g.Handlers):F2}) | apply total {Median(group.Select(g => g.Apply + g.Inspect + g.Handlers)):F2} (max {group.Max(g => g.Apply + g.Inspect + g.Handlers):F2}) | produce (test compiler) {Median(group.Select(g => g.Produce)):F2}");
        return result;
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        return sorted[sorted.Length / 2];
    }

    private static void Record(string name, Scenario s, DeltaResult result)
        => Timings.Add((name, result.ApplyTime.TotalMilliseconds, s.Factory.LastProduceTime.TotalMilliseconds, result.InspectTime.TotalMilliseconds, result.HandlerTime.TotalMilliseconds));

    private static void StaticBody()
    {
        using var s = new Scenario(Sources.Counter);
        var type = s.Type("T.Counter");
        var before = type.GetMethod("Static")!; // a MethodInfo and a delegate taken before the edit
        var bound = (Func<int>)Delegate.CreateDelegate(typeof(Func<int>), before);
        T.Equal(1, bound(), "before");
        var delta = s.Edit("public static int Static() => 1;", "public static int Static() => 2;");
        var firstCall = Stopwatch.StartNew();
        var result = s.Applier.Apply(delta);
        T.Applied(result, "static body");
        Record("static method body", s, result);
        _ = bound();
        Console.WriteLine($"        (apply {result.ApplyTime.TotalMilliseconds:F2} ms, inspect {result.InspectTime.TotalMilliseconds:F2} ms, handlers {result.HandlerTime.TotalMilliseconds:F2} ms; apply + first call of the new body {firstCall.Elapsed.TotalMilliseconds:F2} ms)");
        T.Equal(2, before.Invoke(null, null), "MethodInfo taken before the edit");
        T.Equal(2, bound(), "delegate taken before the edit");
        T.Equal(2, T.CallStatic(type, "Static"), "fresh lookup");
        T.Check(result.Methods.Contains("T.Counter.Static"), "the result names the updated method: " + string.Join(",", result.Methods));
        T.Check(!result.AssemblyUnchanged, "the module did change");
        T.Equal(1, s.Applier.AppliedCount(s.Factory.Mvid), "applied count");
    }

    private static void InstanceBody()
    {
        using var s = new Scenario(Sources.Counter);
        var type = s.Type("T.Counter");
        var a = T.New(type);
        var b = T.New(type);
        T.Set(a, "Field", 42);
        T.Equal(84, T.Call(a, "Instance"), "before");
        var result = s.Apply("public int Instance() => Field * 2;", "public int Instance() => Field * 3;");
        T.Applied(result, "instance body");
        Record("instance method body", s, result);
        T.Equal(126, T.Call(a, "Instance"), "an existing instance runs the new body");
        T.Equal(30, T.Call(b, "Instance"), "another existing instance");
        T.Equal(42, T.Get(a, "Field"), "fields are intact");
        T.Equal("ctor-1", T.Get(a, "Marker"), "fields set by the constructor are intact");
        var all = (System.Collections.IList)type.GetField("All")!.GetValue(null)!;
        T.Check(ReferenceEquals(all[0], a) && ReferenceEquals(all[1], b), "instances in statics are the same objects");
        T.Equal(2, type.GetField("Created")!.GetValue(null), "statics are intact");
        T.Equal(10, T.Get(T.New(type), "Field"), "new instances behave");
    }

    private static void Accessors()
    {
        using var s = new Scenario(Sources.Counter);
        var type = s.Type("T.Counter");
        var a = T.New(type);
        var prop = type.GetProperty("Prop")!;
        T.Equal(11, prop.GetValue(a), "getter before");
        var result = s.Apply("get { return Field + 1; }", "get { return Field + 5; }");
        T.Applied(result, "property getter");
        Record("property accessor", s, result);
        T.Equal(15, prop.GetValue(a), "getter after");
        result = s.Apply("set { Field = value; }", "set { Field = value * 2; }");
        T.Applied(result, "property setter");
        prop.SetValue(a, 4);
        T.Equal(8, T.Get(a, "Field"), "setter after");
        T.Equal(15, type.GetProperty("Expression")!.GetValue(a) is int e ? e + 0 : -1, "expression property before (8 + 7)");
        result = s.Apply("public int Expression => Field + 7;", "public int Expression => Field + 70;");
        T.Applied(result, "expression-bodied property");
        T.Equal(78, type.GetProperty("Expression")!.GetValue(a), "expression property after");
    }

    private static void ConstructorBody()
    {
        using var s = new Scenario(Sources.Counter);
        var type = s.Type("T.Counter");
        var old = T.New(type);
        var result = s.Apply("Marker = \"ctor-1\";", "Marker = \"ctor-2\";");
        T.Applied(result, "constructor");
        Record("constructor body", s, result);
        T.Equal("ctor-1", T.Get(old, "Marker"), "an existing instance keeps what its constructor did");
        T.Equal("ctor-2", T.Get(T.New(type), "Marker"), "a new instance runs the new constructor");
    }

    private static void LambdaBody()
    {
        using var s = new Scenario(Sources.Counter);
        var type = s.Type("T.Counter");
        var a = T.New(type);
        var existing = (Func<int>)T.Call(a, "MakeLambda")!;
        T.Equal(10 + 10 + 100, existing(), "before");
        var result = s.Apply("local + Field + 100", "local + Field + 200");
        T.Applied(result, "lambda body");
        Record("lambda body", s, result);
        var created = (Func<int>)T.Call(a, "MakeLambda")!;
        T.Equal(10 + 10 + 200, created(), "a lambda created after the edit runs the new body");
        Console.WriteLine($"        (a lambda delegate created before the edit now returns {existing()}: {(existing() == 220 ? "new" : "old")} body)");
    }

    // CoreCLR aborts the process on some delta sequences that add rows (#278), so the compiler never makes such a delta and the applier refuses one
    // all the same: whatever the log adds, a lambda's method and closure included, is a swap. Each edit here is made by Roslyn directly (the compiler
    // makes no delta for it, which is asserted too) and the module must keep taking the deltas the compiler does make afterwards.
    private static void AdditionsAreRefused()
    {
        const string capturing = "public int Instance() { Func<int, int> f = x => x * Field; return f(3); }";
        const string closure = "public int Instance() { int k = 5; Func<int, int> f = x => x + k; return f(1); }";
        const string asyncLambda = "public async Task<int> AsyncWork(Task gate) { await gate; Func<int> f = () => 1; return f(); }";
        foreach (var (name, from, to) in new[]
        {
            ("a lambda that captures this (a method of Counter)", "public int Instance() => Field * 2;", capturing),
            ("a lambda that captures a local (a closure class with fields)", "public int Instance() => Field * 2;", closure),
            ("a lambda added to an async method", "public async Task<int> AsyncWork(Task gate) { await gate; return 1; }", asyncLambda),
            ("a new field", "public string Marker;", "public string Marker; public int Extra = 3;"),
            ("a new method", "public int Two() => 1;", "public int Two() => 1; public int Three(int x) => x;"),
            ("a new type", "public int Two() => 1;\n    }", "public int Two() => 1;\n    }\n    public class Added { public int X() => 1; }"),
        })
        {
            using var s = new Scenario(Sources.Counter);
            var type = s.Type("T.Counter");
            var a = T.New(type);
            T.Check(s.Factory.CompilerRefusal(s.Source.Replace(from, to)) is { Length: > 0 }, name + ": the compiler makes no delta for it");
            var delta = s.Raw(from, to);
            T.Refused(s.Applier.Check(delta), DeltaRefusal.RudeEdit, name + " (check)");
            var result = s.Applier.Apply(delta);
            T.Refused(result, DeltaRefusal.RudeEdit, name);
            // Whatever the producer declares (a compiler that calls it a body edit too), the log is what the applier goes by.
            var hidden = s.Applier.Apply(delta with { Edits = new[] { new DeltaEdit(DeltaEditKind.MethodBody, "T.Counter.Instance") } });
            T.Refused(hidden, DeltaRefusal.RudeEdit, name + " (declared as a body edit)");
            T.Check(hidden.Reason!.StartsWith("adds "), name + ": the reason says what is added: " + hidden.Reason);
            T.Check(result.AssemblyUnchanged && !s.Applier.IsTainted(s.Factory.Mvid), name + ": nothing applied, not a failure");
            T.Equal(20, T.Call(a, "Instance"), name + ": behavior unchanged");
            T.Applied(s.Apply("public static int Static() => 1;", "public static int Static() => 2;"), name + ": the module still takes a body delta");
            T.Equal(2, T.CallStatic(type, "Static"), name + ": and runs it");
            Console.WriteLine($"        {name}: {result.Reason}");
        }
    }

    private static void GenericWithCapability()
    {
        const string from = "public static T Identity<T>(T value) { return value; }";
        const string to = "public static T Identity<T>(T value) { return typeof(T) == typeof(int) ? (T)(object)42 : value; }";
        // A runtime that does not report GenericUpdateMethod: generic code is refused, whatever the compiler classified the edit as.
        using (var s = new Scenario(Sources.Counter, backend: new FakeBackend()))
        {
            var delta = s.Edit(from, to);
            T.Refused(s.Applier.Check(delta), DeltaRefusal.MissingCapability, "generic method body (check)");
            T.Refused(s.Applier.Apply(delta), DeltaRefusal.MissingCapability, "generic method body");
            // A producer that does not name the capability it needs is caught by the log.
            T.Refused(s.Applier.Apply(delta with { RequiredCapabilities = null, Edits = new[] { new DeltaEdit(DeltaEditKind.MethodBody, "T.Counter.Identity") } }), DeltaRefusal.Generic, "generic method hidden as a body edit");
            T.Equal(7, ((MethodInfo)s.Type("T.Counter").GetMethod("Identity")!).MakeGenericMethod(typeof(int)).Invoke(null, new object[] { 7 }), "nothing applied");
        }
        // This runtime reports it, so the body is patched in place, for instantiations that already ran too.
        T.Check(DeltaPolicy.HasCapability(DeltaApplier.RuntimeCapabilities, "GenericUpdateMethod"), "the runtime reports GenericUpdateMethod: " + DeltaApplier.RuntimeCapabilities);
        using (var s = new Scenario(Sources.Counter))
        {
            var identity = s.Type("T.Counter").GetMethod("Identity")!;
            T.Equal(7, identity.MakeGenericMethod(typeof(int)).Invoke(null, new object[] { 7 }), "before");
            T.Applied(s.Applier.Apply(s.Edit(from, to)), "a generic method body with GenericUpdateMethod");
            T.Equal(42, identity.MakeGenericMethod(typeof(int)).Invoke(null, new object[] { 7 }), "the instantiation that already ran uses the new body");
            T.Equal("a", identity.MakeGenericMethod(typeof(string)).Invoke(null, new object[] { "a" }), "another instantiation");
        }
    }

    private static void AsyncBody()
    {
        using var s = new Scenario(Sources.Counter);
        var type = s.Type("T.Counter");
        var a = T.New(type);
        var gate = new TaskCompletionSource();
        var inFlight = (Task<int>)T.Call(a, "AsyncWork", gate.Task)!;
        T.Check(!inFlight.IsCompleted, "the call is suspended at its await");
        var result = s.Apply("await gate; return 1;", "await gate; return 2;");
        T.Applied(result, "async body");
        Record("async method body", s, result);
        gate.SetResult();
        T.Check(inFlight.Wait(TimeSpan.FromSeconds(10)), "the state machine that was in flight finishes");
        var finished = inFlight.Result;
        T.Check(finished is 1 or 2, "the in-flight call returns a result of one of the two bodies, got " + finished);
        T.Equal(2, ((Task<int>)T.Call(a, "AsyncWork", Task.CompletedTask)!).Result, "the next call uses the new body");
        Console.WriteLine($"        (the call in flight during the edit finished with {finished}: {(finished == 2 ? "it resumed in the new body" : "it finished in the old body")})");
    }

    private static void PatchedMethods()
    {
        using var s = new Scenario(Sources.Counter);
        var type = s.Type("T.Counter");
        foreach (var method in new[] { "MakeLambda", "AsyncWork", "Instance" })
            T.Check(!DeltaPatches.IsPatched(type, method), method + " is not patched before any delta");
        T.Applied(s.Apply("local + Field + 100", "local + Field + 200"), "lambda body");
        T.Check(DeltaPatches.IsPatched(type, "MakeLambda"), "the method that declares the edited lambda is patched");
        T.Check(!DeltaPatches.IsPatched(type, "AsyncWork") && !DeltaPatches.IsPatched(type, "Instance"), "other methods are not");
        T.Applied(s.Apply("await gate; return 1;", "await gate; return 2;"), "async body");
        T.Check(DeltaPatches.IsPatched(type, "AsyncWork"), "the method that declares the edited state machine is patched");
        T.Check(!DeltaPatches.IsPatched(type, "Instance"), "an unedited method stays unpatched");
        T.Applied(s.Apply("public int Instance() => Field * 2;", "public int Instance() => Field * 3;"), "plain body");
        T.Check(DeltaPatches.IsPatched(type, "Instance"), "a plain method is patched by its own name");
    }

    // A delta cannot change the assembly metadata NativeDependenciesGenerator wrote: after a body starts using another native class the recorded list
    // is only a lower bound, and a consumer that reads the loaded assembly has to be told so.
    private static void NativeDependenciesAfterDelta()
    {
        using var s = new Scenario(Sources.NativeUse);
        var before = GeneratedMetadata.ReadNativeDependencies(s.Assembly);
        T.Check(before.IsComplete && !before.IsLowerBound && before.Classes.SetEquals(new[] { "Node" }), "before a delta the manifest is complete: " + string.Join(",", before.Classes));
        T.Check(!GeneratedMetadata.IsPossiblyStale(s.Assembly), "no delta, no stale metadata");
        T.Applied(s.Apply("return \"Node\";", "return \"Sprite2D\";"), "body that now uses another native class");
        var after = GeneratedMetadata.ReadNativeDependencies(s.Assembly);
        T.Check(after.IsLowerBound && !after.IsComplete, "after a delta the manifest is a lower bound");
        T.Check(after.Classes.SetEquals(new[] { "Node" }), "the recorded classes are still those of the full build: " + string.Join(",", after.Classes));
        T.Check(GeneratedMetadata.IsPossiblyStale(s.Assembly) && GeneratedMetadata.AnyPossiblyStale, "the assembly and the process are marked");
        var report = new ReloadReport(new ReloadResult(ReloadStatus.Applied, "g", null, TimeSpan.Zero), ReloadReport.KindDelta, null, new ReloadStages(), TimeSpan.Zero, Array.Empty<ReloadDiagnostic>(), "t")
        { GeneratedMetadataStale = GeneratedMetadata.AnyPossiblyStale };
        T.Check(ReloadStatusMessage.Decode(ReloadStatusMessage.Encode(report))!.GeneratedMetadataStale, "the editor is told through the status message");
    }

    // The same strict reload of a live lambda is applied when no delta ran (control) and refused after a real delta replaced the body of the
    // method that declares it: the generated fingerprint then describes code that is no longer running.
    private static void StrictReloadAfterDelta()
    {
        foreach (var patched in new[] { false, true })
        {
            using var s = new Scenario(Sources.StrictCounter);
            var after = s.Factory.Publish(s.Work);
            var instance = T.New(s.Type("T.Counter"));
            var lambda = (Func<int>)T.Call(instance, "MakeLambda")!;
            if (patched) T.Applied(s.Apply("local + Field + 100", "local + Field + 200"), "lambda body");
            var root = new LambdaRoot(lambda);
            var coordinator = new ReloadCoordinator(s.Generation!, exception => throw exception) { Options = MigrationOptions.StrictOptions };
            coordinator.AddRoot(root);
            var result = coordinator.Reload(after);
            if (patched)
            {
                T.Check(result.Status == ReloadStatus.Rejected, $"strict reload kept a lambda whose owner a delta patched ({result.Status}: {result.Diagnostic})");
                T.Check(ReferenceEquals(root.Value, lambda), "a rejected reload keeps the outgoing lambda");
            }
            else
            {
                T.Check(result.Status == ReloadStatus.Applied, $"control: strict reload of an unpatched lambda failed ({result.Status}: {result.Diagnostic})");
                T.Check(!ReferenceEquals(root.Value, lambda), "control: the lambda was migrated");
            }
            root.Value = null;
            coordinator.Dispose();
        }
    }

    // The cached generic-static scan and static roots of a generation must not outlive a delta: the delta can make a method reach the
    // static state of a closed generic type, and it can add a static field.
    private static void CachesAfterDelta()
    {
        using var s = new Scenario(Sources.GenericStatic);
        var generation = s.Generation!;
        T.Equal(0, generation.ReferencedGenericStatics().Count(), "before a delta no method reaches generic statics");
        var roots = generation.StaticRootTypes();
        T.Check(ReferenceEquals(roots, generation.StaticRootTypes()), "before a delta the static roots are cached");
        T.Applied(s.Apply("public static int M() => 0;", "public static int M() => G<int>.N;"), "body reading a generic static");
        var found = generation.ReferencedGenericStatics().Select(t => t.ToString()).ToArray();
        T.Check(found.Length == 1 && found[0] == "T.G`1[System.Int32]", "the delta-patched body is scanned: [" + string.Join(", ", found) + "]");
        T.Check(!ReferenceEquals(roots, generation.StaticRootTypes()), "the static roots are worked out again after a delta");
        T.Check(ReferenceEquals(generation.StaticRootTypes(), generation.StaticRootTypes()), "and cached again");
        T.Check(ReferenceEquals(generation.ReferencedGenericStatics(), generation.ReferencedGenericStatics()), "the scan is cached again until the next delta");
    }

    private sealed class LambdaRoot(Func<int> value) : IReloadRoot
    {
        public Func<int>? Value = value;
        public string Name => "lambda root";
        public object? Read() => Value;
        public void Write(object? value) => Value = (Func<int>?)value;
    }

    private static void AsyncOptionalParameters()
    {
        using var s = new Scenario(Sources.Counter);
        var type = s.Type("T.Counter");
        var a = T.New(type);
        var result = s.Apply("await gate; return extra;", "await gate; return extra + 1;");
        T.Applied(result, "async body with default parameter values");
        Record("async method with optional parameters", s, result);
        T.Equal(6, ((Task<int>)T.Call(a, "AsyncOptional", Task.CompletedTask, 5, "t")!).Result, "the next call uses the new body and the default value");
    }

    private static void TwoMethods()
    {
        using var s = new Scenario(Sources.Counter);
        var type = s.Type("T.Counter");
        var edited = Sources.Counter.Replace("Static() => 1", "Static() => 5").Replace("Two() => 1", "Two() => 6");
        var delta = s.Factory.Edit(edited);
        s.Source = edited;
        var result = s.Applier.Apply(delta);
        T.Applied(result, "two methods");
        T.Equal(2, result.Methods.Count, "both methods are listed");
        T.Equal(5, T.CallStatic(type, "Static"), "first");
        T.Equal(6, T.Call(T.New(type), "Two"), "second");
    }

    private static void Handlers()
    {
        using var s = new Scenario(Sources.Counter);
        TestHandler.Calls.Clear();
        TestHandler.LastTypes = Array.Empty<string>();
        var result = s.Apply("public static int Static() => 1;", "public static int Static() => 3;");
        T.Applied(result, "handlers");
        T.Equal("ClearCache,UpdateApplication", string.Join(",", TestHandler.Calls), "handler order");
        T.Check(TestHandler.LastTypes.Contains("T.Counter"), "the handlers are told which types changed: " + string.Join(",", TestHandler.LastTypes));
        T.Equal(0, result.Warnings.Count, "no handler warnings");
    }

    private static void Chain()
    {
        using var s = new Scenario(Sources.Counter);
        var type = s.Type("T.Counter");
        var current = 1;
        for (var i = 2; i <= 51; i++)
        {
            var result = s.Apply($"public static int Static() => {current};", $"public static int Static() => {i};");
            T.Applied(result, "delta " + (i - 1));
            Record("chain of 50 (static body)", s, result);
            current = i;
            T.Equal(i, T.CallStatic(type, "Static"), "value after delta " + (i - 1));
        }
        T.Equal(50, s.Applier.AppliedCount(s.Factory.Mvid), "50 deltas applied");
        // A different method in the same chain, so the baseline advanced for more than one member.
        T.Applied(s.Apply("public int Instance() => Field * 2;", "public int Instance() => Field * 4;"), "a different method after the chain");
        T.Equal(40, T.Call(T.New(type), "Instance"), "instance after the chain");
    }

    private static void MixedChain()
    {
        using var s = new Scenario(Sources.Counter);
        var type = s.Type("T.Counter");
        var a = T.New(type);
        int lambda = 100, asyncValue = 1, getter = 1, marker = 1;
        for (var round = 1; round <= 6; round++)
        {
            T.Applied(s.Apply($"local + Field + {lambda}", $"local + Field + {lambda + 1}"), $"lambda round {round}"); lambda++;
            T.Applied(s.Apply($"await gate; return {asyncValue};", $"await gate; return {asyncValue + 1};"), $"async round {round}"); asyncValue++;
            T.Applied(s.Apply($"get {{ return Field + {getter}; }}", $"get {{ return Field + {getter + 1}; }}"), $"getter round {round}"); getter++;
            T.Applied(s.Apply($"Marker = \"ctor-{marker}\";", $"Marker = \"ctor-{marker + 1}\";"), $"constructor round {round}"); marker++;
            T.Equal(10 + 10 + lambda, ((Func<int>)T.Call(a, "MakeLambda")!)(), $"lambda value round {round}");
            T.Equal(asyncValue, ((Task<int>)T.Call(a, "AsyncWork", Task.CompletedTask)!).Result, $"async value round {round}");
            T.Equal(10 + getter, type.GetProperty("Prop")!.GetValue(a), $"getter value round {round}");
            T.Equal("ctor-" + marker, T.Get(T.New(type), "Marker"), $"constructor value round {round}");
        }
        T.Equal(24, s.Applier.AppliedCount(s.Factory.Mvid), "24 deltas applied");
    }

    private static void Collectible()
    {
        var lifetime = CollectibleCore();
        for (var attempt = 0; attempt < 20 && lifetime.IsAlive; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        T.Check(!lifetime.IsAlive, "the load context is still alive after the generation was disposed: deltas pin it");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CollectibleCore()
    {
        var s = new Scenario(Sources.Counter);
        var type = s.Type("T.Counter");
        var instance = T.New(type);
        for (var i = 1; i <= 5; i++)
            T.Applied(s.Apply($"public static int Static() => {i};", $"public static int Static() => {i + 1};"), "delta " + i);
        T.Equal(6, T.CallStatic(type, "Static"), "applied");
        _ = T.Call(instance, "Instance");
        var lifetime = s.Unload();
        s.Dispose();
        return lifetime;
    }

    private static void WrongMvid()
    {
        using var s = new Scenario(Sources.Counter);
        using var other = new Scenario(Sources.Counter); // the same source, another build, another MVID
        T.Check(s.Factory.Mvid != other.Factory.Mvid, "two builds have different MVIDs");
        var foreign = other.Edit("public static int Static() => 1;", "public static int Static() => 9;");
        T.Refused(s.Applier.Apply(foreign), DeltaRefusal.ModuleMismatch, "delta of another build");
        var forged = s.Edit("public static int Static() => 1;", "public static int Static() => 4;", advance: false) with { ModuleVersionId = Guid.NewGuid() };
        T.Refused(s.Applier.Apply(forged), DeltaRefusal.ModuleMismatch, "delta with a forged MVID");
        T.Equal(1, T.CallStatic(s.Type("T.Counter"), "Static"), "nothing was applied");
        T.Equal(0, s.Applier.AppliedCount(s.Factory.Mvid), "nothing counted");
    }

    private static void OutOfOrder()
    {
        using var s = new Scenario(Sources.Counter);
        var first = s.Edit("public static int Static() => 1;", "public static int Static() => 2;");
        var second = s.Edit("public static int Static() => 2;", "public static int Static() => 3;");
        T.Refused(s.Applier.Apply(second), DeltaRefusal.OutOfSequence, "second before first");
        T.Equal(1, T.CallStatic(s.Type("T.Counter"), "Static"), "nothing applied by the refused delta");
        T.Applied(s.Applier.Apply(first), "first");
        T.Applied(s.Applier.Apply(second), "second after first");
        T.Refused(s.Applier.Apply(first), DeltaRefusal.OutOfSequence, "replayed first");
        T.Equal(3, T.CallStatic(s.Type("T.Counter"), "Static"), "final value");
    }

    private static void RudeEdits()
    {
        void Rude(string name, string from, string to, DeltaRefusal refusal)
        {
            using var s = new Scenario(Sources.Counter);
            var type = s.Type("T.Counter");
            var instance = T.New(type);
            var delta = s.Raw(from, to);
            // Check never applies anything and must agree with Apply.
            var check = s.Applier.Check(delta);
            T.Refused(check, refusal, name + " (check)");
            var result = s.Applier.Apply(delta);
            T.Refused(result, refusal, name);
            T.Check(result.AssemblyUnchanged, name + ": nothing may have been applied");
            T.Equal(1, T.CallStatic(type, "Static"), name + ": behavior unchanged");
            T.Equal(0, s.Applier.AppliedCount(s.Factory.Mvid), name + ": not counted as applied");
            T.Check(!s.Applier.IsTainted(s.Factory.Mvid), name + ": a refusal is not a failure");
            T.Equal(10, T.Get(instance, "Field"), name + ": instance untouched");
            Console.WriteLine($"        {name}: {result.Reason}");
        }
        Rude("new method (what a signature change adds)", "public int Two() => 1;", "public int Two() => 1; public int Three(int x) => x;", DeltaRefusal.RudeEdit);
        Rude("attribute on a field (exports and signals are attributes)", "public int Field = 10;", "[Obsolete] public int Field = 10;", DeltaRefusal.ScriptVisible);
    }

    private static void MislabelledDelta()
    {
        void Lie(string name, string from, string to, DeltaRefusal refusal)
        {
            using var s = new Scenario(Sources.Counter);
            var delta = s.Raw(from, to) with { Edits = new[] { new DeltaEdit(DeltaEditKind.MethodBody, "T.Counter.Static") } };
            var result = s.Applier.Apply(delta);
            T.Refused(result, refusal, name);
            T.Equal(1, T.CallStatic(s.Type("T.Counter"), "Static"), name + ": nothing applied");
            Console.WriteLine($"        {name}: {result.Reason}");
        }
        Lie("field hidden as a body edit", "public string Marker;", "public string Marker; public int Extra = 3;", DeltaRefusal.RudeEdit);
        Lie("method hidden as a body edit", "public int Two() => 1;", "public int Two() => 1; public int Three(int x) => x;", DeltaRefusal.RudeEdit);
        Lie("attribute hidden as a body edit", "public int Field = 10;", "[Obsolete] public int Field = 10;", DeltaRefusal.ScriptVisible);
    }

    private static void Garbage()
    {
        var backend = new FakeBackend();
        using var guarded = new Scenario(Sources.Counter, backend: backend);
        var real = guarded.Edit("public static int Static() => 1;", "public static int Static() => 2;", advance: false);
        foreach (var (name, delta) in new[]
        {
            ("random metadata", real with { Metadata = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 } }),
            ("empty metadata", real with { Metadata = Array.Empty<byte>() }),
            ("truncated metadata", real with { Metadata = real.Metadata[..(real.Metadata.Length / 2)] }),
        })
        {
            var result = guarded.Applier.Apply(delta);
            T.Check(result.Status == DeltaStatus.NeedsSwap && result.Refusal == DeltaRefusal.MalformedDelta, $"{name}: expected MalformedDelta, got {result.Status}/{result.Refusal} {result.Reason}");
            T.Check(result.AssemblyUnchanged, name + ": nothing applied");
        }
        T.Equal(0, backend.Calls, "the runtime was never asked to apply a delta that does not parse");
        T.Equal(1, T.CallStatic(guarded.Type("T.Counter"), "Static"), "unchanged");
        T.Applied(guarded.Applier.Apply(real), "the real delta still applies afterwards (a refusal does not taint)");
    }

    private static void NotEditable()
    {
        using var s = new Scenario(Sources.Counter, optimize: true);
        var delta = s.Edit("public static int Static() => 1;", "public static int Static() => 2;");
        var result = s.Applier.Apply(delta);
        T.Refused(result, DeltaRefusal.NotEditable, "optimized module");
        T.Equal(1, T.CallStatic(s.Type("T.Counter"), "Static"), "unchanged");
    }

    private static void Policies()
    {
        var edit = ("public static int Static() => 1;", "public static int Static() => 2;");
        using (var s = new Scenario(Sources.Counter, options: new DeltaPolicyOptions { Enabled = false }))
            T.Refused(s.Applier.Apply(s.Edit(edit.Item1, edit.Item2)), DeltaRefusal.Disabled, "disabled");
        using (var s = new Scenario(Sources.Counter, backend: new FakeBackend { IsSupported = false }))
            T.Refused(s.Applier.Apply(s.Edit(edit.Item1, edit.Item2)), DeltaRefusal.RuntimeUnsupported, "unsupported");
        using (var s = new Scenario(Sources.Counter, backend: new FakeBackend { Capabilities = "" }))
            T.Refused(s.Applier.Apply(s.Edit(edit.Item1, edit.Item2)), DeltaRefusal.MissingCapability, "no capabilities");
        using (var s = new Scenario(Sources.Counter, backend: new FakeBackend { Capabilities = "Baseline" }))
        {
            var lambda = s.Edit("public int Instance() => Field * 2;", "public int Instance() => Field * 3;") with { RequiredCapabilities = new[] { "AddMethodToExistingType" } };
            T.Refused(s.Applier.Apply(lambda), DeltaRefusal.MissingCapability, "a delta that needs a capability the runtime does not report");
            T.Equal(20, T.Call(T.New(s.Type("T.Counter")), "Instance"), "nothing applied");
        }
        var attached = new FakeBackend { DebuggerAttached = true };
        using (var s = new Scenario(Sources.Counter, backend: attached))
        {
            var delta = s.Edit(edit.Item1, edit.Item2);
            var first = s.Applier.Apply(delta);
            T.Refused(first, DeltaRefusal.DebuggerAttached, "debugger attached");
            T.Check(first.Reason!.Contains("IRON_CSHARP_HOT_RELOAD_DELTA_DEBUGGER=allow"), "the first refusal explains how to apply deltas anyway: " + first.Reason);
            var second = s.Applier.Apply(delta);
            T.Refused(second, DeltaRefusal.DebuggerAttached, "debugger attached again");
            T.Equal("a debugger is attached", second.Reason, "the explanation is given once");
            T.Equal(0, attached.Calls, "the runtime was not asked");
            T.Equal(1, T.CallStatic(s.Type("T.Counter"), "Static"), "unchanged");
        }
        using (var s = new Scenario(Sources.Counter, backend: attached, options: new DeltaPolicyOptions { Debugger = DebuggerPolicy.Allow }))
        {
            T.Applied(s.Applier.Apply(s.Edit(edit.Item1, edit.Item2)), "debugger attached but allowed");
            T.Equal(2, T.CallStatic(s.Type("T.Counter"), "Static"), "applied");
        }
        var env = Environment.GetEnvironmentVariable("IRON_CSHARP_HOT_RELOAD_DELTA");
        Environment.SetEnvironmentVariable("IRON_CSHARP_HOT_RELOAD_DELTA", "0");
        try { T.Check(!DeltaPolicyOptions.FromEnvironment().Enabled, "IRON_CSHARP_HOT_RELOAD_DELTA=0 disables"); }
        finally { Environment.SetEnvironmentVariable("IRON_CSHARP_HOT_RELOAD_DELTA", env); }
    }

    private static void Taint()
    {
        var backend = new FakeBackend { Throw = new InvalidOperationException("injected runtime failure") };
        using var s = new Scenario(Sources.Counter, backend: backend);
        var failing = s.Edit("public static int Static() => 1;", "public static int Static() => 2;");
        var result = s.Applier.Apply(failing);
        T.Refused(result, DeltaRefusal.ApplyFailed, "failed apply");
        T.Check(!result.AssemblyUnchanged, "after a failed apply the module is not known to be unchanged");
        T.Check(s.Applier.IsTainted(s.Factory.Mvid), "the module is tainted");
        backend.Throw = null;
        var next = s.Edit("public static int Static() => 2;", "public static int Static() => 3;");
        T.Refused(s.Applier.Apply(next), DeltaRefusal.Tainted, "a later, valid delta");
        T.Equal(1, backend.Calls, "the runtime is not asked again for a tainted module");
        // A swap replaces the module: a fresh generation with another MVID is clean.
        using var fresh = new Scenario(Sources.Counter);
        T.Applied(fresh.Apply("public static int Static() => 1;", "public static int Static() => 2;"), "a new generation");
    }

    private static void Busy()
    {
        using var s = new Scenario(Sources.Counter);
        var delta = s.Edit("public static int Static() => 1;", "public static int Static() => 2;");
        HotReload.SetStatus(ReloadStatus.Reloading);
        try { T.Check(s.Applier.Apply(delta).Status == DeltaStatus.Busy, "busy during a swap"); }
        finally { HotReload.SetStatus(ReloadStatus.Idle); }
        T.Check(ReloadSerialization.TryBegin("swap", out var lease), "begin");
        try { T.Check(s.Applier.Apply(delta).Status == DeltaStatus.Busy, "busy while another reload holds the gate"); }
        finally { lease.Dispose(); }
        T.Equal(1, T.CallStatic(s.Type("T.Counter"), "Static"), "nothing applied while busy");
        Exception? thrown = null;
        var thread = new Thread(() => { try { s.Applier.Apply(delta); } catch (Exception e) { thrown = e; } });
        thread.Start();
        thread.Join();
        T.Check(thrown is InvalidOperationException, "another thread may not apply");
        T.Applied(s.Applier.Apply(delta), "applies once the gate is free");
    }
}
