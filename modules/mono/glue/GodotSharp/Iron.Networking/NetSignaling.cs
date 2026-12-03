using System.Globalization;
using System.Text;

namespace Iron.Networking;

/// <summary>
/// Receives events from an <see cref="INetSignaling"/> channel.
/// </summary>
public interface INetSignalingListener
{
    /// <summary>Host side: a client opened a signaling connection with id <paramref name="peerId"/>.</summary>
    public void OnSignalingPeerJoined(int peerId);

    /// <summary>Host side: a client's signaling connection closed.</summary>
    public void OnSignalingPeerLeft(int peerId);

    /// <summary>Client side: the signaling connection to the host is open.</summary>
    public void OnSignalingConnected();

    /// <summary>Client side: the signaling connection could not be opened or was lost.</summary>
    public void OnSignalingFailed();

    /// <summary>A message arrived. On a client <paramref name="fromPeerId"/> is always 1 (the host).</summary>
    public void OnSignalingMessage(int fromPeerId, string message);
}

/// <summary>
/// A text channel between a host and the clients that want to join it, used to exchange WebRTC session descriptions
/// and ICE candidates before the peer-to-peer connection exists. The host is peer 1; the signaling assigns the other
/// ids. The engine's default runs on a WebSocket served by the host on the lobby port; replace
/// <see cref="INetSignalingFactory"/> to use a matchmaking or relay service instead.
/// </summary>
public interface INetSignaling
{
    /// <summary>Events are delivered to this listener during <see cref="Poll"/>.</summary>
    public INetSignalingListener? Listener { get; set; }

    /// <summary>Send <paramref name="message"/> to <paramref name="peerId"/> (1 from a client).</summary>
    public void Send(int peerId, string message);

    /// <summary>Host side: close the signaling connection of a client.</summary>
    public void DisconnectPeer(int peerId);

    /// <summary>Pump the channel and deliver events.</summary>
    public void Poll();

    /// <summary>Close the channel. No events are delivered afterwards.</summary>
    public void Close();

    /// <summary>The network address of a client, if the channel knows it.</summary>
    public string GetAddress(int peerId);
}

/// <summary>
/// Creates the signaling channels WebRTC lobbies and joins use.
/// </summary>
public interface INetSignalingFactory
{
    /// <summary>Host side: accept signaling connections for a lobby on <paramref name="port"/>.</summary>
    public INetSignaling Listen(int port, int maxClients);

    /// <summary>
    /// Client side: open a signaling connection for <paramref name="target"/>, the string passed to
    /// <see cref="Networking.Connect(string)"/> (<c>webrtc://host:port</c> for the default signaling).
    /// </summary>
    public INetSignaling Connect(string target);
}

/// <summary>
/// The messages the WebRTC transport exchanges over an <see cref="INetSignaling"/> channel, as single lines of text.
/// </summary>
public static class WebRtcSignal
{
    /// <summary>Kinds of signaling message.</summary>
    public enum Kind
    {
        /// <summary>Not a valid message.</summary>
        Invalid,

        /// <summary>Client to host: join with this WebRTC peer id.</summary>
        Join,

        /// <summary>Host to client: the join was refused, with a reason.</summary>
        Reject,

        /// <summary>A session description: <see cref="Message.Type"/> is <c>offer</c> or <c>answer</c>.</summary>
        Description,

        /// <summary>An ICE candidate.</summary>
        Candidate,
    }

    /// <summary>A decoded message. Only the fields of its <see cref="Kind"/> are set.</summary>
    public readonly record struct Message(Kind Kind, int PeerId = 0, string Type = "", string Sdp = "", string Media = "", int Index = 0, string Name = "", string Reason = "");

    /// <summary>Encode a join request.</summary>
    public static string Join(int peerId) => "join\n" + peerId.ToString(CultureInfo.InvariantCulture);

    /// <summary>Encode a refusal.</summary>
    public static string Reject(string reason) => "reject\n" + reason;

    /// <summary>Encode a session description.</summary>
    public static string Description(string type, string sdp) => "sdp\n" + type + "\n" + sdp;

    /// <summary>Encode an ICE candidate.</summary>
    public static string Candidate(string media, int index, string name) =>
        new StringBuilder("ice\n").Append(media).Append('\n').Append(index.ToString(CultureInfo.InvariantCulture)).Append('\n').Append(name).ToString();

    /// <summary>Decode a message. Malformed input decodes to <see cref="Kind.Invalid"/>.</summary>
    public static Message Parse(string message)
    {
        if (string.IsNullOrEmpty(message))
            return default;
        int newline = message.IndexOf('\n', StringComparison.Ordinal);
        if (newline < 0)
            return default;
        string head = message[..newline];
        string body = message[(newline + 1)..];
        switch (head)
        {
            case "join":
                return int.TryParse(body, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) && id > 1
                    ? new Message(Kind.Join, PeerId: id)
                    : default;
            case "reject":
                return new Message(Kind.Reject, Reason: body);
            case "sdp":
            {
                int split = body.IndexOf('\n', StringComparison.Ordinal);
                if (split < 0)
                    return default;
                string type = body[..split];
                return type is "offer" or "answer" ? new Message(Kind.Description, Type: type, Sdp: body[(split + 1)..]) : default;
            }
            case "ice":
            {
                var parts = body.Split('\n', 3);
                if (parts.Length != 3 || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
                    return default;
                return new Message(Kind.Candidate, Media: parts[0], Index: index, Name: parts[2]);
            }
            default:
                return default;
        }
    }

    /// <summary>Whether <paramref name="target"/> asks for the WebRTC transport (<c>webrtc://</c> or <c>webrtcs://</c>).</summary>
    public static bool IsWebRtcTarget(string target) =>
        target.StartsWith("webrtc://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("webrtcs://", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The WebSocket URL the default signaling uses for a WebRTC target: <c>webrtc://host:port/path</c> becomes
    /// <c>ws://host:port/path</c> and <c>webrtcs://</c> becomes <c>wss://</c>. A missing port means
    /// <see cref="LobbyConfig.DefaultPort"/>.
    /// </summary>
    public static string SignalingUrl(string target)
    {
        if (!IsWebRtcTarget(target))
            throw new ArgumentException($"Not a WebRTC target: {target}", nameof(target));
        bool secure = target.StartsWith("webrtcs://", StringComparison.OrdinalIgnoreCase);
        string rest = target[(secure ? "webrtcs://".Length : "webrtc://".Length)..];
        int slash = rest.IndexOf('/', StringComparison.Ordinal);
        string authority = slash < 0 ? rest : rest[..slash];
        string path = slash < 0 ? "" : rest[slash..];
        bool hasPort = authority.StartsWith('[') ? authority.Contains("]:", StringComparison.Ordinal) : authority.Contains(':', StringComparison.Ordinal);
        if (!hasPort)
            authority += ":" + LobbyConfig.DefaultPort.ToString(CultureInfo.InvariantCulture);
        return (secure ? "wss://" : "ws://") + authority + path;
    }
}
