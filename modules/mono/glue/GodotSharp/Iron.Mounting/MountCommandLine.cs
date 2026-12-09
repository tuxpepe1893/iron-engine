// Adapted from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Game/Mount/Directory.cs (ConCmd "mount" and "unmount") and MountUtility.cs (ConCmd "mount_generatethumbs") @ d8a8c6c
//   (sbox-public-mounting in misc/iron/dependencies.json). Adapted to Iron Engine: Iron has no in-game console, so the commands are
//   engine command-line flags, which the `iron mounts` CLI commands use too.

using System.Text;
using System.Text.Json;

namespace Iron.Mounting;

/// <summary>
/// The mount flags of the command line: <c>--mount=ident[,ident]</c> and <c>--unmount=ident[,ident]</c> (for this run; with
/// <c>--mounts-save</c> they are remembered in mounts.json), <c>--mounts-list</c> (print the mounts as one <c>IRON_MOUNTS</c> JSON line and
/// quit) and <c>--mounts-thumbs=ident</c> with optional <c>--mounts-thumbs-out=dir</c> (write the thumbnails of a mount and quit).
/// The <c>=</c> form is needed: a bare word after a flag would be taken for a scene path by the engine.
/// </summary>
public sealed class MountCommandLine
{
    /// <summary>What the report line starts with.</summary>
    public const string ReportPrefix = "IRON_MOUNTS ";

    /// <summary>Idents to mount, from <c>--mount</c>.</summary>
    public List<string> Mount { get; } = new();

    /// <summary>Idents to unmount, from <c>--unmount</c>.</summary>
    public List<string> Unmount { get; } = new();

    /// <summary>Remember <see cref="Mount"/> and <see cref="Unmount"/> in mounts.json: <c>--mounts-save</c>.</summary>
    public bool Save { get; private set; }

    /// <summary>Print the mounts and quit: <c>--mounts-list</c>.</summary>
    public bool List { get; private set; }

    /// <summary>The mount to generate thumbnails for, then quit: <c>--mounts-thumbs</c>. Null for none.</summary>
    public string? Thumbs { get; private set; }

    /// <summary>Where the thumbnails go: <c>--mounts-thumbs-out</c>. Null for the mount's thumbs folder.</summary>
    public string? ThumbsOutput { get; private set; }

    /// <summary>Whether any mount flag was given.</summary>
    public bool Any => Mount.Count > 0 || Unmount.Count > 0 || List || Thumbs is not null;

    /// <summary>Whether the run only reports and then quits.</summary>
    public bool Quits => List || Thumbs is not null;

    /// <summary>Read the flags out of <paramref name="args"/> (engine and user arguments).</summary>
    public static MountCommandLine Parse(IEnumerable<string> args)
    {
        var options = new MountCommandLine();
        foreach (var arg in args)
        {
            var (name, value) = arg.IndexOf('=') is var eq and > 0 ? (arg[..eq], arg[(eq + 1)..]) : (arg, "");
            switch (name)
            {
                case "--mount": options.Mount.AddRange(Split(value)); break;
                case "--unmount": options.Unmount.AddRange(Split(value)); break;
                case "--mounts-save": options.Save = true; break;
                case "--mounts-list": options.List = true; break;
                case "--mounts-thumbs": options.Thumbs = value.Trim() is { Length: > 0 } ident ? ident : null; break;
                case "--mounts-thumbs-out": options.ThumbsOutput = value.Length > 0 ? value : null; break;
            }
        }
        return options;
    }

    private static IEnumerable<string> Split(string value) => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// Mount and unmount what the flags ask for. Returns what could not be done: an unknown ident, or a game that is not installed. <c>--unmount</c> with <c>--mounts-save</c> accepts an ident that is not loaded, so the saved choice of a removed mount can be changed; <c>--mount</c> does not, a mistyped ident would be saved.
    /// </summary>
    public List<string> Apply(MountHost host)
    {
        var problems = new List<string>();
        foreach (var ident in Mount)
        {
            if (host.Get(ident) is not { } mount)
                problems.Add($"There is no mount '{ident}'");
            else if (!mount.IsInstalled)
                problems.Add($"The game of mount '{ident}' is not installed");
            else if (Save)
                host.SetEnabled(ident, true);
            else
                host.Mount(ident);
        }

        foreach (var ident in Unmount)
        {
            if (Save)
                host.SetEnabled(ident, false); // also for a mount that is not loaded (a removed drop-in): its saved flag is cleared
            else if (host.Get(ident) is null)
                problems.Add($"There is no mount '{ident}'");
            else
                host.Unmount(ident);
        }
        return problems;
    }

    /// <summary>
    /// The report line: <c>IRON_MOUNTS {"mounts":[{ident,title,installed,mounted,enabled,state,path}],"problems":[...]}</c>, with
    /// <paramref name="extra"/> written inside the object before it closes (a name and a JSON value).
    /// </summary>
    public static string Report(MountHost host, IReadOnlyList<string> problems, params (string Name, Action<Utf8JsonWriter> Write)[] extra)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteStartArray("mounts");
            foreach (var mount in host.All.OrderBy(m => m.Ident, StringComparer.Ordinal))
            {
                json.WriteStartObject();
                json.WriteString("ident", mount.Ident);
                json.WriteString("title", mount.Title);
                json.WriteBoolean("installed", mount.IsInstalled);
                json.WriteBoolean("mounted", mount.IsMounted);
                json.WriteBoolean("enabled", host.IsEnabled(mount));
                json.WriteString("state", mount.State.ToString());
                json.WriteString("path", mount.Config.Path);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteStartArray("problems");
            foreach (var problem in problems)
                json.WriteStringValue(problem);
            json.WriteEndArray();
            foreach (var (name, write) in extra)
            {
                json.WritePropertyName(name);
                write(json);
            }
            json.WriteEndObject();
        }
        return ReportPrefix + Encoding.UTF8.GetString(stream.ToArray());
    }
}
