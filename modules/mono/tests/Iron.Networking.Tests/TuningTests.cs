using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Iron.Networking;

namespace Iron.Networking.Tests;

/// <summary>Per-system tuning settings, the clock estimates that reset with the session and the per-sender interpolation delay.</summary>
internal static partial class SessionTests
{
    public static void RunTuning()
    {
        TuningSettingsArePerSystem();
        ClockEstimatesDoNotSurviveTheSession();
        InterpolationDelayIsPerSender();
        ExpiredCertificatesAreRecognised();
    }

    private static Guid IdOf(Machine on, string name) => on.Run(() => Connection.All.First(c => c.Name == name).Id);

    public static void TuningSettingsArePerSystem()
    {
        try
        {
            var lan = new Lan();
            var host = lan.Host();
            var alice = lan.Join("alice");
            var log = new List<string>();
            using var handler = Networking.AddMessageHandler<Beep>((m, from) => log.Add($"{Connection.Local.Name}:{m.Value}"));
            void Send() { host.Run(() => Connection.All.First(c => c.Name == "alice").SendMessage(new Beep(1, 0))); alice.Run(() => Connection.Host!.SendMessage(new Beep(2, 0))); }

            // Only the host's sends are slowed.
            host.System.Tuning.FakeLag = 300;
            Send();
            lan.Pump(0.1);
            Check(log.SequenceEqual(new[] { "host:2" }), $"the host's sends are late, the client's are not: {string.Join(",", log)}");
            lan.Pump(0.4);
            Check(log.Contains("alice:1"), "and arrive after the lag");

            // Without an override a system follows the process-wide value; an override beats it.
            host.System.Tuning.FakeLag = null;
            Networking.FakeLag = 300;
            log.Clear();
            Send();
            lan.Pump(0.1);
            Check(log.Count == 0, $"the static value is the default for every system: {string.Join(",", log)}");
            lan.Pump(0.4);
            alice.System.Tuning.FakeLag = 0;
            log.Clear();
            Send();
            lan.Pump(0.1);
            Check(log.SequenceEqual(new[] { "host:2" }), $"one system overrides it with none: {string.Join(",", log)}");
            Networking.FakeLag = 0;

            // The interpolation delay can be pinned for one system.
            host.System.Tuning.InterpolationTime = 0.25;
            Check(host.System.InterpolationDelay == 0.25 && alice.System.InterpolationDelay < 0.1, $"the interpolation delay is pinned for one system ({host.System.InterpolationDelay}, {alice.System.InterpolationDelay})");
            host.System.Tuning.InterpolationTime = null;

            // Dormancy: the same idle object sleeps on the machine that allows it only.
            var idle = SpawnPlayer(host, "Idle");
            lan.Pump(0.3);
            host.System.Tuning.DormancyDelay = 0;
            lan.Pump(2.5);
            Check(!host.ObjectOf(idle)!.IsDormant && alice.ObjectOf(Find(alice, "Idle")!)!.IsDormant, "dormancy follows each system's own delay");
            host.System.Tuning.DormancyDelay = null;

            // The update rate is the host's: clients follow it, whatever they set.
            host.System.Tuning.UpdateRate = 20;
            alice.System.Tuning.UpdateRate = 90;
            lan.Pump(0.3);
            Check(alice.System.Tuning.EffectiveUpdateRate == 20 && Math.Abs(alice.System.BaseInterpolation - 0.1) < 1e-9, $"a client uses the host's update rate ({alice.System.Tuning.EffectiveUpdateRate})");
            var late = lan.Join("late");
            Check(late.System.Tuning.EffectiveUpdateRate == 20, "a player who joins later gets it too");
            host.System.Tuning.UpdateRate = null;
            lan.Pump(0.3);
            Check(alice.System.Tuning.EffectiveUpdateRate == 60, "and follows it back");
            alice.System.Tuning.UpdateRate = null;

            // The send budget refills at the system's rate.
            var slow = new SendBudget(0, new NetworkTuning { SendRate = 1 });
            var fast = new SendBudget(0, new NetworkTuning { SendRate = 4096 });
            slow.Credit = fast.Credit = 0;
            slow.Refill(0.5);
            fast.Refill(0.5);
            Check(slow.Credit < 600 && fast.Credit > 2000, $"the send rate is per system ({slow.Credit}, {fast.Credit})");
            Pass("fake lag, interpolation delay, dormancy and send rate are per network system, with the statics as defaults");
        }
        finally
        {
            ResetBandwidth();
        }
    }

    public static void ClockEstimatesDoNotSurviveTheSession()
    {
        try
        {
            var lan = new Lan();
            var host = lan.Host();
            var alice = lan.Join("alice");
            var mover = SpawnPlayer(host, "Mover");
            lan.Pump(0.3);
            host.System.Tuning.FakeLag = 40;
            host.System.Tuning.FakeJitter = 150;
            for (int i = 0; i < 4 * 60; i++)
            {
                mover.Speed = i;
                lan.Step();
            }
            var hostId = alice.Run(() => Connection.Host!.Id);
            double jittery = alice.System.InterpolationDelayFor(hostId);
            Check(jittery > alice.System.BaseInterpolation + 0.04, $"the link to the host is measured as jittery ({jittery})");

            // The same host again, in a new session: the estimate starts over.
            alice.Run(() => alice.System.Shutdown("test"));
            alice.Run(() => alice.System.StartClient("loopback:7000"));
            Check(alice.System.InterpolationDelayFor(hostId) == alice.System.BaseInterpolation, $"a new session does not inherit the old delay ({alice.System.InterpolationDelayFor(hostId)})");
            Pass("the clock offset and delay estimates of a peer do not carry over to a new session");
        }
        finally
        {
            ResetBandwidth();
        }
    }

    public static void InterpolationDelayIsPerSender()
    {
        try
        {
            var lan = new Lan();
            var host = lan.Host();
            var alice = lan.Join("alice");
            var bob = lan.Join("bob");
            var fromAlice = SpawnPlayer(alice, "FromAlice");
            var fromBob = SpawnPlayer(bob, "FromBob");
            lan.Pump(0.3);
            alice.System.Tuning.FakeLag = 40;
            alice.System.Tuning.FakeJitter = 150;
            for (int i = 0; i < 4 * 60; i++)
            {
                fromAlice.Speed = i;
                fromBob.Speed = i;
                lan.Step();
            }
            double bad = host.System.InterpolationDelayFor(IdOf(host, "alice"));
            double good = host.System.InterpolationDelayFor(IdOf(host, "bob"));
            Check(bad > alice.System.BaseInterpolation + 0.04, $"alice's link is measured as jittery ({bad})");
            Check(good < alice.System.BaseInterpolation + 0.02, $"bob's delay is not lengthened by it ({good})");
            Check(host.System.InterpolationDelay >= bad, "the delay reported for the system is the longest in use");
            Check(bob.System.InterpolationDelayFor(bob.Run(() => Connection.Host!.Id)) < alice.System.BaseInterpolation + 0.02, "and the host's own objects stay on a short delay on a good link");
            Pass("the interpolation delay is estimated per sender: one jittery client delays only its own objects");
        }
        finally
        {
            ResetBandwidth();
        }
    }

    private static string CertificatePem(string subject, DateTimeOffset notBefore, DateTimeOffset notAfter)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(notBefore, notAfter);
        return certificate.ExportCertificatePem();
    }

    public static void ExpiredCertificatesAreRecognised()
    {
        var now = new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);
        string ours = $"CN={TransportSecurity.SelfSignedName},O=Iron Engine";
        Check(CertificateValidity.Problem(CertificatePem(ours, now.AddYears(-1), now.AddYears(1)), now, out bool generated) == null && generated, "a valid certificate of ours passes");
        Check(CertificateValidity.Problem(CertificatePem(ours, now.AddYears(-3), now.AddYears(-1)), now, out generated) == "expired on 2025-12-10" && generated, "an expired one is named as ours, so it can be replaced");
        Check(CertificateValidity.Problem(CertificatePem($"O=Iron Engine,CN={TransportSecurity.SelfSignedName}", now.AddYears(-3), now.AddYears(-1)), now, out generated) != null && generated, "whatever the order of the name's parts");
        Check(CertificateValidity.Problem(CertificatePem("CN=my-server", now.AddYears(-3), now.AddYears(-1)), now, out generated) == "expired on 2025-12-10" && !generated, "an expired one of the user's is not ours to replace");
        Check(CertificateValidity.Problem(CertificatePem(ours, now.AddYears(1), now.AddYears(2)), now, out _) == "is not valid before 2027-12-10", "one that is not valid yet is reported too");
        Check(CertificateValidity.Problem("not a certificate", now, out _) == null, "what cannot be read here is left to the engine to report");
        Pass("a certificate's validity period is read, and generated certificates are told from the user's");
    }
}
