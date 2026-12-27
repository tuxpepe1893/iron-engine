using Godot;
using Iron.Gameplay;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class QueriesTest : Node
{
    private interface IMarker { }
    private abstract partial class MarkerBase : Component, IMarker { }
    private partial class Marker : MarkerBase { }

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
            var leaf = new Node();
            AddChild(parent);
            var first = parent.AddComponent<Marker>();
            parent.AddChild(child);
            child.AddChild(leaf);
            var second = parent.AddComponent<Marker>(false);
            var deep = leaf.AddComponent<Marker>();
            var scene = GetTree();
            Check(first.Scene == scene && scene.Get<IMarker>() == first, "Current scene lookup");
            Check(scene.GetAllComponents<MarkerBase>().SequenceEqual(new[] { first, deep }) &&
                scene.GetAllComponents(typeof(IMarker)).Count() == 2, "Base class and interface queries");
            var matches = new List<IMarker> { second };
            scene.GetAll(matches);
            Check(matches.SequenceEqual(new[] { second, first, deep }), "Append to scene result list");

            var local = parent.Components;
            Check(local.Get(typeof(IMarker)) == first && local.Get(typeof(Marker), FindMode.DisabledInSelf) == second &&
                local.GetAll(typeof(MarkerBase), FindMode.InSelf).Count() == 2, "Runtime types and state flags");
            Check(local.GetInChildren<Marker>() == null && local.GetInDescendants<IMarker>() == deep &&
                local.GetInChildrenOrSelf<Marker>() == first && local.GetInDescendantsOrSelf<Marker>() == first,
                "Direct and recursive descendants");
            Check(deep.Components.GetInParent<Marker>() == null && deep.Components.GetInAncestors<IMarker>() == first &&
                deep.Components.GetInParentOrSelf<Marker>() == deep && deep.Components.GetInAncestorsOrSelf<Marker>() == deep,
                "Parent and ancestor depth");
            Check(child.Components.Get<Marker>(FindMode.InAncestors | FindMode.InDescendants) == deep,
                "Descending before ascending");
            var query = scene.GetAll<IMarker>();
            child.ProcessMode = ProcessModeEnum.Disabled;
            Check(query.Single() == first && local.GetInDescendants<Marker>() == null &&
                local.GetInDescendants<Marker>(true) == deep, "Inherited disabled state and lazy scene lookup");
            child.ProcessMode = ProcessModeEnum.Inherit;
            Check(query.Count() == 2, "Query refresh after reactivation");

            var snapshot = local.GetAll();
            local.Move(second, int.MinValue);
            Check(local.FirstOrDefault(c => c is Marker) == second && snapshot.First() == first,
                "Snapshot and movement past ordinary child");
            local.Move(second, int.MaxValue);
            var visited = new List<IMarker>();
            local.ForEach<IMarker>("visit", true, marker =>
            {
                visited.Add(marker);
                if (marker == second) first.Destroy();
            });
            Check(visited.Single() == second && local.Count == 1, "Reverse traversal skips removed peers");
            child.QueueFree();
            Check(!query.Any(), "Queued subtrees excluded");
            GD.Print("IRON_GAMEPLAY_QUERIES_PASS");
            scene.Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr(error);
            GetTree().Quit(1);
        }
    }
}
