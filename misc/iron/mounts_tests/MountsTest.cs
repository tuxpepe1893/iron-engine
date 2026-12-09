using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        try
        {
            if (_phase == "write") Write();
            else Read();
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
        Check(tag + "unknown-mount-fails", ResourceLoader.Load("mount://nomount/x.png") is null);
    }

    private void Write()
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
        Mounts.SetEnabled("tmount", true);
        Check("re-enabled", ResourceLoader.Exists(picPath));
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
        Check("reload-evicts-old", preReload is { } && preReload.ResourcePath == "", $"{preReload?.ResourcePath}");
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
        CheckLoads();
        CheckContent();
    }
}
