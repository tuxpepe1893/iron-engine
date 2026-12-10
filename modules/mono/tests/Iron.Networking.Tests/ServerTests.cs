using Iron.Networking;

namespace Iron.Networking.Tests;

/// <summary>Dedicated server options, bans and the server console, on loopback sessions.</summary>
internal static class ServerTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    public static void RunAll()
    {
        OptionsParse();
        OptionsReject();
        ConsoleManagesLobby();
    }

    public static void OptionsParse()
    {
        var options = DedicatedServerOptions.Parse(new[]
        {
            "--path", "/games/x", "--dedicated-server", "--server-port=27100", "--server-name=EU #1", "--server-max-players=12",
            "--server-password=hunter2", "--server-transport=websocket", "--server-private", "--server-data=mode=ctf",
            "--server-data=region=eu", "--server-game=com.demo.arena", "--server-directory=http://lobbies.example:8787", "--server-tickrate=30", "--server-no-console", "--some-game-flag",
        });
        Check(options.Requested, "switch seen");
        var lobby = options.Lobby;
        Check(lobby.DedicatedServer, "dedicated lobby");
        Check(lobby.Port == 27100 && lobby.Name == "EU #1" && lobby.MaxPlayers == 12 && lobby.Password == "hunter2", "lobby fields");
        Check(lobby.Transport == NetworkTransportKind.WebSocket && lobby.Privacy == LobbyPrivacy.Public && lobby.Hidden, "transport, and --server-private hides the lobby without making it invite-only");
        Check(lobby.Data["mode"] == "ctf" && lobby.Data["region"] == "eu", "lobby data");
        Check(options.TickRate == 30 && !options.Console, "tick rate and console");
        Check(lobby.Game == "com.demo.arena" && options.Directory == "http://lobbies.example:8787", "game identity and lobby directory");

        var defaults = DedicatedServerOptions.Parse(new[] { "--headless" });
        Check(!defaults.Requested && defaults.Console && defaults.TickRate == 60, "defaults");
        Check(defaults.Lobby.Port == LobbyConfig.DefaultPort && defaults.Lobby.Transport == NetworkTransportKind.ENet && defaults.Lobby.DedicatedServer, "default lobby");
        Check(DedicatedServerOptions.Parse(new[] { "--server-transport=WebRTC" }).Lobby.Transport == NetworkTransportKind.WebRTC, "webrtc transport");
        Check(DedicatedServerOptions.Parse(new[] { "--server-password=" }).Lobby.Password == "", "empty password allowed");
        Console.WriteLine("PASS dedicated server options parse into a dedicated lobby");
    }

    public static void OptionsReject()
    {
        foreach (var bad in new[]
                 {
                     "--server-port", "--server-port=0", "--server-port=70000", "--server-port=abc", "--server-max-players=0", "--server-name=",
                     "--server-transport=carrier-pigeon", "--server-data=novalue", "--server-data=$name=x", "--server-private=yes", "--server-colour=blue",
                 })
        {
            bool threw = false;
            try
            {
                DedicatedServerOptions.Parse(new[] { bad });
            }
            catch (ArgumentException)
            {
                threw = true;
            }
            Check(threw, $"'{bad}' must be refused");
        }
        Console.WriteLine("PASS malformed dedicated server options are refused");
    }

    public static void ConsoleManagesLobby()
    {
        Networking.Bans.Clear();
        var lan = new Lan();
        var server = lan.Host("server", new LobbyConfig { Port = 7000, Name = "dedicated", MaxPlayers = 4, DedicatedServer = true });
        var alice = lan.Join("alice");
        var bob = lan.Join("bob");
        string Run(string line) => server.Run(() => ServerConsole.Execute(line));

        Check(server.Run(() => Networking.IsDedicatedServer), "dedicated");
        string status = Run("status");
        Check(status.Contains("dedicated server", StringComparison.Ordinal) && status.Contains("2/4 players", StringComparison.Ordinal), $"status header: {status}");
        Check(status.Contains("alice", StringComparison.Ordinal) && status.Contains("bob", StringComparison.Ordinal) && !status.Contains(" server ", StringComparison.Ordinal), $"status lists players but not the server: {status}");
        Check(Run("help").Contains("kick <player>", StringComparison.Ordinal), "help");
        Check(Run("frobnicate").StartsWith("Unknown command", StringComparison.Ordinal), "unknown command");
        Check(Run("kick nobody").StartsWith("Error: No player", StringComparison.Ordinal), "unknown player");
        Check(alice.Run(() => ServerConsole.Execute("kick bob")).Contains("needs a hosted lobby", StringComparison.Ordinal), "clients cannot run host commands");

        // Permissions replicate to the client.
        var bobId = bob.Run(() => Connection.Local.Id);
        Check(Run("revoke bob spawn").StartsWith("Revoked", StringComparison.Ordinal), "revoke");
        lan.Pump(0.2);
        Check(!bob.Run(() => Connection.Local.CanSpawnObjects), "revoked spawn permission reaches the client");
        Run("grant bob spawn");
        Run($"grant {bobId.ToString()[..8]} admin");
        lan.Pump(0.2);
        Check(bob.Run(() => Connection.Local.CanSpawnObjects && Connection.Local.HasPermission("admin")), "granted permissions reach the client (lookup by id prefix)");
        Run("revoke bob admin");
        lan.Pump(0.2);
        Check(!bob.Run(() => Connection.Local.HasPermission("admin")), "revoke named permission");

        // Lobby settings.
        Check(Run("set mode ctf").Contains("mode = ctf", StringComparison.Ordinal), "set lobby data");
        Run("name Renamed lobby");
        Run("maxplayers 6");
        lan.Pump(0.2);
        Check(alice.Run(() => Networking.GetData("mode") == "ctf" && Networking.ServerName == "Renamed lobby" && Networking.MaxPlayers == 6), "lobby changes replicate");

        // Kick.
        Check(Run("kick alice Too loud").StartsWith("Kicked alice", StringComparison.Ordinal), "kick output");
        lan.Pump(0.3);
        Check(alice.Ended.Count == 1 && alice.Ended[0] == "Too loud", $"kick reason reaches the player: {string.Join(";", alice.Ended)}");
        Check(server.Run(() => Connection.All.Count) == 2, "kicked player removed");

        // Ban by name (and address: everyone on the loopback network shares one).
        Check(Run("ban bob cheating").Contains("at 127.0.0.1", StringComparison.Ordinal), "ban records the address");
        lan.Pump(0.3);
        Check(bob.Ended.Count == 1 && bob.Ended[0] == "cheating", "banned player kicked");
        var bob2 = lan.Join("bob");
        Check(bob2.Ended.Count == 1 && bob2.Ended[0].Contains("cheating", StringComparison.Ordinal), $"banned name refused: {string.Join(";", bob2.Ended)}");
        var carol = lan.Join("carol");
        Check(carol.Ended.Count == 1, "banned address refused");
        Check(Run("bans").Contains("127.0.0.1", StringComparison.Ordinal), "ban list");
        Run("unban 127.0.0.1");
        var carol2 = lan.Join("carol");
        Check(carol2.Ended.Count == 0 && carol2.Run(() => Networking.IsActive), "unbanned address can join");
        var bob3 = lan.Join("bob");
        Check(bob3.Ended.Count == 1, "name ban still applies");
        Check(Run("unban bob").StartsWith("Unbanned", StringComparison.Ordinal), "unban name");
        var bob4 = lan.Join("bob");
        Check(bob4.Ended.Count == 0, "unbanned name can join");

        // Password.
        Run("password sesame");
        Networking.Password = "wrong";
        var dave = lan.Join("dave");
        Networking.Password = "sesame";
        var erin = lan.Join("erin");
        Networking.Password = "";
        Check(dave.Ended.Count == 1 && erin.Ended.Count == 0, "password set from the console applies to joins");
        Check(Run("status").Contains("password protected", StringComparison.Ordinal), "status shows the password");
        Networking.InviteAddress = "loopback:7000";
        string invite = Run("invite");
        Networking.InviteAddress = null;
        Check(invite.StartsWith("Invite: loopback:7000#", StringComparison.Ordinal) && Run("help").Contains("invite", StringComparison.Ordinal), $"invite command: {invite}");
        var guest = lan.Add("guest");
        guest.Run(() => guest.System.StartClient(invite["Invite: ".Length..]));
        lan.Pump(0.3);
        var copy = lan.Add("copy");
        copy.Run(() => copy.System.StartClient(invite["Invite: ".Length..]));
        lan.Pump(0.3);
        Check(guest.Ended.Count == 0 && guest.Run(() => Networking.IsActive) && copy.Ended.Count == 1, "a console invite code skips the password once");

        // Game commands.
        ServerConsole.AddCommand("round", "<n>", "start a round", args => "round " + string.Join(",", args));
        Check(Run("round \"7 a\" b") == "round 7 a,b", "custom command with quoted argument");
        Check(Run("help").Contains("start a round", StringComparison.Ordinal), "custom command in help");
        bool threw = false;
        try
        {
            ServerConsole.AddCommand("kick", "", "", _ => "");
        }
        catch (ArgumentException)
        {
            threw = true;
        }
        Check(threw, "built-in commands cannot be replaced");
        ServerConsole.RemoveCommand("round");

        // Quit.
        int quits = 0;
        Action onQuit = () => quits++;
        ServerConsole.QuitRequested += onQuit;
        Run("quit");
        ServerConsole.QuitRequested -= onQuit;
        lan.Pump(0.3);
        Check(quits == 1 && server.Ended.Count == 1, "quit closes the lobby and asks to stop");
        Check(erin.Ended.Count == 1, "players are told the server closed");
        Networking.Bans.Clear();
        Console.WriteLine("PASS server console: status, kick, ban/unban, permissions, lobby settings, game commands and quit");
    }
}
