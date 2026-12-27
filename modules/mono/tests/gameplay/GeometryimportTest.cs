using Godot;
using Iron.Gameplay;
using System;
using System.Text;

public partial class GeometryimportTest : Node
{
    const string Dir = "user://geometry_import";
    const string Gltf = """
        {
          "asset":{"version":"2.0"},
          "scenes":[{"nodes":[0]}],"scene":0,
          "nodes":[{"translation":[1,0,0],"children":[1,2]},
                   {"mesh":0,"name":"High","translation":[0,2,0]},
                   {"mesh":0,"name":"Low","translation":[0,0,4],"scale":[-1,1,1]}],
          "meshes":[{"name":"Triangle","primitives":[{"attributes":{"POSITION":0},"material":0}]}],
          "materials":[{"name":"Paint","pbrMetallicRoughness":{"baseColorFactor":[1,0,0,1]}}],
          "buffers":[{"byteLength":36,"uri":"tri.bin"}],
          "bufferViews":[{"buffer":0,"byteOffset":0,"byteLength":36}],
          "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[0,0,0],"max":[1,1,0]}]
        }
        """;

    const string Fbx = """
        ; FBX 7.4.0 project file
        FBXHeaderExtension: {
            FBXHeaderVersion: 1003
            FBXVersion: 7400
        }
        GlobalSettings: {
            Version: 1000
            Properties70: {
                P: "UnitScaleFactor", "double", "Number", "",100
            }
        }
        Objects: {
            Geometry: 1, "Geometry::Panel", "Mesh" {
                Vertices: *9 { a: 0,0,0,1,0,0,0,1,0 }
                PolygonVertexIndex: *3 { a: 0,1,-3 }
            }
            Model: 2, "Model::Panel_LOD0", "Mesh" {
                Version: 232
                Properties70: {
                    P: "Lcl Translation", "Lcl Translation", "", "A",3,0,0
                }
            }
            Texture: 3, "Texture::Unused", "TextureVideoClip" {
                FileName: "unused.png"
            }
        }
        Connections: {
            C: "OO",1,2
            C: "OO",2,0
        }
        """;

    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    static void Write(string path, string data)
    {
        using var stream = FileAccess.Open(Dir + "/" + path, FileAccess.ModeFlags.Write);
        stream.StoreString(data);
    }

    static void MakeGltf()
    {
        Write("tri.gltf", Gltf);
        byte[] vertices = new byte[36];
        Buffer.BlockCopy(new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, 0, vertices, 0, vertices.Length);
        using (var stream = FileAccess.Open(Dir + "/tri.bin", FileAccess.ModeFlags.Write)) stream.StoreBuffer(vertices);
        string json = Gltf.Replace(",\"uri\":\"tri.bin\"", "");
        while (json.Length % 4 != 0) json += " ";
        using var glb = FileAccess.Open(Dir + "/tri.glb", FileAccess.ModeFlags.Write);
        glb.Store32(0x46546c67);
        glb.Store32(2);
        glb.Store32((uint)(28 + json.Length + vertices.Length));
        glb.Store32((uint)json.Length);
        glb.Store32(0x4e4f534a);
        glb.StoreBuffer(Encoding.UTF8.GetBytes(json));
        glb.Store32((uint)vertices.Length);
        glb.Store32(0x004e4942);
        glb.StoreBuffer(vertices);
    }

    public override void _Ready()
    {
        try
        {
            DirAccess.MakeDirRecursiveAbsolute(Dir);
            MakeGltf();
            Write("panel.fbx", Fbx);
            Write("blue.vmat", """Layer0 { g_vColorTint "[0 0 1 1]" }""");
            Write("part.vmdl", """
                { rootNode = { children = [
                    { _class = "DefaultMaterialGroup" remaps = [ { from = "Paint.vmat" to = "blue.vmat" } ] }
                    { _class = "RenderMeshFile" filename = "tri.glb" import_scale = 2 import_translation = [0,0,10]
                      import_filter = { exclude_by_default = true exception_list = ["High"] } }
                ] } }
                """);
            var models = new SboxModels(Dir);
            var ascii = models.Resolve("panel.fbx");
            Check(ascii != null && ascii.GetFaces().Length == 3 && ascii.GetAabb().Position.IsEqualApprox(new Vector3(3, 0, 0))
                && ascii.GetAabb().Size.DistanceTo(new Vector3(1, 1, 0)) < .0001f, "FBX units and transform " + ascii?.GetAabb());
            var plain = models.Resolve("tri.gltf");
            var packed = models.Resolve("tri.glb");
            Check(plain != null && packed != null && plain.GetSurfaceCount() == 2 &&
                packed.GetAabb().IsEqualApprox(plain.GetAabb()) && plain.GetAabb().Size.DistanceTo(new Vector3(2, 3, 4)) < .0001f &&
                models.Resolve("tri.gltf") == plain, $"nested instances and GLB {plain?.GetSurfaceCount()} {plain?.GetAabb()} {packed?.GetAabb()} " + string.Join(", ", models.Warnings));
            var faces = plain.GetFaces();
            Vector3 Normal(int i) => (faces[i + 2] - faces[i]).Cross(faces[i + 1] - faces[i]).Normalized();
            Check(faces.Length == 6 && Normal(0).IsEqualApprox(Normal(3)), "mirrored winding");
            var scene = SboxScene.Parse("""
                {"GameObjects":[{"Name":"View","Components":[
                  {"__type":"Sandbox.ModelCollider"},
                  {"__type":"Sandbox.ModelRenderer","Model":"part.vmdl"}
                ]}]}
                """, models.Resolve);
            try
            {
                var part = scene.Root.GetNode<MeshInstance3D>("View/Model").Mesh;
                Check(part.GetSurfaceCount() == 1 && part.GetAabb().Position.IsEqualApprox(new Vector3(2, 4.254f, 0))
                    && part.GetAabb().Size.DistanceTo(new Vector3(2, 2, 0)) < .0001f, "ModelDoc filter, scale and translation");
                Check(part.SurfaceGetMaterial(0) == models.ResolveMaterial("blue.vmat"), "material remap");
                Check(scene.Root.GetNode<CollisionShape3D>("View/Collider").Shape is ConcavePolygonShape3D shape &&
                    shape.GetFaces().Length == 3, "filtered collision geometry");
                Check(models.Warnings.Count == 0 && scene.Warnings.Count == 0, string.Join(", ", models.Warnings));
            }
            finally { scene.Root.Free(); }
            Write("bad.gltf", Gltf.Replace("tri.bin", "../tri.bin"));
            Check(models.Resolve("bad.gltf") == null && models.Warnings.Count == 1, "non-local buffer rejected");
            GD.Print("IRON_GAMEPLAY_GEOMETRYIMPORT_PASS");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
