#nullable enable

using System;
using System.Globalization;
using Godot;

namespace Iron.Networking;

/// <summary>
/// Creates transports on Godot <see cref="MultiplayerPeer"/>s: <see cref="ENetMultiplayerPeer"/> for
/// <c>host:port</c> targets, <see cref="WebSocketMultiplayerPeer"/> for <c>ws://</c>/<c>wss://</c> URLs and
/// <see cref="WebRtcMultiplayerPeer"/> (configured by <see cref="WebRtcSettings"/>) for <c>webrtc://</c> URLs.
/// </summary>
public sealed class GodotTransportFactory : INetTransportFactory
{
    /// <summary>
    /// The multiplayer API transports install their peer on. <c>null</c> (default) uses the scene tree's. Set it to a
    /// separate <see cref="SceneMultiplayer"/> to run several transports in one process (tests); the transport then
    /// polls it itself.
    /// </summary>
    public SceneMultiplayer? Multiplayer { get; set; }

    /// <inheritdoc />
    public INetTransport CreateServer(NetworkTransportKind kind, int port, int maxClients, TransportSecurity? security = null)
    {
        if (kind == NetworkTransportKind.WebRTC)
        {
            var session = GodotWebRtcSession.Listen(port, maxClients);
            return new GodotNetTransport(session.Peer, isServer: true, Multiplayer, session);
        }
        MultiplayerPeer peer;
        Error error;
        if (kind == NetworkTransportKind.WebSocket)
        {
            var webSocket = new WebSocketMultiplayerPeer();
            error = webSocket.CreateServer(port, "*", security == null ? null : ServerOptions(security));
            peer = webSocket;
        }
        else
        {
            var enet = new ENetMultiplayerPeer();
            error = enet.CreateServer(port, Math.Max(1, maxClients));
            if (error == Error.Ok && Networking.Compression)
                enet.Host.Compress(ENetConnection.CompressionMode.Zstd);
            if (error == Error.Ok && security != null)
                error = enet.Host.DtlsServerSetup(ServerOptions(security));
            peer = enet;
        }
        if (error != Error.Ok)
            throw new InvalidOperationException($"Could not listen on port {port}: {error}");
        return new GodotNetTransport(peer, isServer: true, Multiplayer);
    }

    /// <inheritdoc />
    public INetTransport CreateClient(string target, TransportSecurity? security = null)
    {
        if (WebRtcSignal.IsWebRtcTarget(target))
        {
            var session = GodotWebRtcSession.Connect(target);
            return new GodotNetTransport(session.Peer, isServer: false, Multiplayer, session);
        }
        MultiplayerPeer peer;
        Error error;
        if (target.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
        {
            var webSocket = new WebSocketMultiplayerPeer();
            error = webSocket.CreateClient(target, target.StartsWith("wss://", StringComparison.OrdinalIgnoreCase) ? ClientOptions(security) : null);
            peer = webSocket;
        }
        else
        {
            var (address, port) = ParseTarget(target);
            var enet = new ENetMultiplayerPeer();
            error = enet.CreateClient(address, port);
            if (error == Error.Ok && Networking.Compression)
                enet.Host.Compress(ENetConnection.CompressionMode.Zstd);
            if (error == Error.Ok && target.StartsWith(DtlsScheme, StringComparison.OrdinalIgnoreCase))
                error = enet.Host.DtlsClientSetup(security?.TrustedCertificatePath != null ? security.TrustedCertificateName : address, ClientOptions(security));
            peer = enet;
        }
        if (error != Error.Ok)
            throw new InvalidOperationException($"Could not connect to {target}: {error}");
        return new GodotNetTransport(peer, isServer: false, Multiplayer);
    }

    private const string DtlsScheme = "dtls://";

    /// <summary>
    /// The server's key and certificate; a self-signed pair is written first if the files are missing, or if the
    /// certificate is a self-signed one of ours that has expired. An expired certificate of the user's is refused.
    /// </summary>
    private static TlsOptions ServerOptions(TransportSecurity security)
    {
        bool exists = FileAccess.FileExists(security.CertificatePath) && FileAccess.FileExists(security.KeyPath);
        if (exists && CertificateValidity.Problem(FileAccess.GetFileAsString(security.CertificatePath), DateTimeOffset.UtcNow, out bool ours) is { } problem)
        {
            if (!ours)
                throw new InvalidOperationException($"The certificate {security.CertificatePath} {problem}, so clients could not connect. Renew it, or set TransportSecurity.CertificatePath to another one.");
            GD.PushWarning($"The generated certificate {security.CertificatePath} {problem}: making a new one. Clients that pin the old one need the new one.");
            exists = false;
        }
        if (!exists)
        {
            var crypto = new Crypto();
            var generated = crypto.GenerateRsa(2048);
            var certificate = crypto.GenerateSelfSignedCertificate(generated, $"CN={TransportSecurity.SelfSignedName},O=Iron Engine");
            if (generated.Save(security.KeyPath) != Error.Ok || certificate.Save(security.CertificatePath) != Error.Ok)
                throw new InvalidOperationException($"Could not write the certificate to {security.CertificatePath} and {security.KeyPath}");
            // The private key is for this user only (a no-op where the platform has no Unix permissions).
            FileAccess.SetUnixPermissions(security.KeyPath, FileAccess.UnixPermissionFlags.ReadOwner | FileAccess.UnixPermissionFlags.WriteOwner);
        }
        var key = new CryptoKey();
        var chain = new X509Certificate();
        if (key.Load(security.KeyPath) != Error.Ok || chain.Load(security.CertificatePath) != Error.Ok)
            throw new InvalidOperationException($"Could not read the certificate {security.CertificatePath} and key {security.KeyPath}");
        return TlsOptions.Server(key, chain);
    }

    /// <summary>The pinned certificate, or any certificate if allowed, or the system's trust store.</summary>
    private static TlsOptions ClientOptions(TransportSecurity? security)
    {
        if (security?.TrustedCertificatePath is { } path)
        {
            var trusted = new X509Certificate();
            if (trusted.Load(path) != Error.Ok)
                throw new InvalidOperationException($"Could not read the trusted certificate {path}");
            return TlsOptions.Client(trusted, security.TrustedCertificateName);
        }
        return security?.AllowUnverified == true ? TlsOptions.ClientUnsafe() : TlsOptions.Client();
    }

    /// <summary>Split <c>host:port</c> or <c>[ipv6]:port</c> (with an optional <c>dtls://</c>). A missing port means <see cref="LobbyConfig.DefaultPort"/>.</summary>
    public static (string Address, int Port) ParseTarget(string target)
    {
        target = target.Trim();
        if (target.StartsWith(DtlsScheme, StringComparison.OrdinalIgnoreCase))
            target = target[DtlsScheme.Length..];
        if (target.StartsWith('['))
        {
            int close = target.IndexOf(']', StringComparison.Ordinal);
            string host = target[1..close];
            int port = close + 2 < target.Length ? int.Parse(target[(close + 2)..], CultureInfo.InvariantCulture) : LobbyConfig.DefaultPort;
            return (host, port);
        }
        int colon = target.LastIndexOf(':');
        if (colon > 0 && target.IndexOf(':', StringComparison.Ordinal) == colon)
            return (target[..colon], int.Parse(target[(colon + 1)..], CultureInfo.InvariantCulture));
        return (target, LobbyConfig.DefaultPort);
    }
}

/// <summary>
/// A transport over Godot's high-level multiplayer: the peer is installed as the scene tree's
/// <see cref="MultiplayerApi.MultiplayerPeer"/> (so the game's own Godot RPCs and synchronizers work on the same
/// connection) and Iron networking messages travel as <see cref="SceneMultiplayer.SendBytes(byte[], int, MultiplayerPeer.TransferModeEnum, int)"/> packets.
/// </summary>
// The SceneMultiplayer belongs to the scene tree; the transport only borrows it.
#pragma warning disable CA1001
public sealed class GodotNetTransport : INetTransport
#pragma warning restore CA1001
{
    private readonly MultiplayerPeer _peer;
    private readonly SceneMultiplayer _multiplayer;
    private readonly SceneTree? _tree;
    private readonly bool _ownMultiplayer;
    private readonly GodotWebRtcSession? _webRtc;
    private readonly System.Collections.Generic.HashSet<int> _connected = new();
    private bool _closed;

    /// <summary>Wrap <paramref name="peer"/> and install it on the scene tree's multiplayer API.</summary>
    public GodotNetTransport(MultiplayerPeer peer, bool isServer) : this(peer, isServer, null, null)
    {
    }

    /// <summary>
    /// Wrap <paramref name="peer"/> and install it on <paramref name="multiplayer"/>, or on the scene tree's
    /// multiplayer API when it is <c>null</c>. A transport given its own multiplayer API polls it in <see cref="Poll"/>.
    /// </summary>
    public GodotNetTransport(MultiplayerPeer peer, bool isServer, SceneMultiplayer? multiplayer) : this(peer, isServer, multiplayer, null)
    {
    }

    internal GodotNetTransport(MultiplayerPeer peer, bool isServer, SceneMultiplayer? multiplayer, GodotWebRtcSession? webRtc)
    {
        _peer = peer;
        IsServer = isServer;
        _webRtc = webRtc;
        if (multiplayer != null)
        {
            _multiplayer = multiplayer;
            _ownMultiplayer = true;
            // SceneMultiplayer refuses to process packets until it has a root.
            if (multiplayer.RootPath.IsEmpty)
                multiplayer.RootPath = "/root";
        }
        else
        {
            _tree = Engine.GetMainLoop() as SceneTree ?? throw new InvalidOperationException("Iron networking needs a SceneTree main loop");
            if (_tree.GetMultiplayer() is SceneMultiplayer scene)
            {
                _multiplayer = scene;
            }
            else
            {
                _multiplayer = new SceneMultiplayer();
                _tree.SetMultiplayer(_multiplayer);
            }
        }
        // Clients only ever talk to the host; the host relays.
        _multiplayer.ServerRelay = false;
        _multiplayer.PeerPacket += OnPeerPacket;
        _multiplayer.PeerConnected += OnPeerConnected;
        _multiplayer.PeerDisconnected += OnPeerDisconnected;
        _multiplayer.ConnectedToServer += OnConnectedToServer;
        _multiplayer.ConnectionFailed += OnConnectionFailed;
        _multiplayer.ServerDisconnected += OnServerDisconnected;
        _multiplayer.MultiplayerPeer = peer;
    }

    /// <inheritdoc />
    public bool IsServer { get; }

    /// <inheritdoc />
    public INetTransportListener? Listener { get; set; }

    /// <summary>The underlying Godot peer.</summary>
    public MultiplayerPeer Peer => _peer;

    private void OnPeerPacket(long id, byte[] packet)
    {
        if (!_closed && (IsServer || id == 1))
            Listener?.OnPacket((int)id, packet);
    }

    private void OnPeerConnected(long id)
    {
        _connected.Add((int)id);
        if (!_closed && IsServer)
            Listener?.OnPeerConnected((int)id);
    }

    private void OnPeerDisconnected(long id)
    {
        _connected.Remove((int)id);
        if (!_closed && IsServer)
            Listener?.OnPeerDisconnected((int)id);
    }

    private void OnConnectedToServer()
    {
        _connected.Add(1);
        if (!_closed)
            Listener?.OnConnectedToServer();
    }

    private void OnConnectionFailed()
    {
        if (!_closed)
            Listener?.OnConnectionFailed();
    }

    private void OnServerDisconnected()
    {
        _connected.Remove(1);
        if (!_closed)
            Listener?.OnServerDisconnected();
    }

    /// <inheritdoc />
    public void Send(int peerId, ReadOnlySpan<byte> data, NetFlags flags)
    {
        // A peer that is still connecting, or has just lost its connection (it stays installed until the next
        // poll reports it), would only log errors; drop sends until it is connected.
        if (_closed || _multiplayer.MultiplayerPeer != _peer || _peer.GetConnectionStatus() != MultiplayerPeer.ConnectionStatus.Connected)
            return;
        // The peer-wide status says nothing about one remote peer. ENet hands out its disconnect events one per
        // poll step, but handles a peer's disconnect command (which frees its channels) when the datagram arrives, so
        // when two peers leave in the same poll the second is already a zombie while the listener is still handling
        // the first one's departure and the peer is still listed. Sending to it would log "Unable to send packet on
        // channel 0, max channels: 0".
        if (_peer is ENetMultiplayerPeer enet && !IsEnetPeerSendable(enet, peerId))
        {
            System.Diagnostics.Debug.WriteLine($"Iron.Networking: dropped a send to peer {peerId}: its ENet connection is closing.");
            return;
        }
        var mode = (flags & NetFlags.Reliable) == 0 && (flags & NetFlags.Unreliable) != 0
            ? MultiplayerPeer.TransferModeEnum.Unreliable
            : MultiplayerPeer.TransferModeEnum.Reliable;
        _multiplayer.SendBytes(data.ToArray(), peerId, mode, 0);
    }

    private bool IsEnetPeerSendable(ENetMultiplayerPeer enet, int peerId)
    {
        // Unicast only. NetworkSystem always sends to one peer at a time (Broadcast loops over its connections). Target 0
        // goes through enet_host_broadcast, which skips peers that are gone; a negative target ("all but one") would
        // still reach a closing peer, so it is passed through unchanged and is not used by Iron.Networking.
        if (peerId <= 0)
            return true;
        // Once the peer-disconnected signal fired the peer is gone from ENet's table (and from _connected).
        if (!_connected.Contains(peerId))
            return false;
        return enet.GetPeer(peerId) is { } packetPeer && packetPeer.GetState() == ENetPacketPeer.PeerState.Connected;
    }

    /// <inheritdoc />
    public void Poll()
    {
        if (_closed)
            return;
        // Signaling first, so descriptions and candidates reach the peer connections before they are polled.
        _webRtc?.Poll();
        // SceneMultiplayer polls the peer every process frame unless the game turned that off.
        if (_ownMultiplayer || _tree is { MultiplayerPoll: false })
            _multiplayer.Poll();
    }

    /// <inheritdoc />
    public void DisconnectPeer(int peerId)
    {
        if (!_closed && IsServer)
        {
            if (_webRtc != null)
                _webRtc.DisconnectPeer(peerId);
            else if (_peer is ENetMultiplayerPeer enet && _connected.Contains(peerId) && enet.GetPeer(peerId) is { } packetPeer)
                // disconnect_peer() drops queued packets; "later" delivers the kick or rejection reason first.
                packetPeer.PeerDisconnectLater();
            else
                _peer.DisconnectPeer(peerId);
        }
    }

    /// <inheritdoc />
    public void Close()
    {
        if (_closed)
            return;
        _closed = true;
        _multiplayer.PeerPacket -= OnPeerPacket;
        _multiplayer.PeerConnected -= OnPeerConnected;
        _multiplayer.PeerDisconnected -= OnPeerDisconnected;
        _multiplayer.ConnectedToServer -= OnConnectedToServer;
        _multiplayer.ConnectionFailed -= OnConnectionFailed;
        _multiplayer.ServerDisconnected -= OnServerDisconnected;
        if (_peer.GetConnectionStatus() != MultiplayerPeer.ConnectionStatus.Disconnected)
        {
            // Flush queued reliable packets (kick reasons, handoffs) before closing.
            _peer.Poll();
            _peer.Close();
        }
        _webRtc?.Close();
        if (_multiplayer.MultiplayerPeer == _peer)
            _multiplayer.MultiplayerPeer = null;
    }

    private bool IsKnownPeer(int peerId) =>
        !_closed && _peer.GetConnectionStatus() == MultiplayerPeer.ConnectionStatus.Connected && _connected.Contains(peerId);

    /// <inheritdoc />
    public string GetAddress(int peerId)
    {
        if (!IsKnownPeer(peerId))
            return "";
        switch (_peer)
        {
            case ENetMultiplayerPeer enet when IsServer:
                return enet.GetPeer(peerId)?.GetRemoteAddress() ?? "";
            case WebSocketMultiplayerPeer webSocket when IsServer:
                return webSocket.GetPeerAddress(peerId);
            case WebRtcMultiplayerPeer when IsServer && _webRtc != null:
                return _webRtc.GetAddress(peerId);
            default:
                return "";
        }
    }

    /// <inheritdoc />
    public float GetLatency(int peerId)
    {
        if (IsKnownPeer(peerId) && _peer is ENetMultiplayerPeer enet)
        {
            var packetPeer = enet.GetPeer(peerId);
            if (packetPeer != null)
                return (float)packetPeer.GetStatistic(ENetPacketPeer.PeerStatistic.RoundTripTime) / 1000f;
        }
        // Only ENet measures a round-trip time.
        return -1f;
    }

    /// <inheritdoc />
    public float GetJitter(int peerId) =>
        IsKnownPeer(peerId) && _peer is ENetMultiplayerPeer enet && enet.GetPeer(peerId) is { } packetPeer
            ? (float)packetPeer.GetStatistic(ENetPacketPeer.PeerStatistic.RoundTripTimeVariance) / 1000f
            : 0f;

    /// <inheritdoc />
    public float GetPacketLoss(int peerId) =>
        IsKnownPeer(peerId) && _peer is ENetMultiplayerPeer enet && enet.GetPeer(peerId) is { } packetPeer
            ? (float)packetPeer.GetStatistic(ENetPacketPeer.PeerStatistic.PacketLoss) / (float)ENetPacketPeer.PacketLossScale
            : 0f;
}
