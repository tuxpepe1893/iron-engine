using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Iron.Mounting;

/// <summary>
/// Runs inside the editor (misc/iron/test_mounts_editor.py: --headless --editor on the test project) and drives the Mounts dock the
/// editor adds: lists the mount, browses its resources, drags and instantiates one into this scene, toggles the project setting.
/// Prints <c>MNT_EDITOR_OK name</c> lines and <c>MNT_EDITOR_DONE</c>.
/// </summary>
[Tool]
public partial class EditorProbe : Node
{
    private bool _failed;

    private static void Print(string line)
    {
        GD.Print(line);
        Console.Out.Flush();
    }

    private void Check(string name, bool ok, string detail = "")
    {
        if (ok)
            Print($"MNT_EDITOR_OK {name}");
        else
        {
            _failed = true;
            Print($"MNT_EDITOR_FAIL {name}: {detail}");
        }
    }

    private async Task Frames(int count)
    {
        for (var i = 0; i < count; i++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private static Node? FindDock(Node root)
    {
        if (root.Name == "Mounts" && root.HasMethod("GetMountCount"))
            return root;
        foreach (var child in root.GetChildren())
            if (FindDock(child) is { } found)
                return found;
        return null;
    }

    public override void _Ready()
    {
        if (!Engine.IsEditorHint())
            return;
        _ = Run();
    }

    private async Task Run()
    {
        try
        {
            await Frames(20);
            await RunChecks();
        }
        catch (Exception e)
        {
            Print($"MNT_EDITOR_FAIL exception: {e}");
            _failed = true;
        }
        Print("MNT_EDITOR_DONE");
        GetTree().Quit(_failed ? 1 : 0);
    }

    private async Task RunChecks()
    {
        var dock = FindDock(EditorInterface.Singleton.GetBaseControl());
        Check("dock-exists", dock is not null, "no dock named Mounts with GetMountCount in the editor");
        if (dock is null)
            return;

        // The game assembly is loaded in the editor, so its mount is listed, not installed yet.
        Check("dock-lists-mount", (int)dock.Call("GetMountCount") == 1 && Mounts.Get("tmount") is { IsInstalled: false }, $"{dock.Call("GetMountCount")}");
        Check("dock-project-enabled", (bool)Mounts.IsEnabled("tmount") && ProjectSettings.GetSetting("mounts/enabled").AsStringArray().Contains("tmount"));

        // Enabling a mount that is not installed does not add it to the project.
        dock.Call("SetProjectEnabled", "tmount", false);
        dock.Call("SetProjectEnabled", "tmount", true);
        Check("uninstalled-not-saved", !ProjectSettings.GetSetting("mounts/enabled").AsStringArray().Contains("tmount") && Mounts.Get("tmount") is { IsMounted: false },
            string.Join(",", ProjectSettings.GetSetting("mounts/enabled").AsStringArray()));

        // Point it at the fixture folder (what the Install Path dialog does) and browse.
        var dir = OS.GetEnvironment("IRON_MNT_FIXTURE");
        Check("fixture-dir", Directory.Exists(dir), dir);
        Mounts.SetPath("tmount", dir);
        dock.Call("RefreshMounts");
        dock.Call("SetProjectEnabled", "tmount", true);
        Check("mount-installed", Mounts.Get("tmount") is { IsInstalled: true });
        Check("select-mount", (bool)dock.Call("SelectMount", "tmount") && dock.Call("GetSelectedMount").AsString() == "tmount");
        await Frames(10);
        await Task.Delay(500);
        await Frames(10);
        Check("dock-browses-resources", (int)dock.Call("GetResourceCount") > 0,
            $"{dock.Call("GetResourceCount")} status '{dock.Call("GetStatus")}' state {Mounts.Get("tmount")?.State} mounted {Mounts.Get("tmount")?.IsMounted} errors {string.Join("; ", Mounts.Get("tmount")?.Errors ?? [])}");

        // Select a resource, as a click, and drag it: the data is what the FileSystem dock gives.
        const string path = "mount://tmount/models/quad.model";
        Check("select-resource", (bool)dock.Call("SelectResource", path) && dock.Call("GetSelectedResourcePath").AsString() == path, dock.Call("GetSelectedResourcePath").AsString());
        var drag = dock.Call("GetDragDataForTest").AsGodotDictionary();
        Check("drag-data", drag["type"].AsString() == "files" && drag["files"].AsStringArray().SequenceEqual(new[] { path }), drag.ToString());

        // Instantiate it into the scene being edited (this one).
        Check("edited-scene", EditorInterface.Singleton.GetEditedSceneRoot() == this || GetParent() == EditorInterface.Singleton.GetEditedSceneRoot() || EditorInterface.Singleton.GetEditedSceneRoot() is not null,
            $"{EditorInterface.Singleton.GetEditedSceneRoot()}");
        var scene = EditorInterface.Singleton.GetEditedSceneRoot();
        var before = scene?.GetChildCount() ?? 0;
        var added = (int)dock.Call("InstantiateSelected");
        Check("instantiate", added == 1 && scene is not null && scene.GetChildCount() == before + 1 && scene.GetChildren().Last() is MeshInstance3D quad && quad.Name == "Quad" && quad.Owner == scene && quad.SceneFilePath == path,
            $"added {added}, children {scene?.GetChildCount()} (was {before}), last {scene?.GetChildren().LastOrDefault()?.Name} {scene?.GetChildren().LastOrDefault()?.SceneFilePath}");

        // A texture cannot be instantiated.
        Check("select-texture", (bool)dock.Call("SelectResource", "mount://tmount/tex/pic.tga"));
        Check("texture-not-instantiated", (int)dock.Call("InstantiateSelected") == 0);

        // Filtering lists the matches flat.
        dock.Call("SetFilter", "bc");
        await Frames(10);
        await Task.Delay(300);
        await Frames(10);
        Check("filter", (int)dock.Call("GetResourceCount") == 4, $"{dock.Call("GetResourceCount")} (bc1, bc3, bc5, bc7)");
        dock.Call("SetFilter", "");

        // The Project checkbox: the mounts/enabled project setting, saved with the project.
        var projectFile = ProjectSettings.GlobalizePath("res://project.iron");
        dock.Call("SetProjectEnabled", "tmount", false);
        Check("project-disabled", !ProjectSettings.GetSetting("mounts/enabled").AsStringArray().Contains("tmount") && !File.ReadAllText(projectFile).Contains("tmount"), File.ReadAllText(projectFile));
        dock.Call("SetProjectEnabled", "tmount", true);
        Check("project-enabled", ProjectSettings.GetSetting("mounts/enabled").AsStringArray().Contains("tmount") && File.ReadAllText(projectFile).Contains("tmount"));

        // The Enabled checkbox: the player's choice.
        dock.Call("SetPlayerEnabled", "tmount", false);
        Check("player-disabled", !Mounts.Get("tmount")!.IsMounted && !Mounts.IsEnabled("tmount"));
        await Frames(5);
        Check("disabled-empty-browser", (int)dock.Call("GetResourceCount") == 0, $"{dock.Call("GetResourceCount")}");
        dock.Call("SetPlayerEnabled", "tmount", true);
        Check("player-enabled", Mounts.Get("tmount")!.IsMounted || Mounts.Get("tmount")!.State == MountState.Pending);
    }
}
