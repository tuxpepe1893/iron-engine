// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Game/Mount/PrefabBuilder.cs and SceneLoader.cs @ d8a8c6c (sbox-public-mounting in misc/iron/dependencies.json)
// Adapted to Iron Engine: s&box builds a prefab from the GameObjects created inside a temporary Scene scope and
// serializes them into a PrefabFile; Godot has no ambient scene, so the builder is given the root Node it packs into a
// PackedScene. SceneLoader<T> becomes MountSceneLoader<T>, whose BuildScene returns the root node. The prefab's
// metadata ("Title", "Description", "Group", ...) is kept in the metadata of the root node and of the PackedScene.

#nullable enable

using System;
using System.Collections.Generic;
using Godot;

namespace Iron.Mounting;

/// <summary>
/// A builder for the prefabs of a mount: packs a tree of nodes into a <see cref="PackedScene"/> that
/// <c>ResourceLoader</c> gives back for the resource and that can be instantiated like any scene. Typically used inside
/// <see cref="MountResourceLoader"/>'s <c>Load</c>.
/// </summary>
/// <example>
/// <code>
/// var root = new Node3D();
/// root.AddChild(new MeshInstance3D { Mesh = new BoxMesh() });
/// return new PrefabBuilder().WithName("props/crate.tscn").WithMetadata("Title", "Crate").Create(root);
/// </code>
/// </example>
public sealed class PrefabBuilder
{
    /// <summary>The metadata key (on the root node, and on the <see cref="PackedScene"/> as a resource meta) the metadata is stored under.</summary>
    public const string MetadataKey = "prefab_metadata";

    private string? _name;
    private Godot.Collections.Dictionary<string, string>? _metadata;

    /// <summary>
    /// Set the name or resource path of the resulting prefab. The root node is named after the file name portion if its
    /// name is still the default one (the class name).
    /// </summary>
    public PrefabBuilder WithName(string name)
    {
        _name = name;
        return this;
    }

    /// <summary>
    /// Set a metadata value on the resulting prefab, such as its "Title", "Description" or "Group", read back with
    /// <see cref="GetMetadata"/>. A null value takes back one set earlier.
    /// </summary>
    public PrefabBuilder WithMetadata(string key, string? value)
    {
        if (string.IsNullOrEmpty(key))
            return this;

        _metadata ??= new();
        if (value is null)
            _metadata.Remove(key);
        else
            _metadata[key] = value;
        return this;
    }

    /// <summary>
    /// Pack <paramref name="root"/> and everything below it into a <see cref="PackedScene"/>, and free the nodes: the
    /// tree is the builder's from here on. Called off the main thread (a loader's <c>Load</c>), it runs on the main thread and waits. Nodes that have no owner are owned by the root so they are packed. Returns null,
    /// with a warning, when the root is null or the packing fails.
    /// </summary>
    public PackedScene? Create(Node? root)
    {
        // Packing talks to the rendering server, which waits for the main thread; a loader runs on the thread pool.
        if (!MountMainThread.IsMain)
            return MountMainThread.Run(() => Create(root));

        if (root is null || !GodotObject.IsInstanceValid(root))
        {
            GD.PushWarning($"PrefabBuilder: no root node for '{_name}'");
            return null;
        }

        try
        {
            if (!string.IsNullOrEmpty(_name) && IsDefaultName(root))
            {
                var file = System.IO.Path.GetFileNameWithoutExtension(_name);
                if (file.Length > 0)
                    root.Name = file;
            }

            if (_metadata is { Count: > 0 })
                root.SetMeta(MetadataKey, _metadata);
            AdoptOrphans(root, root);

            var scene = new PackedScene();
            var error = scene.Pack(root);
            if (error != Error.Ok)
            {
                GD.PushWarning($"PrefabBuilder: failed to pack '{_name}' ({error})");
                return null;
            }

            if (_metadata is { Count: > 0 })
                scene.SetMeta(MetadataKey, _metadata);
            return scene;
        }
        finally
        {
            root.Free();
        }
    }

    /// <summary>The metadata value of a prefab made by a <see cref="PrefabBuilder"/>, or null.</summary>
    public static string? GetMetadata(PackedScene? prefab, string key)
    {
        if (prefab is null || !prefab.HasMeta(MetadataKey))
            return null;
        var metadata = prefab.GetMeta(MetadataKey).AsGodotDictionary<string, string>();
        return metadata.TryGetValue(key, out var value) ? value : null;
    }

    /// <summary>
    /// Forget a prefab made by a <see cref="PrefabBuilder"/>: it is no longer returned by <c>ResourceLoader</c> for its path.
    /// Call it from <c>MountResourceLoader.Shutdown</c> when the mount is disabled. Instances that exist stay valid.
    /// </summary>
    public static void Destroy(PackedScene? prefab) => MountResourceCache.Evict(prefab);

    // A node made in code has no name, or the one Godot gave it when it was added next to another of the same name.
    private static bool IsDefaultName(Node root)
    {
        var name = root.Name.ToString();
        return name.Length == 0 || name[0] == '@' || name == root.GetClass();
    }

    private static void AdoptOrphans(Node root, Node node)
    {
        foreach (var child in node.GetChildren())
        {
            if (child.Owner is null)
                child.Owner = root;
            // Children of an instanced scene belong to that scene.
            if (string.IsNullOrEmpty(child.SceneFilePath))
                AdoptOrphans(root, child);
        }
    }
}

/// <summary>A mount resource that can show a preview image.</summary>
public interface IThumbnailProvider
{
    /// <summary>The thumbnail, or null when there is none.</summary>
    Texture2D? Thumbnail { get; }
}

/// <summary>
/// Base class for a mount loader that produces a <see cref="PackedScene"/> built in code. Override
/// <see cref="BuildScene"/> and return the root of the nodes; registration and teardown are handled for you. The
/// scene is built on first use and kept until the mount is disabled.
/// </summary>
public abstract class MountSceneLoader<T> : MountResourceLoader<T>, IThumbnailProvider, ITitleProvider where T : BaseGameMount
{
    private PackedScene? _scene;
    private Texture2D? _thumbnail;
    private bool _thumbnailLoaded;

    /// <summary>The scene's display title, shown beside its file name in map pickers. Null to show only the file name.</summary>
    public virtual string? Title => null;

    /// <inheritdoc />
    public Texture2D? Thumbnail
    {
        get
        {
            if (!_thumbnailLoaded)
            {
                _thumbnailLoaded = true;
                _thumbnail = GetThumbnail();
            }
            return _thumbnail is not null && GodotObject.IsInstanceValid(_thumbnail) ? _thumbnail : null;
        }
    }

    /// <inheritdoc />
    protected sealed override object? Load()
    {
        Node? root = null;
        try
        {
            root = BuildScene();
            var scene = new PrefabBuilder().WithName(Path).Create(root);
            root = null; // the builder frees it
            if (scene is null)
                throw new InvalidOperationException($"Building the scene '{Path}' produced no scene.");
            _scene = scene;
            return scene;
        }
        catch
        {
            if (root is not null && GodotObject.IsInstanceValid(root))
                root.Free();
            OnSceneUnloaded();
            throw;
        }
    }

    /// <summary>Build the scene's nodes and return the root. The nodes become the mounted scene; they are freed after packing.</summary>
    protected abstract Node BuildScene();

    /// <summary>Load or create the thumbnail image for this scene, the result is cached.</summary>
    protected virtual Texture2D? GetThumbnail() => null;

    /// <summary>Called when the built scene is destroyed or its build failed, the next load builds it again. Release anything kept alive for it here.</summary>
    protected virtual void OnSceneUnloaded()
    {
    }

    /// <inheritdoc />
    protected sealed override void Shutdown()
    {
        if (_scene is not null)
        {
            PrefabBuilder.Destroy(_scene);
            _scene = null;
            OnSceneUnloaded();
        }
        _thumbnail = null;
        _thumbnailLoaded = false;
    }
}
