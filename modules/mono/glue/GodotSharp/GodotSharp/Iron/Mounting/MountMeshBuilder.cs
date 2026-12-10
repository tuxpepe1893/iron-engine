// Written for Iron Engine. s&box builds a Model from vertices, indices and materials in its engine; this is the Godot
// equivalent for the MountModelData a mount returns, and for OBJ and glTF files.

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Iron.Mounting;

/// <summary>Builds Godot meshes and scenes from <see cref="MountModelData"/>.</summary>
public static class MountMeshBuilder
{
    /// <summary>
    /// An <see cref="ArrayMesh"/> with one surface per <see cref="MountMeshSurface"/> and a <see cref="StandardMaterial3D"/>
    /// for each surface that has a material. Throws <see cref="System.IO.InvalidDataException"/> for data that cannot be drawn.
    /// </summary>
    /// <param name="data">The geometry. Only <see cref="MountModelData.Surfaces"/> is used: the skeleton, collision, levels of detail and animations are added by <see cref="ToNode"/>.</param>
    /// <param name="resolveTexture">Finds the textures of the materials, or null to leave materials untextured.</param>
    public static ArrayMesh ToMesh(MountModelData data, Func<string, Texture2D?>? resolveTexture = null)
    {
        data.Validate();
        return ToMesh(data.Surfaces, resolveTexture);
    }

    private static ArrayMesh ToMesh(List<MountMeshSurface> surfaces, Func<string, Texture2D?>? resolveTexture)
    {
        var mesh = new ArrayMesh();
        foreach (var surface in surfaces)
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
                // A normal map needs tangents, and Godot draws it without them as if there were none.
                if (surface.Material?.NormalTexture is not null)
                    arrays[(int)Mesh.ArrayType.Tangent] = MountMeshSurface.ComputeTangents(surface.Positions, normalValues, uvValues, indices);
            }
            if (surface.Colors is { } colorValues)
            {
                var colors = new Color[vertexCount];
                for (var i = 0; i < vertexCount; i++)
                    colors[i] = new Color(colorValues[i * 4], colorValues[i * 4 + 1], colorValues[i * 4 + 2], colorValues[i * 4 + 3]);
                arrays[(int)Mesh.ArrayType.Color] = colors;
            }
            if (surface.Bones is { } bones && surface.Weights is { } weights)
            {
                arrays[(int)Mesh.ArrayType.Bones] = bones;
                arrays[(int)Mesh.ArrayType.Weights] = weights;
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
        if (Find(data.AlbedoTexture, resolveTexture) is { } albedo)
            material.AlbedoTexture = albedo;
        if (Find(data.NormalTexture, resolveTexture) is { } normal)
        {
            material.NormalEnabled = true;
            material.NormalTexture = normal;
            material.NormalScale = data.NormalScale;
        }
        if (Find(data.RoughnessTexture, resolveTexture) is { } roughness)
            material.RoughnessTexture = roughness;
        if (Find(data.MetallicTexture, resolveTexture) is { } metallic)
            material.MetallicTexture = metallic;
        if (Find(data.AmbientOcclusionTexture, resolveTexture) is { } occlusion)
        {
            material.SetFeature(BaseMaterial3D.Feature.AmbientOcclusion, true);
            material.SetTexture(BaseMaterial3D.TextureParam.AmbientOcclusion, occlusion);
        }
        if (data.Emissive)
        {
            material.EmissionEnabled = true;
            material.Emission = new Color(Component(data.EmissionColor, 0), Component(data.EmissionColor, 1), Component(data.EmissionColor, 2));
            material.EmissionEnergyMultiplier = data.EmissionEnergy;
            if (Find(data.EmissionTexture, resolveTexture) is { } emission)
                material.EmissionTexture = emission;
        }
        return material;
    }

    private static Texture2D? Find(string? path, Func<string, Texture2D?>? resolveTexture) =>
        string.IsNullOrEmpty(path) ? null : resolveTexture?.Invoke(path);

    /// <summary>
    /// The model as nodes: a <see cref="MeshInstance3D"/> named after the model showing <see cref="ToMesh(MountModelData, Func{string, Texture2D?})"/>, with these children when the
    /// data has them: a <c>Skeleton3D</c> (<see cref="MountAnimationBuilder.SkeletonNodeName"/>) that skins the mesh, a <c>StaticBody3D</c>
    /// named <c>Collision</c> with a <c>CollisionShape3D</c> per shape, a <c>MeshInstance3D</c> named <c>Lod1</c>, <c>Lod2</c> and so on per
    /// level of detail, shown by distance (visibility ranges), and an <c>AnimationPlayer</c> with the clips.
    /// </summary>
    /// <param name="data">The model.</param>
    /// <param name="resolveTexture">Finds the textures of the materials, or null to leave materials untextured.</param>
    /// <param name="solid">False leaves the collision out: the resource is an effect (<see cref="ResourceFlags.Effect"/>).</param>
    public static MeshInstance3D ToNode(MountModelData data, Func<string, Texture2D?>? resolveTexture = null, bool solid = true)
    {
        // The meshes first: data that cannot be drawn throws, and the node would be left behind.
        var mesh = ToMesh(data, resolveTexture);
        var lodMeshes = data.Lods.Select(lod => ToMesh(lod.Surfaces, resolveTexture)).ToList();
        var node = new MeshInstance3D { Mesh = mesh };
        node.Name = string.IsNullOrEmpty(data.Name) ? "Model" : data.Name;

        Skin? skin = null;
        if (data.Skeleton is { } skeletonData)
        {
            var skeleton = MountAnimationBuilder.ToSkeleton(skeletonData);
            node.AddChild(skeleton);
            skin = skeleton.CreateSkinFromRestTransforms();
            node.Skeleton = MountAnimationBuilder.SkeletonNodeName;
            node.Skin = skin;
        }

        var previous = node;
        for (var i = 0; i < lodMeshes.Count; i++)
        {
            var distance = data.Lods[i].Distance;
            previous.VisibilityRangeEnd = distance;
            var lod = new MeshInstance3D { Name = $"Lod{i + 1}", Mesh = lodMeshes[i], VisibilityRangeBegin = distance };
            node.AddChild(lod);
            if (skin is not null)
            {
                lod.Skeleton = "../" + MountAnimationBuilder.SkeletonNodeName;
                lod.Skin = skin;
            }
            previous = lod;
        }

        if (solid && data.Collision is { } collision)
            node.AddChild(ToBody(collision));

        if (data.Animations.Count > 0)
        {
            var player = new AnimationPlayer { Name = "AnimationPlayer" };
            node.AddChild(player);
            player.AddAnimationLibrary("", MountAnimationBuilder.ToLibrary(data.Animations));
        }
        return node;
    }

    private static StaticBody3D ToBody(MountCollisionData data)
    {
        var body = new StaticBody3D { Name = "Collision", PhysicsMaterialOverride = new PhysicsMaterial { Friction = data.Friction, Bounce = data.Bounce } };
        for (var i = 0; i < data.Shapes.Count; i++)
        {
            var source = data.Shapes[i];
            Shape3D shape;
            switch (source.Kind)
            {
                case MountCollisionKind.Box:
                    shape = new BoxShape3D { Size = new Vector3(source.Size[0], source.Size[1], source.Size[2]) };
                    break;
                case MountCollisionKind.ConvexHull:
                    shape = new ConvexPolygonShape3D { Points = Vectors(source.Points, source.Points.Length / 3, null) };
                    break;
                default:
                    var indices = source.GetTriangleIndices();
                    shape = new ConcavePolygonShape3D { Data = Vectors(source.Positions, indices.Length, indices) };
                    break;
            }
            var rotation = new Quaternion(source.Rotation[0], source.Rotation[1], source.Rotation[2], source.Rotation[3]).Normalized();
            body.AddChild(new CollisionShape3D
            {
                Name = source.Name.Length > 0 ? source.Name : $"Shape{i}",
                Shape = shape,
                Transform = new Transform3D(new Basis(rotation), new Vector3(source.Position[0], source.Position[1], source.Position[2])),
            });
        }
        return body;
    }

    private static Vector3[] Vectors(float[] values, int count, int[]? indices)
    {
        var result = new Vector3[count];
        for (var i = 0; i < count; i++)
        {
            var v = (indices?[i] ?? i) * 3;
            result[i] = new Vector3(values[v], values[v + 1], values[v + 2]);
        }
        return result;
    }

    private static float Component(float[] color, int index) => index < color.Length ? color[index] : 1f;
}
