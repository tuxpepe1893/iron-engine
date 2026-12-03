using System;
using System.Collections.Generic;
using System.Text;
using Godot;
using Iron.Networking;

/// <summary>
/// Single-process test (role <c>mount-files</c>): network files a host sends are mounted over res:// with
/// <c>LoadResourcePack(replaceFiles: true)</c>, so <see cref="GodotNetworkWorld.MountFiles"/> must never let them replace a
/// file of the game. A path that collides with a game file is skipped, and must stay rejected when the host sends it again
/// with other content (the first call must not record the skipped path as network content). Network files may still update
/// earlier network files. Prints <c>NET_OK mount check</c> lines.
/// </summary>
public partial class MountFilesTest : Node
{
    private const string GameData = "game_data.json";
    private const string GameScene = "Level.tscn";
    private const string NetFile = "net_extra.json";

    private readonly HashSet<string> _failed = new();

    private static void Print(string line)
    {
        GD.Print(line);
        Console.Out.Flush();
    }

    private static string Read(string path) => Godot.FileAccess.FileExists(path) ? Godot.FileAccess.GetFileAsString(path) : "<missing>";

    private static KeyValuePair<string, byte[]> File(string path, string text) => new(path, Encoding.UTF8.GetBytes(text));

    private void Check(string name, bool ok, string detail)
    {
        if (ok)
            Print($"NET_OK mount {name}");
        else if (_failed.Add(name))
            Print($"NET_FAIL mount {name}: {detail}");
    }

    public override void _Ready()
    {
        GodotNetworkWorld.ContentDirectory = "res://.net_content/mount";
        var world = new GodotNetworkWorld();
        string original = Read("res://" + GameData);
        Check("baseline", original.Contains("\"game\"") && world.SceneExists("res://" + GameScene), $"game files not as expected: '{original}'");

        // First attempt: the path collides with a game file and is skipped; the other file of the batch is mounted.
        world.MountFiles(new[] { File(GameData, "{\"owner\":\"host1\"}"), File(GameScene, "host1"), File(NetFile, "one") });
        Check("collision-skipped", Read("res://" + GameData) == original, $"game file now '{Read("res://" + GameData)}'");
        Check("network-file-mounted", Read("res://" + NetFile) == "one", $"network file is '{Read("res://" + NetFile)}'");

        // Second attempt with changed content (a new hash for the same path) must be skipped as well.
        world.MountFiles(new[] { File(GameData, "{\"owner\":\"host2\"}"), File(GameScene, "host2"), File(NetFile, "two") });
        Check("collision-skipped-again", Read("res://" + GameData) == original, $"game file now '{Read("res://" + GameData)}'");
        Check("game-scene-unchanged", Read("res://" + GameScene).Contains("Level"), $"game scene now '{Read("res://" + GameScene)}'");
        Check("not-network-content", world.SceneExists("res://" + GameScene), "the skipped game scene is treated as network content");

        // Network files still update earlier network files.
        Check("network-file-updated", Read("res://" + NetFile) == "two", $"network file is '{Read("res://" + NetFile)}'");

        if (_failed.Count > 0)
        {
            GetTree().Quit(1);
            return;
        }
        Print("NET_DONE mount");
        GetTree().Quit(0);
    }
}
