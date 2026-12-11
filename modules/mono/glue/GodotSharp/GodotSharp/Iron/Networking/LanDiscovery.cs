#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;

namespace Iron.Networking;

/// <summary>
/// Finds lobbies on the local network: hosts of public lobbies answer UDP broadcast queries on
/// <see cref="Port"/>. Stands in for s&amp;box's lobby list in <see cref="Networking.QueryLobbies(float)"/>.
/// </summary>
/// <remarks>
/// The responder listens on IPv4 only and answers only queries from loopback, private (10/8, 172.16/12,
/// 192.168/16) and link-local addresses, at most once per source every 250 ms, with a reply of at most 1200 bytes,
/// so it cannot be used to reflect traffic at internet hosts or to read lobby details from outside the LAN.
/// </remarks>
public static class LanDiscovery
{
    private const string QueryMessage = "IRON_LOBBY_QUERY_1";
    private const string ReplyMessage = "IRON_LOBBY_1";

    private static PacketPeerUdp? _responder;
    private static LobbyConfig? _advertised;

    /// <summary>UDP port used for discovery. Change it before hosting or querying.</summary>
    public static int Port { get; set; } = LobbyConfig.DefaultPort + 1;

    internal static void Advertise(LobbyConfig? config)
    {
        _responder?.Close();
        _responder = null;
        _advertised = null;
        if (config == null || config.Privacy != LobbyPrivacy.Public || config.Hidden)
            return;
        var responder = new PacketPeerUdp();
        if (responder.Bind(Port, "0.0.0.0") != Error.Ok)
        {
            // Another lobby on this machine already answers; this one is still reachable directly.
            GD.Print($"[Iron.Networking] LAN discovery port {Port} is busy; this lobby will not be listed");
            return;
        }
        _responder = responder;
        _advertised = config;
    }

    internal static void Poll()
    {
        var responder = _responder;
        var config = _advertised;
        if (responder == null || config == null)
            return;
        if (!Networking.IsActive || !Networking.IsHost)
        {
            Advertise(null);
            return;
        }
        ulong now = Time.GetTicksMsec();
        if (_lastReply.Count > 256)
            foreach (var key in _lastReply.Where(p => now - p.Value > 1000).Select(p => p.Key).ToList())
                _lastReply.Remove(key);
        while (responder.GetAvailablePacketCount() > 0)
        {
            var packet = responder.GetPacket();
            string source = responder.GetPacketIP();
            if (!IsLocalAddress(source) || System.Text.Encoding.UTF8.GetString(packet) != QueryMessage)
                continue;
            if (_lastReply.TryGetValue(source, out var last) && now - last < 250)
                continue;
            _lastReply[source] = now;
            responder.SetDestAddress(source, responder.GetPacketPort());
            responder.PutPacket(Reply(config));
        }
    }

    private static readonly Dictionary<string, ulong> _lastReply = new();
    private const int MaxReplyBytes = 1200;

    private static byte[] Reply(LobbyConfig config)
    {
        {
            var w = new NetWriter();
            w.WriteString(ReplyMessage);
            w.WriteString(Networking.ServerName);
            w.WriteVarInt(config.Port);
            w.WriteVarInt(Networking.Connections.Count);
            w.WriteVarInt(config.MaxPlayers);
            w.WriteString(Networking.MapName);
            // The host's join rules: a successor that took over a lost host may only know the password's verifier.
            w.WriteBool(NetworkSystem.Current?.Access.HasPassword ?? !string.IsNullOrEmpty(config.Password));
            // Lobby data that would make the reply larger than MaxReplyBytes is left out.
            var data = new NetWriter();
            uint kept = 0;
            int budget = MaxReplyBytes - w.Span.Length - 8;
            foreach (var (key, value) in config.Data)
            {
                var entry = new NetWriter();
                entry.WriteString(key);
                entry.WriteString(value);
                if (data.Span.Length + entry.Span.Length > budget)
                    continue;
                data.WriteRaw(entry.Span);
                kept++;
            }
            w.WriteVarUInt(kept);
            w.WriteRaw(data.Span);
            // Appended after the original fields so older readers still parse the reply.
            w.WriteByte((byte)config.Transport);
            w.WriteBool(config.Encrypted);
            w.WriteString(config.Game);
            return w.ToArray();
        }
    }

    /// <summary>Loopback, RFC 1918 private, IPv4 link-local, IPv6 unique-local or link-local.</summary>
    internal static bool IsLocalAddress(string address)
    {
        if (!System.Net.IPAddress.TryParse(address, out var ip))
            return false;
        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();
        if (System.Net.IPAddress.IsLoopback(ip))
            return true;
        var b = ip.GetAddressBytes();
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            return b[0] == 10 || (b[0] == 172 && (b[1] & 0xF0) == 16) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
        return (b[0] & 0xFE) == 0xFC || (b[0] == 0xFE && (b[1] & 0xC0) == 0x80);
    }

    internal static async Task<IReadOnlyList<LobbyInformation>> Query(float timeoutSeconds)
    {
        var found = new Dictionary<string, LobbyInformation>();
        if (Engine.GetMainLoop() is not SceneTree tree)
            return Array.Empty<LobbyInformation>();
        var socket = new PacketPeerUdp();
        socket.SetBroadcastEnabled(true);
        if (socket.Bind(0) != Error.Ok)
            return Array.Empty<LobbyInformation>();
        try
        {
            var query = System.Text.Encoding.UTF8.GetBytes(QueryMessage);
            foreach (var address in new[] { "255.255.255.255", "127.0.0.1" })
            {
                socket.SetDestAddress(address, Port);
                socket.PutPacket(query);
            }
            ulong deadline = Time.GetTicksMsec() + (ulong)(Math.Max(0.05f, timeoutSeconds) * 1000);
            while (Time.GetTicksMsec() < deadline)
            {
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                while (socket.GetAvailablePacketCount() > 0)
                {
                    var packet = socket.GetPacket();
                    string address = socket.GetPacketIP();
                    try
                    {
                        var r = new NetReader(packet);
                        if (r.ReadString() != ReplyMessage)
                            continue;
                        string name = r.ReadString() ?? "";
                        int port = r.ReadVarInt();
                        int members = r.ReadVarInt();
                        int max = r.ReadVarInt();
                        string map = r.ReadString() ?? "";
                        bool password = r.ReadBool();
                        var data = new Dictionary<string, string>();
                        uint count = r.ReadVarUInt();
                        for (uint i = 0; i < count; i++)
                            data[r.ReadString() ?? ""] = r.ReadString() ?? "";
                        var transport = r.Remaining > 0 ? (NetworkTransportKind)r.ReadByte() : NetworkTransportKind.ENet;
                        bool encrypted = r.Remaining > 0 && r.ReadBool();
                        string game = r.Remaining > 0 ? r.ReadString() ?? "" : "";
                        found[$"{address}:{port}"] = new LobbyInformation(name, address, port, members, max, map, password, data) { Transport = transport, Encrypted = encrypted, Game = game };
                    }
                    catch (Exception e) when (e is NetReadException or OverflowException or ArgumentException)
                    {
                    }
                }
            }
        }
        finally
        {
            socket.Close();
        }
        return found.Values.ToList();
    }
}
