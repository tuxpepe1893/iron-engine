using Godot;
using Iron.Gameplay;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class LifecycleTest : Node
{
    private partial class Probe : Component
    {
        public readonly List<string> Calls = new();
        protected override void OnAwake() => Calls.Add("awake");
        protected override void OnEnabled() => Calls.Add("enabled");
        protected override void OnStart() => Calls.Add("start");
        protected override void OnUpdate() => Calls.Add("update");
        protected override void OnFixedUpdate() => Calls.Add("fixed");
        protected override void OnDisabled() => Calls.Add("disabled");
        protected override void OnDestroy() => Calls.Add("destroy");
    }

    private partial class Passive : Component { }

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    private async System.Threading.Tasks.Task Tick()
    {
        await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    public override async void _Ready()
    {
        try
        {
            var owner = new Node();
            var probe = owner.AddComponent<Probe>(false);
            var calls = probe.Calls;
            probe.OnComponentEnabled = () => calls.Add("enabled-action");
            probe.OnComponentStart = () => calls.Add("start-action");
            probe.OnComponentUpdate = () => calls.Add("update-action");
            probe.OnComponentFixedUpdate = () => calls.Add("fixed-action");
            probe.OnComponentDisabled = () => calls.Add("disabled-action");
            probe.OnComponentDestroy = () => calls.Add("destroy-action");
            AddChild(owner);
            await Tick();
            Check(calls.SequenceEqual(new[] { "awake" }), "Inactive callbacks");
            probe.Enabled = true;
            await Tick();
            Check(calls.Take(5).SequenceEqual(new[] { "awake", "enabled", "enabled-action", "start", "start-action" }),
                "Activation and start order");
            Check(calls.Contains("update") && calls.Contains("fixed"), "Both update stages");
            for (int i = 5; i < calls.Count; i += 2)
                Check(calls[i + 1] == calls[i] + "-action", "Update callback order");

            owner.ProcessMode = ProcessModeEnum.Disabled;
            int paused = calls.Count;
            await Tick();
            Check(calls.Count == paused && calls[^2] == "disabled" && calls[^1] == "disabled-action",
                "Inherited disable order");
            probe.OnComponentUpdate = () => calls.Add("replacement");
            probe.OnComponentFixedUpdate = null;
            owner.ProcessMode = ProcessModeEnum.Inherit;
            await Tick();
            Check(calls.Skip(paused).Contains("replacement") && !calls.Skip(paused).Contains("update-action") &&
                !calls.Skip(paused).Contains("fixed-action") && calls.Count(c => c == "start-action") == 1,
                "Replacement, removal and single start");

            var passive = owner.AddComponent<Passive>();
            int updates = 0, fixedUpdates = 0;
            passive.OnComponentUpdate += () => updates++;
            passive.OnComponentFixedUpdate += () => fixedUpdates++;
            await Tick();
            Check(updates > 0 && fixedUpdates > 0, "Runtime callbacks without virtual overrides");

            probe.Destroy();
            await Tick();
            Check(calls.TakeLast(4).SequenceEqual(new[] { "disabled", "disabled-action", "destroy", "destroy-action" })
                && calls.Count(c => c == "destroy-action") == 1, "Destroy order");
            GD.Print("IRON_GAMEPLAY_LIFECYCLE_PASS");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr(error);
            GetTree().Quit(1);
        }
    }
}
