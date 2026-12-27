// Reads the public s&box Surface format (Facepunch Studios, MIT).
#nullable enable
using Godot;
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Iron.Gameplay;

/// <summary>Physics and gameplay data for one .surface asset. Sound paths are references only.</summary>
public sealed record SboxSurface(string Path, float Friction = .8f, float Elasticity = .25f,
    float RollingResistance = 0, float Density = 2000)
{
    public string AudioSurface { get; init; } = "Generic";
    public float BounceThreshold { get; init; } = 40;
    public float FluidLinearDrag { get; init; } = .1f;
    public float FluidAngularDrag { get; init; } = .1f;
    public SboxSurface? BaseSurface { get; init; }
    public IReadOnlyDictionary<string, string> Sounds { get; init; } = new Dictionary<string, string>();

    /// <summary>Resolve a sound reference such as FootLeft or ImpactHard, including inherited sounds.</summary>
    public string? GetSound(string name) => Sounds.TryGetValue(name, out var path) ? path : BaseSurface?.GetSound(name);

    /// <summary>Stable nonzero material ID for Box3D contacts, queries and casts.</summary>
    public ulong MaterialId
    {
        get
        {
            ulong value = 14695981039346656037UL;
            foreach (char c in Path.Replace('\\', '/').ToLowerInvariant())
                value = unchecked((value ^ c) * 1099511628211UL);
            return value == 0 ? 1 : value;
        }
    }

    internal static string Reference(JsonElement obj, string key = "Surface")
    {
        if (!obj.TryGetProperty(key, out var v)) return "";
        if (v.ValueKind == JsonValueKind.Object && !v.TryGetProperty("Path", out v)) return "";
        return v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Trim().Replace('\\', '/') : "";
    }

    internal static string AssetPath(string path)
    {
        path = path.Trim().Replace('\\', '/');
        if (!path.EndsWith(".surface", StringComparison.OrdinalIgnoreCase)) path += ".surface";
        return path.Contains('/') ? path : "surfaces/" + path.ToLowerInvariant();
    }

    public static SboxSurface Parse(string path, string json, Func<string, SboxSurface?>? resolveBase = null)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip
        });
        var data = doc.RootElement;
        if (data.ValueKind != JsonValueKind.Object) throw new FormatException($"Invalid surface {path}");
        float Coefficient(string key, float fallback)
        {
            if (!data.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) return fallback;
            if (v.ValueKind == JsonValueKind.Number && v.TryGetSingle(out float value) && float.IsFinite(value) && value >= 0)
                return value;
            throw new FormatException($"Invalid {key} on {path}");
        }
        string parent = Reference(data, "BaseSurface");
        var sounds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string field in new[] { "Sounds", "SoundCollection" })
            if (data.TryGetProperty(field, out var collection) && collection.ValueKind == JsonValueKind.Object)
                foreach (var pair in collection.EnumerateObject())
                    if (Reference(collection, pair.Name) is { Length: > 0 } sound) sounds[pair.Name] = sound;
        return new SboxSurface(path, Coefficient("Friction", .8f), Coefficient("Elasticity", .25f),
            Coefficient("RollingResistance", 0), Coefficient("Density", 2000))
        {
            BounceThreshold = Coefficient("BounceThreshold", 40),
            FluidLinearDrag = Coefficient("FluidLinearDrag", .1f),
            FluidAngularDrag = Coefficient("FluidAngularDrag", .1f),
            AudioSurface = Reference(data, "AudioSurface") is { Length: > 0 } audio ? audio : "Generic",
            BaseSurface = parent.Length == 0 || parent.Equals(path, StringComparison.OrdinalIgnoreCase)
                ? null : resolveBase?.Invoke(parent),
            Sounds = sounds
        };
    }
}

public sealed partial class SboxModels
{
    readonly Dictionary<string, SboxSurface?> _surfaces = new();

    /// <summary>Resolve a local .surface asset or VMAT surface name under the project's assets root.</summary>
    public SboxSurface? ResolveSurface(string path) => ResolveSurface(path, 0);

    SboxSurface? ResolveSurface(string path, int depth)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        path = SboxSurface.AssetPath(path);
        if (_surfaces.TryGetValue(path, out var known)) return known;
        if (depth >= 16 || AssetFile(path) is not { } resolved) return null;
        _surfaces[path] = null; // Also breaks cycles in BaseSurface references.
        using var file = Godot.FileAccess.Open(resolved, Godot.FileAccess.ModeFlags.Read);
        if (file == null || file.GetLength() is 0 or > 1024 * 1024) return null;
        try
        {
            return _surfaces[path] = SboxSurface.Parse(path, file.GetAsText(), name => ResolveSurface(name, depth + 1));
        }
        catch (Exception e) when (e is FormatException or JsonException)
        {
            Warnings.Add($"{path}: {e.Message}");
            return null;
        }
    }
}

public sealed partial class SboxScene
{
    private readonly Dictionary<string, AudioStream?> _surfaceSounds = new(StringComparer.OrdinalIgnoreCase);

    private void ResolveSurfaceSounds()
    {
        if (_resolveSound == null) return;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var surface in _surfaceIds.Values)
        {
            for (var next = surface; next != null && seen.Add(next.Path); next = next.BaseSurface)
            {
                foreach (string path in next.Sounds.Values)
                {
                    if (_surfaceSounds.ContainsKey(path)) continue;
                    if (_surfaceSounds.Count >= 1024)
                    {
                        Warnings.Add("Surface sound limit reached (1024 unique paths)");
                        return;
                    }
                    _surfaceSounds[path] = _resolveSound(path);
                }
            }
        }
    }

    /// <summary>Play an imported event such as FootLeft or ImpactHard at a trace hit.
    /// Returns null for misses or missing clips. Stops looping samples after 30 seconds.</summary>
    public SoundPointComponent? PlaySurfaceSound(SceneTraceResult hit, string name)
    {
        if (!hit.Hit || !GodotObject.IsInstanceValid(Root) || !Root.IsInsideTree() || Root.IsQueuedForDeletion() ||
            GetSurface(hit.MaterialId)?.GetSound(name) is not { } path ||
            !_surfaceSounds.TryGetValue(path, out var stream) || stream == null) return null;

        var effect = new Node3D { Name = "SurfaceSound", TopLevel = true, Position = hit.HitPosition };
        var player = new SoundPointComponent { SoundEvent = stream };
        effect.AddChild(player);
        effect.AddChild(new TemporaryEffect { DestroyAfterSeconds = .1f });
        var cutoff = new Godot.Timer { OneShot = true, Autostart = true, WaitTime = 30 };
        cutoff.Timeout += effect.QueueFree;
        effect.AddChild(cutoff);
        Root.AddChild(effect);
        if (effect.GetParent() == Root) return player;
        effect.Free();
        return null;
    }

    Func<string, SboxSurface?>? _resolveSurface;
    readonly Dictionary<ulong, SboxSurface> _surfaceIds = new();
    readonly Dictionary<string, SboxSurface?> _surfacePaths = new();

    /// <summary>Look up an imported surface from a Box3D ray, sweep or contact, e.g. scene.GetSurface(hit.MaterialId).</summary>
    public SboxSurface? GetSurface(ulong materialId) => _surfaceIds.GetValueOrDefault(materialId);

    SboxSurface? FindSurface(string path)
    {
        if (path.Length == 0) return null;
        path = SboxSurface.AssetPath(path);
        if (_surfacePaths.TryGetValue(path, out var known)) return known;
        var surface = _resolveSurface?.Invoke(path);
        if (surface == null) Warnings.Add($"Unresolved physics surface {path}");
        else
        {
            if (_surfaceIds.TryGetValue(surface.MaterialId, out var existing) && existing.Path != surface.Path)
                throw new FormatException($"Conflicting physics surface IDs for {path} and {existing.Path}");
            _surfaceIds[surface.MaterialId] = surface;
        }
        return _surfacePaths[path] = surface;
    }

    // Mesh.CreateTrimeshShape emits triangles in surface order, before Box3D remaps native faces.
    static int FaceCount(ArrayMesh mesh, int index)
    {
        int count = mesh.SurfaceGetArrayIndexLen(index);
        if (count <= 0) count = mesh.SurfaceGetArrayLen(index);
        return mesh.SurfaceGetPrimitiveType(index) switch
        {
            Mesh.PrimitiveType.Triangles when count % 3 == 0 => count / 3,
            Mesh.PrimitiveType.TriangleStrip => Math.Max(0, count - 2),
            _ => 0
        };
    }

    void BindSurface(CollisionShape3D collider, JsonElement data, Mesh? mesh = null)
    {
        if (collider.GetParent() is not PhysicsBody3D body) return;
        var surface = FindSurface(SboxSurface.Reference(data));
        var velocity = Position(data, "SurfaceVelocity");
        float friction = Number(data, "Friction", -1);
        float elasticity = Number(data, "Elasticity", -1);
        float rolling = Number(data, "RollingResistance", -1);
        bool custom = friction >= 0 || elasticity >= 0 || rolling >= 0 || velocity != Vector3.Zero;
        var palette = new List<SboxSurface?>();
        byte[] slots = [];
        if (surface == null && mesh != null)
        {
            var indices = new Dictionary<ulong, byte>();
            var groups = new List<(byte Slot, int Count)>();
            int total = 0;
            for (int i = 0; i < mesh.GetSurfaceCount(); ++i)
            {
                int count = mesh is ArrayMesh array ? FaceCount(array, i) : 1;
                if (count == 0) continue;
                var material = mesh.SurfaceGetMaterial(i);
                var entry = material == null ? null : FindSurface(material.GetMeta("sbox_surface", "").AsString());
                ulong id = entry?.MaterialId ?? 0;
                if (!indices.TryGetValue(id, out var slot))
                {
                    if (palette.Count >= 256) throw new FormatException("Too many physics surfaces");
                    slot = (byte)palette.Count;
                    indices.Add(id, slot);
                    palette.Add(entry);
                }
                groups.Add((slot, count));
                total = checked(total + count);
            }
            if (palette.Count > 1 && collider.Shape is ConcavePolygonShape3D && mesh is ArrayMesh)
            {
                slots = new byte[total];
                int offset = 0;
                foreach (var group in groups)
                {
                    Array.Fill(slots, group.Slot, offset, group.Count);
                    offset += group.Count;
                }
            }
            else if (palette.Count > 1)
            {
                Warnings.Add($"Using the first surface for single-hull collider on {body.Name}");
                palette.RemoveRange(1, palette.Count - 1);
            }
        }
        if (palette.Count == 0) palette.Add(surface);
        if (palette.Count == 1 && palette[0] == null && !custom) return;

        var shape = Instance(body, collider);
        if (!Box3D.TryGetShapeSurfaceMaterial(shape, out var state))
        {
            Warnings.Add($"Cannot read Box3D material on {body.Name}");
            return;
        }
        var materials = new Godot.Collections.Array<Godot.Collections.Dictionary>();
        foreach (var entry in palette)
        {
            materials.Add(new Godot.Collections.Dictionary
            {
                ["friction"] = friction >= 0 ? friction : entry?.Friction ?? state.Material.Friction,
                ["elasticity"] = elasticity >= 0 ? elasticity : entry?.Elasticity ?? state.Material.Restitution,
                ["rolling"] = rolling >= 0 ? rolling : entry?.RollingResistance ?? state.Material.RollingResistance,
                ["velocity"] = velocity, ["id"] = entry?.MaterialId ?? 0UL
            });
        }
        collider.SetMeta("sbox_materials", materials);
        if (slots.Length > 0) collider.SetMeta("sbox_slots", slots);
        if (palette.Count == 1 && palette[0] != null && collider.Shape is not ConcavePolygonShape3D)
            collider.SetMeta("sbox_density", palette[0]!.Density);
        if (!ApplySurfaceMaterials(collider)) Warnings.Add($"Failed to set Box3D materials on {body.Name}");
    }

    static Box3DShapeInstance Instance(PhysicsBody3D body, CollisionShape3D collider)
    {
        foreach (int id in body.GetShapeOwners())
            if (body.ShapeOwnerGetOwner((uint)id) == collider && body.ShapeOwnerGetShapeCount((uint)id) == 1)
                return Box3D.BodyGetShapeInstance(body.GetRid(), body.ShapeOwnerGetShapeIndex((uint)id, 0));
        return default;
    }

    /// <summary>Reapply embedded material data after instantiating a packed copy of an imported collider.</summary>
    public static bool ApplySurfaceMaterials(CollisionShape3D collider)
    {
        if (collider.GetParent() is not PhysicsBody3D body || !collider.HasMeta("sbox_materials")) return false;
        var shape = Instance(body, collider);
        var palette = collider.GetMeta("sbox_materials").AsGodotArray<Godot.Collections.Dictionary>();
        if (palette.Count == 0) return false;
        if (collider.HasMeta("sbox_slots") && !Box3D.TrySetMeshMaterialSlots(shape, collider.GetMeta("sbox_slots").AsByteArray()))
            return false;
        for (int i = 0; i < palette.Count; ++i)
        {
            var item = palette[i];
            var material = new Box3DSurfaceMaterial(item["friction"].AsSingle(), item["elasticity"].AsSingle(),
                item["rolling"].AsSingle(), item["velocity"].AsVector3(), item["id"].AsUInt64());
            if (!(i == 0 ? Box3D.TrySetShapeSurfaceMaterial(shape, material) : Box3D.TrySetMeshMaterial(shape, i, material)))
                return false;
        }
        return !collider.HasMeta("sbox_density") || Box3D.TrySetShapeDensity(shape, collider.GetMeta("sbox_density").AsSingle());
    }
}
