using Godot;
using Iron.Gameplay;
using System;
using System.Linq;

public partial class ComponentsTest : Node
{
    private interface IProbe { }

    private partial class Probe : Component, IProbe
    {
        public int Awakes, Enables, Starts, Updates, Ticks, Disables, Destroys;
        protected override void OnAwake() => Awakes++;
        protected override void OnEnabled() => Enables++;
        protected override void OnStart() => Starts++;
        protected override void OnUpdate() => Updates++;
        protected override void OnFixedUpdate() => Ticks++;
        protected override void OnDisabled() => Disables++;
        protected override void OnDestroy() => Destroys++;
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    public override async void _Ready()
    {
        try
        {
            var parent = new Node3D();
            var child = new Node3D();
            parent.AddChild(child);
            var first = parent.AddComponent<Probe>(false);
            var second = child.Components.Create<Probe>();
            Check(first.Awakes == 0 && !second.Active, "Detached components must be dormant");
            AddChild(parent);
            Check(first.Awakes == 1 && !first.Active && first.Starts == 0, "Disabled component lifecycle");
            Check(second.Active && second.Enables == 1 && second.GameObject == child, "Attached component");
            Check(parent.GetComponent<IProbe>() == null && parent.GetOrAddComponent<Probe>() == first,
                "Disabled lookup and reuse");
            Check(parent.GetComponentInChildren<IProbe>() == second &&
                child.GetComponentInParent<Probe>(true, false) == first, "Hierarchy lookup");
            first.Enabled = true;
            Check(parent.GetComponentsInChildren<IProbe>().Count() == 2 && first.Active, "Activation");
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(first.Starts == 1 && first.Ticks > 0 && first.Updates > 0 && first.Delta > 0, "Tick lifecycle");
            parent.ProcessMode = ProcessModeEnum.Disabled;
            Check(!second.Active && second.Disables == 1 && first.Disables == 1, "Inherited deactivation");
            parent.ProcessMode = ProcessModeEnum.Inherit;
            RemoveChild(parent);
            AddChild(parent);
            Check(first.Awakes == 1 && first.Enables == 3 && first.Starts == 1 && first.Disables == 2,
                "Reattachment should preserve initial state");
            second.Destroy();
            Check(child.Components.Count == 0 && !second.Active, "Queued component remained visible");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(second.Destroys == 1 && !GodotObject.IsInstanceValid(second), "Destroy hook");
            GD.Print("IRON_GAMEPLAY_COMPONENTS_PASS");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr(error);
            GetTree().Quit(1);
        }
    }
}
