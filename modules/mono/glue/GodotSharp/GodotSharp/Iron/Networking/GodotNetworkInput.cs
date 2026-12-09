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

    /// <summary>The active 3D camera's Euler angles in degrees (x pitch, y yaw, z roll), when there is one.</summary>
    public System.Numerics.Vector3? AimAngles
    {
        get
        {
            if (Engine.GetMainLoop() is not SceneTree tree || tree.Root.GetCamera3D() is not { } camera)
                return null;
            var euler = camera.GlobalTransform.Basis.GetEuler();
            return new System.Numerics.Vector3(Mathf.RadToDeg(euler.X), Mathf.RadToDeg(euler.Y), Mathf.RadToDeg(euler.Z));
        }
    }
}
