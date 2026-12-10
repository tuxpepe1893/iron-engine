// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Systems/Chat/Chat.cs (Say, AddText, message sanitizing, length and rate limits, join and
//   leave notices)
// Adapted to Iron Engine: messages travel as typed network messages registered here, the filter is a delegate instead of
// a scene event, and the history is kept per network session.

using System.Text;

namespace Iron.Networking;

/// <summary>One line of <see cref="Chat"/>.</summary>
/// <param name="Text">The message, already sanitized and filtered.</param>
/// <param name="SenderId">The sender's connection id, or <see cref="Guid.Empty"/> for notices (joins, leaves, the server).</param>
/// <param name="SenderName">The sender's name when they said it; empty for notices.</param>
/// <param name="Time">When this machine received it, in seconds on the network clock.</param>
public sealed record ChatEntry(string Text, Guid SenderId, string SenderName, double Time)
{
    /// <summary>Whether this is a notice rather than something a player said.</summary>
    public bool IsNotice => SenderId == Guid.Empty;
}

/// <summary>Per session chat state: what this machine has seen and, on the host, when each player last spoke.</summary>
internal sealed class ChatState
{
    public readonly List<ChatEntry> History = new();
    public readonly Dictionary<Guid, double> LastSaid = new();
}

/// <summary>A player's message to the host.</summary>
internal sealed class ChatSay
{
    public string Message = "";
}

/// <summary>The host's message to every player.</summary>
internal sealed class ChatBroadcast
{
    public string Message = "";
    public Guid SenderId;
    public string SenderName = "";
}

/// <summary>
/// Text chat. <see cref="Say"/> sends to the host, which sanitizes the text, cuts it to <see cref="MaxMessageLength"/>,
/// drops it when the player talks faster than <see cref="RateLimit"/>, runs <see cref="Filter"/> and sends the result to
/// every player (the sender included). The host also announces players joining and leaving. Everyone keeps the last
/// <see cref="HistoryLimit"/> lines in <see cref="History"/> and gets <see cref="Received"/> for each.
/// </summary>
public static class Chat
{
    private static readonly ChatState Offline = new();

    /// <summary>Whether chat works. Messages are dropped while it is off (on the host that covers everyone's).</summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>The longest message; longer ones are cut. Default 256.</summary>
    public static int MaxMessageLength { get; set; } = 256;

    /// <summary>Seconds a player has to wait between messages; the host drops what comes sooner. Default 0.66, as in s&amp;box.</summary>
    public static double RateLimit { get; set; } = 0.66;

    /// <summary>How many lines <see cref="History"/> keeps. Default 100.</summary>
    public static int HistoryLimit { get; set; } = 100;

    /// <summary>
    /// Host side: called with each player's sanitized, length limited message and its sender before it is sent on.
    /// Return the text to send (it may be changed) or <c>null</c> to drop the message. Not called for notices.
    /// </summary>
    public static Func<ChatEntry, string?>? Filter { get; set; }

    /// <summary>A line arrived, or was added with <see cref="AddText"/>. Handlers run on the thread that polls the network.</summary>
    public static event Action<ChatEntry>? Received;

    private static ChatState State => NetworkSystem.Current?.ChatState ?? Offline;

    /// <summary>The lines this machine has seen in the current session, oldest first.</summary>
    public static IReadOnlyList<ChatEntry> History => State.History.ToArray();

    /// <summary>Forget the lines this machine has seen.</summary>
    public static void ClearHistory() => State.History.Clear();

    /// <summary>
    /// Say something to everyone. A client sends it to the host, which may drop or change it (see
    /// <see cref="Filter"/>); on the host it is checked the same way. Without a session it just appears locally.
    /// </summary>
    public static void Say(string message)
    {
        if (!Enabled)
            return;
        message = Clean(message);
        if (message.Length == 0)
            return;
        EnsureHandlers();
        if (!Networking.IsHost)
            Connection.Host?.SendMessage(new ChatSay { Message = message });
        else
            HostReceive(new ChatSay { Message = message }, Connection.Local);
    }

    /// <summary>Show a line on this machine only, without a sender.</summary>
    public static void AddText(string message)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(message))
            return;
        Add(new ChatEntry(message, Guid.Empty, "", Now()));
    }

    /// <summary>Host only: show a line without a sender to every player.</summary>
    public static void Broadcast(string message)
    {
        message = Clean(message);
        if (!Networking.IsHost || message.Length == 0)
            return;
        Send(new ChatBroadcast { Message = message });
    }

    internal static void AnnounceJoined(Connection player) => Broadcast($"{player.Name} joined the game");

    internal static void AnnounceLeft(Connection player)
    {
        State.LastSaid.Remove(player.Id);
        Broadcast($"{player.Name} left the game");
    }

    private static bool _registered;

    /// <summary>Called when a session starts, so a client can receive chat before it says anything.</summary>
    internal static void EnsureHandlers()
    {
        if (_registered)
            return;
        _registered = true;
        Networking.AddMessageHandler<ChatSay>(HostReceive);
        Networking.AddMessageHandler<ChatBroadcast>((m, from) =>
        {
            if (from.IsHost)
                Add(new ChatEntry(m.Message, m.SenderId, m.SenderName, Now()));
        });
    }

    private static void HostReceive(ChatSay message, Connection source)
    {
        if (!Enabled || !Networking.IsHost)
            return;
        var state = State;
        double now = Now();
        if (state.LastSaid.TryGetValue(source.Id, out double last) && now - last < RateLimit)
            return;
        string text = Clean(message.Message);
        if (text.Length == 0)
            return;
        state.LastSaid[source.Id] = now;
        if (Filter != null)
        {
            string? filtered = Filter(new ChatEntry(text, source.Id, source.Name, now));
            text = filtered == null ? "" : Clean(filtered);
            if (text.Length == 0)
                return;
        }
        Send(new ChatBroadcast { Message = text, SenderId = source.Id, SenderName = Clean(source.Name) });
    }

    // The host's copy is handled in place; the others get it as a message.
    private static void Send(ChatBroadcast broadcast)
    {
        foreach (var connection in Connection.All)
            if (!connection.IsHost && connection.IsActive)
                connection.SendMessage(broadcast);
        Add(new ChatEntry(broadcast.Message, broadcast.SenderId, broadcast.SenderName, Now()));
    }

    private static void Add(ChatEntry entry)
    {
        var history = State.History;
        history.Add(entry);
        if (history.Count > HistoryLimit)
            history.RemoveRange(0, history.Count - HistoryLimit);
        Received?.Invoke(entry);
    }

    private static double Now() => NetworkSystem.Current?.World.Now ?? Environment.TickCount64 / 1000.0;

    /// <summary>Drops control characters, zero-width and bidirectional overrides and line separators, trims, and cuts to <see cref="MaxMessageLength"/>.</summary>
    private static string Clean(string? message)
    {
        if (string.IsNullOrEmpty(message))
            return "";
        var text = new StringBuilder(message.Length);
        foreach (char c in message)
        {
            if (char.IsControl(c) || c is >= '\u200B' and <= '\u200F' or >= '\u202A' and <= '\u202E' or '\u2028' or '\u2029' or '\uFEFF')
                continue;
            text.Append(c);
        }
        string clean = text.ToString().Trim();
        if (clean.Length <= MaxMessageLength)
            return clean;
        // Never cut a surrogate pair in half.
        int end = char.IsHighSurrogate(clean[MaxMessageLength - 1]) ? MaxMessageLength - 1 : MaxMessageLength;
        return clean[..end];
    }
}
