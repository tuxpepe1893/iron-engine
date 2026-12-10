// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Systems/Networking/System/LobbyConfig.cs, LobbyPrivacy.cs
// Adapted to Iron Engine: lobbies are listen servers on a Godot transport instead of platform-hosted lobbies, so the config
// carries a port, transport kind, optional password and the host-migration port. Privacy is enforced by the host's
// join rules (JoinAccess).

namespace Iron.Networking;

/// <summary>
/// Options for <see cref="Networking.CreateLobby(LobbyConfig)"/>.
/// </summary>
public sealed class LobbyConfig
{
    /// <summary>Default listen port.</summary>
    public const int DefaultPort = 27015;

    /// <summary>Lobby name shown in lobby queries.</summary>
    public string Name { get; set; } = "Iron Lobby";

    /// <summary>
    /// The game this lobby belongs to, such as <c>com.studio.game</c>. Lobby queries can filter on it
    /// (<see cref="LobbyFilter.Game"/>) so that games sharing a LAN or a directory do not see each other's lobbies.
    /// </summary>
    public string Game { get; set; } = "";

    /// <summary>Maximum number of players including the host (excluding it on a dedicated server).</summary>
    public int MaxPlayers { get; set; } = 32;

    /// <summary>
    /// Who can join the lobby: everyone, or only players with an invite code. The host checks every joiner against it
    /// (see <see cref="LobbyPrivacy"/>). Public by default.
    /// </summary>
    public LobbyPrivacy Privacy { get; set; } = LobbyPrivacy.Public;

    /// <summary>
    /// Hide a public lobby from <see cref="Networking.QueryLobbies(float)"/>. Players can still join it with its address.
    /// </summary>
    public bool Hidden { get; set; }

    /// <summary>
    /// Players need this password to join, unless they have an invite code from someone in the game. Empty means none.
    /// </summary>
    public string Password { get; set; } = "";

    /// <summary>
    /// Encrypt the connections: DTLS for <see cref="NetworkTransportKind.ENet"/>, TLS for
    /// <see cref="NetworkTransportKind.WebSocket"/> (not available for WebRTC, which is always encrypted). Players
    /// connect to <see cref="LobbyInformation.ConnectTarget"/> (<c>dtls://</c> or <c>wss://</c>). The certificate comes
    /// from <see cref="Security"/>. An encrypted lobby does not migrate to another host: a successor would have a
    /// different certificate than the one the players trust.
    /// </summary>
    public bool Encrypted { get; set; }

    /// <summary>The certificate and key an <see cref="Encrypted"/> lobby uses. Self-signed ones are generated on first use, and again when a generated one has expired; hosting with an expired certificate of your own fails with an error.</summary>
    public TransportSecurity Security { get; set; } = new();

    /// <summary>Port to listen on.</summary>
    public int Port { get; set; } = DefaultPort;

    /// <summary>Transport to listen on.</summary>
    public NetworkTransportKind Transport { get; set; } = NetworkTransportKind.ENet;

    /// <summary>
    /// Run as a dedicated server: the host is not a player, is not counted in <see cref="MaxPlayers"/> and never
    /// hands the game to someone else.
    /// </summary>
    public bool DedicatedServer { get; set; }

    /// <summary>End the session for everyone when the host leaves instead of migrating it.</summary>
    public bool DestroyWhenHostLeaves { get; set; }

    /// <summary>
    /// Publish the IP address of every peer that can become host (it announced a migration port) to all players, so
    /// that the session survives a host that crashes or times out without handing over. This reveals those players'
    /// IP addresses to everyone in the lobby, so it is off by default. A host that leaves normally still hands the
    /// session over without it: only the chosen successor's address is sent, when the host leaves.
    /// </summary>
    public bool ShareAddressesForHostMigration { get; set; }

    /// <summary>
    /// Hand the game to the best-connected player while the host plays on as a client. Iron measures each player's link
    /// to the host (round-trip time plus 10 ms per percent of packet loss): a player whose score stays at most half of
    /// the median, and at least 50 ms below it, for <see cref="AutoSwitchDelay"/> seconds becomes the host (it needs a
    /// host migration port, see <see cref="ShareAddressesForHostMigration"/>). The old host rejoins as a new player, so
    /// its connection id changes and its objects follow their <see cref="NetworkOrphaned"/> mode. Needs at least two
    /// players besides the host, a transport that measures latency (ENet does) and a lobby that can migrate (not
    /// dedicated, not encrypted, not <see cref="DestroyWhenHostLeaves"/>). Off by default.
    /// </summary>
    public bool AutoSwitchToBestHost { get; set; }

    /// <summary>How many seconds a player must stay the best-connected one before <see cref="AutoSwitchToBestHost"/> hands it the game.</summary>
    public float AutoSwitchDelay { get; set; } = 30;

    /// <summary>
    /// Whether players in the game, not only the host, can invite people (<see cref="Networking.CreateInvite"/>).
    /// Players with an invite code skip the privacy check and the password, so turn this off when only the host (or a
    /// dedicated server's admin) should let people in. Each player can have at most 32 invite codes waiting, and a
    /// kicked player's codes are forgotten. On by default (as in s&amp;box), off for dedicated servers unless started
    /// with <c>--server-client-invites</c>.
    /// </summary>
    public bool ClientsCanInvite { get; set; } = true;

    /// <summary>Whether clients may spawn networked objects by default.</summary>
    public bool ClientsCanSpawnObjects { get; set; } = true;

    /// <summary>Whether clients may refresh objects they own by default.</summary>
    public bool ClientsCanRefreshObjects { get; set; } = true;

    /// <summary>Whether clients may destroy objects they own by default.</summary>
    public bool ClientsCanDestroyObjects { get; set; } = true;

    /// <summary>Game-defined lobby data, readable with <see cref="Networking.GetData"/>.</summary>
    public Dictionary<string, string> Data { get; } = new();
}

/// <summary>
/// A lobby found by <see cref="Networking.QueryLobbies(float)"/>.
/// </summary>
public sealed record LobbyInformation(string Name, string Address, int Port, int Members, int MaxMembers, string Map, bool HasPassword, IReadOnlyDictionary<string, string> Data)
{
    /// <summary>The game the lobby belongs to (<see cref="LobbyConfig.Game"/>).</summary>
    public string Game { get; init; } = "";

    /// <summary>The transport the lobby listens on.</summary>
    public NetworkTransportKind Transport { get; init; } = NetworkTransportKind.ENet;

    /// <summary>Whether the lobby encrypts its connections (<see cref="LobbyConfig.Encrypted"/>).</summary>
    public bool Encrypted { get; init; }

    /// <summary>
    /// The string to pass to <see cref="Networking.Connect(string)"/>: <c>host:port</c>, <c>ws://host:port</c> or
    /// <c>webrtc://host:port</c> depending on <see cref="Transport"/> (<c>dtls://</c> or <c>wss://</c> when <see cref="Encrypted"/>).
    /// </summary>
    public string ConnectTarget
    {
        get
        {
            string host = Address.Contains(':', StringComparison.Ordinal) ? $"[{Address}]" : Address;
            return Transport switch
            {
                NetworkTransportKind.WebSocket => $"{(Encrypted ? "wss" : "ws")}://{host}:{Port}",
                NetworkTransportKind.WebRTC => $"webrtc://{host}:{Port}",
                _ => $"{(Encrypted ? "dtls://" : "")}{host}:{Port}",
            };
        }
    }

    /// <summary>Whether the lobby is full.</summary>
    public bool IsFull => Members >= MaxMembers;
}
