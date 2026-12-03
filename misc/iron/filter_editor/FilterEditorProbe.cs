using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

[Tool]
public partial class FilterEditorProbe : EditorPlugin
{
    private readonly List<object> checks = new();
    private void Require(string name, bool passed)
    {
        checks.Add(new { name, passed, expected = 1, observed = passed ? 1 : 0, tolerance = 0, relation = "absolute-error" });
        if (!passed) throw new InvalidOperationException(name);
    }

    private async Task Settle()
    {
        for (int i = 0; i < 8; ++i) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private static IEnumerable<Node> Descendants(Node node)
    {
        foreach (var child in node.GetChildren())
        {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static void ToggleFlag(EditorInspector inspector, string property, string label, bool enabled)
    {
        foreach (var node in Descendants(inspector))
            if (node is EditorProperty editor && editor.GetEditedProperty() == property)
                foreach (var child in Descendants(node))
                    if (child is CheckBox check && check.Text == label)
                    {
                        check.SetPressedNoSignal(enabled);
                        check.EmitSignal(BaseButton.SignalName.Pressed);
                        return;
                    }
        throw new InvalidOperationException($"Missing inspector control: {property} {label}");
    }

    public override async void _EnterTree()
    {
        string error = null;
        try { await Run(); }
        catch (Exception exception) { error = exception.ToString(); }
        File.WriteAllText(OS.GetEnvironment("IRON_FILTER_EDITOR_REPORT"), JsonSerializer.Serialize(new {
            @case = "editor.filter64-authoring", status = error == null ? "pass" : "fail", checks, error,
            execution_mode = "headless", engine_path = OS.GetExecutablePath()
        }));
        GD.Print(error == null ? $"IRON_FILTER_EDITOR_PASS: {checks.Count} inspector and scene checks" : error);
        GetTree().Quit(error == null ? 0 : 1);
    }

    private async Task Run()
    {
        await Settle();
        using var filter = new BoxPhysicsCollisionFilter { CategoryLow = 0, MaskLow = 0 };
        EditorInterface.Singleton.EditResource(filter);
        await Settle();
        var inspector = EditorInterface.Singleton.GetInspector();
        Require("editor creates filter resource and inspector", inspector.GetEditedObject() == filter);
        ToggleFlag(inspector, "category_high", "64", true);
        await Settle();
        Require("inspector checkbox sets category bit 64", filter.CategoryHigh == 0x80000000u && filter.CategoryLow == 0);
        ToggleFlag(inspector, "mask_high", "64", true);
        await Settle();
        Require("inspector checkbox sets mask bit 64", filter.MaskHigh == 0x80000000u && filter.MaskLow == 0);
        var manager = GetUndoRedo();
        var history = manager.GetHistoryUndoRedo(manager.GetObjectHistoryId(filter));
        Require("editor history contains inspector edits", history.HasUndo());
        history.Undo(); await Settle();
        Require("editor undo clears mask and preserves category", filter.MaskHigh == 0 && filter.CategoryHigh == 0x80000000u);
        history.Redo(); await Settle();
        Require("editor redo restores mask bit 64", filter.MaskHigh == 0x80000000u);
        ToggleFlag(inspector, "category_low", "32", true); await Settle();
        Require("lower inspector half preserves upper bits", filter.CategoryLow == 0x80000000u && filter.CategoryHigh == 0x80000000u);
        ToggleFlag(inspector, "category_low", "32", false); await Settle();
        history.ClearHistory();
        using var duplicate = (BoxPhysicsCollisionFilter)filter.Duplicate();
        Require("editor resource duplicate retains unsigned bits", duplicate != filter && duplicate.CategoryHigh == 0x80000000u && duplicate.MaskHigh == 0x80000000u);
        Require("editor resource save succeeds", ResourceSaver.Save(duplicate, "res://authored-filter.tres") == Error.Ok);
        using var reloaded = ResourceLoader.Load<BoxPhysicsCollisionFilter>("res://authored-filter.tres", "", ResourceLoader.CacheMode.IgnoreDeep);
        Require("editor resource reopens bit 64", reloaded.CategoryHigh == 0x80000000u && reloaded.MaskHigh == 0x80000000u);
        using var scene = new PackedScene();
        var root = new Node2D { Name = "AuthoredPhysics" };
        root.SetMeta("collision_filter", reloaded);
        try { Require("editor scene packs authored resource", scene.Pack(root) == Error.Ok); }
        finally { root.Free(); }
        Require("editor scene saves authored resource", ResourceSaver.Save(scene, "res://Authored.tscn") == Error.Ok);
        EditorInterface.Singleton.OpenSceneFromPath("res://Authored.tscn"); await Settle();
        var opened = EditorInterface.Singleton.GetEditedSceneRoot();
        Require("editor opens scene with resource", opened != null && opened.HasMeta("collision_filter"));
        var sceneFilter = opened.GetMeta("collision_filter").As<BoxPhysicsCollisionFilter>();
        Require("scene resource preserves both upper fields", sceneFilter.CategoryHigh == 0x80000000u && sceneFilter.MaskHigh == 0x80000000u);
        EditorInterface.Singleton.ReloadSceneFromPath("res://Authored.tscn"); await Settle();
        var reopened = EditorInterface.Singleton.GetEditedSceneRoot().GetMeta("collision_filter").As<BoxPhysicsCollisionFilter>();
        Require("editor scene reload retains filter", reopened.CategoryHigh == 0x80000000u && reopened.MaskHigh == 0x80000000u);
        inspector.Edit(null);
    }
}
