// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Mounting/MountedGame/MountContext.cs @ d8a8c6c (sbox-public-mounting in misc/iron/dependencies.json)
// Adapted to Iron Engine: a class instead of a ref struct, so Mount can be an async method and child tasks can use the
// context (a ref struct cannot be a parameter of an async method or be captured). It stops working when Mount
// returns. AddError records the message on the mount (BaseGameMount.Errors) instead of being a TODO.

namespace Iron.Mounting;

/// <summary>What <see cref="BaseGameMount"/> gives a mount while it indexes its resources. Only valid inside <c>Mount</c>.</summary>
public sealed class MountContext
{
    private readonly BaseGameMount _source;
    private volatile bool _closed;

    internal MountContext(BaseGameMount source)
    {
        _source = source;
    }

    internal void Close() => _closed = true;

    /// <summary>Record a problem found while indexing. It is kept in <see cref="BaseGameMount.Errors"/>.</summary>
    public void AddError(string message) => _source.AddErrorInternal(message);

    /// <summary>
    /// Register a resource at <paramref name="path"/> (relative to the mount; <c>\</c> is accepted).
    /// A resource already registered at that path, and every resource derived from it, is replaced.
    /// Throws if <c>Mount</c> has already returned: await all child work before returning.
    /// </summary>
    public void Add(ResourceType type, string path, MountResourceLoader entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (_closed)
            throw new InvalidOperationException($"The mount '{_source.Ident}' finished indexing; resources can only be added inside Mount. Await child work before returning.");
        entry.InitializeInternal(type, path, _source);
    }
}
