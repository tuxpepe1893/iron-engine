// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Systems/Networking/Networking.Invite.cs (GetInviteConnectString, AllowJoin)
// Adapted to Iron Engine: there are no platform accounts or friends lists, so an invite is a connect string with a
// one-use invite code (host:port#code) that the game shares however it likes.

namespace Iron.Networking;

public static partial class Networking
{
    /// <summary>The privacy of the lobby we are in (<see cref="LobbyPrivacy.Public"/> without a session).</summary>
    public static LobbyPrivacy Privacy => Current?.LobbyPrivacy ?? LobbyPrivacy.Public;

    /// <summary>
    /// The address players use to reach this game, used in invites. When <c>null</c> (the default) the host uses its
    /// first LAN IPv4 address and port, and clients use the address they joined. Set it to a public address or host
    /// name when hosting behind a forwarded port.
    /// </summary>
    public static string? InviteAddress { get; set; }

    /// <summary>
    /// Whether invite codes this machine made (<see cref="CreateInvite"/>) are still waiting for the host to confirm
    /// them. Players who arrive before then are refused, so send codes once it is <c>false</c>.
    /// </summary>
    public static bool InvitesPending => Current?.HasPendingInvites ?? false;

    /// <summary>
    /// What to send someone so they can join the game we're in (<c>host:port</c> or a <c>ws://</c> URL), or
    /// <c>null</c> without a session. In a private game they also need an invite code: send <see cref="CreateInvite"/>
    /// instead.
    /// </summary>
    public static string? GetInviteConnectString() => Current?.GetInviteConnectString();

    /// <summary>
    /// Make a one-use invite code for the game we're in and return the connect string with it (<c>target#code</c>).
    /// Whoever joins with it gets in once, even if the game is private or password protected. Returns <c>null</c>
    /// without a session or a known address, or on a client when the lobby does not let players invite
    /// (<see cref="LobbyConfig.ClientsCanInvite"/>).
    /// </summary>
    public static string? CreateInvite()
    {
        var system = Current;
        if (system is not { IsSessionActive: true } || system.GetInviteConnectString() is not { } target)
            return null;
        string token = JoinAccess.NewToken();
        if (!system.AllowJoinToken(token))
            return null;
        return $"{target}#{token}";
    }
}
