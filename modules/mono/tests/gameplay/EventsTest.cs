using Godot;
using Iron.Gameplay;
using System;

public partial class EventsTest : Node
{
    private interface IPing : ISceneEvent<IPing>
    {
        void Ping();
    }

    private partial class Listener : Component, IPing
    {
        public int Calls;
        public void Ping() => Calls++;
    }

    private abstract partial class ConsumerBase : Component
    {
        [RequireComponent] public Listener Target { get; private set; }
    }

    private partial class Consumer : ConsumerBase
    {
        [RequireComponent] public Backlink Link { get; private set; }
        public bool Initialized;
        protected override void OnAwake() => Initialized = Target != null && Link?.OwnerComponent == this;
    }

    private partial class Backlink : Component
    {
        [RequireComponent] public Consumer OwnerComponent { get; private set; }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    public override void _Ready()
    {
        try
        {
            var parent = new Node();
            var child = new Node();
            parent.AddChild(child);
            var first = parent.AddComponent<Listener>(false);
            var consumer = parent.AddComponent<Consumer>();
            Check(consumer.Target == first && parent.Components.Count == 3, "Reuse disabled sibling and resolve cycle");
            AddChild(parent);
            Check(consumer.Initialized, "Dependencies available before awake");
            var nested = new Consumer();
            child.AddChild(nested);
            var second = nested.Target;
            Check(nested.Initialized && second.GameObject == child, "Create local dependencies on direct attachment");
            var outside = new Node();
            AddChild(outside);
            var third = outside.AddComponent<Listener>();
            IPing.PostToGameObject(parent, p => p.Ping());
            Check(first.Calls == 0 && second.Calls == 1 && third.Calls == 0, "Default subtree scope");
            child.RunEvent<IPing>(p => p.Ping(), FindMode.InParent | FindMode.Disabled);
            Check(first.Calls == 1 && second.Calls == 1, "Disabled parent listener");
            parent.ProcessMode = ProcessModeEnum.Disabled;
            IPing.Post(p => p.Ping());
            Check(first.Calls == 1 && second.Calls == 1 && third.Calls == 1, "Scene respects inherited activation");
            GetTree().RunEvent<IPing>(p => p.Ping(), FindMode.DisabledInSelf);
            Check(first.Calls == 2 && second.Calls == 2 && third.Calls == 1, "Scene ignores location flags");
            parent.ProcessMode = ProcessModeEnum.Inherit;
            Listener added = null;
            GetTree().RunEvent<IPing>(p =>
            {
                p.Ping();
                if (p != second) return;
                second.Enabled = false;
                first.Destroy();
                added = child.AddComponent<Listener>();
            }, FindMode.EverythingInSelf);
            Check(first.Calls == 2 && second.Calls == 3 && third.Calls == 2 && added?.Calls == 0,
                "Dispatch snapshot and pending deletion");
            IPing.PostToGameObject(null, p => p.Ping());
            GD.Print("IRON_GAMEPLAY_EVENTS_PASS");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr(error);
            GetTree().Quit(1);
        }
    }
}
