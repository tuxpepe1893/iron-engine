using System.Text;
using Iron.Mounting;

namespace Iron.Mounting.Tests;

internal static class ModelTests
{
    private const string Cube = """
        # a unit quad and a triangle with two materials
        mtllib scene.mtl
        v 0 0 0
        v 1 0 0
        v 1 1 0
        v 0 1 0
        v 0 0 1
        vt 0 0
        vt 1 0
        vt 1 1
        vt 0 1
        vn 0 0 1
        usemtl red
        f 1/1/1 2/2/1 3/3/1 4/4/1
        usemtl blue
        f 1 2 5
        """;

    private const string Library = """
        newmtl red
        Kd 1 0 0
        d 0.5
        Pm 0.25
        map_Kd -s 1 1 1 textures\red.png
        newmtl blue
        Kd 0 0 1
        """;

    [MountTest]
    public static void ObjReaderMakesOneSurfacePerMaterial()
    {
        var model = ObjModelReader.Read(Cube, name => name == "scene.mtl" ? Library : null, "cube");
        T.Eq("cube", model.Name, "name");
        T.SequenceEq(["red", "blue"], model.Surfaces.Select(s => s.Name), "surfaces in file order");

        var red = model.Surfaces[0];
        T.Eq(4, red.VertexCount, "a quad has 4 vertices");
        T.Eq(6, red.Indices.Length, "a quad is 2 triangles");
        T.Eq(3, model.Surfaces[1].VertexCount, "the triangle");
        T.Eq(3, model.Surfaces[1].Indices.Length, "one triangle");
        T.Eq(3, model.TriangleCount, "total triangles");
        T.Eq(7, model.VertexCount, "vertices are not shared between surfaces");
        T.Check(red.Uvs is { Length: 8 }, "the quad has uvs");
        T.Check(model.Surfaces[1].Uvs is null, "the triangle has none");
        model.Validate();
    }

    [MountTest]
    public static void ObjReaderReadsMaterials()
    {
        var model = ObjModelReader.Read(Cube, name => name == "scene.mtl" ? Library : null);
        var red = model.Surfaces[0].Material!;
        T.Eq("red", red.Name, "material name");
        T.SequenceEq([1f, 0f, 0f, 0.5f], red.AlbedoColor, "color and alpha");
        T.Check(red.Transparent, "alpha below 1 is transparent");
        T.Eq(0.25f, red.Metallic, "metallic");
        T.Eq("textures/red.png", red.AlbedoTexture!, "texture path without options, with / separators");
        T.SequenceEq([0f, 0f, 1f, 1f], model.Surfaces[1].Material!.AlbedoColor, "second material");

        var noLibrary = ObjModelReader.Read(Cube, null);
        T.Eq("red", noLibrary.Surfaces[0].Material!.Name, "a material that cannot be read still has its name");
        T.Check(noLibrary.Surfaces[0].Material!.AlbedoTexture is null, "and no texture");
    }

    [MountTest]
    public static void ObjReaderRewindsTrianglesForGodot()
    {
        // A counter-clockwise triangle seen from +Z (OBJ) must come out clockwise: its front normal points to +Z in Godot.
        var model = ObjModelReader.Read("v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
        var surface = model.Surfaces[0];
        T.SequenceEq([0, 2, 1], surface.Indices, "indices 1 2 3 become 0 2 1");
        T.Check(surface.Normals is { Length: 9 }, "normals are computed when the file has none");
        T.Check(MathF.Abs(surface.Normals![2] - 1f) < 1e-5f && MathF.Abs(surface.Normals[0]) < 1e-5f && MathF.Abs(surface.Normals[1]) < 1e-5f, "the front normal is +Z");
    }

    [MountTest]
    public static void ObjReaderTriangulatesPolygonsAndFlipsV()
    {
        var model = ObjModelReader.Read("v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nv -1 0.5 0\nvt 0 0.25\nvt 1 0.25\nvt 1 1\nvt 0 1\nvt -1 1\nf 1/1 2/2 3/3 4/4 5/5\n");
        var surface = model.Surfaces[0];
        T.Eq(9, surface.Indices.Length, "a pentagon is 3 triangles");
        T.Eq(0.75f, surface.Uvs![1], "v is flipped to the top left origin");
    }

    [MountTest]
    public static void ObjReaderAcceptsNegativeIndicesAndContinuedLines()
    {
        var model = ObjModelReader.Read("v 0 0 0\nv 1 0 0\nv 0 1 0\nf -3 -2 \\\n -1  # a comment\n");
        T.Eq(3, model.Surfaces[0].VertexCount, "three vertices");
        T.SequenceEq([0, 2, 1], model.Surfaces[0].Indices, "relative indices");
    }

    [MountTest]
    public static void ObjReaderSharesVerticesWithTheSameAttributes()
    {
        var model = ObjModelReader.Read("v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nf 1 2 3\nf 1 3 4\n");
        T.Eq(4, model.Surfaces[0].VertexCount, "shared corners are one vertex");
        T.Eq(6, model.Surfaces[0].Indices.Length, "two triangles");
    }

    [MountTest]
    public static void ObjReaderRejectsBrokenFiles()
    {
        T.Throws<InvalidDataException>(() => ObjModelReader.Read("v 0 0 0\n"), "no faces");
        T.Throws<InvalidDataException>(() => ObjModelReader.Read("v 0 0 0\nv 1 0 0\nf 1 2\n"), "a face of two vertices");
        T.Throws<InvalidDataException>(() => ObjModelReader.Read("v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 9\n"), "an index past the vertices");
        T.Throws<InvalidDataException>(() => ObjModelReader.Read("v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 0\n"), "index 0");
        T.Throws<InvalidDataException>(() => ObjModelReader.Read("v 0 0 x\n"), "a bad number");
    }

    [MountTest]
    public static void ObjSniffingTellsObjFromOtherFiles()
    {
        T.Check(ObjModelReader.LooksLikeObj(Encoding.UTF8.GetBytes("# comment\nv 0 0 0\n")), "obj");
        T.Check(ObjModelReader.LooksLikeObj(Encoding.UTF8.GetBytes("mtllib a.mtl\no x\n")), "obj starting with mtllib");
        T.Check(!ObjModelReader.LooksLikeObj("glTF\x02\0\0\0"u8.ToArray()), "glb");
        T.Check(!ObjModelReader.LooksLikeObj("{\"asset\":{}}"u8.ToArray()), "gltf json");
        T.Check(!ObjModelReader.LooksLikeObj([0x89, (byte)'P', (byte)'N', (byte)'G', 0, 0]), "binary");
    }

    [MountTest]
    public static void ModelDataValidationCatchesBadArrays()
    {
        MountMeshSurface Triangle() => new() { Positions = [0, 0, 0, 1, 0, 0, 0, 1, 0] };

        var ok = new MountModelData();
        ok.AddSurface(Triangle());
        ok.Validate();
        T.SequenceEq([0, 1, 2], ok.Surfaces[0].GetTriangleIndices(), "no indices means every three vertices");
        T.Eq(1, ok.TriangleCount, "implicit triangles are counted");

        T.Throws<InvalidDataException>(() => new MountModelData().Validate(), "no surfaces");
        foreach (var (what, surface) in new (string, MountMeshSurface)[]
        {
            ("positions not a multiple of 3", new() { Positions = [0, 0, 0, 1] }),
            ("too few vertices", new() { Positions = [0, 0, 0, 1, 0, 0] }),
            ("normals of the wrong length", new() { Positions = Triangle().Positions, Normals = [0, 0, 1] }),
            ("uvs of the wrong length", new() { Positions = Triangle().Positions, Uvs = [0, 0] }),
            ("colors of the wrong length", new() { Positions = Triangle().Positions, Colors = [1, 1, 1] }),
            ("indices not a multiple of 3", new() { Positions = Triangle().Positions, Indices = [0, 1] }),
            ("an index out of range", new() { Positions = Triangle().Positions, Indices = [0, 1, 3] }),
            ("a negative index", new() { Positions = Triangle().Positions, Indices = [0, 1, -1] }),
        })
        {
            var model = new MountModelData();
            model.AddSurface(surface);
            T.Throws<InvalidDataException>(model.Validate, what);
        }
    }

    [MountTest]
    public static void ComputedNormalsAreSmoothAndUnit()
    {
        // Two triangles of a flat square share an edge: every normal is +Z.
        float[] positions = [0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0];
        var normals = MountMeshSurface.ComputeNormals(positions, [0, 2, 1, 0, 3, 2]);
        for (var v = 0; v < 4; v++)
            T.Check(MathF.Abs(normals[v * 3 + 2] - 1f) < 1e-5f, $"vertex {v} faces +Z");

        var unused = MountMeshSurface.ComputeNormals([0, 0, 0, 0, 0, 0, 0, 0, 0, 5, 5, 5], [0, 1, 2]);
        T.Eq(1f, unused[10], "a vertex no triangle uses gets +Y");
    }
}
