using System.Threading.Tasks;
using Godot;
using Iron.Mounting;

/// <summary>
/// A mount over the directory user://mounts.json gives it. Indexes every file by extension, and adds resources it builds in
/// code: a scene, a prefab, a model from raw geometry, a model from nodes and a material.
/// </summary>
public sealed class TestMount : BaseGameMount
{
    public override string Ident => "tmount";
    public override string Title => "Test Mount";

    private MountFileSystem? _fs;

    /// <summary>How many times a built scene was unloaded (the mount was disabled or refreshed after it was loaded).</summary>
    public static int ScenesUnloaded;

    protected override void Initialize(InitializeContext context)
    {
        _fs = context.GetFileSystem();
        IsInstalled = _fs is not null;
    }

    protected override Task Mount(MountContext context)
    {
        foreach (var file in _fs!.FindFile("", "*", recursive: true))
        {
            var ext = System.IO.Path.GetExtension(file).ToLowerInvariant();
            var type = ext switch
            {
                ".png" or ".dds" or ".tga" or ".bmp" or ".webp" or ".jpg" => ResourceType.Texture,
                ".wav" or ".ogg" or ".mp3" => ResourceType.Sound,
                ".glb" or ".gltf" or ".obj" => ResourceType.Model,
                ".txt" or ".mtl" => ResourceType.Text,
                _ => ResourceType.Binary,
            };
            context.Add(type, file, new Loader(_fs, file, type));
        }

        context.Add(ResourceType.Binary, "slow/slow.bin", new SlowLoader());
        context.Add(ResourceType.Scene, "scenes/level.scene", new LevelScene());
        context.Add(ResourceType.PrefabFile, "prefabs/crate.prefab", new CratePrefab());
        context.Add(ResourceType.Model, "models/quad.model", new QuadModel());
        context.Add(ResourceType.Model, "models/node.model", new NodeModel());
        context.Add(ResourceType.Material, "materials/gold.material", new GoldMaterial());
        IsMounted = true;
        return Task.CompletedTask;
    }

    private sealed class Loader(MountFileSystem fs, string relative, ResourceType kind) : MountResourceLoader
    {
        protected override object? Load() => kind == ResourceType.Text ? fs.ReadAllText(relative) : fs.ReadAllBytes(relative);
    }

    /// <summary>Takes a while to load, to disable the mount while a threaded load is in flight.</summary>
    private sealed class SlowLoader : MountResourceLoader
    {
        protected override async Task<object?> LoadAsync()
        {
            await Task.Delay(1000);
            return new byte[] { 1, 2, 3 };
        }
    }

    /// <summary>A scene built in code: a root with a spawn point and a box.</summary>
    private sealed class LevelScene : MountSceneLoader<TestMount>
    {
        public override string? Title => "Test Level";

        protected override Node BuildScene()
        {
            var root = new Node3D { Name = "Level" };
            root.AddChild(new Node3D { Name = "Spawn", Position = new Vector3(1, 2, 3) });
            root.AddChild(new MeshInstance3D { Name = "Floor", Mesh = new BoxMesh { Size = new Vector3(10, 1, 10) } });
            return root;
        }

        protected override void OnSceneUnloaded() => ScenesUnloaded++;

        protected override Texture2D? GetThumbnail()
        {
            var image = Image.CreateEmpty(32, 32, false, Image.Format.Rgba8);
            image.Fill(new Color(1, 1, 0));
            return ImageTexture.CreateFromImage(image);
        }
    }

    /// <summary>A prefab packed with PrefabBuilder, with metadata.</summary>
    private sealed class CratePrefab : MountResourceLoader
    {
        protected override object? Load()
        {
            var root = new Node3D();
            root.AddChild(new MeshInstance3D { Name = "Body", Mesh = new BoxMesh() });
            return new PrefabBuilder().WithName("prefabs/crate.prefab").WithMetadata("Title", "Crate").WithMetadata("Group", "props").Create(root);
        }
    }

    /// <summary>The raw geometry path: two surfaces with their own materials, as a mount would build from a game's own model format.</summary>
    private sealed class QuadModel : MountResourceLoader
    {
        protected override object? Load()
        {
            var model = new MountModelData { Name = "Quad" };
            model.AddSurface(new MountMeshSurface
            {
                Name = "front",
                Positions = [0, 0, 0, 2, 0, 0, 2, 1, 0, 0, 1, 0],
                Uvs = [0, 1, 1, 1, 1, 0, 0, 0],
                Indices = [0, 2, 1, 0, 3, 2],
                Material = new MountMaterialData { Name = "gold", AlbedoColor = [1f, 0.8f, 0.1f, 1f], Metallic = 1f, Roughness = 0.3f },
            });
            model.AddSurface(new MountMeshSurface
            {
                Name = "back",
                Positions = [0, 0, -1, 1, 0, -1, 0, 1, -1],
                Material = new MountMaterialData { Name = "glass", AlbedoColor = [0.5f, 0.5f, 1f, 0.25f] },
            });
            return model;
        }
    }

    /// <summary>A model built from nodes: a loader may return the root node, which is packed into a scene.</summary>
    private sealed class NodeModel : MountResourceLoader
    {
        protected override object? Load()
        {
            var root = new Node3D { Name = "Statue" };
            root.AddChild(new MeshInstance3D { Name = "Plinth", Mesh = new BoxMesh() });
            root.AddChild(new MeshInstance3D { Name = "Head", Mesh = new SphereMesh(), Position = new Vector3(0, 1, 0) });
            return root;
        }
    }

    private sealed class GoldMaterial : MountResourceLoader
    {
        protected override object? Load() => new MountMaterialData { Name = "gold", AlbedoColor = [1f, 0.8f, 0.1f, 1f], Metallic = 1f };
    }
}
