// Portions Copyright (c) 2025 Facepunch Studios Ltd, MIT License.
// Adapted from Facepunch/sbox-public engine/Sandbox.Compiling/Compiler/Compiler.SyntaxTree.cs (CollectFromFilesystem:
// per-file content hash, reuse of unchanged syntax trees, WithChangedText for modified ones) @ 28ee8249131622d4dfd60be0ffe606ccbed57f14.
// Iron Engine additions Copyright (c) Iron Engine contributors, MIT License.

using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Iron.HotReload.Compiler;

/// <summary>A parsed source file together with the hash of the text it was parsed from.</summary>
internal sealed record LoadedSource(string Path, SyntaxTree Tree, ulong Hash, bool Reused);

/// <summary>
/// Memoises path -> (content hash, syntax tree). Unchanged files return the very same <see cref="SyntaxTree"/> instance so
/// Roslyn keeps its binding caches; modified files are re-parsed incrementally with <c>WithChangedText</c>.
/// The cache is independent of which compilation was last committed: a failed compile still advances it.
/// </summary>
internal sealed class SourceCache
{
    private sealed record Entry(SyntaxTree Tree, ulong Hash, string OptionsKey);

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    public static SourceText? TryReadText(string path, out Exception? error)
    {
        error = null;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
                return SourceText.From(bytes, bytes.Length, null, SourceHashAlgorithm.Sha256, throwIfBinaryDetected: false);
            }
            catch (FileNotFoundException e) { error = e; return null; }
            catch (DirectoryNotFoundException e) { error = e; return null; }
            catch (IOException e) when (attempt < 4) { error = e; Thread.Sleep(5 * (attempt + 1)); } // editor still holds the file
            catch (IOException e) { error = e; return null; }
            catch (UnauthorizedAccessException e) { error = e; return null; }
        }
        return null;
    }

    /// <summary>Returns the current tree for a file, or null when the file cannot be read (deleted).</summary>
    public LoadedSource? Load(string path, CSharpParseOptions options, string optionsKey)
    {
        var text = TryReadText(path, out _);
        if (text is null)
        {
            _entries.TryRemove(path, out _);
            return null;
        }
        var hash = ContentHash.OfText(text);
        _entries.TryGetValue(path, out var cached);
        if (cached is not null && cached.OptionsKey == optionsKey)
        {
            if (cached.Hash == hash)
                return new LoadedSource(path, cached.Tree, hash, Reused: true);
            var changed = cached.Tree.WithChangedText(text);
            _entries[path] = new Entry(changed, hash, optionsKey);
            return new LoadedSource(path, changed, hash, Reused: false);
        }
        var tree = CSharpSyntaxTree.ParseText(text, options, path);
        _entries[path] = new Entry(tree, hash, optionsKey);
        return new LoadedSource(path, tree, hash, Reused: false);
    }

    public void Forget(string path) => _entries.TryRemove(path, out _);

    public void Clear() => _entries.Clear();
}
