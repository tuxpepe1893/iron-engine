using System.Text.Json;
using Iron.Mounting;

namespace Iron.Mounting.Tests;

internal static class DropInTests
{
    // Builds a mounts/ folder the way a modder's package lands in it: mounts/<name>/DropInMount.dll and the mount's content.
    private static void Package(string mounts, string name, bool installed)
    {
        var folder = Path.Combine(mounts, name);
        Directory.CreateDirectory(Path.Combine(folder, "thumbs"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "DropInMount.dll"), Path.Combine(folder, "DropInMount.dll"));
        File.WriteAllText(Path.Combine(folder, "ThirdPartyNotices.txt"), "dropped in notices");
        File.WriteAllBytes(Path.Combine(folder, "libnative.dll"), [0x7f, 0x45, 0x4c, 0x46, 0, 0, 0, 0]);
        if (installed)
            File.WriteAllText(Path.Combine(folder, "game.txt"), "from the drop-in folder");
    }

    [MountTest]
    public static void ADropInAssemblyIsLoadedAndFollowsTheRulesOfBuiltInMounts()
    {
        using var dir = new T.TempDir();
        Package(dir.Path, "my-game", installed: true);
        Directory.CreateDirectory(Path.Combine(dir.Path, "empty-folder"));
        File.WriteAllText(Path.Combine(dir.Path, "loose.dll"), "not in a package folder");

        var host = new MountHost();
        host.DefaultEnabled.Add("dropin");
        var assemblies = host.LoadDropIns(dir.Path);
        T.Eq(1, assemblies.Count, "one mount assembly; the native library and the empty folder are skipped");
        T.Check(host.All.Count == 0, "loading does not register");

        foreach (var assembly in assemblies)
            host.RegisterTypes(assembly);
        host.MountEnabled();
        var mount = host.Get("dropin") ?? throw new TestFailure("the drop-in mount was not registered");
        T.Eq("Drop-in game", mount.Title, "title");
        T.Check(mount.IsInstalled, "installed: it found its content in its own folder");
        T.Check(mount.IsMounted, "mounted, because the project enables it, as for any mount");
        T.Eq("from the drop-in folder", Mounts_ReadText(mount, "game.txt"), "its content is served");
        T.Eq("dropped in notices", mount.ThirdPartyNotices, "the folder is the mount's project folder");
        T.Check(mount.ThumbsFileSystem is not null, "and holds its thumbs");
        T.Check(!ReferenceEquals(mount.GetType().Assembly, typeof(DropInTests).Assembly), "it is a separate assembly");
        T.Check(typeof(BaseGameMount).IsAssignableFrom(mount.GetType()) && mount.GetType().BaseType!.Assembly == typeof(BaseGameMount).Assembly, "built on the host's Iron.Mounting, not a copy");
    }

    private static string? Mounts_ReadText(BaseGameMount mount, string path) =>
        mount.GetByPath(path)?.GetOrCreate().GetAwaiter().GetResult() as string;

    [MountTest]
    public static void ADropInWithoutItsGameIsNotInstalled()
    {
        using var dir = new T.TempDir();
        Package(dir.Path, "a", installed: false);

        var host = new MountHost();
        host.DefaultEnabled.Add("dropin");
        foreach (var assembly in host.LoadDropIns(dir.Path))
            host.RegisterTypes(assembly);

        var mount = host.Get("dropin")!;
        T.Check(!mount.IsInstalled && !mount.IsMounted, "the folder has no game.txt");
    }

    [MountTest]
    public static void TwoPackagesWithOneAssemblyNameLoadOnlyTheFirst()
    {
        using var dir = new T.TempDir();
        Package(dir.Path, "a", installed: true);
        Package(dir.Path, "b", installed: false);

        var host = new MountHost();
        T.Eq(1, host.LoadDropIns(dir.Path).Count, "the second package is skipped");
        T.Eq(0, host.LoadDropIns(dir.Path).Count, "so is the same package found again");
    }

    [MountTest]
    public static void AMissingDropInFolderLoadsNothing()
    {
        var host = new MountHost();
        T.Eq(0, host.LoadDropIns(Path.Combine(Path.GetTempPath(), "no-mounts-" + Guid.NewGuid().ToString("N"))).Count, "no folder");
    }

    [MountTest]
    public static void TheCommandLineMountsUnmountsAndReports()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        using var settings = new T.TempDir();

        var host = new MountHost { SettingsPath = Path.Combine(settings.Path, "mounts.json") };
        host.Register(typeof(FakeMount));
        host.Register(typeof(MissingMount));
        host.SetPath("fake", dir.Path);

        var options = MountCommandLine.Parse(["--headless", "--mount=fake, missing,nope", "--mounts-thumbs=fake", "--mounts-thumbs-out=/tmp/out", "--mounts-list"]);
        T.Check(options.Any && options.Quits && options.List && !options.Save, "parsed");
        T.SequenceEq(["fake", "missing", "nope"], options.Mount, "comma separated idents");
        T.Eq("fake", options.Thumbs, "thumbs ident");
        T.Eq("/tmp/out", options.ThumbsOutput, "thumbs folder");
        T.Check(!MountCommandLine.Parse(["--headless", "res://main.tscn"]).Any, "no flag, nothing to do");

        var problems = options.Apply(host);
        T.Check(host.Get("fake")!.IsMounted, "--mount mounts it for this run");
        T.Check(host.GetSettings("fake").Enabled is null, "without remembering it");
        T.Eq(2, problems.Count, "the game that is not installed and the unknown mount are reported");

        var unmount = MountCommandLine.Parse(["--unmount=fake"]);
        T.Check(unmount.Apply(host).Count == 0 && !host.Get("fake")!.IsMounted, "--unmount");
        T.Check(!unmount.Quits, "mount and unmount alone keep the game running");

        MountCommandLine.Parse(["--mount=fake", "--mounts-save"]).Apply(host);
        T.Check(host.Get("fake")!.IsMounted && host.GetSettings("fake").Enabled == true, "--mounts-save remembers the choice");
        T.Check(File.ReadAllText(host.SettingsPath!).Contains("\"enabled\": true"), "in mounts.json");

        T.Check(MountCommandLine.Parse(["--unmount=gone", "--mounts-save"]).Apply(host).Count == 0, "--unmount with --mounts-save accepts a mount that is not loaded");
        T.Check(host.GetSettings("gone").Enabled == false, "and remembers it");
        T.Eq(1, MountCommandLine.Parse(["--mount=gone2", "--mounts-save"]).Apply(host).Count, "--mount of an unknown ident is still a problem");
        problems = MountCommandLine.Parse(["--mount=missing", "--mount=nope"]).Apply(host);

        var line = MountCommandLine.Report(host, problems);
        T.Check(line.StartsWith(MountCommandLine.ReportPrefix), "the report line");
        using var json = JsonDocument.Parse(line[MountCommandLine.ReportPrefix.Length..]);
        var mounts = json.RootElement.GetProperty("mounts").EnumerateArray().ToDictionary(m => m.GetProperty("ident").GetString()!);
        T.Check(mounts["fake"].GetProperty("mounted").GetBoolean() && mounts["fake"].GetProperty("installed").GetBoolean(), "fake is mounted");
        T.Check(!mounts["missing"].GetProperty("installed").GetBoolean(), "missing is not installed");
        T.Eq(2, json.RootElement.GetProperty("problems").GetArrayLength(), "problems");
    }
}
