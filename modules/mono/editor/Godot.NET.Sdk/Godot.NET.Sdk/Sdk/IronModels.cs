// Static text ModelDoc geometry. No game scripts or project hooks are loaded.
#nullable enable
using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Iron.Gameplay;

public sealed partial class SboxModels(string assetsRoot, Func<string, Texture2D?>? textureResolver = null,
    IEnumerable<string>? assetMounts = null)
{
    const float Unit = SboxScene.MetresPerInch;
    readonly Dictionary<string, Mesh?> cache = new();
    public List<string> Warnings { get; } = new();

    static bool Relative(string path)
    {
        if (path.Contains(':') || path.Contains('\0')) return false;
        foreach (string part in path.Split('/'))
            if (part is "" or "." or "..") return false;
        return true;
    }

    readonly Dictionary<string, StandardMaterial3D?> materials = new();
    readonly Dictionary<string, Texture2D?> textures = new();

    readonly string[] _roots = [assetsRoot, .. assetMounts ?? Array.Empty<string>()];

    // Preserve root priority even when s&box normalized an asset name to lowercase.
    // Check links before opening descendants, including paths from prefab references.
    internal string? AssetFile(string path)
    {
        if (!Relative(path)) return null;
        var parts = path.Split('/');
        foreach (string root in _roots)
        {
            string current = root;
            for (int index = 0; index < parts.Length; index++)
            {
                using var dir = DirAccess.Open(current);
                if (dir == null) break;
                bool last = index == parts.Length - 1;
                string part = parts[index];
                if (dir.IsLink(part)) break;
                if (!(last ? dir.FileExists(part) : dir.DirExists(part)))
                {
                    if (dir.ListDirBegin() != Error.Ok) break;
                    string? match = null;
                    for (string entry = dir.GetNext(); entry.Length > 0; entry = dir.GetNext())
                    {
                        if (!entry.Equals(part, StringComparison.OrdinalIgnoreCase)) continue;
                        if (match != null || dir.IsLink(entry)) { match = null; break; }
                        match = entry;
                    }
                    if (match == null || !(last ? dir.FileExists(match) : dir.DirExists(match))) break;
                    part = match;
                }
                current = current.PathJoin(part);
                if (last) return current;
            }
        }
        return null;
    }

    /// <summary>Read a text sky material backed by a project-relative equirectangular panorama.</summary>
    public PanoramaSkyMaterial? ResolveSky(string path)
    {
        path = path.Replace('\\', '/');
        if (!path.EndsWith(".vmat", StringComparison.OrdinalIgnoreCase) || AssetFile(path) is not { } resolved) return null;
        using var file = Godot.FileAccess.Open(resolved, Godot.FileAccess.ModeFlags.Read);
        if (file == null || file.GetLength() is 0 or > 2 * 1024 * 1024) return null;
        var layer = Iron.Mounting.Vdf.Parse(file.GetAsText())["Layer0"];
        string name = layer?.GetString("SkyTexture")?.Replace('\\', '/') ?? "";
        if (!Relative(name) || ResolveTexture(name) is not { } texture)
        {
            Warnings.Add($"{path}: unresolved sky texture {name}");
            return null;
        }
        float bias = float.TryParse(layer?.GetString("g_flBrightnessExposureBias"), NumberStyles.Float,
            CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) ? value : 0;
        return new PanoramaSkyMaterial { Panorama = texture, EnergyMultiplier = Mathf.Pow(2, Math.Clamp(bias, -16, 16)) };
    }

    /// <summary>Resolve and cache a project-relative static text material.</summary>
    public StandardMaterial3D? ResolveMaterial(string path)
    {
        path = path.Replace('\\', '/');
        if (!path.EndsWith(".vmat", StringComparison.OrdinalIgnoreCase) || !Relative(path)) return null;
        if (materials.TryGetValue(path, out var known)) return known;
        materials[path] = null;
        if (AssetFile(path) is not { } resolved) return null;
        using var file = Godot.FileAccess.Open(resolved, Godot.FileAccess.ModeFlags.Read);
        if (file == null) return null;
        try
        {
            if (file.GetLength() > 2 * 1024 * 1024) throw new FormatException("VMAT exceeds 2 MiB");
            var material = ParseMaterial(file.GetAsText(), ResolveTexture, message => Warnings.Add($"{path}: {message}"));
            material.ResourceName = path;
            return materials[path] = material;
        }
        catch (FormatException e)
        {
            Warnings.Add($"{path}: {e.Message}");
            return null;
        }
    }

    /// <summary>Read Layer0 values only. Shader code, dynamic expressions and file references are never executed.</summary>
    public static StandardMaterial3D ParseMaterial(string text, Func<string, Texture2D?>? resolveTexture = null,
        Action<string>? warn = null)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 2 * 1024 * 1024)
            throw new FormatException("Empty or oversized VMAT");
        var layer = Iron.Mounting.Vdf.Parse(text)["Layer0"];
        if (layer == null || layer.Children.Count == 0) throw new FormatException("Missing VMAT Layer0");
        string Field(string key) => layer.GetString(key)?.Trim() ?? "";
        static float Scalar(string value, string key) =>
            float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float n) && float.IsFinite(n)
                ? n : throw new FormatException($"Invalid VMAT {key}");
        float Param(string key, float fallback = 0) => Field(key) is { Length: > 0 } token ? Scalar(token, key) : fallback;
        bool Enabled(string key) => Param(key) != 0;
        float[] Vector(string key, int size)
        {
            var value = Field(key);
            if (!value.StartsWith('[') || !value.EndsWith(']')) throw new FormatException($"Invalid VMAT {key}");
            var parts = value[1..^1].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < size || parts.Length > 4) throw new FormatException($"Invalid VMAT {key}");
            return Array.ConvertAll(parts, token => Scalar(token, key));
        }
        Vector3 UV(string key, float fallback)
        {
            if (Field(key).Length == 0) return Vector3.One * fallback;
            var v = Vector(key, 2);
            return new Vector3(v[0], v[1], fallback);
        }
        Color Tint(string key)
        {
            if (!Field(key).StartsWith('[')) return Colors.White;
            var v = Vector(key, 3);
            // VMAT's fourth tint component is commonly zero even on opaque surfaces.
            return new Color(v[0], v[1], v[2], 1);
        }
        float Channel(string key, float fallback) => Field(key).StartsWith('[') ? Vector(key, 1)[0] : fallback;
        Texture2D? Texture(string key)
        {
            var path = Field(key).Replace('\\', '/');
            if (path.Length == 0 || path.StartsWith('[')) return null;
            var texture = Relative(path) ? resolveTexture?.Invoke(path) : null;
            if (texture == null) warn?.Invoke($"Unresolved {key} texture {path}");
            return texture;
        }

        var color = Tint("g_vColorTint") * Tint("TextureColor");
        color.A = Math.Clamp(Param("g_flOpacityScale", 1), 0, 1);
        var metallic = Texture("TextureMetalness");
        var normal = Texture("TextureNormal");
        var ao = Texture("TextureAmbientOcclusion");
        var material = new StandardMaterial3D
        {
            AlbedoColor = color,
            AlbedoTexture = Texture("TextureColor"),
            Metallic = Math.Clamp(Channel("TextureMetalness", Param("g_flMetalness", metallic == null ? 0 : 1)), 0, 1),
            MetallicTexture = metallic,
            Roughness = Math.Clamp(Channel("TextureRoughness", Param("g_flRoughness", 1)) * Param("g_flRoughnessScaleFactor", 1), 0, 1),
            RoughnessTexture = Texture("TextureRoughness"),
            NormalEnabled = normal != null,
            NormalTexture = normal,
            NormalScale = Param("g_flNormalScale", 1),
            AOEnabled = ao != null,
            AOTexture = ao,
            Uv1Scale = UV("g_vTexCoordScale", 1),
            Uv1Offset = UV("g_vTexCoordOffset", 0)
        };
        if (Enabled("F_RENDER_BACKFACES")) material.CullMode = BaseMaterial3D.CullModeEnum.Disabled;
        if (Enabled("F_UNLIT")) material.ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded;
        if (Enabled("F_ALPHA_TEST"))
        {
            material.Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor;
            material.AlphaScissorThreshold = Math.Clamp(Param("g_flAlphaTestReference", 0.5f), 0, 1);
        }
        else if (Enabled("F_TRANSLUCENT") || color.A < 1) material.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
        if (Enabled("F_SELF_ILLUM"))
        {
            material.EmissionEnabled = true;
            material.Emission = Tint("g_vSelfIllumTint") * Tint("TextureSelfIllumMask");
            material.EmissionEnergyMultiplier = Math.Max(0, Param("g_flSelfIllumBrightness", Param("g_flSelfIllumScale", 1)));
            material.EmissionTexture = Texture("TextureSelfIllumMask");
            material.EmissionOperator = BaseMaterial3D.EmissionOperatorEnum.Multiply;
        }
        string surface = layer["SystemAttributes"]?.GetString("PhysicsSurfaceProperties") ??
            layer["Attributes"]?.GetString("$surfaceprop") ?? Field("PhysicsSurfaceProperties");
        if (!string.IsNullOrWhiteSpace(surface)) material.SetMeta("sbox_surface", surface.Trim());
        return material;
    }

    /// <summary>Load and cache project-relative text ModelDoc, OBJ, FBX, glTF and GLB static meshes.</summary>
    public Mesh? Resolve(string path)
    {
        path = path.Replace('\\', '/');
        if (!Relative(path)) return null;
        if (cache.TryGetValue(path, out var known)) return known;
        bool obj = path.EndsWith(".obj", StringComparison.OrdinalIgnoreCase);
        bool geometry = path.GetExtension().ToLowerInvariant() is "fbx" or "gltf" or "glb";
        if (!obj && !geometry && !path.EndsWith(".vmdl", StringComparison.OrdinalIgnoreCase)) return null;
        cache[path] = null;
        if (AssetFile(path) is not { } local) return null;
        using var file = Godot.FileAccess.Open(local, Godot.FileAccess.ModeFlags.Read);
        if (file == null) return null;
        try
        {
            if (file.GetLength() > 64 * 1024 * 1024) throw new FormatException("Source exceeds 64 MiB");
            if (geometry) return cache[path] = Geometry(path, file.GetBuffer((long)file.GetLength()));
            string text = file.GetAsText();
            return cache[path] = obj ? ModelObj.Parse(text) : Parse(text,
                name => name.GetExtension().ToLowerInvariant() is "obj" or "fbx" or "gltf" or "glb" ? Resolve(name) : null,
                message => Warnings.Add($"{path}: {message}"), ResolveMaterial);
        }
        catch (FormatException e)
        {
            Warnings.Add($"{path}: {e.Message}");
            return null;
        }
    }

    static IEnumerable<JsonObject> Descendants(JsonObject parent)
    {
        if (parent["children"] is not JsonArray children) yield break;
        foreach (var item in children)
        {
            if (item is not JsonObject child) throw new FormatException("Invalid ModelDoc child");
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    static float Number(JsonNode? value, float fallback = 0)
    {
        if (value == null) return fallback;
        if (value is JsonValue v && v.TryGetValue<float>(out float n) && float.IsFinite(n)) return n;
        throw new FormatException("Expected a finite number");
    }

    static Vector3 Triple(JsonNode? value)
    {
        if (value == null) return Vector3.Zero;
        if (value is not JsonArray { Count: 3 } a) throw new FormatException("Expected three coordinates");
        return new(Number(a[0]), Number(a[1]), Number(a[2]));
    }

    static float Positive(float n) => n > 0 ? n : throw new FormatException("Expected a positive dimension");

    /// <summary>Resolve referenced mesh files in Iron axes and metres. Only the first LOD is rendered.</summary>
    public static Mesh? Parse(string text, Func<string, Mesh?>? resolveMesh = null, Action<string>? warn = null,
        Func<string, Material?>? resolveMaterial = null)
    {
        if (ModelReader.Read(text)["rootNode"] is not JsonObject root) throw new FormatException("Missing rootNode");
        HashSet<string>? lod = null;
        foreach (var node in Descendants(root))
        {
            if (node["_class"]?.ToString() != "LODGroup" || node["meshes"] is not JsonArray { Count: > 0 } names) continue;
            lod = new();
            foreach (var name in names) lod.Add(name?.ToString() ?? "");
            break;
        }

        string defaultMaterial = "";
        var remaps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in Descendants(root))
        {
            if (group["_class"]?.ToString() != "DefaultMaterialGroup") continue;
            if (group["use_global_default"]?.ToString() == "true")
                defaultMaterial = group["global_default_material"]?.ToString() ?? "";
            if (group["remaps"] is JsonArray entries)
                foreach (var entry in entries)
                    if (entry is JsonObject remap && remap["from"] is { } from && remap["to"] is { } to)
                        remaps[from.ToString().Replace('\\', '/')] = to.ToString();
            break;
        }

        ArrayMesh? result = null;
        int budget = 1_000_000;
        foreach (var part in Descendants(root))
        {
            string kind = part["_class"]?.ToString() ?? "";
            if (lod != null && !lod.Contains(part["name"]?.ToString() ?? "")) continue;
            int Seg(string key, int fallback = 1) => (int)Math.Clamp(Number(part["segments_" + key], fallback), 1, 256);
            int x = Seg("x"), y = Seg("y"), z = Seg("z");
            Mesh? mesh;
            bool file = kind == "RenderMeshFile";
            float scale = 1;
            switch (kind)
            {
                case "RenderPrimitiveBox":
                    Vector3 d = Triple(part["dimensions"]);
                    budget -= 2 * (x * y + x * z + y * z);
                    mesh = new BoxMesh
                    {
                        Size = new Vector3(Positive(d.Y), Positive(d.Z), Positive(d.X)) * Unit,
                        SubdivideWidth = y - 1, SubdivideHeight = z - 1, SubdivideDepth = x - 1
                    };
                    break;
                case "RenderPrimitivePlane":
                    budget -= x * y;
                    mesh = new PlaneMesh
                    {
                        Size = new Vector2(Positive(Number(part["height"])), Positive(Number(part["width"]))) * Unit,
                        SubdivideWidth = y - 1, SubdivideDepth = x - 1
                    };
                    break;
                case "RenderPrimitiveSphere":
                    float radius = Positive(Number(part["radius"])) * Unit;
                    int u = Math.Max(4, Seg("u", 32)), v = Math.Max(3, Seg("v", 16));
                    budget -= u * v;
                    mesh = new SphereMesh { Radius = radius, Height = radius * 2, RadialSegments = u, Rings = v - 1 };
                    break;
                case "RenderMeshFile":
                    string name = (part["filename"]?.ToString() ?? "").Replace('\\', '/');
                    mesh = Relative(name) ? resolveMesh?.Invoke(name) : null;
                    if (mesh == null)
                    {
                        warn?.Invoke($"Unresolved mesh {name}");
                        continue;
                    }
                    scale = Positive(Number(part["import_scale"], 1));
                    break;
                default:
                    continue;
            }
            if (budget < 0) throw new FormatException("ModelDoc primitive limit exceeded");
            if (mesh is PrimitiveMesh primitive && !file)
                primitive.FlipFaces = part["invert"]?.ToString() == "true";
            Vector3 p = Triple(part[file ? "import_translation" : "origin"]);
            Vector3 a = Triple(part[file ? "import_rotation" : "angles"]) * (Mathf.Pi / 180);
            Basis basis = new Basis(Vector3.Up, a.Y) * new Basis(Vector3.Left, a.X) * new Basis(Vector3.Forward, a.Z);
            var transform = new Transform3D(basis.Scaled(Vector3.One * scale), new Vector3(-p.Y, p.Z, -p.X) * Unit);
            result ??= new ArrayMesh();
            Func<int, bool>? include = file ? ImportFilter(part, mesh) : null;
            for (int i = 0; i < mesh.GetSurfaceCount(); i++)
            {
                if (include != null && !include(i)) continue;
                int index = result.GetSurfaceCount();
                if (index >= 256) throw new FormatException("Too many model surfaces");
                using var tool = new SurfaceTool();
                tool.AppendFrom(mesh, i, transform);
                tool.Commit(result);
                if (result.GetSurfaceCount() != index + 1) throw new FormatException("Invalid model surface");
                var original = mesh.SurfaceGetMaterial(i);
                var material = original;
                if (resolveMaterial != null)
                {
                    string key = (part["material_name"]?.ToString() ?? original?.ResourceName ?? "").Replace('\\', '/');
                    string alias = key.EndsWith(".vmat", StringComparison.OrdinalIgnoreCase) ? key : key + ".vmat";
                    string fallback = file && original != null && !key.Contains('.') ? "" : key;
                    string path = remaps.GetValueOrDefault(key, remaps.GetValueOrDefault(alias,
                        defaultMaterial.Length > 0 ? defaultMaterial : fallback)).Replace('\\', '/');
                    if (path.Length > 0)
                    {
                        var resolved = Relative(path) ? resolveMaterial(path) : null;
                        if (resolved == null) warn?.Invoke($"Unresolved material {path}");
                        else material = resolved;
                    }
                }
                result.SurfaceSetMaterial(index, material);
            }
        }
        if (result == null || result.GetSurfaceCount() == 0) return null;
        foreach (var part in Descendants(root))
        {
            if (part["game_class"]?.ToString() != "prop_data" || part["game_keys"] is not JsonObject keys) continue;
            result.SetMeta("sbox_prop_health", Number(keys["health"]));
            result.SetMeta("sbox_flammable", keys["flammable"]?.ToString() == "true");
            result.SetMeta("sbox_explosive", keys["explosive"]?.ToString() == "true");
            result.SetMeta("sbox_explosive_damage", Number(keys["explosive_damage"]));
            result.SetMeta("sbox_explosive_radius", Number(keys["explosive_radius"]) * Unit);
            result.SetMeta("sbox_explosive_force", Number(keys["explosive_force"]));
            break;
        }
        return result;
    }
}

/// <summary>Read Wavefront geometry without opening material libraries or external assets.</summary>
internal static class ModelObj
{
    private readonly record struct Corner(int Position, int Uv, int Normal);

    internal static Mesh Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new FormatException("Empty OBJ");
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uv = new List<Vector2>();
        var vertices = new List<Vector3>();
        var outNormals = new List<Vector3>();
        var outUv = new List<Vector2>();
        int lineNumber = 0;

        FormatException Error(string detail) => new($"OBJ line {lineNumber}: {detail}");
        float Number(string value) =>
            float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float n) && float.IsFinite(n)
                ? n : throw Error("invalid number");

        int Index(string token, int count)
        {
            if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value == 0)
                throw Error("invalid index");
            int index = value > 0 ? value - 1 : count + value;
            return index >= 0 && index < count ? index : throw Error("index out of range");
        }

        Corner ReadCorner(string token)
        {
            var fields = token.Split('/');
            if (fields.Length > 3 || fields[^1].Length == 0) throw Error("invalid face corner");
            return new Corner(Index(fields[0], positions.Count),
                fields.Length >= 2 && fields[1].Length > 0 ? Index(fields[1], uv.Count) : -1,
                fields.Length == 3 ? Index(fields[2], normals.Count) : -1);
        }

        void Emit(Corner corner, Vector3 normal)
        {
            vertices.Add(positions[corner.Position]);
            outNormals.Add(corner.Normal < 0 ? normal : normals[corner.Normal]);
            outUv.Add(corner.Uv < 0 ? Vector2.Zero : uv[corner.Uv]);
        }

        void Triangle(Corner a, Corner b, Corner c)
        {
            var origin = positions[a.Position];
            var normal = (positions[b.Position] - origin).Cross(positions[c.Position] - origin).Normalized();
            if (!normal.IsNormalized()) throw Error("degenerate triangle");
            // OBJ front faces are counterclockwise. Iron uses clockwise winding.
            Emit(a, normal);
            Emit(c, normal);
            Emit(b, normal);
        }

        using var reader = new System.IO.StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            lineNumber++;
            if (lineNumber == 1) line = line.TrimStart('\uFEFF');
            int comment = line.IndexOf('#');
            if (comment >= 0) line = line[..comment];
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            switch (parts[0])
            {
                case "v":
                case "vn":
                    if (parts.Length < 4) throw Error("expected three coordinates");
                    var point = new Vector3(-Number(parts[2]), Number(parts[3]), -Number(parts[1]));
                    if (parts[0] == "v") positions.Add(point * 0.0254f);
                    else
                    {
                        var normal = point.Normalized();
                        if (!normal.IsNormalized()) throw Error("invalid normal");
                        normals.Add(normal);
                    }
                    break;
                case "vt":
                    if (parts.Length < 2) throw Error("missing texture coordinate");
                    uv.Add(new Vector2(Number(parts[1]), 1 - (parts.Length > 2 ? Number(parts[2]) : 0)));
                    break;
                case "f":
                    if (parts.Length < 4) throw Error("expected three or more corners");
                    var a = ReadCorner(parts[1]);
                    var b = ReadCorner(parts[2]);
                    for (int i = 3; i < parts.Length; i++)
                    {
                        var c = ReadCorner(parts[i]);
                        Triangle(a, b, c);
                        b = c;
                    }
                    break;
            }
        }

        if (vertices.Count == 0) throw new FormatException("OBJ contains no faces");
        using var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = outNormals.ToArray();
        if (uv.Count > 0) arrays[(int)Mesh.ArrayType.TexUV] = outUv.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }
}

// ModelDoc uses text KV3. Type annotations describe the value for the resource
// compiler. The model importer only needs the underlying JSON-compatible data.
internal static class ModelReader
{
    internal static System.Text.Json.Nodes.JsonObject Read(string text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 16 * 1024 * 1024)
            throw new System.FormatException("Empty or oversized ModelDoc.");
        return new Parser(text).Document();
    }

    private sealed class Parser(string source)
    {
        private int offset;
        private int remaining = 500_000;
        private char Current => offset < source.Length ? source[offset] : '\0';
        private System.FormatException Error(string message) => new($"ModelDoc at character {offset}: {message}");

        private bool Take(char c)
        {
            if (Current != c) return false;
            ++offset;
            return true;
        }

        private bool Starts(string token) => source.Length - offset >= token.Length &&
            string.CompareOrdinal(source, offset, token, 0, token.Length) == 0;

        private void Skip()
        {
            while (offset < source.Length)
            {
                if (char.IsWhiteSpace(Current)) { ++offset; continue; }
                if (Starts("//"))
                {
                    while (offset < source.Length && Current is not ('\n' or '\r')) ++offset;
                    continue;
                }
                string end = Starts("/*") ? "*/" : Starts("<!--") ? "-->" : "";
                if (end.Length == 0) break;
                int stop = source.IndexOf(end, offset + (end == "*/" ? 2 : 4), System.StringComparison.Ordinal);
                if (stop < 0) throw Error("Unclosed comment or header.");
                offset = stop + end.Length;
            }
        }

        internal System.Text.Json.Nodes.JsonObject Document()
        {
            Take('\uFEFF');
            Skip();
            if (Current != '{') throw Error("Expected an object.");
            var root = Object(0);
            Skip();
            if (offset != source.Length) throw Error("Trailing input.");
            return root;
        }

        private System.Text.Json.Nodes.JsonObject Object(int depth)
        {
            ++offset;
            var result = new System.Text.Json.Nodes.JsonObject();
            Skip();
            while (!Take('}'))
            {
                string name = Current == '"' ? Quoted() : Token();
                if (result.ContainsKey(name)) throw Error("Duplicate property.");
                Skip();
                if (!Take('=')) throw Error("Expected '='.");
                result.Add(name, Value(depth + 1));
                Skip();
                if (Take(',')) Skip();
            }
            return result;
        }

        private System.Text.Json.Nodes.JsonArray Array(int depth)
        {
            ++offset;
            var result = new System.Text.Json.Nodes.JsonArray();
            Skip();
            while (!Take(']'))
            {
                result.Add(Value(depth + 1));
                Skip();
                if (Take(',')) Skip();
            }
            return result;
        }

        private System.Text.Json.Nodes.JsonNode? Value(int depth)
        {
            if (depth > 96 || --remaining < 0) throw Error("Nesting or value limit exceeded.");
            Skip();
            if (Current == '{') return Object(depth);
            if (Current == '[') return Array(depth);
            if (Current == '"') return Quoted();
            string token = Token();
            Skip();
            if (Take(':'))
            {
                if (!char.IsAsciiLetter(token[0])) throw Error("Invalid type annotation.");
                return Value(depth + 1);
            }
            if (token == "true") return true;
            if (token == "false") return false;
            if (token == "null") return null;
            if (token.StartsWith("0x", System.StringComparison.OrdinalIgnoreCase) &&
                ulong.TryParse(token[2..], System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out ulong hex))
                return System.Text.Json.Nodes.JsonNode.Parse(hex.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (!double.TryParse(token, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double number) || !double.IsFinite(number))
                throw Error("Invalid value.");
            try { return System.Text.Json.Nodes.JsonNode.Parse(token); }
            catch (System.Text.Json.JsonException) { throw Error("Invalid number."); }
        }

        private string Token()
        {
            int start = offset;
            while (char.IsAsciiLetterOrDigit(Current) || Current is '_' or '-' or '+' or '.' or '$') ++offset;
            if (offset == start) throw Error("Expected a name or value.");
            return source[start..offset];
        }

        private string Quoted()
        {
            if (Starts("\"\"\""))
            {
                offset += 3;
                int end = source.IndexOf("\"\"\"", offset, System.StringComparison.Ordinal);
                if (end < 0) throw Error("Unclosed multiline string.");
                string literal = source[offset..end];
                offset = end + 3;
                return literal;
            }
            int start = offset++;
            System.Text.StringBuilder? normalized = null;
            while (offset < source.Length)
            {
                if (Take('"'))
                {
                    var json = normalized == null ? source[start..offset] : normalized.Append(source, start, offset - start).ToString();
                    try { return System.Text.Json.JsonSerializer.Deserialize<string>(json)!; }
                    catch (System.Text.Json.JsonException) { throw Error("Invalid quoted string."); }
                }
                if (Take('\\'))
                {
                    if (offset >= source.Length) break;
                    // KV3 writers escape apostrophes even inside double quotes.
                    if (Current == '\'')
                    {
                        normalized ??= new System.Text.StringBuilder();
                        normalized.Append(source, start, offset - start - 1);
                        start = offset;
                    }
                }
                ++offset;
            }
            throw Error("Unclosed quoted string.");
        }
    }
}
