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
            await ToSignal(_tree, SceneTree.SignalName.ProcessFrame);
    }

    /// <summary>ResourceLoader.Exists and Mounts.Exists take the same lookup, so they must answer alike at every moment (issue 254), and right for an enabled mount.</summary>
    private void ExistsAgrees(string name, bool enabled)
    {
        const string present = "mount://tmount/tex/pic.tga", absent = "mount://tmount/nope.tga";
        var answers = $"loader {ResourceLoader.Exists(present)} {ResourceLoader.Exists(absent)} mounts {Mounts.Exists(present)} {Mounts.Exists(absent)}";
        Check(name, ResourceLoader.Exists(present) == enabled && Mounts.Exists(present) == enabled && !ResourceLoader.Exists(absent) && !Mounts.Exists(absent), $"{answers}, expected {enabled}");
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

    private SceneTree _tree = null!;

    private async Task Run()
    {
        // Opening another scene takes this one (the edited scene) out of the tree.
        _tree = GetTree();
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
        _tree.Quit(_failed ? 1 : 0);
    }

    private async Task WaitFor(Func<bool> condition, int frames = 120)
    {
        for (var i = 0; i < frames && !condition(); i++)
        {
            await Frames(1);
            await Task.Delay(25);
        }
    }

    private async Task CheckThumbnails(Node dock)
    {
        // The notices of the mount, declared in res://mounts/tmount/ThirdPartyNotices.txt, in the dock's details and a dialog.
        var notices = dock.Call("GetThirdPartyNotices").AsString();
        Check("dock-notices", (bool)dock.Call("CanShowNotices") && notices.Contains("Libfoo") && dock.Call("GetDetails").AsString().Contains("Third-party notices: available") && notices == Mounts.GetThirdPartyNotices("tmount"),
            $"'{dock.Call("GetDetails")}' '{notices}'");
        Check("dock-notices-dialog", dock.Call("ShowThirdPartyNotices").AsString() == notices && dock.Call("GetNoticesDialogText").AsString() == notices);
        foreach (var dialog in dock.GetChildren().OfType<AcceptDialog>())
            dialog.Hide(); // an open dialog is exclusive and would stop Quick Open from showing

        // The resource list shows a thumbnail instead of the type icon where there is one. The project ships one for quad.model (a
        // model, which a headless editor cannot draw); the texture's is generated.
        const string quad = "mount://tmount/models/quad.model";
        const string tga = "mount://tmount/tex/pic.tga";
        const string glb = "mount://tmount/models/two_triangles.glb";
        dock.Call("SetFilter", "pic.tga");
        await WaitFor(() => dock.Call("GetResourceIconKind", tga).AsString() == "thumbnail");
        Check("dock-thumbnail-generated", dock.Call("GetResourceIconKind", tga).AsString() == "thumbnail" && MountUtility.GetPreviewSource(tga) is MountThumbnailSource.Generated or MountThumbnailSource.Cache, $"{dock.Call("GetResourceIconKind", tga)} {MountUtility.GetPreviewSource(tga)}");
        dock.Call("SetFilter", "model");
        await WaitFor(() => dock.Call("GetResourceIconKind", quad).AsString() == "thumbnail");
        Check("dock-thumbnail-shipped", dock.Call("GetResourceIconKind", quad).AsString() == "thumbnail" && MountUtility.GetPreviewSource(quad) == MountThumbnailSource.Shipped, $"{dock.Call("GetResourceIconKind", quad)} {MountUtility.GetPreviewSource(quad)}");

        // Without a renderer (a headless editor) a model has no thumbnail: the row keeps its type icon. With one, the model is drawn.
        var canRender = MountUtility.CanRenderPreviews;
        dock.Call("SetFilter", "two_triangles.glb");
        if (canRender)
            await WaitFor(() => dock.Call("GetResourceIconKind", glb).AsString() == "thumbnail", 600);
        else
        {
            await Frames(10);
            await Task.Delay(300);
            await Frames(10);
        }
        var glbKind = dock.Call("GetResourceIconKind", glb).AsString();
        Check("dock-model-fallback-icon", glbKind == (canRender ? "thumbnail" : "type") && (MountUtility.GetPreviewTexture(glb) is not null) == canRender, $"{glbKind} canRender={canRender}");

        // Selecting a resource shows its preview next to the buttons, and a drag carries it.
        dock.Call("SelectResource", quad);
        await WaitFor(() => dock.Call("GetSelectedPreview").AsGodotObject() is Texture2D);
        var preview = dock.Call("GetSelectedPreview").AsGodotObject() as Texture2D;
        Check("dock-selected-preview", preview is not null && preview.GetWidth() == MountUtility.ThumbnailSize && ReferenceEquals(preview, MountUtility.PeekPreviewTexture(quad)));
        var drag = dock.Call("GetDragPreviewForTest").As<Control>();
        var withThumbnail = drag is not null && drag.GetChildren().OfType<TextureRect>().Any(r => ReferenceEquals(r.Texture, preview)) && drag.GetChildren().OfType<Label>().Any(l => l.Text == "quad.model");
        drag?.Free();
        dock.Call("SelectResource", glb);
        var plain = dock.Call("GetDragPreviewForTest").As<Control>();
        var withoutThumbnail = plain is not null && plain.GetChildren().OfType<TextureRect>().Any() == canRender;
        plain?.Free();
        Check("dock-drag-preview", withThumbnail && withoutThumbnail, $"{withThumbnail} {withoutThumbnail}");

        // The generator the editor gave EditorResourcePreview draws a loaded mount:// texture (what the inspector's resource pickers ask for).
        // A headless editor does not run the previewer thread, so the generator is called as the previewer does: off the main thread.
        var loaded = ResourceLoader.Load(tga);
        var viaGenerator = await Task.Run(() => dock.Call("GeneratePreviewForTest", loaded).AsGodotObject() as Texture2D);
        var notMount = await Task.Run(() => dock.Call("GeneratePreviewForTest", new ImageTexture()).AsGodotObject());
        Check("editor-resource-preview", viaGenerator is { } drawn && drawn.GetWidth() == MountUtility.ThumbnailSize && ReferenceEquals(drawn, MountUtility.PeekPreviewTexture(tga)) && notMount is null,
            $"{viaGenerator} {notMount}");

        // The generated thumbnails are kept in the editor's cache folder.
        var cache = MountUtility.ThumbnailCacheDirectory ?? "";
        var editorCache = EditorInterface.Singleton.GetEditorPaths().GetCacheDir();
        Check("thumbnail-cache-in-editor-cache", cache.StartsWith(editorCache) && Directory.Exists(Path.Combine(cache, "tmount")) && Directory.GetFiles(Path.Combine(cache, "tmount"), "*.png").Length > 0, cache);
        dock.Call("SetFilter", "");
    }

    private async Task CheckFlagFilters(Node dock)
    {
        async Task<int> Count(string filter)
        {
            dock.Call("SetFilter", filter);
            await Frames(10);
            await Task.Delay(300);
            await Frames(10);
            return (int)dock.Call("GetResourceCount");
        }

        // Developer-only resources stay out of the list until the Developer box is ticked.
        var hidden = await Count("debug");
        dock.Call("SetShowDeveloper", true);
        await Frames(10);
        await Task.Delay(300);
        await Frames(10);
        var shown = (int)dock.Call("GetResourceCount");
        dock.Call("SetShowDeveloper", false);
        Check("dock-hides-developer", hidden == 0 && shown == 1, $"{hidden} {shown}");

        var byTag = await Count("tag:fx");
        var byFlag = await Count("flag:effect");
        Check("dock-tag-filter", byTag == 1 && byFlag == 1, $"{byTag} {byFlag}");
        var tooltip = dock.Call("GetResourceTooltip", "mount://tmount/models/smoke.model").AsString();
        Check("dock-flag-tooltip", tooltip.Contains("Effect") && tooltip.Contains("fx"), tooltip);
        dock.Call("SetFilter", "");
    }

    private static Node? FindByClass(Node root, string className)
    {
        if (root.GetClass() == className)
            return root;
        foreach (var child in root.GetChildren())
            if (FindByClass(child, className) is { } found)
                return found;
        return null;
    }

    private static AcceptDialog? FindVisibleDialog(Node root)
    {
        if (root is AcceptDialog { Visible: true } dialog && root.GetClass() == "EditorQuickOpenDialog")
            return dialog;
        foreach (var child in root.GetChildren())
            if (FindVisibleDialog(child) is { } found)
                return found;
        return null;
    }

    private static bool Lists(Node root, string text) =>
        root is Label { Visible: true } label && label.IsVisibleInTree() && label.Text == text || root.GetChildren().Any(child => Lists(child, text));

    /// <summary>Types the query into the visible Quick Open dialog and returns whether it lists the file, pressing OK when it does.</summary>
    private async Task<bool> DriveQuickOpen(string query)
    {
        await Frames(5);
        var dialog = FindVisibleDialog(EditorInterface.Singleton.GetBaseControl())!; // the editor has two Quick Open dialogs
        var search = dialog.GetChildren().Select(c => FindByClass(c, "LineEdit")).First(n => n is not null) as LineEdit;
        search!.Text = query;
        search.EmitSignal(LineEdit.SignalName.TextChanged, query);
        await Frames(5);
        var listed = Lists(dialog, Path.GetFileName(query));
        if (listed)
            dialog.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
        else
            dialog.EmitSignal(AcceptDialog.SignalName.Canceled); // so the interface disconnects its callback, as the Cancel button does
        dialog.Hide();
        await Frames(2);
        return listed;
    }

    /// <summary>Opens Quick Open for the base types, types the query and returns the path it picks when OK is pressed, or null.</summary>
    private async Task<(bool Listed, string? Picked)> QuickOpen(string[] baseTypes, string query)
    {
        string? picked = null;
        var types = new Godot.Collections.Array<StringName>(baseTypes.Select(t => new StringName(t)));
        EditorInterface.Singleton.PopupQuickOpen(Callable.From<string>(path => picked = path), types);
        var listed = await DriveQuickOpen(query);
        return (listed, string.IsNullOrEmpty(picked) ? null : picked);
    }

    private async Task CheckQuickOpen()
    {
        // A mount that is enabled but not indexed yet is not indexed by opening the dialog, so it is not listed. The editor indexes an
        // enabled mount within a few frames, so the dialog is opened in the same frame as the mount is enabled, until it finds it pending.
        const string tga = "mount://tmount/tex/pic.tga";
        var listed = true;
        var pending = false;
        string? picked = null;
        for (var attempt = 0; attempt < 20 && !pending; attempt++)
        {
            picked = null;
            Mounts.SetEnabled("tmount", false);
            Mounts.SetEnabled("tmount", true);
            EditorInterface.Singleton.PopupQuickOpen(Callable.From<string>(path => picked = path), [new StringName("Texture2D")]);
            pending = Mounts.Get("tmount")!.State == MountState.Pending;
            listed = await DriveQuickOpen("pic.tga");
            await WaitFor(() => Mounts.Get("tmount")!.State == MountState.Ready);
        }
        Check("quick-open-skips-unindexed", pending && !listed && string.IsNullOrEmpty(picked), $"pending {pending} listed {listed} '{picked}'");

        // Quick Open (and so the Quick Load of a resource property) lists the mounted resources of the right types.
        await WaitFor(() => Mounts.Get("tmount")!.State == MountState.Ready);
        (listed, picked) = await QuickOpen(["Texture2D"], "pic.tga");
        Check("quick-open-lists-mount", listed && picked == tga && ResourceLoader.Load(picked) is Texture2D, $"{listed} '{picked}'");
        (listed, picked) = await QuickOpen(["PackedScene"], "pic.tga");
        Check("quick-open-filters-type", !listed && picked is null, $"{listed} '{picked}'");
        (listed, picked) = await QuickOpen(["AudioStream"], "tone.ogg");
        Check("quick-open-audio", listed && picked == "mount://tmount/audio/tone.ogg" && ResourceLoader.Load(picked) is AudioStream, $"{listed} '{picked}'");

        // The editor's own Quick Open (File menu) opens files of the project, so it does not offer a mount:// file.
        Check("quick-open-menu-no-mounts", !await FileMenuQuickOpen("pic.tga"), "File > Quick Open lists a mounted texture");

        // A resource picker's Quick Load button assigns the mounted texture to the property without typing the path.
        var picker = new EditorResourcePicker { BaseType = "Texture2D" };
        EditorInterface.Singleton.GetBaseControl().AddChild(picker);
        await Frames(3);
        FindQuickLoadButton(picker)!.EmitSignal(BaseButton.SignalName.Pressed);
        listed = await DriveQuickOpen("pic.tga");
        await Frames(2);
        Check("quick-open-picker-assigns", listed && picker.EditedResource is Texture2D { ResourcePath: tga }, $"{listed} {picker.EditedResource?.ResourcePath}");
        picker.QueueFree();
    }

    private static Button? FindQuickLoadButton(Node root) =>
        root is Button { TooltipText: "Quick Load" } button ? button : root.GetChildren().Select(FindQuickLoadButton).FirstOrDefault(b => b is not null);

    private static PopupMenu? FindMenuWith(Node root, string text)
    {
        if (root is PopupMenu menu && Enumerable.Range(0, menu.ItemCount).Any(i => menu.GetItemText(i) == text))
            return menu;
        return root.GetChildren().Select(c => FindMenuWith(c, text)).FirstOrDefault(m => m is not null);
    }

    /// <summary>Opens the editor's own Quick Open from the File menu and returns whether it lists the file.</summary>
    private async Task<bool> FileMenuQuickOpen(string query)
    {
        var menu = FindMenuWith(EditorInterface.Singleton.GetBaseControl(), "Quick Open...")!;
        for (var i = 0; i < menu.ItemCount; i++)
            if (menu.GetItemText(i) == "Quick Open...")
                menu.EmitSignal(PopupMenu.SignalName.IdPressed, menu.GetItemId(i));
        return await DriveQuickOpen(query);
    }

    private async Task CheckOpenAsScene(Node dock)
    {
        // A mounted scene is saved into the project as a scene of its own and opened.
        const string level = "mount://tmount/scenes/level.scene";
        const string saved = "res://local_level.tscn";
        var ok = (bool)dock.Call("OpenAsLocalScene", level, saved);
        await WaitFor(() => EditorInterface.Singleton.GetEditedSceneRoot()?.SceneFilePath == saved);
        var root = EditorInterface.Singleton.GetEditedSceneRoot();
        Check("open-scene-saved", ok && File.Exists(ProjectSettings.GlobalizePath(saved)) && !File.ReadAllText(ProjectSettings.GlobalizePath(saved)).Contains("mount://tmount/scenes"), $"{ok}");
        Check("open-scene-edited", root is not null && root.Name == "Level" && root.SceneFilePath == saved && root.GetNodeOrNull<Node3D>("Spawn") is { } spawn && spawn.Position == new Vector3(1, 2, 3)
            && root.GetNodeOrNull<MeshInstance3D>("Floor") is { Mesh: BoxMesh box } && box.Size == new Vector3(10, 1, 10), $"{root?.Name} {root?.SceneFilePath} {root?.GetChildCount()}");

        // A model (built from raw geometry) becomes a scene with its mesh inside the file.
        ok = (bool)dock.Call("OpenAsLocalScene", "mount://tmount/models/quad.model", "res://local_quad.tscn");
        await WaitFor(() => EditorInterface.Singleton.GetEditedSceneRoot()?.SceneFilePath == "res://local_quad.tscn");
        Check("open-model-edited", ok && EditorInterface.Singleton.GetEditedSceneRoot() is MeshInstance3D { Mesh: ArrayMesh mesh } && mesh.GetSurfaceCount() == 2, $"{ok} {(EditorInterface.Singleton.GetEditedSceneRoot() as MeshInstance3D)?.Mesh?.GetSurfaceCount()}");

        // Only scenes and models can be opened; a missing path or a texture is refused without a file.
        var texture = (bool)dock.Call("OpenAsLocalScene", "mount://tmount/tex/pic.tga", "res://local_pic.tscn");
        Check("open-texture-refused", !texture && !File.Exists(ProjectSettings.GlobalizePath("res://local_pic.tscn")));
    }

    private async Task RunChecks()
    {
        var dock = FindDock(EditorInterface.Singleton.GetBaseControl());
        Check("dock-exists", dock is not null, "no dock named Mounts with GetMountCount in the editor");
        if (dock is null)
            return;

        // The game assembly is loaded in the editor, so its mount is listed, not installed yet.
        Check("dock-lists-mount", (int)dock.Call("GetMountCount") == 2 && Mounts.Get("tmount") is { IsInstalled: false }, $"{dock.Call("GetMountCount")}");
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
        // Nothing indexes an enabled mount until something uses it: with no mount selected in the dock it stays pending (issue 281).
        await Frames(60);
        Check("enabled-mount-not-indexed", Mounts.Get("tmount") is { IsMounted: true, IsIndexed: false, State: MountState.Pending }, $"{Mounts.Get("tmount")?.State}");
        Check("select-mount", (bool)dock.Call("SelectMount", "tmount") && dock.Call("GetSelectedMount").AsString() == "tmount");
        await Frames(10);
        await Task.Delay(500);
        await Frames(10);
        Check("dock-browses-resources", (int)dock.Call("GetResourceCount") > 0,
            $"{dock.Call("GetResourceCount")} status '{dock.Call("GetStatus")}' state {Mounts.Get("tmount")?.State} mounted {Mounts.Get("tmount")?.IsMounted} errors {string.Join("; ", Mounts.Get("tmount")?.Errors ?? [])}");

        ExistsAgrees("exists-agrees-selected", enabled: true);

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

        await CheckThumbnails(dock);
        await CheckFlagFilters(dock);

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
        ExistsAgrees("exists-agrees-reenabled", enabled: true);

        await CheckQuickOpen();
        await CheckOpenAsScene(dock);
    }
}
