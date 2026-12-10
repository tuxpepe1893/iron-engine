// Written for Iron Engine.

#nullable enable

using System;

namespace Iron.Rendering;

/// <summary>What the 3D renderer reports to code that draws offscreen and keeps the picture (mount thumbnails).</summary>
public static class Renderer3DStatus
{
    /// <summary>
    /// Whether the renderer is still compiling shaders, so that what it draws now shows stand-in surfaces. Set by the Borealis host
    /// when it starts and cleared when it stops; null while there is no such renderer. Callable from the main thread.
    /// </summary>
    public static Func<bool>? ShadersPending { get; set; }
}
