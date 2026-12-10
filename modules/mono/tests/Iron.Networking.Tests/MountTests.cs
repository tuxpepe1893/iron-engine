namespace Iron.Networking.Tests;

internal static partial class SessionTests
{
    public static void RunMountTests()
    {
        try
        {
            HostNamesItsMountsAndClientsCheckThem();
            TheGameDecidesWhatMissingMountsMean();
            MountRequirementsFollowTheHost();
            MountRequirementsSurviveMigration();
        }
        finally
        {
            NetworkMounts.Decide = null;
            NetworkMounts.Missing = Array.Empty<MissingMount>();
            foreach (var ident in NetworkMounts.Pending.ToList())
                NetworkMounts.Remove(ident);
        }
    }

    private const string MountScene = "res://maps/hl.tscn";

    private static Machine MountHost(Lan lan)
    {
        var host = lan.Add("host");
        host.World.CurrentScenePath = MountScene;
        host.World.Files[MountScene] = new byte[] { 1 };
        host.World.SceneMountIdents[MountScene] = new[] { "hl2" };
        host.World.InstalledMounts["hl2"] = "build-7";
        host.World.InstalledMounts["cs"] = "";
        NetworkMounts.Require("cs");
        host.Run(() => host.System.StartHost(new LobbyConfig { Port = 7000, Name = "mounts" }));
        return host;
    }

    private static Machine MountClient(Lan lan, string name, Action<TestWorld> setup)
    {
        var client = lan.Add(name);
        client.World.Files[MountScene] = new byte[] { 1 };
        setup(client.World);
        client.Run(() => client.System.StartClient("loopback:7000"));
        lan.Pump(0.3);
        return client;
    }

    public static void HostNamesItsMountsAndClientsCheckThem()
    {
        var lan = new Lan();
        var host = MountHost(lan);
        Check(host.Run(() => NetworkMounts.Required.OrderBy(i => i).SequenceEqual(new[] { "cs", "hl2" })), "the host requires the mounts its scene uses and the ones the game added");
        Check(host.System.GetTable(NetworkSystem.MountsTable).GetString("hl2") == "build-7" && host.System.GetTable(NetworkSystem.MountsTable).GetString("cs") == "", "the table names each mount with the host's version");

        var owner = MountClient(lan, "owner", w =>
        {
            w.InstalledMounts["hl2"] = "build-7";
            w.InstalledMounts["cs"] = "";
        });
        Check(Joined(owner) && owner.World.EnabledMounts.SetEquals(new[] { "hl2", "cs" }), "a client that has the games mounts them");
        Check(owner.World.SceneLoads.Count == 1 && owner.System.GetTable(NetworkSystem.MountsTable).GetString("hl2") == "build-7", "it loads the host's scene and sees the host's version");
        Check(NetworkMounts.Missing.Count == 0 && !owner.World.Logs.Any(l => l.Contains("mounts this machine cannot use")), "nothing is reported when nothing is missing");

        var without = MountClient(lan, "without", w => w.InstalledMounts["cs"] = "");
        Check(Joined(without), "a client without a game continues by default");
        Check(without.World.SceneLoads.Count == 1, "and loads the host's scene (with placeholders)");
        Check(without.World.EnabledMounts.SetEquals(new[] { "cs" }), "it still mounts the games it has");
        var report = without.World.Logs.Single(l => l.Contains("mounts this machine cannot use"));
        Check(report.Contains("'hl2' is not installed") && !report.Contains("'cs'"), $"the warning names the missing mount only: {report}");
        Check(NetworkMounts.Missing.Single() == new MissingMount("hl2", "build-7", null, MissingMountReason.NotInstalled), "Missing lists it");
        Pass("host names its mounts, clients mount what they have and warn about the rest");
    }

    public static void TheGameDecidesWhatMissingMountsMean()
    {
        var lan = new Lan();
        MountHost(lan);

        IReadOnlyList<MissingMount>? asked = null;
        NetworkMounts.Decide = missing => { asked = missing; return false; };
        var refused = MountClient(lan, "refused", w => w.InstalledMounts["cs"] = "");
        Check(!Joined(refused) && refused.Ended.Count == 1 && refused.Ended[0].Contains("'hl2' is not installed"), $"the game can refuse a client without the mount: {string.Join(";", refused.Ended)}");
        Check(asked is { Count: 1 } && asked[0].Ident == "hl2", "the game is asked about the missing mounts");
        Check(refused.World.SceneLoads.Count == 0, "a refused client never loads the scene");

        NetworkMounts.Decide = missing => missing.All(m => m.Reason == MissingMountReason.VersionMismatch);
        var old = MountClient(lan, "old", w =>
        {
            w.InstalledMounts["hl2"] = "build-3";
            w.InstalledMounts["cs"] = "";
        });
        Check(Joined(old) && NetworkMounts.Missing.Single() == new MissingMount("hl2", "build-7", "build-3", MissingMountReason.VersionMismatch), "another version is reported, and the game may accept it");
        Check(old.World.EnabledMounts.Contains("hl2"), "a mount in another version is still mounted");

        var broken = MountClient(lan, "broken", w =>
        {
            w.InstalledMounts["hl2"] = "build-7";
            w.InstalledMounts["cs"] = "";
            w.BrokenMounts.Add("hl2");
        });
        Check(!Joined(broken) && NetworkMounts.Missing.Single().Reason == MissingMountReason.FailedToMount, "an installed mount that cannot be enabled is missing");

        NetworkMounts.Decide = _ => throw new InvalidOperationException("game bug");
        var thrown = MountClient(lan, "thrown", w => w.InstalledMounts["cs"] = "");
        Check(Joined(thrown) && thrown.World.Logs.Any(l => l.Contains("NetworkMounts.Decide threw")), "a throwing callback is logged and the client continues");
        Pass("the game decides what missing mounts mean");
    }

    public static void MountRequirementsFollowTheHost()
    {
        var lan = new Lan();
        var host = MountHost(lan);
        var first = MountClient(lan, "first", w => w.InstalledMounts["cs"] = "");
        Check(first.System.GetTable(NetworkSystem.MountsTable).Entries.Keys.Order().SequenceEqual(new[] { "cs", "hl2" }), "the first client is told about both mounts");

        // The host changes level and drops a requirement: clients that join later are told what is current.
        host.World.CurrentScenePath = "res://maps/plain.tscn";
        NetworkMounts.Remove("cs");
        var second = MountClient(lan, "second", w => { });
        Check(host.System.GetTable(NetworkSystem.MountsTable).Entries.Count == 0 && NetworkMounts.Missing.Count == 0, "a scene without mounts publishes none");
        Check(Joined(second) && second.World.EnabledMounts.Count == 0, "and a client without the games is not bothered");

        Pass("mount requirements follow the host's scene and requirements");
    }

    public static void MountRequirementsSurviveMigration()
    {
        var lan = new Lan();
        var host = MountHost(lan);
        var alice = MountClient(lan, "alice", w => { w.InstalledMounts["hl2"] = "build-7"; w.InstalledMounts["cs"] = ""; });
        var bob = MountClient(lan, "bob", w => { w.InstalledMounts["hl2"] = "build-7"; w.InstalledMounts["cs"] = ""; });
        foreach (var ident in NetworkMounts.Pending.ToList())
            NetworkMounts.Remove(ident);
        NetworkMounts.Require("cs");
        alice.World.CurrentScenePath = MountScene;
        alice.World.SceneMountIdents[MountScene] = new[] { "hl2" };
        host.Run(() => host.System.Disconnect());
        Check(lan.PumpUntil(() => alice.Run(() => Networking.IsHost) && bob.Run(() => Connection.Host?.Name == "alice"), 20), "alice becomes host");
        var third = MountClient(lan, "third", w => { });
        Check(alice.System.GetTable(NetworkSystem.MountsTable).Entries.Keys.Order().SequenceEqual(new[] { "cs", "hl2" }) && NetworkMounts.Missing.Count == 2,
            "the new host keeps telling joiners which mounts the game needs");

        // What the new host's scene used is found again, not kept: a level without it drops it, and a differently cased
        // Require does not list the mount twice.
        alice.World.CurrentScenePath = "res://maps/plain.tscn";
        NetworkMounts.Require("CS");
        MountClient(lan, "fourth", w => { });
        Check(alice.System.GetTable(NetworkSystem.MountsTable).Entries.Keys.SequenceEqual(new[] { "cs" }),
            "mounts only the old scene used are not kept after the scene changes, and idents differing in case are one mount");
        Pass("a new host keeps requiring the mounts of the previous one");
    }
}
