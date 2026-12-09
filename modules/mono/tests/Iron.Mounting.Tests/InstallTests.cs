using Iron.Mounting;

namespace Iron.Mounting.Tests;

internal static class InstallTests
{
    [MountTest]
    public static void ADirectoryFromSettingsIsAnInstall()
    {
        using var dir = new T.TempDir();
        var host = Fixture.HostFor(dir, typeof(FakeMount));
        T.Check(host.Get("fake")!.IsInstalled, "installed when the configured directory exists");
        T.Check(host.Get("fake")!.State == MountState.Disabled, "detecting a game does not enable it");
    }

    [MountTest]
    public static void AMissingDirectoryIsNotInstalled()
    {
        var host = new MountHost();
        host.GetSettings("fake").Path = Path.Combine(Path.GetTempPath(), "iron-mounting-does-not-exist-" + Guid.NewGuid().ToString("N"));
        host.Register(typeof(FakeMount));
        host.Register(typeof(MissingMount));
        T.Check(!host.Get("fake")!.IsInstalled, "a configured directory that does not exist is no install");
        T.Check(!host.Get("missing")!.IsInstalled, "no configured path is no install");
    }

    [MountTest]
    public static void ANotInstalledMountCannotBeMounted()
    {
        var host = new MountHost();
        host.Register(typeof(MissingMount));
        T.Check(!host.Mount("missing"), "Mount reports it did not enable");
        T.Check(!host.Get("missing")!.IsMounted, "still not mounted");
        T.Eq(MountState.Disabled, host.Get("missing")!.State, "state");
        T.Check(!host.Mount("no-such-mount"), "an unknown ident is not mounted either");

        host.SetEnabled("missing", true);
        T.Check(host.GetSettings("missing").Enabled == true, "the choice is recorded even though the game is missing");
        T.Check(!host.Get("missing")!.IsMounted, "but nothing is mounted");
    }

    [MountTest]
    public static void TheLocatorFindsAnAppAndAConfiguredPathWinsOverIt()
    {
        using var located = new T.TempDir();
        using var configured = new T.TempDir();
        located.File("from-locator.txt");
        configured.File("from-config.txt");

        var host = new MountHost { InstallLocator = new FixedLocator(new() { [AppMount.Id] = located.Path }) };
        host.Register(typeof(AppMount));
        var mount = (AppMount)host.Get("app")!;
        T.Check(mount.IsInstalled, "installed through the locator");
        T.Check(mount.Fs!.FileExists("from-locator.txt"), "the filesystem is rooted at the located directory");

        host.GetSettings("app").Path = configured.Path;
        host.Refresh("app");
        T.Check(mount.Fs!.FileExists("from-config.txt") && !mount.Fs.FileExists("from-locator.txt"), "a configured path wins");

        host.GetSettings("app").Path = null;
        host.InstallLocator = new FixedLocator(new());
        host.Refresh("app");
        T.Check(!mount.IsInstalled, "no longer installed once neither knows the game");
    }

    [MountTest]
    public static void SetPathDetectsTheGameAndEnabledMountsFollow()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = new MountHost();
        host.DefaultEnabled.Add("fake");
        host.Register(typeof(FakeMount));
        var mount = (FakeMount)host.Get("fake")!;
        T.Check(!mount.IsInstalled, "not installed yet");

        host.SetPath("fake", dir.Path);
        T.Check(mount.IsInstalled, "installed after its path is set");
        T.Check(mount.IsMounted, "and mounted, because the project enables it");
        T.Eq(6, mount.Resources.Count, "indexed");
        T.Eq(2, mount.InitializeCalls, "detected again");
    }

    [MountTest]
    public static void RefreshAfterTheGameWasRemovedUnmounts()
    {
        var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(FakeMount));
        host.Mount("fake");
        var mount = (FakeMount)host.Get("fake")!;
        _ = mount.Resources;
        T.Check(mount.IsMounted, "mounted");

        dir.Dispose();
        host.Refresh("fake");
        T.Check(!mount.IsInstalled, "not installed after the files are gone");
        T.Check(!mount.IsMounted, "so not mounted");
        T.Eq(1, mount.ShutdownCalls, "and shut down");
    }

    [MountTest]
    public static void LookupsDuringARefreshWaitForItAndFindTheResource()
    {
        // Issue 254: a lookup that landed between the refresh's shutdown and its new index found nothing in a mount that is
        // enabled before and after, so ResourceLoader.Exists (which asks the mount) said false for a resource that exists.
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(GatedMount));
        host.Mount("gated");
        var mount = (GatedMount)host.Get("gated")!;
        T.Check(mount.Exists("readme.txt"), "found before the refresh");

        var gate = new ManualResetEventSlim(false);
        GatedMount.Entered.Reset();
        GatedMount.Gate = gate;
        try
        {
            var refresh = Task.Run(() => host.Refresh("gated"));
            T.Check(GatedMount.Entered.Wait(10_000), "the refresh reached the detection");

            var exists = Task.Run(() => mount.Exists("readme.txt"));
            var count = Task.Run(() => mount.Resources.Count);
            var byPath = Task.Run(() => host.Get("gated")!.GetByPath("readme.txt") is not null);
            Thread.Sleep(200); // the lookups are now waiting, or (the bug) have already answered "nothing"
            gate.Set();
            T.Check(refresh.Wait(10_000), "refresh finished");
            T.Check(Task.WaitAll([exists, count, byPath], 10_000), "lookups finished");
            T.Check(exists.Result, "Exists during the refresh is true");
            T.Eq(6, count.Result, "resources during the refresh");
            T.Check(byPath.Result, "GetByPath during the refresh finds it");
        }
        finally
        {
            GatedMount.Gate = null;
        }
        T.Check(mount.IsMounted && mount.Exists("readme.txt"), "found after the refresh");
    }

    [MountTest]
    public static void LookupsStraddlingRefreshesNeverAnswerNothing()
    {
        // Issue 254, the narrow window: a query that started just before a refresh must not read the half-torn-down mount.
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(FakeMount));
        host.Mount("fake");
        var mount = (FakeMount)host.Get("fake")!;
        T.Check(mount.Exists("readme.txt"), "found before");

        var stop = false;
        var bad = 0;
        var reads = 0;
        var readers = Enumerable.Range(0, 3).Select(_ => Task.Run(() =>
        {
            // The sequence Mounts.GetLoader runs: the enabled state, then the entry.
            while (!Volatile.Read(ref stop))
                if (!mount.ReadConsistent(m => m.IsMounted && m.Exists("readme.txt")))
                    Interlocked.Increment(ref bad);
                else
                    Interlocked.Increment(ref reads);
        })).ToArray();
        // Keep refreshing until the readers have really run alongside them, and for at least a second.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var refreshes = 0;
        while (refreshes < 2000 || clock.ElapsedMilliseconds < 1000 || Volatile.Read(ref reads) < 20_000)
        {
            host.Refresh("fake");
            refreshes++;
            if (clock.ElapsedMilliseconds > 60_000) break;
        }
        Volatile.Write(ref stop, true);
        Task.WaitAll(readers);
        T.Eq(0, bad, $"false answers during refreshes ({reads} good reads, {refreshes} refreshes)");
        T.Check(reads >= 20_000, "the readers ran alongside the refreshes");
    }

    [MountTest]
    public static void RefreshNotifiesSubscribersAndShutsOldLoadersDown()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(FakeMount));
        host.Mount("fake");
        var mount = (FakeMount)host.Get("fake")!;
        var events = 0;
        host.StateChanged += m => { if (ReferenceEquals(m, mount)) Interlocked.Increment(ref events); };
        var before = mount.Resources.ToArray();
        host.Refresh("fake");
        T.Check(events >= 1, "a refresh raises a state event");
        T.Check(before.All(l => l.IsShutdown), "the old loaders were shut down");
        T.Check(mount.IsMounted && mount.Exists("readme.txt"), "still found after");
    }

    [MountTest]
    public static void RefreshPicksUpChangedFiles()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(FakeMount));
        host.Mount("fake");
        var mount = (FakeMount)host.Get("fake")!;
        T.Eq(6, mount.Resources.Count, "before");

        dir.File("extra/new.txt", "x");
        T.Eq(6, mount.Resources.Count, "the index does not change by itself");
        host.Refresh("fake");
        T.Check(mount.IsMounted, "still mounted");
        T.Eq(7, mount.Resources.Count, "refreshed");
        T.Check(mount.GetByPath("extra/new.txt") is not null, "the new file is there");
    }

    [MountTest]
    public static void SteamAppIdIsDataOnly()
    {
        using var dir = new T.TempDir();
        var host = Fixture.HostFor(dir, typeof(AppMount), typeof(FakeMount));
        var app = host.Get("app")!;
        T.Eq(AppMount.Id, app.SteamAppId!.Value, "app id");
        T.Eq($"https://store.steampowered.com/app/{AppMount.Id}", app.StoreUrl, "store link");
        T.Eq($"https://cdn.cloudflare.steamstatic.com/steam/apps/{AppMount.Id}/header.jpg", app.CapsuleUrl, "capsule art");
        T.Eq($"https://cdn.cloudflare.steamstatic.com/steam/apps/{AppMount.Id}/library_600x900.jpg", app.PortraitUrl, "portrait art");
        T.Eq($"https://cdn.cloudflare.steamstatic.com/steam/apps/{AppMount.Id}/library_hero.jpg", app.HeroUrl, "hero art");
        T.Eq($"https://cdn.cloudflare.steamstatic.com/steam/apps/{AppMount.Id}/logo.png", app.LogoUrl, "logo");

        var fake = host.Get("fake")!;
        T.Check(fake.SteamAppId is null && fake.StoreUrl is null && fake.CapsuleUrl is null && fake.PortraitUrl is null && fake.HeroUrl is null && fake.LogoUrl is null, "a mount without an app has no store data");
    }

    [MountTest]
    public static void TheFileSystemHandedToMountsStaysInsideTheGameDirectory()
    {
        using var outside = new T.TempDir();
        outside.File("secret.txt", "secret");
        using var dir = new T.TempDir();
        dir.File("a/b/file.txt", "inside");
        dir.File("a/other.bin", "x");
        var fs = new MountFileSystem(dir.Path);

        T.Check(fs.FileExists("a/b/file.txt") && fs.FileExists("a\\b\\file.txt") && fs.FileExists("/a/b/file.txt"), "separators and a leading slash");
        T.Eq("inside", fs.ReadAllText("a/b/file.txt"), "read");
        T.Eq(6L, fs.GetFileSize("a/b/file.txt") + 0, "size");
        T.Eq(-1L, fs.GetFileSize("nope"), "missing size");
        T.Check(fs.DirectoryExists("") && fs.DirectoryExists("a/b") && !fs.DirectoryExists("a/c"), "directories");
        T.Check(!fs.FileExists("../" + Path.GetFileName(outside.Path) + "/secret.txt"), ".. cannot leave the root");
        T.Check(!fs.FileExists(Path.Combine(outside.Path, "secret.txt")), "an absolute path cannot leave the root");
        T.Check(!fs.FileExists("a/../../x"), ".. in the middle cannot leave the root");
        T.Throws<FileNotFoundException>(() => fs.ReadAllBytes("../" + Path.GetFileName(outside.Path) + "/secret.txt"), "reading outside the root");
        T.SequenceEq(["a/b/file.txt", "a/other.bin"], fs.FindFile("", "*", recursive: true).OrderBy(f => f, StringComparer.Ordinal), "recursive find");
        T.SequenceEq(["a/other.bin"], fs.FindFile("a", "*.bin"), "pattern find, not recursive");
        T.SequenceEq(["a", "a/b"], fs.FindDirectory("", "*", recursive: true).OrderBy(f => f, StringComparer.Ordinal), "directories find");
        T.Check(!fs.FindFile("../..").Any(), "finding outside the root yields nothing");
        T.Eq("inside", System.Text.Encoding.UTF8.GetString(fs.ReadAllBytesAsync("a/b/file.txt").GetAwaiter().GetResult()), "async read");
    }

    [MountTest]
    public static void MountPathsParseAndBuild()
    {
        T.Eq("mount://rust/a/b.png", MountPaths.Make("rust", "\\a\\b.png/"), "make");
        T.Check(MountPaths.TryParse("mount://rust/a/b.png", out var ident, out var relative) && ident == "rust" && relative == "a/b.png", "parse");
        T.Check(MountPaths.TryParse("MOUNT://Rust//a\\b.png", out ident, out relative) && ident == "Rust" && relative == "a/b.png", "parse is lenient about case and separators");
        T.Check(!MountPaths.TryParse("mount://rust", out _, out _), "no path");
        T.Check(!MountPaths.TryParse("mount://rust/", out _, out _), "empty path");
        T.Check(!MountPaths.TryParse("mount:///a.png", out _, out _), "empty ident");
        T.Check(!MountPaths.TryParse("res://a.png", out _, out _), "another scheme");
        T.Check(!MountPaths.TryParse(null, out _, out _), "null");
        T.Check(MountPaths.IsMountPath("mount://x") && !MountPaths.IsMountPath("res://x"), "is mount path");
    }
}
