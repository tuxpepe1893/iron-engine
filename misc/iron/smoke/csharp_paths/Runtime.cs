using Godot;
using System;
using System.Linq;

public partial class Runtime : Node
{
    public override void _Ready()
    {
        var attribute = typeof(Runtime).GetCustomAttributes(typeof(ScriptPathAttribute), false).Cast<ScriptPathAttribute>().Single();
        if (attribute.Path != "res://Runtime.cs")
        {
            GD.PushError("Unexpected script path: " + attribute.Path);
            GetTree().Quit(1);
            return;
        }
        GD.Print("IRON_CSHARP_SYMLINK_PASS " + attribute.Path);
        GetTree().Quit();
    }
}
