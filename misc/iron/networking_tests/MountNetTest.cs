using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Iron.Mounting;
using Iron.Networking;

/// <summary>
/// The mounts suite (roles <c>mhost</c>, <c>mfull</c>, <c>mmissing</c>, <c>mrefuse</c>). The host owns the game mount <c>netfix</c>
/// (started with <c>--mount</c>) and runs MountLevel.tscn, whose sprite uses <c>mount://netfix/tex/pic.png</c>; it never sends that
/// file. <c>mfull</c> also has the game installed (not enabled): joining mounts it and the scene shows the real texture.
/// <c>mmissing</c> does not: joining reports the mount as missing, continues, and the scene shows the placeholder. <c>mrefuse</c> does
/// not either, and its game refuses to join without it. Prints <c>NET_OK role check</c> lines and <c>NET_DONE role</c>.
/// </summary>
public partial class MountNetTest : Node
{
    private static string _role = "mhost";
    private static int _port;
    private static readonly HashSet<string> Done = new();
    private double _elapsed;
    private double _quitAt = -1;
    private static bool _finished;
    private readonly HashSet<string> _seen = new();
    private readonly HashSet<string> _active = new();

    private static void Print(string line)
    {
        GD.Print(line);
        Console.Out.Flush();
    }

    private static void Ok(string check)
    {
        if (Done.Add(check))
            Print($"NET_OK {_role} {check}");
    }

    private static void Fail(string reason) => Print($"NET_FAIL {_role} {reason}");

    private static void Check(string name, bool ok, string detail)
    {
        if (ok)
            Ok(name);
        else
            Fail($"{name}: {detail}");
    }

    /// <summary>Set up this process: its role and the port of the host. The host mounts the game, the clients decide about it.</summary>
    public static void Configure(string role, int port)
    {
        _role = role;
        _port = port;
        GodotNetworkWorld.ContentDirectory = $"res://.net_content/{role}";
        Networking.LocalName = role;
        if (role == "mhost")
        {
            // The game is mounted before its scene loads, so the host's own scene shows it.
            Mounts.SetMounted("netfix", true);
            return;
        }
        Networking.Disconnected += reason =>
        {
            Print($"NET_LOG {_role} ended: {reason}");
            if (_role != "mrefuse")
            {
                // The host leaving ends the test for the clients that stayed.
                if (_finished)
                    ((SceneTree)Engine.GetMainLoop()).CreateTimer(0.3).Timeout += () =>
                    {
                        Print($"NET_DONE {_role}");
                        ((SceneTree)Engine.GetMainLoop()).Quit(Done.Count > 0 ? 0 : 1);
                    };
                return;
            }
            Check("refused", reason.Contains("netfix") && reason.Contains("needs mounts"), reason);
            var tree = (SceneTree)Engine.GetMainLoop();
            tree.CreateTimer(0.5).Timeout += () =>
            {
                Print($"NET_DONE {_role}");
                tree.Quit(Done.Count > 0 ? 0 : 1);
            };
        };
        if (role == "mrefuse")
            NetworkMounts.Decide = missing => false;
    }

    /// <summary>Client side of Main: join the host. The host's scene (this one) is loaded by the network system.</summary>
    public static void Join() => Networking.Connect($"127.0.0.1:{_port}");

    public override void _Ready()
    {
        if (_role == "mhost")
        {
            Networking.CreateLobby(new LobbyConfig { Port = _port, Name = "mounts", MaxPlayers = 8 });
            Check("scene-mount-required", NetworkMounts.Required.SequenceEqual(new[] { "netfix" }), string.Join(",", NetworkMounts.Required));
            Check("host-has-real-texture", PicTexture() is { } host && host.GetWidth() == 8 && !host.HasMeta("missing_mount"), "the host's own scene shows the game's texture");
            Print("NET_LISTENING");
            return;
        }

        // A client: this scene was loaded after the join check.
        var texture = PicTexture();
        if (_role == "mrefuse")
        {
            Fail("a refused client loaded the host's scene");
            return;
        }
        if (_role == "mfull")
        {
            Check("mounted-on-join", Mounts.Get("netfix") is { IsMounted: true }, "the installed mount was enabled");
            Check("nothing-missing", NetworkMounts.Missing.Count == 0, string.Join(",", NetworkMounts.Missing));
            Check("real-texture", texture is { } real && real.GetWidth() == 8 && !real.HasMeta("missing_mount"), $"{texture}");
        }
        else
        {
            Check("missing-reported", NetworkMounts.Missing.Count == 1 && NetworkMounts.Missing[0] == new MissingMount("netfix", "7", null, MissingMountReason.NotInstalled),
                string.Join(",", NetworkMounts.Missing));
            Ok("continued-with-scene");
            Check("placeholder-texture", texture is { } fake && fake.GetWidth() == 64 && fake.GetMeta("missing_mount", "").AsString() == "netfix", $"{texture}");
            Check("not-mounted", Mounts.Get("netfix") is null or { IsMounted: false }, "the mount is not there");
        }
        _finished = true;
    }

    private Texture2D? PicTexture() => GetNodeOrNull<Sprite2D>("Pic")?.Texture;

    public override void _Process(double delta)
    {
        _elapsed += delta;
        if (_role == "mhost")
        {
            // The clients that stay quit once the host is gone; the host leaves after the refused client has been and gone.
            foreach (var connection in Networking.Connections.Where(c => !c.IsLocal && c.Name.StartsWith('m')))
            {
                if (_seen.Add(connection.Name))
                    Print($"NET_LOG host saw {connection.Name}");
                if (connection.IsActive && _active.Add(connection.Name))
                    Print($"NET_LOG host active {connection.Name}");
            }
            if (_seen.Contains("mrefuse") && !Networking.Connections.Any(c => c.Name == "mrefuse") && _quitAt < 0)
                _quitAt = _elapsed + 2;
        }
        if (_quitAt >= 0 && _elapsed >= _quitAt)
        {
            Print($"NET_DONE {_role}");
            GetTree().Quit(Done.Count > 0 ? 0 : 1);
        }
        else if (_elapsed > 60)
            GetTree().Quit(1);
    }
}
