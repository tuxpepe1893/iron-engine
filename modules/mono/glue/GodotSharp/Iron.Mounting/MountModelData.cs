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

    /// <summary>The bones the surfaces' <see cref="MountMeshSurface.Bones"/> index, or null for a model that is not skinned.</summary>
    public MountSkeletonData? Skeleton { get; set; }

    /// <summary>
    /// The collision, or null for none. It is left out when the resource has <see cref="ResourceFlags.Effect"/>: an effect is not solid.
    /// </summary>
    public MountCollisionData? Collision { get; set; }

    /// <summary>
    /// Cheaper versions of <see cref="Surfaces"/> for when the model is far away, nearest first. Level 0 is <see cref="Surfaces"/>
    /// itself, shown until the first entry's <see cref="MountModelLod.Distance"/>.
    /// </summary>
    public List<MountModelLod> Lods { get; } = new();

    /// <summary>Clips for the model's skeleton. They are played by an <c>AnimationPlayer</c> of the model.</summary>
    public List<MountAnimationData> Animations { get; } = new();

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

        Skeleton?.Validate();
        Collision?.Validate();
        if (Animations.Count > 0 && Skeleton is null)
            throw new InvalidDataException("Animations need a Skeleton to animate.");
        var names = new HashSet<string>();
        foreach (var animation in Animations)
        {
            // The names an AnimationLibrary accepts: unique, and without '/', ':', ',' or '['.
            if (animation.Name.Length == 0 || animation.Name.IndexOfAny(new[] { '/', ':', ',', '[' }) >= 0 || !names.Add(animation.Name))
                throw new InvalidDataException($"The animation name '{animation.Name}' is empty, duplicated or has one of / : , [.");
            animation.Validate();
            foreach (var track in animation.Tracks.Where(track => Skeleton!.IndexOf(track.Bone) < 0))
                throw new InvalidDataException($"Animation '{animation.Name}' animates the bone '{track.Bone}', which the skeleton does not have.");
        }

        var previous = 0f;
        for (var i = 0; i < Lods.Count; i++)
        {
            if (!(Lods[i].Distance > previous))
                throw new InvalidDataException($"Lod {i + 1} must switch in farther than the one before ({Lods[i].Distance} after {previous}).");
            previous = Lods[i].Distance;
            if (Lods[i].Surfaces.Count == 0)
                throw new InvalidDataException($"Lod {i + 1} needs at least one surface.");
            foreach (var surface in Lods[i].Surfaces)
            {
                try { surface.Validate(); }
                catch (InvalidDataException e) { throw new InvalidDataException($"Lod {i + 1}: {e.Message}", e); }
            }
        }

        foreach (var surface in Surfaces.Concat(Lods.SelectMany(lod => lod.Surfaces)))
        {
            if (surface.Bones is not null && (Skeleton is null || surface.Bones.Any(bone => (uint)bone >= (uint)Skeleton.Bones.Count)))
                throw new InvalidDataException("A surface has bone indices but the model has no skeleton, or an index is outside of it.");
        }
    }
}

/// <summary>A cheaper version of a model's surfaces, drawn from <see cref="Distance"/> until the next level takes over.</summary>
public sealed class MountModelLod
{
    /// <summary>The distance in meters from which this level is drawn instead of the one before. Increasing from level to level.</summary>
    public float Distance { get; set; }

    /// <summary>The surfaces of this level.</summary>
    public List<MountMeshSurface> Surfaces { get; } = new();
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

    /// <summary>
    /// The bones that move each vertex: four indices into <see cref="MountModelData.Skeleton"/> per vertex, or null. Pair it with
    /// <see cref="Weights"/>; unused influences have weight 0.
    /// </summary>
    public int[]? Bones { get; set; }

    /// <summary>How much each of a vertex's four <see cref="Bones"/> moves it: four weights per vertex, adding up to 1, or null.</summary>
    public float[]? Weights { get; set; }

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
        if ((Bones is null) != (Weights is null))
            throw new InvalidDataException("Bones and Weights go together.");
        if (Bones is not null && Bones.Length != vertices * 4)
            throw new InvalidDataException($"Bones has {Bones.Length} entries, expected {vertices * 4}.");
        if (Weights is not null && Weights.Length != vertices * 4)
            throw new InvalidDataException($"Weights has {Weights.Length} floats, expected {vertices * 4}.");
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

    /// <summary>
    /// Tangents for a normal map, four floats (x, y, z and the handedness w) per vertex, from the texture coordinates. The tangent
    /// points along increasing u; w is chosen so that <c>cross(normal, tangent) * w</c> points up in the image, as in glTF.
    /// </summary>
    public static float[] ComputeTangents(float[] positions, float[] normals, float[] uvs, int[] triangleIndices)
    {
        var vertices = positions.Length / 3;
        var tangent = new float[vertices * 3];
        var bitangent = new float[vertices * 3];
        for (var t = 0; t + 2 < triangleIndices.Length; t += 3)
        {
            int a = triangleIndices[t], b = triangleIndices[t + 1], c = triangleIndices[t + 2];
            float du1 = uvs[b * 2] - uvs[a * 2], dv1 = uvs[b * 2 + 1] - uvs[a * 2 + 1];
            float du2 = uvs[c * 2] - uvs[a * 2], dv2 = uvs[c * 2 + 1] - uvs[a * 2 + 1];
            var det = du1 * dv2 - du2 * dv1;
            if (MathF.Abs(det) < 1e-20f)
                continue;
            var r = 1f / det;
            for (var axis = 0; axis < 3; axis++)
            {
                float e1 = positions[b * 3 + axis] - positions[a * 3 + axis], e2 = positions[c * 3 + axis] - positions[a * 3 + axis];
                var tx = (e1 * dv2 - e2 * dv1) * r;
                var bx = (e2 * du1 - e1 * du2) * r;
                foreach (var v in new[] { a, b, c })
                {
                    tangent[v * 3 + axis] += tx;
                    bitangent[v * 3 + axis] += bx;
                }
            }
        }

        var result = new float[vertices * 4];
        for (var v = 0; v < vertices; v++)
        {
            float nx = normals[v * 3], ny = normals[v * 3 + 1], nz = normals[v * 3 + 2];
            float tx = tangent[v * 3], ty = tangent[v * 3 + 1], tz = tangent[v * 3 + 2];
            var dot = nx * tx + ny * ty + nz * tz;
            tx -= nx * dot;
            ty -= ny * dot;
            tz -= nz * dot;
            var length = MathF.Sqrt(tx * tx + ty * ty + tz * tz);
            if (length < 1e-12f)
            {
                // No usable texture coordinates here: any tangent perpendicular to the normal.
                (tx, ty, tz) = MathF.Abs(nx) < 0.9f ? (0f, nz, -ny) : (-nz, 0f, nx);
                length = MathF.Sqrt(tx * tx + ty * ty + tz * tz);
            }
            tx /= length;
            ty /= length;
            tz /= length;
            // cross(normal, tangent) against the direction of decreasing v, which is up in an image with its origin at the top.
            float cx = ny * tz - nz * ty, cy = nz * tx - nx * tz, cz = nx * ty - ny * tx;
            var up = -(cx * bitangent[v * 3] + cy * bitangent[v * 3 + 1] + cz * bitangent[v * 3 + 2]);
            result[v * 4] = tx;
            result[v * 4 + 1] = ty;
            result[v * 4 + 2] = tz;
            result[v * 4 + 3] = up < 0 ? -1f : 1f;
        }
        return result;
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

    /// <summary>0 for a dielectric, 1 for a metal. Multiplies <see cref="MetallicTexture"/> when there is one.</summary>
    public float Metallic { get; set; }

    /// <summary>0 for a mirror, 1 for a rough surface. Multiplies <see cref="RoughnessTexture"/> when there is one.</summary>
    public float Roughness { get; set; } = 1f;

    /// <summary>
    /// A tangent space normal map (green up, the glTF and OpenGL convention), as <see cref="AlbedoTexture"/> names a texture, or null.
    /// The builder computes tangents for surfaces that use it, so the surface needs texture coordinates.
    /// </summary>
    public string? NormalTexture { get; set; }

    /// <summary>How strong the normal map is, 1 for as authored.</summary>
    public float NormalScale { get; set; } = 1f;

    /// <summary>Roughness in the red channel of this texture, or null. An image that packs it in another channel has to be unpacked by the mount.</summary>
    public string? RoughnessTexture { get; set; }

    /// <summary>Metallic in the red channel of this texture, or null.</summary>
    public string? MetallicTexture { get; set; }

    /// <summary>Ambient occlusion in the red channel of this texture, or null.</summary>
    public string? AmbientOcclusionTexture { get; set; }

    /// <summary>The light the surface gives off: a color texture, or null.</summary>
    public string? EmissionTexture { get; set; }

    /// <summary>The color of the light the surface gives off, red, green and blue in 0..1. Black is none.</summary>
    public float[] EmissionColor { get; set; } = [0f, 0f, 0f];

    /// <summary>How bright the emission is, 1 for as authored.</summary>
    public float EmissionEnergy { get; set; } = 1f;

    /// <summary>Whether the material gives off light.</summary>
    public bool Emissive => EmissionTexture is not null || EmissionColor.Take(3).Any(channel => channel > 0f);

    /// <summary>Whether alpha less than one blends.</summary>
    public bool Transparent => AlbedoColor.Length > 3 && AlbedoColor[3] < 1f;
}
