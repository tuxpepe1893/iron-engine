using System.Runtime.CompilerServices;

namespace Godot.Bridge;

public static class AlcReloadCfg
{
    private static bool _configured;

    public static void Configure(bool alcReloadEnabled)
    {
        if (_configured)
            return;

        _configured = true;

        _alcReloadingEnabled = alcReloadEnabled;
    }

    private static bool _alcReloadingEnabled;

    // NativeAOT has no unloadable game assembly. Keep hot-reload-only callback
    // bodies unreachable to its linker instead of rooting reflection helpers.
    internal static bool IsAlcReloadingEnabled => RuntimeFeature.IsDynamicCodeSupported && _alcReloadingEnabled;
}
