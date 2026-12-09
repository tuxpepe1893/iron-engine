using Godot;
using System;

// Runs inside the editor (tool script): starts the project the way the Play button does, so the game is a debug session of this editor.
[Tool]
public partial class EditorProbe : Node
{
    private double _wait;
    private bool _started;

    public override void _Process(double delta)
    {
        if (_started || !Engine.IsEditorHint()) return;
        _wait += delta;
        if (_wait < 3.0) return;
        _started = true;
        EditorInterface.Singleton.PlayMainScene();
        GD.Print($"HRS_EDITOR_PLAY pid={System.Environment.ProcessId}");
        Console.Out.Flush();
    }
}
