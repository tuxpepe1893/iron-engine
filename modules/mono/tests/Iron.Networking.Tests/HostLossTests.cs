using Iron.Networking;

namespace Iron.Networking.Tests;

internal static partial class SessionTests
{
    /// <summary>The machine's process dies: it stops ticking and its transport goes away.</summary>
    private static void Crash(Lan lan, Machine machine, bool notifyPeers)
    {
        lan.Network.Crash(machine.System.Transport!, notifyPeers);
        lan.Machines.Remove(machine);
    }

    private static void DumpLogs(Lan lan)
    {
        foreach (var m in lan.Machines)
            foreach (var log in m.World.Logs) Console.WriteLine($"  [{m.Name}] {log}");
    }

    /// <summary>host, then alice, bob and carol, each with their own migration port; a few objects with state.</summary>
    private static (Lan Lan, Machine Host, Machine A, Machine B, Machine C) CrashSetup(LobbyConfig? config = null)
    {
        var lan = new Lan();
        // Recovering from a lost host needs the successors' addresses, which a lobby only shares when it opts in.
        var host = lan.Host(config: config ?? new LobbyConfig { Port = 7000, Name = "test lobby", ShareAddressesForHostMigration = true });
        var a = lan.Join("alice", migrationPort: 7001);
        var b = lan.Join("bob", migrationPort: 7002);
        var c = lan.Join("carol", migrationPort: 7003);
        var hostOwned = SpawnPlayer(host, "HostThing", new NetworkSpawnOptions { OrphanedMode = NetworkOrphaned.Host });
        var hostDoomed = SpawnPlayer(host, "HostDoomed", new NetworkSpawnOptions { OrphanedMode = NetworkOrphaned.Destroy });
        var aliceOwned = SpawnPlayer(a, "AliceThing");
        var bobOwned = SpawnPlayer(b, "BobThing");
        lan.Pump(0.3);
        hostOwned.Score = 5;
        hostOwned.Health = 40;
        aliceOwned.Health = 77;
        bobOwned.Health = 66;
        lan.Pump(0.5);
        _ = hostDoomed;
        return (lan, host, a, b, c);
    }

    private static void CheckMigratedTo(Lan lan, Machine newHost, string what, params Machine[] others)
    {
        Check(newHost.Run(() => Networking.IsHost) && newHost.Run(() => Networking.IsActive), $"{what}: {newHost.Name} is the new host");
        Check(newHost.Listener.Events.Contains("becamehost:host"), $"{what}: OnBecameHost on {newHost.Name}");
        foreach (var other in others)
        {
            Check(other.Run(() => Connection.Host?.Name) == newHost.Name, $"{what}: {other.Name} follows {newHost.Name}");
            Check(other.Listener.Events.Contains($"hostchanged:host->{newHost.Name}"), $"{what}: OnHostChanged on {other.Name}: {string.Join(";", other.Listener.Events)}");
            Check(other.Ended.Count == 0, $"{what}: {other.Name}'s session goes on");
            var thing = Find(other, "HostThing");
            Check(thing != null && thing.Score == 5 && thing.Health == 40, $"{what}: the lost host's objects keep their last state on {other.Name}");
            Check(other.ObjectOf(thing!)!.Owner?.Name == newHost.Name, $"{what}: orphaned (Host mode) objects go to the new host");
            Check(Find(other, "HostDoomed") == null, $"{what}: orphaned (Destroy mode) objects are destroyed");
            Check(other.Run(() => Connection.All.All(conn => conn.Name != "host")), $"{what}: the lost host is gone from {other.Name}'s connections");
        }
    }

    public static void SlowPacketHandlerDoesNotLoseHost()
    {
        var lan = new Lan();
        var host = lan.Host(config: new LobbyConfig { Port = 7000, DestroyWhenHostLeaves = true });
        var client = lan.Join("alice");
        var timeout = Networking.HostTimeout;
        Check(timeout == 10, "normal sessions use the default host timeout");
        bool received = false;
        using var handler = Networking.AddMessageHandler<Beep>((_, _) =>
        {
            received = true;
            // Simulate blocking client code during dispatch without sleeping in the test.
            lan.Clock.Now += timeout + 1;
        });
        foreach (bool treePoll in new[] { false, true })
        {
            received = false;
            host.Run(() => Connection.All.First(c => c.Name == "alice").SendMessage(new Beep(1, 0)));
            if (treePoll)
                client.System.Transport!.Poll(); // SceneTree polls before the process-frame callback.
            client.System.Tick();
            Check(received, "the slow handler ran");
            Check(client.Ended.Count == 0, "handling a host packet is not host silence");
            host.System.Tick();
            client.System.Tick();
            Check(client.Run(() => Networking.IsActive), "the client can receive the next heartbeat");
        }
        Crash(lan, host, notifyPeers: false);
        lan.Step(timeout + 0.1);
        Check(client.Ended.SequenceEqual(new[] { "The host timed out" }), "real silence still ends the session");
        Pass("a slow client message handler does not trigger false host loss");
    }

    public static void HostCrashMigratesAfterTimeout()
    {
        Networking.HostTimeout = 2;
        try
        {
            var (lan, host, a, b, c) = CrashSetup();
            Check(a.Run(() => Networking.IsHostMigrationEnabled), "clients know migration is possible");
            Check(b.Run(() => Connection.All.First(x => x.Name == "alice").Info.Address) == "127.0.0.1", "clients learn each other's address for migration");
            Crash(lan, host, notifyPeers: false);
            lan.Pump(1.5);
            Check(!a.Run(() => Networking.IsHost) && b.Run(() => Connection.Host?.Name) == "host", "a short silence is not a lost host");
            bool done = lan.PumpUntil(() => a.Run(() => Networking.IsHost)
                && b.Listener.Events.Contains("hostchanged:host->alice") && c.Listener.Events.Contains("hostchanged:host->alice")
                && b.Run(() => Connection.All.Count) == 3, 15);
            if (!done) DumpLogs(lan);
            Check(done, $"alice takes over after the timeout (alice host={a.Run(() => Networking.IsHost)}, bob host={b.Run(() => Connection.Host?.Name)}, carol host={c.Run(() => Connection.Host?.Name)})");
            CheckMigratedTo(lan, a, "timeout", b, c);
            Check(Find(c, "AliceThing")?.Health == 77 && Find(c, "BobThing")?.Health == 66, "client-owned objects survive");
            Check(c.ObjectOf(Find(c, "BobThing")!)!.Owner?.Name == "bob", "ownership survives");

            // The new session keeps working: sync, RPCs to the new host, input and new players.
            Find(b, "BobThing")!.Health = 67;
            lan.Pump(0.3);
            Check(Find(a, "BobThing")!.Health == 67 && Find(c, "BobThing")!.Health == 67, "sync continues after the migration");
            var bobsAlice = Find(b, "AliceThing")!;
            b.Run(() => bobsAlice.TellHost(3));
            lan.Pump(0.2);
            Check(Find(a, "AliceThing")!.Calls.Contains("host:3@alice from bob"), "Rpc.Host reaches the new host");
            var late = lan.Join("dave", port: 7001);
            Check(Find(late, "HostThing")?.Score == 5 && late.Run(() => Connection.Host?.Name) == "alice", "new players can join the new host");
            Pass("a host that crashes silently is replaced after Networking.HostTimeout by the earliest-joined client");
        }
        finally
        {
            Networking.HostTimeout = 10;
        }
    }

    public static void HostDropMigratesAtOnce()
    {
        var (lan, host, a, b, c) = CrashSetup();
        Crash(lan, host, notifyPeers: true);
        bool done = lan.PumpUntil(() => a.Run(() => Networking.IsHost)
            && b.Listener.Events.Contains("hostchanged:host->alice") && c.Listener.Events.Contains("hostchanged:host->alice"), 3);
        if (!done) DumpLogs(lan);
        Check(done, "a dropped host connection migrates without waiting for the timeout");
        CheckMigratedTo(lan, a, "drop", b, c);
        Pass("a host whose connection drops is replaced at once");
    }

    public static void UnreachableSuccessorIsSkipped()
    {
        Networking.HostTimeout = 2;
        try
        {
            var (lan, host, a, b, c) = CrashSetup();
            // The host and the first successor go down together.
            Crash(lan, a, notifyPeers: false);
            Crash(lan, host, notifyPeers: false);
            bool done = lan.PumpUntil(() => b.Run(() => Networking.IsHost)
                && c.Listener.Events.Contains("hostchanged:host->bob"), 30);
            if (!done) DumpLogs(lan);
            Check(done, $"bob takes over when alice cannot (bob host={b.Run(() => Networking.IsHost)}, carol host={c.Run(() => Connection.Host?.Name)})");
            CheckMigratedTo(lan, b, "skip", c);
            // Alice never comes back: once her reconnect window closes she leaves and her objects are orphaned.
            lan.PumpUntil(() => b.Run(() => Connection.All.Count) == 2, 30);
            Check(b.Run(() => Connection.All.All(x => x.Name != "alice")) && c.Run(() => Connection.All.Count) == 2, "the unreachable successor is dropped");
            Check(Find(c, "AliceThing") == null, "the unreachable successor's objects are orphaned (destroyed by default)");
            Pass("an unreachable successor is skipped and the next one takes over");
        }
        finally
        {
            Networking.HostTimeout = 10;
        }
    }

    public static void HostLossEndsSessionWithoutMigration()
    {
        Networking.HostTimeout = 2;
        try
        {
            var (lan, host, a, b, c) = CrashSetup(new LobbyConfig { Port = 7000, Name = "no migration", DestroyWhenHostLeaves = true });
            Check(!a.Run(() => Networking.IsHostMigrationEnabled), "migration is off");
            Check(b.Run(() => Connection.All.First(x => x.Name == "alice").Info.Address) == "", "addresses are not shared without migration");
            Crash(lan, host, notifyPeers: false);
            lan.Pump(3);
            Check(a.Ended.Count == 1 && b.Ended.Count == 1 && c.Ended.Count == 1, "everyone's session ends");
            Check(a.Ended[0] == "The host timed out", $"the reason says why: {a.Ended[0]}");

            var (lan2, host2, a2, _, _) = CrashSetup(new LobbyConfig { Port = 7000, Name = "dropped", DestroyWhenHostLeaves = true });
            Crash(lan2, host2, notifyPeers: true);
            lan2.Pump(0.2);
            Check(a2.Ended.Count == 1 && a2.Ended[0] == "Lost connection to the host", "a dropped host ends the session at once");
            Pass("without host migration a lost host ends the session");
        }
        finally
        {
            Networking.HostTimeout = 10;
        }
    }
}
