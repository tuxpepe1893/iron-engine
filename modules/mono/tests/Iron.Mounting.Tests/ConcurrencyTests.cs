using Iron.Mounting;

namespace Iron.Mounting.Tests;

internal static class ConcurrencyTests
{
    private static MountHost ManyMounts(T.TempDir[] dirs, out string[] idents)
    {
        var host = new MountHost();
        idents = new string[dirs.Length];
        for (int i = 0; i < dirs.Length; i++)
        {
            Fixture.Populate(dirs[i]);
            dirs[i].File($"unique-{i}.txt", i.ToString());
            idents[i] = $"numbered-{i}";
            NumberedMount.NextIdent = idents[i];
            host.GetSettings(idents[i]).Path = dirs[i].Path;
            host.Register(typeof(NumberedMount));
        }
        NumberedMount.NextIdent = "numbered";
        return host;
    }

    [MountTest]
    public static void ManyMountsIndexConcurrentlyEachExactlyOnce()
    {
        var dirs = Enumerable.Range(0, 12).Select(_ => new T.TempDir()).ToArray();
        try
        {
            var host = ManyMounts(dirs, out var idents);
            Parallel.ForEach(idents, ident => host.Mount(ident));
            T.Check(idents.All(i => host.Get(i)!.IsMounted), "all enabled");

            // Many threads ask every mount for resources at once.
            Parallel.For(0, 96, n =>
            {
                var mount = host.Get(idents[n % idents.Length])!;
                T.Eq(7, mount.Resources.Count, "resource count seen by thread " + n);
                T.Check(mount.GetByPath($"unique-{n % idents.Length}.txt") is not null, "own file");
                T.Check(mount.GetByPath("textures/ui/logo.png") is not null, "shared file");
            });

            foreach (var ident in idents)
            {
                var mount = (NumberedMount)host.Get(ident)!;
                T.Eq(1, mount.MountCalls, ident + " indexed once");
                T.Eq(MountState.Ready, mount.State, ident + " ready");
            }

            // Mounts do not see each other's resources.
            var first = host.Get(idents[0])!;
            T.Check(first.GetByPath("unique-1.txt") is null, "no cross talk between mounts");
        }
        finally
        {
            foreach (var dir in dirs) dir.Dispose();
        }
    }

    [MountTest]
    public static void IndexingRunsOnSeveralMountsAtTheSameTime()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var hosts = Enumerable.Range(0, 4).Select(_ => Fixture.HostFor(dir, typeof(SlowMount))).ToArray();
        SlowMount.MaxRunning = 0;
        foreach (var host in hosts) host.Mount("slow");

        var tasks = hosts.Select(h => Task.Run(() => h.Get("slow")!.Resources.Count)).ToArray();
        Task.WaitAll(tasks);
        T.Check(tasks.All(t => t.Result == 6), "each indexed all files");
        T.Check(SlowMount.MaxRunning >= 2, $"mounts index in parallel (saw {SlowMount.MaxRunning} at once)");
        T.Eq(0, SlowMount.Running, "all finished");
    }

    [MountTest]
    public static void ConcurrentPrepareAsyncCallersShareOneIndexing()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(SlowMount));
        host.Mount("slow");
        var mount = (SlowMount)host.Get("slow")!;

        var results = Task.WhenAll(Enumerable.Range(0, 24).Select(_ => mount.PrepareAsync())).GetAwaiter().GetResult();
        T.Check(results.All(r => r), "all report ready");
        T.Eq(1, mount.MountCalls, "indexed once for all of them");
        T.Eq(MountState.Ready, mount.State, "ready");
    }

    [MountTest]
    public static void ChildWorkInsideMountSeesWhatIsRegisteredWithoutDeadlocking()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(SlowMount));
        host.Mount("slow");
        var mount = host.Get("slow")!;
        var done = Task.Run(() => mount.Resources.Count);
        T.Check(done.Wait(TimeSpan.FromSeconds(30)), "indexing with child work that looks up its own resources finishes");
        T.Eq(6, done.Result, "and indexes everything");
    }

    [MountTest]
    public static void MountingAndUnmountingFromManyThreadsStaysConsistent()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(FakeMount));
        var mount = (FakeMount)host.Get("fake")!;
        var listener = new RecordingListener();
        host.AddListener(listener);
        var errors = new System.Collections.Concurrent.ConcurrentBag<Exception>();

        Parallel.For(0, 200, n =>
        {
            try
            {
                switch (n % 4)
                {
                    case 0: host.Mount("fake"); break;
                    case 1: host.Unmount("fake"); break;
                    case 2: _ = mount.Resources.Count; break;
                    case 3: _ = mount.GetByPath("readme.txt"); break;
                }
            }
            catch (Exception e) { errors.Add(e); }
        });

        T.Eq(0, errors.Count, "no thread saw an exception: " + string.Join("; ", errors.Select(e => e.Message)));
        host.Mount("fake");
        T.Eq(6, mount.Resources.Count, "after the storm the mount indexes normally");
        T.Check(mount.GetByPath("readme.txt") is not null, "and finds files");
        T.Eq(MountState.Ready, mount.State, "ready");

        lock (listener.Events)
        {
            // Enabled and disabled strictly alternate, starting with enabled.
            for (int i = 0; i < listener.Events.Count; i++)
                T.Eq(i % 2 == 0 ? "enabled:fake" : "disabled:fake", listener.Events[i], "event " + i);
        }
        T.Check(mount.ShutdownCalls <= mount.MountCalls, "Shutdown never runs without a Mount that began");
    }

    [MountTest]
    public static void UnmountWhileIndexingWaitsForTheIndexAndThenReleasesIt()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(SlowMount));
        host.Mount("slow");
        var mount = (SlowMount)host.Get("slow")!;

        var indexing = Task.Run(() => mount.Resources.Count);
        SpinWait.SpinUntil(() => mount.MountCalls > 0, TimeSpan.FromSeconds(10));
        host.Unmount("slow");
        indexing.Wait();
        T.Check(!mount.IsMounted, "unmounted");
        T.Eq(MountState.Disabled, mount.State, "disabled");
        T.Eq(0, mount.Resources.Count, "nothing is left");
        T.Eq(1, mount.ShutdownCalls, "shut down once");
    }

    [MountTest]
    public static void MountIsPublishedOnlyAfterDetection()
    {
        using var dir = new T.TempDir();
        using var host = new MountHost();
        host.GetSettings("gated").Path = dir.Path;
        using var gate = new ManualResetEventSlim();
        GatedMount.Entered.Reset();
        GatedMount.Gate = gate;
        var registration = Task.Run(() => host.Register(typeof(GatedMount)));
        try
        {
            T.Check(GatedMount.Entered.Wait(10_000), "detection started");
            T.Check(host.Get("gated") is null && host.All.Count == 0, "unfinished mount stays private");
        }
        finally
        {
            gate.Set();
            GatedMount.Gate = null;
            registration.GetAwaiter().GetResult();
        }
        T.Check(host.Get("gated")?.IsInstalled == true, "initialized mount was published");
    }

    private sealed class DependencyLoader : MountResourceLoader
    {
        public Func<Task<object?>> Read = () => Task.FromResult<object?>(null);
        protected override Task<object?> LoadAsync() => Read();
    }

    [MountTest]
    public static void RecursiveDependenciesDoNotWaitOnTheirOwnLoad()
    {
        var first = new DependencyLoader();
        var second = new DependencyLoader();
        first.Read = () => second.GetOrCreate();
        second.Read = async () =>
        {
            await Task.Yield();
            return await first.GetOrCreate() ?? "fallback";
        };
        var loading = first.GetOrCreate();
        T.Check(loading.Wait(10_000), "cyclic dependency finished");
        T.Eq("fallback", loading.Result, "recursive request returned null");
        var direct = new DependencyLoader();
        direct.Read = direct.GetOrCreate;
        T.Check(direct.GetOrCreate().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult() is null, "direct recursion returned null");
    }

    [MountTest]
    public static void RetiredLoaderRejectsQueuedAndInFlightLoads()
    {
        var finish = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var loader = new DependencyLoader { Read = () => { calls++; return finish.Task; } };
        var running = loader.GetOrCreate();
        var queued = loader.GetOrCreate();
        loader.ShutdownInternal();
        finish.SetResult("retired");
        T.Check(running.Result is null && queued.Result is null && loader.GetOrCreate().Result is null, "retired result was discarded");
        T.Eq(1, calls, "no load starts after shutdown");
    }

    private sealed class DependencyMount : DirectoryMount
    {
        public override string Ident => "dependency";
        public override string Title => "Dependency";
        public Func<Task>? Prepare;
        protected override async Task Mount(MountContext context)
        {
            if (Prepare is not null) await Prepare();
            IsMounted = true;
        }
    }

    [MountTest]
    public static void SynchronousIndexCanPrepareDependenciesWhenBothWorkerSlotsAreBusy()
    {
        using var dir = new T.TempDir();
        using var first = Fixture.HostFor(dir, typeof(DependencyMount));
        using var second = Fixture.HostFor(dir, typeof(DependencyMount));
        using var outer = Fixture.HostFor(dir, typeof(DependencyMount));
        using var inner = Fixture.HostFor(dir, typeof(DependencyMount));
        var mounts = new[] { first, second, outer, inner }.Select(host =>
        {
            host.Mount("dependency");
            return (DependencyMount)host.Get("dependency")!;
        }).ToArray();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var occupied = new CountdownEvent(2);
        mounts[0].Prepare = mounts[1].Prepare = () => { occupied.Signal(); return release.Task; };
        mounts[2].Prepare = () => mounts[3].PrepareAsync();
        var workers = Task.WhenAll(mounts[0].PrepareAsync(), mounts[1].PrepareAsync());
        try
        {
            T.Check(occupied.Wait(10_000), "both preparation slots occupied");
            var lookup = Task.Run(() => mounts[2].Resources.Count);
            T.Check(lookup.Wait(10_000), "synchronous lookup finished without another slot");
            T.Eq(MountState.Ready, mounts[3].State, "dependency indexed inline");
        }
        finally
        {
            release.SetResult();
            workers.GetAwaiter().GetResult();
        }
    }
}
