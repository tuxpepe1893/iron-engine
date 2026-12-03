using Iron.HotReload;
using Iron.Networking;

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
    Tests.QuiesceLatchReportsIsQuiesced();
    Tests.InterpolationMathApproachesAndSettles();
    Iron.Networking.Tests.SessionTests.RunAll();
    Iron.Networking.Tests.TransportTests.RunAll();
    Iron.Networking.Tests.ServerTests.RunAll();
    Iron.Networking.Tests.VoiceTests.RunAll();
    Console.WriteLine("IRON_NETWORKING_PASS: idle pause, active deferral, quiesce latch, drain suspend flag, receive interpolation, coordinator safe-point gate, delta snapshots, interpolation, sessions, spawn, sync, RPCs, filters, ownership, orphans, string tables, culling, host migration, host loss, typed messages, user commands, reload drain, WebRTC signaling and targets, dedicated server options and console, voice codecs, resampling, gate, streams and relay, join access, invites and invite codes, protocol version");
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
