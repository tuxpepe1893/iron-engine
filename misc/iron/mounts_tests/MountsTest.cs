using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using System.Text.Json;
using Godot;
using Iron.Mounting;

/// <summary>
/// Engine-level test of Iron.Mounting. Runs headless in one of two phases (--phase=write|read, --dir=fixture folder):
/// write creates the fixture files, points the mount at them, loads mount:// resources through ResourceLoader, checks the
/// project settings and mounts.json, and replaces the mount's assembly the way hot reload does; read runs in a new process
/// and finds the mount enabled and installed from mounts.json alone. Prints <c>MNT_OK phase name</c> lines.
/// </summary>
public partial class MountsTest : Node
{
    /// <summary>A load context for a reloaded copy of the game: everything but the game itself comes from the context of the original.</summary>
    private sealed class ReloadContext(AssemblyLoadContext shared) : AssemblyLoadContext("mounts-reload", isCollectible: true)
    {
        protected override System.Reflection.Assembly? Load(System.Reflection.AssemblyName name) =>
            name.Name == "MountsTest" ? null : shared.LoadFromAssemblyName(name);
    }

    private readonly HashSet<string> _failed = new();
    private string _phase = "write";
    private string _dir = "";

    private static void Print(string line)
    {
        GD.Print(line);
        Console.Out.Flush();
    }

    private void Check(string name, bool ok, string detail = "")
    {
        if (ok)
            Print($"MNT_OK {_phase} {name}");
        else if (_failed.Add(name))
            Print($"MNT_FAIL {_phase} {name}: {detail}");
    }

    private static byte[] Wav(int samples, int rate)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write("RIFF"u8.ToArray());
        w.Write(36 + samples * 2);
        w.Write("WAVEfmt "u8.ToArray());
        w.Write(16);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(rate);
        w.Write(rate * 2);
        w.Write((short)2);
        w.Write((short)16);
        w.Write("data"u8.ToArray());
        w.Write(samples * 2);
        for (var i = 0; i < samples; i++)
            w.Write((short)(Math.Sin(i * 0.1) * 8000));
        return stream.ToArray();
    }

    public override void _Ready()
    {
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            if (arg.StartsWith("--phase=")) _phase = arg["--phase=".Length..];
            if (arg.StartsWith("--dir=")) _dir = arg["--dir=".Length..];
        }
        try
        {
            if (_phase == "write") Write();
            else Read();
        }
        catch (Exception e)
        {
            Print($"MNT_FAIL {_phase} exception: {e}");
            _failed.Add("exception");
        }
        if (_failed.Count > 0)
        {
            GetTree().Quit(1);
            return;
        }
        Print($"MNT_DONE {_phase}");
        GetTree().Quit(0);
    }

    private void CheckLoads(string tag = "")
    {
        var tex = ResourceLoader.Load("mount://tmount/tex/pic.png") as Texture2D;
        Check(tag + "texture", tex is { } && tex.GetWidth() == 8 && tex.GetHeight() == 4, $"got {tex?.GetWidth()}x{tex?.GetHeight()}");
        var sound = ResourceLoader.Load("mount://tmount/audio/beep.wav") as AudioStreamWav;
        Check(tag + "audio", sound is { } && Math.Abs(sound.GetLength() - 0.5) < 0.01, $"got {sound?.GetLength()}");
        var text = ResourceLoader.Load("mount://tmount/readme.txt");
        Check(tag + "text", text is { } && text.GetMeta("text").AsString() == "hello mount", $"got {text?.GetMeta("text", "<none>")}");
        Check(tag + "exists", ResourceLoader.Exists("mount://tmount/tex/pic.png") && !ResourceLoader.Exists("mount://tmount/nope.png"));
        Check(tag + "resource-type", ResourceLoader.GetResourceType("mount://tmount/tex/pic.png") == "Texture2D", ResourceLoader.GetResourceType("mount://tmount/tex/pic.png"));
        Check(tag + "missing-fails", ResourceLoader.Load("mount://tmount/nope.png") is null);
        Check(tag + "unknown-mount-fails", ResourceLoader.Load("mount://nomount/x.png") is null);
    }

    private void Write()
    {
        // Project settings: the one the project sets, and the one it leaves at its default, are registered.
        var enabled = ProjectSettings.GetSetting("mounts/enabled").AsStringArray();
        Check("setting-enabled", enabled.SequenceEqual(new[] { "tmount" }), string.Join(",", enabled));
        Check("setting-default-registered", ProjectSettings.HasSetting("mounts/enable_installed_by_default") && !ProjectSettings.GetSetting("mounts/enable_installed_by_default").AsBool());
        Check("setting-listed", ProjectSettings.Singleton.GetPropertyList().Any(p => p["name"].AsString() == "mounts/enabled"));

        // Discovery found the mount in the game assembly; the setting enables it, but it is not installed yet.
        var mount = Mounts.Get("tmount");
        Check("discovered", mount is not null);
        Check("not-installed-yet", mount is { IsInstalled: false } && Mounts.IsEnabled("tmount"));

        // Fixture files, written by the engine itself.
        Directory.CreateDirectory(Path.Combine(_dir, "tex"));
        Directory.CreateDirectory(Path.Combine(_dir, "audio"));
        var image = Image.CreateEmpty(8, 4, false, Image.Format.Rgba8);
        image.Fill(new Color(1, 0, 0));
        File.WriteAllBytes(Path.Combine(_dir, "tex", "pic.png"), image.SavePngToBuffer());
        File.WriteAllBytes(Path.Combine(_dir, "audio", "beep.wav"), Wav(4000, 8000));
        File.WriteAllText(Path.Combine(_dir, "readme.txt"), "hello mount");

        Mounts.SetPath("tmount", _dir);
        Mounts.Refresh("tmount");
        Check("installed-after-path", Mounts.Get("tmount") is { IsInstalled: true });
        CheckLoads();
        Check("state-ready", Mounts.Get("tmount")?.State == MountState.Ready, Mounts.Get("tmount")?.State.ToString() ?? "");

        // mounts.json is written and has the path and the enabled flag.
        var file = ProjectSettings.GlobalizePath(Mounts.SettingsFilePath);
        Mounts.SetEnabled("tmount", true);
        Check("json-written", File.Exists(file), file);
        if (File.Exists(file))
        {
            var text = File.ReadAllText(file);
            using var doc = JsonDocument.Parse(text);
            var entry = doc.RootElement.GetProperty("mounts").EnumerateObject().FirstOrDefault(p => p.Name == "tmount").Value;
            Check("json-contents", entry.ValueKind == JsonValueKind.Object && entry.GetProperty("path").GetString() == _dir && entry.GetProperty("enabled").GetBoolean(), text);
        }

        // Disable and enable again: mount:// stops resolving, then comes back.
        Mounts.SetEnabled("tmount", false);
        // (ResourceLoader answers from its cache for a resource that was loaded earlier, so ask the mounts.)
        Check("disabled-unloads", !Mounts.Exists("mount://tmount/tex/pic.png") && Mounts.Get("tmount")?.State == MountState.Disabled);
        Mounts.SetEnabled("tmount", true);
        Check("re-enabled", ResourceLoader.Exists("mount://tmount/tex/pic.png"));

        // Assembly reload: a new copy of the game assembly in a collectible context replaces the mount of the old one.
        var before = Mounts.Get("tmount")!;
        var location = ProjectSettings.GlobalizePath("res://.iron/mono/temp/bin/Debug/MountsTest.dll");
        Check("assembly-file", File.Exists(location), location);
        var context = new ReloadContext(AssemblyLoadContext.GetLoadContext(typeof(TestMount).Assembly)!);
        var copy = context.LoadFromAssemblyPath(location);
        Check("copy-is-other-assembly", copy != typeof(TestMount).Assembly);
        Mounts.OnGameAssemblyLoaded(copy);
        var after = Mounts.Get("tmount");
        Check("reload-replaced", after is not null && !ReferenceEquals(after, before) && after.GetType().Assembly == copy,
            $"mount type is in {after?.GetType().Assembly.GetName()} (copy {copy.GetName()}, original {typeof(TestMount).Assembly.GetHashCode()}, copy {copy.GetHashCode()}, now {after?.GetType().Assembly.GetHashCode()}); mount types in the copy: {MountHost.FindMountTypes(copy).Length}; {Describe(copy)}");
        Check("reload-still-enabled", Mounts.IsEnabled("tmount"));
        CheckLoads("reload-");
        Check("reload-shut-down-old", !before.IsMounted);
    }

    private static string Describe(System.Reflection.Assembly copy)
    {
        try
        {
            var type = copy.GetType("TestMount");
            var baseType = type?.BaseType;
            return $"TestMount={type is not null}, base={baseType?.FullName} in {baseType?.Assembly.Location} ({AssemblyLoadContext.GetLoadContext(baseType?.Assembly ?? copy)?.Name}), ours in {typeof(Iron.Mounting.BaseGameMount).Assembly.Location} ({AssemblyLoadContext.GetLoadContext(typeof(Iron.Mounting.BaseGameMount).Assembly)?.Name}), same={baseType == typeof(Iron.Mounting.BaseGameMount)}";
        }
        catch (Exception e)
        {
            return e.ToString();
        }
    }

    private void Read()
    {
        // A new process: mounts.json alone enables the mount and gives it its path.
        var mount = Mounts.Get("tmount");
        Check("discovered", mount is not null);
        Check("installed-from-json", mount is { IsInstalled: true } && Mounts.IsEnabled("tmount"));
        CheckLoads();
    }
}
