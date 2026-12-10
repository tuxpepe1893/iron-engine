// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Systems/Networking/System/NetworkSystem.JoinAccess.cs
//   engine/Sandbox.Engine/Systems/Networking/System/NetworkSystem.Handshake.cs (privacy and password checks)
//   engine/Sandbox.Engine/Systems/Networking/Networking.Invite.cs (GetInviteConnectString)
// Adapted to Iron Engine: there are no platform accounts to invite, so invites are one-use invite codes that anyone in
// the game can register with the host (s&box trusts the lobby member instead).

using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Iron.Networking;

internal sealed partial class NetworkSystem
{
    private string? _inviteToken;

    // Invite codes the host hasn't confirmed yet. It can drop them - mid handoff, or before it knows we're
    // in - so we keep sending them until it does.
    private readonly HashSet<string> _pendingTokens = new(StringComparer.Ordinal);

    /// <summary>The host's join rules. Only meaningful on the host.</summary>
    internal JoinAccess Access { get; } = new();

    /// <summary>Whether invite codes this machine made are still waiting for the host to confirm them.</summary>
    internal bool HasPendingInvites => !IsHost && _pendingTokens.Count > 0;

    /// <summary>The lobby's privacy, as the host published it.</summary>
    internal LobbyPrivacy LobbyPrivacy =>
        IsHost ? Access.Privacy
        : int.TryParse(GetTable(LobbyTable).GetString("$privacy"), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var privacy)
            && Enum.IsDefined((LobbyPrivacy)privacy) ? (LobbyPrivacy)privacy : LobbyPrivacy.Public;

    /// <summary>The host's password changed (the dedicated server's <c>password</c> command). Players already in stay in.</summary>
    internal void SetPassword(string password)
    {
        Config.Password = password ?? "";
        Access.Password = Config.Password;
        RefreshLobbyInfo();
        foreach (var connection in _connectionList.Where(c => _welcomed.Contains(c.Id)))
            SendTakeoverVerifier(connection);
    }

    // The password's verifier lets whoever has it compute a join proof, so it is not published to every player.
    // Only the players who can take over a lost host (they announced a migration port, and the lobby shares their
    // addresses for that, see LobbyConfig.ShareAddressesForHostMigration) get it, each on its own. A host handoff
    // carries it to the successor. The port is the client's claim, so a player admitted with an invite code that did not
    // prove the password has it set to 0 in OnHello and is never a successor or a holder.
    private string _takeoverVerifier = "";

    /// <summary>The verifier this player got from the host to check joiners with if it takes over a lost host.</summary>
    internal string TakeoverVerifier => _takeoverVerifier;

    /// <summary>Host: give <paramref name="connection"/> the password verifier if it may have to take over.</summary>
    private void SendTakeoverVerifier(Connection connection)
    {
        if (connection == LocalConnection || connection.MigrationPort <= 0 || !Config.ShareAddressesForHostMigration || !CanHandoffHost())
            return;
        var w = Begin(MsgType.PasswordVerifier);
        w.WriteString(Access.PasswordVerifier);
        SendTo(connection, w, NetFlags.Reliable);
    }

    private void StartJoinAccess(LobbyConfig config) => Access.Load(config.Privacy, config.Password);

    /// <summary>
    /// Whether players in the game, not only the host, can invite people (<see cref="LobbyConfig.ClientsCanInvite"/>),
    /// as the host published it.
    /// </summary>
    internal bool ClientsCanInvite => IsHost ? Config.ClientsCanInvite : GetTable(LobbyTable).GetString("$client_invites") != "0";

    /// <summary>
    /// Register a one-use invite code with the host, so whoever joins with it gets in even if the game is private.
    /// Anyone in the game can invite someone (unless the lobby says only the host can), so clients ask the host.
    /// Returns false when this player cannot invite.
    /// </summary>
    internal bool AllowJoinToken(string token)
    {
        if (IsHost)
        {
            Access.InviteToken(token, JoinAccess.HostSource);
            return true;
        }
        if (!ClientsCanInvite)
            return false;
        _pendingTokens.Add(token);
        SendAllowJoin(token);
        return true;
    }

    private void SendAllowJoin(string token)
    {
        if (Phase != ClientPhase.Active || HostConnection == null)
            return;
        var w = Begin(MsgType.AllowJoin);
        w.WriteString(token);
        SendToHost(w, NetFlags.Reliable);
    }

    private void OnAllowJoin(NetReader r, Connection source)
    {
        string? token = r.ReadString();

        // Only someone the host let in can invite people.
        if (!_welcomed.Contains(source.Id))
            return;

        // The ack below still tells the client the host has decided, so it stops sending the code. Each player's
        // codes are capped and counted apart from the host's, so a flood cannot push the host's codes out.
        if (Config.ClientsCanInvite)
            Access.InviteToken(token ?? "", source.Id);

        var w = Begin(MsgType.AllowJoinAck);
        w.WriteString(token);
        SendTo(source, w, NetFlags.Reliable);
    }

    private void OnAllowJoinAck(NetReader r)
    {
        if (r.ReadString() is { } token)
            _pendingTokens.Remove(token);
    }

    /// <summary>Send the invite codes the host hasn't confirmed to the current host (or keep them, if we are it now).</summary>
    private void ResendPendingInvites()
    {
        if (_pendingTokens.Count == 0)
            return;
        if (IsHost)
        {
            foreach (var token in _pendingTokens)
                Access.InviteToken(token, JoinAccess.HostSource);
            _pendingTokens.Clear();
            return;
        }
        foreach (var token in _pendingTokens)
            SendAllowJoin(token);
    }

    /// <summary>
    /// Host side: decide whether a joiner gets in. Returns the reason to tell them if not. An invite code gets in
    /// whatever the privacy and password; otherwise the game has to be public and the password, if any, right.
    /// </summary>
    private string? CheckJoinAccess(byte[] proof, byte[] nonce, string? inviteToken, out bool usedToken, out bool knowsPassword)
    {
        usedToken = Access.HasToken(inviteToken);
        // An invite code lets a player skip the password, but one that also sent a valid proof knows it.
        knowsPassword = !Access.HasPassword || Access.CheckProof(proof, nonce);
        if (!JoinAccess.CanJoin(Access.Privacy, usedToken, out var denial))
            return denial;
        if (!usedToken && !knowsPassword)
            return JoinAccess.BadPasswordReason;
        return null;
    }

    /// <summary>
    /// Client side: what to show for a kick or refusal. A bad password also forgets the one we sent, so the game can
    /// ask again.
    /// </summary>
    private static string? DescribeKick(string? reason)
    {
        if (reason != JoinAccess.BadPasswordReason)
            return reason;
        Networking.Password = "";
        return "Wrong password.";
    }

    // ---------------------------------------------------------------- invite strings

    /// <summary>
    /// What to send someone so they can join the game we're in, without an invite code. <c>null</c> without a
    /// session or when no address is known.
    /// </summary>
    internal string? GetInviteConnectString()
    {
        if (!IsSessionActive)
            return null;
        if (!string.IsNullOrEmpty(Networking.InviteAddress))
            return Networking.InviteAddress;
        if (!IsHost)
            return ClientTarget;
        string? address = LocalLanAddress();
        if (address == null)
            return null;
        return Config.Transport switch
        {
            NetworkTransportKind.WebSocket => $"{(Config.Encrypted ? "wss" : "ws")}://{address}:{Config.Port}",
            _ => $"{(Config.Encrypted ? "dtls://" : "")}{address}:{Config.Port}",
        };
    }

    /// <summary>
    /// Split an invite string (<c>target#code</c>) into the address to connect to and its invite code.
    /// </summary>
    internal static (string Target, string? Token) ParseInvite(string target)
    {
        int hash = target.LastIndexOf('#');
        if (hash < 0)
            return (target, null);
        string token = target[(hash + 1)..];
        return (target[..hash], JoinAccess.IsWellFormedToken(token) ? token : null);
    }

    private static string? LocalLanAddress()
    {
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                foreach (var unicast in adapter.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily == AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(unicast.Address))
                        return unicast.Address.ToString();
                }
            }
        }
        catch (NetworkInformationException)
        {
        }
        catch (PlatformNotSupportedException)
        {
        }
        return null;
    }
}
