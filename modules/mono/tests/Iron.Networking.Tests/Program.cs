using Godot;
using Iron.HotReload;
using Iron.Networking;
using Iron.Networking.Godot;

var temporary = Path.Combine(Path.GetTempPath(), "iron-networking-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temporary);
try
{
    Tests.IdleNoPeerPauses();
    Tests.IdlePeerWithoutRemotesPauses();
    Tests.RemotePeersDefer();
    Tests.ReplicationInFlightDefers();
    Tests.QuiesceLatchOverridesActiveSession();
    Tests.CoordinatorDefersReloadDuringActiveReplication(temporary);
    Tests.ScanFindsFieldsAndProperties();
    Tests.ScanRejectsBadMembers();
    Tests.SchemaFingerprintStableAndGuardsChanges();
    Tests.DirtyTrackingAndCodecRoundTrip();
    Tests.CodecRejectsOffSchemaDeltas();
    Tests.StructMembersDecomposeToFloats();
    Tests.StructRoundTripThroughCodec();
    Tests.StructSchemaChangeRejected();
    Tests.QuiesceLatchReportsIsQuiesced();
    Tests.SpawnTableDeduplicatesAndSnapshots();
    Tests.InterpolationMathApproachesAndSettles();
    Tests.SnapshotCollectsAllAndMarksClean();
    Tests.PartitionSplitsSmoothingTargets();
    Iron.Networking.Tests.SessionTests.RunAll();
    Iron.Networking.Tests.TransportTests.RunAll();
    Iron.Networking.Tests.ServerTests.RunAll();
    Iron.Networking.Tests.VoiceTests.RunAll();
    Console.WriteLine("IRON_NETWORKING_PASS: idle pause, active deferral, quiesce latch, drain suspend flag, spawn ledger, snapshot catch-up, spawn initial state, receive interpolation, coordinator safe-point gate, sync scan, schema guard, dirty tracking, codec, struct decomposition, codec, delta snapshots, interpolation, sessions, spawn, sync, RPCs, filters, ownership, orphans, string tables, culling, host migration, host loss, typed messages, user commands, reload drain, WebRTC signaling and targets, dedicated server options and console, voice codecs, resampling, gate, streams and relay, join access, invites and invite codes, protocol version");
}
finally { Directory.Delete(temporary, recursive: true); }

static class Tests
{
    public static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private sealed class FakeSession(bool hasPeer, int remotes, bool inFlight) : INetworkSessionState
    {
        public bool HasPeer { get; set; } = hasPeer;
        public int RemotePeerCount { get; set; } = remotes;
        public bool ReplicationInFlight { get; set; } = inFlight;
    }

    public static void IdleNoPeerPauses()
    {
        var participant = new NetworkQuiesceParticipant(new FakeSession(false, 0, false));
        if (!participant.TryPause(out var lease) || lease is null) throw new Exception("idle session without a peer must pause with a lease");
        lease.Dispose();
        Console.WriteLine("PASS idle session without a peer pauses with a lease");
    }

    public static void IdlePeerWithoutRemotesPauses()
    {
        var participant = new NetworkQuiesceParticipant(new FakeSession(true, 0, false));
        if (!participant.TryPause(out var lease) || lease is null) throw new Exception("peer with no remotes and no traffic must pause with a lease");
        lease.Dispose();
        Console.WriteLine("PASS peer with no remotes and no traffic pauses");
    }

    public static void RemotePeersDefer()
    {
        var participant = new NetworkQuiesceParticipant(new FakeSession(true, 2, false));
        Check(!participant.TryPause(out var lease), "session with remote peers must defer");
        Check(lease == null, "deferred participant must not return a lease");
        Console.WriteLine("PASS session with remote peers defers");
    }

    public static void ReplicationInFlightDefers()
    {
        var participant = new NetworkQuiesceParticipant(new FakeSession(true, 0, true));
        Check(!participant.TryPause(out var lease), "session with replication in flight must defer");
        Check(lease == null, "deferred participant must not return a lease");
        Console.WriteLine("PASS session with replication in flight defers");
    }

    public static void QuiesceLatchOverridesActiveSession()
    {
        var participant = new NetworkQuiesceParticipant(new FakeSession(true, 3, true));
        Check(!participant.TryPause(out _), "active session must defer without the latch");
        using (participant.Quiesce())
        {
            if (!participant.TryPause(out var lease) || lease is null) throw new Exception("quiesced session must pause with a lease");
            lease.Dispose();
            using (participant.Quiesce())
            {
                Check(participant.TryPause(out _), "nested quiesce must hold");
            }
            Check(participant.TryPause(out _), "outer quiesce must still hold");
        }
        Check(!participant.TryPause(out _), "released latch must defer again");
        Console.WriteLine("PASS quiesce latch overrides and releases cleanly");
    }

    // Fixture shapes are exercised through reflection; assignments flow via SyncState.
#pragma warning disable 0649,0169
    private sealed class ReplicatedWidget
    {
        [IronSync] public int Health;
        [IronSync] public string Name { get; set; } = "";
        [IronSync] private float _speed;
        [IronSync(IronSyncFlags.FromHost | IronSyncFlags.Interpolate)] public float Anchor;
        public int Ignored;
        public float Speed { get => _speed; set => _speed = value; }
    }

    private sealed class BadStatic
    {
        [IronSync] public static int Counter;
    }

    private sealed class BadType
    {
        [IronSync] public Guid Token;
    }

    private sealed class RenamedWidget
    {
        [IronSync] public int Health;
        [IronSync] public string Title { get; set; } = "";
        [IronSync] private float _speed;
    }

    private sealed class RetypedWidget
    {
        [IronSync] public int Health;
        [IronSync] public int Name;
        [IronSync] private float _speed;
    }

    private sealed class ReflaggedWidget
    {
        [IronSync] public int Health;
        [IronSync] public string Name { get; set; } = "";
        [IronSync] private float _speed;
        [IronSync] public float Anchor;
    }

    public static void ScanFindsFieldsAndProperties()
    {
        var members = SyncModel.Scan(typeof(ReplicatedWidget));
        Check(members.Count == 4, $"expected 4 replicated members, got {members.Count}");
        Check(members.Any(m => m.Name == "Health" && m.MemberType == typeof(int)), "field member missing");
        Check(members.Any(m => m.Name == "Name" && m.MemberType == typeof(string)), "property member missing");
        Check(members.Any(m => m.Name == "_speed" && m.MemberType == typeof(float)), "private field member missing");
        var anchor = members.First(m => m.Name == "Anchor");
        Check(anchor.Flags.HasFlag(IronSyncFlags.FromHost) && anchor.Flags.HasFlag(IronSyncFlags.Interpolate), "sync flags must flow to the member");
        Check(members.First(m => m.Name == "Health").Flags == IronSyncFlags.None, "default flags must be none");
        Console.WriteLine("PASS scan finds fields and properties with flags");
    }

    public static void ScanRejectsBadMembers()
    {
        try { SyncModel.Scan(typeof(BadStatic)); throw new Exception("static member accepted"); }
        catch (InvalidOperationException) { }
        try { SyncModel.Scan(typeof(BadType)); throw new Exception("unsupported type accepted"); }
        catch (InvalidOperationException) { }
        Console.WriteLine("PASS scan rejects static and unsupported members");
    }

    public static void SchemaFingerprintStableAndGuardsChanges()
    {
        var before = SyncModel.Scan(typeof(ReplicatedWidget));
        Check(SyncSchema.Fingerprint(before) == SyncSchema.Fingerprint(typeof(ReplicatedWidget)), "fingerprint must be stable");
        SyncSchema.RequireCompatible(before, SyncModel.Scan(typeof(ReplicatedWidget)), "same");
        SyncSchema.RequireCompatible(before, SyncModel.Scan(typeof(ReflaggedWidget)), "reflag");
        foreach (var changed in new[] { typeof(RenamedWidget), typeof(RetypedWidget) })
        {
            try { SyncSchema.RequireCompatible(before, SyncModel.Scan(changed), "changed"); throw new Exception($"schema change accepted for {changed.Name}"); }
            catch (ReloadRejectedException) { }
        }
        Console.WriteLine("PASS schema fingerprint is stable and guards rename/retype");
    }

    public static void DirtyTrackingAndCodecRoundTrip()
    {
        var host = new ReplicatedWidget { Health = 100, Name = "h", Speed = 1.5f };
        var peer = new ReplicatedWidget();
        var members = SyncModel.Scan(typeof(ReplicatedWidget));
        var schema = members.ToDictionary(m => m.Name, m => m.MemberType);
        var hostState = new SyncState(host, members);
        var peerState = new SyncState(peer, members);
        Check(hostState.CollectDirty().Count == 0, "clean state must report no dirt");
        host.Health = 90;
        host.Name = "h2";
        var dirty = hostState.CollectDirty();
        Check(dirty.Count == 2, $"expected 2 dirty members, got {dirty.Count}");
        Check(hostState.CollectDirty().Count == 0, "second collect must be clean");
        var payload = SyncCodec.Encode(dirty);
        var decoded = SyncCodec.Decode(payload, schema);
        peerState.Apply(decoded);
        Check(peer.Health == 90 && peer.Name == "h2", "peer must apply decoded delta");
        Check(peerState.CollectDirty().Count == 0, "applied values must not read back as dirty");
        var empty = SyncCodec.Encode(hostState.CollectDirty());
        Check(SyncCodec.Decode(empty, schema).Count == 0, "empty delta must round-trip");
        Console.WriteLine("PASS dirty tracking and codec round-trip");
    }

    public static void CodecRejectsOffSchemaDeltas()
    {
        var schema = new Dictionary<string, Type> { ["Health"] = typeof(int) };
        var bad = SyncCodec.Encode(new List<(string, Type, object?)> { ("Nope", typeof(int), 1) });
        try { SyncCodec.Decode(bad, schema); throw new Exception("unknown member accepted"); }
        catch (InvalidOperationException) { }
        bool rejected = false;
        try { SyncCodec.Decode(new byte[] { 1, 2, 3 }, schema); }
        catch { rejected = true; }
        Check(rejected, "truncated payload accepted");
        Console.WriteLine("PASS codec rejects off-schema and truncated deltas");
    }

    private sealed class StructWidget
    {
        [IronSync] public Vector3 Position;
        [IronSync(IronSyncFlags.FromHost)] public Color Tint { get; set; }
    }

    private sealed class ReshapedWidget
    {
        [IronSync] public Vector2 Position;
        [IronSync(IronSyncFlags.FromHost)] public Color Tint { get; set; }
    }
#pragma warning restore 0649,0169

    public static void StructMembersDecomposeToFloats()
    {
        var members = GodotSyncModel.Scan(typeof(StructWidget));
        Check(members.Count == 7, $"expected 7 decomposed members, got {members.Count}");
        Check(members.Any(m => m.Name == "Position.x" && m.MemberType == typeof(float)), "vector component missing");
        Check(members.Any(m => m.Name == "Tint.a" && m.MemberType == typeof(float)), "color component missing");
        Check(members.First(m => m.Name == "Tint.r").Flags == IronSyncFlags.FromHost, "struct flags must propagate");
        Console.WriteLine("PASS struct members decompose to floats");
    }

    public static void StructRoundTripThroughCodec()
    {
        var host = new StructWidget { Position = new Vector3(1, 2, 3), Tint = new Color(0.1f, 0.2f, 0.3f, 1) };
        var peer = new StructWidget();
        var members = GodotSyncModel.Scan(typeof(StructWidget));
        var schema = members.ToDictionary(m => m.Name, m => m.MemberType);
        var hostState = new SyncState(host, members);
        host.Position = new Vector3(4, 5, 6);
        var dirty = hostState.CollectDirty();
        Check(dirty.Count == 3, $"expected 3 dirty components, got {dirty.Count}");
        var peerState = new SyncState(peer, members);
        peerState.Apply(SyncCodec.Decode(SyncCodec.Encode(dirty), schema));
        Check(peer.Position == new Vector3(4, 5, 6), "peer struct must match");
        Console.WriteLine("PASS struct round-trip through codec");
    }

    public static void StructSchemaChangeRejected()
    {
        var before = GodotSyncModel.Scan(typeof(StructWidget));
        try { SyncSchema.RequireCompatible(before, GodotSyncModel.Scan(typeof(ReshapedWidget)), "reshaped"); throw new Exception("struct reshape accepted"); }
        catch (ReloadRejectedException) { }
        Console.WriteLine("PASS struct reshape rejected by schema guard");
    }

    public static void QuiesceLatchReportsIsQuiesced()
    {
        var participant = new NetworkQuiesceParticipant(new FakeSession(true, 2, true));
        Check(!participant.IsQuiesced, "active session must not report quiesced");
        using (participant.Quiesce())
        {
            Check(participant.IsQuiesced, "held latch must report quiesced for the emission drain");
            using (participant.Quiesce())
                Check(participant.IsQuiesced, "nested latch must stay quiesced");
            Check(participant.IsQuiesced, "outer latch must still report quiesced");
        }
        Check(!participant.IsQuiesced, "released latch must clear the drain flag");
        Console.WriteLine("PASS quiesce latch reports IsQuiesced for the emission drain");
    }

    public static void SpawnTableDeduplicatesAndSnapshots()
    {
        var table = new SpawnTable();
        Check(table.TryAdd("a", "res://a.tscn"), "first spawn must register");
        Check(!table.TryAdd("a", "res://a.tscn"), "duplicate spawn RPC must converge, not double-register");
        Check(!table.TryAdd("a", "res://other.tscn"), "conflicting path for the same id must not overwrite");
        Check(!table.TryAdd("", "res://a.tscn"), "empty network id must be rejected");
        Check(table.ScenePathFor("a") == "res://a.tscn", "original path must win");
        Check(table.TryAdd("b", "res://b.tscn"), "second spawn must register");
        var snapshot = table.Snapshot();
        Check(snapshot.Count == 2, $"late-joiner snapshot must carry both spawns, got {snapshot.Count}");
        Check(snapshot.Any(e => e.NetworkId == "a" && e.ScenePath == "res://a.tscn"), "snapshot must carry the first spawn");
        Check(table.Remove("a") && !table.Contains("a"), "despawn must drop the entry");
        Check(table.Count == 1, "one entry must remain after despawn");
        Console.WriteLine("PASS spawn ledger deduplicates and snapshots for late joiners");
    }

    public static void InterpolationMathApproachesAndSettles()
    {
        Check(!SyncInterpolation.IsInterpolatable(typeof(int)), "ints must apply directly");
        Check(!SyncInterpolation.IsInterpolatable(typeof(string)), "strings must apply directly");
        Check(SyncInterpolation.IsInterpolatable(typeof(float)) && SyncInterpolation.IsInterpolatable(typeof(double)), "floats must smooth");
        Check(SyncInterpolation.Alpha(12f, 0f) == 0f, "zero delta must not blend");
        float alpha = SyncInterpolation.Alpha(12f, 1f / 60f);
        Check(alpha > 0.15f && alpha < 0.22f, $"60fps alpha out of band: {alpha}");
        float v = 0f;
        for (int i = 0; i < 1000; i++) v = SyncInterpolation.Step(v, 100f, alpha);
        Check(v == 100f, "smoothing must settle exactly on the target");
        Check(SyncInterpolation.Step(99.99999f, 100f, alpha) == 100f, "negligible gap must snap");
        double d = 0;
        for (int i = 0; i < 1000; i++) d = SyncInterpolation.Step(d, 50.0, alpha);
        Check(d == 50.0, "double smoothing must settle exactly");
        Console.WriteLine("PASS interpolation math approaches and settles");
    }

    public static void SnapshotCollectsAllAndMarksClean()
    {
        var widget = new ReplicatedWidget { Health = 42, Name = "snap", Speed = 3.25f };
        var members = SyncModel.Scan(typeof(ReplicatedWidget));
        var schema = members.ToDictionary(m => m.Name, m => m.MemberType);
        var state = new SyncState(widget, members);
        widget.Health = 7;
        var all = state.CollectAll();
        Check(all.Count == 4, $"snapshot must carry every member, got {all.Count}");
        Check(all.First(m => m.Name == "Health").Value is 7, "snapshot must read current values");
        Check(state.CollectDirty().Count == 0, "snapshot must mark the state clean");
        var peer = new ReplicatedWidget();
        new SyncState(peer, members).Apply(SyncCodec.Decode(SyncCodec.Encode(all), schema));
        Check(peer.Health == 7 && peer.Name == "snap" && peer.Speed == 3.25f, "peer must match the snapshot");
        Console.WriteLine("PASS snapshot collects all members and marks clean");
    }

    public static void PartitionSplitsSmoothingTargets()
    {
        var schema = new Dictionary<string, (Type MemberType, IronSyncFlags Flags)>
        {
            ["Health"] = (typeof(int), IronSyncFlags.None),
            ["Anchor"] = (typeof(float), IronSyncFlags.Interpolate),
            ["Title"] = (typeof(string), IronSyncFlags.Interpolate),
        };
        Func<string, (Type MemberType, IronSyncFlags Flags)?> lookup = name => schema.TryGetValue(name, out var info) ? info : null;
        var direct = new List<(string Name, object? Value)>();
        var targets = new Dictionary<string, object>();
        SyncPartition.Partition(
            new List<(string Name, object? Value)> { ("Health", 5), ("Anchor", 1.5f), ("Title", "hi") },
            lookup, direct, targets);
        Check(direct.Count == 2 && direct.Any(d => d.Name == "Health") && direct.Any(d => d.Name == "Title"), "ints and non-smoothables must apply directly");
        Check(targets.Count == 1 && (float)targets["Anchor"] == 1.5f, "flagged floats must become smoothing targets");
        try { SyncPartition.Partition(new List<(string, object?)> { ("Nope", 1) }, lookup, direct, targets); throw new Exception("unknown member accepted"); }
        catch (InvalidOperationException) { }
        try { SyncPartition.Partition(new List<(string, object?)> { ("Anchor", 1) }, lookup, direct, targets); throw new Exception("mistyped target accepted"); }
        catch (InvalidOperationException) { }
        Console.WriteLine("PASS partition splits smoothing targets and rejects off-schema input");
    }

    public static void CoordinatorDefersReloadDuringActiveReplication(string temporary)
    {
        var published = GenerationArtifact.Publish(AppContext.BaseDirectory, Path.Combine(temporary, "gen"), "Iron.Networking.Tests.dll");
        using var active = Generation.Load(published);
        var errors = new List<Exception>();
        using var coordinator = new ReloadCoordinator(active, errors.Add);
        coordinator.AddParticipant(new NetworkQuiesceParticipant(new FakeSession(true, 1, true)));
        var result = coordinator.Reload(Path.Combine(temporary, "unused"));
        Check(result.Status == ReloadStatus.WaitingForSafePoint, $"expected WaitingForSafePoint, got {result.Status}");
        Check(errors.Count == 0, "deferral must not report errors");
        Console.WriteLine("PASS coordinator defers reload while replication is active");
    }
}
