using Godot;
using Iron.Gameplay;
using System;

public partial class SurfacesTest : Node
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
    }

    static void AddFace(ArrayMesh mesh, float x, Material material, bool indexed)
    {
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = new Vector3[]
        {
            new(x - 2, 0, -2), new(x + 2, 0, -2), new(x, 0, 2)
        };
        if (indexed) arrays[(int)Mesh.ArrayType.Index] = new int[] { 0, 1, 2 };
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, material);
    }

    public override async void _Ready()
    {
        try
        {
            const string root = "user://surface_test";
            DirAccess.MakeDirRecursiveAbsolute(root + "/surfaces");
            static void Write(string name, string value)
            {
                using var file = Godot.FileAccess.Open(root + "/" + name, Godot.FileAccess.ModeFlags.Write);
                file.StoreString(value);
            }
            Write("surfaces/wood.surface", """
                {"Friction":0.5,"Density":600,"SoundCollection":{"FootLeft":"wood.sound"}}
                """);
            Write("surfaces/metal.sheet.surface", """
                {"BaseSurface":"surfaces/wood.surface","Friction":0.1,"Elasticity":0.8,"RollingResistance":0.15,
                 "Density":500,"AudioSurface":"Metal","SoundCollection":{"ImpactHard":"metal.sound"}}
                """);
            Write("wood.vmat", """Layer0 { SystemAttributes { PhysicsSurfaceProperties "Wood" } }""");
            Write("metal.vmat", """Layer0 { SystemAttributes { PhysicsSurfaceProperties "metal.sheet" } }""");
            var assets = new SboxModels(root);
            var wood = assets.ResolveSurface("wood");
            var metal = assets.ResolveSurface("metal.sheet");
            Check(wood != null && metal != null && metal.BaseSurface == wood && metal.GetSound("FootLeft") == "wood.sound"
                && metal.GetSound("ImpactHard") == "metal.sound" && assets.ResolveSurface("../wood.surface") == null,
                "surface resolution and inherited references");
            var mesh = new ArrayMesh();
            AddFace(mesh, -3, assets.ResolveMaterial("wood.vmat"), false);
            AddFace(mesh, 3, assets.ResolveMaterial("metal.vmat"), true);
            var sample = new AudioStreamWav { MixRate = 8000, Data = new byte[8000] };
            var scene = SboxScene.Parse("""
                {"GameObjects":[
                    {"Name":"Floor","Components":[{"__type":"Sandbox.ModelCollider","Model":"floor.vmdl"}]},
                    {"Name":"Compound","Position":"0,500,0","Components":[
                        {"__type":"Sandbox.BoxCollider","Surface":"surfaces/wood.surface"},
                        {"__type":"Sandbox.SphereCollider","Center":"100,0,0","Surface":{"Path":"surfaces/metal.sheet.surface"},
                        "Friction":1.25,"Elasticity":null,"SurfaceVelocity":"100,0,0"}]},
                    {"Name":"Override","Position":"0,-500,0","Components":[
                        {"__type":"Sandbox.ModelCollider","Model":"floor.vmdl","Surface":"surfaces/wood.surface"}]}
                ]}
                """, _ => mesh, resolveSurface: assets.ResolveSurface,
                    resolveSound: path => path == "wood.sound" ? sample : null);
            AddChild(scene.Root);
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            Check(scene.Warnings.Count == 0, string.Join(", ", scene.Warnings));
            var floor = scene.Root.GetNode<StaticBody3D>("Floor");
            var shape = Box3D.BodyGetShapeInstance(floor.GetRid(), 0);
            Check(Box3D.TryGetMeshMaterialSlots(shape, out var slots) && slots.Length == 2 && slots[0] == 0 &&
                slots[1] == 1 && Box3D.TryGetMeshMaterial(shape, 1, out var state) &&
                state.Material.Friction == .1f && state.Material.RollingResistance == .15f, "native surface palette");
            foreach (float x in new[] { -3f, 3f })
            {
                var p = Vector3.Right * x;
                var trace = floor.GetWorld3D().Trace.Ray(p + Vector3.Up, p + Vector3.Down).Run();
                var sound = scene.PlaySurfaceSound(trace, "FootLeft");
                Check(sound != null && sound.SoundEvent == sample && sound.IsActive &&
                    ((Node3D)sound.GetParent()).GlobalPosition.IsEqualApprox(trace.HitPosition) &&
                    scene.PlaySurfaceSound(trace, "Unavailable") == null &&
                    scene.PlaySurfaceSound(default, "FootLeft") == null, "inherited footstep at trace position");
                sound!.GetParent().Free();
                var hits = Box3D.SpaceIntersectRayAll(floor.GetWorld3D().Space, p + Vector3.Up, p + Vector3.Down);
                Check(hits.Length == 1 && scene.GetSurface(hits[0].MaterialId) == (x < 0 ? wood : metal),
                    $"native face lookup at {x}");
            }
            var body = scene.Root.GetNode<StaticBody3D>("Compound").GetRid();
            var sphere = Box3D.BodyGetShapeInstance(body, 1);
            Check(Box3D.TryGetShapeSurfaceMaterial(sphere, out var rubber) &&
                rubber.Material.Friction == 1.25f && rubber.Material.Restitution == .8f &&
                rubber.Material.TangentVelocity.IsEqualApprox(Vector3.Forward * 2.54f) &&
                Box3D.TryGetShapeMassData(sphere, out var mass) && mass.Density == 500 &&
                Box3D.TryGetShapeSurfaceMaterial(Box3D.BodyGetShapeInstance(body, 0), out var first) &&
                first.Material.Friction == .5f && first.Material.UserMaterialId == wood.MaterialId,
                "independent collider properties, density and local conveyor speed");
            var other = Box3D.BodyGetShapeInstance(scene.Root.GetNode<StaticBody3D>("Override").GetRid(), 0);
            Check(Box3D.TryGetShapeSurfaceMaterial(other, out var all) && all.Material.UserMaterialId == wood.MaterialId &&
                Box3D.TryGetMeshMaterialSlots(other, out var uniform) && uniform.Length == 0, "explicit collider wins");
            using var packed = new PackedScene();
            Check(packed.Pack(scene.Root) == Error.Ok, "pack");
            var copy = packed.Instantiate();
            try
            {
                var collider = copy.GetNode<CollisionShape3D>("Floor/Collider");
                Check(SboxScene.ApplySurfaceMaterials(collider) &&
                    Box3D.TryGetMeshMaterial(Box3D.BodyGetShapeInstance(collider.GetParent<StaticBody3D>().GetRid(), 0),
                        1, out var restored) && restored.Material.UserMaterialId == metal.MaterialId, "packed palette");
            }
            finally { copy.Free(); }
            scene.Root.Free();
            GD.Print("IRON_GAMEPLAY_SURFACES_PASS");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
