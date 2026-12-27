using Iron.Networking;

namespace Iron.Networking.Tests;

/// <summary>A networked test component: synced members of every flavor and one RPC of every kind.</summary>
public class Player : TestNode, INetworkSpawn
{
    [Sync] public int Health { get; set; } = 100;
    [Sync] public string? Title;
    [Sync(SyncFlags.FromHost)] public int Score { get; set; }
    [HostSync] public int Round { get; set; }
    [Sync(SyncFlags.Interpolate)] public float Speed { get; set; }
    [Sync] public NetList<int> Items { get; set; } = new();
    [Sync] public NetDictionary<string, int> Inventory { get; set; } = new();
    [Sync] private int _secret;

    public int Secret { get => _secret; set => _secret = value; }
    public List<string> Calls { get; } = new();
    public Connection? SpawnedOwner;
    public int SpawnCount;

    public static List<string> StaticCalls { get; } = new();

    public void OnNetworkSpawn(Connection? owner)
    {
        SpawnCount++;
        SpawnedOwner = owner;
    }

    private void Record(string what) => Calls.Add($"{what}@{Connection.Local.Name} from {Rpc.Caller.Name}");

    [Rpc.Broadcast] public void Shout(string text) => Record("shout:" + text);
    [Rpc.Broadcast(NetFlags.Unreliable)] public void Ping(int n) => Record("ping:" + n);
    [Rpc.Owner] public void TellOwner(int value) => Record("owner:" + value);
    [Rpc.Host] public void TellHost(int value) => Record("host:" + value);
    [Rpc.Broadcast(NetFlags.OwnerOnly)] public void OwnerOnly() => Record("owneronly");
    [Rpc.Broadcast(NetFlags.HostOnly)] public void HostOnly() => Record("hostonly");
    [Rpc.Broadcast]
    public void Collection(List<int> values, Dictionary<string, int> map, int[]? array, Guid id) =>
        Record($"coll:{string.Join(",", values)}|{string.Join(",", map.OrderBy(p => p.Key).Select(p => p.Key + "=" + p.Value))}|{(array == null ? "null" : string.Join(",", array))}|{id}");

    [Rpc.Broadcast] public static void Announce(string text) => StaticCalls.Add($"announce:{text}@{Connection.Local.Name} from {Rpc.Caller.Name}");
    [Rpc.Broadcast] public void Pick<TItem>(TItem item, in Guid id) => Record($"pick:{typeof(TItem).Name}:{item}:{id}");
    [Rpc.Broadcast] public void Measure(in double meters, ref readonly int count) => Record($"measure:{meters}:{count}");
}

/// <summary>A generic networked component: [Sync] members and RPCs in a generic type, generic RPC methods, 'in' parameters.</summary>
public class Crate<T> : TestNode
{
    [Sync] public T? Value { get; set; }
    [Sync(SyncFlags.FromHost)] public List<T> History = new();
    public List<string> Calls { get; } = new();
    public static List<string> StaticCalls { get; } = new();

    private void Record(string what) => Calls.Add($"{what}@{Connection.Local.Name} from {Rpc.Caller.Name}");

    [Rpc.Broadcast] public void Put(T value) => Record("put:" + value);
    [Rpc.Broadcast] public void Tag<TTag>(T value, TTag tag, in int count) => Record($"tag:{value}:{typeof(TTag).Name}:{Describe(tag)}:{count}");
    [Rpc.Host] public void Ask<TKey>(TKey key) where TKey : notnull, IComparable<TKey> => Record($"ask:{typeof(TKey).Name}:{key}");
    [Rpc.Broadcast]
    public static void Announce<TMessage>(TMessage message) =>
        StaticCalls.Add($"announce<{typeof(T).Name},{typeof(TMessage).Name}>:{Describe(message)}@{Connection.Local.Name}");

    private static string Describe(object? value) => value is System.Collections.IEnumerable e and not string ? string.Join(",", e.Cast<object>()) : value?.ToString() ?? "null";
}

/// <summary>A closed subclass of a generic networked type.</summary>
public class IntCrate : Crate<int>
{
    [Sync] public int Extra { get; set; }
}

/// <summary>A component below the root, to check component addressing.</summary>
public class Gun : TestNode
{
    [Sync] public int Ammo { get; set; } = 10;
    public List<string> Calls { get; } = new();

    [Rpc.Broadcast] public void Fire(int shots) => Calls.Add($"fire:{shots}@{Connection.Local.Name}");
}

public sealed class Listener : TestNode, INetworkListener, ISceneStartup
{
    public List<string> Events { get; } = new();
    public bool RejectEveryone;

    public bool AcceptConnection(Connection connection, ref string reason)
    {
        if (!RejectEveryone)
            return true;
        reason = "go away";
        return false;
    }

    public void OnConnected(Connection connection) => Events.Add("connected:" + connection.Name);
    public void OnDisconnected(Connection connection) => Events.Add("disconnected:" + connection.Name);
    public void OnActive(Connection connection) => Events.Add("active:" + connection.Name);
    public void OnBecameHost(Connection previousHost) => Events.Add("becamehost:" + previousHost.Name);
    public void OnHostChanged(Connection previousHost, Connection newHost) => Events.Add($"hostchanged:{previousHost.Name}->{newHost.Name}");
    public void OnHostInitialize() => Events.Add("hostinit");
    public void OnClientInitialize() => Events.Add("clientinit");
}

internal sealed class Machine
{
    public required string Name;
    public required TestWorld World;
    public required NetworkSystem System;
    public required Listener Listener;
    public readonly List<string> Ended = new();

    public IDisposable Use() => System.Push();

    public T Run<T>(Func<T> action)
    {
        using var scope = System.Push();
        return action();
    }

    public void Run(Action action)
    {
        using var scope = System.Push();
        action();
    }

    public NetworkObject? ObjectOf(TestNode node) => Run(() => Networking.FindObjectOf(node));
}

internal sealed class Lan
{
    public readonly TestClock Clock = new();
    public readonly LoopbackNetwork Network = new();

    /// <summary>Wraps <see cref="Network"/> for the machines added after it is set (see <see cref="TapFactory"/>).</summary>
    public INetTransportFactory? Factory;
    public readonly List<Machine> Machines = new();

    /// <summary>Transports polled every step besides the machines' own (raw test peers).</summary>
    public readonly List<Action> Pollers = new();

    /// <summary>Runs on every new machine's world before it hosts or joins.</summary>
    public Action<TestWorld>? Prepare;

    public Machine Add(string name)
    {
        Networking.LocalName = name;
        var world = new TestWorld(Clock, name);
        Prepare?.Invoke(world);
        var listener = world.Root.Add(new Listener { Name = "Listener" });
        world.Prefabs["crate"] = () => new Crate<string> { Prefab = "crate" };
        world.Prefabs["intcrate"] = () => new IntCrate { Prefab = "intcrate" };
        world.Prefabs["player"] = () =>
        {
            var player = new Player { Prefab = "player" };
            player.Add(new Gun { Name = "Gun" });
            return player;
        };
        var system = new NetworkSystem(world, Factory ?? Network);
        var machine = new Machine { Name = name, World = world, System = system, Listener = listener };
        system.Ended += reason => machine.Ended.Add(reason);
        Machines.Add(machine);
        return machine;
    }

    public Machine Host(string name = "host", LobbyConfig? config = null)
    {
        var machine = Add(name);
        machine.System.StartHost(config ?? new LobbyConfig { Port = 7000, Name = "test lobby" });
        return machine;
    }

    public Machine Join(string name, int port = 7000, bool settle = true, int migrationPort = -1)
    {
        var machine = Add(name);
        machine.System.LocalMigrationPort = migrationPort;
        machine.Run(() => machine.System.StartClient("loopback:" + port));
        if (settle)
            Pump(0.3);
        return machine;
    }

    public void Step(double dt = 1.0 / 60.0)
    {
        Clock.Now += dt;
        foreach (var poll in Pollers.ToList())
            poll();
        foreach (var machine in Machines.ToList())
        {
            machine.System.Tick();
            // As the Godot integration does: a physics frame and a process frame per step.
            machine.System.BeginInputFrame(fixedStep: true);
            machine.System.BeginInputFrame(fixedStep: false);
        }
    }

    public void Pump(double seconds)
    {
        int steps = (int)Math.Ceiling(seconds * 60);
        for (int i = 0; i < steps; i++)
            Step();
    }

    public bool PumpUntil(Func<bool> condition, double timeout = 10)
    {
        int steps = (int)Math.Ceiling(timeout * 60);
        for (int i = 0; i < steps; i++)
        {
            if (condition())
                return true;
            Step();
        }
        return condition();
    }
}

internal static partial class SessionTests
{
    private static int _passed;

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    private static void Pass(string name)
    {
        _passed++;
        Console.WriteLine("PASS " + name);
    }

    public static int RunAll()
    {
        // The Godot integration installs itself on first use; its input hooks call into the engine, which is not
        // running here. Tests install their own input where they need it.
        NetworkBackend.EnsureEngineHooks();
        NetworkBackend.Input = null;
        NetworkBackend.DefaultInputActions = null;
        NetworkBackend.IsFixedUpdate = null;
        NetworkBackend.ReloadSuccessor = null;
        CodecRoundTrips();
        DeltaSnapshotTracking();
        InterpolationBufferQueries();
        HandshakeAndConnections();
        RejectedJoin();
        SpawnReplicatesWithInitialState();
        ClientSpawnAndPermissions();
        SyncConvergesAndRespectsAuthority();
        NetworkCollectionEvents();
        CollectionEventsReplicate();
        SyncInterpolates();
        RpcKindsRouteCorrectly();
        RpcFlagsAndFilters();
        StaticRpcAndOfflineRpc();
        GenericSyncAndRpcs();
        GenericRpcTypeArgumentsAreChecked();
        ReflectionAndBoxedRpcCalls();
        OwnershipRules();
        OrphanedModesOnDisconnect();
        DespawnAndRefresh();
        StringTablesAndLobbyData();
        CullingByVisibility();
        LateJoinerGetsSnapshot();
        NetworkFilesAndServerPackages();
        ContentFailures();
        HostMigrationHandsOff();
        MessageCodecRejectsUnsupportedTypes();
        TypedMessagesAndRequests();
        UserCommandsReplicateInput();
        SlowPacketHandlerDoesNotLoseHost();
        HostCrashMigratesAfterTimeout();
        HostDropMigratesAtOnce();
        UnreachableSuccessorIsSkipped();
        HostLossEndsSessionWithoutMigration();
        HotReloadDrainsLiveSession();
        CoordinatorReloadsDrainedSession();
        RunHardening();
        RunWire();
        RunJoinAccessTests();
        RunMountTests();
        RunStats();
        RunSecurity();
        RunChat();
        RunBandwidth();
        RunMigration();
        RunTuning();
        return _passed;
    }

    private static Player SpawnPlayer(Machine machine, string name, NetworkSpawnOptions? options = null)
    {
        var player = (Player)machine.World.Prefabs["player"]();
        player.Name = name;
        machine.World.Root.Add(player);
        machine.Run(() => Check(machine.System.Spawn(player, options ?? new NetworkSpawnOptions(), NetworkMode.Object), "spawn failed"));
        return player;
    }

    private static Player? Find(Machine machine, string name) => machine.World.FindPath("/root/" + name) as Player;

    public static void CodecRoundTrips()
    {
        var w = new NetWriter();
        w.WriteBool(true);
        w.WriteVarUInt(300);
        w.WriteVarInt(-5);
        w.WriteString(null);
        w.WriteString("héllo");
        w.WriteDouble(1.5);
        var g = Guid.NewGuid();
        w.WriteGuid(g);
        NetSerializer<List<int>?>.Write(w, new List<int> { 1, 2, 3 });
        NetSerializer<Dictionary<string, float>?>.Write(w, new Dictionary<string, float> { ["a"] = 1.5f });
        NetSerializer<int?>.Write(w, null);
        NetSerializer<int?>.Write(w, 7);
        NetSerializer<NetFlags>.Write(w, NetFlags.HostOnly);
        NetSerializer<string[]?>.Write(w, new[] { "x", null!, "z" });
        var r = new NetReader(w.ToArray());
        Check(r.ReadBool(), "bool");
        Check(r.ReadVarUInt() == 300, "varuint");
        Check(r.ReadVarInt() == -5, "varint");
        Check(r.ReadString() == null, "null string");
        Check(r.ReadString() == "héllo", "string");
        Check(r.ReadDouble() == 1.5, "double");
        Check(r.ReadGuid() == g, "guid");
        Check(NetSerializer<List<int>?>.Read(r)!.SequenceEqual(new[] { 1, 2, 3 }), "list");
        Check(NetSerializer<Dictionary<string, float>?>.Read(r)!["a"] == 1.5f, "dictionary");
        Check(NetSerializer<int?>.Read(r) == null, "nullable null");
        Check(NetSerializer<int?>.Read(r) == 7, "nullable value");
        Check(NetSerializer<NetFlags>.Read(r) == NetFlags.HostOnly, "enum");
        var strings = NetSerializer<string[]?>.Read(r)!;
        Check(strings.Length == 3 && strings[0] == "x" && strings[1] == null && strings[2] == "z", "array");
        Check(r.Remaining == 0, "reader consumed everything");
        bool threw = false;
        try { new NetReader(new byte[] { 1 }).ReadInt32(); } catch (NetReadException) { threw = true; }
        Check(threw, "truncated read must throw NetReadException");
        Pass("codec round-trips primitives, strings, collections, nullables, enums; truncation throws");
    }

    public static void DeltaSnapshotTracking()
    {
        var local = new LocalSnapshotState();
        var a = Guid.NewGuid();
        Check(local.Set(1, new byte[] { 1, 2 }, a), "first set is a change");
        Check(!local.Set(1, new byte[] { 1, 2 }, a), "same bytes are not a change");
        Check(local.Set(1, new byte[] { 1, 3 }, a), "different bytes are a change");
        var sent = new ConnectionObjectState();
        sent.EnsureSize(local.Entries.Count);
        var entry = local.Entries[0];
        Check(sent.NeedsSend(entry, 0, 0.25), "unacked change needs sending");
        sent.MarkSent(entry, 0);
        Check(!sent.NeedsSend(entry, 0.1, 0.25), "recently sent change waits for ack");
        Check(sent.NeedsSend(entry, 0.3, 0.25), "unacked change is resent after the resend interval");
        var remote = new RemoteSnapshotState();
        Check(remote.Accept(5, 10), "first snapshot accepted");
        Check(!remote.Accept(5, 9), "older snapshot rejected");
        Check(remote.Accept(5, 11), "newer snapshot accepted");
        Pass("delta snapshots detect changes, track per-connection sends and reject stale values");
    }

    public static void InterpolationBufferQueries()
    {
        var buffer = new InterpolationBuffer<float>(NetInterpolators.Get<float>()!);
        buffer.Add(0f, 0.0);
        buffer.Add(10f, 1.0);
        Check(Math.Abs(buffer.Query(0.5) - 5f) < 1e-4, "midpoint interpolates");
        Check(buffer.Query(2.0) == 10f, "past the newest sample holds the newest value");
        Check(buffer.Query(-1.0) == 0f, "before the oldest sample holds the oldest value");
        buffer.CullOlderThan(0.5);
        Check(buffer.Count == 1, "culling drops samples older than the cutoff");
        Pass("interpolation buffer lerps between samples, holds at the ends, culls old entries");
    }

    public static void HandshakeAndConnections()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var b = lan.Join("bob");
        foreach (var m in lan.Machines)
        {
            var names = m.Run(() => Connection.All.Select(c => c.Name).OrderBy(n => n).ToArray());
            Check(names.SequenceEqual(new[] { "alice", "bob", "host" }), $"{m.Name} sees {string.Join(",", names)}");
            Check(m.Run(() => Connection.Host?.Name) == "host", $"{m.Name} host connection");
            Check(m.Run(() => Networking.IsHost) == (m == host), $"{m.Name} IsHost");
            Check(m.Run(() => Networking.IsActive), $"{m.Name} IsActive");
            Check(!m.Run(() => Networking.IsConnecting), $"{m.Name} still connecting");
        }
        Check(a.Run(() => Networking.IsClient), "client flag");
        Check(a.Run(() => Connection.Local.Name) == "alice", "local connection name");
        Check(host.Listener.Events.Contains("hostinit"), "OnHostInitialize");
        Check(a.Listener.Events.Contains("clientinit"), "OnClientInitialize");
        Check(host.Listener.Events.Contains("connected:alice") && host.Listener.Events.Contains("active:alice"), "host OnConnected/OnActive");
        Check(!a.Listener.Events.Any(e => e.StartsWith("active:") || e.StartsWith("connected:")), "connection events are host-only (s&box)");
        Check(a.Run(() => Connection.Local.Ping) >= 0, "ping");
        Check(host.Run(() => Connection.Find(a.Run(() => Connection.Local.Id))!.IsActive), "connection active on host");

        // Client disconnect.
        b.Run(() => b.System.Disconnect());
        lan.Pump(0.3);
        Check(b.Ended.Count == 1, "client session ended");
        Check(host.Run(() => Connection.All.Count) == 2, "host dropped the client");
        Check(a.Run(() => Connection.All.Count) == 2, "other client dropped the client");
        Check(host.Listener.Events.Contains("disconnected:bob") && !a.Listener.Events.Contains("disconnected:bob"), "OnDisconnected on the host only");
        Pass("handshake, connection list, host/client flags, listener events and client disconnect");
    }

    public static void RejectedJoin()
    {
        var lan = new Lan();
        var host = lan.Host(config: new LobbyConfig { Port = 7000, Password = "secret" });
        Networking.Password = "wrong";
        var a = lan.Join("alice");
        Networking.Password = "";
        Check(a.Ended.Count == 1, "wrong password must end the session");
        Check(host.Run(() => Connection.All.Count) == 1, "rejected client never listed");
        host.Listener.RejectEveryone = true;
        Networking.Password = "secret";
        var b = lan.Join("bob");
        Networking.Password = "";
        Check(b.Ended.Count == 1 && b.Ended[0].Contains("go away"), $"AcceptConnection reason must reach the client: {string.Join(";", b.Ended)}");

        var full = new Lan();
        full.Host(config: new LobbyConfig { Port = 7000, MaxPlayers = 2 });
        full.Join("one");
        var two = full.Join("two");
        Check(two.Ended.Count == 1, "full lobby rejects");
        Pass("password, AcceptConnection and max players reject joins with a reason");
    }

    public static void SpawnReplicatesWithInitialState()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var b = lan.Join("bob");
        var player = SpawnPlayer(host, "P1");
        player.Health = 42;
        player.Title = "boss";
        player.X = 3;
        player.Secret = 9;
        player.Find<Gun>()!.Ammo = 5;
        lan.Pump(0.3);
        foreach (var m in new[] { a, b })
        {
            var copy = Find(m, "P1");
            Check(copy != null, $"{m.Name} has the spawned object");
            Check(copy!.Health == 42 && copy.Title == "boss" && copy.Secret == 9, $"{m.Name} initial state: {copy.Health} {copy.Title} {copy.Secret}");
            Check(copy.Find<Gun>()!.Ammo == 5, $"{m.Name} child component state");
            Check(copy.SpawnCount == 1, $"{m.Name} OnNetworkSpawn once");
            var obj = m.ObjectOf(copy)!;
            Check(obj.IsProxy && !obj.IsOwner, $"{m.Name} proxy");
            Check(obj.Id == host.ObjectOf(player)!.Id, "same network id");
        }
        Check(player.SpawnCount == 1 && player.SpawnedOwner?.Name == "host", "host spawn owner defaults to the spawner");
        Check(!host.ObjectOf(player)!.IsProxy, "owner is not a proxy");
        Pass("NetworkSpawn replicates objects, child components and initial [Sync] state; OnNetworkSpawn runs once");
    }

    public static void ClientSpawnAndPermissions()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var b = lan.Join("bob");
        var mine = SpawnPlayer(a, "AliceBall");
        mine.Health = 7;
        lan.Pump(0.3);
        Check(Find(host, "AliceBall")?.Health == 7 && Find(b, "AliceBall")?.Health == 7, "client spawn relays through host");
        Check(host.ObjectOf(Find(host, "AliceBall")!)!.Owner?.Name == "alice", "client spawn owned by the client");
        Check(host.ObjectOf(Find(host, "AliceBall")!)!.IsCreator == false && b.ObjectOf(Find(b, "AliceBall")!)!.CreatorId == a.Run(() => Connection.Local.Id), "creator recorded");

        // Revoke spawning for alice.
        host.Run(() => Connection.All.First(c => c.Name == "alice").CanSpawnObjects = false);
        lan.Pump(0.2);
        Check(!a.Run(() => Connection.Local.CanSpawnObjects), "permission replicated to the client");
        var denied = (Player)a.World.Prefabs["player"]();
        denied.Name = "Denied";
        a.World.Root.Add(denied);
        bool spawned = a.Run(() => a.System.Spawn(denied, new NetworkSpawnOptions(), NetworkMode.Object));
        lan.Pump(0.3);
        Check(!spawned || Find(host, "Denied") == null, "host must reject spawns without permission");
        Check(Find(b, "Denied") == null, "rejected spawn must not reach other clients");
        Pass("clients spawn objects through the host; CanSpawnObjects is enforced and replicated");
    }

    public static void SyncConvergesAndRespectsAuthority()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var b = lan.Join("bob");
        var hostCopy = SpawnPlayer(host, "P", new NetworkSpawnOptions { Owner = host.Run(() => Connection.All.First(c => c.Name == "alice")) });
        lan.Pump(0.3);
        var aliceCopy = Find(a, "P")!;
        var bobCopy = Find(b, "P")!;
        Check(a.ObjectOf(aliceCopy)!.IsOwner, "alice owns the object");

        aliceCopy.Health = 55;
        aliceCopy.Items.Add(4);
        aliceCopy.Items.Add(5);
        aliceCopy.Title = null;
        lan.Pump(0.3);
        Check(hostCopy.Health == 55 && bobCopy.Health == 55, $"owner changes converge ({hostCopy.Health}, {bobCopy.Health})");
        Check(bobCopy.Items.SequenceEqual(new[] { 4, 5 }) && hostCopy.Items.SequenceEqual(new[] { 4, 5 }), "NetList converges");
        Check(bobCopy.Title == null, "null value converges");

        // A proxy cannot author owner members: its local change is overwritten or ignored.
        bobCopy.Health = 1;
        lan.Pump(0.3);
        Check(hostCopy.Health == 55 && aliceCopy.Health == 55, "proxy changes must not propagate");

        // FromHost members: only the host authors.
        aliceCopy.Score = 99;
        hostCopy.Score = 3;
        hostCopy.Round = 2;
        lan.Pump(0.3);
        Check(aliceCopy.Score == 3 && bobCopy.Score == 3 && aliceCopy.Round == 2, $"FromHost members come from the host ({aliceCopy.Score}, {bobCopy.Score})");

        // Unreliable packet loss: values still converge through resends.
        lan.Network.UnreliableLoss = 0.5;
        for (int i = 0; i < 10; i++)
        {
            aliceCopy.Health = 200 + i;
            lan.Pump(0.05);
        }
        lan.PumpUntil(() => bobCopy.Health == 209 && hostCopy.Health == 209, 5);
        lan.Network.UnreliableLoss = 0;
        Check(bobCopy.Health == 209 && hostCopy.Health == 209, $"converges under 50% loss ({hostCopy.Health}, {bobCopy.Health})");
        Pass("[Sync] values converge from the owner, FromHost from the host, proxies cannot author, loss is recovered");
    }

    public static void SyncInterpolates()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var p = SpawnPlayer(host, "Mover");
        lan.Pump(0.3);
        var copy = Find(a, "Mover")!;
        // Move linearly; the proxy should trail by about InterpolationTime and land on values between samples.
        var seen = new List<float>();
        for (int i = 0; i < 60; i++)
        {
            p.X = i;
            p.Speed = i * 2;
            lan.Step();
            seen.Add(copy.X);
        }
        Check(seen.Any(v => v != Math.Floor(v)), "interpolated values fall between network samples");
        Check(copy.X < p.X && copy.X > p.X - 20, $"proxy trails the owner ({copy.X} vs {p.X})");
        lan.Pump(0.5);
        Check(Math.Abs(copy.X - p.X) < 1e-3 && Math.Abs(copy.Speed - p.Speed) < 1e-3, $"interpolation settles on the final value ({copy.X}, {copy.Speed})");
        // NoInterpolation flag snaps.
        var snap = SpawnPlayer(host, "Snapper", new NetworkSpawnOptions { Flags = NetworkFlags.NoInterpolation });
        lan.Pump(0.3);
        var snapCopy = Find(a, "Snapper")!;
        snap.X = 10;
        lan.Pump(0.1);
        Check(snapCopy.X == 10, "NoInterpolation applies values directly");
        Pass("[Sync(Interpolate)] and transform values interpolate on proxies and settle; NoInterpolation snaps");
    }

    public static void RpcKindsRouteCorrectly()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var b = lan.Join("bob");
        var hostP = SpawnPlayer(host, "R", new NetworkSpawnOptions { Owner = host.Run(() => Connection.All.First(c => c.Name == "alice")) });
        lan.Pump(0.3);
        var aliceP = Find(a, "R")!;
        var bobP = Find(b, "R")!;

        b.Run(() => bobP.Shout("hi"));
        lan.Pump(0.2);
        foreach (var p in new[] { hostP, aliceP, bobP })
            Check(p.Calls.Count(c => c.StartsWith("shout:hi@") && c.EndsWith("from bob")) == 1, $"broadcast reaches everyone once with Rpc.Caller: {string.Join(";", p.Calls)}");

        b.Run(() => bobP.TellOwner(5));
        lan.Pump(0.2);
        Check(aliceP.Calls.Contains("owner:5@alice from bob") && !hostP.Calls.Any(c => c.StartsWith("owner")) && !bobP.Calls.Any(c => c.StartsWith("owner")), "Rpc.Owner runs only on the owner");

        a.Run(() => aliceP.TellHost(6));
        lan.Pump(0.2);
        Check(hostP.Calls.Contains("host:6@host from alice") && !aliceP.Calls.Any(c => c.StartsWith("host:")), "Rpc.Host runs only on the host");

        host.Run(() => hostP.TellHost(7));
        Check(hostP.Calls.Contains("host:7@host from host"), "Rpc.Host on the host runs immediately");

        var gun = bobP.Find<Gun>()!;
        b.Run(() => gun.Fire(3));
        lan.Pump(0.2);
        Check(hostP.Find<Gun>()!.Calls.Contains("fire:3@host") && aliceP.Find<Gun>()!.Calls.Contains("fire:3@alice") && gun.Calls.Contains("fire:3@bob"), "RPC on a child component is routed to the same component");

        a.Run(() => aliceP.Collection(new List<int> { 1, 2 }, new Dictionary<string, int> { ["k"] = 3 }, null, Guid.Empty));
        lan.Pump(0.2);
        Check(bobP.Calls.Any(c => c.StartsWith("coll:1,2|k=3|null|00000000")), "RPC arguments: collections, null arrays, guids");

        lan.Network.UnreliableLoss = 0;
        a.Run(() => aliceP.Ping(1));
        lan.Pump(0.2);
        Check(bobP.Calls.Any(c => c.StartsWith("ping:1@bob")), "unreliable RPC delivered");
        Pass("Rpc.Broadcast/Owner/Host route to the right machines with Rpc.Caller; child components and complex arguments");
    }

    public static void RpcFlagsAndFilters()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var b = lan.Join("bob");
        var hostP = SpawnPlayer(host, "F", new NetworkSpawnOptions { Owner = host.Run(() => Connection.All.First(c => c.Name == "alice")) });
        lan.Pump(0.3);
        var aliceP = Find(a, "F")!;
        var bobP = Find(b, "F")!;

        b.Run(() => bobP.OwnerOnly());
        lan.Pump(0.2);
        Check(!hostP.Calls.Concat(aliceP.Calls).Concat(bobP.Calls).Any(c => c.StartsWith("owneronly")), "OwnerOnly rejects non-owners (including locally)");
        a.Run(() => aliceP.OwnerOnly());
        lan.Pump(0.2);
        Check(new[] { hostP, aliceP, bobP }.All(p => p.Calls.Any(c => c.StartsWith("owneronly"))), "OwnerOnly allows the owner");

        a.Run(() => aliceP.HostOnly());
        lan.Pump(0.2);
        Check(!hostP.Calls.Concat(bobP.Calls).Concat(aliceP.Calls).Any(c => c.StartsWith("hostonly")), "HostOnly rejects clients");
        host.Run(() => hostP.HostOnly());
        lan.Pump(0.2);
        Check(new[] { hostP, aliceP, bobP }.All(p => p.Calls.Any(c => c.StartsWith("hostonly"))), "HostOnly allows the host");

        // Filters.
        a.Run(() =>
        {
            using (Rpc.FilterInclude(c => c.Name == "bob"))
                aliceP.Shout("onlybob");
            using (Rpc.FilterExclude(c => c.Name == "bob"))
                aliceP.Shout("notbob");
        });
        lan.Pump(0.2);
        Check(bobP.Calls.Any(c => c.StartsWith("shout:onlybob")) && !hostP.Calls.Any(c => c.StartsWith("shout:onlybob")) && !aliceP.Calls.Any(c => c.StartsWith("shout:onlybob")), "FilterInclude");
        Check(!bobP.Calls.Any(c => c.StartsWith("shout:notbob")) && hostP.Calls.Any(c => c.StartsWith("shout:notbob")) && aliceP.Calls.Any(c => c.StartsWith("shout:notbob")), "FilterExclude");
        bool nested = false;
        a.Run(() =>
        {
            using (Rpc.FilterInclude(c => true))
            {
                try { using (Rpc.FilterInclude(c => true)) { } } catch (InvalidOperationException) { nested = true; }
            }
        });
        Check(nested, "nested filters throw");
        Pass("NetFlags.OwnerOnly/HostOnly permissions and Rpc.FilterInclude/FilterExclude");
    }

    public static void StaticRpcAndOfflineRpc()
    {
        Player.StaticCalls.Clear();
        // Offline: RPCs just run locally.
        var offline = new Player();
        offline.Shout("solo");
        Check(offline.Calls.Count == 1 && offline.Calls[0].StartsWith("shout:solo"), "offline RPC runs locally");

        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        a.Run(() => Player.Announce("static"));
        lan.Pump(0.2);
        Check(Player.StaticCalls.Contains("announce:static@alice from alice") && Player.StaticCalls.Contains("announce:static@host from alice"), $"static RPC broadcast: {string.Join(";", Player.StaticCalls)}");
        Pass("static RPCs broadcast; RPCs without a session run locally");
    }

    private static T SpawnPrefab<T>(Machine machine, string prefab, string name) where T : TestNode
    {
        var node = (T)machine.World.Prefabs[prefab]();
        node.Name = name;
        machine.World.Root.Add(node);
        machine.Run(() => Check(machine.System.Spawn(node, new NetworkSpawnOptions(), NetworkMode.Object), "spawn failed"));
        return node;
    }

    public static void GenericSyncAndRpcs()
    {
        Crate<int>.StaticCalls.Clear();
        Crate<string>.StaticCalls.Clear();
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var b = lan.Join("bob");
        var hostCrate = SpawnPrefab<Crate<string>>(host, "crate", "C");
        var hostInt = SpawnPrefab<IntCrate>(host, "intcrate", "I");
        hostCrate.Value = "gold";
        hostCrate.History.Add("a");
        hostInt.Value = 42;
        hostInt.Extra = 7;
        lan.Pump(0.4);
        var aliceCrate = a.World.FindPath("/root/C") as Crate<string>;
        var bobInt = b.World.FindPath("/root/I") as IntCrate;
        Check(aliceCrate != null && bobInt != null, "generic objects spawn on clients");
        Check(aliceCrate!.Value == "gold" && aliceCrate.History.SequenceEqual(new[] { "a" }), $"[Sync] in a generic type: {aliceCrate.Value}");
        Check(bobInt!.Value == 42 && bobInt.Extra == 7, $"[Sync] inherited from a closed generic base: {bobInt.Value}/{bobInt.Extra}");

        a.Run(() => aliceCrate.Put("coin"));
        lan.Pump(0.2);
        var bobCrate = (Crate<string>)b.World.FindPath("/root/C")!;
        foreach (var crate in new[] { hostCrate, aliceCrate, bobCrate })
            Check(crate.Calls.Count(c => c.StartsWith("put:coin@") && c.EndsWith("from alice")) == 1, $"RPC of a generic type: {string.Join(";", crate.Calls)}");

        b.Run(() => bobCrate.Tag("ruby", new List<Guid> { Guid.Empty }, 3));
        b.Run(() => bobCrate.Tag("opal", 2.5f, 4));
        lan.Pump(0.2);
        foreach (var crate in new[] { hostCrate, aliceCrate, bobCrate })
        {
            Check(crate.Calls.Any(c => c.StartsWith("tag:ruby:List`1:00000000-0000-0000-0000-000000000000:3@")), $"generic RPC method with a generic argument: {string.Join(";", crate.Calls)}");
            Check(crate.Calls.Any(c => c.StartsWith("tag:opal:Single:2.5:4@")), $"generic RPC method with 'in' parameter: {string.Join(";", crate.Calls)}");
        }

        a.Run(() => aliceCrate.Ask(12L));
        lan.Pump(0.2);
        Check(hostCrate.Calls.Contains("ask:Int64:12@host from alice") && !aliceCrate.Calls.Any(c => c.StartsWith("ask")), "constrained generic Rpc.Host");

        b.Run(() => bobInt.Put(5));
        lan.Pump(0.2);
        Check(hostInt.Calls.Contains("put:5@host from bob") && ((IntCrate)a.World.FindPath("/root/I")!).Calls.Contains("put:5@alice from bob"), "RPC inherited from a closed generic base");

        a.Run(() => Crate<int>.Announce(new[] { 1, 2 }));
        a.Run(() => Crate<string>.Announce("plain"));
        lan.Pump(0.2);
        Check(Crate<int>.StaticCalls.Contains("announce<Int32,Int32[]>:1,2@host") && Crate<int>.StaticCalls.Contains("announce<Int32,Int32[]>:1,2@bob"), $"static generic RPC of a generic type: {string.Join(";", Crate<int>.StaticCalls)}");
        Check(Crate<string>.StaticCalls.Count(c => c == "announce<String,String>:plain@bob") == 1, $"static generic RPC closes over the caller's type arguments: {string.Join(";", Crate<string>.StaticCalls)}");

        var hostP = SpawnPlayer(host, "G");
        lan.Pump(0.3);
        var id = Guid.NewGuid();
        var aliceP = Find(a, "G")!;
        a.Run(() => aliceP.Pick(new Dictionary<string, int> { ["x"] = 1 }, id));
        a.Run(() => { int count = 9; aliceP.Measure(1.5, in count); });
        lan.Pump(0.2);
        Check(hostP.Calls.Contains($"pick:Dictionary`2:System.Collections.Generic.Dictionary`2[System.String,System.Int32]:{id}@host from alice"), $"generic RPC method in a non-generic type: {string.Join(";", hostP.Calls)}");
        Check(Find(b, "G")!.Calls.Contains("measure:1.5:9@bob from alice"), "in and ref readonly parameters");
        Pass("generic types and methods: [Sync] in generic types, generic RPC methods, static generic RPCs, in/ref readonly parameters");
    }

    public static void GenericRpcTypeArgumentsAreChecked()
    {
        var writer = new NetWriter();
        NetTypes.Write(writer, typeof(Dictionary<string, List<int[,]>>));
        Check(NetTypes.Read(new NetReader(writer.ToArray())) == typeof(Dictionary<string, List<int[,]>>), "type round trip");

        bool Rejects(Action<NetWriter> write)
        {
            var w = new NetWriter();
            write(w);
            try
            {
                NetTypes.Read(new NetReader(w.ToArray()));
                return false;
            }
            catch (NetReadException)
            {
                return true;
            }
        }
        Check(Rejects(w => { w.WriteByte(0); w.WriteString("NoSuchAssembly"); w.WriteString("Evil.Type"); }), "types of assemblies that are not loaded are rejected");
        Check(Rejects(w => { w.WriteByte(0); w.WriteString("System.Private.CoreLib"); w.WriteString("System.NoSuchType"); }), "unknown types are rejected");
        Check(Rejects(w => { w.WriteByte(2); NetTypes.Write(w, typeof(Dictionary<,>)); w.WriteVarUInt(1); NetTypes.Write(w, typeof(int)); }), "wrong generic argument count is rejected");
        Check(Rejects(w => { w.WriteByte(2); NetTypes.Write(w, typeof(Nullable<>)); w.WriteVarUInt(1); NetTypes.Write(w, typeof(string)); }), "constraint violations are rejected");
        bool threw = false;
        try { NetTypes.Write(new NetWriter(), typeof(List<>).GetGenericArguments()[0]); } catch (ArgumentException) { threw = true; }
        Check(threw, "open generic parameters cannot be sent");

        // A generic RPC whose type arguments violate its constraints is logged and dropped, not run.
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var hostCrate = SpawnPrefab<Crate<string>>(host, "crate", "K");
        lan.Pump(0.3);
        var rpc = host.Run(() => NetworkTypeRegistry.FindRpc(typeof(Crate<string>).GetMethod("Ask")!.MakeGenericMethod(typeof(int))))!;
        var bad = new NetWriter();
        NetTypes.Write(bad, typeof(string));
        NetTypes.Write(bad, typeof(object)); // object is not IComparable<object>
        bool rejected = false;
        try { rpc.Invoke(hostCrate, new NetReader(bad.ToArray())); }
        catch (NetReadException) { rejected = true; }
        Check(rejected && !hostCrate.Calls.Any(c => c.StartsWith("ask:")), "type arguments that violate the RPC's constraints are rejected");
        Pass("generic RPC type arguments resolve only to loaded types and must satisfy the constraints");
    }

    public static void ReflectionAndBoxedRpcCalls()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var hostP = SpawnPlayer(host, "M");
        lan.Pump(0.3);
        var aliceP = Find(a, "M")!;
        var shout = typeof(Player).GetMethod(nameof(Player.Shout))!;
        a.Run(() => Rpc.Call(shout, aliceP, "reflected"));
        lan.Pump(0.2);
        Check(hostP.Calls.Contains("shout:reflected@host from alice") && aliceP.Calls.Contains("shout:reflected@alice from alice"), "Rpc.Call is networked");

        Player.StaticCalls.Clear();
        a.Run(() => Rpc.Call(typeof(Player).GetMethod(nameof(Player.Announce))!, null, "static-reflected"));
        lan.Pump(0.2);
        Check(Player.StaticCalls.Contains("announce:static-reflected@host from alice"), "Rpc.Call of a static RPC");

        // What generated Godot trampolines do for Callable/signal/Call() calls.
        var id = a.Run(() => NetworkTypeRegistry.FindRpc(shout)!.Id);
        Check(a.Run(() => RpcRuntime.TryCall(aliceP, id, new object?[] { "boxed" })), "TryCall finds the RPC");
        lan.Pump(0.2);
        Check(hostP.Calls.Contains("shout:boxed@host from alice"), "TryCall is networked");
        Check(!RpcRuntime.TryCall(aliceP, 12345, Array.Empty<object?>()), "TryCall of an unknown id lets the caller run the method");

        bool Throws<TException>(Action action) where TException : Exception
        {
            try { action(); return false; }
            catch (TException) { return true; }
        }
        Check(Throws<ArgumentException>(() => Rpc.Call(typeof(Player).GetMethod(nameof(Player.OnNetworkSpawn))!, aliceP, new object?[] { null })), "Rpc.Call rejects methods that are not RPCs");
        Check(Throws<NotSupportedException>(() => Rpc.Call(typeof(Crate<int>).GetMethod(nameof(Crate<int>.Put))!, new Crate<int>(), 1)), "Rpc.Call rejects generic RPCs");
        Check(Throws<System.Reflection.TargetParameterCountException>(() => Rpc.Call(shout, aliceP)), "Rpc.Call checks the argument count");
        Pass("Rpc.Call and boxed calls (Godot Callable, signals, Call()) are networked like direct calls");
    }

    private static string Text(TestWorld world, string path) => world.Files.TryGetValue(path, out var data) ? System.Text.Encoding.UTF8.GetString(data) : "<missing>";

    public static void NetworkFilesAndServerPackages()
    {
        var oldBudget = NetworkSystem.UploadBytesPerTick;
        NetworkSystem.UploadBytesPerTick = 32 * 1024; // the large file takes several ticks
        ServerPackages.AcceptFromHosts = true;
        try
        {
            var random = new Random(5);
            var theme = new byte[200_000];
            random.NextBytes(theme);
            var package = TestWorld.Package(("weapons/ak.tres", "rifle"), ("maps/arena.json", "from package"));
            var lan = new Lan();
            var host = lan.Add("host");
            host.World.Files["res://maps/arena.tscn"] = System.Text.Encoding.UTF8.GetBytes("arena scene");
            host.World.Files["res://maps/arena.json"] = System.Text.Encoding.UTF8.GetBytes("arena data");
            host.World.Files["res://music/theme.ogg"] = theme;
            host.World.Files["res://bin/evil.dll"] = new byte[] { 1 };
            host.World.Files["user://dlc/weapons.pck"] = package;
            host.World.CurrentScenePath = "res://maps/arena.tscn";
            host.System.StartHost(new LobbyConfig { Port = 7000, Name = "content" });
            host.Run(() =>
            {
                // Small files are advertised with their contents as they are now.
                Check(NetworkFiles.Add("res://maps/arena.json") && NetworkFiles.Add("music/theme.ogg"), "add network files");
                Check(!NetworkFiles.Add("res://maps/arena.tscn"), "scenes are never network files (they can carry any node and script)");
                Check(ServerPackages.Add("user://dlc/weapons.pck"), "add a server package");
                Check(!NetworkFiles.Add("res://bin/evil.dll"), "executables are never networked");
                Check(!NetworkFiles.Add("res://missing.txt") && !NetworkFiles.Add("res://../outside.txt"), "missing and illegal files are refused");
                Check(!ServerPackages.Add("user://dlc/missing.pck") && !ServerPackages.Add("user://dlc/notes.txt"), "missing packages and non-packs are refused");
                Check(NetworkFiles.All.Count == 2 && ServerPackages.Required.Single() == "user://dlc/weapons.pck", "requirement lists");
            });
            Check(Text(host.World, "res://weapons/ak.tres") == "rifle", "the host mounts its server packages");
            var hostP = SpawnPlayer(host, "P");

            lan.Prepare = world =>
            {
                // The scene is part of the game every client has.
                world.Files["res://maps/arena.tscn"] = System.Text.Encoding.UTF8.GetBytes("arena scene");
                if (world.Name == "bob")
                    world.Files["res://music/theme.ogg"] = (byte[])theme.Clone(); // bob already has the large file
                if (world.Name == "carol")
                    world.Cache[NetworkFiles.Hash(package)] = package; // carol has the package cached
            };
            var a = lan.Join("alice", settle: false);
            var b = lan.Join("bob", settle: false);
            var c = lan.Join("carol", settle: false);
            Check(lan.PumpUntil(() => new[] { a, b, c }.All(m => m.System.Phase == ClientPhase.Active), 5), "clients finish joining after the downloads");
            foreach (var m in new[] { a, b, c })
            {
                Check(Text(m.World, "res://maps/arena.json") == "arena data", $"{m.Name}: small network file mounted over the package's copy");
                Check(m.World.Files["res://music/theme.ogg"].AsSpan().SequenceEqual(theme), $"{m.Name}: large network file");
                Check(Text(m.World, "res://weapons/ak.tres") == "rifle", $"{m.Name}: server package mounted");
                Check(!m.World.Files.ContainsKey("res://bin/evil.dll"), $"{m.Name}: no executables");
                Check(m.World.SceneLoads.Count == 1 && m.World.SceneLoads[0] == ("res://maps/arena.tscn", true), $"{m.Name}: the host's scene loads after its content is mounted: {string.Join(";", m.World.SceneLoads)}");
                Check(Find(m, "P") != null, $"{m.Name}: objects arrive after the content");
                int package_ = m.World.ContentLog.FindIndex(l => l.StartsWith("package:"));
                int files = m.World.ContentLog.FindIndex(l => l.StartsWith("files:"));
                Check(package_ >= 0 && files > package_, $"{m.Name}: packages mount before files: {string.Join(";", m.World.ContentLog)}");
            }
            var themeHash = NetworkFiles.Hash(theme);
            Check(a.World.Cache.ContainsKey(themeHash) && a.World.Cache.ContainsKey(NetworkFiles.Hash(package)), "alice downloaded and cached the large file and the package");
            Check(!b.World.ContentLog.Contains("cache:" + themeHash), "bob already had the large file and did not download it");
            Check(!c.World.ContentLog.Contains("cache:" + NetworkFiles.Hash(package)), "carol mounted the package from her cache");

            // Live changes reach connected clients.
            host.World.Files["res://ui/hud.css"] = System.Text.Encoding.UTF8.GetBytes("hud");
            var newTheme = new byte[150_000];
            random.NextBytes(newTheme);
            host.World.Files["res://music/theme.ogg"] = newTheme;
            host.Run(() => Check(NetworkFiles.Add("ui/hud.css") && NetworkFiles.Add("music/theme.ogg"), "update network files"));
            Check(lan.PumpUntil(() => Text(a.World, "res://ui/hud.css") == "hud" && a.World.Files["res://music/theme.ogg"].AsSpan().SequenceEqual(newTheme), 5),
                "clients mount added and changed files while connected");
            Check(a.Run(() => !NetworkFiles.IsDownloading && NetworkFiles.DownloadProgress == 1f), "download state settles");

            host.Run(() => NetworkFiles.Remove("ui/hud.css"));
            lan.Pump(0.1);
            Check(a.Run(() => !NetworkFiles.All.Contains("ui/hud.css")) && Text(a.World, "res://ui/hud.css") == "hud", "removed files stop being networked; mounted copies stay");

            // Reference counted requirements.
            host.Run(() =>
            {
                Check(ServerPackages.Add("user://dlc/weapons.pck"), "second reference");
                ServerPackages.Remove("user://dlc/weapons.pck");
                Check(ServerPackages.Required.Count == 1, "still required while referenced");
                ServerPackages.Remove("user://dlc/weapons.pck");
                Check(ServerPackages.Required.Count == 0, "released when the last reference goes");
            });
            bool threw = false;
            try { a.Run(() => NetworkFiles.Add("ui/hud.css")); } catch (InvalidOperationException) { threw = true; }
            Check(threw, "clients cannot change network files");
            Pass("network files (small and large) and server packages install before the scene loads, are cached, skipped when present and follow live changes");
        }
        finally
        {
            NetworkSystem.UploadBytesPerTick = oldBudget;
            ServerPackages.AcceptFromHosts = false;
        }
    }

    public static void ContentFailures()
    {
        ServerPackages.AcceptFromHosts = true;
        try
        {
            ContentFailuresAccepted();
        }
        finally
        {
            ServerPackages.AcceptFromHosts = false;
        }
    }

    private static void ContentFailuresAccepted()
    {
        var big = new byte[100_000];
        new Random(9).NextBytes(big);
        var package = TestWorld.Package(("weapons/ak.tres", "rifle"));
        var lan = new Lan();
        var host = lan.Add("host");
        host.World.Files["res://music/big.ogg"] = big;
        host.World.Files["user://dlc/weapons.pck"] = package;
        host.System.StartHost(new LobbyConfig { Port = 7000, Name = "content" });
        host.Run(() => Check(NetworkFiles.Add("music/big.ogg") && ServerPackages.Add("user://dlc/weapons.pck"), "add content"));

        // The host's copy changed after it was advertised: the client is refused that file but still joins.
        host.World.Files["res://music/big.ogg"] = new byte[] { 1, 2, 3 };
        var a = lan.Join("alice", settle: false);
        Check(lan.PumpUntil(() => a.System.Phase == ClientPhase.Active, 5), "a missing network file does not stop the join");
        Check(a.World.Logs.Any(l => l.Contains("Could not download network file 'music/big.ogg'")) && !a.World.Files.ContainsKey("res://music/big.ogg"), "the failed file is reported");
        Check(host.World.Logs.Any(l => l.Contains("missing or changed")), "the host refuses to send content that no longer matches");

        // Without the package anywhere on the host, joining fails.
        host.World.Files.Remove("user://dlc/weapons.pck");
        host.World.Cache.Clear();
        var b = lan.Join("bob", settle: false);
        lan.Pump(1);
        Check(b.Ended.Any(e => e.Contains("Failed to install server package 'user://dlc/weapons.pck'")), $"a missing server package ends the join: {string.Join(";", b.Ended)}");

        Check(NetworkFiles.IsLegalDownload("maps/a.json") && NetworkFiles.IsLegalDownload("a/b_c/d.png"), "plain project files are legal");
        foreach (var illegal in new[] { "", "a", "../x.tres", "a/../../x.tres", "/etc/passwd.txt", "C:/x.png", "a\\b.png", "x.dll", "lib/x.so", "x.DYLIB", "plugin.gdextension",
                     "Script.cs", "project.iron", "override.cfg", "noextension", "x.tr es", "x.png\n" })
            Check(!NetworkFiles.IsLegalDownload(illegal), $"illegal download accepted: {illegal}");
        Pass("content failures: changed files are refused and reported, a missing server package ends the join; illegal paths are never sent");
    }

    public static void OwnershipRules()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var b = lan.Join("bob");
        var hostP = SpawnPlayer(host, "O", new NetworkSpawnOptions { Unowned = true, OwnerTransfer = OwnerTransfer.Fixed });
        lan.Pump(0.3);
        var aliceO = a.ObjectOf(Find(a, "O")!)!;
        var bobO = b.ObjectOf(Find(b, "O")!)!;
        Check(aliceO.IsUnowned && aliceO.IsProxy, "unowned object is a proxy on clients");
        Check(!host.ObjectOf(hostP)!.IsProxy, "unowned object is controlled by the host");

        a.Run(() => aliceO.TakeOwnership());
        lan.Pump(0.3);
        Check(host.ObjectOf(hostP)!.IsUnowned, "Fixed transfer: clients cannot take");

        host.Run(() => host.ObjectOf(hostP)!.SetOwnerTransfer(OwnerTransfer.Takeover));
        lan.Pump(0.3);
        a.Run(() => aliceO.TakeOwnership());
        lan.Pump(0.3);
        Check(host.ObjectOf(hostP)!.Owner?.Name == "alice" && bobO.Owner?.Name == "alice" && aliceO.IsOwner, "Takeover: client takes ownership");
        b.Run(() => bobO.TakeOwnership());
        lan.Pump(0.3);
        Check(aliceO.Owner?.Name == "bob" && host.ObjectOf(hostP)!.Owner?.Name == "bob", "Takeover: another client takes over");

        host.Run(() => host.ObjectOf(hostP)!.SetOwnerTransfer(OwnerTransfer.Request));
        lan.Pump(0.3);
        a.Run(() => aliceO.TakeOwnership());
        lan.Pump(0.3);
        Check(aliceO.Owner?.Name == "alice", "Request: the host grants ownership requests");
        a.Run(() => aliceO.AssignOwnership(b.Run(() => Connection.Local)));
        lan.Pump(0.3);
        Check(host.ObjectOf(hostP)!.Owner?.Name == "bob", "Request: the owner can assign");
        b.Run(() => bobO.DropOwnership());
        lan.Pump(0.3);
        Check(aliceO.IsUnowned && host.ObjectOf(hostP)!.IsUnowned, "drop ownership converges");

        // Ownership changes hand authority over [Sync] values.
        host.Run(() => host.ObjectOf(hostP)!.AssignOwnership(Connection.All.First(c => c.Name == "bob")));
        lan.Pump(0.3);
        Find(b, "O")!.Health = 12;
        lan.Pump(0.3);
        Check(hostP.Health == 12 && Find(a, "O")!.Health == 12, "new owner authors values");
        Pass("ownership: Fixed/Takeover/Request transfer rules, assign, drop, authority follows the owner");
    }

    public static void OrphanedModesOnDisconnect()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var b = lan.Join("bob");
        var destroy = SpawnPlayer(a, "OrphanDestroy", new NetworkSpawnOptions { OrphanedMode = NetworkOrphaned.Destroy });
        var clear = SpawnPlayer(a, "OrphanClear", new NetworkSpawnOptions { OrphanedMode = NetworkOrphaned.ClearOwner });
        var toHost = SpawnPlayer(a, "OrphanHost", new NetworkSpawnOptions { OrphanedMode = NetworkOrphaned.Host });
        var random = SpawnPlayer(a, "OrphanRandom", new NetworkSpawnOptions { OrphanedMode = NetworkOrphaned.Random });
        lan.Pump(0.3);
        Check(Find(b, "OrphanDestroy") != null, "spawned before disconnect");
        a.Run(() => a.System.Disconnect());
        lan.Pump(0.5);
        Check(Find(host, "OrphanDestroy") == null && Find(b, "OrphanDestroy") == null, "Destroy orphans are removed");
        Check(host.ObjectOf(Find(host, "OrphanClear")!)!.IsUnowned && b.ObjectOf(Find(b, "OrphanClear")!)!.IsUnowned, "ClearOwner orphans become unowned");
        Check(b.ObjectOf(Find(b, "OrphanHost")!)!.Owner?.Name == "host", "Host orphans go to the host");
        var randomOwner = b.ObjectOf(Find(b, "OrphanRandom")!)!.Owner?.Name;
        Check(randomOwner is "host" or "bob", $"Random orphans go to a remaining connection ({randomOwner})");
        Pass("orphaned objects are destroyed, cleared, given to the host, or given to a random connection");
    }

    public static void DespawnAndRefresh()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var p = SpawnPlayer(a, "D");
        lan.Pump(0.3);
        var hostCopy = Find(host, "D")!;
        // Refresh: structural change (new child component) is resent by the owner.
        p.Add(new Gun { Name = "Gun2" });
        a.Run(() => a.ObjectOf(p)!.Refresh());
        lan.Pump(0.3);
        Check(hostCopy.Children.Any(c => c.Name == "Gun2") || host.ObjectOf(hostCopy)!.Components.Count >= 2, "refresh re-sends the object");
        // Destroying the root locally despawns it everywhere.
        a.World.Destroy(p);
        lan.Pump(0.3);
        Check(Find(host, "D") == null, "destroying a networked object despawns it on others");
        // A proxy cannot destroy the host's object.
        var hostObj = SpawnPlayer(host, "H");
        lan.Pump(0.3);
        a.Run(() => a.ObjectOf(Find(a, "H")!)!.Destroy());
        lan.Pump(0.3);
        Check(Find(host, "H") != null, "proxies cannot destroy objects they do not own");
        Check(Find(a, "H") != null, "the host restores the object on the client that destroyed it");
        Pass("despawn propagates, proxies cannot destroy, Refresh re-sends");
    }

    public static void StringTablesAndLobbyData()
    {
        var lan = new Lan();
        var host = lan.Host();
        host.Run(() => Networking.SetData("mode", "ctf"));
        var table = host.Run(() => Networking.GetStringTable("weapons"));
        table.SetString("ak", "rifle");
        var a = lan.Join("alice");
        Check(a.Run(() => Networking.GetData("mode")) == "ctf", "lobby data replicated to a joiner");
        Check(a.Run(() => Networking.ServerName) == "test lobby", "lobby name");
        var clientTable = a.Run(() => Networking.GetStringTable("weapons"));
        Check(clientTable.GetString("ak") == "rifle", "string table snapshot");
        var changed = new List<string>();
        clientTable.OnChangeOrAdd += key => changed.Add(key);
        table.SetString("smg", "mp5");
        table.Remove("ak");
        lan.Pump(0.2);
        Check(clientTable.GetString("smg") == "mp5" && !clientTable.TryGetValue("ak", out _), "string table deltas");
        Check(changed.Contains("smg"), "OnChangeOrAdd");
        Pass("lobby data and string tables replicate snapshots and deltas");
    }

    public static void CullingByVisibility()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var p = SpawnPlayer(host, "Hidden", new NetworkSpawnOptions { AlwaysTransmit = false });
        bool visible = false;
        host.World.Visibility = (node, connection) => node.Name != "Hidden" || visible;
        lan.Pump(0.3);
        var copy = Find(a, "Hidden");
        Check(copy != null, "culled objects still exist on the client");
        p.Health = 1;
        lan.Pump(0.3);
        Check(copy!.Health != 1, "culled objects do not receive updates");
        Check(!copy.Enabled, "culled objects are disabled on the client");
        visible = true;
        lan.Pump(0.5);
        Check(copy.Health == 1 && copy.Enabled, "visible again: updates resume and the object is enabled");
        Pass("INetworkVisible-style culling stops updates and disables culled proxies");
    }

    public static void LateJoinerGetsSnapshot()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var p = SpawnPlayer(a, "Early");
        p.Health = 3;
        p.Items.Add(1);
        lan.Pump(0.3);
        var late = lan.Join("late");
        var copy = Find(late, "Early");
        Check(copy?.Health == 3 && copy.Items.SequenceEqual(new[] { 1 }), "late joiner gets current state of client-owned objects");
        Check(late.ObjectOf(copy!)!.Owner?.Name == "alice", "late joiner learns ownership");
        Pass("late joiners receive a full snapshot");
    }

    public static void HostMigrationHandsOff()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var b = lan.Join("bob");
        var hostOwned = SpawnPlayer(host, "HostThing", new NetworkSpawnOptions { OrphanedMode = NetworkOrphaned.Host });
        var aliceOwned = SpawnPlayer(a, "AliceThing");
        aliceOwned.Health = 77;
        hostOwned.Score = 5;
        lan.Pump(0.3);
        Check(host.Run(() => Networking.IsHostMigrationEnabled), "migration available");

        host.Run(() => host.System.Disconnect());
        bool done = lan.PumpUntil(() => a.Run(() => Networking.IsHost) && b.Run(() => Connection.Host?.Name == "alice") && b.Run(() => Connection.All.Count) == 2, 20);
        foreach (var m in lan.Machines)
            foreach (var log in m.World.Logs) Console.WriteLine($"  [{m.Name}] {log}");
        Check(done, $"alice becomes host and bob reconnects (alice host={a.Run(() => Networking.IsHost)}, bob sees host={b.Run(() => Connection.Host?.Name)}, bob conns={b.Run(() => Connection.All.Count)})");
        Check(host.Ended.Count == 1, "old host session ended");
        Check(a.Listener.Events.Contains("becamehost:host"), "OnBecameHost");
        Check(b.Listener.Events.Any(e => e.StartsWith("hostchanged:host->alice")), $"OnHostChanged: {string.Join(";", b.Listener.Events)}");
        Check(Find(b, "AliceThing")?.Health == 77, "objects survive migration");
        var thing = Find(b, "HostThing");
        Check(thing != null && thing.Score == 5, "host-owned objects survive migration");
        Check(b.ObjectOf(thing!)!.Owner?.Name == "alice", "the old host's objects go to the new host (orphan Host mode)");

        // The new session keeps working.
        aliceOwned.Health = 78;
        lan.Pump(0.3);
        Check(Find(b, "AliceThing")!.Health == 78, "sync continues after migration");
        var bobThing = Find(b, "AliceThing")!;
        b.Run(() => bobThing.TellHost(1));
        lan.Pump(0.2);
        Check(aliceOwned.Calls.Contains("host:1@alice from bob"), "Rpc.Host reaches the new host");
        var c = lan.Join("carol");
        Check(Find(c, "AliceThing")?.Health == 78, "new players can join the migrated session");
        Pass("host migration hands the session to the earliest client; objects, ownership and RPCs keep working");
    }
}
