// Public s&box PolygonMesh.Serialize / MeshComponent JSON, Facepunch Studios (MIT).
#nullable enable
using Godot;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace Iron.Gameplay;

public sealed partial class SboxScene
{
    readonly record struct HalfEdge(int Vertex, int Twin, int Next, int Face);

    sealed class PolygonSurface
    {
        public readonly List<Vector3> Vertices = new();
        public readonly List<Vector3> Normals = new();
        public readonly List<Vector2> UV = new();

        public void AddFace(Vector3[] points, Vector2[] uv)
        {
            // Project into the face plane for ear clipping, including concave polygons.
            var normal = Vector3.Zero;
            for (int i = 1; i + 1 < points.Length; i++)
                normal += (points[i] - points[0]).Cross(points[i + 1] - points[0]);
            if (!normal.IsFinite() || normal.LengthSquared() <= 0)
                throw new FormatException("Degenerate mesh face");
            normal = normal.Normalized();
            var axis = normal.Cross(Math.Abs(normal.Y) < 0.9f ? Vector3.Up : Vector3.Right).Normalized();
            var vertical = normal.Cross(axis);
            var projected = new Vector2[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                var offset = points[i] - points[0];
                projected[i] = new Vector2(axis.Dot(offset), vertical.Dot(offset));
            }
            var triangles = Geometry2D.TriangulatePolygon(projected);
            if (triangles.Length != (points.Length - 2) * 3)
                throw new FormatException("Could not triangulate mesh face");
            // Geometry2D returns counterclockwise triangles. Iron fronts are clockwise.
            for (int i = triangles.Length - 1; i >= 0; i--)
            {
                int index = triangles[i];
                Vertices.Add(points[index]);
                Normals.Add(normal);
                UV.Add(uv[index]);
            }
        }

        public void Emit(ArrayMesh mesh, StandardMaterial3D material)
        {
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = Vertices.ToArray();
            arrays[(int)Mesh.ArrayType.Normal] = Normals.ToArray();
            arrays[(int)Mesh.ArrayType.TexUV] = UV.ToArray();
            int index = mesh.GetSurfaceCount();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            mesh.SurfaceSetMaterial(index, material);
        }
    }

    // PolygonMesh v1 embeds named little-endian streams. References use the scene's
    // inline BlobDataSerializer table. Never open a path from a $blob reference.
    JsonElement _meshTable;
    Dictionary<Guid, ArraySegment<byte>>? _meshBlobs;

    static Dictionary<Guid, ArraySegment<byte>> ReadBlobTable(JsonElement table)
    {
        if (table.ValueKind == JsonValueKind.Undefined) return new();
        return ReadBlobTable(table.GetBytesFromBase64());
    }

    static Dictionary<Guid, ArraySegment<byte>> ReadBlobTable(byte[] bytes)
    {
        if (bytes.Length < 8) throw new FormatException("Truncated scene blob table");
        var result = new Dictionary<Guid, ArraySegment<byte>>();
        using var input = new BinaryReader(new MemoryStream(bytes));
        if (input.ReadInt32() != 1) throw new FormatException("Unsupported blob table version");
        int count = input.ReadInt32();
        if (count < 0 || count > (bytes.Length - 8) / 32) throw new FormatException("Invalid blob count");
        int start = 8 + count * 32;
        for (int i = 0; i < count; i++)
        {
            var id = new Guid(input.ReadBytes(16));
            input.ReadInt32(); // Per-entry version is repeated in the payload.
            long offset = input.ReadInt64();
            int size = input.ReadInt32();
            if (size < 0 || offset < start || offset > bytes.Length - size ||
                !result.TryAdd(id, new ArraySegment<byte>(bytes, (int)offset, size)))
                throw new FormatException("Invalid scene blob entry");
        }
        return result;
    }

    static Dictionary<string, ArraySegment<byte>> ReadMeshSections(ArraySegment<byte> bytes)
    {
        using var stream = new MemoryStream(bytes.Array!, bytes.Offset, bytes.Count, false);
        using var input = new BinaryReader(stream);
        if (input.ReadInt32() != 1) throw new FormatException("Unsupported mesh blob version");
        int count = input.ReadInt32();
        if (count is < 1 or > 256) throw new FormatException("Invalid mesh section count");
        var sections = new Dictionary<string, ArraySegment<byte>>();
        for (int i = 0; i < count; i++)
        {
            int length = input.ReadInt32();
            if (length is < 1 or > 256) throw new FormatException("Invalid mesh section name");
            string name = System.Text.Encoding.UTF8.GetString(input.ReadBytes(length));
            int size = input.ReadInt32();
            if (size < 0 || size > stream.Length - stream.Position ||
                !sections.TryAdd(name, bytes.Slice((int)stream.Position, size)))
                throw new FormatException("Invalid or duplicate mesh section");
            stream.Position += size;
        }
        if (stream.Position != stream.Length) throw new FormatException("Unexpected mesh blob data");
        return sections;
    }

    Dictionary<int, PolygonSurface>? MeshFaces(JsonElement data)
    {
        try
        {
            Dictionary<string, ArraySegment<byte>>? sections = null;
            Stream topology;
            if (data.TryGetProperty("Data", out var blob))
            {
                ArraySegment<byte> payload;
                if (blob.ValueKind == JsonValueKind.String) payload = blob.GetBytesFromBase64();
                else
                {
                    var id = blob.GetProperty("$blob").GetGuid();
                    _meshBlobs ??= ReadBlobTable(_meshTable);
                    if (!_meshBlobs.TryGetValue(id, out payload))
                    {
                        Warnings.Add($"Unresolved mesh blob {id}");
                        return null;
                    }
                }
                sections = ReadMeshSections(payload);
                var raw = sections["topology"];
                topology = new MemoryStream(raw.Array!, raw.Offset, raw.Count, false);
            }
            else
            {
                var bytes = data.GetProperty("Topology").GetBytesFromBase64();
                topology = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
            }
            using var input = new BinaryReader(topology);
            int vertices = input.ReadInt32(), edges = input.ReadInt32(), faces = input.ReadInt32();
            if (vertices is < 3 or > 1_000_000 || edges is < 3 or > 2_000_000 ||
                faces < 1 || faces > edges / 3)
                throw new FormatException("Invalid mesh topology counts");

            var points = new Vector3[vertices];
            Vector2[]? texture = null;
            int[]? slots = null;
            if (sections != null)
            {
                var positions = sections["positions"].AsSpan();
                var coords = sections.GetValueOrDefault("texcoord").AsSpan();
                var indices = sections.GetValueOrDefault("materialindex").AsSpan();
                if (positions.Length != vertices * 12 || (coords.Length != 0 && coords.Length != edges * 8) ||
                    (indices.Length != 0 && indices.Length != faces * 4))
                    throw new FormatException("Mismatched mesh blob attributes");
                static float Scalar(ReadOnlySpan<byte> src, int offset)
                {
                    float number = BinaryPrimitives.ReadSingleLittleEndian(src.Slice(offset));
                    return float.IsFinite(number) ? number : throw new FormatException("Non-finite mesh attribute");
                }
                for (int i = 0; i < vertices; i++)
                    points[i] = new Vector3(-Scalar(positions, i * 12 + 4), Scalar(positions, i * 12 + 8),
                        -Scalar(positions, i * 12)) * MetresPerInch;
                if (coords.Length > 0)
                {
                    texture = new Vector2[edges];
                    for (int i = 0; i < edges; i++)
                        texture[i] = new Vector2(Scalar(coords, i * 8), Scalar(coords, i * 8 + 4));
                }
                if (indices.Length > 0)
                {
                    slots = new int[faces];
                    for (int i = 0; i < faces; i++)
                        slots[i] = BinaryPrimitives.ReadInt32LittleEndian(indices.Slice(i * 4));
                }
            }
            else
            {
                var positions = data.GetProperty("Positions");
                bool hasUV = data.TryGetProperty("TextureCoord", out var coords);
                bool hasIndices = data.TryGetProperty("MaterialIndex", out var indices);
                if (positions.GetArrayLength() != vertices || (hasUV && coords.GetArrayLength() != edges) ||
                    (hasIndices && indices.GetArrayLength() != faces))
                    throw new FormatException("Mismatched mesh attributes");
                int index = 0;
                foreach (var value in positions.EnumerateArray()) points[index++] = ColliderPoint(value.GetString() ?? "");
                if (hasUV)
                    texture = coords.EnumerateArray().Select(value =>
                    {
                        var xy = Values(value.GetString() ?? "", 2);
                        return new Vector2(xy[0], xy[1]);
                    }).ToArray();
                if (hasIndices) slots = indices.EnumerateArray().Select(value => value.GetInt32()).ToArray();
            }
            for (int i = 0; i < vertices; i++) input.ReadInt32(); // Vertex outgoing edge.
            var corners = new HalfEdge[edges];
            for (int i = 0; i < edges; i++)
            {
                var edge = new HalfEdge(input.ReadInt32(), input.ReadInt32(), input.ReadInt32(), input.ReadInt32());
                if ((uint)edge.Vertex >= vertices || (uint)edge.Twin >= edges || (uint)edge.Next >= edges ||
                    edge.Face < -1 || edge.Face >= faces) throw new FormatException("Invalid mesh half-edge");
                corners[i] = edge;
            }
            var groups = new Dictionary<int, PolygonSurface>();
            var visited = new bool[edges];
            var ring = new List<int>();
            for (int face = 0; face < faces; face++)
            {
                int start = input.ReadInt32();
                int index = start;
                ring.Clear();
                do
                {
                    if ((uint)index >= edges || visited[index] || corners[index].Face != face || ring.Count >= 4096)
                        throw new FormatException("Invalid or oversized mesh face ring");
                    visited[index] = true;
                    ring.Add(index);
                    index = corners[index].Next;
                } while (index != start);
                if (ring.Count < 3) throw new FormatException("Incomplete mesh face");
                int slot = slots?[face] ?? 0;
                if (!groups.TryGetValue(slot, out var surface))
                {
                    if (groups.Count >= 256) throw new FormatException("Too many mesh surfaces");
                    groups.Add(slot, surface = new PolygonSurface());
                }
                var facePoints = new Vector3[ring.Count];
                var uv = new Vector2[ring.Count];
                for (int i = 0; i < ring.Count; i++)
                {
                    int edge = ring[i];
                    facePoints[i] = points[corners[edge].Vertex];
                    if (texture != null) uv[i] = texture[edge];
                }
                surface.AddFace(facePoints, uv);
            }
            for (int i = 0; i < edges; i++)
                if (corners[corners[i].Twin].Twin != i || (corners[i].Face >= 0 && !visited[i]))
                    throw new FormatException("Inconsistent mesh topology");
            if (topology.ReadByte() >= 0) throw new FormatException("Unexpected mesh topology data");
            return groups;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or KeyNotFoundException or InvalidOperationException)
        {
            throw new FormatException("Invalid polygon mesh data", e);
        }
    }

    void ImportPolygonMesh(Node3D node, JsonElement c, SboxModels? models)
    {
        if (!c.TryGetProperty("Mesh", out var data) || data.ValueKind != JsonValueKind.Object ||
            (!data.TryGetProperty("Topology", out _) && !data.TryGetProperty("Data", out _)))
        {
            Warnings.Add($"Missing or unsupported mesh topology on {node.Name}");
            return;
        }
        var groups = MeshFaces(data);
        if (groups == null) return;
        var rgba = Values(Text(c, "Color", "1,1,1,1"), 4);
        var tint = new Color(rgba[0], rgba[1], rgba[2], rgba[3]);
        var mesh = new ArrayMesh();
        foreach (var (slot, surface) in groups)
        {
            string path = data.TryGetProperty("Materials", out var materials) && (uint)slot < materials.GetArrayLength()
                ? materials[slot].GetString() ?? "" : "";
            var source = path.Length == 0 ? null : models?.ResolveMaterial(path);
            var material = source == null ? new StandardMaterial3D { ResourceName = path } : (StandardMaterial3D)source.Duplicate();
            material.AlbedoColor *= tint;
            if (material.AlbedoColor.A < 1) material.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
            surface.Emit(mesh, material);
        }
        Attach(node, new MeshInstance3D { Name = "Mesh", Mesh = mesh, Visible = !Flag(c, "HideInGame") }, c);
        var mode = Text(c, "Collision", "Mesh");
        if (mode == "None") return;
        bool trigger = Flag(c, "IsTrigger");
        Shape3D? shape;
        if (mode == "Mesh" && !trigger && node is StaticBody3D)
            shape = mesh.CreateTrimeshShape();
        else
        {
            if (mode != "Hull") Warnings.Add($"Using convex hull for {mode} mesh collision on {node.Name}");
            shape = mesh.CreateConvexShape();
        }
        if (shape == null) throw new FormatException($"No mesh collision geometry on {node.Name}");
        Node owner = node;
        if (trigger)
        {
            owner = new Area3D { Name = "Trigger" };
            owner.AddToGroup("sbox_trigger", true);
            node.AddChild(owner, true);
            owner.Owner = Root;
        }
        var collider = new CollisionShape3D { Name = "Collider", Shape = shape };
        owner.AddChild(collider, true);
        collider.Owner = Root;
        BindSurface(collider, c, mesh);
    }
}
