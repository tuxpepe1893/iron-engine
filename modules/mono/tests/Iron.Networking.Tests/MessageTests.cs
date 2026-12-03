using Iron.Networking;

namespace Iron.Networking.Tests;

/// <summary>A class message encoded member by member (field and property).</summary>
public sealed class ChatMessage
{
    public string? Text;
    public int Channel { get; set; }
    public List<int> Tags { get; set; } = new();
}

/// <summary>A positional record without a parameterless constructor.</summary>
public sealed record ScoreQuery(string Player);

/// <summary>A response record.</summary>
public sealed record ScoreReply(string Player, int Score);

/// <summary>A struct message.</summary>
public record struct Beep(int Value, float Pitch);

/// <summary>A request nobody answers.</summary>
public sealed class Unanswered
{
    public int Value;
}

/// <summary>Never registered: found on receipt by scanning generator-built assemblies.</summary>
public sealed class DiscoveredMessage
{
    public int Value;
}

/// <summary>A request answered asynchronously.</summary>
public sealed class SlowQuery
{
    public int Value;
}

internal static partial class SessionTests
{
    public static void TypedMessagesAndRequests()
    {
        var log = new List<string>();
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var b = lan.Join("bob");
        Connection Of(Machine on, string name) => on.Run(() => Connection.All.First(c => c.Name == name));

        using var chat = Networking.AddMessageHandler<ChatMessage>((m, from, request) =>
            log.Add($"chat:{m.Text}:{m.Channel}:{string.Join(",", m.Tags)}@{Connection.Local.Name} from {from.Name} req={request != Guid.Empty}"));
        using var beep = Networking.AddMessageHandler<Beep>((m, from) => log.Add($"beep:{m.Value}:{m.Pitch}@{Connection.Local.Name} from {from.Name}"));
        using var scores = Networking.AddRequestHandler<ScoreQuery, ScoreReply>((q, from) => new ScoreReply(q.Player, q.Player.Length * 10 + (Connection.Local.IsHost ? 1 : 2)));

        // Client to host, host to client, client to client through the host, and to the local connection.
        a.Run(() => Connection.Host!.SendMessage(new ChatMessage { Text = "hi", Channel = 2, Tags = { 1, 2 } }));
        host.Run(() => Of(host, "bob").SendMessage(new ChatMessage { Text = "yo", Channel = 3 }));
        a.Run(() => Of(a, "bob").SendMessage(new ChatMessage { Text = "psst", Channel = 4 }));
        b.Run(() => Connection.Local.SendMessage(new Beep(7, 0.5f)));
        Check(log.Contains("beep:7:0.5@bob from bob"), "a message to the local connection is handled immediately");
        lan.Pump(0.2);
        Check(log.Contains("chat:hi:2:1,2@host from alice req=False"), $"client to host: {string.Join(";", log)}");
        Check(log.Contains("chat:yo:3:@bob from host req=False"), "host to client");
        Check(log.Contains("chat:psst:4:@bob from alice req=False"), "client to client is relayed by the host with the real sender");
        Check(!log.Any(l => l.StartsWith("chat:psst") && !l.Contains("@bob")), "relayed messages only reach their target");

        // Unreliable delivery still arrives on a lossless network.
        a.Run(() => Of(a, "bob").SendMessage(new Beep(9, 1f), NetFlags.Unreliable));
        lan.Pump(0.2);
        Check(log.Contains("beep:9:1@bob from alice"), "unreliable messages are delivered and relayed");

        // Typed and untyped requests, to the host and to another client.
        var typed = a.Run(() => Connection.Host!.SendRequest<ScoreQuery, ScoreReply>(new ScoreQuery("alice")));
        var untyped = host.Run(() => Of(host, "bob").SendRequest(new ScoreQuery("bob")));
        var relayed = a.Run(() => Of(a, "bob").SendRequest<ScoreQuery, ScoreReply>(new ScoreQuery("carol")));
        var local = host.Run(() => Connection.Local.SendRequest<ScoreQuery, ScoreReply>(new ScoreQuery("me")));
        SettleTasks(lan, () => local.IsCompleted);
        Check(local.IsCompletedSuccessfully && local.Result.Score == 21, "a request to the local connection is answered immediately");
        SettleTasks(lan, () => typed.IsCompleted && untyped.IsCompleted && relayed.IsCompleted);
        Check(typed.IsCompletedSuccessfully && typed.Result == new ScoreReply("alice", 51), $"typed request answered by the host: {typed.Status} {typed.Exception?.InnerException?.Message} {(typed.IsCompletedSuccessfully ? typed.Result : null)}");
        Check(untyped.IsCompletedSuccessfully && untyped.Result is ScoreReply { Player: "bob", Score: 32 }, "untyped request returns the response object");
        Check(relayed.IsCompletedSuccessfully && relayed.Result == new ScoreReply("carol", 52), "client to client requests are relayed both ways");

        // Asynchronous request handlers answer when their task completes.
        var gate = new TaskCompletionSource<ScoreReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var slow = Networking.AddRequestHandler<SlowQuery, ScoreReply>((q, from) => gate.Task);
        var waiting = b.Run(() => Connection.Host!.SendRequest<SlowQuery, ScoreReply>(new SlowQuery { Value = 1 }));
        lan.Pump(0.3);
        Check(!waiting.IsCompleted, "the response waits for the async handler");
        gate.SetResult(new ScoreReply("slow", 99));
        SettleTasks(lan, () => waiting.IsCompleted);
        Check(waiting.IsCompletedSuccessfully && waiting.Result.Score == 99, "async request handlers respond when they finish");

        // Requests time out, and fail when the target leaves.
        Networking.RequestTimeout = 1;
        try
        {
            var unanswered = a.Run(() => Connection.Host!.SendRequest(new Unanswered { Value = 1 }));
            lan.Pump(0.5);
            Check(!unanswered.IsCompleted, "requests wait up to the timeout");
            lan.Pump(0.7);
            Check(unanswered.IsFaulted && unanswered.Exception!.InnerException is TimeoutException, "unanswered requests time out");
            Check(host.World.Logs.Any(l => l.Contains("Unhandled message type") && l.Contains(nameof(Unanswered))), "messages without a handler are reported");
        }
        finally
        {
            Networking.RequestTimeout = 30;
        }
        var toBob = host.Run(() => Of(host, "bob").SendRequest(new Unanswered { Value = 2 }));
        b.Run(() => b.System.Disconnect());
        lan.Pump(0.3);
        Check(toBob.IsFaulted && toBob.Exception!.InnerException is OperationCanceledException, "requests fail when their target leaves");
        var orphan = a.Run(() => Connection.Host!.SendRequest(new Unanswered { Value = 3 }));
        a.Run(() => a.System.Shutdown("test"));
        Check(orphan.IsFaulted && orphan.Exception!.InnerException is OperationCanceledException, "requests fail when the session ends");

        // Removing a handler stops it; sending without a session throws.
        chat.Dispose();
        int before = log.Count;
        host.Run(() => Connection.Local.SendMessage(new ChatMessage { Text = "gone" }));
        Check(log.Count == before, "disposed handlers no longer run");
        bool threw = false;
        try
        {
            a.Run(() => Connection.Local.SendMessage(new Beep(1, 1)));
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }
        Check(threw, "sending without a session throws");
        Check(Networking.AddMessageHandler<Beep>((_, _) => { }) is { } extra && Dispose(extra), "handlers can be added and removed repeatedly");
        Pass("Connection.SendMessage/SendRequest: typed messages, relay through the host, typed and async responses, timeouts and cancellation");
    }

    /// <summary>Typed requests and async handlers continue on the thread pool, so give them wall-clock time.</summary>
    private static void SettleTasks(Lan lan, Func<bool> done)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!done() && watch.Elapsed.TotalSeconds < 5)
        {
            lan.Step();
            Thread.Sleep(1);
        }
    }

    private static bool Dispose(IDisposable disposable)
    {
        disposable.Dispose();
        return true;
    }

    public static void MessageCodecRejectsUnsupportedTypes()
    {
        bool threw = false;
        try
        {
            Networking.RegisterMessageType<Action>();
        }
        catch (NotSupportedException)
        {
            threw = true;
        }
        Check(threw, "abstract or unsupported message types are rejected");
        var type = NetworkMessages.Get(typeof(ScoreReply));
        var w = new NetWriter();
        type.Write(w, new ScoreReply("x", 3));
        var bytes = w.ToArray();
        Check(type.Read(new NetReader(bytes)) is ScoreReply { Player: "x", Score: 3 }, "records round-trip without a parameterless constructor");
        threw = false;
        try
        {
            type.Read(new NetReader(bytes, 0, bytes.Length - 2));
        }
        catch (NetReadException)
        {
            threw = true;
        }
        Check(threw, "truncated messages are rejected");
        Check(NetworkMessages.Find(NetworkMessages.IdOf(typeof(DiscoveredMessage)))?.Type == typeof(DiscoveredMessage), "message types in generator-built assemblies are found on receipt");
        Check(NetworkMessages.Find(12345) == null, "unknown message ids are not resolved");
        Pass("message codec: records, structs, classes; unsupported and truncated messages rejected");
    }
}
