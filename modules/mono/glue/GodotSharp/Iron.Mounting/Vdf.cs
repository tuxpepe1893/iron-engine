// Written for Iron Engine. The text format is Valve's KeyValues ("VDF"), as in Steam's libraryfolders.vdf and appmanifest_<appid>.acf.

using System.Text;

namespace Iron.Mounting;

/// <summary>
/// A node of a Valve KeyValues text file: a string value or a set of children. The parser is tolerant, because Steam's
/// files are written by Steam and by hand: a missing closing brace, a key without a value, a byte order mark, comments
/// and either quoting style are accepted, and what cannot be read is skipped instead of failing the whole file.
/// </summary>
public sealed class Vdf
{
    /// <summary>The string value, or null for a node that holds children.</summary>
    public string? Value { get; private set; }

    /// <summary>The children by key (case-insensitive); a repeated key keeps the last value.</summary>
    public Dictionary<string, Vdf> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The child with this key, or null.</summary>
    public Vdf? this[string key] => Children.GetValueOrDefault(key);

    /// <summary>The string value of a child, or null.</summary>
    public string? GetString(string key) => this[key]?.Value;

    /// <summary>Parse KeyValues text. The result is a node whose children are the top-level keys.</summary>
    public static Vdf Parse(string text)
    {
        var position = 0;
        var root = new Vdf();
        ReadChildren(text, ref position, root, depth: 0);
        return root;
    }

    /// <summary>Read and parse a file. Null if it does not exist or cannot be read.</summary>
    public static Vdf? ParseFile(string path)
    {
        try
        {
            return Parse(File.ReadAllText(path, Encoding.UTF8));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private const int MaxDepth = 64;

    private static void ReadChildren(string text, ref int position, Vdf into, int depth)
    {
        while (true)
        {
            if (!ReadToken(text, ref position, out var key, out var keyIsBrace))
                return;
            if (keyIsBrace)
            {
                if (key == "}")
                    return;
                continue; // a stray "{"
            }

            if (!ReadToken(text, ref position, out var value, out var valueIsBrace))
            {
                into.Children[key] = new Vdf { Value = "" };
                return;
            }

            if (valueIsBrace && value == "{")
            {
                var child = new Vdf();
                if (depth < MaxDepth)
                    ReadChildren(text, ref position, child, depth + 1);
                into.Children[key] = child;
            }
            else if (valueIsBrace)
            {
                into.Children[key] = new Vdf { Value = "" };
                return; // "key }": the value is missing and the block ends
            }
            else
            {
                into.Children[key] = new Vdf { Value = value };
            }
        }
    }

    // A quoted string (with \\ \" \n \t escapes), a bare word, or a brace. Comments (// to the end of the line) are skipped.
    private static bool ReadToken(string text, ref int position, out string token, out bool isBrace)
    {
        token = "";
        isBrace = false;
        while (position < text.Length)
        {
            var c = text[position];
            if (char.IsWhiteSpace(c) || c == '﻿')
            {
                position++;
            }
            else if (c == '/' && position + 1 < text.Length && text[position + 1] == '/')
            {
                while (position < text.Length && text[position] != '\n')
                    position++;
            }
            else
            {
                break;
            }
        }

        if (position >= text.Length)
            return false;

        var first = text[position];
        if (first is '{' or '}')
        {
            position++;
            token = first.ToString();
            isBrace = true;
            return true;
        }

        var builder = new StringBuilder();
        if (first == '"')
        {
            position++;
            while (position < text.Length && text[position] != '"')
            {
                var c = text[position++];
                if (c == '\\' && position < text.Length)
                {
                    c = text[position++];
                    c = c switch { 'n' => '\n', 't' => '\t', _ => c };
                }
                builder.Append(c);
            }
            position++; // the closing quote, if there is one
        }
        else
        {
            while (position < text.Length && !char.IsWhiteSpace(text[position]) && text[position] is not ('{' or '}' or '"'))
                builder.Append(text[position++]);
        }

        token = builder.ToString();
        return true;
    }
}
