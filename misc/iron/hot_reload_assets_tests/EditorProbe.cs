using Godot;
using System;
using System.IO;

// Runs inside the editor (tool script): starts the project the way the Play button does, then does what the test asks for through
// trigger files, the way a developer would: reimport a texture, save a material, let the editor find a changed scene.
[Tool]
public partial class EditorProbe : Node
{
    private double _wait;
    private bool _started;
    private Resource? _material;
    private Resource? _scene;

    public override void _Process(double delta)
    {
        if (!Engine.IsEditorHint()) return;
        _wait += delta;
        if (!_started)
        {
            if (_wait < 3.0) return;
            _started = true;
            // Loaded in the editor, so it saves them and notices when they change on disk.
            _material = ResourceLoader.Load("res://mat.tres");
            _scene = ResourceLoader.Load("res://thing.tscn");
            EditorInterface.Singleton.PlayMainScene();
            Print("HRA_EDITOR_PLAY");
            return;
        }
        var root = ProjectSettings.GlobalizePath("res://");
        foreach (var name in new[] { "reimport", "save", "scan" })
        {
            var trigger = Path.Combine(root, "trigger-" + name);
            if (!File.Exists(trigger)) continue;
            File.Delete(trigger);
            var files = EditorInterface.Singleton.GetResourceFilesystem();
            if (name == "reimport") files.ReimportFiles(new[] { "res://tex.png" });
            else if (name == "save")
            {
                ((StandardMaterial3D)_material!).AlbedoColor = new Color(1, 0, 0);
                ResourceSaver.Save(_material!);
            }
            else files.ScanSources();
            Print("HRA_EDITOR_DID " + name);
        }
    }

    private static void Print(string line)
    {
        GD.Print(line);
        Console.Out.Flush();
    }
}
