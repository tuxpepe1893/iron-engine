// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Scene/Networking/Sync.cs
// Adapted to Iron Engine: s&box rewrites the property accessors with its IL code generator. Iron's
// Godot.SourceGenerators instead emit typed accessors (and, for partial properties, the implementation),
// and the network system polls the members every network tick.

namespace Iron.Networking;

/// <summary>
/// Automatically synchronize a field or property of a networked node from its owner (or the host, with
/// <see cref="SyncFlags.FromHost"/>) to every other connection.
/// </summary>
/// <remarks>
/// The declaring class must be compiled with the Godot SDK so the networking source generator can emit accessors.
/// Partial properties (<c>[Sync] public partial int Health { get; set; }</c>) get their implementation generated.
/// Supported types: primitives, <see cref="string"/>, enums, <see cref="Guid"/>, <see cref="Connection"/>, byte arrays,
/// arrays and lists of supported types, <see cref="NetList{T}"/>, <see cref="NetDictionary{TKey,TValue}"/> and the Godot
/// math structs.
/// </remarks>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false, Inherited = true)]
public class SyncAttribute : Attribute
{
    /// <summary>Flags that describe how this member is synchronized.</summary>
    public SyncFlags Flags { get; set; }

    /// <summary>Synchronize from the owner.</summary>
    public SyncAttribute() { }

    /// <summary>Synchronize with the given <paramref name="flags"/>.</summary>
    public SyncAttribute(SyncFlags flags) { Flags = flags; }
}

/// <summary>
/// Automatically synchronize a member from the host to every client. Equivalent to
/// <c>[Sync(SyncFlags.FromHost)]</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false, Inherited = true)]
public sealed class HostSyncAttribute : SyncAttribute
{
    /// <summary>Synchronize from the host.</summary>
    public HostSyncAttribute() : base(SyncFlags.FromHost) { }
}
