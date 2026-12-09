#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Linq;
using System.Security.Cryptography;
using Godot;
using Godot.Bridge;
using Iron.HotReload;

namespace Godot.Bridge;

public static class DevelopmentReload
{
    public static Assembly ContractAssembly => typeof(Generation).Assembly;

    /// <summary>Iron.Networking holds session state the game and the engine share, so every load context uses one copy.</summary>
    public static Assembly NetworkingAssembly => typeof(Iron.Networking.Networking).Assembly;

    /// <summary>Iron.Mounting's BaseGameMount is passed between the engine and the game, so every load context uses one copy.</summary>
    public static Assembly MountingAssembly => typeof(Iron.Mounting.BaseGameMount).Assembly;
    public static bool Enabled => System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported &&
        System.Environment.GetEnvironmentVariable("IRON_CSHARP_HOT_RELOAD") == "1" &&
        (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux() || OperatingSystem.IsWindows());

    private static ReloadCoordinator? _coordinator;
    private static Iron.Networking.NetworkQuiesceParticipant? _network;
    private static IReloadSource? _source;
    private static ReloadPump? _pump;
    private static bool _debugCapture;

    public static Assembly Load(string assemblyPath, Assembly? editorApi, bool exported = false)
    {
        if (_coordinator != null) return _coordinator.EntryAssembly;
        var source = System.Environment.GetEnvironmentVariable("IRON_CSHARP_PROJECT");
        source ??= Path.Combine(ProjectSettings.GlobalizePath("res://"), Path.GetFileNameWithoutExtension(assemblyPath) + ".csproj");
        source = Path.GetFullPath(source);
        if (!File.Exists(source))
            throw new FileNotFoundException("Hot reload requires the source project. Set IRON_CSHARP_PROJECT to its .csproj path.", source);
        var artifacts = Path.Combine(Path.GetDirectoryName(source)!, ".iron", "mono", "hotreload");
        var initial = GenerationArtifact.Publish(Path.GetDirectoryName(assemblyPath)!, artifacts, Path.GetFileName(assemblyPath));
        var shared = editorApi == null ? new[] { typeof(GodotObject).Assembly, NetworkingAssembly, MountingAssembly } : new[] { typeof(GodotObject).Assembly, NetworkingAssembly, MountingAssembly, editorApi };
        var generation = Generation.Load(initial, shared);
        var host = new HotReloadBridge();
        _coordinator = new ReloadCoordinator(generation, Report, shared) { Host = host };
        _coordinator.AddAdapter(host);
        _coordinator.AddParticipant(host);
        // Live multiplayer sessions are drained (replication paused and acknowledged) before code is swapped.
        _network = new Iron.Networking.NetworkQuiesceParticipant();
        _coordinator.AddParticipant(_network);
        // Development SDK versions are shared across builds. Never let a GUI
        // launch pick an unrelated package from the user's global NuGet cache.
        string? packageCache = null;
        var packages = Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath())!, "GodotSharp", "Tools", "nupkgs");
        if (Directory.Exists(packages))
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var package in Directory.EnumerateFiles(packages, "*.nupkg").OrderBy(p => p, StringComparer.Ordinal))
            {
                using var stream = File.OpenRead(package);
                hash.AppendData(SHA256.HashData(stream));
            }
            packageCache = Path.Combine(Path.GetDirectoryName(source)!, ".iron", "mono", "sdk-cache", Convert.ToHexString(hash.GetHashAndReset()));
        }
        // The persistent compiler (Iron.HotReload.Compiler + Roslyn) ships engine-side; without it the `dotnet build` source is used.
        ServiceReloadSourceFactory.Log = GD.Print;
        ReloadSources.Register(ReloadSources.Service, ServiceReloadSourceFactory.Create);
        ReloadSources.DeltaApplier = new DeltaReloadApplier(new DeltaApplier(() => _coordinator!.ActiveAssemblies, reportError: Report));
        _source = ReloadSources.Create(new ReloadSourceContext(source, artifacts, exported ? "ExportDebug" : "Debug", packageCache) { InitialGeneration = initial }, out var note);
        if (note != null) GD.Print("C# hot reload: " + note);
        HotReload.Configure(_source.RequestBuild);
        _pump = new ReloadPump(_source, new PumpHost());
        HotReloadBridge.FrameAction = Tick;
        HotReloadBridge.ShutdownAction = Shutdown;
        _source.Start();
        GD.Print($"C# hot reload ready: {generation.Id} (source: {_source.Name}, deltas: {(_source.SupportsDelta && ReloadSources.DeltaApplier != null && ReloadSources.DeltaEnabled() ? "on" : "off")})");
        return generation.Entry;
    }

    private static void Tick()
    {
        if (_coordinator == null || _pump == null) return;
        if (!_debugCapture && EngineDebugger.IsActive())
        {
            EngineDebugger.RegisterMessageCapture(ReloadStatusMessage.Capture, Callable.From<string, Godot.Collections.Array, bool>(Capture));
            _debugCapture = true;
        }
        _coordinator.CanRetire();
        _pump.Tick();
    }

    private sealed class PumpHost : IReloadPumpHost
    {
        public string ActiveGeneration => _coordinator!.ActiveGeneration;
        public ReloadResult Reload(string generationDirectory) => _coordinator!.Reload(generationDirectory);
        public void SetStatus(ReloadStatus status) => HotReload.SetStatus(status);
        public void ReportError(Exception exception) => DevelopmentReload.Report(exception);
        public void Log(string message) => GD.Print(message);
        // Applied or given up: either way the network session must not stay drained.
        public void ReloadEnded() => _network?.CancelDrain();

        public void Publish(ReloadReport report)
        {
            GD.Print(report.LogLine());
            ReloadReport.Last = report;
            HotReload.Publish(report.Result, DevelopmentReload.Report);
            if (!EngineDebugger.IsActive()) return;
            using var data = new Godot.Collections.Array();
            foreach (var field in ReloadStatusMessage.Encode(report)) data.Add(field is double number ? (Variant)number : (Variant)(field as string ?? ""));
            EngineDebugger.SendMessage(ReloadStatusMessage.Message, data);
        }
    }

    private static bool Capture(string message, Godot.Collections.Array data)
    {
        if (message != "request") return false;
        _source?.RequestBuild();
        return true;
    }

    private static void Report(Exception exception) => GD.PushError(exception.ToString());

    public static void Shutdown()
    {
        if (_debugCapture) EngineDebugger.UnregisterMessageCapture(ReloadStatusMessage.Capture);
        _debugCapture = false;
        HotReloadBridge.FrameAction = null;
        HotReloadBridge.ShutdownAction = null;
        HotReload.Configure(null);
        ReloadSources.DeltaApplier = null;
        _pump = null;
        _source?.Dispose();
        _source = null;
        _network?.CancelDrain();
        _network = null;
        _coordinator?.Dispose();
        _coordinator = null;
    }
}
