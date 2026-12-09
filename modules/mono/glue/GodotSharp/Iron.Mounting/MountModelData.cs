// Written for Iron Engine. s&box mounts build a Model from vertices, indices and materials in code (Model.Builder in
// Sandbox.Engine, which Sandbox.Mounting leaves to the engine); this is the engine independent description a mount
// returns from MountResourceLoader.Load for a ResourceType.Model, and the Godot integration turns it into a mesh.

using System.Globalization;

namespace Iron.Mounting;

/// <summary>
/// The raw geometry of a model: one or more surfaces, each with vertex arrays, triangle indices and a material.
/// Return it from <see cref="MountResourceLoader"/> for a <see cref="ResourceType.Model"/>; <c>ResourceLoader</c> then
/// gives a <c>PackedScene</c> with a <c>MeshInstance3D</c> holding an <c>ArrayMesh</c> (in the Godot build,
/// <c>MountMeshBuilder.ToMesh</c> gives the mesh itself).
/// </summary>
/// <remarks>
/// The data is in Godot's conventions: Y up, right handed, triangles wound clockwise when seen from the front,
/// texture coordinates with the origin at the top left.
/// </remarks>
public sealed class MountModelData
{
    /// <summary>The name of the model, used as the name of its root node. Optional.</summary>
    public string Name { get; set; } = "";

    /// <summary>The surfaces, drawn with one material each.</summary>
    public List<MountMeshSurface> Surfaces { get; } = new();

    /// <summary>Add a surface and return it.</summary>
    public MountMeshSurface AddSurface(MountMeshSurface surface)
    {
        Surfaces.Add(surface);
        return surface;
    }

    /// <summary>The total number of vertices.</summary>
    public int VertexCount => Surfaces.Sum(surface => surface.VertexCount);

    /// <summary>The total number of triangles.</summary>
    public int TriangleCount => Surfaces.Sum(surface => surface.GetTriangleIndices().Length / 3);

    /// <summary>Check every surface. Throws <see cref="InvalidDataException"/> for data that cannot be drawn.</summary>
    public void Validate()
    {
        if (Surfaces.Count == 0)
            throw new InvalidDataException("A model needs at least one surface.");
        for (var i = 0; i < Surfaces.Count; i++)
        {
            try { Surfaces[i].Validate(); }
            catch (InvalidDataException e) { throw new InvalidDataException($"Surface {i}: {e.Message}", e); }
        }
    }
}

/// <summary>One drawable part of a model: triangles that share a material.</summary>
public sealed class MountMeshSurface
{
    /// <summary>A name for the surface (the material's name for a surface read from an OBJ file). Optional.</summary>
    public string Name { get; set; } = "";

    /// <summary>Vertex positions, three floats (x, y, z) per vertex.</summary>
    public float[] Positions { get; set; } = Array.Empty<float>();

    /// <summary>Vertex normals, three floats per vertex, or null to have them computed from the triangles.</summary>
    public float[]? Normals { get; set; }

    /// <summary>Texture coordinates, two floats (u, v) per vertex, or null.</summary>
    public float[]? Uvs { get; set; }

    /// <summary>Vertex colors, four floats (r, g, b, a) per vertex, or null.</summary>
    public float[]? Colors { get; set; }

    /// <summary>Triangle indices, three per triangle, clockwise seen from the front. Empty means every three vertices are a triangle.</summary>
    public int[] Indices { get; set; } = Array.Empty<int>();

    /// <summary>The material, or null for the engine's default.</summary>
    public MountMaterialData? Material { get; set; }

    /// <summary>The number of vertices.</summary>
    public int VertexCount => Positions.Length / 3;

    /// <summary>The triangle indices, with the implicit ones (an empty <see cref="Indices"/>) written out.</summary>
    public int[] GetTriangleIndices()
    {
        if (Indices.Length > 0)
            return Indices;
        var count = VertexCount / 3 * 3;
        var result = new int[count];
        for (var i = 0; i < count; i++)
            result[i] = i;
        return result;
    }

    /// <summary>Check the array lengths and indices. Throws <see cref="InvalidDataException"/>.</summary>
    public void Validate()
    {
        if (Positions.Length == 0 || Positions.Length % 3 != 0)
            throw new InvalidDataException($"Positions has {Positions.Length} floats, expected a non-empty multiple of 3.");
        var vertices = VertexCount;
        if (Normals is not null && Normals.Length != vertices * 3)
            throw new InvalidDataException($"Normals has {Normals.Length} floats, expected {vertices * 3}.");
        if (Uvs is not null && Uvs.Length != vertices * 2)
            throw new InvalidDataException($"Uvs has {Uvs.Length} floats, expected {vertices * 2}.");
        if (Colors is not null && Colors.Length != vertices * 4)
            throw new InvalidDataException($"Colors has {Colors.Length} floats, expected {vertices * 4}.");
        if (Indices.Length % 3 != 0)
            throw new InvalidDataException($"Indices has {Indices.Length} entries, expected a multiple of 3.");
        if (Indices.Length == 0 && vertices < 3)
            throw new InvalidDataException("A surface needs at least one triangle.");
        foreach (var index in Indices)
        {
            if ((uint)index >= (uint)vertices)
                throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"Index {index} is outside of the {vertices} vertices."));
        }
    }

    /// <summary>
    /// Smooth vertex normals from the triangles: every vertex gets the normalized sum of the normals of the triangles
    /// that use it. Vertices that no triangle uses get +Y.
    /// </summary>
    public static float[] ComputeNormals(float[] positions, int[] triangleIndices)
    {
        var normals = new float[positions.Length];
        for (var t = 0; t + 2 < triangleIndices.Length; t += 3)
        {
            int a = triangleIndices[t] * 3, b = triangleIndices[t + 1] * 3, c = triangleIndices[t + 2] * 3;
            float abx = positions[b] - positions[a], aby = positions[b + 1] - positions[a + 1], abz = positions[b + 2] - positions[a + 2];
            float acx = positions[c] - positions[a], acy = positions[c + 1] - positions[a + 1], acz = positions[c + 2] - positions[a + 2];
            // Triangles are clockwise from the front, so the front normal is ac x ab (the counter-clockwise rule reversed).
            float nx = acy * abz - acz * aby, ny = acz * abx - acx * abz, nz = acx * aby - acy * abx;
            Accumulate(normals, a, nx, ny, nz);
            Accumulate(normals, b, nx, ny, nz);
            Accumulate(normals, c, nx, ny, nz);
        }

        for (var v = 0; v + 2 < normals.Length; v += 3)
        {
            var length = MathF.Sqrt(normals[v] * normals[v] + normals[v + 1] * normals[v + 1] + normals[v + 2] * normals[v + 2]);
            if (length < 1e-12f)
            {
                normals[v] = 0;
                normals[v + 1] = 1;
                normals[v + 2] = 0;
            }
            else
            {
                normals[v] /= length;
                normals[v + 1] /= length;
                normals[v + 2] /= length;
            }
        }
        return normals;
    }

    private static void Accumulate(float[] normals, int offset, float x, float y, float z)
    {
        normals[offset] += x;
        normals[offset + 1] += y;
        normals[offset + 2] += z;
    }
}

/// <summary>A simple surface material: a color, an optional texture, and PBR scalars.</summary>
public sealed class MountMaterialData
{
    /// <summary>The material's name.</summary>
    public string Name { get; set; } = "";

    /// <summary>Base color, red, green, blue and alpha in 0..1.</summary>
    public float[] AlbedoColor { get; set; } = [1f, 1f, 1f, 1f];

    /// <summary>
    /// The base color texture: a <c>mount://</c> path, or a path relative to the model in its mount (resolved against the
    /// model's own path), or null.
    /// </summary>
    public string? AlbedoTexture { get; set; }

    /// <summary>0 for a dielectric, 1 for a metal.</summary>
    public float Metallic { get; set; }

    /// <summary>0 for a mirror, 1 for a rough surface.</summary>
    public float Roughness { get; set; } = 1f;

    /// <summary>Whether alpha less than one blends.</summary>
    public bool Transparent => AlbedoColor.Length > 3 && AlbedoColor[3] < 1f;
}
