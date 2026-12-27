using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace GodotTools.Build;

internal static class ProjectNuGetConfig
{
    // MSBuild resolves the SDK before reading the project's restore properties.
    // Keep the local engine packages separate from the public Godot packages with the same IDs.
    public static void CreateIfMissing(string projectDirectory, string feed, string sdkVersion)
    {
        if (!File.Exists(Path.Combine(feed, $"Godot.NET.Sdk.{sdkVersion}.nupkg")))
            return;

        if (Directory.EnumerateFiles(projectDirectory).Any(path =>
                string.Equals(Path.GetFileName(path), "NuGet.Config", StringComparison.OrdinalIgnoreCase)))
            return;

        var config = new XElement("configuration",
            new XElement("packageSources",
                new XElement("clear"),
                new XElement("add", new XAttribute("key", "IronEngine"), new XAttribute("value", feed)),
                new XElement("add", new XAttribute("key", "nuget.org"), new XAttribute("value", "https://api.nuget.org/v3/index.json"))),
            new XElement("packageSourceMapping",
                new XElement("clear"),
                new XElement("packageSource", new XAttribute("key", "IronEngine"),
                    new XElement("package", new XAttribute("pattern", "Godot.NET.Sdk")),
                    new XElement("package", new XAttribute("pattern", "GodotSharp")),
                    new XElement("package", new XAttribute("pattern", "GodotSharpEditor")),
                    new XElement("package", new XAttribute("pattern", "Godot.SourceGenerators"))),
                new XElement("packageSource", new XAttribute("key", "nuget.org"),
                    new XElement("package", new XAttribute("pattern", "*")))));

        // Publish a complete config, without replacing a file created by another process.
        string path = Path.Combine(projectDirectory, "NuGet.Config");
        string temporary = Path.Combine(projectDirectory, Path.GetRandomFileName());
        var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write);
        try
        {
            using (stream)
                config.Save(stream);
            File.Move(temporary, path);
        }
        catch (IOException) when (File.Exists(path))
        {
            // Another writer won the race.
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
