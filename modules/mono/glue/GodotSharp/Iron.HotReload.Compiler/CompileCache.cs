// Portions Copyright (c) 2025 Facepunch Studios Ltd, MIT License.
// Ported from Facepunch/sbox-public engine/Sandbox.Compiling/CodeArchive/{AssemblyDiskCache.cs,CodeArchiveCacheKey.cs}
// @ d8a8c6cefb6c5a98015e435745b914e911a53f9a: a checksummed, byte-limited, least-recently-used disk cache of compiled assemblies, keyed
// by a hash of every input (sources, the metadata of every reference, options, toolchain), published by renaming a complete file.
// Iron Engine additions Copyright (c) Iron Engine contributors, MIT License.

using System.Collections.Concurrent;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;

namespace Iron.HotReload.Compiler;

/// <summary>One generated source file a compile produced, kept so a cache hit can rebuild the compilation that matches the image.</summary>
internal readonly record struct CachedSource(string Path, string Text);

/// <summary>What a structural compile produced: the image and the generator output that is part of its compilation.</summary>
internal sealed record CachedCompile(byte[] Assembly, byte[] Pdb, IReadOnlyList<CachedSource> Generated);

/// <summary>
/// Compiled outputs on disk. An entry is found only by the SHA-256 of all compile inputs, and carries a checksum of its own content, so a changed
/// input, a truncated file or a swapped pair of files is a miss, never a stale image. Every failure to read or write degrades to a miss.
/// </summary>
internal sealed class CompileCache
{
    private const int Version = 1;
    private const string Extension = ".ircc";
    private static readonly byte[] Magic = "IRCC"u8.ToArray();
    private static readonly Guid[] Toolchain =
    {
        typeof(CompileCache).Module.ModuleVersionId,
        typeof(Microsoft.CodeAnalysis.Compilation).Module.ModuleVersionId,
        typeof(Microsoft.CodeAnalysis.CSharp.CSharpCompilation).Module.ModuleVersionId,
    };

    private readonly string _directory;
    private readonly long _byteLimit;
    private static readonly ConcurrentDictionary<string, (long Length, long Ticks, byte[] Hash)> ReferenceHashes = new(StringComparer.Ordinal);

    public CompileCache(string directory, long byteLimit)
    {
        _directory = directory;
        _byteLimit = byteLimit;
    }

    /// <summary>Builds the key of one compile. Everything that can change the emitted image must be added before <see cref="Finish"/>.</summary>
    public sealed class Key
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        public Key()
        {
            Add(Version);
            foreach (var module in Toolchain) _hash.AppendData(module.ToByteArray());
        }

        public Key Add(string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            Add(bytes.Length);
            _hash.AppendData(bytes);
            return this;
        }

        public Key Add(long value)
        {
            _hash.AppendData(BitConverter.GetBytes(value));
            return this;
        }

        public Key Add(ReadOnlySpan<byte> value)
        {
            Add(value.Length);
            _hash.AppendData(value);
            return this;
        }

        /// <summary>The metadata Roslyn binds against (not the file's timestamp or path), so a rebuilt but identical reference still hits.</summary>
        public Key AddReference(string path) => Add(path).Add(HashReference(path));

        public string Finish() => Convert.ToHexString(_hash.GetHashAndReset())[..32].ToLowerInvariant();
    }

    private static byte[] HashReference(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return Array.Empty<byte>();
        if (ReferenceHashes.TryGetValue(path, out var known) && known.Length == info.Length && known.Ticks == info.LastWriteTimeUtc.Ticks) return known.Hash;
        byte[] hash;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new PEReader(stream);
            hash = reader.HasMetadata ? SHA256.HashData(reader.GetMetadata().GetContent().AsSpan()) : SHA256.HashData(stream);
        }
        catch (Exception e) when (e is IOException or BadImageFormatException or UnauthorizedAccessException)
        {
            return Array.Empty<byte>();
        }
        ReferenceHashes[path] = (info.Length, info.LastWriteTimeUtc.Ticks, hash);
        return hash;
    }

    public CachedCompile? TryGet(string key)
    {
        var file = new FileInfo(Path.Combine(_directory, key + Extension));
        try
        {
            if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0) return null;
            var bytes = File.ReadAllBytes(file.FullName);
            if (bytes.Length < Magic.Length + 4 + SHA256.HashSizeInBytes) return null;
            var length = bytes.Length - SHA256.HashSizeInBytes;
            if (!Checksum(key, bytes.AsSpan(0, length)).AsSpan().SequenceEqual(bytes.AsSpan(length))) return null;
            using var reader = new BinaryReader(new MemoryStream(bytes, 0, length));
            if (!reader.ReadBytes(Magic.Length).AsSpan().SequenceEqual(Magic) || reader.ReadInt32() != Version || reader.ReadString() != key) return null;
            var assembly = reader.ReadBytes(reader.ReadInt32());
            var pdb = reader.ReadBytes(reader.ReadInt32());
            var generated = new CachedSource[reader.ReadInt32()];
            for (var i = 0; i < generated.Length; i++) generated[i] = new CachedSource(reader.ReadString(), reader.ReadString());
            try { file.LastWriteTimeUtc = DateTime.UtcNow; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // keeps it young for the trim
            return new CachedCompile(assembly, pdb, generated);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or EndOfStreamException or OverflowException or ArgumentException)
        {
            return null;
        }
    }

    public void Put(string key, CachedCompile entry)
    {
        try
        {
            Directory.CreateDirectory(_directory);
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(Magic);
                writer.Write(Version);
                writer.Write(key);
                writer.Write(entry.Assembly.Length);
                writer.Write(entry.Assembly);
                writer.Write(entry.Pdb.Length);
                writer.Write(entry.Pdb);
                writer.Write(entry.Generated.Count);
                foreach (var source in entry.Generated) { writer.Write(source.Path); writer.Write(source.Text); }
            }
            var body = stream.ToArray();
            if (body.LongLength > _byteLimit) return;
            var checksum = Checksum(key, body);
            var temporary = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var file = File.Create(temporary)) { file.Write(body); file.Write(checksum); }
                File.Move(temporary, Path.Combine(_directory, key + Extension), overwrite: true);
            }
            finally { File.Delete(temporary); }
            Trim(key);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A read-only or full disk only costs the next start a compile.
        }
    }

    /// <summary>Deletes the least recently used entries until the directory fits the limit; the entry just written stays.</summary>
    private void Trim(string keep)
    {
        var directory = new DirectoryInfo(_directory);
        foreach (var leftover in directory.EnumerateFiles("*.tmp"))
            if (leftover.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)) TryDelete(leftover);
        var entries = directory.EnumerateFiles("*" + Extension).OrderByDescending(f => f.LastWriteTimeUtc).ToList();
        var total = 0L;
        foreach (var entry in entries)
        {
            total += entry.Length;
            if (total > _byteLimit && entry.Name != keep + Extension) TryDelete(entry);
        }
    }

    /// <summary>Binds the key to the content: an entry copied under another name does not verify.</summary>
    private static byte[] Checksum(string key, ReadOnlySpan<byte> body)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(key));
        hash.AppendData(body);
        return hash.GetHashAndReset();
    }

    private static void TryDelete(FileInfo file)
    {
        try { file.Delete(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
