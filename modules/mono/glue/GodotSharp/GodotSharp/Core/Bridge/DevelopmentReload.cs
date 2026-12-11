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
    /// <summary>Set (in this process, in the native engine, and so in the games it starts) once the game assembly could not be staged: hot reload is then off for the session.</summary>
    private const string DeclinedVariable = "IRON_CSHARP_HOT_RELOAD_DECLINED";

    public static bool Enabled => System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported &&
        System.Environment.GetEnvironmentVariable("IRON_CSHARP_HOT_RELOAD") == "1" &&
        System.Environment.GetEnvironmentVariable(DeclinedVariable) != "1" &&
        (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux() || OperatingSystem.IsWindows());

    private static string SourceProjectPath(string assemblyPath) => Path.GetFullPath(
        System.Environment.GetEnvironmentVariable("IRON_CSHARP_PROJECT") ??
        Path.Combine(ProjectSettings.GlobalizePath("res://"), Path.GetFileNameWithoutExtension(assemblyPath) + ".csproj"));

    /// <summary>
    /// Hot reload is on by default, so a project without its source (a prebuilt assembly, a .csproj outside res://) runs
    /// without it: the assembly loads the plain way and the missing source is reported once.
    /// </summary>
    public static bool HasSourceProject(string assemblyPath)
    {
        var source = SourceProjectPath(assemblyPath);
        if (File.Exists(source))
            return true;
        GD.PushWarning($"C# hot reload is off: the source project {source} was not found. Set IRON_CSHARP_PROJECT to its .csproj path.");
        return false;
    }

    /// <summary>True once the project assembly was loaded through hot reload.</summary>
    public static bool Loaded => _coordinator != null;

    private static ReloadCoordinator? _coordinator;
    private static Iron.Networking.NetworkQuiesceParticipant? _network;
    private static IReloadSource? _source;
    private static ReloadPump? _pump;
    private static bool _debugCapture;
    private static ReloadHub? _hub;
    private static FollowerReloadSource? _follower;

    /// <summary>In the editor: the compiler games launched from it follow. Null in a game or when hot reload is off.</summary>
    public static ReloadHub? Hub => _hub;

    /// <summary>True when this process was started by an editor (`--remote-debug`): the editor then owns the compiler.</summary>
    private static bool UnderEditor => EngineDebugger.IsActive();

    private sealed class DebuggerUplink : IReloadUplink
    {
        public bool Ready => _debugCapture && EngineDebugger.IsActive();
        public bool Connected => EngineDebugger.IsActive();
        public void Send(string message, object?[] fields) =>
            EngineDebugger.SendMessage(SharedReloadMessage.Capture + ":" + message, ReloadDebuggerWire.ToArray(fields));
    }

    /// <summary>
    /// The NuGet package root every restore of the project uses while hot reload is on: the editor's own <c>dotnet build</c> and the persistent
    /// compiler must share it (two roots rewrite <c>obj/project.assets.json</c> in turn and move the analyzer and reference paths, which costs every
    /// running game a structural swap). Development SDK versions are shared across builds, so a GUI launch never picks an unrelated package from the
    /// user's global NuGet cache. Null when the engine ships no package feed (then the ambient NuGet configuration applies).
    /// </summary>
    public static string? SdkPackageCache(string projectPath)
    {
        var packages = Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath())!, "GodotSharp", "Tools", "nupkgs");
        if (!Directory.Exists(packages)) return null;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var package in Directory.EnumerateFiles(packages, "*.nupkg").OrderBy(p => p, StringComparer.Ordinal))
        {
            using var stream = File.OpenRead(package);
            hash.AppendData(SHA256.HashData(stream));
        }
        return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(projectPath))!, ".iron", "mono", "sdk-cache", Convert.ToHexString(hash.GetHashAndReset()));
    }

    /// <summary>
    /// Loads the game as the first reload generation. Returns null when hot reload cannot stage it (an assembly has a module initializer): a warning
    /// says why and how to fix it, hot reload is off for the rest of the session, and the caller loads the assembly the plain way.
    /// </summary>
    public static Assembly? Load(string assemblyPath, Assembly? editorApi, bool exported = false)
    {
        if (_coordinator != null) return _coordinator.EntryAssembly;
        var source = SourceProjectPath(assemblyPath);
        var artifacts = Path.Combine(Path.GetDirectoryName(source)!, ".iron", "mono", "hotreload");
        var initial = GenerationArtifact.Publish(Path.GetDirectoryName(assemblyPath)!, artifacts, Path.GetFileName(assemblyPath));
        var shared = editorApi == null ? new[] { typeof(GodotObject).Assembly, NetworkingAssembly, MountingAssembly } : new[] { typeof(GodotObject).Assembly, NetworkingAssembly, MountingAssembly, editorApi };
        Generation generation;
        try { generation = Generation.Load(initial, shared); }
        catch (ModuleInitializerException exception)
        {
            GD.PushWarning($"C# hot reload is off for this session and {Path.GetFileName(assemblyPath)} loads without it. {exception.Message}.");
            System.Environment.SetEnvironmentVariable(DeclinedVariable, "1");
            OS.SetEnvironment(DeclinedVariable, "1"); // the native side (which reloads a plain assembly itself) and the games started from here
            try { Directory.Delete(initial, recursive: true); } catch (IOException) { }
            return null;
        }
        var host = new HotReloadBridge();
        _coordinator = new ReloadCoordinator(generation, Report, shared) { Host = host };
        _coordinator.AddAdapter(host);
        _coordinator.AddParticipant(host);
        // Live multiplayer sessions are drained (replication paused and acknowledged) before code is swapped.
        _network = new Iron.Networking.NetworkQuiesceParticipant();
        _coordinator.AddParticipant(_network);
        var packageCache = SdkPackageCache(source);
        // The persistent compiler (Iron.HotReload.Compiler + Roslyn) ships engine-side; without it the `dotnet build` source is used.
        ServiceReloadSourceFactory.Log = GD.Print;
        ReloadSources.Register(ReloadSources.Service, ServiceReloadSourceFactory.Create);
        ReloadSources.DeltaApplier = new DeltaReloadApplier(new DeltaApplier(() => _coordinator!.ActiveAssemblies, reportError: Report));
        var sourceContext = new ReloadSourceContext(source, artifacts, exported ? "ExportDebug" : "Debug", packageCache)
        {
            InitialGeneration = initial,
            CacheDirectory = Path.Combine(Path.GetDirectoryName(source)!, ".godot", "mono", "hotreload-cache"),
        };
        IReloadSource Standalone()
        {
            var created = ReloadSources.Create(sourceContext, out var note);
            if (note != null) GD.Print("C# hot reload: " + note);
            return created;
        }
        if (editorApi == null && UnderEditor)
        {
            // The editor that started this game compiles the project; this process only applies what the editor sends.
            _follower = new FollowerReloadSource(new DebuggerUplink(), () => _coordinator!.ActiveGeneration, Standalone, GD.Print);
            _source = _follower;
        }
        else
        {
            _source = Standalone();
            // Games started from this editor follow its compiler instead of building the project a second time.
            if (editorApi != null) { _hub = new ReloadHub(_source, GD.Print); _source = _hub; }
        }
        HotReload.Configure(_source.RequestBuild);
        _pump = new ReloadPump(_source, new PumpHost()) { LogLevel = MigrationLog.LevelFromEnvironment() };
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
            foreach (var note in report.MigrationNotes)
            {
                var text = "C# hot reload: " + note.Message;
                if (note.IsError) GD.PushError(text);
                else if (note.Severity == "warning") GD.PushWarning(text);
                else GD.Print(text);
            }
            ReloadReport.Last = report;
            HotReload.Publish(report.Result, DevelopmentReload.Report);
            if (!EngineDebugger.IsActive()) return;
            // A failure the editor compiled is shown by the editor once; the game only keeps running its last good code.
            if (_follower is { Following: true } && report.Kind == ReloadReport.KindNone) return;
            using var data = new Godot.Collections.Array();
            foreach (var field in ReloadStatusMessage.Encode(report)) data.Add(field is double number ? (Variant)number : (Variant)(field as string ?? ""));
            EngineDebugger.SendMessage(ReloadStatusMessage.Message, data);
        }
    }

    private static bool Capture(string message, Godot.Collections.Array data)
    {
        if (_follower != null && message != "request") return _follower.Receive(message, ReloadDebuggerWire.ToObjects(data));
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
        _hub = null;
        _follower = null;
        _network?.CancelDrain();
        _network = null;
        _coordinator?.Dispose();
        _coordinator = null;
    }
}
