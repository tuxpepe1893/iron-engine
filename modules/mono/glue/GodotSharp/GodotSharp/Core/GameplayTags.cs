// Adapted from Facepunch Studios' s&box (MIT, see THIRD_PARTY_NOTICES.md), 41ce7bed:
// Sandbox.System/Utility/{ITagSet,StringToken}.cs, Sandbox.System/Extend/StringExtensions.cs,
// Sandbox.Engine/Utility/TagSet.cs, Sandbox.Engine/Scene/GameObject/GameTags/GameTags.cs,
// and Sandbox.Engine/Scene/Scene/Scene.cs.
#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Godot;

/// <summary>Common operations for standalone sets and the inherited tags of a node.</summary>
public abstract class ITagSet : IEnumerable<string>
{
    public abstract bool Has(string tag);
    public bool Contains(string tag) => Has(tag);
    public abstract void Add(string tag);
    public abstract void Remove(string tag);
    public abstract void RemoveAll();
    public abstract IEnumerable<string> TryGetAll();
    public virtual IEnumerable<string> GetSuggested() => [];
    public bool HasAny(IEnumerable<string> tags) => tags.Any(Has);
    public bool HasAll(IEnumerable<string> tags) => tags.All(Has);
    public bool HasAny(params string[] tags) => HasAny((IEnumerable<string>)tags);
    public bool HasAll(params string[] tags) => HasAll((IEnumerable<string>)tags);
    public void Toggle(string tag) => Set(tag, !Has(tag));

    public void Set(string tag, bool state)
    {
        if (state)
            Add(tag);
        else
            Remove(tag);
    }

    public void Add(ITagSet? set)
    {
        if (set == null || set == this)
            return;
        foreach (string tag in set.ToArray())
            Add(tag);
    }

    public void SetFrom(ITagSet? set)
    {
        if (set == null || set == this)
            return;
        var desired = new TagSet(set);
        foreach (string tag in this.ToArray())
            if (!desired.Has(tag))
                Remove(tag);
        Add(desired);
    }

    public IEnumerator<string> GetEnumerator() => TryGetAll().GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public override string ToString() => string.Join(", ", TryGetAll());

    /// <summary>Snapshot of the s&amp;box string tokens for the currently visible tags.</summary>
    public IReadOnlySet<uint> GetTokens() => TryGetAll().Select(Token).ToFrozenSet();

    // MurmurHash2LowerCase, matching s&box's ASCII fold and little-endian UTF-8 input.
    private static uint Token(string tag)
    {
        if (tag.Length == 0)
            return 0;
        Span<byte> bytes = tag.Length <= 32 ? stackalloc byte[96] : new byte[Encoding.UTF8.GetByteCount(tag)];
        bytes = bytes[..Encoding.UTF8.GetBytes(tag, bytes)];
        foreach (ref byte b in bytes)
            if (b is >= (byte)'A' and <= (byte)'Z')
                b |= 0x20;

        const uint m = 0x5bd1e995;
        uint h = 0x31415926 ^ (uint)bytes.Length;
        while (bytes.Length >= 4)
        {
            uint k = BinaryPrimitives.ReadUInt32LittleEndian(bytes) * m;
            h = (h * m) ^ ((k ^ (k >> 24)) * m);
            bytes = bytes[4..];
        }
        for (int i = 0; i < bytes.Length; i++)
            h ^= (uint)bytes[i] << (8 * i);
        if (!bytes.IsEmpty)
            h *= m;
        h = (h ^ (h >> 13)) * m;
        return h ^ (h >> 15);
    }
}

/// <summary>A case-insensitive set of string tags independent of the scene tree.</summary>
[JsonConverter(typeof(TagSet.JsonConvert))]
public class TagSet : ITagSet
{
    private readonly HashSet<string> _tags = new(StringComparer.OrdinalIgnoreCase);
    public TagSet() { }
    public TagSet(IEnumerable<string> tags) => _tags.UnionWith(tags);
    public bool IsEmpty => _tags.Count == 0;
    public override bool Has(string tag) => _tags.Contains(tag);
    public override void Add(string tag) => _tags.Add(tag);
    public override void Remove(string tag) => _tags.Remove(tag);
    public override void RemoveAll() => _tags.Clear();
    public override IEnumerable<string> TryGetAll() => _tags;

    /// <summary>Reads and writes s&amp;box's comma-separated JSON string representation.</summary>
    public sealed class JsonConvert : JsonConverter<TagSet>
    {
        public override TagSet Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => new(reader.GetString()!.Split(',', StringSplitOptions.RemoveEmptyEntries));

        public override void Write(Utf8JsonWriter writer, TagSet value, JsonSerializerOptions options)
            => writer.WriteStringValue(string.Join(",", value));
    }
}

public partial class SceneTree
{
    /// <summary>Find nodes with a local or inherited tag in the current scene, including its root.</summary>
    public IEnumerable<Node> FindAllWithTag(string tag) => CurrentScene?.FindAllWithTag(tag) ?? [];

    /// <summary>Find nodes with every requested tag in the current scene. An empty filter matches the whole scene.</summary>
    public IEnumerable<Node> FindAllWithTags(params IEnumerable<string> tags) => CurrentScene?.FindAllWithTags(tags) ?? [];
}

public partial class Node
{
    private GameTags? _gameTags;

    /// <summary>Gameplay tags stored in persistent groups with the reserved prefix <c>iron_tag:</c>.</summary>
    public GameTags Tags => _gameTags ??= new GameTags(this);

    /// <summary>Search this node and its descendants in tree order, including inherited tags.</summary>
    public IEnumerable<Node> FindAllWithTag(string tag) => GameTags.Subtree(this).Where(node => node.Tags.Has(tag));

    /// <summary>
    /// Search this subtree for nodes with every requested tag, including tags inherited from outside the subtree.
    /// The filter is captured once. Each enumeration searches the live hierarchy.
    /// </summary>
    public IEnumerable<Node> FindAllWithTags(params IEnumerable<string> tags)
    {
        string[] filter = tags.ToArray();
        return filter.Length switch
        {
            0 => GameTags.Subtree(this),
            1 => FindAllWithTag(filter[0]),
            _ => GameTags.Subtree(this).Where(node => node.Tags.HasAll(filter))
        };
    }

    internal void NotifyGameplayTagsChanged() => _gameTags?.NotifyChanged();
}

/// <summary>
/// Tags owned by a node and inherited from its ancestors up to, but excluding, the SceneTree root window.
/// Queries follow the live parent chain, including after reparenting. Mutations affect only the node's own tags.
/// Use on the scene thread.
/// </summary>
public sealed class GameTags : ITagSet
{
    private const string Prefix = "iron_tag:";
    private readonly Node _node;
    internal GameTags(Node node) => _node = node;

    /// <summary>Raised when this node's tags or an ancestor's tags change through this API.</summary>
    public event Action? Changed;
    internal void NotifyChanged() => Changed?.Invoke();

    private static bool Valid(string? tag)
    {
        if (tag is not { Length: >= 1 and <= 32 })
            return false;
        foreach (char c in tag)
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_'))
                return false;
        return true;
    }

    private IEnumerable<Node> Ancestors(bool includeAncestors)
    {
        if (!GodotObject.IsInstanceValid(_node))
            yield break;
        yield return _node;
        if (!includeAncestors)
            yield break;
        Node? root = _node.IsInsideTree() ? _node.GetTree().Root : null;
        for (Node? node = _node.GetParent(); node != null && node != root; node = node.GetParent())
            yield return node;
    }

    private static IEnumerable<string> Local(Node node)
    {
        foreach (StringName group in node.GetGroups())
        {
            string name = group.ToString();
            if (name.StartsWith(Prefix, StringComparison.Ordinal) && Valid(name[Prefix.Length..]))
                yield return name[Prefix.Length..];
        }
    }

    public override IEnumerable<string> TryGetAll() => TryGetAll(true);
    public IEnumerable<string> TryGetAll(bool includeAncestors)
        => Ancestors(includeAncestors).SelectMany(Local).Distinct(StringComparer.OrdinalIgnoreCase);

    public override bool Has(string tag) => Has(tag, true);
    public bool Has(string tag, bool includeAncestors)
    {
        if (!Valid(tag))
            return false;
        using var group = new StringName(Prefix + tag.ToLowerInvariant());
        foreach (Node node in Ancestors(includeAncestors))
            if (node.IsInGroup(group))
                return true;
        return false;
    }

    private bool AddLocal(string tag)
    {
        if (!GodotObject.IsInstanceValid(_node) || !Valid(tag) || Has(tag))
            return false;
        using var group = new StringName(Prefix + tag.ToLowerInvariant());
        _node.AddToGroup(group, persistent: true);
        return true;
    }

    public override void Add(string tag)
    {
        if (AddLocal(tag))
            NotifyHierarchy();
    }

    public void Add(params string[] tags)
    {
        if (tags == null)
            return;
        bool changed = false;
        foreach (string tag in tags)
            changed |= AddLocal(tag);
        if (changed)
            NotifyHierarchy();
    }

    public override void Remove(string tag)
    {
        if (!Has(tag, false))
            return;
        using var group = new StringName(Prefix + tag.ToLowerInvariant());
        _node.RemoveFromGroup(group);
        NotifyHierarchy();
    }

    private void Replace(IEnumerable<string> tags)
    {
        if (!GodotObject.IsInstanceValid(_node))
            return;
        string[] own = Local(_node).ToArray();
        foreach (string tag in own)
        {
            using var group = new StringName(Prefix + tag);
            _node.RemoveFromGroup(group);
        }
        bool changed = own.Length != 0;
        foreach (string tag in tags)
            changed |= AddLocal(tag);
        if (changed)
            NotifyHierarchy();
    }

    public override void RemoveAll() => Replace([]);
    public void SetAll(string tags) => Replace(tags.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public void CloneFrom(GameTags? source)
    {
        if (source != null && source != this)
            Replace(source.TryGetAll(false).ToArray());
    }

    internal static IEnumerable<Node> Subtree(Node root)
    {
        var pending = new Stack<Node>();
        pending.Push(root);
        while (pending.TryPop(out Node? node))
        {
            if (!GodotObject.IsInstanceValid(node))
                continue;
            for (int i = node.GetChildCount() - 1; i >= 0; i--)
                pending.Push(node.GetChild(i));
            yield return node;
        }
    }

    private void NotifyHierarchy()
    {
        foreach (Node node in Subtree(_node))
            node.NotifyGameplayTagsChanged();
    }

    public override IEnumerable<string> GetSuggested()
    {
        Node? root = Ancestors(true).LastOrDefault();
        return root == null ? [] : Subtree(root).SelectMany(Local).Distinct(StringComparer.OrdinalIgnoreCase);
    }
}
