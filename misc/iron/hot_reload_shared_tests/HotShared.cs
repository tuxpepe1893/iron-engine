using Godot;
using System;
using System.Reflection;

// The running game: prints what code it runs, so the test can see which saves reached it.
public partial class HotShared : Node
{
    private double _elapsed;

    public override void _Ready()
    {
        Print($"HRS_READY pid={System.Environment.ProcessId}");
    }

    public override void _Process(double delta)
    {
        _elapsed += delta;
        if (_elapsed < 0.2) return;
        _elapsed = 0;
        Print($"HRS_STATE pid={System.Environment.ProcessId} version={Version()} fields={Fields()} mvid={typeof(HotShared).Module.ModuleVersionId:N} ctx={System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(HotShared).Assembly)?.Name}");
    }

    private static int Version() => 1;

    private static int Fields() => typeof(HotShared).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Length;

    private static void Print(string line)
    {
        GD.Print(line);
        Console.Out.Flush();
    }
}
