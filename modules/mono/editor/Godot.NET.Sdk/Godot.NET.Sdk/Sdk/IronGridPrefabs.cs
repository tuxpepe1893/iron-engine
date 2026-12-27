#nullable enable
using Godot;
using System;
using System.Text.Json;
using Iron.Gameplay.Benchmarks;

namespace Iron.Gameplay;

public sealed partial class SboxScene
{
    private Func<string, string?>? _readPrefab;
    private Func<string, SboxScene>? _parsePrefab;

    internal void ConfigureGridPrefabs(Func<string, string?> read, Func<string, SboxScene> parse)
    {
        _readPrefab = read;
        _parsePrefab = parse;
    }

    // Expand once with the scene loader's path checks, cycle detection, GUID remapping,
    // patch application and size limits. Each instance gets its own binding context.
    internal Func<Node3D>? PrefabFactory(string path, SboxComponentRegistry registry, Action<Node3D>? inspect = null)
    {
        if (_readPrefab is not { } read || _parsePrefab is not { } parse) return null;
        string? source = null;
        string ReadRequired(string asset)
        {
            var text = read(asset) ?? throw new FormatException($"Unresolved prefab '{asset}'");
            source ??= text;
            return text;
        }
        var reference = JsonSerializer.SerializeToElement(new { RootObject = new { __Prefab = path } });
        var expanded = new PrefabReader(ReadRequired, Warnings).Expand(reference);
        // PrefabReader expands RootObject only. Preserve the external root's inline mesh table.
        using var document = JsonDocument.Parse(source!, new JsonDocumentOptions
        {
            AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 192
        });
        string json = document.RootElement.TryGetProperty("__blobdata", out var blobs)
            ? JsonSerializer.Serialize(new { RootObject = expanded.GetProperty("RootObject"), __blobdata = blobs },
                new JsonSerializerOptions { MaxDepth = 192 })
            : expanded.GetRawText();
        var diagnostics = Warnings;

        Node3D Create()
        {
            var scene = parse(json);
            try
            {
                if (scene.Root.GetChildCount() != 1 || scene.Root.GetChild(0) is not Node3D root)
                    throw new FormatException($"Expected one enabled root in '{path}'");
                foreach (var (_, data) in scene.UnhandledComponents)
                    if (Text(data, "__type") is "GridScene" or "CloneAndDelete")
                        throw new FormatException($"Recursive benchmark controller in '{path}'");
                scene.BindComponents(registry);
                // Check the actual types too, including aliases and required siblings.
                foreach (Node node in scene.Root.FindChildren("*", "", true, false))
                    if (node is GridScene or CloneAndDelete or InstancePlaceholder ||
                        (node is not Iron.Gameplay.Component && node.GetScript().VariantType != Variant.Type.Nil))
                        throw new FormatException($"Recursive or unsupported template '{path}'");
                foreach (var message in scene.Warnings)
                {
                    string warning = $"{path}: {message}";
                    if (!diagnostics.Contains(warning)) diagnostics.Add(warning);
                }
                scene.Root.RemoveChild(root);
                return root;
            }
            finally { scene.Root.Free(); }
        }

        // CLI checks inspect warnings on the detached scene and never activate the grid.
        var preview = Create();
        try { inspect?.Invoke(preview); }
        finally { preview.Free(); }
        return Create;
    }
}
