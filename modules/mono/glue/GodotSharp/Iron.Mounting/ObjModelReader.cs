// Written for Iron Engine. Godot cannot read a Wavefront OBJ from memory at run time (its OBJ support is an editor
// importer), and games commonly ship OBJ files, so mounts get a reader that produces MountModelData.

using System.Globalization;
using System.Text;

namespace Iron.Mounting;

/// <summary>
/// Reads Wavefront OBJ models (and their MTL material libraries) into <see cref="MountModelData"/>.
/// Supported: <c>v</c>, <c>vt</c>, <c>vn</c>, <c>f</c> (any polygon, fan triangulated; negative indices), <c>usemtl</c>
/// (one surface per material), <c>mtllib</c>; MTL <c>newmtl</c>, <c>Kd</c>, <c>d</c>/<c>Tr</c>, <c>map_Kd</c>, <c>Pm</c>,
/// <c>Pr</c>. Objects and groups are merged. Triangles are rewound to Godot's clockwise front faces, texture v is
/// flipped to the top left origin, and normals are computed for surfaces whose file has none.
/// </summary>
public static class ObjModelReader
{
    /// <summary>Whether the bytes look like an OBJ file: text with a vertex or face line before any other statement.</summary>
    public static bool LooksLikeObj(ReadOnlySpan<byte> bytes)
    {
        var length = Math.Min(bytes.Length, 4096);
        for (var i = 0; i < length; i++)
        {
            var b = bytes[i];
            if (b == 0 || (b < 0x20 && b != '\n' && b != '\r' && b != '\t'))
                return false;
        }

        foreach (var line in Encoding.UTF8.GetString(bytes[..length]).Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed[0] == '#')
                continue;
            if (trimmed.StartsWith("v ", StringComparison.Ordinal) || trimmed.StartsWith("o ", StringComparison.Ordinal)
                || trimmed.StartsWith("mtllib ", StringComparison.Ordinal) || trimmed.StartsWith("g ", StringComparison.Ordinal)
                || trimmed.StartsWith("vt ", StringComparison.Ordinal) || trimmed.StartsWith("vn ", StringComparison.Ordinal)
                || trimmed.StartsWith("f ", StringComparison.Ordinal) || trimmed.StartsWith("s ", StringComparison.Ordinal))
                return true;
            return false;
        }
        return false;
    }

    /// <summary>Read an OBJ file. Throws <see cref="InvalidDataException"/> for a file with no faces or a bad index.</summary>
    /// <param name="bytes">The file, UTF-8.</param>
    /// <param name="readLibrary">Reads a material library the file names with <c>mtllib</c>, by that name; null or a null result means none.</param>
    /// <param name="name">The model's name.</param>
    public static MountModelData Read(ReadOnlySpan<byte> bytes, Func<string, string?>? readLibrary = null, string name = "")
        => Read(new UTF8Encoding(false).GetString(bytes), readLibrary, name);

    /// <inheritdoc cref="Read(ReadOnlySpan{byte}, Func{string, string?}, string)"/>
    public static MountModelData Read(string text, Func<string, string?>? readLibrary = null, string name = "")
    {
        var positions = new List<float>();
        var uvs = new List<float>();
        var normals = new List<float>();
        var materials = new Dictionary<string, MountMaterialData>(StringComparer.OrdinalIgnoreCase);
        var builders = new Dictionary<string, SurfaceBuilder>(StringComparer.Ordinal);
        var order = new List<SurfaceBuilder>();
        SurfaceBuilder? current = null;
        var currentMaterial = "";

        foreach (var rawLine in JoinContinuations(text))
        {
            var line = StripComment(rawLine).Trim();
            if (line.Length == 0)
                continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            switch (parts[0])
            {
                case "v":
                    AddFloats(positions, parts, 3, "v");
                    break;
                case "vt":
                    uvs.Add(Parse(parts, 1));
                    uvs.Add(1f - (parts.Length > 2 ? Parse(parts, 2) : 0f));
                    break;
                case "vn":
                    AddFloats(normals, parts, 3, "vn");
                    break;
                case "mtllib":
                    // The name may contain spaces: everything after the keyword.
                    var library = line["mtllib".Length..].Trim();
                    if (library.Length > 0 && readLibrary?.Invoke(library) is { } mtl)
                        ReadMaterials(mtl, materials);
                    break;
                case "usemtl":
                    currentMaterial = line["usemtl".Length..].Trim();
                    current = null;
                    break;
                case "f":
                    if (parts.Length < 4)
                        throw new InvalidDataException($"A face needs at least 3 vertices: '{line}'.");
                    if (current is null && !builders.TryGetValue(currentMaterial, out current))
                    {
                        current = new SurfaceBuilder(currentMaterial);
                        builders[currentMaterial] = current;
                        order.Add(current);
                    }
                    var face = new int[parts.Length - 1];
                    for (var i = 1; i < parts.Length; i++)
                        face[i - 1] = current.Vertex(parts[i], positions, uvs, normals);
                    for (var i = 1; i + 1 < face.Length; i++)
                    {
                        // OBJ is counter-clockwise from the front, Godot is clockwise.
                        current.Indices.Add(face[0]);
                        current.Indices.Add(face[i + 1]);
                        current.Indices.Add(face[i]);
                    }
                    break;
            }
        }

        if (order.Count == 0)
            throw new InvalidDataException("The OBJ file has no faces.");

        var model = new MountModelData { Name = name };
        foreach (var builder in order)
        {
            var surface = builder.ToSurface();
            if (builder.Material.Length > 0)
            {
                materials.TryGetValue(builder.Material, out var material);
                surface.Material = material ?? new MountMaterialData { Name = builder.Material };
            }
            model.AddSurface(surface);
        }
        model.Validate();
        return model;
    }

    /// <summary>Read the materials of an MTL library. Public so a mount can read a library of its own.</summary>
    public static Dictionary<string, MountMaterialData> ReadMaterials(string text)
    {
        var result = new Dictionary<string, MountMaterialData>(StringComparer.OrdinalIgnoreCase);
        ReadMaterials(text, result);
        return result;
    }

    private static void ReadMaterials(string text, Dictionary<string, MountMaterialData> result)
    {
        MountMaterialData? material = null;
        foreach (var rawLine in JoinContinuations(text))
        {
            var line = StripComment(rawLine).Trim();
            if (line.Length == 0)
                continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            switch (parts[0])
            {
                case "newmtl":
                    material = new MountMaterialData { Name = line["newmtl".Length..].Trim() };
                    result[material.Name] = material;
                    break;
                case "Kd" when material is not null && parts.Length >= 4:
                    material.AlbedoColor[0] = Parse(parts, 1);
                    material.AlbedoColor[1] = Parse(parts, 2);
                    material.AlbedoColor[2] = Parse(parts, 3);
                    break;
                case "d" when material is not null && parts.Length >= 2:
                    material.AlbedoColor[3] = Math.Clamp(Parse(parts, 1), 0f, 1f);
                    break;
                case "Tr" when material is not null && parts.Length >= 2:
                    material.AlbedoColor[3] = 1f - Math.Clamp(Parse(parts, 1), 0f, 1f);
                    break;
                case "Pm" when material is not null && parts.Length >= 2:
                    material.Metallic = Math.Clamp(Parse(parts, 1), 0f, 1f);
                    break;
                case "Pr" when material is not null && parts.Length >= 2:
                    material.Roughness = Math.Clamp(Parse(parts, 1), 0f, 1f);
                    break;
                case "map_Kd" when material is not null && parts.Length >= 2:
                    // Options (-s, -o, ...) come first and the file name is last; it may contain spaces, so take the text after the options.
                    material.AlbedoTexture = TextureName(line["map_Kd".Length..].Trim());
                    break;
            }
        }
    }

    private static string TextureName(string argument)
    {
        // Skip options of the form "-name value..." that precede the file name. Only the common numeric ones are known.
        var tokens = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (tokens.Count > 1 && tokens[0].StartsWith('-'))
        {
            var count = tokens[0] switch { "-s" or "-o" or "-t" => 3, "-mm" => 2, "-bm" or "-boost" or "-clamp" or "-blendu" or "-blendv" or "-imfchan" or "-type" => 1, _ => 1 };
            tokens.RemoveRange(0, Math.Min(count + 1, tokens.Count - 1));
        }
        return string.Join(' ', tokens).Replace('\\', '/');
    }

    private static IEnumerable<string> JoinContinuations(string text)
    {
        var pending = new StringBuilder();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.EndsWith('\\'))
            {
                pending.Append(line.AsSpan(0, line.Length - 1)).Append(' ');
                continue;
            }
            if (pending.Length > 0)
            {
                yield return pending.Append(line).ToString();
                pending.Clear();
            }
            else
            {
                yield return line;
            }
        }
        if (pending.Length > 0)
            yield return pending.ToString();
    }

    private static string StripComment(string line)
    {
        var hash = line.IndexOf('#');
        return hash < 0 ? line : line[..hash];
    }

    private static float Parse(string[] parts, int index)
    {
        if (index >= parts.Length || !float.TryParse(parts[index], NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            throw new InvalidDataException($"Bad number in '{string.Join(' ', parts)}'.");
        return value;
    }

    private static void AddFloats(List<float> list, string[] parts, int count, string statement)
    {
        if (parts.Length < count + 1)
            throw new InvalidDataException($"'{statement}' needs {count} numbers: '{string.Join(' ', parts)}'.");
        for (var i = 1; i <= count; i++)
            list.Add(Parse(parts, i));
    }

    private sealed class SurfaceBuilder(string material)
    {
        public string Material { get; } = material;
        public List<int> Indices { get; } = new();
        private readonly Dictionary<(int, int, int), int> _lookup = new();
        private readonly List<float> _positions = new();
        private readonly List<float> _uvs = new();
        private readonly List<float> _normals = new();
        private bool _missingUv;
        private bool _missingNormal;

        public int Vertex(string token, List<float> positions, List<float> uvs, List<float> normals)
        {
            var fields = token.Split('/');
            var v = Resolve(fields[0], positions.Count / 3, "vertex");
            var vt = fields.Length > 1 && fields[1].Length > 0 ? Resolve(fields[1], uvs.Count / 2, "texture coordinate") : -1;
            var vn = fields.Length > 2 && fields[2].Length > 0 ? Resolve(fields[2], normals.Count / 3, "normal") : -1;
            if (_lookup.TryGetValue((v, vt, vn), out var existing))
                return existing;

            var index = _positions.Count / 3;
            _lookup[(v, vt, vn)] = index;
            _positions.Add(positions[v * 3]);
            _positions.Add(positions[v * 3 + 1]);
            _positions.Add(positions[v * 3 + 2]);
            if (vt >= 0)
            {
                _uvs.Add(uvs[vt * 2]);
                _uvs.Add(uvs[vt * 2 + 1]);
            }
            else
            {
                _missingUv = true;
                _uvs.Add(0);
                _uvs.Add(0);
            }
            if (vn >= 0)
            {
                _normals.Add(normals[vn * 3]);
                _normals.Add(normals[vn * 3 + 1]);
                _normals.Add(normals[vn * 3 + 2]);
            }
            else
            {
                _missingNormal = true;
                _normals.Add(0);
                _normals.Add(0);
                _normals.Add(0);
            }
            return index;
        }

        private static int Resolve(string field, int count, string what)
        {
            if (!int.TryParse(field, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) || index == 0)
                throw new InvalidDataException($"Bad {what} index '{field}'.");
            var resolved = index > 0 ? index - 1 : count + index;
            if ((uint)resolved >= (uint)count)
                throw new InvalidDataException($"The {what} index {index} is outside of the {count} {what}s read so far.");
            return resolved;
        }

        public MountMeshSurface ToSurface()
        {
            var positions = _positions.ToArray();
            var indices = Indices.ToArray();
            return new MountMeshSurface
            {
                Name = Material,
                Positions = positions,
                Indices = indices,
                Uvs = _missingUv ? null : _uvs.ToArray(),
                // Mixed or absent normals are computed for the whole surface: a half-flat half-smooth mesh is worse than a smooth one.
                Normals = _missingNormal ? MountMeshSurface.ComputeNormals(positions, indices) : _normals.ToArray(),
            };
        }
    }
}
