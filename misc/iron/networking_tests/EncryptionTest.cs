using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Godot;
using Iron.Networking;

/// <summary>
/// Single-process test (role <c>encryption</c>): ENet over DTLS and WebSocket over TLS between transports that each have
/// their own <see cref="SceneMultiplayer"/>. The first server generates a self-signed certificate under user://, the others
/// reuse it. A client that pins that certificate, or accepts any, connects and exchanges packets; a client that trusts
/// only the system's certificates, one that pins another certificate and a plain ENet client do not connect. A server whose
/// generated certificate has expired makes a new one; one whose own certificate has expired refuses to start.
/// Prints <c>NET_OK encryption case</c> lines.
/// </summary>
public partial class EncryptionTest : Node
{
    private sealed class Recorder : INetTransportListener
    {
        public readonly List<int> Connected = new();
        public readonly List<string> Packets = new();
        public bool ToServer;

        public void OnPeerConnected(int peerId) => Connected.Add(peerId);
        public void OnPeerDisconnected(int peerId) { }
        public void OnPacket(int peerId, byte[] data) => Packets.Add(Encoding.UTF8.GetString(data));
        public void OnConnectedToServer() => ToServer = true;
        public void OnConnectionFailed() { }
        public void OnServerDisconnected() { }
    }

    private sealed class Case(string name, bool works, INetTransport server, INetTransport client, Recorder serverEvents, Recorder clientEvents)
    {
        public readonly string Name = name;
        public readonly bool Works = works;
        public readonly INetTransport Server = server, Client = client;
        public readonly Recorder ServerEvents = serverEvents, ClientEvents = clientEvents;
        public bool Pinged, Done;
    }

    public int Port;

    private const string CertificateA = "user://encryption_a.crt", KeyA = "user://encryption_a.key";
    private const string CertificateB = "user://encryption_b.crt", KeyB = "user://encryption_b.key";
    private const string CertificateC = "user://encryption_c.crt", KeyC = "user://encryption_c.key";
    private const string CertificateD = "user://encryption_d.crt", KeyD = "user://encryption_d.key";
    // How long a client that must not connect gets.
    private const double RefusalWait = 5;

    private readonly List<Case> _cases = new();
    private double _elapsed;
    private bool _finished;

    private static void Print(string line)
    {
        GD.Print(line);
        Console.Out.Flush();
    }

    private void Fail(string reason)
    {
        Print($"NET_FAIL encryption {reason}");
        Shutdown();
        GetTree().Quit(1);
    }

    private void Add(string name, bool works, NetworkTransportKind kind, TransportSecurity? server, string clientTarget, TransportSecurity? client)
    {
        int port = Port + _cases.Count;
        var serverEvents = new Recorder();
        var clientEvents = new Recorder();
        var serverTransport = new GodotTransportFactory { Multiplayer = new SceneMultiplayer() }.CreateServer(kind, port, 4, server);
        serverTransport.Listener = serverEvents;
        var clientTransport = new GodotTransportFactory { Multiplayer = new SceneMultiplayer() }.CreateClient(clientTarget.Replace("{port}", port.ToString(), StringComparison.Ordinal), client);
        clientTransport.Listener = clientEvents;
        _cases.Add(new Case(name, works, serverTransport, clientTransport, serverEvents, clientEvents));
    }

    /// <summary>Writes a certificate that expired years ago, issued to <paramref name="name"/>.</summary>
    private static void WriteExpired(string certificatePath, string keyPath, string name)
    {
        var crypto = new Crypto();
        var key = crypto.GenerateRsa(2048);
        crypto.GenerateSelfSignedCertificate(key, name, "20100101000000", "20150101000000").Save(certificatePath);
        key.Save(keyPath);
    }

    private bool CheckExpiredCertificates()
    {
        // One of ours that expired is replaced, so clients can connect again.
        WriteExpired(CertificateC, KeyC, $"CN={TransportSecurity.SelfSignedName},O=Iron Engine");
        string expired = FileAccess.GetFileAsString(CertificateC);
        var renewed = new GodotTransportFactory { Multiplayer = new SceneMultiplayer() }.CreateServer(NetworkTransportKind.ENet, Port + 20, 4, new TransportSecurity { CertificatePath = CertificateC, KeyPath = KeyC });
        renewed.Close();
        string current = FileAccess.GetFileAsString(CertificateC);
        if (current == expired || System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(current).NotAfter < DateTime.Now)
        {
            Fail("an expired generated certificate was not replaced by a valid one");
            return false;
        }
        Print("NET_OK encryption expired-generated-renewed");

        // The user's own certificate is not ours to replace: the host says why it cannot start.
        WriteExpired(CertificateD, KeyD, "CN=my-server");
        string theirs = FileAccess.GetFileAsString(CertificateD);
        try
        {
            new GodotTransportFactory { Multiplayer = new SceneMultiplayer() }.CreateServer(NetworkTransportKind.ENet, Port + 21, 4, new TransportSecurity { CertificatePath = CertificateD, KeyPath = KeyD }).Close();
            Fail("a server started with an expired certificate of the user's");
            return false;
        }
        catch (InvalidOperationException e) when (e.Message.Contains("expired on 2015-01-01", StringComparison.Ordinal))
        {
        }
        if (FileAccess.GetFileAsString(CertificateD) != theirs)
        {
            Fail("the user's expired certificate was overwritten");
            return false;
        }
        Print("NET_OK encryption expired-user-refused");
        return true;
    }

    public override void _Ready()
    {
        // The certificates are made on first use: start without any.
        foreach (var path in new[] { CertificateA, KeyA, CertificateB, KeyB, CertificateC, KeyC, CertificateD, KeyD })
            if (FileAccess.FileExists(path))
                DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(path));
        var a = new TransportSecurity { CertificatePath = CertificateA, KeyPath = KeyA };
        var b = new TransportSecurity { CertificatePath = CertificateB, KeyPath = KeyB };
        var pinA = new TransportSecurity { TrustedCertificatePath = CertificateA };
        Add("dtls-pinned", true, NetworkTransportKind.ENet, a, "dtls://127.0.0.1:{port}", pinA);
        if (!FileAccess.FileExists(CertificateA) || !FileAccess.FileExists(KeyA))
        {
            Fail("the first server did not generate a certificate");
            return;
        }
        string generated = FileAccess.GetFileAsString(CertificateA);
        Add("dtls-unverified", true, NetworkTransportKind.ENet, a, "dtls://127.0.0.1:{port}", new TransportSecurity { AllowUnverified = true });
        if (FileAccess.GetFileAsString(CertificateA) != generated)
        {
            Fail("a second server replaced the certificate instead of reusing it");
            return;
        }
        Add("dtls-other-certificate", false, NetworkTransportKind.ENet, b, "dtls://127.0.0.1:{port}", pinA);
        Add("dtls-system-trust", false, NetworkTransportKind.ENet, a, "dtls://127.0.0.1:{port}", new TransportSecurity());
        Add("dtls-plain-client", false, NetworkTransportKind.ENet, a, "127.0.0.1:{port}", null);
        Add("wss-pinned", true, NetworkTransportKind.WebSocket, a, "wss://127.0.0.1:{port}", pinA);
        Add("wss-system-trust", false, NetworkTransportKind.WebSocket, a, "wss://127.0.0.1:{port}", new TransportSecurity());
        if (!CheckExpiredCertificates())
            return;
        Print("NET_LISTENING");
    }

    public override void _Process(double delta)
    {
        if (_finished || _cases.Count == 0)
            return;
        _elapsed += delta;
        foreach (var c in _cases)
        {
            c.Server.Poll();
            c.Client.Poll();
            if (c.Done)
                continue;
            if (c.Works)
            {
                if (c.ClientEvents.ToServer && c.ServerEvents.Connected.Count == 1 && !c.Pinged)
                {
                    c.Pinged = true;
                    c.Client.Send(1, Encoding.UTF8.GetBytes("ping"), NetFlags.Reliable);
                }
                if (c.ServerEvents.Packets.Contains("ping") && !c.ClientEvents.Packets.Contains("pong"))
                    c.Server.Send(c.ServerEvents.Connected[0], Encoding.UTF8.GetBytes("pong"), NetFlags.Reliable);
                if (c.ClientEvents.Packets.Contains("pong"))
                    Complete(c);
            }
            else if (c.ClientEvents.ToServer || c.ServerEvents.Connected.Count > 0)
            {
                Fail($"{c.Name}: connected although it must be refused");
                return;
            }
            else if (_elapsed > RefusalWait)
            {
                Complete(c);
            }
        }
        if (_elapsed > 15)
        {
            Fail("timed out waiting for " + string.Join(", ", _cases.Where(c => !c.Done).Select(c => c.Name)));
            return;
        }
        if (_cases.All(c => c.Done))
        {
            _finished = true;
            Shutdown();
            Print("NET_DONE encryption");
            GetTree().Quit(0);
        }
    }

    private static void Complete(Case c)
    {
        c.Done = true;
        Print($"NET_OK encryption {c.Name}");
    }

    private void Shutdown()
    {
        foreach (var c in _cases)
        {
            c.Client.Close();
            c.Server.Close();
        }
        _cases.Clear();
    }
}
