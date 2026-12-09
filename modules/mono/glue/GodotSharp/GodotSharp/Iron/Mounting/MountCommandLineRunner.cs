#nullable enable

using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;

namespace Iron.Mounting;

/// <summary>
/// Runs the mount flags of the command line (<see cref="MountCommandLine"/>) once the game assembly has loaded: the mounts that
/// were asked for are mounted before the main scene is ready. A run that only reports (<c>--mounts-list</c>, <c>--mounts-thumbs</c>)
/// prints its <c>IRON_MOUNTS</c> line in the first frame and quits; the <c>iron mounts</c> CLI commands read that line.
/// </summary>
internal static class MountCommandLineRunner
{
    private static bool _ran;

    public static void Run()
    {
        if (_ran || Engine.IsEditorHint())
            return;
        _ran = true;

        var options = MountCommandLine.Parse(OS.GetCmdlineArgs().Concat(OS.GetCmdlineUserArgs()));
        if (!options.Any)
            return;

        var problems = options.Apply(Mounts.Host);
        foreach (var problem in problems)
            GD.PushWarning($"[MountingSystem] {problem}");

        if (options.Quits)
            Callable.From(() => { _ = ReportAndQuit(options, problems); }).CallDeferred();
    }

    private static async Task ReportAndQuit(MountCommandLine options, System.Collections.Generic.List<string> problems)
    {
        var code = 0;
        var thumbs = Array.Empty<(string, Action<Utf8JsonWriter>)>();
        if (options.Thumbs is { } ident)
        {
            var written = 0;
            var directory = options.ThumbsOutput;
            try
            {
                if (await Mounts.MountAsync(ident) is { IsMounted: true })
                {
                    written = await MountUtility.GenerateThumbs(ident, directory);
                    if (written == 0)
                        throw new InvalidOperationException($"No thumbnail of '{ident}' was written: it has no model, scene or prefab, or the renderer did not draw in time");
                }
                else
                    throw new InvalidOperationException($"The mount '{ident}' is not installed or did not mount");
            }
            catch (Exception e)
            {
                problems.Add(e.Message);
                code = 1;
            }
            thumbs = [("thumbs", json =>
            {
                json.WriteStartObject();
                json.WriteString("ident", ident);
                json.WriteNumber("written", written);
                json.WriteString("directory", directory);
                json.WriteEndObject();
            })];
        }

        GD.Print(MountCommandLine.Report(Mounts.Host, problems, thumbs));
        (Engine.GetMainLoop() as SceneTree)?.Quit(code);
    }
}
