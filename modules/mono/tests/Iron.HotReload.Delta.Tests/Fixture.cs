using System.Reflection.Metadata;
using System.Text.Json;
using Iron.HotReload;

namespace Iron.HotReload.Delta.Tests;

/// <summary>Writes a baseline assembly and two deltas for the engine smoke test, which cannot compile anything itself.</summary>
internal static class Fixture
{
    public static int Emit(string directory)
    {
        Directory.CreateDirectory(directory);
        var factory = new DeltaFactory("Smoke", Sources.Counter);
        File.WriteAllBytes(Path.Combine(directory, "Smoke.dll"), factory.Dll);
        File.WriteAllBytes(Path.Combine(directory, "Smoke.pdb"), factory.Pdb);
        var source = Sources.Counter;
        var entries = new List<object>();
        var edits = new[]
        {
            ("public static int Static() => 1;", "public static int Static() => 2;"),
            ("public int Instance() => Field * 2;", "public int Instance() => Field * 3;"),
        };
        for (var i = 0; i < edits.Length; i++)
        {
            source = source.Replace(edits[i].Item1, edits[i].Item2);
            var delta = factory.Edit(source);
            File.WriteAllBytes(Path.Combine(directory, $"{i + 1}.dmeta"), delta.Metadata);
            File.WriteAllBytes(Path.Combine(directory, $"{i + 1}.dil"), delta.IL);
            File.WriteAllBytes(Path.Combine(directory, $"{i + 1}.dpdb"), delta.Pdb);
            entries.Add(new { sequence = delta.Sequence, kind = delta.Edits[0].Kind.ToString(), member = delta.Edits[0].Member, methods = delta.UpdatedMethods, types = delta.UpdatedTypes });
        }
        File.WriteAllText(Path.Combine(directory, "fixture.json"), JsonSerializer.Serialize(new { module = "Smoke.dll", mvid = factory.Mvid.ToString(), deltas = entries }));
        return 0;
    }
}
