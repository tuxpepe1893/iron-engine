// Written for Iron Engine. s&box shows a mount resource's thumbnail wherever the asset browser draws an asset; the editor here
// draws previews of resources through EditorResourcePreview, so this generator answers it for mount:// resources (the
// inspector's resource pickers, the dock's drag preview, anything that asks for the preview of a mount:// path or resource).

#nullable enable

using System;
using System.Threading.Tasks;
using Godot;
using Iron.Mounting;

namespace GodotTools.Mounting
{
    /// <summary>Gives <c>EditorResourcePreview</c> the thumbnails of <c>mount://</c> resources (<see cref="MountUtility.GetPreviewTexture(string)"/>).</summary>
    internal partial class MountPreviewGenerator : EditorResourcePreviewGenerator
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

        public override bool _Handles(string type) => type is "Texture2D" or "ImageTexture" or "PackedScene";

        public override Texture2D _Generate(Resource resource, Vector2I size, Godot.Collections.Dictionary metadata) => Generate(resource?.ResourcePath)!;

        // Not for paths: the editor keeps the previews of paths on disk and checks them against the file's date and hash, which a
        // mount:// path does not have, so a preview of a mount resource would never be replaced when the game changed. The previews
        // of loaded resources (what the inspector asks for) are not kept by the editor; MountUtility keeps ours, by content.
        public override Texture2D _GenerateFromPath(string path, Vector2I size, Godot.Collections.Dictionary metadata) => null!;

        public override bool _CanGenerateSmallPreview() => false;

        // Runs on the previewer's thread: ask for the thumbnail and wait; the main thread does the engine work.
        private static Texture2D? Generate(string? path)
        {
            if (!MountPaths.IsMountPath(path))
                return null;
            try
            {
                var task = MountUtility.GetPreviewTextureAsync(path!);
                return task.Wait(Timeout) ? task.Result : null;
            }
            catch (Exception e)
            {
                GD.PushWarning($"No preview for {path}: {e.Message}");
                return null;
            }
        }
    }
}
