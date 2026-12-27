using Godot;
using Iron.Gameplay;
using System;

public partial class ModelimportTest : Node
{
    static void Check(bool ok, string why)
    {
        if (!ok) throw new Exception(why);
    }

    static void Write(string path, string data)
    {
        using var file = FileAccess.Open(path, FileAccess.ModeFlags.Write);
        file.StoreString(data);
    }

    public override void _Ready()
    {
        try
        {
            const string model = """"
                <!-- kv3 encoding:text:version{abc} format:modeldoc30:version{def} -->
                { rootNode = { children = [
                    { _class = "RenderMeshList" children = [
                        { _class = "RenderPrimitiveBox" name = "box" dimensions = [10,20,30] origin = [2,3,4] },
                        { _class = "RenderPrimitiveSphere" name = "far" radius = 200 },
                    ] },
                    { _class = "LODGroup" meshes = ["box"] },
                ] importer_notes = """
                import note
                """ } }
                """";
            const float unit = SboxScene.MetresPerInch;
            var mesh = SboxModels.Parse(model);
            Check(mesh?.GetSurfaceCount() == 1, "LOD selection");
            var bounds = mesh.GetAabb();
            Check(bounds.Size.IsEqualApprox(new Vector3(20, 30, 10) * unit), "box dimensions");
            Check(bounds.GetCenter().IsEqualApprox(new Vector3(-3, 4, -2) * unit), "box position");
            var parts = SboxModels.Parse("""
                { rootNode = { children = [
                    { _class = "RenderPrimitiveSphere" radius = 2 segments_u = 16 segments_v = 8 },
                    { _class = "RenderPrimitivePlane" width = 10 height = 6 angles = [0,90,0] }
                ] } }
                """);
            Check(parts?.GetSurfaceCount() == 2 && parts.GetAabb().Size.IsEqualApprox(new Vector3(10,4,6) * unit),
                "combined surfaces and rotation");
            try { SboxModels.Parse("{ rootNode = ["); throw new Exception("accepted invalid KV3"); }
            catch (FormatException) { }

            const string dir = "user://model_test";
            DirAccess.MakeDirRecursiveAbsolute(dir + "/Assets");
            Write(dir + "/project.sbproj", """{"Metadata":{"StartupScene":"main.scene"}}""");
            Write(dir + "/Assets/main.scene", """
                {"GameObjects":[{"Name":"Model","Components":[{"__type":"Sandbox.ModelRenderer","Model":"part.vmdl"}]}]}
                """);
            Write(dir + "/Assets/part.vmdl", """
                { rootNode = { children = [
                    { _class = "RenderMeshFile" filename = "part.obj" import_scale = 2 import_translation = [0,0,5] }
                ] } }
                """);
            Write(dir + "/Assets/part.obj", "v 0 0 0\nv 10 0 0\nv 0 20 0\nf -3 -2 -1\n");
            var scene = SboxScene.LoadProject(dir + "/project.sbproj");
            try
            {
                Check(scene.Warnings.Count == 0, string.Join(", ", scene.Warnings));
                var loaded = scene.Root.GetNode<MeshInstance3D>("Model/Model").Mesh;
                var vertices = loaded.GetFaces();
                Check(vertices.Length == 3 && vertices[0].IsEqualApprox(new Vector3(0, 5, 0) * unit)
                    && vertices[1].IsEqualApprox(new Vector3(-40, 5, 0) * unit)
                    && vertices[2].IsEqualApprox(new Vector3(0, 5, -20) * unit), "OBJ scale and winding");
                Check(Mathf.IsEqualApprox(loaded.GetAabb().Position.Y, 5 * unit), "OBJ translation");
            }
            finally { scene.Root.Free(); }
            var models = new SboxModels(dir + "/Assets");
            Check(models.Resolve("../Assets/part.obj") == null, "relative traversal");
            Check(ReferenceEquals(models.Resolve("part.obj"), models.Resolve("part.obj")), "mesh cache");
            Write(dir + "/Assets/paint.vmat", """Layer0 { g_vColorTint "[1 1 1 1]" }""");
            var styled = SboxScene.Parse("""
                {"GameObjects":[
                    {"Name":"Plain","Components":[{"__type":"Sandbox.ModelRenderer","Model":"part.obj"}]},
                    {"Name":"Teal","Components":[{"__type":"Sandbox.ModelRenderer","Model":"part.obj",
                     "MaterialOverride":"paint.vmat","Tint":"0.25,0.75,1,0.5","RenderType":"Off"}]},
                    {"Name":"Gold","Components":[{"__type":"Sandbox.ModelRenderer","Model":"part.obj",
                     "Tint":"1,0.5,0,1","RenderType":"TwoSided"}]}
                ]}
                """, models.Resolve);
            try
            {
                var teal = styled.Root.GetNode<MeshInstance3D>("Teal/Model");
                var gold = styled.Root.GetNode<MeshInstance3D>("Gold/Model");
                var plain = styled.Root.GetNode<MeshInstance3D>("Plain/Model");
                Check(styled.Warnings.Count == 0 && teal.Mesh == plain.Mesh && plain.MaterialOverride == null &&
                    teal.MaterialOverride is BaseMaterial3D paint && paint.AlbedoColor == new Color(.25f,.75f,1,.5f) &&
                    paint.Transparency == BaseMaterial3D.TransparencyEnum.Alpha &&
                    models.ResolveMaterial("paint.vmat").AlbedoColor == Colors.White &&
                    teal.CastShadow == GeometryInstance3D.ShadowCastingSetting.Off &&
                    gold.GetSurfaceOverrideMaterial(0) is BaseMaterial3D yellow && yellow.AlbedoColor == new Color(1,.5f,0,1) &&
                    gold.CastShadow == GeometryInstance3D.ShadowCastingSetting.DoubleSided,
                    "Per-instance tint, shadow settings and VMAT override: " + string.Join(", ", styled.Warnings));
            }
            finally { styled.Root.Free(); }
            GD.Print("IRON_GAMEPLAY_MODELIMPORT_PASS");
            GetTree().Quit();
        }
        catch (Exception ex)
        {
            GD.PushError(ex.ToString());
            GetTree().Quit(1);
        }
    }
}
