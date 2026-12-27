// Local static and rigged geometry. Never open a scene file or run project scripts.
#nullable enable
using Godot;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Iron.Gameplay;

public sealed partial class SboxModels
{
    static Func<int, bool>? ImportFilter(JsonObject part, Mesh mesh)
    {
        if (part["import_filter"] is not JsonObject filter || !mesh.HasMeta("sbox_node_names")) return null;
        var nodes = mesh.GetMeta("sbox_node_names").AsStringArray();
        var names = mesh.GetMeta("sbox_mesh_names").AsStringArray();
        bool exclude = filter["exclude_by_default"]?.ToString() == "true";
        var exceptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (filter["exception_list"] is JsonArray list)
            foreach (var entry in list) exceptions.Add(entry?.ToString() ?? "");
        return i => (exceptions.Contains(nodes[i]) || exceptions.Contains(names[i])) == exclude;
    }

    Mesh? Geometry(string path, byte[] data)
    {
        if (data.Length == 0) throw new FormatException("Empty geometry file");
        bool fbx = path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase);
        if (fbx) StripFbxMedia(data);
        else data = InlineGltf(path, data);
        using GltfDocument doc = fbx ? new FbxDocument() : new GltfDocument();
        using GltfState state = fbx ? new FbxState() : new GltfState();
        state.CreateAnimations = false;
        state.HandleBinaryImageMode = GltfState.HandleBinaryImageModeEnum.EmbedAsUncompressed;
        var error = doc.AppendFromBuffer(data, "", state);
        if (error != Error.Ok) throw new FormatException($"Geometry import failed ({error})");

        // FBXDocument prepares detached nodes during parsing, before GenerateScene.
        // The glTF importer leaves node construction to GenerateScene, which we never call.
        Node? temporary = null;
        if (fbx)
        {
            foreach (var root in state.RootNodes)
            {
                temporary = state.GetSceneNode(root);
                if (temporary == null) continue;
                while (temporary.GetParent() is { } parent) temporary = parent;
                break;
            }
        }
        try { return Flatten(state); }
        finally { temporary?.Free(); }
    }

    static Mesh Flatten(GltfState state)
    {
        var nodes = state.Nodes;
        var meshes = state.Meshes;
        var result = new ArrayMesh();
        var nodeNames = new List<string>();
        var meshNames = new List<string>();
        var seen = new HashSet<int>();
        int budget = 4_000_000;
        void Visit(int index, Transform3D parent, int depth)
        {
            if ((uint)index >= nodes.Count || !seen.Add(index) || depth > 512)
                throw new FormatException("Invalid geometry hierarchy");
            var node = nodes[index];
            var pose = parent * node.Xform;
            if (!pose.IsFinite()) throw new FormatException("Invalid geometry transform");
            if (node.Mesh >= 0)
            {
                if (node.Mesh >= meshes.Count) throw new FormatException("Missing geometry mesh");
                var source = meshes[node.Mesh];
                var mesh = source.Mesh;
                var overrides = source.InstanceMaterials;
                for (int i = 0; i < mesh.GetSurfaceCount(); ++i)
                {
                    if (mesh.GetSurfacePrimitiveType(i) != Mesh.PrimitiveType.Triangles) continue;
                    var arrays = mesh.GetSurfaceArrays(i).Duplicate();
                    var positions = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    budget -= positions.Length;
                    if (budget < 0 || nodeNames.Count >= 256) throw new FormatException("Static geometry limit exceeded");
                    if (positions.Length == 0 || pose.Basis.Determinant() == 0) continue;
                    TransformSurface(arrays, positions, pose);
                    int surface = result.GetSurfaceCount();
                    result.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
                    if (result.GetSurfaceCount() == surface) throw new FormatException("Invalid triangle geometry");
                    var material = i < overrides.Count ? overrides[i] : null;
                    result.SurfaceSetMaterial(surface, material ?? mesh.GetSurfaceMaterial(i));
                    nodeNames.Add(node.OriginalName);
                    meshNames.Add(source.OriginalName);
                    result.SurfaceSetName(surface, node.OriginalName);
                }
            }
            foreach (int child in node.Children) Visit(child, pose, depth + 1);
        }
        foreach (int root in state.RootNodes) Visit(root, Transform3D.Identity, 0);
        if (nodeNames.Count == 0) throw new FormatException("No static triangle surfaces");
        result.SetMeta("sbox_node_names", nodeNames.ToArray());
        result.SetMeta("sbox_mesh_names", meshNames.ToArray());
        return result;
    }

    static void TransformSurface(Godot.Collections.Array arrays, Vector3[] positions, Transform3D pose)
    {
        // Copy the vertex attributes used by a static mesh. Bind weights and morphs belong to rig import.
        arrays[(int)Mesh.ArrayType.Bones] = default;
        arrays[(int)Mesh.ArrayType.Weights] = default;
        for (int i = (int)Mesh.ArrayType.Custom0; i <= (int)Mesh.ArrayType.Custom3; i++) arrays[i] = default;
        for (int i = 0; i < positions.Length; i++) positions[i] = pose * positions[i];
        arrays[(int)Mesh.ArrayType.Vertex] = positions;
        var normals = arrays[(int)Mesh.ArrayType.Normal];
        if (normals.VariantType != Variant.Type.Nil)
        {
            var values = normals.AsVector3Array();
            var normalMatrix = pose.Basis.Inverse().Transposed();
            for (int i = 0; i < values.Length; i++) values[i] = (normalMatrix * values[i]).Normalized();
            arrays[(int)Mesh.ArrayType.Normal] = values;
        }
        bool mirror = pose.Basis.Determinant() < 0;
        var tangents = arrays[(int)Mesh.ArrayType.Tangent];
        if (tangents.VariantType != Variant.Type.Nil)
        {
            var values = tangents.AsFloat32Array();
            for (int i = 0; i < values.Length; i += 4)
            {
                var t = (pose.Basis * new Vector3(values[i], values[i + 1], values[i + 2])).Normalized();
                (values[i], values[i + 1], values[i + 2]) = (t.X, t.Y, t.Z);
                if (mirror) values[i + 3] *= -1;
            }
            arrays[(int)Mesh.ArrayType.Tangent] = values;
        }
        if (!mirror) return;
        var indices = arrays[(int)Mesh.ArrayType.Index];
        int[] order;
        if (indices.VariantType == Variant.Type.Nil)
        {
            order = new int[positions.Length];
            for (int i = 0; i < order.Length; i++) order[i] = i;
        }
        else order = indices.AsInt32Array();
        if (order.Length % 3 != 0) throw new FormatException("Invalid triangle index count");
        for (int i = 0; i < order.Length; i += 3) (order[i], order[i + 1]) = (order[i + 1], order[i]);
        arrays[(int)Mesh.ArrayType.Index] = order;
    }

    // FBXDocument resolves file textures through the project's ResourceLoader even in discard mode.
    // Omit media records in the temporary byte buffer, keeping binary offsets and geometry intact.
    static void StripFbxMedia(byte[] data)
    {
        static bool Media(ReadOnlySpan<byte> name) => name.SequenceEqual("Texture"u8) ||
            name.SequenceEqual("LayeredTexture"u8) || name.SequenceEqual("Video"u8);
        if (!data.AsSpan().StartsWith("Kaydara FBX Binary  "u8))
        {
            if (data.AsSpan().IndexOf("FBXHeaderExtension"u8) < 0) throw new FormatException("Expected ASCII FBX");
            for (int i = 0; i < data.Length; ++i)
            {
                if (data[i] != ':') continue;
                int end = i;
                while (end > 0 && data[end - 1] <= 32) end--;
                int start = end;
                while (start > 0 && data[start - 1] is >= (byte)'A' and <= (byte)'z') start--;
                if (Media(data.AsSpan(start, end - start))) data[start] = (byte)'_';
            }
            return;
        }
        if (data.Length < 27) throw new FormatException("Truncated FBX header");
        int size = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(23)) >= 7500 ? 8 : 4;
        int header = size * 3 + 1;
        long Read(int pos) => size == 8 ? BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(pos))
            : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos));
        void Records(int pos, int limit, int depth)
        {
            if (depth > 512) throw new FormatException("FBX hierarchy too deep");
            while (pos <= limit - header)
            {
                long end = Read(pos);
                if (end == 0) return;
                long length = Read(pos + size * 2);
                int nameLength = data[pos + header - 1];
                pos += header;
                if (end > limit || end <= pos || length < 0 || length > end - pos - nameLength)
                    throw new FormatException("Invalid FBX record");
                if (Media(data.AsSpan(pos, nameLength))) data[pos] = (byte)'_';
                Records(pos + nameLength + (int)length, (int)end, depth + 1);
                pos = (int)end;
            }
        }
        Records(27, data.Length, 0);
    }

    // Supply a self-contained 2.0 document. Never let the importer open a URI from a model.
    byte[] InlineGltf(string path, byte[] bytes, Action<JsonObject>? prepare = null)
    {
        ReadOnlySpan<byte> json = bytes;
        ReadOnlySpan<byte> binary = default;
        if (bytes.AsSpan().StartsWith("glTF"u8))
        {
            uint Read(int pos) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(pos));
            if (bytes.Length < 20 || Read(4) != 2 || Read(8) != bytes.Length || Read(16) != 0x4e4f534a ||
                Read(12) > bytes.Length - 20) throw new FormatException("Invalid GLB header");
            json = bytes.AsSpan(20, (int)Read(12));
            int offset = 20 + json.Length;
            if (offset < bytes.Length)
            {
                if (offset > bytes.Length - 8 || Read(offset + 4) != 0x004e4942 || Read(offset) > bytes.Length - offset - 8)
                    throw new FormatException("Invalid GLB binary chunk");
                binary = bytes.AsSpan(offset + 8, (int)Read(offset));
            }
        }
        try
        {
            var root = JsonNode.Parse(json) as JsonObject ?? throw new FormatException("Invalid glTF document");
            if (root["asset"]?["version"]?.ToString() != "2.0") throw new FormatException("Expected glTF 2.0");
            prepare?.Invoke(root);
            int budget = 64 * 1024 * 1024 - bytes.Length;
            foreach (var key in new[] { "buffers", "images" })
            {
                if (root[key] is not JsonArray entries) continue;
                for (int i = 0; i < entries.Count; ++i)
                {
                    var item = entries[i] as JsonObject ?? throw new FormatException("Invalid glTF resource");
                    if (item["uri"] == null)
                    {
                        if (key == "images" && item["bufferView"] != null) continue;
                        if (key != "buffers" || i != 0 || binary.IsEmpty) throw new FormatException("Missing glTF data");
                        item["uri"] = "data:application/octet-stream;base64," + Convert.ToBase64String(binary);
                        continue;
                    }
                    string uri = item["uri"]!.GetValue<string>();
                    if (uri.StartsWith("data:", StringComparison.Ordinal)) continue;
                    string name = Uri.UnescapeDataString(uri).Replace('\\', '/');
                    if (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
                    if (!Relative(name) || AssetFile(path.GetBaseDir().PathJoin(name)) is not { } local)
                        throw new FormatException($"Missing or non-local glTF resource {name}");
                    string mime = key == "buffers" ? "application/octet-stream" : local.GetExtension().ToLowerInvariant() switch
                    {
                        "jpg" or "jpeg" => "image/jpeg", "png" => "image/png", "webp" => "image/webp",
                        _ => throw new FormatException("Unsupported glTF image type")
                    };
                    using var file = Godot.FileAccess.Open(local, Godot.FileAccess.ModeFlags.Read);
                    if (file == null || file.GetLength() == 0 || file.GetLength() > (ulong)budget)
                        throw new FormatException("Missing or oversized geometry dependency");
                    budget -= (int)file.GetLength();
                    item["uri"] = $"data:{mime};base64," + Convert.ToBase64String(file.GetBuffer((long)file.GetLength()));
                }
            }
            return JsonSerializer.SerializeToUtf8Bytes(root);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new FormatException("Invalid glTF data", e);
        }
    }
}

public sealed partial class SboxScene
{
    // Facepunch s&box PlaneCollider.GetPlaneTransform and PhysicsBody3d.AddPlaneShape
    // (MIT, 41ce7bed). This is a finite, one-sided rectangle, including for triggers.
    static ConcavePolygonShape3D PlaneColliderShape(Node3D node, JsonElement data, out Vector3 center)
    {
        var size = Values(Text(data, "Scale", "50,50"), 2);
        if (size[0] <= 0 || size[1] <= 0) throw new FormatException("Plane dimensions");
        var n = Values(Text(data, "Normal", "0,0,1"), 3);
        double square = (double)n[0] * n[0] + (double)n[1] * n[1] + (double)n[2] * n[2];
        var normal = square > 1e-12 ? new Vector3(-n[1], n[2], -n[0]) * (float)(1 / Math.Sqrt(square)) : Vector3.Up;

        // Rotation.LookAt uses source Left as up when facing either pole.
        var up = normal.X * normal.X + normal.Z * normal.Z <= 1e-8f ? Vector3.Left : Vector3.Up;
        var right = normal.Cross(up).Normalized();
        var down = normal.Cross(right);

        // The source scales the two dimensions by world X and Y before orienting
        // the rectangle. Cancel the imported hierarchy's stretch so Box3D won't
        // apply scale twice or skew a sloped plane. The scene is still detached.
        var basis = node.Basis;
        var scale = node.Scale;
        var rotation = node.Quaternion;
        for (var parent = node.GetParent() as Node3D; parent != null; parent = parent.GetParent() as Node3D)
        {
            basis = parent.Basis * basis;
            scale *= parent.Scale;
            rotation = parent.Quaternion * rotation;
        }
        if (basis.Determinant() == 0) throw new FormatException("Singular plane transform");
        var local = basis.Inverse() * new Basis(rotation.Normalized());
        center = local * (Position(data, "Center") * scale);
        var x = local * (right * (size[0] * scale.Z * MetresPerInch * 0.5f));
        var y = local * (down * (size[1] * scale.X * MetresPerInch * 0.5f));
        if (!center.IsFinite() || !(x + y).IsFinite() || !(x - y).IsFinite())
            throw new FormatException("Nonfinite plane geometry");

        // Reverse each triangle for Godot's clockwise front faces.
        var shape = new ConcavePolygonShape3D();
        shape.SetFaces(new Vector3[] { -x - y, x + y, x - y, x + y, -x - y, -x + y });
        return shape;
    }
}
