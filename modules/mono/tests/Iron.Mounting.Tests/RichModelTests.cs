using Iron.Mounting;

namespace Iron.Mounting.Tests;

/// <summary>The engine independent data of skinned models, collision, levels of detail, animations and extra material maps.</summary>
internal static class RichModelTests
{
    private static MountSkeletonData TwoBones()
    {
        var skeleton = new MountSkeletonData();
        skeleton.AddBone(new MountBoneData { Name = "root" });
        skeleton.AddBone(new MountBoneData { Name = "arm", Parent = 0 });
        return skeleton;
    }

    private static MountMeshSurface Triangle() => new() { Positions = [0, 0, 0, 1, 0, 0, 0, 1, 0] };

    private static MountModelData Skinned()
    {
        var model = new MountModelData { Skeleton = TwoBones() };
        var surface = Triangle();
        surface.Bones = [0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
        surface.Weights = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
        model.AddSurface(surface);
        return model;
    }

    [MountTest]
    public static void SkinnedModelValidates()
    {
        Skinned().Validate();
    }

    [MountTest]
    public static void BonesNeedWeightsAndASkeleton()
    {
        var model = Skinned();
        model.Surfaces[0].Weights = null;
        T.Throws<InvalidDataException>(model.Validate, "bones without weights");

        model = Skinned();
        model.Surfaces[0].Bones![0] = 2;
        T.Throws<InvalidDataException>(model.Validate, "a bone index outside of the skeleton");

        model = Skinned();
        model.Skeleton = null;
        T.Throws<InvalidDataException>(model.Validate, "bones without a skeleton");

        model = Skinned();
        model.Surfaces[0].Weights = [1, 0, 0, 0];
        T.Throws<InvalidDataException>(model.Validate, "four weights for three vertices");
    }

    [MountTest]
    public static void SkeletonNeedsParentsFirstAndUniqueNames()
    {
        var skeleton = TwoBones();
        skeleton.Bones[0].Parent = 1;
        T.Throws<InvalidDataException>(skeleton.Validate, "a parent after its child");

        skeleton = TwoBones();
        skeleton.Bones[1].Name = "root";
        T.Throws<InvalidDataException>(skeleton.Validate, "a duplicate name");

        skeleton = TwoBones();
        skeleton.Bones[1].Rotation = [0, 0, 1];
        T.Throws<InvalidDataException>(skeleton.Validate, "a rotation with three floats");
        T.Eq(1, TwoBones().IndexOf("arm"), "index of a bone");
    }

    [MountTest]
    public static void CollisionShapesValidate()
    {
        var collision = new MountCollisionData();
        T.Throws<InvalidDataException>(collision.Validate, "no shapes");
        collision.AddShape(MountCollisionShape.Box(1, 2, 3));
        collision.AddShape(MountCollisionShape.ConvexHull([0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1]));
        collision.AddShape(MountCollisionShape.TriangleMesh([0, 0, 0, 1, 0, 0, 0, 1, 0]));
        collision.Validate();
        T.SequenceEq([0, 1, 2], collision.Shapes[2].GetTriangleIndices(), "implicit mesh indices");

        T.Throws<InvalidDataException>(MountCollisionShape.Box(1, 0, 1).Validate, "a flat box");
        T.Throws<InvalidDataException>(MountCollisionShape.ConvexHull([0, 0, 0, 1, 0, 0, 0, 1, 0]).Validate, "a hull of three points");
        T.Throws<InvalidDataException>(MountCollisionShape.TriangleMesh([0, 0, 0, 1, 0, 0, 0, 1, 0], [0, 1, 3]).Validate, "an index outside of the mesh");

        var model = Skinned();
        model.Collision = new MountCollisionData();
        T.Throws<InvalidDataException>(model.Validate, "the model validates its collision");
    }

    [MountTest]
    public static void LodsMustGetFarther()
    {
        var model = Skinned();
        model.Lods.Add(new MountModelLod { Distance = 5 });
        model.Lods[0].Surfaces.Add(Triangle());
        model.Lods.Add(new MountModelLod { Distance = 20 });
        model.Lods[1].Surfaces.Add(Triangle());
        model.Validate();

        model.Lods[1].Distance = 5;
        T.Throws<InvalidDataException>(model.Validate, "equal distances");
        model.Lods[1].Distance = 20;
        model.Lods[1].Surfaces.Clear();
        T.Throws<InvalidDataException>(model.Validate, "a level without surfaces");
        T.Eq(3, model.VertexCount, "the vertex count is the base level's");
    }

    [MountTest]
    public static void AnimationValidatesTracksAndBones()
    {
        var clip = new MountAnimationData { Name = "walk" };
        T.Throws<InvalidDataException>(clip.Validate, "no tracks");
        clip.Tracks.Add(new MountAnimationTrack { Bone = "arm", Kind = MountTrackKind.Rotation, Times = [0, 1], Values = [0, 0, 0, 1, 0, 0, 1, 0] });
        clip.Validate();
        T.Eq(1f, clip.GetLength(), "the length is the last key's time");
        clip.Length = 2;
        T.Eq(2f, clip.GetLength(), "an explicit length");
        clip.Length = 0.5f;
        T.Throws<InvalidDataException>(clip.Validate, "a key after the end");

        clip.Length = 0;
        clip.Tracks[0].Values = [0, 0, 0, 1];
        T.Throws<InvalidDataException>(clip.Validate, "one rotation for two times");
        clip.Tracks[0].Values = [0, 0, 0, 1, 0, 0, 1, 0];
        clip.Tracks[0].Times = [1, 0];
        T.Throws<InvalidDataException>(clip.Validate, "times that go back");

        var model = Skinned();
        model.Animations.Add(new MountAnimationData { Name = "bad" });
        model.Animations[0].Tracks.Add(new MountAnimationTrack { Bone = "tail", Kind = MountTrackKind.Position, Times = [0], Values = [0, 0, 0] });
        T.Throws<InvalidDataException>(model.Validate, "a track for a bone the skeleton lacks");
        model.Animations[0].Tracks[0].Bone = "arm";
        model.Validate();
        var second = new MountAnimationData { Name = "bad" };
        second.Tracks.Add(model.Animations[0].Tracks[0]);
        model.Animations.Add(second);
        T.Throws<InvalidDataException>(model.Validate, "a duplicate clip name");
        model.Animations[1].Name = "a/b";
        T.Throws<InvalidDataException>(model.Validate, "a clip name with a slash");
        model.Animations[1].Name = "";
        T.Throws<InvalidDataException>(model.Validate, "an empty clip name");
        model.Animations.RemoveAt(1);
        model.Skeleton = null;
        model.Surfaces[0].Bones = null;
        model.Surfaces[0].Weights = null;
        T.Throws<InvalidDataException>(model.Validate, "animations without a skeleton");
    }

    [MountTest]
    public static void GraphValidatesStates()
    {
        var graph = new MountAnimationGraphData { Start = "idle" };
        T.Throws<InvalidDataException>(graph.Validate, "no states");
        graph.States.Add(new MountAnimationState { Name = "idle", Clip = "idle" });
        graph.States.Add(new MountAnimationState { Name = "walk", Clip = "walk" });
        graph.Transitions.Add(new MountAnimationTransition { From = "idle", To = "walk" });
        graph.Validate();

        graph.Transitions.Add(new MountAnimationTransition { From = "walk", To = "run" });
        T.Throws<InvalidDataException>(graph.Validate, "a transition to a missing state");
        graph.Transitions.RemoveAt(1);
        graph.Start = "run";
        T.Throws<InvalidDataException>(graph.Validate, "a missing start state");
        graph.Start = "";
        graph.States[0].Name = "Start";
        T.Throws<InvalidDataException>(graph.Validate, "the reserved name Start");
    }

    [MountTest]
    public static void TangentsFollowTheTextureCoordinates()
    {
        // A quad in the XY plane facing +Z, with the image's origin at the top: u grows along +X, v grows down (-Y).
        float[] positions = [0, 0, 0, 1, 0, 0, 1, 2, 0, 0, 2, 0];
        float[] uvs = [0, 1, 1, 1, 1, 0, 0, 0];
        int[] indices = [0, 2, 1, 0, 3, 2];
        var normals = MountMeshSurface.ComputeNormals(positions, indices);
        var tangents = MountMeshSurface.ComputeTangents(positions, normals, uvs, indices);
        T.Eq(16, tangents.Length, "four floats per vertex");
        for (var v = 0; v < 4; v++)
        {
            T.Check(Math.Abs(tangents[v * 4] - 1) < 1e-5f && Math.Abs(tangents[v * 4 + 1]) < 1e-5f && Math.Abs(tangents[v * 4 + 2]) < 1e-5f, $"vertex {v} tangent along +X");
            T.Eq(1f, tangents[v * 4 + 3], $"vertex {v} handedness: cross(normal, tangent) is +Y, up in the image");
        }

        // Mirrored: u grows along -X, so the tangent follows it and the handedness flips.
        var mirrored = MountMeshSurface.ComputeTangents(positions, normals, [1, 1, 0, 1, 0, 0, 1, 0], indices);
        T.Check(mirrored[0] < -0.99f, "the tangent follows u");
        T.Eq(-1f, mirrored[3], "a mirrored map flips the handedness");
    }

    [MountTest]
    public static void TangentsFallBackWithoutTextureArea()
    {
        float[] positions = [0, 0, 0, 1, 0, 0, 0, 1, 0];
        int[] indices = [0, 1, 2];
        var normals = MountMeshSurface.ComputeNormals(positions, indices);
        var tangents = MountMeshSurface.ComputeTangents(positions, normals, new float[6], indices);
        var length = MathF.Sqrt(tangents[0] * tangents[0] + tangents[1] * tangents[1] + tangents[2] * tangents[2]);
        T.Check(Math.Abs(length - 1) < 1e-5f && Math.Abs(tangents[0] * normals[0] + tangents[1] * normals[1] + tangents[2] * normals[2]) < 1e-5f, "a unit tangent perpendicular to the normal");
    }

    [MountTest]
    public static void EmissionIsFromColorOrTexture()
    {
        var material = new MountMaterialData();
        T.Check(!material.Emissive, "black without a texture is not emissive");
        material.EmissionColor = [0, 0.1f, 0];
        T.Check(material.Emissive, "a color");
        material.EmissionColor = [0, 0, 0];
        material.EmissionTexture = "glow.png";
        T.Check(material.Emissive, "a texture");
    }
}
