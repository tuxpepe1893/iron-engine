using Iron.Networking;

namespace Iron.Networking.Tests;

/// <summary>A networked object that counts how often its synchronized value is read.</summary>
public class Probe : TestNode
{
    public static int Reads;
    private int _value;

    [Sync] public int Value { get => Interlocked.Increment(ref Reads) > 0 ? _value : 0; set => _value = value; }

    public int Current => _value;
}

/// <summary>Dormancy, the per-connection send budget and the interpolation delay.</summary>
internal static partial class SessionTests
{
    public static void RunBandwidth()
    {
        DormancySkipsIdleObjects();
        SendBudgetCapsBytesAndStaysFair();
        MessageCapLimitsPacketsPerTick();
        InterpolationDelayFollowsRateAndJitter();
        NewConnectionsCanSendAndLateBurstsRaiseJitterAtOnce();
    }

    private static void ResetBandwidth()
    {
        Networking.DormancyDelay = 1.0;
        Networking.SendRate = 5120;
        Networking.MaxOutgoingMessagesPerTick = 1024;
        Networking.InterpolationTime = 0;
        Networking.UpdateRate = 60;
        ResetConditions();
    }

    private static List<Probe> SpawnProbes(Machine machine, int count)
    {
        var probes = new List<Probe>();
        for (int i = 0; i < count; i++)
        {
            var probe = new Probe { Name = "probe" + i };
            machine.World.Root.Add(probe);
            machine.Run(() => Check(machine.System.Spawn(probe, new NetworkSpawnOptions(), NetworkMode.Object), "spawn failed"));
            probes.Add(probe);
        }
        return probes;
    }

    private static long DeltaBytes(Machine machine) => machine.Run(() => Networking.MessageStatistics.FirstOrDefault(s => s.Type == "Delta").OutBytes);

    private static long DeltaMessages(Machine machine) => machine.Run(() => Networking.MessageStatistics.FirstOrDefault(s => s.Type == "Delta").OutMessages);

    /// <summary>
    /// 300 idle objects and 5 moving ones. Before (dormancy off) every tick reads every member; after, idle objects are
    /// read once per eight ticks. The bytes sent do not change: acknowledged idle state was never sent again.
    /// </summary>
    public static void DormancySkipsIdleObjects()
    {
        try
        {
            var results = new Dictionary<string, (double ReadsPerTick, double BytesPerTick)>();
            foreach (var (label, delay) in new[] { ("before", 0.0), ("after", 1.0) })
            {
                Networking.DormancyDelay = delay;
                var lan = new Lan();
                var host = lan.Host();
                var alice = lan.Join("alice");
                var probes = SpawnProbes(host, 305);
                lan.Pump(2.5);
                var moving = probes.Take(5).ToList();
                var copy = alice.Run(() => Networking.Objects.Count(o => o.Root is Probe));
                Check(copy == 305, $"alice has all objects ({copy})");
                Probe.Reads = 0;
                long bytes = DeltaBytes(host);
                const int ticks = 120;
                for (int i = 0; i < ticks; i++)
                {
                    foreach (var probe in moving)
                        probe.Value = i + 1;
                    lan.Step();
                }
                results[label] = ((double)Probe.Reads / ticks, (double)(DeltaBytes(host) - bytes) / ticks);
                var idle = host.ObjectOf(probes[100])!;
                Check(idle.IsDormant == (delay > 0), $"{label}: idle object dormant state ({idle.IsDormant})");
                Check(!host.ObjectOf(moving[0])!.IsDormant, $"{label}: a moving object stays awake");
                var last = alice.Run(() => Networking.Objects.Where(o => o.Root is Probe p && p.Name == "probe0").Select(o => ((Probe)o.Root).Current).First());
                Check(last >= ticks - 8, $"{label}: moving objects keep arriving ({last})");
                lan.Machines.Clear();
            }
            var (readsBefore, bytesBefore) = results["before"];
            var (readsAfter, bytesAfter) = results["after"];
            Console.WriteLine($"     dormancy: reads per tick {readsBefore:0.0} -> {readsAfter:0.0}, delta bytes per tick {bytesBefore:0.0} -> {bytesAfter:0.0}");
            Check(readsBefore >= 300, $"without dormancy every member is read every tick ({readsBefore})");
            Check(readsAfter < readsBefore / 4, $"dormant objects are read about once per {NetworkSystem.DormantPollTicks} ticks ({readsAfter} vs {readsBefore})");
            Check(bytesAfter <= bytesBefore * 1.1 + 1, $"dormancy does not cost bandwidth ({bytesAfter} vs {bytesBefore})");

            // A change to a dormant object is noticed within a poll period; Wake makes it immediate.
            Networking.DormancyDelay = 1.0;
            var net = new Lan();
            var h = net.Host();
            var a = net.Join("alice");
            var pair = SpawnProbes(h, 2);
            net.Pump(2.5);
            Check(h.ObjectOf(pair[0])!.IsDormant && h.ObjectOf(pair[1])!.IsDormant, "idle objects fall asleep");
            Probe.Reads = 0;
            // Each object has a random phase in the poll period: over one whole period it is read exactly once.
            for (int i = 0; i < NetworkSystem.DormantPollTicks; i++)
                net.Step();
            Check(Probe.Reads == 2, $"a dormant object is read once per {NetworkSystem.DormantPollTicks} ticks ({Probe.Reads} reads for two objects)");
            pair[0].Value = 7;
            for (int i = 0; i < NetworkSystem.DormantPollTicks + 1; i++)
                net.Step();
            Check(!h.ObjectOf(pair[0])!.IsDormant, "a noticed change wakes the object");
            net.Pump(0.2);
            Check(valueOf(a, "probe0") == 7, $"the change reaches the client ({valueOf(a, "probe0")})");
            pair[1].Value = 9;
            h.Run(() => h.ObjectOf(pair[1])!.Wake());
            net.Step();
            net.Pump(0.1);
            Check(valueOf(a, "probe1") == 9, "a woken object sends its change on the next tick");
            Pass("dormancy: idle objects are read once per poll period, changes wake them, Wake is immediate, bytes do not grow");
        }
        finally
        {
            ResetBandwidth();
        }

        static int valueOf(Machine machine, string name) => machine.Run(() => Networking.Objects.Where(o => o.Root is Probe p && p.Name == name).Select(o => ((Probe)o.Root).Current).First());
    }

    /// <summary>
    /// 100 objects change every tick. Unbudgeted that is about 180 KB/s; with a budget of 8 KB/s the bytes stay near
    /// it, nobody is starved and everything converges once the changes stop.
    /// </summary>
    public static void SendBudgetCapsBytesAndStaysFair()
    {
        try
        {
            Networking.DormancyDelay = 0;
            var lan = new Lan();
            var host = lan.Host();
            var alice = lan.Join("alice");
            var probes = SpawnProbes(host, 100);
            lan.Pump(1.0);
            double Rate(int seconds)
            {
                long before = DeltaBytes(host);
                for (int i = 0; i < seconds * 60; i++)
                {
                    foreach (var probe in probes)
                        probe.Value++;
                    lan.Step();
                }
                return (double)(DeltaBytes(host) - before) / seconds;
            }
            double open = Rate(2);
            Networking.SendRate = 8;
            lan.Pump(0.2);
            var seen = new Dictionary<string, int>();
            var alicesProbes = alice.Run(() => Networking.Objects.Select(o => o.Root).OfType<Probe>().ToList());
            foreach (var p in alicesProbes)
                seen[p.Name] = p.Current;
            double budgeted = Rate(5);
            Console.WriteLine($"     send budget: delta bytes per second {open:0} unbudgeted, {budgeted:0} with SendRate 8 (8192 B/s)");
            Check(open > 100_000, $"without a budget the load is large ({open})");
            Check(budgeted < 8192 * 1.25, $"the budget holds ({budgeted} B/s)");
            Check(budgeted > 8192 * 0.5, $"the budget is used ({budgeted} B/s)");
            int starved = alicesProbes.Count(p => p.Current == seen[p.Name]);
            Check(starved == 0, $"every object was updated at least once in 5 s despite the budget ({starved} starved)");

            Networking.SendRate = 5120;
            lan.Pump(0.5);
            Check(alicesProbes.All(p => p.Current == probes[int.Parse(p.Name[5..])].Current), "everything converges after the load stops");
            Pass("send budget caps outgoing bytes per connection, serves waiting objects first and converges afterwards");
        }
        finally
        {
            ResetBandwidth();
        }
    }

    public static void MessageCapLimitsPacketsPerTick()
    {
        try
        {
            Networking.DormancyDelay = 0;
            var lan = new Lan();
            var host = lan.Host();
            lan.Join("alice");
            var probes = SpawnProbes(host, 200);
            lan.Pump(1.0);
            double Packets(int ticks)
            {
                long before = DeltaMessages(host);
                for (int i = 0; i < ticks; i++)
                {
                    foreach (var probe in probes)
                        probe.Value++;
                    lan.Step();
                }
                return (double)(DeltaMessages(host) - before) / ticks;
            }
            double open = Packets(30);
            Networking.MaxOutgoingMessagesPerTick = 1;
            double capped = Packets(30);
            Console.WriteLine($"     message cap: delta packets per tick {open:0.0} -> {capped:0.0}");
            Check(open >= 3, $"the load needs several packets per tick ({open})");
            Check(capped <= 1.01, $"at most one packet per tick and connection ({capped})");
            Pass("MaxOutgoingMessagesPerTick limits the state packets per tick and connection");
        }
        finally
        {
            ResetBandwidth();
        }
    }

    public static void InterpolationDelayFollowsRateAndJitter()
    {
        try
        {
            var lan = new Lan();
            var host = lan.Host();
            var alice = lan.Join("alice");
            var mover = SpawnPlayer(host, "Mover");
            void Move(double seconds)
            {
                for (int i = 0; i < seconds * 60; i++)
                {
                    mover.Speed = i;
                    lan.Step();
                }
            }
            Move(1.0);
            double Delay() => alice.Run(() => Networking.InterpolationTime);
            Check(Math.Abs(Delay() - 2.0 / 60) < 0.005, $"on a clean link the delay is two update intervals ({Delay()})");

            Networking.UpdateRate = 30;
            Move(3.0);
            Check(Math.Abs(Delay() - 2.0 / 30) < 0.01, $"it follows the update rate ({Delay()})");
            Networking.UpdateRate = 60;
            Move(5.0);
            double clean = Delay();

            Networking.FakeLag = 40;
            Networking.FakeJitter = 120;
            Move(4.0);
            double jittery = Delay();
            Check(jittery > clean + 0.04 && jittery < 1.0, $"jitter lengthens the delay ({clean} -> {jittery})");

            ResetConditions();
            Move(15.0);
            Check(Delay() < jittery - 0.04 && Delay() < clean + 0.04, $"it shrinks again on a clean link ({Delay()})");

            Networking.InterpolationTime = 0.25;
            Move(1.0);
            Check(Delay() == 0.25 && host.Run(() => Networking.InterpolationTime) == 0.25, "a set value pins the delay");
            Networking.FakeJitter = 120;
            Move(2.0);
            Check(Delay() == 0.25, "a pinned delay ignores jitter");
            ResetConditions();
            Networking.InterpolationTime = 0;
            // The estimate fell only while the value was pinned in the background: it needs time to shrink again.
            Move(6.0);
            Check(Delay() < 0.1, $"0 returns to the measured delay ({Delay()})");
            Console.WriteLine($"     interpolation delay: clean {clean * 1000:0} ms, jittery {jittery * 1000:0} ms");
            Pass("interpolation delay follows the update rate and measured jitter, and can be pinned");
        }
        finally
        {
            ResetBandwidth();
        }
    }

    /// <summary>A new connection's budget holds a full bucket (its first tick sends), and one late packet raises the jitter estimate fully.</summary>
    public static void NewConnectionsCanSendAndLateBurstsRaiseJitterAtOnce()
    {
        var budget = new SendBudget(10.0, new NetworkTuning());
        budget.Refill(10.0);
        Check(budget.Credit >= NetworkSystem.MaxDeltaPacket * 2, $"a new budget starts full ({budget.Credit})");

        var clock = new ClockOffset();
        double now = 0;
        for (int i = 0; i < 60; i++)
        {
            now += 1.0 / 60;
            clock.Sample(now, now + 0.03);
        }
        Check(clock.Jitter(now) < 0.005, $"no jitter on a steady link ({clock.Jitter(now)})");
        now += 1.0 / 60;
        clock.Sample(now, now + 0.03 + 0.2);
        Check(Math.Abs(clock.Jitter(now) - 0.2) < 0.005, $"one packet 200 ms late raises the estimate to 200 ms ({clock.Jitter(now)})");
        Pass("a new send budget starts full and a late packet raises the jitter at once");
    }
}
