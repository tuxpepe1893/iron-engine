// Adapted from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Game/Mount/Directory.cs (LoadSources: the mounts/ folder, one folder per mount holding its *.dll) @ d8a8c6c
//   (sbox-public-mounting in misc/iron/dependencies.json). Adapted to Iron Engine: no *.sbproj compile at startup; a drop-in folder
//   holds an assembly that is already built, which is loaded in a load context of its own so its dependencies stay beside it.

using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;

namespace Iron.Mounting;

/// <summary>The load context of a drop-in mount folder: its assemblies and their dependencies come from the folder.</summary>
internal sealed class DropInLoadContext : AssemblyLoadContext
{
    public string Directory { get; }

    public DropInLoadContext(string directory) : base("mount:" + System.IO.Path.GetFileName(directory))
    {
        Directory = directory;
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        // What the host has loaded already (Iron.Mounting, GodotSharp, the runtime) is shared, or the mount's types would not be the host's.
        // The host's context is not the default one when it is embedded, as in Godot.
        foreach (var shared in new[] { GetLoadContext(typeof(DropInLoadContext).Assembly)!, Default })
        {
            if (shared.Assemblies.FirstOrDefault(a => a.GetName().Name == assemblyName.Name) is { } loaded)
                return loaded;
        }

        if (assemblyName.Name is null)
            return null;

        var path = System.IO.Path.Combine(Directory, assemblyName.Name + ".dll");
        return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
    }
}

public sealed partial class MountHost
{
    private readonly Dictionary<string, string> _dropInAssemblies = new(StringComparer.Ordinal);

    /// <summary>
    /// Load the mount assemblies of a drop-in folder, <c>{mountsDirectory}/{name}/*.dll</c>: every subfolder is one mount package,
    /// with the assembly that declares the mount, its dependencies, and its content (<c>thumbs/</c> and <c>ThirdPartyNotices.txt</c>
    /// are the mount's <see cref="BaseGameMount.ProjectFileSystem"/>, ahead of <see cref="ProjectDirectory"/>). Only assemblies that
    /// reference Iron.Mounting are loaded; the rest are dependencies, found when they are needed. Returns the assemblies loaded; register
    /// their mounts like those of any other assembly (<see cref="RegisterTypes"/>), which applies the same rules as for the game's own.
    /// A folder that cannot be read, an assembly that cannot be loaded, or one whose name another drop-in assembly has (the first, in folder order, wins) is logged and skipped. Loaded assemblies stay loaded.
    /// </summary>
    public IReadOnlyList<Assembly> LoadDropIns(string mountsDirectory)
    {
        var loaded = new List<Assembly>();
        if (!Directory.Exists(mountsDirectory))
            return loaded;

        foreach (var folder in Directory.EnumerateDirectories(mountsDirectory).OrderBy(p => p, StringComparer.Ordinal))
        {
            DropInLoadContext? context = null;
            foreach (var file in Directory.EnumerateFiles(folder, "*.dll").OrderBy(p => p, StringComparer.Ordinal))
            {
                try
                {
                    if (!ReferencesMounting(file))
                        continue;

                    // MountHost.Register takes a same-named assembly for a reloaded copy and replaces the mount: two packages would silently do that.
                    var name = AssemblyName.GetAssemblyName(file).Name!;
                    if (!_dropInAssemblies.TryAdd(name, file))
                    {
                        _log.Error($"Skipped the mount assembly '{file}': '{name}' was already loaded from '{_dropInAssemblies[name]}'.");
                        continue;
                    }

                    context ??= new DropInLoadContext(folder);
                    loaded.Add(context.LoadFromAssemblyPath(file));
                }
                catch (Exception e)
                {
                    _log.Error($"Failed to load the mount assembly '{file}': {e.Message}");
                }
            }
        }
        return loaded;
    }

    private static bool ReferencesMounting(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata)
                return false;

            var reader = pe.GetMetadataReader();
            return reader.AssemblyReferences.Any(handle => reader.GetString(reader.GetAssemblyReference(handle).Name) == "Iron.Mounting");
        }
        catch (BadImageFormatException)
        {
            return false; // a native library
        }
    }
}
