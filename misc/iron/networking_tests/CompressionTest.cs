using System;
using System.Collections.Generic;
using System.Text;
using Godot;
using Iron.Networking;

/// <summary>
/// Single-process test (role <c>compression</c>): two ENet connections between transports that each have their own
/// <see cref="SceneMultiplayer"/>, one made with <see cref="Networking.Compression"/> on, one with it off. Both carry the same
/// state-like packets in both directions; the test checks that everything arrives intact and that the compressed link put clearly
/// fewer bytes on the wire (ENet's own byte counters, which see the compressed size). Prints <c>NET_OK compression case</c> lines.
/// </summary>
public partial class CompressionTest : Node
{
    private sealed class Recorder : INetTransportListener
    {
        public readonly List<int> Connected = new();
        public readonly List<byte[]> Packets = new();
        public bool ToServer;

        public void OnPeerConnected(int peerId) => Connected.Add(peerId);
        public void OnPeerDisconnected(int peerId) { }
        public void OnPacket(int peerId, byte[] data) => Packets.Add(data);
        public void OnConnectedToServer() => ToServer = true;
        public void OnConnectionFailed() { }
        public void OnServerDisconnected() { }
    }

    private sealed class Link
    {
        public required string Name;
        public required INetTransport Server, Client;
        public readonly Recorder ServerEvents = new(), ClientEvents = new();
        public int Sent;
        public long Wire;
        public bool Done;
    }

    public int Port;

    private const int PacketCount = 200;
    private readonly List<Link> _links = new();
    private double _elapsed;
    private bool _finished;
    private byte[][] _payloads = Array.Empty<byte[]>();

    private static void Print(string line)
    {
        GD.Print(line);
        Console.Out.Flush();
    }

    private void Fail(string reason)
    {
        Print($"NET_FAIL compression {reason}");
        Shutdown();
        GetTree().Quit(1);
    }

    /// <summary>What a delta packet looks like: blocks of an object id, a slot number and a few small values.</summary>
    private static byte[] MakePayload(int index)
    {
        var bytes = new byte[1000];
        var random = new Random(index);
        for (int block = 0; block < bytes.Length / 20; block++)
        {
            int o = block * 20;
            bytes[o + 14] = (byte)(block >> 8);
            bytes[o + 15] = (byte)block;
            BitConverter.GetBytes(random.Next(0, 64) * 0.25f).CopyTo(bytes, o + 16);
        }
        return bytes;
    }

    private Link Add(string name, bool compression, int port)
    {
        Networking.Compression = compression;
        var server = new GodotTransportFactory { Multiplayer = new SceneMultiplayer() }.CreateServer(NetworkTransportKind.ENet, port, 2);
        var client = new GodotTransportFactory { Multiplayer = new SceneMultiplayer() }.CreateClient("127.0.0.1:" + port);
        var link = new Link { Name = name, Server = server, Client = client };
        server.Listener = link.ServerEvents;
        client.Listener = link.ClientEvents;
        _links.Add(link);
        return link;
    }

    public override void _Ready()
    {
        _payloads = new byte[PacketCount][];
        for (int i = 0; i < PacketCount; i++)
            _payloads[i] = MakePayload(i);
        Add("compressed", true, Port);
        Add("plain", false, Port + 1);
        Networking.Compression = true;
        Print("NET_LISTENING");
    }

    public override void _Process(double delta)
    {
        if (_finished || _links.Count == 0)
            return;
        _elapsed += delta;
        foreach (var link in _links)
        {
            link.Server.Poll();
            link.Client.Poll();
            if (link.Done || !link.ClientEvents.ToServer || link.ServerEvents.Connected.Count != 1)
                continue;
            // A few packets per frame in each direction.
            for (int i = 0; i < 5 && link.Sent < PacketCount; i++, link.Sent++)
            {
                link.Client.Send(1, _payloads[link.Sent], NetFlags.Reliable);
                link.Server.Send(link.ServerEvents.Connected[0], _payloads[link.Sent], NetFlags.Reliable);
            }
            if (link.ServerEvents.Packets.Count == PacketCount && link.ClientEvents.Packets.Count == PacketCount)
            {
                link.Done = true;
                for (int i = 0; i < PacketCount; i++)
                    if (!link.ServerEvents.Packets[i].AsSpan().SequenceEqual(_payloads[i]) || !link.ClientEvents.Packets[i].AsSpan().SequenceEqual(_payloads[i]))
                    {
                        Fail($"{link.Name}: packet {i} arrived changed");
                        return;
                    }
                var host = ((ENetMultiplayerPeer)((GodotNetTransport)link.Client).Peer).Host;
                link.Wire = (long)host.PopStatistic(ENetConnection.HostStatistic.SentData);
                Print($"NET_OK compression {link.Name}-intact");
            }
        }
        if (_elapsed > 20)
        {
            Fail("timed out");
            return;
        }
        if (_links.TrueForAll(l => l.Done))
        {
            _finished = true;
            long compressed = _links[0].Wire, plain = _links[1].Wire;
            double ratio = (double)compressed / plain;
            Print($"NET_INFO compression client wire bytes {compressed} compressed, {plain} plain, ratio {ratio:0.00}");
            Shutdown();
            if (!(plain > PacketCount * 1000 && ratio < 0.5))
            {
                Fail($"the compressed link should need under half the bytes of the plain one (ratio {ratio:0.00})");
                return;
            }
            Print("NET_OK compression smaller-on-the-wire");
            Print("NET_DONE compression");
            GetTree().Quit(0);
        }
    }

    private void Shutdown()
    {
        foreach (var link in _links)
        {
            link.Client.Close();
            link.Server.Close();
        }
        _links.Clear();
    }
}
