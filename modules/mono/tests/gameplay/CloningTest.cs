using Godot;
using Iron.Gameplay;
using System;

public partial class CloningTest : Node
{
    private partial class Health : Component { }

    private partial class Probe : Component
    {
        [Export] public Node Target { get; set; }
        [Export] public int Power { get; set; }
        [RequireComponent] public Health Health { get; private set; }
        public bool Initialized;
        public int Activations;

        protected override void OnAwake() => Initialized = Power == 42 && Health?.GameObject == GameObject &&
            Target?.GetParent() == GameObject && GameObject.Name == "Copy";
        protected override void OnEnabled() => Activations++;
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    public override void _Ready()
    {
        try
        {
            var parent = new Node3D { Position = new Vector3(5, 0, 0) };
            AddChild(parent);
            var original = new Node3D { Name = "Source", Position = Vector3.One, Scale = Vector3.One * 2 };
            AddChild(original);
            original.Tags.Add("source");
            var child = new Node3D { Name = "Child" };
            original.AddChild(child);
            var probe = original.AddComponent<Probe>();
            probe.Power = 42;
            probe.Target = child;

            var offset = new Transform3D(Basis.FromScale(Vector3.One * 3), new Vector3(0, 1, 0));
            var duplicate = (Node3D)original.Clone(new CloneConfig(offset, parent, false, "Copy"));
            var copy = duplicate.GetComponent<Probe>(true);
            Check(copy != probe && copy.Initialized && copy.Health != probe.Health &&
                copy.Target == duplicate.GetNode("Child") && copy.Target != child, "Remap dependencies and exported nodes before awake");
            Check(!copy.Active && copy.Activations == 0 && duplicate.Scale.IsEqualApprox(Vector3.One * 6) &&
                duplicate.GlobalPosition.IsEqualApprox(parent.Position + offset.Origin), "Live transform and inactive spawn");
            duplicate.ProcessMode = ProcessModeEnum.Inherit;
            Check(copy.Active && copy.Activations == 1 && duplicate.Tags.Has("source"), "Activation and copied tags");
            duplicate.Tags.Remove("source");
            Check(original.Tags.Has("source") && original.Position == Vector3.One, "Independent hierarchy");

            var authored = new Node3D { Name = "Prefab", Position = Vector3.Up, Scale = Vector3.One * 2 };
            var socket = new Node3D { Name = "Socket" };
            authored.AddChild(socket);
            socket.Owner = authored;
            using var prefab = new PackedScene();
            Check(prefab.Pack(authored) == Error.Ok, "Pack scene");
            authored.Free();
            var instance = (Node3D)prefab.Clone(offset, parent, name: "Instance");
            Check(instance.GetParent() == parent && instance.Position.IsEqualApprox(Vector3.Up + offset.Origin) &&
                instance.Scale.IsEqualApprox(Vector3.One * 6) && instance.HasNode("Socket"), "Prefab root transform and child");
            const string path = "res://cloning_fixture.tscn";
            prefab.TakeOverPath(path);
            var fromPath = (Node3D)GameObject.Clone(path);
            Check(fromPath.GetParent() == this && fromPath.Position.IsEqualApprox(Vector3.Up) &&
                fromPath.GetNode("Socket") != instance.GetNode("Socket"), "Resource path and default parent");
            Check(GameObject.Clone("res://missing_clone_fixture.tscn") == null, "Missing resource");
            original.QueueFree();
            bool rejected = false;
            try { original.Clone(); }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "Rejected deletion");
            GD.Print("IRON_GAMEPLAY_CLONING_PASS");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr(error);
            GetTree().Quit(1);
        }
    }
}
