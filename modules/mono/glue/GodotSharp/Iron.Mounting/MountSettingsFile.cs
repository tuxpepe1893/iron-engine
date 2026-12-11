// Adapted from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Mounting/MountHost/MountSettings.cs ("A mount's entry in config/mounts.json") @ d8a8c6c
//   (sbox-public-mounting in misc/iron/dependencies.json). The s&box file reader is not part of Sandbox.Mounting, so
//   the format below is Iron's: one entry per ident, written with System.Text.Json source generation.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Iron.Mounting;

/// <summary>
/// Reads and writes mounts.json:
/// <code>
/// { "mounts": { "rust": { "enabled": true, "path": "/games/rust" }, "other": { "enabled": false } } }
/// </code>
/// </summary>
public static class MountSettingsFile
{
    /// <summary>
    /// Read the settings file. A missing file is no settings. A file that cannot be read or parsed is logged and
    /// treated as no settings; it is left alone until something is saved over it.
    /// </summary>
    public static Dictionary<string, MountSettings> Load(string path)
    {
        var result = new Dictionary<string, MountSettings>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path))
            return result;

        try
        {
            using var stream = File.OpenRead(path);
            using var json = JsonDocument.Parse(stream);
            Read(json.RootElement, result);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            new MountLogger("MountingSystem").Warning(e, $"Couldn't read '{path}', ignoring it.");
            result.Clear();
        }

        return result;
    }

    // Iron's own shape, { "mounts": { ident: { enabled, path } } }, and the two shapes s&box's config/mounts.json has had, so a
    // file can be copied over: a list of idents (old, all enabled), and { ident: { "Enabled": ..., "Path": ... } }.
    // Directory.Config.cs @ d8a8c6c.
    private static void Read(JsonElement root, Dictionary<string, MountSettings> result)
    {
        switch (root.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in root.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                        result[item.GetString()!] = new MountSettings { Enabled = true };
                }
                break;
            case JsonValueKind.Object when root.TryGetProperty("mounts", out var mounts) && mounts.ValueKind == JsonValueKind.Object:
                ReadEntries(mounts, result, strict: true);
                break;
            case JsonValueKind.Object:
                ReadEntries(root, result, strict: false);
                break;
            default:
                new MountLogger("MountingSystem").Warning("mounts.json should be an object of mount settings by ident.");
                break;
        }
    }

    private static void ReadEntries(JsonElement entries, Dictionary<string, MountSettings> result, bool strict)
    {
        foreach (var entry in entries.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(entry.Name) || entry.Value.ValueKind == JsonValueKind.Null)
                continue;
            if (entry.Value.ValueKind != JsonValueKind.Object)
            {
                // Iron's shape is strict: a wrong type means the file is not what we wrote, and is left alone. A flat s&box file is
                // an object of anything, so entries that are not settings are skipped.
                if (strict)
                    throw new JsonException($"The entry of mount '{entry.Name}' should be an object.");
                continue;
            }

            var settings = new MountSettings();
            foreach (var property in entry.Value.EnumerateObject())
            {
                if (property.Name.Equals("enabled", StringComparison.OrdinalIgnoreCase))
                {
                    if (property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        settings.Enabled = property.Value.GetBoolean();
                    else if (property.Value.ValueKind != JsonValueKind.Null)
                        throw new JsonException($"'enabled' of mount '{entry.Name}' should be true or false.");
                }
                else if (property.Name.Equals("path", StringComparison.OrdinalIgnoreCase))
                {
                    if (property.Value.ValueKind == JsonValueKind.String)
                        settings.Path = property.Value.GetString();
                    else if (property.Value.ValueKind != JsonValueKind.Null)
                        throw new JsonException($"'path' of mount '{entry.Name}' should be a string.");
                }
            }
            result[entry.Name] = settings;
        }
    }

    private static readonly Lock SaveLock = new();

    /// <summary>
    /// Write the settings file, creating its directory. Entries that say nothing are left out. The file is replaced
    /// atomically, so a crash cannot leave half a file.
    /// </summary>
    public static void Save(string path, IEnumerable<KeyValuePair<string, MountSettings>> settings)
    {
        var document = new MountSettingsDocument();
        foreach (var (ident, entry) in settings)
        {
            if (entry.Enabled is null && string.IsNullOrWhiteSpace(entry.Path))
                continue;
            document.Mounts[ident] = entry;
        }

        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        lock (SaveLock)
        {
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            var temporary = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = File.Create(temporary))
                    JsonSerializer.Serialize(stream, document, MountJsonContext.Default.MountSettingsDocument);
                File.Move(temporary, fullPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }
    }
}

internal sealed class MountSettingsDocument
{
    [JsonPropertyName("mounts")]
    public Dictionary<string, MountSettings> Mounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(MountSettingsDocument))]
internal sealed partial class MountJsonContext : JsonSerializerContext
{
}
