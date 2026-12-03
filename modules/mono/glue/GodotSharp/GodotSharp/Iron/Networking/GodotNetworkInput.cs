#nullable enable

using Godot;

namespace Iron.Networking;

/// <summary>
/// Local input for Iron networking, read from Godot's <see cref="Input"/> singleton. Actions missing from the input map
/// read as not held instead of raising errors.
/// </summary>
internal sealed class GodotNetworkInput : INetworkInput
{
    public bool IsDown(string action) => InputMap.HasAction(action) && Input.IsActionPressed(action);

    public bool IsPressed(string action) => InputMap.HasAction(action) && Input.IsActionJustPressed(action);

    public bool IsReleased(string action) => InputMap.HasAction(action) && Input.IsActionJustReleased(action);
}
