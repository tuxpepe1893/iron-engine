// Written for Iron Engine. s&box models carry physics hulls, boxes and meshes (Model.Builder); this describes them
// engine independently for MountModelData, and MountMeshBuilder turns them into a StaticBody3D with collision shapes.

namespace Iron.Mounting;

/// <summary>The kind of a <see cref="MountCollisionShape"/>.</summary>
public enum MountCollisionKind
{
    /// <summary>A box of <see cref="MountCollisionShape.Size"/>.</summary>
    Box,

    /// <summary>The convex hull of <see cref="MountCollisionShape.Points"/>.</summary>
    ConvexHull,

    /// <summary>The triangles of <see cref="MountCollisionShape.Positions"/> and <see cref="MountCollisionShape.Indices"/>. Only for static, concave collision.</summary>
    Mesh,
}

/// <summary>One collision shape of a model, placed relative to the model's root.</summary>
public sealed class MountCollisionShape
{
    /// <summary>The kind.</summary>
    public MountCollisionKind Kind { get; set; }

    /// <summary>A name for the shape's node. Optional.</summary>
    public string Name { get; set; } = "";

    /// <summary>The position of the shape's center: x, y, z.</summary>
    public float[] Position { get; set; } = [0f, 0f, 0f];

    /// <summary>The rotation of the shape as a quaternion: x, y, z, w.</summary>
    public float[] Rotation { get; set; } = [0f, 0f, 0f, 1f];

    /// <summary>The full size of a box: x, y, z.</summary>
    public float[] Size { get; set; } = [1f, 1f, 1f];

    /// <summary>The points of a hull, three floats each.</summary>
    public float[] Points { get; set; } = Array.Empty<float>();

    /// <summary>The vertices of a mesh, three floats each.</summary>
    public float[] Positions { get; set; } = Array.Empty<float>();

    /// <summary>The triangles of a mesh, three indices each. Empty means every three vertices are a triangle.</summary>
    public int[] Indices { get; set; } = Array.Empty<int>();

    /// <summary>A box.</summary>
    public static MountCollisionShape Box(float x, float y, float z, float[]? position = null) =>
        new() { Kind = MountCollisionKind.Box, Size = [x, y, z], Position = position ?? [0f, 0f, 0f] };

    /// <summary>A convex hull around points (three floats each).</summary>
    public static MountCollisionShape ConvexHull(float[] points) => new() { Kind = MountCollisionKind.ConvexHull, Points = points };

    /// <summary>A triangle mesh.</summary>
    public static MountCollisionShape TriangleMesh(float[] positions, int[]? indices = null) =>
        new() { Kind = MountCollisionKind.Mesh, Positions = positions, Indices = indices ?? Array.Empty<int>() };

    /// <summary>The mesh's triangle indices, with the implicit ones written out.</summary>
    public int[] GetTriangleIndices()
    {
        if (Indices.Length > 0)
            return Indices;
        var count = Positions.Length / 3 / 3 * 3;
        var result = new int[count];
        for (var i = 0; i < count; i++)
            result[i] = i;
        return result;
    }

    /// <summary>Check the arrays. Throws <see cref="InvalidDataException"/>.</summary>
    public void Validate()
    {
        MountAnimationData.RequireLength(Position, 3, "Position");
        MountAnimationData.RequireLength(Rotation, 4, "Rotation");
        switch (Kind)
        {
            case MountCollisionKind.Box:
                MountAnimationData.RequireLength(Size, 3, "Size");
                if (Size.Any(side => !(side > 0)))
                    throw new InvalidDataException("A box needs a positive size.");
                break;
            case MountCollisionKind.ConvexHull:
                if (Points.Length < 12 || Points.Length % 3 != 0)
                    throw new InvalidDataException($"A hull has {Points.Length} floats, expected at least 4 points (a multiple of 3).");
                break;
            case MountCollisionKind.Mesh:
                if (Positions.Length == 0 || Positions.Length % 3 != 0 || Indices.Length % 3 != 0)
                    throw new InvalidDataException("A collision mesh needs Positions in threes and Indices in threes.");
                if (GetTriangleIndices().Length == 0)
                    throw new InvalidDataException("A collision mesh needs at least one triangle.");
                foreach (var index in Indices)
                {
                    if ((uint)index >= (uint)(Positions.Length / 3))
                        throw new InvalidDataException($"Collision mesh index {index} is outside of the {Positions.Length / 3} vertices.");
                }
                break;
        }
    }
}

/// <summary>The collision of a model: its shapes and the surface they make.</summary>
public sealed class MountCollisionData
{
    /// <summary>The shapes. A body with several is a compound.</summary>
    public List<MountCollisionShape> Shapes { get; } = new();

    /// <summary>How much the surface grips, 0 for ice, 1 for normal friction.</summary>
    public float Friction { get; set; } = 1f;

    /// <summary>How much bounces, 0 for none, 1 for all.</summary>
    public float Bounce { get; set; }

    /// <summary>Add a shape and return it.</summary>
    public MountCollisionShape AddShape(MountCollisionShape shape)
    {
        Shapes.Add(shape);
        return shape;
    }

    /// <summary>Check every shape. Throws <see cref="InvalidDataException"/>.</summary>
    public void Validate()
    {
        if (Shapes.Count == 0)
            throw new InvalidDataException("Collision needs at least one shape.");
        for (var i = 0; i < Shapes.Count; i++)
        {
            try { Shapes[i].Validate(); }
            catch (InvalidDataException e) { throw new InvalidDataException($"Collision shape {i}: {e.Message}", e); }
        }
    }
}
