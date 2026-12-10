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
        JoinersDuringAHandoffAreRefused();
        CullStateOfAJoinSnapshotIsDecidedOnce();
        ChangesBeforeAJoinAreInItsSnapshotEvenWhenDormant();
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
