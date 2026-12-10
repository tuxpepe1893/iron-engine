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
        context.Add(ResourceType.Model, "models/rig.model", Tagged(new RigModel(), 0, "character"));
        context.Add(ResourceType.Model, "models/smoke.model", Tagged(new RigModel(), ResourceFlags.Effect, "fx"));
        context.Add(ResourceType.Model, "models/debug.model", Tagged(new QuadModel(), ResourceFlags.DeveloperOnly | ResourceFlags.NeverRagdoll, "debug"));
        context.Add(ResourceType.AnimationSkeleton, "anim/rig.skeleton", new RigSkeleton());
        context.Add(ResourceType.AnimationClip, "anim/run.anim", new RunClip());
        context.Add(ResourceType.AnimationGraph, "anim/locomotion.graph", new LocomotionGraph());
        context.Add(ResourceType.GameResource, "data/item.gameres", new GameData("""{"name":"Crate","weight":2.5,"stack":4,"fragile":false,"tags":["wood","box"],"size":{"x":1,"y":2}}"""));
        context.Add(ResourceType.GameResource, "data/raw.gameres", new GameData(new byte[] { 1, 2, 3 }));
        IsMounted = true;
        return Task.CompletedTask;
    }

    private static T Tagged<T>(T loader, ResourceFlags flags, string tag) where T : MountResourceLoader
    {
        loader.Flags = flags;
        loader.Tags.Add(tag);
        return loader;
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

    /// <summary>A skinned model: two bones, weights, a normal mapped and emissive material, collision, a level of detail and a clip.</summary>
    private sealed class RigModel : MountResourceLoader
    {
        protected override object? Load()
        {
            var model = new MountModelData { Name = "Rig", Skeleton = RigSkeleton.Data() };
            model.AddSurface(new MountMeshSurface
            {
                Name = "body",
                Positions = [0, 0, 0, 1, 0, 0, 1, 2, 0, 0, 2, 0],
                Uvs = [0, 1, 1, 1, 1, 0, 0, 0],
                Indices = [0, 2, 1, 0, 3, 2],
                Bones = [0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0],
                Weights = [1, 0, 0, 0, 1, 0, 0, 0, 0.75f, 0.25f, 0, 0, 1, 0, 0, 0],
                Material = new MountMaterialData
                {
                    Name = "skin",
                    AlbedoTexture = "../tex/pic.png",
                    NormalTexture = "../tex/pic.png",
                    NormalScale = 2f,
                    RoughnessTexture = "../tex/pic.png",
                    MetallicTexture = "../tex/pic.png",
                    AmbientOcclusionTexture = "../tex/pic.png",
                    EmissionTexture = "../tex/pic.png",
                    EmissionColor = [1f, 0.5f, 0f],
                    EmissionEnergy = 3f,
                },
            });

            var far = new MountMeshSurface
            {
                Positions = [0, 0, 0, 1, 0, 0, 1, 2, 0],
                Bones = [0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0],
                Weights = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0],
            };
            model.Lods.Add(new MountModelLod { Distance = 10f });
            model.Lods[0].Surfaces.Add(far);

            var collision = new MountCollisionData { Friction = 0.25f, Bounce = 0.5f };
            collision.AddShape(MountCollisionShape.Box(1, 2, 1, [0.5f, 1, 0]));
            collision.AddShape(MountCollisionShape.ConvexHull([0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0, 1, 1, 2, 1]));
            collision.AddShape(MountCollisionShape.TriangleMesh([0, 0, 0, 1, 0, 0, 1, 2, 0, 0, 2, 0], [0, 2, 1, 0, 3, 2]));
            model.Collision = collision;

            var walk = new MountAnimationData { Name = "walk", Loop = true };
            walk.Tracks.Add(new MountAnimationTrack { Bone = "arm", Kind = MountTrackKind.Rotation, Times = [0, 0.5f, 1], Values = [0, 0, 0, 1, 0, 0, 0.7071068f, 0.7071068f, 0, 0, 1, 0] });
            walk.Tracks.Add(new MountAnimationTrack { Bone = "root", Kind = MountTrackKind.Position, Times = [0, 1], Values = [0, 0, 0, 2, 0, 0] });
            model.Animations.Add(walk);
            return model;
        }
    }

    private sealed class RigSkeleton : MountResourceLoader
    {
        public static MountSkeletonData Data()
        {
            var skeleton = new MountSkeletonData { Name = "rig" };
            skeleton.AddBone(new MountBoneData { Name = "root" });
            skeleton.AddBone(new MountBoneData { Name = "arm", Parent = 0, Position = [0, 1, 0] });
            return skeleton;
        }

        protected override object? Load() => Data();
    }

    private sealed class RunClip : MountResourceLoader
    {
        protected override object? Load()
        {
            var run = new MountAnimationData { Name = "run", Length = 2f };
            run.Tracks.Add(new MountAnimationTrack { Bone = "arm", Kind = MountTrackKind.Scale, Times = [0, 1], Values = [1, 1, 1, 2, 2, 2] });
            return run;
        }
    }

    private sealed class LocomotionGraph : MountResourceLoader
    {
        protected override object? Load()
        {
            var graph = new MountAnimationGraphData { Name = "locomotion", Start = "idle" };
            graph.States.Add(new MountAnimationState { Name = "idle", Clip = "idle" });
            graph.States.Add(new MountAnimationState { Name = "walk", Clip = "walk" });
            graph.Transitions.Add(new MountAnimationTransition { From = "idle", To = "walk", Duration = 0.25f });
            return graph;
        }
    }

    /// <summary>A game resource: its JSON text or raw bytes.</summary>
    private sealed class GameData(object data) : MountResourceLoader
    {
        protected override object? Load() => data;
    }
}
