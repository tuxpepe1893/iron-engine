// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Mounting/MountedGame/MountContext.cs @ d8a8c6c (sbox-public-mounting in misc/iron/dependencies.json)
// Adapted to Iron Engine: AddError records the message on the mount (BaseGameMount.Errors) instead of being a TODO.

namespace Iron.Mounting;

/// <summary>What <see cref="BaseGameMount"/> gives a mount while it indexes its resources.</summary>
public readonly ref struct MountContext
{
    private readonly BaseGameMount _source;

    internal MountContext(BaseGameMount source)
    {
        _source = source;
    }

    /// <summary>Record a problem found while indexing. It is kept in <see cref="BaseGameMount.Errors"/>.</summary>
    public void AddError(string message) => _source.AddErrorInternal(message);

    /// <summary>
    /// Register a resource at <paramref name="path"/> (relative to the mount; <c>\</c> is accepted).
    /// A resource already registered at that path, and every resource derived from it, is replaced.
    /// </summary>
    public void Add(ResourceType type, string path, MountResourceLoader entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        entry.InitializeInternal(type, path, _source);
    }
}
