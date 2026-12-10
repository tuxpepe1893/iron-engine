using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Iron.HotReload;

// The fixtures live next to this project, so find them from the test assembly instead of the current directory.
var root = Path.GetFullPath(args.Length > 0 ? args[0] : FindProjectDirectory());

static string FindProjectDirectory()
{
    for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        if (File.Exists(Path.Combine(directory.FullName, "Fixture", "Fixture.csproj")))
            return directory.FullName;
    throw new DirectoryNotFoundException("Fixture/Fixture.csproj was not found above " + AppContext.BaseDirectory);
}

var temporary = Path.Combine(root, "bin", "runs", "iron-hotreload-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temporary);
try
{
    var artifacts = new Dictionary<string, string>();
    foreach (var version in new[] { "BEFORE", "AFTER", "BROKEN", "INITIALIZER" })
    {
        var output = Path.Combine(temporary, version);
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "build", Path.Combine(root, "Fixture/Fixture.csproj"), "--nologo", "-o", output, "-p:FixtureVersion=" + version })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new Exception(await stdout + await stderr);
        artifacts[version] = GenerationArtifact.Publish(output, Path.Combine(temporary, "generations"), "Fixture.dll");
    }
    Tests.InlineContinuation();
    Tests.Containers();
    Tests.Graph(artifacts["BEFORE"], artifacts["AFTER"]);
    Tests.Rejection(artifacts["BEFORE"], artifacts["BROKEN"]);
    Tests.ModuleInitializer(artifacts["BEFORE"], artifacts["INITIALIZER"]);
    Tests.Rollback(artifacts["BEFORE"], artifacts["AFTER"]);
    Tests.GenerationCaches(artifacts["BEFORE"]);
    Tests.Coordinator(artifacts["BEFORE"], artifacts["AFTER"]);
    Tests.Worker(artifacts["BEFORE"], artifacts["AFTER"]);
    Tests.GameHooks(artifacts["BEFORE"], artifacts["AFTER"]);
    Tests.CommittedFailure(artifacts["BEFORE"], artifacts["AFTER"]);
    Tests.PatchedCooperativeAsync(artifacts["BEFORE"], artifacts["AFTER"]);
    await Tests.CooperativeAsync(artifacts["BEFORE"], artifacts["AFTER"]);
    Tests.SafePoint();
    Tests.Unsupported(artifacts["BEFORE"], artifacts["AFTER"]);
    await Tests.Watcher(temporary);
    Tests.Tampering(artifacts["BROKEN"]);
    for (var i = 0; i < 100; i++)
    {
        var weak = Tests.Lifetime(artifacts["BEFORE"], artifacts["AFTER"]);
        for (var attempt = 0; attempt < 10 && weak.Any(w => w.IsAlive); attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        Tests.Check(weak.All(w => !w.IsAlive), $"generation leaked on iteration {i}");
    }
    Console.WriteLine("IRON_HOT_RELOAD_PASS: graph, generated defaults, coordinator, safe points, watcher, rollback, rejection, artifacts, 100 unload cycles");
}
finally { Directory.Delete(temporary, recursive: true); }

internal static class Tests
{
    public static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private sealed class NativeSignal : System.Runtime.CompilerServices.INotifyCompletion
    {
        private Action? continuation;
        public NativeSignal GetAwaiter() => this;
        public bool IsCompleted => false;
        public void GetResult() { }
        public void OnCompleted(Action action) => continuation = action;
        public void Emit() => continuation!();
    }
    private sealed class PhaseContext : SynchronizationContext
    {
        public int Posts;
        public override void Post(SendOrPostCallback callback, object? state) => Interlocked.Increment(ref Posts);
    }
    public static void InlineContinuation()
    {
        var previous = SynchronizationContext.Current;
        var context = new PhaseContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var signal = new NativeSignal();
            bool resumed = false;
            async ReloadTask Inner() { await signal; }
            async ReloadTask Outer() { await Inner(); resumed = true; }
            var task = Outer();
            signal.Emit();
            Check(resumed && task.GetAwaiter().IsCompleted && context.Posts == 0, "same-thread nested await lost its native signal phase");
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        Console.WriteLine("PASS nested same-thread cooperative continuation phase");
    }

    public static void Containers()
    {
        var migration = new MigrationContext(new Dictionary<Assembly, Assembly>());
        var queue = new Queue<object>(); queue.Enqueue(queue); queue.Enqueue(("mounted", 17));
        var copy = (Queue<object>)migration.Migrate(queue)!;
        Check(ReferenceEquals(copy, copy.Dequeue()), "queue cycle lost");
        Check(((string, int))copy.Dequeue() == ("mounted", 17), "tuple value lost");
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "HL2" };
        var copiedSet = (HashSet<string>)migration.Migrate(set)!;
        // A set of strings cannot reference replaced objects, so the migration shares it instead of copying it.
        Check(ReferenceEquals(set, copiedSet) && copiedSet.Contains("hl2"), "set comparer lost");
        var document = System.Text.Json.JsonDocument.Parse("{\"value\":42}");
        var documentCopy = (System.Text.Json.JsonDocument)migration.Migrate(document)!;
        var elementCopy = (System.Text.Json.JsonElement)migration.Migrate(document.RootElement)!;
        document.Dispose();
        Check(documentCopy.RootElement.GetProperty("value").GetInt32() == 42 && elementCopy.GetProperty("value").GetInt32() == 42, "JSON ownership was shared");
        documentCopy.Dispose(); Console.WriteLine("PASS queues, tuples, set comparers and independent JSON ownership");
    }

    private static object Create(Generation generation)
    {
        var type = generation.Entry.GetType("Fixture.State")!;
        var value = Activator.CreateInstance(type)!;
        type.GetField("Next")!.SetValue(value, value);
        type.GetField("Alias")!.SetValue(value, value);
        type.GetField("Count")!.SetValue(value, 17);
        ((System.Collections.IList)type.GetField("Items")!.GetValue(value)!).Add(value);
        ((System.Collections.IDictionary)type.GetField("Map")!.GetValue(value)!).Add("Player", value);
        var array = Array.CreateInstance(type, 2);
        array.SetValue(value, 0);
        array.SetValue(value, 1);
        type.GetField("Array")!.SetValue(value, array);
        // Use an independent target, so this also verifies reference mapping of delegates.
        var target = Activator.CreateInstance(type)!;
        type.GetField("Callback")!.SetValue(value, type.GetMethod("Behavior")!.CreateDelegate<Func<int>>(target));
        return value;
    }

    public static void Graph(string before, string after)
    {
        using var oldGeneration = Generation.Load(before);
        using var newGeneration = Generation.Load(after);
        var source = Create(oldGeneration);
        var context = new MigrationContext(newGeneration.ReplacementsFor(oldGeneration));
        var lambda = (Func<int>)source.GetType().GetMethod("Lambda")!.Invoke(source, null)!;
        Check(((Func<int>)context.Migrate(lambda)!)() == 5, "captured lambda did not preserve closure and rebind behavior");
        var staticLambda = (Func<int>)source.GetType().GetMethod("StaticLambda")!.Invoke(source, null)!;
        Check(((Func<int>)context.Migrate(staticLambda)!)() == 7, "stateless lambda failed");
        var changedLambda = (Func<int>)source.GetType().GetMethod("ChangedLambda")!.Invoke(source, null)!;
        // A lenient reload rebinds a live lambda to the lambda of the same generated name: it runs the edited body.
        Check(((Func<int>)context.Migrate(changedLambda)!)() == 10, "lenient reload did not rebind an edited lambda");
        // A strict reload only keeps lambdas whose declaring method is provably unchanged.
        var strictContext = new MigrationContext(newGeneration.ReplacementsFor(oldGeneration), MigrationOptions.StrictOptions, Array.Empty<IReloadAdapter>());
        bool rejectedLambda = false;
        try { strictContext.Migrate(changedLambda); } catch (ReloadRejectedException) { rejectedLambda = true; }
        Check(rejectedLambda, "changed active lambda owner was accepted");
        // The generated fingerprints only prove an unchanged body until an Edit and Continue delta replaces that body in the running assembly.
        Check(((Func<int>)strictContext.Migrate(lambda)!)() == 5, "strict reload did not keep a lambda whose owner is unchanged");
        DeltaPatches.Record(oldGeneration.Entry, new[] { lambda.Method.MetadataToken });
        bool rejectedPatched = false;
        var patchedContext = new MigrationContext(newGeneration.ReplacementsFor(oldGeneration), MigrationOptions.StrictOptions, Array.Empty<IReloadAdapter>());
        try { patchedContext.Migrate(lambda); } catch (ReloadRejectedException) { rejectedPatched = true; }
        Check(rejectedPatched, "strict reload trusted a lambda owner fingerprint after a delta replaced the body");
        Check(((Func<int>)context.Migrate(lambda)!)() == 5, "lenient reload must still rebind a lambda after a delta");
        var candidate = context.Migrate(source)!;
        var type = candidate.GetType();
        Check(!ReferenceEquals(source, candidate), "replacement identity");
        Check(ReferenceEquals(type.GetField("Next")!.GetValue(candidate), candidate), "cycle");
        Check(ReferenceEquals(type.GetField("Alias")!.GetValue(candidate), candidate), "alias");
        Check((int)type.GetField("Renamed")!.GetValue(candidate)! == 17, "rename");
        Check((int)type.GetField("Added")!.GetValue(candidate)! == 99, "new field initializer");
        Check((int)type.GetProperty("PrivateValue")!.GetValue(candidate)! == 42, "private readonly field");
        Check((int)type.GetMethod("Behavior")!.Invoke(candidate, null)! == 2, "changed behavior");
        Check(((Func<int>)type.GetField("Callback")!.GetValue(candidate)!)() == 2, "delegate");
        Check(ReferenceEquals(((System.Collections.IList)type.GetField("Items")!.GetValue(candidate)!)[0], candidate), "list alias");
        Check(ReferenceEquals(((System.Collections.IDictionary)type.GetField("Map")!.GetValue(candidate)!)["PLAYER"], candidate), "dictionary comparer and alias");
        Check(ReferenceEquals(((Array)type.GetField("Array")!.GetValue(candidate)!).GetValue(1), candidate), "array alias");
        foreach (var name in new[] { "Fixture.StaticState", "Fixture.GenericState`1" })
        {
            var staticType = oldGeneration.Entry.GetType(name)!;
            if (staticType.IsGenericTypeDefinition) staticType = staticType.MakeGenericType(typeof(int));
            staticType.GetField("Current")!.SetValue(null, source);
            foreach (var (field, value) in context.PrepareStatics(new[] { staticType }))
            {
                if (field.Name == "Current") Check(ReferenceEquals(value, candidate), "statics share graph");
                else Check(Equals(value, 19), "constant static initializer state");
                field.SetValue(null, value);
            }
        }
        Console.WriteLine("PASS graph and static state");
    }

    // A module initializer would run while a generation is only staged. The first load reports it as a ModuleInitializerException (the editor then loads the
    // game without hot reload), a later reload is rejected with the same message and the running generation keeps running. The initializer never runs.
    public static void ModuleInitializer(string before, string initializer)
    {
        const string ran = "IRON_FIXTURE_INITIALIZER_RAN";
        Environment.SetEnvironmentVariable(ran, null);
        var thrown = Assert<ModuleInitializerException>(() => Generation.Load(initializer));
        foreach (var part in new[] { "Fixture", "module initializer", "[ModuleInitializer]", "source generator", "Remove the initializer", "dotnet/hot_reload/enabled" })
            Check(thrown.Message.Contains(part), $"the message does not say '{part}': {thrown.Message}");
        Check(thrown.ReferencePath == "Fixture", "the exception names the assembly");
        var errors = new List<Exception>();
        using var coordinator = new ReloadCoordinator(Generation.Load(before), errors.Add);
        var active = coordinator.ActiveGeneration;
        var result = coordinator.Reload(initializer);
        Check(result.Status == ReloadStatus.Rejected && result.Diagnostic == thrown.Message, "a reload of an assembly that gained an initializer is rejected with the same message: " + result.Diagnostic);
        Check(coordinator.ActiveGeneration == active, "the running generation is kept");
        Check(coordinator.Reload(before).Status == ReloadStatus.Applied, "a later reload without the initializer is applied");
        Check(Environment.GetEnvironmentVariable(ran) == null, "the module initializer ran");
        Console.WriteLine("PASS module initializer: clear rejection, running generation kept");
    }

    private static TException Assert<TException>(Action action) where TException : Exception
    {
        try { action(); }
        catch (TException exception) { return exception; }
        throw new Exception($"expected {typeof(TException).Name}");
    }

    public static void Rejection(string before, string broken)
    {
        using var oldGeneration = Generation.Load(before);
        using var candidate = Generation.Load(broken);
        var value = Create(oldGeneration);
        var root = new Root(value);
        using var transaction = new ReloadTransaction();
        try
        {
            // Strict reloads refuse to guess what becomes of a retyped field.
            transaction.Prepare(new[] { root }, new MigrationContext(candidate.ReplacementsFor(oldGeneration), MigrationOptions.StrictOptions, Array.Empty<IReloadAdapter>()));
            throw new Exception("incompatible field was accepted");
        }
        catch (ReloadRejectedException) { }
        try { transaction.Commit(); throw new Exception("failed preparation was committed"); }
        catch (InvalidOperationException) { }
        Check(ReferenceEquals(root.Value, value), "rejection changed root");
        Check((int)value.GetType().GetMethod("Behavior")!.Invoke(value, null)! == 1, "old code stopped working");
        // A lenient reload discards the retyped field's value and reports it.
        var lenient = new MigrationContext(candidate.ReplacementsFor(oldGeneration));
        var migrated = lenient.Migrate(value)!;
        Check(migrated.GetType().GetField("Count")!.GetValue(migrated) == null, "retyped field kept a value of the wrong type");
        Check(lenient.Result.Warnings.Any(w => w.ToString().Contains("changed type")), "retyped field was not reported");
        Console.WriteLine("PASS incompatible migration rejection");
    }

    public static void Rollback(string before, string after)
    {
        using var oldGeneration = Generation.Load(before);
        using var candidate = Generation.Load(after);
        var value = Create(oldGeneration);
        var first = new Root(value);
        var second = new Root(value) { FailNextWrite = true };
        using var transaction = new ReloadTransaction();
        transaction.Prepare(new[] { first, second }, new MigrationContext(candidate.ReplacementsFor(oldGeneration)));
        try { transaction.Commit(); throw new Exception("failure injection didn't throw"); }
        catch (IOException) { }
        Check(ReferenceEquals(first.Value, value) && ReferenceEquals(second.Value, value), "rollback did not restore all roots");
        Console.WriteLine("PASS rollback after partial write");
    }

    public static void Tampering(string artifact)
    {
        File.AppendAllText(Path.Combine(artifact, "Fixture.dll"), "modified");
        try { using var generation = Generation.Load(artifact); throw new Exception("tampered generation accepted"); }
        catch (InvalidDataException) { }
        Console.WriteLine("PASS artifact verification");
    }

    public static void GenerationCaches(string before)
    {
        var weak = CacheChecks(before);
        for (var attempt = 0; attempt < 10 && weak.IsAlive; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        // The cached answers must not keep the unloaded generation alive.
        Check(!weak.IsAlive, "a disposed generation stayed alive through its cached scans");
        Console.WriteLine("PASS per-generation caches of validation and static roots");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CacheChecks(string before)
    {
        var generation = Generation.Load(before);
        var warnings = generation.ValidateCooperativeExecution();
        Check(ReferenceEquals(warnings, generation.ValidateCooperativeExecution()), "the lenient validation is worked out once");
        var strict = generation.ValidateCooperativeExecution(MigrationOptions.StrictOptions);
        Check(ReferenceEquals(strict, generation.ValidateCooperativeExecution(MigrationOptions.StrictOptions)), "the strict validation is worked out once");
        var generics = generation.ReferencedGenericStatics();
        Check(ReferenceEquals(generics, generation.ReferencedGenericStatics()), "the generic static scan is worked out once");
        var roots = generation.StaticRootTypes();
        Check(ReferenceEquals(roots, generation.StaticRootTypes()), "the static root types are worked out once");
        var state = generation.Entry.GetType("Fixture.StaticState")!;
        Check(roots.Contains(state), "a type with a static field is a static root");
        Check(roots.All(t => !t.ContainsGenericParameters && !t.IsDefined(typeof(CompilerGeneratedAttribute), false)), "generic definitions and compiler-generated types are not static roots");
        Check(roots.All(t => t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Any(f => !f.IsLiteral)), "only types with non-constant statics are static roots");
        var weak = generation.Lifetime;
        generation.Dispose();
        return weak;
    }

    public static void Coordinator(string before, string after)
    {
        var initial = Generation.Load(before);
        var source = Create(initial);
        initial.Entry.GetType("Fixture.StaticState")!.GetField("Current")!.SetValue(null, source);
        source.GetType().GetMethod("RegisterGenericState")!.Invoke(source, null);
        var root = new Root(source);
        using var coordinator = new ReloadCoordinator(initial, exception => throw exception) { MaxRetainedGenerations = 1 };
        var gate = new CooperativeReloadGate();
        coordinator.AddRoot(root);
        coordinator.AddParticipant(gate);
        Check(gate.TryEnter(out var work), "enter work");
        var deferred = coordinator.Reload(after);
        Check(deferred.Status == ReloadStatus.WaitingForSafePoint && ReferenceEquals(root.Value, source), "unsafe point mutated root");
        work!.Dispose();
        var result = coordinator.Reload(after);
        Check(result.Status == ReloadStatus.Applied, result.Diagnostic ?? "coordinator failed");
        Check((int)root.Value!.GetType().GetMethod("Behavior")!.Invoke(root.Value, null)! == 2, "coordinator didn't activate code");
        var newStatic = root.Value.GetType().Assembly.GetType("Fixture.StaticState")!.GetField("Current")!.GetValue(null);
        Check(ReferenceEquals(newStatic, root.Value), "coordinator lost static identity");
        var genericStatic = root.Value.GetType().Assembly.GetType("Fixture.GenericState`1")!.MakeGenericType(typeof(int)).GetField("Current")!.GetValue(null);
        Check(ReferenceEquals(genericStatic, root.Value), "automatically discovered generic statics lost identity");
        // This method deliberately retains source; another reload must be blocked.
        Check(coordinator.Reload(after).Status == ReloadStatus.Rejected, "retained generation did not block reload");
        GC.KeepAlive(source);
        Console.WriteLine("PASS coordinator, static roots, safe point deferral, retained generation rejection");
    }

    public static void Worker(string before, string after)
    {
        using var coordinator = new ReloadCoordinator(Generation.Load(before), error => throw error);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int caller = Environment.CurrentManagedThreadId;
        Check(HotReload.RunWorkerAndWait(() => Environment.CurrentManagedThreadId) != caller, "worker inlined onto caller");
        var task = Task.Run(() => HotReload.RunWorkerAndWait(() => { entered.Set(); release.Wait(); return 42; }));
        try
        {
            Check(entered.Wait(TimeSpan.FromSeconds(10)), "worker did not start");
            Check(coordinator.Reload(after).Status == ReloadStatus.WaitingForSafePoint, "reload migrated an active worker");
        }
        finally { release.Set(); }
        Check(task.GetAwaiter().GetResult() == 42, "worker lost its result");
        try { HotReload.RunWorkerAndWait<int>(() => throw new IOException("worker failure")); throw new Exception("worker error was swallowed"); }
        catch (IOException) { }
        Check(coordinator.Reload(after).Status == ReloadStatus.Applied, "worker failure leaked its pause gate");
        Console.WriteLine("PASS worker thread identity, active-work rejection, result and exception lifetime");
    }

    private sealed class LoggingParticipant(List<string> log, bool ready) : IReloadParticipant
    {
        public bool TryPause(out IDisposable? lease)
        {
            log.Add("pause");
            lease = ready ? new Lease(log) : null;
            return ready;
        }

        private sealed class Lease(List<string> log) : IDisposable { public void Dispose() => log.Add("resume"); }
    }

    // Game assemblies run code before the swap and after a reload that did not swap, without being registered anywhere.
    public static void GameHooks(string before, string after)
    {
        var log = new List<string>();
        AppContext.SetData("iron.hooks", log);
        try
        {
            using (var blocked = new ReloadCoordinator(Generation.Load(before), error => throw error))
            {
                blocked.AddParticipant(new LoggingParticipant(log, ready: false));
                Check(blocked.Reload(after).Status == ReloadStatus.WaitingForSafePoint, "reload did not wait");
            }
            Check(log.SequenceEqual(["before", "pause", "failed"]), "failed reload hooks: " + string.Join(",", log));
            log.Clear();
            // A commit failure rolls the migration back; the game still gets to restart what it stopped, once per attempt.
            var initial = Generation.Load(before);
            using (var rolledBack = new ReloadCoordinator(initial, error => throw error))
            {
                var root = new Root(Create(initial)) { FailNextWrite = true };
                rolledBack.AddRoot(root);
                var original = root.Value;
                Check(rolledBack.Reload(after).Status == ReloadStatus.Rejected, "commit failure did not reject");
                Check(ReferenceEquals(root.Value, original), "rejected reload changed the root");
                Check(log.SequenceEqual(["before", "failed"]), "rejected reload hooks: " + string.Join(",", log));
            }
            log.Clear();
            using var coordinator = new ReloadCoordinator(Generation.Load(before), error => throw error);
            coordinator.AddParticipant(new LoggingParticipant(log, ready: true));
            var applied = coordinator.Reload(after);
            Check(applied.Status == ReloadStatus.Applied, applied.Diagnostic ?? "reload failed");
            Check(log.SequenceEqual(["before", "pause", "resume"]), "applied reload hooks: " + string.Join(",", log));
        }
        finally { AppContext.SetData("iron.hooks", null); }
        Console.WriteLine("PASS game hooks run before the pause and after a reload that did not swap (blocked or rolled back)");
    }

    private sealed class ThrowingHost : IReloadHost
    {
        public void Prepare(Generation outgoing, Generation candidate, MigrationContext context, ReloadTransaction transaction) { }
        public bool OwnsStaticType(Type type) => false;
        public void Committed(MigrationContext context) => throw new InvalidOperationException("committed hook failed");
    }

    // An exception after the commit (the host's Committed hook, whose report callback also throws here) must not turn a running reload into a rejection.
    public static void CommittedFailure(string before, string after)
    {
        var log = new List<string>();
        AppContext.SetData("iron.hooks", log);
        try
        {
            var initial = Generation.Load(before);
            using var coordinator = new ReloadCoordinator(initial, error => throw error) { Host = new ThrowingHost() };
            coordinator.AddParticipant(new LoggingParticipant(log, ready: true));
            var result = coordinator.Reload(after);
            Check(result.Status == ReloadStatus.Applied, "a failure after the commit was reported as " + result.Status + ": " + result.Diagnostic);
            Check(result.Diagnostic?.Contains("committed hook failed") == true, "the error is reported with the applied reload: " + result.Diagnostic);
            Check(!log.Contains("failed"), "the failure hooks ran for a committed reload: " + string.Join(",", log));
            Check(coordinator.Reload(before).Status != ReloadStatus.Faulted, "the coordinator is unusable after a committed failure");
        }
        finally { AppContext.SetData("iron.hooks", null); }
        Console.WriteLine("PASS an exception after the commit is an applied reload with an error");
    }

    public static async Task CooperativeAsync(string before, string after)
    {
        var initial = Generation.Load(before);
        var source = Create(initial);
        var root = new Root(source);
        var coordinator = new ReloadCoordinator(initial, exception => throw exception);
        coordinator.AddRoot(root);
        var work = (ReloadTask)source.GetType().GetMethod("DoWork")!.Invoke(source, null)!;
        var result = coordinator.Reload(after);
        Check(result.Status == ReloadStatus.Applied, result.Diagnostic ?? "async migration failed");
        coordinator.Dispose();
        await work;
        Check((int)root.Value!.GetType().GetField("AsyncResult")!.GetValue(root.Value)! == 2, "continuation didn't resume on the candidate");
        Check((int)source.GetType().GetField("AsyncResult")!.GetValue(source)! == 0, "continuation ran on the outgoing instance");
        Console.WriteLine("PASS compatible suspended async work resumes on candidate exactly once");
    }

    // The layout fingerprint of a ReloadTask method hashes the body it was generated from. Once a delta replaced that body the strict reload has
    // nothing to compare against and must refuse to resume the suspended method.
    public static void PatchedCooperativeAsync(string before, string after)
    {
        var initial = Generation.Load(before);
        var source = Create(initial);
        var root = new Root(source);
        var coordinator = new ReloadCoordinator(initial, exception => throw exception) { Options = MigrationOptions.StrictOptions };
        coordinator.AddRoot(root);
        var work = (ReloadTask)source.GetType().GetMethod("DoWork")!.Invoke(source, null)!;
        var machine = source.GetType().GetMethod("DoWork")!.GetCustomAttribute<System.Runtime.CompilerServices.AsyncStateMachineAttribute>()!.StateMachineType;
        DeltaPatches.Record(initial.Entry, new[] { machine.GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.MetadataToken });
        Check(DeltaPatches.IsPatched(source.GetType(), "DoWork"), "the patched async method is recorded under its source method name");
        var result = coordinator.Reload(after);
        Check(result.Status == ReloadStatus.Rejected, "strict reload resumed a suspended ReloadTask method after a delta replaced its body (" + result.Status + ": " + result.Diagnostic + ")");
        Check(result.Diagnostic?.Contains("state-machine metadata") == true, "rejection names the missing state-machine metadata: " + result.Diagnostic);
        Check(ReferenceEquals(root.Value, source), "a rejected reload keeps the outgoing instance");
        coordinator.Dispose();
        // Poll instead of awaiting: an awaiting continuation would run inside the cooperative gate and keep it held for the tests after this one.
        var finished = DateTime.UtcNow.AddSeconds(5);
        while (!work.GetAwaiter().IsCompleted && DateTime.UtcNow < finished) Thread.Sleep(10);
        Check(work.GetAwaiter().IsCompleted && (int)source.GetType().GetField("AsyncResult")!.GetValue(source)! == 1, "the suspended method still finishes on the outgoing instance");
        Console.WriteLine("PASS a ReloadTask method patched by a delta is not resumed by a strict reload");
    }

    public static void SafePoint()
    {
        var gate = new CooperativeReloadGate();
        Check(gate.TryPause(out var lease), "pause");
        Check(!gate.TryEnter(out _), "work entered paused gate");
        lease!.Dispose();
        lease.Dispose();
        Check(gate.TryEnter(out var work), "gate did not resume");
        Check(!gate.TryPause(out _), "gate paused active work");
        work!.Dispose();
        Console.WriteLine("PASS cooperative lease lifetime");
    }

    public static void Unsupported(string before, string after)
    {
        using var initial = Generation.Load(before);
        using var candidate = Generation.Load(after);
        // Threads and native handles cannot be reconstructed by any reload; a pending task of the runtime or host is shared
        // (its continuations are re-pointed), a plain object is shared too.
        foreach (var (unsupported, acceptedStrict, acceptedLenient) in new (object, bool, bool)[] { (new TaskCompletionSource().Task, true, true), (new IntPtr(42), false, true), (new Thread(() => { }), false, false) })
            foreach (var options in new[] { MigrationOptions.StrictOptions, MigrationOptions.Default })
            {
                var source = Create(initial);
                source.GetType().GetField("Extra")!.SetValue(source, unsupported);
                var accepted = false;
                try
                {
                    new MigrationContext(candidate.ReplacementsFor(initial), options, Array.Empty<IReloadAdapter>()).Migrate(source);
                    accepted = true;
                }
                catch (ReloadRejectedException exception)
                {
                    Check(exception.ReferencePath.Contains("Extra"), "diagnostic lost reference path");
                }
                Check(accepted == (options.Strict ? acceptedStrict : acceptedLenient), $"unsupported state {unsupported.GetType().Name} handled wrongly with strict={options.Strict}");
                Check(ReferenceEquals(source.GetType().GetField("Extra")!.GetValue(source), unsupported), "rejected state was modified");
            }
        var plain = Create(initial);
        var lock_ = new object();
        plain.GetType().GetField("Extra")!.SetValue(plain, lock_);
        var plainCopy = new MigrationContext(candidate.ReplacementsFor(initial)).Migrate(plain)!;
        Check(ReferenceEquals(plainCopy.GetType().GetField("Extra")!.GetValue(plainCopy), lock_), "plain lock object was not shared");
        Console.WriteLine("PASS unsupported resource and task rejection");
    }

    public static async Task Watcher(string temporary)
    {
        var project = Path.Combine(temporary, "watched");
        Directory.CreateDirectory(project);
        var csproj = Path.Combine(project, "Watched.csproj");
        await File.WriteAllTextAsync(csproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>");
        var source = Path.Combine(project, "State.cs");
        await File.WriteAllTextAsync(source, "public class State { public int Value() => 1; }");
        var packageCache = Path.Combine(temporary, "sdk-cache");
        using var watcher = new BuildWatcher(csproj, Path.Combine(temporary, "watch-generations"), packageCache: packageCache);
        watcher.Start();
        watcher.RequestBuild();
        var first = await AwaitBuild(watcher);
        Check(first.GenerationDirectory != null, first.Diagnostic ?? "missing build artifact");
        using (var assets = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(project, "obj", "project.assets.json"))))
        {
            var folders = assets.RootElement.GetProperty("packageFolders").EnumerateObject().Select(p => Path.TrimEndingDirectorySeparator(p.Name));
            Check(folders.Contains(Path.TrimEndingDirectorySeparator(packageCache)), "reload restored against an unrelated SDK cache");
        }
        await File.WriteAllTextAsync(source, "public class State { public int Value() => 2; }");
        var second = await AwaitBuild(watcher);
        Check(second.GenerationDirectory != null, second.Diagnostic ?? "watcher missed save");
        Check(second.Revision > first.Revision, "watcher didn't advance revision");
        using (var generation = Generation.Load(second.GenerationDirectory!))
        {
            var type = generation.Entry.GetType("State")!;
            Check((int)type.GetMethod("Value")!.Invoke(Activator.CreateInstance(type), null)! == 2, "watcher published stale code");
        }
        await File.WriteAllTextAsync(source, "invalid C#");
        var failed = await AwaitBuild(watcher);
        Check(failed.GenerationDirectory == null && failed.Diagnostic != null, "compile failure published an artifact");
        using (Generation.Load(second.GenerationDirectory!)) { }
        Console.WriteLine("PASS save/build/publication workflow and compile failure isolation");
    }

    private static async Task<ReloadBuildResult> AwaitBuild(BuildWatcher watcher)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(45))
        {
            var result = watcher.TakeLatest();
            if (result != null && result.Revision == watcher.Revision) return result;
            await Task.Delay(50);
        }
        throw new TimeoutException("build watcher didn't publish a result");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static WeakReference[] Lifetime(string before, string after)
    {
        using var oldGeneration = Generation.Load(before);
        using var candidate = Generation.Load(after);
        var root = new Root(Create(oldGeneration));
        using var transaction = new ReloadTransaction();
        transaction.Prepare(new[] { root }, new MigrationContext(candidate.ReplacementsFor(oldGeneration)));
        transaction.Commit();
        return new[] { oldGeneration.Lifetime, candidate.Lifetime };
    }

    private sealed class Root(object? value) : IReloadRoot
    {
        public object? Value = value;
        public bool FailNextWrite;
        public string Name => "test root";
        public object? Read() => Value;
        public void Write(object? value)
        {
            Value = value;
            if (FailNextWrite) { FailNextWrite = false; throw new IOException("injected commit failure"); }
        }
    }
}
