using Godot;
using Iron.Gameplay;
using System;
using System.Linq;

public partial class ParentingTest : Node
{
    private partial class Listener : Component
    {
        public Node Previous, Current;
        public int Changes, Enables, Disables;
        public System.Threading.Tasks.Task Wait() => Task.DelaySeconds(10);
        protected override void OnEnabled() => Enables++;
        protected override void OnDisabled() => Disables++;

        protected override void OnParentChanged(Node oldParent, Node newParent)
        {
            Previous = oldParent;
            Current = newParent;
            Changes++;
        }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Invalid parent change succeeded");
    }

    public override async void _Ready()
    {
        try
        {
            var first = new Node3D { Position = Vector3.Right * 2 };
            var second = new Node3D { Position = Vector3.Up, Rotation = new Vector3(0, 0.5f, 0) };
            var actor = new Node3D { Position = Vector3.Forward };
            var nested = new Node();
            AddChild(first);
            AddChild(second);
            first.AddChild(actor);
            actor.AddChild(nested);
            second.Tags.Add("new-parent");
            var listener = actor.AddComponent<Listener>();
            var inactive = actor.AddComponent<Listener>(false);
            var child = nested.AddComponent<Listener>();
            var wait = child.Wait();
            var world = actor.GlobalTransform;
            actor.SetParent(second);
            Check(actor.Parent == second && actor.GlobalTransform.IsEqualApprox(world) && actor.Tags.Has("new-parent"),
                "Preserve world transform and update inherited tags");
            Check(listener.Changes == 1 && listener.Previous == first && listener.Current == second &&
                inactive.Changes == 0 && child.Changes == 0, "Notify active components on moved owner only");
            Check(listener.Enables == 1 && listener.Disables == 0 && child.Enables == 1 &&
                child.Disables == 0 && !wait.IsCompleted, "Active move preserves lifecycle and waits");
            actor.SetParent(second);
            Check(listener.Changes == 1, "No redundant notification");
            var local = actor.Transform;
            actor.Parent = first;
            Check(actor.Transform.IsEqualApprox(local) && !actor.Tags.Has("new-parent"), "Keep local transform");

            var anchor = new Node3D();
            second.AddChild(anchor);
            anchor.AddSibling(actor, before: true);
            Check(second.Children.SequenceEqual(new[] { actor, anchor }), "Insert before");
            GameObject.AddSibling(anchor, actor, false);
            Check(second.Children.SequenceEqual(new[] { anchor, actor }) && listener.Changes == 3,
                "Reorder within parent without notification");
            actor.SetParent(null);
            Check(actor.Parent == this && actor.IsRoot, "Return to scene root");
            Reject(() => actor.SetParent(nested));
            Reject(() => actor.SetParent(actor));
            Reject(() => actor.SetParent(listener));
            Reject(() => this.SetParent(second));
            Check(actor.Parent == this && nested.Parent == actor, "Invalid moves preserved tree");

            first.ProcessMode = ProcessModeEnum.Disabled;
            actor.SetParent(first);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(!listener.Active && child.Disables == 1 && wait.IsCanceled, "Disabled destination cancels waits");
            actor.SetParent(second);
            Check(listener.Active && child.Enables == 2, "Reactivate moved subtree");

            var flat = new Node2D { Position = new Vector2(4, 8), Rotation = 0.4f };
            AddChild(flat);
            var sprite = new Node2D { Position = new Vector2(7, 2) };
            var pose = sprite.Transform;
            sprite.SetParent(flat);
            Check(sprite.GlobalTransform.IsEqualApprox(pose), "Attach orphan with world transform");
            sprite.SetParent(null);
            Check(sprite.GlobalTransform.IsEqualApprox(pose), "Reparent in 2D");
            GD.Print("IRON_GAMEPLAY_PARENTING_PASS");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr(error);
            GetTree().Quit(1);
        }
    }
}
