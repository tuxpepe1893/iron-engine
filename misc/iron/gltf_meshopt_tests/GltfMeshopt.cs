using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// Imports the fixtures in assets/ (made by generate_assets.py) through GltfDocument and compares what the importer
// decoded: meshopt compression, its filters and KHR_mesh_quantization must give the same mesh as the plain file.
public partial class GltfMeshopt : Node
{
    private int _checks;
    private readonly List<string> _failures = new();

    public override void _Ready()
    {
        try
        {
            Run();
        }
        catch (Exception error)
        {
            _failures.Add("exception: " + error);
        }
        if (_failures.Count > 0)
        {
            foreach (string failure in _failures) GD.PrintErr("IRON_GLTF_MESHOPT_FAIL: " + failure);
            GetTree().Quit(1);
            return;
        }
        GD.Print($"IRON_GLTF_MESHOPT_PASS: {_checks} checks");
        GetTree().Quit();
    }

    private void Check(bool condition, string what)
    {
        _checks++;
        if (!condition) _failures.Add(what);
    }

    private static (Error, GltfState) Load(string name)
    {
        var state = new GltfState();
        var document = new GltfDocument();
        Error error = document.AppendFromFile("res://assets/" + name, state);
        return (error, state);
    }

    private (Godot.Collections.Array[], GltfState) Surfaces(string name)
    {
        (Error error, GltfState state) = Load(name);
        Check(error == Error.Ok, $"{name} imports (got {error})");
        var surfaces = new List<Godot.Collections.Array>();
        foreach (GltfMesh mesh in state.GetMeshes())
        {
            ImporterMesh importer = mesh.Mesh;
            for (int i = 0; i < importer.GetSurfaceCount(); i++) surfaces.Add(importer.GetSurfaceArrays(i));
        }
        return (surfaces.ToArray(), state);
    }

    private void Run()
    {
        (Godot.Collections.Array[] plain, _) = Surfaces("plain.gltf");
        Check(plain.Length == 2, $"plain.gltf has a triangle and a line surface (got {plain.Length})");
        if (plain.Length != 2) return;
        Vector3[] plainVertices = plain[0][(int)Mesh.ArrayType.Vertex].AsVector3Array();
        Check(plainVertices.Length == 441, $"plain.gltf has 441 vertices (got {plainVertices.Length})");
        Check(plain[0][(int)Mesh.ArrayType.Index].AsInt32Array().Length == 2400, "plain.gltf has 800 triangles");
        Check(plain[1][(int)Mesh.ArrayType.Index].AsInt32Array().Length == 40, "plain.gltf has 20 line segments");

        // Lossless meshopt compression, under both extension names, must reproduce the plain mesh bit for bit.
        foreach (string name in new[] { "meshopt.gltf", "meshopt_ext.gltf" })
        {
            (Godot.Collections.Array[] packed, GltfState state) = Surfaces(name);
            Check(packed.Length == 2, $"{name} has two surfaces");
            if (packed.Length != 2) continue;
            CompareExactly(name, plain, packed);
            Check(state.GetBufferViews().Count == 5 && state.GetBufferViews().All(view => view.GetByteLength() > 0),
                $"{name} keeps all five buffer views");
        }

        // KHR_mesh_quantization alone: normalised int16/int8/uint16 attributes decode to the plain floats.
        (Godot.Collections.Array[] quantized, _) = Surfaces("quantized.gltf");
        CompareApprox("quantized.gltf", plain, quantized, 1e-4f, 0.02f, 1e-4f);

        // Meshopt filters: exponential positions, octahedral normals, and YCoCg colours.
        (Godot.Collections.Array[] filtered, _) = Surfaces("meshopt_filters.gltf");
        CompareApprox("meshopt_filters.gltf", plain, filtered, 2e-5f, 0.03f, 0.0f);
        if (filtered.Length == 2)
        {
            Color[] colors = filtered[0][(int)Mesh.ArrayType.Color].AsColorArray();
            Check(colors.Length == 441, "meshopt_filters.gltf has vertex colours");
            for (int i = 0; i < colors.Length && i < 441; i += 7)
            {
                int x = i % 21;
                int y = i / 21;
                float[] expected = { ((x * 6) % 32) * 4, ((y * 6) % 32) * 4, ((x * y) % 32) * 4 };
                float[] actual = { colors[i].R, colors[i].G, colors[i].B };
                for (int c = 0; c < 3; c++)
                {
                    // The filter takes 7-bit YCoCg input and scales it to the full 8-bit range.
                    Check(Math.Abs(actual[c] - expected[c] / 127.0f) <= 0.015f, $"meshopt_filters.gltf colour {i}[{c}] = {actual[c]}, expected about {expected[c] / 127.0f}");
                }
            }
        }

        CheckQuaternions();

        // Broken input must fail the import cleanly instead of crashing or silently importing garbage.
        foreach (string name in new[] { "meshopt_corrupt.gltf", "meshopt_oversized.gltf", "meshopt_overflow.gltf", "unsupported_required.gltf" })
        {
            (Error error, _) = Load(name);
            Check(error != Error.Ok, $"{name} is rejected");
        }
    }

    private void CompareExactly(string name, Godot.Collections.Array[] reference, Godot.Collections.Array[] candidate)
    {
        for (int s = 0; s < reference.Length; s++)
        {
            Check(reference[s][(int)Mesh.ArrayType.Vertex].AsVector3Array().SequenceEqual(candidate[s][(int)Mesh.ArrayType.Vertex].AsVector3Array()), $"{name} surface {s} vertices match");
            Check(reference[s][(int)Mesh.ArrayType.Index].AsInt32Array().SequenceEqual(candidate[s][(int)Mesh.ArrayType.Index].AsInt32Array()), $"{name} surface {s} indices match");
        }
        Check(reference[0][(int)Mesh.ArrayType.Normal].AsVector3Array().SequenceEqual(candidate[0][(int)Mesh.ArrayType.Normal].AsVector3Array()), $"{name} normals match");
        Check(reference[0][(int)Mesh.ArrayType.TexUV].AsVector2Array().SequenceEqual(candidate[0][(int)Mesh.ArrayType.TexUV].AsVector2Array()), $"{name} UVs match");
    }

    private void CompareApprox(string name, Godot.Collections.Array[] reference, Godot.Collections.Array[] candidate, float positionTolerance, float normalTolerance, float uvTolerance)
    {
        if (candidate.Length != 2) { Check(false, $"{name} has two surfaces"); return; }
        Vector3[] expectedVertices = reference[0][(int)Mesh.ArrayType.Vertex].AsVector3Array();
        Vector3[] actualVertices = candidate[0][(int)Mesh.ArrayType.Vertex].AsVector3Array();
        Check(expectedVertices.Length == actualVertices.Length, $"{name} vertex count");
        if (expectedVertices.Length != actualVertices.Length) return;
        float worstPosition = 0, worstNormal = 0, worstUv = 0;
        Vector3[] expectedNormals = reference[0][(int)Mesh.ArrayType.Normal].AsVector3Array();
        Vector3[] actualNormals = candidate[0][(int)Mesh.ArrayType.Normal].AsVector3Array();
        Vector2[] expectedUvs = reference[0][(int)Mesh.ArrayType.TexUV].AsVector2Array();
        Vector2[] actualUvs = candidate[0][(int)Mesh.ArrayType.TexUV].AsVector2Array();
        for (int i = 0; i < expectedVertices.Length; i++)
        {
            worstPosition = Math.Max(worstPosition, expectedVertices[i].DistanceTo(actualVertices[i]));
            worstNormal = Math.Max(worstNormal, expectedNormals[i].DistanceTo(actualNormals[i]));
            worstUv = Math.Max(worstUv, expectedUvs[i].DistanceTo(actualUvs[i]));
        }
        GD.Print($"{name}: worst position error {worstPosition:E2}, normal error {worstNormal:E2}, UV error {worstUv:E2}");
        Check(worstPosition <= positionTolerance, $"{name} positions within {positionTolerance} (worst {worstPosition})");
        Check(worstNormal <= normalTolerance, $"{name} normals within {normalTolerance} (worst {worstNormal})");
        Check(worstUv <= uvTolerance, $"{name} UVs within {uvTolerance} (worst {worstUv})");
        Check(reference[0][(int)Mesh.ArrayType.Index].AsInt32Array().SequenceEqual(candidate[0][(int)Mesh.ArrayType.Index].AsInt32Array()), $"{name} triangle indices match");
        Check(reference[1][(int)Mesh.ArrayType.Index].AsInt32Array().SequenceEqual(candidate[1][(int)Mesh.ArrayType.Index].AsInt32Array()), $"{name} line indices match");
    }

    private void CheckQuaternions()
    {
        var state = new GltfState();
        var document = new GltfDocument();
        Error error = document.AppendFromFile("res://assets/meshopt_quaternion.gltf", state);
        Check(error == Error.Ok, $"meshopt_quaternion.gltf imports (got {error})");
        if (error != Error.Ok) return;
        Quaternion[] expected =
        {
            new Quaternion(0, 0, 0, 1),
            new Quaternion(0.5f, 0.5f, 0.5f, 0.5f),
            new Quaternion(0, 0.7071068f, 0, 0.7071068f),
            new Quaternion(-0.4f, 0.2f, 0.1f, 0.8888194f).Normalized(),
            new Quaternion(0.1f, 0.2f, 0.9f, 0.3741657f).Normalized(),
        };

        // The decoded buffer view holds the five rotations as normalised int16 vec4s.
        GltfBufferView view = state.GetBufferViews()[1];
        byte[] bytes = view.LoadBufferViewData(state);
        Check(bytes.Length == 40, $"the decoded rotation view has 40 bytes (got {bytes.Length})");
        for (int k = 0; k < expected.Length && bytes.Length >= 40; k++)
        {
            float[] actual = new float[4];
            for (int c = 0; c < 4; c++) actual[c] = BitConverter.ToInt16(bytes, k * 8 + c * 2) / 32767.0f;
            var quaternion = new Quaternion(actual[0], actual[1], actual[2], actual[3]);
            Check((quaternion - expected[k]).Length() < 2e-3f, $"decoded rotation {k} is {quaternion}, expected {expected[k]}");
        }

        // The importer resamples animations to 30 Hz, so the track is checked loosely by interpolating at the original key times; the decoded bytes above are the strict check.
        Node root = document.GenerateScene(state);
        AnimationPlayer player = root?.FindChild("AnimationPlayer", true, false) as AnimationPlayer;
        Check(player != null, "meshopt_quaternion.gltf creates an AnimationPlayer");
        if (player == null) { root?.Free(); return; }
        Animation animation = player.GetAnimation(player.GetAnimationList()[0]);
        for (int k = 0; k < expected.Length; k++)
        {
            Quaternion actual = animation.RotationTrackInterpolate(0, k * 0.25);
            Check(Math.Abs(actual.Dot(expected[k])) > 0.99f, $"rotation at {k * 0.25}s is {actual}, expected about {expected[k]}");
        }
        root.Free();
    }
}
