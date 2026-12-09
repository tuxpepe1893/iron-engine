// Written for Iron Engine. A short content hash for the thumbnail cache: when neither the mount nor the loader names a
// version of the data, the version of a thumbnail is the hash of what the loader returned.

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Iron.Mounting;

/// <summary>Hashes the data a loader returns, for cache keys.</summary>
internal static class MountDigest
{
    /// <summary>
    /// A hex digest of bytes, text or raw model geometry. Null for anything else (a built node tree, an engine object),
    /// which has no data to hash.
    /// </summary>
    public static string? Of(object? result)
    {
        switch (result)
        {
            case byte[] bytes:
                return Hex(SHA256.HashData(bytes));
            case string text:
                return Hex(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
            case MountModelData model:
                return Of(model);
            case MountMaterialData material:
                return Hex(SHA256.HashData(Encoding.UTF8.GetBytes(Describe(material))));
            default:
                return null;
        }
    }

    private static string Describe(MountMaterialData m) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{m.Name}|{string.Join(',', m.AlbedoColor)}|{m.AlbedoTexture}|{m.Metallic}|{m.Roughness}");

    private static string Of(MountModelData model)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(model.Name));
        foreach (var surface in model.Surfaces)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(surface.Name));
            hash.AppendData(MemoryMarshal.AsBytes<float>(surface.Positions));
            if (surface.Normals is { } normals) hash.AppendData(MemoryMarshal.AsBytes<float>(normals));
            if (surface.Uvs is { } uvs) hash.AppendData(MemoryMarshal.AsBytes<float>(uvs));
            if (surface.Colors is { } colors) hash.AppendData(MemoryMarshal.AsBytes<float>(colors));
            hash.AppendData(MemoryMarshal.AsBytes<int>(surface.Indices));
            if (surface.Material is { } material) hash.AppendData(Encoding.UTF8.GetBytes(Describe(material)));
        }
        return Hex(hash.GetHashAndReset());
    }

    /// <summary>The first 16 bytes of a hash, as lowercase hex.</summary>
    public static string Hex(byte[] hash) => Convert.ToHexString(hash.AsSpan(0, Math.Min(16, hash.Length))).ToLowerInvariant();

    /// <summary>A digest of strings, for a cache file name.</summary>
    public static string Key(params string[] parts) => Hex(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', parts))));
}
