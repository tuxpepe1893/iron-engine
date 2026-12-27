using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Iron.Networking;

/// <summary>
/// One process of the multi-process networking test. Roles: <c>host</c>, <c>c1</c>, <c>c2</c>, <c>c3</c> (joined in
/// that order). The host advances <see cref="NetBall.Phase"/> once every client has reported the previous phase:
/// 1 spawn + [Sync] + interpolation + Rpc.Host + input + messages and requests, 2 Rpc.Broadcast + ownership transfer + Rpc.Owner, 3 client disconnect,
/// 4 host migration to c1 (the host leaves, or with --host-loss is killed), 5 the migrated session keeps working.
/// Before opening the lobby the host networks two files (a small and a large one) and a server package that only it
/// has; clients check them once they are in.
/// Prints <c>NET_OK role check</c> lines, <c>NET_DONE role</c> when finished, <c>NET_FAIL role reason</c> on failure.
/// </summary>
public partial class NetTest : Node, INetworkListener
{
    public static NetTest? Instance;

    private string _role = "host";
    private int _port = 47000;
    private bool _hostLoss;
    private string _transport = "enet";
    private double _elapsed;
    private double _phaseTime;
    private NetBall? _ball;
    private readonly HashSet<string> _done = new();
    private readonly Dictionary<string, HashSet<string>> _reports = new();
    private readonly List<float> _speeds = new();
    private bool _finished;
    private double _quitAt = -1;
    private bool _failed;
    private readonly List<IDisposable> _handlers = new();
    private readonly HashSet<string> _notes = new();
    private readonly HashSet<string> _inputDown = new();
    private readonly HashSet<string> _inputPressed = new();

    public override void _Ready()
    {
        Instance = this;
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            if (arg.StartsWith("--role=", StringComparison.Ordinal)) _role = arg[7..];
            if (arg.StartsWith("--port=", StringComparison.Ordinal)) _port = int.Parse(arg[7..]);
            if (arg == "--host-loss") _hostLoss = true;
            if (arg.StartsWith("--transport=", StringComparison.Ordinal)) _transport = arg[12..];
        }
        if (_role == "webrtc-loopback")
        {
            AddChild(new WebRtcLoopbackTest { Port = _port });
            return;
        }
        if (_role == "leave-together")
        {
            AddChild(new LeaveTogetherTest { Port = _port });
            return;
        }
        if (_role == "encryption")
        {
            AddChild(new EncryptionTest { Port = _port });
            return;
        }
        if (_role == "compression")
        {
            AddChild(new CompressionTest { Port = _port });
            return;
        }
        if (_role == "mount-files")
        {
            AddChild(new MountFilesTest());
            return;
        }
        if (_role is "mhost" or "mfull" or "mmissing" or "mrefuse")
        {
            // The host runs MountLevel.tscn, which uses a mounted texture; the clients join from here and the network system loads it.
            MountNetTest.Configure(_role, _port);
            if (_role == "mhost")
                Callable.From(() => GetTree().ChangeSceneToFile("res://MountLevel.tscn")).CallDeferred();
            else
                MountNetTest.Join();
            return;
        }
        if (_role is "vhost" or "vclient")
        {
            AddChild(new VoiceTest
            {
                Role = _role,
                Port = _port,
                Transport = _transport switch { "ws" => NetworkTransportKind.WebSocket, "webrtc" => NetworkTransportKind.WebRTC, _ => NetworkTransportKind.ENet },
            });
            return;
        }
        if (_role == "server")
        {
            // The lobby comes from --dedicated-server; report what the game sees once it is up.
            Callable.From(() => Print($"NET_LOG server dedicated={DedicatedServer.IsRequested}")).CallDeferred();
            return;
        }
        if (_role == "dclient")
        {
            string name = "client";
            string invite = "";
            foreach (var arg in OS.GetCmdlineUserArgs())
            {
                if (arg.StartsWith("--name=", StringComparison.Ordinal)) name = arg[7..];
                if (arg.StartsWith("--password=", StringComparison.Ordinal)) Networking.Password = arg[11..];
                if (arg.StartsWith("--invite=", StringComparison.Ordinal)) invite = "#" + arg[9..];
            }
            AddChild(new DedicatedClient { Name_ = name, Target = Target + invite });
            return;
        }
        Networking.LocalName = _role;
        // Replicated through user commands: the default action list is the input map minus ui_* actions.
        InputMap.AddAction("net_jump");
        _handlers.Add(Networking.AddRequestHandler<NetQuery, NetAnswer>((query, from) => new NetAnswer { Sum = query.A + query.B, From = Networking.LocalName }));
        _handlers.Add(Networking.AddMessageHandler<NetNote>((note, from) =>
        {
            if (_role == "host" && note.Text == "note:" + from.Name)
                _notes.Add(from.Name);
            if (_role == "c2" && from.Name == "c3" && note.Text == "relay")
                Ok("relayed-message");
        }));
        Networking.UpdateRate = 30;
        // In --host-loss runs the host is killed instead of leaving; notice its silence quickly.
        if (_hostLoss)
            Networking.HostTimeout = 3;
        Log($"host timeout {Networking.HostTimeout:F1}s");
        LanDiscovery.Port = _port + 100;
        // Each client listens on its own port if it becomes host.
        Networking.HostMigrationPort = _role switch { "c1" => _port + 1, "c2" => _port + 2, "c3" => _port + 3, _ => 0 };
        Networking.Disconnected += reason => Log($"session ended: {reason}");
        // Each process caches and mounts downloads in its own folder, so clients really download from the host.
        GodotNetworkWorld.ContentDirectory = $"res://.net_content/{_role}";
        // The host requires a server package: the clients of this test accept it (games ask the player first).
        ServerPackages.AcceptFromHosts = true;
        if (_role == "host")
        {
            ServeContent();
            Networking.CreateLobby(new LobbyConfig
            {
                Port = _port,
                Name = "integration",
                Game = "iron-net-test",
                MaxPlayers = 8,
                // --host-loss runs need the successors' addresses to recover from a killed host.
                ShareAddressesForHostMigration = true,
                Transport = _transport switch { "ws" => NetworkTransportKind.WebSocket, "webrtc" => NetworkTransportKind.WebRTC, _ => NetworkTransportKind.ENet },
            });
            Print("NET_LISTENING");
        }
        else if (_role == "c1")
        {
            QueryThenConnect();
        }
        else
        {
            Networking.Connect(Target);
        }
    }

    private const string PackagedResource = "[gd_resource type=\"Resource\" format=3]\n\n[resource]\nresource_name = \"packaged\"\n";

    /// <summary>Deterministic contents of the large network file (above <see cref="NetworkFiles.LargeFileSize"/>).</summary>
    private static byte[] LargePayload()
    {
        var data = new byte[200_000];
        for (int i = 0; i < data.Length; i++)
            data[i] = (byte)(i * 31 + i / 251);
        return data;
    }

    private static string BuildPack(string name, params (string Path, byte[] Data)[] files)
    {
        string dir = ProjectSettings.GlobalizePath("res://.net_content/host");
        System.IO.Directory.CreateDirectory(dir);
        string path = System.IO.Path.Combine(dir, name);
        using var packer = new PckPacker();
        packer.PckStart(path);
        foreach (var (file, data) in files)
            packer.AddFileFromBuffer(file, data);
        packer.Flush();
        return path;
    }

    /// <summary>Host: require a server package and network files that exist only in this process.</summary>
    private void ServeContent()
    {
        var package = BuildPack("server_package.pck",
            ("res://dlc/greeting.txt", System.Text.Encoding.UTF8.GetBytes("from-package")),
            ("res://dlc/value.tres", System.Text.Encoding.UTF8.GetBytes(PackagedResource)));
        var local = BuildPack("host_only.pck",
            ("res://net/small.txt", System.Text.Encoding.UTF8.GetBytes("small file")),
            ("res://net/large.bin", LargePayload()));
        if (!ProjectSettings.LoadResourcePack(local))
            Fail("could not mount the host's own pack");
        if (ServerPackages.Add(package) && NetworkFiles.Add("res://net/small.txt") && NetworkFiles.Add("net/large.bin") &&
            ServerPackages.Required.Count == 1 && NetworkFiles.All.Count == 2)
            Ok("content-served");
        else
            Fail("could not network the host's content");
    }

    private string? _contentState;

    /// <summary>Client: what is wrong with the host's content here, or <c>null</c> when it is all mounted.</summary>
    private static string? CheckContent()
    {
        if (NetworkFiles.IsDownloading)
            return "still downloading";
        if (FileAccess.GetFileAsString("res://dlc/greeting.txt") != "from-package")
            return "server package file missing";
        if (ResourceLoader.Load<Resource>("res://dlc/value.tres")?.ResourceName != "packaged")
            return "server package resource did not load";
        if (FileAccess.GetFileAsString("res://net/small.txt") != "small file")
            return "small network file missing";
        if (!FileAccess.GetFileAsBytes("res://net/large.bin").AsSpan().SequenceEqual(LargePayload()))
            return "large network file missing or different";
        return null;
    }

    private string Target => _transport switch
    {
        "ws" => $"ws://127.0.0.1:{_port}",
        "webrtc" => $"webrtc://127.0.0.1:{_port}",
        _ => $"127.0.0.1:{_port}",
    };

    private async void QueryThenConnect()
    {
        var lobbies = await Networking.QueryLobbies(1.5f);
        if (lobbies.Any(l => l.Port == _port && l.Name == "integration"))
            Ok("lan-discovery");
        else
            Fail($"LAN discovery found {lobbies.Count} lobbies");
        // The lobby's game identity travels in the LAN reply, so queries can filter on it.
        var ofGame = await Networking.QueryLobbies(new LobbyFilter { Game = "iron-net-test" }, 1.5f);
        var ofOther = await Networking.QueryLobbies(new LobbyFilter { Game = "another-game" }, 1.5f);
        if (ofGame.Any(l => l.Port == _port && l.Game == "iron-net-test") && ofOther.Count == 0)
            Ok("lan-filter");
        else
            Fail($"LAN filter: {ofGame.Count} lobbies of the game, {ofOther.Count} of another");
        Networking.Connect(Target);
    }

    private static void Print(string line)
    {
        GD.Print(line);
        Console.Out.Flush();
    }

    private void Log(string message) => Print($"NET_LOG {_role} {message}");

    private void Ok(string check)
    {
        if (_done.Add(check))
            Print($"NET_OK {_role} {check}");
    }

    private void Fail(string reason)
    {
        Print($"NET_FAIL {_role} {reason}");
        _failed = true;
        _finished = true;
        _quitAt = _elapsed + 0.2;
    }

    private void Finish()
    {
        if (_finished)
            return;
        _finished = true;
        Print($"NET_DONE {_role}");
        _quitAt = _elapsed + 1.0;
    }

    public void OnReport(Connection from, string report)
    {
        if (!_reports.TryGetValue(report, out var set))
            _reports[report] = set = new HashSet<string>();
        set.Add(from.Name);
    }

    private bool Reported(string report, params string[] who) => _reports.TryGetValue(report, out var set) && who.All(set.Contains);

    public void OnActive(Connection connection) => Log($"active {connection.Name}");

    public void OnDisconnected(Connection connection)
    {
        if (connection.Name == "c3" && _role == "host")
            Ok("client-disconnect");
    }

    public void OnBecameHost(Connection previousHost)
    {
        if (_role == "c1" && previousHost.Name == "host")
            Ok("became-host");
    }

    public void OnHostChanged(Connection previousHost, Connection newHost)
    {
        if (_role == "c2" && previousHost.Name == "host" && newHost.Name == "c1")
            Ok("host-changed");
    }

    public override void _Process(double delta)
    {
        if (_role is "webrtc-loopback" or "server" or "dclient" or "vhost" or "vclient")
            return;
        _elapsed += delta;
        if (_quitAt >= 0)
        {
            if (_elapsed >= _quitAt)
                GetTree().Quit(_failed ? 1 : 0);
            return;
        }
        if (_elapsed > 75)
        {
            Fail($"timeout phase={_ball?.Phase ?? 0} active={Networking.Connections.Count(c => c.IsActive)}");
            return;
        }
        if (_ball != null && !IsInstanceValid(_ball))
            _ball = null;
        _ball ??= GetTree().Root.FindChild("Ball", true, false) as NetBall;
        try
        {
            if (_role == "host") HostStep(delta);
            else ClientStep();
        }
        catch (Exception e)
        {
            Fail(e.ToString().Replace('\n', ' '));
        }
    }

    private void SetPhase(int phase)
    {
        _ball!.Phase = phase;
        _phaseTime = _elapsed;
        Log($"phase {phase}");
    }

    private void HostStep(double delta)
    {
        if (_ball == null)
        {
            if (Networking.Connections.Count(c => c.IsActive) == 4)
            {
                _ball = new NetBall { Name = "Ball" };
                AddChild(_ball);
                if (!_ball.NetworkSpawn())
                    Fail("NetworkSpawn returned false");
                _ball.Health = 50;
                SetPhase(1);
            }
            return;
        }
        switch (_ball.Phase)
        {
            case 1:
                // Steps of 10 every half second: interpolating proxies show values in between.
                _ball.Speed = 10 * Math.Min(6, (int)((_elapsed - _phaseTime) * 2));
                _ball.Position = new Vector3((float)(_elapsed - _phaseTime), 0, 0);
                foreach (var client in Networking.Connections.Where(c => !c.IsLocal))
                {
                    if (client.Down("net_jump")) _inputDown.Add(client.Name);
                    if (client.Pressed("net_jump")) _inputPressed.Add(client.Name);
                }
                if (_inputDown.Count == 3 && _inputPressed.Count == 3) Ok("input");
                if (_notes.Count == 3) Ok("message");
                if (Reported("p1", "c1", "c2", "c3") && _done.Contains("input") && _done.Contains("message"))
                {
                    Ok("rpc-host");
                    _ball.Hello("host");
                    // Calls from Godot (Call(), Callable, signals) are networked like direct calls.
                    _ball.Call(NetBall.MethodName.Hello, "host-call");
                    new Callable(_ball, NetBall.MethodName.Hello).Call("host-callable");
                    _ball.Tagged("text");
                    _ball.Tagged(new Vector3(1, 2, 3));
                    var c1 = Networking.Connections.First(c => c.Name == "c1");
                    if (!_ball.GetNetwork()!.AssignOwnership(c1))
                        Fail("AssignOwnership failed");
                    SetPhase(2);
                }
                break;
            case 2:
                if (_ball.Health == 77 && Reported("p2", "c1", "c2", "c3"))
                {
                    Ok("owner-sync");
                    SetPhase(3);
                }
                break;
            case 3:
                if (_done.Contains("client-disconnect") && Networking.Connections.Count == 3 && _elapsed - _phaseTime > 0.5)
                    SetPhase(4);
                break;
            case 4:
                if (_elapsed - _phaseTime > 0.5 && !_leaving)
                {
                    _leaving = true;
                    if (_hostLoss)
                        Print("NET_KILL_HOST"); // the test runner kills this process: no goodbye, no handoff
                    else
                        Leave();
                }
                break;
        }
    }

    private bool _leaving;

    private async void Leave()
    {
        bool migration = Networking.IsHostMigrationEnabled;
        await Networking.DisconnectAsync();
        if (migration)
            Ok("host-left");
        Finish();
    }

    private void ClientStep()
    {
        if (_ball == null)
            return;
        var network = _ball.GetNetwork();
        switch (_ball.Phase)
        {
            case 1:
                Ok("spawn");
                // Content is installed before the client loads in, so it is there as soon as the ball is.
                if (!_done.Contains("content") && _contentState == null)
                {
                    _contentState = CheckContent() ?? "";
                    if (_contentState == "") Ok("content");
                    else Log($"content: {_contentState}");
                }
                if (_ball.Health == 50) Ok("sync");
                _speeds.Add(_ball.Speed);
                if (_speeds.Any(s => s > 0.5f && Math.Abs(s % 10) > 0.5f && Math.Abs(s % 10) < 9.5f)) Ok("interpolate");
                if (_ball.Position.X > 0.2f) Ok("transform");
                if (network != null && network.IsProxy && !network.IsOwner && network.Owner?.Name == "host") Ok("proxy");
                if (!_done.Contains("pressed"))
                {
                    // Held from now on: the host must see the press and the held state.
                    _done.Add("pressed");
                    Input.ActionPress("net_jump");
                    Networking.HostConnection!.SendMessage(new NetNote { Text = "note:" + _role });
                    if (_role == "c3")
                        Networking.Connections.First(c => c.Name == "c2").SendMessage(new NetNote { Text = "relay" });
                    AskHost();
                }
                if (_done.Contains("sync") && _done.Contains("interpolate") && _done.Contains("transform") && _done.Contains("proxy") && _done.Contains("request") && !_done.Contains("p1-sent"))
                {
                    _done.Add("p1-sent");
                    _ball.ToHost("p1");
                }
                break;
            case 2:
                if (_ball.Received.Any(r => r == "hello:host:host")) Ok("rpc-broadcast");
                if (_ball.Received.Contains("hello:host-call:host") && _ball.Received.Contains("hello:host-callable:host")) Ok("rpc-godot-call");
                if (_ball.Received.Contains("tagged:String:text:host") && _ball.Received.Contains("tagged:Vector3:(1, 2, 3):host")) Ok("rpc-generic");
                if (_role == "c1")
                {
                    if (network != null && network.IsOwner && !network.IsProxy)
                    {
                        Ok("ownership");
                        _ball.Health = 77;
                    }
                    if (_ball.Received.Any(r => r == "owner:c2:c2")) Ok("rpc-owner");
                    if (_done.Contains("ownership") && _done.Contains("rpc-owner") && _done.Contains("rpc-broadcast")) Report("p2");
                }
                else
                {
                    if (network?.Owner?.Name == "c1") Ok("ownership-seen");
                    if (_role == "c2" && _done.Contains("ownership-seen") && !_done.Contains("owner-call"))
                    {
                        _done.Add("owner-call");
                        _ball.ToOwner("c2");
                    }
                    if (_ball.Health == 77 && _done.Contains("rpc-broadcast")) Report("p2");
                }
                break;
            case 3:
                if (_role == "c3" && !_done.Contains("left"))
                {
                    _done.Add("left");
                    Networking.Disconnect();
                    Ok("client-left");
                    Finish();
                }
                break;
            case 4:
            case 5:
                PostMigration();
                break;
        }
    }

    private async void AskHost()
    {
        try
        {
            var answer = await Networking.HostConnection!.SendRequest<NetQuery, NetAnswer>(new NetQuery { A = 2, B = _role.Length });
            if (answer.Sum == 2 + _role.Length && answer.From == "host")
                Ok("request");
            else
                Fail($"request answered {answer.Sum} by {answer.From}");
        }
        catch (Exception e)
        {
            Fail("request failed: " + e.Message);
        }
    }

    private void Report(string report)
    {
        if (_done.Add("reported-" + report))
            _ball!.ToHost(report);
    }

    private void PostMigration()
    {
        if (_role == "c1")
        {
            if (!Networking.IsHost || !_done.Contains("became-host"))
                return;
            if (_ball!.Phase == 4 && Networking.Connections.Count(c => c.IsActive) == 2)
            {
                if (_ball.Health != 77)
                    Fail($"health after migration {_ball.Health}");
                _ball.Health = 88;
                _ball.Phase = 5;
                _ball.Hello("c1");
                Ok("migrated-session");
            }
            if (Reported("p5", "c2"))
            {
                Ok("rpc-host-after-migration");
                Finish();
            }
        }
        else if (_role == "c2")
        {
            if (!_done.Contains("host-changed") || Networking.HostConnection?.Name != "c1")
                return;
            if (_ball!.Phase == 5 && _ball.Health == 88 && _ball.Received.Any(r => r == "hello:c1:c1"))
            {
                Ok("post-migration");
                Report("p5");
                if (_quitAt < 0)
                    Finish();
            }
        }
    }
}

/// <summary>A request the host answers.</summary>
public sealed class NetQuery
{
    public int A;
    public int B;
}

/// <summary>The host's answer.</summary>
public sealed class NetAnswer
{
    public int Sum { get; set; }
    public string From { get; set; } = "";
}

/// <summary>A plain message.</summary>
public sealed class NetNote
{
    public string Text = "";
}
