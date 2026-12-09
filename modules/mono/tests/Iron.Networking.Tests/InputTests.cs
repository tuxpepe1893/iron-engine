using Iron.Networking;

namespace Iron.Networking.Tests;

/// <summary>Per-machine held actions, looked up by the local connection's name.</summary>
public sealed class FakeInput : INetworkInput
{
    private readonly Dictionary<string, HashSet<string>> _held = new();

    public void Hold(string machine, string action)
    {
        if (!_held.TryGetValue(machine, out var set))
            _held[machine] = set = new HashSet<string>();
        set.Add(action);
    }

    public void Release(string machine, string action)
    {
        if (_held.TryGetValue(machine, out var set))
            set.Remove(action);
    }

    public bool IsDown(string action) => _held.TryGetValue(Connection.Local.Name, out var set) && set.Contains(action);

    public bool IsPressed(string action) => false;

    public bool IsReleased(string action) => false;

    /// <summary>View direction per machine name.</summary>
    public Dictionary<string, System.Numerics.Vector3> Aim { get; } = new();

    /// <summary>Mouse movement per machine name, handed out once.</summary>
    public Dictionary<string, System.Numerics.Vector2> Mouse { get; } = new();

    public System.Numerics.Vector3? AimAngles => Aim.TryGetValue(Connection.Local.Name, out var aim) ? aim : null;

    public System.Numerics.Vector2 TakeMouseDelta()
    {
        if (!Mouse.Remove(Connection.Local.Name, out var delta))
            return default;
        return delta;
    }
}

internal static partial class SessionTests
{
    public static void UserCommandsReplicateInput()
    {
        var input = new FakeInput();
        bool fixedStep = false;
        NetworkBackend.Input = input;
        NetworkBackend.IsFixedUpdate = () => fixedStep;
        Networking.InputActions = new[] { "jump", "fire", "left" };
        try
        {
            var lan = new Lan();
            var host = lan.Host();
            var a = lan.Join("alice");
            var b = lan.Join("bob");
            var alice = host.Run(() => Connection.All.First(c => c.Name == "alice"));
            var bob = host.Run(() => Connection.All.First(c => c.Name == "bob"));

            // Count, step by step, how often the host sees an edge in each context.
            (int Down, int Pressed, int Released, int FixedPressed, int FixedReleased) Watch(Connection who, string action, double seconds, Action? afterFirstStep = null)
            {
                int down = 0, pressed = 0, released = 0, fixedPressed = 0, fixedReleased = 0;
                int steps = (int)Math.Ceiling(seconds * 60);
                for (int i = 0; i < steps; i++)
                {
                    lan.Step();
                    if (i == 0)
                        afterFirstStep?.Invoke();
                    host.Run(() =>
                    {
                        fixedStep = false;
                        if (who.Down(action)) down++;
                        if (who.Pressed(action)) pressed++;
                        if (who.Released(action)) released++;
                        fixedStep = true;
                        if (who.Pressed(action)) fixedPressed++;
                        if (who.Released(action)) fixedReleased++;
                        fixedStep = false;
                    });
                }
                return (down, pressed, released, fixedPressed, fixedReleased);
            }

            input.Hold("alice", "jump");
            var held = Watch(alice, "jump", 0.5);
            Check(held.Down > 0 && host.Run(() => alice.Down("jump")), "the host sees a client's held action");
            Check(held.Pressed == 1 && held.FixedPressed == 1 && held.Released == 0, $"one press per context: {held}");
            Check(!host.Run(() => bob.Down("jump")) && !host.Run(() => alice.Down("fire")), "input is per connection and per action");
            uint first = host.Run(() => alice.LastUserCommand.CommandNumber);
            Check(first > 0, "the host records the latest command number");

            input.Release("alice", "jump");
            var released = Watch(alice, "jump", 0.5);
            Check(!host.Run(() => alice.Down("jump")) && released.Released == 1 && released.FixedReleased == 1 && released.Pressed == 0, $"one release per context: {released}");
            Check(host.Run(() => alice.LastUserCommand.CommandNumber) > first, "command numbers increase");

            // A tap shorter than a network tick still reaches the host as a press and a release.
            input.Hold("bob", "fire");
            var tap = Watch(bob, "fire", 0.5, () => input.Release("bob", "fire"));
            Check(tap.Pressed == 1 && tap.Released == 1, $"taps between network ticks are not lost: {tap}");

            // Lost packets lose no edges: every packet repeats the latest commands.
            lan.Network.UnreliableLoss = 0.5;
            input.Hold("alice", "left");
            var lossy = Watch(alice, "left", 1.0);
            input.Release("alice", "left");
            var lossyRelease = Watch(alice, "left", 1.0);
            lan.Network.UnreliableLoss = 0;
            Check(lossy.Pressed == 1 && lossyRelease.Released == 1 && !host.Run(() => alice.Down("left")), $"edges survive packet loss: {lossy} {lossyRelease}");

            // Local input is read directly; clients do not know other machines' input; unknown actions are never down.
            input.Hold("host", "jump");
            lan.Pump(0.2);
            Check(host.Run(() => Connection.Local.Down("jump")), "the local connection reads local input");
            Check(!a.Run(() => Connection.Host!.Down("jump")), "clients do not see the host's input");
            Check(!host.Run(() => alice.Down("nope")) && !host.Run(() => alice.Down("")), "unknown actions are not down");

            // Stale and duplicate commands are ignored, including across wrap-around.
            var state = new InputState();
            state.Apply(new UserCommand(uint.MaxValue, 1));
            state.Apply(new UserCommand(1, 3));
            state.Apply(new UserCommand(uint.MaxValue - 1, 0));
            state.Apply(new UserCommand(1, 0));
            Check(state.Actions == 3 && state.Last.CommandNumber == 1, "commands are ordered with wrap-around and duplicates dropped");

            // Mouse movement from several commands between two host frames adds up; a duplicate adds nothing; taking clears.
            var mouse = new InputState();
            mouse.Apply(new UserCommand(1, 0) { MouseDelta = new System.Numerics.Vector2(1, 2), MouseWheel = new System.Numerics.Vector2(0, 1) });
            mouse.Apply(new UserCommand(2, 0) { MouseDelta = new System.Numerics.Vector2(3, -1) });
            mouse.Apply(new UserCommand(2, 0) { MouseDelta = new System.Numerics.Vector2(3, -1) });
            Check(mouse.PendingMouseDelta == new System.Numerics.Vector2(4, 1) && mouse.PendingMouseWheel == new System.Numerics.Vector2(0, 1), "mouse movement of several commands accumulates and duplicates add none");
            Check(mouse.TakeMouseDelta() == new System.Numerics.Vector2(4, 1) && mouse.TakeMouseDelta() == default, "taking mouse movement clears it");

            bool threw = false;
            try
            {
                Networking.InputActions = Enumerable.Range(0, 65).Select(i => "a" + i).ToArray();
            }
            catch (ArgumentException)
            {
                threw = true;
            }
            Check(threw, "more than 64 actions are rejected");
        }
        finally
        {
            NetworkBackend.Input = null;
            NetworkBackend.IsFixedUpdate = null;
            Networking.InputActions = null;
        }
        Pass("Connection.Down/Pressed/Released: user commands replicate client input to the host per context, with taps, loss and wrap-around");
    }
}
