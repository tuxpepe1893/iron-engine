using Godot;

public partial class SharedData : Resource
{
    [Export] public int Value { get; set; } = 7;
}
