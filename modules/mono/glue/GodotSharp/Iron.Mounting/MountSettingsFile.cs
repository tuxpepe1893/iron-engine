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
            var document = JsonSerializer.Deserialize(stream, MountJsonContext.Default.MountSettingsDocument);
            if (document?.Mounts is null)
                return result;

            foreach (var (ident, settings) in document.Mounts)
            {
                if (!string.IsNullOrWhiteSpace(ident) && settings is not null)
                    result[ident] = settings;
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            new MountLogger("MountingSystem").Warning(e, $"Couldn't read '{path}', ignoring it.");
            result.Clear();
        }

        return result;
    }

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

        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Create(temporary))
                JsonSerializer.Serialize(stream, document, MountJsonContext.Default.MountSettingsDocument);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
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
