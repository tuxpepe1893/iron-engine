#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Iron.Mounting;

namespace Iron.Networking;

/// <summary>
/// Lets a networked object decide which connections receive its updates (s&amp;box <c>INetworkVisible</c>).
/// Implement it on the root node of a networked object or on any networked component below it.
/// </summary>
public interface INetworkVisible
{
    /// <summary>Whether <paramref name="connection"/> should receive updates. <paramref name="worldBounds"/> covers the object.</summary>
    public bool IsVisibleToConnection(Connection connection, Aabb worldBounds);
}

/// <summary>
/// The Godot scene tree as seen by Iron networking. A networked object is a node subtree; its components are the nodes
/// in it whose scripts have <c>[Sync]</c> members or RPCs, addressed by their path below the root.
/// </summary>
public sealed class GodotNetworkWorld : INetworkWorld, INetworkContent, INetworkMounts
{
    /// <summary>Node metadata key that marks scene-placed nodes as networked (an <see cref="NetworkMode"/> value).</summary>
    public const string NetworkModeMeta = "iron_network_mode";

    private const string TypePrefix = "type:";
    private const string ClassPrefix = "class:";

    private static readonly SyncMemberInfo[] Position3D = Members3D(SyncFlags.Interpolate);
    private static readonly SyncMemberInfo[] Position3DSnap = Members3D(SyncFlags.None);
    private static readonly SyncMemberInfo[] Position2D = Members2D(SyncFlags.Interpolate);
    private static readonly SyncMemberInfo[] Position2DSnap = Members2D(SyncFlags.None);

    private string? _loadingScene;

    private static SyncMemberInfo[] Members3D(SyncFlags flags) => new SyncMemberInfo[]
    {
        // Positions in millimetre steps and rotations as their three smallest components, see NetQuantize.
        new SyncMember<Node3D, Vector3>("position", NetworkTypeRegistry.StableHash("$transform.position"), flags, n => n.Position, (n, v) => n.Position = v,
            (w, v) => NetQuantize.WritePosition(w, v.X, v.Y, v.Z),
            r => { NetQuantize.ReadPosition(r, out float x, out float y, out float z); return new Vector3(x, y, z); }),
        new SyncMember<Node3D, Quaternion>("quaternion", NetworkTypeRegistry.StableHash("$transform.rotation"), flags, n => n.Quaternion, (n, v) => n.Quaternion = v,
            (w, q) => NetQuantize.WriteRotation(w, q.X, q.Y, q.Z, q.W),
            r => { NetQuantize.ReadRotation(r, out float x, out float y, out float z, out float w); return new Quaternion(x, y, z, w); }),
        new SyncMember<Node3D, Vector3>("scale", NetworkTypeRegistry.StableHash("$transform.scale"), flags, n => n.Scale, (n, v) => n.Scale = v),
    };

    private static SyncMemberInfo[] Members2D(SyncFlags flags) => new SyncMemberInfo[]
    {
        new SyncMember<Node2D, Vector2>("position", NetworkTypeRegistry.StableHash("$transform.position"), flags, n => n.Position, (n, v) => n.Position = v),
        new SyncMember<Node2D, float>("rotation", NetworkTypeRegistry.StableHash("$transform.rotation"), flags, n => n.Rotation, (n, v) => n.Rotation = v),
        new SyncMember<Node2D, Vector2>("scale", NetworkTypeRegistry.StableHash("$transform.scale"), flags, n => n.Scale, (n, v) => n.Scale = v),
    };

    private static SceneTree Tree => Engine.GetMainLoop() as SceneTree ?? throw new InvalidOperationException("Iron networking needs a SceneTree main loop");

    /// <inheritdoc />
    public double Now => Time.GetTicksUsec() / 1_000_000.0;

    /// <inheritdoc />
    public bool IsAlive(object root) => root is Node node && GodotObject.IsInstanceValid(node) && !node.IsQueuedForDeletion();

    private static bool IsNestedRoot(Node node) => Networking.FindObjectOf(node) is { } o && o.Root == node;

    private static IEnumerable<Node> Subtree(Node root)
    {
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            int count = node.GetChildCount();
            for (int i = count - 1; i >= 0; i--)
            {
                var child = node.GetChild(i);
                if (!IsNestedRoot(child))
                    stack.Push(child);
            }
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<NetworkComponent> GetComponents(object root)
    {
        var rootNode = (Node)root;
        var result = new List<NetworkComponent>();
        foreach (var node in Subtree(rootNode))
            if (NetworkTypeRegistry.IsNetworkType(node.GetType()))
                result.Add(new NetworkComponent(GetComponentId(rootNode, node), node));
        return result;
    }

    /// <inheritdoc />
    public IEnumerable<object> GetDescendants(object root) => Subtree((Node)root);

    /// <inheritdoc />
    public object? FindRoot(object component, Func<object, bool> isRoot)
    {
        for (var node = component as Node; node != null; node = node.GetParent())
            if (isRoot(node))
                return node;
        return null;
    }

    /// <inheritdoc />
    public int GetComponentId(object root, object component)
    {
        var rootNode = (Node)root;
        var node = (Node)component;
        return NetworkTypeRegistry.StableHash(node == rootNode ? "." : rootNode.GetPathTo(node).ToString());
    }

    /// <inheritdoc />
    public IReadOnlyList<SyncMemberInfo> GetIntrinsicMembers(object root, NetworkFlags flags)
    {
        bool snap = (flags & NetworkFlags.NoInterpolation) != 0;
        SyncMemberInfo[] all = root switch
        {
            Node3D => snap ? Position3DSnap : Position3D,
            Node2D => snap ? Position2DSnap : Position2D,
            _ => Array.Empty<SyncMemberInfo>(),
        };
        if (all.Length == 0)
            return all;
        var result = new List<SyncMemberInfo>(3);
        if ((flags & NetworkFlags.NoPositionSync) == 0) result.Add(all[0]);
        if ((flags & NetworkFlags.NoRotationSync) == 0) result.Add(all[1]);
        if ((flags & NetworkFlags.NoScaleSync) == 0) result.Add(all[2]);
        return result;
    }

    /// <inheritdoc />
    public string? GetSpawnSource(object root)
    {
        var node = (Node)root;
        if (!string.IsNullOrEmpty(node.SceneFilePath))
            return node.SceneFilePath;
        var type = node.GetType();
        if (type.FullName != null && NetworkTypeRegistry.HasFactory(type.FullName))
            return TypePrefix + type.FullName;
        if (type.Namespace == "Godot" && ClassDB.CanInstantiate(type.Name))
            return ClassPrefix + type.Name;
        return null;
    }

    /// <inheritdoc />
    public string GetParentPath(object root) => ((Node)root).GetParent()?.GetPath().ToString() ?? "";

    /// <inheritdoc />
    public string GetScenePath(object root) => ((Node)root).GetPath().ToString();

    /// <inheritdoc />
    public string GetName(object root) => ((Node)root).Name;

    /// <inheritdoc />
    public object? Instantiate(string source, string parentPath, string name)
    {
        var tree = Tree;
        var scene = tree.CurrentScene ?? tree.Root;
        var parent = string.IsNullOrEmpty(parentPath) ? null : tree.Root.GetNodeOrNull(parentPath);
        // Spawned objects live in the current scene, never under an autoload or the root window.
        if (parent == null || (parent != scene && !scene.IsAncestorOf(parent)))
            parent = scene;
        return InstantiateUnder(source, parent, name);
    }

    /// <inheritdoc />
    public object? Instantiate(string source, object parentRoot, string relativePath, string name)
    {
        var root = (Node)parentRoot;
        var parent = string.IsNullOrEmpty(relativePath) || relativePath == "." ? root : root.GetNodeOrNull(relativePath);
        if (parent == null || (parent != root && !root.IsAncestorOf(parent)))
            parent = root;
        return InstantiateUnder(source, parent, name);
    }

    private static Node? InstantiateUnder(string source, Node parent, string name)
    {
        Node? node = null;
        if (source.StartsWith(TypePrefix, StringComparison.Ordinal))
        {
            node = NetworkTypeRegistry.CreateInstance(source[TypePrefix.Length..]) as Node;
        }
        else if (source.StartsWith(ClassPrefix, StringComparison.Ordinal))
        {
            var created = ClassDB.Instantiate(source[ClassPrefix.Length..]).AsGodotObject();
            node = created as Node;
            // Not a node: free it rather than leak it (a RefCounted frees itself once unreferenced).
            if (node == null && created != null && created is not RefCounted)
                created.Free();
        }
        else if (IsGameScenePath(source))
        {
            node = ResourceLoader.Load<PackedScene>(source)?.Instantiate();
        }
        if (node == null)
            return null;
        node.Name = name;
        parent.AddChild(node, forceReadableName: true);
        return node;
    }

    private static bool IsGameScenePath(string path) =>
        path.StartsWith("res://", StringComparison.Ordinal) && !path.Contains("..", StringComparison.Ordinal) &&
        (path.EndsWith(".tscn", StringComparison.Ordinal) || path.EndsWith(".scn", StringComparison.Ordinal));

    /// <inheritdoc />
    public object? GetParent(object node) => ((Node)node).GetParent();

    /// <inheritdoc />
    public string GetRelativePath(object ancestor, object node) => ((Node)ancestor).GetPathTo((Node)node).ToString();

    /// <inheritdoc />
    public bool IsSpawnAllowed(string source)
    {
        if (source.StartsWith(TypePrefix, StringComparison.Ordinal))
            return NetworkTypeRegistry.HasFactory(source[TypePrefix.Length..]);
        if (source.StartsWith(ClassPrefix, StringComparison.Ordinal))
            return false;
        if (!IsGameScenePath(source) || NetworkMountedFiles.Contains(source) || !ResourceLoader.Exists(source))
            return false;
        return Networking.IsSpawnable(source);
    }

    /// <inheritdoc />
    public object? FindSceneObject(string scenePath) => Tree.Root.GetNodeOrNull(scenePath);

    // res:// paths mounted from network files in this process.
    private static readonly HashSet<string> NetworkMountedFiles = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public bool SceneExists(string path) =>
        path.StartsWith("res://", StringComparison.Ordinal) && !NetworkMountedFiles.Contains(path) &&
        (path.EndsWith(".tscn", StringComparison.Ordinal) || path.EndsWith(".scn", StringComparison.Ordinal)) && ResourceLoader.Exists(path);

    /// <inheritdoc />
    public IEnumerable<(object Root, NetworkMode Mode)> GetSceneNetworkObjects()
    {
        var scene = Tree.CurrentScene;
        if (scene == null)
            yield break;
        var stack = new Stack<Node>();
        stack.Push(scene);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            var mode = NetworkNodeExtensions.GetNetworkMode(node);
            if (mode is NetworkMode.Object or NetworkMode.Snapshot)
                yield return (node, mode);
            foreach (var child in node.GetChildren())
                stack.Push(child);
        }
    }

    /// <inheritdoc />
    public void Destroy(object root)
    {
        if (root is Node node && GodotObject.IsInstanceValid(node))
            node.QueueFree();
    }

    /// <inheritdoc />
    public void SetEnabled(object root, bool enabled)
    {
        if (root is not Node node || !GodotObject.IsInstanceValid(node))
            return;
        node.ProcessMode = enabled ? Node.ProcessModeEnum.Inherit : Node.ProcessModeEnum.Disabled;
        switch (node)
        {
            case Node3D node3D:
                node3D.Visible = enabled;
                break;
            case CanvasItem canvasItem:
                canvasItem.Visible = enabled;
                break;
        }
    }

    /// <inheritdoc />
    public bool IsVisibleTo(object root, Connection connection)
    {
        var rootNode = (Node)root;
        Aabb? bounds = null;
        foreach (var node in Subtree(rootNode))
        {
            if (node is not INetworkVisible visible)
                continue;
            bounds ??= WorldBounds(rootNode);
            if (!visible.IsVisibleToConnection(connection, bounds.Value))
                return false;
        }
        return true;
    }

    private static Aabb WorldBounds(Node root)
    {
        switch (root)
        {
            case Node3D node3D:
            {
                Aabb? merged = null;
                foreach (var node in Subtree(root))
                {
                    if (node is not VisualInstance3D visual)
                        continue;
                    var box = visual.GlobalTransform * visual.GetAabb();
                    merged = merged == null ? box : merged.Value.Merge(box);
                }
                return merged ?? new Aabb(node3D.GlobalPosition, Vector3.Zero);
            }
            case Node2D node2D:
                return new Aabb(new Vector3(node2D.GlobalPosition.X, node2D.GlobalPosition.Y, 0), Vector3.Zero);
            default:
                return default;
        }
    }

    /// <inheritdoc />
    public IEnumerable<T> FindAll<T>() where T : class
    {
        var stack = new Stack<Node>();
        stack.Push(Tree.Root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is T match)
                yield return match;
            foreach (var child in node.GetChildren())
                stack.Push(child);
        }
    }

    /// <inheritdoc />
    public string CurrentScenePath => Tree.CurrentScene?.SceneFilePath ?? "";

    /// <inheritdoc />
    public bool IsLoadingScene
    {
        get
        {
            if (_loadingScene == null)
                return false;
            if (Tree.CurrentScene?.SceneFilePath == _loadingScene)
                _loadingScene = null;
            return _loadingScene != null;
        }
    }

    /// <inheritdoc />
    public void LoadScene(string path)
    {
        if (Tree.ChangeSceneToFile(path) == Error.Ok)
            _loadingScene = path;
        else
            Log($"Could not load the host's scene '{path}'", true);
    }

    /// <inheritdoc />
    public void Log(string message, bool warning)
    {
        if (warning)
            GD.PushWarning("[Iron.Networking] " + message);
        else
            GD.PushError("[Iron.Networking] " + message);
    }

    // ---------------------------------------------------------------- game mounts

    /// <summary>
    /// The mounts a scene refers to: the <c>mount://</c> dependencies of the scene and of the scenes and resources it
    /// includes (<c>ResourceLoader.GetDependencies</c>).
    /// </summary>
    public IReadOnlyCollection<string> FindSceneMounts(string scenePath)
    {
        var idents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(scenePath);
        while (pending.Count > 0)
        {
            var path = pending.Pop();
            if (!visited.Add(path) || !ResourceLoader.Exists(path))
                continue;
            foreach (var dependency in ResourceLoader.GetDependencies(path))
            {
                // "uid://...::Type::path", or only the path.
                var dependencyPath = dependency.Substring(dependency.LastIndexOf("::", StringComparison.Ordinal) is var i and >= 0 ? i + 2 : 0);
                if (MountPaths.TryParse(dependencyPath, out var ident, out _))
                    idents.Add(ident);
                else if (dependencyPath.StartsWith("res://", StringComparison.Ordinal))
                    pending.Push(dependencyPath);
            }
        }
        return idents;
    }

    /// <inheritdoc />
    public string? GetMountVersion(string ident) => Mounts.Get(ident) is { IsInstalled: true } mount ? mount.ContentVersion ?? "" : null;

    /// <inheritdoc />
    public bool Mount(string ident)
    {
        if (Mounts.Get(ident) is not { } mount)
            return false;
        if (!mount.IsMounted)
            Mounts.SetMounted(ident, true);
        return mount.IsMounted;
    }

    // ---------------------------------------------------------------- network files and server packages

    /// <summary>
    /// Where downloaded network files and server packages are cached and mounted from (<c>user://iron_network</c> by
    /// default). Any path the engine can write; set it before joining a session.
    /// </summary>
    public static string ContentDirectory { get; set; } = "user://iron_network";

    private static string CacheDir => ContentDirectory + "/cache";
    private static string PackageDir => ContentDirectory + "/packages";
    private static string MountDir => ContentDirectory + "/mounts";

    // Resource packs stay mounted for the life of the process, whichever world mounted them.
    private static readonly HashSet<string> MountedPackages = new(StringComparer.Ordinal);
    private static string? _prunedMounts;

    /// <inheritdoc />
    public byte[]? ReadFile(string path)
    {
        if (string.IsNullOrEmpty(path) || !Godot.FileAccess.FileExists(path))
            return null;
        var data = Godot.FileAccess.GetFileAsBytes(path);
        return data.Length > 0 || Godot.FileAccess.GetOpenError() == Error.Ok ? data : null;
    }

    private static bool IsHash(string hash) => hash.Length == 64 && hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    /// <inheritdoc />
    public byte[]? ReadCache(string hash) => IsHash(hash) ? ReadFile(CacheDir + "/" + hash) : null;

    /// <inheritdoc />
    public void WriteCache(string hash, byte[] data)
    {
        if (!IsHash(hash))
            return;
        WriteAtomically(CacheDir, hash, data);
    }

    /// <summary>
    /// Write <paramref name="data"/> to <paramref name="directory"/>/<paramref name="name"/> through a temporary file, so
    /// another process sharing the user directory (a second game instance) never reads a partial file.
    /// </summary>
    private bool WriteAtomically(string directory, string name, byte[] data)
    {
        string dir = ProjectSettings.GlobalizePath(directory);
        try
        {
            Directory.CreateDirectory(dir);
            string target = Path.Combine(dir, name);
            string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(temp, data);
            File.Move(temp, target, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log($"Could not write '{directory}/{name}': {e.Message}", true);
            return false;
        }
    }

    /// <inheritdoc />
    public void MountFiles(IReadOnlyList<KeyValuePair<string, byte[]>> files)
    {
        if (files.Count == 0)
            return;
        PruneMounts();
        string dir = ProjectSettings.GlobalizePath(MountDir);
        try
        {
            Directory.CreateDirectory(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log($"Could not create '{MountDir}': {e.Message}", true);
            return;
        }
        string pack = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".pck");
        using var packer = new PckPacker();
        if (packer.PckStart(pack) != Error.Ok)
        {
            Log($"Could not create '{pack}' for network files", true);
            return;
        }
        var added = new List<string>();
        foreach (var (path, data) in files)
        {
            // Network files may update earlier network files, but never replace a file of the game itself.
            string resPath = "res://" + path;
            if (!NetworkMountedFiles.Contains(resPath) && Godot.FileAccess.FileExists(resPath))
            {
                Log($"Network file '{path}' would replace a file of the game; ignored", true);
                continue;
            }
            if (packer.AddFileFromBuffer(resPath, data) != Error.Ok)
                Log($"Could not add network file '{path}'", true);
            else
                added.Add(resPath);
        }
        if (packer.Flush() != Error.Ok || (added.Count > 0 && !ProjectSettings.LoadResourcePack(pack, replaceFiles: true)))
        {
            Log("Could not mount network files", true);
            return;
        }
        // Only paths that were written to the pack count as network content: a skipped path that collided with a game
        // file must stay rejected the next time the host sends it.
        foreach (string resPath in added)
            NetworkMountedFiles.Add(resPath);
    }

    /// <summary>Remove packs of network files left by earlier runs (packs in use by a running game are kept).</summary>
    private static void PruneMounts()
    {
        if (_prunedMounts == ContentDirectory)
            return;
        _prunedMounts = ContentDirectory;
        try
        {
            var dir = new DirectoryInfo(ProjectSettings.GlobalizePath(MountDir));
            if (!dir.Exists)
                return;
            foreach (var file in dir.EnumerateFiles("*.pck"))
            {
                if (file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1))
                    file.Delete();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <inheritdoc />
    public bool MountPackage(string hash, string name)
    {
        if (!IsHash(hash))
            return false;
        if (MountedPackages.Contains(hash))
            return true;
        // The engine picks the pack format by extension, so the cached bytes get a copy with the original extension.
        string extension = Path.GetExtension(name).ToLowerInvariant();
        if (extension is not (".pck" or ".zip" or ".pcz"))
            return false;
        var data = ReadCache(hash);
        if (data == null || NetworkFiles.Hash(data) != hash)
            return false;
        string file = hash + extension;
        string path = PackageDir + "/" + file;
        if (!(ReadFile(path) is { } existing && existing.Length == data.Length && NetworkFiles.Hash(existing) == hash) &&
            !WriteAtomically(PackageDir, file, data))
            return false;
        // A package adds files; it never replaces the game's own (or another package's).
        if (!ProjectSettings.LoadResourcePack(ProjectSettings.GlobalizePath(path), replaceFiles: false))
        {
            Log($"Could not mount server package '{name}'", true);
            return false;
        }
        MountedPackages.Add(hash);
        return true;
    }

    /// <inheritdoc />
    public bool IsPackageMounted(string hash) => MountedPackages.Contains(hash);
}
