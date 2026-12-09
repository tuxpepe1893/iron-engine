// Adapted from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   Sandbox.Diagnostics.Logger as used by engine/Sandbox.Mounting @ d8a8c6c (sbox-public-mounting in misc/iron/dependencies.json)
// Reimplemented for Iron Engine as a plain sink so the library does not depend on the engine.

namespace Iron.Mounting;

/// <summary>Severity of a mounting log message.</summary>
public enum MountLogLevel
{
    /// <summary>Informational.</summary>
    Info,

    /// <summary>Something failed but mounting carries on.</summary>
    Warning,

    /// <summary>An error.</summary>
    Error,
}

/// <summary>Where mounting log messages go. The Godot integration routes them to <c>GD.Print</c> and friends.</summary>
public static class MountLogging
{
    /// <summary>The sink (level, source, message). Null writes warnings and errors to standard error.</summary>
    public static Action<MountLogLevel, string, string>? Sink { get; set; }

    internal static void Write(MountLogLevel level, string source, string message)
    {
        var sink = Sink;
        if (sink is not null)
        {
            try { sink(level, source, message); } catch { /* a failing sink must not break mounting */ }
            return;
        }
        if (level != MountLogLevel.Info)
            Console.Error.WriteLine($"[{source}] {level}: {message}");
    }
}

/// <summary>A logger that tags its messages with a source name, such as a mount's ident.</summary>
public sealed class MountLogger
{
    private readonly string _source;

    /// <summary>Create a logger for <paramref name="source"/>.</summary>
    public MountLogger(string source) => _source = source;

    /// <summary>Log an informational message.</summary>
    public void Info(string message) => MountLogging.Write(MountLogLevel.Info, _source, message);

    /// <summary>Log a warning.</summary>
    public void Warning(string message) => MountLogging.Write(MountLogLevel.Warning, _source, message);

    /// <summary>Log a warning with the exception that caused it.</summary>
    public void Warning(Exception exception, string message) => MountLogging.Write(MountLogLevel.Warning, _source, $"{message} {exception}");

    /// <summary>Log an error.</summary>
    public void Error(string message) => MountLogging.Write(MountLogLevel.Error, _source, message);
}
