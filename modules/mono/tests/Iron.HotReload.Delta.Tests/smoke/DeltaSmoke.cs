using Godot;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Text.Json;
using Iron.HotReload;

// Runs inside the engine with C# hot reload on. It reports what the engine-hosted CoreCLR supports and, when
// IRON_DELTA_FIXTURE names a directory written by `Iron.HotReload.Delta.Tests --emit-fixture`, loads that assembly
// into a collectible generation and applies two compiler-made deltas to it with DeltaApplier.
public partial class DeltaSmoke : Node
{
    public override void _Ready()
    {
        var assembly = typeof(DeltaSmoke).Assembly;
        var supported = MetadataUpdater.IsSupported;
        var editable = DeltaPolicy.IsEditable(assembly);
        GD.Print($"IRON_DELTA_SMOKE_SUPPORTED: IsSupported={supported} editable={editable} DOTNET_MODIFIABLE_ASSEMBLIES={System.Environment.GetEnvironmentVariable("DOTNET_MODIFIABLE_ASSEMBLIES")}");
        var ok = supported && editable;
        var fixture = System.Environment.GetEnvironmentVariable("IRON_DELTA_FIXTURE");
        if (ok && fixture != null)
        {
            try { ok = ApplyFixture(fixture); }
            catch (Exception exception) { GD.PrintErr(exception.ToString()); ok = false; }
        }
        GD.Print(ok ? "IRON_DELTA_SMOKE_PASS" : "IRON_DELTA_SMOKE_FAIL");
        GetTree().Quit(ok ? 0 : 1);
    }

    private sealed record Entry(int Sequence, string Kind, string Member, int[] Methods, int[] Types);
    private sealed record Manifest(string Module, string Mvid, Entry[] Deltas);

    private static bool ApplyFixture(string directory)
    {
        var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(Path.Combine(directory, "fixture.json")),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var work = Path.Combine(Path.GetTempPath(), "iron-delta-smoke-" + Guid.NewGuid().ToString("N"));
        var build = Path.Combine(work, "build");
        Directory.CreateDirectory(build);
        foreach (var name in new[] { "Smoke.dll", "Smoke.pdb" }) File.Copy(Path.Combine(directory, name), Path.Combine(build, name));
        var published = GenerationArtifact.Publish(build, Path.Combine(work, "generations"), "Smoke.dll");
        using var generation = Generation.Load(published);
        var type = generation.Entry.GetType("T.Counter")!;
        var applier = new DeltaApplier(generation, new DeltaPolicyOptions());
        applier.Warm();
        int Value() => (int)type.GetMethod("Static")!.Invoke(null, null)!;
        var before = Value();
        var ok = true;
        var delta = manifest.Deltas[0];
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var result = applier.Apply(new ReloadDelta(manifest.Module, Guid.Parse(manifest.Mvid),
            File.ReadAllBytes(Path.Combine(directory, "1.dmeta")), File.ReadAllBytes(Path.Combine(directory, "1.dil")), File.ReadAllBytes(Path.Combine(directory, "1.dpdb")),
            delta.Methods, delta.Types, new[] { new DeltaEdit(Enum.Parse<DeltaEditKind>(delta.Kind), delta.Member) }, delta.Sequence));
        var after = Value();
        var total = timer.Elapsed.TotalMilliseconds;
        GD.Print($"IRON_DELTA_SMOKE_APPLIED: status={result.Status} before={before} after={after} apply={result.ApplyTime.TotalMilliseconds:F2}ms handlers={result.HandlerTime.TotalMilliseconds:F2}ms apply+first call={total:F2}ms {result.Reason}");
        ok &= result.Applied && before == 1 && after == 2;

        // A body edit of an instance method of an object that already exists.
        var instance = Activator.CreateInstance(type)!;
        var second = manifest.Deltas[1];
        var r2 = applier.Apply(new ReloadDelta(manifest.Module, Guid.Parse(manifest.Mvid),
            File.ReadAllBytes(Path.Combine(directory, "2.dmeta")), File.ReadAllBytes(Path.Combine(directory, "2.dil")), File.ReadAllBytes(Path.Combine(directory, "2.dpdb")),
            second.Methods, second.Types, new[] { new DeltaEdit(Enum.Parse<DeltaEditKind>(second.Kind), second.Member) }, second.Sequence));
        var instanceValue = (int)type.GetMethod("Instance")!.Invoke(instance, null)!;
        GD.Print($"IRON_DELTA_SMOKE_APPLIED2: status={r2.Status} instance={instanceValue} apply={r2.ApplyTime.TotalMilliseconds:F2}ms {r2.Reason}");
        ok &= r2.Applied && instanceValue == 30;
        return ok;
    }
}
