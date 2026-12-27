// Run with dotnet run --project modules/mono/editor/GodotTools/GodotTools.Tests
using System.Xml.Linq;
using GodotTools.Build;

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

var root = Directory.CreateTempSubdirectory("iron-nuget-");
try
{
    const string version = "4.8.0-iron.0.2.0";
    string feed = root.CreateSubdirectory("Tools & Packages").FullName;
    string project = root.CreateSubdirectory("Game").FullName;
    string path = Path.Combine(project, "NuGet.Config");
    File.WriteAllText(Path.Combine(feed, "Godot.NET.Sdk.4.8.0.nupkg"), "");
    ProjectNuGetConfig.CreateIfMissing(project, feed, version);
    Check(!File.Exists(path), "A stale SDK must not be selected.");

    File.WriteAllText(Path.Combine(feed, $"Godot.NET.Sdk.{version}.nupkg"), "");
    Parallel.For(0, 8, _ => ProjectNuGetConfig.CreateIfMissing(project, feed, version));
    Check(Directory.GetFiles(project).Length == 1, "Concurrent creation left extra files.");
    var config = XElement.Load(path);
    var sources = config.Element("packageSources")!;
    Check(sources.Elements().First().Name == "clear", "Inherited package sources were not cleared.");
    var feeds = sources.Elements("add").ToDictionary(e => e.Attribute("key")!.Value, e => e.Attribute("value")!.Value);
    Check(feeds["IronEngine"] == feed, "Local feed path did not round trip.");
    Check(feeds["nuget.org"] == "https://api.nuget.org/v3/index.json", "NuGet.org is missing.");
    var mapping = config.Element("packageSourceMapping")!;
    Check(mapping.Elements().First().Name == "clear", "Inherited mappings were not cleared.");
    var patterns = mapping.Elements("packageSource").ToDictionary(e => e.Attribute("key")!.Value,
        e => e.Elements("package").Select(p => p.Attribute("pattern")!.Value).ToHashSet());
    Check(patterns["IronEngine"].SetEquals(["Godot.NET.Sdk", "GodotSharp", "GodotSharpEditor", "Godot.SourceGenerators"]),
        "All four engine packages must resolve locally.");
    Check(patterns["nuget.org"].SetEquals(["*"]), "Other packages must resolve from NuGet.org.");

    foreach (string file in new[] { "NuGet.Config", "nuget.config", "NuGet.config" })
    {
        string existing = root.CreateSubdirectory(Guid.NewGuid().ToString()).FullName;
        string custom = Path.Combine(existing, file);
        File.WriteAllText(custom, "<configuration />");
        ProjectNuGetConfig.CreateIfMissing(existing, feed, version);
        Check(Directory.GetFiles(existing).Length == 1 && File.ReadAllText(custom) == "<configuration />",
            $"Existing {file} must be preserved.");
    }
    Console.WriteLine("IRON_EDITOR_NUGET_PASS");
}
finally
{
    root.Delete(recursive: true);
}
