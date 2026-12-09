using System.Text.Json;
using Iron.Mounting;

namespace Iron.Mounting.Tests;

internal static class SettingsTests
{
    [MountTest]
    public static void SettingsRoundTripThroughTheFile()
    {
        using var dir = new T.TempDir();
        var path = Path.Combine(dir.Path, "user", "mounts.json");
        var host = new MountHost { SettingsPath = path };
        host.GetSettings("rust").Enabled = true;
        host.GetSettings("rust").Path = "/games/rust";
        host.GetSettings("hl2").Enabled = false;
        host.GetSettings("quiet");
        host.SaveSettings();

        var loaded = new MountHost { SettingsPath = path };
        loaded.LoadSettings();
        T.Eq(true, loaded.GetSettings("rust").Enabled, "enabled");
        T.Eq("/games/rust", loaded.GetSettings("rust").Path, "path");
        T.Eq(false, loaded.GetSettings("hl2").Enabled, "disabled is not unset");
        T.Check(loaded.GetSettings("hl2").Path is null, "no path");
        T.Check(!loaded.Settings.ContainsKey("quiet") || loaded.Settings["quiet"].Enabled is null, "an entry that says nothing stays unset");
        T.Check(loaded.GetSettings("RUST") == loaded.GetSettings("rust"), "idents are case-insensitive");
    }

    [MountTest]
    public static void TheShapesOfSboxConfigFilesAreRead()
    {
        // s&box's config/mounts.json: a flat object by ident with PascalCase names, and before that a list of idents.
        using var dir = new T.TempDir();
        var flat = dir.File("flat.json", "{ \"rust\": { \"Enabled\": true, \"Path\": \"/srv/rust\" }, \"hl2\": { \"Enabled\": false }, \"junk\": 5 }");
        var settings = MountSettingsFile.Load(flat);
        T.Eq(true, settings["rust"].Enabled, "flat enabled");
        T.Eq("/srv/rust", settings["rust"].Path, "flat path");
        T.Eq(false, settings["hl2"].Enabled, "flat disabled");
        T.Check(!settings.ContainsKey("junk"), "entries that are not objects are skipped");

        var list = MountSettingsFile.Load(dir.File("list.json", "[\"rust\", \"\", \"hl2\"]"));
        T.SequenceEq(["hl2", "rust"], list.Keys.OrderBy(k => k, StringComparer.Ordinal), "idents of the list");
        T.Check(list.Values.All(v => v.Enabled == true), "the list enables them");

        var saved = dir.File("saved.json");
        MountSettingsFile.Save(saved, flat is null ? [] : settings);
        T.Eq(true, MountSettingsFile.Load(saved)["rust"].Enabled, "saved in Iron's shape and read back");
        T.Check(File.ReadAllText(saved).Contains("\"mounts\""), "written in Iron's shape");
    }

    [MountTest]
    public static void TheFileHasTheDocumentedShape()
    {
        using var dir = new T.TempDir();
        var path = Path.Combine(dir.Path, "mounts.json");
        MountSettingsFile.Save(path, new Dictionary<string, MountSettings>
        {
            ["rust"] = new() { Enabled = true, Path = "/games/rust" },
            ["hl2"] = new() { Enabled = false },
            ["unset"] = new(),
        });

        using var json = JsonDocument.Parse(File.ReadAllText(path));
        var mounts = json.RootElement.GetProperty("mounts");
        T.Eq(true, mounts.GetProperty("rust").GetProperty("enabled").GetBoolean(), "rust enabled");
        T.Eq("/games/rust", mounts.GetProperty("rust").GetProperty("path").GetString(), "rust path");
        T.Eq(false, mounts.GetProperty("hl2").GetProperty("enabled").GetBoolean(), "hl2 enabled");
        T.Check(!mounts.GetProperty("hl2").TryGetProperty("path", out _), "no null path is written");
        T.Check(!mounts.TryGetProperty("unset", out _), "entries that say nothing are not written");

        File.WriteAllText(path, """{ "mounts": { "Rust": { "enabled": true, "path": "x" }, "bad": null, "": { "enabled": true } } }""");
        var loaded = MountSettingsFile.Load(path);
        T.Eq(1, loaded.Count, "null and empty-ident entries are dropped");
        T.Eq(true, loaded["rust"].Enabled, "the file's case does not matter");
    }

    [MountTest]
    public static void EntriesOfMountsThatAreNotLoadedSurvive()
    {
        using var dir = new T.TempDir();
        var path = Path.Combine(dir.Path, "mounts.json");
        File.WriteAllText(path, """{ "mounts": { "gone": { "enabled": true, "path": "/old" }, "fake": { "enabled": false } } }""");

        var host = new MountHost { SettingsPath = path };
        host.LoadSettings();
        host.Register(typeof(FakeMount));
        T.Eq(false, host.Get("fake")!.Config.Enabled, "a mount loaded later sees its entry");
        host.SetEnabled("fake", true);

        var loaded = MountSettingsFile.Load(path);
        T.Eq(true, loaded["gone"].Enabled, "the entry of a mount that is not loaded is kept");
        T.Eq("/old", loaded["gone"].Path, "with its path");
        T.Eq(true, loaded["fake"].Enabled, "the change was saved");
    }

    [MountTest]
    public static void LoadingUpdatesEntriesThatMountsAlreadyHold()
    {
        using var dir = new T.TempDir();
        var path = Path.Combine(dir.Path, "mounts.json");
        var host = new MountHost();
        host.Register(typeof(FakeMount));
        var config = host.Get("fake")!.Config;
        T.Check(ReferenceEquals(config, host.GetSettings("fake")), "a mount holds its own entry");

        File.WriteAllText(path, """{ "mounts": { "fake": { "enabled": true, "path": "/new" } } }""");
        host.LoadSettings(path);
        T.Check(config.Enabled == true && config.Path == "/new", "the mount's entry changed in place");
    }

    [MountTest]
    public static void AMissingOrBrokenFileIsNoSettings()
    {
        using var dir = new T.TempDir();
        T.Eq(0, MountSettingsFile.Load(Path.Combine(dir.Path, "nope.json")).Count, "missing");

        foreach (var (name, content) in new[] { ("garbage.json", "this is not json"), ("truncated.json", """{ "mounts": { "a": { "enabled": tr"""), ("wrongtype.json", """{ "mounts": { "a": { "enabled": "yes" } } }"""), ("empty.json", "") })
        {
            var path = Path.Combine(dir.Path, name);
            File.WriteAllText(path, content);
            lock (Runner.Logged) Runner.Logged.Clear();
            T.Eq(0, MountSettingsFile.Load(path).Count, name + " yields no settings");
            lock (Runner.Logged)
                T.Check(Runner.Logged.Any(l => l.Level == MountLogLevel.Warning && l.Message.Contains(name)), name + " is logged");
            T.Eq(content, File.ReadAllText(path), name + " is left alone");
        }

        var host = new MountHost();
        host.LoadSettings(Path.Combine(dir.Path, "garbage.json"));
        host.Register(typeof(FakeMount));
        T.Check(host.Get("fake")!.Config.Enabled is null, "a broken file leaves everything unset");
    }

    [MountTest]
    public static void SavingReplacesTheFileAtomically()
    {
        using var dir = new T.TempDir();
        var path = Path.Combine(dir.Path, "mounts.json");
        File.WriteAllText(path, "old");
        MountSettingsFile.Save(path, new Dictionary<string, MountSettings> { ["a"] = new() { Enabled = true } });
        T.Check(File.ReadAllText(path).Contains("\"a\""), "replaced");
        T.SequenceEq([path], Directory.GetFiles(dir.Path), "no temporary files are left behind");

        var host = new MountHost { SettingsPath = path };
        Parallel.For(0, 16, i => { host.GetSettings("m" + (i % 4)).Enabled = i % 2 == 0; host.SaveSettings(); });
        T.Check(MountSettingsFile.Load(path).Count > 0, "concurrent saves leave a readable file");
        T.SequenceEq([path], Directory.GetFiles(dir.Path), "and no temporary files");
    }

    [MountTest]
    public static void TheEnabledPolicyOrdersPlayerThenProjectThenDefault()
    {
        var host = new MountHost();
        host.Register(typeof(FakeMount));
        var mount = host.Get("fake")!;
        T.Check(!host.IsEnabled(mount), "nothing says so: off");

        host.DefaultEnabled.Add("FAKE");
        T.Check(host.IsEnabled(mount), "the project default turns it on, ignoring case");

        host.GetSettings("fake").Enabled = false;
        T.Check(!host.IsEnabled(mount), "the player's no wins");

        host.GetSettings("fake").Enabled = null;
        host.DefaultEnabled.Clear();
        host.EnableInstalledByDefault = true;
        T.Check(host.IsEnabled(mount), "everything is on with EnableInstalledByDefault");

        host.GetSettings("fake").Enabled = true;
        host.EnableInstalledByDefault = false;
        T.Check(host.IsEnabled(mount), "the player's yes wins");
    }
}
