using Iron.Networking;

namespace Iron.Networking.Tests;

/// <summary>
/// The s&amp;box host-migration and join-resync fixes (aa1b4067, 29163308, 14ecf7ef, c6ee240c, eb291edd) that apply to
/// Iron's direct successor handoff. NetworkSystem.Migration.cs lists the ones that do not.
/// </summary>
internal static partial class SessionTests
{
    public static void RunMigration()
    {
        HandoffKeepsOwnershipTheSuccessorChanged();
        HandoffAppliesFinalHostSlots();
        JoinersDuringAHandoffAreRefused();
        ASuccessorThatListensEarlyRefusesHello();
        SuccessorListsTheLobbyData();
        CullStateOfAJoinSnapshotIsDecidedOnce();
        ChangesBeforeAJoinAreInItsSnapshotEvenWhenDormant();
        AutoSwitchHandsTheGameToTheBestConnectedPlayer();
        AutoSwitchIgnoresSimilarConnections();
    }

    /// <summary>Server transports report a latency chosen by the test for each peer.</summary>
    private sealed class LatencyFactory(INetTransportFactory inner) : INetTransportFactory
    {
        public readonly Dictionary<int, float> Seconds = new();

        public INetTransport CreateServer(NetworkTransportKind kind, int port, int maxClients, TransportSecurity? security = null) => new Wrapper(inner.CreateServer(kind, port, maxClients, security), Seconds);

        public INetTransport CreateClient(string target, TransportSecurity? security = null) => inner.CreateClient(target, security);

        private sealed class Wrapper(INetTransport transport, Dictionary<int, float> seconds) : INetTransport
        {
            public bool IsServer => transport.IsServer;
            public INetTransportListener? Listener { get => transport.Listener; set => transport.Listener = value; }
            public void Send(int peerId, ReadOnlySpan<byte> data, NetFlags flags) => transport.Send(peerId, data, flags);
            public void Poll() => transport.Poll();
            public void DisconnectPeer(int peerId) => transport.DisconnectPeer(peerId);
            public void Close() => transport.Close();
            public string GetAddress(int peerId) => transport.GetAddress(peerId);
            public float GetLatency(int peerId) => seconds.TryGetValue(peerId, out var value) ? value : 0;
        }
    }

    private static (Lan Lan, LatencyFactory Latency, Machine Host, Machine[] Peers) Lobby(float[] pings, float delay)
    {
        var lan = new Lan();
        var latency = new LatencyFactory(lan.Network);
        lan.Factory = latency;
        var host = lan.Host(config: new LobbyConfig { Port = 7000, Game = "demo-game", AutoSwitchToBestHost = true, AutoSwitchDelay = delay });
        var peers = new Machine[pings.Length];
        for (int i = 0; i < pings.Length; i++)
        {
            peers[i] = lan.Join("peer" + i);
            latency.Seconds[i + 2] = pings[i] / 1000f;
        }
        return (lan, latency, host, peers);
    }

    public static void AutoSwitchHandsTheGameToTheBestConnectedPlayer()
    {
        var (lan, latency, host, peers) = Lobby(new[] { 200f, 20f, 220f }, delay: 4);
        var (a, b, c) = (peers[0], peers[1], peers[2]);
        var thing = SpawnPlayer(a, "AliceThing");
        thing.Health = 77;
        lan.Pump(0.5);
        var stats = host.Run(() => Connection.All.Where(x => !x.IsHost).OrderBy(x => x.Name).Select(x => (double)x.Stats.Ping).ToArray());
        Check(stats.Select(p => Math.Round(p)).SequenceEqual(new double[] { 200, 20, 220 }), $"the host measures each link: {string.Join(", ", stats)}");

        lan.Pump(2);
        Check(host.Run(() => Networking.IsHost), "the best link must hold for the whole delay before the game moves");
        bool done = lan.PumpUntil(() => b.Run(() => Networking.IsHost) && !host.Run(() => Networking.IsHost) && host.System.Phase == ClientPhase.Active
            && a.Run(() => Connection.Host?.Name) == "peer1" && c.Run(() => Connection.Host?.Name) == "peer1" && b.Run(() => Connection.All.Count) == 4, 30);
        Check(done, $"the best-connected player becomes host and everyone, the old host included, plays on (host {host.Run(() => Networking.IsHost)} phase {host.System.Phase} migration {host.System.Migration}; {string.Join("; ", host.World.Logs)})");
        lan.Pump(1);
        Check(host.Run(() => Connection.Host?.Name) == "peer1" && host.Run(() => Connection.All.Count) == 4, "the old host is a player of the new host");
        Check(Find(host, "AliceThing")?.Health == 77, "objects survive the switch");
        Check(b.Listener.Events.Contains("becamehost:host") && host.Listener.Events.Any(e => e.StartsWith("hostchanged:", StringComparison.Ordinal)), $"listeners hear about it: {string.Join(";", host.Listener.Events)}");
        thing.Health = 78;
        lan.Pump(0.5);
        Check(Find(host, "AliceThing")?.Health == 78 && Find(b, "AliceThing")?.Health == 78, "sync keeps working through the new host");
        // The new host lists the lobby. Its LAN reply and directory entry carry the game too.
        var adverts = new List<LobbyConfig?>();
        NetworkBackend.Advertise = adverts.Add;
        try
        {
            host.Run(Networking.Tick);
            b.Run(Networking.Tick);
        }
        finally
        {
            NetworkBackend.Advertise = null;
        }
        Check(adverts.Count == 1 && adverts[0] is { Name: var name, Game: "demo-game" } && name == b.Run(() => Networking.ServerName), $"the new host advertises the lobby with its game: {adverts.Count}");

        // From the new host the old host's link looks best (the others are far from it). The game stays where it is.
        b.Run(() =>
        {
            int oldHost = Connection.All.First(x => x.Name == "host").PeerId;
            // Machines on one loopback network cannot share a listen port; the old host would take the game back on its own.
            Connection.All.First(x => x.Name == "host").Info.MigrationPort = 7005;
            foreach (var x in Connection.All.Where(x => !x.IsHost))
                latency.Seconds[x.PeerId] = x.PeerId == oldHost ? 0.01f : 0.2f;
        });
        lan.Pump(12);
        Check(b.Run(() => Networking.IsHost) && !host.Run(() => Networking.IsHost), "an automatic switch is not undone by the next check");
        Pass("AutoSwitchToBestHost hands the game to the best-connected player, the old host rejoins as a player, the game does not bounce back");
    }

    public static void AutoSwitchIgnoresSimilarConnections()
    {
        var (lan, _, host, peers) = Lobby(new[] { 100f, 110f, 120f }, delay: 1);
        lan.Pump(5);
        Check(host.Run(() => Networking.IsHost) && host.Ended.Count == 0, "similar links never trigger a switch");
        var (lan2, _, host2, _) = Lobby(new[] { 30f, 300f }, delay: 1);
        host2.Run(() => host2.System.Config.AutoSwitchToBestHost = false);
        lan2.Pump(5);
        Check(host2.Run(() => Networking.IsHost), "it is off unless the lobby asks for it");
        var (lan3, _, host3, _) = Lobby(new[] { 30f }, delay: 1);
        lan3.Pump(5);
        Check(host3.Run(() => Networking.IsHost), "one player has nobody to be compared with");
        Pass("AutoSwitchToBestHost needs a clearly better link, the option and two players");
    }

    public static void HandoffKeepsOwnershipTheSuccessorChanged()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var b = lan.Join("bob");
        var thing = SpawnPlayer(host, "Thing", new NetworkSpawnOptions { Unowned = true, OwnerTransfer = OwnerTransfer.Takeover });
        lan.Pump(0.3);
        var aliceThing = a.ObjectOf(Find(a, "Thing")!)!;

        host.Run(() => host.System.Disconnect());
        Check(lan.PumpUntil(() => a.System.Migration == NetworkSystem.MigrationPhase.BecomingHost, 5), "alice receives the handoff");
        // The handoff snapshot was taken before this: it says the host owns the object.
        a.Run(() => aliceThing.TakeOwnership());
        Check(lan.PumpUntil(() => a.Run(() => Networking.IsHost) && b.Run(() => Connection.Host?.Name == "alice") && b.Run(() => Connection.All.Count) == 2, 20), "alice becomes host and bob reconnects");
        lan.Pump(0.5);
        Check(aliceThing.Owner?.Name == "alice" && aliceThing.IsOwner, $"the successor keeps the ownership it took after the snapshot (owner {aliceThing.Owner?.Name})");
        Check(b.ObjectOf(Find(b, "Thing")!)!.Owner?.Name == "alice", "and the others learn it from the new host");
        Pass("a host handoff keeps an ownership change the successor made after the snapshot was taken");
    }

    public static void HandoffAppliesFinalHostSlots()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var owner = host.Run(() => Connection.All.First(c => c.Name == "alice"));
        var player = SpawnPlayer(host, "Player", new NetworkSpawnOptions { Owner = owner });
        var shared = SpawnPlayer(host, "Shared", new NetworkSpawnOptions { Unowned = true });
        lan.Pump(0.3);
        var local = Find(a, "Player")!;
        var localShared = Find(a, "Shared")!;
        player.Round = 9;
        player.Score = 23;
        shared.Health = 74;
        host.Run(() => host.System.Disconnect());
        Check(lan.PumpUntil(() => a.System.Migration == NetworkSystem.MigrationPhase.BecomingHost, 5), "received the final snapshot");
        // Force stale replicated state without relying on lost deltas, and a genuine owner edit after handoff.
        local.Round = 1;
        local.Score = 2;
        localShared.Health = 3;
        local.Health = 57;
        Check(lan.PumpUntil(() => a.Run(() => Networking.IsHost), 10), "successor took over");
        Check(local.Health == 57, "the newer owner edit survives");
        Check(local.Round == 9 && local.Score == 23 && localShared.Health == 74, "the authoritative final snapshot wins for host slots");
        Pass("a graceful handoff applies retiring host slots while keeping newer owner edits");
    }

    public static void JoinersDuringAHandoffAreRefused()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var b = lan.Join("bob");
        host.Run(() => host.System.Disconnect());
        var carol = lan.Join("carol", settle: false);
        lan.PumpUntil(() => carol.Ended.Count > 0 || host.Ended.Count > 0, 5);
        Check(carol.Ended.Count == 1 && carol.Ended[0].Contains("changing host", StringComparison.Ordinal), $"carol is told why: {string.Join(";", carol.Ended)}");
        Check(lan.PumpUntil(() => a.Run(() => Networking.IsHost) && b.Run(() => Connection.Host?.Name == "alice") && b.Run(() => Connection.All.Count) == 2, 20), $"the migration finishes (alice {a.System.Migration} host {a.Run(() => Networking.IsHost)}, bob {b.System.Migration} sees {b.Run(() => Connection.Host?.Name)}, host {host.System.Migration} ended {host.Ended.Count}; {string.Join("; ", a.World.Logs.Concat(b.World.Logs))})");
        Check(a.Run(() => Connection.All.All(c => c.Name != "carol")), "carol is not in the new session");
        var later = lan.Join("dave", port: 7000);
        Check(later.System.Phase == ClientPhase.Active && later.Ended.Count == 0, "players can join the new host");
        Pass("a player who asks to join while the host is handing over is refused with a reason");
    }

    /// <summary>Hello is refused until the successor is host, even if it already listens (it does not today).</summary>
    public static void ASuccessorThatListensEarlyRefusesHello()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice", migrationPort: 7001);
        host.Run(() => host.System.Disconnect());
        Check(lan.PumpUntil(() => a.System.Migration == NetworkSystem.MigrationPhase.BecomingHost, 5), "alice is about to become host");
        // Make it listen now and stay in the phase.
        const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        typeof(NetworkSystem).GetField("_nextReconnectAttempt", Private)!.SetValue(a.System, double.MaxValue);
        var early = lan.Network.CreateServer(NetworkTransportKind.ENet, 7050, 4);
        early.Listener = a.System;
        typeof(NetworkSystem).GetField("_transport", Private)!.SetValue(a.System, early);
        var carol = lan.Join("carol", port: 7050, settle: false);
        lan.PumpUntil(() => carol.Ended.Count > 0, 3);
        Check(carol.Ended.Count == 1 && carol.Ended[0].Contains("changing host", StringComparison.Ordinal), $"carol is told to try again: {string.Join(";", carol.Ended)}");
        Check(a.Run(() => Connection.All.All(c => c.Name != "carol")) && a.System.Migration == NetworkSystem.MigrationPhase.BecomingHost, "she was not let in");
        Pass("a successor that listens before it is host refuses a Hello");
    }

    public static void SuccessorListsTheLobbyData()
    {
        static LobbyConfig Config() => new() { Port = 7000, Game = "demo-game", ShareAddressesForHostMigration = true, Data = { ["mode"] = "ctf" } };
        var adverts = new List<LobbyConfig?>();
        NetworkBackend.Advertise = adverts.Add;
        try
        {
            // The host hands the game over.
            var lan = new Lan();
            var host = lan.Host(config: Config());
            host.Run(() => Networking.SetData("round", "3"));
            var a = lan.Join("alice", migrationPort: 7001);
            var b = lan.Join("bob", migrationPort: 7002);
            host.Run(() => host.System.Disconnect());
            Check(lan.PumpUntil(() => a.Run(() => Networking.IsHost) && b.Run(() => Connection.Host?.Name) == "alice", 20), "alice takes over");
            adverts.Clear();
            a.Run(Networking.Tick);
            Check(adverts.Count == 1 && adverts[0] is { Data: var data } && data.Count == 2 && data["mode"] == "ctf" && data["round"] == "3", $"the new host lists the game's lobby data: {string.Join(",", adverts[0]?.Data.Select(p => p.Key + "=" + p.Value) ?? [])}");

            // The host is lost.
            var lan2 = new Lan();
            var host2 = lan2.Host(config: Config());
            var a2 = lan2.Join("alice", migrationPort: 7001);
            var b2 = lan2.Join("bob", migrationPort: 7002);
            Crash(lan2, host2, notifyPeers: true);
            Check(lan2.PumpUntil(() => a2.Run(() => Networking.IsHost) && b2.Run(() => Connection.Host?.Name) == "alice", 20), "alice takes over the lost host's game");
            adverts.Clear();
            a2.Run(Networking.Tick);
            Check(adverts.Count == 1 && adverts[0] is { Data: var data2 } && data2.Count == 1 && data2["mode"] == "ctf", "so does the successor of a lost host");
            // Stop listing it, so that the next test starts without a lobby on the LAN.
            b2.Run(Networking.Tick);
        }
        finally
        {
            NetworkBackend.Advertise = null;
        }
        Pass("a successor lists the lobby data in its LAN reply and directory entry");
    }

    public static void CullStateOfAJoinSnapshotIsDecidedOnce()
    {
        var lan = new Lan();
        var host = lan.Host();
        var thing = SpawnPlayer(host, "Flicker", new NetworkSpawnOptions { AlwaysTransmit = false });
        var asked = new HashSet<Guid>();
        // Visible the first time the host asks about a player, hidden from then on: a join snapshot must use one answer
        // for the create flag and for the culled set, or the joiner keeps an object enabled that gets no deltas.
        host.World.Visibility = (node, connection) => node != thing || asked.Add(connection.Id);
        var a = lan.Join("alice");
        lan.Pump(0.3);
        var copy = Find(a, "Flicker");
        bool culledOnHost = host.ObjectOf(thing)!.CulledFor.Contains(a.Run(() => Connection.Local.Id));
        Check(copy != null, "the joiner has the object");
        Check(culledOnHost && copy!.Enabled == false, $"culled on the host ({culledOnHost}) and disabled on the joiner (enabled {copy?.Enabled})");
        Pass("a join snapshot asks visibility once per object");
    }

    public static void ChangesBeforeAJoinAreInItsSnapshotEvenWhenDormant()
    {
        var lan = new Lan();
        var host = lan.Host();
        var thing = SpawnPlayer(host, "Quiet");
        lan.Pump(0.1);
        Networking.DormancyDelay = 0.2;
        try
        {
            lan.Pump(1.0);
            Check(host.ObjectOf(thing)!.IsDormant, "the object went dormant");
            thing.Score = 42;
            thing.Items.Add(7);
            var a = lan.Join("alice", settle: false);
            Check(lan.PumpUntil(() => a.System.Phase == ClientPhase.Active, 5), "alice joins");
            var copy = Find(a, "Quiet");
            Check(copy?.Score == 42 && copy.Items.SequenceEqual(new[] { 7 }), $"a change made while dormant is in the join snapshot (score {copy?.Score})");
        }
        finally
        {
            Networking.DormancyDelay = 1.0;
        }
        Pass("snapshots capture pending changes first, also of dormant objects");
    }
}
