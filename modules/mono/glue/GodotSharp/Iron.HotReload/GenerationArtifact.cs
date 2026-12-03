using System.Security.Cryptography;
using System.Text.Json;

namespace Iron.HotReload;

public sealed record GenerationManifest(int Version, string Id, string EntryAssembly, Dictionary<string, string> Files);

public static class GenerationArtifact
{
    public const string ManifestName = "generation.json";

    /// <param name="move">Moves the files out of <paramref name="buildDirectory"/> instead of copying them. Only for private build output that is deleted afterwards.</param>
    public static string Publish(string buildDirectory, string generationDirectory, string entryAssembly, bool move = false)
    {
        ValidateRelativePath(entryAssembly);
        // Every file under the build directory is published, so a generation directory inside it would carry
        // the earlier generations (and their reserved manifests) into the next one.
        if (IsSameOrInside(buildDirectory, generationDirectory))
            throw new ArgumentException($"The generation directory '{generationDirectory}' must not be inside the build directory '{buildDirectory}'.", nameof(generationDirectory));
        var id = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(generationDirectory);
        var staging = Path.Combine(generationDirectory, "." + id + ".pending");
        var destination = Path.Combine(generationDirectory, id);
        Directory.CreateDirectory(staging);
        try
        {
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var source in EnumerateInputs(buildDirectory))
            {
                if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Generation inputs cannot contain symbolic links.");
                var relative = Path.GetRelativePath(buildDirectory, source).Replace(Path.DirectorySeparatorChar, '/');
                ValidateRelativePath(relative);
                if (relative == ManifestName)
                    throw new InvalidDataException("Build output contains a reserved generation manifest.");
                var target = Path.Combine(staging, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (move) File.Move(source, target);
                else File.Copy(source, target);
                files.Add(relative, Hash(File.ReadAllBytes(target)));
            }
            if (!files.ContainsKey(entryAssembly))
                throw new InvalidDataException("Build did not produce the project assembly.");
            var manifest = new GenerationManifest(1, id, entryAssembly, files);
            File.WriteAllText(Path.Combine(staging, ManifestName), JsonSerializer.Serialize(manifest));
            Directory.Move(staging, destination); // Publication is the directory rename, never a DLL timestamp.
            return destination;
        }
        catch
        {
            Directory.Delete(staging, recursive: true);
            throw;
        }
    }

    /// <summary>
    /// Publishes a generation from assemblies the in-process compiler produced in memory. Every file of
    /// <paramref name="baseGeneration"/> that is not replaced is carried over with its recorded hash.
    /// </summary>
    public static string PublishFiles(string generationDirectory, string entryAssembly, IReadOnlyDictionary<string, byte[]> files, string? baseGeneration = null)
    {
        ValidateRelativePath(entryAssembly);
        if (!files.ContainsKey(entryAssembly)) throw new ArgumentException("The entry assembly must be one of the files.", nameof(files));
        var id = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(generationDirectory);
        var staging = Path.Combine(generationDirectory, "." + id + ".pending");
        var destination = Path.Combine(generationDirectory, id);
        Directory.CreateDirectory(staging);
        try
        {
            var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (relative, bytes) in files)
            {
                ValidateRelativePath(relative);
                if (relative == ManifestName) throw new InvalidDataException("Build output contains a reserved generation manifest.");
                var target = Path.Combine(staging, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, bytes);
                hashes.Add(relative, Hash(bytes));
            }
            if (baseGeneration != null)
            {
                var baseManifest = JsonSerializer.Deserialize<GenerationManifest>(File.ReadAllText(Path.Combine(baseGeneration, ManifestName)))
                    ?? throw new InvalidDataException("Missing generation manifest.");
                foreach (var (relative, hash) in baseManifest.Files)
                {
                    if (hashes.ContainsKey(relative)) continue;
                    ValidateRelativePath(relative);
                    var target = Path.Combine(staging, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(Path.Combine(baseGeneration, relative), target);
                    hashes.Add(relative, hash); // Generation.Load verifies it.
                }
            }
            File.WriteAllText(Path.Combine(staging, ManifestName), JsonSerializer.Serialize(new GenerationManifest(1, id, entryAssembly, hashes)));
            Directory.Move(staging, destination);
            return destination;
        }
        catch
        {
            Directory.Delete(staging, recursive: true);
            throw;
        }
    }

    public static (GenerationManifest Manifest, IReadOnlyDictionary<string, byte[]> Files) Read(string directory)
    {
        var manifest = JsonSerializer.Deserialize<GenerationManifest>(File.ReadAllText(Path.Combine(directory, ManifestName)))
            ?? throw new InvalidDataException("Missing generation manifest.");
        if (manifest.Version != 1 || !Guid.TryParseExact(manifest.Id, "N", out _) || manifest.Files == null)
            throw new InvalidDataException("Invalid generation manifest.");
        ValidateRelativePath(manifest.EntryAssembly);
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (relative, hash) in manifest.Files)
        {
            ValidateRelativePath(relative);
            var bytes = File.ReadAllBytes(Path.Combine(directory, relative));
            if (!string.Equals(Hash(bytes), hash, StringComparison.Ordinal))
                throw new InvalidDataException($"Incomplete or modified generation: {relative}");
            result.Add(relative, bytes);
        }
        if (!result.ContainsKey(manifest.EntryAssembly))
            throw new InvalidDataException("Generation entry assembly is missing.");
        return (manifest, result);
    }

    private static IEnumerable<string> EnumerateInputs(string directory)
    {
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Generation inputs cannot contain symbolic links.");
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Generation inputs cannot contain symbolic links.");
            if ((attributes & FileAttributes.Directory) != 0)
            {
                foreach (var child in EnumerateInputs(entry)) yield return child;
            }
            else yield return entry;
        }
    }

    private static bool IsSameOrInside(string directory, string candidate)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return path.Equals(root, comparison) ||
            path.StartsWith(root + Path.DirectorySeparatorChar, comparison);
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static void ValidateRelativePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || path.Contains('\\') ||
            path.Split('/').Any(part => part is "" or "." or ".."))
            throw new InvalidDataException("Invalid generation file path.");
    }
}
