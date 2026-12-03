namespace Iron.Networking;

/// <summary>
/// Marks an instance field or property for state replication, s&amp;box Sync-style: the value replicates
/// from the multiplayer authority to all peers. The member type must be one of the codec primitives (bool,
/// byte, short, int, long, float, double, string); the Godot adapter flattens engine structs into these
/// before handing values to the core.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class IronSyncAttribute : Attribute
{
    /// <summary>Replication flags.</summary>
    public IronSyncFlags Flags { get; set; }

    /// <summary>Mark a member for replication.</summary>
    public IronSyncAttribute(IronSyncFlags flags = IronSyncFlags.None)
    {
        Flags = flags;
    }
}
