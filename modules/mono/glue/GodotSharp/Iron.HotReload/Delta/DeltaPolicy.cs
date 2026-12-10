using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;

namespace Iron.HotReload;

public enum DebuggerPolicy
{
    /// <summary>Never apply a delta while a debugger is attached; swap instead. A debugger doing its own Edit and Continue owns the module.</summary>
    Refuse,
    /// <summary>Apply anyway. For debuggers that do not patch the module themselves.</summary>
    Allow,
}

public sealed class DeltaPolicyOptions
{
    /// <summary>Master switch. When false every delta is answered with <see cref="DeltaRefusal.Disabled"/>.</summary>
    public bool Enabled { get; set; } = true;

    public DebuggerPolicy Debugger { get; set; } = DebuggerPolicy.Refuse;

    /// <summary>
    /// <c>IRON_CSHARP_HOT_RELOAD_DELTA=0</c> disables delta application (everything swaps) and
    /// <c>IRON_CSHARP_HOT_RELOAD_DELTA_DEBUGGER=allow</c> applies deltas while a debugger is attached.
    /// </summary>
    public static DeltaPolicyOptions FromEnvironment() => new()
    {
        Enabled = Environment.GetEnvironmentVariable("IRON_CSHARP_HOT_RELOAD_DELTA") is not ("0" or "false" or "off"),
        Debugger = string.Equals(Environment.GetEnvironmentVariable("IRON_CSHARP_HOT_RELOAD_DELTA_DEBUGGER"), "allow", StringComparison.OrdinalIgnoreCase)
            ? DebuggerPolicy.Allow : DebuggerPolicy.Refuse,
    };
}

/// <summary>The runtime side of Edit and Continue, behind an interface so failures can be injected.</summary>
public interface IMetadataUpdateBackend
{
    public bool IsSupported { get; }
    public string Capabilities { get; }
    public bool DebuggerAttached { get; }
    public void Apply(Assembly assembly, byte[] metadata, byte[] il, byte[] pdb);
}

internal sealed class RuntimeMetadataUpdateBackend : IMetadataUpdateBackend
{
    public bool IsSupported => MetadataUpdater.IsSupported;
    public string Capabilities => IsSupported ? GetCapabilities() : "";
    public bool DebuggerAttached => Debugger.IsAttached;
    public void Apply(Assembly assembly, byte[] metadata, byte[] il, byte[] pdb) => MetadataUpdater.ApplyUpdate(assembly, metadata, il, pdb);

    private static string GetCapabilities()
    {
        // GetCapabilities is internal on some runtimes; it is reachable by reflection on all that support updates.
        var method = typeof(MetadataUpdater).GetMethod("GetCapabilities", BindingFlags.NonPublic | BindingFlags.Static);
        return method?.Invoke(null, null) as string ?? "";
    }
}

/// <summary>Decides whether a delta may be applied to the live module, and why not.</summary>
public static class DeltaPolicy
{
    /// <summary>
    /// Checks that do not need the delta: the runtime, the debugger, the module's codegen. Returns null when the
    /// module can take deltas at all.
    /// </summary>
    public static DeltaResult? CheckEnvironment(Assembly assembly, DeltaPolicyOptions options, IMetadataUpdateBackend backend)
    {
        if (!options.Enabled)
            return DeltaResult.Swap(DeltaRefusal.Disabled, "delta application is disabled (IRON_CSHARP_HOT_RELOAD_DELTA=0 or the project setting)");
        if (!backend.IsSupported)
            return DeltaResult.Swap(DeltaRefusal.RuntimeUnsupported,
                "the runtime was started without DOTNET_MODIFIABLE_ASSEMBLIES=debug (the engine sets it when C# hot reload is on)");
        if (!HasCapability(backend.Capabilities, "Baseline"))
            return DeltaResult.Swap(DeltaRefusal.MissingCapability, "the runtime does not report the Baseline Edit and Continue capability");
        if (backend.DebuggerAttached && options.Debugger == DebuggerPolicy.Refuse)
            return DeltaResult.Swap(DeltaRefusal.DebuggerAttached,
                "a debugger is attached and may be doing Edit and Continue itself, so every save loads a new assembly instead of patching method bodies; set IRON_CSHARP_HOT_RELOAD_DELTA_DEBUGGER=allow to apply deltas anyway");
        if (!IsEditable(assembly))
            return DeltaResult.Swap(DeltaRefusal.NotEditable,
                $"{assembly.GetName().Name} was not built with Debug codegen (optimizations are enabled), so the runtime cannot edit it");
        return null;
    }

    public static bool HasCapability(string capabilities, string name)
        => capabilities.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(name, StringComparer.Ordinal);

    /// <summary>The runtime edits only modules compiled without optimizations (DebuggableAttribute with DisableOptimizations).</summary>
    public static bool IsEditable(Assembly assembly)
    {
        foreach (var attribute in assembly.GetCustomAttributesData())
        {
            if (attribute.AttributeType != typeof(DebuggableAttribute)) continue;
            foreach (var argument in attribute.ConstructorArguments)
                if (argument.Value is int modes && (modes & (int)DebuggableAttribute.DebuggingModes.DisableOptimizations) != 0) return true;
            return false;
        }
        return false;
    }

    /// <summary>
    /// Decides from the delta itself: what the compiler declared and what the metadata log really does.
    /// Returns null when the delta only replaces method bodies.
    /// </summary>
    public static DeltaResult? CheckDelta(ReloadDelta delta, Assembly assembly, string capabilities, out DeltaInspection? inspection)
    {
        inspection = null;
        foreach (var capability in delta.RequiredCapabilities ?? Array.Empty<string>())
            if (!HasCapability(capabilities, capability))
                return DeltaResult.Swap(DeltaRefusal.MissingCapability, $"the delta needs the runtime capability {capability}, which this runtime does not report");
        var genericCode = HasCapability(capabilities, "GenericUpdateMethod");
        foreach (var edit in delta.Edits.Where(e => !e.IsBodyOnly && !(genericCode && e.Kind == DeltaEditKind.ChangeGeneric)))
            return DeltaResult.Swap(edit.Kind switch
            {
                DeltaEditKind.ChangeAttributes => DeltaRefusal.ScriptVisible,
                DeltaEditKind.ChangeGeneric => DeltaRefusal.Generic,
                _ => DeltaRefusal.RudeEdit,
            }, $"{edit.Kind} {edit.Member} needs a new assembly");
        try { inspection = DeltaInspector.Inspect(delta.Metadata, assembly.ManifestModule); }
        catch (Exception exception) when (exception is BadImageFormatException or InvalidOperationException or ArgumentException or IndexOutOfRangeException)
        {
            return DeltaResult.Swap(DeltaRefusal.MalformedDelta, "the metadata delta is inconsistent: " + exception.Message);
        }
        // A runtime that reports GenericUpdateMethod patches generic methods and members of generic types like any other.
        IReadOnlyList<DeltaFinding> findings = genericCode ? inspection.Findings.Where(f => f.Refusal != DeltaRefusal.Generic).ToArray() : inspection.Findings;
        if (findings.Count > 0)
        {
            var extra = findings.Count > 1 ? $" (and {findings.Count - 1} more)" : "";
            return DeltaResult.Swap(findings[0].Refusal, findings[0].Description + extra);
        }
        if (inspection.UpdatedMethods.Count == 0)
            return DeltaResult.Swap(DeltaRefusal.MalformedDelta, "the delta does not replace any method body");
        return null;
    }
}
