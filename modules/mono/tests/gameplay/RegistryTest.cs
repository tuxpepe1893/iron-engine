using Godot;
using Iron.Gameplay;
using System;
using System.Collections.Generic;
using Iron.Networking;

public partial class RegistryTest : Node
{
    public enum Speed { Normal, Fast }

    public partial class Driver : Component
    {
        [RequireComponent] public CharacterController Controller { get; set; }
        [Property] public Driver Peer;
        [Export, Property] public int Strength { get; set; }
        [Property] public Node[] Targets { get; private set; } = [];
        [Property] public Vector3 Offset { get; set; }
        [Property(VectorMode = SboxVectorMode.Direction)] public Vector3 Facing { get; set; }
        [Export, Property(VectorMode = SboxVectorMode.Raw)] public Vector3 Weights { get; set; }
        [Property] public Vector2 Size { get; set; }
        [Property] public Color Tint { get; set; }
        [Property] public Quaternion Aim { get; set; }
        [Property] public float Blend { get; set; }
        [Property] public int? Optional { get; set; }
        [Property] public Speed Mode { get; set; }
        [Property(Name = "Caption")] public string Label { get; private set; }
        [Property] public bool Toggle { get; set; }
        public int Ignored = 5;
        public bool Initialized;

        protected override void OnEnabled()
        {
            Initialized = Controller != null && Peer?.Peer == this && Strength > 0;
        }
    }

    public partial class Dependency : Component { }

    public partial class Route : Component
    {
        [RequireComponent] public Dependency Required { get; set; }
        [Property] public List<Node3D> Waypoints { get; set; } = [];
        [Property] public IReadOnlyDictionary<Speed, List<Route[]>> Links { get; set; }
        [Property(VectorMode = SboxVectorMode.Direction)] public Dictionary<int, IReadOnlyList<Vector3>> Directions;
        [Property] public HashSet<string> Effects { get; set; }
        [Property] public NetList<int> Items { get; set; } = new();
        [Property] public NetDictionary<string, string> Names { get; set; } = new();
        [Property] public List<int?> Optional { get; set; }
        [Property] public List<float> GearRatios { get; set; } = [3.2f, 2.4f];
        [Property, DefaultValue(new int[] { 5, 7 })] public List<int> Costs { get; set; }
        [Property, DefaultValue(42)] public int? Lives { get; set; }
    }

    private const string RouteScene = """
        {"GameObjects":[
            {"Name":"A","Components":[{"__type":"Game.Route","__guid":"00000000-0000-0000-0000-000000000001",
                "Waypoints":[{"go":"00000000-0000-0000-0000-000000000003"}],
                "Links":{"Fast":[[{"component_id":"00000000-0000-0000-0000-000000000002"}]]},
                "Directions":{"7":["1,0,0"]},"Effects":["a","a","b"],"Items":[1,2],"Names":{"x":"hi"},
                "Optional":[1,null,3],"GearRatios":[],"Lives":null}]},
            {"Name":"B","__guid":"00000000-0000-0000-0000-000000000003",
             "Components":[{"__type":"Game.Route","__guid":"00000000-0000-0000-0000-000000000002"}]}]}
        """;

    private void TestCollections()
    {
        var registry = new SboxComponentRegistry().Register<Route>("Game.Route");
        var scene = SboxScene.Parse(RouteScene);
        try
        {
            Check(scene.BindComponents(registry) == 2, "route binding");
            var a = scene.Root.GetNode("A").GetComponent<Route>(true);
            var b = scene.Root.GetNode("B").GetComponent<Route>(true);
            Check(a.Waypoints[0] == scene.Root.GetNode("B") && a.Links[Speed.Fast][0][0] == b &&
                a.Directions[7][0] == Vector3.Forward, "nested references and vector mode");
            Check(a.Effects.SetEquals(["a", "b"]) && a.Items[1] == 2 && a.Names["x"] == "hi" &&
                a.Optional[1] == null && a.Optional[2] == 3, "sets, replicated collections and nulls");
            a.Costs.Clear();
            Check(b.Costs[1] == 7 && a.GearRatios.Count == 0 && b.GearRatios[0] == 3.2f &&
                a.Lives == null && b.Lives == 42, "per-instance defaults and explicit overrides");
        }
        finally { scene.Root.Free(); }

        foreach (var (invalid, detail) in new[] {
            (RouteScene.Replace("1,0,0", "NaN,0,0"), "Key '7': Element [0]"),
            (RouteScene.Replace("\"7\":", "\"07\":[],\"7\":"), "Duplicate dictionary key"),
            (RouteScene.Replace("\"Lives\":null", "\"Lives\":null,\"Lives\":1"), "Duplicate property") })
        {
            scene = SboxScene.Parse(invalid);
            try
            {
                var owner = scene.Root.GetNode("B");
                var retained = new Dependency();
                owner.AddChild(retained);
                try { scene.BindComponents(registry); throw new Exception("invalid route accepted"); }
                catch (FormatException error) when (error.Message.Contains(detail)) { }
                Check(scene.Objects.Count == 1 && scene.UnhandledComponents.Count == 2 &&
                    scene.Root.GetNode("A").GetComponent<Dependency>(true) == null &&
                    owner.GetComponent<Dependency>(true) == retained, "required sibling rollback");
                var manual = new SboxComponentRegistry().Register<Route>("Game.Route", (_, _, _) => { });
                Check(scene.BindComponents(manual) == 2, "retry after invalid collection");
            }
            finally { scene.Root.Free(); }
        }
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private const string BoundScene = """
        {"GameObjects":[
            {"Name":"A","Components":[{"__type":"Sandbox.CharacterController"},
              {"__type":"Game.Driver","__guid":"00000000-0000-0000-0000-000000000001","Strength":7,
               "Peer":{"component_id":"00000000-0000-0000-0000-000000000002"},
               "Targets":[{"go":"00000000-0000-0000-0000-000000000003"},"00000000-0000-0000-0000-000000000002"],
               "Offset":"10,20,30","Facing":"1,0,0","Weights":"2,3,4","Size":"12,16","Tint":"1,0.5,0,0.25",
               "Aim":"0,0,2,0","Blend":0.125,"Optional":null,"Mode":"Fast","Caption":"loaded","Toggle":true,
               "Ignored":42,"Name":"Unexpected","Enabled":false}]},
            {"Name":"B","__guid":"00000000-0000-0000-0000-000000000003",
             "Components":[{"__type":"Sandbox.CharacterController"},
              {"__type":"Game.Driver","__guid":"00000000-0000-0000-0000-000000000002","Strength":2,"Optional":8,
               "Peer":{"component_id":"00000000-0000-0000-0000-000000000001"}}]}]}
        """;

    private void TestProperties()
    {
        var registry = new SboxComponentRegistry().Register<Driver>("Game.Driver");
        var scene = SboxScene.Parse(BoundScene);
        try
        {
            Check(scene.BindComponents(registry) == 2 && scene.Warnings.Count == 0, "automatic batch");
            var a = scene.Root.GetNode("A").GetComponent<Driver>(true);
            var b = scene.Root.GetNode("B").GetComponent<Driver>(true);
            Check(a.Peer == b && b.Peer == a && a.Strength == 7 && a.Targets.Length == 2 &&
                a.Targets[0] == scene.Root.GetNode("B") && a.Targets[1] == b, "typed and array references");
            Check(a.Offset.IsEqualApprox(new Vector3(-20, 30, -10) * SboxScene.MetresPerInch)
                && a.Facing == Vector3.Forward && a.Weights == new Vector3(2, 3, 4) && a.Size == new Vector2(12, 16)
                && a.Aim == new Quaternion(0, 1, 0, 0) && a.Tint == new Color(1, 0.5f, 0, 0.25f), "value conversion");
            Check(a.Blend == 0.125f && a.Optional == null && b.Optional == 8 && a.Mode == Speed.Fast
                && a.Label == "loaded" && a.Toggle, "nullable, alias, enum, scalar and defaults");
            Check(a.Ignored == 5 && a.Name == "Driver" && a.Enabled && !a.Initialized, "unmarked members overwritten");
            AddChild(scene.Root);
            Check(a.Initialized && b.Initialized, "automatic binding before lifecycle");
        }
        finally { scene.Root.Free(); }

        foreach (var invalid in new[] {
            BoundScene.Replace("10,20,30", "NaN,1,2"),
            BoundScene.Replace("0,0,2,0", "0,0,0,0"),
            BoundScene.Replace("0.125", "1e99"),
            BoundScene.Replace("\"Strength\":7", "\"Strength\":null"),
            BoundScene.Replace("\"component_id\":\"00000000-0000-0000-0000-000000000002\"", "\"go\":\"00000000-0000-0000-0000-000000000003\""),
            BoundScene.Replace("\"component_id\":\"00000000-0000-0000-0000-000000000001\"", "\"component_id\":\"00000000-0000-0000-0000-000000000009\"") })
        {
            scene = SboxScene.Parse(invalid);
            try
            {
                try { scene.BindComponents(registry); throw new Exception("invalid property accepted"); }
                catch (FormatException error) when (error.Message.Contains("Driver.")) { }
                Check(scene.Objects.Count == 1 && scene.UnhandledComponents.Count == 2 &&
                    scene.Root.GetNode("A").GetComponent<Driver>(true) == null &&
                    scene.Root.GetNode("B").GetComponent<Driver>(true) == null, "automatic batch rollback");
                var manual = new SboxComponentRegistry().Register<Driver>("Game.Driver", (driver, _, _) => driver.Strength = 42);
                Check(scene.BindComponents(manual) == 2 && scene.Root.GetNode("A").GetComponent<Driver>(true).Strength == 42,
                    "explicit callback overrides property conversion");
            }
            finally { scene.Root.Free(); }
        }
    }

    public override void _Ready()
    {
        try
        {
            TestProperties();
            TestCollections();
            var scene = SboxScene.Parse("""
                {"GameObjects":[
                    {"Name":"A","Components":[{"__type":"Sandbox.CharacterController"},
                      {"__type":"Game.Driver","__guid":"00000000-0000-0000-0000-000000000001","Strength":1,
                       "Peer":{"component_id":"00000000-0000-0000-0000-000000000002"}}]},
                    {"Name":"B","Components":[{"__type":"Sandbox.CharacterController"},
                      {"__type":"Game.Driver","__guid":"00000000-0000-0000-0000-000000000002","Strength":2,
                       "Peer":{"component_id":"00000000-0000-0000-0000-000000000001"}},
                      {"__type":"Unregistered"}]}]}
                """);
            try
            {
                var invalid = new SboxComponentRegistry().Register<Driver>("Game.Driver",
                    (driver, data, scene) =>
                    {
                        scene.Warnings.Clear();
                        throw new FormatException("invalid value");
                    });
                try { scene.BindComponents(invalid); throw new Exception("missing failure"); }
                catch (FormatException e) when (e.Message == "invalid value") { }
                Check(scene.Objects.Count == 0 && scene.UnhandledComponents.Count == 3 && scene.Warnings.Count == 3
                    && scene.Root.GetNode("A").GetComponent<Driver>(true) == null, "rollback");
                var registry = new SboxComponentRegistry().Register<Driver>("Game.Driver", (driver, data, scene) =>
                {
                    driver.Strength = data.GetProperty("Strength").GetInt32();
                    driver.Peer = (Driver)scene.ResolveReference(data.GetProperty("Peer"));
                });
                Check(scene.BindComponents(registry) == 2 && scene.BindComponents(registry) == 0, "batch count");
                Check(scene.Objects.Count == 2 && scene.Warnings.Count == 1 && scene.UnhandledComponents.Count == 1,
                    "unregistered component diagnostics");
                AddChild(scene.Root);
                var first = scene.Root.GetNode("A").GetComponent<Driver>();
                Check(first.Initialized && first.Peer.Initialized && first.Peer.Strength == 2, "references and lifecycle");
            }
            finally { scene.Root.Free(); }
            GD.Print("IRON_GAMEPLAY_REGISTRY_PASS");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
