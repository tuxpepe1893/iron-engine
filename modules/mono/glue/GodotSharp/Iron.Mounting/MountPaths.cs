// Written for Iron Engine. The mount:// path layout comes from s&box's engine/Sandbox.Mounting/MountedAsset/ResourceLoader.cs
// @ d8a8c6c (sbox-public-mounting in misc/iron/dependencies.json), which builds "mount://{ident}/{relative path}".

namespace Iron.Mounting;

/// <summary>Helpers for <c>mount://&lt;ident&gt;/&lt;path&gt;</c> paths.</summary>
public static class MountPaths
{
    /// <summary>The scheme prefix, <c>mount://</c>.</summary>
    public const string Prefix = "mount://";

    /// <summary>Whether <paramref name="path"/> starts with <c>mount://</c> (case-insensitive).</summary>
    public static bool IsMountPath(string? path) => path is not null && path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Build the path of <paramref name="relativePath"/> in the mount <paramref name="ident"/>.</summary>
    public static string Make(string ident, string relativePath) => $"{Prefix}{ident}/{Normalize(relativePath)}";

    /// <summary>
    /// Split a mount path into the mount's ident and the path inside it. Returns false for anything that is not a
    /// <c>mount://ident/path</c>, including an empty ident or an empty path.
    /// </summary>
    public static bool TryParse(string? path, out string ident, out string relativePath)
    {
        ident = relativePath = "";
        if (!IsMountPath(path))
            return false;

        var rest = path.AsSpan(Prefix.Length);
        var slash = rest.IndexOf('/');
        if (slash <= 0)
            return false;

        var relative = Normalize(rest[(slash + 1)..].ToString());
        if (relative.Length == 0)
            return false;

        ident = rest[..slash].ToString();
        relativePath = relative;
        return true;
    }

    /// <summary>Use <c>/</c> separators and drop leading and trailing separators.</summary>
    public static string Normalize(string path) => path.Replace('\\', '/').Trim('/');
}
