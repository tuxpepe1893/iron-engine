using Godot;
using Iron.Gameplay;
using System;
using System.Threading.Tasks;

public partial class DestructionTest : Node
{
    private partial class Watcher : Component
    {
        public int Notifications, Disposals;
        public bool ParentWasDying;

        public override void OnParentDestroy()
        {
            Notifications++;
            ParentWasDying = GameObject.Parent.IsDestroyed;
            GameObject.Parent.Destroy();
        }

        protected override void OnDestroy() => Disposals++;
    }

    private partial class Effect : Component, Component.ITemporaryEffect
    {
        public bool IsActive { get; set; } = true;
        public int Stops;
        public void DisableLooping() => Stops++;
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    private async Task Frames(int count)
    {
        while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    public override async void _Ready()
    {
        try
        {
            var doomed = new Node();
            var child = new Node();
            var nested = new Node();
            AddChild(doomed);
            doomed.AddChild(child);
            child.AddChild(nested);
            var observer = child.AddComponent<Watcher>(false);
            var deep = nested.AddComponent<Watcher>();
            doomed.AddComponent<Watcher>().DestroyGameObject();
            doomed.Destroy();
            Check(doomed.IsDestroyed && IsInstanceValid(doomed) && observer.Notifications == 1 &&
                deep.Notifications == 1 && observer.ParentWasDying && deep.ParentWasDying,
                "Deferred deletion, reentry and nested disabled notifications");
            await Frames(2);
            Check(doomed.IsDestroyed && !IsInstanceValid(doomed) && observer.Disposals == 1 && deep.Disposals == 1,
                "Native destruction once");
            doomed.Destroy();

            var immediate = new Node();
            AddChild(immediate);
            var direct = immediate.AddComponent<Watcher>();
            immediate.DestroyImmediate();
            Check(!IsInstanceValid(immediate) && direct.Disposals == 1 && direct.Notifications == 0,
                "Immediate owner destruction");
            bool protectedScene = false;
            try { this.DestroyImmediate(); }
            catch (InvalidOperationException) { protectedScene = true; }
            Check(protectedScene, "Protect the current scene");

            var carrier = new Node3D { Position = Vector3.Up };
            var trail = new Node3D { Position = Vector3.Right };
            var sparks = new Node();
            AddChild(carrier);
            carrier.AddChild(trail);
            trail.AddChild(sparks);
            var timer = trail.AddComponent<TemporaryEffect>();
            timer.DestroyAfterSeconds = 0.05f;
            timer.BecomeOrphan = true;
            var fx = sparks.AddComponent<Effect>();
            var inactive = sparks.AddComponent<Effect>(false);
            var pose = trail.GlobalTransform;
            carrier.Destroy();
            Check(trail.Parent == this && trail.GlobalTransform.IsEqualApprox(pose) &&
                fx.Stops == 1 && inactive.Stops == 1, "Rescue and stop looping child effects");
            await Frames(7);
            Check(!trail.IsDestroyed && !IsInstanceValid(carrier), "Active effects delay cleanup");
            fx.IsActive = false;
            await Frames(3);
            Check(!IsInstanceValid(trail), "Inactive effects do not delay cleanup");

            var timed = new Node();
            AddChild(timed);
            timed.AddComponent<Effect>();
            var timeout = timed.AddComponent<TemporaryEffect>();
            timeout.WaitForChildEffects = false;
            timeout.DestroyAfterSeconds = 0.08f;
            await Frames(2);
            Check(!timed.IsDestroyed, "Respect effect lifetime");
            await Frames(7);
            Check(timed.IsDestroyed, "Expire without waiting for effects");
            GD.Print("IRON_GAMEPLAY_DESTRUCTION_PASS");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr(error);
            GetTree().Quit(1);
        }
    }
}
