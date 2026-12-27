using Godot;
using Iron.Gameplay;
using System;

public partial class ImportTest : Node
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public override void _Ready()
    {
        try
        {
            const string scene = """
                {"GameObjects":[{"Name":"Crate","Position":"10,20,30","Rotation":"0,0,0.7071068,0.7071068",
                 "Tags":"props, pickable", "__guid":"dbbb4e82-406d-44fc-ab9d-f6c13a5067b3",
                 "Components":[{"__type":"Sandbox.Rigidbody","MassOverride":5,"Gravity":false},
                   {"__type":"Sandbox.BoxCollider","Scale":"30,10,20","Center":"1,0,0"},
                   {"__type":"Sandbox.SphereCollider","Radius":5,"IsTrigger":true},
                   {"__type":"Sandbox.ModelRenderer","Model":"crate.vmdl"},
                   {"__type":"Custom.Unknown"}],
                 "Children":[{"Name":"View","Components":[{"__type":"Sandbox.CameraComponent","ZNear":1}]}]}]}
                """;
            var result = SboxScene.Parse(scene, id => id == "crate.vmdl" ? new BoxMesh() : null);
            AddChild(result.Root);
            var crate = (RigidBody3D)result.Objects[Guid.Parse("dbbb4e82-406d-44fc-ab9d-f6c13a5067b3")];
            Check(crate.Position.IsEqualApprox(new Vector3(-20, 30, -10) * 0.0254f), "position");
            Check((-crate.Basis.Z).IsEqualApprox(Vector3.Left), "rotation");
            Check(crate.Mass == 5 && crate.GravityScale == 0 && crate.Tags.Has("pickable"), "body");
            var collider = crate.GetNode<CollisionShape3D>("Collider");
            Check(((BoxShape3D)collider.Shape).Size.IsEqualApprox(new Vector3(10, 20, 30) * 0.0254f), "box dimensions");
            Check(collider.Position.IsEqualApprox(Vector3.Forward * 0.0254f), "center");
            Check(crate.GetNode<CollisionShape3D>("Trigger/Collider").Shape is SphereShape3D, "trigger");
            Check(crate.GetNode<MeshInstance3D>("Model").Mesh is BoxMesh && result.Warnings.Count == 1, "model and diagnostics");
            Check(Mathf.IsEqualApprox(crate.GetNode<Camera3D>("View/Camera").Near, 0.0254f), "camera");
            var packed = new PackedScene();
            Check(packed.Pack(result.Root) == Error.Ok, "pack");
            var copy = packed.Instantiate();
            Check(copy.HasNode("Crate/View/Camera") && copy.HasNode("Crate/Trigger/Collider"), "owners");
            copy.Free();
            var prefab = SboxScene.Parse("""{"RootObject":{"Name":"Solid","Components":[{"__type":"Sandbox.BoxCollider"}]}}""");
            Check(prefab.Root.GetChild(0) is StaticBody3D, "static prefab");
            prefab.Root.Free();
            try
            {
                SboxScene.Parse("""{"RootObject":{"Name":"Invalid","Position":"0,NaN,1"}}""");
                throw new Exception("accepted invalid transform");
            }
            catch (FormatException) { }
            const string folder = "user://import-test";
            Check(DirAccess.MakeDirRecursiveAbsolute(folder + "/Assets") == Error.Ok, "test directory");
            using (var project = Godot.FileAccess.Open(folder + "/demo.sbproj", Godot.FileAccess.ModeFlags.Write))
                project.StoreString("""{"Metadata":{"StartupScene":"demo.scene"}}""");
            using (var source = Godot.FileAccess.Open(folder + "/Assets/demo.scene", Godot.FileAccess.ModeFlags.Write))
                source.StoreString("""{"GameObjects":[{"Name":"Lamp","Components":[{"__type":"Sandbox.PointLight","Radius":100,"LightColor":"2,0,0,1"}]}]}""");
            var startup = SboxScene.LoadProject(folder + "/demo.sbproj");
            var point = startup.Root.GetNode<OmniLight3D>("Lamp/Light");
            Check(Mathf.IsEqualApprox(point.OmniRange, 2.54f) && point.LightEnergy == 2, "startup lighting");
            startup.Root.Free();
            using (var source = Godot.FileAccess.Open(folder + "/Assets/other.scene", Godot.FileAccess.ModeFlags.Write))
                source.StoreString("""{"GameObjects":[{"Name":"Other"}]}""");
            var alternate = SboxScene.LoadProject(folder + "/demo.sbproj", startupScene: "other.scene");
            Check(alternate.Root.HasNode("Other") && !alternate.Root.HasNode("Lamp"), "select alternate startup scene");
            alternate.Root.Free();
            foreach (string invalid in new[] { "../demo.scene", "res://demo.scene", "/demo.scene", "other.cs" })
            {
                try
                {
                    SboxScene.LoadProject(folder + "/demo.sbproj", startupScene: invalid);
                    throw new Exception("accepted invalid startup scene path");
                }
                catch (FormatException) { }
            }
            GD.Print("IRON_GAMEPLAY_IMPORT_PASS");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError(e.ToString());
            GetTree().Quit(1);
        }
    }
}
