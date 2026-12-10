using Godot;
using System;

// The running game: loads a texture, a material and a scene, keeps them (and an instance of the scene), and prints what they hold.
public partial class AssetProbe : Node
{
    private Texture2D _texture = null!;
    private StandardMaterial3D _material = null!;
    private PackedScene _scene = null!;
    private Node _instance = null!;
    private double _elapsed;

    public override void _Ready()
    {
        _texture = GD.Load<Texture2D>("res://tex.png");
        _material = GD.Load<StandardMaterial3D>("res://mat.tres");
        _scene = GD.Load<PackedScene>("res://thing.tscn");
        _instance = _scene.Instantiate();
        AddChild(_instance);
        Print($"HRA_PID {System.Environment.ProcessId}");
    }

    public override void _Process(double delta)
    {
        _elapsed += delta;
        if (_elapsed < 0.2) return;
        _elapsed = 0;
        // What a new instantiation of the scene holds now, and what the instance made at start holds.
        var fresh = _scene.Instantiate();
        var freshName = fresh.Name;
        fresh.Free();
        Print($"HRA_STATE tex={_texture.GetWidth()}x{_texture.GetHeight()} texid={_texture.GetInstanceId()} mat={_material.AlbedoColor.ToHtml()} matid={_material.GetInstanceId()} scene={freshName} instance={_instance.Name} instanceid={_instance.GetInstanceId()}");
    }

    private static void Print(string line)
    {
        GD.Print(line);
        Console.Out.Flush();
    }
}
