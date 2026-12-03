using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Iron.Networking;

/// <summary>
/// Single-process test of the WebRTC transport (role <c>webrtc-loopback</c>): one server and two client transports, each
/// on its own <see cref="SceneMultiplayer"/>, signal through the real WebSocket signaling on localhost and connect
/// with <see cref="WebRtcPeerConnectionLoopback"/> connections. Prints <c>NET_OK webrtc check</c> lines.
/// </summary>
public partial class WebRtcLoopbackTest : Node
{
    private sealed class Recorder : INetTransportListener
    {
        public readonly List<int> Connected = new();
        public readonly List<int> Disconnected = new();
        public readonly List<(int Peer, string Text)> Packets = new();
        public bool ToServer;
        public bool Failed;
        public bool ServerGone;

        public void OnPeerConnected(int peerId) => Connected.Add(peerId);
        public void OnPeerDisconnected(int peerId) => Disconnected.Add(peerId);
        public void OnPacket(int peerId, byte[] data) => Packets.Add((peerId, System.Text.Encoding.UTF8.GetString(data)));
        public void OnConnectedToServer() => ToServer = true;
        public void OnConnectionFailed() => Failed = true;
        public void OnServerDisconnected() => ServerGone = true;
    }

    public int Port;

    private readonly HashSet<string> _done = new();
    private readonly List<INetTransport> _transports = new();
    private INetTransport? _server, _c1, _c2, _bad;
    private Recorder _sr = new(), _r1 = new(), _r2 = new(), _rb = new();
    private int _stage;
    private double _elapsed, _stageStart;
    private int _c1Id, _c2Id;

    private static void Print(string line)
    {
        GD.Print(line);
        Console.Out.Flush();
    }

    private void Ok(string check)
    {
        if (_done.Add(check))
            Print($"NET_OK webrtc {check}");
    }

    private void Fail(string reason)
    {
        Print($"NET_FAIL webrtc {reason}");
        Shutdown();
        GetTree().Quit(1);
    }

    private INetTransport Create(Func<GodotTransportFactory, INetTransport> make, Recorder recorder)
    {
        var factory = new GodotTransportFactory { Multiplayer = new SceneMultiplayer() };
        var transport = make(factory);
        transport.Listener = recorder;
        _transports.Add(transport);
        return transport;
    }

    private static void Send(INetTransport transport, int peer, string text, NetFlags flags = NetFlags.Reliable) =>
        transport.Send(peer, System.Text.Encoding.UTF8.GetBytes(text), flags);

    public override void _Ready()
    {
        // Without the webrtc-native extension, real WebRTC must be reported as unavailable instead of half-working.
        if (!WebRtcSettings.IsAvailable)
        {
            try
            {
                new GodotTransportFactory().CreateServer(NetworkTransportKind.WebRTC, Port + 7, 4);
                Fail("CreateServer succeeded without a WebRTC implementation");
                return;
            }
            catch (InvalidOperationException e) when (e.Message.Contains("webrtc-native", StringComparison.Ordinal))
            {
                Ok("unavailable-reported");
            }
        }
        else
        {
            Ok("unavailable-reported"); // A WebRTC extension is installed; nothing to report.
        }

        WebRtcSettings.UseLoopback();
        WebRtcSettings.ConnectTimeout = 5;
        _server = Create(f => f.CreateServer(NetworkTransportKind.WebRTC, Port, 4), _sr);
        _c1 = Create(f => f.CreateClient($"webrtc://127.0.0.1:{Port}"), _r1);
        _c2 = Create(f => f.CreateClient($"webrtc://127.0.0.1:{Port}"), _r2);
        Print("NET_LISTENING");
    }

    private void Next()
    {
        _stage++;
        _stageStart = _elapsed;
    }

    public override void _Process(double delta)
    {
        _elapsed += delta;
        foreach (var transport in _transports.ToList())
            transport.Poll();
        if (_elapsed - _stageStart > 10)
        {
            Fail($"stage {_stage} timed out (server connected {string.Join(",", _sr.Connected)}, c1 {_r1.ToServer}, c2 {_r2.ToServer})");
            return;
        }
        try
        {
            Step();
        }
        catch (Exception e)
        {
            Fail(e.ToString().Replace('\n', ' '));
        }
    }

    private void Step()
    {
        switch (_stage)
        {
            case 0:
                if (_r1.ToServer && _r2.ToServer && _sr.Connected.Count == 2)
                {
                    Ok("connect");
                    // Tell each client its id so the routing check below can tell them apart.
                    foreach (int id in _sr.Connected)
                        Send(_server!, id, "id:" + id);
                    Next();
                }
                break;
            case 1:
                if (_r1.Packets.Any(p => p.Text.StartsWith("id:", StringComparison.Ordinal)) && _r2.Packets.Any(p => p.Text.StartsWith("id:", StringComparison.Ordinal)))
                {
                    _c1Id = int.Parse(_r1.Packets.First(p => p.Text.StartsWith("id:", StringComparison.Ordinal)).Text[3..]);
                    _c2Id = int.Parse(_r2.Packets.First(p => p.Text.StartsWith("id:", StringComparison.Ordinal)).Text[3..]);
                    if (_c1Id == _c2Id || _r1.Packets.Any(p => p.Peer != 1))
                        throw new InvalidOperationException("clients got the wrong ids or a packet from a non-server peer");
                    Send(_server!, _c1Id, "reliable-1");
                    Send(_server!, _c1Id, "unreliable-1", NetFlags.Unreliable);
                    Send(_server!, _c2Id, "reliable-2");
                    Send(_c1!, 1, "up-1");
                    Send(_c2!, 1, "up-2", NetFlags.Unreliable);
                    Next();
                }
                break;
            case 2:
                bool c1Got = _r1.Packets.Any(p => p.Text == "reliable-1") && _r1.Packets.Any(p => p.Text == "unreliable-1");
                bool c2Got = _r2.Packets.Any(p => p.Text == "reliable-2");
                bool serverGot = _sr.Packets.Contains((_c1Id, "up-1")) && _sr.Packets.Contains((_c2Id, "up-2"));
                if (c1Got && c2Got && serverGot)
                {
                    if (_r1.Packets.Any(p => p.Text.EndsWith("-2", StringComparison.Ordinal)) || _r2.Packets.Any(p => p.Text.EndsWith("-1", StringComparison.Ordinal)))
                        throw new InvalidOperationException("a packet reached the wrong client");
                    Ok("packets");
                    if (_server!.GetAddress(_c1Id) == "127.0.0.1")
                        Ok("address");
                    else
                        throw new InvalidOperationException($"server sees client 1 at '{_server.GetAddress(_c1Id)}'");
                    _server.DisconnectPeer(_c2Id);
                    Next();
                }
                break;
            case 3:
                if (_r2.ServerGone && _sr.Disconnected.Contains(_c2Id))
                {
                    Ok("kick");
                    _c1!.Close();
                    Next();
                }
                break;
            case 4:
                if (_sr.Disconnected.Contains(_c1Id))
                {
                    Ok("client-close");
                    // Nobody serves signaling on this port: the join must fail instead of hanging.
                    _bad = Create(f => f.CreateClient($"webrtc://127.0.0.1:{Port + 9}"), _rb);
                    Next();
                }
                break;
            case 5:
                if (_rb.Failed)
                {
                    Ok("connect-failed");
                    // A new client can still join after the others left.
                    _c2 = Create(f => f.CreateClient($"webrtc://127.0.0.1:{Port}"), _r2 = new Recorder());
                    Next();
                }
                break;
            case 6:
                if (_r2.ToServer && _sr.Connected.Count == 3)
                {
                    Ok("rejoin");
                    Shutdown();
                    Print("NET_DONE webrtc");
                    GetTree().Quit(0);
                    _stage = 99;
                }
                break;
        }
    }

    private void Shutdown()
    {
        foreach (var transport in _transports)
            transport.Close();
        _transports.Clear();
    }
}
