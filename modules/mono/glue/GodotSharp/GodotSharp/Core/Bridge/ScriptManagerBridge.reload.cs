#nullable enable
using System;
using System.Linq;
using System.Reflection;
using Godot.NativeInterop;
using Iron.HotReload;

namespace Godot.Bridge;

public static partial class ScriptManagerBridge
{
    internal static void PrepareReloadRegistries(Generation candidate, MigrationContext context, ReloadTransaction transaction)
    {
        var scripts = new ScriptTypeBiMap();
        foreach (var entry in _scriptTypeBiMap.Entries)
            scripts.Add(entry.Key, context.MapType(entry.Value));
        var paths = new PathScriptTypeBiMap();
        foreach (var entry in _pathTypeBiMap.Entries)
            paths.Add(entry.Key, context.MapType(entry.Value));
        foreach (var type in candidate.Assemblies.SelectMany(a => a.GetTypes()))
        {
            if (!typeof(GodotObject).IsAssignableFrom(type)) continue;
            // Same lookup as LookupScriptsInAssembly: a partial class declared in several files carries several attributes.
            var attribute = type.GetCustomAttributes(inherit: false).OfType<ScriptPathAttribute>().FirstOrDefault();
            if (attribute == null || paths.Paths.Contains(attribute.Path)) continue;
            paths.Add(attribute.Path, type);
            AddTypeForAlcReloading(type);
        }
        transaction.Stage(new RegistryRoot("script registry", () => _scriptTypeBiMap, value => _scriptTypeBiMap = (ScriptTypeBiMap)value!), scripts);
        transaction.Stage(new RegistryRoot("script path registry", () => _pathTypeBiMap, value => _pathTypeBiMap = (PathScriptTypeBiMap)value!), paths);
    }

    internal static void RefreshReloadedScripts()
    {
        foreach (var entry in _scriptTypeBiMap.Entries)
            NativeFuncs.godotsharp_internal_reload_registered_script(entry.Key);
    }

    private sealed class RegistryRoot(string name, Func<object> read, Action<object?> write) : IReloadRoot
    {
        public string Name => name;
        public object Read() => read();
        public void Write(object? value) => write(value);
    }
}
