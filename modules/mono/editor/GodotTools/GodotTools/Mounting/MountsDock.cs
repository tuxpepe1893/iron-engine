// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Tools/Assets/MountAsset/MountAsset.cs @ d8a8c6c (sbox-public-mounting in misc/iron/dependencies.json)
// Adapted to Iron Engine: s&box lists the files of a mount in its asset browser, as Asset objects (MountAsset) whose
// "open" opens a scene session. Iron has no asset system to add them to, so this dock lists the mounts and browses their
// resources itself; "open" is "instantiate in the edited scene" for scenes and models and "inspect" for the rest.

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using GodotTools.Internals;
using Iron.Mounting;
using static GodotTools.Internals.Globals;

namespace GodotTools.Mounting
{
    /// <summary>
    /// The Mounts dock: the mounts found in the project (and its add-ons) with whether their game is installed and whether they
    /// are enabled, for the player and for the project; the install path; and a browser of a mount's resources whose
    /// <c>mount://</c> paths can be dragged into the scene, instantiated into it, or inspected.
    /// </summary>
    public partial class MountsDock : EditorDock
    {
        private const int ColumnName = 0, ColumnEnabled = 1, ColumnProject = 2;
        private const int MaxFilteredResults = 1000;

        private readonly EditorPlugin _plugin;
        private Tree _mountsTree = null!;
        private Tree _resourcesTree = null!;
        private LineEdit _filter = null!;
        // The id of the "All" entry of the type filter; -1 would make Godot use the index, which is a resource type.
        private const int AllTypes = 1000;
        private OptionButton _typeFilter = null!;
        private CheckBox _developer = null!;
        private Label _status = null!;
        private Button _refreshButton = null!;
        private Button _pathButton = null!;
        private Button _instantiateButton = null!;
        private Button _inspectButton = null!;
        private Button _openButton = null!;
        private FileDialog _openDialog = null!;
        private Button _copyButton = null!;
        private FileDialog _pathDialog = null!;
        private Label _details = null!;
        private Button _noticesButton = null!;
        private AcceptDialog _noticesDialog = null!;
        private TextEdit _noticesText = null!;
        private TextureRect _preview = null!;
        private string? _selectedNotices;
        // The items of the resource list by mount:// path, to put a thumbnail on an item when it is ready. Cleared with the list.
        private readonly Dictionary<string, TreeItem> _items = new(StringComparer.OrdinalIgnoreCase);
        private int _thumbGeneration;
        private int _thumbBudget;
        // How many thumbnails one listing asks for: each loads and scales a resource, so a mount with thousands of files
        // shows type icons for the rest. Folders get their own budget when they open.
        private const int ThumbnailsPerListing = 100;
        private const int ThumbnailIconSize = 32;
        private string? _selectedIdent;
        private bool _refreshQueued;
        // The least width of the dock's autowrapping labels.
        private const float LabelMinWidth = 160;
        // The least height of the lists below which the dock scrolls.
        private const float ContentMinHeight = 440;

        private int _generation;
        private readonly Action<BaseGameMount> _stateChanged;
        private readonly Action _mountsChanged;

        /// <summary>The resource a drag started from or the selection holds: a <c>mount://</c> path.</summary>
        public string SelectedResourcePath { get; private set; } = "";

        /// <summary>The ident of the selected mount, or an empty string.</summary>
        public string SelectedMount => _selectedIdent ?? "";

        public MountsDock(EditorPlugin plugin)
        {
            _plugin = plugin;
            Name = "Mounts".TTR();
            IconName = "Folder";
            DefaultSlot = DockSlot.LeftBr; // a tab next to FileSystem, not a column of its own
            AvailableLayouts = DockLayout.Vertical | DockLayout.Horizontal | DockLayout.Floating;
            _stateChanged = _ => QueueRefresh();
            _mountsChanged = QueueRefresh;
        }

        // The editor creates a managed class by its parameterless constructor when it restores a layout.
        public MountsDock() : this(GodotSharpEditor.Instance)
        {
        }

        public override void _Ready()
        {
            base._Ready();

            // The content has a height of its own (the two lists and their buttons), which a dock in a short window must not
            // pass on to the editor's layout: it would push the bottom panel off the screen. A scroll container has no minimum
            // height, so a short dock scrolls instead.
            var scroll = new ScrollContainer
            {
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
                SizeFlagsVertical = SizeFlags.ExpandFill,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            AddChild(scroll);
            var root = new VSplitContainer { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, ContentMinHeight) };
            scroll.AddChild(root);

            // The mounts.
            var top = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 90) };
            root.AddChild(top);

            _mountsTree = new Tree
            {
                Columns = 3,
                ColumnTitlesVisible = true,
                HideRoot = true,
                SelectMode = Tree.SelectModeEnum.Row,
                SizeFlagsVertical = SizeFlags.ExpandFill,
            };
            _mountsTree.SetColumnTitle(ColumnName, "Mount".TTR());
            _mountsTree.SetColumnTitle(ColumnEnabled, "Enabled".TTR());
            _mountsTree.SetColumnTitle(ColumnProject, "Project".TTR());
            _mountsTree.SetColumnTitleTooltipText(ColumnEnabled, "Mount this game for you: your choice, saved in user://mounts.json for every project.".TTR());
            _mountsTree.SetColumnTitleTooltipText(ColumnProject, "The project asks for this mount: saved in the mounts/enabled project setting, so the game enables it unless the player chose otherwise.".TTR());
            _mountsTree.SetColumnExpand(ColumnEnabled, false);
            _mountsTree.SetColumnExpand(ColumnProject, false);
            _mountsTree.SetColumnCustomMinimumWidth(ColumnEnabled, 70);
            _mountsTree.SetColumnCustomMinimumWidth(ColumnProject, 70);
            _mountsTree.ItemSelected += OnMountSelected;
            _mountsTree.ItemEdited += OnMountEdited;
            top.AddChild(_mountsTree);

            var mountButtons = new HFlowContainer();
            top.AddChild(mountButtons);
            _pathButton = new Button { Text = "Install Path...".TTR(), TooltipText = "Tell the mount where the game is installed.".TTR(), Disabled = true };
            _pathButton.Pressed += () => _pathDialog.PopupCenteredRatio(0.5f);
            mountButtons.AddChild(_pathButton);
            _refreshButton = new Button { Text = "Refresh".TTR(), TooltipText = "Detect the game and index its files again.".TTR(), Disabled = true };
            _refreshButton.Pressed += RefreshSelectedMount;
            mountButtons.AddChild(_refreshButton);
            _noticesButton = new Button { Text = "Third-Party Notices...".TTR(), TooltipText = "The licences of the code and data this mount includes, if it declares any.".TTR(), Disabled = true };
            _noticesButton.Pressed += () => ShowThirdPartyNotices();
            mountButtons.AddChild(_noticesButton);

            // An autowrapping label has no minimum width of its own: in a narrow dock it would wrap one character per line and
            // its height would inflate the layout. A minimum width keeps the text readable and its height bounded.
            _details = new Label { Text = "", AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(LabelMinWidth, 0) };
            top.AddChild(_details);

            _noticesDialog = new AcceptDialog { Title = "Third-Party Notices".TTR() };
            _noticesText = new TextEdit { Editable = false, CustomMinimumSize = new Vector2(480, 320), SizeFlagsVertical = SizeFlags.ExpandFill };
            _noticesDialog.AddChild(_noticesText);
            AddChild(_noticesDialog);

            _pathDialog = new FileDialog
            {
                FileMode = FileDialog.FileModeEnum.OpenDir,
                Access = FileDialog.AccessEnum.Filesystem,
                Title = "Select the game's install directory".TTR(),
            };
            _pathDialog.DirSelected += OnPathSelected;
            AddChild(_pathDialog);

            _openDialog = new FileDialog
            {
                FileMode = FileDialog.FileModeEnum.SaveFile,
                Access = FileDialog.AccessEnum.Resources,
                Title = "Save as Local Scene".TTR(),
                Filters = ["*.tscn;Scene"],
            };
            _openDialog.FileSelected += path => OpenAsLocalScene(SelectedResourcePath, path);
            AddChild(_openDialog);

            // The resources of the selected mount.
            var bottom = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 120) };
            root.AddChild(bottom);

            var filterBar = new HBoxContainer();
            bottom.AddChild(filterBar);
            _filter = new LineEdit { PlaceholderText = "Filter by name, tag:name or flag:name".TTR(), ClearButtonEnabled = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            _filter.TextChanged += _ => RebuildResources();
            filterBar.AddChild(_filter);
            _typeFilter = new OptionButton();
            _typeFilter.AddItem("All".TTR(), AllTypes);
            foreach (var type in new[] { ResourceType.Model, ResourceType.Scene, ResourceType.PrefabFile, ResourceType.Texture, ResourceType.Sound, ResourceType.Material, ResourceType.Text, ResourceType.Binary })
                _typeFilter.AddItem(type.ToString(), (int)type);
            _typeFilter.ItemSelected += _ => RebuildResources();
            filterBar.AddChild(_typeFilter);
            _developer = new CheckBox { Text = "Developer".TTR(), TooltipText = "Also list resources the game marks as developer only.".TTR() };
            _developer.Toggled += _ => RebuildResources();
            filterBar.AddChild(_developer);

            _resourcesTree = new Tree
            {
                HideRoot = true,
                SelectMode = Tree.SelectModeEnum.Multi,
                SizeFlagsVertical = SizeFlags.ExpandFill,
            };
            _resourcesTree.ItemSelected += OnResourceSelected;
            _resourcesTree.MultiSelected += (_, _, _) => OnResourceSelectionChanged();
            _resourcesTree.ItemActivated += InstantiateOrInspectSelected;
            _resourcesTree.ItemCollapsed += OnResourceFolderToggled;
            _resourcesTree.SetDragForwarding(Callable.From((Vector2 _) => GetResourceDragData()), default, default);
            bottom.AddChild(_resourcesTree);

            var resourceButtons = new HFlowContainer();
            bottom.AddChild(resourceButtons);
            _preview = new TextureRect
            {
                CustomMinimumSize = new Vector2(48, 48),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                TooltipText = "A preview of the selected resource.".TTR(),
            };
            resourceButtons.AddChild(_preview);
            _instantiateButton = new Button { Text = "Instantiate".TTR(), TooltipText = "Add the selected scene or model to the edited scene. You can also drag it into the scene.".TTR(), Disabled = true };
            _instantiateButton.Pressed += () => InstantiateSelected();
            resourceButtons.AddChild(_instantiateButton);
            _openButton = new Button { Text = "Open as Scene".TTR(), TooltipText = "Save a copy of the selected scene or model in the project and open it for editing.".TTR(), Disabled = true };
            _openButton.Pressed += OpenSelectedAsScene;
            resourceButtons.AddChild(_openButton);
            _inspectButton = new Button { Text = "Inspect".TTR(), TooltipText = "Load the selected resource and show it in the inspector.".TTR(), Disabled = true };
            _inspectButton.Pressed += InspectSelected;
            resourceButtons.AddChild(_inspectButton);
            _copyButton = new Button { Text = "Copy Path".TTR(), TooltipText = "Copy the mount:// path.".TTR(), Disabled = true };
            _copyButton.Pressed += CopySelectedPath;
            resourceButtons.AddChild(_copyButton);

            _status = new Label { Text = "", AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(LabelMinWidth, 0) };
            bottom.AddChild(_status);

            Mounts.StateChanged += _stateChanged;
            Mounts.MountsChanged += _mountsChanged;
            RefreshMounts();
            EditorMounts.CheckProjectMounts();
        }

        public override void _ExitTree()
        {
            base._ExitTree();
            Mounts.StateChanged -= _stateChanged;
            Mounts.MountsChanged -= _mountsChanged;
        }

        // Mount events come from any thread; the tree is the main thread's.
        private void QueueRefresh()
        {
            if (_refreshQueued)
                return;
            _refreshQueued = true;
            Callable.From(() =>
            {
                _refreshQueued = false;
                if (IsInstanceValid(this) && IsInsideTree())
                    RefreshMounts();
            }).CallDeferred();
        }

        /// <summary>Rebuild the list of mounts and, if the selected one is still there, its resources.</summary>
        public void RefreshMounts()
        {
            var selected = _selectedIdent;
            _mountsTree.Clear();
            var root = _mountsTree.CreateItem();
            TreeItem? toSelect = null;
            foreach (var mount in Mounts.All.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase))
            {
                var item = _mountsTree.CreateItem(root);
                item.SetMetadata(ColumnName, mount.Ident);
                item.SetText(ColumnName, $"{mount.Title}  ({Describe(mount)})");
                item.SetTooltipText(ColumnName, $"{mount.Ident}\n{mount.StoreUrl ?? ""}".Trim() + (mount.Errors.Count > 0 ? "\n" + string.Join("\n", mount.Errors) : ""));
                item.SetCellMode(ColumnEnabled, TreeItem.TreeCellMode.Check);
                item.SetEditable(ColumnEnabled, true);
                item.SetChecked(ColumnEnabled, Mounts.IsEnabled(mount.Ident));
                item.SetTooltipText(ColumnEnabled, mount.IsInstalled ? "Enable or disable this mount for you.".TTR() : "Not installed: it mounts once its game is found.".TTR());
                item.SetCellMode(ColumnProject, TreeItem.TreeCellMode.Check);
                item.SetEditable(ColumnProject, true);
                item.SetChecked(ColumnProject, EditorMounts.IsProjectMount(mount.Ident));
                if (!mount.IsInstalled)
                    item.SetCustomColor(ColumnName, GetThemeColor("disabled_font_color", "Editor"));
                else if (mount.State == MountState.Failed)
                    item.SetCustomColor(ColumnName, GetThemeColor("error_color", "Editor"));
                if (string.Equals(mount.Ident, selected, StringComparison.OrdinalIgnoreCase))
                    toSelect = item;
            }

            if (toSelect is not null)
            {
                toSelect.Select(ColumnName);
                UpdateMountButtons();
                RebuildResources();
            }
            else
            {
                _selectedIdent = null;
                UpdateMountButtons();
                RebuildResources();
            }
        }

        private static string Describe(BaseGameMount mount) => mount.State switch
        {
            MountState.Failed => "failed".TTR(),
            _ when !mount.IsInstalled => "not installed".TTR(),
            MountState.Disabled => "installed".TTR(),
            MountState.Pending or MountState.Loading => "mounting".TTR(),
            _ => "mounted".TTR(),
        };

        private void UpdateMountButtons()
        {
            var mount = SelectedMountObject();
            _pathButton.Disabled = mount is null;
            _refreshButton.Disabled = mount is null;
            _selectedNotices = mount is null ? null : Mounts.GetThirdPartyNotices(mount);
            _noticesButton.Disabled = _selectedNotices is null;
            _details.Text = mount is null ? "" : string.Format("{0}: {1}. Third-party notices: {2}.".TTR(), mount.Ident, Describe(mount), (_selectedNotices is null ? "none declared" : "available").TTR());
        }

        /// <summary>Show the third-party notices of the selected mount in a dialog. Returns the text, or an empty string if it declares none.</summary>
        public string ShowThirdPartyNotices()
        {
            if (_selectedNotices is null)
                return "";
            _noticesText.Text = _selectedNotices;
            _noticesDialog.Title = string.Format("Third-Party Notices: {0}".TTR(), SelectedMountObject()?.Title ?? _selectedIdent ?? "");
            if (IsInsideTree())
                _noticesDialog.PopupCentered();
            return _selectedNotices;
        }

        private BaseGameMount? SelectedMountObject() => _selectedIdent is null ? null : Mounts.Get(_selectedIdent);

        private void OnMountSelected()
        {
            _selectedIdent = _mountsTree.GetSelected()?.GetMetadata(ColumnName).AsString();
            UpdateMountButtons();
            RebuildResources();
        }

        private void OnMountEdited()
        {
            var item = _mountsTree.GetEdited();
            if (item is null)
                return;
            var ident = item.GetMetadata(ColumnName).AsString();
            var column = _mountsTree.GetEditedColumn();
            var value = item.IsChecked(column);
            if (column == ColumnEnabled)
                SetPlayerEnabled(ident, value);
            else if (column == ColumnProject)
                SetProjectEnabled(ident, value);
        }

        /// <summary>Select a mount in the list by ident. Returns false if there is no such mount.</summary>
        public bool SelectMount(string ident)
        {
            for (var item = _mountsTree.GetRoot()?.GetFirstChild(); item is not null; item = item.GetNext())
            {
                if (!string.Equals(item.GetMetadata(ColumnName).AsString(), ident, StringComparison.OrdinalIgnoreCase))
                    continue;
                item.Select(ColumnName);
                OnMountSelected();
                return true;
            }
            return false;
        }

        private void RefreshSelectedMount()
        {
            if (_selectedIdent is null)
                return;
            _ = EditorMounts.Refresh(_selectedIdent);
            RefreshMounts();
        }

        private void OnPathSelected(string path)
        {
            if (_selectedIdent is null)
                return;
            Mounts.SetPath(_selectedIdent, path);
            RefreshMounts();
        }

        // ----- resources -----

        private void ClearResources()
        {
            _resourcesTree.Clear();
            _items.Clear();
            _thumbGeneration++;
            _thumbBudget = ThumbnailsPerListing;
        }

        private void RebuildResources()
        {
            ClearResources();
            SetSelectedResource("");
            var mount = SelectedMountObject();
            if (mount is null)
            {
                _status.Text = "Select a mount to browse its resources.".TTR();
                return;
            }
            if (!mount.IsMounted)
            {
                _status.Text = (mount.IsInstalled ? "Enable the mount to browse its resources." : "The game is not installed. Set its install path.").TTR();
                return;
            }

            var generation = ++_generation;
            var ident = mount.Ident;
            _status.Text = "Indexing...".TTR();
            // Indexing runs on a worker the first time: wait for it without blocking the editor.
            _ = Task.Run(async () =>
            {
                var ok = await mount.PrepareAsync().ConfigureAwait(false);
                Callable.From(() =>
                {
                    if (generation != _generation || !IsInstanceValid(this))
                        return;
                    if (ok)
                        FillResources(mount);
                    else
                        _status.Text = string.Format("{0} could not be indexed: {1}".TTR(), ident, string.Join(" ", mount.Errors));
                }).CallDeferred();
            });
        }

        private ResourceType? CurrentTypeFilter()
        {
            var id = _typeFilter.GetSelectedId();
            return id == AllTypes ? null : (ResourceType)id;
        }

        private void FillResources(BaseGameMount mount)
        {
            ClearResources();
            var root = _resourcesTree.CreateItem();
            var query = new MountResourceQuery { Text = _filter.Text.Trim(), Type = CurrentTypeFilter(), IncludeDeveloperOnly = _developer.ButtonPressed };

            if (query.Text.Length == 0 && query.Type is null)
            {
                var folder = mount.RootFolder;
                if (folder is null)
                {
                    _status.Text = "";
                    return;
                }
                AddFolderContents(root, folder);
                _status.Text = string.Format("{0} resources".TTR(), mount.Find(query).Count());
                return;
            }

            // Filtering lists matching files flat, whatever folder they are in.
            var shown = 0;
            foreach (var loader in mount.Find(query))
            {
                if (++shown > MaxFilteredResults)
                    break;
                AddResourceItem(root, loader, loader.RelativePath);
            }
            _status.Text = shown > MaxFilteredResults
                ? string.Format("First {0} matches".TTR(), MaxFilteredResults)
                : string.Format("{0} matches".TTR(), shown);
        }

        private bool IsVisible(MountResourceLoader loader) => _developer.ButtonPressed || !loader.Flags.HasFlag(ResourceFlags.DeveloperOnly);

        private bool HasVisibleFiles(ResourceFolder folder) => folder.Files.Any(IsVisible) || folder.Folders.Any(HasVisibleFiles);

        private void AddFolderContents(TreeItem parent, ResourceFolder folder)
        {
            foreach (var sub in folder.Folders.Where(HasVisibleFiles).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            {
                var item = _resourcesTree.CreateItem(parent);
                item.SetText(0, sub.Name);
                item.SetIcon(0, GetThemeIcon("Folder", "EditorIcons"));
                item.SetSelectable(0, false);
                item.SetMetadata(0, "folder:" + sub.Path);
                // Folders fill when they open, so a big mount does not make a big tree.
                item.Collapsed = true;
                _resourcesTree.CreateItem(item).SetText(0, "...");
            }

            foreach (var loader in folder.Files.Where(IsVisible).OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase))
                AddResourceItem(parent, loader, System.IO.Path.GetFileName(loader.RelativePath));
        }

        private void OnResourceFolderToggled(TreeItem item)
        {
            if (item.Collapsed || item.GetMetadata(0).VariantType != Variant.Type.String)
                return;
            var tag = item.GetMetadata(0).AsString();
            if (!tag.StartsWith("folder:", StringComparison.Ordinal))
                return;
            var first = item.GetFirstChild();
            if (first is null || first.GetMetadata(0).VariantType != Variant.Type.Nil || first.GetText(0) != "...")
                return;

            first.Free();
            _thumbBudget = ThumbnailsPerListing;
            var mount = SelectedMountObject();
            var folder = mount?.RootFolder is { } rootFolder ? FindFolder(rootFolder, tag["folder:".Length..]) : null;
            if (folder is not null)
                AddFolderContents(item, folder);
        }

        private static ResourceFolder? FindFolder(ResourceFolder root, string path)
        {
            var folder = root;
            foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                folder = folder.Folders.FirstOrDefault(f => string.Equals(f.Name, part, StringComparison.OrdinalIgnoreCase));
                if (folder is null)
                    return null;
            }
            return folder;
        }

        private void AddResourceItem(TreeItem parent, MountResourceLoader loader, string text)
        {
            var item = _resourcesTree.CreateItem(parent);
            var title = (loader as ITitleProvider)?.Title;
            item.SetText(0, string.IsNullOrEmpty(title) ? text : $"{text}  ({title})");
            item.SetIcon(0, GetTypeIcon(loader.Type));
            var info = new MountResourceInfo(loader);
            item.SetTooltipText(0, $"{loader.Path}\n{loader.Type}"
                + (loader.Flags == 0 ? "" : $"\n{"Flags".TTR()}: {loader.Flags}")
                + (info.Tags.Count == 0 ? "" : $"\n{"Tags".TTR()}: {string.Join(", ", info.Tags)}"));
            item.SetMetadata(0, loader.Path);
            _items[loader.Path] = item;
            RequestThumbnail(item, loader);
        }

        // A thumbnail replaces the type icon when it is ready. Where there is none (no renderer in a headless editor, a sound, a
        // text file) the type icon stays: that is the fallback.
        private void RequestThumbnail(TreeItem item, MountResourceLoader loader)
        {
            if (_thumbBudget <= 0 || !MountUtility.CanPreview(loader))
                return;
            _thumbBudget--;
            if (MountUtility.PeekPreviewTexture(loader.Path) is { } ready)
            {
                ApplyThumbnail(item, ready);
                return;
            }
            _ = LoadThumbnailAsync(loader.Path, _thumbGeneration);
        }

        private async Task LoadThumbnailAsync(string path, int generation)
        {
            Texture2D? texture;
            try
            {
                texture = await MountUtility.GetPreviewTextureAsync(path).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                GD.PushWarning($"No thumbnail for {path}: {e.Message}");
                return;
            }
            if (texture is null)
                return;
            Callable.From(() =>
            {
                if (generation != _thumbGeneration || !IsInstanceValid(this) || !IsInstanceValid(texture))
                    return;
                if (_items.TryGetValue(path, out var item))
                    ApplyThumbnail(item, texture);
                if (string.Equals(SelectedResourcePath, path, StringComparison.OrdinalIgnoreCase))
                    _preview.Texture = texture;
            }).CallDeferred();
        }

        private void ApplyThumbnail(TreeItem item, Texture2D texture)
        {
            item.SetIcon(0, texture);
            item.SetIconMaxWidth(0, (int)(ThumbnailIconSize * EditorInterface.Singleton.GetEditorScale()));
        }

        /// <summary>What the list row of a resource shows: "thumbnail", "type" (the icon of its kind: the fallback) or "missing" if it is not listed.</summary>
        public string GetResourceIconKind(string path) =>
            !_items.TryGetValue(path, out var item) ? "missing" : MountUtility.PeekPreviewTexture(path) is { } texture && item.GetIcon(0) == texture ? "thumbnail" : "type";

        /// <summary>The preview the dock shows beside the buttons for the selected resource, or null.</summary>
        public Texture2D? GetSelectedPreview() => _preview.Texture;

        private Texture2D? GetTypeIcon(ResourceType type)
        {
            var name = type switch
            {
                ResourceType.Model => "MeshInstance3D",
                ResourceType.Scene or ResourceType.PrefabFile => "PackedScene",
                ResourceType.Texture => "ImageTexture",
                ResourceType.Sound => "AudioStreamPlayer",
                ResourceType.Material => "StandardMaterial3D",
                ResourceType.Text => "TextFile",
                _ => "File",
            };
            return HasThemeIcon(name, "EditorIcons") ? GetThemeIcon(name, "EditorIcons") : GetThemeIcon("File", "EditorIcons");
        }

        private void OnResourceSelected() => OnResourceSelectionChanged();

        private void OnResourceSelectionChanged()
        {
            var paths = GetSelectedResourcePaths();
            SetSelectedResource(paths.Length > 0 ? paths[0] : "");
        }

        private void SetSelectedResource(string path)
        {
            SelectedResourcePath = path;
            _preview.Texture = null;
            if (path.Length > 0 && MountUtility.FindLoader(path) is { } selected && MountUtility.CanPreview(selected))
            {
                if (MountUtility.PeekPreviewTexture(path) is { } ready)
                    _preview.Texture = ready;
                else
                    _ = LoadThumbnailAsync(path, _thumbGeneration);
            }
            var any = path.Length > 0;
            _instantiateButton.Disabled = !any || !CanInstantiate(path);
            _openButton.Disabled = _instantiateButton.Disabled;
            _inspectButton.Disabled = !any;
            _copyButton.Disabled = !any;
        }

        private string[] GetSelectedResourcePaths()
        {
            var result = new List<string>();
            for (var item = _resourcesTree.GetNextSelected(null); item is not null; item = _resourcesTree.GetNextSelected(item))
            {
                var meta = item.GetMetadata(0);
                if (meta.VariantType == Variant.Type.String && MountPaths.IsMountPath(meta.AsString()))
                    result.Add(meta.AsString());
            }
            return result.ToArray();
        }

        private static bool CanInstantiate(string path) => Mounts.GetResourceType(path) == "PackedScene";

        /// <summary>Select a resource by its <c>mount://</c> path in the resource list (as if the user clicked it). False if it is not listed.</summary>
        public bool SelectResource(string path)
        {
            if (!MountPaths.TryParse(path, out var ident, out _))
                return false;
            if (!string.Equals(_selectedIdent, ident, StringComparison.OrdinalIgnoreCase) && !SelectMount(ident))
                return false;
            var mount = SelectedMountObject();
            if (mount is null || !mount.IsMounted || mount.GetByPath(path) is not { } loader)
                return false;

            // Show it flat, so no folder has to be opened.
            _filter.Text = loader.RelativePath;
            _typeFilter.Select(0);
            FillResources(mount);
            for (var item = _resourcesTree.GetRoot()?.GetFirstChild(); item is not null; item = item.GetNext())
            {
                if (!string.Equals(item.GetMetadata(0).AsString(), loader.Path, StringComparison.OrdinalIgnoreCase))
                    continue;
                item.Select(0);
                OnResourceSelectionChanged();
                return true;
            }
            return false;
        }

        /// <summary>Set whether the project asks for a mount (the <c>mounts/enabled</c> project setting), as the Project checkbox does.</summary>
        public void SetProjectEnabled(string ident, bool enabled)
        {
            EditorMounts.SetMounted(ident, enabled);
            RefreshMounts();
        }

        /// <summary>Set the player's choice for a mount (<c>user://mounts.json</c>), as the Enabled checkbox does.</summary>
        public void SetPlayerEnabled(string ident, bool enabled)
        {
            Mounts.SetEnabled(ident, enabled);
            RefreshMounts();
        }

        /// <summary>The ident of the selected mount, or an empty string.</summary>
        public string GetSelectedMount() => SelectedMount;

        /// <summary>The <c>mount://</c> path of the selected resource, or an empty string.</summary>
        public string GetSelectedResourcePath() => SelectedResourcePath;

        /// <summary>The status line under the resource list.</summary>
        public string GetStatus() => _status.Text;

        /// <summary>The number of rows in the mounts list.</summary>
        public int GetMountCount() => _mountsTree.GetRoot()?.GetChildCount() ?? 0;

        /// <summary>The number of rows directly in the resource list (top level folders and files, or the matches of a filter).</summary>
        public int GetResourceCount() => _resourcesTree.GetRoot()?.GetChildCount() ?? 0;

        /// <summary>Show developer-only resources too (the Developer check box).</summary>
        public void SetShowDeveloper(bool show)
        {
            _developer.ButtonPressed = show;
            RebuildResources();
        }

        /// <summary>The tooltip of a resource row: path, type, flags and tags. Empty if the resource is not listed.</summary>
        public string GetResourceTooltip(string path) => _items.TryGetValue(path, out var item) ? item.GetTooltipText(0) : "";

        /// <summary>Set the text filter of the resource list.</summary>
        public void SetFilter(string text)
        {
            _filter.Text = text;
            RebuildResources();
        }

        // ----- actions -----

        private void InstantiateOrInspectSelected()
        {
            if (CanInstantiate(SelectedResourcePath))
                InstantiateSelected();
            else
                InspectSelected();
        }

        /// <summary>
        /// Add the selected resources that are scenes or models to the edited scene, under the selected node (or the scene root),
        /// as instances of their <c>mount://</c> paths. Returns how many were added.
        /// </summary>
        public int InstantiateSelected()
        {
            var paths = GetSelectedResourcePaths().Where(CanInstantiate).ToArray();
            if (paths.Length == 0 && CanInstantiate(SelectedResourcePath))
                paths = [SelectedResourcePath];
            return InstantiatePaths(paths);
        }

        /// <summary>Add the <c>mount://</c> scenes or models to the edited scene. Returns how many were added.</summary>
        public int InstantiatePaths(string[] paths)
        {
            var scene = EditorInterface.Singleton.GetEditedSceneRoot();
            if (scene is null)
            {
                GD.PushWarning("Open or create a scene to add mount resources to it.".TTR());
                return 0;
            }

            var parent = EditorInterface.Singleton.GetSelection().GetSelectedNodes().FirstOrDefault() ?? scene;
            if (parent != scene && !scene.IsAncestorOf(parent))
                parent = scene;

            var added = 0;
            var undo = _plugin.GetUndoRedo();
            undo.CreateAction("Instantiate Mount Resources".TTR());
            foreach (var path in paths)
            {
                if (ResourceLoader.Load(path, "PackedScene") is not PackedScene packed || packed.Instantiate() is not { } instance)
                {
                    GD.PushError($"Could not load {path}");
                    continue;
                }

                instance.Name = UniqueName(parent, string.IsNullOrEmpty(instance.Name) ? System.IO.Path.GetFileNameWithoutExtension(path) : instance.Name);
                undo.AddDoMethod(parent, Node.MethodName.AddChild, instance, true);
                undo.AddDoMethod(instance, Node.MethodName.SetOwner, scene);
                undo.AddDoReference(instance);
                undo.AddUndoMethod(parent, Node.MethodName.RemoveChild, instance);
                added++;
            }
            undo.CommitAction();
            return added;
        }

        private static string UniqueName(Node parent, string wanted)
        {
            var name = wanted;
            for (var i = 2; parent.HasNode(name); i++)
                name = wanted + i;
            return name;
        }

        private void OpenSelectedAsScene()
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(SelectedResourcePath);
            _openDialog.CurrentPath = $"res://{name}.tscn";
            _openDialog.PopupCenteredRatio(0.5f);
        }

        /// <summary>
        /// Save a copy of a mounted scene or model as <paramref name="savePath"/> (a <c>.tscn</c> in the project) and open it in the editor,
        /// so it can be studied and changed: a mount's scene has no file to open. Resources the scene uses that are loaded from a mount
        /// (textures, materials) stay references to their <c>mount://</c> paths. Returns false, with an error, if it could not be done.
        /// </summary>
        public bool OpenAsLocalScene(string mountPath, string savePath)
        {
            if (!CanInstantiate(mountPath))
            {
                GD.PushWarning($"{mountPath} is not a scene or a model.");
                return false;
            }
            if (ResourceLoader.Load(mountPath, "PackedScene") is not PackedScene source || source.Instantiate() is not { } root)
            {
                GD.PushError($"Could not load the scene {mountPath}");
                return false;
            }

            // The copy is a scene of its own: its nodes belong to its root, and it is not an instance of the mount's scene.
            root.SceneFilePath = "";
            SetOwnerRecursive(root, root);
            var copy = new PackedScene();
            var error = copy.Pack(root);
            root.Free();
            if (error == Error.Ok)
                error = ResourceSaver.Save(copy, savePath);
            if (error != Error.Ok)
            {
                GD.PushError($"Could not save {savePath}: {error}");
                return false;
            }

            EditorInterface.Singleton.GetResourceFilesystem().UpdateFile(savePath);
            EditorInterface.Singleton.OpenSceneFromPath(savePath);
            return true;
        }

        private static void SetOwnerRecursive(Node node, Node root)
        {
            foreach (var child in node.GetChildren())
            {
                child.Owner ??= root;
                if (string.IsNullOrEmpty(child.SceneFilePath))
                    SetOwnerRecursive(child, root);
            }
        }

        /// <summary>Load the selected resource and show it in the inspector.</summary>
        public void InspectSelected()
        {
            if (SelectedResourcePath.Length == 0)
                return;
            if (ResourceLoader.Load(SelectedResourcePath) is { } resource)
                EditorInterface.Singleton.EditResource(resource);
            else
                GD.PushError($"Could not load {SelectedResourcePath}");
        }

        private void CopySelectedPath()
        {
            if (SelectedResourcePath.Length > 0)
                DisplayServer.ClipboardSet(SelectedResourcePath);
        }

        /// <summary>
        /// The drag data of the selected resources: the same as the FileSystem dock gives, so the scene tree, the viewports and the
        /// inspector accept the <c>mount://</c> paths where they accept files.
        /// </summary>
        private Variant GetResourceDragData()
        {
            var paths = GetSelectedResourcePaths();
            if (paths.Length == 0)
                return default;

            // Godot only takes a preview while a drag is running; the tests ask for the data without one.
            if (_resourcesTree.GetViewport()?.GuiIsDragging() == true)
                _resourcesTree.SetDragPreview(BuildDragPreview(paths));
            return new Godot.Collections.Dictionary
            {
                ["type"] = "files",
                ["files"] = paths,
                ["from"] = _resourcesTree,
            };
        }

        /// <summary>The control that follows the mouse in a drag: the first resource's thumbnail if it is ready, and its name.</summary>
        private static Control BuildDragPreview(string[] paths)
        {
            var label = new Label { Text = paths.Length == 1 ? System.IO.Path.GetFileName(paths[0]) : $"{paths.Length} resources" };
            var row = new HBoxContainer();
            if (MountUtility.PeekPreviewTexture(paths[0]) is { } thumbnail)
            {
                row.AddChild(new TextureRect
                {
                    Texture = thumbnail,
                    CustomMinimumSize = new Vector2(48, 48),
                    ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                    StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                });
            }
            row.AddChild(label);
            return row;
        }

        /// <summary>The drag preview a drag of the selected resources would show, for tests. The caller frees it.</summary>
        public Control? GetDragPreviewForTest()
        {
            var paths = GetSelectedResourcePaths();
            return paths.Length == 0 ? null : BuildDragPreview(paths);
        }

        /// <summary>
        /// What the preview generator the editor registered gives for a resource, as <c>EditorResourcePreview</c> would ask it (on its own
        /// thread, never the main one). For tests: a headless editor does not run the previewer, so the generator is called directly.
        /// Null if it does not handle the resource.
        /// </summary>
        public Texture2D? GeneratePreviewForTest(Resource resource)
        {
            var generator = EditorMounts.PreviewGenerator;
            if (generator is null || !generator._Handles(resource.GetClass()))
                return null;
            return generator._Generate(resource, new Vector2I(64, 64), new Godot.Collections.Dictionary());
        }

        /// <summary>The details line under the mount list: ident, state and whether notices are declared.</summary>
        public string GetDetails() => _details.Text;

        /// <summary>The selected mount's third-party notices, or an empty string if it declares none.</summary>
        public string GetThirdPartyNotices() => _selectedNotices ?? "";

        /// <summary>Whether the Third-Party Notices button is enabled.</summary>
        public bool CanShowNotices() => !_noticesButton.Disabled;

        /// <summary>The text the notices dialog shows.</summary>
        public string GetNoticesDialogText() => _noticesText.Text;

        /// <summary>The drag data a drag of the selected resources carries, for tests.</summary>
        public Godot.Collections.Dictionary GetDragDataForTest() => GetResourceDragData().AsGodotDictionary();
    }
}
