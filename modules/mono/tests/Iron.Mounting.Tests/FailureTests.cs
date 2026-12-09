using Iron.Mounting;

namespace Iron.Mounting.Tests;

internal static class FailureTests
{
    [MountTest]
    public static void AMountThatThrowsWhileIndexingFails()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(ThrowingMount));
        var mount = (ThrowingMount)host.Get("throwing")!;
        var listener = new RecordingListener();
        host.AddListener(listener);

        host.Mount("throwing");
        T.Eq(MountState.Pending, mount.State, "enabled first");
        T.Eq(0, mount.Resources.Count, "a failed mount has no resources");

        T.Eq(MountState.Failed, mount.State, "failed");
        T.Check(!mount.IsMounted, "a failed mount is not mounted");
        T.Check(mount.IsInstalled, "it is still installed");
        T.Eq(1, mount.MountCalls, "indexing was attempted once");
        T.Eq(1, mount.ShutdownCalls, "Shutdown ran, because mounting had begun");
        T.Check(mount.Errors.Any(e => e.Contains("corrupt")), "the reason is kept: " + string.Join("|", mount.Errors));
        T.Check(mount.GetByPath("half.bin") is null, "what was registered before the failure is gone");
        T.Check(mount.RootFolder is null, "no folders");
        T.Eq(1, mount.MountCalls, "reading again does not retry");
        T.SequenceEq(["enabled:throwing", "disabled:throwing"], listener.Events, "listeners hear the failure as a disable");
        lock (Runner.Logged)
            T.Check(Runner.Logged.Any(l => l.Level == MountLogLevel.Warning && l.Message.Contains("Couldn't index mount 'throwing'")), "the failure is logged");
    }

    [MountTest]
    public static void APartiallyIndexedMountReleasesWhatItRegistered()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(ThrowingMount));
        var mount = (ThrowingMount)host.Get("throwing")!;
        host.Mount("throwing");
        _ = mount.Resources;

        T.Check(mount.Half is { WasShutdown: true, IsShutdown: true }, "the loader registered before the failure was shut down");
        T.Eq(0, mount.GetAll(ResourceType.Binary).Count, "and is no longer indexed by type");

        host.Mount("throwing");
        T.Eq(MountState.Pending, mount.State, "a failed mount can be enabled again");
        T.Eq(0, mount.Resources.Count, "and fails the same way while its files are still corrupt");
        T.Eq(MountState.Failed, mount.State, "failed again");
        T.Eq(2, mount.MountCalls, "retried once");
    }

    [MountTest]
    public static void AFailedMountRecoversWhenItIsFixedAndEnabledAgain()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(ThrowingMount));
        var mount = (ThrowingMount)host.Get("throwing")!;
        host.Mount("throwing");
        _ = mount.Resources;
        T.Eq(MountState.Failed, mount.State, "failed");

        host.MountEnabled();
        T.Eq(MountState.Failed, mount.State, "MountEnabled does not retry a failure by itself");

        mount.Work = true;
        T.Check(host.Mount("throwing"), "enabling again");
        T.Eq(6, mount.Resources.Count, "indexes after the fix");
        T.Eq(MountState.Ready, mount.State, "ready");
    }

    [MountTest]
    public static void AMountThatDoesNotReportSuccessFails()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(SilentMount));
        var mount = (SilentMount)host.Get("silent")!;
        host.Mount("silent");
        var loaders = mount.Resources;
        T.Eq(0, loaders.Count, "nothing is exposed");
        T.Eq(MountState.Failed, mount.State, "failed");
        T.Check(!mount.IsMounted, "not mounted");
        T.Check(mount.Errors.Any(e => e.Contains("did not report success")), "says why");
        T.Eq(1, mount.ShutdownCalls, "shut down");
    }

    [MountTest]
    public static void PrepareAsyncReportsFailureWithoutThrowing()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(ThrowingMount), typeof(FakeMount));
        host.Mount("throwing");
        host.Mount("fake");
        T.Check(!host.Get("throwing")!.PrepareAsync().GetAwaiter().GetResult(), "a failing mount prepares as false");
        T.Check(host.Get("fake")!.PrepareAsync().GetAwaiter().GetResult(), "a working mount prepares as true");
        T.Check(host.Get("fake")!.PrepareAsync().GetAwaiter().GetResult(), "and again");
        host.Unmount("fake");
        T.Check(!host.Get("fake")!.PrepareAsync().GetAwaiter().GetResult(), "a disabled mount prepares as false");
    }

    [MountTest]
    public static void ALoaderThatThrowsYieldsNullAndTheNextTryWorks()
    {
        var host = new MountHost();
        host.Register(typeof(FlakyMount));
        host.Mount("flaky");
        var entry = host.Get("flaky")!.GetByPath("flaky.bin")!;
        FlakyLoader.Fail = true;
        T.Check(entry.GetOrCreate().GetAwaiter().GetResult() is null, "a loader that throws gives null");
        lock (Runner.Logged)
            T.Check(Runner.Logged.Any(l => l.Message.Contains("Exception when loading 'mount://flaky/flaky.bin'")), "and the exception is logged");
        FlakyLoader.Fail = false;
        T.Check(entry.GetOrCreate().GetAwaiter().GetResult() is "ok", "the next call loads again");
    }
}
