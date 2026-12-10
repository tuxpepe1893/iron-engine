using Iron.Networking;

namespace Iron.Networking.Tests;

/// <summary>Text chat: sending, receiving, history, limits, filter and notices.</summary>
internal static partial class SessionTests
{
    public static void RunChat()
    {
        ChatDeliversAndLimits();
        ChatFilterAndNotices();
        ChatCleansNamesAndCuts();
    }

    private static List<ChatEntry> Chats(Machine machine) => machine.Run(() => Chat.History.ToList());

    private static void ChatSay(Machine machine, string text) => machine.Run(() => Chat.Say(text));

    private static void ResetChat()
    {
        Chat.Enabled = true;
        Chat.MaxMessageLength = 256;
        Chat.RateLimit = 0.66;
        Chat.HistoryLimit = 100;
        Chat.Filter = null;
    }

    public static void ChatDeliversAndLimits()
    {
        var lan = new Lan();
        var host = lan.Host();
        var alice = lan.Join("alice");
        var bob = lan.Join("bob");
        try
        {
            lan.Pump(0.2);
            ChatSay(alice, "hello  world");
            lan.Pump(0.2);
            foreach (var machine in new[] { host, alice, bob })
                Check(Chats(machine).Any(e => e.Text == "hello  world" && e.SenderName == "alice" && !e.IsNotice), $"{machine.Name} received alice's message");
            var received = new List<string>();
            void Handler(ChatEntry e) => received.Add(e.Text);
            Chat.Received += Handler;
            try
            {
                ChatSay(bob, "from bob");
                lan.Pump(0.2);
            }
            finally
            {
                Chat.Received -= Handler;
            }
            Check(received.Count(t => t == "from bob") == 3, "the Received event fires once on each of the three machines");

            // The host drops a second message that comes too soon, and accepts it later.
            ChatSay(alice, "too soon");
            lan.Pump(0.1);
            Check(!Chats(host).Any(e => e.Text == "too soon"), "a message within the rate limit is dropped by the host");
            lan.Pump(0.7);
            ChatSay(alice, "in time");
            lan.Pump(0.2);
            Check(Chats(bob).Any(e => e.Text == "in time"), "a message after the rate limit goes through");

            // Sanitizing and the length limit are applied by the host, whatever the sender's client did.
            Chat.MaxMessageLength = 10;
            lan.Pump(1.0);
            ChatSay(bob, "\u202Eabc\u0007\u200Bdefghijklmnop");
            lan.Pump(0.2);
            Check(Chats(host).Any(e => e.Text == "abcdefghij"), "control and bidirectional characters are stripped and the text cut to the limit: " + string.Join("|", Chats(host).Select(e => e.Text)));
            int before = Chats(host).Count;
            ChatSay(alice, "  \u200B \t ");
            lan.Pump(0.2);
            Check(Chats(host).Count == before, "a message with nothing visible left is dropped");

            // The host's own messages are checked the same way and history keeps the newest lines.
            Chat.HistoryLimit = 3;
            lan.Pump(1.0);
            for (int i = 0; i < 5; i++)
            {
                ChatSay(host, $"h{i}");
                lan.Pump(0.8);
            }
            Check(Chats(host).Select(e => e.Text).SequenceEqual(new[] { "h2", "h3", "h4" }), "history keeps only the newest lines");
            Chat.HistoryLimit = 100;

            // Off means nothing is sent or shown.
            Chat.Enabled = false;
            lan.Pump(1.0);
            ChatSay(alice, "muted");
            lan.Pump(0.2);
            Check(!Chats(host).Any(e => e.Text == "muted") && !Chats(alice).Any(e => e.Text == "muted"), "disabled chat drops messages");
        }
        finally
        {
            ResetChat();
        }
        Pass("chat: delivery to everyone, rate limit, sanitizing, length limit, history limit, disabled");
    }

    public static void ChatFilterAndNotices()
    {
        var lan = new Lan();
        var host = lan.Host();
        var alice = lan.Join("alice");
        try
        {
            Check(Chats(alice).Any(e => e.IsNotice && e.Text == "alice joined the game") && Chats(host).Any(e => e.IsNotice && e.Text == "alice joined the game"), "everyone sees who joined");
            Chat.Filter = e => e.Text.Contains("heck", StringComparison.Ordinal) ? null : e.Text.Replace("darn", "****", StringComparison.Ordinal);
            ChatSay(alice, "heck no");
            lan.Pump(0.8);
            ChatSay(alice, "well darn");
            lan.Pump(0.2);
            Check(!Chats(host).Any(e => e.Text == "heck no") && !Chats(alice).Any(e => e.Text == "heck no"), "the filter can drop a message");
            Check(Chats(alice).Any(e => e.Text == "well ****" && e.SenderName == "alice"), "the filter can change a message");
            Chat.Filter = null;
            var bob = lan.Join("bob");
            Check(Chats(alice).Any(e => e.IsNotice && e.Text == "bob joined the game") && Chats(bob).Any(e => e.Text == "bob joined the game"), "a later joiner is announced to the others and sees their own notice");
            bob.Run(() => bob.System.Disconnect());
            lan.Pump(0.3);
            Check(Chats(alice).Any(e => e.IsNotice && e.Text == "bob left the game"), "leaving is announced");

            host.Run(() => Chat.Broadcast("server restarting"));
            alice.Run(() => Chat.AddText("local only"));
            lan.Pump(0.2);
            Check(Chats(alice).Any(e => e.IsNotice && e.Text == "server restarting") && Chats(alice).Any(e => e.Text == "local only") && !Chats(host).Any(e => e.Text == "local only"), "Broadcast reaches everyone, AddText only this machine");
            host.Run(() => ServerConsole.Execute("say hello from the console"));
            lan.Pump(0.2);
            Check(Chats(alice).Any(e => e.IsNotice && e.Text == "hello from the console"), "the server console's say command sends a notice");
        }
        finally
        {
            ResetChat();
        }
        Pass("chat: filter hook, join and leave notices, server notices");
    }

    public static void ChatCleansNamesAndCuts()
    {
        var lan = new Lan();
        var host = lan.Host();
        var evil = lan.Join("ev\u202Eil\nname");
        var alice = lan.Join("alice");
        try
        {
            lan.Pump(0.2);
            Check(Chats(evil).Any(e => e.IsNotice && e.Text == "evilname joined the game"), "a joiner's name is cleaned in the join notice");
            ChatSay(evil, "hi");
            lan.Pump(0.2);
            Check(Chats(alice).Any(e => e.Text == "hi" && e.SenderName == "evilname"), "a sender's name is cleaned on chat lines");
            Check(!Chats(alice).Any(e => e.Text.Contains('\u202E') || e.SenderName.Contains('\u202E') || e.Text.Contains('\n')), "no bidi or control characters reach any history");
            // A cut that would land inside an emoji drops the whole emoji.
            ChatSay(alice, new string('a', 255) + "\U0001F600");
            lan.Pump(0.2);
            var line = Chats(host).Last(e => e.SenderName == "alice").Text;
            Check(line.Length == 255 && line.All(c => c == 'a'), $"a cut never leaves half a surrogate pair ({line.Length})");
        }
        finally
        {
            ResetChat();
        }
        Pass("chat: names and notices are cleaned, cuts keep surrogate pairs whole");
    }
}
