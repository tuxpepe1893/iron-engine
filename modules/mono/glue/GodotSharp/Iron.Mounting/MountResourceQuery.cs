// Written for Iron Engine. s&box's game/addons/sandbox (MountSpawner, MountedPrefabs, MountMetadata) hides developer-only
// resources and filters by ResourceLoader.Tags; this is that filter, shared by the runtime API (Mounts.Find) and the Mounts dock.

namespace Iron.Mounting;

/// <summary>
/// Which resources of a mount to list. Developer-only resources (<see cref="ResourceFlags.DeveloperOnly"/>) are left out unless asked for,
/// as s&amp;box leaves them out of its in-game browsers.
/// </summary>
public sealed class MountResourceQuery
{
    /// <summary>
    /// Words that must all match, separated by spaces, case ignored: a word matches the path, the title or a tag. <c>tag:name</c> matches
    /// only resources with that tag; <c>flag:name</c> only those with that single <see cref="ResourceFlags"/> name (<c>flag:effect</c>); other values match nothing.
    /// </summary>
    public string Text { get; set; } = "";

    /// <summary>Only resources of this type, or null for any.</summary>
    public ResourceType? Type { get; set; }

    /// <summary>List developer-only resources too.</summary>
    public bool IncludeDeveloperOnly { get; set; }

    /// <summary>Whether a resource is listed.</summary>
    public bool Matches(MountResourceLoader loader)
    {
        if (Type is { } type && loader.Type != type)
            return false;
        if (!IncludeDeveloperOnly && loader.Flags.HasFlag(ResourceFlags.DeveloperOnly))
            return false;

        foreach (var word in Text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (word.StartsWith("tag:", StringComparison.OrdinalIgnoreCase))
            {
                if (!loader.AssignedTags.Contains(word[4..], StringComparer.OrdinalIgnoreCase))
                    return false;
            }
            else if (word.StartsWith("flag:", StringComparison.OrdinalIgnoreCase))
            {
                if (!Enum.TryParse<ResourceFlags>(word[5..], ignoreCase: true, out var flag) || !Enum.IsDefined(flag) || flag == 0 || !loader.Flags.HasFlag(flag))
                    return false;
            }
            else if (!loader.RelativePath.Contains(word, StringComparison.OrdinalIgnoreCase)
                && !((loader as ITitleProvider)?.Title?.Contains(word, StringComparison.OrdinalIgnoreCase) ?? false)
                && !loader.AssignedTags.Any(tag => tag.Contains(word, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }
        return true;
    }
}
