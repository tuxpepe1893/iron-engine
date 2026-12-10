using System.Reflection;
using System.Runtime.Loader;
using Iron.Mounting;

namespace Iron.Mounting.Tests;

internal static class DiscoveryTests
{
    private static readonly Assembly TestAssembly = typeof(FakeMount).Assembly;

    [MountTest]
    public static void FindsConcreteMountTypesWithDefaultConstructors()
    {
        var found = MountHost.FindMountTypes(TestAssembly);
        T.Check(found.Any(t => t.IsNestedPrivate), "private nested mounts are found too");
        var names = found.Where(t => !t.IsNested).Select(t => t.Name).ToArray();
        T.SequenceEq(
            ["AppMount", "DuplicateMount", "EmptyIdentMount", "FakeMount", "FlakyMount", "GatedMount", "LeakyMount", "MissingMount", "NumberedMount", "SilentMount", "SlowMount", "ThrowingMount"],
            names.OrderBy(n => n, StringComparer.Ordinal), "discovered mount types");
        T.Check(!names.Contains("AbstractMount"), "abstract mounts are skipped");
        T.Check(!names.Contains("NoDefaultConstructorMount"), "mounts without a parameterless constructor are skipped");
        T.Check(MountHost.FindMountTypes(typeof(string).Assembly).Length == 0, "an assembly without mounts yields none");
    }

    [MountTest]
    public static void RegisterTypesInitializesEveryMountOnce()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = new MountHost();
        foreach (var ident in new[] { "fake", "app", "slow", "throwing", "silent", "numbered", "duplicate-unused", "empty-ident-disabled", "leaky" })
            host.GetSettings(ident).Path = dir.Path;

        host.RegisterTypes(TestAssembly);

        T.SequenceEq(
            ["app", "duplicate-unused", "empty-ident-disabled", "fake", "flaky", "gated", "leaky", "missing", "numbered", "silent", "slow", "throwing"],
            host.All.Where(m => !m.GetType().IsNested).Select(m => m.Ident).OrderBy(i => i, StringComparer.Ordinal), "registered idents");
        foreach (var mount in host.All.OfType<DirectoryMount>().Where(m => !m.GetType().IsNested))
        {
            T.Eq(1, mount.InitializeCalls, $"{mount.Ident} initialized once");
            T.Eq(0, mount.MountCalls, $"{mount.Ident} not indexed by registration");
            T.Check(!mount.IsMounted, $"{mount.Ident} is not mounted by registration");
        }
        T.Check(host.Get("fake")!.IsInstalled, "a mount with a game directory is installed");
        T.Check(!host.Get("missing")!.IsInstalled, "a mount without one is not");
        T.Check(ReferenceEquals(host.Get("FAKE"), host.Get("fake")), "idents are case-insensitive");
        T.Check(host.Get("nope") is null, "unknown ident");
    }

    [MountTest]
    public static void ADuplicateIdentIsRejectedAndLogged()
    {
        using var dir = new T.TempDir();
        var host = Fixture.HostFor(dir, typeof(FakeMount));
        var first = host.Get("fake");
        DuplicateMount.IdentToUse = "fake";
        try
        {
            T.Check(host.Register(typeof(DuplicateMount)) is null, "a second mount with the same ident is not registered");
        }
        finally { DuplicateMount.IdentToUse = "duplicate-unused"; }

        T.Check(ReferenceEquals(first, host.Get("fake")), "the first mount stays");
        T.Eq(1, host.All.Count, "one mount");
        lock (Runner.Logged)
            T.Check(Runner.Logged.Any(l => l.Level == MountLogLevel.Error && l.Message.Contains("already exists")), "the clash is logged as an error");
    }

    [MountTest]
    public static void TheClashIsLoggedWithoutHoldingTheHostLock()
    {
        // The log captures a stack trace, which can load an assembly and wake a handler that takes the host lock on
        // another thread (Mounts.RegisterAssembly). Logged under the lock, that was a startup deadlock.
        using var dir = new T.TempDir();
        var host = Fixture.HostFor(dir, typeof(FakeMount));
        var previous = MountLogging.Sink;
        bool? otherThreadGotTheLock = null;
        MountLogging.Sink = (level, source, message) =>
        {
            previous?.Invoke(level, source, message);
            if (message.Contains("already exists"))
                otherThreadGotTheLock = Task.Run(() => host.All.Count).Wait(TimeSpan.FromSeconds(10));
        };
        DuplicateMount.IdentToUse = "fake";
        try { host.Register(typeof(DuplicateMount)); }
        finally
        {
            DuplicateMount.IdentToUse = "duplicate-unused";
            MountLogging.Sink = previous;
        }

        T.Check(otherThreadGotTheLock == true, "another thread can use the host while the clash is being logged");
    }

    [MountTest]
    public static void AnEmptyIdentIsRejected()
    {
        var host = new MountHost();
        EmptyIdentMount.Enabled = true;
        try { T.Check(host.Register(typeof(EmptyIdentMount)) is null, "empty ident is rejected"); }
        finally { EmptyIdentMount.Enabled = false; }
        T.Eq(0, host.All.Count, "nothing registered");
    }

    [MountTest]
    public static void AMountThatCannotBeCreatedIsSkipped()
    {
        var host = new MountHost();
        T.Check(host.Register(typeof(NoDefaultConstructorMount)) is null, "constructor failure is not fatal");
        lock (Runner.Logged)
            T.Check(Runner.Logged.Any(l => l.Level == MountLogLevel.Error), "and is logged");
    }

    [MountTest]
    public static void AReloadedAssemblyReplacesItsMountsAndKeepsThemEnabled()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        // Copies of this assembly in their own collectible load contexts stand in for the generations of a hot reloaded game assembly.
        var first = new AssemblyLoadContext("generation 1", isCollectible: true);
        var second = new AssemblyLoadContext("generation 2", isCollectible: true);
        try
        {
            var host = new MountHost();
            var oldType = first.LoadFromAssemblyPath(TestAssembly.Location).GetType(typeof(FakeMount).FullName!)!;
            T.Check(oldType != typeof(FakeMount), "the copy has its own types");
            host.GetSettings("fake").Path = dir.Path;
            var old = host.Register(oldType)!;
            host.Mount("fake");
            T.Eq(6, old.Resources.Count, "the old mount indexed");

            var replacement = host.Register(second.LoadFromAssemblyPath(TestAssembly.Location).GetType(typeof(FakeMount).FullName!)!);
            T.Check(replacement is not null, "the reloaded mount registers");
            T.Check(!ReferenceEquals(replacement, old), "it replaces the old instance");
            T.Eq(1, (int)oldType.GetField(nameof(FakeMount.ShutdownCalls))!.GetValue(old)!, "the old mount was shut down");
            T.Check(!old.IsMounted, "the old mount is no longer mounted");
            T.Check(replacement!.IsMounted && replacement.IsInstalled, "the replacement comes back enabled and installed");
            T.Eq(6, replacement.Resources.Count, "and indexes on first use");
            T.Eq(1, host.All.Count, "one mount remains");
            host.Dispose();
        }
        finally
        {
            first.Unload();
            second.Unload();
        }
    }

    [MountTest]
    public static void ASameNamedAssemblyThatIsNotAReloadDoesNotReplaceTheMount()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(FakeMount));
        var original = host.Get("fake")!;
        var context = new AssemblyLoadContext("another copy", isCollectible: true);
        try
        {
            var copyType = context.LoadFromAssemblyPath(TestAssembly.Location).GetType(typeof(FakeMount).FullName!)!;
            T.Check(host.Register(copyType) is null, "a same-named assembly that does not replace a collectible one is refused");
            T.Check(ReferenceEquals(host.Get("fake"), original), "the first mount stays");
            T.Eq(0, ((FakeMount)original).ShutdownCalls, "and keeps running");
            lock (Runner.Logged)
            {
                var error = Runner.Logged.Where(l => l.Level == MountLogLevel.Error).Select(l => l.Message).FirstOrDefault();
                T.Check(error is not null, "the refusal is logged as an error");
                T.Check(error!.Contains(TestAssembly.Location) && error.Contains("hot reload"), "naming the assemblies: " + error);
            }
        }
        finally
        {
            context.Unload();
            host.Dispose();
        }
    }

    [MountTest]
    public static void UnregisteredAssemblyMountsReturnEnabled()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(FakeMount), typeof(AppMount));
        host.Mount("fake");
        var fake = (FakeMount)host.Get("fake")!;
        _ = fake.Resources;

        host.UnregisterTypes(TestAssembly);
        T.Eq(0, host.All.Count, "every mount of the assembly is removed");
        T.Eq(1, fake.ShutdownCalls, "the indexed mount was shut down");
        T.Check(!fake.IsMounted, "and is no longer mounted");

        host.RegisterTypes(TestAssembly);
        T.Check(host.Get("fake")!.IsMounted, "the mount that was enabled is enabled again");
        T.Check(!host.Get("app")!.IsMounted, "the mount that was not enabled stays off");
    }
}
