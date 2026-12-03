#nullable enable

using System;
using System.Collections.Generic;
using System.Text;
using Godot;

namespace Iron.Networking;

/// <summary>A STUN or TURN server WebRTC connections use to find a route between peers.</summary>
/// <param name="Urls">Server URLs, e.g. <c>stun:stun.example.org:3478</c> or <c>turn:turn.example.org:3478</c>.</param>
/// <param name="Username">TURN user name, or empty.</param>
/// <param name="Credential">TURN password, or empty.</param>
public sealed record WebRtcIceServer(IReadOnlyList<string> Urls, string Username = "", string Credential = "");

/// <summary>
/// Settings of the WebRTC transport (<see cref="NetworkTransportKind.WebRTC"/>, <c>webrtc://</c> targets). Change them
/// before creating or joining a lobby.
/// </summary>
/// <remarks>
/// WebRTC needs an implementation of <see cref="WebRtcPeerConnection"/>: web exports have one built in; desktop
/// platforms need the webrtc-native GDExtension (https://github.com/godotengine/webrtc-native, MIT) installed in the
/// project. <see cref="UseLoopback"/> switches to <see cref="WebRtcPeerConnectionLoopback"/>, which only connects
/// transports inside one process (tests).
/// </remarks>
public static class WebRtcSettings
{
    /// <summary>
    /// STUN/TURN servers for NAT traversal. Empty (default) means host candidates only, which works on a LAN and on
    /// one machine.
    /// </summary>
    public static List<WebRtcIceServer> IceServers { get; } = new();

    /// <summary>Creates the peer connection for each WebRTC peer. Default: <c>new WebRtcPeerConnection()</c>.</summary>
    public static Func<WebRtcPeerConnection> CreatePeerConnection { get; set; } = () => new WebRtcPeerConnection();

    /// <summary>
    /// Creates the signaling channels. Default: <see cref="WebSocketSignalingFactory"/>, a WebSocket the host serves on
    /// the lobby port.
    /// </summary>
    public static INetSignalingFactory Signaling { get; set; } = new WebSocketSignalingFactory();

    /// <summary>Seconds a joining peer may take to connect before it is dropped (and a client's join fails).</summary>
    public static double ConnectTimeout { get; set; } = 20.0;

    /// <summary>Use in-process loopback connections (<see cref="WebRtcPeerConnectionLoopback"/>) instead of real WebRTC.</summary>
    public static void UseLoopback() => CreatePeerConnection = () => new WebRtcPeerConnectionLoopback();

    /// <summary>
    /// Whether <see cref="CreatePeerConnection"/> produces a working connection. <c>false</c> on desktop platforms
    /// without the webrtc-native extension.
    /// </summary>
    public static bool IsAvailable => IsUsable(CreatePeerConnection());

    internal static bool IsUsable(WebRtcPeerConnection connection) =>
        // Without a default extension, WebRtcPeerConnection.new() is the bare extension base class that implements nothing.
        connection.GetClass() != "WebRTCPeerConnectionExtension" || connection.GetScript().VariantType != Variant.Type.Nil;

    internal static Godot.Collections.Dictionary BuildConfiguration()
    {
        var servers = new Godot.Collections.Array();
        foreach (var server in IceServers)
        {
            var urls = new Godot.Collections.Array();
            foreach (var url in server.Urls)
                urls.Add(url);
            var entry = new Godot.Collections.Dictionary { ["urls"] = urls };
            if (!string.IsNullOrEmpty(server.Username))
                entry["username"] = server.Username;
            if (!string.IsNullOrEmpty(server.Credential))
                entry["credential"] = server.Credential;
            servers.Add(entry);
        }
        return new Godot.Collections.Dictionary { ["iceServers"] = servers };
    }
}

/// <summary>
/// The default WebRTC signaling: the host serves a WebSocket (<see cref="WebSocketMultiplayerPeer"/>) on the lobby
/// port and clients connect to it with the <c>ws://</c>/<c>wss://</c> URL derived from their <c>webrtc://</c> target.
/// </summary>
public sealed class WebSocketSignalingFactory : INetSignalingFactory
{
    /// <inheritdoc />
    public INetSignaling Listen(int port, int maxClients)
    {
        var peer = new WebSocketMultiplayerPeer();
        var error = peer.CreateServer(port);
        if (error != Error.Ok)
            throw new InvalidOperationException($"Could not listen for WebRTC signaling on port {port}: {error}");
        return new WebSocketSignaling(peer, isServer: true);
    }

    /// <inheritdoc />
    public INetSignaling Connect(string target)
    {
        string url = WebRtcSignal.SignalingUrl(target);
        var peer = new WebSocketMultiplayerPeer();
        var error = peer.CreateClient(url);
        if (error != Error.Ok)
            throw new InvalidOperationException($"Could not open WebRTC signaling to {url}: {error}");
        return new WebSocketSignaling(peer, isServer: false);
    }
}

internal sealed class WebSocketSignaling : INetSignaling
{
    private readonly WebSocketMultiplayerPeer _peer;
    private readonly bool _isServer;
    private readonly Queue<(bool Joined, int Id)> _membership = new();
    private readonly HashSet<int> _peers = new();
    private MultiplayerPeer.ConnectionStatus _lastStatus;
    private bool _closed;

    public WebSocketSignaling(WebSocketMultiplayerPeer peer, bool isServer)
    {
        _peer = peer;
        _isServer = isServer;
        _lastStatus = peer.GetConnectionStatus();
        if (isServer)
        {
            _peer.PeerConnected += id =>
            {
                _peers.Add((int)id);
                _membership.Enqueue((true, (int)id));
            };
            _peer.PeerDisconnected += id =>
            {
                _peers.Remove((int)id);
                _membership.Enqueue((false, (int)id));
            };
        }
    }

    public INetSignalingListener? Listener { get; set; }

    public void Send(int peerId, string message)
    {
        if (_closed || _peer.GetConnectionStatus() != MultiplayerPeer.ConnectionStatus.Connected)
            return;
        _peer.TransferMode = MultiplayerPeer.TransferModeEnum.Reliable;
        _peer.SetTargetPeer(_isServer ? peerId : 1);
        _peer.PutPacket(Encoding.UTF8.GetBytes(message));
    }

    public void DisconnectPeer(int peerId)
    {
        if (!_closed && _isServer && _peers.Contains(peerId))
            _peer.DisconnectPeer(peerId);
    }

    public void Poll()
    {
        if (_closed)
            return;
        _peer.Poll();
        while (_membership.Count > 0 && !_closed)
        {
            var (joined, id) = _membership.Dequeue();
            if (joined)
                Listener?.OnSignalingPeerJoined(id);
            else
                Listener?.OnSignalingPeerLeft(id);
        }
        if (!_isServer)
        {
            var status = _peer.GetConnectionStatus();
            if (status != _lastStatus)
            {
                _lastStatus = status;
                if (status == MultiplayerPeer.ConnectionStatus.Connected)
                    Listener?.OnSignalingConnected();
                else if (status == MultiplayerPeer.ConnectionStatus.Disconnected)
                    Listener?.OnSignalingFailed();
            }
        }
        while (!_closed && _peer.GetAvailablePacketCount() > 0)
        {
            int from = _peer.GetPacketPeer();
            var packet = _peer.GetPacket();
            Listener?.OnSignalingMessage(_isServer ? from : 1, Encoding.UTF8.GetString(packet));
        }
    }

    public void Close()
    {
        if (_closed)
            return;
        _closed = true;
        _peer.Close();
    }

    public string GetAddress(int peerId) =>
        !_closed && _isServer && _peers.Contains(peerId) ? _peer.GetPeerAddress(peerId) : "";
}

/// <summary>
/// One end of a WebRTC lobby: the <see cref="WebRtcMultiplayerPeer"/> the transport runs on, its peer connections,
/// and the signaling that sets them up. The host offers; each client joins with a self-chosen peer id.
/// </summary>
internal sealed class GodotWebRtcSession : INetSignalingListener
{
    private sealed class PeerLink
    {
        public required WebRtcPeerConnection Connection;
        public int SignalingId;
        public string Address = "";
        public ulong StartedMs;
        public ulong CloseAtMs;
        public bool Connected;
    }

    private readonly INetSignaling _signaling;
    private readonly bool _isServer;
    private readonly Dictionary<int, PeerLink> _links = new(); // by WebRTC peer id
    private readonly Dictionary<int, int> _bySignaling = new(); // signaling id -> WebRTC peer id
    private readonly int _localId;
    private bool _signalingOpen;
    private bool _closed;

    public WebRtcMultiplayerPeer Peer { get; }

    private GodotWebRtcSession(WebRtcMultiplayerPeer peer, INetSignaling signaling, bool isServer, int localId)
    {
        Peer = peer;
        _signaling = signaling;
        _isServer = isServer;
        _localId = localId;
        _signaling.Listener = this;
    }

    private static WebRtcPeerConnection NewConnection()
    {
        var connection = WebRtcSettings.CreatePeerConnection();
        if (!WebRtcSettings.IsUsable(connection))
            throw new InvalidOperationException("WebRTC is not available: install the webrtc-native extension (https://github.com/godotengine/webrtc-native) in the project, or set WebRtcSettings.CreatePeerConnection");
        var error = connection.Initialize(WebRtcSettings.BuildConfiguration());
        if (error != Error.Ok)
            throw new InvalidOperationException($"Could not initialize a WebRTC peer connection: {error}");
        return connection;
    }

    public static GodotWebRtcSession Listen(int port, int maxClients)
    {
        // Fail before opening any socket when WebRTC is missing.
        NewConnection().Close();
        var peer = new WebRtcMultiplayerPeer();
        var error = peer.CreateServer();
        if (error != Error.Ok)
            throw new InvalidOperationException($"Could not create the WebRTC server: {error}");
        var signaling = WebRtcSettings.Signaling.Listen(port, maxClients);
        return new GodotWebRtcSession(peer, signaling, isServer: true, localId: 1);
    }

    public static GodotWebRtcSession Connect(string target)
    {
        var connection = NewConnection();
        var peer = new WebRtcMultiplayerPeer();
        int id = (int)peer.GenerateUniqueId();
        var error = peer.CreateClient(id);
        if (error != Error.Ok)
            throw new InvalidOperationException($"Could not create the WebRTC client: {error}");
        var signaling = WebRtcSettings.Signaling.Connect(target);
        var session = new GodotWebRtcSession(peer, signaling, isServer: false, localId: id);
        session.AddLink(1, 1, connection);
        return session;
    }

    private void AddLink(int peerId, int signalingId, WebRtcPeerConnection connection)
    {
        // Remember the address now: clients close their signaling connection once they have joined.
        var link = new PeerLink { Connection = connection, SignalingId = signalingId, StartedMs = Time.GetTicksMsec(), Address = _isServer ? _signaling.GetAddress(signalingId) : "" };
        connection.SessionDescriptionCreated += (type, sdp) =>
        {
            if (_closed)
                return;
            connection.SetLocalDescription(type, sdp);
            _signaling.Send(link.SignalingId, WebRtcSignal.Description(type, sdp));
        };
        connection.IceCandidateCreated += (media, index, name) =>
        {
            if (!_closed)
                _signaling.Send(link.SignalingId, WebRtcSignal.Candidate(media, (int)index, name));
        };
        _links[peerId] = link;
        _bySignaling[signalingId] = peerId;
        var error = Peer.AddPeer(connection, peerId);
        if (error != Error.Ok)
            GD.PushWarning($"[Iron.Networking] Could not add WebRTC peer {peerId}: {error}");
    }

    private void RemoveLink(int peerId, bool closeSignaling)
    {
        if (!_links.Remove(peerId, out var link))
            return;
        _bySignaling.Remove(link.SignalingId);
        link.Connection.Close();
        if (Peer.HasPeer(peerId))
            Peer.RemovePeer(peerId);
        if (closeSignaling && _isServer)
            _signaling.DisconnectPeer(link.SignalingId);
    }

    public void Poll()
    {
        if (_closed)
            return;
        _signaling.Poll();
        if (_closed)
            return;
        ulong now = Time.GetTicksMsec();
        ulong timeoutMs = (ulong)Math.Max(0, WebRtcSettings.ConnectTimeout * 1000);
        if (_isServer)
        {
            List<int>? dropped = null;
            foreach (var (peerId, link) in _links)
            {
                if (!link.Connected && Peer.HasPeer(peerId) && IsConnected(peerId))
                    link.Connected = true;
                bool gone = link.Connected ? !Peer.HasPeer(peerId) : (!Peer.HasPeer(peerId) || now - link.StartedMs > timeoutMs);
                gone |= link.CloseAtMs != 0 && now >= link.CloseAtMs;
                if (gone)
                    (dropped ??= new List<int>()).Add(peerId);
            }
            if (dropped != null)
            {
                foreach (int peerId in dropped)
                    RemoveLink(peerId, closeSignaling: true);
            }
        }
        else
        {
            var status = Peer.GetConnectionStatus();
            if (status == MultiplayerPeer.ConnectionStatus.Connected && _signalingOpen)
            {
                // Joined: the signaling channel is not needed any more.
                _signalingOpen = false;
                _signaling.Close();
            }
            else if (status == MultiplayerPeer.ConnectionStatus.Connecting && _links.TryGetValue(1, out var host) && now - host.StartedMs > timeoutMs)
            {
                GD.PushWarning("[Iron.Networking] WebRTC connection to the host timed out");
                Fail();
            }
        }
    }

    private bool IsConnected(int peerId)
    {
        var info = Peer.GetPeer(peerId);
        return info.TryGetValue("connected", out var connected) && connected.AsBool();
    }

    private void Fail()
    {
        // Disconnecting the peer while it is still connecting makes SceneMultiplayer report connection_failed.
        foreach (var link in _links.Values)
            link.Connection.Close();
        _links.Clear();
        _bySignaling.Clear();
        Peer.Close();
        _signalingOpen = false;
        _signaling.Close();
    }

    /// <summary>Close a peer after a short grace period, so queued messages (a kick reason) still go out.</summary>
    public void DisconnectPeer(int peerId)
    {
        if (_links.TryGetValue(peerId, out var link) && link.CloseAtMs == 0)
            link.CloseAtMs = Time.GetTicksMsec() + 250;
    }

    public string GetAddress(int peerId) => _links.TryGetValue(peerId, out var link) ? link.Address : "";

    public void Close()
    {
        if (_closed)
            return;
        _closed = true;
        foreach (var link in _links.Values)
            link.Connection.Close();
        _links.Clear();
        _bySignaling.Clear();
        _signaling.Close();
    }

    // ---------------------------------------------------------------- INetSignalingListener

    void INetSignalingListener.OnSignalingPeerJoined(int peerId)
    {
        // The client announces its WebRTC id with a join message.
    }

    void INetSignalingListener.OnSignalingPeerLeft(int peerId)
    {
        // Clients close signaling as soon as their side of the WebRTC connection is up, which can be before this
        // side has noticed. Only a join that never got past the offer is abandoned here; a connection that is still
        // being set up gets until WebRtcSettings.ConnectTimeout.
        if (_bySignaling.TryGetValue(peerId, out int rtcId) && _links.TryGetValue(rtcId, out var link) && !link.Connected
            && link.Connection.GetConnectionState() == WebRtcPeerConnection.ConnectionState.New)
            RemoveLink(rtcId, closeSignaling: false);
    }

    void INetSignalingListener.OnSignalingConnected()
    {
        _signalingOpen = true;
        _signaling.Send(1, WebRtcSignal.Join(_localId));
    }

    void INetSignalingListener.OnSignalingFailed()
    {
        _signalingOpen = false;
        if (!_isServer && Peer.GetConnectionStatus() != MultiplayerPeer.ConnectionStatus.Connected)
        {
            GD.PushWarning("[Iron.Networking] Could not reach the WebRTC signaling server");
            Fail();
        }
    }

    void INetSignalingListener.OnSignalingMessage(int fromPeerId, string message)
    {
        var signal = WebRtcSignal.Parse(message);
        if (_isServer)
        {
            if (signal.Kind == WebRtcSignal.Kind.Join)
            {
                if (_bySignaling.ContainsKey(fromPeerId))
                    return;
                if (_links.ContainsKey(signal.PeerId) || Peer.HasPeer(signal.PeerId))
                {
                    _signaling.Send(fromPeerId, WebRtcSignal.Reject("Peer id already in use"));
                    return;
                }
                WebRtcPeerConnection connection;
                try
                {
                    connection = NewConnection();
                }
                catch (InvalidOperationException e)
                {
                    _signaling.Send(fromPeerId, WebRtcSignal.Reject(e.Message));
                    return;
                }
                AddLink(signal.PeerId, fromPeerId, connection);
                connection.CreateOffer();
                return;
            }
            if (!_bySignaling.TryGetValue(fromPeerId, out int rtcId) || !_links.TryGetValue(rtcId, out var link))
                return;
            Apply(link.Connection, signal);
        }
        else
        {
            if (signal.Kind == WebRtcSignal.Kind.Reject)
            {
                GD.PushWarning($"[Iron.Networking] The host refused the WebRTC join: {signal.Reason}");
                Fail();
                return;
            }
            if (_links.TryGetValue(1, out var host))
                Apply(host.Connection, signal);
        }
    }

    private static void Apply(WebRtcPeerConnection connection, WebRtcSignal.Message signal)
    {
        switch (signal.Kind)
        {
            case WebRtcSignal.Kind.Description:
                connection.SetRemoteDescription(signal.Type, signal.Sdp);
                break;
            case WebRtcSignal.Kind.Candidate:
                connection.AddIceCandidate(signal.Media, signal.Index, signal.Name);
                break;
        }
    }
}
