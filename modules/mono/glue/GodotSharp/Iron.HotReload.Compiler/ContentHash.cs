// Portions Copyright (c) 2025 Facepunch Studios Ltd, MIT License.
// Adapted from Facepunch/sbox-public engine/Sandbox.System/Extend/StringExtensions.cs (FastHash64) @ d8a8c6cefb6c5a98015e435745b914e911a53f9a.
// Iron Engine additions Copyright (c) Iron Engine contributors, MIT License.

using System.IO.Hashing;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.CodeAnalysis.Text;

namespace Iron.HotReload.Compiler;

/// <summary>
/// 64-bit xxhash3 content hashing used to decide whether a source file changed and to reuse syntax trees.
/// </summary>
public static class ContentHash
{
    /// <summary>64-bit xxhash3 of the UTF-16 representation of a string (s&amp;box FastHash64).</summary>
    public static ulong FastHash64(string text) => XxHash3.HashToUInt64(MemoryMarshal.AsBytes(text.AsSpan()));

    /// <summary>Hash of a file's decoded text, or null when the file cannot be read (missing or locked).</summary>
    public static ulong? OfFile(string path)
    {
        var text = SourceCache.TryReadText(path, out _);
        return text is null ? null : FastHash64(text.ToString());
    }

    internal static ulong OfText(SourceText text) => FastHash64(text.ToString());

    internal static ulong Combine(ulong seed, ulong value)
    {
        Span<byte> buffer = stackalloc byte[16];
        BitConverter.TryWriteBytes(buffer, seed);
        BitConverter.TryWriteBytes(buffer[8..], value);
        return XxHash3.HashToUInt64(buffer);
    }

    internal static ulong OfStrings(IEnumerable<string> values)
    {
        var hash = new XxHash3();
        foreach (var value in values)
        {
            hash.Append(MemoryMarshal.AsBytes(value.AsSpan()));
            hash.Append(new byte[] { 0, 0 });
        }
        return hash.GetCurrentHashAsUInt64();
    }

    internal static byte[] Utf8(string value) => Encoding.UTF8.GetBytes(value);
}
