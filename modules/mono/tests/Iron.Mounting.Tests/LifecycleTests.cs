using Iron.Mounting;

namespace Iron.Mounting.Tests;

internal static class LifecycleTests
{
    [MountTest]
    public static void MountingIsLazyAndIndexesOnFirstUse()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(FakeMount));
        var mount = (FakeMount)host.Get("fake")!;
        T.Eq(MountState.Disabled, mount.State, "before");
        T.Check(!mount.IsMounted, "not mounted before");

        T.Check(host.Mount("fake"), "mount");
        T.Eq(MountState.Pending, mount.State, "enabled but not indexed");
        T.Check(mount.IsMounted, "IsMounted reports the enabled state");
        T.Eq(0, mount.MountCalls, "nothing indexed yet");

        T.Eq(6, mount.Resources.Count, "first use indexes");
        T.Eq(MountState.Ready, mount.State, "ready");
        T.Eq(1, mount.MountCalls, "indexed once");
        _ = mount.GetAll(ResourceType.Texture);
        _ = mount.RootFolder;
        T.Eq(1, mount.MountCalls, "later uses do not index again");

        T.Check(host.Mount("fake"), "mounting a mounted mount is fine");
        T.Eq(1, mount.MountCalls, "and does not index again");
    }

    [MountTest]
    public static void UnmountReleasesEverythingAndRemountReindexes()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(FakeMount));
        var mount = (FakeMount)host.Get("fake")!;
        host.Mount("fake");
        var loaders = mount.Resources.Cast<FileLoader>().ToArray();
        var folder = mount.RootFolder;
        T.Check(folder is not null, "root folder while mounted");

        host.Unmount("fake");
        T.Check(!mount.IsMounted, "unmounted");
        T.Eq(MountState.Disabled, mount.State, "disabled");
        T.Eq(1, mount.ShutdownCalls, "Shutdown ran once");
        T.Check(loaders.All(l => l.WasShutdown && l.IsShutdown), "every loader was shut down");
        T.Eq(0, mount.Resources.Count, "no resources while disabled");
        T.Check(mount.GetByPath("readme.txt") is null, "no lookups while disabled");
        T.Check(mount.RootFolder is null, "no folders while disabled");
        T.Eq(1, mount.MountCalls, "reading while disabled does not index");

        host.Unmount("fake");
        T.Eq(1, mount.ShutdownCalls, "unmounting twice shuts down once");

        host.Mount("fake");
        T.Eq(6, mount.Resources.Count, "remounted");
        T.Eq(2, mount.MountCalls, "indexed again");
        T.Check(!ReferenceEquals(loaders[0], mount.GetByPath(loaders[0].RelativePath)), "with fresh loaders");
    }

    [MountTest]
    public static void UnmountingAMountThatWasNeverIndexedDoesNotShutDownTheGame()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(FakeMount));
        var mount = (FakeMount)host.Get("fake")!;
        host.Mount("fake");
        host.Unmount("fake");
        T.Eq(0, mount.ShutdownCalls, "Shutdown only follows a Mount that began");
        T.Eq(0, mount.MountCalls, "and nothing was indexed");
    }

    [MountTest]
    public static void ListenersAndEventsSeeEnableAndDisable()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(FakeMount), typeof(ThrowingMount));
        var listener = new RecordingListener();
        host.AddListener(listener);
        var changes = new List<string>();
        host.StateChanged += m => { lock (changes) changes.Add(m.Ident + ":" + m.State); };

        host.Mount("fake");
        _ = host.Get("fake")!.Resources;
        host.Unmount("fake");
        T.SequenceEq(["enabled:fake", "disabled:fake"], listener.Events, "listener events");
        T.SequenceEq(["fake:Pending", "fake:Disabled"], changes, "state changes");

        host.RemoveListener(listener);
        host.Mount("fake");
        T.Eq(2, listener.Events.Count, "a removed listener hears nothing");
        host.Unmount("fake");
    }

    [MountTest]
    public static void AFailingListenerDoesNotBreakMounting()
    {
        using var dir = new T.TempDir();
        var host = Fixture.HostFor(dir, typeof(FakeMount));
        host.AddListener(new ThrowingListener());
        var good = new RecordingListener();
        host.AddListener(good);
        host.StateChanged += _ => throw new InvalidOperationException("handler");

        T.Check(host.Mount("fake"), "mounting still works");
        T.SequenceEq(["enabled:fake"], good.Events, "the other listener still hears about it");
    }

    private sealed class ThrowingListener : IMountEvents
    {
        public void OnMountEnabled(BaseGameMount source) => throw new InvalidOperationException("listener");
    }

    [MountTest]
    public static void MountEnabledFollowsTheEnabledPolicy()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(FakeMount), typeof(AppMount), typeof(SilentMount), typeof(SlowMount));
        host.DefaultEnabled.Add("fake");
        host.GetSettings("app").Enabled = true;
        host.GetSettings("silent").Enabled = false;
        host.DefaultEnabled.Add("silent");

        host.MountEnabled();
        T.Check(host.Get("fake")!.IsMounted, "enabled by the project default");
        T.Check(host.Get("app")!.IsMounted, "enabled by the player");
        T.Check(!host.Get("silent")!.IsMounted, "the player's no beats the project default");
        T.Check(!host.Get("slow")!.IsMounted, "not asked for by anyone");

        host.EnableInstalledByDefault = true;
        host.MountEnabled();
        T.Check(host.Get("slow")!.IsMounted, "everything installed is enabled with EnableInstalledByDefault");
        T.Check(!host.Get("silent")!.IsMounted, "except what the player turned off");
    }

    [MountTest]
    public static void SetEnabledMountsUnmountsAndRemembers()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(FakeMount));
        var settingsPath = Path.Combine(dir.Path, "config", "mounts.json");
        host.SettingsPath = settingsPath;

        host.SetEnabled("fake", true);
        T.Check(host.Get("fake")!.IsMounted, "mounted");
        T.Check(File.Exists(settingsPath), "the choice was saved");

        host.SetEnabled("fake", false);
        T.Check(!host.Get("fake")!.IsMounted, "unmounted");
        T.Eq(false, host.GetSettings("fake").Enabled, "recorded");
        host.MountEnabled();
        T.Check(!host.Get("fake")!.IsMounted, "MountEnabled respects it");
    }

    [MountTest]
    public static void DisposeShutsEverythingDown()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(FakeMount), typeof(SlowMount));
        host.Mount("fake");
        host.Mount("slow");
        var fake = (FakeMount)host.Get("fake")!;
        var slow = (SlowMount)host.Get("slow")!;
        _ = fake.Resources;
        _ = slow.Resources;
        host.Dispose();
        T.Check(!fake.IsMounted && !slow.IsMounted, "unmounted");
        T.Eq(1, fake.ShutdownCalls, "shut down");
        T.Eq(0, host.All.Count, "no mounts left");
    }

    [MountTest]
    public static void ContextsStopWorkingWhenMountReturns()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(LeakyMount));
        host.Mount("leaky");
        var mount = (LeakyMount)host.Get("leaky")!;
        T.Eq(1, mount.Resources.Count, "indexed");
        T.Throws<InvalidOperationException>(() => mount.Leaked!.Add(ResourceType.Binary, "late.bin", new FileLoader(mount.Fs!, "readme.txt")), "adding after indexing");
        T.Eq(1, mount.Resources.Count, "nothing was added");
    }
}
