using Godot;
using Iron.Gameplay;
using System;

public partial class PrefabTest : Node
{
    const string Template = """
        {"RootObject":{"Name":"Unit","__guid":"00000000-0000-0000-0000-000000000001",
         "Components":[{"__type":"App.Controller",
            "Target":{"_type":"gameobject","go":"00000000-0000-0000-0000-000000000002"},
            "Shape":{"_type":"component","component_id":"00000000-0000-0000-0000-000000000003"}}],
         "Children":[
            {"Name":"Part","__guid":"00000000-0000-0000-0000-000000000002",
             "Components":[{"__type":"Sandbox.SphereCollider","__guid":"00000000-0000-0000-0000-000000000003"}]},
            {"Name":"Remove","__guid":"00000000-0000-0000-0000-000000000004"},
            {"Name":"Move","__guid":"00000000-0000-0000-0000-000000000005"}]}}
        """;
    const string Scene = """
        {"GameObjects":[
          {"__guid":"00000000-0000-0000-0000-000000000011","__Prefab":{"Path":"unit.prefab"},
           "__PrefabIdToInstanceId":{"00000000-0000-0000-0000-000000000002":"00000000-0000-0000-0000-000000000012"},
           "__PrefabInstancePatch":{
              "PropertyOverrides":[{"Target":{"IdValue":"00000000-0000-0000-0000-000000000003"},"Property":"Radius","Value":100}],
              "RemovedObjects":[{"Id":{"IdValue":"00000000-0000-0000-0000-000000000004"}}],
              "AddedObjects":[{"Parent":{"IdValue":"00000000-0000-0000-0000-000000000002"},
                  "ContainerProperty":"Children","Data":{"Name":"New","__guid":"00000000-0000-0000-0000-000000000006"}}],
              "MovedObjects":[{"Id":{"IdValue":"00000000-0000-0000-0000-000000000005"},
                  "NewContainerProperty":"Children","NewParent":{"IdValue":"00000000-0000-0000-0000-000000000002"},
                  "NewPreviousElement":{"IdValue":"00000000-0000-0000-0000-000000000006"}}]}},
          {"Name":"Second","__Prefab":"unit.prefab","Position":"0,0,100"},
          {"Name":"Nested","__Prefab":"wrapper.prefab"}]}
        """;

    static void Check(bool ok, string why)
    {
        if (!ok) throw new Exception(why);
    }

    public override void _Ready()
    {
        try
        {
            int reads = 0;
            var scene = SboxScene.Parse(Scene, resolvePrefab: path =>
            {
                reads++;
                return path == "unit.prefab" ? Template :
                    """{"RootObject":{"Children":[{"__Prefab":"unit.prefab"}]}}""";
            });
            AddChild(scene.Root);
            Check(reads == 2 && scene.UnhandledComponents.Count == 3, "prefab cache or component retention");
            var part = scene.Root.GetNode<StaticBody3D>("Unit/Part");
            Check(scene.Objects[Guid.Parse("00000000-0000-0000-0000-000000000012")] == part, "mapped ID");
            Check(scene.Objects[Guid.Parse("00000000-0000-0000-0000-000000000006")] == part.GetNode("New"), "new ID");
            Check(part.GetNode("Move").GetIndex() > part.GetNode("New").GetIndex(), "child order");
            Check(!scene.Root.HasNode("Unit/Remove") && scene.Root.HasNode("Second/Remove"), "removal leaked");
            Check(scene.Root.HasNode("Nested/Unit/Part"), "nested prefab");
            foreach (var (owner, data) in scene.UnhandledComponents)
            {
                var child = owner.GetNode("Part");
                Check(scene.ResolveReference(data.GetProperty("Target")) == child, "game object reference");
                var shape = child.GetNode<CollisionShape3D>("Collider");
                Check(scene.ResolveReference(data.GetProperty("Shape")) == shape, "component reference");
                var radius = ((SphereShape3D)shape.Shape).Radius;
                Check(Mathf.IsEqualApprox(radius, child == part ? 2.54f : 0.635f), "radius override leaked");
            }
            foreach (var path in new[] { "cycle.prefab", "../outside.prefab" })
            {
                try
                {
                    string json = "{\"RootObject\":{\"__Prefab\":\"" + path + "\"}}";
                    SboxScene.Parse(json, resolvePrefab: _ => json);
                    throw new Exception("invalid path or cycle accepted");
                }
                catch (FormatException) { }
            }
            const string props = """
                {"GameObjects":[
                    {"Name":"Moving","Components":[{"__type":"Sandbox.Prop","Model":"crate","Health":15,
                      "StartAsleep":true,"Tint":"1,0,0,1"}]},
                    {"Name":"Fixed","Components":[{"__type":"Sandbox.Prop","Model":"crate","IsStatic":true}]},
                    {"Name":"Explicit","Components":[{"__type":"Sandbox.Prop","Model":"crate","IsStatic":true},
                      {"__type":"Sandbox.ModelRenderer","Model":"crate"},{"__type":"Sandbox.BoxCollider"}]},
                    {"Name":"Details","Components":[{"__type":"Sandbox.SceneInformation","Title":"Props"}]}]}
                """;
            var shared = new BoxMesh { Material = new StandardMaterial3D() };
            var imported = SboxScene.Parse(props, _ => shared);
            var moving = imported.Root.GetNode<RigidBody3D>("Moving");
            Check(moving.Sleeping && moving.GetMeta("sbox_prop_health").AsSingle() == 15, "moving prop");
            Check(moving.GetNode<CollisionShape3D>("Collider").Shape is ConvexPolygonShape3D, "prop hull");
            var material = (BaseMaterial3D)moving.GetNode<MeshInstance3D>("Model").GetSurfaceOverrideMaterial(0);
            Check(material.AlbedoColor == Colors.Red && ((BaseMaterial3D)shared.Material).AlbedoColor == Colors.White, "isolated tint");
            Check(imported.Root.GetNode<StaticBody3D>("Fixed").GetNode<CollisionShape3D>("Collider").Shape is ConcavePolygonShape3D, "static prop");
            Check(imported.Root.GetNode("Explicit").GetChildCount() == 2, "duplicate prop geometry");
            Check(imported.Root.GetNode("Details/SceneInformation").GetMeta("Title").AsString() == "Props", "scene information");
            imported.Root.Free();
            GD.Print("IRON_GAMEPLAY_PREFAB_PASS");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError(e.ToString());
            GetTree().Quit(1);
        }
    }
}
