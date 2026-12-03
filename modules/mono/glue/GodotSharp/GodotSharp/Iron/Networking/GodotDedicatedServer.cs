#nullable enable

using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using Godot;

namespace Iron.Networking;

/// <summary>
/// Runs the game as a dedicated server. Start the engine with <c>--dedicated-server</c> (it implies
/// <c>--headless</c>) and the <c>--server-*</c> options of <see cref="DedicatedServerOptions"/>: once the main scene
/// has loaded, a lobby with no local player is created and console commands (<see cref="ServerConsole"/>) are read
/// from standard input. <c>iron server</c> does this for a project.
/// <code>
/// iron-engine --path game --dedicated-server --server-port=27015 --server-name="EU 1" --server-max-players=16
/// </code>
/// A game exported with an export preset whose export mode is "Dedicated Server" behaves as if it was started with
/// <c>--dedicated-server</c>; pass the <c>--server-*</c> options to the exported executable.
/// Games that create the lobby themselves set <see cref="AutoStart"/> to <c>false</c> in their main scene's
/// <c>_Ready</c> and call <see cref="Start(DedicatedServerOptions)"/> or <c>Networking.CreateLobby</c>.
/// </summary>
public static class DedicatedServer
{
    private static readonly ConcurrentQueue<string> Lines = new();
    private static Thread? _reader;
    private static SceneTree? _tree;
    private static bool _scheduled;

    /// <summary>
    /// Whether this process should be a dedicated server: it was started with <c>--dedicated-server</c>, or it is an
    /// export made with an export preset set to "Export As: Dedicated Server" (the <c>dedicated_server</c> feature,
    /// which also runs the export headless).
    /// </summary>
    public static bool IsRequested =>
        OS.HasFeature("dedicated_server") || OS.GetCmdlineArgs().Contains(DedicatedServerOptions.Switch) || OS.GetCmdlineUserArgs().Contains(DedicatedServerOptions.Switch);

    /// <summary>
    /// Whether <c>--dedicated-server</c> starts the lobby by itself after the main scene is ready. Default <c>true</c>;
    /// it does nothing if the game already created a lobby.
    /// </summary>
    public static bool AutoStart { get; set; } = true;

    /// <summary>The options the server was started with, or <c>null</c>.</summary>
    public static DedicatedServerOptions? Options { get; private set; }

    /// <summary>Whether this process runs a dedicated server started by <see cref="Start(DedicatedServerOptions)"/>.</summary>
    public static bool IsRunning => Options != null && Networking.IsDedicatedServer;

    /// <summary>The options on the engine's command line (engine and user arguments).</summary>
    public static DedicatedServerOptions ParseCommandLine() => DedicatedServerOptions.Parse(OS.GetCmdlineArgs().Concat(OS.GetCmdlineUserArgs()));

    /// <summary>Called by the runtime when the game assembly has loaded. Schedules the automatic start.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void OnGameAssemblyLoaded()
    {
        if (_scheduled || Engine.IsEditorHint() || !IsRequested)
            return;
        _scheduled = true;
        // Deferred calls run in the first frame, after the main scene's _Ready.
        Callable.From(AutoStartFromCommandLine).CallDeferred();
    }

    private static void AutoStartFromCommandLine()
    {
        if (!AutoStart)
            return;
        if (Networking.IsActive)
        {
            GD.Print("[server] The game already created a lobby; --server-* options are ignored");
            return;
        }
        DedicatedServerOptions options;
        try
        {
            options = ParseCommandLine();
        }
        catch (ArgumentException e)
        {
            GD.PrintErr("[server] " + e.Message);
            (Engine.GetMainLoop() as SceneTree)?.Quit(2);
            return;
        }
        try
        {
            Start(options);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            GD.PrintErr("[server] Could not start: " + e.Message);
            (Engine.GetMainLoop() as SceneTree)?.Quit(1);
        }
    }

    /// <summary>
    /// Host a dedicated lobby with <paramref name="options"/>, cap the frame rate to its tick rate and start the
    /// console. Throws if a session is already active or the lobby cannot listen.
    /// </summary>
    public static void Start(DedicatedServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        GodotNetworking.Install();
        options.Lobby.DedicatedServer = true;
        if (Engine.MaxFps == 0)
            Engine.MaxFps = options.TickRate;
        Networking.CreateLobby(options.Lobby);
        Options = options;
        var lobby = options.Lobby;
        GD.Print($"[server] {lobby.Name}: listening on {lobby.Transport} port {lobby.Port}, {lobby.MaxPlayers} slots{(string.IsNullOrEmpty(lobby.Password) ? "" : ", password protected")}{(lobby.Hidden ? ", hidden" : "")}{(lobby.Privacy != LobbyPrivacy.Public ? $", {lobby.Privacy}" : "")}");
        GD.Print($"[server] Map {Networking.MapName}, {Engine.MaxFps} ticks per second");
        if (Engine.GetMainLoop() is SceneTree tree && tree != _tree)
        {
            _tree = tree;
            tree.ProcessFrame += Pump;
        }
        ServerConsole.QuitRequested -= OnQuit;
        ServerConsole.QuitRequested += OnQuit;
        Networking.Disconnected -= OnDisconnected;
        Networking.Disconnected += OnDisconnected;
        if (options.Console)
        {
            GD.Print("[server] Type 'help' for console commands");
            StartReader();
        }
    }

    /// <summary>Run a console command as if typed into the server and print its output.</summary>
    public static void Execute(string line)
    {
        string output = ServerConsole.Execute(line);
        if (!string.IsNullOrEmpty(output))
            GD.Print(output);
    }

    private static void StartReader()
    {
        if (_reader != null)
            return;
        _reader = new Thread(() =>
        {
            try
            {
                string? line;
                while ((line = Console.In.ReadLine()) != null)
                    Lines.Enqueue(line);
            }
            catch (Exception e) when (e is System.IO.IOException or ObjectDisposedException)
            {
                // No console: nothing to read.
            }
        })
        {
            IsBackground = true,
            Name = "Iron dedicated server console",
        };
        _reader.Start();
    }

    private static void Pump()
    {
        while (Lines.TryDequeue(out var line))
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            GD.Print("> " + line.Trim());
            Execute(line);
        }
    }

    private static void OnDisconnected(string reason)
    {
        if (Options != null)
            GD.Print($"[server] Lobby closed: {reason}");
    }

    private static void OnQuit()
    {
        if (Options == null)
            return;
        Options = null;
        // Let the kick messages go out before the process ends.
        if (Engine.GetMainLoop() is SceneTree tree)
            tree.CreateTimer(0.25, processAlways: true, processInPhysics: false, ignoreTimeScale: true).Timeout += () => tree.Quit(0);
    }
}
