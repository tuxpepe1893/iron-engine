// Ported in part from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Launcher/SboxServer/Launcher.cs and DedicatedServerConsole.cs (the server's help text, status line and
//   console commands: status, kick, quit)
// Adapted to Iron Engine: the server is the engine started with --dedicated-server; its lobby comes from
// --server-* command-line options instead of the "game" console command, and the console adds bans, permissions,
// invite codes and lobby settings because Iron has no lobby service to manage them.

using System.Globalization;
using System.Text;

namespace Iron.Networking;

/// <summary>
/// How a dedicated server was asked to run, parsed from the command line by <see cref="Parse"/>:
/// <c>--dedicated-server</c> plus optional <c>--server-port=</c>, <c>--server-name=</c>, <c>--server-max-players=</c>,
/// <c>--server-password=</c>, <c>--server-transport=enet|websocket|webrtc</c>, <c>--server-private</c>,
/// <c>--server-data=key=value</c> (repeatable), <c>--server-tickrate=</c> and <c>--server-no-console</c>.
/// </summary>
public sealed class DedicatedServerOptions
{
    /// <summary>The command-line switch that starts a dedicated server.</summary>
    public const string Switch = "--dedicated-server";

    /// <summary>Whether <see cref="Switch"/> was given.</summary>
    public bool Requested { get; set; }

    /// <summary>The lobby to host. <see cref="LobbyConfig.DedicatedServer"/> is always set.</summary>
    public LobbyConfig Lobby { get; } = new() { DedicatedServer = true, Name = "Iron Dedicated Server", ClientsCanInvite = false };

    /// <summary>Frames per second the server runs at (the engine's max FPS). Default 60.</summary>
    public int TickRate { get; set; } = 60;

    /// <summary>URL of the lobby directory to list the lobby in (<see cref="Networking.LobbyDirectory"/>), or <c>null</c>.</summary>
    public string? Directory { get; set; }

    /// <summary>Whether to read console commands from standard input. Default <c>true</c>.</summary>
    public bool Console { get; set; } = true;

    /// <summary>Usage text for the options.</summary>
    public const string Usage =
        "--dedicated-server                 run headless and host a lobby (no local player)\n" +
        "--server-port=<port>               listen port (default 27015)\n" +
        "--server-name=<name>               lobby name\n" +
        "--server-max-players=<n>           player slots (the server takes none)\n" +
        "--server-password=<text>           password joiners must send\n" +
        "--server-transport=<kind>          enet (default), websocket or webrtc\n" +
        "--server-encrypt                   encrypt connections (DTLS for enet, TLS for websocket)\n" +
        "--server-cert=<path> --server-key=<path>  certificate and key (default user://iron_server.crt/.key, self-signed on first use)\n" +
        "--server-private                   do not answer LAN lobby queries or list the lobby in a directory\n" +
        "--server-game=<id>                 game identity lobby queries can filter on\n" +
        "--server-directory=<url>           list the lobby in a lobby directory (misc/iron/lobby_directory.py)\n" +
        "--server-client-invites            let players invite others past the password (off by default)\n" +
        "--server-data=<key>=<value>        lobby data (repeatable)\n" +
        "--server-tickrate=<fps>            server frame rate (default 60)\n" +
        "--server-no-console                do not read commands from standard input";

    /// <summary>
    /// Parse the engine's command line. Options that are not <c>--dedicated-server</c> or <c>--server-*</c> are ignored;
    /// a malformed <c>--server-*</c> option throws <see cref="ArgumentException"/>.
    /// </summary>
    public static DedicatedServerOptions Parse(IEnumerable<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var options = new DedicatedServerOptions();
        foreach (var arg in args)
        {
            if (arg == Switch)
            {
                options.Requested = true;
                continue;
            }
            if (!arg.StartsWith("--server-", StringComparison.Ordinal))
                continue;
            int equals = arg.IndexOf('=', StringComparison.Ordinal);
            string name = equals < 0 ? arg : arg[..equals];
            string? value = equals < 0 ? null : arg[(equals + 1)..];
            switch (name)
            {
                case "--server-private":
                    Flag(name, value);
                    // Not advertised, but joinable with the address: a dedicated server has nobody to send invites.
                    options.Lobby.Hidden = true;
                    break;
                case "--server-game":
                    options.Lobby.Game = Required(name, value);
                    break;
                case "--server-directory":
                    options.Directory = Required(name, value);
                    break;
                case "--server-client-invites":
                    Flag(name, value);
                    options.Lobby.ClientsCanInvite = true;
                    break;
                case "--server-no-console":
                    Flag(name, value);
                    options.Console = false;
                    break;
                case "--server-port":
                    options.Lobby.Port = Integer(name, value, 1, 65535);
                    break;
                case "--server-max-players":
                    options.Lobby.MaxPlayers = Integer(name, value, 1, 4096);
                    break;
                case "--server-tickrate":
                    options.TickRate = Integer(name, value, 1, 1000);
                    break;
                case "--server-name":
                    options.Lobby.Name = Required(name, value);
                    break;
                case "--server-password":
                    options.Lobby.Password = value ?? throw new ArgumentException($"{name} needs a value: {name}=<value>");
                    break;
                case "--server-encrypt":
                    Flag(name, value);
                    options.Lobby.Encrypted = true;
                    break;
                case "--server-cert":
                    options.Lobby.Security = options.Lobby.Security with { CertificatePath = Required(name, value) };
                    break;
                case "--server-key":
                    options.Lobby.Security = options.Lobby.Security with { KeyPath = Required(name, value) };
                    break;
                case "--server-transport":
                    options.Lobby.Transport = Required(name, value).ToLowerInvariant() switch
                    {
                        "enet" or "udp" => NetworkTransportKind.ENet,
                        "websocket" or "ws" => NetworkTransportKind.WebSocket,
                        "webrtc" => NetworkTransportKind.WebRTC,
                        _ => throw new ArgumentException($"{name}: unknown transport '{value}' (enet, websocket or webrtc)"),
                    };
                    break;
                case "--server-data":
                {
                    string pair = Required(name, value);
                    int split = pair.IndexOf('=', StringComparison.Ordinal);
                    if (split <= 0)
                        throw new ArgumentException($"{name} needs key=value, got '{pair}'");
                    string key = pair[..split];
                    if (key.StartsWith('$'))
                        throw new ArgumentException($"{name}: keys starting with '$' are reserved");
                    options.Lobby.Data[key] = pair[(split + 1)..];
                    break;
                }
                default:
                    throw new ArgumentException($"Unknown option {name}. Dedicated server options:\n{Usage}");
            }
        }
        return options;
    }

    private static void Flag(string name, string? value)
    {
        if (value != null)
            throw new ArgumentException($"{name} takes no value");
    }

    private static string Required(string name, string? value) =>
        string.IsNullOrEmpty(value) ? throw new ArgumentException($"{name} needs a value: {name}=<value>") : value;

    private static int Integer(string name, string? value, int min, int max)
    {
        string text = Required(name, value);
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) || number < min || number > max)
            throw new ArgumentException($"{name}: '{text}' is not a number from {min} to {max}");
        return number;
    }
}

/// <summary>
/// Names and addresses the host refuses. Checked when a client says hello, before <see cref="INetworkListener.AcceptConnection"/>.
/// Kept in memory; games that want bans to outlive the process save <see cref="Entries"/> and add them back.
/// </summary>
public sealed class BanList
{
    private readonly Dictionary<string, string> _entries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Banned names and addresses with their reasons.</summary>
    public IReadOnlyDictionary<string, string> Entries => _entries;

    /// <summary>Ban a player name or an address.</summary>
    public void Add(string nameOrAddress, string reason = "")
    {
        ArgumentException.ThrowIfNullOrEmpty(nameOrAddress);
        _entries[nameOrAddress] = reason;
    }

    /// <summary>Lift a ban. Returns whether it existed.</summary>
    public bool Remove(string nameOrAddress) => _entries.Remove(nameOrAddress);

    /// <summary>Lift every ban.</summary>
    public void Clear() => _entries.Clear();

    /// <summary>Whether a joining player is banned by name or address.</summary>
    public bool IsBanned(string name, string address, out string reason)
    {
        if ((!string.IsNullOrEmpty(name) && _entries.TryGetValue(name, out reason!)) || (!string.IsNullOrEmpty(address) && _entries.TryGetValue(address, out reason!)))
            return true;
        reason = "";
        return false;
    }
}

/// <summary>
/// The dedicated server console: commands an operator types into the server (standard input on a dedicated server,
/// see GodotSharp's <c>DedicatedServer</c>) to inspect and manage the lobby. Runs on the host's active session.
/// </summary>
public static class ServerConsole
{
    private sealed record Command(string Usage, string Help, Func<string[], string> Run);

    private static readonly Dictionary<string, Command> Custom = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised by the <c>quit</c> command after the lobby is closed.</summary>
    public static event Action? QuitRequested;

    /// <summary>
    /// Add a game command. <paramref name="run"/> gets the arguments after the command name and returns the text to
    /// print. Built-in commands cannot be replaced.
    /// </summary>
    public static void AddCommand(string name, string usage, string help, Func<string[], string> run)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(run);
        if (BuiltIn.Contains(name))
            throw new ArgumentException($"'{name}' is a built-in server command", nameof(name));
        Custom[name] = new Command(usage, help, run);
    }

    /// <summary>Remove a game command.</summary>
    public static bool RemoveCommand(string name) => Custom.Remove(name);

    private static readonly HashSet<string> BuiltIn = new(StringComparer.OrdinalIgnoreCase)
    {
        "help", "status", "netstats", "netsim", "disconnect", "addempty", "say", "kick", "ban", "unban", "bans", "grant", "revoke", "password", "invite", "maxplayers", "name", "set", "quit",
    };

    /// <summary>Split a console line into words; double quotes group words.</summary>
    public static string[] Tokenize(string line)
    {
        var words = new List<string>();
        var current = new StringBuilder();
        bool quoted = false, any = false;
        foreach (char c in line)
        {
            if (c == '"')
            {
                quoted = !quoted;
                any = true;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any)
                    words.Add(current.ToString());
                current.Clear();
                any = false;
            }
            else
            {
                current.Append(c);
                any = true;
            }
        }
        if (any)
            words.Add(current.ToString());
        return words.ToArray();
    }

    /// <summary>Run one console line and return what to print.</summary>
    public static string Execute(string line)
    {
        var words = Tokenize(line ?? "");
        if (words.Length == 0)
            return "";
        string name = words[0].ToLowerInvariant();
        string[] args = words[1..];
        try
        {
            if (Custom.TryGetValue(name, out var custom))
                return custom.Run(args);
            return name switch
            {
                "help" => Help(),
                "status" => Status(),
                "netstats" => NetStats(),
                "netsim" => NetSim(args),
                "disconnect" => Disconnect(),
                "quit" or "exit" => Quit(),
                "bans" => Bans(),
                "unban" => Unban(args),
                _ when NetworkSystem.Current is not { IsSessionActive: true, IsHost: true } => $"'{name}' needs a hosted lobby",
                "addempty" => AddEmpty(args),
                "say" => Say(args),
                "kick" => Kick(args),
                "ban" => Ban(args),
                "grant" => Grant(args, true),
                "revoke" => Grant(args, false),
                "password" => Password(args),
                "invite" => Invite(),
                "maxplayers" => MaxPlayers(args),
                "name" => LobbyName(args),
                "set" => SetData(args),
                _ => $"Unknown command '{words[0]}'. Type 'help' for the list.",
            };
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return "Error: " + e.Message;
        }
    }

    private static string Help()
    {
        var text = new StringBuilder();
        text.AppendLine("status                           lobby and player list");
        text.AppendLine("netstats                         ping, loss and traffic of every connection");
        text.AppendLine("netsim [lag|jitter <ms>] [loss|dup <%>] | off  simulate bad network conditions");
        text.AppendLine("disconnect                       leave the session");
        text.AppendLine("addempty [n]                     add n connections with no peer, to fill the lobby");
        text.AppendLine("say <text>                       send a chat notice to every player");
        text.AppendLine("kick <player> [reason]           disconnect a player");
        text.AppendLine("ban <player|address> [reason]    kick and refuse the name and address");
        text.AppendLine("unban <name|address>             lift a ban");
        text.AppendLine("bans                             list bans");
        text.AppendLine("grant <player> <permission>      spawn, refresh, destroy or a game permission");
        text.AppendLine("revoke <player> <permission>     take a permission away");
        text.AppendLine("password [text]                  set the join password (none clears it)");
        text.AppendLine("invite                           make a one-use invite code that skips the password");
        text.AppendLine("maxplayers <n>                   change the player slots");
        text.AppendLine("name <text>                      rename the lobby");
        text.AppendLine("set <key> <value>                set lobby data");
        foreach (var (name, command) in Custom.OrderBy(c => c.Key, StringComparer.Ordinal))
            text.AppendLine($"{(name + " " + command.Usage).Trim(),-33}{command.Help}");
        text.Append("quit                             close the lobby and stop the server");
        return text.ToString();
    }

    private static string Status()
    {
        var system = NetworkSystem.Current;
        if (system is not { IsSessionActive: true })
            return "No lobby (offline)";
        var text = new StringBuilder();
        var players = system.AllConnections.Where(c => !(c == system.LocalConnection && system.IsDedicatedServer)).ToList();
        string kind = system.IsDedicatedServer ? "dedicated server" : system.IsHost ? "listen server" : "client";
        text.Append(CultureInfo.InvariantCulture, $"{Networking.ServerName} ({kind}, {system.Config.Transport} port {system.Config.Port}) ");
        text.Append(CultureInfo.InvariantCulture, $"{players.Count}/{system.Config.MaxPlayers} players, map {Networking.MapName}");
        if (!string.IsNullOrEmpty(system.Config.Password))
            text.Append(", password protected");
        foreach (var c in players)
        {
            text.AppendLine();
            string state = c.IsActive ? "active" : c.IsConnecting ? "joining" : "connected";
            text.Append(CultureInfo.InvariantCulture, $"  {c.Id.ToString()[..8]}  {c.Name,-20} {c.Address,-16} {c.Ping,5:0}ms  {c.Stats.PacketLoss * 100,4:0.#}%  {c.Stats.InBytesPerSecond,7:0}/{c.Stats.OutBytesPerSecond,7:0} B/s  {state}{(c.IsHost ? "  host" : "")}");
        }
        return text.ToString();
    }

    private static string NetStats()
    {
        if (NetworkSystem.Current is not { IsSessionActive: true })
            return "No lobby (offline)";
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"this machine  {Networking.LocalStats}");
        foreach (var c in NetworkSystem.Current.AllConnections.Where(c => c != NetworkSystem.Current.LocalConnection && !c.IsEmpty))
            text.Append(CultureInfo.InvariantCulture, $"\n{c.Name,-20} {c.Stats}");
        foreach (var type in Networking.MessageStatistics)
            text.Append(CultureInfo.InvariantCulture, $"\n  {type.Type,-14} in {type.InMessages} ({type.InBytes} B)  out {type.OutMessages} ({type.OutBytes} B)");
        return text.ToString();
    }

    private static string NetSim(string[] args)
    {
        if (args.Length == 1 && args[0] == "off")
            args = new[] { "lag", "0", "jitter", "0", "loss", "0", "dup", "0" };
        if (args.Length % 2 != 0)
            return "Usage: netsim [lag|jitter <ms>] [loss|dup <percent>] ... or netsim off";
        for (int i = 0; i < args.Length; i += 2)
        {
            if (!float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float value) || value < 0)
                return $"'{args[i + 1]}' is not a number of at least 0";
            switch (args[i].ToLowerInvariant())
            {
                case "lag": Networking.FakeLag = (int)value; break;
                case "jitter": Networking.FakeJitter = (int)value; break;
                case "loss": Networking.FakePacketLoss = Math.Min(value, 100); break;
                case "dup": Networking.FakePacketDuplication = Math.Min(value, 100); break;
                default: return $"Unknown condition '{args[i]}' (lag, jitter, loss or dup)";
            }
        }
        return string.Create(CultureInfo.InvariantCulture, $"Simulating lag {Networking.FakeLag}ms, jitter {Networking.FakeJitter}ms, loss {Networking.FakePacketLoss}%, duplication {Networking.FakePacketDuplication}%");
    }

    private static string Disconnect()
    {
        if (NetworkSystem.Current is not { IsSessionActive: true })
            return "Not in a session";
        Networking.Disconnect();
        return "Disconnected";
    }

    private static string AddEmpty(string[] args)
    {
        int count = 1;
        if (args.Length > 0 && (!int.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out count) || count < 1 || count > 1000))
            return "Usage: addempty [n] (1 to 1000)";
        for (int i = 0; i < count; i++)
            Networking.AddEmptyConnection();
        return $"Added {count} empty connection(s)";
    }

    private static Connection FindPlayer(string query)
    {
        var system = NetworkSystem.Current ?? throw new InvalidOperationException("No lobby");
        var candidates = system.AllConnections.Where(c => c != system.LocalConnection).ToList();
        var byName = candidates.Where(c => string.Equals(c.Name, query, StringComparison.OrdinalIgnoreCase)).ToList();
        if (byName.Count == 1)
            return byName[0];
        if (byName.Count > 1)
            throw new ArgumentException($"{byName.Count} players are called '{query}': use their id");
        var byId = query.Length >= 4 ? candidates.Where(c => c.Id.ToString().StartsWith(query, StringComparison.OrdinalIgnoreCase)).ToList() : new List<Connection>();
        if (byId.Count == 1)
            return byId[0];
        throw new ArgumentException(byId.Count > 1 ? $"'{query}' matches {byId.Count} ids" : $"No player '{query}'");
    }

    private static string Reason(string[] args, int from, string fallback) => args.Length > from ? string.Join(' ', args[from..]) : fallback;

    private static string Say(string[] args)
    {
        if (args.Length == 0)
            return "Usage: say <text>";
        Chat.Broadcast(string.Join(' ', args));
        return "";
    }

    private static string Kick(string[] args)
    {
        if (args.Length == 0)
            return "Usage: kick <player> [reason]";
        var player = FindPlayer(args[0]);
        string reason = Reason(args, 1, "Kicked by the server");
        player.Kick(reason);
        return $"Kicked {player}: {reason}";
    }

    private static string Ban(string[] args)
    {
        if (args.Length == 0)
            return "Usage: ban <player|address> [reason]";
        string reason = Reason(args, 1, "Banned from the server");
        Connection? player = null;
        try
        {
            player = FindPlayer(args[0]);
        }
        catch (ArgumentException) when (args[0].Contains('.', StringComparison.Ordinal) || args[0].Contains(':', StringComparison.Ordinal))
        {
            // Not a player: an address.
        }
        if (player == null)
        {
            Networking.Bans.Add(args[0], reason);
            return $"Banned address {args[0]}: {reason}";
        }
        Networking.Bans.Add(player.Name, reason);
        string address = player.Address;
        bool hasAddress = !string.IsNullOrEmpty(address) && address is not ("unknown" or "local");
        if (hasAddress)
            Networking.Bans.Add(address, reason);
        player.Kick(reason);
        return $"Banned {player}{(hasAddress ? " at " + address : "")}: {reason}";
    }

    private static string Unban(string[] args)
    {
        if (args.Length == 0)
            return "Usage: unban <name|address>";
        return Networking.Bans.Remove(args[0]) ? $"Unbanned {args[0]}" : $"'{args[0]}' is not banned";
    }

    private static string Bans()
    {
        if (Networking.Bans.Entries.Count == 0)
            return "No bans";
        return string.Join('\n', Networking.Bans.Entries.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase).Select(e => $"  {e.Key}{(string.IsNullOrEmpty(e.Value) ? "" : "  (" + e.Value + ")")}"));
    }

    private static string Grant(string[] args, bool grant)
    {
        if (args.Length < 2)
            return $"Usage: {(grant ? "grant" : "revoke")} <player> <permission>";
        var player = FindPlayer(args[0]);
        string permission = args[1];
        switch (permission.ToLowerInvariant())
        {
            case "spawn":
                player.CanSpawnObjects = grant;
                break;
            case "refresh":
                player.CanRefreshObjects = grant;
                break;
            case "destroy":
                player.CanDestroyObjects = grant;
                break;
            default:
                if (grant)
                    player.GrantPermission(permission);
                else
                    player.RevokePermission(permission);
                break;
        }
        return $"{(grant ? "Granted" : "Revoked")} '{permission}' {(grant ? "to" : "from")} {player}";
    }

    private static string Password(string[] args)
    {
        var system = NetworkSystem.Current!;
        system.SetPassword(args.Length == 0 ? "" : string.Join(' ', args));
        return args.Length == 0 ? "Password cleared" : "Password set";
    }

    private static string Invite()
    {
        var system = NetworkSystem.Current!;
        string token = JoinAccess.NewToken();
        system.AllowJoinToken(token);
        return system.GetInviteConnectString() is { } target
            ? $"Invite: {target}#{token}"
            : $"Invite code: {token} (join with <address>#{token})";
    }

    private static string MaxPlayers(string[] args)
    {
        if (args.Length != 1 || !int.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int max) || max < 1)
            return "Usage: maxplayers <n>";
        var system = NetworkSystem.Current!;
        system.Config.MaxPlayers = max;
        system.RefreshLobbyInfo();
        return $"Max players set to {max}";
    }

    private static string LobbyName(string[] args)
    {
        if (args.Length == 0)
            return "Usage: name <text>";
        var system = NetworkSystem.Current!;
        system.Config.Name = string.Join(' ', args);
        system.RefreshLobbyInfo();
        return $"Lobby renamed to {system.Config.Name}";
    }

    private static string SetData(string[] args)
    {
        if (args.Length < 2)
            return "Usage: set <key> <value>";
        Networking.SetData(args[0], string.Join(' ', args[1..]));
        return $"{args[0]} = {Networking.GetData(args[0])}";
    }

    private static string Quit()
    {
        if (NetworkSystem.Current is { IsSessionActive: true })
            Networking.Disconnect();
        QuitRequested?.Invoke();
        return "Server stopping";
    }
}
