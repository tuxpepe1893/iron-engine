// Thumbnails drawn by a real renderer (run under a virtual display by test_mounts_render.py): the paths a headless run skips.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Iron.Mounting;

public sealed class RenderMount : BaseGameMount
{
    public override string Ident => "rmount";
    public override string Title => "Render";
    protected override void Initialize(InitializeContext context) { IsInstalled = true; }

    protected override Task Mount(MountContext context)
    {
        for (int i = 0; i < 40; i++)
            context.Add(ResourceType.Texture, $"t/{i}.png", new Tex(i));
        context.Add(ResourceType.Texture, "bad/garbage.png", new Bytes([1, 2, 3, 4, 5, 6, 7, 8, 9]));
        context.Add(ResourceType.Texture, "bad/empty.png", new Bytes([]));
        context.Add(ResourceType.Model, "m/empty.model", new EmptyData());
        context.Add(ResourceType.PrefabFile, "p/plain.prefab", new PlainNode());
        context.Add(ResourceType.Scene, "s/node.scene", new RootNode());
        for (int i = 0; i < 20; i++)
            context.Add(ResourceType.Model, $"m/box{i}.model", new Box());
        context.Add(ResourceType.Model, "m/slow.model", new Box());
        context.Add(ResourceType.Model, "m/stuck.model", new Box());
        IsMounted = true;
        return Task.CompletedTask;
    }

    private sealed class Tex(int i) : MountResourceLoader
    {
        protected override object? Load()
        {
            var image = Image.CreateEmpty(8 + i % 50, 40, false, Image.Format.Rgba8);
            image.Fill(new Color(i / 40f, 0.5f, 0.2f));
            return image;
        }
    }
    private sealed class Bytes(byte[] data) : MountResourceLoader { protected override object? Load() => data; }
    private sealed class EmptyData : MountResourceLoader { protected override object? Load() => new MountModelData { Name = "E" }; }
    private sealed class PlainNode : MountResourceLoader { protected override object? Load() => new PrefabBuilder().WithName("p").Create(new Node { Name = "plain" }); }
    private sealed class RootNode : MountResourceLoader { protected override object? Load() => new Node { Name = "x" }; }
    private sealed class Box : MountResourceLoader
    {
        // A node tree, which has no data to hash: it has no content version, so it must not reach the disk cache.
        protected override object? Load()
        {
            var root = new Node3D();
            root.AddChild(new MeshInstance3D { Mesh = new BoxMesh() });
            return root;
        }
    }
}

public partial class RenderProbe : Node
{
    private static void Check(string name, bool ok, string detail = "") => GD.Print(ok ? $"RND_OK {name}" : $"RND_FAIL {name} {detail}");

    public override async void _Ready()
    {
        try { await Run(); }
        catch (Exception e) { GD.Print("RND_FAIL exception " + e); }
        GD.Print("RND_DONE");
        GetTree().Quit(0);
    }

    private static async Task<bool> UntilAsync(Func<bool> done, int ms = 30000)
    {
        for (int waited = 0; waited < ms && !done(); waited += 20)
            await Task.Delay(20);
        return done();
    }

    private async Task Run()
    {
        var cache = System.Environment.GetEnvironmentVariable("IRON_RND_CACHE")!;
        MountUtility.ThumbnailCacheDirectory = cache;
        Mounts.SetPath("rmount", System.Environment.GetEnvironmentVariable("IRON_RND_DIR")!);
        Mounts.SetEnabled("rmount", true);
        Check("can-render", await UntilAsync(() => Mounts.Exists("mount://rmount/t/0.png")) && MountUtility.CanRenderPreviews);

        // A model, a prefab and a scene whose root is not a Node3D: nothing is drawn, and nothing is left behind.
        foreach (var path in new[] { "mount://rmount/p/plain.prefab", "mount://rmount/s/node.scene", "mount://rmount/m/empty.model" })
        {
            var texture = await MountUtility.GetPreviewTextureAsync(path);
            Check("no-picture-" + path.Split('/').Last(), texture is null || MountUtility.GetPreviewSource(path) == MountThumbnailSource.None);
        }

        // A texture that cannot be decoded is a failure without an ERROR line, not a hang.
        var garbage = MountUtility.GetPreviewTextureAsync("mount://rmount/bad/garbage.png");
        var empty = MountUtility.GetPreviewTextureAsync("mount://rmount/bad/empty.png");
        var both = Task.WhenAll(garbage, empty);
        Check("bad-textures-finish", await Task.WhenAny(both, Task.Delay(20000)) == both);
        Check("bad-textures-no-source", MountUtility.GetPreviewSource("mount://rmount/bad/garbage.png") == MountThumbnailSource.None && MountUtility.GetPreviewSource("mount://rmount/bad/empty.png") == MountThumbnailSource.None);

        // A model is drawn, and as it has no content version it is not written to the disk cache.
        var box = await MountUtility.GetPreviewTextureAsync("mount://rmount/m/box0.model");
        Check("model-drawn", box is not null && MountUtility.GetPreviewSource("mount://rmount/m/box0.model") == MountThumbnailSource.Generated);

        // Shaders still compiling (faked, as the precompiled ones never are): the model is drawn again until they are done, and a picture
        // taken while they compile is not returned. Compiling for good: no thumbnail within the bound, and none is kept.
        var pending = Iron.Rendering.Renderer3DStatus.ShadersPending;
        var draws = 0;
        var count = Callable.From(() => draws++);
        RenderingServer.Singleton.Connect(RenderingServerInstance.SignalName.FramePostDraw, count);
        var calls = 0;
        Iron.Rendering.Renderer3DStatus.ShadersPending = () => ++calls < 8;
        var slow = await MountUtility.GetPreviewTextureAsync("mount://rmount/m/slow.model");
        Check("slow-shaders-redrawn", slow is not null && calls >= 8 && draws >= 4, $"calls {calls} draws {draws}");
        Iron.Rendering.Renderer3DStatus.ShadersPending = () => true;
        MountUtility.ThumbnailShaderTimeoutSeconds = 2;
        var stuck = await MountUtility.GetPreviewTextureAsync("mount://rmount/m/stuck.model");
        Check("stuck-shaders-no-picture", stuck is null && MountUtility.GetPreviewSource("mount://rmount/m/stuck.model") == MountThumbnailSource.None);
        MountUtility.ThumbnailShaderTimeoutSeconds = 120;
        Iron.Rendering.Renderer3DStatus.ShadersPending = pending;
        RenderingServer.Singleton.Disconnect(RenderingServerInstance.SignalName.FramePostDraw, count);

        var cached = Directory.Exists(cache) ? Directory.GetFiles(cache, "*.png", SearchOption.AllDirectories).Length : 0;
        var textures = await Task.WhenAll(Enumerable.Range(0, 3).Select(i => MountUtility.GetPreviewTextureAsync($"mount://rmount/t/{i}.png")));
        var afterTextures = Directory.Exists(cache) ? Directory.GetFiles(cache, "*.png", SearchOption.AllDirectories).Length : 0;
        // Image results of a texture loader have no digest either, so none of these is on disk. Nothing in this mount has a version.
        Check("unversioned-not-on-disk", cached == 0 && afterTextures == 0 && textures.All(t => t is not null), $"{cached} {afterTextures}");

        // Disable the mount while models are being drawn: the node trees the loaders built and nobody packed must be freed.
        MountUtility.ClearThumbnailCache();
        for (int i = 1; i < 20; i++)
            MountUtility.GetPreviewTexture($"mount://rmount/m/box{i}.model");
        await Task.Delay(int.Parse(System.Environment.GetEnvironmentVariable("IRON_RND_DELAY") ?? "30"));
        Mounts.SetEnabled("rmount", false);
        await Task.Delay(1500);
        Mounts.SetEnabled("rmount", true);
        Check("reenabled", await UntilAsync(() => Mounts.Exists("mount://rmount/m/box0.model")));
        var again = await MountUtility.GetPreviewTextureAsync("mount://rmount/m/box0.model");
        Check("works-after-reenable", again is not null);
    }
}
