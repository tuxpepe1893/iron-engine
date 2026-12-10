// Iron Engine, MIT License.

using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Iron.HotReload.Compiler;

/// <summary>Turns a project file into a <see cref="ProjectModel"/>. The service calls it once, then only when the inputs change.</summary>
public interface IProjectEvaluator
{
    public Task<ProjectModel> EvaluateAsync(string projectPath, CancellationToken cancellationToken);
}

public enum RestoreMode
{
    /// <summary>Restore only if the first evaluation reports a missing assets file.</summary>
    IfNeeded,
    Always,
    Never,
}

/// <summary>
/// Evaluates a csproj with one <c>dotnet msbuild</c> invocation (targets that resolve references and generate the assembly-info and
/// editorconfig inputs, without running the compiler). This is the only place the service ever spawns a process.
/// </summary>
public sealed class MSBuildProjectEvaluator : IProjectEvaluator
{
    private static readonly string[] Properties =
    {
        "DefineConstants", "LangVersion", "Nullable", "AllowUnsafeBlocks", "AssemblyName", "TargetFramework", "OutputType",
        "WarningLevel", "NoWarn", "WarningsAsErrors", "TreatWarningsAsErrors", "CheckForOverflowUnderflow", "GenerateDocumentationFile",
        "ProjectAssetsFile", "MSBuildAllProjects", "Optimize", "RootNamespace", "TargetPath",
    };

    private const string Targets = "ResolveReferences;GenerateAssemblyInfo;GenerateTargetFrameworkMonikerAttribute;GenerateMSBuildEditorConfigFile;PrepareResources";
    private const string Items = "Compile,ReferencePath,Analyzer,AdditionalFiles,EditorConfigFiles,ProjectReference,EmbeddedResource";

    public string Configuration { get; init; } = "Debug";
    public RestoreMode Restore { get; init; } = RestoreMode.IfNeeded;
    public string DotNetPath { get; init; } = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet";
    public IReadOnlyDictionary<string, string> GlobalProperties { get; init; } = new Dictionary<string, string>();
    /// <summary>Environment variables set for the msbuild process (for example NUGET_PACKAGES).</summary>
    public IReadOnlyDictionary<string, string> EnvironmentVariables { get; init; } = new Dictionary<string, string>();

    /// <summary>Number of MSBuild evaluations started by this instance (used by tests to prove edits never spawn processes).</summary>
    public int EvaluationCount => _count;
    private int _count;

    public async Task<ProjectModel> EvaluateAsync(string projectPath, CancellationToken cancellationToken)
    {
        projectPath = Path.GetFullPath(projectPath);
        Interlocked.Increment(ref _count);
        var restore = Restore == RestoreMode.Always;
        for (var attempt = 0; ; attempt++)
        {
            var (code, output, error) = await Run(projectPath, restore, cancellationToken).ConfigureAwait(false);
            if (code != 0)
            {
                if (!restore && Restore == RestoreMode.IfNeeded && (output + error).Contains("NETSDK1004", StringComparison.Ordinal) ||
                    !restore && Restore == RestoreMode.IfNeeded && (output + error).Contains("project.assets.json", StringComparison.Ordinal))
                {
                    restore = true;
                    continue;
                }
                throw new InvalidOperationException($"dotnet msbuild failed for {projectPath} (exit {code}):\n{(output + error).Trim()}");
            }
            return Parse(projectPath, output);
        }
    }

    private async Task<(int, string, string)> Run(string projectPath, bool restore, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(DotNetPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(projectPath)!,
        };
        start.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment.Remove("DOTNET_MODIFIABLE_ASSEMBLIES"); // only the game process is editable, never its build tools
        foreach (var (key, value) in EnvironmentVariables) start.Environment[key] = value;
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        foreach (var argument in new[] { "msbuild", projectPath, "-nologo", "-nodeReuse:false", "-verbosity:quiet", "-t:" + Targets })
            start.ArgumentList.Add(argument);
        if (restore) start.ArgumentList.Add("-restore");
        start.ArgumentList.Add("-p:Configuration=" + Configuration);
        start.ArgumentList.Add("-p:BuildProjectReferences=false");
        foreach (var (key, value) in GlobalProperties) start.ArgumentList.Add($"-p:{key}={value}");
        start.ArgumentList.Add("-getItem:" + Items);
        start.ArgumentList.Add("-getProperty:" + string.Join(',', Properties));
        using var process = Process.Start(start) ?? throw new InvalidOperationException("could not start " + DotNetPath);
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        try { await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
        return (process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
    }

    internal static ProjectModel Parse(string projectPath, string json)
    {
        var start = json.IndexOf('{');
        if (start < 0) throw new InvalidOperationException("dotnet msbuild produced no JSON for " + projectPath);
        using var document = JsonDocument.Parse(json[start..]);
        var root = document.RootElement;
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("Properties", out var props))
            foreach (var property in props.EnumerateObject()) properties[property.Name] = property.Value.GetString() ?? "";
        var items = root.TryGetProperty("Items", out var it) ? it : default;

        IEnumerable<JsonElement> Entries(string name) =>
            items.ValueKind == JsonValueKind.Object && items.TryGetProperty(name, out var list) ? list.EnumerateArray() : Enumerable.Empty<JsonElement>();

        string? Meta(JsonElement item, string key) => item.TryGetProperty(key, out var v) ? v.GetString() : null;

        List<string> Paths(string name)
        {
            var result = new List<string>();
            if (items.ValueKind != JsonValueKind.Object || !items.TryGetProperty(name, out var list)) return result;
            foreach (var item in list.EnumerateArray())
            {
                var full = item.TryGetProperty("FullPath", out var f) ? f.GetString() : item.GetProperty("Identity").GetString();
                if (!string.IsNullOrEmpty(full)) result.Add(full);
            }
            return result;
        }

        var assemblyName = properties.GetValueOrDefault("AssemblyName") is { Length: > 0 } name ? name : Path.GetFileNameWithoutExtension(projectPath);
        var inputs = new List<string> { projectPath };
        if (properties.GetValueOrDefault("ProjectAssetsFile") is { Length: > 0 } assets) inputs.Add(assets);
        if (properties.GetValueOrDefault("MSBuildAllProjects") is { Length: > 0 } all)
            inputs.AddRange(all.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        inputs.AddRange(DiscoverInputs(Path.GetDirectoryName(projectPath)!));

        // A resx is embedded as the .resources file MSBuild generated from it (PrepareResources ran); every other file is embedded as is.
        var directory = Path.GetDirectoryName(projectPath)!;
        var resources = new List<ProjectResource>();
        foreach (var item in Entries("EmbeddedResource"))
        {
            if (Meta(item, "WithCulture") == "true") continue; // satellite assemblies are not part of the project assembly
            var source = Meta(item, "FullPath") ?? "";
            var manifest = Meta(item, "ManifestResourceName") ?? "";
            if (source.Length == 0 || manifest.Length == 0) continue;
            inputs.Add(source);
            if (Meta(item, "Type") == "Resx" && Meta(item, "OutputResource") is { Length: > 0 } output)
                resources.Add(new ProjectResource(manifest + ".resources", Path.GetFullPath(Path.Combine(directory, output))));
            else resources.Add(new ProjectResource(Meta(item, "LogicalName") is { Length: > 0 } logical ? logical : manifest, source));
        }
        var references = new List<string>();
        foreach (var item in Entries("ProjectReference"))
        {
            if (Meta(item, "ReferenceOutputAssembly") == "false" || Meta(item, "FullPath") is not { Length: > 0 } full) continue;
            references.Add(full);
        }
        return ProjectModel.Create(projectPath, assemblyName, Paths("Compile"), Paths("ReferencePath"), properties,
            Paths("Analyzer"), Paths("AdditionalFiles"), Paths("EditorConfigFiles"), inputs.Distinct(StringComparer.Ordinal),
            projectReferences: references, resources: resources.DistinctBy(r => r.Name, StringComparer.Ordinal));
    }

    /// <summary>Well-known files that change evaluation: Directory.Build.*, Directory.Packages.props, global.json, nuget.config, props/targets next to the project.</summary>
    internal static IEnumerable<string> DiscoverInputs(string projectDirectory)
    {
        var names = new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "global.json", "nuget.config", "NuGet.Config", ".editorconfig" };
        for (var directory = new DirectoryInfo(projectDirectory); directory is not null; directory = directory.Parent)
            foreach (var name in names)
            {
                var candidate = Path.Combine(directory.FullName, name);
                if (File.Exists(candidate)) yield return candidate;
            }
        foreach (var pattern in new[] { "*.props", "*.targets" })
            foreach (var file in Directory.EnumerateFiles(projectDirectory, pattern, SearchOption.TopDirectoryOnly))
                yield return file;
    }
}

/// <summary>An evaluator that returns a model supplied by the caller. Used by tests and by hosts that already know their inputs.</summary>
public sealed class StaticProjectEvaluator : IProjectEvaluator
{
    private readonly Func<ProjectModel> _factory;
    public int EvaluationCount => _count;
    private int _count;

    public StaticProjectEvaluator(Func<ProjectModel> factory) => _factory = factory;

    public Task<ProjectModel> EvaluateAsync(string projectPath, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _count);
        return Task.FromResult(_factory());
    }
}
