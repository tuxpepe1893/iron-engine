using Iron.HotReload;
using Iron.Networking;

namespace Iron.Networking.Tests;

internal static partial class SessionTests
{
    public static void HotReloadDrainsLiveSession()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var thing = SpawnPlayer(host, "Thing");
        lan.Pump(0.3);
        var copy = Find(a, "Thing")!;
        var participant = new NetworkQuiesceParticipant();

        // First attempt starts the drain and defers; replication stops while it lasts.
        Check(!host.Run(() => participant.TryPause(out _)), "a live session defers the first attempt");
        Check(participant.IsDraining && participant.IsQuiesced && host.System.IsDraining, "the first attempt starts a drain");
        thing.Health = 11;
        lan.Pump(0.3);
        Check(copy.Health == 100, "no deltas are sent while draining");
        IDisposable? lease = null;
        Check(host.Run(() => participant.TryPause(out lease)) && lease != null, "once acknowledged the drained session pauses");
        lease!.Dispose();
        Check(!participant.IsDraining && !host.System.IsDraining, "the lease ends the drain");
        lan.Pump(0.3);
        Check(copy.Health == 11, "replication resumes after the reload");

        // Clients drain too, and a drain gives up waiting for acknowledgements that never come.
        lan.Network.UnreliableLoss = 1;
        var mine = SpawnPlayer(a, "Mine");
        lan.Pump(0.1);
        mine.Health = 5;
        lan.Pump(0.1);
        Check(!a.Run(() => participant.TryPause(out _)), "a client with unacknowledged deltas defers");
        lan.Pump(0.2);
        Check(!a.Run(() => participant.TryPause(out _)), "it keeps waiting for acknowledgements");
        lan.Pump(0.4);
        Check(a.Run(() => participant.TryPause(out lease)), "after the drain timeout it pauses anyway");
        lease!.Dispose();
        lan.Network.UnreliableLoss = 0;
        lan.Pump(0.5);
        Check(Find(host, "Mine")?.Health == 5, "unacknowledged values are sent again after the drain");

        // Cancelling (a reload given up) and abandoning (nobody polls) both end the drain.
        Check(!host.Run(() => participant.TryPause(out _)), "drain restarts");
        participant.CancelDrain();
        Check(!host.System.IsDraining, "CancelDrain ends the drain");
        var abandoned = new NetworkQuiesceParticipant(host.System);
        Check(!abandoned.TryPause(out _) && host.System.IsDraining, "a second drain starts");
        thing.Health = 12;
        lan.Pump(NetworkSystem.DrainAbandonTime + 0.5);
        Check(!host.System.IsDraining && copy.Health == 12, "an abandoned drain ends by itself and replication resumes");
        Check(host.World.Logs.Any(l => l.Contains("drain was abandoned")), "the abandoned drain is reported");
        abandoned.CancelDrain();

        // The participant follows the current session: offline it pauses at once.
        Check(participant.TryPause(out lease) && lease != null, "without a session the participant pauses at once");
        lease!.Dispose();
        Pass("hot reload drains a live session: replication pauses until acknowledged, resumes after, never stays stuck");
    }

    public static void CoordinatorReloadsDrainedSession()
    {
        var temporary = Path.Combine(Path.GetTempPath(), "iron-networking-drain-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            var lan = new Lan();
            var host = lan.Host();
            lan.Join("alice");
            var thing = SpawnPlayer(host, "Thing");
            lan.Pump(0.3);
            var published = GenerationArtifact.Publish(AppContext.BaseDirectory, Path.Combine(temporary, "gen"), "Iron.Networking.Tests.dll");
            using var active = Generation.Load(published);
            var errors = new List<Exception>();
            using var coordinator = new ReloadCoordinator(active, errors.Add);
            var participant = new NetworkQuiesceParticipant(host.System);
            coordinator.AddParticipant(participant);
            thing.Health = 3;
            var first = coordinator.Reload(Path.Combine(temporary, "missing"));
            Check(first.Status == ReloadStatus.WaitingForSafePoint, $"a live session first waits for a safe point, got {first.Status}");
            lan.Pump(0.2);
            var second = coordinator.Reload(Path.Combine(temporary, "missing"));
            // The generation directory does not exist, so getting past the participants ends in a rejected swap.
            Check(second.Status == ReloadStatus.Rejected, $"the drained session lets the reload through, got {second.Status}: {second.Diagnostic}");
            Check(!participant.IsDraining && !host.System.IsDraining, "the reload's end releases the drain");
            Check(errors.Count == 0, "no errors are reported");
            Pass("the reload coordinator waits for a drained network session, then proceeds");
        }
        finally
        {
            Directory.Delete(temporary, recursive: true);
        }
    }
}
