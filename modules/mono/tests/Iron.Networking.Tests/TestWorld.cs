using Iron.Networking;

namespace Iron.Networking.Tests;

/// <summary>A minimal scene-tree stand-in with the same shape as Godot nodes: named nodes, children, paths.</summary>
public class TestNode
{
    public string Name { get; set; } = "Node";
    public TestNode? Parent { get; private set; }
    public List<TestNode> Children { get; } = new();
    public bool Enabled { get; set; } = true;
    public bool Freed { get; set; }
    public string? Prefab { get; set; }
    public NetworkMode? SceneNetworkMode { get; set; }
    public float X { get; set; }

    public T Add<T>(T child) where T : TestNode
    {
        child.Parent?.Children.Remove(child);
        child.Parent = this;
        Children.Add(child);
        return child;
    }

    /// <summary>Put <paramref name="replacement"/> where this node is, with its children, and free this one.</summary>
    public void ReplaceWith(TestNode replacement)
    {
        foreach (var child in Children.ToList())
            replacement.Add(child);
        if (Parent != null)
        {
            Parent.Children[Parent.Children.IndexOf(this)] = replacement;
            replacement.Parent = Parent;
            Parent = null;
        }
        Freed = true;
    }

    public void Detach()
    {
        Parent?.Children.Remove(this);
        Parent = null;
    }

    public string Path => Parent == null ? "/" + Name : Parent.Path + "/" + Name;

    public IEnumerable<TestNode> SelfAndDescendants()
    {
        yield return this;
        foreach (var child in Children.ToList())
            foreach (var node in child.SelfAndDescendants())
                yield return node;
    }

    public T? Find<T>() where T : TestNode => SelfAndDescendants().OfType<T>().FirstOrDefault();
}

public sealed class TestClock
{
    public double Now;
}

public sealed class TestWorld : INetworkWorld, INetworkContent, INetworkMounts
{
    private static readonly int XHash = NetworkTypeRegistry.StableHash("$transform.x");
    private static readonly SyncMemberInfo XMember = new SyncMember<TestNode, float>("X", XHash, SyncFlags.Interpolate, n => n.X, (n, v) => n.X = v);
    private static readonly SyncMemberInfo XMemberNoInterp = new SyncMember<TestNode, float>("X", XHash, SyncFlags.None, n => n.X, (n, v) => n.X = v);

    private readonly TestClock _clock;

    public TestWorld(TestClock clock, string name)
    {
        _clock = clock;
        Name = name;
        Root = new TestNode { Name = "root" };
    }

    public string Name { get; }
    public TestNode Root { get; }
    public Dictionary<string, Func<TestNode>> Prefabs { get; } = new();
    public Func<TestNode, Connection, bool>? Visibility { get; set; }
    public List<string> Logs { get; } = new();
    public bool Echo { get; set; }

    public double Now => _clock.Now;

    public TestNode? FindPath(string path) => Root.SelfAndDescendants().FirstOrDefault(n => n.Path == path);

    public bool IsAlive(object root) => root is TestNode { Freed: false };

    private static IEnumerable<TestNode> Subtree(TestNode root, bool stopAtNetworkRoots)
    {
        yield return root;
        foreach (var child in root.Children.ToList())
        {
            if (stopAtNetworkRoots && IsOtherRoot(child))
                continue;
            foreach (var node in Subtree(child, stopAtNetworkRoots))
                yield return node;
        }
    }

    private static bool IsOtherRoot(TestNode node) => Networking.FindObjectOf(node) is { } o && o.Root == node;

    public IReadOnlyList<NetworkComponent> GetComponents(object root)
    {
        var node = (TestNode)root;
        return Subtree(node, true).Where(n => NetworkTypeRegistry.IsNetworkType(n.GetType()))
            .Select(n => new NetworkComponent(GetComponentId(root, n), n)).ToList();
    }

    public IEnumerable<object> GetDescendants(object root) => Subtree((TestNode)root, true);

    public object? FindRoot(object component, Func<object, bool> isRoot)
    {
        for (var node = component as TestNode; node != null; node = node.Parent)
            if (isRoot(node))
                return node;
        return null;
    }

    public int GetComponentId(object root, object component)
    {
        var rootNode = (TestNode)root;
        var node = (TestNode)component;
        var relative = node == rootNode ? "." : node.Path.Substring(rootNode.Path.Length + 1);
        return NetworkTypeRegistry.StableHash(relative);
    }

    public IReadOnlyList<SyncMemberInfo> GetIntrinsicMembers(object root, NetworkFlags flags)
    {
        if ((flags & NetworkFlags.NoPositionSync) != 0)
            return Array.Empty<SyncMemberInfo>();
        return new[] { (flags & NetworkFlags.NoInterpolation) != 0 ? XMemberNoInterp : XMember };
    }

    public string? GetSpawnSource(object root)
    {
        var node = (TestNode)root;
        if (node.Prefab != null)
            return "prefab:" + node.Prefab;
        var name = node.GetType().FullName!;
        return NetworkTypeRegistry.HasFactory(name) || node.GetType() == typeof(TestNode) ? "type:" + name : null;
    }

    public string GetParentPath(object root) => ((TestNode)root).Parent?.Path ?? Root.Path;

    public string GetScenePath(object root) => ((TestNode)root).Path;

    public string GetName(object root) => ((TestNode)root).Name;

    public object? Instantiate(string source, string parentPath, string name)
    {
        TestNode? node = null;
        if (source.StartsWith("prefab:", StringComparison.Ordinal) && Prefabs.TryGetValue(source.Substring(7), out var factory))
            node = factory();
        else if (source == "type:" + typeof(TestNode).FullName)
            node = new TestNode();
        else if (source.StartsWith("type:", StringComparison.Ordinal))
            node = NetworkTypeRegistry.CreateInstance(source.Substring(5)) as TestNode;
        if (node == null)
            return null;
        node.Name = name;
        (FindPath(parentPath) ?? Root).Add(node);
        return node;
    }

    public object? Instantiate(string source, object parentRoot, string relativePath, string name)
    {
        var parent = (TestNode)parentRoot;
        if (!string.IsNullOrEmpty(relativePath))
            parent = parent.SelfAndDescendants().FirstOrDefault(n => n.Path == parent.Path + "/" + relativePath) ?? parent;
        var node = (TestNode?)Instantiate(source, Root.Path, name);
        if (node != null)
            parent.Add(node);
        return node;
    }

    public object? GetParent(object node) => ((TestNode)node).Parent;

    public string GetRelativePath(object ancestor, object node) =>
        node == ancestor ? "" : ((TestNode)node).Path.Substring(((TestNode)ancestor).Path.Length + 1);

    /// <summary>Spawn sources the host refuses from clients.</summary>
    public HashSet<string> Forbidden { get; } = new(StringComparer.Ordinal);

    public bool IsSpawnAllowed(string source) => !source.StartsWith("class:", StringComparison.Ordinal) && !Forbidden.Contains(source);

    public object? FindSceneObject(string scenePath) => FindPath(scenePath);

    public IEnumerable<(object Root, NetworkMode Mode)> GetSceneNetworkObjects() =>
        Root.SelfAndDescendants().Where(n => n.SceneNetworkMode is NetworkMode.Object or NetworkMode.Snapshot)
            .Select(n => ((object)n, n.SceneNetworkMode!.Value));

    public void Destroy(object root)
    {
        var node = (TestNode)root;
        foreach (var n in node.SelfAndDescendants())
            n.Freed = true;
        node.Detach();
    }

    public void SetEnabled(object root, bool enabled) => ((TestNode)root).Enabled = enabled;

    public bool IsVisibleTo(object root, Connection connection) => Visibility?.Invoke((TestNode)root, connection) ?? true;

    public IEnumerable<T> FindAll<T>() where T : class => Root.SelfAndDescendants().OfType<T>();

    public string CurrentScenePath { get; set; } = "res://test.tscn";

    public bool IsLoadingScene => false;

    /// <summary>Scene loads, with whether the scene file was present when the load started.</summary>
    public List<(string Path, bool Present)> SceneLoads { get; } = new();

    public void LoadScene(string path)
    {
        SceneLoads.Add((path, Files.ContainsKey(path)));
        CurrentScenePath = path;
    }

    // ---------------------------------------------------------------- INetworkMounts

    /// <summary>The mounts each scene refers to, by scene path.</summary>
    public Dictionary<string, string[]> SceneMountIdents { get; } = new(StringComparer.Ordinal);

    /// <summary>The installed mounts and their versions.</summary>
    public Dictionary<string, string> InstalledMounts { get; } = new(StringComparer.Ordinal);

    /// <summary>The mounts this machine enabled.</summary>
    public HashSet<string> EnabledMounts { get; } = new(StringComparer.Ordinal);

    /// <summary>Mounts that are installed but cannot be enabled.</summary>
    public HashSet<string> BrokenMounts { get; } = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> FindSceneMounts(string scenePath) => SceneMountIdents.TryGetValue(scenePath, out var idents) ? idents : Array.Empty<string>();

    public string? GetMountVersion(string ident) => InstalledMounts.TryGetValue(ident, out var version) ? version : null;

    public bool Mount(string ident)
    {
        if (BrokenMounts.Contains(ident))
            return false;
        EnabledMounts.Add(ident);
        return true;
    }

    // ---------------------------------------------------------------- INetworkContent
    // Files are keyed by their full path (res://..., user://...). A test package is UTF-8 text with one
    // "relative/path=contents" line per file, mounted under res://.

    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, byte[]> Cache { get; } = new(StringComparer.Ordinal);
    public HashSet<string> MountedPackages { get; } = new(StringComparer.Ordinal);
    public List<string> ContentLog { get; } = new();

    public static byte[] Package(params (string Path, string Contents)[] files) =>
        System.Text.Encoding.UTF8.GetBytes(string.Join("\n", files.Select(f => f.Path + "=" + f.Contents)));

    public byte[]? ReadFile(string path) => Files.TryGetValue(path, out var data) ? data : null;

    public byte[]? ReadCache(string hash) => Cache.TryGetValue(hash, out var data) ? data : null;

    public void WriteCache(string hash, byte[] data)
    {
        ContentLog.Add("cache:" + hash);
        Cache[hash] = data;
    }

    public void MountFiles(IReadOnlyList<KeyValuePair<string, byte[]>> files)
    {
        foreach (var (path, data) in files)
            Files["res://" + path] = data;
        ContentLog.Add("files:" + string.Join(",", files.Select(f => f.Key).OrderBy(f => f, StringComparer.Ordinal)));
    }

    public bool MountPackage(string hash, string name)
    {
        if (!Cache.TryGetValue(hash, out var data))
            return false;
        foreach (var line in System.Text.Encoding.UTF8.GetString(data).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            int split = line.IndexOf('=');
            Files["res://" + line[..split]] = System.Text.Encoding.UTF8.GetBytes(line[(split + 1)..]);
        }
        MountedPackages.Add(hash);
        ContentLog.Add("package:" + name);
        return true;
    }

    public bool IsPackageMounted(string hash) => MountedPackages.Contains(hash);

    public void Log(string message, bool warning)
    {
        Logs.Add(message);
        if (Echo)
            Console.WriteLine($"[{Name}] {message}");
    }
}
