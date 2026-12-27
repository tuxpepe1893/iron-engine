using Godot;
using Iron.Gameplay;
using Iron.Gameplay.Benchmarks;
using System;
using System.Linq;

public partial class GridprefabTest : Node
{
    public partial class Link : Component
    {
        [Property] public Node3D Target { get; set; }
        [Property] public int Strength { get; set; }
        public bool Activated { get; private set; }

        protected override void OnEnabled() => Activated = Strength == 7 && Target?.GetParent() == GameObject;
    }

    private const string Input = """
        {"GameObjects":[{"Name":"Manager","Components":[
            {"__type":"GridScene","Size":2,"DoZAxis":false,"Spacing":100,
             "Prefab":{"_type":"gameobject","prefab":"prefabs/cell.prefab"}}]}]}
        """;

    private const string Cell = """
        {"RootObject":{"Name":"Cell","Scale":"2,2,2","Components":[
          {"__type":"Link","Strength":7,"Target":{"go":"107c9aee-3e1c-432e-a999-412c44903793"}}],
          "Children":[{"Name":"Extra1"},{"Name":"Extra2"},{"__Prefab":"prefabs/inner.prefab","Name":"Child","__guid":"107c9aee-3e1c-432e-a999-412c44903793"}]}}
        """;

    private const string Inner = """
        {"RootObject":{"Name":"Inner","__guid":"cedc2ec6-775f-41cf-a17f-e8b352eea681","Components":[
          {"__type":"Sandbox.Rigidbody"},{"__type":"Sandbox.BoxCollider","Scale":"10,10,10"}]}}
        """;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public override void _Ready()
    {
        try
        {
            var registry = BenchmarkComponents.CreateRegistry().Register<Link>("Link");
            int reads = 0;
            var scene = SboxScene.Parse(Input, resolvePrefab: path =>
            {
                reads++;
                return path switch { "prefabs/cell.prefab" => Cell, "prefabs/inner.prefab" => Inner, _ => null };
            });
            try
            {
                Check(scene.BindComponents(registry) == 1, "bind grid");
                var grid = scene.Root.GetNode<GridScene>("Manager/GridScene");
                Check(grid.Created.Count == 0 && grid.PrefabPath == "prefabs/cell.prefab", "detached grid");
                AddChild(scene.Root);
                Check(grid.Created.Count == 4 && reads == 2 && scene.Warnings.Count == 0,
                    $"expanded once, spawned {grid.Created.Count} cells: {string.Join(", ", scene.Warnings)}");
                foreach (var cell in grid.Created)
                {
                    var link = cell.GetComponent<Link>();
                    Check(link.Activated && link.Target == cell.GetNode<RigidBody3D>("Child") &&
                        cell.Scale.IsEqualApprox(Vector3.One * 2), "per-instance nested reference and lifecycle");
                }
                Check(grid.Created[0].GlobalPosition.IsEqualApprox(new Vector3(2.54f, 0, 2.54f)) &&
                    grid.Created[3].GlobalPosition.IsZeroApprox(), "prefab cell layout");
                var first = grid.Created[0];
                grid.End();
                grid.Start();
                Check(grid.Created.Count == 4 && grid.Created[0] != first && reads == 2, "restart without resolver reads");
                grid.End();
                grid.Size = 181;
                grid.Start();
                Check(grid.Created.Count == 0 && scene.Warnings.Any(w => w.Contains("spawned nodes")), "node budget");
            }
            finally { scene.Root.Free(); }

            scene = SboxScene.Parse(Input, resolvePrefab: _ =>
                """{"RootObject":{"Components":[{"__type":"Unregistered"}]}}""");
            try
            {
                scene.BindComponents(registry);
                Check(scene.Warnings.Count == 1 && scene.Warnings[0].Contains("Unregistered"), "detached warnings");
                AddChild(scene.Root);
                Check(scene.Root.GetNode<GridScene>("Manager/GridScene").Created.Count == 4 && scene.Warnings.Count == 1,
                    "one warning per template, not per instance");
            }
            finally { scene.Root.Free(); }

            foreach (var (input, content, reason) in new[] {
                (Input.Replace("prefabs/cell", "../cell"), Cell, "Invalid prefab path"),
                (Input.Replace("\"Size\":2", "\"Size\":500"), Cell, "Invalid grid size"),
                (Input, Cell, "Unresolved prefab"),
                (Input, Cell.Replace("inner.prefab", "cell.prefab"), "Circular prefab"),
                (Input, """{"RootObject":{"Components":[{"__type":"GridScene"}]}}""", "Recursive"),
                (Input, """{"RootObject":{"Components":[{"__type":"CloneAndDelete"}]}}""", "Recursive"),
                (Input, """{"RootObject":{"Components":[{"__type":"Link","Strength":"bad"}]}}""", "Link.Strength") })
            {
                int calls = 0;
                scene = SboxScene.Parse(input, resolvePrefab: path =>
                {
                    calls++;
                    return path == "prefabs/cell.prefab" ? content : null;
                });
                try
                {
                    scene.BindComponents(registry);
                    Check(scene.Warnings.Any(w => w.Contains(reason)), $"Missing detached diagnostic for {reason}");
                    AddChild(scene.Root);
                    Check(scene.Root.GetNode<GridScene>("Manager/GridScene").Created.Count == 0 &&
                        scene.Warnings.Any(w => w.Contains(reason)), $"Expected {reason}: {string.Join(", ", scene.Warnings)}");
                    if (reason.StartsWith("Invalid")) Check(calls == 0, "rejected before resolver");
                }
                finally { scene.Root.Free(); }
            }
            GD.Print("IRON_GAMEPLAY_GRIDPREFAB_PASS");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
