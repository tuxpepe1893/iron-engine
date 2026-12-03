using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Iron.Networking;

/// <summary>
/// Single-process test (role <c>leave-together</c>): an ENet server and three client transports, each on its own
/// <see cref="SceneMultiplayer"/>. Two clients close in the same frame, so the server's ENet host reports both
/// disconnects from one poll. Like the network system does when a player leaves, the server answers each
/// <see cref="INetTransportListener.OnPeerDisconnected"/> by sending to every other peer it still lists, including
/// the leaver whose own disconnect event it has not seen yet. That send must be dropped quietly (ENet would log
/// "Unable to send packet on channel 0, max channels: 0"; the runner fails on any ERROR line) while the client that
/// stays still receives both notices. Prints <c>NET_OK leave check</c> lines.
/// </summary>
public partial class LeaveTogetherTest : Node
{
    private sealed class Recorder : INetTransportListener
    {
        public Action<int>? OnDisconnect;
        public readonly List<int> Connected = new();
        public readonly List<int> Disconnected = new();
        public readonly List<(int Peer, string Text)> Packets = new();
        public bool ToServer;

        public void OnPeerConnected(int peerId) => Connected.Add(peerId);

        public void OnPeerDisconnected(int peerId)
        {
            Disconnected.Add(peerId);
            OnDisconnect?.Invoke(peerId);
        }

        public void OnPacket(int peerId, byte[] data) => Packets.Add((peerId, System.Text.Encoding.UTF8.GetString(data)));
        public void OnConnectedToServer() => ToServer = true;
        public void OnConnectionFailed() { }
        public void OnServerDisconnected() { }
    }

    public int Port;

    private readonly HashSet<string> _done = new();
    private readonly List<INetTransport> _transports = new();
    private readonly Recorder _sr = new(), _r1 = new(), _r2 = new(), _r3 = new();
    private INetTransport? _server, _c1, _c2, _c3;
    private int _stage;
    private double _elapsed, _stageStart;

    private static void Print(string line)
    {
        GD.Print(line);
        Console.Out.Flush();
    }

    private void Ok(string check)
    {
        if (_done.Add(check))
            Print($"NET_OK leave {check}");
    }

    private void Fail(string reason)
    {
        Print($"NET_FAIL leave {reason}");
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

    public override void _Ready()
    {
        _server = Create(f => f.CreateServer(NetworkTransportKind.ENet, Port, 4), _sr);
        _c1 = Create(f => f.CreateClient($"127.0.0.1:{Port}"), _r1);
        _c2 = Create(f => f.CreateClient($"127.0.0.1:{Port}"), _r2);
        _c3 = Create(f => f.CreateClient($"127.0.0.1:{Port}"), _r3);
        // The server's side of a player leaving: tell every other peer, as the network system's broadcast does. It
        // still lists each peer it has not received a disconnect event for.
        _sr.OnDisconnect = gone =>
        {
            foreach (int peer in _sr.Connected.Where(id => id != gone && !_sr.Disconnected.Contains(id)).ToList())
                _server!.Send(peer, System.Text.Encoding.UTF8.GetBytes("left:" + gone), NetFlags.Reliable);
        };
        Print("NET_LISTENING");
    }

    public override void _Process(double delta)
    {
        _elapsed += delta;
        foreach (var transport in _transports.ToList())
            transport.Poll();
        if (_elapsed - _stageStart > 10)
        {
            Fail($"stage {_stage} timed out (server connected {string.Join(",", _sr.Connected)}, disconnected {string.Join(",", _sr.Disconnected)}, stayer got {_r3.Packets.Count} packets)");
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

    private void Next()
    {
        _stage++;
        _stageStart = _elapsed;
    }

    private void Step()
    {
        switch (_stage)
        {
            case 0:
                if (_r1.ToServer && _r2.ToServer && _r3.ToServer && _sr.Connected.Count == 3)
                {
                    Ok("connect");
                    // Say hello from the client that stays, so the server's packet round trip is proven first.
                    _c3!.Send(1, System.Text.Encoding.UTF8.GetBytes("hello"), NetFlags.Reliable);
                    Next();
                }
                break;
            case 1:
                if (_sr.Packets.Any(p => p.Text == "hello"))
                {
                    // Close two clients in the same frame: the server's next poll sees both disconnects at once.
                    _c1!.Close();
                    _c2!.Close();
                    Next();
                }
                break;
            case 2:
                if (_sr.Disconnected.Count == 2)
                {
                    Ok("leave-together");
                    Next();
                }
                break;
            case 3:
                // The server told the client that stayed about both leavers.
                if (_r3.Packets.Count(p => p.Text.StartsWith("left:", StringComparison.Ordinal)) == 2)
                {
                    Ok("stayer-notified");
                    Shutdown();
                    Print("NET_DONE leave");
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
