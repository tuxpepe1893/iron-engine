using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Runtime.Loader;
using System.Text.Json;
using Godot;
using Iron.Mounting;

/// <summary>
/// Engine-level test of Iron.Mounting. Runs headless in one of two phases (--phase=write|read, --dir=fixture folder):
/// write creates the fixture files, points the mount at them, loads mount:// resources through ResourceLoader, checks the
/// project settings and mounts.json, and replaces the mount's assembly the way hot reload does; read runs in a new process
/// and finds the mount enabled and installed from mounts.json alone. Prints <c>MNT_OK phase name</c> lines.
/// </summary>
public partial class MountsTest : Node
{
    /// <summary>A load context for a reloaded copy of the game: everything but the game itself comes from the context of the original.</summary>
    private sealed class ReloadContext(AssemblyLoadContext shared) : AssemblyLoadContext("mounts-reload", isCollectible: true)
    {
        protected override System.Reflection.Assembly? Load(System.Reflection.AssemblyName name) =>
            name.Name == "MountsTest" ? null : shared.LoadFromAssemblyName(name);
    }

    private readonly HashSet<string> _failed = new();
    private string _phase = "write";
    private string _dir = "";

    private static void Print(string line)
    {
        GD.Print(line);
        Console.Out.Flush();
    }

    private void Check(string name, bool ok, string detail = "")
    {
        if (ok)
            Print($"MNT_OK {_phase} {name}");
        else if (_failed.Add(name))
            Print($"MNT_FAIL {_phase} {name}: {detail}");
    }

    private static byte[] Wav(int samples, int rate)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write("RIFF"u8.ToArray());
        w.Write(36 + samples * 2);
        w.Write("WAVEfmt "u8.ToArray());
        w.Write(16);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(rate);
        w.Write(rate * 2);
        w.Write((short)2);
        w.Write((short)16);
        w.Write("data"u8.ToArray());
        w.Write(samples * 2);
        for (var i = 0; i < samples; i++)
            w.Write((short)(Math.Sin(i * 0.1) * 8000));
        return stream.ToArray();
    }

    public override void _Ready()
    {
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            if (arg.StartsWith("--phase=")) _phase = arg["--phase=".Length..];
            if (arg.StartsWith("--dir=")) _dir = arg["--dir=".Length..];
        }
        _ = Run();
    }

    private async Task Run()
    {
        try
        {
            if (_phase == "write")
            {
                await Write();
                await CheckMenu();
                await CheckFailedStatus();
            }
            else Read();
            await CheckThumbnails();
        }
        catch (Exception e)
        {
            Print($"MNT_FAIL {_phase} exception: {e}");
            _failed.Add("exception");
        }
        if (_failed.Count > 0)
        {
            GetTree().Quit(1);
            return;
        }
        Print($"MNT_DONE {_phase}");
        GetTree().Quit(0);
    }

    // ----- thumbnails and notices -----

    private static Color Center(Image image) => image.GetPixel(Iron.Mounting.MountUtility.ThumbnailSize / 2, Iron.Mounting.MountUtility.ThumbnailSize / 2);

    private async Task<(Texture2D? Texture, MountThumbnailSource Source)> Preview(string relative)
    {
        var path = "mount://tmount/" + relative;
        var texture = await MountUtility.GetPreviewTextureAsync(path);
        return (texture, MountUtility.GetPreviewSource(path));
    }

    private static bool IsFitted(Texture2D? texture, out Image? image)
    {
        image = texture?.GetImage();
        return image is { } i && i.GetWidth() == MountUtility.ThumbnailSize && i.GetHeight() == MountUtility.ThumbnailSize && i.GetFormat() == Image.Format.Rgba8;
    }

    private async Task CheckThumbnails()
    {
        // Notices: the file the project ships in mounts/tmount, through the mount and through the Mounts API.
        var notices = Mounts.GetThirdPartyNotices("tmount");
        Check("notices", notices is { } && notices.Contains("Libfoo") && notices == Mounts.Get("tmount")!.ThirdPartyNotices && Mounts.GetThirdPartyNotices("nomount") is null, notices ?? "<none>");

        var cache = ProjectSettings.GlobalizePath("user://thumb_cache");
        MountUtility.ThumbnailCacheDirectory = cache;
        MountUtility.ClearThumbnailCache();
        MountUtility.ResetThumbnailStats();
        if (DisplayServer.GetName() == "headless")
            Check("thumb-headless-cannot-render", !MountUtility.CanRenderPreviews, "a headless run has no renderer");
        else
            Check("thumb-headless-cannot-render", true);

        // A thumbnail the mount ships is used for a model, even without a renderer. It is 64x32, so it is fitted: 256x128, centered.
        var (shippedModel, shippedSource) = await Preview("models/quad.model");
        Check("thumb-shipped-model", IsFitted(shippedModel, out var image) && shippedSource == MountThumbnailSource.Shipped && Center(image!).B > 0.9f && Center(image!).R < 0.1f
            && image!.GetPixel(128, 10).A == 0 && image.GetPixel(128, 100).A > 0.9f, $"{shippedModel?.GetImage()?.GetFormat()} {shippedSource} {(shippedModel is null ? "" : Center(shippedModel.GetImage()))}");

        // It wins over generating one from the texture.
        var (shippedTexture, shippedTextureSource) = await Preview("tex/pic.png");
        Check("thumb-shipped-wins", IsFitted(shippedTexture, out image) && shippedTextureSource == MountThumbnailSource.Shipped && Center(image!).G > 0.9f && Center(image!).R < 0.1f, $"{shippedTextureSource}");
        Check("thumb-shipped-api", Mounts.Get("tmount")!.HasShippedThumbnail("tex/pic.png") && !Mounts.Get("tmount")!.HasShippedThumbnail("tex/pic.tga"));

        // A texture without one is scaled down: 4x2 becomes 256x128, centered on transparency; the first pixel (10, 20, 30) is everywhere.
        var before = MountUtility.GetThumbnailStats();
        var (tga, tgaSource) = await Preview("tex/pic.tga");
        var generated = MountUtility.GetThumbnailStats();
        Check("thumb-texture-generated", IsFitted(tga, out image) && tgaSource is MountThumbnailSource.Generated or MountThumbnailSource.Cache && Near(Center(image!).R, 10 / 255f, 0.03f) && Near(Center(image!).B, 30 / 255f, 0.03f)
            && image!.GetPixel(128, 10).A == 0 && image.GetPixel(128, 100).A > 0.9f && image.GetPixel(2, 128).A > 0.9f && image.GetPixel(253, 128).A > 0.9f, $"{tgaSource} {(tga is null ? "" : Center(tga.GetImage()))}");
        if (_phase == "write")
            Check("thumb-texture-source-write", tgaSource == MountThumbnailSource.Generated && generated.Generated == before.Generated + 1, $"{tgaSource} {before} {generated}");
        else
            Check("thumb-disk-cache-across-processes", tgaSource == MountThumbnailSource.Cache && generated.DiskHits == before.DiskHits + 1 && generated.Generated == before.Generated, $"{tgaSource} {before} {generated}");

        // A compressed texture is decompressed first.
        var (dds, ddsSource) = await Preview("tex/bc1.dds");
        Check("thumb-dds", IsFitted(dds, out image) && ddsSource is MountThumbnailSource.Generated or MountThumbnailSource.Cache && Center(image!).R > 0.9f && Center(image!).G < 0.1f && image!.GetPixel(2, 2).A > 0.9f, $"{ddsSource}");

        // Asking again returns the same texture from memory: nothing is generated or read again.
        var held = MountUtility.GetPreviewTexture("mount://tmount/tex/pic.tga");
        var hitsBefore = MountUtility.GetThumbnailStats();
        var again = MountUtility.GetPreviewTexture("mount://tmount/tex/pic.tga");
        var again2 = await MountUtility.GetPreviewTextureAsync("mount://tmount/tex/pic.tga");
        var hitsAfter = MountUtility.GetThumbnailStats();
        Check("thumb-memory-hit", held is not null && ReferenceEquals(held, tga) && ReferenceEquals(again, held) && ReferenceEquals(again2, held)
            && hitsAfter.MemoryHits == hitsBefore.MemoryHits + 2 && hitsAfter.Generated == hitsBefore.Generated && hitsAfter.DiskHits == hitsBefore.DiskHits, $"{hitsBefore} {hitsAfter}");
        Check("thumb-peek", ReferenceEquals(MountUtility.PeekPreviewTexture("mount://tmount/tex/pic.tga"), held) && MountUtility.PeekPreviewTexture("mount://tmount/tex/pic.bmp") is null);

        // Without the memory cache the disk cache answers: the PNG is there, keyed by mount, path and content.
        var files = Directory.Exists(Path.Combine(cache, "tmount")) ? Directory.GetFiles(Path.Combine(cache, "tmount"), "*.png") : [];
        Check("thumb-disk-cache-written", files.Length >= 2, string.Join(",", files));
        MountUtility.ClearThumbnailCache();
        var diskBefore = MountUtility.GetThumbnailStats();
        var (fromDisk, diskSource) = await Preview("tex/pic.tga");
        var diskAfter = MountUtility.GetThumbnailStats();
        Check("thumb-disk-hit", IsFitted(fromDisk, out image) && diskSource == MountThumbnailSource.Cache && diskAfter.DiskHits == diskBefore.DiskHits + 1 && diskAfter.Generated == diskBefore.Generated && !ReferenceEquals(fromDisk, held)
            && Near(Center(image!).R, 10 / 255f, 0.03f), $"{diskSource} {diskBefore} {diskAfter}");

        // A changed file is a new version: the old thumbnail is not used.
        var changing = Path.Combine(_dir, "tex", "changing.png");
        var red = Image.CreateEmpty(16, 16, false, Image.Format.Rgba8);
        red.Fill(new Color(1, 0, 0));
        File.WriteAllBytes(changing, red.SavePngToBuffer());
        Mounts.Refresh("tmount");
        var (first, _) = await Preview("tex/changing.png");
        var firstRed = Center(first!.GetImage()).R > 0.9f;
        var green = Image.CreateEmpty(16, 16, false, Image.Format.Rgba8);
        green.Fill(new Color(0, 1, 0));
        File.WriteAllBytes(changing, green.SavePngToBuffer());
        Mounts.Refresh("tmount");
        var (second, secondSource) = await Preview("tex/changing.png");
        Check("thumb-new-version", firstRed && second is not null && (_phase == "write" ? secondSource == MountThumbnailSource.Generated : secondSource == MountThumbnailSource.Cache) && Center(second.GetImage()).G > 0.9f && Center(second.GetImage()).R < 0.1f, $"{firstRed} {secondSource}");

        // The texture is returned at once and filled in when it is ready, in place; PreviewReady says when.
        var ready = new TaskCompletionSource<string>();
        void OnReady(string path) { if (path.EndsWith("tex/pic.bmp")) ready.TrySetResult(path); }
        MountUtility.PreviewReady += OnReady;
        var placeholder = MountUtility.GetPreviewTexture("mount://tmount/tex/pic.bmp");
        var placeholderImage = placeholder?.GetImage();
        var wasBlank = placeholderImage is { } p && p.GetWidth() == 256 && p.GetPixel(128, 128).A == 0;
        await ready.Task;
        MountUtility.PreviewReady -= OnReady;
        Check("thumb-placeholder-updated-in-place", placeholder is not null && wasBlank && ReferenceEquals(MountUtility.PeekPreviewTexture("mount://tmount/tex/pic.bmp"), placeholder) && Near(Center(placeholder.GetImage()).R, 10 / 255f, 0.03f),
            $"{wasBlank}");

        // The thumbnail of a MountResourceInfo.
        Check("thumb-info-extension", Mounts.GetMetadata("mount://tmount/tex/pic.tga") is { } info && ReferenceEquals(info.GetThumbnail(), MountUtility.GetPreviewTexture("mount://tmount/tex/pic.tga")));

        // A loader's own thumbnail (the scene builds a 32x32 yellow one).
        var (own, ownSource) = await Preview("scenes/level.scene");
        Check("thumb-provider", IsFitted(own, out image) && ownSource == MountThumbnailSource.Provider && Center(image!).R > 0.9f && Center(image!).G > 0.9f && Center(image!).B < 0.1f, $"{ownSource}");

        // A model without a shipped thumbnail needs a renderer: without one (headless) there is none, and a UI shows its type icon.
        // With a renderer (run without --headless) it is drawn offscreen instead: a 256x256 picture with something in it.
        var model = Mounts.GetLoader("mount://tmount/models/two_triangles.glb")!;
        if (MountUtility.CanRenderPreviews)
        {
            var (drawn, drawnSource) = await Preview("models/two_triangles.glb");
            var opaque = 0;
            if (IsFitted(drawn, out image))
                for (var y = 0; y < 256; y += 8)
                    for (var x = 0; x < 256; x += 8)
                        if (image!.GetPixel(x, y).A > 0.5f)
                            opaque++;
            Check("thumb-model-generated", drawnSource == MountThumbnailSource.Generated && opaque > 4, $"{drawnSource} {opaque}");
            Check("thumb-model-fallback", true);
        }
        else
        {
            Check("thumb-model-fallback", !MountUtility.CanPreview(model) && MountUtility.GetPreviewTexture(model) is null && await MountUtility.GetPreviewTextureAsync(model.Path) is null && MountUtility.GetPreviewSource(model.Path) == MountThumbnailSource.None);
        }
        Check("thumb-sound-none", MountUtility.GetPreviewTexture("mount://tmount/audio/tone.ogg") is null && MountUtility.GetPreviewTexture("mount://tmount/nope.png") is null && MountUtility.GetPreviewTexture("mount://nomount/x.png") is null);

        // GenerateThumbs writes the layout a mount ships: {path}.png, 256x256, generated even where one is shipped already.
        var output = Path.Combine(Path.GetTempPath(), "iron-mounts-thumbs-" + Guid.NewGuid().ToString("N"));
        try
        {
            var written = await MountUtility.GenerateThumbs("tmount", output, ResourceType.Texture);
            var picFile = Path.Combine(output, "tex", "pic.png.png");
            var tgaFile = Path.Combine(output, "tex", "pic.tga.png");
            var picImage = File.Exists(picFile) ? Image.LoadFromFile(picFile) : null;
            Check("thumb-generate-files", written >= 12 && File.Exists(tgaFile) && picImage is { } && picImage.GetWidth() == 256 && picImage.GetHeight() == 256 && picImage.GetPixel(128, 128).R > 0.9f && picImage.GetPixel(128, 128).G < 0.1f,
                $"{written} written, {picFile} {File.Exists(picFile)}");
            var one = await MountUtility.GenerateThumb("mount://tmount/tex/pic.bmp", output);
            Check("thumb-generate-one", one && File.Exists(Path.Combine(output, "tex", "pic.bmp.png")) && !await MountUtility.GenerateThumb("mount://tmount/nope.png", output));
        }
        finally
        {
            if (Directory.Exists(output))
                Directory.Delete(output, recursive: true);
        }
    }


    private static MeshInstance3D? FindMesh(Node node)
    {
        if (node is MeshInstance3D mesh)
            return mesh;
        foreach (var child in node.GetChildren())
            if (FindMesh(child) is { } found)
                return found;
        return null;
    }

    private static bool Near(float a, float b, float tolerance = 0.02f) => Math.Abs(a - b) <= tolerance;

    private static int[] Indices(ArrayMesh mesh, int surface) => mesh.SurfaceGetArrays(surface)[(int)Mesh.ArrayType.Index].AsInt32Array();

    private static int VertexCount(ArrayMesh mesh, int surface) => mesh.SurfaceGetArrays(surface)[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length;

    private PackedScene? LoadScene(string path)
    {
        var scene = ResourceLoader.Load(path) as PackedScene;
        if (scene is null)
            Check("load " + path, false, "not a PackedScene");
        return scene;
    }

    private void CheckModels(string tag = "")
    {
        Check(tag + "model-type", ResourceLoader.GetResourceType("mount://tmount/models/two_triangles.glb") == "PackedScene" && ResourceLoader.GetResourceType("mount://tmount/scenes/level.scene") == "PackedScene",
            ResourceLoader.GetResourceType("mount://tmount/models/two_triangles.glb"));

        // GLB through Godot's glTF importer, from memory: two primitives, two materials, the first with an embedded texture.
        if (LoadScene("mount://tmount/models/two_triangles.glb") is { } glb)
        {
            var root = glb.Instantiate();
            AddChild(root);
            var mesh = FindMesh(root)?.Mesh as ArrayMesh;
            Check(tag + "glb-scene", mesh is not null && root is Node3D, root.GetClass());
            Check(tag + "glb-surfaces", mesh is { } m && m.GetSurfaceCount() == 2 && VertexCount(m, 0) == 3 && Indices(m, 1).Length == 3, $"{mesh?.GetSurfaceCount()}");
            var red = mesh?.SurfaceGetMaterial(0) as BaseMaterial3D;
            var green = mesh?.SurfaceGetMaterial(1) as BaseMaterial3D;
            Check(tag + "glb-materials", red is { } && green is { } && Near(red.AlbedoColor.R, 1) && Near(red.AlbedoColor.G, 0) && Near(green.AlbedoColor.G, 1) && Near(green.AlbedoColor.R, 0),
                $"{red?.AlbedoColor} {green?.AlbedoColor}");
            Check(tag + "glb-texture", red?.AlbedoTexture is { } t && t.GetWidth() == 2 && t.GetHeight() == 2, $"{red?.AlbedoTexture?.GetWidth()}");
            RemoveChild(root);
            root.Free();
        }

        // glTF text with the buffer in a data: URI.
        if (LoadScene("mount://tmount/models/two_triangles.gltf") is { } gltf)
        {
            var root = gltf.Instantiate();
            var mesh = FindMesh(root)?.Mesh as ArrayMesh;
            Check(tag + "gltf-embedded", mesh is { } m && m.GetSurfaceCount() == 2 && m.SurfaceGetMaterial(1) is BaseMaterial3D, $"{mesh?.GetSurfaceCount()}");
            root.Free();
        }

        // OBJ: two surfaces (one per material), materials and the texture from the MTL (relative to the model's folder).
        if (LoadScene("mount://tmount/models/parts.obj") is { } obj)
        {
            var root = obj.Instantiate();
            var mesh = FindMesh(root)?.Mesh as ArrayMesh;
            Check(tag + "obj-surfaces", mesh is { } m && m.GetSurfaceCount() == 2 && VertexCount(m, 0) == 4 && Indices(m, 0).Length == 6 && VertexCount(m, 1) == 3 && Indices(m, 1).Length == 3 && m.SurfaceGetName(0) == "red",
                $"{mesh?.GetSurfaceCount()}");
            var red = mesh?.SurfaceGetMaterial(0) as BaseMaterial3D;
            var blue = mesh?.SurfaceGetMaterial(1) as BaseMaterial3D;
            Check(tag + "obj-materials", red is { } && blue is { } && Near(red.AlbedoColor.R, 1) && Near(blue.AlbedoColor.B, 1), $"{red?.AlbedoColor} {blue?.AlbedoColor}");
            Check(tag + "obj-texture", red?.AlbedoTexture is { } t && t.GetWidth() == 8 && t.GetHeight() == 4, $"{red?.AlbedoTexture}");
            root.Free();
        }

        // Raw geometry a loader builds (MountModelData).
        if (LoadScene("mount://tmount/models/quad.model") is { } quad)
        {
            var root = quad.Instantiate();
            var node = FindMesh(root);
            var mesh = node?.Mesh as ArrayMesh;
            var gold = mesh?.SurfaceGetMaterial(0) as StandardMaterial3D;
            var glass = mesh?.SurfaceGetMaterial(1) as StandardMaterial3D;
            Check(tag + "model-data", mesh is { } m && m.GetSurfaceCount() == 2 && node!.Name == "Quad" && Near(m.GetAabb().Size.X, 2) && Near(m.GetAabb().Size.Y, 1) && Near(m.GetAabb().Size.Z, 1)
                && gold is { } && Near(gold.Metallic, 1) && Near(gold.Roughness, 0.3f) && glass is { Transparency: BaseMaterial3D.TransparencyEnum.Alpha }, $"{mesh?.GetAabb()} {gold?.Metallic} {glass?.Transparency}");
            Check(tag + "model-data-normals", mesh is not null && mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Normal].AsVector3Array() is { Length: 4 } normals && Near(normals[0].Z, 1f), "normals are computed, facing +Z");
            root.Free();
        }

        // A loader that builds nodes.
        if (LoadScene("mount://tmount/models/node.model") is { } statue)
        {
            var root = statue.Instantiate();
            Check(tag + "model-node", root.Name == "Statue" && root.GetChildCount() == 2 && root.GetNodeOrNull("Head") is MeshInstance3D, root.Name);
            root.Free();
        }

        var material = ResourceLoader.Load("mount://tmount/materials/gold.material") as StandardMaterial3D;
        Check(tag + "material-data", material is { } && Near(material.Metallic, 1) && Near(material.AlbedoColor.G, 0.8f), $"{material}");
    }

    private static T? Find<T>(Node root, string path) where T : Node => root.GetNodeOrNull<T>(path);

    private void CheckRichModels(string tag = "")
    {
        if (LoadScene("mount://tmount/models/rig.model") is not { } rig)
            return;

        var root = rig.Instantiate();
        AddChild(root);
        var body = root as MeshInstance3D;
        var mesh = body?.Mesh as ArrayMesh;
        var skeleton = Find<Skeleton3D>(root, "Skeleton");
        Check(tag + "skinned-model", body is { } && body.Name == "Rig" && skeleton is { } && skeleton.GetBoneCount() == 2 && skeleton.GetBoneName(1) == "arm" && skeleton.GetBoneParent(1) == 0 && Near(skeleton.GetBoneRest(1).Origin.Y, 1)
            && body.Skeleton.ToString() == "Skeleton" && body.Skin is { } skin && skin.GetBindCount() == 2 && body.GetNodeOrNull(body.Skeleton) == skeleton, $"{skeleton?.GetBoneCount()} {body?.Skeleton} {body?.Skin}");

        var arrays = mesh?.SurfaceGetArrays(0);
        var bones = arrays?[(int)Mesh.ArrayType.Bones].AsInt32Array() ?? [];
        var weights = arrays?[(int)Mesh.ArrayType.Weights].AsFloat32Array() ?? [];
        Check(tag + "skinned-weights", bones.Length == 16 && weights.Length == 16 && bones[8] == 1 && bones[9] == 0 && Near(weights[8], 0.75f) && Near(weights[9], 0.25f) && Near(weights[0], 1f), $"{bones.Length} {string.Join(",", weights.Take(12))}");

        var collision = Find<StaticBody3D>(root, "Collision");
        var box = Find<CollisionShape3D>(root, "Collision/Shape0");
        var hull = Find<CollisionShape3D>(root, "Collision/Shape1")?.Shape as ConvexPolygonShape3D;
        var triangles = Find<CollisionShape3D>(root, "Collision/Shape2")?.Shape as ConcavePolygonShape3D;
        Check(tag + "skinned-collision", collision is { } && collision.GetChildCount() == 3 && box?.Shape is BoxShape3D boxShape && boxShape.Size == new Vector3(1, 2, 1) && Near(box.Position.Y, 1)
            && hull is { } && hull.Points.Length == 5 && triangles is { } && triangles.Data.Length == 6
            && collision.PhysicsMaterialOverride is { } physics && Near(physics.Friction, 0.25f) && Near(physics.Bounce, 0.5f), $"{collision?.GetChildCount()} {hull?.Points.Length} {triangles?.Data.Length}");

        var lod = Find<MeshInstance3D>(root, "Lod1");
        Check(tag + "skinned-lod", lod is { } && lod.Mesh is ArrayMesh far && VertexCount(far, 0) == 3 && Near(lod.VisibilityRangeBegin, 10) && Near(lod.VisibilityRangeEnd, 0) && Near(body!.VisibilityRangeEnd, 10) && Near(body.VisibilityRangeBegin, 0)
            && lod.Skeleton.ToString() == "../Skeleton" && lod.Skin is not null, $"{lod?.VisibilityRangeBegin} {body?.VisibilityRangeEnd} {lod?.Skeleton}");

        var player = Find<AnimationPlayer>(root, "AnimationPlayer");
        var walk = player?.GetAnimation("walk");
        Check(tag + "skinned-animation", player is { } && walk is { } && walk.GetTrackCount() == 2 && Near((float)walk.Length, 1) && walk.LoopMode == Animation.LoopModeEnum.Linear && walk.TrackGetPath(0).ToString() == "Skeleton:arm"
            && walk.TrackGetType(0) == Animation.TrackType.Rotation3D && walk.TrackGetType(1) == Animation.TrackType.Position3D, $"{walk?.GetTrackCount()} {walk?.Length}");

        // The tracks address the model's own skeleton: playing the clip halfway moves the bones.
        player!.Play("walk");
        player.Advance(0.5);
        var rotation = skeleton!.GetBonePose(1).Basis.GetRotationQuaternion();
        Check(tag + "skinned-animation-plays", Near(rotation.Z, 0.7071f) && Near(rotation.W, 0.7071f) && Near(skeleton.GetBonePose(0).Origin.X, 1f), $"{rotation} {skeleton.GetBonePose(0).Origin}");

        var material = mesh?.SurfaceGetMaterial(0) as StandardMaterial3D;
        Check(tag + "pbr-maps", material is { NormalEnabled: true, EmissionEnabled: true } && material.NormalTexture?.GetWidth() == 8 && Near(material.NormalScale, 2f) && material.RoughnessTexture?.GetHeight() == 4 && material.MetallicTexture?.GetWidth() == 8
            && material.GetFeature(BaseMaterial3D.Feature.AmbientOcclusion) && material.GetTexture(BaseMaterial3D.TextureParam.AmbientOcclusion)?.GetWidth() == 8
            && material.EmissionTexture?.GetWidth() == 8 && Near(material.Emission.G, 0.5f) && Near(material.EmissionEnergyMultiplier, 3f), $"{material}");
        var tangents = arrays?[(int)Mesh.ArrayType.Tangent].AsFloat32Array() ?? [];
        Check(tag + "pbr-tangents", tangents.Length == 16 && Near(tangents[0], 1f) && Near(tangents[1], 0f) && Near(tangents[3], 1f), $"{string.Join(",", tangents.Take(4))}");
        RemoveChild(root);
        root.Free();

        // An effect is not solid: the same model has no collision.
        if (LoadScene("mount://tmount/models/smoke.model") is { } smoke)
        {
            var effect = smoke.Instantiate();
            Check(tag + "effect-no-collision", Find<StaticBody3D>(effect, "Collision") is null && Find<Skeleton3D>(effect, "Skeleton") is not null, effect.GetChildCount().ToString());
            effect.Free();
        }
    }

    private void CheckAnimation(string tag = "")
    {
        Check(tag + "animation-types", ResourceLoader.GetResourceType("mount://tmount/anim/rig.skeleton") == "PackedScene" && ResourceLoader.GetResourceType("mount://tmount/anim/run.anim") == "Animation"
            && ResourceLoader.GetResourceType("mount://tmount/anim/locomotion.graph") == "AnimationNodeStateMachine" && ResourceLoader.GetResourceType("mount://tmount/data/item.gameres") == "Resource");

        if (LoadScene("mount://tmount/anim/rig.skeleton") is { } scene)
        {
            var root = scene.Instantiate();
            Check(tag + "skeleton-scene", root is Skeleton3D skeleton && skeleton.Name == "Skeleton" && skeleton.GetBoneCount() == 2 && skeleton.FindBone("arm") == 1, root.GetClass());
            root.Free();
        }

        var run = ResourceLoader.Load("mount://tmount/anim/run.anim") as Animation;
        Check(tag + "animation-clip", run is { } && Near((float)run.Length, 2) && run.GetTrackCount() == 1 && run.TrackGetType(0) == Animation.TrackType.Scale3D && run.TrackGetPath(0).ToString() == "Skeleton:arm"
            && run.TrackGetKeyCount(0) == 2 && run.LoopMode == Animation.LoopModeEnum.None, $"{run}");

        var graph = ResourceLoader.Load("mount://tmount/anim/locomotion.graph") as AnimationNodeStateMachine;
        Check(tag + "animation-graph", graph is { } && graph.HasNode("idle") && graph.GetNode("walk") is AnimationNodeAnimation { Animation: { } clip } && clip.ToString() == "walk" && graph.HasTransition("idle", "walk")
            && Near(Enumerable.Range(0, graph.GetTransitionCount()).Where(i => graph.GetTransitionFrom(i) == "idle" && graph.GetTransitionTo(i) == "walk").Select(i => (float)graph.GetTransition(i).XfadeTime).FirstOrDefault(), 0.25f) && graph.HasTransition("Start", "idle") && !graph.HasTransition("Start", "walk"), $"{graph}");
    }

    /// <summary>Loads of a disabled and of an unknown mount give placeholders (one warning per mount, which the driver counts). Returns the texture.</summary>
    private Texture2D CheckMissingFallbacks(string picPath)
    {
        var texture = ResourceLoader.Load(picPath) as Texture2D;
        var image = texture?.GetImage();
        Check("fallback-texture", texture is ImageTexture && texture.GetWidth() == 64 && texture.HasMeta("missing_mount") && texture.GetMeta("missing_mount").AsString() == "tmount" && texture.ResourcePath == picPath
            && image!.GetPixel(0, 0) == new Color(1, 0, 1) && image.GetPixel(8, 0) == new Color(0, 0, 0) && image.GetPixel(8, 8) == new Color(1, 0, 1), $"{texture}");

        var model = ResourceLoader.Load("mount://tmount/models/quad.model") as PackedScene;
        var root = model?.Instantiate();
        Check("fallback-model", root is Node3D && root.Name == "MissingMount" && root.GetChildCount() == 1 && root.GetChild<MeshInstance3D>(0).Mesh is ArrayMesh { } mesh && mesh.GetSurfaceCount() == 0, $"{root}");
        root?.Free();

        var material = ResourceLoader.Load("mount://tmount/materials/gold.material") as StandardMaterial3D;
        Check("fallback-material", material is { AlbedoTexture: ImageTexture { } albedo } && albedo.GetWidth() == 64, $"{material}");

        var sound = ResourceLoader.Load("mount://tmount/audio/tone.ogg") as AudioStream;
        Check("fallback-sound", sound is { } && Near((float)sound.GetLength(), 0.1f, 0.01f), $"{sound} {sound?.GetLength()}");

        var unknown = ResourceLoader.Load("mount://notinstalled/anything/at/all.png") as Texture2D;
        var data = ResourceLoader.Load("mount://tmount/data/item.gameres");
        Check("fallback-unknown-mount", unknown is { } && unknown.GetMeta("missing_mount").AsString() == "notinstalled" && data is { } && data.GetMeta("missing_mount").AsString() == "tmount" && !data.HasMeta("data"), $"{unknown} {data}");

        ProjectSettings.SetSetting(Mounts.MissingFallbackSetting, false);
        var off = ResourceLoader.Load("mount://tmount/tex/pic.bmp");
        ProjectSettings.SetSetting(Mounts.MissingFallbackSetting, true);
        Check("fallback-setting-off", off is null && !Mounts.Exists(picPath), $"{off}");
        return texture!;
    }

    private void CheckGameResources(string tag = "")
    {
        var item = ResourceLoader.Load("mount://tmount/data/item.gameres");
        var data = item?.GetMeta("data", new Variant()).AsGodotDictionary();
        Check(tag + "game-resource", data is { } && data["name"].AsString() == "Crate" && Near((float)data["weight"].AsDouble(), 2.5f) && data["stack"].VariantType == Variant.Type.Int && data["stack"].AsInt64() == 4 && data["weight"].VariantType == Variant.Type.Float && !data["fragile"].AsBool()
            && data["tags"].AsGodotArray().Count == 2 && data["size"].AsGodotDictionary()["y"].AsInt64() == 2 && item!.GetMeta("mount_path").AsString() == "mount://tmount/data/item.gameres", $"{data}");

        var raw = ResourceLoader.Load("mount://tmount/data/raw.gameres");
        Check(tag + "game-resource-bytes", raw is { } && !raw.HasMeta("data") && raw.GetMeta("bytes").AsByteArray().Length == 3, $"{raw}");
    }

    private void CheckFlagsAndTags(string tag = "")
    {
        static string[] Names(MountResourceInfo[] found) => found.Select(info => info.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray();

        var fx = Mounts.Find("tmount", new MountResourceQuery { Text = "tag:fx" });
        var effects = Mounts.Find("tmount", new MountResourceQuery { Text = "flag:effect" });
        var smoke = Mounts.GetMetadata("mount://tmount/models/smoke.model");
        Check(tag + "find-tags-flags", Names(fx).SequenceEqual(["smoke"]) && Names(effects).SequenceEqual(["smoke"]) && smoke is { } info && info.Flags == ResourceFlags.Effect && info.Tags.SequenceEqual(["fx"])
            && Names(Mounts.Find("tmount", new MountResourceQuery { Text = "character", Type = ResourceType.Model })).SequenceEqual(["rig"]), string.Join(",", Names(fx)));

        var hidden = Mounts.Find("tmount", new MountResourceQuery { Text = "debug" });
        var shown = Mounts.Find("tmount", new MountResourceQuery { Text = "debug", IncludeDeveloperOnly = true });
        var all = Mounts.Find("tmount", new MountResourceQuery { Type = ResourceType.Model });
        Check(tag + "find-hides-developer", hidden.Length == 0 && Names(shown).SequenceEqual(["debug"]) && shown[0].Flags == (ResourceFlags.DeveloperOnly | ResourceFlags.NeverRagdoll) && !Names(all).Contains("debug"), string.Join(",", Names(all)));
    }

    private void CheckScenes(string tag = "")
    {
        if (LoadScene("mount://tmount/scenes/level.scene") is { } level)
        {
            var root = level.Instantiate();
            AddChild(root);
            var floor = root.GetNodeOrNull<MeshInstance3D>("Floor");
            Check(tag + "scene-built", root.Name == "Level" && root.GetNodeOrNull<Node3D>("Spawn") is { } spawn && spawn.Position == new Vector3(1, 2, 3) && floor?.Mesh is BoxMesh box && box.Size == new Vector3(10, 1, 10),
                root.Name);
            Check(tag + "scene-in-tree", root.IsInsideTree() && floor!.GetAabb().Size == new Vector3(10, 1, 10), $"{floor?.GetAabb()}");
            RemoveChild(root);
            root.Free();
        }
        Check(tag + "scene-title", Mounts.GetMetadata("mount://tmount/scenes/level.scene") is { Title: "Test Level", Type: ResourceType.Scene, Name: "level" }, $"{Mounts.GetMetadata("mount://tmount/scenes/level.scene")?.Title}");

        if (LoadScene("mount://tmount/prefabs/crate.prefab") is { } crate)
        {
            var root = crate.Instantiate();
            Check(tag + "prefab-built", root.Name == "crate" && root.GetNodeOrNull<MeshInstance3D>("Body") is { } && root is Node3D, root.Name);
            Check(tag + "prefab-metadata", PrefabBuilder.GetMetadata(crate, "Title") == "Crate" && PrefabBuilder.GetMetadata(crate, "Group") == "props" && PrefabBuilder.GetMetadata(crate, "Nope") is null,
                PrefabBuilder.GetMetadata(crate, "Title") ?? "<none>");
            root.Free();
        }
    }

    private void CheckTextures(string tag = "")
    {
        // DDS: block compressed formats keep their format; the pixels are checked after the engine decompresses them.
        Image? Decompressed(string name, out Texture2D? texture, out Image? original)
        {
            texture = ResourceLoader.Load("mount://tmount/tex/" + name) as Texture2D;
            original = texture?.GetImage();
            var copy = original is null ? null : (Image)original.Duplicate();
            if (copy is not null && copy.IsCompressed())
                copy.Decompress();
            return copy;
        }

        var pixel = Decompressed("bc1.dds", out var bc1, out var bc1Image);
        Check(tag + "dds-bc1", bc1 is { } && bc1.GetWidth() == 8 && bc1.GetHeight() == 8 && bc1Image!.GetFormat() == Image.Format.Dxt1 && bc1Image.HasMipmaps() && bc1Image.GetMipmapCount() == 3,
            $"{bc1?.GetWidth()}x{bc1?.GetHeight()} {bc1Image?.GetFormat()} mips {bc1Image?.GetMipmapCount()}");
        Check(tag + "dds-bc1-pixel", pixel is { } && Near(pixel.GetPixel(0, 0).R, 1) && Near(pixel.GetPixel(7, 7).G, 0) && Near(pixel.GetPixel(3, 5).R, 1), $"{pixel?.GetPixel(0, 0)}");

        pixel = Decompressed("bc3.dds", out var bc3, out var bc3Image);
        Check(tag + "dds-bc3", bc3 is { } && bc3.GetWidth() == 4 && bc3Image!.GetFormat() == Image.Format.Dxt5 && !bc3Image.HasMipmaps(), $"{bc3Image?.GetFormat()}");
        Check(tag + "dds-bc3-pixel", pixel is { } && Near(pixel.GetPixel(1, 1).R, 1) && Near(pixel.GetPixel(1, 1).A, 200 / 255f), $"{pixel?.GetPixel(1, 1)}");

        pixel = Decompressed("bc5.dds", out var bc5, out var bc5Image);
        Check(tag + "dds-bc5", bc5 is { } && bc5Image!.GetFormat() == Image.Format.RgtcRg, $"{bc5Image?.GetFormat()}");
        Check(tag + "dds-bc5-pixel", pixel is { } && Near(pixel.GetPixel(2, 2).R, 1) && Near(pixel.GetPixel(2, 2).G, 128 / 255f), $"{pixel?.GetPixel(2, 2)}");

        Decompressed("bc7.dds", out var bc7, out var bc7Image);
        Check(tag + "dds-bc7", bc7 is { } && bc7.GetWidth() == 8 && bc7Image!.GetFormat() == Image.Format.BptcRgba && bc7Image.GetMipmapCount() == 3, $"{bc7Image?.GetFormat()}");

        pixel = Decompressed("rgba8.dds", out var rgba, out var rgbaImage);
        Check(tag + "dds-rgba8", rgba is { } && rgba.GetWidth() == 4 && rgba.GetHeight() == 2 && pixel is { } && pixel.GetPixel(0, 0).ToRgba32() == new Color(10 / 255f, 20 / 255f, 30 / 255f, 40 / 255f).ToRgba32() && pixel.GetPixel(1, 0).ToRgba32() == new Color(200 / 255f, 100 / 255f, 50 / 255f, 1f).ToRgba32(),
            $"{pixel?.GetPixel(0, 0)} {pixel?.GetPixel(1, 0)}");

        pixel = Decompressed("bgra8_legacy.dds", out _, out _);
        Check(tag + "dds-bgra-legacy", pixel is { } && pixel.GetPixel(0, 0).ToRgba32() == new Color(10 / 255f, 20 / 255f, 30 / 255f, 40 / 255f).ToRgba32() && pixel.GetPixel(3, 1).ToRgba32() == new Color(200 / 255f, 100 / 255f, 50 / 255f, 1f).ToRgba32(),
            $"{pixel?.GetPixel(0, 0)}");

        pixel = Decompressed("bgr8_legacy.dds", out _, out _);
        Check(tag + "dds-bgr-legacy", pixel is { } && pixel.GetPixel(1, 1).ToRgba32() == new Color(200 / 255f, 100 / 255f, 50 / 255f).ToRgba32(), $"{pixel?.GetPixel(1, 1)}");

        pixel = Decompressed("alpha8.dds", out _, out _);
        Check(tag + "dds-alpha8", pixel is { } && Near(pixel.GetPixel(0, 0).A, 77 / 255f) && Near(pixel.GetPixel(0, 0).R, 1), $"{pixel?.GetPixel(0, 0)}");

        // The other formats Godot decodes at run time.
        pixel = Decompressed("pic.tga", out var tga, out _);
        Check(tag + "tga", tga is { } && tga.GetWidth() == 4 && tga.GetHeight() == 2 && pixel is { } && Near(pixel.GetPixel(0, 0).R, 10 / 255f) && Near(pixel.GetPixel(0, 0).B, 30 / 255f), $"{pixel?.GetPixel(0, 0)}");
        pixel = Decompressed("pic.bmp", out var bmp, out _);
        Check(tag + "bmp", bmp is { } && bmp.GetWidth() == 4 && bmp.GetHeight() == 2 && pixel is { } && Near(pixel.GetPixel(0, 0).R, 10 / 255f) && Near(pixel.GetPixel(0, 0).B, 30 / 255f), $"{pixel?.GetPixel(0, 0)}");
        pixel = Decompressed("pic.webp", out var webp, out _);
        Check(tag + "webp", webp is { } && webp.GetWidth() == 8 && webp.GetHeight() == 4 && pixel is { } && Near(pixel.GetPixel(0, 0).R, 1, 0.05f), $"{webp?.GetWidth()}");
        pixel = Decompressed("pic.jpg", out var jpg, out _);
        Check(tag + "jpg", jpg is { } && jpg.GetWidth() == 8 && jpg.GetHeight() == 4 && pixel is { } && pixel.GetPixel(0, 0).R > 0.9f, $"{jpg?.GetWidth()}");
    }

    private void CheckAudio(string tag = "")
    {
        var ogg = ResourceLoader.Load("mount://tmount/audio/tone.ogg") as AudioStreamOggVorbis;
        Check(tag + "ogg", ogg is { } && Math.Abs(ogg.GetLength() - 0.5) < 0.06, $"{ogg?.GetLength()}");
        var mp3 = ResourceLoader.Load("mount://tmount/audio/tone.mp3") as AudioStreamMP3;
        Check(tag + "mp3", mp3 is { } && Math.Abs(mp3.GetLength() - 0.5) < 0.1, $"{mp3?.GetLength()}");
        Check(tag + "audio-type", ResourceLoader.GetResourceType("mount://tmount/audio/tone.ogg") == "AudioStream", ResourceLoader.GetResourceType("mount://tmount/audio/tone.ogg"));
    }

    private void CheckContent(string tag = "")
    {
        CheckModels(tag);
        CheckRichModels(tag);
        CheckAnimation(tag);
        CheckGameResources(tag);
        CheckFlagsAndTags(tag);
        CheckScenes(tag);
        CheckTextures(tag);
        CheckAudio(tag);
    }

    private void CheckLoads(string tag = "")
    {
        var tex = ResourceLoader.Load("mount://tmount/tex/pic.png") as Texture2D;
        Check(tag + "texture", tex is { } && tex.GetWidth() == 8 && tex.GetHeight() == 4, $"got {tex?.GetWidth()}x{tex?.GetHeight()}");
        var sound = ResourceLoader.Load("mount://tmount/audio/beep.wav") as AudioStreamWav;
        Check(tag + "audio", sound is { } && Math.Abs(sound.GetLength() - 0.5) < 0.01, $"got {sound?.GetLength()}");
        var text = ResourceLoader.Load("mount://tmount/readme.txt");
        Check(tag + "text", text is { } && text.GetMeta("text").AsString() == "hello mount", $"got {text?.GetMeta("text", "<none>")}");
        Check(tag + "exists", ResourceLoader.Exists("mount://tmount/tex/pic.png") && !ResourceLoader.Exists("mount://tmount/nope.png"));
        Check(tag + "resource-type", ResourceLoader.GetResourceType("mount://tmount/tex/pic.png") == "Texture2D", ResourceLoader.GetResourceType("mount://tmount/tex/pic.png"));
        Check(tag + "missing-fails", ResourceLoader.Load("mount://tmount/nope.png") is null);
        Check(tag + "unknown-mount-fails", Mounts.Load("mount://nomount/x.png", out var unknownError) is null && unknownError == Error.FileNotFound && ResourceLoader.Load("mount://nomount/x.png").HasMeta("missing_mount"), $"{unknownError}");
    }

    private async Task Write()
    {
        // Project settings: the one the project sets, and the one it leaves at its default, are registered.
        var enabled = ProjectSettings.GetSetting("mounts/enabled").AsStringArray();
        Check("setting-enabled", enabled.SequenceEqual(new[] { "tmount" }), string.Join(",", enabled));
        Check("setting-default-registered", ProjectSettings.HasSetting("mounts/enable_installed_by_default") && !ProjectSettings.GetSetting("mounts/enable_installed_by_default").AsBool());
        Check("setting-listed", ProjectSettings.Singleton.GetPropertyList().Any(p => p["name"].AsString() == "mounts/enabled"));

        // Discovery found the mount in the game assembly; the setting enables it, but it is not installed yet.
        var mount = Mounts.Get("tmount");
        Check("discovered", mount is not null);
        Check("not-installed-yet", mount is { IsInstalled: false } && Mounts.IsEnabled("tmount"));

        // Fixture files, written by the engine itself.
        Directory.CreateDirectory(Path.Combine(_dir, "tex"));
        Directory.CreateDirectory(Path.Combine(_dir, "audio"));
        var image = Image.CreateEmpty(8, 4, false, Image.Format.Rgba8);
        image.Fill(new Color(1, 0, 0));
        File.WriteAllBytes(Path.Combine(_dir, "tex", "pic.png"), image.SavePngToBuffer());
        File.WriteAllBytes(Path.Combine(_dir, "tex", "pic.webp"), image.SaveWebpToBuffer(false, 1.0f));
        File.WriteAllBytes(Path.Combine(_dir, "tex", "pic.jpg"), image.SaveJpgToBuffer(0.95f));
        File.WriteAllBytes(Path.Combine(_dir, "audio", "beep.wav"), Wav(4000, 8000));
        File.WriteAllText(Path.Combine(_dir, "readme.txt"), "hello mount");

        Mounts.SetPath("tmount", _dir);
        Mounts.Refresh("tmount");
        Check("installed-after-path", Mounts.Get("tmount") is { IsInstalled: true });
        CheckLoads();
        CheckContent();
        Check("state-ready", Mounts.Get("tmount")?.State == MountState.Ready, Mounts.Get("tmount")?.State.ToString() ?? "");

        // mounts.json is written and has the path and the enabled flag.
        var file = ProjectSettings.GlobalizePath(Mounts.SettingsFilePath);
        Mounts.SetEnabled("tmount", true);
        Check("json-written", File.Exists(file), file);
        if (File.Exists(file))
        {
            var text = File.ReadAllText(file);
            using var doc = JsonDocument.Parse(text);
            var entry = doc.RootElement.GetProperty("mounts").EnumerateObject().FirstOrDefault(p => p.Name == "tmount").Value;
            Check("json-contents", entry.ValueKind == JsonValueKind.Object && entry.GetProperty("path").GetString() == _dir && entry.GetProperty("enabled").GetBoolean(), text);
        }

        // Disable and enable again: mount:// stops resolving, then comes back. What the mount made is taken out of
        // ResourceLoader's cache when it is disabled, as s&box destroys the resources of a disabled mount.
        const string picPath = "mount://tmount/tex/pic.png";
        var held = ResourceLoader.Load(picPath) as Texture2D;
        var heldScene = ResourceLoader.Load("mount://tmount/scenes/level.scene") as PackedScene;
        Check("cache-holds-path", held is { } && held.ResourcePath == picPath && heldScene is { } && heldScene.ResourcePath == "mount://tmount/scenes/level.scene" && ReferenceEquals(held, ResourceLoader.Load(picPath)),
            held?.ResourcePath ?? "<null>");
        var unloadedBefore = TestMount.ScenesUnloaded;

        // Mounts.Load itself returns one resource per mount resource while it is alive, and does not build a new one per call.
        var direct1 = Mounts.Load(picPath, out _);
        var direct2 = Mounts.Load(picPath, out _);
        Check("load-returns-same-resource", direct1 is not null && ReferenceEquals(direct1, direct2) && ReferenceEquals(direct1, held), "Mounts.Load twice");
        var parallelLoads = Enumerable.Range(0, 16).Select(_ => System.Threading.Tasks.Task.Run(() => Mounts.Load<Resource>("mount://tmount/tex/pic.tga"))).ToArray();
        System.Threading.Tasks.Task.WaitAll(parallelLoads);
        Check("concurrent-loads-share-one-resource", parallelLoads.Select(t => t.Result).Distinct().Count() == 1 && parallelLoads[0].Result is not null, "16 concurrent loads");

        // Disabling the mount while a threaded request is in flight: the finished resource must not stay cached under the path.
        const string slowPath = "mount://tmount/slow/slow.bin";
        ResourceLoader.LoadThreadedRequest(slowPath);
        System.Threading.Thread.Sleep(300);
        Mounts.SetEnabled("tmount", false);
        Mounts.SetEnabled("tmount", true);
        Mounts.SetEnabled("tmount", false);
        var inflightDeadline = Time.GetTicksMsec() + 5000;
        while (ResourceLoader.LoadThreadedGetStatus(slowPath) == ResourceLoader.ThreadLoadStatus.InProgress && Time.GetTicksMsec() < inflightDeadline)
            OS.DelayMsec(20);
        var inflight = ResourceLoader.LoadThreadedGet(slowPath);
        Check("inflight-load-not-cached-after-disable", !ResourceLoader.Exists(slowPath) && (inflight is null || inflight.ResourcePath == ""), $"exists {ResourceLoader.Exists(slowPath)} path '{inflight?.ResourcePath}'");
        Mounts.SetEnabled("tmount", true);

        Mounts.SetEnabled("tmount", false);
        Check("disabled-unloads", !Mounts.Exists(picPath) && !ResourceLoader.Exists(picPath) && Mounts.Get("tmount")?.State == MountState.Disabled);
        Check("cache-evicted-on-disable", held!.ResourcePath == "" && heldScene!.ResourcePath == "", $"{held.ResourcePath} {heldScene?.ResourcePath}");
        var probe = heldScene!.Instantiate();
        Check("old-reference-valid", held.GetWidth() == 8 && probe.Name == "Level", "the texture and scene still work for their holders");
        probe.Free();
        Check("scene-unloaded-callback", TestMount.ScenesUnloaded == unloadedBefore + 1, $"{TestMount.ScenesUnloaded} vs {unloadedBefore}");
        var placeholder = CheckMissingFallbacks(picPath);
        Mounts.SetEnabled("tmount", true);
        Check("fallback-replaced-on-enable", placeholder.ResourcePath == "" && ResourceLoader.Load(picPath) is Texture2D { } real && real.GetWidth() == 8 && !real.HasMeta("missing_mount"), $"'{placeholder.ResourcePath}'");
        Check("re-enabled", ResourceLoader.Exists(picPath));

        // ResourceLoader.Exists must agree with Mounts.Exists at every moment, including right after the mount is
        // enabled while it is still indexing on another thread (issue 254).
        var disagreements = new List<string>();
        for (var i = 0; i < 300 && disagreements.Count == 0; i++)
        {
            Mounts.SetEnabled("tmount", false);
            Mounts.SetEnabled("tmount", true);
            var other = (i % 2 == 0) ? System.Threading.Tasks.Task.Run(() => Mounts.Exists(picPath)) : null;
            var viaLoader = ResourceLoader.Exists(picPath);
            var viaMounts = Mounts.Exists(picPath);
            if (viaLoader != viaMounts || !viaLoader)
                disagreements.Add($"iteration {i}: ResourceLoader.Exists={viaLoader} Mounts.Exists={viaMounts}");
            other?.Wait();
        }
        Check("exists-agrees-while-indexing", disagreements.Count == 0, string.Join("; ", disagreements));
        var again = ResourceLoader.Load(picPath) as Texture2D;
        Check("reload-new-instance", again is { } && !ReferenceEquals(again, held) && again.ResourcePath == picPath && again.GetWidth() == 8, "a load after enabling again builds a new resource");
        Mounts.Refresh("tmount");
        Check("refresh-evicts", again!.ResourcePath == "" && ResourceLoader.Load(picPath) is Texture2D fresh && !ReferenceEquals(fresh, again), "refreshing the mount takes its resources out of the cache");

        // Assembly reload: a new copy of the game assembly in a collectible context replaces the mount of the old one.
        var before = Mounts.Get("tmount")!;
        var preReload = ResourceLoader.Load(picPath) as Texture2D;
        var location = ProjectSettings.GlobalizePath("res://.iron/mono/temp/bin/Debug/MountsTest.dll");
        Check("assembly-file", File.Exists(location), location);
        var context = new ReloadContext(AssemblyLoadContext.GetLoadContext(typeof(TestMount).Assembly)!);
        var copy = context.LoadFromAssemblyPath(location);
        Check("copy-is-other-assembly", copy != typeof(TestMount).Assembly);
        Mounts.OnGameAssemblyLoaded(copy);
        var after = Mounts.Get("tmount");
        Check("reload-replaced", after is not null && !ReferenceEquals(after, before) && after.GetType().Assembly == copy,
            $"mount type is in {after?.GetType().Assembly.GetName()} (copy {copy.GetName()}, original {typeof(TestMount).Assembly.GetHashCode()}, copy {copy.GetHashCode()}, now {after?.GetType().Assembly.GetHashCode()}); mount types in the copy: {MountHost.FindMountTypes(copy).Length}; {Describe(copy)}");
        Check("reload-still-enabled", Mounts.IsEnabled("tmount"));
        // A module with several mounts registers them in parallel, so the old mount can be shut down on a pool thread; then its cache
        // entries are evicted by the main thread on the next frame.
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        Check("reload-evicts-old", preReload is { } && preReload.ResourcePath == "", $"{preReload?.ResourcePath} before {before.State} {before.IsMounted} after {Mounts.Get("tmount")?.State} same {ReferenceEquals(before, Mounts.Get("tmount"))}");
        CheckLoads("reload-");
        CheckContent("reload-");
        Check("reload-shut-down-old", !before.IsMounted);
    }

    private static string Describe(System.Reflection.Assembly copy)
    {
        try
        {
            var type = copy.GetType("TestMount");
            var baseType = type?.BaseType;
            return $"TestMount={type is not null}, base={baseType?.FullName} in {baseType?.Assembly.Location} ({AssemblyLoadContext.GetLoadContext(baseType?.Assembly ?? copy)?.Name}), ours in {typeof(Iron.Mounting.BaseGameMount).Assembly.Location} ({AssemblyLoadContext.GetLoadContext(typeof(Iron.Mounting.BaseGameMount).Assembly)?.Name}), same={baseType == typeof(Iron.Mounting.BaseGameMount)}";
        }
        catch (Exception e)
        {
            return e.ToString();
        }
    }

    private void Read()
    {
        // A new process: mounts.json alone enables the mount and gives it its path.
        var mount = Mounts.Get("tmount");
        Check("discovered", mount is not null);
        Check("installed-from-json", mount is { IsInstalled: true } && Mounts.IsEnabled("tmount"));
        var menu = MountsMenu.Create();
        AddChild(menu);
        var row = menu.GetNodeOrNull<HBoxContainer>("Mount_tmount");
        Check("menu-persisted", row is not null && row.GetNode<CheckBox>("Enabled").ButtonPressed && row.GetNode<LineEdit>("Path").Text == _dir && Mounts.GetStatus("tmount") is MountStatus.Mounting or MountStatus.Mounted
            && Mounts.GetPath("tmount") == _dir, $"{row?.GetNode<LineEdit>("Path").Text} {Mounts.GetStatus("tmount")}");
        menu.Free();
        CheckLoads();
        CheckContent();
    }

    // ----- the player's menu -----

    private static string RowText(Control menu, string child) => menu.GetNode<Control>("Mount_tmount/" + child) switch
    {
        Label label => label.Text,
        LineEdit edit => edit.Text,
        _ => "",
    };

    private async Task CheckMenu()
    {
        var menu = MountsMenu.Create();
        AddChild(menu);
        var enabled = menu.GetNode<CheckBox>("Mount_tmount/Enabled");
        var path = menu.GetNode<LineEdit>("Mount_tmount/Path");
        Check("menu-row", menu.GetChildCount() == 2 && menu.HasNode("Mount_fmount") && enabled.Text == "Test Mount" && enabled.ButtonPressed && path.Text == _dir && RowText(menu, "Status") == "Mounted"
            && Mounts.GetStatus("tmount") == MountStatus.Mounted, $"{menu.GetChildCount()} '{path.Text}' '{RowText(menu, "Status")}'");

        // The check box is the player's choice and is saved.
        enabled.ButtonPressed = false;
        await Frames(3);
        var json = File.ReadAllText(ProjectSettings.GlobalizePath(Mounts.SettingsFilePath));
        Check("menu-disable", !Mounts.IsEnabled("tmount") && Mounts.GetStatus("tmount") == MountStatus.Installed && RowText(menu, "Status") == "Installed" && json.Contains("\"enabled\": false"), $"{Mounts.GetStatus("tmount")} {json}");
        enabled.ButtonPressed = true;
        Check("menu-enable", Mounts.IsEnabled("tmount") && Mounts.GetStatus("tmount") == MountStatus.Mounted && enabled.ButtonPressed, $"{Mounts.GetStatus("tmount")}");

        // A wrong install path: the game is not found. The right one finds it again. Both are saved.
        path.Text = Path.Combine(_dir, "nowhere");
        path.EmitSignal(LineEdit.SignalName.TextSubmitted, path.Text);
        await Frames(3);
        Check("menu-wrong-path", Mounts.GetStatus("tmount") == MountStatus.NotInstalled && RowText(menu, "Status") == "Not installed" && Mounts.GetPath("tmount") == path.Text
            && File.ReadAllText(ProjectSettings.GlobalizePath(Mounts.SettingsFilePath)).Contains("nowhere"), $"{Mounts.GetStatus("tmount")} {RowText(menu, "Status")}");
        path.Text = $"  {_dir}\t";
        path.EmitSignal(LineEdit.SignalName.TextSubmitted, path.Text);
        _ = Mounts.Exists("mount://tmount/readme.txt");
        await Frames(3);
        Check("menu-right-path", Mounts.GetStatus("tmount") == MountStatus.Mounted && RowText(menu, "Status") == "Mounted" && Mounts.GetPath("tmount") == _dir
            && File.ReadAllText(ProjectSettings.GlobalizePath(Mounts.SettingsFilePath)).Contains($"\"path\": \"{_dir.Replace("\\", "\\\\")}\""), $"{Mounts.GetStatus("tmount")} '{Mounts.GetPath("tmount")}'");

        // The menu follows changes made in code (through the mount events, a frame later) while it is in the tree.
        Mounts.SetEnabled("tmount", false);
        await Frames(3);
        Check("menu-follows-code", !enabled.ButtonPressed && RowText(menu, "Status") == "Installed", $"{enabled.ButtonPressed} {RowText(menu, "Status")}");

        // Out of the tree it stops listening; back in the tree it catches up, and a menu that never enters the tree listens to nothing.
        RemoveChild(menu);
        Mounts.SetEnabled("tmount", true);
        await Frames(3);
        var stale = !enabled.ButtonPressed && RowText(menu, "Status") == "Installed";
        var never = MountsMenu.Create();
        Mounts.SetEnabled("tmount", false);
        await Frames(3);
        var neverStale = never.GetNode<CheckBox>("Mount_tmount/Enabled").ButtonPressed;
        AddChild(menu);
        await Frames(3);
        Check("menu-reparent", stale && neverStale && !enabled.ButtonPressed && RowText(menu, "Status") == "Installed" && menu.IsInsideTree(), $"{stale} {neverStale} {enabled.ButtonPressed} {RowText(menu, "Status")}");
        never.Free();
        Mounts.SetEnabled("tmount", true);
        _ = Mounts.Exists("mount://tmount/readme.txt");
        RemoveChild(menu);
        menu.Free();
    }

    private async Task Frames(int count)
    {
        for (var i = 0; i < count; i++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    /// <summary>A mount whose game is found and whose indexing throws (it is found like TestMount; only the menu test turns it on).</summary>
    public sealed class FailingMount : BaseGameMount
    {
        public override string Ident => "fmount";
        public override string Title => "Failing Mount";

        protected override void Initialize(InitializeContext context) => IsInstalled = true;

        protected override Task Mount(MountContext context) => throw new InvalidOperationException("the archive is corrupt");
    }

    private async Task CheckFailedStatus()
    {
        var menu = MountsMenu.Create();
        AddChild(menu);
        var row = menu.GetNodeOrNull<HBoxContainer>("Mount_fmount");

        // Turning it on in the menu fails to index it: the row says Error and the tooltip says why.
        row?.GetNode<CheckBox>("Enabled").SetPressed(true);
        for (var i = 0; i < 100 && Mounts.GetStatus("fmount") != MountStatus.Failed; i++)
        {
            _ = Mounts.Exists("mount://fmount/x");
            await Task.Delay(20);
        }
        await Frames(3);
        var label = row?.GetNode<Label>("Status");
        Check("menu-error", Mounts.GetStatus("fmount") == MountStatus.Failed && label?.Text == "Error" && label.TooltipText.Contains("the archive is corrupt"), $"{Mounts.GetStatus("fmount")} '{label?.Text}' '{label?.TooltipText}'");
        RemoveChild(menu);
        menu.Free();
    }
}
