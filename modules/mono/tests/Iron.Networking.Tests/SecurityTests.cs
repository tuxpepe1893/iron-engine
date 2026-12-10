using System.Text;
using Iron.Networking;

namespace Iron.Networking.Tests;

/// <summary>Records what a machine sends and what security settings its transports are created with.</summary>
internal sealed class TapFactory(INetTransportFactory inner) : INetTransportFactory
{
    public readonly List<byte[]> Sent = new();
    public readonly List<TransportSecurity?> ServerSecurity = new();
    public readonly List<(string Target, TransportSecurity? Security)> Clients = new();

    public INetTransport CreateServer(NetworkTransportKind kind, int port, int maxClients, TransportSecurity? security = null)
    {
        ServerSecurity.Add(security);
        return new Tap(inner.CreateServer(kind, port, maxClients, security), Sent);
    }

    public INetTransport CreateClient(string target, TransportSecurity? security = null)
    {
        Clients.Add((target, security));
        return new Tap(inner.CreateClient(target, security), Sent);
    }

    private sealed class Tap(INetTransport transport, List<byte[]> sent) : INetTransport
    {
        public bool IsServer => transport.IsServer;
        public INetTransportListener? Listener { get => transport.Listener; set => transport.Listener = value; }

        public void Send(int peerId, ReadOnlySpan<byte> data, NetFlags flags)
        {
            sent.Add(data.ToArray());
            transport.Send(peerId, data, flags);
        }

        public void Poll() => transport.Poll();
        public void DisconnectPeer(int peerId) => transport.DisconnectPeer(peerId);
        public void Close() => transport.Close();
        public string GetAddress(int peerId) => transport.GetAddress(peerId);
        public float GetLatency(int peerId) => transport.GetLatency(peerId);
    }
}

/// <summary>The join password never crosses the wire, and encrypted lobbies hand their certificate settings to the transport.</summary>
internal static partial class SessionTests
{
    public static void RunSecurity()
    {
        PasswordProofsReplacePasswords();
        ProofsCannotBeReplayed();
        EncryptedLobbySettings();
        HandoffNeverSendsPassword();
    }

    private static bool Contains(IEnumerable<byte[]> packets, string text)
    {
        var needle = Encoding.UTF8.GetBytes(text);
        return packets.Any(p => p.AsSpan().IndexOf(needle) >= 0);
    }

    public static void PasswordProofsReplacePasswords()
    {
        var lan = new Lan();
        lan.Factory = new TapFactory(lan.Network);
        var tap = (TapFactory)lan.Factory;
        var host = HostWith(lan, new LobbyConfig { Port = 7000, Password = "correct horse battery" });
        try
        {
            Networking.Password = "correct horse battery";
            var good = JoinWith(lan, "good");
            Networking.Password = "wrong horse battery";
            var bad = JoinWith(lan, "bad");
            Check(Joined(good) && !Joined(bad) && bad.Ended[0] == "Wrong password.", "the right password gets in, a wrong one does not, with challenges answered by proofs");
        }
        finally
        {
            Networking.Password = "";
        }
        Check(!Contains(tap.Sent, "correct horse battery") && !Contains(tap.Sent, "wrong horse battery"), "no packet from either side contains a password");
        Check(tap.Sent.Count(p => p[0] == (byte)MsgType.Challenge) == 2, "the host challenged each joiner");

        // A host without a password gets no proof either: a client's password stays on its machine.
        var open = new Lan { Factory = null };
        open.Factory = new TapFactory(open.Network);
        HostWith(open, new LobbyConfig { Port = 7000 });
        Networking.Password = "private to me";
        try
        {
            var visitor = JoinWith(open, "visitor");
            Check(Joined(visitor) && !Contains(((TapFactory)open.Factory).Sent, "private to me"), "a client's password is not sent to a host that has none");
        }
        finally
        {
            Networking.Password = "";
        }
        Pass("join passwords: challenge and proof, never the password on the wire");
    }

    public static void ProofsCannotBeReplayed()
    {
        var lan = new Lan();
        var tap = new TapFactory(lan.Network);
        lan.Factory = tap;
        HostWith(lan, new LobbyConfig { Port = 7000, Password = "pw" });
        Networking.Password = "pw";
        try
        {
            Check(Joined(JoinWith(lan, "alice")), "alice joins with the password");
        }
        finally
        {
            Networking.Password = "";
        }
        var hello = tap.Sent.Last(p => p[0] == (byte)MsgType.Hello);

        var replay = new RawPeer(lan);
        lan.Pump(0.2);
        replay.Transport.Send(1, hello, NetFlags.Reliable);
        lan.Pump(0.2);
        Check(replay.WelcomedAs == Guid.Empty && replay.RejectedWith == JoinAccess.BadPasswordReason, $"alice's recorded Hello is refused ({replay.RejectedWith})");

        var proofless = new RawPeer(lan);
        lan.Pump(0.2);
        proofless.Hello("nobody");
        lan.Pump(0.2);
        Check(proofless.WelcomedAs == Guid.Empty && proofless.RejectedWith == JoinAccess.BadPasswordReason, "a Hello without a proof is refused");

        // A Hello sent before the challenge arrived has nothing to answer.
        var early = new RawPeer(lan);
        early.Hello("early");
        lan.Pump(0.2);
        Check(early.WelcomedAs == Guid.Empty, "a Hello without a proof for this peer's challenge does not get in");

        var raw = new RawPeer(lan);
        lan.Pump(0.2);
        var challenge = new NetReader(raw.Of(MsgType.Challenge).Single(), 1, raw.Of(MsgType.Challenge).Single().Length - 1);
        var nonce = challenge.ReadBytes()!;
        var salt = challenge.ReadBytes()!;
        raw.Hello("bob", proof: JoinAccess.MakeProof("pw", salt, nonce));
        lan.Pump(0.2);
        Check(raw.WelcomedAs != Guid.Empty, "a proof made for the challenge this peer was given gets in");
        Pass("a proof answers one challenge and cannot be replayed");
    }

    public static void EncryptedLobbySettings()
    {
        var lan = new Lan();
        var tap = new TapFactory(lan.Network);
        lan.Factory = tap;
        var security = new TransportSecurity { CertificatePath = "user://a.crt", KeyPath = "user://a.key" };
        var host = HostWith(lan, new LobbyConfig { Port = 7000, Encrypted = true, Security = security });
        Check(tap.ServerSecurity.Single() == security, "an encrypted lobby opens its transport with the lobby's certificate settings");
        Check(!host.Run(() => host.System.CanHandoffHost()), "an encrypted lobby does not migrate");
        var plain = lan.Add("plain");
        plain.Run(() => plain.System.StartHost(new LobbyConfig { Port = 7001 }));
        Check(tap.ServerSecurity.Count == 2 && tap.ServerSecurity[1] == null, "a plain lobby gets no security settings");

        var trust = new TransportSecurity { TrustedCertificatePath = "user://a.crt" };
        Networking.Security = trust;
        try
        {
            JoinWith(lan, "alice");
        }
        finally
        {
            Networking.Security = new TransportSecurity();
        }
        Check(tap.Clients.Single().Security == trust, "a client hands Networking.Security to its transport");

        var info = new LobbyInformation("x", "10.0.0.2", 27015, 1, 8, "", false, new Dictionary<string, string>()) { Encrypted = true };
        Check(info.ConnectTarget == "dtls://10.0.0.2:27015" && (info with { Transport = NetworkTransportKind.WebSocket }).ConnectTarget == "wss://10.0.0.2:27015"
            && (info with { Encrypted = false }).ConnectTarget == "10.0.0.2:27015", "lobby listings give dtls:// and wss:// targets");

        var options = DedicatedServerOptions.Parse(new[] { "--dedicated-server", "--server-encrypt", "--server-cert=c.crt", "--server-key=c.key" });
        Check(options.Lobby.Encrypted && options.Lobby.Security.CertificatePath == "c.crt" && options.Lobby.Security.KeyPath == "c.key", "dedicated server options enable encryption");
        Pass("encrypted lobbies: certificate settings reach the transport, targets and options");
    }

    public static void HandoffNeverSendsPassword()
    {
        var lan = new Lan();
        var tap = new TapFactory(lan.Network);
        lan.Factory = tap;
        var host = HostWith(lan, new LobbyConfig { Port = 7000, Password = "handoff secret" });
        Networking.Password = "handoff secret";
        try
        {
            var alice = lan.Join("alice", migrationPort: 7001);
            Check(Joined(alice), "alice joins with the password");
            host.Run(() => host.System.Disconnect());
            Check(lan.PumpUntil(() => alice.Run(() => Networking.IsHost), 10), "alice takes over");
            Check(tap.Sent.Any(p => p[0] == (byte)MsgType.HostHandoff), "the host handed over");
            Check(!Contains(tap.Sent, "handoff secret"), "the password is not in the handoff or any other packet");
            Check(alice.Run(() => alice.System.Access.HasPassword), "the new host still requires the password");
            var intruder = new RawPeer(lan, 7001);
            lan.Pump(0.2);
            intruder.Hello("intruder");
            lan.Pump(0.2);
            Check(intruder.WelcomedAs == Guid.Empty && intruder.RejectedWith == JoinAccess.BadPasswordReason, "and refuses a joiner without a proof");
        }
        finally
        {
            Networking.Password = "";
        }
        Pass("host handoff carries the verifier, never the password");

        var webrtc = new Lan();
        var machine = webrtc.Add("rtc");
        bool rejected = machine.Run(() =>
        {
            try { machine.System.StartHost(new LobbyConfig { Port = 7000, Transport = NetworkTransportKind.WebRTC, Encrypted = true }); return false; }
            catch (ArgumentException) { return true; }
        });
        Check(rejected, "Encrypted is refused for WebRTC");
    }
}
