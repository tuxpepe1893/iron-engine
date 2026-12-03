// Ported in part from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Systems/Chat/VoiceChat.cs and VoiceChatSystem.cs (voice packets broadcast to a filter,
//   tagged with the voice they were spoken through, and muting)

namespace Iron.Networking;

/// <summary>
/// Voice transport for the current session. <see cref="VoiceEncoder"/> turns captured audio into packets,
/// <see cref="Send"/> sends them unreliably through the host, and <see cref="Received"/> hands them to a
/// <see cref="VoiceDecoder"/> per speaker. The Godot <c>IronVoice</c> node does all of this for a player.
/// </summary>
/// <remarks>
/// The host relays every packet: it drops voice from connections it muted, voice sent through a networked object the
/// speaker does not own, and listeners <see cref="CanHear"/> rejects. Packets are unreliable and unordered; the
/// decoder orders them and conceals losses.
/// </remarks>
public static class NetworkVoice
{
    /// <summary>Largest voice packet, in bytes. Bigger packets are not sent or relayed.</summary>
    public const int MaxPacketBytes = 4096;

    private static readonly Dictionary<Guid, double> LastHeard = new();

    /// <summary>
    /// Host-side rule for who hears whom, applied to every packet before it is relayed: return false to keep
    /// <c>listener</c> from hearing <c>speaker</c> (team chat, proximity, spectators). <c>null</c> lets everyone hear.
    /// Runs on top of the speaker's own filter, and only on the host, so clients cannot get around it.
    /// </summary>
    public static Func<Connection, Connection, bool>? CanHear { get; set; }

    /// <summary>
    /// Raised on the main thread for each voice packet heard here: the speaker, the voice id it was sent with (the
    /// networked object it was spoken through, or <see cref="Guid.Empty"/>) and the packet.
    /// </summary>
    public static event Action<Connection, Guid, byte[]>? Received;

    /// <summary>
    /// Send a packet from <see cref="VoiceEncoder.TakePacket"/> to everyone, or to the connections
    /// <paramref name="filter"/> selects. <paramref name="voiceId"/> is the id of the networked object the voice comes
    /// from (it must be owned by this connection), or <see cref="Guid.Empty"/> for voice not tied to an object.
    /// Returns false if no session is active or the packet is empty or too big.
    /// </summary>
    public static bool Send(ReadOnlySpan<byte> packet, Guid voiceId = default, Connection.Filter? filter = null) =>
        NetworkSystem.Current?.SendVoice(voiceId, packet, filter) ?? false;

    /// <summary>
    /// Mute or unmute <paramref name="connection"/>. Muted connections are not heard here; on the host their voice is
    /// not relayed to anyone.
    /// </summary>
    public static void SetMuted(Connection connection, bool muted)
    {
        ArgumentNullException.ThrowIfNull(connection);
        NetworkSystem.Current?.SetVoiceMuted(connection.Id, muted);
    }

    /// <summary>Whether <paramref name="connection"/> is muted (see <see cref="SetMuted"/>).</summary>
    public static bool IsMuted(Connection connection) => connection != null && (NetworkSystem.Current?.IsVoiceMuted(connection.Id) ?? false);

    /// <summary>Whether voice from <paramref name="connection"/> arrived in the last quarter second.</summary>
    public static bool IsSpeaking(Connection connection)
    {
        if (connection == null || NetworkSystem.Current is not { } system)
            return false;
        return LastHeard.TryGetValue(connection.Id, out var at) && system.World.Now - at < 0.25;
    }

    internal static void RaiseReceived(Connection speaker, Guid voiceId, byte[] packet)
    {
        if (NetworkSystem.Current is { } system)
            LastHeard[speaker.Id] = system.World.Now;
        Received?.Invoke(speaker, voiceId, packet);
    }
}
