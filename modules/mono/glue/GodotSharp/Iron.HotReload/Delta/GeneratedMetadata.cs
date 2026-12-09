using System.Reflection;

namespace Iron.HotReload;

/// <summary>
/// Two source generators read method bodies: <c>NativeDependenciesGenerator</c> (assembly metadata <c>Iron.NativeDependencies.*</c>, every native class
/// the code uses) and <c>ReloadMetadataGenerator</c> (<see cref="ReloadLambdaOwnerAttribute"/> and <see cref="ReloadStateMachineLayoutAttribute"/> body
/// fingerprints). Edit and Continue deltas skip generators, so once a delta was applied to an assembly that metadata describes the last full build and not the
/// code that runs. This is the single place that answers whether it can still be trusted.
/// <list type="bullet">
/// <item>Export and editor tooling analyse the project on disk with a full MSBuild build (<c>ExportRelease</c>), which always runs the generators; deltas never touch it.</item>
/// <item>A consumer that reads a loaded assembly must use <see cref="ReadNativeDependencies"/>, which reports the list as a lower bound after deltas.</item>
/// <item>The reload fingerprints are not trusted for a method a delta patched (<see cref="DeltaPatches.IsPatched"/>).</item>
/// </list>
/// </summary>
public static class GeneratedMetadata
{
    private const string Prefix = "Iron.NativeDependencies.";

    /// <summary>True when a delta was applied to <paramref name="assembly"/>: body-dependent generated metadata may be out of date.</summary>
    public static bool IsPossiblyStale(Assembly assembly) => DeltaPatches.Epoch(assembly) > 0;

    /// <summary>True when any assembly of this process received a delta.</summary>
    public static bool AnyPossiblyStale => DeltaPatches.AnyApplied;

    /// <summary>
    /// The native dependencies recorded in a loaded assembly. After a delta the list is only what the last full build saw, so
    /// <see cref="NativeDependencies.IsLowerBound"/> is set and the caller must treat the classes as a minimum (keep everything, or rebuild structurally).
    /// </summary>
    public static NativeDependencies ReadNativeDependencies(Assembly assembly)
    {
        var classes = new SortedSet<string>(StringComparer.Ordinal);
        var resources = new SortedSet<string>(StringComparer.Ordinal);
        var unresolved = new SortedSet<string>(StringComparer.Ordinal);
        var supported = false;
        foreach (var attribute in assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
        {
            if (!attribute.Key.StartsWith(Prefix, StringComparison.Ordinal) || attribute.Value == null) continue;
            switch (attribute.Key.Substring(Prefix.Length))
            {
                case "Version": if (attribute.Value == "1") supported = true; else unresolved.Add("Unsupported native dependency manifest version: " + attribute.Value); break;
                case "Class": classes.Add(attribute.Value); break;
                case "Resource": resources.Add(attribute.Value); break;
                case "Unresolved": unresolved.Add(attribute.Value); break;
            }
        }
        if (!supported) unresolved.Add("The assembly has no native dependency manifest");
        return new NativeDependencies(classes, resources, unresolved, IsPossiblyStale(assembly));
    }
}

/// <param name="IsLowerBound">The assembly received deltas after the manifest was generated: classes and resources are a minimum, not the full set.</param>
public sealed record NativeDependencies(IReadOnlySet<string> Classes, IReadOnlySet<string> Resources, IReadOnlySet<string> Unresolved, bool IsLowerBound)
{
    /// <summary>True when the manifest is present, has nothing unresolved and still describes the running code.</summary>
    public bool IsComplete => Unresolved.Count == 0 && !IsLowerBound;
}
