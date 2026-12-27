using Godot;
using Iron.Gameplay;

// The network component ID is derived from its path below the spawned root.
public partial class InventoryHolder : Node3D
{
    public BaseInventoryComponent Bag { get; private set; } = null!;

    public override void _Ready()
    {
        Bag = this.AddComponent<BaseInventoryComponent>();
        Bag.Name = "Inventory";
    }
}
