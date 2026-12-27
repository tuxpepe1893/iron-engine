using Godot;
using Iron.Gameplay;
using System;
using System.Linq;

public partial class HierarchyTest : Node
{
    private partial class Behavior : Component { }

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    public override void _Ready()
    {
        try
        {
            var top = new Node();
            var first = new Node();
            var leaf = new Node();
            var disabled = new Node { ProcessMode = ProcessModeEnum.Disabled };
            var hidden = new Node { ProcessMode = ProcessModeEnum.Always };
            var last = new Node();
            top.AddChild(first);
            first.AddChild(leaf);
            var behavior = top.AddComponent<Behavior>();
            top.AddChild(disabled);
            disabled.AddChild(hidden);
            top.AddChild(last);
            Check(top.Root == null && !top.IsRoot, "Detached subtree has no scene root");
            AddChild(top);
            Check(top.IsRoot && top.Root == top && !leaf.IsRoot && leaf.Root == top && this.Root == null,
                "Root boundary at current scene");
            Check(top.IsDescendant(leaf) && leaf.IsAncestor(top) && leaf.IsAncestor(leaf) &&
                leaf.IsDescendant(leaf) && !leaf.IsDescendant(top) && !top.IsAncestor(last),
                "Inclusive ancestry and argument direction");
            Check(top.Children.SequenceEqual(new[] { first, disabled, last }) && !top.IsDescendant(behavior),
                "Component nodes excluded");
            Check(first.GetNextSibling(false) == disabled && first.GetNextSibling(true) == last &&
                last.GetNextSibling(false) == null, "Sibling filters and end of list");
            Check(top.GetAllObjects(false).SequenceEqual(new[] { top, first, leaf, disabled, hidden, last }) &&
                top.GetAllObjects(true).SequenceEqual(new[] { top, first, leaf, last }) &&
                !disabled.GetAllObjects(true).Any(), "Depth-first order and disabled subtree pruning");

            using var walk = top.GetAllObjects(false).GetEnumerator();
            Check(walk.MoveNext() && walk.Current == top, "Visit owner first");
            var early = new Node();
            top.AddChild(early);
            Check(walk.MoveNext() && walk.Current == first, "Snapshot after owner");
            var late = new Node();
            first.AddChild(late);
            leaf.Reparent(last);
            disabled.QueueFree();
            last.Free();
            Check(walk.MoveNext() && walk.Current == hidden && walk.MoveNext() && walk.Current == early &&
                !walk.MoveNext(), "Snapshot ignores later additions and skips invalid entries");
            Check(top.GetAllObjects(false).SequenceEqual(new[] { top, first, late, early }) &&
                first.GetNextSibling(false) == early, "Fresh traversal skips queued subtrees");
            GD.Print("IRON_GAMEPLAY_HIERARCHY_PASS");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr(error);
            GetTree().Quit(1);
        }
    }
}
