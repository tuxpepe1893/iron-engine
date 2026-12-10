using Iron.Networking;

namespace Iron.Networking.Tests;

/// <summary>Connection statistics, simulated network conditions, empty connections and the message type counters.</summary>
internal static partial class SessionTests
{
    public static void RunStats()
    {
        RateMeterCoversTheLastSecond();
        StatsCountTrafficPerConnection();
        FakeLagDelaysAndRaisesPing();
        FakeLossAndDuplicationHitUnreliablePackets();
        EmptyConnectionsFillTheLobby();
        EmptyConnectionsCannotOwnObjects();
        UnmeasuredPingIsUnknown();
        MessageStatisticsCountTypes();
        NetworkConsoleCommands();
    }

    private static void ResetConditions()
    {
        Networking.FakeLag = 0;
        Networking.FakeJitter = 0;
        Networking.FakePacketLoss = 0;
        Networking.FakePacketDuplication = 0;
    }

    public static void RateMeterCoversTheLastSecond()
    {
        var meter = new RateMeter();
        for (int i = 0; i < 10; i++)
            meter.Add(100, 5.0 + i * 0.1);
        Check(meter.TotalBytes == 1000 && meter.TotalPackets == 10, "totals");
        Check(Math.Abs(meter.BytesPerSecond(5.95) - 1000) < 0.5 && Math.Abs(meter.PacketsPerSecond(5.95) - 10) < 0.5, "ten packets of 100 bytes within a second");
        Check(Math.Abs(meter.BytesPerSecond(6.45) - 500) < 0.5, "half the buckets aged out after another half second");
        Check(meter.BytesPerSecond(7.5) == 0, "idle for more than a second reads zero");
        Pass("rate meters report the last second and decay to zero");
    }

    public static void StatsCountTrafficPerConnection()
    {
        var lan = new Lan();
        var host = lan.Host();
        var alice = lan.Join("alice");
        var bob = lan.Join("bob");
        var received = 0;
        using var handler = Networking.AddMessageHandler<ChatMessage>((m, from, request) => received++);
        var aliceOnHost = host.Run(() => Connection.All.First(c => c.Name == "alice"));
        var bobOnHost = host.Run(() => Connection.All.First(c => c.Name == "bob"));
        for (int i = 0; i < 20; i++)
        {
            alice.Run(() => Connection.Host!.SendMessage(new ChatMessage { Text = new string('x', 200) }));
            lan.Pump(0.05);
        }
        var sent = alice.Run(() => Connection.Host!.Stats);
        var seen = host.Run(() => aliceOnHost.Stats);
        Check(received == 20, "all messages arrived");
        Check(sent.OutBytes >= 20 * 200 && sent.OutMessages >= 20, $"client counts what it sent: {sent}");
        Check(sent.OutBytes == seen.InBytes && sent.OutMessages == seen.InMessages, $"loopback loses nothing: client out {sent.OutBytes}/{sent.OutMessages}, host in {seen.InBytes}/{seen.InMessages}");
        Check(sent.OutBytesPerSecond > 1000 && sent.OutMessagesPerSecond >= 20 && seen.InBytesPerSecond > 1000, $"rates cover the last second: {sent}");
        Check(seen.PacketLoss == 0 && sent.PacketLoss == 0, "no loss without simulation");
        var quiet = host.Run(() => bobOnHost.Stats);
        Check(quiet.InBytes < seen.InBytes / 4, "a connection that sent little shows little traffic");
        var totals = host.Run(() => Networking.LocalStats);
        var hostView = host.Run(() => Networking.HostStats);
        Check(totals.InBytes >= seen.InBytes + quiet.InBytes && totals.InBytes == hostView.InBytes, "the host's totals add up its connections");
        Check(alice.Run(() => Networking.HostStats.OutBytes) == sent.OutBytes, "a client's HostStats is the link to the host");
        Check(alice.Run(() => Connection.All.First(c => c.Name == "bob").Stats.InBytes) == 0, "a client has no numbers for other clients");
        Check(!lan.Machines.All(m => m.Run(() => Connection.Local.Stats).InMessages == 0), "local stats count traffic");
        Pass("connection stats count bytes and messages per connection, with host totals and rates");
        lan.Machines.Clear();
    }

    public static void FakeLagDelaysAndRaisesPing()
    {
        var lan = new Lan();
        var host = lan.Host();
        var alice = lan.Join("alice");
        var log = new List<string>();
        using var handler = Networking.AddMessageHandler<Beep>((m, from) => log.Add($"{Connection.Local.Name}:{m.Value}"));
        try
        {
            Networking.FakeLag = 500;
            host.Run(() => Connection.All.First(c => c.Name == "alice").SendMessage(new Beep(1, 0)));
            lan.Pump(0.3);
            Check(log.Count == 0, "the packet is still on its way after 300 ms of 500 ms lag");
            lan.Pump(0.4);
            Check(log.SequenceEqual(new[] { "alice:1" }), $"the packet arrives after the lag: {string.Join(",", log)}");
            double ping = alice.Run(() => Connection.Host!.Ping);
            Check(ping >= 500 && host.Run(() => Connection.All.First(c => c.Name == "alice").Stats.Ping) >= 500, $"ping includes the simulated lag: {ping}");

            // Reliable messages keep their order, even with jitter that would reorder them.
            Networking.FakeLag = 20;
            Networking.FakeJitter = 200;
            log.Clear();
            // One send per step: sent in one burst, reliable ordering would clamp every delay to the largest so far.
            for (int i = 0; i < 30; i++)
            {
                host.Run(() => Connection.All.First(c => c.Name == "alice").SendMessage(new Beep(i, 0)));
                lan.Step();
            }
            lan.Pump(1.0);
            Check(log.Count == 30 && log.Select(l => int.Parse(l.Split(':')[1])).SequenceEqual(Enumerable.Range(0, 30)), "reliable messages arrive in order despite jitter");
            float jitter = host.Run(() => Connection.All.First(c => c.Name == "alice").Stats.Jitter);
            Check(jitter > 20 && jitter < 200, $"jitter is measured from the varying delays: {jitter}");
            // A constant delay has no jitter, whatever its size.
            Networking.FakeLag = 300;
            Networking.FakeJitter = 0;
            host.Run(() =>
            {
                var to = Connection.All.First(c => c.Name == "alice");
                for (int i = 0; i < 40; i++)
                    to.SendMessage(new Beep(i, 0));
            });
            lan.Pump(0.5);
            jitter = host.Run(() => Connection.All.First(c => c.Name == "alice").Stats.Jitter);
            Check(jitter < 20, $"a constant lag adds no jitter: {jitter}");

            // Changing the conditions at runtime applies at once; the queue drains in order.
            ResetConditions();
            log.Clear();
            host.Run(() => Connection.All.First(c => c.Name == "alice").SendMessage(new Beep(99, 0)));
            lan.Pump(0.1);
            Check(log.SequenceEqual(new[] { "alice:99" }), "no delay once the lag is off");
        }
        finally
        {
            ResetConditions();
        }
        Pass("fake lag and jitter delay what is sent, keep reliable order, show in ping and apply at runtime");
    }

    public static void FakeLossAndDuplicationHitUnreliablePackets()
    {
        var lan = new Lan();
        var host = lan.Host();
        var alice = lan.Join("alice");
        var log = new List<string>();
        using var handler = Networking.AddMessageHandler<Beep>((m, from) => log.Add($"{Connection.Local.Name}:{m.Value}"));
        var toAlice = host.Run(() => Connection.All.First(c => c.Name == "alice"));
        try
        {
            Networking.FakePacketLoss = 100;
            host.Run(() =>
            {
                toAlice.SendMessage(new Beep(1, 0), NetFlags.Unreliable);
                toAlice.SendMessage(new Beep(2, 0), NetFlags.Reliable);
            });
            lan.Pump(0.3);
            Check(log.SequenceEqual(new[] { "alice:2" }), $"the unreliable packet is dropped, the reliable one is not: {string.Join(",", log)}");
            Check(host.Run(() => toAlice.Stats.PacketLoss) > 0, "dropped packets show as loss");

            ResetConditions();
            Networking.FakePacketDuplication = 100;
            log.Clear();
            host.Run(() =>
            {
                toAlice.SendMessage(new Beep(3, 0), NetFlags.Unreliable);
                toAlice.SendMessage(new Beep(4, 0), NetFlags.Reliable);
            });
            lan.Pump(0.3);
            Check(log.Count(l => l == "alice:3") == 2 && log.Count(l => l == "alice:4") == 1, $"an unreliable packet arrives twice, a reliable one once: {string.Join(",", log)}");

            ResetConditions();
            Networking.FakePacketLoss = 50;
            log.Clear();
            host.Run(() =>
            {
                for (int i = 0; i < 400; i++)
                    toAlice.SendMessage(new Beep(i, 0), NetFlags.Unreliable);
            });
            lan.Pump(0.3);
            Check(log.Count is > 120 and < 280, $"about half of 400 unreliable packets survive 50% loss: {log.Count}");
            float loss = host.Run(() => toAlice.Stats.PacketLoss);
            Check(loss is > 0.3f and < 0.7f, $"measured loss is about 50%: {loss}");
        }
        finally
        {
            ResetConditions();
        }
        Pass("fake loss drops and fake duplication repeats unreliable packets only");
    }

    public static void EmptyConnectionsCannotOwnObjects()
    {
        var lan = new Lan();
        var host = lan.Host();
        var alice = lan.Join("alice");
        var thing = SpawnPlayer(host, "Thing");
        lan.Pump(0.3);
        var empty = host.Run(() => Networking.AddEmptyConnection("bot"));
        var networkObject = host.ObjectOf(thing)!;
        int logs = host.World.Logs.Count;
        Check(!host.Run(() => networkObject.AssignOwnership(empty)), "assigning to an empty connection is refused");
        Check(host.World.Logs.Skip(logs).Any(l => l.Contains("empty connection", StringComparison.Ordinal)), "with an error");
        Check(networkObject.Owner == host.Run(() => Connection.Local), "the owner is unchanged");
        // A client can only ask: the host refuses what it would not do itself.
        host.Run(() => host.System.RequestOwnership(networkObject, OwnershipKind.Assign, empty.Id));
        lan.Pump(0.3);
        Check(networkObject.OwnerId != empty.Id && Find(alice, "Thing") is { } copy && alice.ObjectOf(copy)!.OwnerId == networkObject.OwnerId, "the host did not hand it over, and the client saw no empty owner");
        var other = (Player)host.World.Prefabs["player"]();
        other.Name = "Bot's";
        host.World.Root.Add(other);
        Check(!host.Run(() => host.System.Spawn(other, new NetworkSpawnOptions { Owner = empty }, NetworkMode.Object)), "nor can an object be spawned for one");
        var real = host.Run(() => Connection.All.First(c => c.Name == "alice"));
        Check(host.Run(() => networkObject.AssignOwnership(real)) && (lan.PumpUntil(() => networkObject.Owner == real, 2)), "a real player still can");
        Pass("object ownership cannot be given to an empty connection");
    }

    /// <summary>The transport reports a round-trip time of -1 for peers the test has not given one.</summary>
    public static void UnmeasuredPingIsUnknown()
    {
        var lan = new Lan();
        var latency = new LatencyFactory(lan.Network);
        lan.Factory = latency;
        var host = lan.Host();
        var alice = lan.Join("alice");
        latency.Seconds[2] = -1f;
        // Only this machine's sends are slowed, and not by the global setting.
        host.System.Tuning.FakeLag = 80;
        float Ping() => host.Run(() => Connection.All.First(c => c.Name == "alice").Stats.Ping);
        float Total() => host.Run(() => Networking.LocalStats.Ping);
        lan.Pump(0.5);
        Check(Ping() == -1 && Total() == -1, $"an unmeasured round-trip time is -1, the simulated lag is not added to it ({Ping()}, {Total()})");
        Check(host.Run(() => Connection.All.First(c => c.Name == "alice").Ping) == 0, "the connection's Ping stays 0 when unknown");
        Check(host.Run(() => Connection.All.First(c => c.Name == "alice").Stats.ToString()).Contains("ping ?ms", StringComparison.Ordinal), "and the text says so");
        latency.Seconds[2] = 0.05f;
        Check(Math.Abs(Ping() - 130) < 1 && Math.Abs(Total() - 130) < 1, $"a measured one carries the lag ({Ping()}, {Total()})");
        latency.Seconds[2] = 0f;
        Check(Math.Abs(Ping() - 80) < 1, $"a measured 0 ms link shows the lag alone ({Ping()})");
        var stranger = host.Run(() => Networking.AddEmptyConnection("stranger"));
        Check(host.Run(() => stranger.Stats.Ping) == -1 && host.Run(() => host.System.GetStats(stranger).Ping) == -1, "a connection the transport has no entry for is unmeasured, not 0 ms");
        Pass("an unmeasured round-trip time is reported as -1 and not combined with the simulated lag");
    }

    public static void EmptyConnectionsFillTheLobby()
    {
        var lan = new Lan();
        var host = lan.Host(config: new LobbyConfig { Port = 7000, MaxPlayers = 4 });
        var alice = lan.Join("alice");
        var empty = host.Run(() => Networking.AddEmptyConnection("bot"));
        var second = host.Run(() => Networking.AddEmptyConnection());
        lan.Pump(0.3);
        Check(empty.Name == "bot" && empty.IsActive && second.Name == "Empty-1", "empty connections are active and named");
        Check(host.Listener.Events.Contains("connected:bot") && host.Listener.Events.Contains("active:bot"), "the host's listeners hear about them");
        Check(host.Run(() => Connection.All.Count) == 4, "they are in the host's connection list");
        Check(alice.Run(() => Connection.All.Count) == 2, "clients never see them");
        Check(host.Run(() => empty.Stats).InBytes == 0 && !host.Run(() => empty.IsHost), "no traffic behind them");
        var late = lan.Join("late");
        Check(late.Ended.Count == 1, "they take lobby slots");
        // Messages to them and RPC broadcasts do not fail.
        host.Run(() => empty.SendMessage(new Beep(1, 0)));
        host.Run(() => empty.Kick("bye"));
        lan.Pump(0.1);
        Check(host.Run(() => Connection.Find(empty.Id)) == null && host.Listener.Events.Contains("disconnected:bot"), "kick removes the connection");
        Check(throws(() => alice.Run(() => Networking.AddEmptyConnection())), "only the host can add them");
        Pass("empty connections fill the lobby on the host, stay invisible to clients and can be kicked");

        static bool throws(Action action)
        {
            try { action(); return false; } catch (InvalidOperationException) { return true; }
        }
    }

    public static void MessageStatisticsCountTypes()
    {
        var lan = new Lan();
        var host = lan.Host();
        var alice = lan.Join("alice");
        using var handler = Networking.AddMessageHandler<ChatMessage>((m, from, request) => { });
        var before = host.Run(() => Networking.MessageStatistics.ToDictionary(s => s.Type));
        Check(before.ContainsKey("Hello") && before["Hello"].InMessages == 1 && before["Welcome"].OutMessages == 1, "the handshake shows up");
        for (int i = 0; i < 5; i++)
            alice.Run(() => Connection.Host!.SendMessage(new ChatMessage { Text = "hello" }));
        lan.Pump(0.2);
        var after = host.Run(() => Networking.MessageStatistics.ToDictionary(s => s.Type));
        Check(after["Message"].InMessages - before.GetValueOrDefault("Message").InMessages == 5, "five typed messages arrived");
        Check(after["Message"].InBytes - before.GetValueOrDefault("Message").InBytes > 5 * 5, "with their bytes");
        var aliceStats = alice.Run(() => Networking.MessageStatistics.ToDictionary(s => s.Type));
        Check(aliceStats["Message"].OutMessages == 5 && aliceStats["Welcome"].InMessages == 1, "the client counts its own side");
        var all = host.Run(() => Networking.MessageStatistics);
        Check(all.Sum(s => s.InBytes) == host.Run(() => Networking.LocalStats.InBytes), "every received byte belongs to a message type");
        Pass("message statistics count messages and bytes per protocol message type");
    }

    public static void NetworkConsoleCommands()
    {
        var lan = new Lan();
        var host = lan.Host();
        var alice = lan.Join("alice");
        lan.Pump(0.5);
        try
        {
            string Run(Machine on, string line) => on.Run(() => ServerConsole.Execute(line));
            Check(Run(host, "netsim lag 80 jitter 10 loss 5 dup 2").Contains("lag 80ms, jitter 10ms, loss 5%, duplication 2%", StringComparison.Ordinal)
                && Networking.FakeLag == 80 && Networking.FakeJitter == 10 && Networking.FakePacketLoss == 5 && Networking.FakePacketDuplication == 2, "netsim sets the conditions");
            Check(Run(host, "netsim lag x").Contains("not a number", StringComparison.Ordinal) && Run(host, "netsim speed 1").Contains("Unknown condition", StringComparison.Ordinal), "netsim refuses bad input");
            Check(Run(host, "netsim off").Contains("lag 0ms", StringComparison.Ordinal) && Networking.FakeLag == 0 && Networking.FakePacketLoss == 0, "netsim off");
            Check(Run(host, "netsim").Contains("Simulating", StringComparison.Ordinal), "netsim alone shows the conditions");
            var stats = Run(host, "netstats");
            Check(stats.Contains("this machine", StringComparison.Ordinal) && stats.Contains("alice", StringComparison.Ordinal) && stats.Contains("Welcome", StringComparison.Ordinal), $"netstats lists connections and message types: {stats}");
            Check(Run(host, "status").Contains("B/s", StringComparison.Ordinal), "status shows traffic");
            Check(Run(host, "addempty 3").Contains("Added 3", StringComparison.Ordinal) && host.Run(() => Connection.All.Count) == 5, "addempty adds connections");
            Check(Run(host, "kick Empty-1").Contains("Kicked", StringComparison.Ordinal) && host.Run(() => Connection.All.Count) == 4, "kick removes an empty connection");
            Check(Run(alice, "addempty").Contains("needs a hosted lobby", StringComparison.Ordinal), "addempty is for hosts");
            Check(Run(alice, "netstats").Contains("this machine", StringComparison.Ordinal), "clients can read their stats");
            Check(Run(alice, "disconnect") == "Disconnected" && alice.Ended.Count == 1, "disconnect leaves from a client");
            Check(Run(alice, "disconnect") == "Not in a session", "and says so when there is no session");
        }
        finally
        {
            ResetConditions();
        }
        Pass("console commands simulate network conditions, show stats, add empty connections and disconnect");
    }
}
