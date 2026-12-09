// Written for Iron Engine. s&box builds a Model from vertices, indices and materials in its engine; this is the Godot
// equivalent for the MountModelData a mount returns, and for OBJ and glTF files.

#nullable enable

using System;
using Godot;

namespace Iron.Mounting;

/// <summary>Builds Godot meshes and scenes from <see cref="MountModelData"/>.</summary>
public static class MountMeshBuilder
{
    /// <summary>
    /// An <see cref="ArrayMesh"/> with one surface per <see cref="MountMeshSurface"/> and a <see cref="StandardMaterial3D"/>
    /// for each surface that has a material. Throws <see cref="System.IO.InvalidDataException"/> for data that cannot be drawn.
    /// </summary>
    /// <param name="data">The geometry.</param>
    /// <param name="resolveTexture">Finds the texture of <see cref="MountMaterialData.AlbedoTexture"/>, or null to leave materials untextured.</param>
    public static ArrayMesh ToMesh(MountModelData data, Func<string, Texture2D?>? resolveTexture = null)
    {
        data.Validate();
        var mesh = new ArrayMesh();
        foreach (var surface in data.Surfaces)
        {
            var indices = surface.GetTriangleIndices();
            var vertexCount = surface.VertexCount;

            var positions = new Vector3[vertexCount];
            for (var i = 0; i < vertexCount; i++)
                positions[i] = new Vector3(surface.Positions[i * 3], surface.Positions[i * 3 + 1], surface.Positions[i * 3 + 2]);

            var normalValues = surface.Normals ?? MountMeshSurface.ComputeNormals(surface.Positions, indices);
            var normals = new Vector3[vertexCount];
            for (var i = 0; i < vertexCount; i++)
                normals[i] = new Vector3(normalValues[i * 3], normalValues[i * 3 + 1], normalValues[i * 3 + 2]);

            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = positions;
            arrays[(int)Mesh.ArrayType.Normal] = normals;
            if (surface.Uvs is { } uvValues)
            {
                var uvs = new Vector2[vertexCount];
                for (var i = 0; i < vertexCount; i++)
                    uvs[i] = new Vector2(uvValues[i * 2], uvValues[i * 2 + 1]);
                arrays[(int)Mesh.ArrayType.TexUV] = uvs;
            }
            if (surface.Colors is { } colorValues)
            {
                var colors = new Color[vertexCount];
                for (var i = 0; i < vertexCount; i++)
                    colors[i] = new Color(colorValues[i * 4], colorValues[i * 4 + 1], colorValues[i * 4 + 2], colorValues[i * 4 + 3]);
                arrays[(int)Mesh.ArrayType.Color] = colors;
            }
            arrays[(int)Mesh.ArrayType.Index] = indices;

            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            var index = mesh.GetSurfaceCount() - 1;
            if (!string.IsNullOrEmpty(surface.Name))
                mesh.SurfaceSetName(index, surface.Name);
            if (surface.Material is { } material)
                mesh.SurfaceSetMaterial(index, ToMaterial(material, resolveTexture, surface.Colors is not null));
        }
        return mesh;
    }

    /// <summary>A <see cref="StandardMaterial3D"/> for a <see cref="MountMaterialData"/>.</summary>
    public static StandardMaterial3D ToMaterial(MountMaterialData data, Func<string, Texture2D?>? resolveTexture = null, bool vertexColors = false)
    {
        var color = data.AlbedoColor;
        var material = new StandardMaterial3D
        {
            ResourceName = data.Name,
            AlbedoColor = new Color(Component(color, 0), Component(color, 1), Component(color, 2), Component(color, 3)),
            Metallic = data.Metallic,
            Roughness = data.Roughness,
            VertexColorUseAsAlbedo = vertexColors,
        };
        if (data.Transparent)
            material.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
        if (!string.IsNullOrEmpty(data.AlbedoTexture) && resolveTexture?.Invoke(data.AlbedoTexture) is { } texture)
        {
            material.AlbedoTexture = texture;
        }
        return material;
    }

    /// <summary>A <see cref="MeshInstance3D"/> showing <see cref="ToMesh"/>, named after the model.</summary>
    public static MeshInstance3D ToNode(MountModelData data, Func<string, Texture2D?>? resolveTexture = null)
    {
        // The mesh first: data that cannot be drawn throws, and the node would be left behind.
        var mesh = ToMesh(data, resolveTexture);
        var node = new MeshInstance3D { Mesh = mesh };
        node.Name = string.IsNullOrEmpty(data.Name) ? "Model" : data.Name;
        return node;
    }

    private static float Component(float[] color, int index) => index < color.Length ? color[index] : 1f;
}
