#nullable enable

using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using Godot;

namespace Iron.Networking;

/// <summary>
/// Reads <see cref="ServerConsole"/> commands (status, netstats, netsim, kick, disconnect, addempty and the rest of
/// <c>help</c>) from standard input while the game runs, so a running game, a listen server or a client can be driven
/// and inspected without a dedicated server. Start the game with <c>--net-console</c>, or call <see cref="Start"/>.
/// A dedicated server starts it by itself.
/// </summary>
public static class NetworkConsole
{
    /// <summary>The command-line switch that starts the console in a game.</summary>
    public const string Switch = "--net-console";

    private static readonly ConcurrentQueue<string> Lines = new();
    private static Thread? _reader;
    private static SceneTree? _tree;

    /// <summary>Whether <see cref="Switch"/> is on the command line (engine or user arguments).</summary>
    public static bool IsRequested => OS.GetCmdlineArgs().Contains(Switch) || OS.GetCmdlineUserArgs().Contains(Switch);

    /// <summary>Start reading commands from standard input. Does nothing if it already runs.</summary>
    public static void Start()
    {
        if (Engine.GetMainLoop() is SceneTree tree && tree != _tree)
        {
            _tree = tree;
            tree.ProcessFrame += Pump;
        }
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
            Name = "Iron network console",
        };
        _reader.Start();
    }

    /// <summary>Run a console command as if typed in and print its output.</summary>
    public static void Execute(string line)
    {
        string output = ServerConsole.Execute(line);
        if (!string.IsNullOrEmpty(output))
            GD.Print(output);
    }

    /// <summary>Called by the runtime when the game assembly has loaded. Starts the console when <see cref="Switch"/> is given.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void OnGameAssemblyLoaded()
    {
        if (!Engine.IsEditorHint() && IsRequested)
            Callable.From(Start).CallDeferred();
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
}
