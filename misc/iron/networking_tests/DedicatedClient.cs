using System;
using Godot;
using Iron.Networking;

/// <summary>
/// Roles of the dedicated server test (<c>--suite dedicated-server</c>). <c>server</c> does nothing itself: the engine
/// was started with <c>--dedicated-server</c> and hosts the lobby. <c>dclient</c> joins it as <c>--name</c> with
/// <c>--password</c>, prints <c>NET_OK name joined</c> and <c>NET_LOG name ended: reason</c>, then quits.
/// </summary>
public partial class DedicatedClient : Node
{
    public string Name_ = "client";
    public string Target = "";
    private double _elapsed;
    private double _quitAt = -1;

    private static void Print(string line)
    {
        GD.Print(line);
        Console.Out.Flush();
    }

    public override void _Ready()
    {
        Networking.LocalName = Name_;
        Networking.Connected += () => Print($"NET_OK {Name_} joined");
        Networking.Disconnected += reason =>
        {
            Print($"NET_LOG {Name_} ended: {reason}");
            _quitAt = _elapsed + 0.3;
        };
        Networking.Connect(Target);
    }

    public override void _Process(double delta)
    {
        _elapsed += delta;
        if (_quitAt >= 0 && _elapsed >= _quitAt)
            GetTree().Quit(0);
        else if (_elapsed > 60)
            GetTree().Quit(1);
    }
}
