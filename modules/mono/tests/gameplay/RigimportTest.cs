using Godot;
using Iron.Gameplay;
using System;
using System.Linq;
using System.Text;

public partial class RigimportTest : Node
{
    const string Dir = "user://rig_import";
    const string Gltf = """
        {
          "asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0,2]}],
          "nodes":[{"name":"base","children":[1]},{"name":"tip","translation":[0,1,0]},
                   {"name":"Body","mesh":0,"skin":0}],
          "skins":[{"inverseBindMatrices":3,"skeleton":0,"joints":[0,1]}],
          "meshes":[{"name":"BodyMesh","extras":{"targetNames":["stretch"]},"weights":[0],
              "primitives":[{"attributes":{"POSITION":0,"JOINTS_0":1,"WEIGHTS_0":2},
                             "material":0,"targets":[{"POSITION":6}]}]}],
          "materials":[{"name":"Paint"}],
          "animations":[{"name":"wave","samplers":[{"input":4,"output":5,"interpolation":"LINEAR"}],
                         "channels":[{"sampler":0,"target":{"node":1,"path":"translation"}}]}],
          "buffers":[{"byteLength":292,"uri":"actor.bin"}],
          "bufferViews":[{"buffer":0,"byteOffset":0,"byteLength":36},
                         {"buffer":0,"byteOffset":36,"byteLength":12},
                         {"buffer":0,"byteOffset":48,"byteLength":48},
                         {"buffer":0,"byteOffset":96,"byteLength":128},
                         {"buffer":0,"byteOffset":224,"byteLength":8},
                         {"buffer":0,"byteOffset":232,"byteLength":24},
                         {"buffer":0,"byteOffset":256,"byteLength":36}],
          "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[-1,0,0],"max":[1,1,0]},
                       {"bufferView":1,"componentType":5121,"count":3,"type":"VEC4"},
                       {"bufferView":2,"componentType":5126,"count":3,"type":"VEC4"},
                       {"bufferView":3,"componentType":5126,"count":2,"type":"MAT4"},
                       {"bufferView":4,"componentType":5126,"count":2,"type":"SCALAR","min":[0],"max":[1]},
                       {"bufferView":5,"componentType":5126,"count":2,"type":"VEC3"},
                       {"bufferView":6,"componentType":5126,"count":3,"type":"VEC3","min":[0,0,0],"max":[0,0.25,0]}]
        }
        """;

    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
    }

    static void Write(string path, string text)
    {
        using var stream = FileAccess.Open(Dir + "/" + path, FileAccess.ModeFlags.Write);
        stream.StoreString(text);
    }

    static void Assets()
    {
        DirAccess.MakeDirRecursiveAbsolute(Dir);
        byte[] data = new byte[292];
        void Floats(int offset, params float[] values) => Buffer.BlockCopy(values, 0, data, offset, values.Length * 4);
        Floats(0, -1,0,0, 1,0,0, 0,1,0);
        data[44] = 1; // The top vertex follows the second joint.
        Floats(48, 1,0,0,0, 1,0,0,0, 1,0,0,0);
        Floats(96, 1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1);
        Floats(160, 1,0,0,0, 0,1,0,0, 0,0,1,0, 0,-1,0,1);
        Floats(224, 0,1, 0,1,0, 1,1,0);
        Floats(280, 0,.25f,0);
        using (var bin = FileAccess.Open(Dir + "/actor.bin", FileAccess.ModeFlags.Write)) bin.StoreBuffer(data);
        Write("external.gltf", Gltf);
        string json = Gltf.Replace(",\"uri\":\"actor.bin\"", "");
        while (json.Length % 4 != 0) json += " ";
        using (var glb = FileAccess.Open(Dir + "/actor.glb", FileAccess.ModeFlags.Write))
        {
            glb.Store32(0x46546c67);
            glb.Store32(2);
            glb.Store32((uint)(28 + json.Length + data.Length));
            glb.Store32((uint)json.Length);
            glb.Store32(0x4e4f534a);
            glb.StoreBuffer(Encoding.UTF8.GetBytes(json));
            glb.Store32((uint)data.Length);
            glb.Store32(0x004e4942);
            glb.StoreBuffer(data);
        }
        Write("blue.vmat", """Layer0 { g_vColorTint "[0 0 1 1]" }""");
        Write("worker.vmdl", """
            { rootNode = { children = [
                { _class = "LODGroup" meshes = ["Best"] }
                { _class = "DefaultMaterialGroup" remaps = [{ from = "Paint.vmat" to = "blue.vmat" }] }
                { _class = "RenderMeshFile" name = "Best" filename = "actor.fbx" import_scale = 2
                    import_translation = [0,0,10] import_filter = { exclude_by_default = true exception_list = ["Body"] } }
                { _class = "RenderMeshFile" name = "Low" filename = "unused.fbx" }
            ] } }
            """);
    }

    public override async void _Ready()
    {
        try
        {
            Assets();
            var models = new SboxModels(Dir);
            var packed = models.ResolveRig("worker.vmdl");
            Check(packed != null && models.ResolveRig("worker.vmdl") == packed && models.ResolveRig("external.gltf") != null,
                "converted GLB and glTF " + string.Join(", ", models.Warnings));
            var scene = SboxScene.Parse("""
                {"GameObjects":[
                  {"Name":"Actor","Components":[{"__type":"Sandbox.SkinnedModelRenderer","Model":"worker.vmdl",
                     "CreateBoneObjects":true,"Sequence":{"Name":"wave","Looping":false},"Morphs":{"stretch":0.5}}]},
                  {"Name":"Copy","Components":[{"__type":"Sandbox.AnimatedModelComponent","Model":"worker.vmdl",
                     "Sequence":{"Name":"wave","Looping":true}}]}
                ]}
                """, models.Resolve);
            AddChild(scene.Root);
            Check(scene.Warnings.Count == 0 && models.Warnings.Count == 0,
                string.Join(", ", scene.Warnings.Concat(models.Warnings)));
            var actor = scene.Root.GetNode("Actor").GetComponent<SkinnedModelRenderer>();
            var copy = scene.Root.GetNode("Copy").GetComponent<SkinnedModelRenderer>();
            var mesh = actor.Rig.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>().Single();
            Check(mesh.Skin.GetBindCount() == 2 && mesh.GetNode(mesh.Skeleton) == actor.Skeleton &&
                mesh.GetActiveMaterial(0) == models.ResolveMaterial("blue.vmat") &&
                Mathf.IsEqualApprox(mesh.GetBlendShapeValue(0), .5f) &&
                actor.Rig.Scale.IsEqualApprox(Vector3.One * 2) && actor.Rig.Position.IsEqualApprox(Vector3.Up * .254f),
                "skin, morph, material and ModelDoc pose");
            Check(actor.Skeleton != copy.Skeleton && actor.Player.GetAnimation("wave") != copy.Player.GetAnimation("wave") &&
                copy.Player.GetAnimation("wave").LoopMode == Animation.LoopModeEnum.Linear, "independent clips");
            actor.PlaybackRate = copy.PlaybackRate = 0;
            actor.Sequence.TimeNormalized = .5f;
            for (int i = 0; i < 4; ++i) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(actor.TryGetBoneTransformLocal("tip", out var tip) && tip.Origin.IsEqualApprox(new Vector3(.5f, 1, 0))
                && copy.TryGetBoneTransformLocal("tip", out var original) && original.Origin.IsEqualApprox(Vector3.Up)
                && actor.GetBoneObject("tip").GlobalPosition.IsEqualApprox(new Vector3(1, 2.254f, 0)),
                "animated bone, attachment and independent playback");
            if (DisplayServer.GetName() != "headless")
            {
                using var baked = mesh.BakeMeshFromCurrentSkeletonPose();
                Check(baked.GetFaces().Any(p => p.DistanceTo(new Vector3(.5f, 1, 0)) < .001f), "weighted vertex deformation");
            }
            scene.Root.Free();
            Write("escape.gltf", Gltf.Replace("actor.bin", "../actor.bin"));
            Write("bad.gltf", Gltf.Replace("\"path\":\"translation\"", "\"path\":\"pointer\""));
            Check(models.ResolveRig("escape.gltf") == null && models.ResolveRig("bad.gltf") == null &&
                models.ResolveRig("untrusted.tscn") == null, "invalid source path or animation target");
            GD.Print("IRON_GAMEPLAY_RIGIMPORT_PASS");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
