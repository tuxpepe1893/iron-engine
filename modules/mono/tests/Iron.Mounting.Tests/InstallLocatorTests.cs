using System.Runtime.InteropServices;
using Iron.Mounting;

namespace Iron.Mounting.Tests;

internal static class InstallLocatorTests
{
    /// <summary>A mount sold on three stores: it asks for the game of each in turn.</summary>
    private sealed class StoreMount : DirectoryMount
    {
        public override string Ident => "stores";
        public override string Title => "Sold Everywhere";

        protected override void Initialize(InitializeContext context)
        {
            Fs = context.GetFileSystem(111) ?? context.GetFileSystem(InstallStore.Gog, "222") ?? context.GetFileSystem(InstallStore.Epic, "Sugar");
            IsInstalled = Fs is not null;
        }
    }

    private static string Dir(T.TempDir root, string relative)
    {
        var path = Path.GetFullPath(Path.Combine(root.Path, relative));
        Directory.CreateDirectory(path);
        return path;
    }

    private static string Quote(string path) => path.Replace("\\", "\\\\");

    private static void SteamApp(string library, long appId, string installDir, bool createGame = true)
    {
        var steamapps = Path.Combine(library, "steamapps");
        Directory.CreateDirectory(Path.Combine(steamapps, "common"));
        File.WriteAllText(Path.Combine(steamapps, $"appmanifest_{appId}.acf"),
            $"\"AppState\"\n{{\n\t\"appid\"\t\t\"{appId}\"\n\t\"StateFlags\"\t\t\"4\"\n\t\"installdir\"\t\t\"{installDir}\"\n}}\n");
        if (createGame)
            Directory.CreateDirectory(Path.Combine(steamapps, "common", installDir));
    }

    [MountTest]
    public static void VdfParsesSteamFilesTolerantly()
    {
        var vdf = Vdf.Parse("\uFEFF// a comment\n\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"D:\\\\Steam Library\"\n\t\t\"label\" \"say \\\"hi\\\"\"\n\t\t\"apps\" { \"252490\" \"123\" }\n\t}\n\t\"1\" \"E:\\\\Old\"\n\tbare value\n");
        var folders = vdf["libraryfolders"]!;
        T.Eq("D:\\Steam Library", folders["0"]!.GetString("path"), "an escaped Windows path");
        T.Eq("say \"hi\"", folders["0"]!.GetString("label"), "an escaped quote");
        T.Eq("123", folders["0"]!["apps"]!.GetString("252490"), "nested");
        T.Eq("E:\\Old", folders["1"]!.Value, "the old format has the path as the value");
        T.Eq("value", folders.GetString("bare"), "an unquoted key and value, with the closing braces missing");
        T.Eq("", Vdf.Parse("\"key\"").GetString("key"), "a key without a value");
        T.Check(Vdf.Parse("").Children.Count == 0 && Vdf.Parse("{ } }").Children.Count == 0, "nothing or garbage is no keys");
        T.Check(Vdf.ParseFile(Path.Combine(Path.GetTempPath(), "no-such-" + Guid.NewGuid().ToString("N") + ".vdf")) is null, "a missing file is null");
    }

    [MountTest]
    public static void SteamFindsAGameInAnyLibraryOfEveryDefaultRoot()
    {
        using var root = new T.TempDir();
        var home = Dir(root, "home");
        var native = Dir(root, "home/.local/share/Steam");
        var second = Dir(root, "disk2/SteamLibrary");
        var oldFormat = Dir(root, "disk3/OldLibrary");
        var flatpak = Dir(root, "home/.var/app/com.valvesoftware.Steam/.local/share/Steam");
        var snap = Dir(root, "home/snap/steam/common/.local/share/Steam");
        File.WriteAllText(Path.Combine(Dir(root, "home/.local/share/Steam/steamapps"), "libraryfolders.vdf"),
            $"\"libraryfolders\"\n{{\n\t\"0\"\n\t{{\n\t\t\"path\"\t\t\"{Quote(native)}\"\n\t}}\n\t\"1\"\n\t{{\n\t\t\"path\"\t\t\"{Quote(second)}\"\n\t}}\n\t\"2\" \"{Quote(oldFormat)}\"\n\t\"3\" {{ \"path\" \"{Quote(Path.Combine(root.Path, "gone"))}\" }}\n}}\n");
        SteamApp(native, 10, "Native Game");
        SteamApp(second, 252490, "Rust");
        SteamApp(oldFormat, 30, "Old Game");
        SteamApp(flatpak, 40, "Flatpak Game");
        SteamApp(snap, 50, "Snap Game");
        SteamApp(second, 60, "Removed", createGame: false);

        var locator = new SteamInstallLocator(new InstallEnvironment(OSPlatform.Linux, home));
        T.Eq(Path.Combine(native, "steamapps", "common", "Native Game"), locator.FindInstallPath(InstallStore.Steam, "10"), "the Steam directory is a library");
        T.Eq(Path.Combine(second, "steamapps", "common", "Rust"), locator.FindInstallPath(InstallStore.Steam, "252490"), "a library of libraryfolders.vdf");
        T.Eq(Path.Combine(oldFormat, "steamapps", "common", "Old Game"), locator.FindInstallPath(InstallStore.Steam, "30"), "a library of the old format");
        T.Eq(Path.Combine(flatpak, "steamapps", "common", "Flatpak Game"), locator.FindInstallPath(InstallStore.Steam, "40"), "Flatpak Steam");
        T.Eq(Path.Combine(snap, "steamapps", "common", "Snap Game"), locator.FindInstallPath(InstallStore.Steam, "50"), "Snap Steam");
        T.Check(locator.FindInstallPath(InstallStore.Steam, "60") is null, "a manifest whose game folder is gone is not installed");
        T.Check(locator.FindInstallPath(InstallStore.Steam, "999") is null, "an unknown app");
        T.Check(locator.FindInstallPath(InstallStore.Steam, "not a number") is null && locator.FindInstallPath(InstallStore.Gog, "10") is null, "other ids and stores are not Steam apps");

        SteamApp(second, 70, "..", createGame: false);
        T.Check(locator.FindInstallPath(InstallStore.Steam, "70") is null, "an installdir cannot leave the library");
    }

    [MountTest]
    public static void SteamDefaultRootsFollowThePlatform()
    {
        var mac = SteamInstallLocator.DefaultRoots(new InstallEnvironment(OSPlatform.OSX, "/Users/p"));
        T.SequenceEq(["/Users/p/Library/Application Support/Steam"], mac, "macOS");

        var windows = SteamInstallLocator.DefaultRoots(new InstallEnvironment(OSPlatform.Windows, "C:\\Users\\p", "C:\\Program Files (x86)", "C:\\Program Files", SteamPath: "D:\\Steam"));
        T.Eq("D:\\Steam", windows[0], "the registry's Steam path comes first");
        T.Check(windows.Count == 3 && windows[1].EndsWith("Steam") && windows[1].StartsWith("C:\\Program Files (x86)"), "then Program Files (x86) and Program Files");

        var linux = SteamInstallLocator.DefaultRoots(new InstallEnvironment(OSPlatform.Linux, "/home/p"));
        T.Check(linux.Any(p => p.Contains("com.valvesoftware.Steam")) && linux.Any(p => p.Contains("snap")) && linux.Any(p => p.EndsWith(Path.Combine(".local", "share", "Steam"))), "Linux: native, Flatpak and Snap");
    }

    [MountTest]
    public static void GogFindsTheFolderThatHoldsTheGameInfoFile()
    {
        using var root = new T.TempDir();
        var home = Dir(root, "home");
        File.WriteAllText(Path.Combine(Dir(root, "home/GOG Games/Some Game"), "goggame-1207658924.info"), "{\"gameId\":\"1207658924\"}");
        File.WriteAllText(Path.Combine(Dir(root, "home/Games/Heroic/Heroic Game"), "goggame-555.info"), "{}");
        Dir(root, "home/GOG Games/Not A Game");

        var locator = new GogInstallLocator(new InstallEnvironment(OSPlatform.Linux, home));
        T.Eq(Path.Combine(home, "GOG Games", "Some Game"), locator.FindInstallPath(InstallStore.Gog, "1207658924"), "GOG Games");
        T.Eq(Path.Combine(home, "Games", "Heroic", "Heroic Game"), locator.FindInstallPath(InstallStore.Gog, "555"), "Heroic's folder");
        T.Check(locator.FindInstallPath(InstallStore.Gog, "1") is null && locator.FindInstallPath(InstallStore.Steam, "555") is null, "unknown app, other store");

        var programFiles = Dir(root, "pf86");
        File.WriteAllText(Path.Combine(Dir(root, "pf86/GOG Galaxy/Games/Windows Game"), "goggame-77.info"), "{}");
        var windows = new GogInstallLocator(new InstallEnvironment(OSPlatform.Windows, root.Path, ProgramFilesX86: programFiles));
        T.Eq(Path.Combine(programFiles, "GOG Galaxy", "Games", "Windows Game"), windows.FindInstallPath(InstallStore.Gog, "77"), "GOG Galaxy's Games folder");
    }

    [MountTest]
    public static void EpicReadsTheLauncherManifestsAndLegendary()
    {
        using var root = new T.TempDir();
        var game = Dir(root, "games/Sugar Game");
        var other = Dir(root, "games/Other");
        var manifests = Dir(root, "ProgramData/Epic/EpicGamesLauncher/Data/Manifests");
        File.WriteAllText(Path.Combine(manifests, "A.item"), $"{{\"AppName\":\"Sugar\",\"CatalogItemId\":\"cat123\",\"InstallLocation\":\"{Quote(game)}\"}}");
        File.WriteAllText(Path.Combine(manifests, "B.item"), $"{{\"AppName\":\"Gone\",\"InstallLocation\":\"{Quote(Path.Combine(root.Path, "gone"))}\"}}");
        File.WriteAllText(Path.Combine(manifests, "C.item"), "{ half written");

        var windows = new EpicInstallLocator(new InstallEnvironment(OSPlatform.Windows, root.Path, ProgramData: Path.Combine(root.Path, "ProgramData")));
        T.Eq(game, windows.FindInstallPath(InstallStore.Epic, "Sugar"), "by AppName");
        T.Eq(game, windows.FindInstallPath(InstallStore.Epic, "CAT123"), "by CatalogItemId, ignoring case");
        T.Check(windows.FindInstallPath(InstallStore.Epic, "Gone") is null && windows.FindInstallPath(InstallStore.Epic, "Nope") is null, "a missing folder, an unknown app");

        var home = Dir(root, "home");
        Directory.CreateDirectory(Path.Combine(home, ".config", "legendary"));
        File.WriteAllText(Path.Combine(home, ".config", "legendary", "installed.json"), $"{{\"Fox\":{{\"app_name\":\"Fox\",\"install_path\":\"{Quote(other)}\"}}}}");
        var linux = new EpicInstallLocator(new InstallEnvironment(OSPlatform.Linux, home));
        T.Eq(other, linux.FindInstallPath(InstallStore.Epic, "fox"), "legendary's installed.json");
        T.Check(linux.FindInstallPath(InstallStore.Epic, "Sugar") is null, "Linux has no launcher manifests");
    }

    [MountTest]
    public static void AMountFindsItsGameOnAnyStoreAndAConfiguredPathStillWins()
    {
        using var root = new T.TempDir();
        using var configured = new T.TempDir();
        var home = Dir(root, "home");
        var steam = Dir(root, "home/.local/share/Steam");
        SteamApp(steam, 111, "Steam Edition");
        File.WriteAllText(Path.Combine(Dir(root, "home/GOG Games/Gog Edition"), "goggame-222.info"), "{}");
        configured.File("configured.txt");

        var environment = new InstallEnvironment(OSPlatform.Linux, home);
        var host = new MountHost { InstallLocator = InstallLocators.Create(environment) };
        host.Register(typeof(StoreMount));
        var mount = (StoreMount)host.Get("stores")!;
        T.Check(mount.IsInstalled && mount.Fs!.RootPath.EndsWith("Steam Edition"), "Steam is asked first");

        Directory.Delete(Path.Combine(steam, "steamapps", "common", "Steam Edition"));
        host.Refresh("stores");
        T.Check(mount.IsInstalled && mount.Fs!.RootPath.EndsWith("Gog Edition"), "then GOG");

        Directory.Delete(Path.Combine(home, "GOG Games", "Gog Edition"), recursive: true);
        host.Refresh("stores");
        T.Check(!mount.IsInstalled, "not installed once no store knows it");

        host.GetSettings("stores").Path = configured.Path;
        Directory.CreateDirectory(Path.Combine(steam, "steamapps", "common", "Steam Edition"));
        host.Refresh("stores");
        T.Check(mount.IsInstalled && mount.Fs!.FileExists("configured.txt"), "the mounts.json path wins over every store");
    }
}
