// Written for Iron Engine. s&box has the engine turn what a mount's loader returns into a Model, Scene or PrefabFile;
// this makes the Godot equivalents (a PackedScene) from model files and from the geometry or nodes a loader builds.

#nullable enable

using System;
using System.Text;
using Godot;

namespace Iron.Mounting;

/// <summary>
/// Makes <see cref="PackedScene"/>s from the models, scenes and prefabs a mount provides: glTF and GLB files
/// (Godot's own importer, from memory), Wavefront OBJ files (<see cref="ObjModelReader"/>), raw geometry
/// (<see cref="MountModelData"/>) and node trees.
/// </summary>
internal static class MountModelConverter
{
    /// <summary>Pack a node tree a loader built, and free it.</summary>
    public static PackedScene? PackNode(MountResourceLoader loader, Node node, out Error error)
    {
        if (!GodotObject.IsInstanceValid(node))
        {
            error = Error.FileCantOpen;
            return null;
        }

        var scene = new PrefabBuilder().WithName(loader.Path).Create(node);
        error = scene is null ? Error.Failed : Error.Ok;
        return scene;
    }

    /// <summary>A scene with a mesh instance for the geometry a loader built.</summary>
    public static PackedScene? FromModelData(MountResourceLoader loader, MountModelData model, out Error error)
    {
        try
        {
            if (model.Name.Length == 0)
                model.Name = loader.Name;
            return PackNode(loader, MountMeshBuilder.ToNode(model, TextureResolver(loader), solid: !loader.Flags.HasFlag(ResourceFlags.Effect)), out error);
        }
        catch (System.IO.InvalidDataException e)
        {
            GD.PushError($"Mount resource '{loader.Path}' has model data that cannot be drawn: {e.Message}");
            error = Error.FileCorrupt;
            return null;
        }
    }

    /// <summary>A scene from the bytes of a glTF, GLB or OBJ file.</summary>
    public static PackedScene? FromBytes(MountResourceLoader loader, byte[] bytes, out Error error)
    {
        try
        {
            if (IsGltf(bytes))
                return FromGltf(loader, bytes, out error);
            if (ObjModelReader.LooksLikeObj(bytes))
            {
                var model = ObjModelReader.Read(bytes, library => ReadSibling(loader, library), loader.Name);
                return FromModelData(loader, model, out error);
            }
        }
        catch (System.IO.InvalidDataException e)
        {
            GD.PushError($"Mount resource '{loader.Path}' could not be read as a model: {e.Message}");
            error = Error.FileCorrupt;
            return null;
        }

        GD.PushError($"Mount resource '{loader.Path}' is not a model Godot can build at run time. Supported: glTF 2 (.gltf, .glb) and Wavefront OBJ; return a Node, a Mesh or MountModelData for anything else.");
        error = Error.FileUnrecognized;
        return null;
    }

    private static bool IsGltf(byte[] bytes)
    {
        if (bytes.Length >= 12 && bytes[0] == 'g' && bytes[1] == 'l' && bytes[2] == 'T' && bytes[3] == 'F')
            return true; // GLB
        var head = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 2048));
        return head.TrimStart().StartsWith('{') && head.Contains("\"asset\"", StringComparison.Ordinal);
    }

    private static PackedScene? FromGltf(MountResourceLoader loader, byte[] bytes, out Error error)
    {
        if (!ClassDB.ClassExists("GLTFDocument") || !ClassDB.CanInstantiate("GLTFDocument"))
        {
            GD.PushError($"Mount resource '{loader.Path}' is glTF, which this build of the engine cannot read (no GLTFDocument).");
            error = Error.Unavailable;
            return null;
        }

        var document = new GltfDocument();
        var state = new GltfState();
        // Nothing to resolve relative files against: a mount is not a directory Godot can open. Self contained files
        // (GLB, or glTF with data: URIs) work.
        error = document.AppendFromBuffer(bytes, "", state);
        if (error != Error.Ok)
        {
            GD.PushError($"Mount resource '{loader.Path}' could not be read as glTF ({error}). External .bin and image files are not supported; use a GLB or embed them.");
            return null;
        }

        var root = document.GenerateScene(state);
        if (root is null)
        {
            GD.PushError($"Mount resource '{loader.Path}': the glTF document has no scene.");
            error = Error.FileCorrupt;
            return null;
        }

        if (root.Name.ToString().Length == 0 || root.Name == root.GetClass())
            root.Name = loader.Name.Length > 0 ? loader.Name : "Model";
        return PackNode(loader, root, out error);
    }

    /// <summary>Finds a texture of a model: a <c>mount://</c> path, or one relative to the model's own folder.</summary>
    public static Func<string, Texture2D?> TextureResolver(MountResourceLoader loader) => path =>
    {
        var resolved = Resolve(loader, path);
        return resolved is not null && Mounts.Exists(resolved) ? ResourceLoader.Load(resolved, "Texture2D") as Texture2D : null;
    };

    private static string? ReadSibling(MountResourceLoader loader, string name)
    {
        var resolved = Resolve(loader, name);
        return resolved is null ? null : Mounts.ReadAllText(resolved);
    }

    private static string? Resolve(MountResourceLoader loader, string path)
    {
        if (MountPaths.IsMountPath(path))
            return path;
        if (!MountPaths.TryParse(loader.Path, out var ident, out var relative))
            return null;

        var slash = relative.LastIndexOf('/');
        var folder = slash < 0 ? "" : relative[..slash];
        var parts = new System.Collections.Generic.List<string>(folder.Length == 0 ? [] : folder.Split('/'));
        foreach (var part in path.Replace('\\', '/').Split('/'))
        {
            if (part is "" or ".")
                continue;
            if (part == "..")
            {
                if (parts.Count == 0)
                    return null;
                parts.RemoveAt(parts.Count - 1);
            }
            else
            {
                parts.Add(part);
            }
        }
        return MountPaths.Make(ident, string.Join('/', parts));
    }
}
