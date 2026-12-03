using System;
using Godot;
using Iron.Networking;

namespace ModernSyntax;

// C# 14 extension block in a file that also declares a [GlobalClass] script.
public static class StringExtensions
{
    extension(string text)
    {
        public bool IsBlank => string.IsNullOrWhiteSpace(text);

        public string Twice() => text + text;
    }

    extension<T>(T[] items)
    {
        public int Count => items.Length;
    }
}

[GlobalClass]
public partial class ModernNode : Node
{
    // The `field` keyword in an exported property.
    [Export]
    public int Health
    {
        get;
        set => field = Math.Clamp(value, 0, 100);
    } = 100;

    [Export]
    public string Title
    {
        get => field ??= "untitled";
        set => field = value;
    }

    // A partial property; the attribute is on the defining declaration.
    [Export]
    public partial string Label { get; set; }

    public partial string Label
    {
        get => field ?? "label";
        set => field = value;
    }

    [Export]
    public Node? Target { get; set; }

    [Signal]
    public delegate void HealthChangedEventHandler(int health);

    public override void _Ready()
    {
        // Null-conditional assignment (C# 14).
        Target?.Name = "target";
        Target?.Owner = this;
        Title?.Length.ToString();

        string name = "  ";
        if (name.IsBlank)
            GD.Print(name.Twice());

        EmitSignal(SignalName.HealthChanged, Health);
    }

    public Variant Describe(Godot.Collections.Array<string> values) => values.Count + "x".Twice();
}

// Iron networking on the same syntax.
public partial class ModernNetwork : GodotObject
{
    [Sync]
    public int Score
    {
        get;
        set => field = Math.Max(0, value);
    }

    [Sync]
    public partial float Speed { get; set; }

    public partial float Speed
    {
        get => field;
        set => field = value;
    }

    public ModernNetwork? Other { get; set; }

    [Rpc.Broadcast]
    public void Announce(string text) => GD.Print(text.Twice());

    [Rpc.Host]
    public static void Report(int value) { }

    public void Run()
    {
        Announce("a");
        Other?.Announce("b");
        Report(Score);
    }
}
