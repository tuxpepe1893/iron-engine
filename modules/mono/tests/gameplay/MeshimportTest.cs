using Godot;
using Iron.Gameplay;
using System;
using System.IO;
using System.IO.Compression;

public partial class MeshimportTest : Node
{
    // Make a concave L with a reverse boundary loop, in the benchmark's gzip topology format.
    static string Scene(string collision = "Mesh", bool invalid = false)
    {
        using var bytes = new MemoryStream();
        using (var writer = new BinaryWriter(new GZipStream(bytes, CompressionLevel.Fastest, true)))
        {
            writer.Write(6);
            writer.Write(12);
            writer.Write(1);
            for (int i = 0; i < 6; i++) writer.Write(i * 2);
            for (int i = 0; i < 6; i++)
            {
                writer.Write(i);
                writer.Write(i * 2 + 1);
                writer.Write(invalid ? 12 : (i + 1) % 6 * 2);
                writer.Write(0);
                writer.Write((i + 5) % 6);
                writer.Write(i * 2);
                writer.Write((i + 5) % 6 * 2 + 1);
                writer.Write(-1);
            }
            writer.Write(0);
        }
        return $$$"""
            {"RootObject":{"Name":"Floor","Components":[{"__type":"Sandbox.MeshComponent",
              "__guid":"30b92235-d349-45c6-aea6-ad2519ca60c1","Collision":"{{{collision}}}",
              "HideInGame":true,"Color":"0.25,0.5,1,1",
              "Mesh":{"Topology":"{{{Convert.ToBase64String(bytes.ToArray())}}}",
                "Positions":["0,0,10","20,0,10","20,10,10","10,10,10","10,20,10","0,20,10"],
                "TextureCoord":["0,0","0,0","2,0","0,0","2,1","0,0","1,1","0,0","1,2","0,0","0,2","0,0"],
                "MaterialIndex":[0],"Materials":["floor.vmat"]}}]}}
            """;
    }

    static string BlobScene(bool reference, bool truncate = false)
    {
        var json = System.Text.Json.Nodes.JsonNode.Parse(Scene());
        var mesh = json["RootObject"]["Components"][0]["Mesh"].AsObject();
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write(1);
        writer.Write(5);
        void Section(string name, int size)
        {
            var text = System.Text.Encoding.UTF8.GetBytes(name);
            writer.Write(text.Length);
            writer.Write(text);
            writer.Write(size);
        }
        void Vectors(string key, string section, int components)
        {
            var entries = mesh[key].AsArray();
            Section(section, entries.Count * components * 4);
            foreach (var value in entries)
                foreach (string number in value.GetValue<string>().Split(','))
                    writer.Write(float.Parse(number, System.Globalization.CultureInfo.InvariantCulture));
        }
        Section("extra", 4);
        writer.Write(42);
        Vectors("Positions", "positions", 3);
        Vectors("TextureCoord", "texcoord", 2);
        Section("materialindex", 4);
        writer.Write(1);
        Section("topology", 12 + 6 * 4 + 12 * 16 + 4);
        using (var input = new GZipStream(new MemoryStream(Convert.FromBase64String(mesh["Topology"].GetValue<string>())),
                   CompressionMode.Decompress))
            input.CopyTo(bytes);
        if (truncate) bytes.SetLength(bytes.Length - 1);
        mesh.Clear();
        mesh["Materials"] = new System.Text.Json.Nodes.JsonArray("wrong.vmat", "floor.vmat");
        if (!reference)
            mesh["Data"] = Convert.ToBase64String(bytes.ToArray());
        else
        {
            var id = Guid.NewGuid();
            using var table = new MemoryStream();
            using var output = new BinaryWriter(table);
            output.Write(1);
            output.Write(1);
            output.Write(id.ToByteArray());
            output.Write(1);
            output.Write(40L);
            output.Write((int)bytes.Length);
            output.Write(bytes.ToArray());
            mesh["Data"] = new System.Text.Json.Nodes.JsonObject { ["$blob"] = id.ToString() };
            json["__blobdata"] = Convert.ToBase64String(table.ToArray());
        }
        return json.ToJsonString();
    }

    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
    }

    public override void _Ready()
    {
        try
        {
            var result = SboxScene.Parse(Scene());
            var visual = (MeshInstance3D)result.Objects[Guid.Parse("30b92235-d349-45c6-aea6-ad2519ca60c1")];
            Check(result.Warnings.Count == 0 && visual.GetParent() is StaticBody3D && !visual.Visible, "Hidden mesh still collides");
            var mesh = visual.Mesh;
            var material = (StandardMaterial3D)mesh.SurfaceGetMaterial(0);
            Check(material.ResourceName == "floor.vmat" && material.AlbedoColor.G == 0.5f, "Face material and tint");
            var vertices = mesh.GetFaces();
            var uv = mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            Check(vertices.Length == 12 && uv.Length == 12, "Concave polygon triangulation");
            float area = 0;
            for (int i = 0; i < vertices.Length; i++)
            {
                Check(vertices[i].IsEqualApprox(new Vector3(-uv[i].Y, 1, -uv[i].X) * 0.254f), "Corner UV and metre conversion");
                if (i % 3 == 0)
                {
                    var cross = (vertices[i + 2] - vertices[i]).Cross(vertices[i + 1] - vertices[i]);
                    Check(cross.Y > 0, "Upward front face");
                    area += cross.Y / 2;
                }
            }
            Check(Mathf.IsEqualApprox(area, 3 * 0.254f * 0.254f), "Concavity preserved");
            foreach (var reference in new[] { false, true })
            {
                var binary = SboxScene.Parse(BlobScene(reference));
                var surface = binary.Root.GetNode<MeshInstance3D>("Floor/Mesh").Mesh;
                Check(binary.Warnings.Count == 0 && surface.SurfaceGetMaterial(0).ResourceName == "floor.vmat" &&
                    surface.GetFaces().AsSpan().SequenceEqual(vertices) &&
                    surface.SurfaceGetArrays(0)[(int)Mesh.ArrayType.TexUV].AsVector2Array().AsSpan().SequenceEqual(uv),
                    "Inline or referenced mesh sections");
                binary.Root.Free();
            }
            try
            {
                SboxScene.Parse(BlobScene(true, true)).Root.Free();
                throw new Exception("Truncated mesh accepted");
            }
            catch (FormatException) { }
            var packed = new PackedScene();
            Check(packed.Pack(result.Root) == Error.Ok, "Pack mesh scene");
            result.Root.Free();
            var copy = packed.Instantiate();
            Check(copy.GetNode<CollisionShape3D>("Floor/Collider").Shape is ConcavePolygonShape3D shape &&
                shape.GetFaces().Length == 12, "Packed triangle collision");
            copy.Free();
            var noCollision = SboxScene.Parse(Scene("None"));
            Check(noCollision.Root.GetNode("Floor") is not PhysicsBody3D, "Collision disabled");
            noCollision.Root.Free();
            try
            {
                SboxScene.Parse(Scene(invalid: true)).Root.Free();
                throw new Exception("Bad topology accepted");
            }
            catch (FormatException) { }
            GD.Print("IRON_GAMEPLAY_MESHIMPORT_PASS");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError(e.ToString());
            GetTree().Quit(1);
        }
    }
}
