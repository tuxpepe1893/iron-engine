using System.Diagnostics;
using System.Net;
using System.Text;
using Iron.Networking;

namespace Iron.Networking.Tests;

/// <summary>Lobby filters and the lobby directory client and publisher, against the reference server (misc/iron/lobby_directory.py) and a hostile one.</summary>
internal static class DirectoryTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    public static void RunAll()
    {
        FilterMatchesEveryCondition();
        HostileDirectoriesAreCutDown();
        using var server = new ReferenceServer(ttl: 3);
        ClientListsFiltersAndRemoves(server);
        PublisherKeepsALobbyListed(server);
        NetworkingListsAndFindsLobbies(server);
    }

    /// <summary>The reference directory as a child process on a free port.</summary>
    internal sealed class ReferenceServer : IDisposable
    {
        private readonly Process _process;
        public string Url { get; }

        public ReferenceServer(double ttl)
        {
            string? directory = AppContext.BaseDirectory;
            while (directory != null && !File.Exists(Path.Combine(directory, "misc", "iron", "lobby_directory.py")))
                directory = Path.GetDirectoryName(directory);
            Check(directory != null, "misc/iron/lobby_directory.py not found above " + AppContext.BaseDirectory);
            var start = new ProcessStartInfo("python3", new[] { Path.Combine(directory!, "misc", "iron", "lobby_directory.py"), "--host", "127.0.0.1", "--port", "0", "--ttl", ttl.ToString(System.Globalization.CultureInfo.InvariantCulture) })
            {
                RedirectStandardOutput = true,
            };
            _process = Process.Start(start)!;
            string? line = _process.StandardOutput.ReadLine();
            Check(line?.StartsWith("LOBBY_DIRECTORY_LISTENING ", StringComparison.Ordinal) == true, $"the directory did not start: {line}");
            Url = "http://127.0.0.1:" + line!.Split(' ')[1];
        }

        public void Dispose()
        {
            _process.Kill();
            _process.WaitForExit();
            _process.Dispose();
        }
    }

    private static LobbyInformation Info(string name, string game = "", string map = "", int members = 1, int max = 4, bool password = false, params (string, string)[] data) =>
        new(name, "10.0.0.1", 27015, members, max, map, password, data.ToDictionary(p => p.Item1, p => p.Item2)) { Game = game };

    private static LobbyListing Listing(string name, string game = "demo", string map = "res://a.tscn", int members = 1, int max = 8, params (string, string)[] data) =>
        new(name, 27015, members, max, map, game, false, NetworkTransportKind.ENet, false, data.ToDictionary(p => p.Item1, p => p.Item2));

    public static void FilterMatchesEveryCondition()
    {
        var arena = Info("arena", "demo", "res://Arena.tscn", members: 2, max: 4, data: ("mode", "ctf"));
        var full = Info("full", "demo", "res://arena.tscn", members: 4, max: 4);
        var locked = Info("locked", "demo", "res://arena.tscn", password: true);
        var other = Info("other", "game2", "res://arena.tscn");
        Check(new LobbyFilter().Matches(arena) && new LobbyFilter().Matches(other), "an empty filter lets everything through");
        Check(new LobbyFilter { Game = "demo" }.Matches(arena) && !new LobbyFilter { Game = "demo" }.Matches(other), "game");
        Check(!new LobbyFilter { Game = "demo" }.Matches(Info("untagged")), "a lobby without a game is not of a game");
        Check(new LobbyFilter { Map = "res://arena.tscn" }.Matches(arena) && !new LobbyFilter { Map = "res://castle.tscn" }.Matches(arena), "map, without case");
        Check(!new LobbyFilter { HideFull = true }.Matches(full) && new LobbyFilter { HideFull = true }.Matches(arena), "hide full");
        Check(!new LobbyFilter { HidePasswordProtected = true }.Matches(locked) && new LobbyFilter { HidePasswordProtected = true }.Matches(arena), "hide password-protected");
        var data = new LobbyFilter();
        data.Data["mode"] = "ctf";
        Check(data.Matches(arena) && !data.Matches(full), "lobby data");
        data.Data["team"] = "red";
        Check(!data.Matches(arena), "every data entry must match");
        Console.WriteLine("PASS lobby filters: game, map, data, free slots and password");
    }

    private sealed class Canned(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
    }

    public static void HostileDirectoriesAreCutDown()
    {
        var entries = new List<string>
        {
            "{\"name\":\"Bad\\u202e\\u0007name" + new string('x', 300) + "\",\"address\":\"1.2.3.4\",\"port\":27015,\"members\":-5,\"max_members\":4,\"map\":\"m\\n\",\"game\":\"g\",\"data\":{\"k\\u0007\":\"v\\u001b\"}}",
            "{\"name\":\"no port\",\"address\":\"1.2.3.4\",\"port\":0}",
            "{\"name\":\"no address\",\"address\":\"\",\"port\":27015}",
            "{\"name\":\"bad transport\",\"address\":\"1.2.3.4\",\"port\":27015,\"transport\":77}",
        };
        for (int i = 0; i < 700; i++)
            entries.Add($"{{\"name\":\"n{i}\",\"address\":\"1.2.3.4\",\"port\":{1000 + i}}}");
        using var client = new LobbyDirectoryClient("http://directory.invalid", new Canned("{\"lobbies\":[" + string.Join(',', entries) + "]}"));
        var lobbies = client.QueryAsync(null, 2).GetAwaiter().GetResult();
        Check(lobbies.Count == LobbyDirectoryClient.MaxLobbies - 3, $"at most {LobbyDirectoryClient.MaxLobbies} entries are read and invalid ones skipped: {lobbies.Count}");
        var bad = lobbies[0];
        Check(bad.Name.Length == 64 && bad.Name.StartsWith("Badname", StringComparison.Ordinal) && bad.Members == 0 && bad.Map == "m" && bad.Data.Single().Key == "k" && bad.Data["k"] == "v" && bad.Game == "g",
            $"text is cut and cleaned of control and bidi characters: '{bad.Name}' {bad.Members} '{bad.Map}'");
        Check(lobbies.All(l => l.Name != "no port" && l.Name != "no address" && l.Name != "bad transport"), "entries that cannot be joined are skipped");
        Check(Throws(() => new LobbyDirectoryClient("ftp://x")) && Throws(() => new LobbyDirectoryClient("nonsense")), "only http and https URLs are accepted");
        Console.WriteLine("PASS a directory reply is bounded, cleaned and validated");
    }

    private static bool Throws(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    internal static void ClientListsFiltersAndRemoves(ReferenceServer server)
    {
        using var client = new LobbyDirectoryClient(server.Url);
        var arena = client.RegisterAsync(Listing("Arena", members: 3, data: ("mode", "ctf"))).GetAwaiter().GetResult();
        var castle = client.RegisterAsync(Listing("Castle", map: "res://castle.tscn", members: 8)).GetAwaiter().GetResult();
        client.RegisterAsync(Listing("Other", game: "other")).GetAwaiter().GetResult();
        Check(arena.Ttl == 3 && arena.Token.Length > 0, "the directory says how long an entry lives");

        var all = client.QueryAsync(null, 2).GetAwaiter().GetResult();
        Check(all.Select(l => l.Name).SequenceEqual(new[] { "Castle", "Arena", "Other" }) && all.All(l => l.Address == "127.0.0.1" && l.Port == 27015), $"all lobbies, fullest first: {string.Join(",", all.Select(l => l.Name))}");
        Check(all[1].Game == "demo" && all[1].Map == "res://a.tscn" && all[1].Data["mode"] == "ctf" && all[1].MaxMembers == 8 && all[1].ConnectTarget == "127.0.0.1:27015", "an entry carries what was registered");

        var game = client.QueryAsync(new LobbyFilter { Game = "demo" }, 2).GetAwaiter().GetResult();
        Check(game.Select(l => l.Name).SequenceEqual(new[] { "Castle", "Arena" }), "filter by game");
        var map = client.QueryAsync(new LobbyFilter { Game = "demo", Map = "res://castle.tscn" }, 2).GetAwaiter().GetResult();
        Check(map.Select(l => l.Name).SequenceEqual(new[] { "Castle" }), "filter by game and map");
        var withData = new LobbyFilter();
        withData.Data["mode"] = "ctf";
        Check(client.QueryAsync(withData, 2).GetAwaiter().GetResult().Select(l => l.Name).SequenceEqual(new[] { "Arena" }), "filter by lobby data");
        Check(client.QueryAsync(new LobbyFilter { HideFull = true }, 2).GetAwaiter().GetResult().Select(l => l.Name).SequenceEqual(new[] { "Arena", "Other" }), "hide full");

        client.UpdateAsync(arena, Listing("Arena", members: 8, max: 16)).GetAwaiter().GetResult();
        Check(client.QueryAsync(new LobbyFilter { Game = "demo" }, 2).GetAwaiter().GetResult()[0].Members == 8, "an update replaces the numbers");
        Check(Throws(arena with { Token = "wrong" }, token => client.UpdateAsync(token, Listing("Arena")).GetAwaiter().GetResult()), "an update needs the token");
        client.RemoveAsync(arena).GetAwaiter().GetResult();
        client.RemoveAsync(castle).GetAwaiter().GetResult();
        Check(client.QueryAsync(new LobbyFilter { Game = "demo" }, 2).GetAwaiter().GetResult().Count == 0, "removed lobbies are gone");
        Console.WriteLine("PASS lobby directory client: register, filtered queries, update, token, remove");
    }

    private static bool Throws(LobbyRegistration registration, Action<LobbyRegistration> action)
    {
        try
        {
            action(registration);
            return false;
        }
        catch (HttpRequestException)
        {
            return true;
        }
    }

    private static List<LobbyInformation> Query(LobbyDirectoryClient client, LobbyFilter filter) => client.QueryAsync(filter, 2).GetAwaiter().GetResult().ToList();

    internal static void PublisherKeepsALobbyListed(ReferenceServer server)
    {
        using var client = new LobbyDirectoryClient(server.Url);
        var filter = new LobbyFilter { Game = "publisher" };
        int members = 2;
        var logs = new List<string>();
        var publisher = new DirectoryPublisher(server.Url, () => Listing("Published", game: "publisher", members: members), logs.Add);
        // A lobby that registers once and never refreshes expires after the 3 s lifetime; the published one is refreshed every second.
        var silent = client.RegisterAsync(Listing("Silent", game: "publisher")).GetAwaiter().GetResult();
        var clock = Stopwatch.StartNew();
        double Wait(Func<bool> condition, double seconds)
        {
            var deadline = clock.Elapsed.TotalSeconds + seconds;
            while (!condition() && clock.Elapsed.TotalSeconds < deadline)
            {
                publisher.Tick(clock.Elapsed.TotalSeconds);
                Thread.Sleep(50);
            }
            return clock.Elapsed.TotalSeconds;
        }
        Wait(() => Query(client, filter).Any(l => l.Name == "Published"), 3);
        Check(publisher.IsListed && Query(client, filter).Any(l => l.Name == "Published" && l.Members == 2), $"the lobby is registered ({string.Join("; ", logs)})");
        members = 5;
        Wait(() => Query(client, filter).Any(l => l.Name == "Published" && l.Members == 5), 3);
        Check(Query(client, filter).Any(l => l.Name == "Published" && l.Members == 5), "a refresh carries the current numbers");
        Wait(() => false, 4.5);
        var names = Query(client, filter).Select(l => l.Name).ToList();
        Check(names.SequenceEqual(new[] { "Published" }), $"it stays listed past the lifetime while the silent one expires: {string.Join(",", names)}");
        publisher.Dispose();
        Wait(() => Query(client, filter).Count == 0, 3);
        Check(Query(client, filter).Count == 0, "stopping the publisher removes the lobby");
        Check(logs.Count == 0, $"no errors were logged: {string.Join("; ", logs)}");

        // A directory that is down is only logged, and the lobby is registered once it is back.
        var down = new List<string>();
        using var unreachable = new DirectoryPublisher("http://127.0.0.1:1", () => Listing("Never"), down.Add);
        unreachable.Tick(0);
        var until = Stopwatch.StartNew();
        while (down.Count == 0 && until.Elapsed.TotalSeconds < 5)
            Thread.Sleep(20);
        Check(down.Count == 1 && !unreachable.IsListed, $"an unreachable directory is logged: {string.Join("; ", down)}");
        // Disposed while the first registration is still on its way: the entry must not stay listed.
        var racing = new DirectoryPublisher(server.Url, () => Listing("Racing", game: "race"), logs.Add);
        racing.Tick(0);
        racing.Dispose();
        var raceFilter = new LobbyFilter { Game = "race" };
        var raceClock = Stopwatch.StartNew();
        while (raceClock.Elapsed.TotalSeconds < 1)
            Thread.Sleep(20);
        Check(Query(client, raceFilter).Count == 0 && logs.Count == 0, $"a publisher disposed during registration leaves nothing listed: {string.Join("; ", logs)}");
        Console.WriteLine("PASS lobby directory publisher: registers, refreshes, outlives the lifetime, removes, tolerates a dead directory");
    }

    internal static void NetworkingListsAndFindsLobbies(ReferenceServer server)
    {
        var clock = new TestClock();
        var world = new TestWorld(clock, "directory");
        var network = new LoopbackNetwork();
        NetworkBackend.EnsureEngineHooks();
        NetworkBackend.World = world;
        NetworkBackend.TransportFactory = network;
        Networking.LobbyDirectory = server.Url;
        try
        {
            Networking.CreateLobby(new LobbyConfig { Name = "Static lobby", Port = 7100, Game = "static-game", MaxPlayers = 6, Password = "secret" });
            using var client = new LobbyDirectoryClient(server.Url);
            var deadline = Stopwatch.StartNew();
            while (deadline.Elapsed.TotalSeconds < 5 && Query(client, new LobbyFilter { Game = "static-game" }).Count == 0)
            {
                Networking.Tick();
                Thread.Sleep(20);
            }
            var listed = Query(client, new LobbyFilter { Game = "static-game" }).SingleOrDefault();
            Check(listed is { Name: "Static lobby", Port: 7100, MaxMembers: 6, HasPassword: true, Members: 1 }, $"a hosted lobby lists itself: {listed}");

            var found = Networking.QueryLobbies(new LobbyFilter { Game = "static-game" }, 2).GetAwaiter().GetResult();
            Check(found.Count == 1 && found[0].Name == "Static lobby" && found[0].ConnectTarget == "127.0.0.1:7100", "QueryLobbies finds it through the directory");
            Check(Networking.QueryLobbies(new LobbyFilter { Game = "another" }, 2).GetAwaiter().GetResult().Count == 0, "and the game filter leaves other games out");
            Check(Networking.QueryLobbies(new LobbyFilter { Game = "static-game", HidePasswordProtected = true }, 2).GetAwaiter().GetResult().Count == 0, "and so does the password filter");

            Networking.Disconnect();
            deadline.Restart();
            while (deadline.Elapsed.TotalSeconds < 5 && Query(client, new LobbyFilter { Game = "static-game" }).Count > 0)
                Thread.Sleep(20);
            Check(Query(client, new LobbyFilter { Game = "static-game" }).Count == 0, "disconnecting takes the lobby off the list");

            Networking.LobbyDirectory = "http://127.0.0.1:1";
            Check(Networking.QueryLobbies(new LobbyFilter(), 1).GetAwaiter().GetResult().Count == 0, "a dead directory only leaves its lobbies out");

            // Hidden and invite-only lobbies are not listed.
            Networking.LobbyDirectory = server.Url;
            Networking.CreateLobby(new LobbyConfig { Name = "Hidden", Port = 7100, Game = "static-game", Hidden = true });
            for (int i = 0; i < 40; i++)
            {
                Networking.Tick();
                Thread.Sleep(20);
            }
            Check(Query(client, new LobbyFilter { Game = "static-game" }).Count == 0, "a hidden lobby is not listed");
        }
        finally
        {
            Networking.Disconnect();
            Networking.LobbyDirectory = null;
            NetworkBackend.World = null;
            NetworkBackend.TransportFactory = null;
        }
        Console.WriteLine("PASS Networking.LobbyDirectory lists hosted lobbies and QueryLobbies(filter) finds them");
    }
}
