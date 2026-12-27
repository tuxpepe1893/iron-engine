using Godot;
using Iron.Gameplay;
using System;
using System.IO;
using System.IO.Compression;

public partial class TerrainimportTest : Node
{
    const string Folder = "user://terrain_import";
    const string Scene = """
        {"RootObject":{"Name":"Hills","Components":[{"__type":"Sandbox.Terrain",
          "Storage":{"$compiler":"embed","data":{"Resolution":3,"TerrainSize":300,"TerrainHeight":100,
            "Materials":["base.tmat","rock.tmat"],"Maps":{"$blob":"12fa5262-aa06-4a24-8f2a-b0ad364b14c7"}}}}]}}
        """;

    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
    }

    static byte[] Table()
    {
        using var payload = new MemoryStream();
        using var writer = new BinaryWriter(payload);
        writer.Write(1);
        writer.Write(2);
        void Map(string name, int width, Action<BinaryWriter> write)
        {
            using var compressed = new MemoryStream();
            using (var map = new BinaryWriter(new DeflateStream(compressed, CompressionLevel.Fastest, true))) write(map);
            writer.Write(name.Length);
            writer.Write(System.Text.Encoding.UTF8.GetBytes(name));
            writer.Write((byte)width);
            writer.Write(9);
            writer.Write((int)compressed.Length);
            writer.Write(compressed.ToArray());
        }
        Map("heightmap", 2, map =>
        {
            for (int i = 0; i < 9; i++) map.Write(i == 4 ? ushort.MaxValue : (ushort)0);
        });
        Map("splatmap", 4, map =>
        {
            for (int i = 0; i < 9; i++) map.Write(i == 0 ? 1 << 18 : i == 1 ? (1 << 5) | (200 << 10) : 0);
        });
        using var table = new MemoryStream();
        using var output = new BinaryWriter(table);
        output.Write(1);
        output.Write(1);
        output.Write(Guid.Parse("12fa5262-aa06-4a24-8f2a-b0ad364b14c7").ToByteArray());
        output.Write(1);
        output.Write(40L);
        output.Write((int)payload.Length);
        output.Write(payload.ToArray());
        return table.ToArray();
    }

    static void Write(string name, string data)
    {
        using var file = Godot.FileAccess.Open(Folder + "/" + name, Godot.FileAccess.ModeFlags.Write);
        file.StoreString(data);
    }

    public override void _Ready()
    {
        try
        {
            DirAccess.MakeDirRecursiveAbsolute(Folder);
            Write("test.scene", Scene);
            Write("base.tmat", "{}");
            Write("rock.tmat", """{"Metalness":0.25,"UVScale":4,"AlbedoImage":"rock.png"}""");
            var table = Table();
            using (var file = Godot.FileAccess.Open(Folder + "/test.scene_d", Godot.FileAccess.ModeFlags.Write))
                file.StoreBuffer(table);
            var texture = new GradientTexture1D();
            var models = new SboxModels(Folder, path => path == "rock.png" ? texture : null);
            var result = SboxScene.Load(Folder + "/test.scene", models.Resolve);
            Check(result.Warnings.Count == 0 && models.Warnings.Count == 0, "Load terrain sidecar and layers");
            var terrain = result.Root.GetNode<StaticBody3D>("Hills/Terrain");
            var mesh = terrain.GetNode<MeshInstance3D>("Tile_0_0").Mesh;
            var bounds = mesh.GetAabb();
            Check(bounds.Size.IsEqualApprox(new Vector3(5.08f, 2.54f, 5.08f)) &&
                bounds.Position.IsEqualApprox(new Vector3(-6.35f, 0, -6.35f)), "Terrain dimensions and spacing");
            Check(mesh.GetSurfaceCount() == 2 && mesh.GetFaces().Length == 18, "Two layers, three solid quads");
            int rock = mesh.SurfaceGetMaterial(0).ResourceName == "rock.tmat" ? 0 : 1;
            var material = (StandardMaterial3D)mesh.SurfaceGetMaterial(rock);
            Check(material.AlbedoTexture == texture && material.Metallic == 0.25f && material.Uv1Scale.X == 0.25f &&
                mesh.SurfaceGetArrays(rock)[(int)Mesh.ArrayType.Index].AsInt32Array().Length == 6, "Dominant overlay mapping");
            var packed = new PackedScene();
            Check(packed.Pack(result.Root) == Error.Ok, "Pack terrain");
            result.Root.Free();
            var copy = packed.Instantiate();
            var faces = ((ConcavePolygonShape3D)copy.GetNode<CollisionShape3D>("Hills/Terrain/Collision_0_0").Shape).GetFaces();
            Check(faces.Length == 18, "Terrain hole preserved in collision");
            for (int i = 0; i < faces.Length; i += 3)
            {
                var center = (faces[i] + faces[i + 1] + faces[i + 2]) / 3;
                Check(center.X < -3.81f || center.Z < -3.81f, "No triangle covers hole");
                Check((faces[i + 2] - faces[i]).Cross(faces[i + 1] - faces[i]).Y > 0, "Upward front faces");
            }
            copy.Free();
            var noCollision = SboxScene.Parse(Scene.Replace("\"Storage\"", "\"EnableCollision\":false,\"Storage\""), sceneData: table);
            Check(noCollision.Root.GetNode("Hills/Terrain") is not PhysicsBody3D, "Collision disabled");
            noCollision.Root.Free();
            try
            {
                SboxScene.Parse(Scene.Replace("\"Resolution\":3", "\"Resolution\":4"), sceneData: table).Root.Free();
                throw new Exception("Mismatched terrain map size accepted");
            }
            catch (FormatException) { }
            GD.Print("IRON_GAMEPLAY_TERRAINIMPORT_PASS");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
