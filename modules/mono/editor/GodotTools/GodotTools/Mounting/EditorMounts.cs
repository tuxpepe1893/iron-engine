// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Tools/Utility/Utility.Mounting.cs @ d8a8c6c (sbox-public-mounting in misc/iron/dependencies.json)
// Adapted to Iron Engine: s&box keeps the mounts a project requires in its project config (Project.Config.Mounts); Iron keeps
// them in the project setting mounts/enabled (a PackedStringArray of idents) and saves them with ProjectSettings.Save().
// AddAssetsFromMount (s&box adds the mount's files to its asset system) is the MountsDock listing the mount.

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Iron.Mounting;

namespace GodotTools.Mounting
{
    /// <summary>Editor level operations on mounts: the project's mounts, session mounts, refreshing.</summary>
    internal static class EditorMounts
    {
        private static MountPreviewGenerator? _previewGenerator;

        /// <summary>The generator the editor's <c>EditorResourcePreview</c> asks for <c>mount://</c> previews, or null before <see cref="ConfigureThumbnails"/>.</summary>
        public static EditorResourcePreviewGenerator? PreviewGenerator => _previewGenerator;

        /// <summary>
        /// Keep generated mount thumbnails in the editor's cache folder (<c>{cache}/mounts/thumbs</c>) and let
        /// <c>EditorResourcePreview</c> draw <c>mount://</c> resources.
        /// </summary>
        public static void ConfigureThumbnails()
        {
            var cache = EditorInterface.Singleton.GetEditorPaths().GetCacheDir();
            if (!string.IsNullOrEmpty(cache))
                MountUtility.ThumbnailCacheDirectory = System.IO.Path.Combine(cache, "mounts", "thumbs");

            if (_previewGenerator is null)
            {
                _previewGenerator = new MountPreviewGenerator();
                EditorInterface.Singleton.GetResourcePreviewer().AddPreviewGenerator(_previewGenerator);
            }
        }

        /// <summary>Undo <see cref="ConfigureThumbnails"/> when the editor plugin goes away.</summary>
        public static void ReleaseThumbnails()
        {
            if (_previewGenerator is not null)
            {
                if (GodotObject.IsInstanceValid(EditorInterface.Singleton))
                    EditorInterface.Singleton.GetResourcePreviewer().RemovePreviewGenerator(_previewGenerator);
                _previewGenerator = null;
            }
        }

        private static Callable _quickOpenSource;

        /// <summary>
        /// Let Quick Open and the Quick Load of resource properties list the resources of the mounted mounts, so a mounted texture,
        /// material or model is assigned without typing its path. Only mounts that are already indexed (<see cref="MountState.Ready"/>) are listed: indexing one is not
        /// done while a dialog opens, so a mount enabled but not used yet shows up once something has used it.
        /// </summary>
        public static void ConfigureQuickOpen()
        {
            if (_quickOpenSource.Delegate is not null)
                return;
            _quickOpenSource = Callable.From<string[], Godot.Collections.Dictionary>(GetQuickOpenFiles);
            EditorInterface.Singleton.AddQuickOpenSource(_quickOpenSource);
        }

        /// <summary>Undo <see cref="ConfigureQuickOpen"/> when the editor plugin goes away.</summary>
        public static void ReleaseQuickOpen()
        {
            if (_quickOpenSource.Delegate is null)
                return;
            if (GodotObject.IsInstanceValid(EditorInterface.Singleton))
                EditorInterface.Singleton.RemoveQuickOpenSource(_quickOpenSource);
            _quickOpenSource = default;
        }

        /// <summary>The <c>mount://</c> resources of the mounted mounts that are one of the Godot classes <paramref name="baseTypes"/> (or derive from one), by path.</summary>
        public static Godot.Collections.Dictionary GetQuickOpenFiles(string[] baseTypes)
        {
            var files = new Godot.Collections.Dictionary();
            foreach (var mount in Mounts.All.Where(m => m.State == MountState.Ready))
            {
                foreach (var loader in mount.Resources)
                {
                    var type = Mounts.GetResourceType(loader.Path);
                    if (type.Length > 0 && baseTypes.Any(b => ClassDB.IsParentClass(type, b)))
                        files[loader.Path] = type;
                }
            }
            return files;
        }

        /// <summary>The mount with this ident, or null.</summary>
        public static BaseGameMount? Get(string name) => Mounts.Get(name);

        /// <summary>The idents of the mounts the project asks for (<c>mounts/enabled</c>).</summary>
        public static string[] GetProjectMounts()
        {
            if (!ProjectSettings.HasSetting(Mounts.EnabledSetting))
                return [];
            return ProjectSettings.GetSetting(Mounts.EnabledSetting).AsStringArray()
                .Where(ident => !string.IsNullOrWhiteSpace(ident)).Select(ident => ident.Trim()).ToArray();
        }

        /// <summary>Whether the project asks for this mount.</summary>
        public static bool IsProjectMount(string name) =>
            GetProjectMounts().Contains(name, StringComparer.OrdinalIgnoreCase);

        /// <summary>Release a game mounted temporarily for an editor operation, preserving the project's and the player's mount settings.</summary>
        public static void UnmountForSession(string name) => Mounts.SetMounted(name, false);

        /// <summary>
        /// Look at the project's mounts and complain if one is missing or not installed. The mounts that are enabled by the
        /// project setting are mounted by <see cref="Mounts"/> itself; this only reports.
        /// </summary>
        public static void CheckProjectMounts()
        {
            foreach (var ident in GetProjectMounts())
            {
                var mount = Get(ident);
                if (mount is null)
                {
                    GD.PushWarning($"Mount {ident} is missing");
                    continue;
                }

                if (!mount.IsInstalled)
                    GD.PushWarning($"Mount {ident} is not available (not installed? set its path in the Mounts dock)");
            }
        }

        /// <summary>
        /// Set a mount state for the project: it is added to or removed from <c>mounts/enabled</c>, which is saved with the
        /// project (and so is required by the game that is exported), and the mount is mounted or unmounted now. The player's
        /// own choice in <c>user://mounts.json</c> still wins when it exists.
        /// </summary>
        public static void SetMounted(string name, bool state)
        {
            if (state)
            {
                // Like s&box: a mount that is not installed, or that fails to index, is not added to the project.
                Mounts.SetMounted(name, true);
                if (Mounts.Get(name) is not { IsMounted: true })
                    return;
            }

            var current = GetProjectMounts().ToList();
            var present = current.FindIndex(ident => string.Equals(ident, name, StringComparison.OrdinalIgnoreCase));
            if (state && present < 0)
                current.Add(name);
            else if (!state && present >= 0)
                current.RemoveAt(present);
            else
                present = -2; // unchanged

            if (present != -2)
            {
                ProjectSettings.SetSetting(Mounts.EnabledSetting, current.ToArray());
                var error = ProjectSettings.Save();
                if (error != Error.Ok)
                    GD.PushError($"Could not save the project's mounts: {error}");
                Mounts.Reload();
            }

            if (!state)
                Mounts.SetMounted(name, false);
        }

        /// <summary>
        /// Flush this source to force a refresh. Unmount and re-mount, updating and getting a list of all the new files.
        /// This is used during development to force an update of the files, so you don't have to restart the editor.
        /// </summary>
        public static Task Refresh(string name)
        {
            Mounts.Refresh(name);
            return Task.CompletedTask;
        }

        /// <summary>The resources of a mount of one kind, or all of them: for a list the user browses.</summary>
        public static IEnumerable<MountResourceLoader> GetResources(BaseGameMount mount, ResourceType? type = null) =>
            type is { } t ? mount.GetAll(t) : mount.Resources;
    }
}
