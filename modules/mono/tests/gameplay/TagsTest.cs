// Gameplay tag regressions, including inherited state on native Nodes and persistent scene groups.
using System;
using System.Linq;
using System.Text.Json;
using Godot;

public partial class TagsTest : Node
{
    private static void Check(bool condition, string description)
    {
        if (!condition)
            throw new InvalidOperationException(description);
    }

    public override void _Ready()
    {
        try
        {
            RunTests();
            GD.Print("IRON_GAMEPLAY_TAGS_PASS");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError(e.ToString());
            GetTree().Quit(1);
        }
    }

    private void RunTests()
    {
        var set = new TagSet { "Player", "PLAYER" };
        Check(set.Count() == 1 && set.Contains("player"), "case-insensitive standalone set");
        Check(set.GetTokens().SetEquals([2233579705u]), "s&box Player token");
        Check(JsonSerializer.Serialize(set) == "\"Player\"", "s&box JSON format");
        set.SetFrom(JsonSerializer.Deserialize<TagSet>("\"red,small,red\""));
        Check(set.HasAll("RED", "small") && !set.Has("Player"), "JSON replacement");
        set.Toggle("RED");
        set.Set("small", false);
        Check(set.IsEmpty, "toggle and set");

        var parent = new Node();
        var sibling = new Node();
        var child = new Node();
        var leaf = new Node();
        AddChild(parent);
        AddChild(sibling);
        parent.AddChild(child);
        child.AddChild(leaf);
        int notifications = 0;
        leaf.Tags.Changed += () => notifications++;
        parent.Tags.Add("Red", "RED", "ok-tag_1.2", "bad tag", "bad!", "", new string('a', 33));
        Check(notifications == 1 && parent.Tags.Count() == 2, "batch validation and one inherited notification");
        Check(leaf.Tags.Has("RED") && !leaf.Tags.Has("red", false), "local vs inherited lookup");
        leaf.Tags.Add("red");
        leaf.Tags.Remove("red");
        Check(!leaf.Tags.TryGetAll(false).Any() && notifications == 1, "inherited tag is not duplicated or removed");
        leaf.Tags.Add("Own");
        Check(leaf.Tags.TryGetAll(false).Single() == "own", "lowercase storage");
        Check(leaf.Tags.GetTokens().Count == 3 && leaf.Tags.HasAll(parent.Tags), "ancestor tokens");
        sibling.Tags.Add("blue");
        Check(leaf.Tags.GetSuggested().Contains("blue"), "sibling suggestions");
        var red = GetTree().FindAllWithTag("RED");
        Check(red.SequenceEqual([parent, child, leaf]), "scene lookup includes inherited tags in tree order");
        var filter = new TagSet { "RED", "own" };
        var matching = child.FindAllWithTags(filter);
        filter.RemoveAll();
        Check(matching.Single() == leaf, "subtree all-tags query captures its filter and inherits from outside");
        Check(GetTree().FindAllWithTags("red", "own").Single() == leaf, "scene query requires all tags");
        Check(!parent.FindAllWithTag("blue").Any() && child.FindAllWithTags().SequenceEqual([child, leaf]),
            "subtree scope and empty filter");
        child.Reparent(sibling);
        Check(red.Single() == parent && !matching.Any() && GetTree().FindAllWithTags("blue", "OWN").Single() == leaf,
            "tag searches follow reparenting");
        Check(!leaf.Tags.Has("red") && leaf.Tags.HasAll("blue", "own"), "ancestor reparent");
        Check(leaf.Tags.GetTokens().Count == 2, "reparented tokens");
        sibling.Tags.Remove("BLUE");
        Check(leaf.Tags.HasAny("own", "absent") && !leaf.Tags.Has("blue"), "live parent removal");

        leaf.AddToGroup("ordinary_group");
        leaf.Tags.SetAll("alpha beta");
        var copy = leaf.Duplicate();
        Check(copy.Tags.HasAll("alpha", "beta"), "native duplication");
        copy.Tags.RemoveAll();
        Check(copy.IsInGroup("ordinary_group") && !copy.Tags.Any(), "preserve unrelated groups");
        copy.Tags.CloneFrom(leaf.Tags);
        using var scene = new PackedScene();
        Check(scene.Pack(copy) == Error.Ok, "pack tags");
        var instance = scene.Instantiate();
        Check(instance.Tags.HasAll("alpha", "beta"), "persistent local tags");
        var tags = instance.Tags;
        instance.Free();
        tags.Add("late");
        tags.RemoveAll();
        Check(!tags.Has("late"), "freed node");
        var detached = copy.FindAllWithTag("alpha");
        Check(detached.Single() == copy && !GetTree().FindAllWithTag("alpha").Contains(copy),
            "detached subtree excluded from scene search");
        copy.Free();
        Check(!detached.Any(), "search skips a freed root");
    }
}
