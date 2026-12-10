using Iron.Networking;

namespace Iron.Networking.Tests;

/// <summary>
/// A hand-driven peer on the loopback network: sends raw messages the way a modified client could, and records what
/// it receives.
/// </summary>
internal sealed class RawPeer : INetTransportListener
{
    public readonly INetTransport Transport;
    public readonly List<byte[]> Packets = new();
    public bool Connected;
    public bool Disconnected;

    public RawPeer(Lan lan, int port = 7000)
    {
        Transport = lan.Network.CreateClient("loopback:" + port);
        Transport.Listener = this;
        lan.Pollers.Add(Transport.Poll);
    }

    public void OnPeerConnected(int peerId) { }
    public void OnPeerDisconnected(int peerId) { }
    public void OnPacket(int peerId, byte[] data) => Packets.Add(data);
    public void OnConnectedToServer() => Connected = true;
    public void OnConnectionFailed() => Disconnected = true;
    public void OnServerDisconnected() => Disconnected = true;

    public void Send(NetWriter w) => Transport.Send(1, w.Span, NetFlags.Reliable);

    public static NetWriter Message(MsgType type)
    {
        var w = new NetWriter();
        w.WriteByte((byte)type);
        return w;
    }

    public void Hello(string name, Guid previousId = default, byte[]? token = null, byte[]? proof = null, string? inviteToken = null, int protocol = NetworkSystem.ProtocolVersion, IReadOnlyDictionary<string, string>? userData = null)
    {
        var w = Message(MsgType.Hello);
        w.WriteVarInt(protocol);
        w.WriteString(name);
        w.WriteBytes(proof ?? Array.Empty<byte>());
        w.WriteGuid(previousId);
        w.WriteBytes(token ?? Array.Empty<byte>());
        w.WriteVarInt(0);
        w.WriteVarUInt((uint)(userData?.Count ?? 0));
        foreach (var (key, value) in userData ?? new Dictionary<string, string>())
        {
            w.WriteString(key);
            w.WriteString(value);
        }
        w.WriteString(inviteToken);
        Send(w);
    }

    public IEnumerable<byte[]> Of(MsgType type) => Packets.Where(p => p.Length > 0 && p[0] == (byte)type);

    /// <summary>The connection id from the first Welcome, or <see cref="Guid.Empty"/>.</summary>
    public Guid WelcomedAs => Of(MsgType.Welcome).Select(p => new NetReader(p, 1, p.Length - 1).ReadGuid()).FirstOrDefault();

    public string? RejectedWith => Of(MsgType.Reject).Select(p => new NetReader(p, 1, p.Length - 1).ReadString()).FirstOrDefault();
}

internal static partial class SessionTests
{
    public static void RunHardening()
    {
        DuplicateHelloIsIgnored();
        OtherProtocolVersionsAreRejected();
        ReconnectNeedsTheSecret();
        AddressesAreNotSharedByDefault();
        RpcAndVoiceRecipientsAreDeduplicated();
        RepeatedFileRequestsQueueOneUpload();
        HostRefusesForbiddenSpawns();
        DeltasForUnknownObjectsAreNotAcknowledged();
        RefusedOwnershipChangeIsCorrected();
        ChildObjectsAttachToTheirParentObject();
        SuccessorTakesOverWithoutHandoff();
        ServerPackagesNeedConsent();
        MalformedInputIsRejected();
        HotReloadKeepsObjectsNetworked();
    }

    private static RawPeer JoinRaw(Lan lan, string name, int port = 7000)
    {
        var raw = new RawPeer(lan, port);
        lan.Pump(0.1);
        Check(raw.Connected, $"{name}: raw peer connects");
        raw.Hello(name);
        lan.Pump(0.2);
        Check(raw.WelcomedAs != Guid.Empty, $"{name}: raw peer is welcomed (rejected with '{raw.RejectedWith}')");
        raw.Send(RawPeer.Message(MsgType.Ready));
        lan.Pump(0.2);
        return raw;
    }

    public static void DuplicateHelloIsIgnored()
    {
        var lan = new Lan();
        var host = lan.Host();
        var raw = new RawPeer(lan);
        lan.Pump(0.1);
        for (int i = 0; i < 5; i++)
            raw.Hello("spammer");
        lan.Pump(0.3);
        Check(raw.Of(MsgType.Welcome).Count() == 1, "only the first Hello is answered");
        Check(host.Run(() => Connection.All.Count(c => c.Name == "spammer")) == 1, "a peer gets one connection however many Hellos it sends");
        Pass("a repeated Hello from the same peer does not create more connections");
    }

    public static void OtherProtocolVersionsAreRejected()
    {
        var lan = new Lan();
        var host = lan.Host();
        foreach (int protocol in new[] { NetworkSystem.ProtocolVersion - 1, NetworkSystem.ProtocolVersion + 1 })
        {
            var raw = new RawPeer(lan);
            lan.Pump(0.1);
            raw.Hello("stale", protocol: protocol);
            lan.Pump(0.2);
            Check(raw.RejectedWith == "Protocol version mismatch" && raw.WelcomedAs == Guid.Empty, $"protocol {protocol} is turned away: {raw.RejectedWith}");
        }
        Check(host.Run(() => Connection.All.All(c => c.Name != "stale")), "a peer with another protocol never gets a connection");
        Pass("peers on another protocol version are rejected before they join");
    }

    public static void ReconnectNeedsTheSecret()
    {
        // With a password: a public connection id alone does not skip it.
        var lan = new Lan();
        var host = lan.Host(config: new LobbyConfig { Port = 7000, Name = "locked", Password = "pw" });
        Networking.Password = "pw";
        Machine a;
        try
        {
            a = lan.Join("alice");
        }
        finally
        {
            Networking.Password = "";
        }
        var aliceId = a.Run(() => Connection.Local.Id);
        var forger = new RawPeer(lan);
        lan.Pump(0.1);
        forger.Hello("forger", aliceId);
        lan.Pump(0.2);
        Check(forger.RejectedWith == JoinAccess.BadPasswordReason, $"a known connection id does not bypass the password: {forger.RejectedWith}");
        Check(a.Run(() => Connection.All.All(c => c.Name != "forger")), "the forger never appears");

        // After a migration: the new host expects the old players back, but only with their own secret.
        var lan2 = new Lan();
        var host2 = lan2.Host();
        var alice = lan2.Join("alice", migrationPort: 7001);
        var bob = lan2.Join("bob", migrationPort: 7002);
        var bobId = bob.Run(() => Connection.Local.Id);
        Check(alice.Run(() => Connection.All.Single(c => c.Name == "bob").Info.ReconnectTokenHash.Length) == 32, "the connections table carries only a hash of the secret");
        host2.Run(() => host2.System.Disconnect());
        Check(lan2.PumpUntil(() => alice.Run(() => Networking.IsHost), 10), "alice becomes host");
        var impostor = new RawPeer(lan2, 7001);
        lan2.Pump(0.05);
        impostor.Hello("bob", bobId);
        bool done = lan2.PumpUntil(() => bob.Run(() => Connection.Host?.Name == "alice") && impostor.WelcomedAs != Guid.Empty, 20);
        Check(done, "bob reconnects and the impostor joins as somebody new");
        Check(impostor.WelcomedAs != bobId, "an impostor cannot take a reconnecting player's connection over");
        Check(bob.Run(() => Connection.Local.Id) == bobId && alice.Run(() => Connection.All.Count(c => c.Id == bobId)) == 1, "the real player keeps its connection");
        Pass("reconnecting as an existing connection needs that connection's secret");
    }

    public static void AddressesAreNotSharedByDefault()
    {
        var lan = new Lan();
        lan.Host();
        var a = lan.Join("alice", migrationPort: 7001);
        var b = lan.Join("bob", migrationPort: 7002);
        Check(b.Run(() => Connection.All.All(c => c.Info.Address == "")), "peers' IP addresses are private unless the lobby opts in");
        Check(a.Run(() => Networking.IsHostMigrationEnabled), "a graceful handoff is still available");
        Check(Networking.DefaultName.StartsWith("Player-", StringComparison.Ordinal) && Networking.DefaultName != Environment.UserName, "the default name is not the OS login");
        Pass("connection addresses are only published when the lobby shares them for host migration");
    }

    public static void RpcAndVoiceRecipientsAreDeduplicated()
    {
        var lan = new Lan();
        var host = lan.Host();
        var b = lan.Join("bob");
        var hostP = SpawnPlayer(host, "P");
        lan.Pump(0.3);
        var raw = JoinRaw(lan, "raw");
        var bobId = b.Run(() => Connection.Local.Id);
        var objectId = host.ObjectOf(hostP)!.Id;

        var args = new NetWriter();
        NetSerializer<string?>.Write(args, "x");
        var w = RawPeer.Message(MsgType.Rpc);
        w.WriteByte(0); // object
        w.WriteGuid(objectId);
        w.WriteInt32(host.World.GetComponentId(hostP, hostP));
        w.WriteInt32(NetworkTypeRegistry.FindRpc(typeof(Player).GetMethod(nameof(Player.Shout))!)!.Id);
        w.WriteGuid(raw.WelcomedAs);
        w.WriteByte(1); // recipient list
        w.WriteVarUInt(300);
        for (int i = 0; i < 300; i++)
            w.WriteGuid(i % 3 == 0 ? Guid.NewGuid() : bobId);
        w.WriteBytes(args.Span);
        raw.Send(w);
        lan.Pump(0.3);
        Check(Find(b, "P")!.Calls.Count(c => c.StartsWith("shout:x", StringComparison.Ordinal)) == 1, $"bob runs the RPC once: {string.Join(";", Find(b, "P")!.Calls)}");
        Check(!hostP.Calls.Any(c => c.StartsWith("shout:x", StringComparison.Ordinal)), "the host was not a recipient");

        int heard = 0;
        b.System.VoiceReceived += (_, _, _) => heard++;
        var v = RawPeer.Message(MsgType.Voice);
        v.WriteGuid(Guid.Empty);
        v.WriteBool(true);
        v.WriteVarUInt(200);
        for (int i = 0; i < 200; i++)
            v.WriteGuid(bobId);
        v.WriteBytes(new byte[] { 1, 2, 3 });
        raw.Send(v);
        lan.Pump(0.3);
        Check(heard == 1, $"bob hears one copy of the voice packet, not {heard}");
        Pass("RPC and voice recipient lists are deduplicated and filtered by the host");
    }

    public static void RepeatedFileRequestsQueueOneUpload()
    {
        var oldBudget = NetworkSystem.UploadBytesPerTick;
        NetworkSystem.UploadBytesPerTick = 1024;
        try
        {
            var lan = new Lan();
            var host = lan.Add("host");
            host.World.Files["res://music/big.ogg"] = new byte[200_000];
            host.System.StartHost(new LobbyConfig { Port = 7000, Name = "content" });
            host.Run(() => Check(NetworkFiles.Add("music/big.ogg"), "add a network file"));

            var stranger = new RawPeer(lan);
            lan.Pump(0.1);
            var early = RawPeer.Message(MsgType.FileRequest);
            early.WriteVarUInt(1);
            early.WriteByte(0);
            early.WriteString("music/big.ogg");
            stranger.Send(early);
            lan.Pump(0.1);
            Check(stranger.Of(MsgType.FileData).Count() == 0, "a peer that never said Hello gets no content");

            var raw = JoinRaw(lan, "raw");
            for (uint i = 0; i < 50; i++)
            {
                var r = RawPeer.Message(MsgType.FileRequest);
                r.WriteVarUInt(100 + i);
                r.WriteByte(0); // file
                r.WriteString("music/big.ogg");
                raw.Send(r);
            }
            lan.Step();
            Check(host.System.QueuedUploadCount(raw.WelcomedAs) == 1, $"one upload per file, not {host.System.QueuedUploadCount(raw.WelcomedAs)}");
            lan.Step();
            Check(raw.Of(MsgType.FileError).Count() == 49, $"the repeats are refused ({raw.Of(MsgType.FileError).Count()})");
            Pass("repeated requests for the same file queue one upload; peers that have not joined get nothing");
        }
        finally
        {
            NetworkSystem.UploadBytesPerTick = oldBudget;
        }
    }

    public static void HostRefusesForbiddenSpawns()
    {
        var lan = new Lan();
        var host = lan.Host();
        host.World.Forbidden.Add("prefab:crate");
        var a = lan.Join("alice");
        var b = lan.Join("bob");
        var bobConnection = a.Run(() => Connection.All.Single(c => c.Name == "bob"));

        var crate = a.World.Root.Add(new Crate<string> { Prefab = "crate", Name = "Bad" });
        a.Run(() => a.System.Spawn(crate, new NetworkSpawnOptions(), NetworkMode.Object));
        var forBob = (Player)a.World.Prefabs["player"]();
        forBob.Name = "Framed";
        a.World.Root.Add(forBob);
        a.Run(() => a.System.Spawn(forBob, new NetworkSpawnOptions { Owner = bobConnection }, NetworkMode.Object));
        lan.Pump(0.5);
        Check(host.World.FindPath("/root/Bad") == null && b.World.FindPath("/root/Bad") == null, "a source the game does not allow is not spawned or relayed");
        Check(host.World.FindPath("/root/Framed") == null && b.World.FindPath("/root/Framed") == null, "a client cannot spawn objects owned by somebody else");
        Check(host.World.Logs.Count(l => l.Contains("Refused spawn")) == 2, "both spawns were refused");
        var fine = SpawnPlayer(a, "Fine");
        lan.Pump(0.3);
        Check(Find(b, "Fine") != null, "allowed spawns still work");

        var world = new TestWorld(new TestClock(), "check");
        Check(!world.IsSpawnAllowed("class:OS"), "engine classes are never spawned for clients");
        _ = fine;
        Pass("the host refuses client spawns of forbidden sources and for other owners");
    }

    public static void DeltasForUnknownObjectsAreNotAcknowledged()
    {
        var lan = new Lan();
        var host = lan.Host();
        var raw = JoinRaw(lan, "raw");
        var hostP = SpawnPlayer(host, "Gone");
        lan.Pump(0.2);
        var goneId = host.ObjectOf(hostP)!.Id;
        host.World.Destroy(hostP);
        lan.Pump(0.2);

        NetWriter Delta(uint sequence, Guid id, ushort version)
        {
            var w = RawPeer.Message(MsgType.Delta);
            w.WriteVarUInt(sequence);
            w.WriteDouble(lan.Clock.Now);
            w.WriteVarUInt(1);
            w.WriteGuid(id);
            w.WriteVarUInt(version);
            w.WriteVarUInt(0);
            return w;
        }
        int Acks() => raw.Of(MsgType.DeltaAck).Count();
        int before = Acks();
        raw.Send(Delta(1, Guid.NewGuid(), 1));
        lan.Pump(0.1);
        Check(Acks() == before, "a delta for an object that has not arrived yet is not acknowledged (it is resent)");
        raw.Send(Delta(2, goneId, 1));
        lan.Pump(0.1);
        Check(Acks() == before + 1, "a delta for a destroyed object is acknowledged (it will never apply)");
        Pass("deltas are only acknowledged once they applied or can never apply");
    }

    public static void RefusedOwnershipChangeIsCorrected()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var hostP = SpawnPlayer(host, "Fixed", new NetworkSpawnOptions { Unowned = true, OwnerTransfer = OwnerTransfer.Fixed });
        lan.Pump(0.3);
        var aliceO = a.ObjectOf(Find(a, "Fixed")!)!;
        a.Run(() => aliceO.TakeOwnership());
        lan.Pump(0.3);
        Check(host.ObjectOf(hostP)!.IsUnowned, "the host refused the take");
        Check(aliceO.IsUnowned && !aliceO.IsOwner, "the client is told its take was refused");
        Find(a, "Fixed")!.Health = 1;
        lan.Pump(0.3);
        Check(hostP.Health == 100, "the refused client does not author values");
        Pass("a refused ownership change is corrected on the client that tried it");
    }

    public static void ChildObjectsAttachToTheirParentObject()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var b = lan.Join("bob");
        // Two roots with the same name and path: a path alone cannot tell them apart.
        SpawnPlayer(host, "Twin");
        var aliceTwin = SpawnPlayer(a, "Twin");
        lan.Pump(0.3);
        var hat = aliceTwin.Add(new Crate<string> { Prefab = "crate", Name = "Hat" });
        a.Run(() => Check(a.System.Spawn(hat, new NetworkSpawnOptions(), NetworkMode.Object), "spawn the child"));
        lan.Pump(0.3);
        var aliceTwinId = a.ObjectOf(aliceTwin)!.Id;
        foreach (var m in new[] { host, b })
        {
            var copy = m.World.Root.SelfAndDescendants().OfType<Crate<string>>().SingleOrDefault(n => n.Name == "Hat");
            Check(copy?.Parent != null && m.ObjectOf(copy.Parent)?.Id == aliceTwinId, $"{m.Name}: the child sits under alice's Twin");
        }
        Pass("child objects attach to their parent object, not to whatever has the parent's path");
    }

    public static void SuccessorTakesOverWithoutHandoff()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice", migrationPort: 7001);
        var b = lan.Join("bob", migrationPort: 7002);
        SpawnPlayer(host, "HostThing", new NetworkSpawnOptions { OrphanedMode = NetworkOrphaned.Host });
        lan.Pump(0.3);
        host.Run(() => host.System.Disconnect());
        Check(lan.PumpUntil(() => a.System.Migration == NetworkSystem.MigrationPhase.WaitingForHandoff, 2), "alice is named successor");
        // The leaving host dies silently before it sends the handoff.
        lan.Network.Crash(host.System.Transport!, notifyPeers: false);
        lan.Machines.Remove(host);
        bool done = lan.PumpUntil(() => a.Run(() => Networking.IsHost) && b.Run(() => Connection.Host?.Name) == "alice", 25);
        if (!done)
            foreach (var m in lan.Machines)
                foreach (var log in m.World.Logs) Console.WriteLine($"  [{m.Name}] {log}");
        Check(done, $"alice takes over after waiting for the handoff (alice phase {a.System.Migration}, bob host {b.Run(() => Connection.Host?.Name)})");
        Check(Find(b, "HostThing") != null, "the old host's objects survive");
        Pass("a successor whose handoff never arrives takes over with its own state");
    }

    public static void ServerPackagesNeedConsent()
    {
        var package = TestWorld.Package(("weapons/ak.json", "rifle"));
        var lan = new Lan();
        var host = lan.Add("host");
        host.World.Files["user://dlc/weapons.pck"] = package;
        host.System.StartHost(new LobbyConfig { Port = 7000, Name = "content" });
        host.Run(() => Check(ServerPackages.Add("user://dlc/weapons.pck"), "add a server package"));
        Check(!ServerPackages.AcceptFromHosts, "server packages are refused by default");
        var a = lan.Join("alice", settle: false);
        lan.Pump(1);
        Check(a.Ended.Any(e => e.Contains("does not accept")) && !a.World.Files.ContainsKey("res://weapons/ak.json"), $"a client that did not accept packages leaves: {string.Join(";", a.Ended)}");

        IReadOnlyList<string>? asked = null;
        ServerPackages.Consent = names => { asked = names; return true; };
        try
        {
            var b = lan.Join("bob", settle: false);
            Check(lan.PumpUntil(() => b.System.Phase == ClientPhase.Active, 5), "a client that consents joins");
            Check(asked?.SequenceEqual(new[] { "user://dlc/weapons.pck" }) == true && Text(b.World, "res://weapons/ak.json") == "rifle", "consent is asked with the package names");
        }
        finally
        {
            ServerPackages.Consent = null;
        }

        foreach (var path in new[] { "ui/hud.js", "ui/hud.mjs", "ui/hud.xml", "maps/a.tscn", "maps/a.scn", "items/a.tres", "items/a.res", "x.pck", "x.zip", "x.gdshader" })
            Check(!NetworkFiles.IsLegalDownload(path), $"{path} is never downloaded as a network file");
        Check(NetworkFiles.IsLegalDownload("ui/hud.css") && NetworkFiles.IsLegalDownload("music/a.ogg"), "plain content still is");
        Pass("server packages need the player's consent; scripts, layouts, scenes and resources are never network files");
    }

    public static void MalformedInputIsRejected()
    {
        bool threw = false;
        try { new NetReader(new byte[] { 0x80, 0x80, 0x80, 0x80, 0x08 }).ReadBytes(); }
        catch (NetReadException) { threw = true; }
        Check(threw, "a length prefix past int.MaxValue is a NetReadException, not an overflow");
        threw = false;
        try { new NetReader(new byte[] { 0x80, 0x80, 0x80, 0x80, 0x08 }).ReadString(); }
        catch (NetReadException) { threw = true; }
        Check(threw, "the same for strings");

        int cached = NetTypes.CachedNameCount;
        for (int i = 0; i < 100; i++)
        {
            var w = new NetWriter();
            w.WriteByte(0); // named
            w.WriteString("Nope");
            w.WriteString("Nope.Type" + i);
            threw = false;
            try { NetTypes.Read(new NetReader(w.ToArray())); }
            catch (NetReadException) { threw = true; }
            Check(threw, "unknown types are refused");
        }
        Check(NetTypes.CachedNameCount == cached, "unknown type names are not cached");
        foreach (var type in new[] { typeof(System.IO.FileInfo), typeof(Type), typeof(Action) })
        {
            var w = new NetWriter();
            NetTypes.Write(w, type);
            threw = false;
            try { NetTypes.Read(new NetReader(w.ToArray())); }
            catch (NetReadException) { threw = true; }
            Check(threw, $"{type} is not a type a peer may close an RPC over");
        }
        var ok = new NetWriter();
        NetTypes.Write(ok, typeof(List<int>));
        Check(NetTypes.Read(new NetReader(ok.ToArray())) == typeof(List<int>), "plain data types still resolve");
        Pass("oversized lengths, unknown and framework types are refused without growing caches");
    }

    public static void HotReloadKeepsObjectsNetworked()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var player = SpawnPlayer(host, "Reloaded");
        lan.Pump(0.3);
        var id = host.ObjectOf(player)!.Id;

        // What a script reload does to a Godot node: a new managed wrapper for the same object, the old one dead.
        var replacement = (Player)host.World.Prefabs["player"]();
        replacement.Name = player.Name;
        replacement.Health = player.Health;
        player.ReplaceWith(replacement);
        var successors = new Dictionary<object, object>(ReferenceEqualityComparer.Instance) { [player] = replacement };
        var previous = NetworkBackend.ReloadSuccessor;
        NetworkBackend.ReloadSuccessor = old => successors.TryGetValue(old, out var next) ? next : null;
        try
        {
            lan.Pump(0.3);
            Check(Find(a, "Reloaded") != null, "the object is not destroyed for everyone by a reload");
            Check(host.ObjectOf(replacement)?.Id == id, "the session follows the new object");
            replacement.Health = 42;
            lan.Pump(0.3);
            Check(Find(a, "Reloaded")!.Health == 42, "[Sync] values of the new object replicate");
            host.Run(() => replacement.Shout("after"));
            lan.Pump(0.2);
            Check(Find(a, "Reloaded")!.Calls.Any(c => c.StartsWith("shout:after", StringComparison.Ordinal)), "RPCs on the new object work");

            // The engine's commit notification does the same without waiting for a tick.
            var second = (Player)host.World.Prefabs["player"]();
            second.Name = replacement.Name;
            replacement.ReplaceWith(second);
            host.Run(() => NetworkBackend.NotifyReloadCommitted(old => ReferenceEquals(old, replacement) ? second : null));
            Check(host.ObjectOf(second)?.Id == id, "NotifyReloadCommitted rebinds at once");
        }
        finally
        {
            NetworkBackend.ReloadSuccessor = previous;
        }
        Pass("a hot reload rebinds networked objects to their new wrappers instead of destroying them");
    }
}
