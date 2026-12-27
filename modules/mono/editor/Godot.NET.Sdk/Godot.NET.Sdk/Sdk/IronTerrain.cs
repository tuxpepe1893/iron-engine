// Reads the public s&box TerrainStorage and CompactTerrainMaterial formats (Facepunch Studios, MIT).
#nullable enable
using Godot;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace Iron.Gameplay;

public sealed partial class SboxModels
{
    internal StandardMaterial3D TerrainLayer(string path)
    {
        var layer = new StandardMaterial3D { ResourceName = path };
        path = path.Replace('\\', '/');
        if (!path.EndsWith(".tmat", StringComparison.OrdinalIgnoreCase) || AssetFile(path) is not { } resolved)
        {
            Warnings.Add($"Unresolved terrain layer {path}");
            return layer;
        }
        using var file = Godot.FileAccess.Open(resolved, Godot.FileAccess.ModeFlags.Read);
        if (file == null || file.GetLength() > 1024 * 1024) throw new FormatException($"Invalid terrain layer {path}");
        using var doc = JsonDocument.Parse(file.GetAsText(), new JsonDocumentOptions
        {
            AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip
        });
        var data = doc.RootElement;
        float Scalar(string key, float fallback)
        {
            if (!data.TryGetProperty(key, out var value)) return fallback;
            float n = value.GetSingle();
            return float.IsFinite(n) ? n : throw new FormatException($"Invalid {key} in {path}");
        }
        Texture2D? ImageMap(string key)
        {
            if (!data.TryGetProperty(key, out var value)) return null;
            string name = (value.GetString() ?? "").Replace('\\', '/');
            if (name.Length == 0) return null;
            var map = Relative(name) ? ResolveTexture(name) : null;
            if (map == null) Warnings.Add($"Unresolved {key} {name} for {path}");
            return map;
        }
        string surface = SboxSurface.Reference(data);
        if (surface.Length > 0) layer.SetMeta("sbox_surface", surface);
        layer.Uv1Scale = Vector3.One / Math.Max(0.001f, Scalar("UVScale", 1));
        layer.Metallic = Math.Clamp(Scalar("Metalness", 0), 0, 1);
        layer.AlbedoTexture = ImageMap("AlbedoImage");
        layer.RoughnessTexture = ImageMap("RoughnessImage");
        layer.NormalTexture = ImageMap("NormalImage");
        layer.NormalEnabled = layer.NormalTexture != null;
        layer.NormalScale = Scalar("NormalStrength", 1);
        layer.AOTexture = ImageMap("AOImage");
        layer.AOEnabled = layer.AOTexture != null;
        return layer;
    }
}

public sealed partial class SboxScene
{
    static byte[] InflateTerrain(ArraySegment<byte> compressed, int length)
    {
        using var data = new MemoryStream(compressed.Array!, compressed.Offset, compressed.Count, false);
        using var inflater = new DeflateStream(data, CompressionMode.Decompress);
        var result = new byte[length];
        inflater.ReadExactly(result);
        if (inflater.ReadByte() != -1) throw new FormatException("Oversized terrain map");
        return result;
    }

    (byte[] Heights, byte[] Control)? TerrainMaps(JsonElement maps, int count)
    {
        try
        {
            if (!maps.TryGetProperty("$blob", out var reference))
                return (InflateTerrain(maps.GetProperty("heightmap").GetBytesFromBase64(), count * 2),
                    InflateTerrain(maps.GetProperty("splatmap").GetBytesFromBase64(), count * 4));

            _meshBlobs ??= ReadBlobTable(_meshTable);
            var id = reference.GetGuid();
            if (!_meshBlobs.TryGetValue(id, out var payload))
            {
                Warnings.Add($"Unresolved terrain maps {id}");
                return null;
            }
            using var stream = new MemoryStream(payload.Array!, payload.Offset, payload.Count, false);
            using var input = new BinaryReader(stream);
            if (input.ReadInt32() != 1) throw new FormatException("Unsupported terrain maps version");
            int entries = input.ReadInt32();
            if (entries is < 2 or > 32) throw new FormatException("Invalid terrain map count");
            byte[]? heights = null, control = null;
            for (int i = 0; i < entries; i++)
            {
                int length = input.ReadInt32();
                if (length is < 1 or > 256) throw new FormatException("Invalid terrain map name");
                var name = System.Text.Encoding.UTF8.GetString(input.ReadBytes(length));
                int width = input.ReadByte(), samples = input.ReadInt32(), size = input.ReadInt32();
                if (size < 0 || size > stream.Length - stream.Position) throw new FormatException("Invalid terrain map size");
                var compressed = payload.Slice((int)stream.Position, size);
                stream.Position += size;
                if (name == "heightmap" && width == 2 && samples == count && heights == null)
                    heights = InflateTerrain(compressed, count * 2);
                else if (name == "splatmap" && width == 4 && samples == count && control == null)
                    control = InflateTerrain(compressed, count * 4);
                else if (name is "heightmap" or "splatmap") throw new FormatException("Invalid terrain map layout");
            }
            if (heights == null || control == null || stream.Position != stream.Length)
                throw new FormatException("Incomplete terrain maps");
            return (heights, control);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or KeyNotFoundException or InvalidOperationException)
        {
            throw new FormatException("Invalid terrain map data", e);
        }
    }

    // Build indexed tiles from pixel centres. Derivatives sample adjacent tiles to keep normals continuous.
    sealed class TerrainGrid(int resolution, float spacing, float scale, byte[] heights, byte[] control)
    {
        float Height(int index) => BinaryPrimitives.ReadUInt16LittleEndian(heights.AsSpan(index * 2)) * scale;
        uint Layer(int index) => BinaryPrimitives.ReadUInt32LittleEndian(control.AsSpan(index * 4));

        public bool Uniform()
        {
            for (int i = 1; i < resolution * resolution; i++)
                if (Height(i) != Height(0) || Layer(i) != Layer(0)) return false;
            return true;
        }

        sealed class Surface
        {
            public readonly Dictionary<int, int> Lookup = new();
            public readonly List<int> Indices = new();

            public void Add(int sample)
            {
                if (!Lookup.TryGetValue(sample, out int index)) Lookup.Add(sample, index = Lookup.Count);
                Indices.Add(index);
            }
        }

        public ArrayMesh? Tile(int startX, int startY, int step, Func<int, StandardMaterial3D> material)
        {
            int endX = Math.Min(resolution - 1, startX + 64 * step);
            int endY = Math.Min(resolution - 1, startY + 64 * step);
            var surfaces = new Dictionary<int, Surface>();
            for (int y = startY; y < endY; y += step)
            for (int x = startX; x < endX; x += step)
            {
                int a = y * resolution + x;
                uint packed = Layer(a);
                if ((packed & (1u << 18)) != 0) continue;
                // Standard materials use the dominant layer of the source control texel.
                int slot = (int)((packed >> (((packed >> 10) & 255) >= 128 ? 5 : 0)) & 31);
                if (!surfaces.TryGetValue(slot, out var surface)) surfaces.Add(slot, surface = new Surface());
                int b = a + step, c = a + resolution * step, d = c + step;
                surface.Add(a); surface.Add(c); surface.Add(b);
                surface.Add(b); surface.Add(c); surface.Add(d);
            }
            if (surfaces.Count == 0) return null;
            var mesh = new ArrayMesh();
            foreach (var (slot, surface) in surfaces)
            {
                int count = surface.Lookup.Count;
                var points = new Vector3[count];
                var normals = new Vector3[count];
                var tangents = new float[count * 4];
                var uv = new Vector2[count];
                foreach (var (sample, index) in surface.Lookup)
                {
                    int x = sample % resolution, y = sample / resolution;
                    int left = x > 0 ? sample - 1 : sample, right = x + 1 < resolution ? sample + 1 : sample;
                    int back = y > 0 ? sample - resolution : sample, front = y + 1 < resolution ? sample + resolution : sample;
                    var dx = new Vector3(0, Height(right) - Height(left), -(right - left) * spacing).Normalized();
                    var dy = new Vector3(-(front - back) / resolution * spacing, Height(front) - Height(back), 0).Normalized();
                    var pos = new Vector3(-(y + 0.5f) * spacing, Height(sample), -(x + 0.5f) * spacing);
                    points[index] = pos;
                    normals[index] = dx.Cross(dy).Normalized();
                    tangents[index * 4] = dx.X;
                    tangents[index * 4 + 1] = dx.Y;
                    tangents[index * 4 + 2] = dx.Z;
                    tangents[index * 4 + 3] = 1;
                    uv[index] = new Vector2(-pos.Z, -pos.X);
                }
                var arrays = new Godot.Collections.Array();
                arrays.Resize((int)Mesh.ArrayType.Max);
                arrays[(int)Mesh.ArrayType.Vertex] = points;
                arrays[(int)Mesh.ArrayType.Normal] = normals;
                arrays[(int)Mesh.ArrayType.Tangent] = tangents;
                arrays[(int)Mesh.ArrayType.TexUV] = uv;
                arrays[(int)Mesh.ArrayType.Index] = surface.Indices.ToArray();
                int indexOfSurface = mesh.GetSurfaceCount();
                mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
                mesh.SurfaceSetMaterial(indexOfSurface, material(slot));
            }
            return mesh;
        }
    }

    void ImportTerrain(Node3D node, JsonElement c, SboxModels? models)
    {
        if (!c.TryGetProperty("Storage", out var storage) || storage.ValueKind != JsonValueKind.Object)
        {
            Warnings.Add($"Missing or external terrain storage on {node.Name}");
            return;
        }
        if (storage.TryGetProperty("data", out var embedded)) storage = embedded;
        if (!storage.TryGetProperty("Maps", out var maps) || maps.ValueKind != JsonValueKind.Object)
        {
            Warnings.Add($"Missing terrain maps on {node.Name}");
            return;
        }
        int resolution = storage.GetProperty("Resolution").GetInt32();
        float size = Number(c, "TerrainSize", Number(storage, "TerrainSize", 20000));
        float height = Number(c, "TerrainHeight", Number(storage, "TerrainHeight", 10000));
        if (resolution is < 2 or > 2048 || size <= 0 || height < 0) throw new FormatException("Invalid terrain dimensions");
        if (TerrainMaps(maps, resolution * resolution) is not { } source) return;
        var grid = new TerrainGrid(resolution, size * MetresPerInch / resolution,
            height * MetresPerInch / ushort.MaxValue, source.Heights, source.Control);
        bool collision = Flag(c, "EnableCollision", true);
        Node3D terrain = !collision ? new Node3D() : Flag(c, "IsTrigger") ? new Area3D() : new StaticBody3D();
        terrain.Name = "Terrain";
        Attach(node, terrain, c);
        if (terrain is Area3D) terrain.AddToGroup("sbox_trigger", true);
        terrain.SetMeta("sbox_resolution", resolution);
        var shadows = Text(c, "RenderType", "Off") switch
        {
            "Off" => GeometryInstance3D.ShadowCastingSetting.Off,
            "ShadowsOnly" => GeometryInstance3D.ShadowCastingSetting.ShadowsOnly,
            "TwoSided" => GeometryInstance3D.ShadowCastingSetting.DoubleSided,
            _ => GeometryInstance3D.ShadowCastingSetting.On
        };
        var cache = new Dictionary<int, StandardMaterial3D>();
        StandardMaterial3D Material(int slot)
        {
            if (cache.TryGetValue(slot, out var known)) return known;
            string path = storage.TryGetProperty("Materials", out var layers) && slot < layers.GetArrayLength()
                ? layers[slot].GetString() ?? "" : "";
            if (path.Length != 0 && models != null) return cache[slot] = models.TerrainLayer(path);
            return cache[slot] = new StandardMaterial3D { ResourceName = path };
        }
        // A constant grid is exactly one planar quad regardless of storage resolution.
        int step = grid.Uniform() ? resolution - 1 : 1;
        for (int y = 0; y < resolution - 1; y += 64 * step)
        for (int x = 0; x < resolution - 1; x += 64 * step)
        {
            var mesh = grid.Tile(x, y, step, Material);
            if (mesh == null) continue;
            var tile = new MeshInstance3D { Name = $"Tile_{x}_{y}", Mesh = mesh, CastShadow = shadows };
            terrain.AddChild(tile);
            tile.Owner = Root;
            if (!collision) continue;
            var shape = new CollisionShape3D { Name = $"Collision_{x}_{y}", Shape = mesh.CreateTrimeshShape() };
            terrain.AddChild(shape);
            shape.Owner = Root;
            BindSurface(shape, c, mesh);
        }
    }
}
