// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Mounting/MountHost/IMountEvents.cs @ d8a8c6c (sbox-public-mounting in misc/iron/dependencies.json)
// Adapted to Iron Engine: s&box dispatches this to scene components; here listeners are registered on a
// MountHost (MountHost.AddListener), and with Mounts.AddListener in the Godot integration.

namespace Iron.Mounting;

/// <summary>
/// Notified when a mount becomes enabled or disabled, including when its first-use indexing fails.
/// </summary>
public interface IMountEvents
{
    /// <summary>The mount was enabled. It is indexed on first use.</summary>
    void OnMountEnabled(BaseGameMount source) { }

    /// <summary>The mount was disabled, or it failed to index.</summary>
    void OnMountDisabled(BaseGameMount source) { }
}
